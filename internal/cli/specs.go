package cli

import (
	"fmt"
	"strings"
)

// Command names accepted by the CLI.
const (
	InitDB    = "init-db"
	CheckDB   = "check-db"
	Backup    = "backup"
	Doctor    = "doctor"
	Extract   = "extract"
	Lake      = "lake"
	Vectorize = "vectorize"
	Chat      = "chat"
)

// Description is a command plus its usage text.
type Description struct {
	Command     string
	Description string
}

// Descriptions lists commands in usage order.
var Descriptions = []Description{
	{InitDB, "Create the SQLite dbe_* schema and exit"},
	{CheckDB, "Verify the SQLite schema integrity and exit"},
	{Backup, "Copy the SQLite database to --to PATH"},
	{Doctor, "Readiness check (SDK, DB, schema, sqlite-vec, Ollama, LLM)"},
	{Extract, "Run the extract/transform/load pipeline"},
	{Lake, "Show bronze/silver Parquet tier state"},
	{Vectorize, "Build/refresh the semantic catalog"},
	{Chat, "Ask the catalog"},
}

// CommonFlags are accepted by every command.
var CommonFlags = map[string]struct{}{
	"config": {}, "output-dir": {}, "db-path": {}, "entities": {}, "vec": {}, "lake-dir": {},
}

// BooleanFlags never take a value.
var BooleanFlags = map[string]struct{}{
	"db": {}, "bronze": {}, "silver": {}, "reembed": {}, "show-sources": {}, "show-tools": {}, "dry-run": {},
}

type commandSpec struct {
	allowed  map[string]struct{}
	required map[string]struct{}
}

func set(values ...string) map[string]struct{} {
	m := make(map[string]struct{}, len(values))
	for _, v := range values {
		m[v] = struct{}{}
	}
	return m
}

var commandSpecs = map[string]commandSpec{
	InitDB:    {allowed: set("schema")},
	CheckDB:   {allowed: set()},
	Backup:    {allowed: set("to"), required: set("to")},
	Doctor:    {allowed: set()},
	Extract:   {allowed: set("metrics", "db", "bronze", "silver", "dry-run", "schema"), required: set("metrics")},
	Lake:      {allowed: set()},
	Vectorize: {allowed: set("reembed", "recent-points", "schema")},
	Chat:      {allowed: set("k", "show-sources", "show-tools", "system", "question")},
}

// ValidateOptions checks a parsed command's flags, returning an error message.
func ValidateOptions(command string, options *Arguments) error {
	spec, ok := commandSpecs[strings.ToLower(command)]
	if !ok {
		return nil
	}
	if options.SawSeparator {
		return fmt.Errorf("Unexpected '--'; put the command and its subcommand before any options.")
	}
	if repeated := options.Repeated(); len(repeated) > 0 {
		return fmt.Errorf("Option --%s was provided more than once.", repeated[0])
	}
	allowed := map[string]struct{}{}
	for k := range CommonFlags {
		allowed[k] = struct{}{}
	}
	for k := range spec.allowed {
		allowed[k] = struct{}{}
	}
	for _, flag := range options.Present() {
		if _, ok := allowed[flag]; !ok {
			return fmt.Errorf("Unknown option --%s for '%s'.", flag, command)
		}
		if _, boolean := BooleanFlags[flag]; !boolean && options.Value(flag, "") == "" && !options.Has(flag) {
			return fmt.Errorf("Option --%s requires a value.", flag)
		}
		if _, boolean := BooleanFlags[flag]; !boolean {
			value, present := options.values[flag]
			if !present || value == nil {
				return fmt.Errorf("Option --%s requires a value.", flag)
			}
		}
	}
	for required := range spec.required {
		if !options.Has(required) {
			return fmt.Errorf("Option --%s is required for '%s'.", required, command)
		}
	}
	return nil
}

// Usage prints the command table.
func Usage() string {
	var b strings.Builder
	b.WriteString("econdata <command> [options]\n\n")
	for _, entry := range Descriptions {
		usage := entry.Command
		if entry.Command == Lake {
			usage = "lake [status]"
		}
		b.WriteString(fmt.Sprintf("  %-36s %s\n", usage, entry.Description))
	}
	b.WriteString("\nCommon options: --config PATH --db-path PATH --entities PATH --vec PATH --output-dir DIR --lake-dir DIR --schema PATH\n")
	b.WriteString("Defaults: config=./config/metrics.json, db=./output/econdata.db, output=./output\n")
	return b.String()
}
