package jobs

import (
	"context"
	"io"
	"log/slog"
	"path/filepath"
	"sync"
	"testing"
	"time"

	"github.com/muhammadbadar1998/econdata/internal/ai"
	"github.com/muhammadbadar1998/econdata/internal/catalog"
	"github.com/muhammadbadar1998/econdata/internal/config"
	"github.com/muhammadbadar1998/econdata/internal/extract"
	"github.com/muhammadbadar1998/econdata/internal/paths"
	"github.com/muhammadbadar1998/econdata/internal/store"
)

func logger() *slog.Logger { return slog.New(slog.NewTextHandler(io.Discard, nil)) }

func repoRoot(t *testing.T) string {
	t.Helper()
	root, err := filepath.Abs(filepath.Join("..", ".."))
	if err != nil {
		t.Fatal(err)
	}
	return root
}

type fakeExecutor struct {
	block   chan struct{}
	release chan struct{}
}

func (f *fakeExecutor) Execute(ctx context.Context, request Request, progress func(ProgressUpdate)) (string, bool) {
	progress(ProgressUpdate{Phase: "extract", Message: "working", Current: 1, Total: 1, MetricCode: "gdp_usd", StepState: "running"})
	if f.block != nil {
		select {
		case <-f.block:
		case <-ctx.Done():
			return "Cancelled", false
		}
	}
	if f.release != nil {
		<-f.release
	}
	progress(ProgressUpdate{Phase: "extract", Message: "done", Current: 1, Total: 1, MetricCode: "gdp_usd", Records: 3, Upserted: 3, StepState: "done"})
	return "finished", true
}

func waitState(t *testing.T, service *Service, want State) Status {
	t.Helper()
	deadline := time.Now().Add(5 * time.Second)
	for time.Now().Before(deadline) {
		status := service.Snapshot()
		if status.State == want {
			return status
		}
		time.Sleep(5 * time.Millisecond)
	}
	t.Fatalf("state = %d, want %d", service.Snapshot().State, want)
	return Status{}
}

func TestServiceLifecycle(t *testing.T) {
	sink := NewSink(50)
	service := NewService(&fakeExecutor{}, sink, nil)
	started, id := service.TryStart(context.Background(), Request{Kind: KindExtract})
	if !started || id != "job_1" {
		t.Fatalf("start = %v %s", started, id)
	}
	status := waitState(t, service, StateSucceeded)
	if status.Message == nil || *status.Message != "finished" {
		t.Fatalf("status = %+v", status)
	}
	if len(status.Steps) != 1 || status.Steps[0].Records != 3 || status.Steps[0].State != "done" {
		t.Fatalf("steps = %+v", status.Steps)
	}
	started, id = service.TryStart(context.Background(), Request{Kind: KindCheck})
	if !started || id != "job_2" {
		t.Fatalf("second start = %v %s", started, id)
	}
	waitState(t, service, StateSucceeded)
}

func TestServiceConflictAndCancel(t *testing.T) {
	block := make(chan struct{})
	release := make(chan struct{})
	service := NewService(&fakeExecutor{block: block, release: release}, nil, nil)
	started, _ := service.TryStart(context.Background(), Request{Kind: KindExtract})
	if !started {
		t.Fatal("first start failed")
	}
	started, _ = service.TryStart(context.Background(), Request{Kind: KindExtract})
	if started {
		t.Fatal("second start should be rejected")
	}
	status := service.Snapshot()
	if status.JobID == nil || service.Cancel("wrong") {
		t.Fatal("cancel of wrong id should fail")
	}
	if !service.Cancel(*status.JobID) {
		t.Fatal("cancel failed")
	}
	close(release)
	close(block)
	waitState(t, service, StateCancelled)
}

func TestSinkCapacityAndTagging(t *testing.T) {
	sink := NewSink(6)
	sink.Add("INFO", "before")
	sink.BeginJob("job_1")
	for i := 0; i < 8; i++ {
		sink.Add("INFO", "entry")
	}
	sink.EndJob("job_1")
	sink.Add("INFO", "after")
	entries := sink.Snapshot("job_1", 0)
	if len(entries) != 5 {
		t.Fatalf("snapshot = %d", len(entries))
	}
	for _, entry := range entries {
		if entry.JobID == nil || *entry.JobID != "job_1" {
			t.Fatalf("entry = %+v", entry)
		}
	}
	if entries[0].Sequence >= entries[len(entries)-1].Sequence {
		t.Fatal("sequence not increasing")
	}
}

func smallCatalog() *config.MetricsCatalog {
	return &config.MetricsCatalog{Settings: config.PipelineSettings{DefaultStartYear: 1960, DefaultEndYear: 2060}, Codes: []string{"gdp_usd"}, ByCode: map[string]config.MetricDefinition{
		"gdp_usd": {MetricCode: "gdp_usd", MetricName: "GDP", Category: "historical", Provider: "WB", Dataset: "WDI", IndicatorCode: "NY.GDP.MKTP.CD", Unit: "USD", BaseUnit: "USD", Frequency: "Annual", EntityType: "country", Aggregation: "sum"},
	}}
}

