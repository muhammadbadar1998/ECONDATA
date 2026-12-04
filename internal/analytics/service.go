package analytics

import (
	"context"
	"database/sql"
	"fmt"
	"math"
	"strconv"
	"strings"
	"time"

	"github.com/muhammadbadar1998/econdata/internal/store"
)

// Service provides read-only analytics over the dbe_* tables.
type Service struct {
	Factory *store.Factory
}

// NewService constructs an analytics service.
func NewService(factory *store.Factory) *Service { return &Service{Factory: factory} }

func (s *Service) db() (*sql.DB, error) { return s.Factory.OpenReadOnly() }

func clamp(v, lo, hi int) int {
	if v < lo {
		return lo
	}
	if v > hi {
		return hi
	}
	return v
}

// Overview returns high-level counts and the latest run.
func (s *Service) Overview(ctx context.Context) (OverviewStats, error) {
	db, err := s.db()
	if err != nil {
		return OverviewStats{}, err
	}
	var out OverviewStats
	var lastStatus, lastTimestamp sql.NullString
	err = db.QueryRowContext(ctx, `
		SELECT
			(SELECT COUNT(*) FROM dbe_entities),
			(SELECT COUNT(*) FROM dbe_entity_aliases),
			(SELECT COUNT(*) FROM dbe_metrics),
			(SELECT COUNT(*) FROM dbe_sources),
			(SELECT COUNT(*) FROM dbe_observations),
			(SELECT COUNT(*) FROM dbe_embeddings),
			(SELECT COUNT(*) FROM dbe_entity_membership),
			(SELECT status FROM dbe_pipeline_runs ORDER BY run_id DESC LIMIT 1),
			(SELECT run_timestamp FROM dbe_pipeline_runs ORDER BY run_id DESC LIMIT 1)
	`).Scan(&out.EntityCount, &out.AliasCount, &out.MetricCount, &out.SourceCount,
		&out.ObservationCount, &out.EmbeddingCount, &out.MembershipCount, &lastStatus, &lastTimestamp)
	if err != nil {
		return OverviewStats{}, err
	}
	if lastStatus.Valid {
		out.LastRunStatus = &lastStatus.String
	}
	if lastTimestamp.Valid {
		out.LastRunTimestamp = &lastTimestamp.String
	}
	return out, nil
}

// MetricCoverage returns per-metric coverage statistics.
func (s *Service) MetricCoverage(ctx context.Context) ([]MetricCoverage, error) {
	db, err := s.db()
	if err != nil {
		return nil, err
	}
	rows, err := db.QueryContext(ctx, `
		WITH raw AS (
			SELECT metric_id,
			       COUNT(DISTINCT entity_id) AS entity_count,
			       COUNT(*) AS observation_count,
			       MIN(start_date) AS min_period,
			       MAX(start_date) AS max_period
			FROM dbe_observations
			GROUP BY metric_id
		),
		derived AS (
			SELECT metric_id,
			       COUNT(DISTINCT entity_id) AS derived_entity_count,
			       COUNT(*) AS derived_observation_count
			FROM dbe_derived_observations
			GROUP BY metric_id
		)
		SELECT m.metric_code, m.metric_name, m.category, m.frequency, m.base_unit,
		       COALESCE(r.entity_count, 0), COALESCE(r.observation_count, 0),
		       COALESCE(d.derived_entity_count, 0), COALESCE(d.derived_observation_count, 0),
		       r.min_period, r.max_period
		FROM dbe_metrics m
		LEFT JOIN raw r ON r.metric_id = m.metric_id
		LEFT JOIN derived d ON d.metric_id = m.metric_id
		ORDER BY m.metric_code;
	`)
	if err != nil {
		return nil, err
	}
	defer rows.Close()
	var list []MetricCoverage
	for rows.Next() {
		var m MetricCoverage
		var minP, maxP sql.NullString
		if err := rows.Scan(&m.MetricCode, &m.MetricName, &m.Category, &m.Frequency, &m.BaseUnit,
			&m.EntityCount, &m.ObservationCount, &m.DerivedEntityCount, &m.DerivedObservationCount, &minP, &maxP); err != nil {
			return nil, err
		}
		if minP.Valid {
			m.MinPeriod = &minP.String
		}
		if maxP.Valid {
			m.MaxPeriod = &maxP.String
		}
		list = append(list, m)
	}
	return list, rows.Err()
}

