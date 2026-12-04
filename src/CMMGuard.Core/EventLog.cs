using System.ComponentModel;

namespace CMMGuard.Core;

public enum Severity { Debug, Info, Warn, Error }

public sealed record LogEvent(DateTimeOffset Timestamp, Severity Level, string Component, Guid? Operation,
    string Step, string Message, string? Detail)
{
    public string Time => Timestamp.ToLocalTime().ToString("HH:mm:ss");
    public string LevelText => Level.ToString().ToUpperInvariant();
    public string Summary => $"{Timestamp.ToLocalTime():yyyy-MM-dd HH:mm:ss.fff} {LevelText,-5} " +
        $"{Component} [{Operation?.ToString() ?? "—"}] {Step}: {Message}";
    public string FullText => Detail is null ? Summary : Summary + Environment.NewLine + Detail;
}

/// <summary>
/// Thread-safe, in-memory event log shown in the main window. By design nothing is written to disk:
/// the user copies or exports the log explicitly. When the buffer is full, the oldest non-error record
/// is evicted first so ERROR records are not silently dropped.
/// </summary>
public sealed class EventLog
{
    private readonly object gate = new();
    private readonly LinkedList<LogEvent> recent = new();
    private readonly AsyncLocal<Guid?> operation = new();
    private readonly int capacity;

    public EventLog(int capacity = 2000)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        this.capacity = capacity;
    }

    public event Action<LogEvent>? Added;

    public Guid? Operation
    {
        get => operation.Value;
        set => operation.Value = value;
    }

    public LogEvent[] Snapshot()
    {
        lock (gate)
            return recent.ToArray();
    }

    public void Record(Severity severity, string component, string step, string message,
        string? detail = null, Exception? error = null)
    {
        if (error is not null)
        {
            // Keep user-facing text and the redacted export separate from raw exception data.
            for (Exception? current = error; current is not null; current = current.InnerException)
            {
                message += $" [{current.GetType().Name}; HRESULT 0x{current.HResult:X8}" +
                    (current is Win32Exception native ? $"; Win32 {native.NativeErrorCode}" : "") + "]";
            }
            detail = string.Join(Environment.NewLine, new[] { detail, error.ToString() }.Where(s => s is not null));
        }

        var entry = new LogEvent(DateTimeOffset.UtcNow, severity, component, Operation, step, message, detail);
        lock (gate)
        {
            recent.AddLast(entry);
            if (recent.Count > capacity)
            {
                var victim = recent.First;
                while (victim is not null && victim.Value.Level == Severity.Error)
                    victim = victim.Next;
                recent.Remove(victim ?? recent.First!);
            }
            Added?.Invoke(entry);
        }
    }

    public static string Render(IEnumerable<LogEvent> events, bool redacted) =>
        string.Join(Environment.NewLine, events.Select(e => redacted ? e.Summary : e.FullText));
}
