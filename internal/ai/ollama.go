package ai

import (
	"bytes"
	"context"
	"encoding/json"
	"fmt"
	"io"
	"log/slog"
	"net/http"
	"sort"
	"strings"
	"time"

	"github.com/muhammadbadar1998/econdata/internal/config"
)

// DefaultEmbeddingDim is nomic-embed-text's vector size.
const DefaultEmbeddingDim = 768

const maxEmbedAttempts = 3

// OllamaEmbedder calls Ollama's /api/embed endpoint.
type OllamaEmbedder struct {
	Client         *http.Client
	Logger         *slog.Logger
	BaseURL        string
	EmbeddingModel string
	Timeout        time.Duration
	Batch          int
	Dim            int
	Delay          func(time.Duration)
}

// NewOllamaEmbedder constructs an embedder from config.
func NewOllamaEmbedder(cfg config.AppConfig, client *http.Client, logger *slog.Logger) *OllamaEmbedder {
	return &OllamaEmbedder{
		Client:         client,
		Logger:         logger,
		BaseURL:        strings.TrimRight(cfg.OllamaHost, "/"),
		EmbeddingModel: cfg.OllamaEmbeddingModel,
		Timeout:        time.Duration(cfg.OllamaTimeout) * time.Second,
		Batch:          maxInt(1, cfg.OllamaEmbeddingBatchSize),
		Dim:            DefaultEmbeddingDim,
		Delay:          func(d time.Duration) { time.Sleep(d) },
	}
}

// Model returns the embedding model identity.
func (e *OllamaEmbedder) Model() string { return e.EmbeddingModel }

// BatchSize returns the configured batch size.
func (e *OllamaEmbedder) BatchSize() int { return e.Batch }

// VerifyConnectivity checks /api/tags and warns when the model is not listed.
func (e *OllamaEmbedder) VerifyConnectivity(ctx context.Context) (bool, error) {
	reqCtx, cancel := context.WithTimeout(ctx, e.Timeout)
	defer cancel()
	req, _ := http.NewRequestWithContext(reqCtx, http.MethodGet, e.BaseURL+"/api/tags", nil)
	resp, err := e.Client.Do(req)
	if err != nil {
		e.Logger.Error("Ollama connectivity check failed", "error", err)
		return false, nil
	}
	defer resp.Body.Close()
	if resp.StatusCode < 200 || resp.StatusCode >= 300 {
		e.Logger.Error("Ollama connectivity check failed", "status", resp.StatusCode, "base", e.BaseURL)
		return false, nil
	}
	body, err := io.ReadAll(resp.Body)
	if err != nil {
		e.Logger.Error("Ollama connectivity check failed", "error", err)
		return false, nil
	}
	loaded := map[string]struct{}{}
	var payload struct {
		Models []struct {
			Model string `json:"model"`
		} `json:"models"`
	}
	if json.Unmarshal(body, &payload) == nil {
		for _, m := range payload.Models {
			loaded[strings.SplitN(m.Model, ":", 2)[0]] = struct{}{}
		}
	}
	if _, ok := loaded[e.EmbeddingModel]; !ok {
		names := make([]string, 0, len(loaded))
		for name := range loaded {
			names = append(names, name)
		}
		sort.Strings(names)
		listed := "no models listed"
		if len(names) > 0 {
			listed = strings.Join(names, ", ")
		}
		e.Logger.Warn("Ollama model not in /api/tags; it may still be pulled on first use", "model", e.EmbeddingModel, "loaded", listed)
	}
	return true, nil
}

// Embed embeds texts in configured batches.
func (e *OllamaEmbedder) Embed(ctx context.Context, texts []string) ([][]float32, error) {
	results := make([][]float32, 0, len(texts))
	for offset := 0; offset < len(texts); offset += e.Batch {
		end := offset + e.Batch
		if end > len(texts) {
			end = len(texts)
		}
		batch, err := e.embedBatch(ctx, texts[offset:end])
		if err != nil {
			return nil, err
		}
		results = append(results, batch...)
	}
	return results, nil
}

// EmbedQuery embeds a single query string.
func (e *OllamaEmbedder) EmbedQuery(ctx context.Context, text string) ([]float32, error) {
	vectors, err := e.Embed(ctx, []string{text})
	if err != nil {
		return nil, err
	}
	if len(vectors) == 0 {
		return nil, &EmbeddingException{Message: "Ollama returned no embedding"}
	}
	return vectors[0], nil
}

