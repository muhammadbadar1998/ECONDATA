using System.Net;
using System.Text.Json;
using EconData.Core.Ai;
using EconData.Core.Catalog;
using EconData.Core.Cli.Chat;
using EconData.Core.Configuration;
using EconData.Core.Rag;

namespace EconData.Tests;

public class ChatCommandTests
{
    private static AppConfig Config()
        => new()
        {
            OllamaHost = "http://ollama.test",
            OllamaEmbeddingModel = "nomic-embed-text",
            OllamaTimeout = 5,
            OllamaEmbeddingBatchSize = 8,
            LlmBaseUrl = "http://llm.test/v1",
            LlmModel = "qwen2.5:7b-instruct",
            LlmTimeout = 5,
        };

    [Fact]
    public async Task PreflightReportsOfflineEmbedder()
    {
        var handler = new StubHttpHandler().EnqueueRaw("down", "text/plain", HttpStatusCode.InternalServerError);
        using var http = new HttpClient(handler);
        var embedder = new OllamaEmbedder(Config(), http, delayAsync: (_, _) => Task.CompletedTask);

        var problem = await ChatCommand.PreflightAsync(embedder, new FakeChatModel());

        Assert.NotNull(problem);
        Assert.Contains("OLLAMA_HOST", problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PreflightReportsOfflineLlm()
    {
        var handler = new StubHttpHandler().EnqueueThrow("down");
        using var http = new HttpClient(handler);
        var llm = new LLMClient(Config(), http, delayAsync: (_, _) => Task.CompletedTask);

        var problem = await ChatCommand.PreflightAsync(new FakeEmbedder(), llm);

        Assert.NotNull(problem);
        Assert.Contains("not reachable", problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PreflightIsHealthyWithReachableServices()
    {
        var handler = new StubHttpHandler().EnqueueJson("""{"models":[{"model":"qwen2.5:7b-instruct"}]}""");
        using var http = new HttpClient(handler);
        var llm = new LLMClient(Config(), http, delayAsync: (_, _) => Task.CompletedTask);

        Assert.Null(await ChatCommand.PreflightAsync(new FakeEmbedder(), llm));
    }

    [Fact]
    public async Task PreflightRejectsNulls()
    {
        await Assert.ThrowsAsync<ArgumentNullException>(() => ChatCommand.PreflightAsync(null!, new FakeChatModel()));
        await Assert.ThrowsAsync<ArgumentNullException>(() => ChatCommand.PreflightAsync(new FakeEmbedder(), null!));
    }

    [Fact]
    public async Task RunAsyncTurnsPreflightExceptionIntoExitCodeOne()
    {
        var error = new StringWriter();
        var code = await ChatCommand.RunAsync(
            new ChatOptions(8, false, string.Empty, string.Empty),
            _ => new FakeAnswerer(),
            (_, _) => throw new InvalidOperationException("boom"),
            new StringReader(string.Empty),
            new StringWriter(),
            error,
            CancellationToken.None);

        Assert.Equal(1, code);
        Assert.Contains("Startup check failed", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsyncWithoutQuestionUsesRepl()
    {
        var code = await ChatCommand.RunAsync(
            new ChatOptions(8, false, string.Empty, string.Empty),
            _ => new FakeAnswerer(),
            (_, _) => Task.FromResult<string?>(null),
            new StringReader("exit\n"),
            new StringWriter(),
            new StringWriter(),
            CancellationToken.None);

        Assert.Equal(0, code);
    }

    private sealed class FakeEmbedder : IEmbedder
    {
        public int BatchSize => 8;

        public Task<bool> VerifyConnectivityAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<float[]>>(texts.Select(_ => new float[768]).ToList());

        public Task<float[]> EmbedQueryAsync(string text, CancellationToken cancellationToken = default)
            => Task.FromResult(new float[768]);
    }

    private sealed class FakeChatModel : IChatModel
    {
        public string Model => "fake";

        public Task<bool> VerifyConnectivityAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task<JsonElement> ChatAsync(IReadOnlyList<ChatTurn> messages, CancellationToken cancellationToken = default)
            => ChatAsync(messages, null, cancellationToken);

        public Task<JsonElement> ChatAsync(IReadOnlyList<ChatTurn> messages, JsonElement? tools, CancellationToken cancellationToken = default)
            => Task.FromResult(JsonDocument.Parse("""{"content":"answer"}""").RootElement.Clone());
    }

    private sealed class FakeAnswerer : IRagAnswerer
    {
        public string Model => "fake";

        public int K => 8;

        public Task<(string Text, IReadOnlyList<SearchHit> Docs)> AnswerAsync(
            string question,
            List<ChatTurn>? history = null,
            CancellationToken cancellationToken = default)
            => Task.FromResult<(string, IReadOnlyList<SearchHit>)>(("answer", Array.Empty<SearchHit>()));
    }
}
