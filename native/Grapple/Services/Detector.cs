using System.Diagnostics;
using System.Text;
using Grapple.Model;

namespace Grapple.Services;

/// <summary>
/// Figures out which UI engine an .exe uses so the hook and shim can pass the
/// right DevTools flags. Electron is found by its resources folder, CEF and Qt
/// WebEngine by their runtime DLLs, and WebView2 by its loader files or the
/// WebView2 names embedded in a single-file executable.
/// </summary>
public static class Detector
{
    private static readonly string[] WebView2Markers =
    {
        "WebView2", "webview2", "WEBVIEW2",
    };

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
        var (type, verified) = electron is not null
            ? (AppTypes.Electron, true)
            : DetectEngine(exe, exeDir);

        return new DetectedApp
        {
            Exe = exe,
            DisplayName = displayName,
            Type = type,
            Verified = verified,
            InstallDir = exeDir,
            AppRoot = electron?.AppRoot,
            OverridesFile = FindOverridesFile(exe),
            Match = new List<string> { "*://*", "about:blank?*" },
        };
    }

    /// <summary>
    /// Finds a per-user JSON switch file used by custom CEF wrappers. Many
    /// wrappers keep their profile in LocalAppData\Vendor\Product and mirror it
    /// as Product.Grapple when the executable name changes. This is a layout
    /// search, not an app-name special case.
    /// </summary>
    private static string? FindOverridesFile(string exe)
    {
        var stem = Path.GetFileNameWithoutExtension(exe);
        if (string.IsNullOrWhiteSpace(stem)) return null;

        var roots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        };

        foreach (var root in roots.Where(Directory.Exists))
        {
            if (FindProfileOverride(root, stem, nested: false) is { } direct)
                return direct;

            IEnumerable<string> vendors;
            try { vendors = Directory.EnumerateDirectories(root); }
            catch { continue; }

            foreach (var vendor in vendors)
            {
                if (FindProfileOverride(vendor, stem, nested: true) is { } found)
                    return found;
            }
        }

        return null;
    }

    private static string? FindProfileOverride(string parent, string stem, bool nested)
    {
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(parent))
            {
                var name = Path.GetFileName(dir);
                if (!name.Equals(stem, StringComparison.OrdinalIgnoreCase) &&
                    !name.Equals(stem + ".Grapple", StringComparison.OrdinalIgnoreCase))
                    continue;

                var normal = Path.Combine(parent, stem, "overrides.json");
                var grapple = Path.Combine(parent, stem + ".Grapple", "overrides.json");
                if (name.Equals(stem + ".Grapple", StringComparison.OrdinalIgnoreCase) &&
                    File.Exists(Path.Combine(dir, "overrides.json")))
                    return grapple;
                if (File.Exists(normal) || File.Exists(grapple))
                    return grapple;
            }
        }
        catch
        {
            // ignore inaccessible profile folders
        }

        // When called with the app-data root, also check direct profiles.
        if (!nested)
        {
            var normal = Path.Combine(parent, stem, "overrides.json");
            var grapple = Path.Combine(parent, stem + ".Grapple", "overrides.json");
            if (File.Exists(normal) || File.Exists(grapple)) return grapple;
        }
        return null;
    }

    private static (string Type, bool Verified) DetectEngine(string exe, string exeDir)
    {
        // A folder can contain both runtimes: GOG Galaxy uses Qt WebEngine for
        // its main window and CEF only for the separate notification renderer.
        // The target executable's import table tells us which runtime that
        // process actually loads. Fall back to the DLL layout when the import
        // names are not readable.
        List<string>? imports = null;
        try { imports = PeFile.Read(exe).Imports; } catch { /* packed or unusual PE */ }
        var qtReference = imports?.Contains("qt6webenginecore.dll") == true ||
                          imports?.Contains("qt5webenginecore.dll") == true;
        var cefReference = imports?.Contains("libcef.dll") == true;
        if (qtReference && !cefReference) return (AppTypes.QtWebEngine, true);
        if (cefReference && !qtReference) return (AppTypes.Cef, true);

        // Electron apps never ship libcef.dll or nw.dll. Both use the same
        // Chromium command-line switches as Electron.
        if (HasFile(exeDir, "libcef.dll", 1) ||
            HasFile(exeDir, "nw.dll", 1) ||
            File.Exists(Path.Combine(exeDir, "package.nw")))
            return (AppTypes.Cef, true);

        // Qt WebEngine uses its own environment variables, not a DevTools flag.
        if (HasFile(exeDir, "Qt6WebEngineCore.dll", 2) ||
            HasFile(exeDir, "Qt5WebEngineCore.dll", 2))
            return (AppTypes.QtWebEngine, true);

        if (HasWebView2Evidence(exe, exeDir))
            return (AppTypes.WebView2, true);

        // Unknown apps are usually WebView2-based. The old default still gives
        // them a chance; the UI warns because the engine could not be verified.
        return (AppTypes.WebView2, false);
    }

    private static bool HasWebView2Evidence(string exe, string exeDir)
    {
        if (HasFile(exeDir, "WebView2Loader.dll", 2) ||
            HasFile(exeDir, "Microsoft.Web.WebView2.Core.dll", 2))
            return true;

        // Some apps rename the native loader or keep only the managed WPF /
        // WinForms assembly next to the exe.
        if (AnyFileNameContains(exeDir, "webview2", 2)) return true;

        // Single-file publishes hide the loader inside the executable. The
        // WebView2 assembly and error type names are still embedded as strings.
        try
        {
            var length = new FileInfo(exe).Length;
            if (length > 512L * 1024 * 1024) return false;
            var data = File.ReadAllBytes(exe);
            foreach (var marker in WebView2Markers)
            {
                if (ContainsBytes(data, Encoding.ASCII.GetBytes(marker)) ||
                    ContainsBytes(data, Encoding.Unicode.GetBytes(marker)))
                    return true;
            }
        }
        catch
        {
            // Unreadable file: fall through to the unverified default.
        }

        return false;
    }

    private static bool ContainsBytes(byte[] data, byte[] needle) =>
        needle.Length > 0 && data.AsSpan().IndexOf(needle) >= 0;

    /// <summary>Looks for a file in the exe folder and up to <paramref name="depth"/> subfolders.</summary>
    private static bool HasFile(string dir, string fileName, int depth)
    {
        try
        {
            if (Directory.EnumerateFiles(dir)
                .Any(path => string.Equals(Path.GetFileName(path), fileName, StringComparison.OrdinalIgnoreCase)))
                return true;
        }
        catch
        {
            return false;
        }

        if (depth <= 0) return false;

        try
        {
            foreach (var sub in Directory.EnumerateDirectories(dir))
            {
                if (HasFile(sub, fileName, depth - 1)) return true;
            }
        }
        catch
        {
            // ignore inaccessible folders
        }

        return false;
    }

    private static bool AnyFileNameContains(string dir, string fragment, int depth)
    {
        try
        {
            if (Directory.EnumerateFiles(dir)
                .Any(path => Path.GetFileName(path).Contains(fragment, StringComparison.OrdinalIgnoreCase)))
                return true;
        }
        catch
        {
            return false;
        }

        if (depth <= 0) return false;

        try
        {
            foreach (var sub in Directory.EnumerateDirectories(dir))
            {
                if (AnyFileNameContains(sub, fragment, depth - 1)) return true;
            }
        }
        catch
        {
            // ignore inaccessible folders
        }

        return false;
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
            // Electron does not require version folders to follow a particular
            // naming scheme. VS Code, for example, keeps its runtime in a
            // hashed folder next to the launcher. Check every direct child and
            // let the resources marker decide.
            foreach (var dir in Directory.GetDirectories(exeDir))
                Push(dir);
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
