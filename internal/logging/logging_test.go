package logging

import (
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"
)

func TestParseLevel(t *testing.T) {
	cases := map[string]struct {
		level   string
		unknown bool
	}{
		"INFO":     {"INFO", false},
		"debug":    {"DEBUG", false},
		"warning":  {"WARN", false},
		"ERROR":    {"ERROR", false},
		"nonsense": {"INFO", true},
	}
	for input, want := range cases {
		level, unknown := ParseLevel(input)
		if unknown != want.unknown || levelName(level) != want.level {
			t.Fatalf("%s = %s unknown=%v", input, levelName(level), unknown)
		}
	}
}

func TestRotatingFile(t *testing.T) {
	dir := t.TempDir()
	path := filepath.Join(dir, "app.log")
	file := newRotatingFile(path, 20, 2)
	for i := 0; i < 10; i++ {
		file.write([]byte("0123456789\n"))
	}
	file.close()
	if _, err := os.Stat(path + ".1"); err != nil {
		t.Fatalf("expected rotation backup: %v", err)
	}
	data, err := os.ReadFile(path)
	if err != nil || len(data) == 0 {
		t.Fatalf("current log empty: %v", err)
	}
}

func TestNewWritesAllSinks(t *testing.T) {
	dir := t.TempDir()
	solution := filepath.Join(dir, "solution", "econdata.txt")
	logger, closeFn := New(Options{OutputDir: dir, SolutionPath: solution, Basename: "test", MinLevel: -1000})
	logger.Info("hello", "k", "v")
	closeFn()
	for _, path := range []string{
		filepath.Join(dir, "logs", "test_"+time.Now().UTC().Format("2006-01-02")+".log"),
		filepath.Join(dir, "test.log"),
		solution,
	} {
		data, err := os.ReadFile(path)
		if err != nil {
			t.Fatalf("%s: %v", path, err)
		}
		if !strings.Contains(string(data), "[INFO] test: hello k=v") {
			t.Fatalf("%s content = %q", path, data)
		}
	}
}
