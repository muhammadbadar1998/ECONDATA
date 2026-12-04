package store

import (
	"context"
	"database/sql"
	"encoding/json"
	"fmt"

	"github.com/muhammadbadar1998/econdata/internal/config"
	"github.com/muhammadbadar1998/econdata/internal/transform"
)

// DatabaseLoader loads normalized dbe_* tables into SQLite.
type DatabaseLoader struct {
	Factory          *Factory
	SchemaScriptPath string
	Schema           *SchemaInitializer
}

// NewDatabaseLoader constructs a loader.
func NewDatabaseLoader(factory *Factory, schemaScriptPath string) *DatabaseLoader {
	return &DatabaseLoader{Factory: factory, SchemaScriptPath: schemaScriptPath, Schema: NewSchemaInitializer(factory)}
}

// VerifyOrInitSchema initializes the schema.
func (l *DatabaseLoader) VerifyOrInitSchema() error { return l.Schema.Initialize(l.SchemaScriptPath) }

// CheckSchema verifies the schema.
func (l *DatabaseLoader) CheckSchema() (bool, string) { return l.Schema.Verify() }

// SeedEntities upserts entities, parents, and aliases.
func (l *DatabaseLoader) SeedEntities(entities []config.EntitySeedRow, aliases []config.EntitySeedAlias) error {
	ctx := context.Background()
	entityRows := make([][]any, 0, len(entities))
	for _, e := range entities {
		entityRows = append(entityRows, []any{e.EntityCode, e.EntityName, e.EntityType, boolInt(e.IsAggregate)})
	}
	if _, err := BulkUpsert(l.Factory, UpsertOptions{
		Table:           "dbe_entities",
		Columns:         []string{"entity_code", "entity_name", "entity_type", "is_aggregate"},
		Rows:            entityRows,
		ConflictColumns: []string{"entity_code"},
		UpdateColumns:   []string{"entity_name", "entity_type", "is_aggregate"},
	}); err != nil {
		return err
	}

	db, err := l.Factory.Open()
	if err != nil {
		return err
	}
	tx, err := db.BeginTx(ctx, nil)
	if err != nil {
		return err
	}
	for _, e := range entities {
		if e.ParentEntityCode == nil || *e.ParentEntityCode == "" {
			continue
		}
		_, err := tx.ExecContext(ctx,
			"UPDATE dbe_entities SET parent_entity_id = (SELECT entity_id FROM dbe_entities WHERE entity_code = ?) WHERE entity_code = ?",
			*e.ParentEntityCode, e.EntityCode)
		if err != nil {
			tx.Rollback()
			return err
		}
	}
	if err := tx.Commit(); err != nil {
		return err
	}

	codeToID, err := LoadCodeMap(l.Factory, "SELECT entity_id, entity_code FROM dbe_entities")
	if err != nil {
		return err
	}
	aliasRows := make([][]any, 0, len(aliases))
	for _, a := range aliases {
		id, ok := codeToID[a.EntityCode]
		if !ok {
			continue
		}
		aliasRows = append(aliasRows, []any{id, a.Provider, a.ProviderCode})
	}

	tx, err = db.BeginTx(ctx, nil)
	if err != nil {
		return err
	}
	if _, err := ExecUpsert(ctx, tx, UpsertOptions{
		Table:           "dbe_entity_aliases",
		Columns:         []string{"entity_id", "provider", "provider_code"},
		Rows:            aliasRows,
		ConflictColumns: []string{"provider", "provider_code"},
		UpdateColumns:   []string{"entity_id"},
	}); err != nil {
		tx.Rollback()
		return err
	}
	if err := reconcileAliases(ctx, tx, aliases); err != nil {
		tx.Rollback()
		return err
	}
	return tx.Commit()
}

// SeedMemberships upserts aggregate memberships.
func (l *DatabaseLoader) SeedMemberships(memberships map[string][]string) error {
	ctx := context.Background()
	codeToID, err := LoadCodeMap(l.Factory, "SELECT entity_id, entity_code FROM dbe_entities")
	if err != nil {
		return err
	}
	rows := membershipRows(memberships, codeToID)
	db, err := l.Factory.Open()
	if err != nil {
		return err
	}
	tx, err := db.BeginTx(ctx, nil)
	if err != nil {
		return err
	}
	if _, err := ExecUpsert(ctx, tx, UpsertOptions{
		Table:           "dbe_entity_membership",
		Columns:         []string{"aggregate_entity_id", "member_entity_id", "start_date"},
		Rows:            rows,
		ConflictColumns: []string{"aggregate_entity_id", "member_entity_id", "start_date"},
	}); err != nil {
		tx.Rollback()
		return err
	}
	if err := reconcileMemberships(ctx, tx, rows); err != nil {
		tx.Rollback()
		return err
	}
	return tx.Commit()
}

