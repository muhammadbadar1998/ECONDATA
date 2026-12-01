using System.Globalization;
using Microsoft.Extensions.Configuration;

namespace EconData.Core.Configuration;

/// <summary>
/// Strongly-typed application settings resolved from <c>config/appsettings.json</c>,
/// environment variables, and compiled defaults. Secrets are never required: the
/// SQLite database is a local file and the AI endpoint defaults to local Ollama.
/// </summary>
public sealed class AppConfig
{
    public const string DefaultSqlitePath = "./output/econdata.db";
    public const string DefaultOutputDir = "./output";
    public const string DefaultLakeDir = "./output/lake";
    public const string DefaultMetricsConfigPath = "./config/metrics.json";
    public const string DefaultEntitiesConfigPath = "./config/entities.json";
    public const string DefaultOllamaHost = "http://127.0.0.1:11434";
    public const string DefaultOllamaEmbeddingModel = "nomic-embed-text";
    public const string DefaultLlmBaseUrl = "http://127.0.0.1:11434/v1";
    public const string DefaultLlmModel = "qwen2.5:7b-instruct";
    public const string DefaultDbNomicsBaseUrl = "https://api.db.nomics.world/v22";
    public const int DefaultOllamaTimeoutSeconds = 60;
    public const int DefaultOllamaEmbeddingBatchSize = 32;
    public const int DefaultLlmTimeoutSeconds = 120;
    public const double DefaultLlmTemperature = 0.2;
    public const int DefaultRagTopK = 8;
    public const int DefaultRagRecentPoints = 5;
    public const double DefaultRagMinSimilarity = 0.0;
    public const int DefaultRagContextMaxChars = 12000;
    public const int DefaultLlmMaxTokens = 1024;
    public const string DefaultLogLevel = "INFO";

    public static string DefaultSqliteVecExtensionPath { get; } = ComputeSqliteVecExtensionPath();

    public string SqlitePath { get; init; } = DefaultSqlitePath;
    public string OutputDir { get; init; } = DefaultOutputDir;
    public string LakeDir { get; init; } = DefaultLakeDir;
    public string MetricsConfigPath { get; init; } = DefaultMetricsConfigPath;
    public string EntitiesConfigPath { get; init; } = DefaultEntitiesConfigPath;
    public string DbNomicsBaseUrl { get; init; } = DefaultDbNomicsBaseUrl;
    public string FredApiKey { get; init; } = string.Empty;
    public string EiaApiKey { get; init; } = string.Empty;
    public string SqliteVecExtensionPath { get; init; } = DefaultSqliteVecExtensionPath;
    public string OllamaHost { get; init; } = DefaultOllamaHost;
    public string OllamaEmbeddingModel { get; init; } = DefaultOllamaEmbeddingModel;
    public int OllamaTimeout { get; init; } = DefaultOllamaTimeoutSeconds;
    public int OllamaEmbeddingBatchSize { get; init; } = DefaultOllamaEmbeddingBatchSize;
    public string LlmBaseUrl { get; init; } = DefaultLlmBaseUrl;
    public string LlmApiKey { get; init; } = string.Empty;
    public string LlmModel { get; init; } = DefaultLlmModel;
    public int LlmTimeout { get; init; } = DefaultLlmTimeoutSeconds;
    public double LlmTemperature { get; init; } = DefaultLlmTemperature;
    public int RagTopK { get; init; } = DefaultRagTopK;
    public int RagRecentPoints { get; init; } = DefaultRagRecentPoints;
    public double RagMinSimilarity { get; init; } = DefaultRagMinSimilarity;
    public int RagContextMaxChars { get; init; } = DefaultRagContextMaxChars;
    public int LlmMaxTokens { get; init; } = DefaultLlmMaxTokens;
    public string LogLevel { get; init; } = DefaultLogLevel;

