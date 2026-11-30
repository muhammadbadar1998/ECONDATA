using EconData.Core.Cli;
using EconData.Core.Lake;

namespace EconData.Core.Configuration;

/// <summary>All resolved paths a host needs, computed once from the root and config.</summary>
public sealed record AppPaths(
    string Root,
    string SchemaPath,
    string GoldSchemaPath,
    string SqliteVectorPath,
    string SqlitePath,
    string MetricsConfigPath,
    string EntitiesConfigPath,
    string OutputDir,
    string DashboardPath,
    LakePaths Lake)
{
    public static AppPaths Resolve(string root, AppConfig config)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ArgumentNullException.ThrowIfNull(config);
        var output = CliPaths.Resolve(root, config.OutputDir);
        return new AppPaths(
            Root: root,
            SchemaPath: CliPaths.Resolve(root, "sql/sqlite/schema.sql"),
            GoldSchemaPath: CliPaths.Resolve(root, "sql/duckdb/schema.sql"),
            SqliteVectorPath: CliPaths.Resolve(root, config.SqliteVecExtensionPath),
            SqlitePath: CliPaths.Resolve(root, config.SqlitePath),
            MetricsConfigPath: CliPaths.Resolve(root, config.MetricsConfigPath),
            EntitiesConfigPath: CliPaths.Resolve(root, config.EntitiesConfigPath),
            OutputDir: output,
            DashboardPath: Path.Combine(output, "dashboards.json"),
            Lake: LakePaths.Resolve(root, config.LakeDir));
    }
}