func scanSeries(rows *sql.Rows) ([]SeriesPoint, error) {
	defer rows.Close()
	var list []SeriesPoint
	for rows.Next() {
		var p SeriesPoint
		var unit, periodStr, kind sql.NullString
		if err := rows.Scan(&p.EntityCode, &p.MetricCode, &p.Period, &p.Value, &unit, &periodStr, &kind); err != nil {
			return nil, err
		}
		if unit.Valid {
			p.Unit = &unit.String
		}
		if periodStr.Valid {
			p.PeriodStr = &periodStr.String
		}
		p.SourceKind = "raw"
		if kind.Valid && kind.String != "" {
			p.SourceKind = kind.String
		}
		list = append(list, p)
	}
	return list, rows.Err()
}

// Series returns all observations for one entity/metric.
func (s *Service) Series(ctx context.Context, entity, metric string) ([]SeriesPoint, error) {
	db, err := s.db()
	if err != nil {
		return nil, err
	}
	rows, err := db.QueryContext(ctx, `
		SELECT e.entity_code, m.metric_code, o.start_date, o.val, o.unit, o.period_str, o.source_kind
		FROM v_observations_all o
		JOIN dbe_entities e ON o.entity_id = e.entity_id
		JOIN dbe_metrics m ON o.metric_id = m.metric_id
		WHERE e.entity_code = ? AND m.metric_code = ?
		ORDER BY o.start_date, o.source_kind, o.end_date, o.id;`, entity, metric)
	if err != nil {
		return nil, err
	}
	return scanSeries(rows)
}

// SeriesForEntities returns observations for a metric across entities.
func (s *Service) SeriesForEntities(ctx context.Context, metric string, entities []string) ([]SeriesPoint, error) {
	if len(entities) == 0 {
		return nil, nil
	}
	db, err := s.db()
	if err != nil {
		return nil, err
	}
	placeholders := make([]string, len(entities))
	args := make([]any, 0, len(entities)+1)
	args = append(args, metric)
	for i, e := range entities {
		placeholders[i] = "?"
		args = append(args, e)
	}
	query := `
		SELECT e.entity_code, m.metric_code, o.start_date, o.val, o.unit, o.period_str, o.source_kind
		FROM v_observations_all o
		JOIN dbe_entities e ON o.entity_id = e.entity_id
		JOIN dbe_metrics m ON o.metric_id = m.metric_id
		WHERE m.metric_code = ? AND e.entity_code IN (` + strings.Join(placeholders, ", ") + `)
		ORDER BY e.entity_code, o.start_date, o.source_kind, o.end_date, o.id;`
	rows, err := db.QueryContext(ctx, query, args...)
	if err != nil {
		return nil, err
	}
	return scanSeries(rows)
}

func scanSnapshot(rows *sql.Rows) ([]LatestSnapshotRow, error) {
	defer rows.Close()
	var list []LatestSnapshotRow
	for rows.Next() {
		var r LatestSnapshotRow
		var kind sql.NullString
		if err := rows.Scan(&r.CountryCode, &r.CountryName, &r.MetricCode, &r.MetricName,
			&r.Category, &r.Frequency, &r.BaseUnit, &r.Value, &r.Period, &kind); err != nil {
			return nil, err
		}
		r.SourceKind = "raw"
		if kind.Valid && kind.String != "" {
			r.SourceKind = kind.String
		}
		list = append(list, r)
	}
	return list, rows.Err()
}

