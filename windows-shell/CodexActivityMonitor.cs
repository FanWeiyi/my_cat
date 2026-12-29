using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MyCat.WindowsShell;

internal enum CodexActivityState
{
    Unavailable,
    Idle,
    Working,
    NeedsApproval
}

internal readonly record struct CodexUsageSnapshot(
    int PrimaryRemainingPercent,
    DateTimeOffset? PrimaryResetsAt,
    int? SecondaryRemainingPercent,
    DateTimeOffset? SecondaryResetsAt);

internal readonly record struct CodexActivitySnapshot(
    CodexActivityState State,
    DateTimeOffset ChangedAt,
    CodexUsageSnapshot? Usage);

internal sealed class CodexActivityMonitor : IDisposable
{
    private static readonly TimeSpan ActiveSessionFreshness = TimeSpan.FromHours(12);
    private static readonly Regex EscalatedPermissionPattern = new(
        "sandbox_permissions\\s*[\\\"']?\\s*:\\s*[\\\"']require_escalated[\\\"']",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private readonly string _sessionsDirectory;
    private readonly Dictionary<string, SessionCursor> _sessions = new(StringComparer.OrdinalIgnoreCase);
    private CodexActivitySnapshot _snapshot = new(CodexActivityState.Unavailable, DateTimeOffset.MinValue, null);

    public CodexActivityMonitor()
    {
        _sessionsDirectory = ResolveSessionsDirectory();
    }

    public string SessionsDirectory => _sessionsDirectory;

    public bool IsAvailable => Directory.Exists(_sessionsDirectory);

    public CodexActivitySnapshot Poll()
    {
        if (!Directory.Exists(_sessionsDirectory))
        {
            return SetSnapshot(CodexActivityState.Unavailable, DateTimeOffset.Now, null);
        }

        try
        {
            var cutoff = DateTime.Now - ActiveSessionFreshness;
            foreach (var path in Directory.EnumerateFiles(_sessionsDirectory, "*.jsonl", SearchOption.AllDirectories))
            {
                var info = new FileInfo(path);
                if (info.LastWriteTime < cutoff)
                {
                    continue;
                }

                if (!_sessions.TryGetValue(path, out var cursor))
                {
                    cursor = new SessionCursor();
                    _sessions.Add(path, cursor);
                }

                ReadNewEvents(path, cursor);
            }

            var activeSessions = _sessions.Values
                .Where(session => session.TaskActive)
                .ToArray();
            IEnumerable<SessionCursor> relevantSessions = activeSessions.Length > 0
                ? activeSessions
                : _sessions.Values;
            var latest = relevantSessions
                .Where(session => session.LastEventAt != DateTimeOffset.MinValue)
                .OrderByDescending(session => session.LastEventAt)
                .FirstOrDefault();
            if (latest is null)
            {
                return SetSnapshot(CodexActivityState.Idle, DateTimeOffset.Now, null);
            }

            var state = activeSessions.Any(session => session.PendingApprovalCallIds.Count > 0)
                ? CodexActivityState.NeedsApproval
                : activeSessions.Length > 0
                    ? CodexActivityState.Working
                    : CodexActivityState.Idle;
            return SetSnapshot(state, latest.LastEventAt, latest.Usage);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            AppLogger.LogException("CodexActivityReadFailed", ex);
            return _snapshot;
        }
    }

    public void Dispose()
    {
        _sessions.Clear();
    }

    private static string ResolveSessionsDirectory()
    {
        var customHome = Environment.GetEnvironmentVariable("MYCAT_CODEX_HOME");
        if (!string.IsNullOrWhiteSpace(customHome))
        {
            return Path.Combine(Environment.ExpandEnvironmentVariables(customHome), "sessions");
        }

        var codexHome = Environment.GetEnvironmentVariable("CODEX_HOME");
        if (!string.IsNullOrWhiteSpace(codexHome))
        {
            return Path.Combine(Environment.ExpandEnvironmentVariables(codexHome), "sessions");
        }

        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(profile, ".codex", "sessions");
    }

    private CodexActivitySnapshot SetSnapshot(
        CodexActivityState state,
        DateTimeOffset changedAt,
        CodexUsageSnapshot? usage)
    {
        if (_snapshot.State != state || _snapshot.Usage != usage)
        {
            _snapshot = new CodexActivitySnapshot(state, changedAt, usage);
        }

        return _snapshot;
    }

    private static void ReadNewEvents(string path, SessionCursor cursor)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length < cursor.Position)
        {
            cursor.Position = 0;
            cursor.Reset();
        }

