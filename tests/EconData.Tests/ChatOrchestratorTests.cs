using System.Text.Json;
using EconData.Core.Ai;
using EconData.Core.Analytics;
using EconData.Core.Catalog;
using EconData.Core.Chat;
using EconData.Core.Configuration;
using EconData.Core.Data;
using EconData.Core.Entities;
using EconData.Core.Rag;
using NLog;

namespace EconData.Tests;

public class ChatOrchestratorTests : IDisposable
{
    private readonly string _dir;
    private readonly SqliteConnectionFactory _sqlite;
    private readonly AnalyticsService _analytics;
    private readonly MetricsCatalog _catalog;
    private readonly EntitySeed _seed;
    private readonly ILogger _logger = LogManager.CreateNullLogger();

    public ChatOrchestratorTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "econdata-chat-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _sqlite = new SqliteConnectionFactory(Path.Combine(_dir, "econdata.db"));
        new SchemaInitializer(_sqlite, _logger).Initialize(Path.Combine(TestPaths.RepoRoot, "sql/sqlite/schema.sql"));
        Seed();
        _analytics = new AnalyticsService(_sqlite);
        _catalog = MetricsCatalog.Load(TestPaths.ConfigFile("metrics.json"));
        _seed = EntitySeed.Load(TestPaths.ConfigFile("entities.json"));
    }

    public void Dispose()
    {
        (_logger as IDisposable)?.Dispose();
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }

        GC.SuppressFinalize(this);
    }

    private void Seed()
    {
        using var connection = _sqlite.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO dbe_entities (entity_code, entity_name, entity_type, is_aggregate, is_latest, is_active)
                VALUES ('USA', 'United States', 'country', 1, 1, 1), ('DEU', 'Germany', 'country', 1, 1, 1);
            INSERT INTO dbe_metrics (metric_code, metric_name, category, frequency, base_unit, aggregation_method)
                VALUES ('gdp_usd', 'GDP', 'historical', 'Annual', 'USD', 'sum');
            INSERT INTO dbe_sources (metric_id, provider, dataset, indicator_code, dimension_key, entity_scope)
                VALUES (1, 'WB', 'WDI', 'NY.GDP.MKTP.CD', 'country', 'all');
            INSERT INTO dbe_observations (metric_id, entity_id, source_id, start_date, end_date, val)
                VALUES (1, 1, 1, '2022-01-01', '2022-12-31', 100),
                       (1, 1, 1, '2023-01-01', '2023-12-31', 200),
                       (1, 2, 1, '2023-01-01', '2023-12-31', 50);
            """;
        command.ExecuteNonQuery();
    }

    private (ChatOrchestrator Orchestrator, FakeChatModel Model, FakeRag Rag) Create(params string[] replies)
    {
        var model = new FakeChatModel(replies);
        var rag = new FakeRag();
        return (new ChatOrchestrator(model, rag, _analytics, _catalog, _seed, _logger), model, rag);
    }

    private static string Final(string text) => JsonSerializer.Serialize(new { role = "assistant", content = text });

    private static string Intent(string value)
        => JsonSerializer.Serialize(new
        {
            role = "assistant",
            content = JsonSerializer.Serialize(new { intent = value }),
        });

    private static string ToolCall(string id, string name, object args)
        => JsonSerializer.Serialize(new
        {
            role = "assistant",
            content = string.Empty,
            tool_calls = new[]
            {
                new { id, type = "function", function = new { name, arguments = JsonSerializer.Serialize(args) } },
            },
        });

    private static string TwoToolCalls()
        => JsonSerializer.Serialize(new
        {
            role = "assistant",
            content = string.Empty,
            tool_calls = new object[]
            {
                new { id = "a", type = "function", function = new { name = "get_series", arguments = "{\"entity\":\"USA\",\"metric\":\"gdp_usd\"}" } },
                new { id = "b", type = "function", function = new { name = "list_entities", arguments = "{}" } },
            },
        });

    [Fact]
    public async Task StubModelRawIntentReply_IsObjective()
    {
        var probe = new StubChatModel("""{"role":"assistant","content":"{\"intent\":\"objective\"}"}""");
        var raw = await probe.ChatAsync(Array.Empty<ChatTurn>());
        Assert.Equal("{\"intent\":\"objective\"}", raw.GetProperty("content").GetString());

        var model = new StubChatModel(
            """{"role":"assistant","content":"{\"intent\":\"objective\"}"}""",
            """{"role":"assistant","content":"done"}""");
        var orchestrator = new ChatOrchestrator(model, new FakeRag(), _analytics, _catalog, _seed, _logger);

        var result = await orchestrator.AnswerAsync("which metrics?");

        Assert.Equal(ChatIntent.Objective, result.Intent);
        Assert.Equal("done", result.Text);
    }

    [Fact]
    public async Task RawIntentJsonReply_IsParsedAsObjective()
    {
        var (orchestrator, _, _) = Create(
            """{"role":"assistant","content":"{\"intent\":\"objective\"}"}""",
            Final("done"));

        var result = await orchestrator.AnswerAsync("which metrics?");

        Assert.Equal(ChatIntent.Objective, result.Intent);
        Assert.Equal("done", result.Text);
    }

    [Fact]
    public async Task EmptyQuestion_ReturnsEmptyWithoutCallingTheModel()
    {
        var (orchestrator, model, _) = Create(Final("unused"));

        var result = await orchestrator.AnswerAsync("   ");

        Assert.Equal(string.Empty, result.Text);
        Assert.Empty(model.Calls);
    }

    [Fact]
    public async Task SubjectiveQuestion_UsesRag()
    {
        var (orchestrator, _, rag) = Create(Intent("subjective"));

        var result = await orchestrator.AnswerAsync("What is GDP?");

        Assert.Equal(ChatIntent.Subjective, result.Intent);
        Assert.Equal("rag answer", result.Text);
        Assert.Equal("gdp_usd", Assert.Single(result.Sources));
        Assert.Equal(1, rag.Calls);
    }

    [Fact]
    public async Task ObjectiveQuestion_CallsToolAndReturnsFinalAnswer()
    {
        var (orchestrator, model, _) = Create(
            Intent("objective"),
            ToolCall("c1", "get_series", new { entity = "USA", metric = "gdp_usd" }),
            Final("USA GDP was 200 in 2023."));

        var result = await orchestrator.AnswerAsync("What is US GDP?");

        Assert.Equal(ChatIntent.Objective, result.Intent);
        Assert.Equal("USA GDP was 200 in 2023.", result.Text);
        Assert.Contains("get_series", result.ToolsUsed);
        var recorded = Assert.Single(result.ToolCalls);
        Assert.Equal("get_series", recorded.Tool);
        Assert.Equal(ChatToolCallStatus.Ok, recorded.Status);
        Assert.Equal(2, recorded.Rows);
        Assert.Equal("USA", recorded.Arguments.GetProperty("entity").GetString());
        Assert.Equal("gdp_usd", recorded.Arguments.GetProperty("metric").GetString());
        Assert.Null(recorded.Error);
        Assert.Equal(3, model.Calls.Count);
        var toolResult = Assert.Single(model.Calls[2], turn => turn.Role == "tool");
        Assert.Contains("200", toolResult.Content, StringComparison.Ordinal);
        Assert.Equal("c1", toolResult.ToolCallId);
    }

    [Fact]
    public async Task MultipleToolCalls_AreAllDispatched()
    {
        var (orchestrator, model, _) = Create(
            Intent("objective"),
            TwoToolCalls(),
            Final("done"));

        var result = await orchestrator.AnswerAsync("compare things");

        Assert.Equal(2, result.ToolsUsed.Count);
        Assert.Contains("get_series", result.ToolsUsed);
        Assert.Contains("list_entities", result.ToolsUsed);
        Assert.Equal(2, result.ToolCalls.Count);
        Assert.All(result.ToolCalls, call => Assert.Equal(ChatToolCallStatus.Ok, call.Status));
        Assert.Equal(2, result.ToolCalls[0].Rows);
        Assert.Equal(_seed.Entities.Count, result.ToolCalls[1].Rows);
        var toolResults = model.Calls[2].Where(turn => turn.Role == "tool").ToList();
        Assert.Equal(2, toolResults.Count);
        Assert.Contains("USA", toolResults[0].Content, StringComparison.Ordinal);
        Assert.Contains("DEU", toolResults[1].Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InvalidToolCall_IsReportedToTheModelAndDoesNotThrow()
    {
        var (orchestrator, model, _) = Create(
            Intent("objective"),
            ToolCall("c1", "get_series", new { entity = "USA" }),
            Final("I could not answer."));

        var result = await orchestrator.AnswerAsync("US GDP?");

        Assert.Equal("I could not answer.", result.Text);
        var recorded = Assert.Single(result.ToolCalls);
        Assert.Equal(ChatToolCallStatus.Invalid, recorded.Status);
        Assert.Null(recorded.Rows);
        Assert.Contains("metric", recorded.Error, StringComparison.Ordinal);
        var toolResult = Assert.Single(model.Calls[2], turn => turn.Role == "tool");
        Assert.Contains("Invalid call", toolResult.Content, StringComparison.Ordinal);
        Assert.Contains("metric", toolResult.Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DispatchReportsUnknownToolDirectly()
    {
        var (orchestrator, _, _) = Create();

        var result = await orchestrator.DispatchAsync(
            new ChatToolCall("drop_tables", JsonDocument.Parse("{}").RootElement.Clone()),
            CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Contains("Unknown tool", result.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DispatchCatchesToolExceptions()
    {
        var (orchestrator, _, _) = Create();

        var result = await orchestrator.DispatchAsync(
            new ChatToolCall("get_latest", JsonDocument.Parse("[]").RootElement.Clone()),
            CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Contains("failed", result.Text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task EmptyHistoryListUsesNoTurns()
    {
        var (orchestrator, model, _) = Create(Intent("objective"), Final("done"));

        await orchestrator.AnswerAsync("question", new List<ChatTurn>());

        var objectiveCall = model.Calls[1];
        Assert.DoesNotContain(objectiveCall, turn => turn.Role is "user" or "assistant" && turn.Content != "question");
    }

    [Fact]
    public async Task ShortHistoryUsesAllValidTurns()
    {
        var (orchestrator, model, _) = Create(Intent("objective"), Final("done"));
        var history = new List<ChatTurn>
        {
            new("user", "one"),
            new("assistant", "two"),
            new("user", "three"),
        };

        await orchestrator.AnswerAsync("question", history);

        var objectiveCall = model.Calls[1];
        Assert.Contains(objectiveCall, turn => turn.Content == "one");
        Assert.Contains(objectiveCall, turn => turn.Content == "three");
    }

    [Fact]
    public async Task HistoryIsTrimmedAndUnroledTurnsAreDropped()
    {
        var (orchestrator, model, _) = Create(Intent("objective"), Final("done"));
        var history = Enumerable.Range(0, 12)
            .Select(i => new ChatTurn(i % 2 == 0 ? "user" : "assistant", $"turn {i}"))
            .ToList();
        history.Add(new ChatTurn(string.Empty, "ignored"));

        await orchestrator.AnswerAsync("question", history);

        var objectiveCall = model.Calls[1];
        var historyTurns = objectiveCall.Where(turn => turn.Role is "user" or "assistant").ToList();
        Assert.Equal(11, historyTurns.Count);
        Assert.DoesNotContain(objectiveCall, turn => string.IsNullOrEmpty(turn.Role));
    }

    [Fact]
    public async Task MalformedAndObjectToolArgumentsAreTolerated()
    {
        var message = JsonSerializer.Serialize(new
        {
            role = "assistant",
            content = string.Empty,
            tool_calls = new object[]
            {
                new { id = "1", type = "function", function = new { name = "get_latest", arguments = "not json" } },
                new { id = "2", type = "function", function = new { name = "list_metrics", arguments = new { } } },
                new { id = "3", type = "function", function = new { name = "rank_entities", arguments = "{\"metric\":\"gdp_usd\",\"direction\":\"desc\",\"limit\":0}" } },
                new { id = "4", type = "function", function = new { name = "get_latest", arguments = "" } },
            },
        });
        var (orchestrator, _, _) = Create(Intent("objective"), message, Final("done"));

        var result = await orchestrator.AnswerAsync("question");

        Assert.Equal("done", result.Text);
        Assert.Equal(4, result.ToolsUsed.Count);
        Assert.All(result.ToolCalls, recorded => Assert.Equal(ChatToolCallStatus.Ok, recorded.Status));
    }

    [Fact]
    public async Task NonStringContentYieldsEmptyAnswer()
    {
        var (orchestrator, _, _) = Create(Intent("objective"), """{"role":"assistant","content":123}""");

        var result = await orchestrator.AnswerAsync("question");

        Assert.Contains("empty answer", result.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EmptyCatalogListMetricsReportsNone()
    {
        var metricsPath = Path.Combine(_dir, "empty-metrics.json");
        File.WriteAllText(metricsPath, """{"pipeline_settings":{},"metrics":[]}""");
        var model = new FakeChatModel(
            Intent("objective"),
            ToolCall("c1", "list_metrics", new { }),
            Final("done"));
        var orchestrator = new ChatOrchestrator(
            model,
            new FakeRag(),
            _analytics,
            MetricsCatalog.Load(metricsPath),
            _seed,
            _logger);

        var result = await orchestrator.AnswerAsync("question");

        var toolResult = Assert.Single(model.Calls[2], turn => turn.Role == "tool");
        Assert.Equal("(none)", toolResult.Content);
        Assert.Equal(0, Assert.Single(result.ToolCalls).Rows);
    }

    [Fact]
    public async Task UnknownTool_IsReported()
    {
        var (orchestrator, model, _) = Create(
            Intent("objective"),
            ToolCall("c1", "drop_tables", new { }),
            Final("done"));

        var result = await orchestrator.AnswerAsync("question");

        Assert.Equal("done", result.Text);
        Assert.Equal(ChatToolCallStatus.Invalid, Assert.Single(result.ToolCalls).Status);
        var toolResult = Assert.Single(model.Calls[2], turn => turn.Role == "tool");
        Assert.Contains("Unknown tool", toolResult.Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AllSupportedTools_ProduceFormattedResults()
    {
        var (orchestrator, model, _) = Create(
            Intent("objective"),
            JsonSerializer.Serialize(new
            {
                role = "assistant",
                content = string.Empty,
                tool_calls = new object[]
                {
                    new { id = "1", type = "function", function = new { name = "get_latest", arguments = "{\"metric\":\"gdp_usd\"}" } },
                    new { id = "2", type = "function", function = new { name = "compare_entities", arguments = "{\"metric\":\"gdp_usd\",\"entities\":[\"USA\",\"DEU\"]}" } },
                    new { id = "3", type = "function", function = new { name = "rank_entities", arguments = "{\"metric\":\"gdp_usd\",\"direction\":\"desc\",\"limit\":1}" } },
                    new { id = "4", type = "function", function = new { name = "list_metrics", arguments = "{}" } },
                    new { id = "5", type = "function", function = new { name = "list_entities", arguments = "{}" } },
                },
            }),
            Final("done"));

        var result = await orchestrator.AnswerAsync("question");

        Assert.Equal(5, result.ToolsUsed.Count);
        Assert.Equal(5, result.ToolCalls.Count);
        Assert.All(result.ToolCalls, call => Assert.Equal(ChatToolCallStatus.Ok, call.Status));
        Assert.Equal(2, result.ToolCalls[0].Rows);
        Assert.Equal(3, result.ToolCalls[1].Rows);
        Assert.Equal(0, result.ToolCalls[2].Rows);
        Assert.Equal(_catalog.Codes.Count, result.ToolCalls[3].Rows);
        Assert.Equal(_seed.Entities.Count, result.ToolCalls[4].Rows);
        var tools = model.Calls[2].Where(turn => turn.Role == "tool").Select(turn => turn.Content).ToList();
        Assert.Contains(tools, text => text.Contains("USA (gdp_usd)", StringComparison.Ordinal));
        Assert.Contains(tools, text => text.Contains("gdp_usd", StringComparison.Ordinal) && text.Contains("Gross Domestic Product", StringComparison.Ordinal));
        Assert.Equal(5, tools.Count);
        Assert.All(tools, text => Assert.False(string.IsNullOrWhiteSpace(text)));
    }

    [Fact]
    public async Task EmptyFinalContent_UsesFallbackText()
    {
        var (orchestrator, _, _) = Create(
            Intent("objective"),
            ToolCall("c1", "get_series", new { entity = "USA", metric = "gdp_usd" }),
            Final(""));

        var result = await orchestrator.AnswerAsync("question");

        Assert.Contains("empty answer", result.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ToolLoop_CapsAtThreeIterations()
    {
        var call = ToolCall("c", "list_metrics", new { });
        var (orchestrator, _, _) = Create(
            Intent("objective"),
            call, call, call, call);

        var result = await orchestrator.AnswerAsync("question");

        Assert.Contains("did not produce a final answer", result.Text, StringComparison.Ordinal);
        Assert.Equal(3, result.ToolCalls.Count);
        Assert.All(result.ToolCalls, recorded => Assert.Equal(ChatToolCallStatus.Ok, recorded.Status));
    }

    [Fact]
    public async Task FailedToolDispatch_IsRecordedWithoutRows()
    {
        var missing = new AnalyticsService(new SqliteConnectionFactory(Path.Combine(_dir, "missing.db")));
        var model = new FakeChatModel(
            Intent("objective"),
            ToolCall("c1", "get_latest", new { }),
            Final("could not read the store"));
        var orchestrator = new ChatOrchestrator(model, new FakeRag(), missing, _catalog, _seed, _logger);

        var result = await orchestrator.AnswerAsync("latest GDP");

        var recorded = Assert.Single(result.ToolCalls);
        Assert.Equal(ChatToolCallStatus.Failed, recorded.Status);
        Assert.Null(recorded.Rows);
        Assert.False(string.IsNullOrWhiteSpace(recorded.Error));
        Assert.Contains("get_latest", result.ToolsUsed);
    }

    [Fact]
    public async Task MalformedClassificationJson_DefaultsToSubjective()
    {
        var (orchestrator, _, _) = Create("not json");

        var result = await orchestrator.AnswerAsync("What is GDP?");

        Assert.Equal(ChatIntent.Subjective, result.Intent);
    }

    [Fact]
    public async Task ClassificationException_DefaultsToSubjective()
    {
        var (orchestrator, _, _) = Create();
        var model = new ThrowingChatModel();
        var rag = new FakeRag();
        var orchestratorWithFailure = new ChatOrchestrator(model, rag, _analytics, _catalog, _seed, _logger);

        var result = await orchestratorWithFailure.AnswerAsync("What is GDP?");

        Assert.Equal(ChatIntent.Subjective, result.Intent);
        Assert.Equal("rag answer", result.Text);
        Assert.NotEqual(orchestrator.Model, orchestratorWithFailure.Model);
    }

    [Fact]
    public async Task ClassificationConnectivityFailure_Propagates()
    {
        var orchestrator = new ChatOrchestrator(
            new ConnectivityFailingChatModel(),
            new FakeRag(),
            _analytics,
            _catalog,
            _seed,
            _logger);

        await Assert.ThrowsAsync<LLMException>(() => orchestrator.AnswerAsync("What is GDP?"));
    }

    [Fact]
    public async Task ClassificationCancellation_Propagates()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var orchestrator = new ChatOrchestrator(
            new CancellingChatModel(),
            new FakeRag(),
            _analytics,
            _catalog,
            _seed,
            _logger);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            orchestrator.AnswerAsync("What is GDP?", cancellationToken: cancellation.Token));
    }

    [Fact]
    public async Task ToolDispatchCancellation_Propagates()
    {
        var (orchestrator, _, _) = Create(
            Intent("objective"),
            ToolCall("c1", "get_series", new { entity = "USA", metric = "gdp_usd" }));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            orchestrator.AnswerAsync("latest US GDP", cancellationToken: cancellation.Token));
    }

    [Fact]
    public async Task EmptyToolArguments_FallBackToEmptyObject()
    {
        var (orchestrator, model, _) = Create(
            Intent("objective"),
            """{"role":"assistant","content":"","tool_calls":[{"id":"1","function":{"name":"list_metrics"}}]}""",
            Final("done"));

        await orchestrator.AnswerAsync("question");

        var tool = Assert.Single(model.Calls[2], turn => turn.Role == "tool");
        Assert.Contains("gdp_usd", tool.Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InvalidArgumentsString_FallsBackToEmptyObject()
    {
        var (orchestrator, model, _) = Create(
            Intent("objective"),
            """{"role":"assistant","content":"","tool_calls":[{"id":"1","function":{"name":"list_entities","arguments":"{bad json"}}]}""",
            Final("done"));

        await orchestrator.AnswerAsync("question");

        var tool = Assert.Single(model.Calls[2], turn => turn.Role == "tool");
        Assert.Contains("USA", tool.Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NoDataSeries_IsReported()
    {
        var (orchestrator, model, _) = Create(
            Intent("objective"),
            ToolCall("c", "get_series", new { entity = "NOPE", metric = "gdp_usd" }),
            Final("done"));

        var result = await orchestrator.AnswerAsync("question");

        var recorded = Assert.Single(result.ToolCalls);
        Assert.Equal(ChatToolCallStatus.Ok, recorded.Status);
        Assert.Equal(0, recorded.Rows);
        Assert.Null(recorded.Error);
        var tool = Assert.Single(model.Calls[2], turn => turn.Role == "tool");
        Assert.Contains("No data found", tool.Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task HistoryIsTrimmedAndAppended()
    {
        var history = Enumerable.Range(0, 12)
            .Select(index => new ChatTurn(index % 2 == 0 ? "user" : "assistant", $"message {index}"))
            .ToList();
        var (orchestrator, model, _) = Create(
            Intent("objective"),
            Final("answer"));

        await orchestrator.AnswerAsync("question", history);

        Assert.Equal(14, history.Count);
        Assert.Equal("question", history[^2].Content);
        Assert.Equal("answer", history[^1].Content);
        Assert.Equal(11, model.Calls[1].Count(turn => turn.Role is "user" or "assistant"));
    }

    private sealed class FakeChatModel : IChatModel
    {
        private readonly Queue<string> _replies;

        public FakeChatModel(params string[] replies) => _replies = new Queue<string>(replies);

        public string Model => "fake";

        public List<IReadOnlyList<ChatTurn>> Calls { get; } = new();

        public Task<bool> VerifyConnectivityAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task<JsonElement> ChatAsync(IReadOnlyList<ChatTurn> messages, CancellationToken cancellationToken = default)
            => ChatAsync(messages, null, cancellationToken);

        public Task<JsonElement> ChatAsync(IReadOnlyList<ChatTurn> messages, JsonElement? tools, CancellationToken cancellationToken = default)
        {
            Calls.Add(messages.ToList());
            var reply = _replies.Count > 0 ? _replies.Dequeue() : """{"role":"assistant","content":"fallback"}""";
            return Task.FromResult(JsonDocument.Parse(reply).RootElement.Clone());
        }
    }

    private sealed class ThrowingChatModel : IChatModel
    {
        public string Model => "throwing";

        public Task<bool> VerifyConnectivityAsync(CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("offline");

        public Task<JsonElement> ChatAsync(IReadOnlyList<ChatTurn> messages, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("offline");

        public Task<JsonElement> ChatAsync(IReadOnlyList<ChatTurn> messages, JsonElement? tools, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("offline");
    }

    private sealed class ConnectivityFailingChatModel : IChatModel
    {
        public string Model => "offline";

        public Task<bool> VerifyConnectivityAsync(CancellationToken cancellationToken = default)
            => throw new LLMException("offline");

        public Task<JsonElement> ChatAsync(IReadOnlyList<ChatTurn> messages, CancellationToken cancellationToken = default)
            => Task.FromException<JsonElement>(new LLMException("offline"));

        public Task<JsonElement> ChatAsync(IReadOnlyList<ChatTurn> messages, JsonElement? tools, CancellationToken cancellationToken = default)
            => Task.FromException<JsonElement>(new LLMException("offline"));
    }

    private sealed class CancellingChatModel : IChatModel
    {
        public string Model => "cancelling";

        public Task<bool> VerifyConnectivityAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(true);

        public Task<JsonElement> ChatAsync(IReadOnlyList<ChatTurn> messages, CancellationToken cancellationToken = default)
            => Task.FromException<JsonElement>(new OperationCanceledException());

        public Task<JsonElement> ChatAsync(IReadOnlyList<ChatTurn> messages, JsonElement? tools, CancellationToken cancellationToken = default)
            => Task.FromException<JsonElement>(new OperationCanceledException());
    }

    private sealed class FakeRag : IRagAnswerer
    {
        public string Model => "fake-rag";

        public int K => 3;

        public int Calls { get; private set; }

        public Task<(string Text, IReadOnlyList<SearchHit> Docs)> AnswerAsync(
            string question,
            List<ChatTurn>? history = null,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult<(string, IReadOnlyList<SearchHit>)>(("rag answer", new[]
            {
                new SearchHit("gdp_usd", "metric", "GDP", JsonSerializer.SerializeToElement(new { }), 0.9),
            }));
        }
    }
}
