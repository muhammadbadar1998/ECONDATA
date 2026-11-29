using System.Collections.Concurrent;
using System.Data.Common;
using DuckDB.NET.Data;

namespace EconData.Core.Analytics;

/// <summary>
/// Identity of the gold database file. A rebuild swaps the file (and its WAL), so the
/// pool is recreated whenever any of these values change instead of serving a connection
/// that still points at the old inode.
/// </summary>
internal readonly record struct GoldFileStamp(
    long Length,
    long WriteTicks,
    long WalLength,
    long WalWriteTicks)
{
    public static GoldFileStamp Capture(string path)
    {
        var info = new FileInfo(path);
        var wal = new FileInfo(path + ".wal");
        return new GoldFileStamp(
            info.Exists ? info.Length : -1,
            info.Exists ? info.LastWriteTimeUtc.Ticks : -1,
            wal.Exists ? wal.Length : -1,
            wal.Exists ? wal.LastWriteTimeUtc.Ticks : -1);
    }
}

/// <summary>
/// Bounded pool of read-only DuckDB connections. Each rented connection is used by one
/// caller at a time; returns go back to the idle bag. The owning service must call
/// <see cref="Invalidate"/> when the underlying gold file changes.
/// </summary>
internal sealed class GoldConnectionPool : IDisposable
{
    private readonly string _connectionString;
    private readonly ConcurrentBag<DbConnection> _idle = new();
    private readonly SemaphoreSlim _slots;
    private volatile bool _disposed;

    public GoldConnectionPool(string dbPath, int maxConnections = 4)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dbPath);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxConnections, 1);
        _connectionString = $"Data Source={Path.GetFullPath(dbPath)};ACCESS_MODE=READ_ONLY";
        _slots = new SemaphoreSlim(maxConnections, maxConnections);
    }

    public DuckDBConnection Rent()
    {
        _slots.Wait();
        if (_idle.TryTake(out var idle))
        {
            return (DuckDBConnection)idle;
        }

        try
        {
            var connection = new DuckDBConnection(_connectionString);
            connection.Open();
            return connection;
        }
        catch
        {
            _slots.Release();
            throw;
        }
    }

    public void Return(DbConnection connection)
    {
        if (_disposed)
        {
            connection.Dispose();
            return;
        }

        _idle.Add(connection);
        _slots.Release();
    }

    public void Dispose()
    {
        _disposed = true;
        while (_idle.TryTake(out var idle))
        {
            idle.Dispose();
        }
    }
}