func smallSeed() *config.EntitySeed {
	return &config.EntitySeed{Entities: []config.EntitySeedRow{{EntityCode: "USA", EntityName: "United States", EntityType: "country"}}, Aliases: []config.EntitySeedAlias{{Provider: "WB", ProviderCode: "USA", EntityCode: "USA"}}}
}

type fakeSource struct{}

func (fakeSource) FetchMetricSeries(context.Context, string, *config.MetricsCatalog, int) ([]extract.RawSeries, error) {
	p1, p2 := "2023", "2024"
	v1, v2 := "100", "200"
	return []extract.RawSeries{{Dimensions: map[string]string{"country": "USA"}, Periods: []*string{&p1, &p2}, Values: []*string{&v1, &v2}}}, nil
}

type stubEmbedder struct{}

func (stubEmbedder) Model() string                                    { return "stub" }
func (stubEmbedder) BatchSize() int                                   { return 8 }
func (stubEmbedder) VerifyConnectivity(context.Context) (bool, error) { return true, nil }
func (stubEmbedder) Embed(_ context.Context, texts []string) ([][]float32, error) {
	vectors := make([][]float32, len(texts))
	for i := range texts {
		v := make([]float32, 768)
		v[0] = 1
		vectors[i] = v
	}
	return vectors, nil
}
func (stubEmbedder) EmbedQuery(context.Context, string) ([]float32, error) {
	v := make([]float32, 768)
	v[0] = 1
	return v, nil
}

func executorFixture(t *testing.T) (*PipelineExecutor, *store.Factory) {
	t.Helper()
	root := repoRoot(t)
	factory, err := store.NewFactory(filepath.Join(t.TempDir(), "jobs.db"))
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { factory.Close() })
	schema := filepath.Join(root, "sql", "sqlite", "schema.sql")
	if err := store.NewSchemaInitializer(factory).Initialize(schema); err != nil {
		t.Fatal(err)
	}
	lake := paths.ResolveLake(t.TempDir(), "lake")
	executor := &PipelineExecutor{
		Factory: factory, Catalog: smallCatalog(), Seed: smallSeed(), Source: fakeSource{},
		Embedder: stubEmbedder{}, VectorStore: catalog.NewVectorStore(factory, logger()),
		SchemaPath: schema, Lake: &lake, Recent: 5, Logger: logger(),
	}
	return executor, factory
}

func runJob(t *testing.T, executor *PipelineExecutor, request Request) (string, bool) {
	t.Helper()
	var mu sync.Mutex
	var updates []ProgressUpdate
	message, ok := executor.Execute(context.Background(), request, func(update ProgressUpdate) {
		mu.Lock()
		updates = append(updates, update)
		mu.Unlock()
	})
	_ = updates
	return message, ok
}

func TestExecutorJobs(t *testing.T) {
	executor, factory := executorFixture(t)

	if message, ok := runJob(t, executor, Request{Kind: KindCheck}); !ok || message != "Schema verification passed" {
		t.Fatalf("check = %q %v", message, ok)
	}
	if message, ok := runJob(t, executor, Request{Kind: KindInit}); !ok || message != "Database initialized" {
		t.Fatalf("init = %q %v", message, ok)
	}
	if message, ok := runJob(t, executor, Request{Kind: KindExtract, Metrics: []string{"gdp_usd"}, LoadToDB: true}); !ok || message != "Extraction completed for 1 metric(s)" {
		t.Fatalf("extract = %q %v", message, ok)
	}
	db, _ := factory.Open()
	var observations int
	if err := db.QueryRow("SELECT COUNT(*) FROM dbe_observations").Scan(&observations); err != nil || observations != 2 {
		t.Fatalf("observations = %d, %v", observations, err)
	}
	if message, ok := runJob(t, executor, Request{Kind: KindVectorize}); !ok || message != "Vectorization completed" {
		t.Fatalf("vectorize = %q %v", message, ok)
	}
	if message, ok := runJob(t, executor, Request{Kind: KindExtract, Metrics: []string{"unknown"}}); ok || message != "No valid metrics requested" {
		t.Fatalf("invalid metrics = %q %v", message, ok)
	}
	if message, ok := runJob(t, executor, Request{Kind: Kind(99)}); ok || message != "Unknown job kind" {
		t.Fatalf("unknown kind = %q %v", message, ok)
	}
}

func TestExecutorCheckFailsOnEmptyDatabase(t *testing.T) {
	factory, _ := store.NewFactory(filepath.Join(t.TempDir(), "empty.db"))
	defer factory.Close()
	root := repoRoot(t)
	executor := &PipelineExecutor{Factory: factory, Catalog: smallCatalog(), Seed: smallSeed(), SchemaPath: filepath.Join(root, "sql", "sqlite", "schema.sql"), Logger: logger()}
	if message, ok := runJob(t, executor, Request{Kind: KindCheck}); ok || message == "" {
		t.Fatalf("check = %q %v", message, ok)
	}
}

var _ ai.Embedder = stubEmbedder{}
