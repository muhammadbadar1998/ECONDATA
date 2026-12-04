package catalog

import (
	"context"
	"sort"
	"strconv"
	"time"

	"github.com/muhammadbadar1998/econdata/internal/store"
)

// CoveragePoint is one recent year/value pair.
type CoveragePoint struct {
	Year  int
	Value float64
}

// CoverageRow summarizes one entity/metric series.
type CoverageRow struct {
	EntityCode   string
	EntityName   string
	MetricCode   string
	MetricName   string
	Frequency    string
	BaseUnit     string
	ObsCount     int
	MinYear      int
	MaxYear      int
	LatestVal    float64
	LatestYear   int
	MinVal       float64
	MinValYear   int
	MaxVal       float64
	MaxValYear   int
	RecentPoints []CoveragePoint
}

const coverageSQL = `
	SELECT
		e.entity_code, e.entity_name, m.metric_code, m.metric_name,
		m.frequency, m.base_unit, o.start_date, o.val
	FROM dbe_observations o
	JOIN dbe_entities e ON e.entity_id = o.entity_id
	JOIN dbe_metrics m ON m.metric_id = o.metric_id
	WHERE e.is_active = 1 AND o.val IS NOT NULL
	ORDER BY e.entity_code, m.metric_code, o.start_date DESC, o.val DESC`

// CoverageReader streams the entity/metric coverage summaries.
type CoverageReader struct {
	Factory *store.Factory
}

// NewCoverageReader constructs a coverage reader.
func NewCoverageReader(factory *store.Factory) *CoverageReader {
	return &CoverageReader{Factory: factory}
}

type coverageKey struct {
	entityCode, entityName, metricCode, metricName, frequency, baseUnit string
}

type coveragePoint struct {
	date  time.Time
	year  int
	value float64
}

// Read returns one summary per entity/metric, ordered by entity then metric.
func (r *CoverageReader) Read(recentPoints int) ([]CoverageRow, error) {
	if recentPoints < 1 {
		recentPoints = 1
	}
	db, err := r.Factory.Open()
	if err != nil {
		return nil, err
	}
	rows, err := db.QueryContext(context.Background(), coverageSQL)
	if err != nil {
		return nil, err
	}
	defer rows.Close()

	result := make([]CoverageRow, 0)
	var current *coverageKey
	var series []coveragePoint

	flush := func() {
		if current != nil {
			result = append(result, summarize(*current, series, recentPoints))
		}
	}

	for rows.Next() {
		var startDate string
		var value float64
		key := coverageKey{}
		if err := rows.Scan(&key.entityCode, &key.entityName, &key.metricCode, &key.metricName, &key.frequency, &key.baseUnit, &startDate, &value); err != nil {
			return nil, err
		}
		if current != nil && (current.entityCode != key.entityCode || current.metricCode != key.metricCode) {
			flush()
			series = series[:0]
		}
		copied := key
		current = &copied
		series = append(series, parseCoveragePoint(startDate, value))
	}
	if err := rows.Err(); err != nil {
		return nil, err
	}
	flush()

	sort.SliceStable(result, func(i, j int) bool {
		if result[i].EntityCode != result[j].EntityCode {
			return result[i].EntityCode < result[j].EntityCode
		}
		return result[i].MetricCode < result[j].MetricCode
	})
	return result, nil
}

func parseCoveragePoint(startDate string, value float64) coveragePoint {
	date, err := time.ParseInLocation("2006-01-02", startDate, time.UTC)
	if err != nil {
		year := 0
		if len(startDate) >= 4 {
			year, _ = strconv.Atoi(startDate[:4])
		}
		date = time.Date(year, 1, 1, 0, 0, 0, 0, time.UTC)
	}
	return coveragePoint{date: date, year: date.Year(), value: value}
}

func summarize(key coverageKey, series []coveragePoint, recentPoints int) CoverageRow {
	latest := series[0]
	minimum := series[0]
	maximum := series[0]
	minYear := series[0].year
	maxYear := series[0].year
	for _, point := range series[1:] {
		if point.value < minimum.value || (point.value == minimum.value && point.year > minimum.year) {
			minimum = point
		}
		if point.value > maximum.value || (point.value == maximum.value && point.year > maximum.year) {
			maximum = point
		}
		if point.year < minYear {
			minYear = point.year
		}
		if point.year > maxYear {
			maxYear = point.year
		}
	}
	recent := make([]CoveragePoint, 0, recentPoints)
	for i := 0; i < len(series) && i < recentPoints; i++ {
		recent = append(recent, CoveragePoint{Year: series[i].year, Value: series[i].value})
	}
	return CoverageRow{
		EntityCode: key.entityCode, EntityName: key.entityName,
		MetricCode: key.metricCode, MetricName: key.metricName,
		Frequency: key.frequency, BaseUnit: key.baseUnit,
		ObsCount: len(series), MinYear: minYear, MaxYear: maxYear,
		LatestVal: latest.value, LatestYear: latest.year,
		MinVal: minimum.value, MinValYear: minimum.year,
		MaxVal: maximum.value, MaxValYear: maximum.year,
		RecentPoints: recent,
	}
}
