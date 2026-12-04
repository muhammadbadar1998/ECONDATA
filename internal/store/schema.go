package store

import (
	"context"
	"database/sql"
	"fmt"
	"os"
	"strconv"
	"strings"
)

// CurrentSchemaVersion is the schema generation the application expects.
const CurrentSchemaVersion = 2

var requiredObjects = []string{
	"dbe_schema_meta", "dbe_entities", "dbe_entity_aliases", "dbe_metrics", "dbe_metric_synonyms",
	"dbe_sources", "dbe_entity_membership", "dbe_observations", "dbe_pipeline_runs", "dbe_embeddings",
	"dbe_derived_observations", "v_observations_all", "v_latest_metrics_snapshot",
}

// SchemaInitializer applies the DDL script and verifies the resulting database.
type SchemaInitializer struct {
	Factory *Factory
}

// NewSchemaInitializer constructs a schema initializer.
func NewSchemaInitializer(factory *Factory) *SchemaInitializer {
	return &SchemaInitializer{Factory: factory}
}

// Initialize applies the schema script, running additive migrations first.
func (s *SchemaInitializer) Initialize(schemaScriptPath string) error {
	data, err := os.ReadFile(schemaScriptPath)
	if err != nil {
		return fmt.Errorf("DDL schema script not found at path: %s", schemaScriptPath)
	}
	db, err := s.Factory.Open()
	if err != nil {
		return err
	}
	if err := s.Migrate(context.Background(), db); err != nil {
		return err
	}
	if _, err := db.ExecContext(context.Background(), string(data)); err != nil {
		return fmt.Errorf("failed to initialize database schema: %w", err)
	}
	return nil
}

// Migrate performs additive migrations. A database created before dbe_schema_meta
// is upgraded once to v2 after backing up to <db>.pre-v2.bak.
func (s *SchemaInitializer) Migrate(ctx context.Context, db *sql.DB) error {
	if tableExists(ctx, db, "dbe_pipeline_runs") && !columnExists(ctx, db, "dbe_pipeline_runs", "tiers_written") {
		if _, err := db.ExecContext(ctx, "ALTER TABLE dbe_pipeline_runs ADD COLUMN tiers_written TEXT;"); err != nil {
			return err
		}
	}

	if !tableExists(ctx, db, "dbe_entities") {
		return nil
	}
	if tableExists(ctx, db, "dbe_schema_meta") {
		version := readVersion(ctx, db)
		if version >= CurrentSchemaVersion {
			return nil
		}
	}

	backupPath := s.Factory.Path + ".pre-v2.bak"
	if err := backupDatabase(ctx, db, backupPath); err != nil {
		return err
	}
	if err := rebuildWithoutVocabularyCheck(ctx, db); err != nil {
		return err
	}
	return writeVersion(ctx, db, CurrentSchemaVersion)
}

func backupDatabase(ctx context.Context, db *sql.DB, backupPath string) error {
	_ = os.Remove(backupPath)
	if _, err := db.ExecContext(ctx, "VACUUM INTO ?", backupPath); err != nil {
		// VACUUM INTO fails if the destination exists; retry after removal.
		return err
	}
	return nil
}

func rebuildWithoutVocabularyCheck(ctx context.Context, db *sql.DB) error {
	statements := []string{
		"DROP VIEW IF EXISTS v_latest_metrics_snapshot;",
		"DROP VIEW IF EXISTS v_dated_execution_snapshot;",
		"DROP VIEW IF EXISTS v_observations_all;",
		`CREATE TABLE dbe_entities_new (
            entity_id INTEGER PRIMARY KEY AUTOINCREMENT,
            entity_code TEXT NOT NULL UNIQUE,
            entity_name TEXT NOT NULL,
            entity_type TEXT NOT NULL DEFAULT 'country',
            is_aggregate INTEGER NOT NULL DEFAULT 0,
            parent_entity_id INTEGER REFERENCES dbe_entities(entity_id) ON DELETE SET NULL,
            is_latest INTEGER NOT NULL DEFAULT 1,
            is_active INTEGER NOT NULL DEFAULT 1,
            created_at TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%SZ', 'now')),
            updated_at TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%SZ', 'now'))
        );`,
		`INSERT INTO dbe_entities_new
            (entity_id, entity_code, entity_name, entity_type, is_aggregate, parent_entity_id, is_latest, is_active, created_at, updated_at)
        SELECT entity_id, entity_code, entity_name, entity_type, is_aggregate, parent_entity_id, is_latest, is_active, created_at, updated_at
        FROM dbe_entities;`,
		"DROP TABLE dbe_entities;",
		"ALTER TABLE dbe_entities_new RENAME TO dbe_entities;",
		"CREATE INDEX IF NOT EXISTS idx_dbe_entities_type ON dbe_entities(entity_type);",
		"CREATE INDEX IF NOT EXISTS idx_dbe_entities_active ON dbe_entities(is_active);",
		`CREATE TABLE dbe_metrics_new (
            metric_id INTEGER PRIMARY KEY AUTOINCREMENT,
            metric_code TEXT NOT NULL UNIQUE,
            metric_name TEXT NOT NULL,
            category TEXT NOT NULL DEFAULT 'historical',
            frequency TEXT NOT NULL DEFAULT 'Annual',
            base_unit TEXT NOT NULL,
            unit_normalization TEXT,
            description TEXT,
            is_aggregatable INTEGER NOT NULL DEFAULT 0,
            aggregation_method TEXT,
            created_at TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%SZ', 'now')),
            updated_at TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%SZ', 'now'))
        );`,
		`INSERT INTO dbe_metrics_new
            (metric_id, metric_code, metric_name, category, frequency, base_unit, unit_normalization, description, is_aggregatable, aggregation_method, created_at, updated_at)
        SELECT metric_id, metric_code, metric_name, category, frequency, base_unit, unit_normalization, description, is_aggregatable, aggregation_method, created_at, updated_at
        FROM dbe_metrics;`,
		"DROP TABLE dbe_metrics;",
		"ALTER TABLE dbe_metrics_new RENAME TO dbe_metrics;",
		"CREATE INDEX IF NOT EXISTS idx_dbe_metrics_category ON dbe_metrics(category);",
		"CREATE INDEX IF NOT EXISTS idx_dbe_metrics_frequency ON dbe_metrics(frequency);",
	}

	if _, err := db.ExecContext(ctx, "PRAGMA foreign_keys = OFF;"); err != nil {
		return err
	}
	defer db.ExecContext(context.Background(), "PRAGMA foreign_keys = ON;")

	tx, err := db.BeginTx(ctx, nil)
	if err != nil {
		return err
	}
	for _, statement := range statements {
		if _, err := tx.ExecContext(ctx, statement); err != nil {
			tx.Rollback()
			return err
		}
	}
	rows, err := tx.QueryContext(ctx, "PRAGMA foreign_key_check;")
	if err != nil {
		tx.Rollback()
		return err
	}
	hasRows := rows.Next()
	rows.Close()
	if hasRows {
		tx.Rollback()
		return fmt.Errorf("schema migration produced foreign-key violations; rolled back")
	}
	return tx.Commit()
}

