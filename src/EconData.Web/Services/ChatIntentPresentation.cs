namespace EconData.Web.Services;

/// <summary>Case-insensitive presentation of the intent string returned by chat.</summary>
public static class ChatIntentPresentation
{
    public static bool IsObjective(string? intent)
        => string.Equals(intent, "objective", StringComparison.OrdinalIgnoreCase);

    public static string BadgeClass(string? intent)
        => IsObjective(intent) ? "bg-info" : "bg-success";
}
