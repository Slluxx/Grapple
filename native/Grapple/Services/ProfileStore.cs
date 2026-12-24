using System.IO.Compression;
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

        if (!Directory.EnumerateFiles(dir, "*.*", SearchOption.AllDirectories).Any(f =>
                f.EndsWith(".js", StringComparison.OrdinalIgnoreCase) ||
                f.EndsWith(".cjs", StringComparison.OrdinalIgnoreCase) ||
                f.EndsWith(".mjs", StringComparison.OrdinalIgnoreCase) ||
                f.EndsWith(".css", StringComparison.OrdinalIgnoreCase)))
        {
            var template = Path.Combine(Paths.TemplatesDir, "example.js");
            File.WriteAllText(Path.Combine(dir, "example.js"),
                File.Exists(template) ? File.ReadAllText(template) : ExampleScript(profile));
        }

        var readme = Path.Combine(dir, "README.txt");
        if (!File.Exists(readme))
        {
            var template = Path.Combine(Paths.TemplatesDir, "README.txt");
            File.WriteAllText(readme, File.Exists(template) ? File.ReadAllText(template) : ScriptsReadme(profile));
        }
    }

    public static string? Backup(Profile profile)
    {
        try
        {
            var root = Paths.Ensure(Path.Combine(Paths.DataDir, "backups"));
            var folder = Path.Combine(root, $"{profile.Name}-{DateTime.Now:yyyyMMdd-HHmmss}");
            Directory.CreateDirectory(folder);
            try { File.Copy(Paths.ConfigPath(profile.Name), Path.Combine(folder, "config.json"), true); }
            catch { /* ignore */ }
            try
            {
                var storage = Paths.StoragePath(profile.Name);
                if (File.Exists(storage)) File.Copy(storage, Path.Combine(folder, "storage.json"), true);
            }
            catch { /* ignore */ }

            var scripts = profile.ResolvedScriptsDir;
            if (Directory.Exists(scripts))
            {
                var target = Path.Combine(folder, "scripts");
                foreach (var file in Directory.EnumerateFiles(scripts, "*", SearchOption.AllDirectories))
                {
                    var relative = Path.GetRelativePath(scripts, file);
                    var destination = Path.Combine(target, relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    try { File.Copy(file, destination, true); }
                    catch { /* skip locked file */ }
                }
            }
            return folder;
        }
        catch
        {
            return null;
        }
    }

    public sealed record ImportResult(int Profiles, int Scripts);

    public static void ExportAll(string zipPath)
    {
        var temp = Path.Combine(Path.GetTempPath(), "grapple-export-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(temp);
            var profilesRoot = Path.Combine(temp, "profiles");
            var scriptsRoot = Path.Combine(temp, "scripts");
            Directory.CreateDirectory(profilesRoot);
            Directory.CreateDirectory(scriptsRoot);

            foreach (var profile in LoadAll())
            {
                var profileDir = Path.Combine(profilesRoot, profile.Name);
                Directory.CreateDirectory(profileDir);
                try { File.Copy(Paths.ConfigPath(profile.Name), Path.Combine(profileDir, "config.json"), true); }
                catch { /* unreadable profile */ }

                var source = profile.ResolvedScriptsDir;
                if (!Directory.Exists(source)) continue;
                var target = Path.Combine(scriptsRoot, profile.Name);
                foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
                {
                    var relative = Path.GetRelativePath(source, file);
                    var destination = Path.Combine(target, relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    try { File.Copy(file, destination, true); }
                    catch { /* skip locked file */ }
                }

                try
                {
                    var storage = Paths.StoragePath(profile.Name);
                    if (File.Exists(storage))
                        File.Copy(storage, Path.Combine(profileDir, "storage.json"), true);
                }
                catch { /* ignore */ }
            }

            var manifest = new
            {
                format = "grapple",
                version = Grapple.Injection.Bundle.Version,
                exportedAt = DateTime.UtcNow.ToString("o"),
                appCount = LoadAll().Count,
            };
            Json.Write(Path.Combine(temp, "manifest.json"), manifest);

            var parent = Path.GetDirectoryName(Path.GetFullPath(zipPath));
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
            if (File.Exists(zipPath)) File.Delete(zipPath);
            ZipFile.CreateFromDirectory(temp, zipPath, CompressionLevel.Optimal, false);
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch { /* ignore */ }
        }
    }

    public static ImportResult ImportAll(string zipPath)
    {
        if (!File.Exists(zipPath)) throw new FileNotFoundException("Backup not found.", zipPath);
        var temp = Path.Combine(Path.GetTempPath(), "grapple-import-" + Guid.NewGuid().ToString("N"));
        var importedProfiles = 0;
        var importedScripts = 0;
        try
        {
            Directory.CreateDirectory(temp);
            ZipFile.ExtractToDirectory(zipPath, temp, true);

            var profilesRoot = Path.Combine(temp, "profiles");
            var scriptsRoot = Path.Combine(temp, "scripts");
            if (!Directory.Exists(profilesRoot)) throw new InvalidDataException("This zip has no Grapple profiles.");

            foreach (var sourceDir in Directory.GetDirectories(profilesRoot))
            {
                var sourceName = Path.GetFileName(sourceDir);
                var profile = Json.Read<Profile>(Path.Combine(sourceDir, "config.json"));
                if (profile is null || string.IsNullOrWhiteSpace(profile.Exe)) continue;

                var existing = Find(profile.Name) ?? LoadAll().FirstOrDefault(item =>
                    string.Equals(Path.GetFullPath(item.Exe), SafeFullPath(profile.Exe), StringComparison.OrdinalIgnoreCase));
                var targetName = existing?.Name ?? Paths.Slugify(profile.Name);
                if (string.IsNullOrWhiteSpace(targetName)) targetName = Paths.Slugify(profile.DisplayName);
                profile.Name = targetName;

                var existingScripts = existing?.ResolvedScriptsDir;
                var targetScripts = !string.IsNullOrWhiteSpace(existingScripts)
                    ? existingScripts
                    : Paths.DefaultScriptsDir(targetName);
                Directory.CreateDirectory(targetScripts);

                var sourceScripts = Path.Combine(scriptsRoot, sourceName);
                if (Directory.Exists(sourceScripts))
                {
                    foreach (var file in Directory.EnumerateFiles(sourceScripts, "*", SearchOption.AllDirectories))
                    {
                        var relative = Path.GetRelativePath(sourceScripts, file);
                        var destination = Path.Combine(targetScripts, relative);
                        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                        try
                        {
                            File.Copy(file, destination, true);
                            importedScripts++;
                        }
                        catch { /* skip locked file */ }
                    }
                }

                profile.ScriptsDir = targetScripts;
                Directory.CreateDirectory(Paths.ProfileDir(profile.Name));
                Save(profile);

                var sourceStorage = Path.Combine(sourceDir, "storage.json");
                if (File.Exists(sourceStorage))
                {
                    try { File.Copy(sourceStorage, Paths.StoragePath(profile.Name), true); }
                    catch { /* ignore */ }
                }

                importedProfiles++;
            }
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch { /* ignore */ }
        }
        return new ImportResult(importedProfiles, importedScripts);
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
        // ==Grapple==
        // @name Example
        // @match *
        // @run-at document-start
        // @order 100
        // ==/Grapple==
        //
        // Every .js file in this folder is injected into the app. Save the file
        // and it reloads instantly (no restart needed). Subfolders work too.
        //
        // Header keys:
        //   @name, @description, @match, @exclude, @run-at, @order, @enabled,
        //   @module, @require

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

        // Helpers:
        //   grapple.css(`.some-class { outline: 2px solid #7c5cff !important; }`);
        //   grapple.when("button.settings", (button) => grapple.log("found", button));
        //   await grapple.storage.set("theme", "dark");
        //   const theme = await grapple.storage.get("theme");
        //   grapple.bus.on("refresh", () => grapple.log("another page asked for a refresh"));
        //   grapple.bus.emit("refresh");
        //   const helper = grapple.require("./lib/helper.js");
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

        Put *.js, *.cjs, *.mjs and *.css files in this folder or a subfolder.
        JavaScript is injected into the app's matching pages; CSS is added as a
        style element. A header is optional:

          // ==Grapple==
          // @name       My script
          // @match      https://example.com/*
          // @exclude    https://example.com/ignored
          // @run-at     document-start | document-end | document-idle | load
          // @order      100
          // @enabled    false
          // @module     true
          // @require    ./lib/helper.js
          // ==/Grapple==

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
          grapple.storage.*        shared key/value store for all app pages
          grapple.bus.*            cross-page events
          grapple.require(path)    CommonJS-style modules with module.exports
          grapple.react.*          React fiber access
          grapple.vue.*            Vue component search, state, hooks, listeners
          grapple.log(...)         write to the page console
          grapple.devtools()       open DevTools
          grapple.errors()         errors captured in this page

        Tips:
          - F12 opens DevTools while the app is running.
          - Saving a file applies it immediately.
          - Use the Grapple window to change URL filters, logging, safe mode,
            script toggles, and to open the page/log manager.
          - The page manager can reload one page, open the correct DevTools
            target, or reload every page.
          - grapple.log also reaches the Grapple log when "Log page console
            messages" is enabled in App settings.
        """;
}