// LatestSnapshot returns the latest row per entity/metric, optionally filtered.
func (s *Service) LatestSnapshot(ctx context.Context, entity, metric, category *string, limit int) ([]LatestSnapshotRow, error) {
	limit = clamp(limit, 1, MaxRows)
	db, err := s.db()
	if err != nil {
		return nil, err
	}
	filtered := (entity != nil && *entity != "") || (metric != nil && *metric != "")
	var sqlText string
	var args []any
	if filtered {
		predicate := snapshotPredicate(entity, metric, category)
		sqlText = latestSeries(predicate) + " ORDER BY country_code, metric_code LIMIT ?;"
		var predicateArgs []any
		if entity != nil && *entity != "" {
			predicateArgs = append(predicateArgs, *entity)
		}
		if metric != nil && *metric != "" {
			predicateArgs = append(predicateArgs, *metric)
		}
		if category != nil && *category != "" {
			predicateArgs = append(predicateArgs, *category)
		}
		// The predicate is spliced into both UNION branches, so bind it twice.
		args = append(args, predicateArgs...)
		args = append(args, predicateArgs...)
	} else {
		sqlText = unfilteredLatestSnapshotSQL(category)
		if category != nil && *category != "" {
			args = append(args, *category)
		}
	}
	// The LIMIT placeholder appears in the limited CTE and on the outer select.
	args = append(args, limit, limit)
	rows, err := db.QueryContext(ctx, sqlText, args...)
	if err != nil {
		return nil, err
	}
	return scanSnapshot(rows)
}

func snapshotPredicate(entity, metric, category *string) string {
	var b strings.Builder
	b.WriteString("WHERE e.is_active = 1")
	if entity != nil && *entity != "" {
		b.WriteString(" AND e.entity_code = ?")
	}
	if metric != nil && *metric != "" {
		b.WriteString(" AND m.metric_code = ?")
	}
	if category != nil && *category != "" {
		b.WriteString(" AND m.category = ?")
	}
	return b.String()
}

func latestSeries(predicate string) string {
	return `
		WITH candidates AS (
			SELECT o.id AS id, o.metric_id AS metric_id, o.entity_id AS entity_id, o.val AS val,
			       o.start_date AS start_date, o.end_date AS end_date, 'raw' AS source_kind
			FROM dbe_observations o
			JOIN dbe_entities e ON e.entity_id = o.entity_id
			JOIN dbe_metrics m ON m.metric_id = o.metric_id
			` + predicate + `
			UNION ALL
			SELECT d.id AS id, d.metric_id AS metric_id, d.entity_id AS entity_id, d.val AS val,
			       d.start_date AS start_date, d.end_date AS end_date, 'derived' AS source_kind
			FROM dbe_derived_observations d
			JOIN dbe_entities e ON e.entity_id = d.entity_id
			JOIN dbe_metrics m ON m.metric_id = d.metric_id
			` + predicate + `
		),
		ranked AS (
			SELECT metric_id, entity_id, val, start_date, source_kind,
			       ROW_NUMBER() OVER (
			           PARTITION BY metric_id, entity_id
			           ORDER BY start_date DESC, end_date DESC,
			                    CASE WHEN source_kind = 'raw' THEN 0 ELSE 1 END, id DESC) AS rank_no
			FROM candidates
		)
		SELECT e.entity_code AS country_code, e.entity_name AS country_name,
		       m.metric_code, m.metric_name, m.category, m.frequency, m.base_unit,
		       r.val AS value, r.start_date AS period, r.source_kind
		FROM ranked r
		JOIN dbe_entities e ON e.entity_id = r.entity_id
		JOIN dbe_metrics m ON m.metric_id = r.metric_id
		WHERE r.rank_no = 1`
}

