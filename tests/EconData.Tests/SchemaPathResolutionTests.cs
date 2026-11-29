using EconData.Core.Cli;

namespace EconData.Tests;

public class SchemaPathResolutionTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "econdata-schema-" + Guid.NewGuid().ToString("N"));

    public SchemaPathResolutionTests()
    {
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }

        GC.SuppressFinalize(this);
    }

    private string Touch(params string[] parts)
    {
        var path = Path.Combine(new[] { _dir }.Concat(parts).ToArray());
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "-- schema");
        return path;
    }

    [Fact]
    public void RepoLayout_ResolvesSqliteSiblingDuckDbSchema()
    {
        var sqlite = Touch("sql", "sqlite", "schema.sql");
        var duckdb = Touch("sql", "duckdb", "schema.sql");

        Assert.Equal(duckdb, PipelineRunner.DuckDbSchemaPath(sqlite));
    }

    [Fact]
    public void CustomLayout_PrefersNestedDuckDbDirectory()
    {
        var sqlite = Touch("custom", "schema.sql");
        var duckdb = Touch("custom", "duckdb", "schema.sql");

        Assert.Equal(duckdb, PipelineRunner.DuckDbSchemaPath(sqlite));
    }

    [Fact]
    public void MissingDuckDbSibling_ReturnsDeterministicPathNotFilesystemRoot()
    {
        var sqlite = Touch("custom", "schema.sql");

        var resolved = PipelineRunner.DuckDbSchemaPath(sqlite);

        Assert.Equal(Path.Combine(_dir, "duckdb", "schema.sql"), resolved);
        Assert.NotEqual(Path.Combine(Path.GetPathRoot(_dir)!, "duckdb", "schema.sql"), resolved);
        Assert.NotEqual(sqlite, resolved);
    }

    [Fact]
    public void NestedSqliteDirectoryWithDuckDbSibling_ResolvesParentDuckDb()
    {
        var sqlite = Touch("project", "sql", "sqlite", "schema.sql");
        var duckdb = Touch("project", "sql", "duckdb", "schema.sql");

        Assert.Equal(duckdb, PipelineRunner.DuckDbSchemaPath(sqlite));
    }

    [Fact]
    public void BlankPath_Throws()
    {
        Assert.Throws<ArgumentException>(() => PipelineRunner.DuckDbSchemaPath(" "));
    }
}
