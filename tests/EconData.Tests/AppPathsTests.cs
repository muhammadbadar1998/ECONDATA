using EconData.Core.Configuration;
using Microsoft.Extensions.Configuration;

namespace EconData.Tests;

public class AppPathsTests
{
    [Fact]
    public void ResolveDerivesEveryHostPathFromOneRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "econdata-paths");
        var config = AppConfig.FromConfiguration(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["OUTPUT_DIR"] = "out",
                ["ECONDATA_SQLITE_PATH"] = "db/econdata.db",
                ["ECONDATA_LAKE_DIR"] = "lake",
            })
            .Build());

        var paths = AppPaths.Resolve(root, config);

        Assert.Equal(root, paths.Root);
        Assert.Equal(Path.Combine(root, "sql", "sqlite", "schema.sql"), paths.SchemaPath);
        Assert.Equal(Path.Combine(root, "sql", "duckdb", "schema.sql"), paths.GoldSchemaPath);
        Assert.Equal(Path.Combine(root, "out"), paths.OutputDir);
        Assert.Equal(Path.Combine(root, "out", "dashboards.json"), paths.DashboardPath);
        Assert.Equal(Path.Combine(root, "db", "econdata.db"), paths.SqlitePath);
        Assert.Equal(Path.Combine(root, "lake"), paths.Lake.LakeDir);
        Assert.False(string.IsNullOrEmpty(paths.MetricsConfigPath));
        Assert.False(string.IsNullOrEmpty(paths.EntitiesConfigPath));
        Assert.False(string.IsNullOrEmpty(paths.SqliteVectorPath));
    }
}