func unfilteredLatestSnapshotSQL(category *string) string {
	categoryFilter := ""
	if category != nil && *category != "" {
		categoryFilter = " AND m.category = ?"
	}
	return `
		WITH limited AS (
			SELECT e.entity_id, e.entity_code AS country_code, e.entity_name AS country_name,
			       m.metric_id, m.metric_code, m.metric_name, m.category, m.frequency, m.base_unit
			FROM dbe_entities e
			CROSS JOIN dbe_metrics m
			WHERE e.is_active = 1` + categoryFilter + `
			  AND (EXISTS (SELECT 1 FROM dbe_observations o WHERE o.metric_id = m.metric_id AND o.entity_id = e.entity_id)
			    OR EXISTS (SELECT 1 FROM dbe_derived_observations d WHERE d.metric_id = m.metric_id AND d.entity_id = e.entity_id))
			ORDER BY e.entity_code, m.metric_code
			LIMIT ?
		),
		candidates AS (
			SELECT l.entity_id, l.metric_id, l.country_code, l.country_name, l.metric_code,
			       l.metric_name, l.category, l.frequency, l.base_unit,
			       o.val, o.start_date, o.end_date, 0 AS kind, o.id
			FROM limited l
			JOIN dbe_observations o ON o.metric_id = l.metric_id AND o.entity_id = l.entity_id
			UNION ALL
			SELECT l.entity_id, l.metric_id, l.country_code, l.country_name, l.metric_code,
			       l.metric_name, l.category, l.frequency, l.base_unit,
			       d.val, d.start_date, d.end_date, 1 AS kind, d.id
			FROM limited l
			JOIN dbe_derived_observations d ON d.metric_id = l.metric_id AND d.entity_id = l.entity_id
		),
		ranked AS (
			SELECT country_code, country_name, metric_code, metric_name, category, frequency,
			       base_unit, val AS value, start_date AS period,
			       CASE WHEN kind = 0 THEN 'raw' ELSE 'derived' END AS source_kind,
			       ROW_NUMBER() OVER (
			           PARTITION BY metric_id, entity_id
			           ORDER BY start_date DESC, end_date DESC, kind, id DESC) AS rank_no
			FROM candidates
		)
		SELECT country_code, country_name, metric_code, metric_name, category, frequency,
		       base_unit, value, period, source_kind
		FROM ranked
		WHERE rank_no = 1
		ORDER BY country_code, metric_code
		LIMIT ?;`
}

// RankEntities ranks active non-aggregate entities by latest metric value.
func (s *Service) RankEntities(ctx context.Context, metric, direction string, limit int) ([]LatestSnapshotRow, error) {
	limit = clamp(limit, 1, MaxRows)
	order := "ASC"
	if strings.EqualFold(direction, "desc") {
		order = "DESC"
	}
	db, err := s.db()
	if err != nil {
		return nil, err
	}
	sqlText := latestSeries("WHERE m.metric_code = ?") + `
		  AND e.is_active = 1
		  AND e.is_aggregate = 0
		  AND e.entity_name <> e.entity_code
		ORDER BY value ` + order + `, country_code, source_kind
		LIMIT ?;`
	rows, err := db.QueryContext(ctx, sqlText, metric, metric, limit)
	if err != nil {
		return nil, err
	}
	return scanSnapshot(rows)
}

func entitiesSQL(q, typ *string) string {
	var b strings.Builder
	b.WriteString(`
		WITH limited AS (
			SELECT e.entity_id, e.entity_code, e.entity_name, e.entity_type, e.is_aggregate
			FROM dbe_entities e
			WHERE e.is_active = 1`)
	if q != nil && *q != "" {
		b.WriteString(" AND (e.entity_code LIKE '%' || ? || '%' OR e.entity_name LIKE '%' || ? || '%')")
	}
	if typ != nil && *typ != "" {
		b.WriteString(" AND e.entity_type = ?")
	}
	b.WriteString(`
			ORDER BY e.entity_code
			LIMIT ?
		)
		SELECT l.entity_code, l.entity_name, l.entity_type, l.is_aggregate,
		       (SELECT COUNT(*) FROM dbe_entity_aliases a WHERE a.entity_id = l.entity_id) AS alias_count,
		       (SELECT COUNT(*) FROM dbe_observations o WHERE o.entity_id = l.entity_id)
		         + (SELECT COUNT(*) FROM dbe_derived_observations d WHERE d.entity_id = l.entity_id) AS observation_count
		FROM limited l
		ORDER BY l.entity_code;`)
	return b.String()
}

