namespace EconData.Core.Lake;

/// <summary>
/// Locates the DuckDB DDL for a supplied SQLite schema path without assuming a
/// repository depth. Prefers a <c>duckdb</c> directory next to the schema file, then
/// the sibling of its parent (the <c>sql/sqlite</c> -&gt; <c>sql/duckdb</c> layout), and
/// otherwise returns that deterministic sibling so a missing DDL fails with a real path.
/// </summary>
public static class DuckDbSchema
{
    public static string Resolve(string sqliteSchemaPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sqliteSchemaPath);

        var fullPath = Path.GetFullPath(sqliteSchemaPath);
        var directory = Path.GetDirectoryName(fullPath)!;
        var fileName = Path.GetFileName(fullPath);
        var parent = Path.GetDirectoryName(directory);

        var nested = Path.Combine(directory, "duckdb", fileName);
        if (File.Exists(nested))
        {
            return Path.GetFullPath(nested);
        }

        var sibling = parent is null
            ? nested
            : Path.Combine(parent, "duckdb", fileName);
        return Path.GetFullPath(sibling);
    }
}
