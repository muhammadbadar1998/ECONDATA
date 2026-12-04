package web

import (
	"fmt"
	"html/template"
	"log/slog"
	"net/http"
	"path/filepath"
	"strconv"
	"strings"
	"time"

	"context"
	"encoding/json"

	"github.com/muhammadbadar1998/econdata/internal/ai"
	"github.com/muhammadbadar1998/econdata/internal/analytics"
	"github.com/muhammadbadar1998/econdata/internal/api"
	"github.com/muhammadbadar1998/econdata/internal/config"
	"github.com/muhammadbadar1998/econdata/internal/dashboard"
	"github.com/muhammadbadar1998/econdata/internal/jobs"
	"github.com/muhammadbadar1998/econdata/internal/store"
	"github.com/muhammadbadar1998/econdata/internal/webread"
)

// Server renders the server-side pages and HTMX fragments.
type Server struct {
	Root      string
	Read      *webread.ReadModel
	Factory   *store.Factory
	Catalog   *config.MetricsCatalog
	Seed      *config.EntitySeed
	Analytics *analytics.Service
	Chat      *api.ChatService
	Jobs      *jobs.Service
	Dashboard *dashboard.Store
	Logger    *slog.Logger

	templates *template.Template
	staticDir string
}

// New creates a page server rooted at the repository root.
func New(root string, read *webread.ReadModel, factory *store.Factory, catalog *config.MetricsCatalog, seed *config.EntitySeed, analyticsService *analytics.Service, chatService *api.ChatService, jobsService *jobs.Service, dashboardStore *dashboard.Store, logger *slog.Logger) (*Server, error) {
	s := &Server{
		Root:      root,
		Read:      read,
		Factory:   factory,
		Catalog:   catalog,
		Seed:      seed,
		Analytics: analyticsService,
		Chat:      chatService,
		Jobs:      jobsService,
		Dashboard: dashboardStore,
		Logger:    logger,
		staticDir: filepath.Join(root, "web", "static"),
	}
	funcs := template.FuncMap{
		"n0":            n0,
		"fmtFloat":      fmtFloat,
		"fmt2":          fmt2,
		"statusBadge":   statusBadge,
		"deref":         derefString,
		"tierName":      tierName,
		"formatBytes":   formatBytes,
		"intentBadge":   intentBadge,
		"join":          strings.Join,
		"jobStateBadge": jobStateBadge,
		"jobStateName":  jobStateName,
		"jobKindName":   jobKindName,
		"progressPct":   progressPct,
		"timeShort":     timeShort,
		"runBadge":      runBadge,
	}
	pattern := filepath.Join(root, "web", "templates", "*.html")
	tmpl, err := template.New("pages").Funcs(funcs).ParseGlob(pattern)
	if err != nil {
		return nil, err
	}
	s.templates = tmpl
	return s, nil
}

// Handler builds the page and fragment mux.
func (s *Server) Handler() http.Handler {
	mux := http.NewServeMux()
	mux.HandleFunc("GET /{$}", s.overview)
	mux.HandleFunc("GET /metrics", s.metrics)
	mux.HandleFunc("GET /data", s.data)
	mux.HandleFunc("GET /entities", s.entities)
	mux.HandleFunc("GET /runs", s.runs)
	mux.HandleFunc("GET /lake", s.lake)
	mux.HandleFunc("GET /runner", s.runnerPage)
	mux.HandleFunc("GET /runner/status", s.runnerStatus)
	mux.HandleFunc("POST /runner/start", s.runnerStart)
	mux.HandleFunc("POST /runner/cancel", s.runnerCancel)
	mux.HandleFunc("GET /chat", s.chatPage)
	mux.HandleFunc("POST /chat/ask", s.chatAsk)
	mux.HandleFunc("GET /builder", s.builderPage)
	mux.HandleFunc("GET /builder/layout", s.builderLayoutFragment)
	mux.HandleFunc("GET /not-found", s.notFound)

	mux.HandleFunc("GET /entities/rows", s.entitiesRows)
	mux.HandleFunc("GET /data/results", s.dataResults)
	mux.HandleFunc("GET /lake/status", s.lakeFragment)
	mux.HandleFunc("GET /overview/freshness", s.freshnessFragment)
	mux.HandleFunc("GET /runs/rows", s.runsRows)

	static := http.FileServer(http.Dir(s.staticDir))
	for _, prefix := range []string{"/vendor/", "/js/", "/css/"} {
		mux.Handle("GET "+prefix, static)
	}
	mux.HandleFunc("GET /app.css", serveFile(s.staticDir, "app.css"))
	mux.HandleFunc("GET /favicon.png", serveFile(s.staticDir, "favicon.png"))

	mux.HandleFunc("GET /", s.notFound)
	return mux
}

