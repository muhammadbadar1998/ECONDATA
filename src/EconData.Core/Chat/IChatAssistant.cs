using EconData.Core.Ai;

namespace EconData.Core.Chat;

/// <summary>Read-only question answering surface shared by the CLI and Web wrappers.</summary>
public interface IChatAssistant
{
    /// <summary>The chat model name used for the answer.</summary>
    string Model { get; }

    /// <summary>Answer one question, optionally carrying prior turns.</summary>
    Task<ChatResult> AnswerAsync(
        string question,
        List<ChatTurn>? history = null,
        CancellationToken cancellationToken = default);
}
