using System.Text.Json;
using EconData.Core.Ai;
using EconData.Core.Catalog;
using EconData.Core.Chat;
using EconData.Core.Cli.Chat;

namespace EconData.Tests;

public class ChatReplTests
{
    private static SearchHit Doc() => new(
        "USA|gdp_usd",
        "entity_metric",
        "United States ... Latest: 27,369,400,000,000 (2024)",
        Json("{}"),
        0.8123);

    private static ChatToolCallRecord Call(
        string tool,
        object arguments,
        ChatToolCallStatus status = ChatToolCallStatus.Ok,
        int? rows = null,
        string? error = null)
        => new(tool, JsonSerializer.SerializeToElement(arguments), status, rows, error);

    [Fact]
    public void FormatSourcesIncludesKeyTypeAndSimilarity()
    {
        var text = ChatRepl.FormatSources(new[] { Doc() });
        Assert.Contains("USA|gdp_usd", text);
        Assert.Contains("entity_metric", text);
        Assert.Contains("0.8123", text);
    }

    [Fact]
    public void FormatSourcesEmpty()
    {
        Assert.Equal("  (no sources retrieved)", ChatRepl.FormatSources(Array.Empty<SearchHit>()));
    }

    [Fact]
    public void FormatToolCallsEmpty()
    {
        Assert.Equal("  (no tool calls)", ChatRepl.FormatToolCalls(Array.Empty<ChatToolCallRecord>()));
    }

