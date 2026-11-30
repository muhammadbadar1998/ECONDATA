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
