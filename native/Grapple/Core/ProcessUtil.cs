using System.Diagnostics;

namespace Grapple.Core;

public static class ProcessUtil
{
    public static string ExeName(string exePath) => Path.GetFileNameWithoutExtension(exePath);

    /// <summary>All processes that belong to this app (same name and same install folder).</summary>
    public static List<Process> FindAppProcesses(string exePath)
    {
        var result = new List<Process>();
        var name = ExeName(exePath);
        if (string.IsNullOrEmpty(name)) return result;

        var expected = Path.GetFullPath(exePath);
        var installDir = Path.GetDirectoryName(expected) ?? "";
        var appRoot = Directory.GetParent(installDir)?.FullName ?? "";
        var linksRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Grapple", "links");

        // The launch hook can run an Electron app from a hardlink with a
        // different name (for example Discord.Grapple.exe) so Chromium's
        // helper processes bypass the hook. CEF apps in read-only folders run
        // from a per-user mirror under %LOCALAPPDATA%\Grapple\links. Match the
        // name prefix and verify the path below; a plain GetProcessesByName
        // call would miss both.
        foreach (var process in Process.GetProcesses())
        {
            try
            {
                var processName = process.ProcessName;
                if (!processName.Equals(name, StringComparison.OrdinalIgnoreCase) &&
                    !processName.StartsWith(name + ".", StringComparison.OrdinalIgnoreCase))
                {
                    process.Dispose();
                    continue;
                }

                var file = process.MainModule?.FileName;
                if (string.IsNullOrEmpty(file))
                {
                    result.Add(process);
                    continue;
                }

                var full = Path.GetFullPath(file);
                if (string.Equals(full, expected, StringComparison.OrdinalIgnoreCase) ||
                    full.StartsWith(installDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                    (!string.IsNullOrEmpty(appRoot) && full.StartsWith(appRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) ||
                    full.StartsWith(linksRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                {
                    result.Add(process);
                }
                else
                {
                    process.Dispose();
                }
            }
            catch
            {
                result.Add(process);
            }
        }

        return result;
    }

    public static bool IsRunning(string exePath)
    {
        var list = FindAppProcesses(exePath);
        try
        {
            return list.Count > 0;
        }
        finally
        {
            foreach (var process in list) process.Dispose();
        }
    }

    public static int? Pid(string exePath)
    {
        var list = FindAppProcesses(exePath);
        try
        {
            return list.Count == 0 ? null : list[0].Id;
        }
        finally
        {
            foreach (var p in list) p.Dispose();
        }
    }

    public static void KillTree(int pid)
    {
        try
        {
            using var taskkill = Process.Start(new ProcessStartInfo
            {
                FileName = "taskkill.exe",
                Arguments = $"/PID {pid} /T /F",
                CreateNoWindow = true,
                UseShellExecute = false,
                WindowStyle = ProcessWindowStyle.Hidden,
            });
            taskkill?.WaitForExit(5000);
        }
        catch
        {
            try
            {
                Process.GetProcessById(pid).Kill(entireProcessTree: true);
            }
            catch
            {
                // ignore
            }
        }
    }

    public static void KillApp(string exePath)
    {
        var processes = FindAppProcesses(exePath);
        foreach (var process in processes)
        {
            try
            {
                var id = process.Id;
                process.Dispose();
                KillTree(id);
            }
            catch
            {
                // ignore
            }
        }
    }
}
