package pipeline

import (
	"context"
	"log/slog"
	"strings"
	"time"

	"github.com/muhammadbadar1998/econdata/internal/aggregation"
	"github.com/muhammadbadar1998/econdata/internal/config"
	"github.com/muhammadbadar1998/econdata/internal/entities"
	"github.com/muhammadbadar1998/econdata/internal/extract"
	"github.com/muhammadbadar1998/econdata/internal/lake"
	"github.com/muhammadbadar1998/econdata/internal/paths"
	"github.com/muhammadbadar1998/econdata/internal/store"
)

// Outcome is the result of one metric within a run.
type Outcome string

const (
	OutcomeSucceeded          Outcome = "Succeeded"
	OutcomePartiallySucceeded Outcome = "PartiallySucceeded"
	OutcomeFailed             Outcome = "Failed"
	OutcomeSkipped            Outcome = "Skipped"
)

// MetricOutcome records one metric's result.
type MetricOutcome struct {
	MetricCode   string
	Outcome      Outcome
	Observations int
	Message      *string
}

// Summary holds result counters for one run.
type Summary struct {
	TotalObservations    int
	ObservationsUpserted int
	SQLiteUpserted       int
	ExecutionSeconds     float64
	Outcomes             []MetricOutcome
}

// FailedMetrics lists metrics that failed or partially succeeded.
func (s Summary) FailedMetrics() []string {
	failed := make([]string, 0)
	for _, o := range s.Outcomes {
		if o.Outcome == OutcomeFailed || o.Outcome == OutcomePartiallySucceeded {
			failed = append(failed, o.MetricCode)
		}
	}
	return failed
}

// Status is the wire status string for a summary.
func (s Summary) Status() string {
	if len(s.Outcomes) == 0 {
		return "SUCCESS"
	}
	succeeded := false
	for _, o := range s.Outcomes {
		if o.Outcome == OutcomeSucceeded || o.Outcome == OutcomePartiallySucceeded {
			succeeded = true
			break
		}
	}
	if !succeeded {
		return "FAILED"
	}
	if len(s.FailedMetrics()) > 0 {
		return "PARTIAL"
	}
	return "SUCCESS"
}

// Tiers selects which lake tiers a run writes.
type Tiers struct {
	Bronze bool
	Silver bool
}

// NoneTiers writes no lake tiers.
var NoneTiers = Tiers{}

// AllTiers writes both Parquet tiers.
var AllTiers = Tiers{Bronze: true, Silver: true}

// Label is the compact B/S form for the audit row.
func (t Tiers) Label() string {
	parts := make([]string, 0, 2)
	if t.Bronze {
		parts = append(parts, "B")
	}
	if t.Silver {
		parts = append(parts, "S")
	}
	return strings.Join(parts, "/")
}

// ProgressKind identifies the progress event type (numeric wire values).
type ProgressKind int

const (
	ProgressRunStarted ProgressKind = iota
	ProgressMetricStarted
	ProgressMetricCompleted
	ProgressRunCompleted
)

// String renders the progress kind name used by job messages.
func (k ProgressKind) String() string {
	switch k {
	case ProgressRunStarted:
		return "RunStarted"
	case ProgressMetricStarted:
		return "MetricStarted"
	case ProgressMetricCompleted:
		return "MetricCompleted"
	case ProgressRunCompleted:
		return "RunCompleted"
	default:
		return "Unknown"
	}
}

// Progress is a single run progress event.
type Progress struct {
	Kind           ProgressKind
	MetricCode     *string
	Index          int
	Total          int
	Records        int
	Upserted       int
	ElapsedSeconds float64
}

// ProgressFunc receives run progress events.
type ProgressFunc func(Progress)

// Runner runs the extraction → transform → load pipeline.
type Runner struct {
	Catalog    *config.MetricsCatalog
	Seed       *config.EntitySeed
	Factory    *store.Factory
	SchemaPath string
	Source     extract.SeriesSource
	Logger     *slog.Logger
	Aggregator *aggregation.DerivedAggregator
	Lake       *paths.LakePaths
}

// NewRunner constructs a pipeline runner.
func NewRunner(catalog *config.MetricsCatalog, seed *config.EntitySeed, factory *store.Factory, schemaPath string, source extract.SeriesSource, logger *slog.Logger, aggregator *aggregation.DerivedAggregator, lakePaths *paths.LakePaths) *Runner {
	return &Runner{Catalog: catalog, Seed: seed, Factory: factory, SchemaPath: schemaPath, Source: source, Logger: logger, Aggregator: aggregator, Lake: lakePaths}
}

