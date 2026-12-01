using System.Text.Json;
using EconData.Core.Ai;
using EconData.Core.Analytics;
using EconData.Core.Catalog;
using EconData.Core.Chat;
using EconData.Core.Configuration;
using EconData.Core.Data;
using EconData.Core.Entities;
using EconData.Core.Rag;
using EconData.Web.Services;
using NLog;

namespace EconData.Web.Tests;

public class ChatAnswerServiceTests : IDisposable
{
    private readonly TempStore _store = new();
    private readonly ILogger _logger = LogManager.CreateNullLogger();

    public void Dispose()
    {
        (_logger as IDisposable)?.Dispose();
        _store.Dispose();
        GC.SuppressFinalize(this);
    }

    private ChatAnswerService Create(IRagAnswerer rag)
    {
        var catalog = MetricsCatalog.Load(TestPaths.ConfigFile("metrics.json"));
        var seed = EntitySeed.Load(TestPaths.ConfigFile("entities.json"));
        var analytics = new AnalyticsService(new SqliteConnectionFactory(_store.DatabasePath));
        return new ChatAnswerService(new ChatOrchestrator(
            new StubChatModel(),
            rag,
            analytics,
            catalog,
            seed,
            _logger));
    }

    [Fact]
    public async Task SuccessReturnsTheAnswerAndIntent()
    {
        var service = Create(new TestAnswerer(() => ("the answer", Array.Empty<SearchHit>())));

        var answer = await service.AnswerAsync("what is gdp?", null);

        Assert.Equal("the answer", answer.Text);
        Assert.Equal("Subjective", answer.Intent);
    }

    [Theory]
    [InlineData("llm")]
    [InlineData("embedding")]
    public async Task BackendFailuresBecomeFriendlyErrorAnswers(string kind)
    {
        var service = Create(new TestAnswerer(() => kind == "llm"
            ? throw new LLMException("LLM is down")
            : throw new EmbeddingException("Ollama is down")));

        var answer = await service.AnswerAsync("what is gdp?", null);

        Assert.Equal("error", answer.Intent);
        Assert.Contains("unavailable", answer.Text);
        Assert.Empty(answer.Sources);
        Assert.Empty(answer.ToolCalls);
    }

    [Fact]
    public async Task ObjectiveAnswerMapsToolCallsToTheWireDto()
    {
        var service = new ChatAnswerService(new ChatOrchestrator(
            new ToolCallingChatModel(),
            new TestAnswerer(() => ("unused", Array.Empty<SearchHit>())),
            new AnalyticsService(new SqliteConnectionFactory(_store.DatabasePath)),
            MetricsCatalog.Load(TestPaths.ConfigFile("metrics.json")),
            EntitySeed.Load(TestPaths.ConfigFile("entities.json")),
            _logger));

        var answer = await service.AnswerAsync("which metrics?", null);

        Assert.Equal("Objective", answer.Intent);
        var call = Assert.Single(answer.ToolCalls);
        Assert.Equal("list_metrics", call.Tool);
        Assert.Equal("ok", call.Status);
        Assert.True(call.Rows > 0);
        Assert.Null(call.Error);
        Assert.Contains("list_metrics", answer.ToolsUsed);
    }

    [Fact]
    public async Task EmptyQuestionReturnsNoToolCalls()
    {
        var service = Create(new TestAnswerer(() => ("unused", Array.Empty<SearchHit>())));

        var answer = await service.AnswerAsync("   ", null);

        Assert.Equal(string.Empty, answer.Text);
        Assert.Empty(answer.ToolCalls);
    }

    private sealed class ToolCallingChatModel : IChatModel
    {
        private readonly Queue<string> _replies = new(new[]
        {
            JsonSerializer.Serialize(new { role = "assistant", content = JsonSerializer.Serialize(new { intent = "objective" }) }),
            JsonSerializer.Serialize(new
            {
                role = "assistant",
                content = string.Empty,
                tool_calls = new[]
                {
                    new { id = "c1", type = "function", function = new { name = "list_metrics", arguments = "{}" } },
                },
            }),
            JsonSerializer.Serialize(new { role = "assistant", content = "There are metrics." }),
        });

        public string Model => "tool-calling";

        public Task<bool> VerifyConnectivityAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(true);

        public Task<JsonElement> ChatAsync(IReadOnlyList<ChatTurn> messages, CancellationToken cancellationToken = default)
            => ChatAsync(messages, tools: null, cancellationToken);

        public Task<JsonElement> ChatAsync(
            IReadOnlyList<ChatTurn> messages,
            JsonElement? tools,
            CancellationToken cancellationToken = default)
        {
            var reply = _replies.Count > 0 ? _replies.Dequeue() : """{"role":"assistant","content":"done"}""";
            return Task.FromResult(JsonDocument.Parse(reply).RootElement.Clone());
        }
    }

    private sealed class TestAnswerer(Func<(string Text, IReadOnlyList<SearchHit> Docs)> answer) : IRagAnswerer
    {
        public string Model => "test";

        public int K => 1;

        public Task<(string Text, IReadOnlyList<SearchHit> Docs)> AnswerAsync(
            string question,
            List<ChatTurn>? history = null,
            CancellationToken cancellationToken = default)
            => Task.FromResult(answer());
    }
}
