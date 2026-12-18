namespace Grapple.Core;

/// <summary>Single instance guard for the UI. A second start just reveals the existing window.</summary>
public sealed class SingleInstance : IDisposable
{
    private readonly Mutex _mutex;
    private readonly EventWaitHandle _show;
    private readonly CancellationTokenSource _cts = new();

    public bool IsFirst { get; }

    private SingleInstance(Mutex mutex, EventWaitHandle show, bool isFirst)
    {
        _mutex = mutex;
        _show = show;
        IsFirst = isFirst;
        if (isFirst)
        {
            _show.Reset();
            _ = Task.Run(Watch);
        }
    }

    public static SingleInstance Acquire(string name)
    {
        var mutex = new Mutex(initiallyOwned: true, $"Local\\{name}.Mutex", out var created);
        var show = new EventWaitHandle(false, EventResetMode.AutoReset, $"Local\\{name}.Show");
        return new SingleInstance(mutex, show, created);
    }

    public void SignalExisting() => _show.Set();

    private void Watch()
    {
        while (!_cts.IsCancellationRequested)
        {
            if (_show.WaitOne(500)) OnShowRequested?.Invoke();
        }
    }

    /// <summary>Raised on a background thread when another instance asks to show the window.</summary>
    public event Action? OnShowRequested;

    public void Dispose()
    {
        _cts.Cancel();
        try { _mutex.ReleaseMutex(); } catch { /* ignore */ }
        _mutex.Dispose();
        _show.Dispose();
    }
}
