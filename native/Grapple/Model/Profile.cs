namespace Grapple.Model;

public sealed class Profile
{
    public string Name { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string Exe { get; set; } = "";
    public string Type { get; set; } = "electron";
    public string? InstallDir { get; set; }
    public string? AppRoot { get; set; }
    public string? ScriptsDir { get; set; }
    public List<string> Match { get; set; } = new();
    public List<string> Exclude { get; set; } = new();
    public bool Console { get; set; }
    public bool AutoReload { get; set; }
    public bool ReloadOnAttach { get; set; }
    public bool F12 { get; set; } = true;

    /// <summary>Run the runtime but skip every user script (a recovery mode).</summary>
    public bool SafeMode { get; set; }

    /// <summary>Optional label used by the app list filter.</summary>
    public string? Group { get; set; }

    /// <summary>
    /// Per-file overrides for scripts that declare <c>@enabled</c>. Keys are
    /// relative script paths using forward slashes.
    /// </summary>
    public Dictionary<string, bool> ScriptOverrides { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>"ifeo" (Windows launch hook) or "shim" (DLL next to the app).</summary>
    public string? Method { get; set; }

    /// <summary>Keep the method installed but let the app start untouched.</summary>
    public bool Disabled { get; set; }

    /// <summary>File name of the shim DLL (version.dll, dwmapi.dll, ...).</summary>
    public string? ShimDll { get; set; }

    /// <summary>Folder the shim DLL was installed into.</summary>
    public string? ShimDir { get; set; }

    /// <summary>Pre-existing IFEO Debugger value, restored when the hook is removed.</summary>
    public string? PreviousDebugger { get; set; }

    /// <summary>
    /// Optional JSON switch file used by some CEF wrappers instead of the
    /// standard Chromium command line. The launch hook inserts the DevTools
    /// port here before starting the app.
    /// </summary>
    public string? OverridesFile { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public string ResolvedScriptsDir
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(ScriptsDir)) return ScriptsDir!;
            return Grapple.Core.Paths.DefaultScriptsDir(Name);
        }
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsElectron => AppTypes.IsElectron(Type);
}

public sealed class DetectedApp
{
    public string Exe { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string Type { get; set; } = "webview2";
    public bool Verified { get; set; } = true;
    public string InstallDir { get; set; } = "";
    public string? AppRoot { get; set; }
    public string? OverridesFile { get; set; }
    public List<string> Match { get; set; } = new();
    public List<string> Exclude { get; set; } = new() { "devtools://*", "chrome-extension://*", "about:blank" };
}