func (e *OllamaEmbedder) embedBatch(ctx context.Context, texts []string) ([][]float32, error) {
	payload, _ := json.Marshal(map[string]any{"model": e.EmbeddingModel, "input": texts})
	var lastErr string
	for attempt := 1; attempt <= maxEmbedAttempts; attempt++ {
		vectors, err := e.embedOnce(ctx, payload, len(texts))
		if err == nil {
			return vectors, nil
		}
		if ctx.Err() != nil {
			return nil, ctx.Err()
		}
		if _, dimension := err.(*EmbeddingDimensionException); dimension {
			return nil, err
		}
		lastErr = err.Error()
		e.Logger.Warn("embedding attempt failed", "attempt", attempt, "max", maxEmbedAttempts, "count", len(texts), "error", err)
		if attempt < maxEmbedAttempts {
			e.Delay(time.Duration(1<<attempt) * time.Second)
		}
	}
	return nil, &EmbeddingException{Message: fmt.Sprintf("Ollama embedding failed after %d attempts (model='%s'): %s", maxEmbedAttempts, e.EmbeddingModel, lastErr)}
}

func (e *OllamaEmbedder) embedOnce(ctx context.Context, payload []byte, expected int) ([][]float32, error) {
	reqCtx, cancel := context.WithTimeout(ctx, e.Timeout)
	defer cancel()
	req, _ := http.NewRequestWithContext(reqCtx, http.MethodPost, e.BaseURL+"/api/embed", bytes.NewReader(payload))
	req.Header.Set("Content-Type", "application/json; charset=utf-8")
	resp, err := e.Client.Do(req)
	if err != nil {
		return nil, err
	}
	defer resp.Body.Close()
	body, readErr := io.ReadAll(resp.Body)
	if resp.StatusCode < 200 || resp.StatusCode >= 300 {
		return nil, fmt.Errorf("HTTP %d", resp.StatusCode)
	}
	if readErr != nil {
		return nil, readErr
	}
	var root map[string]any
	if err := json.Unmarshal(body, &root); err != nil {
		return nil, err
	}
	vectors, err := parseEmbeddings(root, expected)
	if err != nil {
		return nil, err
	}
	for _, vector := range vectors {
		if len(vector) != e.Dim {
			return nil, &EmbeddingDimensionException{Message: fmt.Sprintf(
				"Model '%s' returned a %d-dimensional embedding; expected %d. Choose an embedding model with %d dimensions (for example nomic-embed-text) and run 'vectorize --reembed' to rebuild the vector table.",
				e.EmbeddingModel, len(vector), e.Dim, e.Dim)}
		}
	}
	return vectors, nil
}

func parseEmbeddings(root map[string]any, expected int) ([][]float32, error) {
	vectors := make([][]float32, 0)
	if array, ok := root["embeddings"].([]any); ok {
		for _, item := range array {
			vector, err := parseVector(item)
			if err != nil {
				return nil, err
			}
			vectors = append(vectors, vector)
		}
	} else if single, ok := root["embedding"].([]any); ok {
		vector, err := parseVector(single)
		if err != nil {
			return nil, err
		}
		vectors = append(vectors, vector)
	} else {
		keys := make([]string, 0, len(root))
		for key := range root {
			keys = append(keys, key)
		}
		if len(keys) == 0 {
			keys = []string{"non-object"}
		}
		return nil, &EmbeddingException{Message: fmt.Sprintf("Ollama /api/embed returned no embeddings (model keys: %s)", strings.Join(keys, ", "))}
	}
	if len(vectors) != expected {
		return nil, &EmbeddingException{Message: fmt.Sprintf("Embedding count mismatch: requested %d but got %d", expected, len(vectors))}
	}
	return vectors, nil
}

func parseVector(value any) ([]float32, error) {
	array, ok := value.([]any)
	if !ok {
		return nil, &EmbeddingException{Message: "Ollama returned a non-array embedding vector."}
	}
	vector := make([]float32, len(array))
	for i, component := range array {
		number, ok := component.(float64)
		if !ok {
			return nil, &EmbeddingException{Message: "Ollama returned a non-numeric embedding component."}
		}
		vector[i] = float32(number)
	}
	return vector, nil
}

func maxInt(a, b int) int {
	if a > b {
		return a
	}
	return b
}
