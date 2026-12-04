package store_test

import (
	"os"
	"path/filepath"
	"strings"
	"testing"

	"github.com/muhammadbadar1998/econdata/internal/store"
)

func schemaPath(t *testing.T) string {
	t.Helper()
	// Tests run in internal/store; the repository schema is two levels up.
	return filepath.Join("..", "..", "sql", "sqlite", "schema.sql")
}

func TestInitializeAndVerify(t *testing.T) {
	dir := t.TempDir()
	factory, err := store.NewFactory(filepath.Join(dir, "econdata.db"))
	if err != nil {
		t.Fatal(err)
	}
	defer factory.Close()

	initializer := store.NewSchemaInitializer(factory)
	if err := initializer.Initialize(schemaPath(t)); err != nil {
		t.Fatalf("initialize: %v", err)
	}
	ok, message := initializer.Verify()
	if !ok {
		t.Fatalf("verify failed: %s", message)
	}
	want := "Database OK"
	_ = want
	if !strings.Contains(message, "integrity_check=ok") || !strings.Contains(message, "schema_version=2") || !strings.Contains(message, "missing=none") {
		t.Fatalf("unexpected verify message: %s", message)
	}

	// Re-initializing must be idempotent.
	if err := initializer.Initialize(schemaPath(t)); err != nil {
		t.Fatalf("re-initialize: %v", err)
	}
}

func TestVerifyMissingDatabase(t *testing.T) {
	dir := t.TempDir()
	factory, err := store.NewFactory(filepath.Join(dir, "missing.db"))
	if err != nil {
		t.Fatal(err)
	}
	defer factory.Close()
	ok, message := store.NewSchemaInitializer(factory).Verify()
	if ok {
		t.Fatal("expected missing database to fail verification")
	}
	if !strings.Contains(message, "database file not found") {
		t.Fatalf("unexpected message: %s", message)
	}
}

func TestMain(m *testing.M) {
	os.Exit(m.Run())
}
