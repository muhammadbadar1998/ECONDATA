using System.Text.Json;
using EconData.Core.Ai;
using EconData.Core.Analytics;
using EconData.Core.Calendar;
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
        _analytics = new AnalyticsService(_sqlite, gold: null, ServingStore.Sqlite);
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

        Assert.Contains("Unknown tool", result, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DispatchCatchesToolExceptions()
    {
        var (orchestrator, _, _) = Create();

        var result = await orchestrator.DispatchAsync(
            new ChatToolCall("get_latest", JsonDocument.Parse("[]").RootElement.Clone()),
            CancellationToken.None);

        Assert.Contains("failed", result, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task DispatchGetCalendarWithoutReaderReportsNoEvents()
    {
        var (orchestrator, _, _) = Create();

        var result = await orchestrator.DispatchAsync(
            new ChatToolCall("get_calendar", JsonDocument.Parse("{}").RootElement.Clone()),
            CancellationToken.None);

        Assert.Contains("No calendar events", result, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DispatchGetCalendarFormatsFilteredEvents()
    {
        var reader = new FakeCalendarReader();
        var orchestrator = new ChatOrchestrator(
            new FakeChatModel(),
            new FakeRag(),
            _analytics,
            _catalog,
            _seed,
            _logger,
            reader);
        var arguments = JsonDocument.Parse(
            """{"entity":"USA","category":"Inflation","importance":2,"from":"2024-01-01","to":"2024-01-31"}""").RootElement.Clone();

        var result = await orchestrator.DispatchAsync(new ChatToolCall("get_calendar", arguments), CancellationToken.None);

        Assert.Contains("CPI", result, StringComparison.Ordinal);
        Assert.Contains("actual=3.4%", result, StringComparison.Ordinal);
        Assert.Equal((new DateOnly(2024, 1, 1), new DateOnly(2024, 1, 31), "USA", "Inflation", (int?)2), reader.LastQuery);
    }

    [Fact]
    public async Task DispatchGetCalendarUsesDefaultsForMissingArguments()
    {
        var reader = new FakeCalendarReader();
        var orchestrator = new ChatOrchestrator(
            new FakeChatModel(),
            new FakeRag(),
            _analytics,
            _catalog,
            _seed,
            _logger,
            reader);
        var arguments = JsonDocument.Parse("""{"importance":"high"}""").RootElement.Clone();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);

        await orchestrator.DispatchAsync(new ChatToolCall("get_calendar", arguments), CancellationToken.None);

        Assert.Equal(today.AddDays(-1), reader.LastQuery.From);
        Assert.Equal(today.AddDays(30), reader.LastQuery.To);
        Assert.Null(reader.LastQuery.Importance);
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

        await orchestrator.AnswerAsync("question");

        var toolResult = Assert.Single(model.Calls[2], turn => turn.Role == "tool");
        Assert.Equal("(none)", toolResult.Content);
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

        await orchestrator.AnswerAsync("question");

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

    private sealed class FakeCalendarReader : IEconomicCalendarReader
    {
        public (DateOnly From, DateOnly To, string? Entity, string? Category, int? Importance) LastQuery { get; private set; }

        public IReadOnlyList<EconomicCalendarEvent> GetEvents(
            DateOnly from,
            DateOnly to,
            string? entityCode = null,
            string? category = null,
            int? minImportance = null,
            int limit = 200)
        {
            LastQuery = (from, to, entityCode, category, minImportance);
            return new[]
            {
                new EconomicCalendarEvent(
                    EventId: 1,
                    EntityCode: entityCode ?? "USA",
                    EventName: "CPI",
                    Category: category,
                    ReleaseTimestamp: new DateTimeOffset(2024, 1, 15, 13, 30, 0, TimeSpan.Zero),
                    Importance: minImportance ?? 3,
                    ActualText: "3.4%",
                    PreviousText: "3.1%",
                    RevisedText: null,
                    ForecastText: "3.2%",
                    TeForecastText: "3.3%",
                    ActualValue: 3.4,
                    Unit: "%",
                    Currency: "USD",
                    SourceUrl: null),
            };
        }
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
