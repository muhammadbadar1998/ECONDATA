package catalog

import (
	"context"
	"fmt"
	"log/slog"
	"strings"

	"github.com/muhammadbadar1998/econdata/internal/ai"
	"github.com/muhammadbadar1998/econdata/internal/config"
	"github.com/muhammadbadar1998/econdata/internal/store"
)

// DefaultRecentPoints is the default recent-point window for coverage documents.
const DefaultRecentPoints = 5

// DocumentBuildResult is the document set plus whether every source was read.
type DocumentBuildResult struct {
	Documents      []*Document
	Complete       bool
	DegradedReason *string
}

// BuildMetricDocuments builds one document per catalog metric.
func BuildMetricDocuments(cat *config.MetricsCatalog, embeddingModel string) []*Document {
	documents := make([]*Document, 0, len(cat.Codes))
	for _, code := range cat.Codes {
		info := cat.ByCode[code]
		parts := make([]string, 0, 3)
		if info.MetricName != "" {
			parts = append(parts, info.MetricName)
		}
		if len(info.Synonyms) > 0 {
			parts = append(parts, strings.Join(info.Synonyms, "\n"))
		}
		if info.Description != "" {
			parts = append(parts, info.Description)
		}
		content := strings.TrimSpace(strings.Join(parts, "\n"))
		metadata := map[string]any{
			"metric_code":    code,
			"category":       info.Category,
			"frequency":      info.Frequency,
			"base_unit":      info.EffectiveBaseUnit(),
			"provider":       info.Provider,
			"dataset":        info.Dataset,
			"indicator_code": info.IndicatorCode,
		}
		documents = append(documents, NewDocument(code, "metric", content, metadata, embeddingModel))
	}
	return documents
}

// BuildEntityDocuments builds one document per seeded entity.
func BuildEntityDocuments(entities []config.EntitySeedRow, embeddingModel string) []*Document {
	documents := make([]*Document, 0, len(entities))
	for _, entity := range entities {
		parts := []string{entity.EntityName, "Type: " + entity.EntityType, "Aggregate: " + boolText(entity.IsAggregate)}
		if entity.ParentEntityCode != nil && *entity.ParentEntityCode != "" {
			parts = append(parts, "Parent: "+*entity.ParentEntityCode)
		}
		metadata := map[string]any{
			"entity_code":  entity.EntityCode,
			"entity_type":  entity.EntityType,
			"is_aggregate": entity.IsAggregate,
		}
		documents = append(documents, NewDocument(entity.EntityCode, "entity", strings.TrimSpace(strings.Join(parts, "\n")), metadata, embeddingModel))
	}
	return documents
}

// BuildEntityMetricDocuments builds one document per coverage row.
func BuildEntityMetricDocuments(rows []CoverageRow, embeddingModel string) []*Document {
	documents := make([]*Document, 0, len(rows))
	for _, row := range rows {
		recent := make([]map[string]any, 0, len(row.RecentPoints))
		for _, point := range row.RecentPoints {
			recent = append(recent, map[string]any{"year": point.Year, "value": point.Value})
		}
		lines := []string{
			row.EntityName,
			row.MetricName,
			"Metric code: " + row.MetricCode,
			fmt.Sprintf("Frequency: %s Unit: %s", row.Frequency, row.BaseUnit),
			fmt.Sprintf("Observations: %d, range %d–%d", row.ObsCount, row.MinYear, row.MaxYear),
			fmt.Sprintf("Latest: %s (%d)", FormatValue(row.LatestVal, row.BaseUnit), row.LatestYear),
			fmt.Sprintf("Min: %s (%d)", FormatValue(row.MinVal, row.BaseUnit), row.MinValYear),
			fmt.Sprintf("Max: %s (%d)", FormatValue(row.MaxVal, row.BaseUnit), row.MaxValYear),
		}
		if len(recent) > 0 {
			parts := make([]string, 0, len(recent))
			for _, point := range recent {
				parts = append(parts, fmt.Sprintf("%v=%s", point["year"], FormatValue(point["value"], row.BaseUnit)))
			}
			lines = append(lines, "Recent: "+strings.Join(parts, "; "))
		}
		metadata := map[string]any{
			"entity_code":   row.EntityCode,
			"entity_name":   row.EntityName,
			"metric_code":   row.MetricCode,
			"metric_name":   row.MetricName,
			"frequency":     row.Frequency,
			"base_unit":     row.BaseUnit,
			"obs_count":     row.ObsCount,
			"min_year":      row.MinYear,
			"max_year":      row.MaxYear,
			"latest_val":    row.LatestVal,
			"latest_year":   row.LatestYear,
			"min_val":       row.MinVal,
			"min_val_year":  row.MinValYear,
			"max_val":       row.MaxVal,
			"max_val_year":  row.MaxValYear,
			"recent_points": recent,
		}
		documents = append(documents, NewDocument(row.EntityCode+"|"+row.MetricCode, "entity_metric", strings.TrimSpace(strings.Join(lines, "\n")), metadata, embeddingModel))
	}
	return documents
}

func boolText(value bool) string {
	if value {
		return "True"
	}
	return "False"
}

// Vectorizer builds, embeds, persists, and searches catalog documents.
type Vectorizer struct {
	Catalog  *config.MetricsCatalog
	Seed     *config.EntitySeed
	Factory  *store.Factory
	Store    *VectorStore
	Embedder ai.Embedder
	Force    bool
	Logger   *slog.Logger
	Coverage *CoverageReader
}

