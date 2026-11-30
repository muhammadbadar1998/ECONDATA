using EconData.Core.Ai;
using EconData.Core.Analytics;
using EconData.Core.Catalog;
using EconData.Core.Cli;
using EconData.Core.Cli.Chat;
using EconData.Core.Configuration;
using EconData.Core.Data;
using EconData.Core.Diagnostics;
using EconData.Core.Entities;
using EconData.Core.Extraction;
using EconData.Core.Lake;
using EconData.Core.Logging;
using EconData.Core.Rag;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using NLog;

namespace EconData.Cli;

internal static partial class Program
{
    private static async Task<int> ChatAsync(AppConfig config, string root, Arguments options, ILogger logger, TextReader input, TextWriter output, TextWriter error, CliOverrides? overrides, CancellationToken cancellationToken = default)
    {
        var catalog = MetricsCatalog.Load(CliPaths.Resolve(root, config.MetricsConfigPath));
        var seed = EntitySeed.Load(CliPaths.Resolve(root, config.EntitiesConfigPath));
        var factory = new SqliteConnectionFactory(CliPaths.Resolve(root, config.SqlitePath));
        var store = new VectorStore(factory, CliPaths.Resolve(root, config.SqliteVecExtensionPath), logger);

        var lake = LakePaths.Resolve(root, config.LakeDir);
        lake.EnsureDirectories();
        var gold = new GoldTier(lake.GoldPath, CliPaths.Resolve(root, "sql/duckdb/schema.sql"), logger);

        using var http = new HttpClient(overrides?.Handler ?? new HttpClientHandler(), disposeHandler: false);
        var embedder = overrides?.Embedder ?? new OllamaEmbedder(config, http, logger);
        var llm = overrides?.Llm ?? new LLMClient(config, http, logger);
        var vectorizer = new Vectorizer(catalog, seed, factory, store, embedder, forceReembed: false, logger,
            gold);
        var k = options.IntValue("k", config.RagTopK);

        IRagAnswerer AnswererFactory(string systemPrompt) => new RagAnswerer(vectorizer, llm, k, systemPrompt, logger, config.RagMinSimilarity, config.RagContextMaxChars);

        var chatOptions = new ChatOptions(
            K: k,
            ShowSources: options.Has("show-sources"),
            SystemPromptPath: options.Value("system", string.Empty)!,
            Question: options.Value("question", string.Empty)!);

        return await ChatCommand.RunAsync(
            chatOptions,
            AnswererFactory,
            (_, cancellationToken) => ChatCommand.PreflightAsync(embedder, llm, cancellationToken),
            input,
            output,
            error,
            cancellationToken).ConfigureAwait(false);
    }
}
