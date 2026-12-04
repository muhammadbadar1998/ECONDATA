package chat

import "testing"

func TestValidateExactMessages(t *testing.T) {
	cases := []struct {
		name string
		tool string
		args map[string]any
		want string
	}{
		{"unknown", "nope", map[string]any{}, "Unknown tool 'nope'. Available: get_series, get_latest, compare_entities, rank_entities, list_metrics, list_entities."},
		{"missing entity", "get_series", map[string]any{"metric": "gdp_usd"}, "Tool requires non-empty string parameter 'entity'."},
		{"blank metric", "get_series", map[string]any{"entity": "USA", "metric": "  "}, "Tool requires non-empty string parameter 'metric'."},
		{"compare missing metric", "compare_entities", map[string]any{"entities": []any{"USA"}}, "Tool requires non-empty string parameter 'metric'."},
		{"compare missing entities", "compare_entities", map[string]any{"metric": "gdp_usd"}, "Tool requires non-empty array parameter 'entities'."},
		{"compare empty entities", "compare_entities", map[string]any{"metric": "gdp_usd", "entities": []any{}}, "Tool requires non-empty array parameter 'entities'."},
		{"rank direction", "rank_entities", map[string]any{"metric": "gdp_usd", "direction": "sideways"}, "rank_entities requires direction 'asc' or 'desc'."},
	}
	for _, tc := range cases {
		t.Run(tc.name, func(t *testing.T) {
			result := Validate(tc.tool, tc.args)
			if result.Valid {
				t.Fatal("expected invalid")
			}
			if result.Error != tc.want {
				t.Fatalf("error = %q, want %q", result.Error, tc.want)
			}
		})
	}
}

func TestValidateValid(t *testing.T) {
	for _, tc := range []struct {
		tool string
		args map[string]any
	}{
		{"get_series", map[string]any{"entity": "USA", "metric": "gdp_usd"}},
		{"compare_entities", map[string]any{"metric": "gdp_usd", "entities": []any{"USA", "DEU"}}},
		{"rank_entities", map[string]any{"metric": "gdp_usd", "direction": "DESC"}},
		{"get_latest", map[string]any{}},
		{"list_metrics", map[string]any{}},
		{"list_entities", nil},
	} {
		if result := Validate(tc.tool, tc.args); !result.Valid {
			t.Fatalf("%s: %s", tc.tool, result.Error)
		}
	}
}

func TestToolDefinitionsShape(t *testing.T) {
	tools := ToolDefinitions()
	if len(tools) != len(ToolNames) {
		t.Fatalf("tools = %d, want %d", len(tools), len(ToolNames))
	}
	for i, raw := range tools {
		entry := raw.(map[string]any)
		fn := entry["function"].(map[string]any)
		if fn["name"] != ToolNames[i] {
			t.Fatalf("tool %d name = %v, want %s", i, fn["name"], ToolNames[i])
		}
		if fn["parameters"] == nil {
			t.Fatalf("tool %s missing parameters", fn["name"])
		}
	}
}
