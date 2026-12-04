package paths

import (
	"crypto/rand"
	"encoding/hex"
	"os"
	"path/filepath"
	"strings"
	"time"
)

// BronzeFile returns the append-only bronze file path for a metric run.
func (p LakePaths) BronzeFile(provider, dataset, metric, runID string) string {
	return filepath.Join(p.BronzeDir, sanitize(provider), sanitize(dataset), sanitize(metric), sanitize(runID)+".parquet")
}

// SilverFile returns the silver partition path for a metric.
func (p LakePaths) SilverFile(metric string) string {
	return filepath.Join(p.SilverDir, sanitize(metric)+".parquet")
}

// EnsureDirectories creates the bronze and silver directories.
func (p LakePaths) EnsureDirectories() error {
	if err := os.MkdirAll(p.BronzeDir, 0o755); err != nil {
		return err
	}
	return os.MkdirAll(p.SilverDir, 0o755)
}

// SilverExists reports whether any silver parquet file exists.
func (p LakePaths) SilverExists() bool {
	return hasParquet(p.SilverDir, false)
}

// BronzeExists reports whether any bronze parquet file exists.
func (p LakePaths) BronzeExists() bool {
	return hasParquet(p.BronzeDir, true)
}

// NewRunID returns a sortable timestamp plus a short random suffix.
func NewRunID() string {
	stamp := time.Now().UTC().Format("20060102T150405000")
	suffix := make([]byte, 4)
	if _, err := rand.Read(suffix); err != nil {
		return stamp + "-00000000"
	}
	return stamp + "-" + hex.EncodeToString(suffix)
}

func hasParquet(dir string, recursive bool) bool {
	if _, err := os.Stat(dir); err != nil {
		return false
	}
	if !recursive {
		entries, err := os.ReadDir(dir)
		if err != nil {
			return false
		}
		for _, e := range entries {
			if !e.IsDir() && strings.HasSuffix(e.Name(), ".parquet") {
				return true
			}
		}
		return false
	}
	found := false
	_ = filepath.WalkDir(dir, func(path string, d os.DirEntry, err error) error {
		if err == nil && !d.IsDir() && strings.HasSuffix(path, ".parquet") {
			found = true
			return filepath.SkipAll
		}
		return nil
	})
	return found
}

func sanitize(segment string) string {
	var b strings.Builder
	for _, c := range segment {
		if (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-' || c == '_' || c == '.' {
			b.WriteRune(c)
		} else {
			b.WriteByte('_')
		}
	}
	return b.String()
}
