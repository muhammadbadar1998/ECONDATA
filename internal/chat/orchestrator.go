package chat

import (
	"context"
	"encoding/json"
	"fmt"
	"log/slog"
	"math"
	"strings"

	"github.com/muhammadbadar1998/econdata/internal/ai"
	"github.com/muhammadbadar1998/econdata/internal/analytics"
	"github.com/muhammadbadar1998/econdata/internal/config"
)

// ChatLimits are the product limits for the tool-first loop.
const (
	MaxToolIterations        = 3
	ObjectiveHistoryMessages = 10
	LatestSnapshotRows       = 20
	DefaultRankLimit         = 10
	MaxRankLimit             = 100
)

// Orchestrator classifies intent and routes to tools or RAG.
type Orchestrator struct {
	LLM       ai.ChatModel
	RAG       *RagAnswerer
	Analytics *analytics.Service
	Catalog   *config.MetricsCatalog
	Seed      *config.EntitySeed
	Logger    *slog.Logger
}

// NewOrchestrator constructs a chat orchestrator.
func NewOrchestrator(llm ai.ChatModel, rag *RagAnswerer, analyticsService *analytics.Service, catalog *config.MetricsCatalog, seed *config.EntitySeed, logger *slog.Logger) *Orchestrator {
	return &Orchestrator{LLM: llm, RAG: rag, Analytics: analyticsService, Catalog: catalog, Seed: seed, Logger: logger}
}

// Answer answers one question.
func (o *Orchestrator) Answer(ctx context.Context, question string, history *[]ai.ChatTurn) (Result, error) {
	trimmed := strings.TrimSpace(question)
	if trimmed == "" {
		return Result{Intent: IntentSubjective, Sources: []string{}, ToolCalls: []ToolCallRecord{}}, nil
	}
	intent, err := o.classify(ctx, trimmed)
	if err != nil {
		return Result{}, err
	}
	if intent == IntentObjective {
		return o.answerObjective(ctx, trimmed, history)
	}
	return o.answerSubjective(ctx, trimmed, history)
}

func (o *Orchestrator) classify(ctx context.Context, question string) (Intent, error) {
	prompt := `You classify a user's question about an economic-data catalog into one of two intents.

Reply with exactly one JSON object and nothing else:
{"intent": "objective"} if the question asks for a specific number, value, ranking, comparison, or list that can be answered by querying the catalog (e.g. "what is the latest US GDP?", "compare GDP for USA and Germany", "which countries have the highest population?").

{"intent": "subjective"} if the question asks for a definition, explanation, overview, or anything that requires prose rather than a single lookup (e.g. "what is GDP?", "why did inflation rise?", "tell me about the catalog").

Do not include any other text.`
	messages := []ai.ChatTurn{
		{Role: "system", Content: "You are an intent classifier. Reply only with the JSON object."},
		{Role: "user", Content: prompt + "\n\nQUESTION: " + question},
	}
	message, err := o.LLM.Chat(ctx, messages, nil)
	if err != nil {
		if _, llmErr := err.(*ai.LLMException); llmErr {
			return "", err
		}
		o.Logger.Warn("intent classification failed; defaulting to subjective", "error", err)
		return IntentSubjective, nil
	}
	content := extractContent(message)
	var payload struct {
		Intent string `json:"intent"`
	}
	if json.Unmarshal([]byte(content), &payload) == nil && strings.EqualFold(strings.TrimSpace(payload.Intent), "objective") {
		return IntentObjective, nil
	}
	return IntentSubjective, nil
}

func (o *Orchestrator) answerSubjective(ctx context.Context, question string, history *[]ai.ChatTurn) (Result, error) {
	var prior []ai.ChatTurn
	if history != nil {
		prior = *history
	}
	text, docs, err := o.RAG.Answer(ctx, question, history)
	if err != nil {
		return Result{}, err
	}
	_ = prior
	sources := make([]string, 0, len(docs))
	documents := make([]map[string]any, 0, len(docs))
	for _, doc := range docs {
		sources = append(sources, doc.DocKey)
		metadata, _ := doc.Metadata.(map[string]any)
		documents = append(documents, map[string]any{
			"doc_key": doc.DocKey, "doc_type": doc.DocType, "content": doc.Content,
			"metadata": metadata, "similarity": doc.Similarity,
		})
	}
	return Result{Text: text, Intent: IntentSubjective, Sources: sources, ToolCalls: []ToolCallRecord{}, SourceDocuments: documents}, nil
}

