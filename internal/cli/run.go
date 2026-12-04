package cli

import (
	"bufio"
	"context"
	"encoding/json"
	"fmt"
	"io"
	"log/slog"
	"net/http"
	"os"
	"os/signal"
	"path/filepath"
	"runtime"
	"sort"
	"strings"
	"syscall"
	"time"

	"github.com/muhammadbadar1998/econdata/internal/ai"
	"github.com/muhammadbadar1998/econdata/internal/analytics"
	"github.com/muhammadbadar1998/econdata/internal/catalog"
	"github.com/muhammadbadar1998/econdata/internal/chat"
	"github.com/muhammadbadar1998/econdata/internal/config"
	"github.com/muhammadbadar1998/econdata/internal/extract"
	"github.com/muhammadbadar1998/econdata/internal/logging"
	"github.com/muhammadbadar1998/econdata/internal/paths"
	"github.com/muhammadbadar1998/econdata/internal/pipeline"
	"github.com/muhammadbadar1998/econdata/internal/store"
)

const defaultSchemaPath = "sql/sqlite/schema.sql"

// Overrides are test seams for CLI side effects.
type Overrides struct {
	Source     extract.SeriesSource
	HTTPClient *http.Client
	Embedder   ai.Embedder
	LLM        ai.ChatModel
}

// Run executes the CLI and returns its exit code.
func Run(args []string, stdout, stderr io.Writer, overrides *Overrides) int {
	ctx, stop := signal.NotifyContext(context.Background(), os.Interrupt, syscall.SIGTERM)
	defer stop()
	return RunContext(ctx, args, stdout, stderr, overrides)
}

// RunContext executes the CLI with an explicit context (for tests).
func RunContext(ctx context.Context, args []string, stdout, stderr io.Writer, overrides *Overrides) int {
	if len(args) == 0 {
		fmt.Fprint(stdout, Usage())
		return 1
	}
	command := strings.ToLower(args[0])
	options := Parse(args, 1)
	if err := ValidateOptions(command, options); err != nil {
		fmt.Fprintln(stderr, err.Error())
		return 2
	}
	root := paths.RootFromCWD()
	cfg := buildConfig(root, options)
	level, unknown := logging.ParseLevel(cfg.LogLevel)
	logger, closeLogs := logging.New(logging.Options{
		OutputDir:    paths.Resolve(root, cfg.OutputDir),
		SolutionPath: logging.SolutionPath(root, os.Getenv("ECONDATA_LOG_DIR")),
		Basename:     "pipeline",
		MinLevel:     level,
		ConsoleOut:   stdout,
		ConsoleErr:   stderr,
	})
	defer closeLogs()
	if unknown {
		logger.Warn("Unknown LOG_LEVEL; using INFO", "level", cfg.LogLevel)
	}

	var code int
	switch command {
	case InitDB:
		code = initDB(cfg, root, options, stdout)
	case CheckDB:
		code = checkDB(cfg, root, stdout)
	case Backup:
		code = backupDB(cfg, root, options, stdout, stderr)
	case Doctor:
		code = doctor(ctx, cfg, root, stdout, overrides)
	case Extract:
		code = extractCommand(ctx, cfg, root, options, stdout, stderr, overrides, logger)
	case Lake:
		code = lakeCommand(ctx, cfg, root, options, stdout)
	case Vectorize:
		code = vectorizeCommand(ctx, cfg, root, options, stdout, stderr, overrides, logger)
	case Chat:
		code = chatCommand(ctx, cfg, root, options, stdout, stderr, overrides, logger)
	default:
		fmt.Fprintf(stderr, "Unknown command: %s\n", command)
		fmt.Fprint(stdout, Usage())
		code = 1
	}
	if ctx.Err() != nil {
		fmt.Fprintf(stderr, "Command '%s' cancelled.\n", command)
		return 130
	}
	return code
}

