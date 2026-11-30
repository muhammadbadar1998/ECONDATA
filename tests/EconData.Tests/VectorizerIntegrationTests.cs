using System.Globalization;
using System.Text;
using EconData.Core.Ai;
using EconData.Core.Catalog;
using EconData.Core.Configuration;
using EconData.Core.Data;
using EconData.Core.Entities;
using EconData.Core.Transform;
using Microsoft.Data.Sqlite;
using NLog;

namespace EconData.Tests;

public class VectorizerIntegrationTests : IDisposable
{
    private static readonly string[] DatabaseFileSuffixes = { "", "-wal", "-shm" };

    private readonly string _dbPath;
    private readonly SqliteConnectionFactory _factory;
    private readonly DatabaseLoader _loader;
    private readonly ILogger _logger = LogManager.CreateNullLogger();

    public VectorizerIntegrationTests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), "econdata-vec-" + Guid.NewGuid().ToString("N") + ".db");
        _factory = new SqliteConnectionFactory(_dbPath);
        _loader = new DatabaseLoader(
            _factory,
            Path.Combine(TestPaths.RepoRoot, "sql", "sqlite", "schema.sql"),
            _logger);
    }

    public void Dispose()
    {
        (_logger as IDisposable)?.Dispose();
        foreach (var suffix in DatabaseFileSuffixes)
        {
            var path = _dbPath + suffix;
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }

        GC.SuppressFinalize(this);
    }

    [Fact]
    public async Task VectorizeSearchAndIdempotency()
    {
        Assert.True(_loader.VerifyOrInitSchema());

        var seed = EntitySeed.Load(TestPaths.ConfigFile("entities.json"));
        _loader.SeedEntities(seed.Entities, seed.Aliases);
        _loader.SeedMemberships(seed.Memberships);

        var catalog = MetricsCatalog.Load(TestPaths.ConfigFile("metrics.json"));
        var metrics = DataTransformer.CreateMetricsRecords(catalog);
        _loader.UpsertMetrics(metrics);
        var (metricIdsBeforeSources, _) = _loader.GetMetricAndSourceIds();
        _loader.UpsertSources(metrics, metricIdsBeforeSources);
        var (metricIds, sourceIds) = _loader.GetMetricAndSourceIds();

        var observations = new List<ObservationRecord>
        {
            Observation("USA", "United States", 2022, 25000000.0),
            Observation("USA", "United States", 2023, 26000000.0),
            Observation("USA", "United States", 2024, 27000000.0),
        };
        _loader.UpsertObservations("gdp_usd", observations, metricIds["gdp_usd"], sourceIds["gdp_usd"]);

        var vecPath = Path.Combine(TestPaths.RepoRoot, AppConfig.DefaultSqliteVecExtensionPath);
        var store = new VectorStore(_factory, vecPath);

        var vectorizer = new Vectorizer(catalog, seed, _factory, store, new StubEmbedder(), forceReembed: true);
        var stats = await vectorizer.VectorizeAllAsync();

        Assert.True(stats["embedded"] > 0, "expected documents to be embedded");
        Assert.Equal(0, stats["errors"]);

        var hits = await vectorizer.SearchDocumentsAsync("GDP", 5);
        Assert.NotEmpty(hits);
        Assert.Contains(hits[0].DocType, new[] { "metric", "entity", "entity_metric" });
        Assert.True(double.IsFinite(hits[0].Similarity));

        using (var connection = _factory.Open())
        {
            Assert.True(ScalarLong(connection, "SELECT count(*) FROM dbe_embeddings") > 0);
        }

        // Idempotency: unchanged content embeds nothing new.
        var secondRun = new Vectorizer(catalog, seed, _factory, store, new StubEmbedder(), forceReembed: false);
        var stats2 = await secondRun.VectorizeAllAsync();
        Assert.Equal(0, stats2["embedded"]);
        Assert.Equal(0, stats2["orphans_removed"]);
    }

    [Fact]
    public async Task VectorizeFailureOnSecondBatch_PersistsFirstBatch()
    {
        Assert.True(_loader.VerifyOrInitSchema());
        var seed = EntitySeed.Load(TestPaths.ConfigFile("entities.json"));
        _loader.SeedEntities(seed.Entities, seed.Aliases);
        _loader.SeedMemberships(seed.Memberships);

        var catalog = MetricsCatalog.Load(TestPaths.ConfigFile("metrics.json"));
        var metrics = DataTransformer.CreateMetricsRecords(catalog);
        _loader.UpsertMetrics(metrics);
        var (metricIdsBeforeSources, _) = _loader.GetMetricAndSourceIds();
        _loader.UpsertSources(metrics, metricIdsBeforeSources);
        var (metricIds, sourceIds) = _loader.GetMetricAndSourceIds();
        _loader.UpsertObservations(
            "gdp_usd",
            new[] { Observation("USA", "United States", 2024, 27000000.0) },
            metricIds["gdp_usd"],
            sourceIds["gdp_usd"]);

        var store = new VectorStore(
            _factory,
            Path.Combine(TestPaths.RepoRoot, AppConfig.DefaultSqliteVecExtensionPath),
            _logger);

        var first = new Vectorizer(catalog, seed, _factory, store, new FailSecondBatchEmbedder(), forceReembed: true);
        var stats = await first.VectorizeAllAsync();

        Assert.Equal(1, stats["embedded"]);
        Assert.True(stats["errors"] > 0);
        using (var connection = _factory.Open())
        {
            Assert.Equal(1, ScalarLong(connection, "SELECT count(*) FROM dbe_embeddings"));
        }

        var retry = new CountingEmbedder();
        var second = new Vectorizer(catalog, seed, _factory, store, retry, forceReembed: false);
        var stats2 = await second.VectorizeAllAsync();

        Assert.True(stats2["embedded"] > 0);
        Assert.Equal(stats2["embedded"], retry.EmbeddedCount);
    }

    [Fact]
    public async Task VectorizeDeletesDocumentsThatNoLongerExist()
    {
        Assert.True(_loader.VerifyOrInitSchema());
        var seed = EntitySeed.Load(TestPaths.ConfigFile("entities.json"));
        _loader.SeedEntities(seed.Entities, seed.Aliases);
        var catalog = MetricsCatalog.Load(TestPaths.ConfigFile("metrics.json"));
        var store = new VectorStore(_factory, Path.Combine(TestPaths.RepoRoot, AppConfig.DefaultSqliteVecExtensionPath), _logger);

        var orphan = new Document("orphan|metric", "metric", "stale", new Dictionary<string, object?>());
        var vector = new float[VectorStore.EmbeddingDim];
        vector[0] = 1;
        store.Upsert(new[] { orphan }, new[] { vector });

        var vectorizer = new Vectorizer(catalog, seed, _factory, store, new StubEmbedder());
        await vectorizer.VectorizeAllAsync();

        Assert.DoesNotContain(store.LoadExisting().Keys, key => key.DocKey == "orphan|metric");
    }

    [Fact]
    public void BuildDocuments_DegradeWhenCoverageIsUnreadable()
    {
        var seed = EntitySeed.Load(TestPaths.ConfigFile("entities.json"));
        var catalog = MetricsCatalog.Load(TestPaths.ConfigFile("metrics.json"));
        var vecPath = Path.Combine(TestPaths.RepoRoot, AppConfig.DefaultSqliteVecExtensionPath);
        var store = new VectorStore(_factory, vecPath, _logger);
        var missing = new SqliteConnectionFactory(
            Path.Combine(Path.GetTempPath(), "econdata-missing-" + Guid.NewGuid().ToString("N") + ".db"));
        var vectorizer = new Vectorizer(catalog, seed, missing, store, new StubEmbedder());

        var build = vectorizer.BuildAllDocumentsWithStatus(3);

        Assert.False(build.Complete);
        Assert.False(string.IsNullOrEmpty(build.DegradedReason));
        Assert.NotEmpty(build.Documents);
        Assert.NotEmpty(vectorizer.BuildAllDocuments(3));
    }

    [Fact]
    public async Task VectorizeSkipsOrphanCleanupWhenCoverageIsUnreadable()
    {
        Assert.True(_loader.VerifyOrInitSchema());
        using (var connection = _factory.Open())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "DROP TABLE dbe_observations;";
            command.ExecuteNonQuery();
        }

        var seed = EntitySeed.Load(TestPaths.ConfigFile("entities.json"));
        _loader.SeedEntities(seed.Entities, seed.Aliases);
        var catalog = MetricsCatalog.Load(TestPaths.ConfigFile("metrics.json"));
        var store = new VectorStore(_factory, Path.Combine(TestPaths.RepoRoot, AppConfig.DefaultSqliteVecExtensionPath), _logger);

        var orphan = new Document("orphan|metric", "metric", "stale", new Dictionary<string, object?>());
        var vector = new float[VectorStore.EmbeddingDim];
        vector[0] = 1;
        store.Upsert(new[] { orphan }, new[] { vector });

        var vectorizer = new Vectorizer(catalog, seed, _factory, store, new StubEmbedder());
        await vectorizer.VectorizeAllAsync();

        // Coverage is unreadable, so the build is incomplete and the orphan is left intact.
        Assert.Contains(store.LoadExisting().Keys, key => key.DocKey == "orphan|metric");
    }

    [Fact]
    public void VectorStoreRejectsMismatchedCountsAndDeletesOrphans()
    {
        Assert.True(_loader.VerifyOrInitSchema());
        var vecPath = Path.Combine(TestPaths.RepoRoot, AppConfig.DefaultSqliteVecExtensionPath);
        var store = new VectorStore(_factory, vecPath, _logger);

        var document = new Document("doc", "metric", "content", new Dictionary<string, object?>());
        Assert.Throws<ArgumentException>(() => store.Upsert(new[] { document }, Array.Empty<float[]>()));
        store.DeleteOrphans(Array.Empty<(string DocKey, string DocType, long DocId)>());
        Assert.Empty(store.Search(new float[VectorStore.EmbeddingDim], 0));

        var vector = new float[VectorStore.EmbeddingDim];
        vector[0] = 1;
        store.Upsert(new[] { document }, new[] { vector });

        var existing = store.LoadExisting();
        var stored = Assert.Single(existing);
        Assert.Equal(("doc", "metric"), stored.Key);

        store.DeleteOrphans(new[] { (stored.Key.DocKey, stored.Key.DocType, stored.Value.DocId) });
        Assert.Empty(store.LoadExisting());
    }

    [Fact]
    public async Task VectorizeAll_UnreachableEmbedderThrows()
    {
        Assert.True(_loader.VerifyOrInitSchema());
        var seed = EntitySeed.Load(TestPaths.ConfigFile("entities.json"));
        var catalog = MetricsCatalog.Load(TestPaths.ConfigFile("metrics.json"));
        var store = new VectorStore(_factory, Path.Combine(TestPaths.RepoRoot, AppConfig.DefaultSqliteVecExtensionPath), _logger);
        var vectorizer = new Vectorizer(catalog, seed, _factory, store, new OfflineEmbedder());

        await Assert.ThrowsAsync<InvalidOperationException>(() => vectorizer.VectorizeAllAsync());
    }

    [Fact]
    public async Task VectorizeAll_EmptyCatalogReturnsZeroStats()
    {
        Assert.True(_loader.VerifyOrInitSchema());
        var metricsPath = Path.Combine(Path.GetTempPath(), "econdata-empty-metrics-" + Guid.NewGuid().ToString("N") + ".json");
        var entitiesPath = Path.Combine(Path.GetTempPath(), "econdata-empty-entities-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(metricsPath, """{"pipeline_settings":{},"metrics":[]}""");
        File.WriteAllText(entitiesPath, """{"entities":[],"aliases":[],"memberships":{}}""");
        try
        {
            var catalog = MetricsCatalog.Load(metricsPath);
            var seed = EntitySeed.Load(entitiesPath);
            var store = new VectorStore(_factory, Path.Combine(TestPaths.RepoRoot, AppConfig.DefaultSqliteVecExtensionPath), _logger);
            var vectorizer = new Vectorizer(catalog, seed, _factory, store, new StubEmbedder());

            var stats = await vectorizer.VectorizeAllAsync();

            Assert.All(stats.Values, value => Assert.Equal(0, value));
        }
        finally
        {
            File.Delete(metricsPath);
            File.Delete(entitiesPath);
        }
    }

    [Fact]
    public async Task VectorizeAll_EmbeddingFailureReportsErrors()
    {
        Assert.True(_loader.VerifyOrInitSchema());
        var seed = EntitySeed.Load(TestPaths.ConfigFile("entities.json"));
        var catalog = MetricsCatalog.Load(TestPaths.ConfigFile("metrics.json"));
        var store = new VectorStore(_factory, Path.Combine(TestPaths.RepoRoot, AppConfig.DefaultSqliteVecExtensionPath), _logger);
        var vectorizer = new Vectorizer(catalog, seed, _factory, store, new ThrowingEmbedder(), forceReembed: true);

        var stats = await vectorizer.VectorizeAllAsync();

        Assert.Equal(0, stats["embedded"]);
        Assert.True(stats["errors"] > 0);
    }

    private static ObservationRecord Observation(string code, string name, int year, double value)
        => new(
            code,
            name,
            new DateOnly(year, 1, 1),
            new DateOnly(year, 12, 31),
            value,
            value,
            "Current US$",
            year.ToString(CultureInfo.InvariantCulture),
            DateTimeOffset.UtcNow);

    private static long ScalarLong(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private sealed class FailSecondBatchEmbedder : IEmbedder
    {
        private int _calls;

        public int BatchSize => 1;

        public Task<bool> VerifyConnectivityAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken = default)
        {
            if (++_calls == 2)
            {
                throw new EmbeddingException("second batch failed");
            }

            return Task.FromResult<IReadOnlyList<float[]>>(
                texts.Select(_ => new float[VectorStore.EmbeddingDim]).ToList());
        }

        public Task<float[]> EmbedQueryAsync(string text, CancellationToken cancellationToken = default)
            => throw new EmbeddingException("not used");
    }

    private sealed class CountingEmbedder : IEmbedder
    {
        public int BatchSize => 32;

        public int EmbeddedCount { get; private set; }

        public Task<bool> VerifyConnectivityAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken = default)
        {
            EmbeddedCount += texts.Count;
            return Task.FromResult<IReadOnlyList<float[]>>(
                texts.Select(_ => new float[VectorStore.EmbeddingDim]).ToList());
        }

        public Task<float[]> EmbedQueryAsync(string text, CancellationToken cancellationToken = default)
            => Task.FromResult(new float[VectorStore.EmbeddingDim]);
    }

    private sealed class OfflineEmbedder : IEmbedder
    {
        public int BatchSize => 32;

        public Task<bool> VerifyConnectivityAsync(CancellationToken cancellationToken = default) => Task.FromResult(false);

        public Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("offline");

        public Task<float[]> EmbedQueryAsync(string text, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("offline");
    }

    private sealed class ThrowingEmbedder : IEmbedder
    {
        public int BatchSize => 32;

        public Task<bool> VerifyConnectivityAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken = default)
            => throw new EmbeddingException("embedding failed");

        public Task<float[]> EmbedQueryAsync(string text, CancellationToken cancellationToken = default)
            => throw new EmbeddingException("embedding failed");
    }

}