// Run executes the pipeline for the selected metrics.
func (r *Runner) Run(ctx context.Context, metricsToRun []string, loadToDB bool, tiers *Tiers, progress ProgressFunc) (Summary, error) {
	started := time.Now()
	plan := NoneTiers
	if tiers != nil {
		plan = *tiers
	}
	var lakePaths *paths.LakePaths
	if tiers != nil {
		lakePaths = r.Lake
	}
	report := func(p Progress) {
		if progress != nil {
			progress(p)
		}
	}
	report(Progress{Kind: ProgressRunStarted, Total: len(metricsToRun)})

	resolver := entities.NewResolver(r.Seed, nil)
	if loadToDB {
		resolver = entities.NewResolver(r.Seed, r.Factory)
	}
	var loader *store.DatabaseLoader
	metricIDs := map[string]int{}
	sourceIDs := map[string]int{}

	if loadToDB {
		loader = store.NewDatabaseLoader(r.Factory, r.SchemaPath)
		if err := loader.VerifyOrInitSchema(); err != nil {
			r.Logger.Warn("database schema verification/init failed; proceeding", "error", err)
		}
		if err := loader.SeedEntities(r.Seed.Entities, r.Seed.Aliases); err != nil {
			return Summary{}, err
		}
		if err := loader.SeedMemberships(r.Seed.Memberships); err != nil {
			return Summary{}, err
		}
	}

	metricRecords := CreateMetricRecords(r.Catalog)
	if loader != nil {
		if err := loader.UpsertMetrics(metricRecords); err != nil {
			return Summary{}, err
		}
		before, _, err := loader.GetMetricAndSourceIDs()
		if err != nil {
			return Summary{}, err
		}
		if err := loader.UpsertSources(metricRecords, before); err != nil {
			return Summary{}, err
		}
		metricIDs, sourceIDs, err = loader.GetMetricAndSourceIDs()
		if err != nil {
			return Summary{}, err
		}
	}

	var bronze *lake.BronzeTier
	var silver *lake.SilverTier
	if lakePaths != nil {
		bronze = lake.NewBronzeTier(*lakePaths, r.Logger)
		silver = lake.NewSilverTier(*lakePaths, r.Logger)
		if err := lakePaths.EnsureDirectories(); err != nil {
			return Summary{}, err
		}
	}
	runID := paths.NewRunID()

	totalObservations := 0
	sqliteUpserted := 0
	providers := map[string]struct{}{}
	failedMetrics := make([]string, 0)
	outcomes := make([]MetricOutcome, 0)

	for index, metricCode := range metricsToRun {
		metric, ok := r.Catalog.Get(metricCode)
		if !ok {
			message := "not in catalog"
			outcomes = append(outcomes, MetricOutcome{MetricCode: metricCode, Outcome: OutcomeSkipped, Message: &message})
			continue
		}
		providers[metric.Provider] = struct{}{}
		metricStarted := time.Now()
		report(Progress{Kind: ProgressMetricStarted, MetricCode: &metricCode, Index: index + 1, Total: len(metricsToRun)})
		func() {
			defer func() {
				if recovered := recover(); recovered != nil {
					message := "panic"
					failedMetrics = append(failedMetrics, metricCode)
					outcomes = append(outcomes, MetricOutcome{MetricCode: metricCode, Outcome: OutcomeFailed, Message: &message})
				}
			}()
			rawSeries, err := r.Source.FetchMetricSeries(ctx, metricCode, r.Catalog, 1000)
			if err != nil {
				message := err.Error()
				r.Logger.Error("error extracting metric", "metric", metricCode, "error", err)
				failedMetrics = append(failedMetrics, metricCode)
				outcomes = append(outcomes, MetricOutcome{MetricCode: metricCode, Outcome: OutcomeFailed, Message: &message})
				report(Progress{Kind: ProgressMetricCompleted, MetricCode: &metricCode, Index: index + 1, Total: len(metricsToRun), ElapsedSeconds: time.Since(metricStarted).Seconds()})
				return
			}
			if plan.Bronze && bronze != nil {
				if _, err := bronze.Append(ctx, metricCode, rawSeries, r.Catalog, runID); err != nil {
					message := err.Error()
					failedMetrics = append(failedMetrics, metricCode)
					outcomes = append(outcomes, MetricOutcome{MetricCode: metricCode, Outcome: OutcomeFailed, Message: &message})
					return
				}
			}
			records, _ := TransformSeriesList(metricCode, rawSeries, r.Catalog, resolver, r.Logger)
			totalObservations += len(records)
			if plan.Silver && silver != nil {
				if _, err := silver.Write(metricCode, records); err != nil {
					message := err.Error()
					failedMetrics = append(failedMetrics, metricCode)
					outcomes = append(outcomes, MetricOutcome{MetricCode: metricCode, Outcome: OutcomeFailed, Message: &message})
					return
				}
			}
			sqliteMetricUpserted := 0
			if loadToDB && loader != nil {
				metricID, okMetric := metricIDs[metricCode]
				sourceID, okSource := sourceIDs[metricCode]
				if okMetric && okSource {
					count, err := loader.UpsertObservations(metricCode, records, metricID, sourceID)
					if err != nil {
						message := err.Error()
						r.Logger.Error("error upserting observations", "metric", metricCode, "error", err)
						failedMetrics = append(failedMetrics, metricCode)
						outcomes = append(outcomes, MetricOutcome{MetricCode: metricCode, Outcome: OutcomeFailed, Message: &message})
						return
					}
					sqliteMetricUpserted = count
					sqliteUpserted += count
				}
			}
			outcomes = append(outcomes, MetricOutcome{MetricCode: metricCode, Outcome: OutcomeSucceeded, Observations: len(records)})
			report(Progress{Kind: ProgressMetricCompleted, MetricCode: &metricCode, Index: index + 1, Total: len(metricsToRun), Records: len(records), Upserted: sqliteMetricUpserted, ElapsedSeconds: time.Since(metricStarted).Seconds()})
		}()
	}

	if loader != nil {
		r.loadAggregates(metricIDs, &failedMetrics, &outcomes)
	}

	elapsed := time.Since(started).Seconds()
	status := "SUCCESS"
	anySucceeded := false
	for _, outcome := range outcomes {
		if outcome.Outcome == OutcomeSucceeded || outcome.Outcome == OutcomePartiallySucceeded {
			anySucceeded = true
		}
	}
	if len(metricsToRun) > 0 && !anySucceeded {
		status = "FAILED"
	} else if len(failedMetrics) > 0 {
		status = "PARTIAL"
	}
	if loader != nil {
		metricExtracted := 0
		for _, outcome := range outcomes {
			if outcome.Outcome == OutcomeSucceeded {
				metricExtracted++
			}
		}
		providerList := make([]string, 0, len(providers))
		for provider := range providers {
			providerList = append(providerList, provider)
		}
		sourceIDList := make([]int, 0, len(sourceIDs))
		for _, id := range sourceIDs {
			sourceIDList = append(sourceIDList, id)
		}
		var tiersWritten *string
		if tiers != nil {
			label := plan.Label()
			tiersWritten = &label
		}
		if err := loader.LogPipelineRun("econdata_manual", "run_pipeline", metricExtracted, sqliteUpserted, maxInt(0, totalObservations-sqliteUpserted), providerList, sourceIDList, status, elapsed, tiersWritten); err != nil {
			r.Logger.Error("failed to log pipeline run", "error", err)
		}
	}
	report(Progress{Kind: ProgressRunCompleted, Index: len(metricsToRun), Total: len(metricsToRun), Records: totalObservations, Upserted: sqliteUpserted, ElapsedSeconds: elapsed})

	return Summary{TotalObservations: totalObservations, ObservationsUpserted: sqliteUpserted, SQLiteUpserted: sqliteUpserted, ExecutionSeconds: elapsed, Outcomes: outcomes}, nil
}