// UpsertMetrics upserts metrics and their synonyms.
func (l *DatabaseLoader) UpsertMetrics(records []MetricRecord) error {
	ctx := context.Background()
	rows := make([][]any, 0, len(records))
	for _, r := range records {
		rows = append(rows, []any{
			r.MetricCode, r.MetricName, r.Category, r.Frequency, r.BaseUnit,
			r.UnitNormalization, r.Description, boolInt(r.IsAggregatable), r.AggregationMethod,
		})
	}
	if _, err := BulkUpsert(l.Factory, UpsertOptions{
		Table:           "dbe_metrics",
		Columns:         []string{"metric_code", "metric_name", "category", "frequency", "base_unit", "unit_normalization", "description", "is_aggregatable", "aggregation_method"},
		Rows:            rows,
		ConflictColumns: []string{"metric_code"},
		UpdateColumns:   []string{"metric_name", "category", "frequency", "base_unit", "unit_normalization", "description", "is_aggregatable", "aggregation_method"},
	}); err != nil {
		return err
	}
	codeToID, err := LoadCodeMap(l.Factory, "SELECT metric_id, metric_code FROM dbe_metrics")
	if err != nil {
		return err
	}
	synonymRows := make([][]any, 0)
	for _, r := range records {
		id, ok := codeToID[r.MetricCode]
		if !ok {
			continue
		}
		for _, synonym := range r.Synonyms {
			synonymRows = append(synonymRows, []any{id, synonym})
		}
	}
	db, err := l.Factory.Open()
	if err != nil {
		return err
	}
	tx, err := db.BeginTx(ctx, nil)
	if err != nil {
		return err
	}
	if _, err := ExecUpsert(ctx, tx, UpsertOptions{
		Table:           "dbe_metric_synonyms",
		Columns:         []string{"metric_id", "synonym"},
		Rows:            synonymRows,
		ConflictColumns: []string{"metric_id", "synonym"},
	}); err != nil {
		tx.Rollback()
		return err
	}
	if err := reconcileSynonyms(ctx, tx, synonymRows); err != nil {
		tx.Rollback()
		return err
	}
	return tx.Commit()
}

// UpsertSources upserts provider/dataset/indicator mappings.
func (l *DatabaseLoader) UpsertSources(records []MetricRecord, metricIDByCode map[string]int) error {
	rows := make([][]any, 0, len(records))
	for _, r := range records {
		id, ok := metricIDByCode[r.MetricCode]
		if !ok {
			continue
		}
		rows = append(rows, []any{r.Provider, r.Dataset, r.IndicatorCode, id, r.DimensionKey, r.EntityScope})
	}
	_, err := BulkUpsert(l.Factory, UpsertOptions{
		Table:           "dbe_sources",
		Columns:         []string{"provider", "dataset", "indicator_code", "metric_id", "dimension_key", "entity_scope"},
		Rows:            rows,
		ConflictColumns: []string{"provider", "dataset", "indicator_code"},
		UpdateColumns:   []string{"metric_id", "dimension_key", "entity_scope"},
	})
	return err
}

// GetMetricAndSourceIDs resolves metric and source ids keyed by metric code.
func (l *DatabaseLoader) GetMetricAndSourceIDs() (map[string]int, map[string]int, error) {
	metricIDs, err := LoadCodeMap(l.Factory, "SELECT metric_id, metric_code FROM dbe_metrics")
	if err != nil {
		return nil, nil, err
	}
	db, err := l.Factory.Open()
	if err != nil {
		return nil, nil, err
	}
	rows, err := db.QueryContext(context.Background(),
		"SELECT s.source_id, m.metric_code FROM dbe_sources s JOIN dbe_metrics m ON m.metric_id = s.metric_id")
	if err != nil {
		return nil, nil, err
	}
	defer rows.Close()
	sourceIDs := map[string]int{}
	for rows.Next() {
		var id int
		var code string
		if err := rows.Scan(&id, &code); err != nil {
			return nil, nil, err
		}
		sourceIDs[code] = id
	}
	return metricIDs, sourceIDs, rows.Err()
}