func buildConfig(root string, options *Arguments) config.AppConfig {
	overrides := map[string]string{}
	set := func(key, value string) {
		if value != "" {
			overrides[key] = paths.Resolve(root, value)
		}
	}
	set("CONFIG_PATH", options.Value("config", ""))
	set("OUTPUT_DIR", options.Value("output-dir", ""))
	set("ECONDATA_SQLITE_PATH", options.Value("db-path", ""))
	set("ECONDATA_ENTITIES_PATH", options.Value("entities", ""))
	set("ECONDATA_SQLITE_VEC_PATH", options.Value("vec", ""))
	set("ECONDATA_LAKE_DIR", options.Value("lake-dir", ""))
	return config.LoadWithOverrides(root, overrides)
}

func initDB(cfg config.AppConfig, root string, options *Arguments, stdout io.Writer) int {
	factory, err := store.NewFactory(paths.Resolve(root, cfg.SQLitePath))
	if err != nil {
		fmt.Fprintf(stdout, "Database schema initialization failed.\n")
		return 1
	}
	defer factory.Close()
	schema := paths.Resolve(root, options.Value("schema", defaultSchemaPath))
	initializer := store.NewSchemaInitializer(factory)
	if err := initializer.Initialize(schema); err != nil {
		fmt.Fprintln(stdout, "Database schema initialization failed.")
		return 1
	}
	// The vector table is created at runtime rather than in schema.sql.
	if db, err := factory.Open(); err == nil {
		_, _ = db.Exec("CREATE VIRTUAL TABLE IF NOT EXISTS dbe_embeddings_vec USING vec0(doc_id INTEGER PRIMARY KEY, embedding float[768] distance_metric=cosine)")
	}
	fmt.Fprintln(stdout, "Database schema initialized.")
	return 0
}

func checkDB(cfg config.AppConfig, root string, stdout io.Writer) int {
	factory, err := store.NewFactory(paths.Resolve(root, cfg.SQLitePath))
	if err != nil {
		fmt.Fprintf(stdout, "Database check failed: %s\n", err)
		return 1
	}
	defer factory.Close()
	ok, message := store.NewSchemaInitializer(factory).Verify()
	if ok {
		fmt.Fprintf(stdout, "Database OK (%s).\n", message)
		return 0
	}
	fmt.Fprintf(stdout, "Database check failed: %s\n", message)
	return 1
}

func backupDB(cfg config.AppConfig, root string, options *Arguments, stdout, stderr io.Writer) int {
	sourcePath := paths.Resolve(root, cfg.SQLitePath)
	if _, err := os.Stat(sourcePath); err != nil {
		fmt.Fprintf(stderr, "Database not found: %s\n", sourcePath)
		return 1
	}
	destination := paths.Resolve(root, options.Value("to", ""))
	if err := os.MkdirAll(filepath.Dir(destination), 0o755); err != nil {
		fmt.Fprintf(stderr, "Backup failed: %s\n", err)
		return 1
	}
	factory, err := store.NewFactory(sourcePath)
	if err != nil {
		fmt.Fprintf(stderr, "Backup failed: %s\n", err)
		return 1
	}
	defer factory.Close()
	db, err := factory.OpenReadOnlyRaw()
	if err != nil {
		fmt.Fprintf(stderr, "Backup failed: %s\n", err)
		return 1
	}
	if _, err := db.Exec("VACUUM INTO ?", destination); err != nil {
		fmt.Fprintf(stderr, "Backup failed: %s\n", err)
		return 1
	}
	fmt.Fprintf(stdout, "Backup written to %s.\n", destination)
	return 0
}