    [Fact]
    public void FormatToolCallsCoversEveryStatusAndRowShape()
    {
        var calls = new[]
        {
            Call("get_series", new { entity = "USA", metric = "gdp_usd" }, rows: 45),
            Call("list_entities", new { }, ChatToolCallStatus.Ok, rows: 1),
            Call("list_metrics", new { }, ChatToolCallStatus.Ok, rows: 0),
            Call("get_series", new { entity = "USA" }, ChatToolCallStatus.Invalid, error: "Tool requires non-empty string parameter 'metric'."),
            Call("rank_entities", new { metric = "gdp_usd" }, ChatToolCallStatus.Failed, error: "database is busy"),
        };

        var text = ChatRepl.FormatToolCalls(calls);

        Assert.Contains("get_series(entity=\"USA\", metric=\"gdp_usd\") -> 45 rows", text, StringComparison.Ordinal);
        Assert.Contains("list_entities() -> 1 row", text, StringComparison.Ordinal);
        Assert.Contains("list_metrics() -> no rows", text, StringComparison.Ordinal);
        Assert.Contains("invalid: Tool requires non-empty string parameter 'metric'.", text, StringComparison.Ordinal);
        Assert.Contains("failed: database is busy", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReplAnswersAQuestion()
    {
        var assistant = new FakeAssistant();
        var (code, output) = await RunRepl(assistant, "What is the latest US GDP?\n");
        Assert.Equal(0, code);
        Assert.Contains("answer to What is the latest US GDP?", output);
        Assert.Equal(new[] { "What is the latest US GDP?" }, assistant.Questions);
    }

    [Theory]
    [InlineData("exit\n")]
    [InlineData("quit\n")]
    public async Task ReplExitsOnExitCommands(string input)
    {
        var assistant = new FakeAssistant();
        var (code, output) = await RunRepl(assistant, input);
        Assert.Equal(0, code);
        Assert.Contains("bye", output);
        Assert.Empty(assistant.Questions);
    }

    [Fact]
    public async Task ReplExitsOnEof()
    {
        var assistant = new FakeAssistant();
        var (code, _) = await RunRepl(assistant, string.Empty);
        Assert.Equal(0, code);
        Assert.Empty(assistant.Questions);
    }

    [Fact]
    public async Task ReplResetsHistory()
    {
        var assistant = new FakeAssistant();
        var (code, output) = await RunRepl(assistant, "first\nreset\nsecond\nexit\n");
        Assert.Equal(0, code);
        Assert.Contains("history cleared", output);
        Assert.Equal(new[] { "first", "second" }, assistant.Questions);
        Assert.Empty(assistant.Histories[0]!);
        Assert.Empty(assistant.Histories[1]!);
    }

    [Fact]
    public async Task ReplCarriesHistoryBetweenTurns()
    {
        var assistant = new FakeAssistant();
        await RunRepl(assistant, "first\nsecond\nexit\n");
        Assert.Empty(assistant.Histories[0]!);
        Assert.Equal(2, assistant.Histories[1]!.Count);
        Assert.Equal("first", assistant.Histories[1]![0].Content);
        Assert.Equal("answer to first", assistant.Histories[1]![1].Content);
    }

    [Fact]
    public async Task ReplIgnoresBlankLines()
    {
        var assistant = new FakeAssistant();
        await RunRepl(assistant, "\n   \nreal question\nexit\n");
        Assert.Equal(new[] { "real question" }, assistant.Questions);
    }

    [Fact]
    public async Task ReplShowSourcesFlag()
    {
        var (_, output) = await RunRepl(new FakeAssistant(), "gdp\nexit\n", showSources: true);
        Assert.Contains("Sources:", output);
        Assert.Contains("USA|gdp_usd", output);
        Assert.Contains("0.8123", output);
    }

    [Fact]
    public async Task ReplShowToolsFlag()
    {
        var calls = new[] { Call("get_series", new { entity = "USA", metric = "gdp_usd" }, rows: 45) };

        var (_, output) = await RunRepl(new FakeAssistant(calls: calls), "gdp\nexit\n", showTools: true);

        Assert.Contains("Tools:", output);
        Assert.Contains("get_series(entity=\"USA\", metric=\"gdp_usd\") -> 45 rows", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReplShowToolsWithoutCallsReportsNone()
    {
        var (_, output) = await RunRepl(new FakeAssistant(), "gdp\nexit\n", showTools: true);

        Assert.Contains("Tools:", output);
        Assert.Contains("(no tool calls)", output);
    }

    [Fact]
    public async Task SourcesCommandPrintsLastSources()
    {
        var (_, output) = await RunRepl(new FakeAssistant(), "gdp\nsources\nexit\n");
        Assert.Contains("Sources:", output);
        Assert.Contains("USA|gdp_usd (entity_metric) similarity=0.8123", output);
    }

    [Fact]
    public async Task ToolsCommandPrintsLastToolCalls()
    {
        var calls = new[] { Call("list_metrics", new { }, rows: 0) };

        var (_, output) = await RunRepl(new FakeAssistant(calls: calls), "gdp\ntools\nexit\n");

        Assert.Contains("Tools:", output);
        Assert.Contains("list_metrics() -> no rows", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ToolsCommandBeforeAnAnswerReportsNone()
    {
        var (_, output) = await RunRepl(new FakeAssistant(), "tools\nexit\n");

        Assert.Contains("Tools:", output);
        Assert.Contains("(no tool calls)", output);
    }

    [Fact]
    public async Task HelpCommandListsCommands()
    {
        var (_, output) = await RunRepl(new FakeAssistant(), "help\nexit\n");
        Assert.Contains("reset", output);
        Assert.Contains("tools", output);
        Assert.Contains("exit", output);
    }

    [Fact]
    public async Task LlmErrorPrintsSingleLineWithoutTraceback()
    {
        var assistant = new FakeAssistant(error: new LLMException("endpoint at http://x is down"));
        var (code, output) = await RunRepl(assistant, "gdp\nstill alive?\nexit\n");
        Assert.Equal(0, code);
        Assert.Contains("[error] endpoint at http://x is down", output);
        Assert.DoesNotContain("Traceback", output);
        Assert.DoesNotContain("at EconData", output);
        Assert.Equal(new[] { "gdp", "still alive?" }, assistant.Questions);
    }

    [Fact]
    public async Task UnexpectedErrorPrintsTypeName()
    {
        var assistant = new FakeAssistant(error: new InvalidOperationException("bad payload"));
        var (_, output) = await RunRepl(assistant, "gdp\nexit\n");
        Assert.Contains("[error] InvalidOperationException: bad payload", output);
    }

    [Fact]
    public void ReadSystemPromptReadsAndRejectsEmpty()
    {
        var path = Path.Combine(Path.GetTempPath(), "econdata-prompt-" + Guid.NewGuid().ToString("N") + ".txt");
        try
        {
            File.WriteAllText(path, "Be terse.\n");
            Assert.Equal("Be terse.", ChatRepl.ReadSystemPrompt(path));

            File.WriteAllText(path, "   \n");
            Assert.Throws<InvalidOperationException>(() => ChatRepl.ReadSystemPrompt(path));
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    [Fact]
    public async Task ChatCommandFailsOnUnreadableSystemFile()
    {
        var missing = Path.Combine(Path.GetTempPath(), "econdata-missing-" + Guid.NewGuid().ToString("N") + ".txt");
        var code = await ChatCommand.RunAsync(
            new ChatOptions(8, false, false, missing, string.Empty),
            _ => new FakeAssistant(),
            _ => Task.FromResult<string?>(null),
            new StringReader(string.Empty),
            new StringWriter(),
            new StringWriter(),
            CancellationToken.None);
        Assert.Equal(1, code);
    }

    [Fact]
    public async Task ChatCommandUsesCustomSystemPromptFile()
    {
        var path = Path.Combine(Path.GetTempPath(), "econdata-prompt-" + Guid.NewGuid().ToString("N") + ".txt");
        File.WriteAllText(path, "Be terse.");
        string? capturedPrompt = null;
        try
        {
            var code = await ChatCommand.RunAsync(
                new ChatOptions(8, true, true, path, "question"),
                prompt =>
                {
                    capturedPrompt = prompt;
                    return new FakeAssistant();
                },
                _ => Task.FromResult<string?>(null),
                new StringReader(string.Empty),
                new StringWriter(),
                new StringWriter(),
                CancellationToken.None);

            Assert.Equal(0, code);
            Assert.Equal("Be terse.", capturedPrompt);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task ChatCommandQuestionModeAnswersOnce()
    {
        var output = new StringWriter();
        var assistant = new FakeAssistant();
        var code = await ChatCommand.RunAsync(
            new ChatOptions(8, true, false, string.Empty, "latest US GDP"),
            _ => assistant,
            _ => Task.FromResult<string?>(null),
            new StringReader(string.Empty),
            output,
            new StringWriter(),
            CancellationToken.None);

        Assert.Equal(0, code);
        Assert.Contains("answer to latest US GDP", output.ToString());
        Assert.Contains("USA|gdp_usd", output.ToString());
    }

    [Fact]
    public async Task ChatCommandQuestionModePrintsToolsWhenRequested()
    {
        var output = new StringWriter();
        var calls = new[] { Call("list_metrics", new { }, rows: 0) };
        var code = await ChatCommand.RunAsync(
            new ChatOptions(8, false, true, string.Empty, "which metrics?"),
            _ => new FakeAssistant(calls: calls),
            _ => Task.FromResult<string?>(null),
            new StringReader(string.Empty),
            output,
            new StringWriter(),
            CancellationToken.None);

        Assert.Equal(0, code);
        Assert.Contains("Tools:", output.ToString());
        Assert.Contains("list_metrics() -> no rows", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ChatCommandExitsNonZeroWhenPreflightFails()
    {
        var error = new StringWriter();
        var code = await ChatCommand.RunAsync(
            new ChatOptions(8, false, false, string.Empty, string.Empty),
            _ => new FakeAssistant(),
            _ => Task.FromResult<string?>("The LLM endpoint is not reachable."),
            new StringReader(string.Empty),
            new StringWriter(),
            error,
            CancellationToken.None);

        Assert.Equal(1, code);
        Assert.Contains("not reachable", error.ToString());
    }

    private static async Task<(int Code, string Output)> RunRepl(
        IChatAssistant assistant,
        string input,
        bool showSources = false,
        bool showTools = false)
    {
        var output = new StringWriter();
        var code = await ChatRepl.RunAsync(assistant, 8, showSources, showTools, new StringReader(input), output, CancellationToken.None);
        return (code, output.ToString());
    }

    private static JsonElement Json(string text)
    {
        using var document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }

    [Fact]
    public async Task ReplStopsWhenPromptWriteFails()
    {
        var code = await ChatRepl.RunAsync(
            new FakeAssistant(),
            8,
            false,
            false,
            new StringReader("hello\n"),
            new ThrowingPromptWriter(),
            CancellationToken.None);

        Assert.Equal(0, code);
    }

    [Fact]
    public async Task ReplRollsBackHistoryWhenTurnFails()
    {
        var assistant = new MutatingFailAnswerer();
        var (code, output) = await RunRepl(assistant, "gdp\nexit\n");

        Assert.Equal(0, code);
        Assert.Contains("[error] bad payload", output, StringComparison.Ordinal);
        Assert.Empty(assistant.LastHistory!);
    }

    private sealed class MutatingFailAnswerer : IChatAssistant
    {
        public string Model => "mutating";

        public List<ChatTurn>? LastHistory { get; private set; }

        public Task<ChatResult> AnswerAsync(
            string question,
            List<ChatTurn>? history = null,
            CancellationToken cancellationToken = default)
        {
            LastHistory = history;
            history?.Add(new ChatTurn("user", question));
            history?.Add(new ChatTurn("assistant", "partial"));
            throw new LLMException("bad payload");
        }
    }

    private sealed class ThrowingPromptWriter : StringWriter
    {
        public override Task WriteAsync(string? value)
            => value == "you> " ? throw new IOException("closed") : base.WriteAsync(value);
    }

    private sealed class FakeAssistant : IChatAssistant
    {
        private readonly IReadOnlyList<SearchHit> _docs;
        private readonly IReadOnlyList<ChatToolCallRecord> _calls;
        private readonly Exception? _error;
        private readonly Queue<string> _answers;

        public FakeAssistant(
            IReadOnlyList<SearchHit>? docs = null,
            Exception? error = null,
            IEnumerable<string>? answers = null,
            IReadOnlyList<ChatToolCallRecord>? calls = null)
        {
            _docs = docs ?? new[] { Doc() };
            _calls = calls ?? Array.Empty<ChatToolCallRecord>();
            _error = error;
            _answers = new Queue<string>(answers ?? Array.Empty<string>());
        }

        public string Model => "fake-model";

        public List<string> Questions { get; } = new();

        public List<List<ChatTurn>?> Histories { get; } = new();

        public Task<ChatResult> AnswerAsync(string question, List<ChatTurn>? history = null, CancellationToken cancellationToken = default)
        {
            Questions.Add(question);
            Histories.Add(history is null ? null : new List<ChatTurn>(history));
            if (_error is not null)
            {
                throw _error;
            }

            var text = _answers.Count > 0 ? _answers.Dequeue() : $"answer to {question}";
            if (history is not null)
            {
                history.Add(new ChatTurn("user", question));
                history.Add(new ChatTurn("assistant", text));
            }

            return Task.FromResult(new ChatResult(
                text,
                ChatIntent.Subjective,
                _docs.Select(doc => doc.DocKey).ToList(),
                _calls,
                _docs));
        }
    }
}
