using System.Text.RegularExpressions;

namespace Grapple.Core;

/// <summary>Every path Grapple uses. Profiles, logs, and scripts stay in LocalAppData; the hook lives in ProgramData.</summary>
public static class Paths
{
    public static string DataDir => Ensure(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Grapple"));

    public static string AppsDir => Ensure(Path.Combine(DataDir, "apps"));

    public static string GlobalLog => Path.Combine(DataDir, "grapple.log");

    public static string ProfileDir(string slug) => Path.Combine(AppsDir, slug);

    public static string ConfigPath(string slug) => Path.Combine(ProfileDir(slug), "config.json");

    public static string StatePath(string slug) => Path.Combine(ProfileDir(slug), "state.json");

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
