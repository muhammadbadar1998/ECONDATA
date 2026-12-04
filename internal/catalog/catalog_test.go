package catalog

import (
	"context"
	"io"
	"log/slog"
	"path/filepath"
	"strings"
	"testing"

	"github.com/muhammadbadar1998/econdata/internal/config"
	"github.com/muhammadbadar1998/econdata/internal/store"
)

func repoRoot(t *testing.T) string {
	t.Helper()
	root, err := filepath.Abs(filepath.Join("..", ".."))
	if err != nil {
		t.Fatal(err)
	}
	return root
}

func TestFormatValue(t *testing.T) {
	cases := []struct {
		value any
		unit  string
		want  string
	}{
		{100.0, "USD", "100"},
		{1000.0, "USD", "1,000"},
		{1234567.0, "USD", "1,234,567"},
		{50.5, "%", "50.50%"},
		{1234.5, "USD", "1,234.50"},
		{-1234.5, "USD", "-1,234.50"},
		{"12.25", "USD", "12.25"},
		{"n/a", "USD", "n/a"},
	}
	for _, tc := range cases {
		if got := FormatValue(tc.value, tc.unit); got != tc.want {
			t.Fatalf("FormatValue(%v, %q) = %q, want %q", tc.value, tc.unit, got, tc.want)
		}
	}
}

func TestDocumentHashAndVectorEncoding(t *testing.T) {
	doc := NewDocument("gdp_usd", "metric", "Gross domestic product", map[string]any{"a": 1}, "model")
	if len(doc.DocHash) != 64 {
		t.Fatalf("hash length = %d", len(doc.DocHash))
	}
	if !strings.Contains(doc.MetadataJSON, `"a":1`) {
		t.Fatalf("metadata = %s", doc.MetadataJSON)
	}
	same := NewDocument("gdp_usd", "metric", "Gross domestic product", nil, "model")
	if same.DocHash != doc.DocHash {
		t.Fatal("hash must be content+model only")
	}
	other := NewDocument("gdp_usd", "metric", "Gross domestic product", nil, "other")
	if other.DocHash == doc.DocHash {
		t.Fatal("hash must include the embedding model")
	}
	vector := make([]float32, 768)
	vector[0] = 1.5
	vector[767] = -2.25
	encoded := EncodeVector(vector)
	if len(encoded) != 768*4 {
		t.Fatalf("encoded length = %d", len(encoded))
	}
}

type stubEmbedder struct {
	model string
	calls int
	texts []string
}

func (e *stubEmbedder) Model() string                                    { return e.model }
func (e *stubEmbedder) BatchSize() int                                   { return 2 }
func (e *stubEmbedder) VerifyConnectivity(context.Context) (bool, error) { return true, nil }
func (e *stubEmbedder) Embed(_ context.Context, texts []string) ([][]float32, error) {
	e.calls++
	e.texts = append(e.texts, texts...)
	vectors := make([][]float32, len(texts))
	for i := range texts {
		vector := make([]float32, 768)
		vector[0] = float32(len(texts[i]) + 1)
		vectors[i] = vector
	}
	return vectors, nil
}
func (e *stubEmbedder) EmbedQuery(context.Context, string) ([]float32, error) {
	vector := make([]float32, 768)
	vector[0] = 1
	return vector, nil
}

func fixtureStore(t *testing.T) (*store.Factory, *store.SchemaInitializer) {
	t.Helper()
	factory, err := store.NewFactory(filepath.Join(t.TempDir(), "catalog.db"))
	if err != nil {
		t.Fatal(err)
	}
	initializer := store.NewSchemaInitializer(factory)
	if err := initializer.Initialize(filepath.Join(repoRoot(t), "sql", "sqlite", "schema.sql")); err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { factory.Close() })
	return factory, initializer
}

func smallCatalog() *config.MetricsCatalog {
	return &config.MetricsCatalog{Codes: []string{"gdp_usd"}, ByCode: map[string]config.MetricDefinition{
		"gdp_usd": {MetricCode: "gdp_usd", MetricName: "GDP", Synonyms: []string{"gross domestic product"}, Description: "Output.", Category: "historical", Frequency: "Annual", Unit: "USD", BaseUnit: "USD", Provider: "WB", Dataset: "WDI", IndicatorCode: "NY.GDP.MKTP.CD"},
	}}
}

func smallSeed() *config.EntitySeed {
	return &config.EntitySeed{Entities: []config.EntitySeedRow{{EntityCode: "USA", EntityName: "United States", EntityType: "country"}}}
}

func TestVectorizerIdempotentAndOrphans(t *testing.T) {
	factory, _ := fixtureStore(t)
	vectorStore := NewVectorStore(factory, slog.New(slog.NewTextHandler(io.Discard, nil)))
	embedder := &stubEmbedder{model: "stub"}
	cat := smallCatalog()
	seed := smallSeed()
	vec := NewVectorizer(cat, seed, factory, vectorStore, embedder, false, slog.New(slog.NewTextHandler(io.Discard, nil)))

	stats, err := vec.VectorizeAll(context.Background(), 5)
	if err != nil {
		t.Fatal(err)
	}
	if stats["embedded"] != 2 || stats["errors"] != 0 {
		t.Fatalf("stats = %+v", stats)
	}
	existing, err := vectorStore.LoadExisting()
	if err != nil || len(existing) != 2 {
		t.Fatalf("existing = %d, %v", len(existing), err)
	}

	stats, err = vec.VectorizeAll(context.Background(), 5)
	if err != nil {
		t.Fatal(err)
	}
	if stats["embedded"] != 0 || stats["updated"] != 0 {
		t.Fatalf("second run stats = %+v", stats)
	}

	// Removing the entity leaves its document orphaned.
	vec2 := NewVectorizer(cat, &config.EntitySeed{}, factory, vectorStore, embedder, false, slog.New(slog.NewTextHandler(io.Discard, nil)))
	stats, err = vec2.VectorizeAll(context.Background(), 5)
	if err != nil {
		t.Fatal(err)
	}
	if stats["orphans_removed"] != 1 {
		t.Fatalf("orphan stats = %+v", stats)
	}

	hits, err := vec2.SearchDocuments(context.Background(), "gdp", 5)
	if err != nil {
		t.Fatal(err)
	}
	if len(hits) == 0 || hits[0].DocKey != "gdp_usd" {
		t.Fatalf("hits = %+v", hits)
	}
	if hits[0].Similarity < 0.99 {
		t.Fatalf("similarity = %f", hits[0].Similarity)
	}
}
