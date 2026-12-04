package ai

import (
	"context"
	"encoding/json"
)

// ChatTurn is one OpenAI-wire chat message.
type ChatTurn struct {
	Role       string
	Content    string
	ToolCallID *string
	ToolCalls  json.RawMessage
}

// EmbeddingException reports an embedding failure.
type EmbeddingException struct{ Message string }

func (e *EmbeddingException) Error() string { return e.Message }

// EmbeddingDimensionException reports a vector-size mismatch.
type EmbeddingDimensionException struct{ Message string }

func (e *EmbeddingDimensionException) Error() string { return e.Message }

// LLMException reports a chat-completion failure.
type LLMException struct{ Message string }

func (e *LLMException) Error() string { return e.Message }

// Embedder is the embedding dependency of the catalog layer.
type Embedder interface {
	Model() string
	BatchSize() int
	VerifyConnectivity(ctx context.Context) (bool, error)
	Embed(ctx context.Context, texts []string) ([][]float32, error)
	EmbedQuery(ctx context.Context, text string) ([]float32, error)
}

// ChatModel is the chat-completion dependency of the RAG/chat layer.
type ChatModel interface {
	ModelName() string
	VerifyConnectivity(ctx context.Context) (bool, error)
	Chat(ctx context.Context, messages []ChatTurn, tools any) (map[string]any, error)
}
