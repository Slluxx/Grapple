using System.Reflection;
using System.Text.Json;
using Grapple.Core;
using Grapple.Model;

namespace Grapple.Injection;

public static class Bundle
{
    public const string Version = "1.0.0";

    private static readonly Lazy<string> Runtime = new(LoadRuntime, LazyThreadSafetyMode.ExecutionAndPublication);

    public sealed record ScriptFile(string Name, string Code);

    public static List<ScriptFile> LoadScripts(Profile profile)
    {
        var dir = profile.ResolvedScriptsDir;
        var scripts = new List<ScriptFile>();
        if (!Directory.Exists(dir)) return scripts;

        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(dir)
                .Where(f => f.EndsWith(".js", StringComparison.OrdinalIgnoreCase) ||
                            f.EndsWith(".cjs", StringComparison.OrdinalIgnoreCase) ||
                            f.EndsWith(".mjs", StringComparison.OrdinalIgnoreCase))
                .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch
        {
            return scripts;
        }

        foreach (var file in files)
        {
            try
            {
                scripts.Add(new ScriptFile(Path.GetFileName(file), File.ReadAllText(file)));
            }
            catch
            {
                // ignore unreadable file
            }
        }

        return scripts;
    }

    public static string Build(Profile profile, out List<string> scriptNames)
    {
        var scripts = LoadScripts(profile);
        scriptNames = scripts.Select(s => s.Name).ToList();

        var payload = new
        {
            version = Version,
            config = new
            {
                f12 = profile.F12,
                console = profile.Console,
                match = profile.Match.Count > 0 ? profile.Match : new List<string> { "http://*", "https://*", "file://*" },
                exclude = profile.Exclude,
            },
            scripts = scripts.Select(s => new { name = s.Name, code = s.Code }).ToList(),
        };

        var json = JsonSerializer.Serialize(payload, Json.Options);
        return $"/* Grapple {Version} - {profile.Name} */\n" +
               Runtime.Value +
               "\n;window.__grappleBootstrap(" + json + ");\n";
    }

    private static string LoadRuntime()
    {
        var assembly = Assembly.GetExecutingAssembly();
        using var stream = assembly.GetManifestResourceStream("Grapple.page-runtime.js")
                           ?? throw new InvalidOperationException("page-runtime.js resource missing");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Replace("__GRAPPLE_VERSION__", Version);
    }
}
