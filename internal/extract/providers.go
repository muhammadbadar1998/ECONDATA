package extract

import (
	"context"
	"encoding/json"
	"fmt"
	"log/slog"
	"net/http"
	"net/url"
	"strings"

	"github.com/muhammadbadar1998/econdata/internal/config"
)

// DBnomicsExtractor fetches series from the DBnomics REST API with paging.
type DBnomicsExtractor struct {
	BaseURL string
	Logger  *slog.Logger
	Fetcher *Fetcher
}

// NewDBnomicsExtractor constructs a DBnomics source.
func NewDBnomicsExtractor(client *http.Client, baseURL string, logger *slog.Logger) *DBnomicsExtractor {
	return &DBnomicsExtractor{BaseURL: strings.TrimRight(baseURL, "/"), Logger: logger, Fetcher: NewFetcher(client, logger)}
}

// FetchMetricSeries fetches all pages of raw series for a metric.
func (e *DBnomicsExtractor) FetchMetricSeries(ctx context.Context, metricCode string, catalog *config.MetricsCatalog, limit int) ([]RawSeries, error) {
	metric, ok := catalog.Get(metricCode)
	if !ok {
		return nil, fmt.Errorf("Unknown metric code: '%s'.", metricCode)
	}
	url := fmt.Sprintf("%s/series/%s/%s", e.BaseURL, metric.Provider, metric.Dataset)
	dimensions := buildDimensionsFilter(metric)
	var all []RawSeries
	offset := 0
	for {
		query := fmt.Sprintf("dimensions=%s&observations=1&limit=%d&offset=%d", urlEncode(dimensions), limit, offset)
		root, err := e.Fetcher.GetJSON(ctx, url+"?"+query)
		if err != nil {
			return nil, err
		}
		page, numFound := parseDBnomicsPage(root)
		all = append(all, page...)
		lastPage := false
		if numFound > 0 {
			lastPage = len(all) >= numFound
		} else {
			lastPage = len(page) < limit
		}
		if len(page) == 0 || lastPage {
			break
		}
		offset += len(page)
	}
	return all, nil
}

func buildDimensionsFilter(metric config.MetricDefinition) string {
	if len(metric.DimensionFilters) > 0 {
		data, _ := json.Marshal(metric.DimensionFilters)
		return string(data)
	}
	key := "indicator"
	if metric.Provider == "IMF" && metric.Dataset == "WEO" {
		key = "weo-subject-code"
	} else if metric.Provider == "OECD" {
		key = "INDICATOR"
	}
	data, _ := json.Marshal(map[string][]string{key: {metric.IndicatorCode}})
	return string(data)
}

func urlEncode(value string) string {
	return url.QueryEscape(value)
}

func parseDBnomicsPage(root any) ([]RawSeries, int) {
	object, ok := root.(map[string]any)
	if !ok {
		return nil, 0
	}
	seriesNode, ok := object["series"].(map[string]any)
	if !ok {
		return nil, 0
	}
	numFound := 0
	if found, ok := seriesNode["num_found"].(json.Number); ok {
		if n, err := found.Int64(); err == nil {
			numFound = int(n)
		}
	}
	docs, ok := seriesNode["docs"].([]any)
	if !ok {
		return nil, numFound
	}
	page := make([]RawSeries, 0, len(docs))
	for _, doc := range docs {
		record, ok := doc.(map[string]any)
		if !ok {
			continue
		}
		dimensions := map[string]string{}
		if dims, ok := record["dimensions"].(map[string]any); ok {
			for name, value := range dims {
				dimensions[name] = stringValue(value)
			}
		}
		var seriesName *string
		if name, ok := record["series_name"].(string); ok {
			seriesName = &name
		}
		page = append(page, RawSeries{
			Dimensions: dimensions,
			Periods:    scalarArray(record, "period"),
			Values:     scalarArray(record, "value"),
			SeriesName: seriesName,
		})
	}
	return page, numFound
}

// FredExtractor fetches a FRED series by id; a missing key skips the metric.
type FredExtractor struct {
	BaseURL string
	APIKey  string
	Logger  *slog.Logger
	Fetcher *Fetcher
}

// NewFredExtractor constructs a FRED source.
func NewFredExtractor(client *http.Client, apiKey, baseURL string, logger *slog.Logger) *FredExtractor {
	return &FredExtractor{BaseURL: strings.TrimRight(baseURL, "/"), APIKey: apiKey, Logger: logger, Fetcher: NewFetcher(client, logger)}
}

// FetchMetricSeries fetches FRED observations.
func (e *FredExtractor) FetchMetricSeries(ctx context.Context, metricCode string, catalog *config.MetricsCatalog, limit int) ([]RawSeries, error) {
	metric, ok := catalog.Get(metricCode)
	if !ok {
		return nil, fmt.Errorf("Unknown metric code: '%s'.", metricCode)
	}
	if strings.TrimSpace(e.APIKey) == "" {
		e.Logger.Warn("FRED_API_KEY is not set; skipping metric", "metric", metricCode)
		return nil, nil
	}
	requestURI := fmt.Sprintf("%s/series/observations?series_id=%s&api_key=%s&file_type=json",
		e.BaseURL, urlEncode(metric.IndicatorCode), urlEncode(e.APIKey))
	root, err := e.Fetcher.GetJSON(ctx, requestURI)
	if err != nil {
		return nil, err
	}
	return parseFred(root, metric.IndicatorCode), nil
}

