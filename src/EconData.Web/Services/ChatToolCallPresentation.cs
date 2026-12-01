namespace EconData.Web.Services;

/// <summary>Presentation helpers for the tool calls recorded on a chat answer.</summary>
public static class ChatToolCallPresentation
{
    public static string BadgeClass(string? status)
        => status switch
        {
            "ok" => "bg-success",
            "invalid" => "bg-warning text-dark",
            "failed" => "bg-danger",
            _ => "bg-secondary",
        };

    public static string RowsLabel(int? rows)
        => rows switch
        {
            1 => "1 row",
            > 1 => $"{rows} rows",
            _ => "no rows",
        };
}
