using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Grapple.Core;

namespace Grapple.Injection;

public sealed class CdpException : Exception
{
    public CdpException(string message) : base(message) { }
}

/// <summary>
/// Minimal Chrome DevTools Protocol client. Requests are correlated by id, events
/// are dispatched one by one on a dedicated task so handlers may await freely.
/// </summary>
public sealed class CdpClient : IAsyncDisposable
{
    private readonly ClientWebSocket _ws;
    private readonly SemaphoreSlim _sendGate = new(1, 1);
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> _pending = new();
    private readonly Channel<(string Method, JsonElement Params, string? SessionId)> _events =
        Channel.CreateUnbounded<(string, JsonElement, string?)>();
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _receiveTask;
    private readonly Task _eventTask;
    private int _nextId;
    private int _closed;

    public event Func<string, JsonElement, string?, Task>? EventReceived;
    public event Action? Closed;

    public bool IsClosed => Volatile.Read(ref _closed) != 0;

    private CdpClient(ClientWebSocket ws)
    {
        _ws = ws;
        _receiveTask = Task.Run(ReceiveLoopAsync);
        _eventTask = Task.Run(EventLoopAsync);
    }

    public static async Task<CdpClient> ConnectAsync(string url, CancellationToken ct = default)
    {
        var ws = new ClientWebSocket();
        ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(10);
        await ws.ConnectAsync(new Uri(url), ct);
        return new CdpClient(ws);
    }

    public Task<JsonElement> SendAsync(string method, object? parameters = null, string? sessionId = null,
        CancellationToken ct = default)
    {
        if (IsClosed) throw new InvalidOperationException("CDP connection is closed");

        var id = Interlocked.Increment(ref _nextId);
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;

        var message = BuildMessage(id, method, parameters, sessionId);
        var bytes = Encoding.UTF8.GetBytes(message);

        _ = SendCoreAsync(bytes, id, tcs, ct);
        return tcs.Task;
    }

    /// <summary>
    /// Queues a command and waits only until its bytes are on the wire. Useful for
    /// paused targets: some domains answer only after the debugger resumes, so the
    /// caller can send the resume command before awaiting the responses.
    /// </summary>
    public async Task<Task<JsonElement>> SendQueuedAsync(string method, object? parameters = null,
        string? sessionId = null, CancellationToken ct = default)
    {
        if (IsClosed) throw new InvalidOperationException("CDP connection is closed");

        var id = Interlocked.Increment(ref _nextId);
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;

        var message = BuildMessage(id, method, parameters, sessionId);
        var bytes = Encoding.UTF8.GetBytes(message);

        await SendCoreAsync(bytes, id, tcs, ct).ConfigureAwait(false);
        return tcs.Task;
    }

    private async Task SendCoreAsync(byte[] bytes, int id, TaskCompletionSource<JsonElement> tcs, CancellationToken ct)
    {
        try
        {
            await _sendGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await _ws.SendAsync(bytes, WebSocketMessageType.Text, true, ct).ConfigureAwait(false);
            }
            finally
            {
                _sendGate.Release();
            }
        }
        catch (Exception ex)
        {
            if (_pending.TryRemove(id, out var pending)) pending.TrySetException(ex);
        }
    }

    private static string BuildMessage(int id, string method, object? parameters, string? sessionId)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteNumber("id", id);
            writer.WriteString("method", method);
            if (parameters is not null)
            {
                writer.WritePropertyName("params");
                JsonSerializer.Serialize(writer, parameters, parameters.GetType(), Json.Options);
            }
            if (!string.IsNullOrEmpty(sessionId)) writer.WriteString("sessionId", sessionId);
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private async Task ReceiveLoopAsync()
    {
        var buffer = new byte[64 * 1024];
        using var message = new MemoryStream();

        try
        {
            while (!_cts.IsCancellationRequested)
            {
                message.SetLength(0);
                WebSocketReceiveResult result;
                do
                {
                    result = await _ws.ReceiveAsync(new ArraySegment<byte>(buffer), _cts.Token).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        Shutdown();
                        return;
                    }
                    message.Write(buffer, 0, result.Count);
                    if (message.Length > 32 * 1024 * 1024) break;
                } while (!result.EndOfMessage);

                var text = Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length);
                HandleMessage(text);
            }
        }
        catch
        {
            // fall through to shutdown
        }
        finally
        {
            Shutdown();
        }
    }

    private void HandleMessage(string text)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(text);
        }
        catch
        {
            return;
        }

        using (document)
        {
            var root = document.RootElement;

            if (root.TryGetProperty("id", out var idElement) && idElement.TryGetInt32(out var id))
            {
                if (!_pending.TryRemove(id, out var pending)) return;
                if (root.TryGetProperty("error", out var error))
                {
                    pending.TrySetException(new CdpException(error.ToString()));
                }
                else
                {
                    pending.TrySetResult(root.TryGetProperty("result", out var result) ? result.Clone() : default);
                }
                return;
            }

            if (!root.TryGetProperty("method", out var methodElement)) return;
            var method = methodElement.GetString() ?? "";
            var parameters = root.TryGetProperty("params", out var p) ? p.Clone() : default;
            string? sessionId = root.TryGetProperty("sessionId", out var s) ? s.GetString() : null;

            _events.Writer.TryWrite((method, parameters, sessionId));
        }
    }

    private async Task EventLoopAsync()
    {
        try
        {
            await foreach (var (method, parameters, sessionId) in _events.Reader.ReadAllAsync(_cts.Token))
            {
                var handler = EventReceived;
                if (handler is null) continue;
                try
                {
                    await handler(method, parameters, sessionId).ConfigureAwait(false);
                }
                catch
                {
                    // a broken handler must not stop the event loop
                }
            }
        }
        catch
        {
            // cancelled
        }
    }

    private void Shutdown()
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0) return;
        try { _cts.Cancel(); } catch { /* ignore */ }
        foreach (var pending in _pending.Values)
            pending.TrySetException(new InvalidOperationException("CDP connection closed"));
        _pending.Clear();
        _events.Writer.TryComplete();

        try { Closed?.Invoke(); } catch { /* ignore */ }
    }

    public void Dispose()
    {
        try
        {
            _cts.Cancel();
            if (_ws.State == WebSocketState.Open)
            {
                _ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None)
                    .Wait(500);
            }
            _ws.Dispose();
        }
        catch
        {
            // ignore
        }
        Shutdown();
    }

    public async ValueTask DisposeAsync()
    {
        Dispose();
        try { await Task.WhenAll(_receiveTask, _eventTask).WaitAsync(TimeSpan.FromSeconds(1)); } catch { /* ignore */ }
    }
}
