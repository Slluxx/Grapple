#include <winsock2.h>
#include <ws2tcpip.h>
#include <windows.h>
#include <stdio.h>
#include <wchar.h>
#include <string.h>

// A tiny proxy DLL placed next to an Electron or WebView2 executable. It adds
// the DevTools port, tells the hidden Grapple host to attach, and forwards
// every export to the original Windows DLL (see the generated .def file).

#define GRAPPLE_MAX 32768

typedef struct _GRAPPLE_UNICODE_STRING {
    USHORT Length;
    USHORT MaximumLength;
    PWSTR Buffer;
} GRAPPLE_UNICODE_STRING;

#ifdef _WIN64
#define GRAPPLE_PEB_PARAMS_OFFSET 0x20
#define GRAPPLE_PARAMS_CMDLINE_OFFSET 0x70
#else
#define GRAPPLE_PEB_PARAMS_OFFSET 0x10
#define GRAPPLE_PARAMS_CMDLINE_OFFSET 0x40
#endif

static void* grapple_peb(void)
{
    void* peb;
#ifdef _WIN64
    __asm__ __volatile__("movq %%gs:0x60, %0" : "=r"(peb));
#else
    __asm__ __volatile__("movl %%fs:0x30, %0" : "=r"(peb));
#endif
    return peb;
}

static GRAPPLE_UNICODE_STRING* grapple_command_line(void)
{
    char* peb = (char*)grapple_peb();
    if (!peb) return NULL;
    char* params = *(char**)(peb + GRAPPLE_PEB_PARAMS_OFFSET);
    if (!params) return NULL;
    return (GRAPPLE_UNICODE_STRING*)(params + GRAPPLE_PARAMS_CMDLINE_OFFSET);
}

static void grapple_log(const wchar_t* message)
{
    wchar_t path[MAX_PATH];
    DWORD len = GetEnvironmentVariableW(L"LOCALAPPDATA", path, MAX_PATH);
    if (len == 0 || len >= MAX_PATH) return;

    wcscat_s(path, MAX_PATH, L"\\Grapple");
    CreateDirectoryW(path, NULL);
    wcscat_s(path, MAX_PATH, L"\\grapple.log");

    HANDLE file = CreateFileW(path, FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE,
                              NULL, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, NULL);
    if (file == INVALID_HANDLE_VALUE) return;

    char utf8[GRAPPLE_MAX];
    int written = WideCharToMultiByte(CP_UTF8, 0, message, -1, utf8, GRAPPLE_MAX, NULL, NULL);
    if (written > 1) {
        DWORD ignored = 0;
        WriteFile(file, "shim: ", 6, &ignored, NULL);
        WriteFile(file, utf8, (DWORD)(written - 1), &ignored, NULL);
        WriteFile(file, "\r\n", 2, &ignored, NULL);
    }
    CloseHandle(file);
}

static int grapple_enabled(void)
{
    wchar_t value[16];
    DWORD len = GetEnvironmentVariableW(L"GRAPPLE_ACTIVE", value, 16);
    return len == 0;
}

static int grapple_has_type_argument(void)
{
    const wchar_t* command = GetCommandLineW();
    return command != NULL && wcsstr(command, L"--type=") != NULL;
}

static int grapple_port_from_text(const wchar_t* text)
{
    if (!text) return 0;
    const wchar_t* marker = wcsstr(text, L"--remote-debugging-port=");
    if (!marker) return 0;
    marker += wcslen(L"--remote-debugging-port=");
    int port = 0;
    while (*marker >= L'0' && *marker <= L'9') {
        port = port * 10 + (*marker - L'0');
        marker++;
    }
    return port > 0 && port < 65536 ? port : 0;
}

