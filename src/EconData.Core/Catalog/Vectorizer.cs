using EconData.Core.Ai;
using EconData.Core.Configuration;
using EconData.Core.Data;
using EconData.Core.Entities;
using EconData.Core.Lake;
using NLog;

namespace EconData.Core.Catalog;

/// <summary>
/// Builds catalog documents from the normalized registry and observations, embeds
/// the changed ones via <see cref="IEmbedder"/>, persists them through
/// <see cref="VectorStore"/>, and serves semantic search.
/// </summary>
public sealed class Vectorizer : IDocumentSearcher
{
    public const int DefaultRecentPoints = 5;

    private readonly MetricsCatalog _catalog;
    private readonly EntitySeed _seed;
    private readonly SqliteConnectionFactory _factory;
    private readonly VectorStore _store;
    private readonly IEmbedder _embedder;
    private readonly bool _forceReembed;
    private readonly ILogger _logger;
    private readonly GoldTier? _gold;
    private readonly CoverageReader _coverageReader;

    public Vectorizer(
        MetricsCatalog catalog,
        EntitySeed seed,
        SqliteConnectionFactory factory,
        VectorStore store,
        IEmbedder embedder,
        bool forceReembed = false,
        ILogger? logger = null,
        GoldTier? gold = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(seed);
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(embedder);
        _catalog = catalog;
        _seed = seed;
        _factory = factory;
        _store = store;
        _embedder = embedder;
        _forceReembed = forceReembed;
        _logger = logger ?? LogManager.CreateNullLogger();
        _gold = gold;
        _coverageReader = new CoverageReader(factory, gold);
    }

    // ---- Document builders (pure, testable) ----
    public static IReadOnlyList<Document> BuildMetricDocuments(MetricsCatalog catalog, string embeddingModel = "nomic-embed-text")
    {
        ArgumentNullException.ThrowIfNull(catalog);
        var documents = new List<Document>(catalog.ByCode.Count);
        foreach (var (code, info) in catalog.ByCode)
        {
            var parts = new List<string?>
            {
                info.MetricName,
                info.Synonyms.Count > 0 ? string.Join("\n", info.Synonyms) : null,
                info.Description,
            };
            var content = string.Join("\n", parts.Where(part => !string.IsNullOrEmpty(part))).Trim();
            documents.Add(new Document(code, "metric", content, new Dictionary<string, object?>
            {
                ["metric_code"] = code,
                ["category"] = info.Category,
                ["frequency"] = info.Frequency,
                ["base_unit"] = info.EffectiveBaseUnit,
                ["provider"] = info.Provider,
                ["dataset"] = info.Dataset,
                ["indicator_code"] = info.IndicatorCode,
            }, embeddingModel));
        }

        return documents;
    }

    public static IReadOnlyList<Document> BuildEntityDocuments(IReadOnlyList<EntitySeedRow> entities, string embeddingModel = "nomic-embed-text")
    {
        ArgumentNullException.ThrowIfNull(entities);
        var documents = new List<Document>(entities.Count);
        foreach (var entity in entities)
        {
            var parts = new List<string> { entity.EntityName, $"Type: {entity.EntityType}", $"Aggregate: {entity.IsAggregate}" };
            if (!string.IsNullOrEmpty(entity.ParentEntityCode))
            {
                parts.Add($"Parent: {entity.ParentEntityCode}");
            }

            documents.Add(new Document(entity.EntityCode, "entity", string.Join("\n", parts).Trim(), new Dictionary<string, object?>
            {
                ["entity_code"] = entity.EntityCode,
                ["entity_type"] = entity.EntityType,
                ["is_aggregate"] = entity.IsAggregate,
            }, embeddingModel));
        }

        return documents;
    }

