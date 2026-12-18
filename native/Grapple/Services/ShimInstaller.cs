using System.Runtime.InteropServices;
using System.Text;
using Grapple.Core;
using Grapple.Model;

namespace Grapple.Services;

/// <summary>
/// The DLL shim method. A small proxy DLL (for example version.dll) is placed
/// next to the app; it forwards the original exports and starts the hidden host.
/// No administrator rights are needed.
/// </summary>
public static class ShimInstaller
{
    public const string MethodName = "shim";

    private static readonly string[] Candidates = { "version.dll", "dwmapi.dll", "winmm.dll" };

    public sealed record Plan(string TargetExe, string Folder, string DllName);

    public static string TargetExe(Profile profile)
    {
        if (profile.IsElectron && !string.IsNullOrWhiteSpace(profile.AppRoot))
        {
            var candidate = Path.Combine(profile.AppRoot!, Path.GetFileName(profile.Exe));
            if (File.Exists(candidate)) return candidate;
        }
        return profile.Exe;
    }

    public static Plan? FindPlan(Profile profile, out string reason)
    {
        reason = "";
        var target = TargetExe(profile);
        if (!File.Exists(target))
        {
            reason = "The app executable could not be found.";
            return null;
        }

        PeFile pe;
        try
        {
            pe = PeFile.Read(target);
        }
        catch (Exception ex)
        {
            reason = "Could not inspect the app: " + ex.Message;
            return null;
        }

        if (!pe.Is64Bit)
        {
            reason = "This is a 32-bit app. Use the Windows launch hook for it.";
            return null;
        }

        var folder = Path.GetDirectoryName(target) ?? "";
        if (!CanWrite(folder))
        {
            reason = "The app folder is read-only for your user. Use the Windows launch hook.";
            return null;
        }

        var preferred = string.Equals(profile.Method, MethodName, StringComparison.OrdinalIgnoreCase)
            ? profile.ShimDll
            : null;

        if (!string.IsNullOrWhiteSpace(preferred) &&
            Candidates.Contains(preferred, StringComparer.OrdinalIgnoreCase) &&
            pe.Imports.Contains(preferred!.ToLowerInvariant()) &&
            CanUseExisting(profile, folder, preferred!))
        {
            return new Plan(target, folder, preferred!);
        }

        foreach (var dll in Candidates)
        {
            if (!pe.Imports.Contains(dll, StringComparer.OrdinalIgnoreCase)) continue;
            if (!CanUseExisting(profile, folder, dll)) continue;
            return new Plan(target, folder, dll);
        }

        reason = "No usable system DLL import was found. Use the Windows launch hook for this app.";
        return null;
    }

