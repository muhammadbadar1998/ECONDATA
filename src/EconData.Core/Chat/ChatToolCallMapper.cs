namespace EconData.Core.Chat;

/// <summary>Maps recorded tool calls onto the wire DTO.</summary>
public static class ChatToolCallMapper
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