func doctor(ctx context.Context, cfg config.AppConfig, root string, stdout io.Writer, overrides *Overrides) int {
	type check struct{ name, diagnosis, detail string }
	checks := []check{}
	checks = append(checks, check{"runtime", "PASS", runtime.Version()})
	if _, err := config.LoadMetricsCatalog(paths.Resolve(root, cfg.MetricsConfigPath)); err != nil {
		checks = append(checks, check{"config", "BLOCKER", err.Error()})
	} else if _, err := config.LoadEntitySeed(paths.Resolve(root, cfg.EntitiesConfigPath)); err != nil {
		checks = append(checks, check{"config", "BLOCKER", err.Error()})
	} else {
		checks = append(checks, check{"config", "PASS", "metrics and entity seed loaded"})
	}

	dbPath := paths.Resolve(root, cfg.SQLitePath)
	if _, err := os.Stat(dbPath); err != nil {
		checks = append(checks, check{"database", "WARN", dbPath + " not found; run `init-db`"})
		checks = append(checks, check{"integrity", "WARN", "database absent"})
		checks = append(checks, check{"schema", "WARN", "database absent"})
		checks = append(checks, check{"vector", "WARN", "database absent"})
	} else {
		checks = append(checks, check{"database", "PASS", dbPath})
		factory, _ := store.NewFactory(dbPath)
		if factory != nil {
			defer factory.Close()
			if db, err := factory.OpenReadOnly(); err != nil {
				checks = append(checks, check{"integrity", "BLOCKER", err.Error()})
			} else {
				var integrity string
				if err := db.QueryRowContext(ctx, "PRAGMA integrity_check;").Scan(&integrity); err != nil {
					checks = append(checks, check{"integrity", "BLOCKER", err.Error()})
				} else if strings.EqualFold(integrity, "ok") {
					checks = append(checks, check{"integrity", "PASS", "integrity_check=" + integrity})
				} else {
					checks = append(checks, check{"integrity", "BLOCKER", "integrity_check=" + integrity})
				}
				var version string
				_ = db.QueryRowContext(ctx, "SELECT vec_version();").Scan(&version)
				if version != "" {
					checks = append(checks, check{"vector", "PASS", "sqlite-vec " + version})
				} else {
					checks = append(checks, check{"vector", "WARN", "sqlite-vec unavailable"})
				}
			}
			if ok, message := store.NewSchemaInitializer(factory).Verify(); ok {
				checks = append(checks, check{"schema", "PASS", "dbe_ tables present; snapshot view current"})
			} else {
				checks = append(checks, check{"schema", "BLOCKER", message})
			}
		}
	}

	lake := paths.ResolveLake(root, cfg.LakeDir)
	tiers := []string{}
	if lake.BronzeExists() {
		tiers = append(tiers, "bronze")
	}
	if lake.SilverExists() {
		tiers = append(tiers, "silver")
	}
	if len(tiers) == 0 {
		checks = append(checks, check{"lake", "WARN", "no Parquet tiers at " + lake.LakeDir + "; run `extract --db --bronze --silver`"})
	} else {
		checks = append(checks, check{"lake", "PASS", "tiers: " + strings.Join(tiers, ", ")})
	}
	httpClient := http.DefaultClient
	if overrides != nil && overrides.HTTPClient != nil {
		httpClient = overrides.HTTPClient
	}
	if overrides != nil && overrides.Embedder != nil {
		checks = append(checks, probe(ctx, "ollama", func(ctx context.Context) (bool, error) { return overrides.Embedder.VerifyConnectivity(ctx) }))
	} else {
		embedder := ai.NewOllamaEmbedder(cfg, httpClient, slog.New(slog.NewTextHandler(io.Discard, nil)))
		checks = append(checks, probe(ctx, "ollama", func(ctx context.Context) (bool, error) { return embedder.VerifyConnectivity(ctx) }))
	}
	if overrides != nil && overrides.LLM != nil {
		checks = append(checks, probe(ctx, "llm", func(ctx context.Context) (bool, error) { return overrides.LLM.VerifyConnectivity(ctx) }))
	} else {
		llm := ai.NewLLMClient(cfg, httpClient, slog.New(slog.NewTextHandler(io.Discard, nil)))
		checks = append(checks, probe(ctx, "llm", func(ctx context.Context) (bool, error) { return llm.VerifyConnectivity(ctx) }))
	}

	pass, warn, blocker := 0, 0, 0
	for _, c := range checks {
		fmt.Fprintf(stdout, "%-7s %-10s %s\n", c.diagnosis, c.name, c.detail)
		switch c.diagnosis {
		case "PASS":
			pass++
		case "WARN":
			warn++
		case "BLOCKER":
			blocker++
		}
	}
	fmt.Fprintf(stdout, "Summary: %d pass, %d warn, %d blocker.\n", pass, warn, blocker)
	if blocker > 0 {
		return 1
	}
	return 0
}

