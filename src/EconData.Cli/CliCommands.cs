namespace EconData.Cli;

/// <summary>Top-level commands accepted by <see cref="Program"/>.</summary>
internal static class CliCommands
{
    public const string InitDb = "init-db";
    public const string CheckDb = "check-db";
    public const string Backup = "backup";
    public const string Doctor = "doctor";
    public const string Extract = "extract";
    public const string Lake = "lake";
    public const string Vectorize = "vectorize";
    public const string Chat = "chat";

    public static readonly IReadOnlyList<(string Command, string Description)> Descriptions =
    [
        (InitDb, "Create the SQLite dbe_* schema and exit"),
        (CheckDb, "Verify the SQLite schema integrity and exit"),
        (Backup, "Copy the SQLite database to --to PATH"),
        (Doctor, "Readiness check (SDK, DB, schema, sqlite-vec, Ollama, LLM)"),
        (Extract, "Run the extract/transform/load pipeline"),
        (Lake, "Show bronze/silver Parquet tier state"),
        (Vectorize, "Build/refresh the semantic catalog"),
        (Chat, "Ask the catalog"),
    ];

    public static IReadOnlyList<string> All { get; } =
        Descriptions.Select(entry => entry.Command).ToList();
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
        "gold",
        "k",
        "lake-dir",
        "metrics",
        "output-dir",
        "question",
        "recent-points",
        "reembed",
        "schema",
        "show-sources",
        "show-tools",
        "silver",
        "system",
        "to",
        "vec",
        "write-silver",
    ];
}