func serveFile(dir, name string) http.HandlerFunc {
	return func(w http.ResponseWriter, r *http.Request) {
		http.ServeFile(w, r, filepath.Join(dir, name))
	}
}

type pageData struct {
	Title          string
	Active         string
	Error          string
	Stats          *analytics.OverviewStats
	Tiles          []tile
	Lake           *analytics.LakeStatus
	LakeTiers      []analytics.TierStatus
	LakeNewest     string
	LakeError      string
	FreshnessError string
	HasFreshness   bool
	StaleCount     int
	NewestPeriod   string

	Coverage       []analytics.MetricCoverage
	Entities       []analytics.EntitySummary
	Runs           []analytics.RunSummary
	Series         []analytics.SeriesPoint
	Snapshot       []analytics.LatestSnapshotRow
	Query          string
	EntityType     string
	SelectedEntity string
	SelectedMetric string
	CanLoad        bool
	Limit          int

	Question    string
	ChatIntro   string
	ChatAnswer  string
	ChatIntent  string
	ChatSources []string
	ChatError   string

	Metrics       []MetricItem
	JobStatus     *jobs.Status
	BuilderLayout template.JS
}

// MetricItem is a catalog entry for the runner.
type MetricItem struct {
	Code string
	Name string
}

type tile struct{ Label, Value string }

func (s *Server) render(w http.ResponseWriter, name string, data pageData) {
	w.Header().Set("Content-Type", "text/html; charset=utf-8")
	if err := s.templates.ExecuteTemplate(w, name, data); err != nil {
		s.Logger.Error("render page", "template", name, "error", err)
	}
}

func (s *Server) simple(name, title string) http.HandlerFunc {
	return func(w http.ResponseWriter, r *http.Request) {
		s.render(w, name, pageData{Title: title, Active: name})
	}
}

func (s *Server) notFound(w http.ResponseWriter, r *http.Request) {
	s.render(w, "notfound", pageData{Title: "Not Found", Active: ""})
}

func (s *Server) overview(w http.ResponseWriter, r *http.Request) {
	data := pageData{Title: "Overview", Active: "overview"}
	stats, err := s.Read.Overview(r.Context(), false)
	if err != nil {
		data.Error = "Could not load the overview: " + err.Error()
	} else {
		data.Stats = &stats
		data.Tiles = []tile{
			{"Entities", n0(stats.EntityCount)},
			{"Aliases", n0(stats.AliasCount)},
			{"Metrics", n0(stats.MetricCount)},
			{"Sources", n0(stats.SourceCount)},
			{"Observations", n0(stats.ObservationCount)},
			{"Embeddings", n0(stats.EmbeddingCount)},
			{"Memberships", n0(stats.MembershipCount)},
		}
	}
	if lake, err := s.Read.LakeStatus(r.Context(), false); err != nil {
		data.LakeError = "Could not load lake status: " + err.Error()
	} else {
		data.Lake = &lake
		data.LakeTiers = []analytics.TierStatus{lake.Bronze, lake.Silver}
		data.LakeNewest = newestOf(lake)
	}
	s.fillFreshness(r, &data)
	s.render(w, "overview", data)
}

func (s *Server) fillFreshness(r *http.Request, data *pageData) {
	freshness, err := s.Read.Freshness(r.Context(), false)
	if err != nil {
		data.FreshnessError = "Could not load freshness: " + err.Error()
		return
	}
	data.HasFreshness = len(freshness) > 0
	if len(freshness) == 0 {
		return
	}
	stale := 0
	newest := ""
	for _, rec := range freshness {
		if rec.LagYears == nil || *rec.LagYears > 2 {
			stale++
		}
		if rec.LatestPeriod != nil && *rec.LatestPeriod > newest {
			newest = *rec.LatestPeriod
		}
	}
	data.StaleCount = stale
	data.NewestPeriod = newest
}

func (s *Server) freshnessFragment(w http.ResponseWriter, r *http.Request) {
	data := pageData{}
	s.fillFreshness(r, &data)
	s.render(w, "freshness-fragment", data)
}

func newestOf(lake analytics.LakeStatus) string {
	if lake.Silver.Newest != nil {
		return *lake.Silver.Newest
	}
	if lake.Bronze.Newest != nil {
		return *lake.Bronze.Newest
	}
	return "-"
}

