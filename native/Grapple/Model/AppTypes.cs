namespace Grapple.Model;

/// <summary>The desktop UI engines Grapple knows how to reach over DevTools.</summary>
public static class AppTypes
{
    public const string Electron = "electron";
    public const string WebView2 = "webview2";
    public const string Cef = "cef";
    public const string QtWebEngine = "qtwebengine";

    public static bool IsElectron(string? type) =>
        string.Equals(type, Electron, StringComparison.OrdinalIgnoreCase);

    public static bool IsWebView2(string? type) =>
        string.Equals(type, WebView2, StringComparison.OrdinalIgnoreCase);

    public static string Label(string? type) => type?.ToLowerInvariant() switch
    {
        Electron => "Electron app",
        WebView2 => "WebView2 / Tauri app",
        Cef => "CEF / NW.js app",
        QtWebEngine => "Qt WebEngine app",
        _ => "Desktop app",
    };
}
