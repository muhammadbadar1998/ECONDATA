package pipeline_test

import (
	"context"
	"io"
	"log/slog"
	"path/filepath"
	"testing"

	"github.com/muhammadbadar1998/econdata/internal/config"
	"github.com/muhammadbadar1998/econdata/internal/extract"
	"github.com/muhammadbadar1998/econdata/internal/pipeline"
	"github.com/muhammadbadar1998/econdata/internal/store"
)

type fakeSource struct{}

func (fakeSource) FetchMetricSeries(ctx context.Context, metricCode string, catalog *config.MetricsCatalog, limit int) ([]extract.RawSeries, error) {
	country := "USA"
	name := "United States"
	p1, p2, p3 := "2022", "2023", "2024"
	v1, v2, v3 := "100", "200", "300"
	return []extract.RawSeries{{
		Dimensions: map[string]string{"country": country},
		Periods:    []*string{&p1, &p2, &p3},
		Values:     []*string{&v1, &v2, &v3},
		SeriesName: &name,
	}}, nil
}

func repoRoot(t *testing.T) string {
	t.Helper()
	root, err := filepath.Abs(filepath.Join("..", ".."))
	if err != nil {
		t.Fatal(err)
	}
	return root
}

func TestExtractIdempotent(t *testing.T) {
	root := repoRoot(t)
	catalog, err := config.LoadMetricsCatalog(filepath.Join(root, "config", "metrics.json"))
	if err != nil {
		t.Fatal(err)
	}
	seed, err := config.LoadEntitySeed(filepath.Join(root, "config", "entities.json"))
	if err != nil {
		t.Fatal(err)
	}
	factory, err := store.NewFactory(filepath.Join(t.TempDir(), "econdata.db"))
	if err != nil {
		t.Fatal(err)
	}
	defer factory.Close()
	logger := slog.New(slog.NewTextHandler(io.Discard, nil))
	runner := pipeline.NewRunner(catalog, seed, factory, filepath.Join(root, "sql", "sqlite", "schema.sql"), fakeSource{}, logger, nil, nil)

	for run := 0; run < 2; run++ {
		summary, err := runner.Run(context.Background(), []string{"gdp_usd"}, true, nil, nil)
		if err != nil {
			t.Fatalf("run %d: %v", run, err)
		}
		if summary.Status() != "SUCCESS" {
			t.Fatalf("run %d status = %s", run, summary.Status())
		}
		if summary.TotalObservations != 3 {
			t.Fatalf("run %d total = %d, want 3", run, summary.TotalObservations)
		}
	}

	db, err := factory.Open()
	if err != nil {
		t.Fatal(err)
	}
	var count int
	if err := db.QueryRow("SELECT COUNT(*) FROM dbe_observations").Scan(&count); err != nil {
		t.Fatal(err)
	}
	if count != 3 {
		t.Fatalf("observation count = %d, want 3 (idempotent upsert)", count)
	}
	var runs int
	if err := db.QueryRow("SELECT COUNT(*) FROM dbe_pipeline_runs").Scan(&runs); err != nil {
		t.Fatal(err)
	}
	if runs != 2 {
		t.Fatalf("pipeline runs = %d, want 2", runs)
	}
}