func (s *Server) metrics(w http.ResponseWriter, r *http.Request) {
	data := pageData{Title: "Metrics", Active: "metrics"}
	coverage, err := s.Read.Coverage(r.Context(), false)
	if err != nil {
		data.Error = "Could not load metric coverage: " + err.Error()
	} else {
		data.Coverage = coverage
	}
	s.render(w, "metrics", data)
}

func (s *Server) data(w http.ResponseWriter, r *http.Request) {
	data := pageData{Title: "Data", Active: "data"}
	entities, err := s.Read.Entities(r.Context(), nil, nil, 1000, false)
	if err != nil {
		data.Error = "Could not load the catalog: " + err.Error()
	}
	coverage, err := s.Read.Coverage(r.Context(), false)
	if err != nil {
		data.Error = "Could not load the catalog: " + err.Error()
	}
	data.Entities = entities
	data.Coverage = coverage
	s.render(w, "data", data)
}

func (s *Server) dataResults(w http.ResponseWriter, r *http.Request) {
	data := pageData{}
	data.SelectedEntity = r.URL.Query().Get("entity")
	data.SelectedMetric = r.URL.Query().Get("metric")
	data.CanLoad = data.SelectedEntity != "" && data.SelectedMetric != ""
	if data.CanLoad {
		series, err := s.Read.Series(r.Context(), data.SelectedEntity, data.SelectedMetric, false)
		if err != nil {
			data.Error = "Could not load data: " + err.Error()
		}
		snapshot, err := s.Read.Snapshot(r.Context(), &data.SelectedEntity, &data.SelectedMetric, nil, 10, false)
		if err != nil {
			data.Error = "Could not load data: " + err.Error()
		}
		data.Series = series
		data.Snapshot = snapshot
	}
	s.render(w, "data-results", data)
}

func (s *Server) entities(w http.ResponseWriter, r *http.Request) {
	data := pageData{Title: "Entities", Active: "entities", Limit: 500}
	data.Query = r.URL.Query().Get("q")
	data.EntityType = r.URL.Query().Get("type")
	entities, err := s.Read.Entities(r.Context(), strPtr(data.Query), strPtr(data.EntityType), data.Limit, false)
	if err != nil {
		data.Error = "Could not load entities: " + err.Error()
	}
	data.Entities = entities
	s.render(w, "entities", data)
}

func (s *Server) entitiesRows(w http.ResponseWriter, r *http.Request) {
	q := r.URL.Query().Get("q")
	typ := r.URL.Query().Get("type")
	limit := 500
	if raw := r.URL.Query().Get("limit"); raw != "" {
		if n, err := strconv.Atoi(raw); err == nil {
			limit = n
		}
	}
	data := pageData{Query: q, EntityType: typ, Limit: limit}
	entities, err := s.Read.Entities(r.Context(), strPtr(q), strPtr(typ), limit, false)
	if err != nil {
		data.Error = "Could not load entities: " + err.Error()
	}
	data.Entities = entities
	w.Header().Set("Content-Type", "text/html; charset=utf-8")
	_ = s.templates.ExecuteTemplate(w, "entities-rows", data)
}

func (s *Server) runs(w http.ResponseWriter, r *http.Request) {
	data := pageData{Title: "Pipeline Runs", Active: "runs", Limit: 50}
	s.fillRuns(r, &data)
	s.render(w, "runs", data)
}

func (s *Server) runsRows(w http.ResponseWriter, r *http.Request) {
	data := pageData{Limit: 50}
	s.fillRuns(r, &data)
	w.Header().Set("Content-Type", "text/html; charset=utf-8")
	_ = s.templates.ExecuteTemplate(w, "runs-rows", data)
}

func (s *Server) fillRuns(r *http.Request, data *pageData) {
	runs, err := s.Read.Runs(r.Context(), data.Limit, false)
	if err != nil {
		data.Error = "Could not load pipeline runs: " + err.Error()
		return
	}
	data.Runs = runs
}

func (s *Server) lake(w http.ResponseWriter, r *http.Request) {
	data := pageData{Title: "Lake", Active: "lake"}
	s.fillLake(r, &data)
	s.render(w, "lake", data)
}

func (s *Server) lakeFragment(w http.ResponseWriter, r *http.Request) {
	data := pageData{}
	s.fillLake(r, &data)
	w.Header().Set("Content-Type", "text/html; charset=utf-8")
	_ = s.templates.ExecuteTemplate(w, "lake-fragment", data)
}

func (s *Server) fillLake(r *http.Request, data *pageData) {
	lake, err := s.Read.LakeStatus(r.Context(), false)
	if err != nil {
		data.Error = "Could not load lake status: " + err.Error()
		return
	}
	data.Lake = &lake
	data.LakeTiers = []analytics.TierStatus{lake.Bronze, lake.Silver}
}