static int grapple_pick_port(void)
{
    WSADATA data;
    if (WSAStartup(MAKEWORD(2, 2), &data) != 0) return 0;

    int port = 0;
    SOCKET socket_handle = socket(AF_INET, SOCK_STREAM, IPPROTO_TCP);
    if (socket_handle != INVALID_SOCKET) {
        struct sockaddr_in address;
        memset(&address, 0, sizeof(address));
        address.sin_family = AF_INET;
        address.sin_addr.s_addr = htonl(INADDR_LOOPBACK);
        address.sin_port = 0;
        if (bind(socket_handle, (struct sockaddr*)&address, sizeof(address)) == 0) {
            struct sockaddr_in bound;
            int length = sizeof(bound);
            if (getsockname(socket_handle, (struct sockaddr*)&bound, &length) == 0) {
                port = ntohs(bound.sin_port);
            }
        }
        closesocket(socket_handle);
    }
    // Keep Winsock loaded for the lifetime of the process.
    return port;
}

static wchar_t* g_command_line_w;
static char* g_command_line_a;

static LPCWSTR WINAPI grapple_get_command_line_w(void)
{
    return g_command_line_w ? g_command_line_w : L"";
}

static LPCSTR WINAPI grapple_get_command_line_a(void)
{
    return g_command_line_a ? g_command_line_a : "";
}

static void grapple_patch_iat(const char* name, void* replacement)
{
    BYTE* base = (BYTE*)GetModuleHandleW(NULL);
    if (!base) return;
    IMAGE_DOS_HEADER* dos = (IMAGE_DOS_HEADER*)base;
    IMAGE_NT_HEADERS* nt = (IMAGE_NT_HEADERS*)(base + dos->e_lfanew);
    IMAGE_DATA_DIRECTORY directory = nt->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_IMPORT];
    if (directory.VirtualAddress == 0) return;

    IMAGE_IMPORT_DESCRIPTOR* descriptor = (IMAGE_IMPORT_DESCRIPTOR*)(base + directory.VirtualAddress);
    for (; descriptor->Name != 0; descriptor++) {
        IMAGE_THUNK_DATA* names = (IMAGE_THUNK_DATA*)(base + (descriptor->OriginalFirstThunk
            ? descriptor->OriginalFirstThunk : descriptor->FirstThunk));
        IMAGE_THUNK_DATA* iat = (IMAGE_THUNK_DATA*)(base + descriptor->FirstThunk);
        for (; names->u1.AddressOfData != 0; names++, iat++) {
            if (names->u1.Ordinal & IMAGE_ORDINAL_FLAG) continue;
            IMAGE_IMPORT_BY_NAME* import = (IMAGE_IMPORT_BY_NAME*)(base + names->u1.AddressOfData);
            if (strcmp((const char*)import->Name, name) != 0) continue;
            DWORD old = 0;
            if (VirtualProtect(&iat->u1.Function, sizeof(iat->u1.Function), PAGE_READWRITE, &old)) {
                iat->u1.Function = (ULONG_PTR)replacement;
                DWORD ignored = 0;
                VirtualProtect(&iat->u1.Function, sizeof(iat->u1.Function), old, &ignored);
            }
        }
    }
}