func probe(parent context.Context, name string, fn func(context.Context) (bool, error)) struct{ name, diagnosis, detail string } {
	ctx, cancel := context.WithTimeout(parent, 3*time.Second)
	defer cancel()
	type outcome struct {
		ok  bool
		err error
	}
	ch := make(chan outcome, 1)
	go func() {
		ok, err := fn(ctx)
		ch <- outcome{ok: ok, err: err}
	}()
	select {
	case result := <-ch:
		if result.err != nil {
			return struct{ name, diagnosis, detail string }{name, "WARN", result.err.Error()}
		}
		if result.ok {
			return struct{ name, diagnosis, detail string }{name, "PASS", "reachable"}
		}
		return struct{ name, diagnosis, detail string }{name, "WARN", "unreachable"}
	case <-ctx.Done():
		return struct{ name, diagnosis, detail string }{name, "WARN", "timed out after 3s"}
	}
}

func extractCommand(ctx context.Context, cfg config.AppConfig, root string, options *Arguments, stdout, stderr io.Writer, overrides *Overrides, logger *slog.Logger) int {
	if options.Has("dry-run") {
		fmt.Fprintln(stderr, "extract does not implement --dry-run.")
		return 2
	}
	catalog, err := config.LoadMetricsCatalog(paths.Resolve(root, cfg.MetricsConfigPath))
	if err != nil {
		fmt.Fprintln(stderr, err.Error())
		return 1
	}
	seed, err := config.LoadEntitySeed(paths.Resolve(root, cfg.EntitiesConfigPath))
	if err != nil {
		fmt.Fprintln(stderr, err.Error())
		return 1
	}
	metricsOption := options.Value("metrics", "all")
	metrics := pipeline.ParseSelection(&metricsOption, catalog)
	if len(metrics) == 0 {
		fmt.Fprintf(stdout, "No valid metric codes specified. Available: %s\n", strings.Join(catalog.Codes, ", "))
		return 1
	}
	factory, err := store.NewFactory(paths.Resolve(root, cfg.SQLitePath))
	if err != nil {
		fmt.Fprintln(stderr, err.Error())
		return 1
	}
	defer factory.Close()

	var source extract.SeriesSource
	if overrides != nil && overrides.Source != nil {
		source = overrides.Source
	} else {
		client := http.DefaultClient
		if overrides != nil && overrides.HTTPClient != nil {
			client = overrides.HTTPClient
		}
		source = &extract.CompositeSeriesSource{
			DBnomics: extract.NewDBnomicsExtractor(client, cfg.DBNomicsBaseURL, logger),
			Fred:     extract.NewFredExtractor(client, cfg.FredAPIKey, "https://api.stlouisfed.org/fred", logger),
			Eia:      extract.NewEiaExtractor(client, cfg.EiaAPIKey, "https://api.eia.gov/v2", logger),
		}
	}
	lake := paths.ResolveLake(root, cfg.LakeDir)
	if err := lake.EnsureDirectories(); err != nil {
		fmt.Fprintln(stderr, err.Error())
		return 1
	}
	runner := pipeline.NewRunner(catalog, seed, factory, paths.Resolve(root, options.Value("schema", defaultSchemaPath)), source, logger, nil, &lake)
	var tiers *pipeline.Tiers
	if options.Has("bronze") || options.Has("silver") {
		tiers = &pipeline.Tiers{Bronze: options.Has("bronze"), Silver: options.Has("silver")}
	}
	summary, err := runner.Run(ctx, metrics, options.Has("db"), tiers, nil)
	if err != nil {
		fmt.Fprintln(stderr, err.Error())
		return 1
	}
	if summary.Status() != "SUCCESS" {
		if failed := summary.FailedMetrics(); len(failed) > 0 {
			fmt.Fprintf(stderr, "Failed metrics: %s\n", strings.Join(failed, ", "))
		}
		return 1
	}
	fmt.Fprintf(stdout, "Extraction complete: %d observations, %d upserted in %.2fs.\n", summary.TotalObservations, summary.ObservationsUpserted, summary.ExecutionSeconds)
	return 0
}

