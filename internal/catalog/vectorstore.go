package catalog

import (
	"context"
	"encoding/json"
	"fmt"
	"log/slog"

	"github.com/muhammadbadar1998/econdata/internal/store"
)

// EmbeddingDim is the vector dimension of nomic-embed-text.
const EmbeddingDim = 768

// SearchHit is a semantic search result.
type SearchHit struct {
	DocKey     string
	DocType    string
	Content    string
	Metadata   any
	Similarity float64
}

// ExistingDocument is an existing embedding row.
type ExistingDocument struct {
	DocID   int64
	DocHash string
}

// DocumentKey identifies an embedding row.
type DocumentKey struct {
	DocKey  string
	DocType string
}

// VectorStore persists documents and vectors and serves kNN search.
type VectorStore struct {
	Factory *store.Factory
	Logger  *slog.Logger
}

// NewVectorStore constructs a vector store.
func NewVectorStore(factory *store.Factory, logger *slog.Logger) *VectorStore {
	return &VectorStore{Factory: factory, Logger: logger}
}

// EnsureVectorTable creates the runtime vec0 table when missing.
func (v *VectorStore) EnsureVectorTable() error {
	db, err := v.Factory.Open()
	if err != nil {
		return err
	}
	_, err = db.Exec("CREATE VIRTUAL TABLE IF NOT EXISTS dbe_embeddings_vec USING vec0(doc_id INTEGER PRIMARY KEY, embedding float[768] distance_metric=cosine)")
	return err
}

// LoadExisting reads existing doc hashes keyed by document identity.
func (v *VectorStore) LoadExisting() (map[DocumentKey]ExistingDocument, error) {
	db, err := v.Factory.Open()
	if err != nil {
		return nil, err
	}
	rows, err := db.QueryContext(context.Background(), "SELECT doc_id, doc_key, doc_type, doc_hash FROM dbe_embeddings")
	if err != nil {
		return nil, err
	}
	defer rows.Close()
	result := map[DocumentKey]ExistingDocument{}
	for rows.Next() {
		var docID int64
		var key, docType, hash string
		if err := rows.Scan(&docID, &key, &docType, &hash); err != nil {
			return nil, err
		}
		result[DocumentKey{key, docType}] = ExistingDocument{DocID: docID, DocHash: hash}
	}
	return result, rows.Err()
}

// Upsert writes documents and their vectors in one transaction.
func (v *VectorStore) Upsert(documents []*Document, vectors [][]float32) error {
	if len(documents) != len(vectors) {
		return fmt.Errorf("document and vector counts must match")
	}
	for _, vector := range vectors {
		if len(vector) != EmbeddingDim {
			return fmt.Errorf("expected a %d-dimensional vector, got %d", EmbeddingDim, len(vector))
		}
	}
	if err := v.EnsureVectorTable(); err != nil {
		return err
	}
	db, err := v.Factory.Open()
	if err != nil {
		return err
	}
	ctx := context.Background()
	tx, err := db.BeginTx(ctx, nil)
	if err != nil {
		return err
	}
	for i, document := range documents {
		var docID int64
		err := tx.QueryRowContext(ctx,
			"INSERT INTO dbe_embeddings (doc_key, doc_type, content, doc_hash, metadata, embedding_model, updated_at) "+
				"VALUES (?, ?, ?, ?, ?, ?, strftime('%Y-%m-%dT%H:%M:%SZ', 'now')) "+
				"ON CONFLICT (doc_key, doc_type) DO UPDATE SET "+
				"content = excluded.content, doc_hash = excluded.doc_hash, metadata = excluded.metadata, "+
				"embedding_model = excluded.embedding_model, updated_at = excluded.updated_at "+
				"RETURNING doc_id",
			document.DocKey, document.DocType, document.Content, document.DocHash, document.MetadataJSON, document.EmbeddingModel).Scan(&docID)
		if err != nil {
			tx.Rollback()
			return err
		}
		if _, err := tx.ExecContext(ctx, "DELETE FROM dbe_embeddings_vec WHERE doc_id = ?", docID); err != nil {
			tx.Rollback()
			return err
		}
		if _, err := tx.ExecContext(ctx, "INSERT INTO dbe_embeddings_vec (doc_id, embedding) VALUES (?, ?)", docID, EncodeVector(vectors[i])); err != nil {
			tx.Rollback()
			return err
		}
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	if v.Logger != nil {
		v.Logger.Info("upserted embedding vectors", "count", len(documents))
	}
	return nil
}

// DeleteOrphans removes embedding rows and vectors for orphaned documents.
func (v *VectorStore) DeleteOrphans(orphans []ExistingDocument) error {
	if len(orphans) == 0 {
		return nil
	}
	db, err := v.Factory.Open()
	if err != nil {
		return err
	}
	ctx := context.Background()
	tx, err := db.BeginTx(ctx, nil)
	if err != nil {
		return err
	}
	for _, orphan := range orphans {
		if _, err := tx.ExecContext(ctx, "DELETE FROM dbe_embeddings_vec WHERE doc_id = ?", orphan.DocID); err != nil {
			tx.Rollback()
			return err
		}
		if _, err := tx.ExecContext(ctx, "DELETE FROM dbe_embeddings WHERE doc_id = ?", orphan.DocID); err != nil {
			tx.Rollback()
			return err
		}
	}
	return tx.Commit()
}

// Search runs cosine kNN over the vec0 table.
func (v *VectorStore) Search(query []float32, k int) ([]SearchHit, error) {
	if k < 1 {
		return nil, nil
	}
	if len(query) != EmbeddingDim {
		return nil, fmt.Errorf("expected a %d-dimensional vector, got %d", EmbeddingDim, len(query))
	}
	db, err := v.Factory.OpenReadOnly()
	if err != nil {
		return nil, err
	}
	rows, err := db.QueryContext(context.Background(),
		"WITH knn AS (SELECT doc_id, distance FROM dbe_embeddings_vec WHERE embedding MATCH ? AND k = ?) "+
			"SELECT e.doc_key, e.doc_type, e.content, e.metadata, knn.distance "+
			"FROM knn JOIN dbe_embeddings e ON e.doc_id = knn.doc_id ORDER BY knn.distance",
		EncodeVector(query), k)
	if err != nil {
		return nil, err
	}
	defer rows.Close()
	hits := make([]SearchHit, 0)
	for rows.Next() {
		var key, docType, content, metadataText string
		var distance float64
		if err := rows.Scan(&key, &docType, &content, &metadataText, &distance); err != nil {
			return nil, err
		}
		var metadata any
		if metadataText != "" {
			_ = json.Unmarshal([]byte(metadataText), &metadata)
		}
		hits = append(hits, SearchHit{DocKey: key, DocType: docType, Content: content, Metadata: metadata, Similarity: 1.0 - distance})
	}
	return hits, rows.Err()
}
