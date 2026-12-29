namespace MyCat.CatCore;

public enum AgentPhase { Working, NeedsApproval, Completed, Failed, Interrupted }

public sealed record AgentUsage(double? PrimaryUsed, int? PrimaryMinutes, DateTimeOffset? PrimaryReset,
    double? SecondaryUsed, int? SecondaryMinutes, DateTimeOffset? SecondaryReset, DateTimeOffset ObservedAt);

public sealed record AgentNotice(string SessionId, AgentPhase Phase, DateTimeOffset At);

public sealed class AgentActivityTracker
{
    private readonly Dictionary<string, Session> _sessions = new();
    private readonly Queue<AgentNotice> _notices = new();
    public AgentUsage? Usage { get; private set; }
    public bool Working => _sessions.Values.Any(s => s.Phase == AgentPhase.Working);
    public bool NeedsApproval => _sessions.Values.Any(s => s.Phase == AgentPhase.NeedsApproval);

    public void Observe(string id, AgentPhase phase, DateTimeOffset at, bool notify = true)
    {
        if (_sessions.TryGetValue(id, out var previous))
        {
            if (at < previous.At) return;
            if (previous.Phase == phase) { _sessions[id] = new(phase, at); return; }
        }
        _sessions[id] = new(phase, at);
        if (notify && phase is AgentPhase.Completed or AgentPhase.Failed or AgentPhase.NeedsApproval)
            _notices.Enqueue(new(id, phase, at));
    }

    public void ObserveUsage(AgentUsage usage)
    {
        if (Usage is null || usage.ObservedAt >= Usage.ObservedAt) Usage = usage;
    }

    public void Expire(DateTimeOffset now, TimeSpan timeout)
    {
        foreach (var (id, session) in _sessions.ToArray())
            if (session.Phase is AgentPhase.Working or AgentPhase.NeedsApproval && now - session.At > timeout)
                Observe(id, AgentPhase.Interrupted, now, false);
    }

    public AgentNotice? TakeNotice() => _notices.TryDequeue(out var notice) ? notice : null;
    private sealed record Session(AgentPhase Phase, DateTimeOffset At);
}