func (o *Orchestrator) answerObjective(ctx context.Context, question string, history *[]ai.ChatTurn) (Result, error) {
	messages := []ai.ChatTurn{
		{Role: "system", Content: objectiveSystemPrompt()},
		{Role: "user", Content: question},
	}
	if history != nil {
		prior := tail(*history, ObjectiveHistoryMessages)
		if len(prior) > 0 {
			combined := make([]ai.ChatTurn, 0, len(messages)+len(prior))
			combined = append(combined, messages[0])
			combined = append(combined, prior...)
			combined = append(combined, messages[1])
			messages = combined
		}
	}
	tools := ToolDefinitions()
	records := make([]ToolCallRecord, 0)

	for iteration := 0; iteration < MaxToolIterations; iteration++ {
		message, err := o.LLM.Chat(ctx, messages, tools)
		if err != nil {
			return Result{}, err
		}
		calls := extractToolCalls(message)
		if len(calls) == 0 {
			text := extractContent(message)
			if text == "" {
				text = "The model returned an empty answer for this question."
			}
			if history != nil {
				*history = append(*history, ai.ChatTurn{Role: "user", Content: question}, ai.ChatTurn{Role: "assistant", Content: text})
			}
			return Result{Text: text, Intent: IntentObjective, Sources: []string{}, ToolCalls: records}, nil
		}
		if rawCalls, ok := message["tool_calls"]; ok {
			encoded, _ := json.Marshal(rawCalls)
			messages = append(messages, ai.ChatTurn{Role: "assistant", Content: extractContent(message), ToolCalls: encoded})
		}
		for _, call := range calls {
			validation := Validate(call.Name, call.Arguments)
			var result dispatchResult
			status := "ok"
			if validation.Valid {
				result = o.dispatch(ctx, call.Name, call.Arguments)
				if !result.OK {
					status = "failed"
				}
			} else {
				result = dispatchResult{Text: "Invalid call to " + call.Name + ": " + validation.Error, OK: false, Error: validation.Error}
				status = "invalid"
			}
			record := ToolCallRecord{Tool: call.Name, Arguments: call.Arguments, Status: status}
			if result.OK {
				rows := result.Rows
				record.Rows = &rows
			} else {
				errText := result.Error
				record.Error = &errText
			}
			records = append(records, record)
			messages = append(messages, ai.ChatTurn{Role: "tool", Content: result.Text, ToolCallID: &call.ID})
		}
	}
	return Result{Text: "The model did not produce a final answer after several attempts.", Intent: IntentObjective, Sources: []string{}, ToolCalls: records}, nil
}

type modelToolCall struct {
	ID        string
	Name      string
	Arguments map[string]any
}

func extractToolCalls(message map[string]any) []modelToolCall {
	raw, ok := message["tool_calls"].([]any)
	if !ok {
		return nil
	}
	calls := make([]modelToolCall, 0, len(raw))
	for _, item := range raw {
		entry, ok := item.(map[string]any)
		if !ok {
			continue
		}
		id, _ := entry["id"].(string)
		function, _ := entry["function"].(map[string]any)
		name, _ := function["name"].(string)
		if name == "" {
			continue
		}
		arguments := map[string]any{}
		switch value := function["arguments"].(type) {
		case string:
			if strings.TrimSpace(value) != "" {
				_ = json.Unmarshal([]byte(value), &arguments)
			}
		case map[string]any:
			arguments = value
		}
		calls = append(calls, modelToolCall{ID: id, Name: name, Arguments: arguments})
	}
	return calls
}

type dispatchResult struct {
	Text  string
	Rows  int
	OK    bool
	Error string
}

func (o *Orchestrator) dispatch(ctx context.Context, name string, args map[string]any) dispatchResult {
	switch name {
	case "get_series":
		points, err := o.Analytics.Series(ctx, getString(args, "entity"), getString(args, "metric"))
		if err != nil {
			return failure(name, err)
		}
		return dispatchResult{Text: formatSeries(points), Rows: len(points), OK: true}
	case "get_latest":
		entity := optString(args, "entity")
		metric := optString(args, "metric")
		category := optString(args, "category")
		rows, err := o.Analytics.LatestSnapshot(ctx, entity, metric, category, LatestSnapshotRows)
		if err != nil {
			return failure(name, err)
		}
		return dispatchResult{Text: formatSnapshot(rows), Rows: len(rows), OK: true}
	case "compare_entities":
		entities := getStringArray(args, "entities")
		points, err := o.Analytics.SeriesForEntities(ctx, getString(args, "metric"), entities)
		if err != nil {
			return failure(name, err)
		}
		return dispatchResult{Text: formatSeries(points), Rows: len(points), OK: true}
	case "rank_entities":
		rows, err := o.Analytics.RankEntities(ctx, getString(args, "metric"), getString(args, "direction"), getLimit(args))
		if err != nil {
			return failure(name, err)
		}
		return dispatchResult{Text: formatSnapshot(rows), Rows: len(rows), OK: true}
	case "list_metrics":
		items := make([]string, 0, len(o.Catalog.Codes))
		for _, code := range o.Catalog.Codes {
			name := code
			if metric, ok := o.Catalog.Get(code); ok {
				name = metric.MetricName
			}
			items = append(items, code+" — "+name)
		}
		return dispatchResult{Text: formatList(items), Rows: len(items), OK: true}
	case "list_entities":
		items := make([]string, 0, len(o.Seed.Entities))
		for _, entity := range o.Seed.Entities {
			items = append(items, entity.EntityCode+" — "+entity.EntityName)
		}
		return dispatchResult{Text: formatList(items), Rows: len(items), OK: true}
	default:
		return dispatchResult{Text: "Unknown tool " + name + ".", OK: false, Error: "Unknown tool " + name + "."}
	}
}

