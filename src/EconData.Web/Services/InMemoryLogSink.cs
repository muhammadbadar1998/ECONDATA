using System.Collections.Concurrent;
using NLog;
using NLog.Targets;

namespace EconData.Web.Services;

/// <summary>
/// NLog target that keeps a bounded in-memory feed for the dashboard's job log.
/// Registered as an extra target so the same events also go to the log files.
/// </summary>
public sealed class InMemoryLogSink : TargetWithLayout
{
    private readonly ConcurrentQueue<LogEntry> _queue = new();
    private readonly int _capacity = 500;
    private long _sequence;
    private string? _jobId;

    /// <summary>Tags subsequent entries with the job that is starting.</summary>
    public void BeginJob(string jobId) => Volatile.Write(ref _jobId, jobId);

    /// <summary>Clears the tag when that job finishes; a newer job's tag is left intact.</summary>
    public void EndJob(string jobId)
    {
        if (string.Equals(Volatile.Read(ref _jobId), jobId, StringComparison.Ordinal))
        {
            Volatile.Write(ref _jobId, null);
        }
    }

    protected override void Write(LogEventInfo logEvent)
    {
        var message = logEvent.Exception is null
            ? logEvent.FormattedMessage
            : $"{logEvent.FormattedMessage}{Environment.NewLine}{logEvent.Exception}";
        var entry = new LogEntry(
            Interlocked.Increment(ref _sequence),
            logEvent.TimeStamp,
            logEvent.Level.Name,
            message,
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
