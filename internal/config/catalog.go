package config

import (
	"encoding/json"
	"fmt"
	"os"
	"strings"

	"github.com/muhammadbadar1998/econdata/internal/transform"
)

// Vocabulary holds the closed vocabularies validated at load time.
var (
	EntityTypeOrder  = []string{"country", "aggregate", "region", "custom", "commodity"}
	CategoryOrder    = []string{"historical", "forecast", "commodity", "inventory"}
	FrequencyOrder   = []string{"Annual", "Quarterly", "Monthly", "Weekly", "Daily"}
	ProviderOrder    = []string{"WB", "OECD", "IMF", "Eurostat", "FRED", "EIA"}
	AggregationOrder = []string{"none", "sum", "mean"}
	EntityTypes      = set(EntityTypeOrder)
	Categories       = set(CategoryOrder)
	Frequencies      = set(FrequencyOrder)
	Providers        = set(ProviderOrder)
	Aggregations     = set(AggregationOrder)
)

func set(values []string) map[string]struct{} {
	m := make(map[string]struct{}, len(values))
	for _, v := range values {
		m[v] = struct{}{}
	}
	return m
}

// PipelineSettings are the global pipeline defaults.
type PipelineSettings struct {
	DefaultStartYear int `json:"default_start_year"`
	DefaultEndYear   int `json:"default_end_year"`
}

// MetricDefinition is a single catalog metric.
type MetricDefinition struct {
	MetricCode        string              `json:"metric_code"`
	MetricName        string              `json:"metric_name"`
	Category          string              `json:"category"`
	Provider          string              `json:"provider"`
	Dataset           string              `json:"dataset"`
	IndicatorCode     string              `json:"indicator_code"`
	Unit              string              `json:"unit"`
	Frequency         string              `json:"frequency"`
	Description       string              `json:"description"`
	StartYear         *int                `json:"start_year"`
	EndYear           *int                `json:"end_year"`
	Synonyms          []string            `json:"synonyms"`
	BaseUnit          string              `json:"base_unit"`
	UnitNormalization string              `json:"unit_normalization"`
	DimensionKey      string              `json:"dimension_key"`
	EntityScope       string              `json:"entity_scope"`
	Aggregation       string              `json:"aggregation"`
	EntityDimension   string              `json:"entity_dimension"`
	FixedEntityCode   string              `json:"fixed_entity_code"`
	EntityType        string              `json:"entity_type"`
	DimensionFilters  map[string][]string `json:"dimension_filters"`
}

// EffectiveBaseUnit falls back to the display unit when base_unit is unset.
func (m MetricDefinition) EffectiveBaseUnit() string {
	if m.BaseUnit == "" {
		return m.Unit
	}
	return m.BaseUnit
}

// MetricsCatalog is the loaded catalog keyed by metric code.
type MetricsCatalog struct {
	Settings PipelineSettings
	ByCode   map[string]MetricDefinition
	Codes    []string
}

// Get returns a metric definition by code.
func (c *MetricsCatalog) Get(code string) (MetricDefinition, bool) {
	m, ok := c.ByCode[code]
	return m, ok
}

type metricsConfigFile struct {
	PipelineSettings PipelineSettings   `json:"pipeline_settings"`
	Metrics          []MetricDefinition `json:"metrics"`
}

// LoadMetricsCatalog reads and validates config/metrics.json.
func LoadMetricsCatalog(path string) (*MetricsCatalog, error) {
	if path == "" {
		return nil, fmt.Errorf("metrics config path is required")
	}
	data, err := os.ReadFile(path)
	if err != nil {
		return nil, fmt.Errorf("Metrics config not found: %s", path)
	}
	var file metricsConfigFile
	if err := json.Unmarshal(data, &file); err != nil {
		return nil, fmt.Errorf("Metrics config is empty or invalid: %s: %w", path, err)
	}
	if len(file.Metrics) == 0 {
		return nil, fmt.Errorf("Metrics config is empty or invalid: %s", path)
	}
	applyMetricDefaults(&file)
	applyPipelineDefaults(&file.PipelineSettings)
	if err := validateMetrics(file.Metrics); err != nil {
		return nil, err
	}
	byCode := make(map[string]MetricDefinition, len(file.Metrics))
	codes := make([]string, 0, len(file.Metrics))
	for _, m := range file.Metrics {
		byCode[m.MetricCode] = m
		codes = append(codes, m.MetricCode)
	}
	return &MetricsCatalog{Settings: file.PipelineSettings, ByCode: byCode, Codes: codes}, nil
}

