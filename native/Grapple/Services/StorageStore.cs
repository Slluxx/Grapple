using System.Text.Json;
using Grapple.Core;
using Grapple.Model;

namespace Grapple.Services;

/// <summary>
/// Small per-app key/value store shared by every page of the app. The page
/// runtime talks to this over the host binding, so scripts can keep settings
/// across windows without relying on a page origin.
/// </summary>
public static class StorageStore
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, JsonElement> Values = new(StringComparer.Ordinal);
    private static string _loadedFor = "";
    private static long _loadedStamp = -1;

    public static JsonElement? Get(Profile profile, string key)
    {
        lock (Gate)
        {
            Load(profile);
            return Values.TryGetValue(key, out var value) ? value.Clone() : null;
        }
    }

    public static void Set(Profile profile, string key, JsonElement value)
    {
        lock (Gate)
        {
            Load(profile);
            Values[key] = value.Clone();
            Save(profile);
        }
    }

    public static void Remove(Profile profile, string key)
    {
        lock (Gate)
        {
            Load(profile);
            Values.Remove(key);
            Save(profile);
        }
    }

    public static void Clear(Profile profile)
    {
        lock (Gate)
        {
            Load(profile);
            Values.Clear();
            Save(profile);
        }
    }

    public static List<string> Keys(Profile profile)
    {
        lock (Gate)
        {
            Load(profile);
            return Values.Keys.OrderBy(key => key, StringComparer.OrdinalIgnoreCase).ToList();
        }
    }

    private static void Load(Profile profile)
    {
        var file = Paths.StoragePath(profile.Name);
        var stamp = Stamp(file);
        if (string.Equals(_loadedFor, file, StringComparison.OrdinalIgnoreCase) && _loadedStamp == stamp) return;
        Values.Clear();
        _loadedFor = file;
        _loadedStamp = stamp;
        if (stamp < 0) return;
        try
        {
            var stored = Json.Read<Dictionary<string, JsonElement>>(file);
            if (stored is null) return;
            foreach (var pair in stored) Values[pair.Key] = pair.Value;
        }
        catch
        {
            // A corrupt store starts clean.
        }
    }

    private static void Save(Profile profile)
    {
        var file = Paths.StoragePath(profile.Name);
        try
        {
            Json.Write(file, Values);
            _loadedStamp = Stamp(file);
        }
        catch
        {
            // Storage must never break the page.
        }
    }

    private static long Stamp(string file)
    {
        try
        {
            if (!File.Exists(file)) return -1;
            return File.GetLastWriteTimeUtc(file).Ticks ^ new FileInfo(file).Length;
        }
        catch
        {
            return -1;
        }
    }
}
