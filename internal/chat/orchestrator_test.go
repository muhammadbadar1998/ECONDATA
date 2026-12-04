package chat

import (
	"context"
	"encoding/json"
	"io"
	"log/slog"
	"testing"

	"github.com/muhammadbadar1998/econdata/internal/ai"
	"github.com/muhammadbadar1998/econdata/internal/catalog"
	"github.com/muhammadbadar1998/econdata/internal/config"
)

type queuedModel struct {
	replies []map[string]any
	calls   int
}

func (m *queuedModel) ModelName() string                                { return "stub" }
func (m *queuedModel) VerifyConnectivity(context.Context) (bool, error) { return true, nil }
func (m *queuedModel) Chat(context.Context, []ai.ChatTurn, any) (map[string]any, error) {
	if m.calls >= len(m.replies) {
		return map[string]any{"content": "done"}, nil
	}
	reply := m.replies[m.calls]
	m.calls++
	return reply, nil
}

type stubSearcher struct{ hits []catalog.SearchHit }

func (s stubSearcher) SearchDocuments(context.Context, string, int) ([]catalog.SearchHit, error) {
	return s.hits, nil
}

func testCatalog() *config.MetricsCatalog {
	return &config.MetricsCatalog{Codes: []string{"gdp_usd", "population"}, ByCode: map[string]config.MetricDefinition{
		"gdp_usd":    {MetricCode: "gdp_usd", MetricName: "GDP"},
		"population": {MetricCode: "population", MetricName: "Population"},
	}}
}

func objectiveReply(calls ...map[string]any) map[string]any {
	raw := make([]any, 0, len(calls))
	for _, call := range calls {
		raw = append(raw, call)
	}
	return map[string]any{"content": nil, "tool_calls": raw}
}

func toolCall(id, name string, args map[string]any) map[string]any {
	encoded, _ := json.Marshal(args)
	return map[string]any{"id": id, "type": "function", "function": map[string]any{"name": name, "arguments": string(encoded)}}
}

func TestObjectiveRoutesToListMetrics(t *testing.T) {
	model := &queuedModel{replies: []map[string]any{
		{"content": `{"intent":"objective"}`},
		objectiveReply(toolCall("call_1", "list_metrics", map[string]any{})),
		{"content": "Two metrics are available."},
	}}
	rag := NewRagAnswerer(stubSearcher{}, model, 5, "", slog.New(slog.NewTextHandler(io.Discard, nil)), 0, 1000)
	orchestrator := NewOrchestrator(model, rag, nil, testCatalog(), &config.EntitySeed{Entities: []config.EntitySeedRow{{EntityCode: "USA", EntityName: "United States"}}}, slog.New(slog.NewTextHandler(io.Discard, nil)))
	history := []ai.ChatTurn{}
	result, err := orchestrator.Answer(context.Background(), "which metrics?", &history)
	if err != nil {
		t.Fatal(err)
	}
	if result.Intent != IntentObjective || result.Text != "Two metrics are available." {
		t.Fatalf("result = %+v", result)
	}
	if len(result.ToolCalls) != 1 || result.ToolCalls[0].Tool != "list_metrics" || result.ToolCalls[0].Status != "ok" {
		t.Fatalf("tool calls = %+v", result.ToolCalls)
	}
	if result.ToolCalls[0].Rows == nil || *result.ToolCalls[0].Rows != 2 {
		t.Fatalf("rows = %+v", result.ToolCalls[0].Rows)
	}
	if len(history) != 2 {
		t.Fatalf("history = %d", len(history))
	}
}

func TestInvalidToolCallRecorded(t *testing.T) {
	model := &queuedModel{replies: []map[string]any{
		{"content": `{"intent":"objective"}`},
		objectiveReply(toolCall("call_1", "get_series", map[string]any{"entity": "USA"})),
		{"content": "I cannot answer."},
	}}
	rag := NewRagAnswerer(stubSearcher{}, model, 5, "", slog.New(slog.NewTextHandler(io.Discard, nil)), 0, 1000)
	orchestrator := NewOrchestrator(model, rag, nil, testCatalog(), &config.EntitySeed{}, slog.New(slog.NewTextHandler(io.Discard, nil)))
	result, err := orchestrator.Answer(context.Background(), "get gdp", nil)
	if err != nil {
		t.Fatal(err)
	}
	if len(result.ToolCalls) != 1 || result.ToolCalls[0].Status != "invalid" {
		t.Fatalf("tool calls = %+v", result.ToolCalls)
	}
	if result.ToolCalls[0].Error == nil || *result.ToolCalls[0].Error != "Tool requires non-empty string parameter 'metric'." {
		t.Fatalf("error = %v", result.ToolCalls[0].Error)
	}
}

func TestSubjectiveUsesRag(t *testing.T) {
	model := &queuedModel{replies: []map[string]any{
		{"content": `{"intent":"subjective"}`},
		{"content": "GDP is a measure of output [gdp_usd]."},
	}}
	searcher := stubSearcher{hits: []catalog.SearchHit{{DocKey: "gdp_usd", DocType: "metric", Content: "Gross domestic product", Similarity: 0.9}}}
	rag := NewRagAnswerer(searcher, model, 5, "", slog.New(slog.NewTextHandler(io.Discard, nil)), 0, 1000)
	orchestrator := NewOrchestrator(model, rag, nil, testCatalog(), &config.EntitySeed{}, slog.New(slog.NewTextHandler(io.Discard, nil)))
	history := []ai.ChatTurn{}
	result, err := orchestrator.Answer(context.Background(), "What is GDP?", &history)
	if err != nil {
		t.Fatal(err)
	}
	if result.Intent != IntentSubjective || result.Text != "GDP is a measure of output [gdp_usd]." {
		t.Fatalf("result = %+v", result)
	}
	if len(result.Sources) != 1 || result.Sources[0] != "gdp_usd" {
		t.Fatalf("sources = %+v", result.Sources)
	}
	if len(result.ToolCalls) != 0 {
		t.Fatalf("tool calls = %+v", result.ToolCalls)
	}
}
