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
    public string? Error { get; set; }
    public List<string> Scripts { get; set; } = new();
    public List<PageState> Pages { get; set; } = new();
}

public sealed class PageState
{
    public string Url { get; set; } = "";
    public bool Injected { get; set; }
    public bool DocumentStart { get; set; }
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
            var path = Paths.StatePath(profile.Name);
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // ignore
        }
    }
}
