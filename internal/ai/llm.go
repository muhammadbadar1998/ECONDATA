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

var retryableStatuses = map[int]struct{}{408: {}, 409: {}, 425: {}, 429: {}, 500: {}, 502: {}, 503: {}, 504: {}}

// LLMClient is a provider-agnostic OpenAI-wire chat client.
type LLMClient struct {
	Client      *http.Client
	Logger      *slog.Logger
	BaseURL     string
	APIKey      string
	Model       string
	Timeout     time.Duration
	Temperature float64
	MaxTokens   int
	MaxRetries  int
	Delay       func(time.Duration)
}

// NewLLMClient constructs a chat client from config.
func NewLLMClient(cfg config.AppConfig, client *http.Client, logger *slog.Logger) *LLMClient {
	return &LLMClient{
		Client:      client,
		Logger:      logger,
		BaseURL:     strings.TrimRight(cfg.LLMBaseURL, "/"),
		APIKey:      cfg.LLMAPiKey,
		Model:       cfg.LLMModel,
		Timeout:     time.Duration(cfg.LLMTimeout) * time.Second,
		Temperature: cfg.LLMTemperature,
		MaxTokens:   cfg.LLMMaxTokens,
		MaxRetries:  3,
		Delay:       func(d time.Duration) { time.Sleep(d) },
	}
}

// ModelName returns the configured model.
func (c *LLMClient) ModelName() string { return c.Model }

// ChatURL is the OpenAI-compatible completion route.
func (c *LLMClient) ChatURL() string { return c.BaseURL + "/chat/completions" }

// BuildPayload builds the request object.
func (c *LLMClient) BuildPayload(messages []ChatTurn, tools any) map[string]any {
	serialized := make([]map[string]any, 0, len(messages))
	for _, message := range messages {
		entry := map[string]any{"role": message.Role, "content": message.Content}
		if message.ToolCallID != nil && *message.ToolCallID != "" {
			entry["tool_call_id"] = *message.ToolCallID
		}
		if len(message.ToolCalls) > 0 {
			var calls any
			if json.Unmarshal(message.ToolCalls, &calls) == nil {
				entry["tool_calls"] = calls
			}
		}
		serialized = append(serialized, entry)
	}
	payload := map[string]any{
		"model":       c.Model,
		"messages":    serialized,
		"temperature": c.Temperature,
		"stream":      false,
	}
	if c.MaxTokens > 0 {
		payload["max_tokens"] = c.MaxTokens
	}
	if tools != nil {
		payload["tools"] = tools
	}
	return payload
}

// VerifyConnectivity checks /models.
func (c *LLMClient) VerifyConnectivity(ctx context.Context) (bool, error) {
	reqCtx, cancel := context.WithTimeout(ctx, c.Timeout)
	defer cancel()
	req, _ := http.NewRequestWithContext(reqCtx, http.MethodGet, c.BaseURL+"/models", nil)
	c.applyAuth(req)
	resp, err := c.Client.Do(req)
	if err != nil {
		c.Logger.Error("LLM endpoint unreachable", "base", c.BaseURL, "error", err)
		return false, nil
	}
	defer resp.Body.Close()
	if resp.StatusCode == 401 || resp.StatusCode == 403 || resp.StatusCode == 404 {
		c.Logger.Warn("GET /models returned a not-ready status", "base", c.BaseURL, "status", resp.StatusCode)
		return false, nil
	}
	if resp.StatusCode >= 400 {
		c.Logger.Warn("GET /models returned an error; endpoint may not implement it", "base", c.BaseURL, "status", resp.StatusCode)
		return true, nil
	}
	body, _ := io.ReadAll(resp.Body)
	listed := map[string]struct{}{}
	var payload struct {
		Data []struct {
			ID string `json:"id"`
		} `json:"data"`
	}
	if json.Unmarshal(body, &payload) == nil {
		for _, model := range payload.Data {
			listed[model.ID] = struct{}{}
		}
	}
	if len(listed) > 0 {
		if _, ok := listed[c.Model]; !ok {
			names := make([]string, 0, len(listed))
			for name := range listed {
				names = append(names, name)
			}
			sort.Strings(names)
			if len(names) > 10 {
				names = names[:10]
			}
			c.Logger.Warn("LLM model is not listed", "model", c.Model, "base", c.BaseURL, "listed", strings.Join(names, ", "))
		}
	}
	return true, nil
}

