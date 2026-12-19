using System.Security.Principal;
using Grapple.Core;
using Grapple.Injection;
using Grapple.Services;
using Grapple.UI;

namespace Grapple;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);

        var mode = args.Length > 0 ? args[0].ToLowerInvariant() : "";
        var rest = args.Skip(1).ToArray();

        try
        {
            switch (mode)
            {
                case "--host":
                    return RunHost(rest);

                case "--devtools":
                    return OpenDevTools(rest.FirstOrDefault());

                case "--add":
                    return AddFromCommandLine(rest.FirstOrDefault());

                case "--remove":
                    return RemoveFromCommandLine(rest.FirstOrDefault());

                case "--install-hook":
                    return InstallHookCommand(rest.FirstOrDefault());

                case "--uninstall-hook":
                    return UninstallHookCommand(rest.FirstOrDefault());

                case "--install-shim":
                    return ChangeShim(rest.FirstOrDefault(), install: true);

                case "--uninstall-shim":
                    return ChangeShim(rest.FirstOrDefault(), install: false);

                case "--help":
                case "-h":
                case "/?":
                    return ShowHelp();

                default:
                    return RunUi();
            }
        }
        catch (Exception ex)
        {
            AppLog.Error($"fatal: {ex}");
            if (mode is "--devtools" or "--add" or "--remove" or "--install-shim" or "--uninstall-shim")
            {
                MessageBox.Show(ex.Message, "Grapple", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }
            throw;
        }
    }

    private static int RunUi()
    {
        using var single = SingleInstance.Acquire("Grapple.UI");
        if (!single.IsFirst)
        {
            single.SignalExisting();
            return 0;
        }

        using var form = new MainForm(single);
        Application.Run(form);
        return 0;
    }

    private static int RunHost(string[] args)
    {
        var slug = args.FirstOrDefault();
        int port = 0;
        int fallbackPort = 0;
        for (var i = 1; i < args.Length - 1; i++)
        {
            if (args[i].Equals("--port", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(args[i + 1], out var parsed))
            {
                port = parsed;
            }
            else if (args[i].Equals("--fallback-port", StringComparison.OrdinalIgnoreCase) &&
                     int.TryParse(args[i + 1], out var parsedFallback))
            {
                fallbackPort = parsedFallback;
            }
        }

        var profile = slug is null ? null : ProfileStore.Find(slug);
        if (profile is null || port <= 0) return 2;

        // Some Chromium launchers start a short-lived bootstrap process and
        // then the real browser, both without --type=. Only the first host for
        // a given app/port should attach.
        using var guard = new Mutex(initiallyOwned: true,
            $@"Local\Grapple.Host.{profile.Name}.{port}", out var isFirstHost);
        if (!isFirstHost) return 0;

        try
        {
            using var session = new InjectionSession(profile, port,
                fallbackPort > 0 && fallbackPort != port ? fallbackPort : null);
            session.RunAttachedAsync().GetAwaiter().GetResult();
            return 0;
        }
        catch (Exception ex)
        {
            AppLog.Warn($"host for {slug} stopped: {ex.Message}");
            return 1;
        }
    }

    private static int OpenDevTools(string? slug)
    {
        var profile = slug is null ? null : ProfileStore.Find(slug);
        if (profile is null)
        {
            MessageBox.Show($"Unknown app: {slug}", "Grapple");
            return 2;
        }

        var state = StateStore.Read(profile);
        if (state is null || !Ports.IsAlive(state.Port))
        {
            MessageBox.Show($"{profile.DisplayName} is not running with Grapple.", "Grapple");
            return 3;
        }

        DevTools.Open(profile, state.Port);
        return 0;
    }

    private static int AddFromCommandLine(string? exe)
    {
        if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
        {
            MessageBox.Show("Usage: Grapple.exe --add <path-to-app.exe>", "Grapple");
            return 2;
        }

        var detected = Detector.Detect(exe);
        var profile = ProfileStore.Create(detected, force: true, out var created);
        ProfileStore.SeedScripts(profile);
        AppLog.Info(created ? $"added {profile.DisplayName} ({profile.Name})" : $"updated {profile.DisplayName} ({profile.Name})");
        return 0;
    }

    private static int InstallHookCommand(string? slug)
    {
        var profile = slug is null ? null : ProfileStore.Find(slug);
        if (profile is null)
        {
            MessageBox.Show($"Unknown app: {slug}", "Grapple");
            return 2;
        }

        try
        {
            if (IsElevated()) return HookInstaller.InstallFromElevated(profile.Name);
            HookInstaller.Install(profile);
            return 0;
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Grapple", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    private static int UninstallHookCommand(string? slug)
    {
        var profile = slug is null ? null : ProfileStore.Find(slug);
        if (profile is null)
        {
            MessageBox.Show($"Unknown app: {slug}", "Grapple");
            return 2;
        }

        try
        {
            if (IsElevated()) return HookInstaller.UninstallFromElevated(profile.Name);
            HookInstaller.Uninstall(profile);
            return 0;
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Grapple", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    private static bool IsElevated()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private static int ChangeShim(string? slug, bool install)
    {
        var profile = slug is null ? null : ProfileStore.Find(slug);
        if (profile is null) return 2;
        try
        {
            if (install) ShimInstaller.Install(profile);
            else ShimInstaller.Uninstall(profile);
            return 0;
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Grapple", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    private static int RemoveFromCommandLine(string? slug)
    {
        var profile = slug is null ? null : ProfileStore.Find(slug);
        if (profile is null) return 2;
        try
        {
            Injector.Uninstall(profile);
        }
        catch (Exception ex)
        {
            MessageBox.Show("Could not remove injection: " + ex.Message, "Grapple",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
        ProfileStore.Remove(profile, deleteScripts: false);
        AppLog.Info($"removed {profile.DisplayName} ({profile.Name})");
        return 0;
    }

    private static int ShowHelp()
    {
        MessageBox.Show(
            "Grapple\n\n" +
            "  Grapple.exe                    Open the app window\n" +
            "  Grapple.exe --devtools <app>   Open DevTools for a running app\n" +
            "  Grapple.exe --add <exe>        Register an app\n" +
            "  Grapple.exe --remove <app>     Remove an app\n" +
            "  Grapple.exe --install-shim <app>   Use the DLL shim\n" +
            "  Grapple.exe --uninstall-shim <app> Remove the DLL shim\n" +
            "  Grapple.exe --install-hook <app>   Install the launch hook (UAC)\n" +
            "  Grapple.exe --uninstall-hook <app> Remove the launch hook (UAC)\n",
            "Grapple");
        return 0;
    }
}
