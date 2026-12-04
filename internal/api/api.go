package api

import (
	"encoding/json"
	"fmt"
	"log/slog"
	"net/http"
	"os"
	"strconv"
	"strings"

	"github.com/muhammadbadar1998/econdata/internal/config"
	"github.com/muhammadbadar1998/econdata/internal/dashboard"
	"github.com/muhammadbadar1998/econdata/internal/jobs"
	"github.com/muhammadbadar1998/econdata/internal/store"
	"github.com/muhammadbadar1998/econdata/internal/webread"
)

// Server serves the JSON API.
type Server struct {
	Read      *webread.ReadModel
	Factory   *store.Factory
	Catalog   *config.MetricsCatalog
	Logger    *slog.Logger
	Chat      *ChatService
	Jobs      *jobs.Service
	Sink      *jobs.Sink
	Dashboard *dashboard.Store
}

// MetricItem is a catalog metric entry.
type MetricItem struct {
	Code      string `json:"code"`
	Name      string `json:"name"`
	Category  string `json:"category"`
	Frequency string `json:"frequency"`
}

// Handler builds the API mux.
func (s *Server) Handler() http.Handler {
	mux := http.NewServeMux()

	mux.HandleFunc("GET /api/overview", s.overview)
	mux.HandleFunc("GET /api/coverage", s.coverage)
	mux.HandleFunc("GET /api/series", s.series)
	mux.HandleFunc("GET /api/series/export", s.seriesExport)
	mux.HandleFunc("GET /api/snapshot", s.snapshot)
	mux.HandleFunc("GET /api/entities", s.entities)
	mux.HandleFunc("GET /api/runs", s.runs)
	mux.HandleFunc("GET /api/analytics/growth", s.growth)
	mux.HandleFunc("GET /api/analytics/ranking", s.ranking)
	mux.HandleFunc("GET /api/analytics/correlation", s.correlation)
	mux.HandleFunc("GET /api/analytics/freshness", s.freshness)
	mux.HandleFunc("GET /api/lake/status", s.lakeStatus)
	mux.HandleFunc("GET /api/catalog/metrics", s.catalogMetrics)
	mux.HandleFunc("POST /api/chat", s.chatEndpoint)
	mux.HandleFunc("POST /api/jobs", s.startJob)
	mux.HandleFunc("GET /api/jobs/current", s.currentJob)
	mux.HandleFunc("POST /api/jobs/{id}/cancel", s.cancelJob)
	mux.HandleFunc("GET /api/jobs/{id}/log", s.jobLog)
	mux.HandleFunc("GET /api/dashboard/layout", s.getDashboardLayout)
	mux.HandleFunc("PUT /api/dashboard/layout", s.putDashboardLayout)

	return mux
}

func (s *Server) storeAvailable() bool {
	_, err := os.Stat(s.Factory.Path)
	return err == nil
}

func (s *Server) databaseUnavailable(w http.ResponseWriter) {
	writeJSON(w, http.StatusServiceUnavailable, map[string]string{"error": "database not initialized"})
}

func writeJSON(w http.ResponseWriter, status int, value any) {
	w.Header().Set("Content-Type", "application/json; charset=utf-8")
	w.WriteHeader(status)
	encoder := json.NewEncoder(w)
	encoder.SetEscapeHTML(false)
	_ = encoder.Encode(value)
}

func writeError(w http.ResponseWriter, status int, message string) {
	writeJSON(w, status, map[string]string{"error": message})
}

func isNoCache(r *http.Request) bool {
	return strings.Contains(strings.ToLower(r.Header.Get("Cache-Control")), "no-cache")
}

func queryString(r *http.Request, name string) *string {
	if !r.URL.Query().Has(name) {
		return nil
	}
	value := r.URL.Query().Get(name)
	return &value
}

