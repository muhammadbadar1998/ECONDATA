using EconData.Core.Ai;
using EconData.Core.Chat;

namespace EconData.Web.Services;

public sealed record ChatAnswer(
    string Text,
    string Intent,
    IReadOnlyList<string> Sources,
    IReadOnlyList<string> ToolsUsed,
    IReadOnlyList<ChatToolCallDto> ToolCalls);

/// <summary>
/// One chat entry point for the page and /api/chat. Backend failures (Ollama/LLM/embedding
/// unreachable) become a friendly answer with intent <c>error</c> instead of a 500.
/// </summary>
public sealed class ChatAnswerService
{
    private readonly ChatOrchestrator _orchestrator;

    public ChatAnswerService(ChatOrchestrator orchestrator)
    {
        ArgumentNullException.ThrowIfNull(orchestrator);
        _orchestrator = orchestrator;
    }

    public async Task<ChatAnswer> AnswerAsync(string question, IReadOnlyList<ChatTurn>? history, CancellationToken cancellationToken = default)
    {
        try
        {
            var result = await _orchestrator.AnswerAsync(question, history?.ToList(), cancellationToken).ConfigureAwait(false);
            return new ChatAnswer(
                result.Text,
                result.Intent.ToString(),
                result.Sources,
                result.ToolsUsed,
                result.ToolCalls.Select(ChatToolCallMapper.FromRecord).ToList());
        }
        catch (Exception ex) when (ex is LLMException or EmbeddingException)
        {
            return new ChatAnswer(
                $"The assistant is unavailable right now. {ex.Message}",
                "error",
                Array.Empty<string>(),
                Array.Empty<string>(),
                Array.Empty<ChatToolCallDto>());
        }
    }
}