    public static AppConfig FromConfiguration(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return new AppConfig
        {
            SqlitePath = configuration["ECONDATA_SQLITE_PATH"] ?? DefaultSqlitePath,
            OutputDir = configuration["OUTPUT_DIR"] ?? DefaultOutputDir,
            LakeDir = configuration["ECONDATA_LAKE_DIR"] ?? DefaultLakeDir,
            MetricsConfigPath = configuration["CONFIG_PATH"] ?? DefaultMetricsConfigPath,
            EntitiesConfigPath = configuration["ECONDATA_ENTITIES_PATH"] ?? DefaultEntitiesConfigPath,
            DbNomicsBaseUrl = (configuration["DBNOMICS_BASE_URL"] ?? DefaultDbNomicsBaseUrl).TrimEnd('/'),
            FredApiKey = (configuration["FRED_API_KEY"] ?? string.Empty).Trim(),
            EiaApiKey = (configuration["EIA_API_KEY"] ?? configuration["EIA_API"] ?? string.Empty).Trim(),
            SqliteVecExtensionPath = configuration["ECONDATA_SQLITE_VEC_PATH"] ?? DefaultSqliteVecExtensionPath,
            OllamaHost = (configuration["OLLAMA_HOST"] ?? DefaultOllamaHost).TrimEnd('/'),
            OllamaEmbeddingModel = configuration["OLLAMA_EMBEDDING_MODEL"] ?? DefaultOllamaEmbeddingModel,
            OllamaTimeout = GetInt(configuration, "OLLAMA_TIMEOUT", DefaultOllamaTimeoutSeconds),
            OllamaEmbeddingBatchSize = GetInt(configuration, "OLLAMA_EMBEDDING_BATCH_SIZE", DefaultOllamaEmbeddingBatchSize),
            LlmBaseUrl = (configuration["LLM_BASE_URL"] ?? DefaultLlmBaseUrl).TrimEnd('/'),
            LlmApiKey = (configuration["LLM_API_KEY"] ?? string.Empty).Trim(),
            LlmModel = configuration["LLM_MODEL"] ?? DefaultLlmModel,
            LlmTimeout = GetInt(configuration, "LLM_TIMEOUT", DefaultLlmTimeoutSeconds),
            LlmTemperature = GetDouble(configuration, "LLM_TEMPERATURE", DefaultLlmTemperature),
            RagTopK = GetInt(configuration, "RAG_TOP_K", DefaultRagTopK),
            RagRecentPoints = GetInt(configuration, "RAG_RECENT_POINTS", DefaultRagRecentPoints),
            RagMinSimilarity = GetDouble(configuration, "RAG_MIN_SIMILARITY", DefaultRagMinSimilarity),
            RagContextMaxChars = GetInt(configuration, "RAG_CONTEXT_MAX_CHARS", DefaultRagContextMaxChars),
            LlmMaxTokens = GetInt(configuration, "LLM_MAX_TOKENS", DefaultLlmMaxTokens),
            LogLevel = (configuration["LOG_LEVEL"] ?? DefaultLogLevel).ToUpperInvariant(),
        };
    }

    public static AppConfig Load(string? contentRoot = null)
    {
        var configuration = new ConfigurationBuilder()
            .SetBasePath(contentRoot ?? Directory.GetCurrentDirectory())
            .AddJsonFile(Path.Combine("config", "appsettings.json"), optional: true, reloadOnChange: false)
            .AddEnvironmentVariables()
            .Build();
        return FromConfiguration(configuration);
    }

    private static int GetInt(IConfiguration configuration, string key, int fallback)
        => int.TryParse(configuration[key], NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : fallback;

    private static double GetDouble(IConfiguration configuration, string key, double fallback)
        => double.TryParse(configuration[key], NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : fallback;

    private static string ComputeSqliteVecExtensionPath()
    {
        var (rid, library) = OperatingSystem.IsWindows()
            ? ("win-x64", "vec0.dll")
            : OperatingSystem.IsMacOS()
                ? ("osx-arm64", "vec0.dylib")
                : ("linux-x64", "vec0.so");
        return Path.Combine("native", "sqlite-vec", rid, library);
    }
}
