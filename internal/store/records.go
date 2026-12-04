package store

import "time"

// MetricRecord is a metric registry record built from the catalog.
type MetricRecord struct {
	MetricCode        string
	MetricName        string
	Category          string
	Frequency         string
	BaseUnit          string
	UnitNormalization string
	Description       string
	IsAggregatable    bool
	AggregationMethod string
	Synonyms          []string
	Provider          string
	Dataset           string
	IndicatorCode     string
	DimensionKey      string
	EntityScope       string
}

// ObservationRecord is a normalized long-format observation.
type ObservationRecord struct {
	EntityCode  string
	EntityName  string
	StartDate   time.Time
	EndDate     time.Time
	Val         float64
	RawVal      *float64
	Unit        string
	PeriodStr   string
	ExtractedAt time.Time
}

func boolInt(v bool) int {
	if v {
		return 1
	}
	return 0
}