func applyMetricDefaults(file *metricsConfigFile) {
	for i := range file.Metrics {
		m := &file.Metrics[i]
		if m.Category == "" {
			m.Category = "historical"
		}
		if m.Provider == "" {
			m.Provider = "WB"
		}
		if m.Dataset == "" {
			m.Dataset = "WDI"
		}
		if m.Frequency == "" {
			m.Frequency = "Annual"
		}
		if m.DimensionKey == "" {
			m.DimensionKey = "country"
		}
		if m.EntityScope == "" {
			m.EntityScope = "country"
		}
		if m.Aggregation == "" {
			m.Aggregation = "none"
		}
		if m.EntityType == "" {
			m.EntityType = "country"
		}
		if m.DimensionFilters == nil {
			m.DimensionFilters = map[string][]string{}
		}
		if m.Synonyms == nil {
			m.Synonyms = []string{}
		}
	}
}

func applyPipelineDefaults(s *PipelineSettings) {
	if s.DefaultStartYear == 0 {
		s.DefaultStartYear = 1960
	}
	if s.DefaultEndYear == 0 {
		s.DefaultEndYear = 2060
	}
}

func validateMetrics(metrics []MetricDefinition) error {
	seen := make(map[string]struct{}, len(metrics))
	for _, m := range metrics {
		if strings.TrimSpace(m.MetricCode) == "" {
			return fmt.Errorf("Metric entry has an empty metric_code.")
		}
		if _, dup := seen[m.MetricCode]; dup {
			return fmt.Errorf("Duplicate metric_code '%s'.", m.MetricCode)
		}
		seen[m.MetricCode] = struct{}{}
		if err := require(m, m.MetricName, "metric_name"); err != nil {
			return err
		}
		if err := require(m, m.Provider, "provider"); err != nil {
			return err
		}
		if err := require(m, m.Dataset, "dataset"); err != nil {
			return err
		}
		if err := require(m, m.IndicatorCode, "indicator_code"); err != nil {
			return err
		}
		if err := require(m, m.Unit, "unit"); err != nil {
			return err
		}
		if _, ok := Providers[m.Provider]; !ok {
			return fmt.Errorf("Metric '%s' has invalid provider '%s'. Expected one of: %s.", m.MetricCode, m.Provider, joinKeys(ProviderOrder))
		}
		if _, ok := Categories[m.Category]; !ok {
			return fmt.Errorf("Metric '%s' has invalid category '%s'. Expected one of: %s.", m.MetricCode, m.Category, joinKeys(CategoryOrder))
		}
		if _, ok := Frequencies[m.Frequency]; !ok {
			return fmt.Errorf("Metric '%s' has invalid frequency '%s'. Expected one of: %s.", m.MetricCode, m.Frequency, joinKeys(FrequencyOrder))
		}
		if m.EntityType != "country" && m.EntityType != "commodity" {
			return fmt.Errorf("Metric '%s' has invalid entity_type '%s' (expected country or commodity).", m.MetricCode, m.EntityType)
		}
		if _, ok := Aggregations[m.Aggregation]; !ok {
			return fmt.Errorf("Metric '%s' has invalid aggregation '%s'. Expected one of: %s.", m.MetricCode, m.Aggregation, joinKeys(AggregationOrder))
		}
		hasFixed := strings.TrimSpace(m.FixedEntityCode) != ""
		hasDim := strings.TrimSpace(m.EntityDimension) != ""
		if hasFixed && hasDim {
			return fmt.Errorf("Metric '%s' sets both fixed_entity_code and entity_dimension.", m.MetricCode)
		}
		if len(m.DimensionFilters) > 0 && (m.Provider == "FRED" || m.Provider == "EIA") {
			return fmt.Errorf("Metric '%s' declares dimension_filters for provider '%s', which fetches by series id.", m.MetricCode, m.Provider)
		}
		if strings.TrimSpace(m.UnitNormalization) != "" {
			if _, err := transform.Normalize(1, m.UnitNormalization); err != nil {
				return fmt.Errorf("Metric '%s' has invalid unit_normalization '%s': %s", m.MetricCode, m.UnitNormalization, err)
			}
		}
	}
	return nil
}

func require(m MetricDefinition, value, field string) error {
	if strings.TrimSpace(value) == "" {
		return fmt.Errorf("Metric '%s' is missing required field '%s'.", m.MetricCode, field)
	}
	return nil
}

func joinKeys(values []string) string {
	return strings.Join(values, ", ")
}