// Entities returns entity summaries filtered by search/type.
func (s *Service) Entities(ctx context.Context, q, typ *string, limit int) ([]EntitySummary, error) {
	limit = clamp(limit, 1, MaxRows)
	db, err := s.db()
	if err != nil {
		return nil, err
	}
	args := make([]any, 0, 4)
	if q != nil && *q != "" {
		args = append(args, *q, *q)
	}
	if typ != nil && *typ != "" {
		args = append(args, *typ)
	}
	args = append(args, limit)
	rows, err := db.QueryContext(ctx, entitiesSQL(q, typ), args...)
	if err != nil {
		return nil, err
	}
	defer rows.Close()
	var list []EntitySummary
	for rows.Next() {
		var e EntitySummary
		if err := rows.Scan(&e.EntityCode, &e.EntityName, &e.EntityType, &e.IsAggregate, &e.AliasCount, &e.ObservationCount); err != nil {
			return nil, err
		}
		list = append(list, e)
	}
	return list, rows.Err()
}

// Runs returns recent pipeline runs.
func (s *Service) Runs(ctx context.Context, limit int) ([]RunSummary, error) {
	limit = clamp(limit, 1, MaxRows)
	db, err := s.db()
	if err != nil {
		return nil, err
	}
	rows, err := db.QueryContext(ctx, `
		SELECT run_id, run_timestamp, status, execution_seconds, metrics_extracted,
		       observations_upserted, observations_skipped, tiers_written
		FROM dbe_pipeline_runs
		ORDER BY run_id DESC
		LIMIT ?;`, limit)
	if err != nil {
		return nil, err
	}
	defer rows.Close()
	var list []RunSummary
	for rows.Next() {
		var r RunSummary
		var tiers sql.NullString
		if err := rows.Scan(&r.RunID, &r.RunTimestamp, &r.Status, &r.ExecutionSeconds,
			&r.MetricsExtracted, &r.ObservationsUpserted, &r.ObservationsSkipped, &tiers); err != nil {
			return nil, err
		}
		if tiers.Valid {
			r.TiersWritten = &tiers.String
		}
		list = append(list, r)
	}
	return list, rows.Err()
}