func failure(tool string, err error) dispatchResult {
	message := "Tool " + tool + " failed: " + err.Error() + "."
	return dispatchResult{Text: message, OK: false, Error: message}
}

func getString(args map[string]any, name string) string {
	value, _ := args[name].(string)
	return value
}

func optString(args map[string]any, name string) *string {
	value, ok := args[name].(string)
	if !ok {
		return nil
	}
	return &value
}

func getStringArray(args map[string]any, name string) []string {
	array, _ := args[name].([]any)
	result := make([]string, 0, len(array))
	for _, item := range array {
		value, ok := item.(string)
		if ok && strings.TrimSpace(value) != "" {
			result = append(result, value)
		}
	}
	return result
}

func getLimit(args map[string]any) int {
	switch value := args["limit"].(type) {
	case json.Number:
		if n, err := value.Int64(); err == nil && n > 0 {
			return clampInt(int(n), 1, MaxRankLimit)
		}
	case float64:
		if value > 0 {
			return clampInt(int(value), 1, MaxRankLimit)
		}
	}
	return DefaultRankLimit
}

func clampInt(value, low, high int) int {
	if value < low {
		return low
	}
	if value > high {
		return high
	}
	return value
}

func formatSeries(points []analytics.SeriesPoint) string {
	if len(points) == 0 {
		return "No data found for the requested entity/metric."
	}
	lines := make([]string, 0, len(points))
	for _, point := range points {
		unit := ""
		if point.Unit != nil {
			unit = *point.Unit
		}
		lines = append(lines, strings.TrimRight(fmt.Sprintf("%s %s: %s %s", point.EntityCode, point.Period, gFormat(point.Value), unit), " "))
	}
	return strings.Join(lines, "\n")
}

func formatSnapshot(rows []analytics.LatestSnapshotRow) string {
	if len(rows) == 0 {
		return "No data found for the requested criteria."
	}
	lines := make([]string, 0, len(rows))
	for _, row := range rows {
		lines = append(lines, strings.TrimRight(fmt.Sprintf("%s (%s): %s %s as of %s", row.CountryCode, row.MetricCode, gFormat(row.Value), row.BaseUnit, row.Period), " "))
	}
	return strings.Join(lines, "\n")
}

func formatList(items []string) string {
	if len(items) == 0 {
		return "(none)"
	}
	return strings.Join(items, "\n")
}

func gFormat(value float64) string {
	absolute := math.Abs(value)
	if value != 0 && (absolute >= 1e15 || absolute < 1e-4) {
		return strings.ToUpper(fmt.Sprintf("%E", value))
	}
	if value == math.Trunc(value) {
		return fmt.Sprintf("%.0f", value)
	}
	return strings.TrimRight(strings.TrimRight(fmt.Sprintf("%.15f", value), "0"), ".")
}

func objectiveSystemPrompt() string {
	return "You answer objective questions about an economic-data catalog ONLY by calling the available\n" +
		"tools with their exact parameter names. You never author SQL, never recall figures from\n" +
		"memory, and never estimate.\n\n" +
		"Available tools: " + strings.Join(ToolNames, ", ") + ".\n\n" +
		"Rules:\n" +
		"1. Pick the single tool that best answers the question and call it with validated parameters.\n" +
		"2. If a tool returns no data, say the catalog does not cover that combination; do not guess.\n" +
		"3. If multiple lookups are needed, call one tool at a time and incorporate each result.\n" +
		"4. When you have enough information, give the final answer as plain text, citing the values\n" +
		"   exactly as returned by the tools. Preserve units exactly.\n" +
		"5. Be concise."
}
