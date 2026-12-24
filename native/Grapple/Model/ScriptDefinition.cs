namespace Grapple.Model;

/// <summary>
/// A script or stylesheet discovered in an app's scripts folder. The header
/// parser deliberately accepts plain files too, so dropping a .js file into
/// the folder still works without any metadata.
/// </summary>
public sealed class ScriptDefinition
{
    public string FullPath { get; init; } = "";
    public string Key { get; init; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Kind { get; init; } = "js";
    public string Code { get; set; } = "";
    public string RunAt { get; set; } = "start";
    public int Order { get; set; } = 100;
    public bool AutoRun { get; set; } = true;
    public bool MetadataEnabled { get; set; } = true;
    public bool Enabled { get; set; } = true;
    public List<string> Match { get; } = new();
    public List<string> Exclude { get; } = new();
    public List<string> Requires { get; } = new();

    public string Extension => Path.GetExtension(Key).TrimStart('.').ToLowerInvariant();
    public bool IsStylesheet => Kind == "css";
}

public static class ScriptCatalog
{
    private static readonly string[] Extensions = { ".js", ".cjs", ".mjs", ".css" };

    public static List<ScriptDefinition> Load(Profile profile)
    {
        var result = new List<ScriptDefinition>();
        var dir = profile.ResolvedScriptsDir;
        if (!Directory.Exists(dir)) return result;

        List<string> files;
        try
        {
            files = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
                .Where(IsScriptFile)
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch
        {
            return result;
        }

        foreach (var file in files)
        {
            try
            {
                var code = File.ReadAllText(file);
                var relative = Path.GetRelativePath(dir, file).Replace('\\', '/');
                var kind = Path.GetExtension(file).Equals(".css", StringComparison.OrdinalIgnoreCase) ? "css" : "js";
                var script = Parse(profile, file, relative, kind, code);
                result.Add(script);
            }
            catch
            {
                // An unreadable file must not stop the rest of the folder.
            }
        }

        return result
            .OrderBy(script => script.Order)
            .ThenBy(script => script.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static bool IsScriptFile(string path)
    {
        var extension = Path.GetExtension(path);
        return Extensions.Any(value => extension.Equals(value, StringComparison.OrdinalIgnoreCase));
    }

    private static ScriptDefinition Parse(Profile profile, string fullPath, string key, string kind, string code)
    {
        var headers = ParseHeader(code);
        var name = Header(headers, "name");
        if (string.IsNullOrWhiteSpace(name))
            name = Path.GetFileNameWithoutExtension(key);
        if (string.IsNullOrWhiteSpace(name))
            name = key;

        var runAt = NormalizeRunAt(Header(headers, "run-at"));
        var order = int.TryParse(Header(headers, "order"), out var parsedOrder) ? parsedOrder : 100;
        var metadataEnabled = !string.Equals(Header(headers, "enabled"), "false", StringComparison.OrdinalIgnoreCase);

        var script = new ScriptDefinition
        {
            FullPath = fullPath,
            Key = key,
            Name = name.Trim(),
            Description = Header(headers, "description"),
            Kind = kind,
            Code = code,
            RunAt = runAt,
            Order = order,
            AutoRun = !string.Equals(Header(headers, "module"), "true", StringComparison.OrdinalIgnoreCase) &&
                      !string.Equals(Header(headers, "module"), "yes", StringComparison.OrdinalIgnoreCase),
            MetadataEnabled = metadataEnabled,
        };

        AddValues(headers, "match", script.Match);
        AddValues(headers, "exclude", script.Exclude);
        AddValues(headers, "require", script.Requires);

        profile.ScriptOverrides ??= new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        script.Enabled = profile.ScriptOverrides.TryGetValue(key, out var overridden)
            ? overridden
            : metadataEnabled;
        return script;
    }

    private static string NormalizeRunAt(string value)
    {
        return value.Trim().ToLowerInvariant() switch
        {
            "document-start" or "start" or "early" => "start",
            "document-end" or "document-ready" or "domready" or "dom-ready" or "end" => "dom",
            "document-idle" or "idle" => "idle",
            "load" or "window-load" => "load",
            _ => "start",
        };
    }

    private static Dictionary<string, List<string>> ParseHeader(string text)
    {
        var headers = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var inBlock = false;
        var inspected = 0;

        foreach (var raw in lines)
        {
            if (inspected++ > 160) break;
            var line = raw.Trim();
            if (line.Length == 0) continue;

            var cleaned = line;
            if (cleaned.StartsWith("/*")) cleaned = cleaned[2..].Trim();
            if (cleaned.StartsWith("//")) cleaned = cleaned[2..].Trim();
            if (cleaned.StartsWith("*")) cleaned = cleaned[1..].Trim();
            if (cleaned.EndsWith("*/")) cleaned = cleaned[..^2].Trim();

            if (!inBlock)
            {
                if (cleaned.Contains("==Grapple==", StringComparison.OrdinalIgnoreCase))
                {
                    inBlock = true;
                    continue;
                }

                // Also accept a short header made of normal // @key value lines.
                if (cleaned.StartsWith("@", StringComparison.Ordinal) && line.StartsWith("//", StringComparison.Ordinal))
                {
                    AddHeader(headers, cleaned);
                }
                continue;
            }

            if (cleaned.Contains("==/Grapple==", StringComparison.OrdinalIgnoreCase)) break;
            if (cleaned.StartsWith("@", StringComparison.Ordinal)) AddHeader(headers, cleaned);
        }

        return headers;
    }

    private static void AddHeader(Dictionary<string, List<string>> headers, string line)
    {
        var space = line.IndexOfAny(new[] { ' ', '\t' });
        var key = (space < 0 ? line : line[..space]).TrimStart('@').Trim().ToLowerInvariant();
        var value = space < 0 ? "" : line[(space + 1)..].Trim();
        if (key.Length == 0) return;
        if (!headers.TryGetValue(key, out var values))
        {
            values = new List<string>();
            headers[key] = values;
        }
        if (value.Length > 0) values.Add(value);
    }

    private static string Header(Dictionary<string, List<string>> headers, string key) =>
        headers.TryGetValue(key, out var values) && values.Count > 0 ? values[^1] : "";

    private static void AddValues(Dictionary<string, List<string>> headers, string key, List<string> target)
    {
        if (!headers.TryGetValue(key, out var values)) return;
        foreach (var value in values)
        {
            foreach (var part in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (part.Length > 0 && !target.Contains(part, StringComparer.OrdinalIgnoreCase))
                    target.Add(part);
            }
        }
    }
}