func requiredString(w http.ResponseWriter, r *http.Request, names ...string) ([]string, bool) {
	values := make([]string, len(names))
	for i, name := range names {
		v := r.URL.Query().Get(name)
		if v == "" {
			http.Error(w, "Required parameter missing", http.StatusBadRequest)
			return nil, false
		}
		values[i] = v
	}
	return values, true
}

func intQuery(r *http.Request, name string, fallback int) (int, bool) {
	raw := r.URL.Query().Get(name)
	if raw == "" {
		return fallback, true
	}
	value, err := strconv.Atoi(raw)
	if err != nil {
		return 0, false
	}
	return value, true
}

func (s *Server) overview(w http.ResponseWriter, r *http.Request) {
	if !s.storeAvailable() {
		s.databaseUnavailable(w)
		return
	}
	result, err := s.Read.Overview(r.Context(), isNoCache(r))
	if err != nil {
		writeError(w, http.StatusInternalServerError, err.Error())
		return
	}
	writeJSON(w, http.StatusOK, result)
}

func (s *Server) coverage(w http.ResponseWriter, r *http.Request) {
	if !s.storeAvailable() {
		s.databaseUnavailable(w)
		return
	}
	result, err := s.Read.Coverage(r.Context(), isNoCache(r))
	if err != nil {
		writeError(w, http.StatusInternalServerError, err.Error())
		return
	}
	writeJSON(w, http.StatusOK, nonNil(result))
}

func (s *Server) series(w http.ResponseWriter, r *http.Request) {
	if !s.storeAvailable() {
		s.databaseUnavailable(w)
		return
	}
	values, ok := requiredString(w, r, "entity", "metric")
	if !ok {
		return
	}
	result, err := s.Read.Series(r.Context(), values[0], values[1], isNoCache(r))
	if err != nil {
		writeError(w, http.StatusInternalServerError, err.Error())
		return
	}
	writeJSON(w, http.StatusOK, nonNil(result))
}

func (s *Server) seriesExport(w http.ResponseWriter, r *http.Request) {
	if !s.storeAvailable() {
		s.databaseUnavailable(w)
		return
	}
	values, ok := requiredString(w, r, "entity", "metric")
	if !ok {
		return
	}
	points, err := s.Read.Series(r.Context(), values[0], values[1], isNoCache(r))
	if err != nil {
		writeError(w, http.StatusInternalServerError, err.Error())
		return
	}
	w.Header().Set("Content-Type", "text/csv")
	w.Header().Set("Content-Disposition", fmt.Sprintf("attachment; filename=%q", values[0]+"-"+values[1]+".csv"))
	_, _ = w.Write([]byte(renderCSV(points)))
}

func (s *Server) snapshot(w http.ResponseWriter, r *http.Request) {
	if !s.storeAvailable() {
		s.databaseUnavailable(w)
		return
	}
	limit, ok := intQuery(r, "limit", 200)
	if !ok {
		http.Error(w, "Invalid limit", http.StatusBadRequest)
		return
	}
	result, err := s.Read.Snapshot(r.Context(), queryString(r, "entity"), queryString(r, "metric"), queryString(r, "category"), limit, isNoCache(r))
	if err != nil {
		writeError(w, http.StatusInternalServerError, err.Error())
		return
	}
	writeJSON(w, http.StatusOK, nonNil(result))
}

func (s *Server) entities(w http.ResponseWriter, r *http.Request) {
	if !s.storeAvailable() {
		s.databaseUnavailable(w)
		return
	}
	limit, ok := intQuery(r, "limit", 500)
	if !ok {
		http.Error(w, "Invalid limit", http.StatusBadRequest)
		return
	}
	result, err := s.Read.Entities(r.Context(), queryString(r, "q"), queryString(r, "type"), limit, isNoCache(r))
	if err != nil {
		writeError(w, http.StatusInternalServerError, err.Error())
		return
	}
	writeJSON(w, http.StatusOK, nonNil(result))
}

