package analytics

import (
	"encoding/json"
	"os"
	"path/filepath"
	"sort"
	"strconv"
	"strings"
	"time"

	"github.com/muhammadbadar1998/econdata/internal/paths"
	"github.com/parquet-go/parquet-go"
)

// TierStatus is the health of one lake tier.
type TierStatus struct {
	Tier    string  `json:"tier"`
	Present bool    `json:"present"`
	Rows    int64   `json:"rows"`
	Files   int     `json:"files"`
	Bytes   int64   `json:"bytes"`
	Newest  *string `json:"newest"`
	Detail  *string `json:"detail"`
}

// LakeStatus is the whole-lake status.
type LakeStatus struct {
	Directory  string           `json:"directory"`
	Bronze     TierStatus       `json:"bronze"`
	Silver     TierStatus       `json:"silver"`
	Partitions map[string]int64 `json:"partitions"`
}

// LakeStatusService aggregates bronze/silver state from files on disk.
type LakeStatusService struct {
	Paths paths.LakePaths
}

// NewLakeStatusService constructs a lake status service.
func NewLakeStatusService(p paths.LakePaths) *LakeStatusService {
	return &LakeStatusService{Paths: p}
}

// Get returns the current lake status.
func (s *LakeStatusService) Get() LakeStatus {
	bronze := s.bronzeStatus()
	partitions := s.silverRowCounts()
	silver := s.silverStatus(partitions)
	return LakeStatus{Directory: s.Paths.LakeDir, Bronze: bronze, Silver: silver, Partitions: partitions}
}

func (s *LakeStatusService) bronzeStatus() TierStatus {
	files := parquetFiles(s.Paths.BronzeDir)
	var rows, bytes int64
	var newest time.Time
	metrics := map[string]struct{}{}
	for _, f := range files {
		if n, err := parquetRows(f); err == nil {
			rows += n
		}
		if info, err := os.Stat(f); err == nil {
			bytes += info.Size()
			if info.ModTime().After(newest) {
				newest = info.ModTime()
			}
		}
		metrics[filepath.Base(filepath.Dir(f))] = struct{}{}
	}
	detail := "not built yet"
	if rows > 0 {
		detail = itoa(len(metrics)) + " metrics"
	}
	return TierStatus{
		Tier:    "bronze",
		Present: rows > 0,
		Rows:    rows,
		Files:   len(files),
		Bytes:   bytes,
		Newest:  newestString(files, newest),
		Detail:  &detail,
	}
}

func (s *LakeStatusService) silverStatus(partitions map[string]int64) TierStatus {
	files := parquetFiles(s.Paths.SilverDir)
	var bytes int64
	var newest time.Time
	for _, f := range files {
		if info, err := os.Stat(f); err == nil {
			bytes += info.Size()
			if info.ModTime().After(newest) {
				newest = info.ModTime()
			}
		}
	}
	var rows int64
	for _, n := range partitions {
		rows += n
	}
	detail := "not built yet"
	if len(partitions) > 0 {
		detail = itoa(len(partitions)) + " partitions"
	}
	return TierStatus{
		Tier:    "silver",
		Present: len(partitions) > 0,
		Rows:    rows,
		Files:   len(files),
		Bytes:   bytes,
		Newest:  newestString(files, newest),
		Detail:  &detail,
	}
}

func (s *LakeStatusService) silverRowCounts() map[string]int64 {
	counts := map[string]int64{}
	entries, err := os.ReadDir(s.Paths.SilverDir)
	if err != nil {
		return counts
	}
	for _, e := range entries {
		if e.IsDir() || !strings.HasSuffix(e.Name(), ".parquet") {
			continue
		}
		metric := strings.TrimSuffix(e.Name(), ".parquet")
		parquetPath := filepath.Join(s.Paths.SilverDir, e.Name())
		sidecar := filepath.Join(s.Paths.SilverDir, metric+".count")
		if rows, ok := readSidecar(sidecar, parquetPath); ok {
			counts[metric] = rows
			continue
		}
		if rows, err := parquetRows(parquetPath); err == nil {
			counts[metric] = rows
		}
	}
	return counts
}

func readSidecar(sidecar, parquetPath string) (int64, bool) {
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

func parquetFiles(dir string) []string {
	var files []string
	_ = filepath.WalkDir(dir, func(path string, d os.DirEntry, err error) error {
		if err != nil || d.IsDir() {
			return nil
		}
		if strings.HasSuffix(path, ".parquet") {
			files = append(files, path)
		}
		return nil
	})
	sort.Strings(files)
	return files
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

func newestString(files []string, newest time.Time) *string {
	if len(files) == 0 {
		return nil
	}
	s := newest.UTC().Format("2006-01-02T15:04:05Z")
	return &s
}

func itoa(n int) string {
	return strconv.Itoa(n)
}
