using Grapple.Core;
using Grapple.Model;

namespace Grapple.Services;

public sealed class ControlCommand
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Type { get; set; } = "";
    public string? TargetId { get; set; }
}

/// <summary>
/// Tiny file-based command channel from the manager UI to an already running
/// host. The host polls this file; writing a new command is atomic enough for
/// the small UI actions it carries.
/// </summary>
public static class ControlStore
{
    public static void Send(Profile profile, string type, string? targetId = null)
    {
        try
        {
            Json.Write(Paths.CommandPath(profile.Name), new ControlCommand
            {
                Type = type,
                TargetId = targetId,
            });
        }
        catch
        {
            // The app may have gone away between reading state and clicking.
        }
    }

    public static ControlCommand? Take(Profile profile)
    {
        var file = Paths.CommandPath(profile.Name);
        var pending = file + ".taken";
        var moved = false;
        try
        {
            if (!File.Exists(file)) return null;
            // Move first so a command written while we read is not deleted.
            File.Move(file, pending, true);
            moved = true;
            var command = Json.Read<ControlCommand>(pending);
            try { File.Delete(pending); } catch { /* ignore */ }
            return command;
        }
        catch
        {
            if (moved)
            {
                try { File.Delete(pending); } catch { /* ignore */ }
            }
            return null;
        }
    }
}