func strPtr(v string) *string {
	if v == "" {
		return nil
	}
	return &v
}

func n0(value any) string {
	var n int64
	switch v := value.(type) {
	case int:
		n = int64(v)
	case int64:
		n = v
	case int32:
		n = int64(v)
	default:
		return fmt.Sprint(value)
	}
	negative := n < 0
	if negative {
		n = -n
	}
	digits := strconv.FormatInt(n, 10)
	var b strings.Builder
	for i, d := range digits {
		if i > 0 && (len(digits)-i)%3 == 0 {
			b.WriteByte(',')
		}
		b.WriteRune(d)
	}
	if negative {
		return "-" + b.String()
	}
	return b.String()
}

func fmtFloat(v float64) string {
	return strconv.FormatFloat(v, 'f', -1, 64)
}

func fmt2(v float64) string {
	return strconv.FormatFloat(v, 'f', 2, 64)
}

func statusBadge(status string) string {
	switch strings.ToUpper(status) {
	case "SUCCESS":
		return "bg-success"
	case "FAILED":
		return "bg-danger"
	case "RUNNING":
		return "bg-warning text-dark"
	default:
		return "bg-secondary"
	}
}

func derefString(p *string) string {
	if p == nil {
		return ""
	}
	return *p
}

func tierName(tier string) string {
	switch tier {
	case "bronze":
		return "Bronze (raw Parquet)"
	case "silver":
		return "Silver (typed Parquet)"
	default:
		return tier
	}
}

func jobStateBadge(state jobs.State) string {
	switch state {
	case jobs.StateRunning:
		return "bg-primary"
	case jobs.StateSucceeded:
		return "bg-success"
	case jobs.StateFailed:
		return "bg-danger"
	case jobs.StateCancelled:
		return "bg-warning text-dark"
	default:
		return "bg-secondary"
	}
}

func jobStateName(state jobs.State) string {
	switch state {
	case jobs.StateRunning:
		return "Running"
	case jobs.StateSucceeded:
		return "Succeeded"
	case jobs.StateFailed:
		return "Failed"
	case jobs.StateCancelled:
		return "Cancelled"
	default:
		return "Idle"
	}
}

func jobKindName(kind jobs.Kind) string {
	switch kind {
	case jobs.KindCheck:
		return "Check"
	case jobs.KindInit:
		return "Init"
	case jobs.KindExtract:
		return "Extract"
	case jobs.KindVectorize:
		return "Vectorize"
	case jobs.KindRunAll:
		return "RunAll"
	default:
		return "Unknown"
	}
}

func progressPct(status *jobs.Status) int {
	if status == nil || status.Total <= 0 {
		return 0
	}
	value := int(float64(status.Current)*100.0/float64(status.Total) + 0.5)
	if value < 0 {
		return 0
	}
	if value > 100 {
		return 100
	}
	return value
}

func timeShort(value *time.Time) string {
	if value == nil {
		return ""
	}
	return value.Local().Format("15:04:05")
}

func runBadge(status string) string {
	switch strings.ToUpper(status) {
	case "SUCCESS":
		return "bg-success"
	case "FAILED":
		return "bg-danger"
	case "RUNNING":
		return "bg-warning text-dark"
	default:
		return "bg-secondary"
	}
}

func intentBadge(intent string) string {
	switch intent {
	case "Objective":
		return "bg-info text-dark"
	case "error":
		return "bg-danger"
	default:
		return "bg-secondary"
	}
}

func formatBytes(bytes int64) string {
	const (
		mb = 1024 * 1024
		kb = 1024
	)
	switch {
	case bytes >= mb:
		return strconv.FormatFloat(float64(bytes)/mb, 'f', 1, 64) + " MB"
	case bytes >= kb:
		return strconv.FormatFloat(float64(bytes)/kb, 'f', 1, 64) + " KB"
	default:
		return strconv.FormatInt(bytes, 10) + " B"
	}
}

func (s *Server) chatPage(w http.ResponseWriter, r *http.Request) {
	s.render(w, "chat", pageData{Title: "Chat", Active: "chat", ChatIntro: "Ask me about the catalog — e.g. \"What is the latest US GDP?\" or \"What is GDP?\""})
}

