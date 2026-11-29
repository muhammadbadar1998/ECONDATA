using System.Collections.Concurrent;
using Serilog.Core;
using Serilog.Events;

namespace EconData.Web.Services;

public sealed class InMemoryLogSink : ILogEventSink
{
    private readonly ConcurrentQueue<LogEntry> _queue = new();
    private readonly int _capacity = 500;
    private long _sequence;
    private string? _jobId;

    /// <summary>Tags subsequent entries with the job that is starting.</summary>
    public void BeginJob(string jobId) => Volatile.Write(ref _jobId, jobId);

    public void Emit(LogEvent logEvent)
    {
        var entry = new LogEntry(
            Interlocked.Increment(ref _sequence),
            logEvent.Timestamp,
            logEvent.Level.ToString(),
            logEvent.RenderMessage(),
            Volatile.Read(ref _jobId));
        _queue.Enqueue(entry);
        while (_queue.Count > _capacity && _queue.TryDequeue(out _))
        {
            // Trim oldest
        }
    }

    public IReadOnlyList<LogEntry> Snapshot(long sinceSequence)
        => SnapshotEntries(entry => entry.Sequence > sinceSequence);

    /// <summary>Entries emitted while <paramref name="jobId"/> was the active job.</summary>
    public IReadOnlyList<LogEntry> Snapshot(string jobId, long sinceSequence)
        => SnapshotEntries(entry => entry.Sequence > sinceSequence
            && string.Equals(entry.JobId, jobId, StringComparison.Ordinal));

    private List<LogEntry> SnapshotEntries(Func<LogEntry, bool> predicate)
    {
        var list = new List<LogEntry>(_queue.Count);
        foreach (var entry in _queue)
        {
            if (predicate(entry))
            {
                list.Add(entry);
            }
        }
        return list;
    }
}
