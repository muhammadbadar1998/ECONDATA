package chat

import (
	"context"
	"log/slog"
	"strings"

	"github.com/muhammadbadar1998/econdata/internal/ai"
	"github.com/muhammadbadar1998/econdata/internal/catalog"
)

// NoContextAnswer is returned when retrieval finds nothing.
const NoContextAnswer = "I don't have any catalog data that covers that question. " +
	"I can only answer from the embedded economic catalog: metric definitions, " +
	"country/region entities, and per-country series summaries (latest, min, max, " +
	"and the most recent observations). Try naming a metric (e.g. GDP, inflation, " +
	"population) and a country or region."

// DefaultSystemPrompt is the grounded RAG system prompt.
const DefaultSystemPrompt = `You are a precise assistant for an economic-data catalog of country-level macroeconomic indicators (source: DBnomics / World Bank, stored in a local SQLite catalog).

Answer ONLY from the CONTEXT DOCUMENTS supplied in the user message.

Rules:
1. Use only numbers, units, years, entities, and definitions that appear in the context. Never invent, estimate, extrapolate, or recall a figure from memory.
2. If the context does not contain the answer, say so plainly and state what is missing. A clear "the catalog does not cover that" is always better than a guess.
3. The context contains, per (entity, metric) pair: observation count and year range, the latest value, the minimum and maximum with their years, and the most recent observations. Arbitrary historical years outside those recent points, and cross-entity aggregates or rankings, are NOT available. Say so instead of computing or guessing them.
4. Preserve the given units exactly (e.g. "Current US$", "%"). Quote values with thousands separators as shown in the context.
5. Cite every document you use by its doc_key in square brackets, e.g. [USA|gdp_usd]. Add no citations for facts not drawn from the context.
6. Be concise: a short paragraph or a compact list, no preamble.`

// DocumentSearcher retrieves catalog documents.
type DocumentSearcher interface {
	SearchDocuments(ctx context.Context, query string, k int) ([]catalog.SearchHit, error)
}

// RagAnswerer answers from retrieved documents.
type RagAnswerer struct {
	Searcher        DocumentSearcher
	LLM             ai.ChatModel
	K               int
	MinSimilarity   float64
	MaxContextChars int
	SystemPrompt    string
	Logger          *slog.Logger
}

// NewRagAnswerer constructs a RAG answerer.
func NewRagAnswerer(searcher DocumentSearcher, llm ai.ChatModel, k int, systemPrompt string, logger *slog.Logger, minSimilarity float64, maxContextChars int) *RagAnswerer {
	if k <= 0 {
		k = 8
	}
	if systemPrompt == "" {
		systemPrompt = DefaultSystemPrompt
	}
	if maxContextChars <= 0 {
		maxContextChars = 12000
	}
	if minSimilarity < 0 {
		minSimilarity = 0
	}
	if minSimilarity > 1 {
		minSimilarity = 1
	}
	return &RagAnswerer{Searcher: searcher, LLM: llm, K: k, MinSimilarity: minSimilarity, MaxContextChars: maxContextChars, SystemPrompt: systemPrompt, Logger: logger}
}

// Retrieve returns documents above the similarity floor.
func (r *RagAnswerer) Retrieve(ctx context.Context, question string, k *int) ([]catalog.SearchHit, error) {
	if strings.TrimSpace(question) == "" {
		return nil, nil
	}
	limit := r.K
	if k != nil {
		limit = *k
	}
	results, err := r.Searcher.SearchDocuments(ctx, strings.TrimSpace(question), limit)
	if err != nil {
		return nil, err
	}
	filtered := make([]catalog.SearchHit, 0, len(results))
	for _, hit := range results {
		if hit.Similarity >= r.MinSimilarity {
			filtered = append(filtered, hit)
		}
	}
	return filtered, nil
}

// FormatContext renders retrieved documents for the model.
func FormatContext(docs []catalog.SearchHit, maxChars int) string {
	if maxChars <= 0 {
		maxChars = int(^uint(0) >> 1)
	}
	blocks := make([]string, 0, len(docs))
	for index, doc := range docs {
		blocks = append(blocks, "["+itoa(index+1)+"] doc_key="+doc.DocKey+" doc_type="+doc.DocType+"\n"+strings.TrimSpace(doc.Content))
	}
	text := "CONTEXT DOCUMENTS:\n\n" + strings.Join(blocks, "\n\n")
	if len(text) > maxChars {
		return text[:maxChars]
	}
	return text
}

// BuildMessages composes the RAG message list.
func (r *RagAnswerer) BuildMessages(question string, docs []catalog.SearchHit, history []ai.ChatTurn) []ai.ChatTurn {
	messages := []ai.ChatTurn{
		{Role: "system", Content: r.SystemPrompt},
		{Role: "user", Content: FormatContext(docs, r.MaxContextChars)},
	}
	messages = append(messages, tail(history, 20)...)
	messages = append(messages, ai.ChatTurn{Role: "user", Content: question})
	return messages
}

// Answer retrieves and answers one question.
func (r *RagAnswerer) Answer(ctx context.Context, question string, history *[]ai.ChatTurn) (string, []catalog.SearchHit, error) {
	trimmed := strings.TrimSpace(question)
	if trimmed == "" {
		return "", nil, nil
	}
	docs, err := r.Retrieve(ctx, trimmed, nil)
	if err != nil {
		return "", nil, err
	}
	if len(docs) == 0 {
		return NoContextAnswer, nil, nil
	}
	var prior []ai.ChatTurn
	if history != nil {
		prior = *history
	}
	message, err := r.LLM.Chat(ctx, r.BuildMessages(trimmed, docs, prior), nil)
	if err != nil {
		return "", nil, err
	}
	text := extractContent(message)
	if text == "" {
		text = "The model returned an empty answer for this question."
	}
	if history != nil {
		*history = append(*history, ai.ChatTurn{Role: "user", Content: trimmed}, ai.ChatTurn{Role: "assistant", Content: text})
	}
	return text, docs, nil
}

func extractContent(message map[string]any) string {
	content, ok := message["content"].(string)
	if !ok {
		return ""
	}
	return strings.TrimSpace(content)
}

func tail(history []ai.ChatTurn, maxMessages int) []ai.ChatTurn {
	filtered := make([]ai.ChatTurn, 0, len(history))
	for _, turn := range history {
		if turn.Role != "" {
			filtered = append(filtered, turn)
		}
	}
	if maxMessages > 0 && len(filtered) > maxMessages {
		return filtered[len(filtered)-maxMessages:]
	}
	return filtered
}

func itoa(n int) string {
	if n == 0 {
		return "0"
	}
	digits := []byte{}
	for n > 0 {
		digits = append([]byte{byte('0' + n%10)}, digits...)
		n /= 10
	}
	return string(digits)
}
