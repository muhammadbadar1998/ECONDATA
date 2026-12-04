package lake

import (
	"encoding/json"
	"log/slog"
	"os"
	"path/filepath"
	"sort"
	"strings"
	"time"

	"github.com/muhammadbadar1998/econdata/internal/paths"
	"github.com/muhammadbadar1998/econdata/internal/store"
	"github.com/muhammadbadar1998/econdata/internal/transform"
)

type silverRow struct {
	MetricCode  string   `parquet:"metric_code"`
	EntityCode  string   `parquet:"entity_code"`
	EntityName  string   `parquet:"entity_name"`
	StartDate   string   `parquet:"start_date"`
	EndDate     string   `parquet:"end_date"`
	Val         float64  `parquet:"val"`
	RawVal      *float64 `parquet:"raw_val,optional"`
	Unit        *string  `parquet:"unit,optional"`
	PeriodStr   *string  `parquet:"period_str,optional"`
	ExtractedAt string   `parquet:"extracted_at"`
}

// SilverTier writes typed, deduped observations as one Parquet file per metric.
type SilverTier struct {
	Paths  paths.LakePaths
	Logger *slog.Logger
}

// NewSilverTier constructs a silver tier.
func NewSilverTier(p paths.LakePaths, logger *slog.Logger) *SilverTier {
	return &SilverTier{Paths: p, Logger: logger}
}

// Write overwrites the metric partition with the given observations.
func (s *SilverTier) Write(metricCode string, observations []store.ObservationRecord) (int, error) {
	path := s.Paths.SilverFile(metricCode)
	if err := os.MkdirAll(filepath.Dir(path), 0o755); err != nil {
		return 0, err
	}
	rows := make([]silverRow, 0, len(observations))
	for _, o := range observations {
		var unit *string
		if o.Unit != "" {
			v := o.Unit
			unit = &v
		}
		var period *string
		if o.PeriodStr != "" {
			v := o.PeriodStr
			period = &v
		}
		rows = append(rows, silverRow{
			MetricCode:  metricCode,
			EntityCode:  o.EntityCode,
			EntityName:  o.EntityName,
			StartDate:   transform.FormatDate(o.StartDate),
			EndDate:     transform.FormatDate(o.EndDate),
			Val:         o.Val,
			RawVal:      o.RawVal,
			Unit:        unit,
			PeriodStr:   period,
			ExtractedAt: transform.FormatTimestamp(o.ExtractedAt),
		})
	}
	if err := writeRows(path, rows); err != nil {
		return 0, err
	}
	info, err := os.Stat(path)
	if err != nil {
		return 0, err
	}
	sidecar := map[string]any{
		"rows":      len(rows),
		"Bytes":     info.Size(),
		"WrittenAt": transform.FormatTimestamp(time.Now().UTC()),
	}
	data, _ := json.Marshal(sidecar)
	if err := os.WriteFile(s.SidecarFile(metricCode), data, 0o644); err != nil {
		return 0, err
	}
	return len(rows), nil
}

// HasPartition reports whether the metric partition exists.
func (s *SilverTier) HasPartition(metricCode string) bool {
	_, err := os.Stat(s.Paths.SilverFile(metricCode))
	return err == nil
}

// Read reads a metric partition back.
func (s *SilverTier) Read(metricCode string) ([]store.ObservationRecord, error) {
	path := s.Paths.SilverFile(metricCode)
	if _, err := os.Stat(path); err != nil {
		return nil, nil
	}
	rows, err := readRows[silverRow](path)
	if err != nil {
		return nil, err
	}
	result := make([]store.ObservationRecord, 0, len(rows))
	for _, row := range rows {
		start, err := transform.ParseDate(row.StartDate)
		if err != nil {
			return nil, err
		}
		end, err := transform.ParseDate(row.EndDate)
		if err != nil {
			return nil, err
		}
		unit := ""
		if row.Unit != nil {
			unit = *row.Unit
		}
		period := ""
		if row.PeriodStr != nil {
			period = *row.PeriodStr
		}
		extracted, _ := time.Parse("2006-01-02T15:04:05.000Z", row.ExtractedAt)
		result = append(result, store.ObservationRecord{
			EntityCode: row.EntityCode, EntityName: row.EntityName,
			StartDate: start, EndDate: end, Val: row.Val, RawVal: row.RawVal,
			Unit: unit, PeriodStr: period, ExtractedAt: extracted,
		})
	}
	return result, nil
}

// Partitions lists silver partition names.
func (s *SilverTier) Partitions() []string {
	entries, err := os.ReadDir(s.Paths.SilverDir)
	if err != nil {
		return nil
	}
	partitions := make([]string, 0)
	for _, e := range entries {
		if !e.IsDir() && strings.HasSuffix(e.Name(), ".parquet") {
			partitions = append(partitions, strings.TrimSuffix(e.Name(), ".parquet"))
		}
	}
	sort.Strings(partitions)
	return partitions
}

// SidecarFile returns the row-count sidecar path for a metric.
func (s *SilverTier) SidecarFile(metricCode string) string {
	path := s.Paths.SilverFile(metricCode)
	return strings.TrimSuffix(path, ".parquet") + ".count"
}

// RowCounts returns row counts per silver partition, using fresh sidecars.
func (s *SilverTier) RowCounts() map[string]int64 {
	counts := map[string]int64{}
	for _, metric := range s.Partitions() {
		parquetPath := s.Paths.SilverFile(metric)
		sidecar := s.SidecarFile(metric)
		if rows, ok := readFreshSidecar(sidecar, parquetPath); ok {
			counts[metric] = rows
			continue
		}
		if rows, err := parquetRows(parquetPath); err == nil {
			counts[metric] = rows
		}
	}
	return counts
}

func readFreshSidecar(sidecar, parquetPath string) (int64, bool) {
	sideInfo, err := os.Stat(sidecar)
	if err != nil {
		return 0, false
	}
	parquetInfo, err := os.Stat(parquetPath)
	if err != nil || sideInfo.ModTime().Before(parquetInfo.ModTime()) {
		return 0, false
	}
	data, err := os.ReadFile(sidecar)
	if err != nil {
		return 0, false
	}
	var payload struct {
		Rows int64 `json:"rows"`
	}
	if err := json.Unmarshal(data, &payload); err != nil {
		return 0, false
	}
	return payload.Rows, true
}