static int grapple_patch_command_line(int port)
{
    GRAPPLE_UNICODE_STRING* command = grapple_command_line();
    if (!command || !command->Buffer) return port;

    int existing_port = grapple_port_from_text(command->Buffer);
    if (existing_port > 0) port = existing_port;

    wchar_t suffix[128];
    if (existing_port > 0) {
        if (wcsstr(command->Buffer, L"--remote-allow-origins")) return port;
        swprintf(suffix, 128, L" --remote-allow-origins=*");
    } else {
        swprintf(suffix, 128, L" --remote-debugging-port=%d --remote-allow-origins=*", port);
    }

    size_t original_length = wcslen(command->Buffer);
    size_t suffix_length = wcslen(suffix);
    size_t bytes = (original_length + suffix_length + 1) * sizeof(wchar_t);
    if (bytes > 0xFFFF) return port;

    wchar_t* copy = (wchar_t*)HeapAlloc(GetProcessHeap(), 0, bytes);
    if (!copy) return port;
    wcscpy(copy, command->Buffer);
    wcscat(copy, suffix);
    g_command_line_w = copy;

    int ansi_size = WideCharToMultiByte(CP_ACP, 0, copy, -1, NULL, 0, NULL, NULL);
    if (ansi_size > 0) {
        g_command_line_a = (char*)HeapAlloc(GetProcessHeap(), 0, (size_t)ansi_size);
        if (g_command_line_a) WideCharToMultiByte(CP_ACP, 0, copy, -1, g_command_line_a, ansi_size, NULL, NULL);
    }

    command->Buffer = copy;
    command->Length = (USHORT)((original_length + suffix_length) * sizeof(wchar_t));
    command->MaximumLength = (USHORT)bytes;

    // GetCommandLineW in kernel32 points at the PEB buffer but callers often
    // use the copy resolved in their import table. Patch both paths.
    grapple_patch_iat("GetCommandLineW", (void*)grapple_get_command_line_w);
    grapple_patch_iat("GetCommandLineA", (void*)grapple_get_command_line_a);
    return port;
}

static int grapple_set_webview_args(int port)
{
    wchar_t existing[4096];
    DWORD length = GetEnvironmentVariableW(L"WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS", existing, 4096);
    if (length >= 4096) length = 0;
    if (length == 0) existing[0] = 0;

    int existing_port = grapple_port_from_text(existing);
    if (existing_port > 0) port = existing_port;

    wchar_t merged[8192];
    wcscpy(merged, existing);
    if (!grapple_port_from_text(merged)) {
        wchar_t flag[48];
        swprintf(flag, 48, L" --remote-debugging-port=%d", port);
        wcscat(merged, flag);
    }
    if (!wcsstr(merged, L"--remote-allow-origins")) {
        wcscat(merged, L" --remote-allow-origins=*");
    }
    SetEnvironmentVariableW(L"WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS", merged);
    return port;
}

static void grapple_set_qt_args(int port)
{
    wchar_t port_text[16];
    swprintf(port_text, 16, L"%d", port);
    SetEnvironmentVariableW(L"QTWEBENGINE_REMOTE_DEBUGGING", port_text);

    wchar_t flags[4096];
    DWORD length = GetEnvironmentVariableW(L"QTWEBENGINE_CHROMIUM_FLAGS", flags, 4096);
    if (length >= 4096) length = 0;
    if (length == 0) flags[0] = 0;

    if (!wcsstr(flags, L"--remote-allow-origins")) {
        wcscat_s(flags, 4096, L" --remote-allow-origins=*");
    }
    SetEnvironmentVariableW(L"QTWEBENGINE_CHROMIUM_FLAGS", flags);
}

typedef struct _GRAPPLE_HOST_ARGS {
    wchar_t host[MAX_PATH];
    wchar_t slug[128];
    int port;
} GRAPPLE_HOST_ARGS;

static DWORD WINAPI grapple_host_thread(LPVOID parameter)
{
    GRAPPLE_HOST_ARGS* args = (GRAPPLE_HOST_ARGS*)parameter;
    if (!args) return 0;

    wchar_t command[GRAPPLE_MAX];
    swprintf(command, GRAPPLE_MAX, L"\"%ls\" --host \"%ls\" --port %d",
             args->host, args->slug, args->port);

    STARTUPINFOW startup;
    PROCESS_INFORMATION process;
    ZeroMemory(&startup, sizeof(startup));
    startup.cb = sizeof(startup);
    startup.dwFlags = STARTF_USESHOWWINDOW;
    startup.wShowWindow = SW_HIDE;
    ZeroMemory(&process, sizeof(process));

    if (CreateProcessW(args->host, command, NULL, NULL, FALSE, CREATE_NO_WINDOW,
                       NULL, NULL, &startup, &process)) {
        CloseHandle(process.hThread);
        CloseHandle(process.hProcess);
    } else {
        grapple_log(L"could not start the Grapple host");
    }

    HeapFree(GetProcessHeap(), 0, args);
    return 0;
}