// UpsertObservations upserts observations, auto-registering unknown entities.
func (l *DatabaseLoader) UpsertObservations(metricCode string, observations []ObservationRecord, metricID, sourceID int) (int, error) {
	if len(observations) == 0 {
		return 0, nil
	}
	ctx := context.Background()
	db, err := l.Factory.Open()
	if err != nil {
		return 0, err
	}
	tx, err := db.BeginTx(ctx, nil)
	if err != nil {
		return 0, err
	}
	codeToID, err := LoadCodeMapFrom(ctx, tx, "SELECT entity_id, entity_code FROM dbe_entities")
	if err != nil {
		tx.Rollback()
		return 0, err
	}
	missingRows, missingCodes := missingEntities(observations, codeToID)
	if len(missingRows) > 0 {
		if _, err := ExecUpsert(ctx, tx, UpsertOptions{
			Table:           "dbe_entities",
			Columns:         []string{"entity_code", "entity_name", "entity_type", "is_aggregate"},
			Rows:            missingRows,
			ConflictColumns: []string{"entity_code"},
			UpdateColumns:   []string{"entity_name", "entity_type", "is_aggregate"},
		}); err != nil {
			tx.Rollback()
			return 0, err
		}
		codeToID, err = LoadCodeMapFrom(ctx, tx, "SELECT entity_id, entity_code FROM dbe_entities")
		if err != nil {
			tx.Rollback()
			return 0, err
		}
		_ = missingCodes
	}
	rows, err := observationRows(observations, codeToID, metricID, sourceID)
	if err != nil {
		tx.Rollback()
		return 0, err
	}
	if _, err := ExecUpsert(ctx, tx, UpsertOptions{
		Table:           "dbe_observations",
		Columns:         []string{"metric_id", "entity_id", "source_id", "start_date", "end_date", "val", "raw_val", "unit", "period_str", "extracted_at"},
		Rows:            rows,
		ConflictColumns: []string{"metric_id", "entity_id", "start_date", "end_date"},
		UpdateColumns:   []string{"val", "raw_val", "unit", "period_str", "extracted_at"},
	}); err != nil {
		tx.Rollback()
		return 0, err
	}
	if err := tx.Commit(); err != nil {
		return 0, err
	}
	return len(rows), nil
}

// UpsertDerivedObservations upserts derived aggregate rows.
func (l *DatabaseLoader) UpsertDerivedObservations(metricID int, rows [][]any) (int, error) {
	if len(rows) == 0 {
		return 0, nil
	}
	final := make([][]any, 0, len(rows))
	for _, r := range rows {
		final = append(final, []any{metricID, r[0], r[1], r[2], r[3], r[4], r[5], r[6], r[7]})
	}
	return BulkUpsert(l.Factory, UpsertOptions{
		Table:           "dbe_derived_observations",
		Columns:         []string{"metric_id", "entity_id", "start_date", "end_date", "val", "unit", "aggregation_method", "member_count", "covered_count"},
		Rows:            final,
		ConflictColumns: []string{"metric_id", "entity_id", "start_date", "end_date"},
		UpdateColumns:   []string{"val", "unit", "aggregation_method", "member_count", "covered_count", "computed_at"},
	})
}

// LogPipelineRun inserts an audit row.
func (l *DatabaseLoader) LogPipelineRun(dagID, taskID string, metricsExtracted, observationsUpserted, observationsSkipped int, providers []string, sourceIDs []int, status string, executionSeconds float64, tiersWritten *string) error {
	providersJSON, _ := json.Marshal(providers)
	sourcesJSON, _ := json.Marshal(sourceIDs)
	db, err := l.Factory.Open()
	if err != nil {
		return err
	}
	var tiers any
	if tiersWritten != nil {
		tiers = *tiersWritten
	}
	_, err = db.ExecContext(context.Background(),
		"INSERT INTO dbe_pipeline_runs (dag_id, task_id, metrics_extracted, observations_upserted, observations_skipped, providers, source_ids, status, execution_seconds, tiers_written) "+
			"VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?)",
		dagID, taskID, metricsExtracted, observationsUpserted, observationsSkipped,
		string(providersJSON), string(sourcesJSON), status, executionSeconds, tiers)
	return err
}

func membershipRows(memberships map[string][]string, codeToID map[string]int) [][]any {
	rows := make([][]any, 0)
	for aggregate, members := range memberships {
		aggregateID, ok := codeToID[aggregate]
		if !ok {
			continue
		}
		for _, member := range members {
			memberID, ok := codeToID[member]
			if ok {
				rows = append(rows, []any{aggregateID, memberID, "1900-01-01"})
			}
		}
	}
	return rows
}

