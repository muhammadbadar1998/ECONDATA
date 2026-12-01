using EconData.Core.Ai;
using EconData.Core.Analytics;
using EconData.Core.Catalog;
using EconData.Core.Chat;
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

        using var http = new HttpClient(overrides?.Handler ?? new HttpClientHandler(), disposeHandler: false);
        var embedder = overrides?.Embedder ?? new OllamaEmbedder(config, http, logger);
        var llm = overrides?.Llm ?? new LLMClient(config, http, logger);
        var vectorizer = new Vectorizer(catalog, seed, factory, store, embedder, forceReembed: false, logger);
        var k = options.IntValue("k", config.RagTopK);
        var analytics = new AnalyticsService(factory);

        IChatAssistant AssistantFactory(string systemPrompt)
        {
            var answerer = new RagAnswerer(vectorizer, llm, k, systemPrompt, logger, config.RagMinSimilarity, config.RagContextMaxChars);
            return new ChatOrchestrator(llm, answerer, analytics, catalog, seed, logger);
        }

        var chatOptions = new ChatOptions(
            K: k,
            ShowSources: options.Has("show-sources"),
            ShowTools: options.Has("show-tools"),
            SystemPromptPath: options.Value("system", string.Empty)!,
            Question: options.Value("question", string.Empty)!);

        return await ChatCommand.RunAsync(
            chatOptions,
            AssistantFactory,
            cancellationToken => ChatCommand.PreflightAsync(embedder, llm, cancellationToken),
            input,
            output,
            error,
            cancellationToken).ConfigureAwait(false);
    }
}