    private static bool CanUseExisting(Profile profile, string folder, string dll)
    {
        var path = Path.Combine(folder, dll);
        if (!File.Exists(path)) return true;
        return IsOurIni(profile, folder) &&
               string.Equals(profile.ShimDll, dll, StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsInstalled(Profile profile)
    {
        if (!string.Equals(profile.Method, MethodName, StringComparison.OrdinalIgnoreCase)) return false;
        if (string.IsNullOrWhiteSpace(profile.ShimDll) || string.IsNullOrWhiteSpace(profile.ShimDir)) return false;
        if (!string.Equals(Path.GetFullPath(profile.ShimDir!), Path.GetFullPath(Path.GetDirectoryName(TargetExe(profile)) ?? ""),
                StringComparison.OrdinalIgnoreCase))
            return false;

        return File.Exists(Path.Combine(profile.ShimDir!, profile.ShimDll!)) &&
               File.Exists(Path.Combine(profile.ShimDir!, Path.GetFileNameWithoutExtension(profile.ShimDll!) + Paths.ShimOrigSuffix)) &&
               File.Exists(Path.Combine(profile.ShimDir!, Paths.ShimIniName));
    }

    public static void Install(Profile profile)
    {
        var plan = FindPlan(profile, out var reason)
                   ?? throw new InvalidOperationException(reason);
        Install(profile, plan);
    }

    public static void Install(Profile profile, Plan plan)
    {
        Directory.CreateDirectory(plan.Folder);
        var stem = Path.GetFileNameWithoutExtension(plan.DllName);
        var orig = Path.Combine(plan.Folder, stem + Paths.ShimOrigSuffix);
        var target = Path.Combine(plan.Folder, plan.DllName);
        var original = Path.Combine(Environment.SystemDirectory, plan.DllName);
        if (!File.Exists(original))
            throw new FileNotFoundException("Windows DLL not found", original);

        File.Copy(original, orig, overwrite: true);

        if (!IsOurIni(profile, plan.Folder) || !File.Exists(target))
            Artifacts.Extract("Grapple.shim." + plan.DllName, target);
        else if (!string.Equals(profile.ShimDll, plan.DllName, StringComparison.OrdinalIgnoreCase))
            Artifacts.Extract("Grapple.shim." + plan.DllName, target);

        WriteIni(profile, plan);
        profile.Method = MethodName;
        profile.ShimDll = plan.DllName;
        profile.ShimDir = plan.Folder;
        profile.Disabled = false;
        ProfileStore.Save(profile);
        AppLog.Info($"installed {plan.DllName} shim in {plan.Folder}");
    }

    public static void Uninstall(Profile profile)
    {
        var folders = new List<string>();
        if (!string.IsNullOrWhiteSpace(profile.ShimDir)) folders.Add(profile.ShimDir!);

        var install = profile.InstallDir;
        if (!string.IsNullOrWhiteSpace(install) && Directory.Exists(install))
        {
            try
            {
                foreach (var dir in Directory.EnumerateDirectories(install, "app-*"))
                {
                    if (!folders.Any(f => string.Equals(f, dir, StringComparison.OrdinalIgnoreCase))) folders.Add(dir);
                }
            }
            catch
            {
                // ignore
            }
        }

        foreach (var folder in folders)
        {
            var ini = Path.Combine(folder, Paths.ShimIniName);
            if (!File.Exists(ini) || !IniBelongsTo(ini, profile.Name)) continue;

            string? dll = null;
            try
            {
                foreach (var line in File.ReadAllLines(ini, Encoding.Unicode))
                {
                    if (line.StartsWith("dll=", StringComparison.OrdinalIgnoreCase))
                        dll = line[4..].Trim();
                }
            }
            catch
            {
                // ignore
            }

            dll ??= profile.ShimDll;
            if (!string.IsNullOrWhiteSpace(dll))
            {
                RemoveFile(Path.Combine(folder, dll));
                RemoveFile(Path.Combine(folder, Path.GetFileNameWithoutExtension(dll) + Paths.ShimOrigSuffix));
            }
            RemoveFile(ini);
        }

        profile.Method = null;
        profile.ShimDll = null;
        profile.ShimDir = null;
        ProfileStore.Save(profile);
        AppLog.Info($"removed shim for {profile.Name}");
    }

    public static void Repair(Profile profile)
    {
        if (!string.Equals(profile.Method, MethodName, StringComparison.OrdinalIgnoreCase)) return;
        if (IsInstalled(profile)) return;

        try
        {
            var plan = FindPlan(profile, out var reason);
            if (plan is null)
            {
                AppLog.Warn($"shim repair for {profile.Name}: {reason}");
                return;
            }
            Install(profile, plan);
            AppLog.Info($"repaired shim for {profile.Name}");
        }
        catch (Exception ex)
        {
            AppLog.Warn($"shim repair for {profile.Name} failed: {ex.Message}");
        }
    }

    public static void SetEnabled(Profile profile, bool enabled)
    {
        profile.Disabled = !enabled;
        if (string.Equals(profile.Method, MethodName, StringComparison.OrdinalIgnoreCase))
        {
            var plan = FindPlan(profile, out _);
            if (plan is not null) WriteIni(profile, plan);
        }
        ProfileStore.Save(profile);
    }

    public static void RefreshIni(Profile profile)
    {
        if (!string.Equals(profile.Method, MethodName, StringComparison.OrdinalIgnoreCase)) return;
        var plan = FindPlan(profile, out _);
        if (plan is not null) WriteIni(profile, plan);
    }

    private static void WriteIni(Profile profile, Plan plan)
    {
        var text =
            $"[shim]\r\n" +
            $"host={Paths.Executable}\r\n" +
            $"slug={profile.Name}\r\n" +
            $"target={plan.TargetExe}\r\n" +
            $"type={profile.Type}\r\n" +
            $"dll={plan.DllName}\r\n" +
            $"enabled={(profile.Disabled ? "0" : "1")}\r\n";
        File.WriteAllText(Path.Combine(plan.Folder, Paths.ShimIniName), text, Encoding.Unicode);
    }

    private static bool IsOurIni(Profile profile, string folder) =>
        IniBelongsTo(Path.Combine(folder, Paths.ShimIniName), profile.Name);

    private static bool IniBelongsTo(string path, string slug)
    {
        try
        {
            if (!File.Exists(path)) return false;
            var text = File.ReadAllText(path, Encoding.Unicode);
            return text.Contains($"slug={slug}", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static bool CanWrite(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            var probe = Path.Combine(folder, ".grapple-write-" + Guid.NewGuid().ToString("N"));
            using (File.Create(probe, 1, FileOptions.DeleteOnClose)) { }
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void RemoveFile(string path)
    {
        try
        {
            if (!File.Exists(path)) return;
            File.Delete(path);
        }
        catch
        {
            try { MoveFileEx(path, null, 0x4); } catch { /* ignore */ }
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool MoveFileEx(string existing, string? replacement, uint flags);
}
