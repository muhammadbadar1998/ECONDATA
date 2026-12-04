package ai

import (
	"context"
	"encoding/json"
	"fmt"
	"io"
	"log/slog"
	"net/http"
	"net/http/httptest"
	"strings"
	"sync/atomic"
	"testing"
	"time"
)

func discard() *slog.Logger { return slog.New(slog.NewTextHandler(io.Discard, nil)) }

func llmClient(url string) *LLMClient {
	return &LLMClient{Client: http.DefaultClient, Logger: discard(), BaseURL: url, Model: "m", Timeout: 2 * time.Second, MaxRetries: 3, Delay: func(time.Duration) {}}
}

func TestLLMChatParsesMessage(t *testing.T) {
	server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if r.URL.Path != "/chat/completions" {
			t.Errorf("path = %s", r.URL.Path)
		}
		if r.Header.Get("Authorization") != "Bearer k" {
			t.Errorf("auth = %q", r.Header.Get("Authorization"))
		}
		_ = json.NewEncoder(w).Encode(map[string]any{"choices": []any{map[string]any{"message": map[string]any{"role": "assistant", "content": "hello"}}}})
	}))
	defer server.Close()
	client := llmClient(server.URL)
	client.APIKey = "k"
	message, err := client.Chat(context.Background(), []ChatTurn{{Role: "user", Content: "hi"}}, nil)
	if err != nil {
		t.Fatal(err)
	}
	if message["content"] != "hello" {
		t.Fatalf("message = %+v", message)
	}
}

func TestLLMErrorMapping(t *testing.T) {
	cases := []struct {
		name   string
		status int
		body   string
		want   string
	}{
		{"unauthorized", 401, `{}`, "rejected the credentials"},
		{"forbidden", 403, `{}`, "rejected the credentials"},
		{"notfound", 404, `{}`, "no /chat/completions route"},
		{"missing choices", 200, `{"x":1}`, "returned no choices"},
		{"error object", 200, `{"error":{"message":"boom"}}`, "returned an error: boom"},
		{"bad request", 400, `bad json`, "HTTP 400"},
	}
	for _, tc := range cases {
		t.Run(tc.name, func(t *testing.T) {
			server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
				w.WriteHeader(tc.status)
				_, _ = w.Write([]byte(tc.body))
			}))
			defer server.Close()
			_, err := llmClient(server.URL).Chat(context.Background(), []ChatTurn{{Role: "user", Content: "hi"}}, nil)
			if err == nil || !strings.Contains(err.Error(), tc.want) {
				t.Fatalf("err = %v, want %q", err, tc.want)
			}
			if _, ok := err.(*LLMException); !ok {
				t.Fatalf("err type = %T", err)
			}
		})
	}
}

func TestLLMRetriesTransient(t *testing.T) {
	var attempts int32
	server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if atomic.AddInt32(&attempts, 1) < 3 {
			w.WriteHeader(http.StatusBadGateway)
			return
		}
		_, _ = w.Write([]byte(`{"choices":[{"message":{"content":"ok"}}]}`))
	}))
	defer server.Close()
	message, err := llmClient(server.URL).Chat(context.Background(), []ChatTurn{{Role: "user", Content: "hi"}}, nil)
	if err != nil || message["content"] != "ok" {
		t.Fatalf("message = %v err = %v", message, err)
	}
	if attempts != 3 {
		t.Fatalf("attempts = %d", attempts)
	}
}

func TestLLMExhaustsRetries(t *testing.T) {
	server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		w.WriteHeader(http.StatusServiceUnavailable)
	}))
	defer server.Close()
	client := llmClient(server.URL)
	_, err := client.Chat(context.Background(), []ChatTurn{{Role: "user", Content: "hi"}}, nil)
	if err == nil || !strings.Contains(err.Error(), "failed after 3 attempts") {
		t.Fatalf("err = %v", err)
	}
}

func TestBuildPayloadToolsAndToolCalls(t *testing.T) {
	client := &LLMClient{Model: "m", Temperature: 0.2, MaxTokens: 100}
	payload := client.BuildPayload([]ChatTurn{{Role: "assistant", Content: "", ToolCalls: json.RawMessage(`[{"id":"1"}]`)}, {Role: "tool", Content: "ok", ToolCallID: stringPtr("1")}}, []any{map[string]any{"type": "function"}})
	if payload["model"] != "m" || payload["max_tokens"] != 100 || payload["stream"] != false {
		t.Fatalf("payload = %+v", payload)
	}
	messages := payload["messages"].([]map[string]any)
	if messages[0]["tool_calls"] == nil || messages[1]["tool_call_id"] != "1" {
		t.Fatalf("messages = %+v", messages)
	}
	if payload["tools"] == nil {
		t.Fatal("tools missing")
	}
}

func vectorJSON(dim int) string {
	parts := make([]string, dim)
	for i := range parts {
		parts[i] = "1"
	}
	return "[" + strings.Join(parts, ",") + "]"
}

func ollamaClient(url string) *OllamaEmbedder {
	return &OllamaEmbedder{Client: http.DefaultClient, Logger: discard(), BaseURL: url, EmbeddingModel: "nomic-embed-text", Timeout: 2 * time.Second, Batch: 2, Dim: 768, Delay: func(time.Duration) {}}
}

func TestOllamaEmbedBatchAndSingle(t *testing.T) {
	server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if r.URL.Path != "/api/embed" {
			t.Errorf("path = %s", r.URL.Path)
		}
		body, _ := io.ReadAll(r.Body)
		if !strings.Contains(string(body), `"model":"nomic-embed-text"`) || !strings.Contains(string(body), `"input":["a","b"]`) {
			t.Errorf("body = %s", body)
		}
		_, _ = fmt.Fprintf(w, `{"embeddings":[%s,%s]}`, vectorJSON(768), vectorJSON(768))
	}))
	defer server.Close()
	vectors, err := ollamaClient(server.URL).Embed(context.Background(), []string{"a", "b"})
	if err != nil || len(vectors) != 2 || len(vectors[0]) != 768 {
		t.Fatalf("vectors = %d err = %v", len(vectors), err)
	}
}

func TestOllamaSingleEmbeddingField(t *testing.T) {
	server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		_, _ = fmt.Fprintf(w, `{"embedding":%s}`, vectorJSON(768))
	}))
	defer server.Close()
	vector, err := ollamaClient(server.URL).EmbedQuery(context.Background(), "q")
	if err != nil || len(vector) != 768 {
		t.Fatalf("vector = %d err = %v", len(vector), err)
	}
}

func TestOllamaDimensionMismatch(t *testing.T) {
	server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		_, _ = fmt.Fprintf(w, `{"embeddings":[%s]}`, vectorJSON(3))
	}))
	defer server.Close()
	_, err := ollamaClient(server.URL).EmbedQuery(context.Background(), "q")
	if err == nil {
		t.Fatal("expected error")
	}
	if _, ok := err.(*EmbeddingDimensionException); !ok {
		t.Fatalf("err type = %T: %v", err, err)
	}
	if !strings.Contains(err.Error(), "expected 768") {
		t.Fatalf("err = %v", err)
	}
}

func TestOllamaNoEmbeddings(t *testing.T) {
	server := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		_, _ = w.Write([]byte(`{"unexpected":true}`))
	}))
	defer server.Close()
	_, err := ollamaClient(server.URL).EmbedQuery(context.Background(), "q")
	if err == nil || !strings.Contains(err.Error(), "returned no embeddings") {
		t.Fatalf("err = %v", err)
	}
}

func stringPtr(value string) *string { return &value }
