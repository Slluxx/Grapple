using Grapple.Core;
using Grapple.Model;

namespace Grapple.Services;

/// <summary>Chooses and maintains the per-app injection method.</summary>
public static class Injector
{
    public static bool IsInstalled(Profile profile) =>
        profile.Method switch
        {
            HookInstaller.MethodName => HookInstaller.IsInstalled(profile),
            ShimInstaller.MethodName => ShimInstaller.IsInstalled(profile),
            _ => false,
        };

    public static bool HasMethod(Profile profile) =>
        string.Equals(profile.Method, HookInstaller.MethodName, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(profile.Method, ShimInstaller.MethodName, StringComparison.OrdinalIgnoreCase);

    public static bool NeedsRepair(Profile profile) => HasMethod(profile) && !IsInstalled(profile);

    public static string MethodLabel(Profile profile)
    {
        if (string.Equals(profile.Method, HookInstaller.MethodName, StringComparison.OrdinalIgnoreCase))
            return "Windows launch hook";
        if (string.Equals(profile.Method, ShimInstaller.MethodName, StringComparison.OrdinalIgnoreCase))
            return "DLL shim" + (string.IsNullOrWhiteSpace(profile.ShimDll) ? "" : $" · {profile.ShimDll}");
        return "Not installed";
    }

    public static void Install(Profile profile, string method)
    {
        if (string.Equals(method, HookInstaller.MethodName, StringComparison.OrdinalIgnoreCase))
        {
            if (string.Equals(profile.Method, ShimInstaller.MethodName, StringComparison.OrdinalIgnoreCase))
                ShimInstaller.Uninstall(profile);
            HookInstaller.Install(profile);
            return;
        }

        if (string.Equals(method, ShimInstaller.MethodName, StringComparison.OrdinalIgnoreCase))
        {
            if (string.Equals(profile.Method, HookInstaller.MethodName, StringComparison.OrdinalIgnoreCase))
                HookInstaller.Uninstall(profile);
            ShimInstaller.Install(profile);
            return;
        }

        throw new ArgumentException("Unknown injection method.", nameof(method));
    }

    public static void Uninstall(Profile profile)
    {
        if (string.Equals(profile.Method, HookInstaller.MethodName, StringComparison.OrdinalIgnoreCase))
        {
            HookInstaller.Uninstall(profile);
            return;
        }

        if (string.Equals(profile.Method, ShimInstaller.MethodName, StringComparison.OrdinalIgnoreCase))
        {
            ShimInstaller.Uninstall(profile);
            return;
        }

        profile.Method = null;
        profile.Disabled = false;
        ProfileStore.Save(profile);
    }

    public static void SetEnabled(Profile profile, bool enabled)
    {
        if (string.Equals(profile.Method, HookInstaller.MethodName, StringComparison.OrdinalIgnoreCase))
            HookInstaller.SetEnabled(profile, enabled);
        else if (string.Equals(profile.Method, ShimInstaller.MethodName, StringComparison.OrdinalIgnoreCase))
            ShimInstaller.SetEnabled(profile, enabled);
        else
            profile.Disabled = !enabled;
        ProfileStore.Save(profile);
    }

    /// <summary>Refresh paths, detector data and per-user hook/shim configs.</summary>
    public static void Refresh(Profile profile)
    {
        try
        {
            var detected = Detector.Detect(profile.Exe);
            if (!string.Equals(profile.AppRoot, detected.AppRoot, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(profile.InstallDir, detected.InstallDir, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(profile.Type, detected.Type, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(profile.OverridesFile, detected.OverridesFile, StringComparison.OrdinalIgnoreCase))
            {
                profile.AppRoot = detected.AppRoot;
                profile.InstallDir = detected.InstallDir;
                profile.Type = detected.Type;
                profile.OverridesFile = detected.OverridesFile;
                ProfileStore.Save(profile);
            }
        }
        catch
        {
            // The app may have been uninstalled; leave the profile intact.
        }

        if (string.Equals(profile.Method, HookInstaller.MethodName, StringComparison.OrdinalIgnoreCase))
            HookInstaller.RefreshIni(profile);
        else if (string.Equals(profile.Method, ShimInstaller.MethodName, StringComparison.OrdinalIgnoreCase))
        {
            ShimInstaller.Repair(profile);
            ShimInstaller.RefreshIni(profile);
        }
    }
}