static void grapple_get_shim_dir(HINSTANCE instance, wchar_t* dir, DWORD size)
{
    GetModuleFileNameW(instance, dir, size);
    wchar_t* slash = wcsrchr(dir, L'\\');
    if (slash) *slash = 0;
}

static int grapple_read_ini(const wchar_t* file, const wchar_t* key, wchar_t* value, DWORD size)
{
    return GetPrivateProfileStringW(L"shim", key, L"", value, size, file) > 0;
}

BOOL WINAPI DllMain(HINSTANCE instance, DWORD reason, LPVOID reserved)
{
    (void)reserved;

    if (reason != DLL_PROCESS_ATTACH) return TRUE;
    DisableThreadLibraryCalls(instance);

    // Renderer/GPU children use the same executable. The browser process has
    // already prepared the port and spawned the host.
    if (grapple_has_type_argument() || !grapple_enabled()) return TRUE;

    wchar_t dir[MAX_PATH];
    grapple_get_shim_dir(instance, dir, MAX_PATH);
    wchar_t ini[MAX_PATH];
    swprintf(ini, MAX_PATH, L"%ls\\grapple.shim.ini", dir);

    wchar_t host[MAX_PATH];
    wchar_t slug[128];
    wchar_t target[MAX_PATH];
    wchar_t kind[32];
    wchar_t enabled[16];

    if (!grapple_read_ini(ini, L"host", host, MAX_PATH)) { grapple_log(L"host key missing"); return TRUE; }
    if (!grapple_read_ini(ini, L"slug", slug, 128)) { grapple_log(L"slug key missing"); return TRUE; }
    if (!grapple_read_ini(ini, L"target", target, MAX_PATH)) { grapple_log(L"target key missing"); return TRUE; }
    grapple_read_ini(ini, L"type", kind, 32);
    grapple_read_ini(ini, L"enabled", enabled, 16);

    if (enabled[0] == L'0') return TRUE;
    if (GetFileAttributesW(host) == INVALID_FILE_ATTRIBUTES) { grapple_log(L"host missing"); return TRUE; }
    if (GetFileAttributesW(target) == INVALID_FILE_ATTRIBUTES) { grapple_log(L"target missing"); return TRUE; }

    wchar_t module[MAX_PATH];
    GetModuleFileNameW(NULL, module, MAX_PATH);
    if (_wcsicmp(module, target) != 0) return TRUE;

    int port = grapple_pick_port();
    if (port <= 0) {
        grapple_log(L"could not find a free debugging port");
        return TRUE;
    }

    wchar_t port_text[16];
    swprintf(port_text, 16, L"%d", port);
    SetEnvironmentVariableW(L"GRAPPLE_ACTIVE", L"1");
    SetEnvironmentVariableW(L"GRAPPLE_PORT", port_text);
    SetEnvironmentVariableW(L"GRAPPLE_SLUG", slug);

    if (_wcsicmp(kind, L"webview2") == 0) {
        port = grapple_set_webview_args(port);
    } else if (_wcsicmp(kind, L"qtwebengine") == 0) {
        grapple_set_qt_args(port);
    } else {
        port = grapple_patch_command_line(port);
    }

    GRAPPLE_HOST_ARGS* args = (GRAPPLE_HOST_ARGS*)HeapAlloc(GetProcessHeap(), HEAP_ZERO_MEMORY, sizeof(GRAPPLE_HOST_ARGS));
    if (args) {
        wcscpy_s(args->host, MAX_PATH, host);
        wcscpy_s(args->slug, 128, slug);
        args->port = port;
        if (!CreateThread(NULL, 0, grapple_host_thread, args, 0, NULL)) {
            HeapFree(GetProcessHeap(), 0, args);
        }
    }

    return TRUE;
}