func missingEntities(observations []ObservationRecord, codeToID map[string]int) ([][]any, []string) {
	seen := map[string]struct{}{}
	rows := make([][]any, 0)
	codes := make([]string, 0)
	for _, o := range observations {
		if _, ok := codeToID[o.EntityCode]; ok {
			continue
		}
		if _, ok := seen[o.EntityCode]; ok {
			continue
		}
		seen[o.EntityCode] = struct{}{}
		name := o.EntityName
		if name == "" {
			name = o.EntityCode
		}
		rows = append(rows, []any{o.EntityCode, name, "country", 0})
		codes = append(codes, o.EntityCode)
	}
	return rows, codes
}

func observationRows(observations []ObservationRecord, codeToID map[string]int, metricID, sourceID int) ([][]any, error) {
	rows := make([][]any, 0, len(observations))
	for _, o := range observations {
		entityID, ok := codeToID[o.EntityCode]
		if !ok {
			return nil, fmt.Errorf("unknown entity code %q", o.EntityCode)
		}
		var raw any
		if o.RawVal != nil {
			raw = *o.RawVal
		}
		rows = append(rows, []any{
			metricID, entityID, sourceID,
			transform.FormatDate(o.StartDate), transform.FormatDate(o.EndDate),
			o.Val, raw, o.Unit, o.PeriodStr, transform.FormatTimestamp(o.ExtractedAt),
		})
	}
	return rows, nil
}

func reconcileAliases(ctx context.Context, tx *sql.Tx, aliases []config.EntitySeedAlias) error {
	keep := map[string]struct{}{}
	for _, a := range aliases {
		keep[a.Provider+"\x00"+a.ProviderCode] = struct{}{}
	}
	type key struct{ provider, code string }
	stale := make([]key, 0)
	rows, err := tx.QueryContext(ctx, "SELECT provider, provider_code FROM dbe_entity_aliases;")
	if err != nil {
		return err
	}
	for rows.Next() {
		var provider, code string
		if err := rows.Scan(&provider, &code); err != nil {
			rows.Close()
			return err
		}
		if _, ok := keep[provider+"\x00"+code]; !ok {
			stale = append(stale, key{provider, code})
		}
	}
	rows.Close()
	for _, k := range stale {
		if _, err := tx.ExecContext(ctx, "DELETE FROM dbe_entity_aliases WHERE provider = ? AND provider_code = ?", k.provider, k.code); err != nil {
			return err
		}
	}
	return nil
}

func reconcileMemberships(ctx context.Context, tx *sql.Tx, rows [][]any) error {
	keep := map[string]struct{}{}
	for _, r := range rows {
		keep[fmt.Sprintf("%v|%v|%v", r[0], r[1], r[2])] = struct{}{}
	}
	type key struct {
		aggregate, member int
		start             string
	}
	stale := make([]key, 0)
	res, err := tx.QueryContext(ctx, "SELECT aggregate_entity_id, member_entity_id, start_date FROM dbe_entity_membership;")
	if err != nil {
		return err
	}
	for res.Next() {
		var k key
		if err := res.Scan(&k.aggregate, &k.member, &k.start); err != nil {
			res.Close()
			return err
		}
		if _, ok := keep[fmt.Sprintf("%d|%d|%s", k.aggregate, k.member, k.start)]; !ok {
			stale = append(stale, k)
		}
	}
	res.Close()
	for _, k := range stale {
		if _, err := tx.ExecContext(ctx, "DELETE FROM dbe_entity_membership WHERE aggregate_entity_id = ? AND member_entity_id = ? AND start_date = ?", k.aggregate, k.member, k.start); err != nil {
			return err
		}
	}
	return nil
}

func reconcileSynonyms(ctx context.Context, tx *sql.Tx, rows [][]any) error {
	keep := map[string]struct{}{}
	for _, r := range rows {
		keep[fmt.Sprintf("%v|%v", r[0], r[1])] = struct{}{}
	}
	type key struct {
		metricID int
		synonym  string
	}
	stale := make([]key, 0)
	res, err := tx.QueryContext(ctx, "SELECT metric_id, synonym FROM dbe_metric_synonyms;")
	if err != nil {
		return err
	}
	for res.Next() {
		var k key
		if err := res.Scan(&k.metricID, &k.synonym); err != nil {
			res.Close()
			return err
		}
		if _, ok := keep[fmt.Sprintf("%d|%s", k.metricID, k.synonym)]; !ok {
			stale = append(stale, k)
		}
	}
	res.Close()
	for _, k := range stale {
		if _, err := tx.ExecContext(ctx, "DELETE FROM dbe_metric_synonyms WHERE metric_id = ? AND synonym = ?", k.metricID, k.synonym); err != nil {
			return err
		}
	}
	return nil
}
