package main

import (
	"context"
	"net/http"
	"os"
	"os/signal"
	"syscall"
	"time"

	"github.com/muhammadbadar1998/econdata/internal/ai"
	"github.com/muhammadbadar1998/econdata/internal/analytics"
	"github.com/muhammadbadar1998/econdata/internal/api"
	"github.com/muhammadbadar1998/econdata/internal/catalog"
	"github.com/muhammadbadar1998/econdata/internal/chat"
	"github.com/muhammadbadar1998/econdata/internal/config"
	"github.com/muhammadbadar1998/econdata/internal/dashboard"
	"github.com/muhammadbadar1998/econdata/internal/extract"
	"github.com/muhammadbadar1998/econdata/internal/jobs"
	"github.com/muhammadbadar1998/econdata/internal/logging"
	"github.com/muhammadbadar1998/econdata/internal/paths"
	"github.com/muhammadbadar1998/econdata/internal/store"
	"github.com/muhammadbadar1998/econdata/internal/web"
	"github.com/muhammadbadar1998/econdata/internal/webread"
)

func main() {
	root := paths.RootFromCWD()
	cfg := config.Load(root)
	appPaths := config.ResolvePaths(root, cfg)

	sink := jobs.NewSink(500)
	level, _ := logging.ParseLevel(cfg.LogLevel)
	logger, closeLogs := logging.New(logging.Options{
		OutputDir:    appPaths.OutputDir,
		SolutionPath: logging.SolutionPath(root, os.Getenv("ECONDATA_LOG_DIR")),
		Basename:     "web",
		MinLevel:     level,
		ConsoleOut:   os.Stdout,
		ConsoleErr:   os.Stderr,
		Extra:        jobs.NewHandler(sink),
	})
	defer closeLogs()

	metricsCatalog, err := config.LoadMetricsCatalog(appPaths.MetricsConfigPath)
	if err != nil {
		logger.Error("load metrics catalog", "error", err)
		os.Exit(1)
	}
	seed, err := config.LoadEntitySeed(appPaths.EntitiesConfigPath)
	if err != nil {
		logger.Error("load entity seed", "error", err)
		os.Exit(1)
	}

	factory, err := store.NewFactory(appPaths.SQLitePath)
	if err != nil {
		logger.Error("open store", "error", err)
		os.Exit(1)
	}
	defer factory.Close()

	httpClient := &http.Client{Timeout: 0}
	source := &extract.CompositeSeriesSource{
		DBnomics: extract.NewDBnomicsExtractor(httpClient, cfg.DBNomicsBaseURL, logger),
		Fred:     extract.NewFredExtractor(httpClient, cfg.FredAPIKey, "https://api.stlouisfed.org/fred", logger),
		Eia:      extract.NewEiaExtractor(httpClient, cfg.EiaAPIKey, "https://api.eia.gov/v2", logger),
	}

	analyticsService := analytics.NewService(factory)
	read := webread.New(analyticsService, analytics.NewLakeStatusService(appPaths.Lake))
	embedder := ai.NewOllamaEmbedder(cfg, httpClient, logger)
	llm := ai.NewLLMClient(cfg, httpClient, logger)
	vectorStore := catalog.NewVectorStore(factory, logger)
	vectorizer := catalog.NewVectorizer(metricsCatalog, seed, factory, vectorStore, embedder, false, logger)
	rag := chat.NewRagAnswerer(vectorizer, llm, cfg.RagTopK, "", logger, cfg.RagMinSimilarity, cfg.RagContextMaxChars)
	orchestrator := chat.NewOrchestrator(llm, rag, analyticsService, metricsCatalog, seed, logger)
	chatService := &api.ChatService{Orchestrator: orchestrator}

	executor := &jobs.PipelineExecutor{
		Factory: factory, Catalog: metricsCatalog, Seed: seed, Source: source,
		Embedder: embedder, VectorStore: vectorStore, SchemaPath: appPaths.SchemaPath,
		Lake: &appPaths.Lake, Recent: cfg.RagRecentPoints, Logger: logger,
	}
	jobService := jobs.NewService(executor, sink, read.Invalidate)

	layoutStore := dashboard.NewStore(appPaths.DashboardPath)
	apiServer := &api.Server{Read: read, Factory: factory, Catalog: metricsCatalog, Logger: logger, Chat: chatService, Jobs: jobService, Sink: sink, Dashboard: layoutStore}
	webServer, err := web.New(root, read, factory, metricsCatalog, seed, analyticsService, chatService, jobService, layoutStore, logger)
	if err != nil {
		logger.Error("load templates", "error", err)
		os.Exit(1)
	}

	rootMux := http.NewServeMux()
	rootMux.Handle("/api/", apiServer.Handler())
	rootMux.Handle("/", webServer.Handler())

	addr := os.Getenv("urls")
	if addr == "" {
		addr = os.Getenv("ASPNETCORE_URLS")
	}
	if addr == "" {
		addr = "http://127.0.0.1:5000"
	}
	addr = trimScheme(addr)

	httpServer := &http.Server{
		Addr:              addr,
		Handler:           api.LoggingMiddleware(logger, api.CompressionMiddleware(rootMux)),
		ReadHeaderTimeout: 10 * time.Second,
	}
	ctx, stop := signal.NotifyContext(context.Background(), os.Interrupt, syscall.SIGTERM)
	defer stop()
	go func() {
		<-ctx.Done()
		shutdownCtx, cancel := context.WithTimeout(context.Background(), 10*time.Second)
		defer cancel()
		_ = httpServer.Shutdown(shutdownCtx)
	}()

	logger.Info("listening", "addr", addr)
	if err := httpServer.ListenAndServe(); err != nil && err != http.ErrServerClosed {
		logger.Error("serve", "error", err)
		os.Exit(1)
	}
	jobService.Stop()
}

func trimScheme(addr string) string {
	for _, prefix := range []string{"http://", "https://"} {
		if len(addr) >= len(prefix) && addr[:len(prefix)] == prefix {
			return addr[len(prefix):]
		}
	}
	return addr
}
