package chat

// Intent is the classified question intent.
type Intent string

const (
	IntentSubjective Intent = "Subjective"
	IntentObjective  Intent = "Objective"
	IntentError      Intent = "error"
)

// ToolCallRecord is one auditable tool invocation.
type ToolCallRecord struct {
	Tool      string
	Arguments any
	Status    string
	Rows      *int
	Error     *string
}

// Result is the outcome of one chat turn.
type Result struct {
	Text            string
	Intent          Intent
	Sources         []string
	ToolCalls       []ToolCallRecord
	SourceDocuments []map[string]any
}

// ToolNames is the fixed set of tools.
var ToolNames = []string{"get_series", "get_latest", "compare_entities", "rank_entities", "list_metrics", "list_entities"}
