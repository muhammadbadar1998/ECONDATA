package api

import (
	"context"
	"encoding/json"
	"net/http"

	"github.com/muhammadbadar1998/econdata/internal/ai"
	"github.com/muhammadbadar1998/econdata/internal/chat"
)

// ChatTurnDTO is one history turn on the wire.
type ChatTurnDTO struct {
	Role    string `json:"role"`
	Content string `json:"content"`
}

// ChatRequest is the incoming chat body.
type ChatRequest struct {
	Question string        `json:"question"`
	History  []ChatTurnDTO `json:"history"`
}

// ChatToolCallDTO is the wire shape of a recorded tool call.
type ChatToolCallDTO struct {
	Tool      string  `json:"tool"`
	Arguments any     `json:"arguments"`
	Status    string  `json:"status"`
	Rows      *int    `json:"rows"`
	Error     *string `json:"error"`
}

// ChatResponse is the outgoing chat body.
type ChatResponse struct {
	Answer    string            `json:"answer"`
	Intent    string            `json:"intent"`
	Sources   []string          `json:"sources"`
	ToolsUsed []string          `json:"toolsUsed"`
	ToolCalls []ChatToolCallDTO `json:"toolCalls"`
}

// ChatService answers chat questions.
type ChatService struct {
	Orchestrator *chat.Orchestrator
}

// Answer converts orchestrator errors into an intent=error answer.
func (s *ChatService) Answer(ctx context.Context, question string, history []ai.ChatTurn) ChatResponse {
	result, err := s.Orchestrator.Answer(ctx, question, &history)
	if err != nil {
		if _, ok := err.(*ai.LLMException); ok {
			return ChatResponse{Answer: "The assistant is unavailable right now. " + err.Error(), Intent: "error", Sources: []string{}, ToolsUsed: []string{}, ToolCalls: []ChatToolCallDTO{}}
		}
		if _, ok := err.(*ai.EmbeddingException); ok {
			return ChatResponse{Answer: "The assistant is unavailable right now. " + err.Error(), Intent: "error", Sources: []string{}, ToolsUsed: []string{}, ToolCalls: []ChatToolCallDTO{}}
		}
		return ChatResponse{Answer: "The assistant is unavailable right now. " + err.Error(), Intent: "error", Sources: []string{}, ToolsUsed: []string{}, ToolCalls: []ChatToolCallDTO{}}
	}
	toolsUsed := make([]string, 0, len(result.ToolCalls))
	calls := make([]ChatToolCallDTO, 0, len(result.ToolCalls))
	for _, call := range result.ToolCalls {
		toolsUsed = append(toolsUsed, call.Tool)
		calls = append(calls, ChatToolCallDTO{Tool: call.Tool, Arguments: call.Arguments, Status: call.Status, Rows: call.Rows, Error: call.Error})
	}
	sources := result.Sources
	if sources == nil {
		sources = []string{}
	}
	return ChatResponse{Answer: result.Text, Intent: string(result.Intent), Sources: sources, ToolsUsed: toolsUsed, ToolCalls: calls}
}

func (s *Server) chatEndpoint(w http.ResponseWriter, r *http.Request) {
	var request ChatRequest
	if err := json.NewDecoder(r.Body).Decode(&request); err != nil {
		writeError(w, http.StatusBadRequest, "invalid JSON body")
		return
	}
	if request.Question == "" {
		writeError(w, http.StatusBadRequest, "question is required")
		return
	}
	if s.Chat == nil {
		writeJSON(w, http.StatusServiceUnavailable, ChatResponse{Answer: "The assistant is unavailable right now.", Intent: "error", Sources: []string{}, ToolsUsed: []string{}, ToolCalls: []ChatToolCallDTO{}})
		return
	}
	history := make([]ai.ChatTurn, 0, len(request.History))
	for _, turn := range request.History {
		history = append(history, ai.ChatTurn{Role: turn.Role, Content: turn.Content})
	}
	response := s.Chat.Answer(r.Context(), request.Question, history)
	status := http.StatusOK
	if response.Intent == "error" {
		status = http.StatusServiceUnavailable
	}
	writeJSON(w, status, response)
}
