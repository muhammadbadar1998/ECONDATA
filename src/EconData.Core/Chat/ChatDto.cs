using System.Text.Json;

namespace EconData.Core.Chat;

/// <summary>Incoming chat request.</summary>
public sealed record ChatRequest(
    string Question,
    IReadOnlyList<ChatTurnDto>? History = null);

/// <summary>Outgoing chat turn for the wire format.</summary>
public sealed record ChatTurnDto(string Role, string Content);

/// <summary>Wire representation of one tool call recorded for a chat answer.</summary>
public sealed record ChatToolCallDto(
    string Tool,
    JsonElement Arguments,
    string Status,
    int? Rows,
    string? Error)
{
    /// <summary>Project a core record onto the lower-case wire status.</summary>
    public static ChatToolCallDto FromRecord(ChatToolCallRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        return new ChatToolCallDto(
            record.Tool,
            record.Arguments,
            record.Status.ToString().ToLowerInvariant(),
            record.Rows,
            record.Error);
    }
}

/// <summary>Outgoing chat response.</summary>
public sealed record ChatResponse(
    string Answer,
    string Intent,
    IReadOnlyList<string> Sources,
    IReadOnlyList<string> ToolsUsed,
    IReadOnlyList<ChatToolCallDto> ToolCalls);
