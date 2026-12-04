package pipeline

import (
	"log/slog"
	"math"
	"strconv"
	"strings"
	"time"

	"github.com/muhammadbadar1998/econdata/internal/config"
	"github.com/muhammadbadar1998/econdata/internal/entities"
	"github.com/muhammadbadar1998/econdata/internal/extract"
	"github.com/muhammadbadar1998/econdata/internal/store"
	"github.com/muhammadbadar1998/econdata/internal/transform"
)

// CreateMetricRecords converts the catalog into registry records.
func CreateMetricRecords(catalog *config.MetricsCatalog) []store.MetricRecord {
	records := make([]store.MetricRecord, 0, len(catalog.Codes))
	for _, code := range catalog.Codes {
		info := catalog.ByCode[code]
		name := info.MetricName
		if name == "" {
			name = code
		}
		aggregatable := strings.EqualFold(info.Aggregation, "sum") || strings.EqualFold(info.Aggregation, "mean")
		records = append(records, store.MetricRecord{
			MetricCode:        code,
			MetricName:        name,
			Category:          info.Category,
			Frequency:         info.Frequency,
			BaseUnit:          info.EffectiveBaseUnit(),
			UnitNormalization: info.UnitNormalization,
			Description:       info.Description,
			IsAggregatable:    aggregatable,
			AggregationMethod: info.Aggregation,
			Synonyms:          info.Synonyms,
			Provider:          info.Provider,
			Dataset:           info.Dataset,
			IndicatorCode:     info.IndicatorCode,
			DimensionKey:      info.DimensionKey,
			EntityScope:       info.EntityScope,
		})
	}
	return records
}

// TransformSeriesList transforms raw series into normalized observation records.
func TransformSeriesList(metricCode string, rawSeriesList []extract.RawSeries, catalog *config.MetricsCatalog, resolver *entities.Resolver, logger *slog.Logger) ([]store.ObservationRecord, int) {
	metric, _ := catalog.Get(metricCode)
	provider := metric.Provider
	baseUnit := metric.EffectiveBaseUnit()
	unitNormalization := metric.UnitNormalization
	startYear := catalog.Settings.DefaultStartYear
	endYear := catalog.Settings.DefaultEndYear
	if metric.StartYear != nil {
		startYear = *metric.StartYear
	}
	if metric.EndYear != nil {
		endYear = *metric.EndYear
	}
	entityType := metric.EntityType
	fixedEntityCode := metric.FixedEntityCode
	entityDimension := metric.EntityDimension
	extractedAt := time.Now().UTC()

	records := make([]store.ObservationRecord, 0)
	skipped := 0
	for _, series := range rawSeriesList {
		var entityCode, entityName string
		if fixedEntityCode != "" {
			entityCode = fixedEntityCode
			if resolver != nil {
				entityName = resolver.EntityName(entityCode)
			} else {
				entityName = entityCode
			}
		} else {
			entityKey := ""
			if entityDimension != "" {
				if value, ok := series.Dimensions[entityDimension]; ok && value != "" {
					entityKey = value
				}
			}
			if entityKey == "" {
				entityKey = pickDimension(series.Dimensions, "country", "ref_area", "weo-country-code", "LOCATION", "location")
			}
			if entityKey == "" {
				entityKey = "UNKNOWN"
			}
			providerCode := strings.ToUpper(entityKey)
			if resolver != nil {
				resolved := resolver.ResolveCode(provider, providerCode)
				if resolved == "" {
					if strings.EqualFold(entityType, "commodity") {
						continue
					}
					resolved = resolver.RegisterUnknown(provider, providerCode, series.SeriesName)
				}
				if resolved == "" {
					continue
				}
				entityCode = resolved
				entityName = resolver.EntityName(resolved)
			} else {
				entityCode = providerCode
				entityName = providerCode
			}
		}

		count := len(series.Periods)
		if len(series.Values) < count {
			count = len(series.Values)
		}
		if len(series.Periods) != len(series.Values) {
			diff := len(series.Periods) - len(series.Values)
			if diff < 0 {
				diff = -diff
			}
			skipped += diff
		}
		for i := 0; i < count; i++ {
			valueToken := series.Values[i]
			if valueToken == nil {
				continue
			}
			rawVal, err := strconv.ParseFloat(strings.TrimSpace(*valueToken), 64)
			if err != nil || math.IsNaN(rawVal) || math.IsInf(rawVal, 0) {
				skipped++
				continue
			}
			periodStr := ""
			if series.Periods[i] != nil {
				periodStr = strings.TrimSpace(*series.Periods[i])
			}
			period := transform.ParsePeriod(periodStr)
			if !period.Valid {
				skipped++
				continue
			}
			if period.Start.Year() < startYear || period.Start.Year() > endYear {
				continue
			}
			val, err := transform.Normalize(rawVal, unitNormalization)
			if err != nil {
				skipped++
				continue
			}
			if math.IsNaN(val) || math.IsInf(val, 0) {
				skipped++
				continue
			}
			raw := rawVal
			records = append(records, store.ObservationRecord{
				EntityCode:  entityCode,
				EntityName:  entityName,
				StartDate:   period.Start,
				EndDate:     period.End,
				Val:         val,
				RawVal:      &raw,
				Unit:        baseUnit,
				PeriodStr:   periodStr,
				ExtractedAt: extractedAt,
			})
		}
	}

	// Deduplicate on (entity_code, start_date) keeping the last value, preserving
	// first-seen order to match the .NET dictionary behaviour.
	index := map[string]int{}
	deduped := make([]store.ObservationRecord, 0, len(records))
	for _, record := range records {
		key := record.EntityCode + "\x00" + transform.FormatDate(record.StartDate)
		if pos, ok := index[key]; ok {
			deduped[pos] = record
			continue
		}
		index[key] = len(deduped)
		deduped = append(deduped, record)
	}
	if logger != nil && skipped > 0 {
		logger.Info("skipped non-finite/unparseable rows", "metric", metricCode, "skipped", skipped)
	}
	return deduped, skipped
}

func pickDimension(dimensions map[string]string, keys ...string) string {
	for _, key := range keys {
		if value, ok := dimensions[key]; ok && value != "" {
			return value
		}
	}
	return ""
}