// Chat sends a chat completion and returns the assistant message object.
func (c *LLMClient) Chat(ctx context.Context, messages []ChatTurn, tools any) (map[string]any, error) {
	payload, _ := json.Marshal(c.BuildPayload(messages, tools))
	lastError := ""
	for attempt := 1; attempt <= c.MaxRetries; attempt++ {
		status, body, err := c.post(ctx, payload)
		if err != nil {
			if ctx.Err() != nil {
				return nil, ctx.Err()
			}
			lastError = fmt.Sprintf("cannot reach the LLM endpoint at %s (%s)", c.BaseURL, err)
			c.Logger.Warn("LLM attempt failed", "attempt", attempt, "max", c.MaxRetries, "error", err)
			if attempt < c.MaxRetries {
				c.Delay(time.Duration(1<<attempt) * time.Second)
			}
			continue
		}
		switch {
		case status == 401 || status == 403:
			return nil, &LLMException{Message: fmt.Sprintf("LLM endpoint %s rejected the credentials (HTTP %d). Check LLM_API_KEY (it may be unset or wrong for this server).", c.BaseURL, status)}
		case status == 404:
			return nil, &LLMException{Message: fmt.Sprintf("LLM endpoint %s has no /chat/completions route (HTTP 404). Check LLM_BASE_URL points at the OpenAI-compatible root (usually .../v1).", c.BaseURL)}
		case status >= 400:
			if _, retryable := retryableStatuses[status]; !retryable {
				return nil, &LLMException{Message: fmt.Sprintf("LLM request failed with HTTP %d: %s", status, safeDetail(body))}
			}
			lastError = fmt.Sprintf("HTTP %d: %s", status, safeDetail(body))
			c.Logger.Warn("LLM attempt failed", "attempt", attempt, "max", c.MaxRetries, "detail", lastError)
		default:
			message, err := parseMessage(c.BaseURL, c.Model, body)
			if err != nil {
				return nil, err
			}
			return message, nil
		}
		if attempt < c.MaxRetries {
			c.Delay(time.Duration(1<<attempt) * time.Second)
		}
	}
	return nil, &LLMException{Message: fmt.Sprintf("LLM request to %s failed after %d attempts (%s). Is the endpoint running and is LLM_MODEL='%s' available (`ollama pull <model>` for a local Ollama server)?", c.BaseURL, c.MaxRetries, lastError, c.Model)}
}

func (c *LLMClient) post(ctx context.Context, payload []byte) (int, string, error) {
	reqCtx, cancel := context.WithTimeout(ctx, c.Timeout)
	defer cancel()
	req, _ := http.NewRequestWithContext(reqCtx, http.MethodPost, c.ChatURL(), bytes.NewReader(payload))
	req.Header.Set("Content-Type", "application/json; charset=utf-8")
	c.applyAuth(req)
	resp, err := c.Client.Do(req)
	if err != nil {
		return 0, "", err
	}
	defer resp.Body.Close()
	body, err := io.ReadAll(resp.Body)
	if err != nil {
		return resp.StatusCode, "", err
	}
	return resp.StatusCode, string(body), nil
}

func (c *LLMClient) applyAuth(req *http.Request) {
	if c.APIKey != "" {
		req.Header.Set("Authorization", "Bearer "+c.APIKey)
	}
}

func parseMessage(baseURL, model, body string) (map[string]any, error) {
	decoder := json.NewDecoder(strings.NewReader(body))
	decoder.UseNumber()
	var root any
	if err := decoder.Decode(&root); err != nil {
		return nil, &LLMException{Message: fmt.Sprintf("LLM endpoint %s returned a non-JSON body: %s", baseURL, err)}
	}
	object, ok := root.(map[string]any)
	if !ok {
		return nil, &LLMException{Message: fmt.Sprintf("LLM endpoint %s returned %T, expected an object.", baseURL, root)}
	}
	choices, _ := object["choices"].([]any)
	hasChoices := len(choices) > 0
	if errorValue, ok := object["error"]; ok && !hasChoices {
		detail := fmt.Sprint(errorValue)
		if errorObject, ok := errorValue.(map[string]any); ok {
			if message, ok := errorObject["message"].(string); ok {
				detail = message
			}
		}
		return nil, &LLMException{Message: "LLM endpoint returned an error: " + detail}
	}
	if !hasChoices {
		keys := make([]string, 0, len(object))
		for key := range object {
			keys = append(keys, key)
		}
		sort.Strings(keys)
		return nil, &LLMException{Message: fmt.Sprintf("LLM endpoint %s returned no choices (keys: %s). Is '%s' a chat-capable model?", baseURL, strings.Join(keys, ", "), model)}
	}
	first, ok := choices[0].(map[string]any)
	if !ok {
		return nil, &LLMException{Message: fmt.Sprintf("LLM response choice[0] has no 'message' object: %v", choices[0])}
	}
	message, ok := first["message"].(map[string]any)
	if !ok {
		return nil, &LLMException{Message: fmt.Sprintf("LLM response choice[0] has no 'message' object: %v", choices[0])}
	}
	return message, nil
}

func safeDetail(body string) string {
	collapsed := strings.Join(strings.Fields(body), " ")
	if collapsed == "" {
		return "no response body"
	}
	if len(collapsed) > 300 {
		return collapsed[:300]
	}
	return collapsed
}
