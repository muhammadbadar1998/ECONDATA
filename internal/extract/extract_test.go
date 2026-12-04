package extract

import (
	"context"
	"encoding/json"
	"io"
	"log/slog"
	"net/http"
	"net/http/httptest"
	"strings"
	"sync/atomic"
	"testing"
	"time"

	"github.com/muhammadbadar1998/econdata/internal/config"
)

func logger() *slog.Logger { return slog.New(slog.NewTextHandler(io.Discard, nil)) }

func metricCatalog(provider, dataset, indicator string) *config.MetricsCatalog {
	return &config.MetricsCatalog{Codes: []string{"m"}, ByCode: map[string]config.MetricDefinition{
		"m": {MetricCode: "m", MetricName: "M", Provider: provider, Dataset: dataset, IndicatorCode: indicator, Unit: "x", Frequency: "Annual", EntityType: "country", Aggregation: "none"},
	}}
}

func TestDBnomicsPagination(t *testing.T) {
	var offsets []string
	server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		offsets = append(offsets, r.URL.Query().Get("offset"))
		if !strings.Contains(r.URL.Query().Get("dimensions"), "NY.GDP") {
			t.Errorf("dimensions = %s", r.URL.Query().Get("dimensions"))
		}
		offset := r.URL.Query().Get("offset")
		var docs []any
		if offset == "0" {
			docs = []any{
				map[string]any{"dimensions": map[string]any{"country": "USA"}, "series_name": "one", "period": []any{"2020", "2021"}, "value": []any{1.5, json.Number("2")}},
				map[string]any{"dimensions": map[string]any{"country": "DEU"}, "series_name": "two", "period": []any{"2020"}, "value": []any{"3"}},
			}
		} else {
			docs = []any{
				map[string]any{"dimensions": map[string]any{"country": "CHN"}, "period": []any{"2021"}, "value": []any{nil}},
			}
		}
		_ = json.NewEncoder(w).Encode(map[string]any{"series": map[string]any{"num_found": 3, "docs": docs}})
	}))
	defer server.Close()

	extractor := NewDBnomicsExtractor(server.Client(), server.URL, logger())
	extractor.Fetcher.RetryDelay = func(int) time.Duration { return 0 }
	series, err := extractor.FetchMetricSeries(context.Background(), "m", metricCatalog("WB", "WDI", "NY.GDP"), 2)
	if err != nil {
		t.Fatal(err)
	}
	if len(series) != 3 {
		t.Fatalf("series = %d", len(series))
	}
	if series[0].Dimensions["country"] != "USA" || *series[0].Values[1] != "2" {
		t.Fatalf("first = %+v", series[0])
	}
	if series[2].Values[0] != nil {
		t.Fatalf("nil value not preserved: %+v", series[2])
	}
	if len(offsets) != 2 || offsets[0] != "0" || offsets[1] != "2" {
		t.Fatalf("offsets = %v", offsets)
	}
}

func TestFredMissingKeySkips(t *testing.T) {
	extractor := NewFredExtractor(http.DefaultClient, "", "http://example.invalid", logger())
	series, err := extractor.FetchMetricSeries(context.Background(), "m", metricCatalog("FRED", "fred", "GDP"), 100)
	if err != nil {
		t.Fatal(err)
	}
	if series != nil {
		t.Fatalf("expected skip, got %+v", series)
	}
}

func TestFredParsesObservations(t *testing.T) {
	server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if r.URL.Query().Get("api_key") != "secret" {
			t.Errorf("api key = %q", r.URL.Query().Get("api_key"))
		}
		_, _ = w.Write([]byte(`{"observations":[{"date":"2024-01-02","value":"1.5"},{"date":"2024-01-03","value":"."}]}`))
	}))
	defer server.Close()
	extractor := NewFredExtractor(server.Client(), "secret", server.URL, logger())
	series, err := extractor.FetchMetricSeries(context.Background(), "m", metricCatalog("FRED", "fred", "GDP"), 100)
	if err != nil {
		t.Fatal(err)
	}
	if len(series) != 1 || len(series[0].Periods) != 2 {
		t.Fatalf("series = %+v", series)
	}
	if series[0].Values[1] != nil {
		t.Fatalf("missing marker should be nil: %+v", series[0].Values)
	}
}

func TestEiaParsesData(t *testing.T) {
	server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		_, _ = w.Write([]byte(`{"response":{"data":[{"period":"2024-01-05","value":123.5},{"period":"2024-01-12","value":"124"}]}}`))
	}))
	defer server.Close()
	extractor := NewEiaExtractor(server.Client(), "key", server.URL, logger())
	series, err := extractor.FetchMetricSeries(context.Background(), "m", metricCatalog("EIA", "eia", "PET.WCRSTUS1.W"), 100)
	if err != nil {
		t.Fatal(err)
	}
	if len(series) != 1 || *series[0].Values[0] != "123.5" || *series[0].Periods[1] != "2024-01-12" {
		t.Fatalf("series = %+v", series)
	}
}

func TestFetcherRetriesTransient(t *testing.T) {
	var attempts int32
	server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if atomic.AddInt32(&attempts, 1) < 3 {
			w.WriteHeader(http.StatusServiceUnavailable)
			return
		}
		_, _ = w.Write([]byte(`{"ok":true}`))
	}))
	defer server.Close()
	fetcher := NewFetcher(server.Client(), logger())
	fetcher.RetryDelay = func(int) time.Duration { return 0 }
	value, err := fetcher.GetJSON(context.Background(), server.URL)
	if err != nil {
		t.Fatal(err)
	}
	if value.(map[string]any)["ok"] != true || attempts != 3 {
		t.Fatalf("value = %v attempts = %d", value, attempts)
	}
}

func TestFetcherDoesNotRetryNotFound(t *testing.T) {
	var attempts int32
	server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		atomic.AddInt32(&attempts, 1)
		w.WriteHeader(http.StatusNotFound)
	}))
	defer server.Close()
	fetcher := NewFetcher(server.Client(), logger())
	fetcher.RetryDelay = func(int) time.Duration { return 0 }
	if _, err := fetcher.GetJSON(context.Background(), server.URL); err == nil {
		t.Fatal("expected error")
	}
	if attempts != 1 {
		t.Fatalf("attempts = %d, want 1", attempts)
	}
}

func TestCompositeRoutesByProvider(t *testing.T) {
	composite := &CompositeSeriesSource{}
	if _, err := composite.FetchMetricSeries(context.Background(), "missing", metricCatalog("WB", "WDI", "X"), 10); err == nil || !strings.Contains(err.Error(), "Unknown metric code") {
		t.Fatalf("err = %v", err)
	}
}
