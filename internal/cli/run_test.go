package cli

import (
	"bytes"
	"context"
	"path/filepath"
	"strings"
	"testing"
)

func repoRoot(t *testing.T) string {
	t.Helper()
	root, err := filepath.Abs(filepath.Join("..", ".."))
	if err != nil {
		t.Fatal(err)
	}
	return root
}

func run(t *testing.T, args ...string) (int, string, string) {
	t.Helper()
	t.Chdir(repoRoot(t))
	t.Setenv("OUTPUT_DIR", t.TempDir())
	t.Setenv("ECONDATA_LOG_DIR", t.TempDir())
	var stdout, stderr bytes.Buffer
	code := RunContext(context.Background(), args, &stdout, &stderr, nil)
	return code, stdout.String(), stderr.String()
}

func TestUsageAndUnknownCommand(t *testing.T) {
	code, stdout, _ := run(t)
	if code != 1 || !strings.Contains(stdout, "econdata <command>") {
		t.Fatalf("no args code=%d out=%q", code, stdout)
	}
	code, _, stderr := run(t, "frobnicate")
	if code != 1 || !strings.Contains(stderr, "Unknown command: frobnicate") {
		t.Fatalf("unknown code=%d err=%q", code, stderr)
	}
}

func TestValidationErrors(t *testing.T) {
	code, _, stderr := run(t, "extract", "--metrics", "gdp_usd", "--bogus")
	if code != 2 || !strings.Contains(stderr, "Unknown option --bogus for 'extract'.") {
		t.Fatalf("unknown option code=%d err=%q", code, stderr)
	}
	code, _, stderr = run(t, "backup", "--db-path", "/tmp/x.db")
	if code != 2 || !strings.Contains(stderr, "--to is required") {
		t.Fatalf("required code=%d err=%q", code, stderr)
	}
	code, _, stderr = run(t, "extract", "--metrics", "gdp_usd", "--dry-run")
	if code != 2 || !strings.Contains(stderr, "extract does not implement --dry-run.") {
		t.Fatalf("dry-run code=%d err=%q", code, stderr)
	}
}

func TestInitCheckBackup(t *testing.T) {
	dbPath := filepath.Join(t.TempDir(), "econdata.db")
	code, stdout, stderr := run(t, "init-db", "--db-path", dbPath)
	if code != 0 || !strings.Contains(stdout, "Database schema initialized.") {
		t.Fatalf("init code=%d out=%q err=%q", code, stdout, stderr)
	}
	code, stdout, _ = run(t, "check-db", "--db-path", dbPath)
	if code != 0 || stdout != "Database OK (integrity_check=ok; schema_version=2; missing=none).\n" {
		t.Fatalf("check code=%d out=%q", code, stdout)
	}
	backup := filepath.Join(t.TempDir(), "backup.db")
	code, stdout, stderr = run(t, "backup", "--db-path", dbPath, "--to", backup)
	if code != 0 || !strings.Contains(stdout, "Backup written to "+backup+".") {
		t.Fatalf("backup code=%d out=%q err=%q", code, stdout, stderr)
	}
	code, stdout, _ = run(t, "check-db", "--db-path", backup)
	if code != 0 || !strings.Contains(stdout, "Database OK") {
		t.Fatalf("backup check code=%d out=%q", code, stdout)
	}
}

func TestMissingDatabase(t *testing.T) {
	missing := filepath.Join(t.TempDir(), "missing.db")
	code, stdout, _ := run(t, "check-db", "--db-path", missing)
	if code != 1 || !strings.Contains(stdout, "Database check failed: database file not found") {
		t.Fatalf("check missing code=%d out=%q", code, stdout)
	}
	code, _, stderr := run(t, "backup", "--db-path", missing, "--to", filepath.Join(t.TempDir(), "b.db"))
	if code != 1 || !strings.Contains(stderr, "Database not found: "+missing) {
		t.Fatalf("backup missing code=%d err=%q", code, stderr)
	}
}

func TestLakeStatus(t *testing.T) {
	code, stdout, _ := run(t, "lake", "status", "--lake-dir", filepath.Join(t.TempDir(), "lake"))
	if code != 0 || !strings.Contains(stdout, "bronze") || !strings.Contains(stdout, "silver") {
		t.Fatalf("lake code=%d out=%q", code, stdout)
	}
}
