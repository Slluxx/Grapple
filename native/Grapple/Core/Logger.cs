using System.Text;

namespace Grapple.Core;

/// <summary>Line based logger. One file per app; failures never break injection.</summary>
public sealed class Logger
{
    private readonly object _gate = new();
    private readonly string _file;

    public Logger(string file)
    {
        _file = file;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            Roll();
        }
        catch
        {
            // Logging must never take the app down.
        }
    }

    public void Info(string message) => Write("INF", message);
    public void Warn(string message) => Write("WRN", message);
    public void Error(string message) => Write("ERR", message);

    private void Write(string level, string message)
    {
        var line = $"{DateTime.Now:HH:mm:ss.fff} {level} {message}";
        lock (_gate)
        {
            try
            {
                File.AppendAllText(_file, line + Environment.NewLine, Encoding.UTF8);
                Roll();
            }
            catch
            {
                // ignore
            }
        }
    }

    private void Roll()
    {
        try
        {
            var info = new FileInfo(_file);
            if (!info.Exists || info.Length < 2 * 1024 * 1024) return;
            var backup = _file + ".1";
            File.Delete(backup);
            File.Move(_file, backup);
        }
        catch
        {
            // ignore
        }
    }

}

public static class AppLog
{
    private static readonly Lazy<Logger> Instance = new(() => new Logger(Paths.GlobalLog));

    public static void Info(string message) => Instance.Value.Info(message);
    public static void Warn(string message) => Instance.Value.Warn(message);
    public static void Error(string message) => Instance.Value.Error(message);
}
