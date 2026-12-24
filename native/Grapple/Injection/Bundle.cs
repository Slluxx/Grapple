using System.Reflection;
using System.Text.Json;
using Grapple.Core;
using Grapple.Model;

namespace Grapple.Injection;

public static class Bundle
{
    public const string Version = "1.1.0";

    private static readonly Lazy<string> Runtime = new(LoadRuntime, LazyThreadSafetyMode.ExecutionAndPublication);

    public static string Build(Profile profile, out List<string> scriptNames)
    {
        var all = profile.SafeMode ? new List<ScriptDefinition>() : ScriptCatalog.Load(profile);
        scriptNames = all
            .Where(script => script.Kind == "js" && script.Enabled)
            .Select(script => script.Key)
            .ToList();

        var scripts = all
            .Where(script => script.Kind == "js" && script.Enabled)
            .Select(script => new
            {
                path = script.Key,
                name = script.Name,
                code = script.Code,
                runAt = script.RunAt,
                order = script.Order,
                autoRun = script.AutoRun,
                match = script.Match,
                exclude = script.Exclude,
                requires = script.Requires,
            })
            .ToList();

        var styles = all
            .Where(script => script.Kind == "css" && script.Enabled)
            .Select(script => new
            {
                path = script.Key,
                name = script.Name,
                css = script.Code,
                match = script.Match,
                exclude = script.Exclude,
            })
            .ToList();

        var payload = new
        {
            version = Version,
            config = new
            {
                f12 = profile.F12,
                console = profile.Console,
                safeMode = profile.SafeMode,
                match = profile.Match.Count > 0 ? profile.Match : new List<string> { "*://*", "about:blank?*" },
                exclude = profile.Exclude,
            },
            scripts,
            styles,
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