    public static IReadOnlyList<Document> BuildEntityMetricDocuments(IEnumerable<CoverageRow> coverageRows, string embeddingModel = "nomic-embed-text")
    {
        ArgumentNullException.ThrowIfNull(coverageRows);
        var documents = new List<Document>();
        foreach (var row in coverageRows)
        {
            var recent = row.RecentPoints
                .Select(point => new Dictionary<string, object?> { ["year"] = point.Year, ["value"] = point.Value })
                .ToList();

            var lines = new List<string>
            {
                row.EntityName,
                row.MetricName,
                $"Metric code: {row.MetricCode}",
                $"Frequency: {row.Frequency} Unit: {row.BaseUnit}",
                $"Observations: {row.ObsCount}, range {row.MinYear}–{row.MaxYear}",
                $"Latest: {DocumentFormatting.FormatValue(row.LatestVal, row.BaseUnit)} ({row.LatestYear})",
                $"Min: {DocumentFormatting.FormatValue(row.MinVal, row.BaseUnit)} ({row.MinValYear})",
                $"Max: {DocumentFormatting.FormatValue(row.MaxVal, row.BaseUnit)} ({row.MaxValYear})",
            };

            if (recent.Count > 0)
            {
                var recentText = string.Join(
                    "; ",
                    recent.Select(point => $"{point["year"]}={DocumentFormatting.FormatValue(point["value"], row.BaseUnit)}"));
                lines.Add($"Recent: {recentText}");
            }

            var metadata = new Dictionary<string, object?>
            {
                ["entity_code"] = row.EntityCode,
                ["entity_name"] = row.EntityName,
                ["metric_code"] = row.MetricCode,
                ["metric_name"] = row.MetricName,
                ["frequency"] = row.Frequency,
                ["base_unit"] = row.BaseUnit,
                ["obs_count"] = row.ObsCount,
                ["min_year"] = row.MinYear,
                ["max_year"] = row.MaxYear,
                ["latest_val"] = row.LatestVal,
                ["latest_year"] = row.LatestYear,
                ["min_val"] = row.MinVal,
                ["min_val_year"] = row.MinValYear,
                ["max_val"] = row.MaxVal,
                ["max_val_year"] = row.MaxValYear,
                ["recent_points"] = recent,
            };

            documents.Add(new Document(
                $"{row.EntityCode}|{row.MetricCode}",
                "entity_metric",
                string.Join("\n", lines).Trim(),
                metadata,
                embeddingModel));
        }

        return documents;
    }

    // ---- Public API ----
    public IReadOnlyList<Document> BuildAllDocuments(int recentPoints = DefaultRecentPoints)
        => BuildAllDocumentsWithStatus(recentPoints).Documents;

    /// <summary>
    /// Builds all catalog documents and reports whether coverage reading was complete.
    /// Orphan cleanup is only safe when <see cref="DocumentBuildResult.Complete"/> is true:
    /// a failed coverage read looks like "documents disappeared".
    /// </summary>
    public DocumentBuildResult BuildAllDocumentsWithStatus(int recentPoints = DefaultRecentPoints)
    {
        var metricDocuments = BuildMetricDocuments(_catalog, _embedder.Model);
        var entityDocuments = BuildEntityDocuments(_seed.Entities, _embedder.Model);
        var coverageDocuments = new List<Document>();
        string? degraded = null;
        try
        {
            coverageDocuments = BuildEntityMetricDocuments(FetchCoverage(recentPoints), _embedder.Model).ToList();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            degraded = ex.Message;
            _logger.Warn("Skipping entity_metric documents: {Message}", ex.Message);
        }

        var documents = new List<Document>(metricDocuments.Count + entityDocuments.Count + coverageDocuments.Count);
        documents.AddRange(metricDocuments);
        documents.AddRange(entityDocuments);
        documents.AddRange(coverageDocuments);

        _logger.Info(
            "Built {Total} documents ({Metric} metric, {Entity} entity, {Coverage} entity_metric).",
            documents.Count,
            metricDocuments.Count,
            entityDocuments.Count,
            coverageDocuments.Count);
        return new DocumentBuildResult(documents, degraded is null, degraded);
    }

