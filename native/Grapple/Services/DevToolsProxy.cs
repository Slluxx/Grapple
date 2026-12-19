using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace Grapple.Services;

/// <summary>
/// A tiny local WebSocket relay for the DevTools frontend.
///
/// CEF's debugging server negotiates WebSocket extensions poorly: a browser
/// DevTools page opens its socket with permessage-deflate, while a plain CDP
/// client does not. The relay deliberately negotiates no extensions and copies
/// frames unchanged, so the frontend works with every bundled Chromium.
/// </summary>
public sealed class DevToolsProxy : IDisposable
{
    private static readonly ConcurrentDictionary<string, DevToolsProxy> Cache = new(StringComparer.Ordinal);
    private const string WebSocketGuid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";

    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly string _targetHost;
    private readonly int _targetPort;
    private readonly string _targetPath;

    public int Port { get; }

    private DevToolsProxy(Uri target)
    {
        _targetHost = target.Host;
        _targetPort = target.Port;
        _targetPath = target.PathAndQuery;
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _ = Task.Run(AcceptLoopAsync);
    }

    public static int GetOrStart(string targetWs)
    {
        var uri = targetWs.Contains("://", StringComparison.Ordinal)
            ? new Uri(targetWs)
            : new Uri("ws://" + targetWs);
        var key = uri.ToString();
        var proxy = Cache.GetOrAdd(key, _ => new DevToolsProxy(uri));
        return proxy.Port;
    }

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch
            {
                continue;
            }

            _ = Task.Run(() => HandleClientAsync(client));
        }
    }

    private async Task HandleClientAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                client.NoDelay = true;
                var clientStream = client.GetStream();
                var request = await ReadHeadersAsync(clientStream, _cts.Token).ConfigureAwait(false);
                if (request is null)
                    return;

                var key = HeaderValue(request, "Sec-WebSocket-Key");
                if (string.IsNullOrWhiteSpace(key))
                {
                    await WriteAsciiAsync(clientStream,
                        "HTTP/1.1 400 Bad Request\r\nConnection: close\r\n\r\n",
                        _cts.Token).ConfigureAwait(false);
                    return;
                }

                using var upstream = new TcpClient();
                await upstream.ConnectAsync(_targetHost, _targetPort, _cts.Token).ConfigureAwait(false);
                upstream.NoDelay = true;
                var upstreamStream = upstream.GetStream();

                var upstreamKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));
                var requestText =
                    $"GET {_targetPath} HTTP/1.1\r\n" +
                    $"Host: {_targetHost}:{_targetPort}\r\n" +
                    "Upgrade: websocket\r\n" +
                    "Connection: Upgrade\r\n" +
                    $"Sec-WebSocket-Key: {upstreamKey}\r\n" +
                    "Sec-WebSocket-Version: 13\r\n" +
                    "\r\n";
                await WriteAsciiAsync(upstreamStream, requestText, _cts.Token).ConfigureAwait(false);

                var response = await ReadHeadersAsync(upstreamStream, _cts.Token).ConfigureAwait(false);
                if (response is null || !response.StartsWith("HTTP/1.1 101", StringComparison.OrdinalIgnoreCase))
                {
                    await WriteAsciiAsync(clientStream,
                        "HTTP/1.1 502 Bad Gateway\r\nConnection: close\r\n\r\n",
                        _cts.Token).ConfigureAwait(false);
                    return;
                }

                var accept = Convert.ToBase64String(
                    SHA1.HashData(Encoding.ASCII.GetBytes(key.Trim() + WebSocketGuid)));
                var responseText =
                    "HTTP/1.1 101 Switching Protocols\r\n" +
                    "Upgrade: websocket\r\n" +
                    "Connection: Upgrade\r\n" +
                    $"Sec-WebSocket-Accept: {accept}\r\n" +
                    "\r\n";
                await WriteAsciiAsync(clientStream, responseText, _cts.Token).ConfigureAwait(false);

                var up = PumpAsync(clientStream, upstreamStream, _cts.Token);
                var down = PumpAsync(upstreamStream, clientStream, _cts.Token);
                await Task.WhenAny(up, down).ConfigureAwait(false);
            }
            catch
            {
                // The frontend closed, the app exited, or the target disappeared.
            }
        }
    }

    private static async Task PumpAsync(NetworkStream from, NetworkStream to, CancellationToken token)
    {
        var buffer = new byte[16 * 1024];
        try
        {
            while (!token.IsCancellationRequested)
            {
                var read = await from.ReadAsync(buffer, token).ConfigureAwait(false);
                if (read <= 0) return;
                await to.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                await to.FlushAsync(token).ConfigureAwait(false);
            }
        }
        catch
        {
            // normal close
        }
    }

    private static async Task<string?> ReadHeadersAsync(NetworkStream stream, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        var data = new List<byte>(1024);
        var buffer = new byte[1];
        try
        {
            while (data.Count < 16 * 1024)
            {
                var read = await stream.ReadAsync(buffer, timeout.Token).ConfigureAwait(false);
                if (read <= 0) return null;
                data.Add(buffer[0]);
                if (data.Count >= 4 &&
                    data[^4] == (byte)'\r' && data[^3] == (byte)'\n' &&
                    data[^2] == (byte)'\r' && data[^1] == (byte)'\n')
                    return Encoding.ASCII.GetString(data.ToArray());
            }
        }
        catch
        {
            return null;
        }
        return null;
    }

    private static string? HeaderValue(string headers, string name)
    {
        foreach (var line in headers.Split("\r\n"))
        {
            var index = line.IndexOf(':');
            if (index <= 0) continue;
            if (!line[..index].Trim().Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
            return line[(index + 1)..].Trim();
        }
        return null;
    }

    private static async Task WriteAsciiAsync(NetworkStream stream, string text, CancellationToken token)
    {
        var bytes = Encoding.ASCII.GetBytes(text);
        await stream.WriteAsync(bytes, token).ConfigureAwait(false);
        await stream.FlushAsync(token).ConfigureAwait(false);
    }

    public void Dispose()
    {
        _cts.Cancel();
        _listener.Stop();
    }
}