func lakeCommand(ctx context.Context, cfg config.AppConfig, root string, options *Arguments, stdout io.Writer) int {
	action := "status"
	if len(options.Positional) > 0 {
		action = strings.ToLower(options.Positional[0])
	}
	lake := paths.ResolveLake(root, cfg.LakeDir)
	switch action {
	case "status":
		status := analytics.NewLakeStatusService(lake).Get()
		fmt.Fprintf(stdout, "Lake: %s\n", status.Directory)
		for _, tier := range []analytics.TierStatus{status.Bronze, status.Silver} {
			newest := "-"
			if tier.Newest != nil {
				newest = *tier.Newest
			}
			detail := ""
			if tier.Detail != nil {
				detail = *tier.Detail
			}
			fmt.Fprintf(stdout, "  %-7s present=%-5t rows=%-8d files=%-4d bytes=%-10d newest=%s detail=%s\n", tier.Tier, tier.Present, tier.Rows, tier.Files, tier.Bytes, newest, detail)
			if tier.Tier == "silver" {
				keys := make([]string, 0, len(status.Partitions))
				for name := range status.Partitions {
					keys = append(keys, name)
				}
				sort.Strings(keys)
				for _, name := range keys {
					fmt.Fprintf(stdout, "          %s = %d\n", name, status.Partitions[name])
				}
			}
		}
		fmt.Fprintln(stdout, "Analytics and chat serve from SQLite (output/econdata.db).")
		return 0
	default:
		fmt.Fprintln(stdout, "Usage: lake [status]")
		return 1
	}
}

func vectorizeCommand(ctx context.Context, cfg config.AppConfig, root string, options *Arguments, stdout, stderr io.Writer, overrides *Overrides, logger *slog.Logger) int {
	catalogConfig, err := config.LoadMetricsCatalog(paths.Resolve(root, cfg.MetricsConfigPath))
	if err != nil {
		fmt.Fprintln(stderr, err.Error())
		return 1
	}
	seed, err := config.LoadEntitySeed(paths.Resolve(root, cfg.EntitiesConfigPath))
	if err != nil {
		fmt.Fprintln(stderr, err.Error())
		return 1
	}
	factory, err := store.NewFactory(paths.Resolve(root, cfg.SQLitePath))
	if err != nil {
		fmt.Fprintln(stderr, err.Error())
		return 1
	}
	defer factory.Close()
	if err := store.NewSchemaInitializer(factory).Initialize(paths.Resolve(root, options.Value("schema", defaultSchemaPath))); err != nil {
		fmt.Fprintln(stderr, err.Error())
		return 1
	}
	vectorStore := catalog.NewVectorStore(factory, logger)
	httpClient := http.DefaultClient
	if overrides != nil && overrides.HTTPClient != nil {
		httpClient = overrides.HTTPClient
	}
	var embedder ai.Embedder
	if overrides != nil && overrides.Embedder != nil {
		embedder = overrides.Embedder
	} else {
		embedder = ai.NewOllamaEmbedder(cfg, httpClient, logger)
	}
	vectorizer := catalog.NewVectorizer(catalogConfig, seed, factory, vectorStore, embedder, options.Has("reembed"), logger)
	recent := options.IntValue("recent-points", cfg.RagRecentPoints)
	stats, err := vectorizer.VectorizeAll(ctx, recent)
	if err != nil {
		fmt.Fprintln(stderr, err.Error())
		return 1
	}
	fmt.Fprintf(stdout, "Vectorization complete: embedded=%d updated=%d orphans_removed=%d errors=%d.\n", stats["embedded"], stats["updated"], stats["orphans_removed"], stats["errors"])
	if stats["errors"] > 0 {
		return 1
	}
	return 0
}

