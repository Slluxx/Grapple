using Grapple.Core;
using Grapple.Model;

namespace Grapple.Services;

public sealed class SessionState
{
    public int Pid { get; set; }
    public int Port { get; set; }
    public string? Browser { get; set; }
    public string? StartedAt { get; set; }
    public string? UpdatedAt { get; set; }
    public bool Injecting { get; set; }
    public bool SafeMode { get; set; }
    public string? Error { get; set; }
    public List<string> Scripts { get; set; } = new();
    public List<PageState> Pages { get; set; } = new();
    public List<ScriptErrorState> ScriptErrors { get; set; } = new();
}

public sealed class PageState
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Url { get; set; } = "";
    public bool Injected { get; set; }
    public bool DocumentStart { get; set; }
}

public sealed class ScriptErrorState
{
    public string Script { get; set; } = "";
    public string Message { get; set; } = "";
    public string? Stack { get; set; }
    public string Time { get; set; } = DateTime.UtcNow.ToString("o");
}

public static class StateStore
{
    public static SessionState? Read(Profile profile) =>
        Json.Read<SessionState>(Paths.StatePath(profile.Name));

    public static void Write(Profile profile, SessionState state)
    {
        state.UpdatedAt = DateTime.UtcNow.ToString("o");
        Json.Write(Paths.StatePath(profile.Name), state);
    }

    public static void Clear(Profile profile)
    {
        try
        {
            var file = Paths.StatePath(profile.Name);
            if (File.Exists(file)) File.Delete(file);
        }
        catch
        {
            // ignore
        }
    }
}
