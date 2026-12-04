package chat

import "strings"

func objectSchema(required []string, properties map[string]any) map[string]any {
	req := make([]any, 0, len(required))
	for _, name := range required {
		req = append(req, name)
	}
	return map[string]any{
		"type":       "object",
		"properties": properties,
		"required":   req,
	}
}

func stringProp(description string) map[string]any {
	return map[string]any{"type": "string", "description": description}
}

// ToolDefinitions returns the OpenAI tool array.
func ToolDefinitions() []any {
	return []any{
		map[string]any{"type": "function", "function": map[string]any{
			"name":        "get_series",
			"description": "Get the full time series for one entity and metric (e.g. US GDP over time).",
			"parameters": objectSchema([]string{"entity", "metric"}, map[string]any{
				"entity": stringProp("The entity code, e.g. USA."),
				"metric": stringProp("The metric code, e.g. gdp_usd."),
			}),
		}},
		map[string]any{"type": "function", "function": map[string]any{
			"name":        "get_latest",
			"description": "Get the most recent value(s). Optionally filter by entity, metric, or category.",
			"parameters": objectSchema(nil, map[string]any{
				"entity":   stringProp("Optional entity code, e.g. USA."),
				"metric":   stringProp("Optional metric code, e.g. gdp_usd."),
				"category": stringProp("Optional category, e.g. historical."),
			}),
		}},
		map[string]any{"type": "function", "function": map[string]any{
			"name":        "compare_entities",
			"description": "Compare one metric across several entities (e.g. GDP for USA vs Germany vs France).",
			"parameters": objectSchema([]string{"metric", "entities"}, map[string]any{
				"metric":   stringProp("The metric code, e.g. gdp_usd."),
				"entities": map[string]any{"type": "array", "description": "Entity codes to compare, e.g. [\"USA\", \"DEU\"]."},
			}),
		}},
		map[string]any{"type": "function", "function": map[string]any{
			"name":        "rank_entities",
			"description": "Rank entities for one metric. Use direction 'desc' for highest/top/most/largest and 'asc' for lowest/bottom/least/smallest.",
			"parameters": objectSchema([]string{"metric", "direction"}, map[string]any{
				"metric":    stringProp("The metric code, e.g. population."),
				"direction": stringProp("Use 'desc' for highest or 'asc' for lowest."),
				"limit":     map[string]any{"type": "number", "description": "How many results to return, default 10."},
			}),
		}},
		map[string]any{"type": "function", "function": map[string]any{
			"name": "list_metrics", "description": "List available metrics in the catalog.",
			"parameters": objectSchema(nil, map[string]any{}),
		}},
		map[string]any{"type": "function", "function": map[string]any{
			"name": "list_entities", "description": "List available entities in the catalog.",
			"parameters": objectSchema(nil, map[string]any{}),
		}},
	}
}

// Validation is the result of validating a tool call.
type Validation struct {
	Valid bool
	Error string
	Tool  string
	Args  map[string]any
}

// Validate checks a model-produced call against the fixed tool set.
func Validate(name string, args map[string]any) Validation {
	if !contains(ToolNames, name) {
		return Validation{Error: "Unknown tool '" + name + "'. Available: " + strings.Join(ToolNames, ", ") + "."}
	}
	if args == nil {
		args = map[string]any{}
	}
	switch name {
	case "get_series":
		return requireStrings(name, args, "entity", "metric")
	case "compare_entities":
		if err := requireString(args, "metric"); err != "" {
			return Validation{Error: err}
		}
		array, ok := args["entities"].([]any)
		if !ok || len(array) == 0 {
			return Validation{Error: "Tool requires non-empty array parameter 'entities'."}
		}
		return Validation{Valid: true, Tool: name, Args: args}
	case "rank_entities":
		if err := requireString(args, "metric"); err != "" {
			return Validation{Error: "rank_entities requires a non-empty metric."}
		}
		direction, ok := args["direction"].(string)
		if !ok || (!strings.EqualFold(direction, "asc") && !strings.EqualFold(direction, "desc")) {
			return Validation{Error: "rank_entities requires direction 'asc' or 'desc'."}
		}
		return Validation{Valid: true, Tool: name, Args: args}
	default:
		return Validation{Valid: true, Tool: name, Args: args}
	}
}

func requireStrings(tool string, args map[string]any, names ...string) Validation {
	for _, name := range names {
		if err := requireString(args, name); err != "" {
			return Validation{Error: err}
		}
	}
	return Validation{Valid: true, Tool: tool, Args: args}
}

func requireString(args map[string]any, name string) string {
	value, ok := args[name].(string)
	if !ok || strings.TrimSpace(value) == "" {
		return "Tool requires non-empty string parameter '" + name + "'."
	}
	return ""
}

func contains(values []string, target string) bool {
	for _, value := range values {
		if value == target {
			return true
		}
	}
	return false
}