// Growth computes year-over-year or CAGR growth.
func (s *Service) Growth(ctx context.Context, metricCode, entityCode, kind string, periods int) ([]GrowthPoint, error) {
	periods = clamp(periods, 1, MaxPeriods)
	yoy := strings.EqualFold(kind, "yoy")
	cagr := strings.EqualFold(kind, "cagr")
	if !yoy && !cagr {
		return nil, fmt.Errorf("kind must be 'yoy' or 'cagr'.")
	}
	db, err := s.db()
	if err != nil {
		return nil, err
	}
	rows, err := db.QueryContext(ctx, `
		SELECT start_date, val
		FROM v_observations_all
		WHERE metric_id = (SELECT metric_id FROM dbe_metrics WHERE metric_code = ?)
		  AND entity_id = (SELECT entity_id FROM dbe_entities WHERE entity_code = ?)
		ORDER BY start_date ASC`, metricCode, entityCode)
	if err != nil {
		return nil, err
	}
	type point struct {
		date time.Time
		val  float64
	}
	var points []point
	for rows.Next() {
		var dateStr string
		var val float64
		if err := rows.Scan(&dateStr, &val); err != nil {
			rows.Close()
			return nil, err
		}
		date, err := time.ParseInLocation("2006-01-02", dateStr, time.UTC)
		if err != nil {
			rows.Close()
			return nil, err
		}
		points = append(points, point{date, val})
	}
	rows.Close()
	if err := rows.Err(); err != nil {
		return nil, err
	}

	var results []GrowthPoint
	if yoy {
		byPeriod := map[[3]int]float64{}
		for _, p := range points {
			byPeriod[[3]int{p.date.Year(), int(p.date.Month()), p.date.Day()}] = p.val
		}
		for _, cur := range points {
			prev, ok := byPeriod[[3]int{cur.date.Year() - 1, int(cur.date.Month()), cur.date.Day()}]
			if !ok || prev == 0 {
				continue
			}
			growth := (cur.val - prev) / math.Abs(prev) * 100.0
			if math.IsNaN(growth) || math.IsInf(growth, 0) {
				continue
			}
			results = append(results, GrowthPoint{Period: cur.date.Format("2006-01-02"), Value: cur.val, GrowthPct: growth})
		}
		if len(results) > periods {
			results = results[len(results)-periods:]
		}
		return results, nil
	}

	if len(points) >= 2 {
		first := points[0]
		last := points[len(points)-1]
		days := int(last.date.Sub(first.date).Hours() / 24)
		years := float64(days) / 365.25
		if years >= 1 && first.val > 0 && last.val > 0 {
			rate := (math.Pow(last.val/first.val, 1.0/years) - 1.0) * 100.0
			if !math.IsNaN(rate) && !math.IsInf(rate, 0) {
				results = append(results, GrowthPoint{Period: last.date.Format("2006-01-02"), Value: last.val, GrowthPct: rate})
			}
		}
	}
	if len(results) > periods {
		results = results[:periods]
	}
	return results, nil
}

// Ranking returns entities at a period ordered by value.
func (s *Service) Ranking(ctx context.Context, metricCode, period, direction string, limit int) ([]RankingRow, error) {
	limit = clamp(limit, 1, MaxRankingRows)
	order := "ASC"
	if strings.EqualFold(direction, "desc") {
		order = "DESC"
	}
	db, err := s.db()
	if err != nil {
		return nil, err
	}
	rows, err := db.QueryContext(ctx, `
		SELECT e.entity_code, e.entity_name, o.val
		FROM v_observations_all o
		JOIN dbe_entities e ON o.entity_id = e.entity_id
		WHERE o.metric_id = (SELECT metric_id FROM dbe_metrics WHERE metric_code = ?)
		  AND o.start_date = ?
		  AND e.is_active = 1
		  AND e.is_aggregate = 0
		  AND e.entity_name <> e.entity_code
		ORDER BY o.val `+order+`, e.entity_code, o.source_kind, o.end_date, o.id
		LIMIT ?`, metricCode, period, limit)
	if err != nil {
		return nil, err
	}
	defer rows.Close()
	var list []RankingRow
	rank := 1
	for rows.Next() {
		var r RankingRow
		if err := rows.Scan(&r.EntityCode, &r.EntityName, &r.Value); err != nil {
			return nil, err
		}
		r.Rank = rank
		r.Period = period
		rank++
		list = append(list, r)
	}
	return list, rows.Err()
}

const minimumCorrelationN = 3

