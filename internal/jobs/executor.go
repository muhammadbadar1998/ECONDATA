package jobs

import (
	"context"
	"fmt"
	"log/slog"
	"strings"

	"github.com/muhammadbadar1998/econdata/internal/ai"
	"github.com/muhammadbadar1998/econdata/internal/catalog"
	"github.com/muhammadbadar1998/econdata/internal/config"
	"github.com/muhammadbadar1998/econdata/internal/extract"
	"github.com/muhammadbadar1998/econdata/internal/paths"
	"github.com/muhammadbadar1998/econdata/internal/pipeline"
	"github.com/muhammadbadar1998/econdata/internal/store"
)

// PipelineExecutor runs database, extract, and vectorize jobs.
type PipelineExecutor struct {
	Factory     *store.Factory
	Catalog     *config.MetricsCatalog
	Seed        *config.EntitySeed
	Source      extract.SeriesSource
	Embedder    ai.Embedder
	VectorStore *catalog.VectorStore
	SchemaPath  string
	Lake        *paths.LakePaths
	Recent      int
	Logger      *slog.Logger
}

// Execute dispatches one job.
func (e *PipelineExecutor) Execute(ctx context.Context, request Request, progress func(ProgressUpdate)) (string, bool) {
	if err := ctx.Err(); err != nil {
		return "Cancelled", false
	}
	switch request.Kind {
	case KindCheck:
		return e.check(ctx, progress)
	case KindInit:
		return e.init(ctx, progress)
	case KindExtract:
		return e.extract(ctx, request, progress)
	case KindVectorize:
		return e.vectorize(ctx, request, progress)
	case KindRunAll:
		return e.runAll(ctx, request, progress)
	default:
		return "Unknown job kind", false
	}
}

func (e *PipelineExecutor) check(ctx context.Context, progress func(ProgressUpdate)) (string, bool) {
	if e.Logger != nil {
		e.Logger.Info("verifying database schema")
	}
	progress(ProgressUpdate{Phase: "check", Message: "Verifying database schema", Current: 0, Total: 1})
	ok, message := store.NewSchemaInitializer(e.Factory).Verify()
	if !ok {
		progress(ProgressUpdate{Phase: "check", Message: "Schema verification failed: " + message, Current: 1, Total: 1})
		return message, false
	}
	progress(ProgressUpdate{Phase: "check", Message: "Schema verification passed", Current: 1, Total: 1})
	return "Schema verification passed", true
}

func (e *PipelineExecutor) init(ctx context.Context, progress func(ProgressUpdate)) (string, bool) {
	if e.Logger != nil {
		e.Logger.Info("initializing database")
	}
	progress(ProgressUpdate{Phase: "init", Message: "Initializing database", Current: 0, Total: 2})
	if err := store.NewSchemaInitializer(e.Factory).Initialize(e.SchemaPath); err != nil {
		return "Database schema initialization failed.", false
	}
	progress(ProgressUpdate{Phase: "init", Message: "Database schema initialized", Current: 1, Total: 2})
	if err := e.VectorStore.EnsureVectorTable(); err != nil {
		if e.Logger != nil {
			e.Logger.Warn("vector table setup failed; continuing without vector store features", "error", err)
		}
		progress(ProgressUpdate{Phase: "init", Message: "Vector table setup skipped (vec extension unavailable)", Current: 2, Total: 2})
		return "Database initialized (vector store unavailable)", true
	}
	progress(ProgressUpdate{Phase: "init", Message: "Vector table ensured", Current: 2, Total: 2})
	return "Database initialized", true
}

func (e *PipelineExecutor) extract(ctx context.Context, request Request, progress func(ProgressUpdate)) (string, bool) {
	metricsOption := "all"
	if len(request.Metrics) > 0 {
		metricsOption = strings.Join(request.Metrics, ",")
	}
	metrics := pipeline.ParseSelection(&metricsOption, e.Catalog)
	if len(metrics) == 0 {
		return "No valid metrics requested", false
	}
	if e.Logger != nil {
		e.Logger.Info("starting extraction", "metrics", strings.Join(metrics, ","))
	}
	runner := pipeline.NewRunner(e.Catalog, e.Seed, e.Factory, e.SchemaPath, e.Source, e.Logger, nil, e.Lake)
	var tiers *pipeline.Tiers
	if request.Bronze || request.Silver {
		tiers = &pipeline.Tiers{Bronze: request.Bronze, Silver: request.Silver}
	}
	summary, err := runner.Run(ctx, metrics, request.LoadToDB, tiers, func(update pipeline.Progress) {
		message := update.Kind.String()
		if update.MetricCode != nil {
			message = fmt.Sprintf("Metric %s (%d/%d)", *update.MetricCode, update.Index, update.Total)
		}
		stepState := "done"
		if update.Kind == pipeline.ProgressMetricStarted {
			stepState = "running"
		}
		metricCode := ""
		if update.MetricCode != nil {
			metricCode = *update.MetricCode
		}
		progress(ProgressUpdate{Phase: "extract", Message: message, Current: update.Index, Total: update.Total, MetricCode: metricCode, Records: update.Records, Upserted: update.Upserted, Seconds: update.ElapsedSeconds, StepState: stepState})
	})
	if err != nil {
		return err.Error(), false
	}
	if summary.Status() != "SUCCESS" {
		return "Extraction failed for: " + strings.Join(summary.FailedMetrics(), ", "), false
	}
	return fmt.Sprintf("Extraction completed for %d metric(s)", len(metrics)), true
}

func (e *PipelineExecutor) vectorize(ctx context.Context, request Request, progress func(ProgressUpdate)) (string, bool) {
	if e.Logger != nil {
		e.Logger.Info("starting vectorization", "reembed", request.Reembed)
	}
	vectorizer := catalog.NewVectorizer(e.Catalog, e.Seed, e.Factory, e.VectorStore, e.Embedder, request.Reembed, e.Logger)
	recent := e.Recent
	if recent <= 0 {
		recent = catalog.DefaultRecentPoints
	}
	if _, err := vectorizer.VectorizeAll(ctx, recent); err != nil {
		return err.Error(), false
	}
	progress(ProgressUpdate{Phase: "vectorize", Message: "Completed", Current: 1, Total: 1})
	return "Vectorization completed", true
}

func (e *PipelineExecutor) runAll(ctx context.Context, request Request, progress func(ProgressUpdate)) (string, bool) {
	if message, ok := e.init(ctx, progress); !ok {
		return message, false
	}
	extractRequest := request
	extractRequest.Kind = KindExtract
	extractRequest.Metrics = nil
	extractRequest.LoadToDB = true
	if message, ok := e.extract(ctx, extractRequest, progress); !ok {
		return message, false
	}
	if message, ok := e.vectorize(ctx, request, progress); !ok {
		return message, false
	}
	return "Run all completed", true
}