func chatCommand(ctx context.Context, cfg config.AppConfig, root string, options *Arguments, stdout, stderr io.Writer, overrides *Overrides, logger *slog.Logger) int {
	catalogConfig, err := config.LoadMetricsCatalog(paths.Resolve(root, cfg.MetricsConfigPath))
	if err != nil {
		fmt.Fprintln(stderr, err.Error())
		return 1
	}
	seed, err := config.LoadEntitySeed(paths.Resolve(root, cfg.EntitiesConfigPath))
	if err != nil {
		fmt.Fprintln(stderr, err.Error())
		return 1
	}
	factory, err := store.NewFactory(paths.Resolve(root, cfg.SQLitePath))
	if err != nil {
		fmt.Fprintln(stderr, err.Error())
		return 1
	}
	defer factory.Close()
	vectorStore := catalog.NewVectorStore(factory, logger)
	httpClient := http.DefaultClient
	if overrides != nil && overrides.HTTPClient != nil {
		httpClient = overrides.HTTPClient
	}
	var embedder ai.Embedder
	if overrides != nil && overrides.Embedder != nil {
		embedder = overrides.Embedder
	} else {
		embedder = ai.NewOllamaEmbedder(cfg, httpClient, logger)
	}
	var llm ai.ChatModel
	if overrides != nil && overrides.LLM != nil {
		llm = overrides.LLM
	} else {
		llm = ai.NewLLMClient(cfg, httpClient, logger)
	}
	vectorizer := catalog.NewVectorizer(catalogConfig, seed, factory, vectorStore, embedder, false, logger)
	k := options.IntValue("k", cfg.RagTopK)
	analyticsService := analytics.NewService(factory)

	systemPrompt := chat.DefaultSystemPrompt
	if path := options.Value("system", ""); path != "" {
		data, err := os.ReadFile(path)
		if err != nil {
			fmt.Fprintf(stderr, "[error] Could not read --system prompt file: %s\n", err)
			return 1
		}
		systemPrompt = strings.TrimSpace(string(data))
		if systemPrompt == "" {
			fmt.Fprintf(stderr, "[error] Could not read --system prompt file: System prompt file '%s' is empty.\n", path)
			return 1
		}
	}
	if ok, _ := embedder.VerifyConnectivity(ctx); !ok {
		fmt.Fprintf(stderr, "[error] The embedding service is not reachable (OLLAMA_HOST=%s). Run `ollama serve` and `ollama pull nomic-embed-text`.\n", cfg.OllamaHost)
		return 1
	}
	if ok, _ := llm.VerifyConnectivity(ctx); !ok {
		fmt.Fprintf(stderr, "[error] The LLM endpoint %s is not reachable. Start the server, or point LLM_BASE_URL at a running OpenAI-compatible endpoint (currently model '%s').\n", cfg.LLMBaseURL, llm.ModelName())
		return 1
	}
	rag := chat.NewRagAnswerer(vectorizer, llm, k, systemPrompt, logger, cfg.RagMinSimilarity, cfg.RagContextMaxChars)
	orchestrator := chat.NewOrchestrator(llm, rag, analyticsService, catalogConfig, seed, logger)
	history := []ai.ChatTurn{}
	showSources := options.Has("show-sources")
	showTools := options.Has("show-tools")
	writeAnswer := func(question string) bool {
		result, err := orchestrator.Answer(ctx, question, &history)
		if err != nil {
			if _, llmErr := err.(*ai.LLMException); llmErr {
				fmt.Fprintf(stdout, "[error] %s\n", err)
			} else {
				fmt.Fprintf(stdout, "[error] %T: %s\n", err, err)
			}
			return false
		}
		fmt.Fprintln(stdout, result.Text)
		if showTools {
			fmt.Fprintln(stdout)
			fmt.Fprintln(stdout, "Tools:")
			fmt.Fprintln(stdout, formatToolCalls(result.ToolCalls))
		}
		if showSources {
			fmt.Fprintln(stdout)
			fmt.Fprintln(stdout, "Sources:")
			fmt.Fprintln(stdout, formatSources(result.SourceDocuments))
		}
		return true
	}
	if question := options.Value("question", ""); question != "" {
		writeAnswer(question)
		return 0
	}
	fmt.Fprintln(stdout, "EconData catalog assistant (tool-first; RAG fallback)")
	fmt.Fprintln(stdout, "Type a question and press Enter. Commands: help, tools, sources, reset, exit")
	fmt.Fprintf(stdout, "model=%s  top_k=%d\n\n", llm.ModelName(), k)
	last := chat.Result{}
	reader := bufio.NewReader(os.Stdin)
	for {
		fmt.Fprint(stdout, "you> ")
		line, err := reader.ReadString('\n')
		if err != nil && line == "" {
			fmt.Fprintln(stdout)
			break
		}
		question := strings.TrimSpace(line)
		if question == "" {
			continue
		}
		lowered := strings.ToLower(question)
		switch lowered {
		case "exit", "quit", ":q", "/exit", "/quit":
			fmt.Fprintln(stdout, "bye")
			return 0
		case "help":
			fmt.Fprintln(stdout, "Commands: help, tools (last answer), sources (last answer), reset (clear history), exit/quit")
			continue
		case "reset":
			history = nil
			fmt.Fprintln(stdout, "conversation history cleared")
			continue
		case "tools":
			fmt.Fprintln(stdout, "Tools:")
			if len(last.ToolCalls) == 0 {
				fmt.Fprintln(stdout, "  (no tool calls)")
			} else {
				fmt.Fprintln(stdout, formatToolCalls(last.ToolCalls))
			}
			continue
		case "sources":
			fmt.Fprintln(stdout, "Sources:")
			if len(last.SourceDocuments) == 0 {
				fmt.Fprintln(stdout, "  (no sources retrieved)")
			} else {
				fmt.Fprintln(stdout, formatSources(last.SourceDocuments))
			}
			continue
		}
		writeAnswer(question)
	}
	return 0
}

