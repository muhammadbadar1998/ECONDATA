using EconData.Core.Catalog;
using EconData.Core.Data;
using NLog;

namespace EconData.Tests;

public sealed class VectorStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "econdata-vecstore-" + Guid.NewGuid().ToString("N"));
    private readonly ILogger _logger = LogManager.CreateNullLogger();

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void Upsert_RejectsWrongDimensionBeforeTouchingSqlite()
    {
        Directory.CreateDirectory(_root);
        var databasePath = Path.Combine(_root, "store.db");
        var store = new VectorStore(
            new SqliteConnectionFactory(databasePath),
            Path.Combine(_root, "missing-vec0.so"),
            _logger);
        var document = new Document("k", "metric", "content", new Dictionary<string, object?>());

        var error = Assert.Throws<ArgumentException>(() => store.Upsert(new[] { document }, new[] { new float[3] }));

        Assert.Contains("768", error.Message, StringComparison.Ordinal);
        Assert.Contains("3", error.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(databasePath));
    }

    [Fact]
    public void Search_RejectsWrongDimension()
    {
        var store = new VectorStore(
            new SqliteConnectionFactory(Path.Combine(_root, "store.db")),
            Path.Combine(_root, "missing-vec0.so"),
            _logger);

        var error = Assert.Throws<ArgumentException>(() => store.Search(new float[3], 1));

        Assert.Contains("768", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void MissingExtension_ThrowsActionableVectorStoreException()
    {
        Directory.CreateDirectory(_root);
        var extensionPath = Path.Combine(_root, "missing-vec0.so");
        var store = new VectorStore(
            new SqliteConnectionFactory(Path.Combine(_root, "store.db")),
            extensionPath,
            _logger);

        var error = Assert.Throws<VectorStoreException>(() =>
            store.Search(new float[VectorStore.EmbeddingDim], 1));

        Assert.Contains(extensionPath, error.Message, StringComparison.Ordinal);
        Assert.Contains("ECONDATA_SQLITE_VEC_PATH", error.Message, StringComparison.Ordinal);
    }
}
