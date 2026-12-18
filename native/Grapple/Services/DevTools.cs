using System.Diagnostics;
using System.Text.Json;
using Grapple.Core;
using Grapple.Model;

namespace Grapple.Services;

public static class DevTools
{
    public static void Open(Profile profile, int port, string? targetId = null)
    {
        try
        {
            var target = string.IsNullOrEmpty(targetId) ? PickTarget(profile, port) : targetId;
            if (string.IsNullOrEmpty(target)) return;

            var ws = $"127.0.0.1:{port}/devtools/page/{target}";
            var url = $"http://127.0.0.1:{port}/devtools/inspector.html?ws={Uri.EscapeDataString(ws)}";
            OpenUrl(url);
        }
        catch
        {
            // ignore
        }
    }

    public static string? PickTarget(Profile profile, int port)
    {
        var list = Ports.Targets(port);
        if (list is not { } targets || targets.ValueKind != JsonValueKind.Array) return null;

        string? fallback = null;
        foreach (var target in targets.EnumerateArray())
        {
            var type = target.TryGetProperty("type", out var typeElement) ? typeElement.GetString() : null;
            if (!string.Equals(type, "page", StringComparison.OrdinalIgnoreCase)) continue;

            var url = target.TryGetProperty("url", out var urlElement) ? urlElement.GetString() ?? "" : "";
            var id = target.TryGetProperty("id", out var idElement) ? idElement.GetString() : null;
            if (string.IsNullOrEmpty(id)) continue;

            if (url.StartsWith("devtools://", StringComparison.OrdinalIgnoreCase)) continue;
            fallback ??= id;

            if (profile.Match.Count == 0 || Matches(url, profile.Match))
            {
                if (url.StartsWith("http", StringComparison.OrdinalIgnoreCase) ||
                    url.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
                {
                    return id;
                }
            }
        }

        return fallback;
    }

    private static bool Matches(string url, IEnumerable<string> patterns)
    {
        foreach (var pattern in patterns)
        {
            if (string.IsNullOrEmpty(pattern)) continue;
            var regex = "^" + System.Text.RegularExpressions.Regex.Escape(pattern)
                .Replace("\\*", ".*")
                .Replace("\\?", ".") + "$";
            try
            {
                if (System.Text.RegularExpressions.Regex.IsMatch(url, regex,
                        System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                    return true;
            }
            catch
            {
                // ignore bad pattern
            }
        }
        return false;
    }

    public static void OpenUrl(string url)
    {
        var browser = FindBrowser();
        if (browser is not null)
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = browser,
                    Arguments = $"--app=\"{url}\"",
                    UseShellExecute = false,
                });
                return;
            }
            catch
            {
                // fall back to the default browser
            }
        }

        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch
        {
            // give up silently
        }
    }

    private static string? FindBrowser()
    {
        var candidates = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                "Microsoft", "Edge", "Application", "msedge.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "Microsoft", "Edge", "Application", "msedge.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                "Google", "Chrome", "Application", "chrome.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "Google", "Chrome", "Application", "chrome.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Google", "Chrome", "Application", "chrome.exe"),
        };

        return candidates.FirstOrDefault(File.Exists);
    }
}
