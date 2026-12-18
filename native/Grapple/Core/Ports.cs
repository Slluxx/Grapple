using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace Grapple.Core;

public static class Ports
{
    /// <summary>Ask the OS for a free loopback port.</summary>
    public static int Free()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    /// <summary>Quick check whether a Chromium DevTools endpoint answers on this port.</summary>
    public static bool IsAlive(int port, int timeoutMs = 150)
    {
        if (port <= 0) return false;
        try
        {
            using var client = new TcpClient();
            var task = client.ConnectAsync(IPAddress.Loopback, port);
            if (!task.Wait(timeoutMs)) return false;
            return client.Connected;
        }
        catch
        {
            return false;
        }
    }

    public static JsonElement? GetJson(int port, string path, int timeoutMs = 1500)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromMilliseconds(timeoutMs) };
            var text = http.GetStringAsync($"http://127.0.0.1:{port}{path}").GetAwaiter().GetResult();
            using var doc = JsonDocument.Parse(text);
            return doc.RootElement.Clone();
        }
        catch
        {
            return null;
        }
    }

    public static JsonElement? Version(int port, int timeoutMs = 1500) =>
        GetJson(port, "/json/version", timeoutMs);

    public static JsonElement? Targets(int port, int timeoutMs = 1500) =>
        GetJson(port, "/json/list", timeoutMs);
}