    public async Task<Dictionary<string, int>> VectorizeAllAsync(int recentPoints = DefaultRecentPoints, IProgress<VectorizeProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        if (!await _embedder.VerifyConnectivityAsync(cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException(
                "Ollama is not reachable at the configured OLLAMA_HOST. " +
                "Run `ollama serve` and `ollama pull nomic-embed-text`.");
        }

        var build = BuildAllDocumentsWithStatus(recentPoints);
        var documents = build.Documents;
        if (documents.Count == 0)
        {
            return Stats(0, 0, 0, 0);
        }

        var existing = _store.LoadExisting();
        var toEmbed = new List<Document>();
        foreach (var document in documents)
        {
            var changed = _forceReembed
                || !existing.TryGetValue((document.DocKey, document.DocType), out var stored)
                || stored.DocHash != document.DocHash;
            if (changed)
            {
                toEmbed.Add(document);
            }
        }

        progress?.Report(new VectorizeProgress(VectorizeProgressKind.BuildStarted, documents.Count, 0, 0, 0, 0, 0));

        _logger.Info(
            "Vectorization plan: {Total} document(s), {ToEmbed} to embed, {Current} already current.",
            documents.Count,
            toEmbed.Count,
            documents.Count - toEmbed.Count);

        var embedded = 0;
        var batchSize = Math.Max(1, _embedder.BatchSize);
        var totalBatches = toEmbed.Count > 0 ? (int)Math.Ceiling((double)toEmbed.Count / batchSize) : 0;
        if (toEmbed.Count > 0)
        {
            var allVectors = new List<float[]>(toEmbed.Count);

            progress?.Report(new VectorizeProgress(VectorizeProgressKind.BuildCompleted, documents.Count, toEmbed.Count, 0, totalBatches, 0, 0));
            progress?.Report(new VectorizeProgress(VectorizeProgressKind.EmbedStarted, documents.Count, toEmbed.Count, 0, totalBatches, 0, 0));

            try
            {
                for (var batchIndex = 0; batchIndex < totalBatches; batchIndex++)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var start = batchIndex * batchSize;
                    var count = Math.Min(batchSize, toEmbed.Count - start);
                    var batch = toEmbed.GetRange(start, count);
                    var batchTexts = batch.Select(d => d.Content).ToList();

                    var vectors = await _embedder.EmbedAsync(batchTexts, cancellationToken).ConfigureAwait(false);
                    allVectors.AddRange(vectors);
                    embedded += vectors.Count;

                    progress?.Report(new VectorizeProgress(
                        VectorizeProgressKind.BatchCompleted,
                        documents.Count,
                        toEmbed.Count,
                        embedded,
                        totalBatches,
                        batchIndex + 1,
                        0));
                }
            }
            catch (EmbeddingException ex)
            {
                _logger.Error("Embedding failed: {Message}", ex.Message);
                return Stats(0, 0, 0, toEmbed.Count);
            }

            _store.Upsert(toEmbed, allVectors);
        }

        var currentKeys = documents.Select(document => (document.DocKey, document.DocType)).ToHashSet();
        var cleanupSkipped = !build.Complete;
        if (cleanupSkipped)
        {
            _logger.Warn(
                "Orphan cleanup skipped because document building was incomplete: {Reason}",
                build.DegradedReason ?? "unknown reason");
        }

        var orphans = cleanupSkipped
            ? new List<(string DocKey, string DocType, long DocId)>()
            : existing
                .Where(entry => !currentKeys.Contains(entry.Key))
                .Select(entry => (entry.Key.DocKey, entry.Key.DocType, entry.Value.DocId))
                .ToList();
        if (orphans.Count > 0)
        {
            _store.DeleteOrphans(orphans);
        }

        progress?.Report(new VectorizeProgress(
            VectorizeProgressKind.Completed,
            documents.Count,
            toEmbed.Count,
            embedded,
            totalBatches,
            totalBatches,
            orphans.Count));

        var stats = Stats(embedded, toEmbed.Count, orphans.Count, 0);
        stats["cleanup_skipped"] = cleanupSkipped ? 1 : 0;
        return stats;
    }

    public async Task<IReadOnlyList<SearchHit>> SearchDocumentsAsync(string query, int k = 10, CancellationToken cancellationToken = default)
    {
        var queryVector = await _embedder.EmbedQueryAsync(query, cancellationToken).ConfigureAwait(false);
        var hits = _store.Search(queryVector, k);
        if (hits.Count > 0)
        {
            _logger.Debug("Search returned {Count} document(s); top similarity={Similarity:F4}.", hits.Count, hits[0].Similarity);
        }

        return hits;
    }

    // ---- Coverage query ----
    private IReadOnlyList<CoverageRow> FetchCoverage(int recentPoints) => _coverageReader.Read(recentPoints);

    private static Dictionary<string, int> Stats(int embedded, int updated, int orphansRemoved, int errors)
        => new()
        {
            ["embedded"] = embedded,
            ["updated"] = updated,
            ["orphans_removed"] = orphansRemoved,
            ["errors"] = errors,
        };
}
