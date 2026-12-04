package lake

import (
	"context"
	"encoding/json"
	"io"
	"log/slog"
	"os"
	"path/filepath"
	"testing"

	"github.com/muhammadbadar1998/econdata/internal/config"
	"github.com/muhammadbadar1998/econdata/internal/extract"
	"github.com/muhammadbadar1998/econdata/internal/paths"
	"github.com/muhammadbadar1998/econdata/internal/store"
	"github.com/muhammadbadar1998/econdata/internal/transform"
)

func lakePaths(t *testing.T) paths.LakePaths {
	t.Helper()
	p := paths.ResolveLake(t.TempDir(), "lake")
	if err := p.EnsureDirectories(); err != nil {
		t.Fatal(err)
	}
	return p
}

func testCatalog() *config.MetricsCatalog {
	return &config.MetricsCatalog{Codes: []string{"gdp_usd"}, ByCode: map[string]config.MetricDefinition{
		"gdp_usd": {MetricCode: "gdp_usd", Provider: "WB", Dataset: "WDI", IndicatorCode: "NY.GDP.MKTP.CD"},
	}}
}

func TestBronzeRoundTrip(t *testing.T) {
	p := lakePaths(t)
	bronze := NewBronzeTier(p, slog.New(slog.NewTextHandler(io.Discard, nil)))
	name := "Series A"
	period := "2024"
	value := "1.5"
	series := []extract.RawSeries{{Dimensions: map[string]string{"country": "USA"}, SeriesName: &name, Periods: []*string{&period}, Values: []*string{&value}}}
	path, err := bronze.Append(context.Background(), "gdp_usd", series, testCatalog(), "run-1")
	if err != nil {
		t.Fatal(err)
	}
	if _, err := os.Stat(path); err != nil {
		t.Fatal(err)
	}
	read, err := bronze.Read("gdp_usd")
	if err != nil {
		t.Fatal(err)
	}
	if len(read) != 1 || read[0].Dimensions["country"] != "USA" || *read[0].Values[0] != "1.5" || *read[0].SeriesName != "Series A" {
		t.Fatalf("read = %+v", read)
	}
	if bronze.RowCount("gdp_usd") != 1 || bronze.RowCounts()["gdp_usd"] != 1 {
		t.Fatalf("row counts = %+v", bronze.RowCounts())
	}
	if !p.BronzeExists() {
		t.Fatal("bronze should exist")
	}
}

func TestSilverRoundTripAndSidecar(t *testing.T) {
	p := lakePaths(t)
	silver := NewSilverTier(p, slog.New(slog.NewTextHandler(io.Discard, nil)))
	start, _ := transform.ParseDate("2024-01-01")
	end, _ := transform.ParseDate("2024-12-31")
	raw := 10.0
	records := []store.ObservationRecord{{
		EntityCode: "USA", EntityName: "United States", StartDate: start, EndDate: end,
		Val: 12.5, RawVal: &raw, Unit: "USD", PeriodStr: "2024", ExtractedAt: start,
	}}
	rows, err := silver.Write("gdp_usd", records)
	if err != nil || rows != 1 {
		t.Fatalf("write = %d, %v", rows, err)
	}
	read, err := silver.Read("gdp_usd")
	if err != nil || len(read) != 1 {
		t.Fatalf("read = %+v, %v", read, err)
	}
	if read[0].EntityCode != "USA" || read[0].Val != 12.5 || read[0].Unit != "USD" || read[0].RawVal == nil {
		t.Fatalf("record = %+v", read[0])
	}
	if got := silver.RowCounts()["gdp_usd"]; got != 1 {
		t.Fatalf("row count = %d", got)
	}
	data, err := os.ReadFile(silver.SidecarFile("gdp_usd"))
	if err != nil {
		t.Fatal(err)
	}
	var sidecar map[string]any
	if err := json.Unmarshal(data, &sidecar); err != nil || sidecar["rows"].(float64) != 1 {
		t.Fatalf("sidecar = %s", data)
	}
	if !p.SilverExists() || len(silver.Partitions()) != 1 {
		t.Fatalf("partitions = %+v", silver.Partitions())
	}
	// No temp files should be left behind.
	entries, _ := os.ReadDir(p.SilverDir)
	for _, entry := range entries {
		if filepath.Ext(entry.Name()) != ".parquet" && filepath.Ext(entry.Name()) != ".count" {
			t.Fatalf("leftover temp file: %s", entry.Name())
		}
	}
}
