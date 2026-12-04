package aggregation

import (
	"context"
	"database/sql"
	"io"
	"log/slog"
	"path/filepath"
	"testing"

	"github.com/muhammadbadar1998/econdata/internal/store"
)

func repoRoot(t *testing.T) string {
	t.Helper()
	root, err := filepath.Abs(filepath.Join("..", ".."))
	if err != nil {
		t.Fatal(err)
	}
	return root
}

func seedAggregateDB(t *testing.T) (*store.Factory, *store.DatabaseLoader) {
	t.Helper()
	factory, err := store.NewFactory(filepath.Join(t.TempDir(), "agg.db"))
	if err != nil {
		t.Fatal(err)
	}
	schema := store.NewSchemaInitializer(factory)
	if err := schema.Initialize(filepath.Join(repoRoot(t), "sql", "sqlite", "schema.sql")); err != nil {
		t.Fatal(err)
	}
	db, err := factory.Open()
	if err != nil {
		t.Fatal(err)
	}
	mustExec := func(query string, args ...any) {
		if _, err := db.Exec(query, args...); err != nil {
			t.Fatalf("%s: %v", query, err)
		}
	}
	mustExec("INSERT INTO dbe_entities (entity_id, entity_code, entity_name, entity_type, is_aggregate) VALUES (1,'USA','USA','country',0),(2,'DEU','DEU','country',0),(3,'FRA','FRA','country',0),(4,'EUU','EU','aggregate',1)")
	mustExec("INSERT INTO dbe_entity_membership (aggregate_entity_id, member_entity_id, start_date) VALUES (4,1,'1900-01-01'),(4,2,'1900-01-01'),(4,3,'1900-01-01')")
	mustExec("INSERT INTO dbe_metrics (metric_id, metric_code, metric_name, category, frequency, base_unit, is_aggregatable, aggregation_method) VALUES (1,'gdp_usd','GDP','historical','Annual','USD',1,'sum')")
	mustExec("INSERT INTO dbe_sources (source_id, provider, dataset, indicator_code, metric_id, dimension_key, entity_scope) VALUES (1,'WB','WDI','NY.GDP.MKTP.CD',1,'country','country')")
	setObs := func(entity int, val float64) {
		mustExec("DELETE FROM dbe_observations WHERE entity_id = ?", entity)
		mustExec("INSERT INTO dbe_observations (metric_id, entity_id, source_id, start_date, end_date, val, unit, period_str) VALUES (1,?,1,'2023-01-01','2023-12-31',?,'USD','2023')", entity, val)
	}
	setObs(1, 100)
	setObs(2, 50)
	clearObs := func(entity int) { mustExec("DELETE FROM dbe_observations WHERE entity_id = ?", entity) }
	_ = clearObs
	t.Cleanup(func() { factory.Close() })
	return factory, store.NewDatabaseLoader(factory, filepath.Join(repoRoot(t), "sql", "sqlite", "schema.sql"))
}

func derivedRows(t *testing.T, factory *store.Factory) (val float64, memberCount, covered int) {
	t.Helper()
	db, _ := factory.Open()
	err := db.QueryRow("SELECT val, member_count, covered_count FROM dbe_derived_observations WHERE metric_id = 1").Scan(&val, &memberCount, &covered)
	if err != nil && err != sql.ErrNoRows {
		t.Fatal(err)
	}
	return val, memberCount, covered
}

func TestSumAggregationAndHalfCoverage(t *testing.T) {
	factory, loader := seedAggregateDB(t)
	aggregator := NewDerivedAggregator(factory, loader, slog.New(slog.NewTextHandler(io.Discard, nil)))
	metrics := []store.MetricRecord{{MetricCode: "gdp_usd", AggregationMethod: "sum", BaseUnit: "USD"}}

	result, err := aggregator.Aggregate(context.Background(), []string{"gdp_usd"}, metrics, map[string]int{"gdp_usd": 1})
	if err != nil {
		t.Fatal(err)
	}
	if result.RowsWritten != 1 {
		t.Fatalf("rows = %d", result.RowsWritten)
	}
	val, members, covered := derivedRows(t, factory)
	// The denominator is members that have any data for the metric (USA, DEU).
	if val != 150 || members != 2 || covered != 2 {
		t.Fatalf("derived = %v %d %d", val, members, covered)
	}

}

func TestHalfCoverageRejectsBucket(t *testing.T) {
	factory, loader := seedAggregateDB(t)
	db, _ := factory.Open()
	if _, err := db.Exec("DELETE FROM dbe_observations"); err != nil {
		t.Fatal(err)
	}
	// Three members have data; only USA covers 2023, so 1*2 < 3 and no 2023 row.
	for _, row := range []struct {
		entity int
		date   string
		value  float64
	}{{1, "2023-01-01", 100}, {2, "2022-01-01", 50}, {3, "2022-01-01", 25}} {
		if _, err := db.Exec("INSERT INTO dbe_observations (metric_id, entity_id, source_id, start_date, end_date, val, unit, period_str) VALUES (1,?,1,?,'2023-12-31',?,'USD','x')", row.entity, row.date, row.value); err != nil {
			t.Fatal(err)
		}
	}
	aggregator := NewDerivedAggregator(factory, loader, slog.New(slog.NewTextHandler(io.Discard, nil)))
	metrics := []store.MetricRecord{{MetricCode: "gdp_usd", AggregationMethod: "sum", BaseUnit: "USD"}}
	if _, err := aggregator.Aggregate(context.Background(), []string{"gdp_usd"}, metrics, map[string]int{"gdp_usd": 1}); err != nil {
		t.Fatal(err)
	}
	var count2022, count2023 int
	_ = db.QueryRow("SELECT COUNT(*) FROM dbe_derived_observations WHERE start_date = '2022-01-01'").Scan(&count2022)
	_ = db.QueryRow("SELECT COUNT(*) FROM dbe_derived_observations WHERE start_date = '2023-01-01'").Scan(&count2023)
	if count2022 != 1 || count2023 != 0 {
		t.Fatalf("2022=%d 2023=%d", count2022, count2023)
	}
}

func TestMeanAggregation(t *testing.T) {
	factory, loader := seedAggregateDB(t)
	aggregator := NewDerivedAggregator(factory, loader, slog.New(slog.NewTextHandler(io.Discard, nil)))
	metrics := []store.MetricRecord{{MetricCode: "gdp_usd", AggregationMethod: "mean", BaseUnit: "USD"}}
	if _, err := aggregator.Aggregate(context.Background(), []string{"gdp_usd"}, metrics, map[string]int{"gdp_usd": 1}); err != nil {
		t.Fatal(err)
	}
	val, _, _ := derivedRows(t, factory)
	if val != 75 {
		t.Fatalf("mean = %v, want 75", val)
	}
}

func TestNonAggregatableMetricsSkipped(t *testing.T) {
	factory, loader := seedAggregateDB(t)
	aggregator := NewDerivedAggregator(factory, loader, slog.New(slog.NewTextHandler(io.Discard, nil)))
	result, err := aggregator.Aggregate(context.Background(), []string{"gdp_usd"}, []store.MetricRecord{{MetricCode: "gdp_usd", AggregationMethod: "none"}}, map[string]int{"gdp_usd": 1})
	if err != nil {
		t.Fatal(err)
	}
	if result.RowsWritten != 0 || len(result.Metrics) != 0 {
		t.Fatalf("result = %+v", result)
	}
}
