package lake

import (
	"context"
	"encoding/json"
	"fmt"
	"log/slog"
	"os"
	"path/filepath"
	"sort"
	"strings"
	"time"

	"github.com/muhammadbadar1998/econdata/internal/config"
	"github.com/muhammadbadar1998/econdata/internal/extract"
	"github.com/muhammadbadar1998/econdata/internal/paths"
	"github.com/parquet-go/parquet-go"
)

type bronzeRow struct {
	MetricCode     string  `parquet:"metric_code"`
	Provider       string  `parquet:"provider"`
	Dataset        string  `parquet:"dataset"`
	IndicatorCode  string  `parquet:"indicator_code"`
	SeriesName     *string `parquet:"series_name,optional"`
	DimensionsJSON string  `parquet:"dimensions_json"`
	PeriodsJSON    string  `parquet:"periods_json"`
	ValuesJSON     string  `parquet:"values_json"`
	RunID          string  `parquet:"run_id"`
	FetchedAt      string  `parquet:"fetched_at"`
}

// BronzeTier writes append-only raw provider payloads as Parquet.
type BronzeTier struct {
	Paths  paths.LakePaths
	Logger *slog.Logger
}

// NewBronzeTier constructs a bronze tier.
func NewBronzeTier(p paths.LakePaths, logger *slog.Logger) *BronzeTier {
	return &BronzeTier{Paths: p, Logger: logger}
}

// Append writes one bronze file for a metric run.
func (b *BronzeTier) Append(ctx context.Context, metricCode string, series []extract.RawSeries, catalog *config.MetricsCatalog, runID string) (string, error) {
	metric, _ := catalog.Get(metricCode)
	provider := metric.Provider
	if provider == "" {
		provider = "UNKNOWN"
	}
	dataset := metric.Dataset
	if dataset == "" {
		dataset = "UNKNOWN"
	}
	indicator := metric.IndicatorCode
	if indicator == "" {
		indicator = metricCode
	}
	path := b.Paths.BronzeFile(provider, dataset, metricCode, runID)
	if err := os.MkdirAll(filepath.Dir(path), 0o755); err != nil {
		return "", err
	}
	fetchedAt := time.Now().UTC().Format("2006-01-02T15:04:05.000Z")
	rows := make([]bronzeRow, 0, len(series))
	for _, s := range series {
		dims, _ := json.Marshal(s.Dimensions)
		periods, _ := json.Marshal(s.Periods)
		values, _ := json.Marshal(s.Values)
		rows = append(rows, bronzeRow{
			MetricCode:     metricCode,
			Provider:       provider,
			Dataset:        dataset,
			IndicatorCode:  indicator,
			SeriesName:     s.SeriesName,
			DimensionsJSON: string(dims),
			PeriodsJSON:    string(periods),
			ValuesJSON:     string(values),
			RunID:          runID,
			FetchedAt:      fetchedAt,
		})
	}
	if err := writeRows(path, rows); err != nil {
		return "", err
	}
	return path, nil
}

// Read reads bronze back for every run of a metric, oldest first.
func (b *BronzeTier) Read(metricCode string) ([]extract.RawSeries, error) {
	files := b.BronzeFiles(metricCode)
	sort.Strings(files)
	var result []extract.RawSeries
	for _, file := range files {
		rows, err := readRows[bronzeRow](file)
		if err != nil {
			return nil, err
		}
		for _, row := range rows {
			var dimensions map[string]string
			_ = json.Unmarshal([]byte(row.DimensionsJSON), &dimensions)
			var periods []*string
			_ = json.Unmarshal([]byte(row.PeriodsJSON), &periods)
			var values []*string
			_ = json.Unmarshal([]byte(row.ValuesJSON), &values)
			result = append(result, extract.RawSeries{Dimensions: dimensions, Periods: periods, Values: values, SeriesName: row.SeriesName})
		}
	}
	return result, nil
}

// BronzeFiles returns all bronze files for a metric.
func (b *BronzeTier) BronzeFiles(metricCode string) []string {
	var files []string
	_ = filepath.WalkDir(b.Paths.BronzeDir, func(path string, d os.DirEntry, err error) error {
		if err != nil || d.IsDir() {
			return nil
		}
		if strings.HasSuffix(path, ".parquet") && filepath.Base(filepath.Dir(path)) == metricCode {
			files = append(files, path)
		}
		return nil
	})
	return files
}

// BronzeMetrics returns distinct metric codes with bronze files.
func (b *BronzeTier) BronzeMetrics() []string {
	seen := map[string]struct{}{}
	_ = filepath.WalkDir(b.Paths.BronzeDir, func(path string, d os.DirEntry, err error) error {
		if err != nil || d.IsDir() {
			return nil
		}
		if strings.HasSuffix(path, ".parquet") {
			seen[filepath.Base(filepath.Dir(path))] = struct{}{}
		}
		return nil
	})
	metrics := make([]string, 0, len(seen))
	for metric := range seen {
		metrics = append(metrics, metric)
	}
	sort.Strings(metrics)
	return metrics
}

// RowCount returns the total row count for a metric.
func (b *BronzeTier) RowCount(metricCode string) int64 {
	var total int64
	for _, file := range b.BronzeFiles(metricCode) {
		if n, err := parquetRows(file); err == nil {
			total += n
		}
	}
	return total
}

// RowCounts returns row counts per bronze metric.
func (b *BronzeTier) RowCounts() map[string]int64 {
	counts := map[string]int64{}
	for _, metric := range b.BronzeMetrics() {
		counts[metric] = b.RowCount(metric)
	}
	return counts
}

func writeRows[T any](path string, rows []T) error {
	tempPath := path + ".tmp-" + fmt.Sprint(time.Now().UnixNano())
	f, err := os.Create(tempPath)
	if err != nil {
		return err
	}
	writer := parquet.NewGenericWriter[T](f)
	if _, err := writer.Write(rows); err != nil {
		writer.Close()
		f.Close()
		os.Remove(tempPath)
		return err
	}
	if err := writer.Close(); err != nil {
		f.Close()
		os.Remove(tempPath)
		return err
	}
	if err := f.Close(); err != nil {
		os.Remove(tempPath)
		return err
	}
	return os.Rename(tempPath, path)
}

func readRows[T any](path string) ([]T, error) {
	f, err := os.Open(path)
	if err != nil {
		return nil, err
	}
	defer f.Close()
	reader := parquet.NewGenericReader[T](f)
	defer reader.Close()
	rows := make([]T, 0, reader.NumRows())
	buffer := make([]T, 128)
	for {
		n, err := reader.Read(buffer)
		rows = append(rows, buffer[:n]...)
		if err != nil {
			break
		}
		if n == 0 {
			break
		}
	}
	return rows, nil
}

func parquetRows(path string) (int64, error) {
	f, err := os.Open(path)
	if err != nil {
		return 0, err
	}
	defer f.Close()
	info, err := f.Stat()
	if err != nil {
		return 0, err
	}
	pf, err := parquet.OpenFile(f, info.Size())
	if err != nil {
		return 0, err
	}
	return pf.NumRows(), nil
}