func (s *Server) chatAsk(w http.ResponseWriter, r *http.Request) {
	if err := r.ParseForm(); err != nil {
		http.Error(w, "invalid form", http.StatusBadRequest)
		return
	}
	question := strings.TrimSpace(r.FormValue("question"))
	data := pageData{Question: question}
	if question == "" {
		w.Header().Set("Content-Type", "text/html; charset=utf-8")
		_ = s.templates.ExecuteTemplate(w, "chat-result", data)
		return
	}
	if s.Chat == nil {
		data.ChatError = "The assistant is unavailable right now."
	} else {
		response := s.Chat.Answer(r.Context(), question, []ai.ChatTurn{})
		data.ChatAnswer = response.Answer
		data.ChatIntent = response.Intent
		data.ChatSources = response.Sources
		if response.Intent == "error" {
			data.ChatError = response.Answer
		}
	}
	w.Header().Set("Content-Type", "text/html; charset=utf-8")
	_ = s.templates.ExecuteTemplate(w, "chat-result", data)
}

func (s *Server) runnerPage(w http.ResponseWriter, r *http.Request) {
	data := pageData{Title: "Runner", Active: "runner"}
	s.fillRunner(&data)
	s.render(w, "runner", data)
}

func (s *Server) runnerStatus(w http.ResponseWriter, r *http.Request) {
	data := pageData{}
	s.fillRunner(&data)
	w.Header().Set("Content-Type", "text/html; charset=utf-8")
	_ = s.templates.ExecuteTemplate(w, "runner-status", data)
}

func (s *Server) runnerStart(w http.ResponseWriter, r *http.Request) {
	if err := r.ParseForm(); err != nil {
		http.Error(w, "invalid form", http.StatusBadRequest)
		return
	}
	kind := 0
	switch r.FormValue("kind") {
	case "check":
		kind = 0
	case "init":
		kind = 1
	case "extract":
		kind = 2
	case "vectorize":
		kind = 3
	case "runall":
		kind = 4
	default:
		kind = 0
	}
	request := jobs.Request{
		Kind:     jobs.Kind(kind),
		Metrics:  r.Form["metrics"],
		LoadToDB: r.FormValue("load_to_db") == "on",
		Reembed:  r.FormValue("reembed") == "on",
		Bronze:   r.FormValue("bronze") == "on",
		Silver:   r.FormValue("silver") == "on",
	}
	if s.Jobs != nil {
		s.Jobs.TryStart(context.Background(), request)
	}
	s.runnerStatus(w, r)
}

func (s *Server) runnerCancel(w http.ResponseWriter, r *http.Request) {
	if s.Jobs != nil {
		snapshot := s.Jobs.Snapshot()
		if snapshot.JobID != nil {
			s.Jobs.Cancel(*snapshot.JobID)
		}
	}
	s.runnerStatus(w, r)
}

func (s *Server) fillRunner(data *pageData) {
	data.Metrics = make([]MetricItem, 0, len(s.Catalog.Codes))
	for _, code := range s.Catalog.Codes {
		metric := s.Catalog.ByCode[code]
		data.Metrics = append(data.Metrics, MetricItem{Code: code, Name: metric.MetricName})
	}
	if s.Jobs != nil {
		status := s.Jobs.Snapshot()
		data.JobStatus = &status
	}
	if runs, err := s.Read.Runs(context.Background(), 20, false); err == nil {
		data.Runs = runs
	}
}

func (s *Server) builderPage(w http.ResponseWriter, r *http.Request) {
	data := pageData{Title: "Builder", Active: "builder"}
	layout := dashboard.DefaultLayout()
	if s.Dashboard != nil {
		layout = s.Dashboard.Load()
	}
	raw, _ := json.Marshal(layout)
	data.BuilderLayout = template.JS(raw)
	data.Metrics = make([]MetricItem, 0, len(s.Catalog.Codes))
	for _, code := range s.Catalog.Codes {
		metric := s.Catalog.ByCode[code]
		data.Metrics = append(data.Metrics, MetricItem{Code: code, Name: metric.MetricName})
	}
	if entities, err := s.Read.Entities(r.Context(), nil, nil, 1000, false); err == nil {
		data.Entities = entities
	}
	s.render(w, "builder", data)
}

func (s *Server) builderLayoutFragment(w http.ResponseWriter, r *http.Request) {
	layout := dashboard.DefaultLayout()
	if s.Dashboard != nil {
		layout = s.Dashboard.Load()
	}
	writeJSONContent(w, layout)
}

func writeJSONContent(w http.ResponseWriter, value any) {
	w.Header().Set("Content-Type", "application/json; charset=utf-8")
	encoder := json.NewEncoder(w)
	encoder.SetEscapeHTML(false)
	_ = encoder.Encode(value)
}