func readVersion(ctx context.Context, db *sql.DB) int {
	var value string
	if err := db.QueryRowContext(ctx, "SELECT value FROM dbe_schema_meta WHERE key = 'schema_version';").Scan(&value); err != nil {
		return 0
	}
	n, err := strconv.Atoi(value)
	if err != nil {
		return 0
	}
	return n
}

func writeVersion(ctx context.Context, db *sql.DB, version int) error {
	_, err := db.ExecContext(ctx,
		"CREATE TABLE IF NOT EXISTS dbe_schema_meta (key TEXT PRIMARY KEY, value TEXT NOT NULL);"+
			"INSERT INTO dbe_schema_meta(key, value) VALUES ('schema_version', ?) "+
			"ON CONFLICT(key) DO UPDATE SET value = excluded.value;", strconv.Itoa(version))
	return err
}

func tableExists(ctx context.Context, db *sql.DB, table string) bool {
	var one int
	err := db.QueryRowContext(ctx, "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = ?;", table).Scan(&one)
	return err == nil
}

func columnExists(ctx context.Context, db *sql.DB, table, column string) bool {
	rows, err := db.QueryContext(ctx, "PRAGMA table_info("+table+");")
	if err != nil {
		return false
	}
	defer rows.Close()
	for rows.Next() {
		var cid int
		var name, typ string
		var notNull, pk int
		var defaultValue any
		if err := rows.Scan(&cid, &name, &typ, &notNull, &defaultValue, &pk); err != nil {
			return false
		}
		if strings.EqualFold(name, column) {
			return true
		}
	}
	return false
}

// Verify checks integrity, schema version, and required objects.
func (s *SchemaInitializer) Verify() (bool, string) {
	if _, err := os.Stat(s.Factory.Path); err != nil {
		return false, fmt.Sprintf("database file not found: %s", s.Factory.Path)
	}
	db, err := s.Factory.OpenReadOnly()
	if err != nil {
		return false, err.Error()
	}
	ctx := context.Background()

	var integrity string
	if err := db.QueryRowContext(ctx, "PRAGMA integrity_check;").Scan(&integrity); err != nil {
		return false, err.Error()
	}
	present := map[string]struct{}{}
	rows, err := db.QueryContext(ctx, "SELECT name FROM sqlite_master WHERE type IN ('table', 'view');")
	if err != nil {
		return false, err.Error()
	}
	for rows.Next() {
		var name string
		if err := rows.Scan(&name); err != nil {
			rows.Close()
			return false, err.Error()
		}
		present[name] = struct{}{}
	}
	rows.Close()

	var version sql.NullString
	_ = db.QueryRowContext(ctx, "SELECT value FROM dbe_schema_meta WHERE key = 'schema_version';").Scan(&version)
	missing := make([]string, 0)
	for _, name := range requiredObjects {
		if _, ok := present[name]; !ok {
			missing = append(missing, name)
		}
	}
	missingText := "none"
	if len(missing) > 0 {
		missingText = strings.Join(missing, ",")
	}
	message := fmt.Sprintf("integrity_check=%s; schema_version=%s; missing=%s", integrity, version.String, missingText)
	versionOK := version.Valid && version.String == strconv.Itoa(CurrentSchemaVersion)
	return strings.EqualFold(integrity, "ok") && versionOK && len(missing) == 0, message
}