// NewVectorizer constructs a vectorizer.
func NewVectorizer(cat *config.MetricsCatalog, seed *config.EntitySeed, factory *store.Factory, vec *VectorStore, embedder ai.Embedder, force bool, logger *slog.Logger) *Vectorizer {
	return &Vectorizer{Catalog: cat, Seed: seed, Factory: factory, Store: vec, Embedder: embedder, Force: force, Logger: logger, Coverage: NewCoverageReader(factory)}
}

// BuildAllDocuments returns all documents.
func (v *Vectorizer) BuildAllDocuments(recentPoints int) []*Document {
	return v.BuildAllDocumentsWithStatus(recentPoints).Documents
}

// BuildAllDocumentsWithStatus builds documents and reports coverage-read success.
func (v *Vectorizer) BuildAllDocumentsWithStatus(recentPoints int) DocumentBuildResult {
	metricDocuments := BuildMetricDocuments(v.Catalog, v.Embedder.Model())
	entityDocuments := BuildEntityDocuments(v.Seed.Entities, v.Embedder.Model())
	var coverageDocuments []*Document
	var degraded *string
	coverage, err := v.Coverage.Read(recentPoints)
	if err != nil {
		message := err.Error()
		degraded = &message
		if v.Logger != nil {
			v.Logger.Warn("skipping entity_metric documents", "error", err)
		}
	} else {
		coverageDocuments = BuildEntityMetricDocuments(coverage, v.Embedder.Model())
	}
	documents := make([]*Document, 0, len(metricDocuments)+len(entityDocuments)+len(coverageDocuments))
	documents = append(documents, metricDocuments...)
	documents = append(documents, entityDocuments...)
	documents = append(documents, coverageDocuments...)
	return DocumentBuildResult{Documents: documents, Complete: degraded == nil, DegradedReason: degraded}
}

// VectorizeAll embeds changed documents and removes orphans.
func (v *Vectorizer) VectorizeAll(ctx context.Context, recentPoints int) (map[string]int, error) {
	ok, err := v.Embedder.VerifyConnectivity(ctx)
	if err != nil {
		return nil, err
	}
	if !ok {
		return nil, fmt.Errorf("Ollama is not reachable at the configured OLLAMA_HOST. Run `ollama serve` and `ollama pull nomic-embed-text`.")
	}
	build := v.BuildAllDocumentsWithStatus(recentPoints)
	documents := build.Documents
	if len(documents) == 0 {
		return stats(0, 0, 0, 0), nil
	}
	existing, err := v.Store.LoadExisting()
	if err != nil {
		return nil, err
	}
	toEmbed := make([]*Document, 0)
	for _, document := range documents {
		stored, found := existing[DocumentKey{document.DocKey, document.DocType}]
		if v.Force || !found || stored.DocHash != document.DocHash {
			toEmbed = append(toEmbed, document)
		}
	}
	embedded := 0
	batchSize := maxInt(1, v.Embedder.BatchSize())
	totalBatches := 0
	if len(toEmbed) > 0 {
		totalBatches = (len(toEmbed) + batchSize - 1) / batchSize
	}
	for batchIndex := 0; batchIndex < totalBatches; batchIndex++ {
		if err := ctx.Err(); err != nil {
			return nil, err
		}
		start := batchIndex * batchSize
		end := start + batchSize
		if end > len(toEmbed) {
			end = len(toEmbed)
		}
		batch := toEmbed[start:end]
		texts := make([]string, 0, len(batch))
		for _, document := range batch {
			texts = append(texts, document.Content)
		}
		vectors, err := v.Embedder.Embed(ctx, texts)
		if err != nil {
			if _, isEmbedding := err.(*ai.EmbeddingException); isEmbedding {
				if v.Logger != nil {
					v.Logger.Error("embedding failed", "embedded", embedded, "total", len(toEmbed), "error", err)
				}
				return stats(embedded, len(toEmbed), 0, len(toEmbed)-embedded), nil
			}
			return nil, err
		}
		if err := v.Store.Upsert(batch, vectors); err != nil {
			return nil, err
		}
		embedded += len(vectors)
	}
	current := map[DocumentKey]struct{}{}
	for _, document := range documents {
		current[DocumentKey{document.DocKey, document.DocType}] = struct{}{}
	}
	cleanupSkipped := !build.Complete
	orphans := make([]ExistingDocument, 0)
	if !cleanupSkipped {
		for key, stored := range existing {
			if _, ok := current[key]; !ok {
				orphans = append(orphans, stored)
			}
		}
	}
	if err := v.Store.DeleteOrphans(orphans); err != nil {
		return nil, err
	}
	result := stats(embedded, len(toEmbed), len(orphans), 0)
	if cleanupSkipped {
		result["cleanup_skipped"] = 1
	} else {
		result["cleanup_skipped"] = 0
	}
	return result, nil
}

// SearchDocuments embeds a query and returns the nearest documents.
func (v *Vectorizer) SearchDocuments(ctx context.Context, query string, k int) ([]SearchHit, error) {
	vector, err := v.Embedder.EmbedQuery(ctx, query)
	if err != nil {
		return nil, err
	}
	return v.Store.Search(vector, k)
}

func stats(embedded, updated, orphansRemoved, errors int) map[string]int {
	return map[string]int{
		"embedded":        embedded,
		"updated":         updated,
		"orphans_removed": orphansRemoved,
		"errors":          errors,
	}
}

func maxInt(a, b int) int {
	if a > b {
		return a
	}
	return b
}
