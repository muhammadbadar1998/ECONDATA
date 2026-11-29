using EconData.Web.Services;
using Serilog;

namespace EconData.Web.Tests;

public class InMemoryLogSinkTests
{
    [Fact]
    public void Emit_TrimsOldestEntriesAtCapacity()
    {
        var sink = new InMemoryLogSink();
        using var logger = new LoggerConfiguration().WriteTo.Sink(sink).CreateLogger();

        for (var index = 1; index <= 505; index++)
        {
            logger.Information("line {Index}", index);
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
        using var logger = new LoggerConfiguration().WriteTo.Sink(sink).CreateLogger();

        logger.Information("one");
        logger.Information("two");
        logger.Information("three");

        var entries = sink.Snapshot(2);

        var entry = Assert.Single(entries);
        Assert.Equal(3, entry.Sequence);
        Assert.Equal("three", entry.Message);
    }

    [Fact]
    public void SnapshotByJob_ReturnsOnlyEntriesEmittedDuringThatJob()
    {
        var sink = new InMemoryLogSink();
        using var logger = new LoggerConfiguration().WriteTo.Sink(sink).CreateLogger();

        sink.BeginJob("first");
        logger.Information("during first");
        sink.BeginJob("second");
        logger.Information("during second");

        Assert.Equal("during first", Assert.Single(sink.Snapshot("first", 0)).Message);
        Assert.Equal("during second", Assert.Single(sink.Snapshot("second", 0)).Message);
        Assert.Empty(sink.Snapshot("missing", 0));
        Assert.Equal(2, sink.Snapshot(0).Count);
    }
}
