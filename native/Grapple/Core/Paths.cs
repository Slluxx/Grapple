using System.Text.RegularExpressions;

namespace Grapple.Core;

/// <summary>Every path Grapple uses. Profiles, logs, and scripts stay in LocalAppData; the hook lives in ProgramData.</summary>
public static class Paths
{
    private static string? _dataDir;
    private const string MarkerName = "Grapple.data";

    /// <summary>
    /// Redirect all per-user data. Used by --data-dir and --portable. Call
    /// before touching any path property. When <paramref name="persist"/> is
    /// true, a tiny marker is written next to Grapple.exe so the hidden host
    /// (started by the launch hook or shim) finds the same folder.
    /// </summary>
    public static void UseDataDir(string dir, bool persist = false)
    {
        _dataDir = Path.GetFullPath(dir);
        Directory.CreateDirectory(_dataDir);
        if (!persist) return;
        try
        {
            File.WriteAllText(MarkerPath, _dataDir);
        }
        catch
        {
            // A read-only install can still use an explicit --data-dir.
        }
    }

    private static string? ExecutableDir
    {
        get
        {
            try
            {
                return Path.GetDirectoryName(Executable);
            }
            catch
            {
                return null;
            }
        }
    }

    private static string MarkerPath =>
        Path.Combine(ExecutableDir ?? Environment.CurrentDirectory, MarkerName);

    private static string ResolveDataDir()
    {
        if (!string.IsNullOrWhiteSpace(_dataDir)) return _dataDir!;

        var environment = Environment.GetEnvironmentVariable("GRAPPLE_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(environment))
        {
            try { return Path.GetFullPath(environment); }
            catch { /* fall through */ }
        }

        try
        {
            if (File.Exists(MarkerPath))
            {
                var marker = File.ReadAllText(MarkerPath).Trim();
                if (marker.Length > 0)
                {
                    var baseDir = ExecutableDir ?? Environment.CurrentDirectory;
                    return Path.GetFullPath(Path.IsPathRooted(marker) ? marker : Path.Combine(baseDir, marker));
                }
            }
        }
        catch
        {
            // fall through to the default
        }

        var portable = Path.Combine(ExecutableDir ?? Environment.CurrentDirectory, "GrappleData");
        if (Directory.Exists(portable)) return portable;

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Grapple");
    }

    public static string DataDir => Ensure(ResolveDataDir());

    public static string AppsDir => Ensure(Path.Combine(DataDir, "apps"));

    public static string GlobalLog => Path.Combine(DataDir, "grapple.log");

    public static string TemplatesDir => Ensure(Path.Combine(DataDir, "templates"));

    public static string ProfileDir(string slug) => Path.Combine(AppsDir, slug);

    public static string ConfigPath(string slug) => Path.Combine(ProfileDir(slug), "config.json");

    public static string StatePath(string slug) => Path.Combine(ProfileDir(slug), "state.json");

    public static string CommandPath(string slug) => Path.Combine(ProfileDir(slug), "command.json");

    public static string StoragePath(string slug) => Path.Combine(ProfileDir(slug), "storage.json");

    public static string LogPath(string slug) => Path.Combine(ProfileDir(slug), "grapple.log");

    /// <summary>All default scripts live here, separate from the profile data.</summary>
    public static string ScriptsRoot => Ensure(Path.Combine(DataDir, "scripts"));

    public static string DefaultScriptsDir(string slug) => Path.Combine(ScriptsRoot, slug);

    /// <summary>Old LocalAppData fallback, kept for migration.</summary>
    public static string LegacyLocalScriptsDir(string slug) => Path.Combine(ProfileDir(slug), "scripts");

    /// <summary>Machine-wide folder for the tiny launch hook (written with one UAC prompt).</summary>
    public static string ProgramDataDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Grapple");

    public static string HookExePath => Path.Combine(ProgramDataDir, "Grapple.Hook.exe");

    public static string HookIniPath(string slug) => Path.Combine(ProfileDir(slug), "hook.ini");

    public const string ShimIniName = "grapple.shim.ini";

    public const string ShimOrigSuffix = "_orig.dll";

    /// <summary>The running Grapple.exe (works in single-file publish too).</summary>
    public static string Executable =>
        Environment.ProcessPath ?? Application.ExecutablePath;

    public static string Ensure(string dir)
    {
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static string Slugify(string input)
    {
        var lower = (input ?? "").ToLowerInvariant().Trim();
        lower = Regex.Replace(lower, @"[^a-z0-9]+", "-");
        lower = lower.Trim('-');
        lower = Regex.Replace(lower, "-{2,}", "-");
        return string.IsNullOrEmpty(lower) ? "app" : lower;
    }

    public static string Shorten(string text, int max)
    {
        if (string.IsNullOrEmpty(text) || text.Length <= max) return text ?? "";
        return "…" + text[^Math.Max(1, max - 1)..];
    }
}
