using DuckDB.NET.Data;
using EconData.Core.Analytics;
using Xunit;

namespace EconData.Tests;

public class GoldConnectionPoolTests : IDisposable
{
    private readonly string _dir;
    private readonly string _dbPath;

    public GoldConnectionPoolTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "econdata-pool-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _dbPath = Path.Combine(_dir, "gold.duckdb");
        using var connection = new DuckDBConnection($"Data Source={_dbPath}");
        connection.Open();
    }

    [Fact]
    public void RentsAndReusesIdleConnection()
    {
        using var pool = new GoldConnectionPool(_dbPath);

        var first = pool.Rent();
        pool.Return(first);
        var second = pool.Rent();

        Assert.Same(first, second);
        pool.Return(second);
    }

    [Fact]
    public async Task BoundsConcurrency()
    {
        using var pool = new GoldConnectionPool(_dbPath, maxConnections: 1);
        var first = pool.Rent();

        var pending = Task.Run(pool.Rent);
        await Task.Delay(100);
        Assert.False(pending.IsCompleted);

        pool.Return(first);
        var second = await pending;
        pool.Return(second);
    }

    [Fact]
    public void DisposesConnectionsReturnedAfterDispose()
    {
        var pool = new GoldConnectionPool(_dbPath);
        var rented = pool.Rent();

        pool.Dispose();
        pool.Return(rented);
    }

    [Fact]
    public void InvalidPathReleasesSlot()
    {
        var invalid = Path.Combine(_dbPath, "sub", "gold.duckdb");
        using var pool = new GoldConnectionPool(invalid, maxConnections: 1);

        Assert.ThrowsAny<Exception>(() => pool.Rent());
        // A second attempt proves the failed open released its slot instead of deadlocking.
        Assert.ThrowsAny<Exception>(() => pool.Rent());
    }

    [Fact]
    public void StampChangesWhenTheFileChanges()
    {
        var before = GoldFileStamp.Capture(_dbPath);
        Assert.True(before.Length >= 0);
        Assert.NotEqual(0, before.WriteTicks);
        Assert.Equal(-1, before.WalLength);
        Assert.Equal(-1, before.WalWriteTicks);

        File.SetLastWriteTimeUtc(_dbPath, DateTime.UtcNow.AddMinutes(1));
        var after = GoldFileStamp.Capture(_dbPath);

        Assert.NotEqual(before, after);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }

        GC.SuppressFinalize(this);
    }
}
