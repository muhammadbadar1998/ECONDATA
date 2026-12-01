using EconData.Core.Ai;
using EconData.Core.Catalog;
using EconData.Core.Chat;

namespace EconData.Core.Cli.Chat;

/// <summary>Interactive read-only REPL helpers for the catalog assistant.</summary>
public static class ChatRepl
{
    public const string Banner =
        "EconData catalog assistant (tool-first; RAG fallback)\n" +
        "Type a question and press Enter. Commands: help, tools, sources, reset, exit";

    private static readonly HashSet<string> ExitCommands = new(StringComparer.Ordinal)
    {
        "exit", "quit", ":q", "/exit", "/quit",
    };

    public static string FormatSources(IReadOnlyList<SearchHit> docs)
    {
        ArgumentNullException.ThrowIfNull(docs);
        if (docs.Count == 0)
        {
            return "  (no sources retrieved)";
        }

        var lines = docs.Select((doc, index) =>
            $"  [{index + 1}] {doc.DocKey} ({doc.DocType}) similarity={doc.Similarity:F4}");
        return string.Join("\n", lines);
    }

    public static string FormatToolCalls(IReadOnlyList<ChatToolCallRecord> calls)
    {
        ArgumentNullException.ThrowIfNull(calls);
        if (calls.Count == 0)
        {
            return "  (no tool calls)";
        }

        var lines = calls.Select((call, index) => $"  [{index + 1}] {FormatToolCall(call)}");
        return string.Join("\n", lines);
    }

    private static string FormatToolCall(ChatToolCallRecord call)
    {
        var arguments = ChatToolCallFormatting.FormatArguments(call.Arguments);
        var invocation = arguments.Length == 0 ? $"{call.Tool}()" : $"{call.Tool}({arguments})";
        return call.Status switch
        {
            ChatToolCallStatus.Ok when call.Rows is { } rows && rows > 0 => $"{invocation} -> {RowsLabel(rows)}",
            ChatToolCallStatus.Ok => $"{invocation} -> no rows",
            ChatToolCallStatus.Invalid => $"{invocation} -> invalid: {call.Error}",
            _ => $"{invocation} -> failed: {call.Error}",
        };
    }

    private static string RowsLabel(int rows) => rows == 1 ? "1 row" : $"{rows} rows";

    public static string ReadSystemPrompt(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var text = File.ReadAllText(path).Trim();
        if (text.Length == 0)
        {
            throw new InvalidOperationException($"System prompt file '{path}' is empty.");
        }

        return text;
    }

    /// <summary>Answer one question, print it, and record it in <paramref name="history"/>. Errors print as a single line.</summary>
    public static async Task<ChatResult?> HandleTurnAsync(
        IChatAssistant assistant,
        string question,
        List<ChatTurn> history,
        TextWriter output,
        bool showSources = false,
        bool showTools = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(assistant);
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(output);

        ChatResult result;
        try
        {
            result = await assistant.AnswerAsync(question, history, cancellationToken).ConfigureAwait(false);
        }
        catch (LLMException ex)
        {
            await output.WriteLineAsync($"[error] {ex.Message}").ConfigureAwait(false);
            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await output.WriteLineAsync($"[error] {ex.GetType().Name}: {ex.Message}").ConfigureAwait(false);
            return null;
        }

        await output.WriteLineAsync(result.Text).ConfigureAwait(false);
        if (showTools)
        {
            await output.WriteLineAsync().ConfigureAwait(false);
            await output.WriteLineAsync("Tools:").ConfigureAwait(false);
            await output.WriteLineAsync(FormatToolCalls(result.ToolCalls)).ConfigureAwait(false);
        }

        if (showSources)
        {
            await output.WriteLineAsync().ConfigureAwait(false);
            await output.WriteLineAsync("Sources:").ConfigureAwait(false);
            await output.WriteLineAsync(FormatSources(result.SourceDocuments ?? Array.Empty<SearchHit>())).ConfigureAwait(false);
        }

        return result;
    }

    public static async Task<int> RunAsync(
        IChatAssistant assistant,
        int k,
        bool showSources,
        bool showTools,
        TextReader input,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(assistant);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);

        var history = new List<ChatTurn>();
        ChatResult? lastResult = null;

        await output.WriteLineAsync(Banner).ConfigureAwait(false);
        await output.WriteLineAsync($"model={assistant.Model}  top_k={k}").ConfigureAwait(false);
        await output.WriteLineAsync().ConfigureAwait(false);

        while (true)
        {
            try
            {
                await output.WriteAsync("you> ").ConfigureAwait(false);
                await output.FlushAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is ObjectDisposedException or IOException)
            {
                break;
            }

            var line = await input.ReadLineAsync().ConfigureAwait(false);
            if (line is null)
            {
                await output.WriteLineAsync().ConfigureAwait(false);
                break;
            }

            var question = line.Trim();
            if (question.Length == 0)
            {
                continue;
            }

            var lowered = question.ToLowerInvariant();
            if (ExitCommands.Contains(lowered))
            {
                await output.WriteLineAsync("bye").ConfigureAwait(false);
                break;
            }

            if (lowered == "help")
            {
                await output.WriteLineAsync("Commands: help, tools (last answer), sources (last answer), reset (clear history), exit/quit").ConfigureAwait(false);
                continue;
            }

            if (lowered == "reset")
            {
                history.Clear();
                await output.WriteLineAsync("conversation history cleared").ConfigureAwait(false);
                continue;
            }

            if (lowered == "tools")
            {
                await output.WriteLineAsync("Tools:").ConfigureAwait(false);
                await output.WriteLineAsync(lastResult is null ? "  (no tool calls)" : FormatToolCalls(lastResult.ToolCalls)).ConfigureAwait(false);
                continue;
            }

            if (lowered == "sources")
            {
                await output.WriteLineAsync("Sources:").ConfigureAwait(false);
                await output.WriteLineAsync(lastResult is null
                    ? "  (no sources retrieved)"
                    : FormatSources(lastResult.SourceDocuments ?? Array.Empty<SearchHit>())).ConfigureAwait(false);
                continue;
            }

            var before = history.Count;
            var result = await HandleTurnAsync(assistant, question, history, output, showSources, showTools, cancellationToken).ConfigureAwait(false);
            if (result is not null)
            {
                lastResult = result;
            }
            else if (before != history.Count)
            {
                history.RemoveRange(before, history.Count - before);
            }
        }

        return 0;
    }
}
