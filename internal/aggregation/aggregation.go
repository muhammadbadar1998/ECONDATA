package aggregation

import (
	"context"
	"database/sql"
	"log/slog"
	"strings"

	"github.com/muhammadbadar1998/econdata/internal/store"
)

// BuildSQL produces the derived-aggregation query. mean selects avg, otherwise sum.
func BuildSQL(mean bool, metricPlaceholder string) string {
	valueFunction := "sum"
	if mean {
		valueFunction = "avg"
	}
	return `
		WITH members_with_data AS (
			SELECT DISTINCT o.entity_id AS entity_id
			FROM dbe_observations o
			WHERE o.metric_id = ` + metricPlaceholder + `
		),
		pairs AS (
			SELECT mem.aggregate_entity_id AS agg_id,
			       mem.member_entity_id AS member_id,
			       o.start_date AS start_date,
			       o.end_date AS end_date,
			       o.val AS val
			FROM dbe_entity_membership mem
			JOIN dbe_observations o ON o.entity_id = mem.member_entity_id
			JOIN members_with_data mwd ON mwd.entity_id = mem.member_entity_id
			WHERE o.metric_id = ` + metricPlaceholder + `
		),
		totals AS (
			SELECT p.agg_id AS agg_id, COUNT(DISTINCT p.member_id) AS member_count
			FROM pairs p
			GROUP BY p.agg_id
		),
		buckets AS (
			SELECT p.agg_id AS agg_id, p.start_date AS start_date, p.end_date AS end_date,
			       ` + valueFunction + `(p.val) AS val,
			       COUNT(DISTINCT p.member_id) AS covered
			FROM pairs p
			GROUP BY p.agg_id, p.start_date, p.end_date
		)
		SELECT b.agg_id, b.start_date, b.end_date, b.val, b.covered, t.member_count
		FROM buckets b
		JOIN totals t ON t.agg_id = b.agg_id
		WHERE b.covered * 2 >= t.member_count`
}

// DerivedResult reports rows written and metrics aggregated.
type DerivedResult struct {
	RowsWritten int
	Metrics     []string
}

// DerivedAggregator computes and upserts derived observations.
type DerivedAggregator struct {
	Factory *store.Factory
	Loader  *store.DatabaseLoader
	Logger  *slog.Logger
}

// NewDerivedAggregator constructs an aggregator.
func NewDerivedAggregator(factory *store.Factory, loader *store.DatabaseLoader, logger *slog.Logger) *DerivedAggregator {
	return &DerivedAggregator{Factory: factory, Loader: loader, Logger: logger}
}

// Aggregate runs derived aggregation for the selected metric codes.
func (a *DerivedAggregator) Aggregate(ctx context.Context, metricCodes []string, metrics []store.MetricRecord, metricIDs map[string]int) (DerivedResult, error) {
	byCode := make(map[string]store.MetricRecord, len(metrics))
	for _, m := range metrics {
		byCode[m.MetricCode] = m
	}
	totalRows := 0
	done := make([]string, 0)
	db, err := a.Factory.Open()
	if err != nil {
		return DerivedResult{}, err
	}
	for _, code := range metricCodes {
		if err := ctx.Err(); err != nil {
			return DerivedResult{RowsWritten: totalRows, Metrics: done}, err
		}
		m, ok := byCode[code]
		if !ok {
			continue
		}
		metricID, ok := metricIDs[code]
		if !ok {
			continue
		}
		if !strings.EqualFold(m.AggregationMethod, "sum") && !strings.EqualFold(m.AggregationMethod, "mean") {
			continue
		}
		mean := strings.EqualFold(m.AggregationMethod, "mean")
		rows, err := compute(ctx, db, metricID, mean, m.BaseUnit)
		if err != nil {
			return DerivedResult{RowsWritten: totalRows, Metrics: done}, err
		}
		written, err := a.Loader.UpsertDerivedObservations(metricID, rows)
		if err != nil {
			return DerivedResult{RowsWritten: totalRows, Metrics: done}, err
		}
		totalRows += written
		done = append(done, code)
		if a.Logger != nil {
			a.Logger.Info("derived aggregation", "metric", code, "rows", written)
		}
	}
	return DerivedResult{RowsWritten: totalRows, Metrics: done}, nil
}

func compute(ctx context.Context, db *sql.DB, metricID int, mean bool, unit string) ([][]any, error) {
	rows, err := db.QueryContext(ctx, BuildSQL(mean, "?"), metricID, metricID)
	if err != nil {
		return nil, err
	}
	defer rows.Close()
	result := make([][]any, 0)
	method := "sum"
	if mean {
		method = "mean"
	}
	for rows.Next() {
		var aggID, covered, memberCount int
		var start, end string
		var val float64
		if err := rows.Scan(&aggID, &start, &end, &val, &covered, &memberCount); err != nil {
			return nil, err
		}
		result = append(result, []any{aggID, start, end, val, unit, method, memberCount, covered})
	}
	return result, rows.Err()
}
