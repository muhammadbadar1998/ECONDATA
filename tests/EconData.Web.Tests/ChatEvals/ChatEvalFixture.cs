using EconData.Core.Ai;
using EconData.Core.Analytics;
using EconData.Core.Catalog;
using EconData.Core.Chat;
using EconData.Core.Configuration;
using EconData.Core.Data;
using EconData.Core.Entities;
using EconData.Core.Rag;
using EconData.TestSupport;
using EconData.Web.Services;
using NLog;

namespace EconData.Web.Tests.ChatEvals;

public sealed record ChatEvalRuntime(ChatAnswerService Service, string EmbeddingModel, string ChatModel);

/// <summary>
/// Builds the real chat stack (Ollama embedder, sqlite-vec store, vectorizer, RAG answerer,
/// LLM client, orchestrator, answer service) over a temporary database seeded by the real
/// pipeline. Constructed lazily so the default test run never touches Ollama.
/// </summary>
public sealed class ChatEvalFixture : IDisposable
{
    public static string Directory => Path.Combine(TestPaths.RepoRoot, "tests", "EconData.Web.Tests", "ChatEvals");
    public static string CasesPath => Path.Combine(Directory, "cases.json");
    public static string ConfigDirectory => Path.Combine(Directory, "config");

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly ILogger _logger = LogManager.CreateNullLogger();
    private readonly List<HttpClient> _clients = new();
    private TempStore? _store;
    private ChatEvalRuntime? _runtime;
    private bool _disposed;

    public async Task<ChatEvalRuntime> GetRuntimeAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_runtime is not null)
        {
            return _runtime;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _runtime ??= await CreateRuntimeAsync(cancellationToken).ConfigureAwait(false);
            return _runtime;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<ChatEvalRuntime> CreateRuntimeAsync(CancellationToken cancellationToken)
    {
        _store = new TempStore();
        var catalog = MetricsCatalog.Load(Path.Combine(ConfigDirectory, "metrics.json"));
        var seed = EntitySeed.Load(Path.Combine(ConfigDirectory, "entities.json"));
        var factory = await SeededPipeline.CreateAsync(
            _store,
            Path.Combine(TestPaths.RepoRoot, "sql", "sqlite", "schema.sql"),
            ConfigDirectory,
            catalog.Codes,
            _logger,
            new ChatEvalSeededSource(),
            cancellationToken).ConfigureAwait(false);

        var config = AppConfig.Load(TestPaths.RepoRoot);
        var vecPath = Path.IsPathRooted(config.SqliteVecExtensionPath)
            ? config.SqliteVecExtensionPath
            : Path.Combine(TestPaths.RepoRoot, config.SqliteVecExtensionPath);

        var embedder = new OllamaEmbedder(config, NewClient(), _logger);
        var vectorStore = new VectorStore(factory, vecPath, _logger);
        var vectorizer = new Vectorizer(catalog, seed, factory, vectorStore, embedder, forceReembed: true, _logger);

        if (!await embedder.VerifyConnectivityAsync(cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException(
                $"Ollama embeddings are unreachable at {config.OllamaHost}. Run `ollama serve` and " +
                $"`ollama pull {config.OllamaEmbeddingModel}` before ECONDATA_CHAT_EVALS=1.");
        }

        var llm = new LLMClient(config, NewClient(), _logger);
        if (!await llm.VerifyConnectivityAsync(cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException(
                $"Chat model endpoint is unreachable at {config.LlmBaseUrl}. Run `ollama serve` and " +
                $"`ollama pull {config.LlmModel}` before ECONDATA_CHAT_EVALS=1.");
        }

        var stats = await vectorizer.VectorizeAllAsync(config.RagRecentPoints, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (stats["errors"] != 0 || stats["embedded"] <= 0)
        {
            throw new InvalidOperationException(
                $"Chat eval vectorization did not complete cleanly (embedded={stats["embedded"]}, errors={stats["errors"]}).");
        }

        var rag = new RagAnswerer(
            vectorizer,
            llm,
            config.RagTopK,
            minSimilarity: config.RagMinSimilarity,
            maxContextChars: config.RagContextMaxChars,
            logger: _logger);
        var analytics = new AnalyticsService(factory);
        var orchestrator = new ChatOrchestrator(llm, rag, analytics, catalog, seed, _logger);
        return new ChatEvalRuntime(new ChatAnswerService(orchestrator), config.OllamaEmbeddingModel, config.LlmModel);
    }

    private HttpClient NewClient()
    {
        var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        _clients.Add(client);
        return client;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        foreach (var client in _clients)
        {
            client.Dispose();
        }

        _store?.Dispose();
        _gate.Dispose();
        (_logger as IDisposable)?.Dispose();
    }
}