func (r *Runner) loadAggregates(metricIDs map[string]int, failedMetrics *[]string, outcomes *[]MetricOutcome) {
	optIn := make([]string, 0)
	for _, outcome := range *outcomes {
		if outcome.Outcome != OutcomeSucceeded {
			continue
		}
		metric, ok := r.Catalog.Get(outcome.MetricCode)
		if ok && (strings.EqualFold(metric.Aggregation, "sum") || strings.EqualFold(metric.Aggregation, "mean")) {
			optIn = append(optIn, outcome.MetricCode)
		}
	}
	if len(optIn) == 0 {
		return
	}
	records := CreateMetricRecords(r.Catalog)
	agg := r.Aggregator
	if agg == nil {
		loader := store.NewDatabaseLoader(r.Factory, r.SchemaPath)
		agg = aggregation.NewDerivedAggregator(r.Factory, loader, r.Logger)
	}
	for _, code := range optIn {
		result, err := agg.Aggregate(context.Background(), []string{code}, records, metricIDs)
		if err != nil {
			r.Logger.Error("derived aggregation failed", "metric", code, "error", err)
			*failedMetrics = append(*failedMetrics, "aggregate:"+code)
			message := "aggregation failed"
			*outcomes = append(*outcomes, MetricOutcome{MetricCode: "aggregate:" + code, Outcome: OutcomeFailed, Message: &message})
			continue
		}
		_ = result
	}
}

func maxInt(a, b int) int {
	if a > b {
		return a
	}
	return b
}
