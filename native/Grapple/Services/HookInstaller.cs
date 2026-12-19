using System.Diagnostics;
using System.Text;
using Microsoft.Win32;
using Grapple.Core;
using Grapple.Model;

namespace Grapple.Services;

/// <summary>
/// The Windows launch hook (Image File Execution Options). One UAC prompt
/// installs a tiny hook exe in ProgramData; every launch of the app then gets
/// the DevTools port and a hidden host.
/// </summary>
public static class HookInstaller
{
    private const string IfeoRoot = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options";
    public const string MethodName = "ifeo";

    public static string KeyPath(Profile profile) => $@"{IfeoRoot}\{Path.GetFileName(profile.Exe)}";

    public static string? ReadDebugger(Profile profile)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(KeyPath(profile));
            return key?.GetValue("Debugger") as string;
        }
        catch
        {
            return null;
        }
    }

    public static bool IsOurValue(string? value) =>
        !string.IsNullOrWhiteSpace(value) &&
        value.Contains("Grapple.Hook.exe", StringComparison.OrdinalIgnoreCase);

    public static bool IsOurValueFor(string? value, string slug) =>
        IsOurValue(value) &&
        (value!.Contains($"--app \"{slug}\"", StringComparison.OrdinalIgnoreCase) ||
         value.Contains($"--app {slug}", StringComparison.OrdinalIgnoreCase));

    public static bool HasForeignDebugger(Profile profile)
    {
        var value = ReadDebugger(profile);
        return !string.IsNullOrWhiteSpace(value) && !IsOurValue(value);
    }

    public static bool IsInstalled(Profile profile) =>
        string.Equals(profile.Method, MethodName, StringComparison.OrdinalIgnoreCase) &&
        File.Exists(Paths.HookExePath) &&
        File.Exists(Paths.HookIniPath(profile.Name)) &&
        IsOurValueFor(ReadDebugger(profile), profile.Name);

    public static string HookIniText(Profile profile)
    {
        var install = profile.InstallDir ?? Path.GetDirectoryName(profile.Exe) ?? "";
        var enabled = profile.Disabled ? "0" : "1";
        var overrides = string.IsNullOrWhiteSpace(profile.OverridesFile)
            ? ""
            : $"overrides={profile.OverridesFile}\r\n";
        // Some CEF builds ignore --remote-debugging-port and only open their
        // vendor DevTools UI. The switch is harmless to other CEF versions.
        var vendor = string.Equals(profile.Type, "cef", StringComparison.OrdinalIgnoreCase)
            ? "vendor=upc\r\n"
            : "";
        return
            $"[hook]\r\n" +
            $"host={Paths.Executable}\r\n" +
            $"slug={profile.Name}\r\n" +
            $"target={profile.Exe}\r\n" +
            $"install={install}\r\n" +
            $"type={profile.Type}\r\n" +
            $"enabled={enabled}\r\n" +
            vendor +
            overrides;
    }

    public static void WriteIni(Profile profile)
    {
        Directory.CreateDirectory(Paths.ProfileDir(profile.Name));
        File.WriteAllText(Paths.HookIniPath(profile.Name), HookIniText(profile), new UTF8Encoding(false));
    }

    public static void DeleteIni(Profile profile)
    {
        try
        {
            var path = Paths.HookIniPath(profile.Name);
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // ignore
        }
    }

    /// <summary>Install with one UAC prompt. The caller should persist the profile afterwards.</summary>
    public static void Install(Profile profile)
    {
        var current = ReadDebugger(profile);
        if (!IsOurValue(current))
            profile.PreviousDebugger = string.IsNullOrWhiteSpace(current) ? null : current;

        var oldMethod = profile.Method;
        var oldDisabled = profile.Disabled;
        profile.Method = MethodName;
        profile.Disabled = false;
        WriteIni(profile);
        ProfileStore.Save(profile);

        try
        {
            var code = Elevated.Run($"--install-hook \"{profile.Name}\"");
            if (code != 0)
                throw new InvalidOperationException("The hook installer did not finish successfully.");

            profile.Method = MethodName;
            profile.Disabled = false;
            WriteIni(profile);
            ProfileStore.Save(profile);
            AppLog.Info($"installed launch hook for {profile.Name}");
        }
        catch
        {
            profile.Method = oldMethod;
            profile.Disabled = oldDisabled;
            ProfileStore.Save(profile);
            throw;
        }
    }

    /// <summary>Runs elevated: copy the hook, write the IFEO value and the per-user ini.</summary>
    public static int InstallFromElevated(string slug)
    {
        var profile = ProfileStore.Find(slug);
        if (profile is null) return 2;

        try
        {
            Directory.CreateDirectory(Paths.ProgramDataDir);
            Artifacts.Extract("Grapple.Hook.exe", Paths.HookExePath);
            GrantUsersRead(Paths.ProgramDataDir);

            var current = ReadDebugger(profile);
            if (!IsOurValue(current) && !string.IsNullOrWhiteSpace(current))
                profile.PreviousDebugger = current;

            using var key = Registry.LocalMachine.CreateSubKey(KeyPath(profile), writable: true)
                            ?? throw new InvalidOperationException("Could not open the launch hook registry key.");
            key.SetValue("Debugger", $"\"{Paths.HookExePath}\" --app \"{profile.Name}\"", RegistryValueKind.String);

            profile.Method = MethodName;
            profile.Disabled = false;
            WriteIni(profile);
            ProfileStore.Save(profile);
            AppLog.Info($"elevated: wrote launch hook for {profile.Name}");
            return 0;
        }
        catch (Exception ex)
        {
            AppLog.Error($"elevated hook install failed: {ex}");
            MessageBox.Show(ex.Message, "Grapple — install launch hook",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    public static void Uninstall(Profile profile)
    {
        var code = Elevated.Run($"--uninstall-hook \"{profile.Name}\"");
        if (code != 0)
            throw new InvalidOperationException("The hook uninstaller did not finish successfully.");

        profile.Method = null;
        profile.Disabled = false;
        profile.PreviousDebugger = null;
        DeleteIni(profile);
        CleanupInnerCopies(profile);
        ProfileStore.Save(profile);
        AppLog.Info($"removed launch hook for {profile.Name}");
    }

    private static void CleanupInnerCopies(Profile profile)
    {
        var install = profile.InstallDir ?? Path.GetDirectoryName(profile.Exe);
        if (string.IsNullOrWhiteSpace(install)) return;

        var name = Path.GetFileNameWithoutExtension(profile.Exe) + ".Grapple.exe";
        var folders = new List<string> { install };
        try
        {
            folders.AddRange(Directory.GetDirectories(install));
        }
        catch
        {
            // ignore
        }

        foreach (var folder in folders)
        {
            try
            {
                var copy = Path.Combine(folder, name);
                if (File.Exists(copy)) File.Delete(copy);
            }
            catch
            {
                // The app may still be running; the next uninstall can clean it.
            }
        }

        // CEF apps in read-only folders use a per-user hardlink mirror.
        try
        {
            var links = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Grapple", "links", profile.Name);
            if (Directory.Exists(links)) Directory.Delete(links, recursive: true);
        }
        catch
        {
            // The app may still be running; the next uninstall can clean it.
        }
    }

    /// <summary>Runs elevated: restore the previous Debugger value or remove ours.</summary>
    public static int UninstallFromElevated(string slug)
    {
        var profile = ProfileStore.Find(slug);
        if (profile is null) return 2;

        try
        {
            var current = ReadDebugger(profile);
            if (IsOurValue(current))
            {
                using var key = Registry.LocalMachine.OpenSubKey(KeyPath(profile), writable: true);
                if (key is not null)
                {
                    if (!string.IsNullOrWhiteSpace(profile.PreviousDebugger))
                        key.SetValue("Debugger", profile.PreviousDebugger, RegistryValueKind.String);
                    else
                        key.DeleteValue("Debugger", throwOnMissingValue: false);
                }
            }

            profile.Method = null;
            profile.Disabled = false;
            profile.PreviousDebugger = null;
            DeleteIni(profile);
            CleanupInnerCopies(profile);
            ProfileStore.Save(profile);
            AppLog.Info($"elevated: removed launch hook for {profile.Name}");
            return 0;
        }
        catch (Exception ex)
        {
            AppLog.Error($"elevated hook uninstall failed: {ex}");
            MessageBox.Show(ex.Message, "Grapple — remove launch hook",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    public static void SetEnabled(Profile profile, bool enabled)
    {
        profile.Disabled = !enabled;
        if (string.Equals(profile.Method, MethodName, StringComparison.OrdinalIgnoreCase))
            WriteIni(profile);
        ProfileStore.Save(profile);
    }

    public static void RefreshIni(Profile profile)
    {
        if (string.Equals(profile.Method, MethodName, StringComparison.OrdinalIgnoreCase))
            WriteIni(profile);
    }

    private static void GrantUsersRead(string directory)
    {
        try
        {
            var info = new ProcessStartInfo
            {
                FileName = "icacls.exe",
                Arguments = $"\"{directory}\" /grant *S-1-5-32-545:(OI)(CI)RX /Q",
                CreateNoWindow = true,
                UseShellExecute = false,
                WindowStyle = ProcessWindowStyle.Hidden,
            };
            using var process = Process.Start(info);
            process?.WaitForExit(4000);
        }
        catch
        {
            // The inherited ProgramData ACL is usually enough.
        }
    }
}
