using System.Text.Json.Serialization;
using EconData.Core.Analytics;
using EconData.Core.Chat;

namespace EconData.Web.Services;

/// <summary>
/// Source-generated JSON metadata for the API DTOs. Naming/enum behaviour matches the web
/// defaults; the reflection resolver is kept as a fallback for anonymous error payloads.
/// </summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(OverviewStats))]
[JsonSerializable(typeof(MetricCoverage))]
[JsonSerializable(typeof(SeriesPoint))]
[JsonSerializable(typeof(LatestSnapshotRow))]
[JsonSerializable(typeof(EntitySummary))]
[JsonSerializable(typeof(RunSummary))]
[JsonSerializable(typeof(GrowthPoint))]
[JsonSerializable(typeof(RankingRow))]
[JsonSerializable(typeof(CorrelationResult))]
[JsonSerializable(typeof(FreshnessRecord))]
[JsonSerializable(typeof(LakeStatus))]
[JsonSerializable(typeof(MetricItem))]
[JsonSerializable(typeof(JobRequest))]
[JsonSerializable(typeof(JobStatus))]
[JsonSerializable(typeof(LogEntry))]
[JsonSerializable(typeof(DashboardLayout))]
[JsonSerializable(typeof(ChatRequest))]
[JsonSerializable(typeof(ChatResponse))]
[JsonSerializable(typeof(ChatToolCallDto))]
[JsonSerializable(typeof(List<ChatToolCallDto>))]
[JsonSerializable(typeof(List<MetricCoverage>))]
[JsonSerializable(typeof(List<SeriesPoint>))]
[JsonSerializable(typeof(List<LatestSnapshotRow>))]
[JsonSerializable(typeof(List<EntitySummary>))]
[JsonSerializable(typeof(List<RunSummary>))]
[JsonSerializable(typeof(List<GrowthPoint>))]
[JsonSerializable(typeof(List<RankingRow>))]
[JsonSerializable(typeof(List<CorrelationResult>))]
[JsonSerializable(typeof(List<FreshnessRecord>))]
[JsonSerializable(typeof(List<MetricItem>))]
[JsonSerializable(typeof(List<LogEntry>))]
[JsonSerializable(typeof(LogEntry[]))]
public partial class ApiJsonContext : JsonSerializerContext;
