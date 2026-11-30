using System.Globalization;
using DuckDB.NET.Data;
using EconData.Core.Data;
using Microsoft.Data.Sqlite;

namespace EconData.Tests;

/// <summary>
/// Exercises the shared chunked upsert against both stores: multi-chunk inserts, nulls,
/// conflict updates, and <c>DO NOTHING</c>.
/// </summary>
public class BulkUpsertTests : IDisposable
{
    private readonly TempStore _store = new();

    public void Dispose()
    {
        _store.Dispose();
        GC.SuppressFinalize(this);
    }

    private static object?[][] Rows(int count, string prefix, double? value)
        => Enumerable.Range(0, count)
            .Select(i => new object?[] { i, prefix + i.ToString(CultureInfo.InvariantCulture), value })
            .ToArray();

    private static long Scalar(System.Data.Common.DbConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static object? Value(System.Data.Common.DbConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        var value = command.ExecuteScalar();
        return value is DBNull ? null : value;
    }

    [Fact]
    public void CallerOwnedTransaction_WithNoRows_ReturnsZero()
    {
        using var connection = new SqliteConnectionFactory(_store.PathFor("bulk-empty.db")).Open();

        var written = BulkUpsert.Execute(
            connection,
            transaction: null,
            "dbe_entities",
            new[] { "entity_code" },
            Array.Empty<object?[]>());

        Assert.Equal(0, written);
    }

    [Fact]
    public void Sqlite_ChunksUpsertsAndUpdates()
    {
        var path = _store.PathFor("bulk-sqlite.db");
        using (var setup = new SqliteConnection($"Data Source={path}"))
        {
            setup.Open();
            using var command = setup.CreateCommand();
            command.CommandText = "CREATE TABLE t (a INTEGER PRIMARY KEY, b TEXT, c REAL);";
            command.ExecuteNonQuery();
        }

        Func<System.Data.Common.DbConnection> open = () =>
        {
            var connection = new SqliteConnection($"Data Source={path}");
            connection.Open();
            return connection;
        };

        Assert.Equal(1000, BulkUpsert.Execute(open, "t", new[] { "a", "b", "c" }, Rows(1000, "v", 1.5),
            new[] { "a" }, new[] { "b", "c" }));

        using var check = open();
        Assert.Equal(1000, Scalar(check, "SELECT count(*) FROM t"));
        Assert.Equal("v999", Value(check, "SELECT b FROM t WHERE a = 999"));

        Assert.Equal(1000, BulkUpsert.Execute(open, "t", new[] { "a", "b", "c" }, Rows(1000, "u", null),
            new[] { "a" }, new[] { "b", "c" }));
        using var updated = open();
        Assert.Equal("u999", Value(updated, "SELECT b FROM t WHERE a = 999"));
        Assert.Null(Value(updated, "SELECT c FROM t WHERE a = 999"));

        Assert.Equal(1, BulkUpsert.Execute(open, "t", new[] { "a", "b", "c" },
            new[] { new object?[] { 0, "ignored", 9.0 } }, new[] { "a" }));
        using var unchanged = open();
        Assert.Equal("u0", Value(unchanged, "SELECT b FROM t WHERE a = 0"));
    }

    [Fact]
    public void DuckDb_ChunksUpsertsAndUpdates()
    {
        var path = _store.PathFor("bulk-gold.duckdb");
        using (var setup = new DuckDBConnection($"Data Source={path}"))
        {
            setup.Open();
            using var command = setup.CreateCommand();
            command.CommandText = "CREATE TABLE t (a INTEGER PRIMARY KEY, b VARCHAR, c DOUBLE);";
            command.ExecuteNonQuery();
        }

        Func<System.Data.Common.DbConnection> open = () =>
        {
            var connection = new DuckDBConnection($"Data Source={path}");
            connection.Open();
            return connection;
        };

        Assert.Equal(1000, BulkUpsert.Execute(open, "t", new[] { "a", "b", "c" }, Rows(1000, "v", 1.5),
            new[] { "a" }, new[] { "b", "c" }, BulkWriteDialect.DuckDbPositional));

        using var check = open();
        Assert.Equal(1000, Scalar(check, "SELECT count(*) FROM t"));
        Assert.Equal("v999", Value(check, "SELECT b FROM t WHERE a = 999"));

        Assert.Equal(1000, BulkUpsert.Execute(open, "t", new[] { "a", "b", "c" }, Rows(1000, "u", null),
            new[] { "a" }, new[] { "b", "c" }, BulkWriteDialect.DuckDbPositional));
        using var updated = open();
        Assert.Equal("u999", Value(updated, "SELECT b FROM t WHERE a = 999"));
        Assert.Null(Value(updated, "SELECT c FROM t WHERE a = 999"));

        Assert.Equal(1, BulkUpsert.Execute(open, "t", new[] { "a", "b", "c" },
            new[] { new object?[] { 0, "ignored", 9.0 } }, new[] { "a" },
            dialect: BulkWriteDialect.DuckDbPositional));
        using var unchanged = open();
        Assert.Equal("u0", Value(unchanged, "SELECT b FROM t WHERE a = 0"));
    }

    [Fact]
    public void EmptyRows_AreNoOps()
    {
        var path = _store.PathFor("empty.db");
        using var setup = new SqliteConnection($"Data Source={path}");
        setup.Open();
        using var command = setup.CreateCommand();
        command.CommandText = "CREATE TABLE t (a INTEGER PRIMARY KEY);";
        command.ExecuteNonQuery();

        Assert.Equal(0, BulkUpsert.Execute(() => new SqliteConnection($"Data Source={path}"), "t",
            new[] { "a" }, Array.Empty<object?[]>(), new[] { "a" }));
    }
}
