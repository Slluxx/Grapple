using System.Text.Json;
using Grapple.Core;
using Grapple.Model;
using Grapple.Services;

namespace Grapple.Injection;

/// <summary>
/// One session per running app. Attaches to the DevTools port opened by the
/// launch hook or DLL shim, injects the user's bundle at document-start, and
/// hot-reloads scripts while the app runs.
/// </summary>
public sealed class InjectionSession : IDisposable
{
    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        UseProxy = false,
        ConnectTimeout = TimeSpan.FromMilliseconds(300),
        PooledConnectionIdleTimeout = TimeSpan.FromSeconds(2),
    })
    {
        Timeout = TimeSpan.FromMilliseconds(300),
    };
    private sealed class PageSession
    {
        public string SessionId { get; init; } = "";
        public string TargetId { get; init; } = "";
        public string Url { get; set; } = "";
        public string Title { get; set; } = "";
        public bool DocumentStart { get; set; }
        public int InjectCount { get; set; }
        public string? MainFrameId { get; set; }
        public string? ScriptId { get; set; }
        // CEF pages are driven through their own page WebSocket. Other
        // engines keep using the browser WebSocket plus flat sessions.
        public CdpClient? Client { get; init; }
    }

    private readonly Profile _profile;
    private readonly Logger _log;
    private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    private readonly CancellationTokenSource _cts = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, PageSession> _sessions = new(StringComparer.Ordinal);
    private readonly object _gate = new();
    private readonly SessionState _state = new();

    private CdpClient? _cdp;
    private string _browserWsUrl = "";
    private string _bundle = "";
    private FileSystemWatcher? _watcher;
    private System.Threading.Timer? _reloadTimer;
    private int _port;
    private readonly int? _fallbackPort;
    private bool _stopping;
    private bool _cleanupDone;
    private DateTime _lastStateWrite = DateTime.MinValue;

    public InjectionSession(Profile profile, int port, int? fallbackPort = null)
    {
        _profile = profile;
        _log = new Logger(Paths.LogPath(profile.Name));
        _port = port;
        _fallbackPort = fallbackPort;
    }

    private string GuardedBundle =>
        "if (typeof window.grapple === 'undefined') {\n" + _bundle + "\n}";

    private string GuardedBundleResult =>
        GuardedBundle + "\ntypeof window.grapple !== 'undefined'";

    /// <summary>
    /// Attach to an app that was started by the launch hook or DLL shim. The
    /// hook already picked the port; this process only injects and stays alive.
    /// </summary>
    public async Task RunAttachedAsync()
    {
        Directory.CreateDirectory(Paths.ProfileDir(_profile.Name));
        _clock.Restart();

        _bundle = Bundle.Build(_profile, out var scriptNames);
        _state.Port = _port;
        _state.StartedAt = DateTime.UtcNow.ToString("o");
        _state.Scripts = scriptNames;
        _state.SafeMode = _profile.SafeMode;
        _state.Injecting = true;
        if (_profile.Console) _log.Info("console logging is on");
        if (_profile.SafeMode) _log.Warn("safe mode: user scripts are disabled");
        WriteState(force: true);

        try
        {
            await ConnectAsync();
            StartWatching();

            if (ProcessUtil.Pid(_profile.Exe) is { } pid)
            {
                _state.Pid = pid;
                WriteState(force: true);
            }

            _log.Info($"host attached to pid {_state.Pid} (port {_port}, {scriptNames.Count} script(s))");
            if (string.Equals(_profile.Type, "cef", StringComparison.OrdinalIgnoreCase))
                await MonitorCefAsync();
            else
                await MonitorAsync();
        }
        catch (OperationCanceledException)
        {
            // normal shutdown
        }
        catch (Exception ex)
        {
            _log.Error(ex.Message);
            _state.Error = ex.Message;
            WriteState(force: true);
        }
        finally
        {
            Cleanup();
        }
    }

    /// <summary>Poll the DevTools endpoint aggressively so we attach before the first window exists.</summary>
    private async Task ConnectAsync()
    {
        var deadline = DateTime.UtcNow.AddSeconds(25);
        var startedAt = DateTime.UtcNow;
        var fallbackAt = startedAt.AddMilliseconds(1200);
        var connected = false;

        while (DateTime.UtcNow < deadline && !_cts.IsCancellationRequested)
        {
            // The Discord stub exits right after spawning the real app, so only
            // give up when no process of this app is alive anymore.
            if (DateTime.UtcNow > startedAt.AddSeconds(2) && !ProcessUtil.IsRunning(_profile.Exe))
            {
                throw new InvalidOperationException("The app exited before its DevTools port became ready.");
            }

            var got = await TryDevToolsAsync(_port).ConfigureAwait(false);

            // A few CEF apps build their own switch list and ignore the
            // requested port, opening CEF's default 9222 instead. Give the
            // requested port a head start, then try the fallback.
            if (!got && _fallbackPort is int fallback && fallback != _port &&
                DateTime.UtcNow >= fallbackAt)
            {
                got = await TryDevToolsAsync(fallback).ConfigureAwait(false);
                if (got) _port = fallback;
            }

            if (got)
            {
                connected = true;
                _log.Info($"port ready at {_clock.ElapsedMilliseconds} ms");
                break;
            }

            await Task.Delay(4, _cts.Token).ConfigureAwait(false);
        }

        if (!connected) throw new InvalidOperationException("The app never opened its DevTools endpoint.");

        // CEF behaves best without a browser-level agent: connecting one while
        // the first window is being created can stall its frame targets, and
        // holding target sessions makes Steam show a debugger infobar. Use a
        // page WebSocket per target instead. They are discovered from /json/list
        // over plain HTTP, which does not create an agent connection.
        if (string.Equals(_profile.Type, "cef", StringComparison.OrdinalIgnoreCase))
        {
            _log.Info($"connected to {_state.Browser ?? "CEF"} at {_clock.ElapsedMilliseconds} ms");
            return;
        }

        await ConnectClientAsync().ConfigureAwait(false);
        _log.Info($"connected to {_state.Browser ?? "DevTools"} at {_clock.ElapsedMilliseconds} ms");
    }

    private async Task<bool> TryDevToolsAsync(int port)
    {
        try
        {
            using var response = await Http.GetAsync($"http://127.0.0.1:{port}/json/version", _cts.Token)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return false;

            var text = await response.Content.ReadAsStringAsync(_cts.Token).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(text);
            if (!doc.RootElement.TryGetProperty("webSocketDebuggerUrl", out var ws) ||
                ws.GetString() is not { Length: > 0 } url)
                return false;

            _browserWsUrl = url;
            _port = port;
            _state.Port = port;
            if (doc.RootElement.TryGetProperty("Browser", out var browser))
                _state.Browser = browser.GetString();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private async Task ConnectClientAsync()
    {
        var client = await CdpClient.ConnectAsync(_browserWsUrl, _cts.Token).ConfigureAwait(false);
        client.EventReceived += OnEventAsync;
        client.Closed += OnClosed;
        _cdp = client;

        await client.SendAsync("Target.setDiscoverTargets", new { discover = true }, null, _cts.Token);
        // CEF can create its UI target before it delivers attachedToTarget and
        // then leave that target waiting for a debugger. Pausing new targets is
        // not reliable there, so attach without holding the first document.
        var pauseOnStart = !string.Equals(_profile.Type, "cef", StringComparison.OrdinalIgnoreCase);
        await client.SendAsync("Target.setAutoAttach",
            new { autoAttach = true, waitForDebuggerOnStart = pauseOnStart, flatten = true }, null, _cts.Token);
        _log.Info($"auto-attach armed at {_clock.ElapsedMilliseconds} ms");
    }

    private void OnClosed()
    {
        if (_stopping || _cts.IsCancellationRequested) return;
        _ = Task.Run(ReconnectLoopAsync);
    }

    private async Task ReconnectLoopAsync()
    {
        for (var attempt = 0; attempt < 40 && !_cts.IsCancellationRequested; attempt++)
        {
            await Task.Delay(500, _cts.Token).ConfigureAwait(false);
            if (!ProcessUtil.IsRunning(_profile.Exe)) return;

            try
            {
                var version = Ports.Version(_port);
                if (version is { } v && v.TryGetProperty("webSocketDebuggerUrl", out var ws) &&
                    ws.GetString() is { Length: > 0 } url)
                {
                    _browserWsUrl = url;
                }

                await ConnectClientAsync().ConfigureAwait(false);
                _log.Info("reconnected");
                return;
            }
            catch
            {
                // keep trying
            }
        }
    }

    private async Task MonitorAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(1000, _cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            try
            {
                if (!ProcessUtil.IsRunning(_profile.Exe)) return;
            }
            catch
            {
                // ignore, try again next tick
            }

            await ReconcilePagesAsync().ConfigureAwait(false);
            await ProcessControlAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// CEF page targets are discovered over HTTP and driven through their own
    /// page WebSocket. The browser endpoint is never given an agent session, so
    /// CEF can create its first window normally.
    /// </summary>
    private async Task MonitorCefAsync()
    {
        var nextReconcile = DateTime.UtcNow.AddSeconds(1);
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                if (!ProcessUtil.IsRunning(_profile.Exe)) return;
            }
            catch
            {
                // ignore, try again next tick
            }

            await ScanCefTargetsAsync().ConfigureAwait(false);

            if (DateTime.UtcNow >= nextReconcile)
            {
                await ReconcilePagesAsync().ConfigureAwait(false);
                nextReconcile = DateTime.UtcNow.AddSeconds(1);
            }

            await ProcessControlAsync().ConfigureAwait(false);

            try
            {
                await Task.Delay(200, _cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task ScanCefTargetsAsync()
    {
        var targets = new List<(string Id, string Url, string Title, string WebSocketUrl)>();
        try
        {
            using var response = await Http.GetAsync($"http://127.0.0.1:{_port}/json/list", _cts.Token)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return;

            var text = await response.Content.ReadAsStringAsync(_cts.Token).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return;

            foreach (var target in doc.RootElement.EnumerateArray())
            {
                var type = target.TryGetProperty("type", out var typeElement) ? typeElement.GetString() : null;
                if (!string.Equals(type, "page", StringComparison.OrdinalIgnoreCase)) continue;

                var id = target.TryGetProperty("id", out var idElement) ? idElement.GetString() : null;
                var ws = target.TryGetProperty("webSocketDebuggerUrl", out var wsElement)
                    ? wsElement.GetString()
                    : null;
                if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(ws)) continue;

                var title = target.TryGetProperty("title", out var titleElement)
                    ? titleElement.GetString() ?? ""
                    : "";
                if (string.Equals(title, "SharedJSContext", StringComparison.OrdinalIgnoreCase)) continue;
                // CEF creates a lot of hidden about:blank helper targets. The
                // real window gets a title once it exists, so wait for one
                // instead of attaching to every transient helper context.
                if (string.IsNullOrWhiteSpace(title)) continue;

                var url = target.TryGetProperty("url", out var urlElement)
                    ? urlElement.GetString() ?? ""
                    : "";
                if (IsExcluded(url)) continue;

                targets.Add((id, url, title, ws));
            }
        }
        catch
        {
            // endpoint may be between navigations
            return;
        }

        var live = targets.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var session in _sessions.Values.Where(s => s.Client is not null))
        {
            if (!live.Contains(session.TargetId)) RemoveCefPage(session);
        }

        foreach (var target in targets)
        {
            if (_sessions.TryGetValue(target.Id, out var existing))
            {
                if ((!string.IsNullOrEmpty(target.Url) && !string.Equals(existing.Url, target.Url, StringComparison.Ordinal)) ||
                    (!string.IsNullOrEmpty(target.Title) && !string.Equals(existing.Title, target.Title, StringComparison.Ordinal)))
                {
                    existing.Url = target.Url;
                    existing.Title = target.Title;
                    WriteState();
                }
                continue;
            }

            await AttachCefPageAsync(target.Id, target.Url, target.Title, target.WebSocketUrl).ConfigureAwait(false);
        }
    }

    private async Task AttachCefPageAsync(string targetId, string url, string title, string webSocketUrl)
    {
        CdpClient? client = null;
        try
        {
            client = await CdpClient.ConnectAsync(webSocketUrl, _cts.Token).ConfigureAwait(false);
            var session = new PageSession
            {
                SessionId = targetId,
                TargetId = targetId,
                Url = url,
                Title = title,
                Client = client,
            };

            if (!_sessions.TryAdd(targetId, session))
            {
                await client.DisposeAsync().ConfigureAwait(false);
                return;
            }

            client.EventReceived += (method, parameters, _) => OnEventAsync(method, parameters, targetId);
            client.Closed += () => RemoveCefPage(session);

            var added = await client.SendAsync("Page.addScriptToEvaluateOnNewDocument",
                    new { source = GuardedBundle }, null, _cts.Token)
                .WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            if (added.TryGetProperty("identifier", out var identifier))
                session.ScriptId = identifier.GetString();
            await client.SendAsync("Runtime.addBinding",
                    new { name = "__grappleDevTools" }, null, _cts.Token)
                .WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            await client.SendAsync("Runtime.addBinding",
                    new { name = "__grappleHost" }, null, _cts.Token)
                .WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            await client.SendAsync("Runtime.enable", null, null, _cts.Token)
                .WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            await client.SendAsync("Page.enable", null, null, _cts.Token)
                .WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);

            try
            {
                var frameTree = await client.SendAsync("Page.getFrameTree", null, null, _cts.Token)
                    .WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
                if (frameTree.TryGetProperty("frameTree", out var tree) &&
                    tree.TryGetProperty("frame", out var frame) &&
                    frame.TryGetProperty("id", out var frameId))
                    session.MainFrameId = frameId.GetString();
            }
            catch
            {
                // frame events will fill this in
            }

            try
            {
                var result = await client.SendAsync("Runtime.evaluate",
                        new { expression = GuardedBundleResult, returnByValue = true }, null, _cts.Token)
                    .WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
                if (result.TryGetProperty("result", out var value) &&
                    value.TryGetProperty("value", out var injected) &&
                    injected.ValueKind == JsonValueKind.True)
                {
                    session.InjectCount++;
                    _log.Info($"injected {ShortUrl(url)} [live page] at {_clock.ElapsedMilliseconds} ms");
                }
            }
            catch
            {
                // the document may still be starting; reconciliation retries
            }

            WriteState(force: true);
        }
        catch (Exception ex)
        {
            if (client is not null)
            {
                _sessions.TryRemove(targetId, out _);
                try { await client.DisposeAsync().ConfigureAwait(false); } catch { /* ignore */ }
            }
            _log.Warn($"injection setup failed for {ShortUrl(url)}: {ex.Message}");
        }
    }

    private void RemoveCefPage(PageSession session)
    {
        if (_sessions.TryGetValue(session.TargetId, out var current) && ReferenceEquals(current, session))
        {
            if (_sessions.TryRemove(session.TargetId, out _))
            {
                try { session.Client?.DisposeAsync(); } catch { /* ignore */ }
                _log.Info("page closed");
                WriteState(force: true);
            }
        }
    }

    /// <summary>
    /// A page can be attached in the middle of a navigation before Chromium
    /// starts delivering events for its new document. Check once per second and
    /// inject into any page that still has no runtime.
    /// </summary>
    private async Task ReconcilePagesAsync()
    {
        foreach (var session in _sessions.Values)
        {
            if (_cts.IsCancellationRequested) return;

            var client = session.Client ?? _cdp;
            if (client is null || client.IsClosed) continue;

            try
            {
                var result = await SendPageAsync(session, "Runtime.evaluate",
                        new { expression = "typeof window.grapple", returnByValue = true })
                    .WaitAsync(TimeSpan.FromMilliseconds(750)).ConfigureAwait(false);

                if (!result.TryGetProperty("result", out var value) ||
                    !value.TryGetProperty("value", out var runtime) ||
                    runtime.ValueKind != JsonValueKind.String ||
                    !string.Equals(runtime.GetString(), "undefined", StringComparison.Ordinal))
                    continue;

                await RefreshDocumentStartAsync(session).ConfigureAwait(false);
                await InjectCurrentDocumentAsync(session, contextId: null).ConfigureAwait(false);
            }
            catch
            {
                // the page may be navigating or closing; try again next tick
            }
        }
    }

    private async Task OnEventAsync(string method, JsonElement parameters, string? sessionId)
    {
        try
        {
            switch (method)
            {
                case "Target.attachedToTarget":
                    await HandleAttachedAsync(parameters).ConfigureAwait(false);
                    break;
                case "Target.detachedFromTarget":
                    HandleDetached(parameters);
                    break;
                case "Target.targetInfoChanged":
                    HandleTargetInfoChanged(parameters);
                    break;
                case "Page.frameNavigated":
                    await HandleNavigatedAsync(parameters, sessionId).ConfigureAwait(false);
                    break;
                case "Runtime.executionContextCreated":
                    await HandleExecutionContextCreatedAsync(parameters, sessionId).ConfigureAwait(false);
                    break;
                case "Runtime.consoleAPICalled":
                    if (_profile.Console) HandleConsole(parameters);
                    break;
                case "Runtime.exceptionThrown":
                    HandleException(parameters);
                    break;
                case "Runtime.bindingCalled":
                    await HandleBindingAsync(parameters, sessionId).ConfigureAwait(false);
                    break;
            }
        }
        catch (Exception ex)
        {
            _log.Warn($"{method} failed: {ex.Message}");
        }
    }

    private async Task HandleAttachedAsync(JsonElement parameters)
    {
        if (!parameters.TryGetProperty("targetInfo", out var info)) return;
        var type = info.TryGetProperty("type", out var typeElement) ? typeElement.GetString() : null;
        var targetId = info.TryGetProperty("targetId", out var targetElement) ? targetElement.GetString() ?? "" : "";
        var url = info.TryGetProperty("url", out var urlElement) ? urlElement.GetString() ?? "" : "";
        var title = info.TryGetProperty("title", out var titleElement) ? titleElement.GetString() ?? "" : "";
        var sid = parameters.TryGetProperty("sessionId", out var sidElement) ? sidElement.GetString() ?? "" : "";
        var waiting = parameters.TryGetProperty("waitingForDebugger", out var waitingElement) &&
                      waitingElement.ValueKind == JsonValueKind.True;

        if (string.IsNullOrEmpty(sid)) return;

        if (!string.Equals(type, "page", StringComparison.OrdinalIgnoreCase))
        {
            if (waiting) await ResumeAsync(sid).ConfigureAwait(false);
            return;
        }

        // CEF's SharedJSContext is the hidden page that creates the visible
        // browser window. Keeping a debugger session on it makes some CEF
        // builds show "debugger paused on another tab" in the real window.
        if (string.Equals(title, "SharedJSContext", StringComparison.OrdinalIgnoreCase))
        {
            if (waiting) await ResumeAsync(sid).ConfigureAwait(false);
            if (_cdp is { IsClosed: false } detachClient)
            {
                try
                {
                    await detachClient.SendAsync("Target.detachFromTarget", new { sessionId = sid })
                        .WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
                }
                catch
                {
                    // keep the session if this Chromium cannot detach it
                }
            }
            return;
        }

        if (_sessions.Values.Any(s => string.Equals(s.TargetId, targetId, StringComparison.Ordinal)))
        {
            if (waiting) await ResumeAsync(sid).ConfigureAwait(false);
            return;
        }

        if (IsExcluded(url))
        {
            _log.Info($"skipped {ShortUrl(url)} (excluded by config)");
            if (waiting) await ResumeAsync(sid).ConfigureAwait(false);
            return;
        }

        var session = new PageSession
        {
            SessionId = sid,
            TargetId = targetId,
            Url = url,
            Title = title,
            DocumentStart = waiting,
        };
        _sessions[sid] = session;

        var cdp = _cdp;
        if (cdp is null) return;

        var resumed = false;
        try
        {
            // Register the document-start script before anything else. Some
            // domains only acknowledge commands once a paused renderer is
            // released, so resolution is handled separately from queueing.
            var addScript = await cdp.SendQueuedAsync("Page.addScriptToEvaluateOnNewDocument",
                new { source = GuardedBundle }, sid).ConfigureAwait(false);
            var addBinding = await cdp.SendQueuedAsync("Runtime.addBinding",
                new { name = "__grappleDevTools" }, sid).ConfigureAwait(false);
            var addHostBinding = await cdp.SendQueuedAsync("Runtime.addBinding",
                new { name = "__grappleHost" }, sid).ConfigureAwait(false);
            var runtimeEnable = await cdp.SendQueuedAsync("Runtime.enable", null, sid).ConfigureAwait(false);

            if (waiting)
            {
                await ResumeAsync(sid).ConfigureAwait(false);
                resumed = true;
            }

            var pageEnable = await cdp.SendQueuedAsync("Page.enable", null, sid).ConfigureAwait(false);

            if (!waiting && _profile.ReloadOnAttach)
            {
                await cdp.SendAsync("Page.reload", new { ignoreCache = false }, sid).ConfigureAwait(false);
            }
            else
            {
                // Also evaluate in the current document: if the page was already
                // navigating when it attached, the document-start script can miss
                // the first document. The runtime is idempotent.
                await cdp.SendAsync("Runtime.evaluate", new { expression = GuardedBundleResult }, sid).ConfigureAwait(false);
            }

            try
            {
                await Task.WhenAll(pageEnable, runtimeEnable, addScript, addBinding, addHostBinding)
                    .WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
            catch
            {
                // best effort: the commands were already queued in order
            }

            try
            {
                var added = await addScript.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
                if (added.TryGetProperty("identifier", out var identifier))
                    session.ScriptId = identifier.GetString();
            }
            catch
            {
                // the target may have navigated before the command was answered
            }

            try
            {
                var frameTree = await cdp.SendAsync("Page.getFrameTree", null, sid).ConfigureAwait(false);
                if (frameTree.TryGetProperty("frameTree", out var tree) &&
                    tree.TryGetProperty("frame", out var frame) &&
                    frame.TryGetProperty("id", out var frameId))
                    session.MainFrameId = frameId.GetString();
            }
            catch
            {
                // frame events will fill this in
            }
        }
        catch (Exception ex)
        {
            // Attaching in the middle of a navigation is normal; the
            // document-start script or the page reconciler handles it.
            if (!ex.Message.Contains("navigated or closed", StringComparison.OrdinalIgnoreCase))
                _log.Warn($"injection setup failed for {ShortUrl(url)}: {ex.Message}");
        }
        finally
        {
            if (waiting && !resumed) await ResumeAsync(sid).ConfigureAwait(false);
        }

        session.InjectCount++;
        _log.Info($"injected {ShortUrl(url)} [{(waiting ? "document-start" : "live page")}] at {_clock.ElapsedMilliseconds} ms");
        WriteState(force: true);
    }

    private void HandleDetached(JsonElement parameters)
    {
        if (!parameters.TryGetProperty("sessionId", out var sidElement)) return;
        var sid = sidElement.GetString();
        if (sid is null) return;
        if (_sessions.TryRemove(sid, out _))
        {
            _log.Info("page closed");
            WriteState(force: true);
        }
    }

    private void HandleTargetInfoChanged(JsonElement parameters)
    {
        if (!parameters.TryGetProperty("targetInfo", out var info)) return;
        var targetId = info.TryGetProperty("targetId", out var idElement) ? idElement.GetString() : null;
        var url = info.TryGetProperty("url", out var urlElement) ? urlElement.GetString() ?? "" : "";
        var title = info.TryGetProperty("title", out var titleElement) ? titleElement.GetString() ?? "" : "";
        if (targetId is null) return;

        foreach (var session in _sessions.Values.Where(s => s.TargetId == targetId))
        {
            session.Url = url;
            session.Title = title;
        }
        WriteState();
    }

    private async Task HandleNavigatedAsync(JsonElement parameters, string? sessionId)
    {
        if (sessionId is null || !_sessions.TryGetValue(sessionId, out var session)) return;
        if (!parameters.TryGetProperty("frame", out var frame)) return;

        // Only top-level frames matter for the visible URL.
        if (frame.TryGetProperty("parentId", out var parent) && parent.ValueKind == JsonValueKind.String) return;

        if (frame.TryGetProperty("id", out var frameId) && frameId.GetString() is { Length: > 0 } id)
            session.MainFrameId = id;

        var url = frame.TryGetProperty("url", out var urlElement) ? urlElement.GetString() ?? "" : "";
        var changed = !string.IsNullOrEmpty(url) && !string.Equals(url, session.Url, StringComparison.Ordinal);
        if (!string.IsNullOrEmpty(url)) session.Url = url;
        if (changed)
        {
            _log.Info($"navigated {ShortUrl(url)}");
            WriteState();
        }

        // A target can be attached while its first navigation is already in
        // flight, in which case the initial document-start registration is lost.
        // Replace it on every top-level navigation and inject into the new
        // execution context as soon as Chromium creates it.
        await RefreshDocumentStartAsync(session).ConfigureAwait(false);
    }

    private async Task RefreshDocumentStartAsync(PageSession session)
    {
        if (SessionClient(session) is null) return;

        try
        {
            if (!string.IsNullOrEmpty(session.ScriptId))
            {
                try
                {
                    await SendPageAsync(session, "Page.removeScriptToEvaluateOnNewDocument",
                            new { identifier = session.ScriptId })
                        .WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
                }
                catch
                {
                    // the old registration may already be gone
                }
                session.ScriptId = null;
            }

            // Bindings belong to the current renderer and may disappear after
            // a cross-document navigation, so restore it before the next page.
            try
            {
                await SendPageAsync(session, "Runtime.addBinding",
                        new { name = "__grappleDevTools" })
                    .WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
                await SendPageAsync(session, "Runtime.addBinding",
                        new { name = "__grappleHost" })
                    .WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
            catch
            {
                // already installed or the context is not ready yet
            }

            var added = await SendPageAsync(session, "Page.addScriptToEvaluateOnNewDocument",
                    new { source = GuardedBundle })
                .WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            if (added.TryGetProperty("identifier", out var identifier))
                session.ScriptId = identifier.GetString();
        }
        catch (Exception ex)
        {
            _log.Warn($"could not refresh document-start script: {ex.Message}");
        }
    }

    private async Task HandleExecutionContextCreatedAsync(JsonElement parameters, string? sessionId)
    {
        if (sessionId is null || !_sessions.TryGetValue(sessionId, out var session)) return;
        if (!parameters.TryGetProperty("context", out var context)) return;
        if (!context.TryGetProperty("auxData", out var aux)) return;

        if (!aux.TryGetProperty("isDefault", out var isDefault) ||
            isDefault.ValueKind != JsonValueKind.True)
            return;

        var frameId = aux.TryGetProperty("frameId", out var frameElement) ? frameElement.GetString() : null;
        if (string.IsNullOrEmpty(frameId) || !string.Equals(frameId, session.MainFrameId, StringComparison.Ordinal))
            return;

        long? contextId = null;
        if (context.TryGetProperty("id", out var idElement) && idElement.TryGetInt64(out var id))
            contextId = id;

        await InjectCurrentDocumentAsync(session, contextId).ConfigureAwait(false);
    }

    private async Task InjectCurrentDocumentAsync(PageSession session, long? contextId)
    {
        if (SessionClient(session) is null) return;

        // Guard against double execution when the document-start script already
        // ran. A contextId targets the exact new document, not the old one.
        var expression = GuardedBundleResult;

        for (var attempt = 0; attempt < 40; attempt++)
        {
            try
            {
                object args = contextId.HasValue
                    ? new { expression, contextId = contextId.Value, returnByValue = true }
                    : new { expression, returnByValue = true };

                var result = await SendPageAsync(session, "Runtime.evaluate", args)
                    .WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);

                if (result.TryGetProperty("result", out var value) &&
                    value.TryGetProperty("value", out var injected) &&
                    injected.ValueKind == JsonValueKind.True)
                {
                    session.InjectCount++;
                    _log.Info($"injected {ShortUrl(session.Url)} [new document] at {_clock.ElapsedMilliseconds} ms");
                    WriteState();
                    return;
                }
            }
            catch
            {
                // the new execution context may not be ready yet
            }

            await Task.Delay(50, _cts.Token).ConfigureAwait(false);
        }

        _log.Warn($"could not inject {ShortUrl(session.Url)} after navigation");
    }

    private void HandleConsole(JsonElement parameters)
    {
        if (!parameters.TryGetProperty("args", out var args) || args.ValueKind != JsonValueKind.Array) return;
        var parts = new List<string>();
        foreach (var arg in args.EnumerateArray())
        {
            if (arg.TryGetProperty("value", out var value))
            {
                parts.Add(value.ValueKind == JsonValueKind.String
                    ? value.GetString() ?? ""
                    : value.ToString());
            }
            else if (arg.TryGetProperty("description", out var description))
            {
                parts.Add(description.GetString() ?? "");
            }
        }

        var text = string.Join(" ", parts).Trim();
        if (text.Length == 0) return;

        // Drop the "%c ..." CSS style noise Chrome apps love to print.
        if (text.StartsWith("%c", StringComparison.Ordinal)) return;
        if (text.Contains("background:", StringComparison.OrdinalIgnoreCase) &&
            text.Contains("color:", StringComparison.OrdinalIgnoreCase) &&
            !text.Contains(' ')) return;

        _log.Info("page: " + text);
    }

    private void HandleException(JsonElement parameters)
    {
        if (!parameters.TryGetProperty("exceptionDetails", out var details)) return;
        var text = details.TryGetProperty("text", out var t) ? t.GetString() : null;
        var description = details.TryGetProperty("exception", out var ex) &&
                          ex.TryGetProperty("description", out var d)
            ? d.GetString()
            : null;
        var url = details.TryGetProperty("url", out var u) ? u.GetString() : null;
        var stack = description ?? "";
        var isGrapple = (url?.Contains("grapple://", StringComparison.OrdinalIgnoreCase) ?? false) ||
                        stack.Contains("grapple://", StringComparison.OrdinalIgnoreCase) ||
                        (text?.Contains("grapple://", StringComparison.OrdinalIgnoreCase) ?? false);
        if (!isGrapple && !_profile.Console) return;

        var message = text ?? description ?? "unknown";
        var script = ExtractScriptName(url, stack, text) ?? "page";
        _log.Warn(isGrapple ? $"script error [{script}]: {message}" : "page error: " + message);
        if (isGrapple) AddScriptError(script, message, stack);
    }

    private static string? ExtractScriptName(string? url, string? description, string? text)
    {
        foreach (var candidate in new[] { url, description, text })
        {
            if (string.IsNullOrEmpty(candidate)) continue;
            var index = candidate.IndexOf("grapple://", StringComparison.OrdinalIgnoreCase);
            if (index < 0) continue;
            var rest = candidate[(index + "grapple://".Length)..];
            var end = rest.IndexOfAny(new[] { ' ', '\n', '\r', '\t', ')' });
            if (end >= 0) rest = rest[..end];
            if (rest.Length > 0) return rest;
        }
        return null;
    }

    private void AddScriptError(string script, string message, string? stack)
    {
        lock (_gate)
        {
            _state.ScriptErrors.RemoveAll(error => error.Script == script && error.Message == message);
            _state.ScriptErrors.Add(new ScriptErrorState
            {
                Script = script,
                Message = message,
                Stack = stack,
                Time = DateTime.UtcNow.ToString("o"),
            });
            if (_state.ScriptErrors.Count > 50) _state.ScriptErrors.RemoveAt(0);
        }
        WriteState(force: true);
    }

    private async Task HandleBindingAsync(JsonElement parameters, string? sessionId)
    {
        var name = parameters.TryGetProperty("name", out var n) ? n.GetString() : null;
        if (sessionId is null || !_sessions.TryGetValue(sessionId, out var session)) return;

        if (string.Equals(name, "__grappleDevTools", StringComparison.Ordinal))
        {
            DevTools.Open(_profile, _port, session.TargetId);
            return;
        }
        if (!string.Equals(name, "__grappleHost", StringComparison.Ordinal)) return;

        var payload = parameters.TryGetProperty("payload", out var p) ? p.GetString() : null;
        if (string.IsNullOrWhiteSpace(payload)) return;

        try
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            var kind = root.TryGetProperty("kind", out var k) ? k.GetString() : null;
            var id = root.TryGetProperty("id", out var i) ? i.GetString() : null;
            var data = root.TryGetProperty("data", out var d) ? d : default;
            if (string.IsNullOrEmpty(kind)) return;

            switch (kind)
            {
                case "error":
                {
                    var script = data.ValueKind == JsonValueKind.Object && data.TryGetProperty("script", out var s)
                        ? s.GetString() ?? "script"
                        : "script";
                    var message = data.ValueKind == JsonValueKind.Object && data.TryGetProperty("message", out var m)
                        ? m.GetString() ?? "unknown error"
                        : "unknown error";
                    var stack = data.ValueKind == JsonValueKind.Object && data.TryGetProperty("stack", out var st)
                        ? st.GetString()
                        : null;
                    AddScriptError(script, message, stack);
                    _log.Warn($"script error [{script}]: {message}");
                    break;
                }
                case "storage:get":
                {
                    var key = GetString(data, "key");
                    var value = StorageStore.Get(_profile, key);
                    await ReplyAsync(session, id, new { ok = true, value }).ConfigureAwait(false);
                    break;
                }
                case "storage:set":
                {
                    var key = GetString(data, "key");
                    if (data.ValueKind == JsonValueKind.Object && data.TryGetProperty("value", out var value))
                        StorageStore.Set(_profile, key, value);
                    await ReplyAsync(session, id, new { ok = true }).ConfigureAwait(false);
                    break;
                }
                case "storage:remove":
                {
                    StorageStore.Remove(_profile, GetString(data, "key"));
                    await ReplyAsync(session, id, new { ok = true }).ConfigureAwait(false);
                    break;
                }
                case "storage:clear":
                {
                    StorageStore.Clear(_profile);
                    await ReplyAsync(session, id, new { ok = true }).ConfigureAwait(false);
                    break;
                }
                case "storage:keys":
                {
                    await ReplyAsync(session, id, new { ok = true, value = StorageStore.Keys(_profile) }).ConfigureAwait(false);
                    break;
                }
                case "bus:emit":
                {
                    var eventName = GetString(data, "event");
                    var value = data.ValueKind == JsonValueKind.Object && data.TryGetProperty("value", out var busValue)
                        ? busValue.GetRawText()
                        : "null";
                    await BroadcastBusAsync(eventName, value).ConfigureAwait(false);
                    break;
                }
            }
        }
        catch (Exception ex)
        {
            _log.Warn("host binding failed: " + ex.Message);
        }
    }

    private static string GetString(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value)
            ? value.GetString() ?? ""
            : "";

    private async Task ReplyAsync(PageSession session, string? id, object value)
    {
        if (string.IsNullOrEmpty(id)) return;
        var json = JsonSerializer.Serialize(value, Json.Options);
        var expression = "window.__grappleHostReply(" +
                         JsonSerializer.Serialize(id) + "," +
                         JsonSerializer.Serialize(json) + ")";
        try
        {
            await SendPageAsync(session, "Runtime.evaluate",
                    new { expression, returnByValue = true })
                .WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
        catch
        {
            // The page may have navigated while the request was in flight.
        }
    }

    private async Task BroadcastBusAsync(string eventName, string json)
    {
        PageSession[] sessions;
        lock (_gate) sessions = _sessions.Values.ToArray();
        var expression = "window.__grappleBusMessage(" +
                         JsonSerializer.Serialize(eventName) + "," +
                         JsonSerializer.Serialize(json) + ")";
        foreach (var session in sessions)
        {
            if (SessionClient(session) is null) continue;
            try
            {
                await SendPageAsync(session, "Runtime.evaluate",
                        new { expression, returnByValue = true })
                    .WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
            catch
            {
                // best effort broadcast
            }
        }
    }

    private async Task ResumeAsync(string sessionId)
    {
        try
        {
            if (_cdp is { IsClosed: false })
                await _cdp.SendAsync("Runtime.runIfWaitingForDebugger", null, sessionId)
                    .WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        }
        catch
        {
            // ignore
        }
    }

    private void StartWatching()
    {
        var dir = _profile.ResolvedScriptsDir;
        try
        {
            Directory.CreateDirectory(dir);
            _watcher = new FileSystemWatcher(dir)
            {
                Filter = "*.*",
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
            };
            _watcher.Changed += OnScriptFileChanged;
            _watcher.Created += OnScriptFileChanged;
            _watcher.Deleted += OnScriptFileChanged;
            _watcher.Renamed += OnScriptFileChanged;
            _watcher.EnableRaisingEvents = true;
            _log.Info($"watching {dir}");
        }
        catch (Exception ex)
        {
            _log.Warn("hot reload unavailable: " + ex.Message);
        }
    }

    private void OnScriptFileChanged(object sender, FileSystemEventArgs e)
    {
        if (e.Name is not null &&
            !(e.Name.EndsWith(".js", StringComparison.OrdinalIgnoreCase) ||
              e.Name.EndsWith(".cjs", StringComparison.OrdinalIgnoreCase) ||
              e.Name.EndsWith(".mjs", StringComparison.OrdinalIgnoreCase) ||
              e.Name.EndsWith(".css", StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        _reloadTimer ??= new System.Threading.Timer(_ => _ = ReloadAsync(), null,
            Timeout.Infinite, Timeout.Infinite);
        _reloadTimer.Change(250, Timeout.Infinite);
    }

    private async Task ReloadAsync()
    {
        try
        {
            RefreshProfileFromDisk();
            _bundle = Bundle.Build(_profile, out var names);
            lock (_gate)
            {
                _state.Scripts = names;
                _state.SafeMode = _profile.SafeMode;
                _state.ScriptErrors.Clear();
            }
            _log.Info($"hot reload: {names.Count} script(s)");

            PageSession[] sessions;
            lock (_gate) sessions = _sessions.Values.ToArray();

            foreach (var session in sessions)
            {
                if (SessionClient(session) is null) continue;
                try
                {
                    await SendPageAsync(session, "Runtime.evaluate",
                        new { expression = _bundle }).ConfigureAwait(false);
                    if (_profile.AutoReload)
                    {
                        await SendPageAsync(session, "Page.reload",
                            new { ignoreCache = false }).ConfigureAwait(false);
                    }
                }
                catch
                {
                    // page might have gone away
                }
            }

            WriteState(force: true);
        }
        catch (Exception ex)
        {
            _log.Warn("hot reload failed: " + ex.Message);
        }
    }

    private void RefreshProfileFromDisk()
    {
        var updated = ProfileStore.Find(_profile.Name);
        if (updated is null) return;
        var scriptsChanged = !string.Equals(_profile.ResolvedScriptsDir, updated.ResolvedScriptsDir,
            StringComparison.OrdinalIgnoreCase);
        _profile.ScriptsDir = updated.ScriptsDir;
        _profile.SafeMode = updated.SafeMode;
        _profile.ScriptOverrides = updated.ScriptOverrides;
        _profile.Group = updated.Group;
        _profile.Console = updated.Console;
        _profile.AutoReload = updated.AutoReload;
        _profile.ReloadOnAttach = updated.ReloadOnAttach;
        _profile.F12 = updated.F12;
        _profile.Match = updated.Match;
        _profile.Exclude = updated.Exclude;
        if (!scriptsChanged) return;
        try
        {
            _watcher?.Dispose();
            _watcher = null;
            StartWatching();
        }
        catch
        {
            // the next app launch will pick up the new folder
        }
    }

    private async Task ProcessControlAsync()
    {
        var command = ControlStore.Take(_profile);
        if (command is null) return;
        try
        {
            switch (command.Type)
            {
                case "reload-scripts":
                    await ReloadAsync().ConfigureAwait(false);
                    break;
                case "reload-page":
                    await ReloadPageAsync(command.TargetId).ConfigureAwait(false);
                    break;
                case "reload-all":
                    await ReloadAllPagesAsync().ConfigureAwait(false);
                    break;
            }
        }
        catch (Exception ex)
        {
            _log.Warn($"control command {command.Type} failed: {ex.Message}");
        }
    }

    private async Task ReloadPageAsync(string? targetId)
    {
        PageSession[] sessions;
        lock (_gate) sessions = _sessions.Values.ToArray();
        foreach (var session in sessions)
        {
            if (!string.IsNullOrEmpty(targetId) &&
                !string.Equals(session.TargetId, targetId, StringComparison.Ordinal) &&
                !string.Equals(session.SessionId, targetId, StringComparison.Ordinal))
                continue;
            if (SessionClient(session) is null) continue;
            try
            {
                await SendPageAsync(session, "Page.reload", new { ignoreCache = false }).ConfigureAwait(false);
                if (string.IsNullOrEmpty(targetId)) break;
            }
            catch
            {
                // page may be closing
            }
        }
    }

    private async Task ReloadAllPagesAsync()
    {
        PageSession[] sessions;
        lock (_gate) sessions = _sessions.Values.ToArray();
        foreach (var session in sessions)
        {
            if (SessionClient(session) is null) continue;
            try
            {
                await SendPageAsync(session, "Page.reload", new { ignoreCache = false }).ConfigureAwait(false);
            }
            catch
            {
                // page may be closing
            }
        }
    }

    private CdpClient? SessionClient(PageSession session)
    {
        var client = session.Client ?? _cdp;
        return client is { IsClosed: false } ? client : null;
    }

    private Task<JsonElement> SendPageAsync(PageSession session, string method, object? parameters,
        CancellationToken cancellationToken = default)
    {
        var client = SessionClient(session) ??
                     throw new InvalidOperationException("DevTools connection is not available.");
        // A page WebSocket has no flat session id; a browser WebSocket does.
        var sessionId = session.Client is null ? session.SessionId : null;
        return client.SendAsync(method, parameters, sessionId, cancellationToken);
    }

    private static bool MatchesUrl(string url, IEnumerable<string> patterns)
    {
        if (string.IsNullOrEmpty(url)) return false;
        foreach (var pattern in patterns)
        {
            if (Glob(url, pattern)) return true;
        }
        return false;
    }

    private static bool Glob(string text, string pattern)
    {
        if (string.IsNullOrEmpty(pattern)) return false;
        var regex = "^" + System.Text.RegularExpressions.Regex.Escape(pattern)
            .Replace("\\*", ".*")
            .Replace("\\?", ".") + "$";
        try
        {
            return System.Text.RegularExpressions.Regex.IsMatch(text, regex,
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private bool IsExcluded(string url)
    {
        if (string.IsNullOrEmpty(url)) return false;
        if (_profile.Match.Count > 0 && !MatchesUrl(url, _profile.Match)) return true;
        return MatchesUrl(url, _profile.Exclude);
    }

    private static string ShortUrl(string url)
    {
        if (string.IsNullOrEmpty(url)) return "(blank)";
        return url.Length <= 90 ? url : url[..87] + "...";
    }

    private void WriteState(bool force = false)
    {
        if (!force && (DateTime.UtcNow - _lastStateWrite).TotalMilliseconds < 150) return;
        _lastStateWrite = DateTime.UtcNow;

        lock (_gate)
        {
            _state.Pages = _sessions.Values
                .Select(s => new PageState
                {
                    Id = s.TargetId,
                    Title = s.Title,
                    Url = s.Url,
                    Injected = s.InjectCount > 0,
                    DocumentStart = s.DocumentStart,
                })
                .ToList();
            _state.SafeMode = _profile.SafeMode;
            try
            {
                StateStore.Write(_profile, _state);
            }
            catch
            {
                // ignore
            }
        }
    }

    private void Stop()
    {
        if (_stopping) return;
        _stopping = true;
        try { _cts.Cancel(); } catch { /* ignore */ }
    }

    private void Cleanup()
    {
        if (_cleanupDone) return;
        _cleanupDone = true;
        _stopping = true;
        try { _watcher?.Dispose(); } catch { /* ignore */ }
        try { _reloadTimer?.Dispose(); } catch { /* ignore */ }
        foreach (var session in _sessions.Values)
        {
            if (session.Client is null) continue;
            try { session.Client.Dispose(); } catch { /* ignore */ }
        }
        try { _cdp?.Dispose(); } catch { /* ignore */ }
        try { _cts.Cancel(); } catch { /* ignore */ }
        try
        {
            // Only remove the state file if it still belongs to this session;
            // a restart may already have written a newer one.
            var current = StateStore.Read(_profile);
            if (current is null || current.Port == _port) StateStore.Clear(_profile);
        }
        catch
        {
            // ignore
        }
        _log.Info($"{_profile.DisplayName} closed");
    }

    public void Dispose()
    {
        Stop();
        Cleanup();
        _cts.Dispose();
    }
}
