using Grapple.Core;
using Grapple.Model;

namespace Grapple.Services;

public static class ProfileStore
{
    public static List<Profile> LoadAll()
    {
        var result = new List<Profile>();
        try
        {
            foreach (var dir in Directory.GetDirectories(Paths.AppsDir))
            {
                var profile = Json.Read<Profile>(Path.Combine(dir, "config.json"));
                if (profile is not null && !string.IsNullOrWhiteSpace(profile.Exe))
                {
                    if (string.IsNullOrWhiteSpace(profile.Name)) profile.Name = Path.GetFileName(dir);
                    UpgradeMatch(profile);
                    UpgradeScriptsDir(profile);
                    result.Add(profile);
                }
            }
        }
        catch
        {
            // ignore
        }

        return result.OrderBy(p => p.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>
    /// Older profiles only matched http/https/file. Apps such as Ubisoft
    /// Connect serve their main UI from a private scheme (uplay://), so treat
    /// any scheme as injectable while keeping the user's explicit filters.
    /// </summary>
    private static void UpgradeMatch(Profile profile)
    {
        var legacy = new[] { "http://*", "https://*", "file://*" };
        if (!legacy.All(item => profile.Match.Contains(item))) return;

        var changed = false;
        foreach (var item in new[] { "*://*", "about:blank?*" })
        {
            if (profile.Match.Contains(item)) continue;
            profile.Match.Add(item);
            changed = true;
        }

        if (!changed) return;
        try { Save(profile); } catch { /* read-only or temporarily locked */ }
    }

    /// <summary>
    /// Default scripts always live in LocalAppData. Older profiles pointed at
    /// a "grapple" folder inside or beside the app; move those scripts once and
    /// leave genuinely custom folders alone.
    /// </summary>
    private static void UpgradeScriptsDir(Profile profile)
    {
        var target = Paths.DefaultScriptsDir(profile.Name);
        if (string.IsNullOrWhiteSpace(profile.ScriptsDir))
        {
            profile.ScriptsDir = target;
            try { Save(profile); } catch { /* read-only or temporarily locked */ }
            return;
        }

        if (SamePath(profile.ScriptsDir, target)) return;
        if (!IsLegacyScriptsDir(profile.Name, profile.ScriptsDir)) return;
        if (!MigrateScripts(profile.ScriptsDir, target)) return;

        profile.ScriptsDir = target;
        try { Save(profile); } catch { /* read-only or temporarily locked */ }
    }

    private static bool IsLegacyScriptsDir(string slug, string scriptsDir)
    {
        if (SamePath(scriptsDir, Paths.LegacyLocalScriptsDir(slug))) return true;

        var parent = Directory.GetParent(scriptsDir)?.Name;
        return parent is not null &&
               (parent.Equals("grapple", StringComparison.OrdinalIgnoreCase) ||
                parent.StartsWith("grapple-", StringComparison.OrdinalIgnoreCase));
    }

    private static bool MigrateScripts(string source, string target)
    {
        try
        {
            if (!Directory.Exists(source)) return true;
            Directory.CreateDirectory(target);

            var complete = true;
            foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(source, file);
                var destination = Path.Combine(target, relative);
                var parent = Path.GetDirectoryName(destination);
                if (!string.IsNullOrWhiteSpace(parent)) Directory.CreateDirectory(parent);
                if (File.Exists(destination)) continue;

                try { File.Copy(file, destination); }
                catch { complete = false; }
            }

            if (!complete) return false;

            // The copy is complete, so the profile can switch even when an
            // app folder under Program Files does not allow deleting the old
            // files. Cleanup is best-effort.
            try { Directory.Delete(source, recursive: true); } catch { /* keep old duplicate */ }
            try
            {
                var oldParent = Directory.GetParent(source)?.FullName;
                if (oldParent is not null &&
                    (Path.GetFileName(oldParent).Equals("grapple", StringComparison.OrdinalIgnoreCase) ||
                     Path.GetFileName(oldParent).StartsWith("grapple-", StringComparison.OrdinalIgnoreCase)) &&
                    !Directory.EnumerateFileSystemEntries(oldParent).Any())
                {
                    Directory.Delete(oldParent);
                }
            }
            catch
            {
                // ignore
            }
            return true;
        }
        catch
        {
            // Keep the old folder and config path when migration cannot run.
            return false;
        }
    }

    private static bool SamePath(string? left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right)) return false;
        try
        {
            return string.Equals(
                Path.GetFullPath(left).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                Path.GetFullPath(right).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public static Profile? Find(string? identifier)
    {
        if (string.IsNullOrWhiteSpace(identifier)) return null;
        var wanted = identifier.Trim();
        var lower = wanted.ToLowerInvariant();
        var all = LoadAll();
        return all.FirstOrDefault(p => string.Equals(p.Name, lower, StringComparison.OrdinalIgnoreCase))
               ?? all.FirstOrDefault(p => string.Equals(p.DisplayName, wanted, StringComparison.OrdinalIgnoreCase))
               ?? all.FirstOrDefault(p => string.Equals(Path.GetFileNameWithoutExtension(p.Exe), wanted, StringComparison.OrdinalIgnoreCase))
               ?? all.FirstOrDefault(p => string.Equals(Path.GetFullPath(p.Exe), SafeFullPath(wanted), StringComparison.OrdinalIgnoreCase));
    }

    private static string SafeFullPath(string path)
    {
        try { return Path.GetFullPath(path); } catch { return path; }
    }

    public static void Save(Profile profile) =>
        Json.Write(Paths.ConfigPath(profile.Name), profile);

    public static Profile Create(DetectedApp detected, bool force, out bool created)
    {
        var slug = Paths.Slugify(detected.DisplayName);
        var existing = Find(slug) ?? LoadAll().FirstOrDefault(p =>
            string.Equals(Path.GetFullPath(p.Exe), detected.Exe, StringComparison.OrdinalIgnoreCase));

        if (existing is not null && !force)
            throw new InvalidOperationException($"{existing.DisplayName} is already added.");

        created = existing is null;
        var profile = existing ?? new Profile
        {
            Name = slug,
            ScriptsDir = Paths.DefaultScriptsDir(slug),
        };

        profile.Name = existing?.Name ?? slug;
        profile.DisplayName = detected.DisplayName;
        profile.Exe = detected.Exe;
        profile.Type = detected.Type;
        profile.InstallDir = detected.InstallDir;
        profile.AppRoot = detected.AppRoot;
        profile.OverridesFile = detected.OverridesFile;
        profile.Match = detected.Match;
        profile.Exclude = detected.Exclude;

        Directory.CreateDirectory(Paths.ProfileDir(profile.Name));
        Save(profile);
        return profile;
    }

    public static void SeedScripts(Profile profile)
    {
        var dir = profile.ResolvedScriptsDir;
        Directory.CreateDirectory(dir);

        if (!Directory.EnumerateFiles(dir, "*.*").Any(f =>
                f.EndsWith(".js", StringComparison.OrdinalIgnoreCase) ||
                f.EndsWith(".cjs", StringComparison.OrdinalIgnoreCase) ||
                f.EndsWith(".mjs", StringComparison.OrdinalIgnoreCase)))
        {
            File.WriteAllText(Path.Combine(dir, "example.js"), ExampleScript(profile));
        }

        var readme = Path.Combine(dir, "README.txt");
        if (!File.Exists(readme)) File.WriteAllText(readme, ScriptsReadme(profile));
    }

    public static void Remove(Profile profile, bool deleteScripts)
    {
        try
        {
            if (deleteScripts)
            {
                var scripts = profile.ResolvedScriptsDir;
                var profileDir = Path.GetFullPath(Paths.ProfileDir(profile.Name));
                var scriptsFull = Path.GetFullPath(scripts);
                if (Directory.Exists(scriptsFull) &&
                    !scriptsFull.StartsWith(profileDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                {
                    Directory.Delete(scriptsFull, recursive: true);
                    var parent = Directory.GetParent(scriptsFull)?.FullName;
                    if (parent is not null &&
                        (Path.GetFileName(parent).Equals("grapple", StringComparison.OrdinalIgnoreCase) ||
                         Path.GetFileName(parent).StartsWith("grapple-", StringComparison.OrdinalIgnoreCase) ||
                         SamePath(parent, Paths.ScriptsRoot)) &&
                        !Directory.EnumerateFileSystemEntries(parent).Any())
                    {
                        Directory.Delete(parent);
                    }
                }
            }

            var dir = Paths.ProfileDir(profile.Name);
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
        catch
        {
            // ignore
        }
    }

    private static string ExampleScript(Profile profile) =>
        $$"""
        // {{profile.DisplayName}} — Grapple script
        //
        // Every .js file in this folder is injected into the app.
        // Save the file and it reloads instantly (no restart needed).

        grapple.early(() => {
          // Earliest moment (document-start). `document.body` may not exist yet.
        });

        grapple.domReady(() => {
          document.documentElement.dataset.grapple = "active";
          grapple.log("{{profile.DisplayName}} is running your scripts");
        });

        grapple.onNavigate(({ from, to }) => {
          grapple.log("route changed", from, "->", to);
        });

        // Helpful helpers:
        //   grapple.css(`.some-class { outline: 2px solid #7c5cff !important; }`);
        //   grapple.when("button.settings", (button) => grapple.log("found", button));
        //   grapple.react.onCommit(fn)        React apps
        //   grapple.vue.find(name|fn)         Vue component search
        //   grapple.vue.inspect(el)           Vue component ancestry
        //   grapple.vue.hookMethod(vm, name)  patch a Vue method
        //
        // F12 opens DevTools for the focused page.
        """;

    private static string ScriptsReadme(Profile profile) =>
        $$"""
        Grapple scripts for {{profile.DisplayName}}
        ==========================================

        Put any *.js files in this folder. They are injected into the app's pages.

        Lifecycle:
          grapple.early(fn)        runs as early as possible (document-start)
          grapple.domReady(fn)     after the DOM is parsed
          grapple.load(fn)         after the page is fully loaded
          grapple.onNavigate(fn)   SPA route changes: fn({ from, to })

        Helpers:
          grapple.css(text)        inject CSS; stays effective across re-renders
          grapple.injectScript(url) add a <script src>
          grapple.q(sel)           first match, or null
          grapple.qa(sel)          all matches as an array
          grapple.when(sel, fn)    wait for the first match, once
          grapple.react.*          React fiber access (roots, find, onCommit, propsOf)
          grapple.vue.*            Vue component search, state, hooks, listeners
          grapple.log(...)         write to the page console
          grapple.devtools()       open DevTools

        Tips:
          - F12 opens DevTools while the app is running.
          - Saving a file applies it immediately.
          - Use the Grapple window to change URL filters or logging.
          - grapple.log also reaches the Grapple log when "Log page console
            messages" is enabled in App settings.
        """;
}
