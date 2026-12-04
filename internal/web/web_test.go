package web_test

import (
	"context"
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
	"github.com/muhammadbadar1998/econdata/internal/web"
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

func newServer(t *testing.T, withDB bool) (*httptest.Server, *store.Factory) {
	t.Helper()
	root := repoRoot(t)
	cfg := config.Load(root)
	appPaths := config.ResolvePaths(root, cfg)
	catalog, err := config.LoadMetricsCatalog(appPaths.MetricsConfigPath)
	if err != nil {
		t.Fatal(err)
	}
	seed, err := config.LoadEntitySeed(appPaths.EntitiesConfigPath)
	if err != nil {
		t.Fatal(err)
	}
	dbPath := filepath.Join(t.TempDir(), "econdata.db")
	factory, err := store.NewFactory(dbPath)
	if err != nil {
		t.Fatal(err)
	}
	logger := slog.New(slog.NewTextHandler(io.Discard, nil))
	if withDB {
		runner := pipeline.NewRunner(catalog, seed, factory, appPaths.SchemaPath, fakeSource{}, logger, nil, nil)
		if _, err := runner.Run(context.Background(), []string{"gdp_usd"}, true, nil, nil); err != nil {
			t.Fatal(err)
		}
	}
	analyticsService := analytics.NewService(factory)
	read := webread.New(analyticsService, analytics.NewLakeStatusService(appPaths.Lake))
	chatService := &api.ChatService{Orchestrator: nil}
	server, err := web.New(root, read, factory, catalog, seed, analyticsService, chatService, nil, nil, logger)
	if err != nil {
		t.Fatal(err)
	}
	httpServer := httptest.NewServer(server.Handler())
	t.Cleanup(httpServer.Close)
	t.Cleanup(func() { factory.Close() })
	return httpServer, factory
}

func body(t *testing.T, url string) (int, string) {
	t.Helper()
	resp, err := http.Get(url)
	if err != nil {
		t.Fatal(err)
	}
	defer resp.Body.Close()
	data, _ := io.ReadAll(resp.Body)
	return resp.StatusCode, string(data)
}

func TestPagesRenderAndCarryHtmxContract(t *testing.T) {
	server, _ := newServer(t, true)
	root := repoRoot(t)
	t.Cleanup(func() { _ = root })
	cases := []struct {
		path string
		want []string
	}{
		{"/", []string{"EconData Overview", "Entities", "Lake", "Freshness"}},
		{"/metrics", []string{"Metrics Coverage", "gdp_usd"}},
		{"/data", []string{`for="data-entity">Entity`, `for="data-metric">Metric`, `hx-get="/data/results"`}},
		{"/entities", []string{`aria-label="Search entities"`, `aria-label="Type"`, `hx-get="/entities/rows"`}},
		{"/runs", []string{"Pipeline Runs"}},
		{"/lake", []string{"Medallion Lake"}},
		{"/runner", []string{"Check DB", "Status", "hx-get=\"/runner/status\""}},
		{"/chat", []string{`aria-label="Ask the catalog"`}},
		{"/builder", []string{`id="dashboard-grid"`, "/vendor/gridstack/gridstack-all.js", "/vendor/echarts/echarts.min.js", "/js/builder.js"}},
		{"/not-found", []string{"Not Found"}},
	}
	for _, tc := range cases {
		status, html := body(t, server.URL+tc.path)
		if status != 200 {
			t.Fatalf("%s status = %d", tc.path, status)
		}
		for _, want := range tc.want {
			if !strings.Contains(html, want) {
				t.Fatalf("%s missing %q", tc.path, want)
			}
		}
	}
}

func TestEntityRowsFragment(t *testing.T) {
	server, _ := newServer(t, true)
	status, html := body(t, server.URL+"/entities/rows?q=USA&limit=500")
	if status != 200 {
		t.Fatalf("status = %d", status)
	}
	if !strings.Contains(html, "USA") || !strings.Contains(html, "Showing") {
		t.Fatalf("fragment = %s", html[:min(len(html), 400)])
	}
}

func TestDataResultsFragment(t *testing.T) {
	server, _ := newServer(t, true)
	status, html := body(t, server.URL+"/data/results?entity=USA&metric=gdp_usd")
	if status != 200 {
		t.Fatalf("status = %d", status)
	}
	if !strings.Contains(html, "Time Series: USA / gdp_usd") || !strings.Contains(html, "300") {
		t.Fatalf("fragment = %s", html[:min(len(html), 400)])
	}
}

func TestPagesRenderWithoutDatabase(t *testing.T) {
	server, _ := newServer(t, false)
	for _, path := range []string{"/", "/metrics", "/data", "/entities", "/runs", "/lake", "/runner", "/chat", "/builder", "/not-found"} {
		status, _ := body(t, server.URL+path)
		if status != 200 {
			t.Fatalf("%s status = %d", path, status)
		}
	}
}

func min(a, b int) int {
	if a < b {
		return a
	}
	return b
}
