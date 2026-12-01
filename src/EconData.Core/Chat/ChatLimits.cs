namespace EconData.Core.Chat;

/// <summary>Product limits for the tool-first chat loop.</summary>
public static class ChatLimits
{
    public const int MaxToolIterations = 3;
    public const int ObjectiveHistoryMessages = 10;
    public const int LatestSnapshotRows = 20;
    public const int DefaultRankLimit = 10;
    public const int MaxRankLimit = 100;
}