func parseFred(root any, seriesName string) []RawSeries {
	object, ok := root.(map[string]any)
	if !ok {
		return nil
	}
	observations, ok := object["observations"].([]any)
	if !ok {
		return nil
	}
	periods := make([]*string, 0, len(observations))
	values := make([]*string, 0, len(observations))
	for _, item := range observations {
		observation, ok := item.(map[string]any)
		if !ok {
			continue
		}
		if date, ok := observation["date"].(string); ok {
			periods = append(periods, &date)
		} else {
			periods = append(periods, nil)
		}
		token := ""
		if value, ok := observation["value"]; ok {
			switch v := value.(type) {
			case string:
				token = v
			case json.Number:
				token = v.String()
			}
		}
		if token == "." {
			values = append(values, nil)
		} else if token != "" {
			values = append(values, &token)
		} else {
			values = append(values, nil)
		}
	}
	name := seriesName
	return []RawSeries{{Dimensions: map[string]string{}, Periods: periods, Values: values, SeriesName: &name}}
}

// EiaExtractor fetches an EIA v2 series by id; a missing key skips the metric.
type EiaExtractor struct {
	BaseURL string
	APIKey  string
	Logger  *slog.Logger
	Fetcher *Fetcher
}

// NewEiaExtractor constructs an EIA source.
func NewEiaExtractor(client *http.Client, apiKey, baseURL string, logger *slog.Logger) *EiaExtractor {
	return &EiaExtractor{BaseURL: strings.TrimRight(baseURL, "/"), APIKey: apiKey, Logger: logger, Fetcher: NewFetcher(client, logger)}
}

// FetchMetricSeries fetches EIA observations.
func (e *EiaExtractor) FetchMetricSeries(ctx context.Context, metricCode string, catalog *config.MetricsCatalog, limit int) ([]RawSeries, error) {
	metric, ok := catalog.Get(metricCode)
	if !ok {
		return nil, fmt.Errorf("Unknown metric code: '%s'.", metricCode)
	}
	if strings.TrimSpace(e.APIKey) == "" {
		e.Logger.Warn("EIA_API_KEY is not set; skipping metric", "metric", metricCode)
		return nil, nil
	}
	requestURI := fmt.Sprintf("%s/seriesid/%s?api_key=%s", e.BaseURL, urlEncode(metric.IndicatorCode), urlEncode(e.APIKey))
	root, err := e.Fetcher.GetJSON(ctx, requestURI)
	if err != nil {
		return nil, err
	}
	return parseEia(root, metric.IndicatorCode), nil
}

func parseEia(root any, seriesName string) []RawSeries {
	object, ok := root.(map[string]any)
	if !ok {
		return nil
	}
	response, ok := object["response"].(map[string]any)
	if !ok {
		return nil
	}
	data, ok := response["data"].([]any)
	if !ok {
		return nil
	}
	periods := make([]*string, 0, len(data))
	values := make([]*string, 0, len(data))
	for _, item := range data {
		observation, ok := item.(map[string]any)
		if !ok {
			continue
		}
		if period, ok := observation["period"].(string); ok {
			periods = append(periods, &period)
		} else {
			periods = append(periods, nil)
		}
		if value, ok := observation["value"]; ok {
			switch v := value.(type) {
			case string:
				values = append(values, &v)
			case json.Number:
				s := v.String()
				values = append(values, &s)
			default:
				values = append(values, nil)
			}
		} else {
			values = append(values, nil)
		}
	}
	name := seriesName
	return []RawSeries{{Dimensions: map[string]string{}, Periods: periods, Values: values, SeriesName: &name}}
}

// CompositeSeriesSource routes a metric to FRED, EIA, or DBnomics.
type CompositeSeriesSource struct {
	DBnomics *DBnomicsExtractor
	Fred     *FredExtractor
	Eia      *EiaExtractor
}

// FetchMetricSeries routes the request by provider.
func (c *CompositeSeriesSource) FetchMetricSeries(ctx context.Context, metricCode string, catalog *config.MetricsCatalog, limit int) ([]RawSeries, error) {
	metric, ok := catalog.Get(metricCode)
	if !ok {
		return nil, fmt.Errorf("Unknown metric code: '%s'.", metricCode)
	}
	switch metric.Provider {
	case "FRED":
		return c.Fred.FetchMetricSeries(ctx, metricCode, catalog, limit)
	case "EIA":
		return c.Eia.FetchMetricSeries(ctx, metricCode, catalog, limit)
	default:
		return c.DBnomics.FetchMetricSeries(ctx, metricCode, catalog, limit)
	}
}
