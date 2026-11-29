namespace EconData.Cli;

/// <summary>Top-level commands accepted by <see cref="Program"/>.</summary>
internal static class CliCommands
{
    public const string InitDb = "init-db";
    public const string CheckDb = "check-db";
    public const string Backup = "backup";
    public const string Doctor = "doctor";
    public const string Extract = "extract";
    public const string Export = "export";
    public const string Lake = "lake";
    public const string Vectorize = "vectorize";
    public const string Chat = "chat";

    public static readonly IReadOnlyList<string> All =
    [
        InitDb,
        CheckDb,
        Backup,
        Doctor,
        Extract,
        Export,
        Lake,
        Vectorize,
        Chat,
    ];
}

/// <summary>
/// Options accepted by the CLI parser. Kept next to the command list so the
/// documentation guard can reject flags that the binary does not understand.
/// </summary>
internal static class CliFlags
{
    public static readonly IReadOnlyList<string> All =
    [
        "bronze",
        "config",
        "db",
        "db-path",
        "dry-run",
        "entities",
        "entity",
        "gold",
        "include-derived",
        "k",
        "lake-dir",
        "metric",
        "metrics",
        "output-dir",
        "question",
        "recent-points",
        "reembed",
        "schema",
        "show-sources",
        "silver",
        "system",
        "to",
        "vec",
        "write-silver",
    ];
}
