using System.IO;
using System.Text.Json;
using MyCat.CatCore;

namespace MyCat.WindowsShell;

internal sealed class AgentSessionMonitor
{
    private readonly AgentActivityTracker _tracker = new();
    private readonly Dictionary<string, Cursor> _files = new(StringComparer.OrdinalIgnoreCase);
    private bool _initialized;
    public string SessionsDirectory { get; } = new CodexActivityMonitor().SessionsDirectory;
    public bool IsAvailable => Directory.Exists(SessionsDirectory);
    public bool Working => _tracker.Working;
    public bool NeedsApproval => _tracker.NeedsApproval;
    public AgentUsage? Usage => _tracker.Usage;
    public AgentNotice? TakeNotice() => _tracker.TakeNotice();

    public void Poll(DateTimeOffset now)
    {
        if (!IsAvailable) { _tracker.Expire(now, TimeSpan.Zero); return; }
        try
        {
            foreach (var path in Directory.EnumerateFiles(SessionsDirectory, "*.jsonl", SearchOption.AllDirectories))
            {
                try
                {
                    var info = new FileInfo(path);
                    if (now - info.LastWriteTimeUtc > TimeSpan.FromHours(12)) continue;
                    if (!_files.TryGetValue(path, out var cursor))
                    {
                        _files[path] = cursor = new Cursor(Path.GetFileNameWithoutExtension(path));
                        // Existing files discovered on startup are replayed silently.
                        cursor.ReplayThrough = _initialized ? 0 : info.Length;
                    }
                    using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    if (stream.Length < cursor.Offset) cursor.Offset = 0;
                    stream.Position = cursor.Offset;
                    // Only consume complete UTF-8 lines. A writer may still be appending the last line.
                    using var buffer = new MemoryStream();
                    int b;
                    while ((b = stream.ReadByte()) >= 0)
                    {
                        if (b != '\n') { buffer.WriteByte((byte)b); continue; }
                        try { using var doc = JsonDocument.Parse(buffer.ToArray()); Process(doc.RootElement, cursor, _initialized && stream.Position > cursor.ReplayThrough); }
                        catch (JsonException) { }
                        cursor.Offset = stream.Position;
                        buffer.SetLength(0);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            _initialized = true;
            _tracker.Expire(now, TimeSpan.FromHours(2));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private void Process(JsonElement root, Cursor cursor, bool notify)
    {
        if (!root.TryGetProperty("timestamp", out var stamp) || !DateTimeOffset.TryParse(stamp.GetString(), out var at)
            || !root.TryGetProperty("payload", out var payload) || payload.ValueKind != JsonValueKind.Object) return;
        var type = root.TryGetProperty("type", out var outer) ? outer.GetString() : null;
        var kind = payload.TryGetProperty("type", out var inner) ? inner.GetString() : null;
        if (type != "event_msg") return;
        if (kind == "token_count" && root.TryGetProperty("rate_limits", out var limits) && limits.ValueKind == JsonValueKind.Object)
        {
            var p = Window(limits, "primary"); var s = Window(limits, "secondary");
            if (p.Used is not null || s.Used is not null)
                _tracker.ObserveUsage(new(p.Used, p.Minutes, p.Reset, s.Used, s.Minutes, s.Reset, at));
        }
        AgentPhase? phase = kind switch
        {
            "task_started" or "turn_started" => AgentPhase.Working,
            "task_complete" or "turn_completed" => AgentPhase.Completed,
            "turn_aborted" or "task_aborted" => AgentPhase.Interrupted,
            "task_failed" or "turn_failed" => AgentPhase.Failed,
            "approval_requested" or "exec_approval_request" or "apply_patch_approval_request" => AgentPhase.NeedsApproval,
            "approval_resolved" => AgentPhase.Working,
            _ => null
        };
        if (phase is { } next) _tracker.Observe(cursor.Id, next, at, notify);
        else if (cursor.Phase is { } active && kind == "token_count") _tracker.Observe(cursor.Id, active, at, false);
        if (phase is { } pPhase) cursor.Phase = pPhase is AgentPhase.Working or AgentPhase.NeedsApproval ? pPhase : null;
    }

    private static (double? Used, int? Minutes, DateTimeOffset? Reset) Window(JsonElement limits, string key)
    {
        if (!limits.TryGetProperty(key, out var w) || w.ValueKind != JsonValueKind.Object) return default;
        double? used = w.TryGetProperty("used_percent", out var u) && u.TryGetDouble(out var d) && d >= 0 && d <= 100 ? d : null;
        int? minutes = w.TryGetProperty("window_minutes", out var m) && m.TryGetInt32(out var n) && n > 0 ? n : null;
        DateTimeOffset? reset = w.TryGetProperty("resets_at", out var r) && r.TryGetInt64(out var t) && t >= 0 && t <= 253402300799 ? DateTimeOffset.FromUnixTimeSeconds(t) : null;
        return (used, minutes, reset);
    }

    private sealed class Cursor(string id)
    {
        public string Id { get; } = id;
        public long ReplayThrough { get; set; }
        public long Offset { get; set; }
        public AgentPhase? Phase { get; set; }
    }
}
