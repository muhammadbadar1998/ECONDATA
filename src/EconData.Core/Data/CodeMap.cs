using System.Data.Common;

namespace EconData.Core.Data;

/// <summary>Loads code→id maps once per run for either store.</summary>
public static class CodeMap
{
    public static Dictionary<string, int> Entities(Func<DbConnection> open)
    {
        ArgumentNullException.ThrowIfNull(open);
        using var connection = open();
        return Entities(connection);
    }

    public static Dictionary<string, int> Metrics(Func<DbConnection> open)
    {
        ArgumentNullException.ThrowIfNull(open);
        using var connection = open();
        return Metrics(connection);
    }

    public static Dictionary<string, int> Entities(DbConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return Load(connection, "SELECT entity_id, entity_code FROM dbe_entities");
    }

    public static Dictionary<string, int> Metrics(DbConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return Load(connection, "SELECT metric_id, metric_code FROM dbe_metrics");
    }

    private static Dictionary<string, int> Load(DbConnection connection, string sql)
    {
        var map = new Dictionary<string, int>(StringComparer.Ordinal);
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            map[reader.GetString(1)] = reader.GetInt32(0);
        }

        return map;
    }
}
