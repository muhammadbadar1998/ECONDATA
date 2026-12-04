package api_test

import (
	"context"
	"encoding/json"
	"io"
	"log/slog"
	"net/http"
	"net/http/httptest"
	"path/filepath"
	"strings"
	"testing"

	"github.com/muhammadbadar1998/econdata/internal/analytics"
	"github.com/muhammadbadar1998/econdata/internal/api"
	"github.com/muhammadbadar1998/econdata/internal/config"
	"github.com/muhammadbadar1998/econdata/internal/extract"
	"github.com/muhammadbadar1998/econdata/internal/pipeline"
	"github.com/muhammadbadar1998/econdata/internal/store"
	"github.com/muhammadbadar1998/econdata/internal/webread"
)

type fakeSource struct{}

func (fakeSource) FetchMetricSeries(ctx context.Context, metricCode string, catalog *config.MetricsCatalog, limit int) ([]extract.RawSeries, error) {
	name := "United States"
	p1, p2, p3 := "2022", "2023", "2024"
	v1, v2, v3 := "100", "200", "300"
	return []extract.RawSeries{{
		Dimensions: map[string]string{"country": "USA"},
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

func seededServer(t *testing.T) (*httptest.Server, *store.Factory) {
	t.Helper()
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
	logger := slog.New(slog.NewTextHandler(io.Discard, nil))
	runner := pipeline.NewRunner(catalog, seed, factory, filepath.Join(root, "sql", "sqlite", "schema.sql"), fakeSource{}, logger, nil, nil)
	if _, err := runner.Run(context.Background(), []string{"gdp_usd"}, true, nil, nil); err != nil {
		t.Fatal(err)
	}
	read := webread.New(analytics.NewService(factory), analytics.NewLakeStatusService(config.ResolvePaths(root, config.Load(root)).Lake))
	server := httptest.NewServer((&api.Server{Read: read, Factory: factory, Catalog: catalog, Logger: logger}).Handler())
	t.Cleanup(server.Close)
	t.Cleanup(func() { factory.Close() })
	return server, factory
}

func getJSON[T any](t *testing.T, url string) T {
	t.Helper()
	resp, err := http.Get(url)
	if err != nil {
		t.Fatal(err)
	}
	defer resp.Body.Close()
	if resp.StatusCode != 200 {
		t.Fatalf("GET %s = %d", url, resp.StatusCode)
	}
	var value T
	if err := json.NewDecoder(resp.Body).Decode(&value); err != nil {
		t.Fatal(err)
	}
	return value
}

func TestSeededReadEndpoints(t *testing.T) {
	server, _ := seededServer(t)

	series := getJSON[[]analytics.SeriesPoint](t, server.URL+"/api/series?entity=USA&metric=gdp_usd")
	if len(series) != 3 || series[0].Value != 100 || series[2].Value != 300 {
		t.Fatalf("series = %+v", series)
	}
	snapshot := getJSON[[]analytics.LatestSnapshotRow](t, server.URL+"/api/snapshot?entity=USA&metric=gdp_usd&limit=10")
	if len(snapshot) != 1 || snapshot[0].Value != 300 || snapshot[0].Period != "2024-01-01" {
		t.Fatalf("snapshot = %+v", snapshot)
	}
	entities := getJSON[[]analytics.EntitySummary](t, server.URL+"/api/entities?q=USA&limit=10")
	foundUSA := false
	for _, entity := range entities {
		if entity.EntityCode == "USA" && entity.ObservationCount == 3 {
			foundUSA = true
		}
	}
	if !foundUSA {
		t.Fatalf("entities = %+v", entities)
	}
	growth := getJSON[[]analytics.GrowthPoint](t, server.URL+"/api/analytics/growth?metric=gdp_usd&entity=USA&kind=yoy&periods=10")
	if len(growth) != 2 || growth[1].GrowthPct != 50 {
		t.Fatalf("growth = %+v", growth)
	}
	ranking := getJSON[[]analytics.RankingRow](t, server.URL+"/api/analytics/ranking?metric=gdp_usd&period=2024-01-01&direction=desc&limit=5")
	if len(ranking) != 1 || ranking[0].EntityCode != "USA" {
		t.Fatalf("ranking = %+v", ranking)
	}
	correlation := getJSON[[]analytics.CorrelationResult](t, server.URL+"/api/analytics/correlation?metricA=gdp_usd&metricB=gdp_usd&period=2024-01-01")
	if len(correlation) != 1 || correlation[0].N != 1 || correlation[0].Correlation != nil {
		t.Fatalf("correlation = %+v", correlation)
	}

	resp, err := http.Get(server.URL + "/api/series/export?entity=USA&metric=gdp_usd")
	if err != nil {
		t.Fatal(err)
	}
	body, _ := io.ReadAll(resp.Body)
	resp.Body.Close()
	text := string(body)
	if !strings.HasPrefix(text, "entity_code,metric_code,period,value,unit,period_str,source_kind\n") {
		t.Fatalf("csv header: %q", text)
	}
	if !strings.Contains(text, "USA,gdp_usd,2024-01-01,300,") {
		t.Fatalf("csv row: %q", text)
	}
}

func TestMissingDatabaseReturns503(t *testing.T) {
	root := repoRoot(t)
	catalog, _ := config.LoadMetricsCatalog(filepath.Join(root, "config", "metrics.json"))
	factory, _ := store.NewFactory(filepath.Join(t.TempDir(), "missing.db"))
	defer factory.Close()
	read := webread.New(analytics.NewService(factory), analytics.NewLakeStatusService(config.ResolvePaths(root, config.Load(root)).Lake))
	server := httptest.NewServer((&api.Server{Read: read, Factory: factory, Catalog: catalog, Logger: slog.New(slog.NewTextHandler(io.Discard, nil))}).Handler())
	defer server.Close()
	resp, err := http.Get(server.URL + "/api/overview")
	if err != nil {
		t.Fatal(err)
	}
	defer resp.Body.Close()
	if resp.StatusCode != http.StatusServiceUnavailable {
		t.Fatalf("status = %d", resp.StatusCode)
	}
	body, _ := io.ReadAll(resp.Body)
	if strings.TrimSpace(string(body)) != `{"error":"database not initialized"}` {
		t.Fatalf("body = %q", body)
	}
}
