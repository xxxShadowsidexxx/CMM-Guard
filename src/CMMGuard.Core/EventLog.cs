using System.ComponentModel;
using System.Text.Json;
using System.Threading.Channels;

namespace CMMGuard.Core;

public enum Severity { Debug, Info, Warn, Error }

public sealed record LogEvent(DateTimeOffset Timestamp, Severity Level, string Component, Guid? Operation,
    string Step, string Message, string? Detail)
{
    public string Summary => $"{Timestamp.ToLocalTime():yyyy-MM-dd HH:mm:ss.fff} {Level.ToString().ToUpperInvariant(),-5} " +
        $"{Component} [{Operation?.ToString() ?? "—"}] {Step}: {Message}";
    public string FullText => Detail is null ? Summary : Summary + Environment.NewLine + Detail;
}

public sealed class EventLog : IAsyncDisposable
{
    private sealed record Write(LogEvent? Event, TaskCompletionSource? Barrier = null);

    private static readonly JsonSerializerOptions PersistenceOptions = new() { IgnoreReadOnlyProperties = true };

    private readonly object gate = new();
    private readonly Queue<LogEvent> recent = new();
    private readonly AsyncLocal<Guid?> operation = new();
    private readonly Channel<Write> writes = Channel.CreateUnbounded<Write>(new() { SingleReader = true });
    private readonly Task writer;
    private readonly int capacity;
    private string? storageError;

    public EventLog(Func<string> logDirectory, int capacity = 1000)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        this.capacity = capacity;
        writer = Task.Run(() => Persist(logDirectory));
    }

    public event Action<LogEvent>? Added;
    public string? StorageError => Volatile.Read(ref storageError);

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

        Publish(new(DateTimeOffset.UtcNow, severity, component, Operation, step, message, detail), persist: true);
    }

    public Task FlushAsync()
    {
        var barrier = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!writes.Writer.TryWrite(new(null, barrier)))
            barrier.TrySetResult();
        return barrier.Task;
    }

    public static string Render(IEnumerable<LogEvent> events, bool redacted) =>
        string.Join(Environment.NewLine, events.Select(e => redacted ? e.Summary : e.FullText));

    private void Publish(LogEvent entry, bool persist)
    {
        lock (gate)
        {
            recent.Enqueue(entry);
            if (recent.Count > capacity)
                recent.Dequeue();
            if (persist)
                writes.Writer.TryWrite(new(entry));
            Added?.Invoke(entry);
        }
    }

    private async Task Persist(Func<string> logDirectory)
    {
        string? directory = null;
        try
        {
            directory = logDirectory();
            Directory.CreateDirectory(directory);
            RejectReparsePoint(directory);
            foreach (var file in Directory.EnumerateFiles(directory, "cmmguard-*.log"))
            {
                RejectReparsePoint(file);
                if (File.GetLastWriteTimeUtc(file) < DateTime.UtcNow.AddDays(-14))
                    File.Delete(file);
            }
        }
        catch (Exception ex)
        {
            StorageFailure(ex);
            directory = null;
        }

        await foreach (var item in writes.Reader.ReadAllAsync())
        {
            try
            {
                if (item.Event is { } entry && directory is not null)
                {
                    var path = Path.Combine(directory, $"cmmguard-{entry.Timestamp:yyyyMMdd}.log");
                    if (File.Exists(path))
                    {
                        RejectReparsePoint(path);
                        if (new FileInfo(path).Length >= 4 * 1024 * 1024)
                        {
                            var archive = Path.Combine(directory, $"cmmguard-{entry.Timestamp:yyyyMMdd}-previous.log");
                            File.Move(path, archive, overwrite: true);
                        }
                    }
                    using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
                    JsonSerializer.Serialize(stream, entry, PersistenceOptions);
                    stream.WriteByte((byte)'\n');
                    stream.Flush(flushToDisk: entry.Level >= Severity.Warn ||
                        entry.Step is "JournalPersisted" or "DisableRequested" or "RestoreRequested");
                }
            }
            catch (Exception ex)
            {
                StorageFailure(ex);
            }
            finally
            {
                item.Barrier?.TrySetResult();
            }
        }
    }

    private void StorageFailure(Exception error)
    {
        if (Interlocked.CompareExchange(ref storageError, "File logging is unavailable. The live log remains available.", null) is not null)
            return;
        Publish(new(DateTimeOffset.UtcNow, Severity.Error, "Logging", null, "FileWriteFailed",
            $"{StorageError} [{error.GetType().Name}; HRESULT 0x{error.HResult:X8}]", error.ToString()), persist: false);
    }

    private static void RejectReparsePoint(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new UnauthorizedAccessException("Log storage contains a reparse point.");
    }

    public async ValueTask DisposeAsync()
    {
        writes.Writer.TryComplete();
        await writer.ConfigureAwait(false);
    }
}
