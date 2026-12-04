package analytics

// OverviewStats holds high-level counts and latest run info.
type OverviewStats struct {
	EntityCount      int     `json:"entity_count"`
	AliasCount       int     `json:"alias_count"`
	MetricCount      int     `json:"metric_count"`
	SourceCount      int     `json:"source_count"`
	ObservationCount int64   `json:"observation_count"`
	EmbeddingCount   int     `json:"embedding_count"`
	MembershipCount  int     `json:"membership_count"`
	LastRunStatus    *string `json:"last_run_status"`
	LastRunTimestamp *string `json:"last_run_timestamp"`
}

// MetricCoverage is coverage statistics per metric.
type MetricCoverage struct {
	MetricCode              string  `json:"metric_code"`
	MetricName              string  `json:"metric_name"`
	Category                string  `json:"category"`
	Frequency               string  `json:"frequency"`
	BaseUnit                string  `json:"base_unit"`
	EntityCount             int     `json:"entity_count"`
	ObservationCount        int     `json:"observation_count"`
	DerivedEntityCount      int     `json:"derived_entity_count"`
	DerivedObservationCount int     `json:"derived_observation_count"`
	MinPeriod               *string `json:"min_period"`
	MaxPeriod               *string `json:"max_period"`
}

// SeriesPoint is a single time-series observation.
type SeriesPoint struct {
	EntityCode string  `json:"entity_code"`
	MetricCode string  `json:"metric_code"`
	Period     string  `json:"period"`
	Value      float64 `json:"value"`
	Unit       *string `json:"unit"`
	PeriodStr  *string `json:"period_str"`
	SourceKind string  `json:"source_kind"`
}

// LatestSnapshotRow is the latest value for an entity/metric combination.
type LatestSnapshotRow struct {
	CountryCode string  `json:"country_code"`
	CountryName string  `json:"country_name"`
	MetricCode  string  `json:"metric_code"`
	MetricName  string  `json:"metric_name"`
	Category    string  `json:"category"`
	Frequency   string  `json:"frequency"`
	BaseUnit    string  `json:"base_unit"`
	Value       float64 `json:"value"`
	Period      string  `json:"period"`
	SourceKind  string  `json:"source_kind"`
}

// EntitySummary includes alias and observation counts.
type EntitySummary struct {
	EntityCode       string `json:"entity_code"`
	EntityName       string `json:"entity_name"`
	EntityType       string `json:"entity_type"`
	IsAggregate      int    `json:"is_aggregate"`
	AliasCount       int    `json:"alias_count"`
	ObservationCount int    `json:"observation_count"`
}

// RunSummary summarizes a pipeline run.
type RunSummary struct {
	RunID                int64   `json:"run_id"`
	RunTimestamp         string  `json:"run_timestamp"`
	Status               string  `json:"status"`
	ExecutionSeconds     float64 `json:"execution_seconds"`
	MetricsExtracted     int     `json:"metrics_extracted"`
	ObservationsUpserted int     `json:"observations_upserted"`
	ObservationsSkipped  int     `json:"observations_skipped"`
	TiersWritten         *string `json:"tiers_written"`
}

// GrowthPoint is a value and growth rate for a period.
type GrowthPoint struct {
	Period    string  `json:"period"`
	Value     float64 `json:"value"`
	GrowthPct float64 `json:"growth_pct"`
}

// RankingRow is a rank position, entity, and value.
type RankingRow struct {
	Rank       int     `json:"rank"`
	EntityCode string  `json:"entity_code"`
	EntityName string  `json:"entity_name"`
	Value      float64 `json:"value"`
	Period     string  `json:"period"`
}

// CorrelationResult is the correlation between two metrics over a shared period.
type CorrelationResult struct {
	MetricCode1 string   `json:"metric_code_1"`
	MetricCode2 string   `json:"metric_code_2"`
	Period      string   `json:"period"`
	N           int      `json:"n"`
	Correlation *float64 `json:"correlation"`
}

// FreshnessRecord is freshness information for a metric.
type FreshnessRecord struct {
	MetricCode   string  `json:"metric_code"`
	LatestPeriod *string `json:"latest_period"`
	RowCount     int     `json:"row_count"`
	LagYears     *int    `json:"lag_years"`
}

// AnalyticsLimits are the shared row and period bounds.
const (
	MaxRows        = 1000
	MaxRankingRows = 100
	MaxPeriods     = 50
)
