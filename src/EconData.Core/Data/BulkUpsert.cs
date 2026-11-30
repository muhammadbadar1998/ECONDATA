using System.Data.Common;
using System.Text;
using NLog;

namespace EconData.Core.Data;

/// <summary>How a store binds statement parameters.</summary>
public enum BulkWriteDialect
{
    /// <summary>SQLite: named <c>@p0_0</c> placeholders.</summary>
    SqliteNamed,

    /// <summary>DuckDB: positional <c>?</c> placeholders bound in order.</summary>
    DuckDbPositional,
}

/// <summary>
/// The single chunked <c>INSERT … ON CONFLICT</c> implementation shared by SQLite and gold.
/// Callers open the connection; this helper owns one transaction and splits large row sets
/// so no statement exceeds <see cref="MaxParametersPerStatement"/> bound parameters.
/// </summary>
public static class BulkUpsert
{
    public const int MaxParametersPerStatement = 900;

    public static int Execute(
        Func<DbConnection> open,
        string table,
        IReadOnlyList<string> columns,
        IReadOnlyList<object?[]> rows,
        IReadOnlyList<string>? conflictColumns = null,
        IReadOnlyList<string>? updateColumns = null,
        BulkWriteDialect dialect = BulkWriteDialect.SqliteNamed,
        ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(open);
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(rows);

        if (rows.Count == 0)
        {
            return 0;
        }

        var conflict = conflictColumns is { Count: > 0 } ? string.Join(", ", conflictColumns) : null;
        var action = updateColumns is { Count: > 0 }
            ? "DO UPDATE SET " + string.Join(", ", updateColumns.Select(c => $"{c} = excluded.{c}"))
            : "DO NOTHING";

        using var connection = open();
        using var transaction = connection.BeginTransaction();
        var total = ExecuteCore(connection, transaction, table, columns, rows, conflict, action, dialect);
        transaction.Commit();
        logger?.Debug("Wrote {Count} row(s) into {Table} (conflict: {Conflict}).", total, table, conflict ?? "none");
        return total;
    }

    /// <summary>Writes rows on a caller-owned connection/transaction; does not commit.</summary>
    public static int Execute(
        DbConnection connection,
        DbTransaction? transaction,
        string table,
        IReadOnlyList<string> columns,
        IReadOnlyList<object?[]> rows,
        IReadOnlyList<string>? conflictColumns = null,
        IReadOnlyList<string>? updateColumns = null,
        BulkWriteDialect dialect = BulkWriteDialect.SqliteNamed)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Count == 0)
        {
            return 0;
        }

        var conflict = conflictColumns is { Count: > 0 } ? string.Join(", ", conflictColumns) : null;
        var action = updateColumns is { Count: > 0 }
            ? "DO UPDATE SET " + string.Join(", ", updateColumns.Select(c => $"{c} = excluded.{c}"))
            : "DO NOTHING";
        return ExecuteCore(connection, transaction, table, columns, rows, conflict, action, dialect);
    }

    private static int ExecuteCore(
        DbConnection connection,
        DbTransaction? transaction,
        string table,
        IReadOnlyList<string> columns,
        IReadOnlyList<object?[]> rows,
        string? conflict,
        string action,
        BulkWriteDialect dialect)
    {
        var header = $"INSERT INTO {table} ({string.Join(", ", columns)}) VALUES ";
        var chunkSize = Math.Max(1, MaxParametersPerStatement / columns.Count);
        var total = 0;
        for (var offset = 0; offset < rows.Count; offset += chunkSize)
        {
            var count = Math.Min(chunkSize, rows.Count - offset);
            var sql = new StringBuilder(header);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            for (var i = 0; i < count; i++)
            {
                if (i > 0)
                {
                    sql.Append(", ");
                }

                sql.Append('(');
                for (var c = 0; c < columns.Count; c++)
                {
                    if (c > 0)
                    {
                        sql.Append(", ");
                    }

                    var parameter = command.CreateParameter();
                    if (dialect == BulkWriteDialect.SqliteNamed)
                    {
                        parameter.ParameterName = $"@p{i}_{c}";
                        sql.Append(parameter.ParameterName);
                    }
                    else
                    {
                        sql.Append('?');
                    }

                    parameter.Value = rows[offset + i][c] ?? DBNull.Value;
                    command.Parameters.Add(parameter);
                }

                sql.Append(')');
            }

            sql.Append(conflict is null ? ";" : $" ON CONFLICT ({conflict}) {action};");
            command.CommandText = sql.ToString();
            command.ExecuteNonQuery();
            total += count;
        }

        return total;
    }
}