func (s *Server) runs(w http.ResponseWriter, r *http.Request) {
	if !s.storeAvailable() {
		s.databaseUnavailable(w)
		return
	}
	limit, ok := intQuery(r, "limit", 50)
	if !ok {
		http.Error(w, "Invalid limit", http.StatusBadRequest)
		return
	}
	result, err := s.Read.Runs(r.Context(), limit, isNoCache(r))
	if err != nil {
		writeError(w, http.StatusInternalServerError, err.Error())
		return
	}
	writeJSON(w, http.StatusOK, nonNil(result))
}

func (s *Server) growth(w http.ResponseWriter, r *http.Request) {
	if !s.storeAvailable() {
		s.databaseUnavailable(w)
		return
	}
	values, ok := requiredString(w, r, "metric", "entity")
	if !ok {
		return
	}
	kind := r.URL.Query().Get("kind")
	if kind == "" {
		kind = "yoy"
	}
	periods, ok := intQuery(r, "periods", 10)
	if !ok {
		http.Error(w, "Invalid periods", http.StatusBadRequest)
		return
	}
	result, err := s.Read.Analytics.Growth(r.Context(), values[0], values[1], kind, periods)
	if err != nil {
		writeError(w, http.StatusBadRequest, err.Error())
		return
	}
	writeJSON(w, http.StatusOK, nonNil(result))
}

func (s *Server) ranking(w http.ResponseWriter, r *http.Request) {
	if !s.storeAvailable() {
		s.databaseUnavailable(w)
		return
	}
	values, ok := requiredString(w, r, "metric", "period")
	if !ok {
		return
	}
	direction := r.URL.Query().Get("direction")
	if direction == "" {
		direction = "desc"
	}
	limit, ok := intQuery(r, "limit", 10)
	if !ok {
		http.Error(w, "Invalid limit", http.StatusBadRequest)
		return
	}
	result, err := s.Read.Analytics.Ranking(r.Context(), values[0], values[1], direction, limit)
	if err != nil {
		writeError(w, http.StatusInternalServerError, err.Error())
		return
	}
	writeJSON(w, http.StatusOK, nonNil(result))
}

func (s *Server) correlation(w http.ResponseWriter, r *http.Request) {
	if !s.storeAvailable() {
		s.databaseUnavailable(w)
		return
	}
	values, ok := requiredString(w, r, "metricA", "metricB", "period")
	if !ok {
		return
	}
	result, err := s.Read.Analytics.Correlation(r.Context(), values[0], values[1], values[2])
	if err != nil {
		writeError(w, http.StatusInternalServerError, err.Error())
		return
	}
	writeJSON(w, http.StatusOK, nonNil(result))
}

func (s *Server) freshness(w http.ResponseWriter, r *http.Request) {
	if !s.storeAvailable() {
		s.databaseUnavailable(w)
		return
	}
	result, err := s.Read.Freshness(r.Context(), isNoCache(r))
	if err != nil {
		writeError(w, http.StatusInternalServerError, err.Error())
		return
	}
	writeJSON(w, http.StatusOK, nonNil(result))
}

func (s *Server) lakeStatus(w http.ResponseWriter, r *http.Request) {
	result, err := s.Read.LakeStatus(r.Context(), isNoCache(r))
	if err != nil {
		writeError(w, http.StatusInternalServerError, err.Error())
		return
	}
	writeJSON(w, http.StatusOK, result)
}

func (s *Server) catalogMetrics(w http.ResponseWriter, r *http.Request) {
	items := make([]MetricItem, 0, len(s.Catalog.Codes))
	for _, code := range s.Catalog.Codes {
		m := s.Catalog.ByCode[code]
		items = append(items, MetricItem{Code: code, Name: m.MetricName, Category: m.Category, Frequency: m.Frequency})
	}
	writeJSON(w, http.StatusOK, items)
}

func nonNil[T any](values []T) []T {
	if values == nil {
		return []T{}
	}
	return values
}
