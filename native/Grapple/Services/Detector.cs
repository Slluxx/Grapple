using System.Diagnostics;
using Grapple.Model;

namespace Grapple.Services;

/// <summary>Figures out whether an .exe is Electron or a WebView2/Tauri app.</summary>
public static class Detector
{
    public static DetectedApp Detect(string exePath)
    {
        var exe = Path.GetFullPath(exePath);
        if (!File.Exists(exe)) throw new FileNotFoundException("Executable not found", exe);
        if (!exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Expected an .exe file.");

        var exeDir = Path.GetDirectoryName(exe)!;
        var info = FileVersionInfo.GetVersionInfo(exe);
        var displayName = FirstNonEmpty(info.ProductName, info.FileDescription, Path.GetFileNameWithoutExtension(exe));

        var electron = FindElectron(exeDir);
        var type = electron is null ? "webview2" : "electron";
        var match = type == "electron"
            ? new List<string> { "http://*", "https://*", "file://*" }
            : new List<string> { "http://tauri.localhost/*", "https://tauri.localhost/*" };

        // Modrinth opens its ad and nag in a WebView2 wrapper URL. Injecting
        // there lets the user's script close the native overlay instead of
        // merely hiding an element that still eats clicks.
        if (type == "webview2" &&
            displayName.Contains("Modrinth", StringComparison.OrdinalIgnoreCase))
            match.Add("https://modrinth.com/wrapper/*");

        return new DetectedApp
        {
            Exe = exe,
            DisplayName = displayName,
            Type = type,
            InstallDir = exeDir,
            AppRoot = electron?.AppRoot,
            Match = match,
        };
    }

    private static (string AppRoot, string ResourcesDir)? FindElectron(string exeDir)
    {
        var candidates = new List<(string AppRoot, DateTime Time)>();

        void Push(string dir)
        {
            var resources = Path.Combine(dir, "resources");
            if (File.Exists(Path.Combine(resources, "app.asar")) ||
                (Directory.Exists(Path.Combine(resources, "app")) &&
                 File.Exists(Path.Combine(resources, "app", "package.json"))))
            {
                DateTime time;
                try { time = Directory.GetLastWriteTimeUtc(dir); } catch { time = DateTime.MinValue; }
                candidates.Add((dir, time));
            }
        }

        Push(exeDir);

        try
        {
            foreach (var dir in Directory.GetDirectories(exeDir))
            {
                var name = Path.GetFileName(dir);
                if (name.StartsWith("app-", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("current", StringComparison.OrdinalIgnoreCase) ||
                    (name.Length > 2 && char.IsDigit(name[0]) && name.Contains('.')))
                {
                    Push(dir);
                }
            }
        }
        catch
        {
            // ignore
        }

        if (candidates.Count == 0)
        {
            var parent = Directory.GetParent(exeDir)?.FullName;
            if (parent is not null) Push(parent);
        }

        if (candidates.Count == 0) return null;
        candidates.Sort((a, b) => b.Time.CompareTo(a.Time));
        var best = candidates[0].AppRoot;
        return (best, Path.Combine(best, "resources"));
    }

    private static string FirstNonEmpty(params string?[] values)
    {
        foreach (var value in values)
        {
            if (!string.IsNullOrWhiteSpace(value)) return value!.Trim();
        }
        return "App";
    }
}
