package config

import (
	"encoding/json"
	"os"
	"path/filepath"
	"testing"
)

func TestDefaults(t *testing.T) {
	cfg := Default()
	if cfg.SQLitePath != "./output/econdata.db" || cfg.OllamaHost != "http://127.0.0.1:11434" {
		t.Fatalf("defaults = %+v", cfg)
	}
	if cfg.OllamaEmbeddingBatchSize != 32 || cfg.RagTopK != 8 || cfg.RagRecentPoints != 5 || cfg.RagContextMaxChars != 12000 {
		t.Fatalf("rag defaults = %+v", cfg)
	}
}

func TestEnvAndOverridePrecedence(t *testing.T) {
	root := t.TempDir()
	_ = os.MkdirAll(filepath.Join(root, "config"), 0o755)
	appsettings := map[string]any{
		"ECONDATA_SQLITE_PATH":        "./from-file.db",
		"OLLAMA_EMBEDDING_BATCH_SIZE": 4,
	}
	data, _ := json.Marshal(appsettings)
	if err := os.WriteFile(filepath.Join(root, "config", "appsettings.json"), data, 0o644); err != nil {
		t.Fatal(err)
	}
	t.Setenv("ECONDATA_SQLITE_PATH", "./from-env.db")
	t.Setenv("OLLAMA_EMBEDDING_BATCH_SIZE", "7")
	t.Setenv("EIA_API", "env-key")

	cfg := Load(root)
	if cfg.SQLitePath != "./from-env.db" {
		t.Fatalf("sqlite = %s", cfg.SQLitePath)
	}
	if cfg.OllamaEmbeddingBatchSize != 7 {
		t.Fatalf("batch = %d", cfg.OllamaEmbeddingBatchSize)
	}
	if cfg.EiaAPIKey != "env-key" {
		t.Fatalf("eia = %s", cfg.EiaAPIKey)
	}

	cfg = LoadWithOverrides(root, map[string]string{"ECONDATA_SQLITE_PATH": "./final.db", "EIA_API_KEY": "override"})
	if cfg.SQLitePath != "./final.db" || cfg.EiaAPIKey != "override" {
		t.Fatalf("override = %+v", cfg)
	}
}

func TestResolvePaths(t *testing.T) {
	root := "/repo"
	cfg := Default()
	paths := ResolvePaths(root, cfg)
	if paths.SchemaPath != "/repo/sql/sqlite/schema.sql" || paths.DashboardPath != "/repo/output/dashboards.json" {
		t.Fatalf("paths = %+v", paths)
	}
	if paths.Lake.BronzeDir != "/repo/output/lake/bronze" {
		t.Fatalf("lake = %+v", paths.Lake)
	}
}

func TestRepoCatalogAndSeed(t *testing.T) {
	root, _ := filepath.Abs(filepath.Join("..", ".."))
	catalog, err := LoadMetricsCatalog(filepath.Join(root, "config", "metrics.json"))
	if err != nil {
		t.Fatal(err)
	}
	if len(catalog.Codes) == 0 {
		t.Fatal("empty catalog")
	}
	gdp, ok := catalog.Get("gdp_usd")
	if !ok || gdp.EntityType != "country" || gdp.Aggregation == "" || gdp.Category == "" {
		t.Fatalf("gdp = %+v", gdp)
	}
	seed, err := LoadEntitySeed(filepath.Join(root, "config", "entities.json"))
	if err != nil {
		t.Fatal(err)
	}
	if len(seed.Entities) == 0 || len(seed.Aliases) == 0 {
		t.Fatalf("seed = %d/%d", len(seed.Entities), len(seed.Aliases))
	}
}

func TestCatalogValidationMessages(t *testing.T) {
	dir := t.TempDir()
	path := filepath.Join(dir, "metrics.json")
	if err := os.WriteFile(path, []byte(`{"metrics":[]}`), 0o644); err != nil {
		t.Fatal(err)
	}
	if _, err := LoadMetricsCatalog(path); err == nil {
		t.Fatal("expected empty catalog error")
	}
	bad := map[string]any{"metrics": []any{map[string]any{"metric_code": "x", "metric_name": "X", "provider": "NOPE", "dataset": "D", "indicator_code": "I", "unit": "U", "category": "historical", "frequency": "Annual"}}}
	data, _ := json.Marshal(bad)
	_ = os.WriteFile(path, data, 0o644)
	if _, err := LoadMetricsCatalog(path); err == nil {
		t.Fatal("expected provider error")
	}
}
