using EconData.Web.Services;
using NLog;

namespace EconData.Web.Tests;

public class InMemoryLogSinkTests
{
    [Fact]
    public void Emit_TrimsOldestEntriesAtCapacity()
    {
        var sink = new InMemoryLogSink();
        var logger = TestLog.For(sink);

        for (var index = 1; index <= 505; index++)
        {
            logger.Info("line {Index}", index);
        }

        var entries = sink.Snapshot(0);

        Assert.Equal(500, entries.Count);
        Assert.Equal(6, entries[0].Sequence);
        Assert.Equal(505, entries[^1].Sequence);
    }

    [Fact]
    public void SnapshotSince_ExcludesOlderEntries()
    {
        var sink = new InMemoryLogSink();
        var logger = TestLog.For(sink);

        logger.Info("one");
        logger.Info("two");
        logger.Info("three");

        var entries = sink.Snapshot(2);

        var entry = Assert.Single(entries);
        Assert.Equal(3, entry.Sequence);
        Assert.Equal("three", entry.Message);
    }

    [Fact]
    public void SnapshotByJob_ReturnsOnlyEntriesEmittedDuringThatJob()
    {
        var sink = new InMemoryLogSink();
        var logger = TestLog.For(sink);

        sink.BeginJob("first");
        logger.Info("during first");
        sink.BeginJob("second");
        logger.Info("during second");

        Assert.Equal("during first", Assert.Single(sink.Snapshot("first", 0)).Message);
        Assert.Equal("during second", Assert.Single(sink.Snapshot("second", 0)).Message);
        Assert.Empty(sink.Snapshot("missing", 0));
        Assert.Equal(2, sink.Snapshot(0).Count);
    }

    [Fact]
    public void ErrorWithException_IncludesExceptionDetail()
    {
        var sink = new InMemoryLogSink();
        var logger = TestLog.For(sink);

        logger.Error(new InvalidOperationException("boom-detail"), "failed");

        var entry = Assert.Single(sink.Snapshot(0));
        Assert.Contains("boom-detail", entry.Message, StringComparison.Ordinal);
        Assert.Contains("InvalidOperationException", entry.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void EndJob_ClearsTagButNotANewerJob()
    {
        var sink = new InMemoryLogSink();
        var logger = TestLog.For(sink);

        sink.BeginJob("first");
        logger.Info("during first");
        sink.EndJob("first");
        logger.Info("after first");
        sink.BeginJob("second");
        sink.EndJob("first");
        logger.Info("during second");

        Assert.Equal("during first", Assert.Single(sink.Snapshot("first", 0)).Message);
        Assert.Equal("during second", Assert.Single(sink.Snapshot("second", 0)).Message);
        var untagged = sink.Snapshot(0)
            .Where(entry => entry.JobId is null)
            .Select(entry => entry.Message)
            .ToList();
        Assert.Equal(new[] { "after first" }, untagged);
    }
}
