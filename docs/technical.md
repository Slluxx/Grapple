# Technical details

How Grapple detects engines, opens DevTools, launches the hidden host, and installs
its two attachment methods. See [App usage](usage.md) for settings and
troubleshooting, [Scripts and the page API](scripts.md) for scripting, and
[React and Vue helpers](frameworks.md) for framework access.

- [Engine detection](#engine-detection)
- [DevTools flags](#devtools-flags)
- [The hidden host](#the-hidden-host)
- [Launch hook (IFEO)](#launch-hook-ifeo)
- [DLL shim](#dll-shim)
- [Security and scope](#security-and-scope)
- [Known limits](#known-limits)
- [Build from source](#build-from-source)

---

## Engine detection

Grapple inspects the app folder and picks the engine automatically:

- **Electron** — an `app.asar` or Electron resources folder. The runtime folder may
  use any name, so every direct child folder is checked.
- **CEF / NW.js** — `libcef.dll`, `nw.dll`, or `package.nw`.
- **Qt WebEngine** — `Qt5WebEngineCore.dll` or `Qt6WebEngineCore.dll`.
- **WebView2** — `WebView2Loader.dll`, the managed WebView2 assembly, a filename
  containing `webview2`, or WebView2 names embedded in a single-file executable.
- Unknown apps fall back to WebView2 with an unverified warning.

Some folders contain both CEF and Qt WebEngine. GOG Galaxy, for example, uses Qt
WebEngine for its main window and CEF only for a separate notification renderer.
When both runtimes are present, Grapple reads the selected executable's PE import
table and uses the runtime that executable actually loads. Folder markers remain the
fallback for packed or unusual executables.

## DevTools flags

Every supported engine uses a local Chromium DevTools endpoint, but the switch is
passed differently:

| Engine | How the port is enabled |
| --- | --- |
| Electron, NW.js | `--remote-debugging-port=<port>` on the command line |
| CEF | `--remote-debugging-port=<port>`, `-upc_enable_dev_ui_tools`, with port 9222 as fallback |
| WebView2 | `WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS` and `--edge-webview-switches` |
| Qt WebEngine | `QTWEBENGINE_REMOTE_DEBUGGING` + `QTWEBENGINE_CHROMIUM_FLAGS` |

`--remote-allow-origins=*` is added where needed. If the app already specifies a
debugging port, Grapple reuses it instead of starting a host on the wrong port.

CEF normally accepts `--remote-debugging-port`. Grapple passes the Ubisoft dev-UI
switch too, and the host checks CEF's default port 9222 as a fallback, because a few
CEF apps build their own switch list and only open that fixed port. The fallback is
enabled only when 9222 was free before launch, so it cannot attach to another app.
Unknown switches are ignored by other CEF apps.

Some CEF wrappers (for example, NVIDIA App) store their switches in a per-user
JSON file instead of forwarding the command line. Grapple looks for the usual
`%LOCALAPPDATA%\<vendor>\<product>\overrides.json` layout, writes the `.Grapple`
sibling file for the renamed executable, and restores it when the app exits. The
switch prefix is inferred from existing entries (`nv-foo` becomes
`nv-remote-debugging-port`), so the same mechanism applies to other wrappers with
the same layout.

WebView2 normally reads `WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS`, but some hosts set
`AdditionalBrowserArguments` themselves and ignore the environment. Grapple also
appends an `--edge-webview-switches` value containing
`--remote-debugging-port=<port> --remote-allow-origins=*` to the launcher command
line. Existing switch values are preserved and extended, so both kinds of WebView2
hosts are covered.

## The hidden host

The host is a second mode of `Grapple.exe`:

```
Grapple.exe --host <app> --port <port> [--fallback-port <port>]
```

For Electron, WebView2, and Qt WebEngine it connects to
`http://127.0.0.1:<port>/json/version`, enables target discovery and auto-attach,
and injects the page runtime into every matching page and iframe.

CEF is handled differently. The host polls `/json/list` over HTTP and opens one
page WebSocket per matching target. This avoids CEF's startup trap: a browser-level
CDP client connected while the first window is being created can leave Steam or
Ubisoft Connect without a usable frame target. Page WebSockets do not have that
problem, and they avoid the "debugger paused on another tab" infobar Steam can show
when a browser-level target session is held open. Hidden CEF helper pages without a
title and CEF's `SharedJSContext` are skipped.

The host also handles hot reload, F12, page filters, state files, and reconnects if
the app replaces its window. A mutex keyed by app and port prevents duplicate hosts
when a launcher starts more than one browser-like process.

New profiles match `*://*` (any URL scheme, including `uplay://` and custom app
schemes) and `about:blank?*`. The latter is required because Steam's main CEF window
stays at `about:blank?createflags=...` even after its UI has loaded. Older profiles
with only `http://*`, `https://*`, and `file://*` are upgraded automatically.

External DevTools for CEF and Qt WebEngine go through a small local WebSocket relay.
It offers no WebSocket extensions, which makes the Chrome DevTools frontend work
with CEF's `permessage-deflate` negotiation. Electron and WebView2 use the regular
direct DevTools URL.

## Launch hook (IFEO)

The hook is installed under:

```
HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\<app>.exe
```

The existing `Debugger` value is saved and restored on removal. Windows starts the
tiny `Grapple.Hook.exe` before the app, and the hook starts the real app with the
DevTools flags and the hidden host.

Chromium helper processes can share the app's executable name. Wrapping those
helpers would break inherited IPC handles, so Grapple starts them from a hardlink:

- **Electron** — the main process and all helper processes use `<app>.Grapple.exe`.
  Newer Electron versions reject a renderer whose executable path does not match the
  main process, so redirecting only the helpers is not enough.
- **CEF** — the browser itself runs as `<app>.Grapple.exe`, so all sandboxed helpers
  inherit that name and bypass the hook. This is required because CEF's sandbox
  rejects helpers that were wrapped by the hook.
- **WebView2 / Qt WebEngine** — helper executables have different names and are not
  affected.

Hardlinks are the same file on disk, not copies. They are refreshed when the app
replaces its exe and removed when injection is uninstalled.

If a CEF folder is read-only, the hook creates a per-user mirror instead:

```
%LOCALAPPDATA%\Grapple\links\<app>\<version>\<exe folder>\<exe>.Grapple.exe
```

The mirror uses hardlinks for app files where possible and copies otherwise. It is
refreshed when the exe changes and removed with the hook.

CEF apps sometimes keep their web assets beside the exe folder rather than inside
it. If the exe folder has no index page but a sibling folder does, the mirror keeps
the whole app-root layout: the exe folder, the sibling web roots, and native
siblings such as DLLs, plugins, config, and data. That preserves the relative paths
the installed app already uses. This is a layout rule, not an app-name check: apps
with `www`, `ui`, or another asset folder work the same way.

Renaming the exe can hide a product config named after it (for example
`Resources\NVIDIA App.json`). The mirror exposes the same config as
`Resources\NVIDIA App.Grapple.json`, so URL, plugin, and dependency settings still
load. The renamed exe is started from the mirrored app root, matching the working
directory used by the normal shortcut.

## DLL shim

The shim is a proxy DLL placed beside the app:

```
<app folder>\version.dll        (or dwmapi.dll / winmm.dll)
<app folder>\version_orig.dll   (original Windows DLL)
<app folder>\grapple.shim.ini
```

The proxy forwards every original export. In `DllMain` it patches the command line
or environment, then starts the hidden host. The shim is x64-only; 32-bit apps use
the launch hook. Electron helper processes are skipped because they already inherit
the browser environment.

## Security and scope

- No app file is patched or replaced. The shim adds proxy DLLs; the launch hook may
  add one hardlink or use a per-user mirror.
- The debugging port listens on `127.0.0.1` only, and only while the app runs.
- Only the page/renderer side is injected, not the app's native main process.
- The app is never started twice by Grapple.
- Any local process can connect to the debugging port while the app runs. This is
  how CDP works.

---

## Known limits

- CEF apps must expose a DevTools port. Most accept the standard switch; wrappers
  that store switches in a per-user JSON file are handled when that file follows the
  usual `<vendor>\<product>` layout. Apps with a different configuration format may
  not be injectable.
- With the launch hook, a CEF browser runs as `<app>.Grapple.exe`. An app that derives
  its user-data folder or single-instance name from its executable file name can use
  a separate profile or allow a second instance. Use the DLL shim when that matters.
- Qt WebEngine support is experimental.
- Sciter, Flutter, Unity/Unreal, and other non-Chromium UI engines are not supported.
- Scripts use CommonJS-style `require`; native ES module `import` statements are not
  supported inside the injected script itself.
- The DLL shim is x64-only. On 32-bit apps, use the launch hook.
- Windows 10/11, x64.
- IFEO is machine-wide per executable name. Two apps with the same exe file name
  cannot use different Grapple hook settings at the same time.

---

## Build from source

Requires:

- **.NET 10 SDK**
- **Rust** (`rustc`)
- **MinGW-W64 GCC** (`gcc`)
- **Python 3**

Then run:

```powershell
.\build.ps1
```

The script builds the Rust launch hook, compiles the three proxy DLLs, embeds
everything into the .NET app, and publishes:

```
dist\Grapple.exe
```

The result is one self-contained exe (no .NET runtime needed on the target machine).
The page runtime is embedded from `Runtime\page-runtime.js`.
