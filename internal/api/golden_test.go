package api_test

import (
	"context"
	"encoding/json"
	"io"
	"log/slog"
	"net/http"
	"net/http/httptest"
	"os"
	"path/filepath"
	"reflect"
	"testing"

	"github.com/muhammadbadar1998/econdata/internal/analytics"
	"github.com/muhammadbadar1998/econdata/internal/api"
	"github.com/muhammadbadar1998/econdata/internal/config"
	"github.com/muhammadbadar1998/econdata/internal/paths"
	"github.com/muhammadbadar1998/econdata/internal/store"
	"github.com/muhammadbadar1998/econdata/internal/webread"
)

// fixtureServer builds a database from sql/sqlite/schema.sql + testdata/fixture.sql.
func fixtureServer(t *testing.T, lakeDir string) (*httptest.Server, func()) {
	t.Helper()
	root := repoRoot(t)
	catalog, err := config.LoadMetricsCatalog(filepath.Join(root, "config", "metrics.json"))
	if err != nil {
		t.Fatal(err)
	}
	factory, err := store.NewFactory(filepath.Join(t.TempDir(), "fixture.db"))
	if err != nil {
		t.Fatal(err)
	}
	if err := store.NewSchemaInitializer(factory).Initialize(filepath.Join(root, "sql", "sqlite", "schema.sql")); err != nil {
		t.Fatal(err)
	}
	fixture, err := os.ReadFile(filepath.Join(root, "testdata", "fixture.sql"))
	if err != nil {
		t.Fatal(err)
	}
	db, err := factory.Open()
	if err != nil {
		t.Fatal(err)
	}
	if _, err := db.ExecContext(context.Background(), string(fixture)); err != nil {
		t.Fatal(err)
	}
	read := webread.New(analytics.NewService(factory), analytics.NewLakeStatusService(paths.ResolveLake(root, lakeDir)))
	server := httptest.NewServer((&api.Server{Read: read, Factory: factory, Catalog: catalog, Logger: slog.New(slog.NewTextHandler(io.Discard, nil))}).Handler())
	return server, func() { server.Close(); factory.Close() }
}

func goldenJSON(t *testing.T, name string) any {
	t.Helper()
	data, err := os.ReadFile(filepath.Join(repoRoot(t), "testdata", "goldens", name))
	if err != nil {
		t.Fatal(err)
	}
	var value any
	if err := json.Unmarshal(data, &value); err != nil {
		t.Fatalf("%s: %v", name, err)
	}
	return value
}

func TestGoldens(t *testing.T) {
	lakeDir := t.TempDir()
	server, cleanup := fixtureServer(t, lakeDir)
	defer cleanup()

	cases := []struct{ golden, path string }{
		{"overview.json", "/api/overview"},
		{"coverage.json", "/api/coverage"},
		{"catalog_metrics.json", "/api/catalog/metrics"},
		{"series.json", "/api/series?entity=USA&metric=gdp_usd"},
		{"snapshot.json", "/api/snapshot?entity=USA&metric=gdp_usd&limit=10"},
		{"snapshot_unfiltered.json", "/api/snapshot?limit=10"},
		{"entities.json", "/api/entities?q=USA&limit=25"},
		{"entities_all.json", "/api/entities?limit=10"},
		{"runs.json", "/api/runs?limit=10"},
		{"growth_yoy.json", "/api/analytics/growth?metric=gdp_usd&entity=USA&kind=yoy&periods=10"},
		{"growth_cagr.json", "/api/analytics/growth?metric=gdp_usd&entity=USA&kind=cagr&periods=10"},
		{"ranking.json", "/api/analytics/ranking?metric=gdp_usd&period=2023-01-01&direction=desc&limit=10"},
		{"correlation.json", "/api/analytics/correlation?metricA=gdp_usd&metricB=population&period=2023-01-01"},
	}
	for _, tc := range cases {
		t.Run(tc.golden, func(t *testing.T) {
			resp, err := http.Get(server.URL + tc.path)
			if err != nil {
				t.Fatal(err)
			}
			defer resp.Body.Close()
			if resp.StatusCode != 200 {
				t.Fatalf("status = %d", resp.StatusCode)
			}
			var got any
			if err := json.NewDecoder(resp.Body).Decode(&got); err != nil {
				t.Fatal(err)
			}
			want := goldenJSON(t, tc.golden)
			if !reflect.DeepEqual(want, got) {
				gotJSON, _ := json.MarshalIndent(got, "", "  ")
				wantJSON, _ := json.MarshalIndent(want, "", "  ")
				t.Fatalf("golden mismatch\nwant: %s\ngot:  %s", wantJSON, gotJSON)
			}
		})
	}

	t.Run("lake_status.json", func(t *testing.T) {
		resp, err := http.Get(server.URL + "/api/lake/status")
		if err != nil {
			t.Fatal(err)
		}
		defer resp.Body.Close()
		var got map[string]any
		if err := json.NewDecoder(resp.Body).Decode(&got); err != nil {
			t.Fatal(err)
		}
		want := goldenJSON(t, "lake_status.json").(map[string]any)
		// The directory is a temp path; every other field is deterministic.
		delete(got, "directory")
		delete(want, "directory")
		if !reflect.DeepEqual(want, got) {
			t.Fatalf("lake mismatch\nwant: %#v\ngot:  %#v", want, got)
		}
	})

	t.Run("series.csv", func(t *testing.T) {
		resp, err := http.Get(server.URL + "/api/series/export?entity=USA&metric=gdp_usd")
		if err != nil {
			t.Fatal(err)
		}
		defer resp.Body.Close()
		got, _ := io.ReadAll(resp.Body)
		want, err := os.ReadFile(filepath.Join(repoRoot(t), "testdata", "goldens", "series.csv"))
		if err != nil {
			t.Fatal(err)
		}
		if string(got) != string(want) {
			t.Fatalf("csv mismatch\nwant: %q\ngot:  %q", want, got)
		}
	})
}

// freshness.json is captured for reference but is time-dependent (lag == current
// year - latest year), so it is not compared here.
