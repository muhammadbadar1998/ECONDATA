using System.Data.Common;

namespace EconData.Core.Data;

/// <summary>Loads code→id maps once per run for either store.</summary>
public static class CodeMap
{
    public static Dictionary<string, int> Entities(Func<DbConnection> open)
        => Load(open, "SELECT entity_id, entity_code FROM dbe_entities");

    public static Dictionary<string, int> Metrics(Func<DbConnection> open)
        => Load(open, "SELECT metric_id, metric_code FROM dbe_metrics");

    private static Dictionary<string, int> Load(Func<DbConnection> open, string sql)
    {
        ArgumentNullException.ThrowIfNull(open);
        var map = new Dictionary<string, int>(StringComparer.Ordinal);
        using var connection = open();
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
