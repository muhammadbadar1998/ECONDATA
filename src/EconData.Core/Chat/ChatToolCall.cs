using System.Text.Json;

namespace EconData.Core.Chat;

/// <summary>How a tool call ended.</summary>
public enum ChatToolCallStatus
{
    /// <summary>The tool ran and returned a result, which may be empty.</summary>
    Ok,

    /// <summary>The validator rejected the tool name or its arguments before dispatch.</summary>
    Invalid,

    /// <summary>The tool was valid but dispatch threw.</summary>
    Failed,
}

/// <summary>An auditable record of one tool call the model attempted.</summary>
public sealed record ChatToolCallRecord(
    string Tool,
    JsonElement Arguments,
    ChatToolCallStatus Status,
    int? Rows,
    string? Error);

/// <summary>Renders tool-call arguments for the CLI and the Web transcript.</summary>
public static class ChatToolCallFormatting
{
    /// <summary>Format a JSON arguments object as <c>key=value, ...</c>; non-objects stay JSON.</summary>
    public static string FormatArguments(JsonElement arguments)
    {
        if (arguments.ValueKind == JsonValueKind.Undefined)
        {
            return string.Empty;
        }

        if (arguments.ValueKind != JsonValueKind.Object)
        {
            return JsonSerializer.Serialize(arguments);
        }

        return string.Join(", ", arguments.EnumerateObject()
            .Select(property => $"{property.Name}={JsonSerializer.Serialize(property.Value)}"));
    }
}