        stream.Position = cursor.Position;
        using var reader = new StreamReader(stream, leaveOpen: true);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            ProcessLine(line, cursor);
        }

        cursor.Position = stream.Position;
    }

    private static void ProcessLine(string line, SessionCursor cursor)
    {
        using var document = JsonDocument.Parse(line);
        var root = document.RootElement;
        if (root.TryGetProperty("timestamp", out var timestamp)
            && timestamp.ValueKind is JsonValueKind.String
            && DateTimeOffset.TryParse(timestamp.GetString(), out var eventAt))
        {
            cursor.LastEventAt = eventAt;
        }

        if (!root.TryGetProperty("type", out var outerType)
            || !root.TryGetProperty("payload", out var payload))
        {
            return;
        }

        var outer = outerType.GetString();
        var inner = payload.TryGetProperty("type", out var innerType) ? innerType.GetString() : null;
        if (outer == "event_msg")
        {
            if (inner == "token_count")
            {
                cursor.Usage = ReadUsage(payload);
            }

            if (inner is "task_started" or "turn_started" or "response.in_progress")
            {
                cursor.TaskActive = true;
                cursor.PendingApprovalCallIds.Clear();
            }
            else if (inner is "task_complete" or "turn_completed" or "response.completed")
            {
                cursor.TaskActive = false;
                cursor.PendingApprovalCallIds.Clear();
            }

            return;
        }

        if (outer != "response_item")
        {
            return;
        }

        if (inner == "custom_tool_call")
        {
            var input = payload.TryGetProperty("input", out var inputElement) ? inputElement.GetString() : null;
            var callId = payload.TryGetProperty("call_id", out var callElement) ? callElement.GetString() : null;
            if (!string.IsNullOrWhiteSpace(callId)
                && input is not null
                && EscalatedPermissionPattern.IsMatch(input))
            {
                cursor.PendingApprovalCallIds.Add(callId);
            }
        }
        else if (inner == "custom_tool_call_output"
                 && payload.TryGetProperty("call_id", out var outputCallElement))
        {
            var callId = outputCallElement.GetString();
            if (!string.IsNullOrWhiteSpace(callId))
            {
                cursor.PendingApprovalCallIds.Remove(callId);
            }
        }
    }

    private static CodexUsageSnapshot? ReadUsage(JsonElement payload)
    {
        if (!payload.TryGetProperty("rate_limits", out var rateLimits)
            || !rateLimits.TryGetProperty("primary", out var primary)
            || !TryReadRemaining(primary, out var primaryRemaining, out var primaryReset))
        {
            return null;
        }

        int? secondaryRemaining = null;
        DateTimeOffset? secondaryReset = null;
        if (rateLimits.TryGetProperty("secondary", out var secondary)
            && secondary.ValueKind is JsonValueKind.Object
            && TryReadRemaining(secondary, out var parsedRemaining, out var parsedReset))
        {
            secondaryRemaining = parsedRemaining;
            secondaryReset = parsedReset;
        }

        return new CodexUsageSnapshot(primaryRemaining, primaryReset, secondaryRemaining, secondaryReset);
    }

    private static bool TryReadRemaining(
        JsonElement window,
        out int remaining,
        out DateTimeOffset? resetsAt)
    {
        remaining = 0;
        resetsAt = null;
        if (!window.TryGetProperty("used_percent", out var usedElement)
            || !usedElement.TryGetDouble(out var used))
        {
            return false;
        }

        remaining = Math.Clamp((int)Math.Round(100 - used), 0, 100);
        if (window.TryGetProperty("resets_at", out var resetElement)
            && resetElement.TryGetInt64(out var unixSeconds))
        {
            resetsAt = DateTimeOffset.FromUnixTimeSeconds(unixSeconds).ToLocalTime();
        }

        return true;
    }

    private sealed class SessionCursor
    {
        public long Position { get; set; }
        public bool TaskActive { get; set; }
        public DateTimeOffset LastEventAt { get; set; }
        public CodexUsageSnapshot? Usage { get; set; }
        public HashSet<string> PendingApprovalCallIds { get; } = new(StringComparer.Ordinal);

        public void Reset()
        {
            TaskActive = false;
            LastEventAt = DateTimeOffset.MinValue;
            Usage = null;
            PendingApprovalCallIds.Clear();
        }
    }
}