// Correlation computes cross-sectional Pearson correlation at one period.
func (s *Service) Correlation(ctx context.Context, metricCode1, metricCode2, period string) ([]CorrelationResult, error) {
	db, err := s.db()
	if err != nil {
		return nil, err
	}
	rows, err := db.QueryContext(ctx, `
		WITH candidate AS (
			SELECT o.metric_id, o.entity_id, o.start_date, o.end_date, o.val,
			       ROW_NUMBER() OVER (
			           PARTITION BY o.metric_id, o.entity_id, o.start_date
			           ORDER BY o.end_date DESC, o.id DESC) AS rn
			FROM dbe_observations o
			WHERE o.start_date = ?
		),
		picked AS (
			SELECT c.metric_id, c.entity_id, c.val
			FROM candidate c
			WHERE c.rn = 1
		)
		SELECT p1.val, p2.val
		FROM picked p1
		JOIN picked p2 ON p2.entity_id = p1.entity_id
		JOIN dbe_metrics m1 ON m1.metric_id = p1.metric_id
		JOIN dbe_metrics m2 ON m2.metric_id = p2.metric_id
		JOIN dbe_entities e ON e.entity_id = p1.entity_id
		WHERE m1.metric_code = ?
		  AND m2.metric_code = ?
		  AND e.is_active = 1
		  AND e.is_aggregate = 0
		  AND e.entity_name <> e.entity_code;`, period, metricCode1, metricCode2)
	if err != nil {
		return nil, err
	}
	defer rows.Close()
	type pair struct{ x, y float64 }
	var pairs []pair
	for rows.Next() {
		var p pair
		if err := rows.Scan(&p.x, &p.y); err != nil {
			return nil, err
		}
		pairs = append(pairs, p)
	}
	if err := rows.Err(); err != nil {
		return nil, err
	}
	if len(pairs) == 0 {
		return nil, nil
	}
	if len(pairs) < minimumCorrelationN {
		return []CorrelationResult{{MetricCode1: metricCode1, MetricCode2: metricCode2, Period: period, N: len(pairs)}}, nil
	}
	var meanX, meanY float64
	for _, p := range pairs {
		meanX += p.x
		meanY += p.y
	}
	meanX /= float64(len(pairs))
	meanY /= float64(len(pairs))
	var sxx, syy, sxy float64
	for _, p := range pairs {
		dx, dy := p.x-meanX, p.y-meanY
		sxx += dx * dx
		syy += dy * dy
		sxy += dx * dy
	}
	if sxx <= 0 || syy <= 0 {
		return []CorrelationResult{{MetricCode1: metricCode1, MetricCode2: metricCode2, Period: period, N: len(pairs)}}, nil
	}
	r := sxy / math.Sqrt(sxx*syy)
	var correlation *float64
	if !math.IsNaN(r) && !math.IsInf(r, 0) {
		v := math.Max(-1, math.Min(1, r))
		correlation = &v
	}
	return []CorrelationResult{{MetricCode1: metricCode1, MetricCode2: metricCode2, Period: period, N: len(pairs), Correlation: correlation}}, nil
}

// Freshness returns latest period and lag per metric (raw observations only).
func (s *Service) Freshness(ctx context.Context) ([]FreshnessRecord, error) {
	db, err := s.db()
	if err != nil {
		return nil, err
	}
	rows, err := db.QueryContext(ctx, `
		SELECT m.metric_code, MAX(o.start_date) AS latest, COUNT(o.id) AS row_count
		FROM dbe_metrics m
		LEFT JOIN dbe_observations o ON m.metric_id = o.metric_id
		GROUP BY m.metric_code
		ORDER BY m.metric_code`)
	if err != nil {
		return nil, err
	}
	defer rows.Close()
	currentYear := time.Now().UTC().Year()
	var list []FreshnessRecord
	for rows.Next() {
		var rec FreshnessRecord
		var latest sql.NullString
		var count int64
		if err := rows.Scan(&rec.MetricCode, &latest, &count); err != nil {
			return nil, err
		}
		rec.RowCount = int(count)
		if latest.Valid {
			rec.LatestPeriod = &latest.String
			if len(latest.String) >= 4 {
				if year, err := strconv.Atoi(latest.String[:4]); err == nil {
					lag := currentYear - year
					rec.LagYears = &lag
				}
			}
		}
		list = append(list, rec)
	}
	return list, rows.Err()
}