func formatToolCalls(calls []chat.ToolCallRecord) string {
	if len(calls) == 0 {
		return "  (no tool calls)"
	}
	lines := make([]string, 0, len(calls))
	for index, call := range calls {
		args := formatArguments(call.Arguments)
		invocation := call.Tool + "()"
		if args != "" {
			invocation = call.Tool + "(" + args + ")"
		}
		switch call.Status {
		case "ok":
			if call.Rows != nil && *call.Rows > 0 {
				label := "rows"
				if *call.Rows == 1 {
					label = "row"
				}
				lines = append(lines, fmt.Sprintf("  [%d] %s -> %d %s", index+1, invocation, *call.Rows, label))
			} else {
				lines = append(lines, fmt.Sprintf("  [%d] %s -> no rows", index+1, invocation))
			}
		case "invalid":
			lines = append(lines, fmt.Sprintf("  [%d] %s -> invalid: %s", index+1, invocation, deref(call.Error)))
		default:
			lines = append(lines, fmt.Sprintf("  [%d] %s -> failed: %s", index+1, invocation, deref(call.Error)))
		}
	}
	return strings.Join(lines, "\n")
}

func formatArguments(arguments any) string {
	if arguments == nil {
		return ""
	}
	object, ok := arguments.(map[string]any)
	if !ok {
		data, _ := json.Marshal(arguments)
		return string(data)
	}
	keys := make([]string, 0, len(object))
	for key := range object {
		keys = append(keys, key)
	}
	sort.Strings(keys)
	parts := make([]string, 0, len(keys))
	for _, key := range keys {
		data, _ := json.Marshal(object[key])
		parts = append(parts, key+"="+string(data))
	}
	return strings.Join(parts, ", ")
}

func formatSources(documents []map[string]any) string {
	if len(documents) == 0 {
		return "  (no sources retrieved)"
	}
	lines := make([]string, 0, len(documents))
	for index, document := range documents {
		lines = append(lines, fmt.Sprintf("  [%d] %v (%v) similarity=%.4f", index+1, document["doc_key"], document["doc_type"], document["similarity"]))
	}
	return strings.Join(lines, "\n")
}

func deref(value *string) string {
	if value == nil {
		return ""
	}
	return *value
}
