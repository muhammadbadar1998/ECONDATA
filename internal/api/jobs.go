package api

import (
	"context"
	"encoding/json"
	"net/http"
	"strconv"

	"github.com/muhammadbadar1998/econdata/internal/jobs"
)

func (s *Server) startJob(w http.ResponseWriter, r *http.Request) {
	var request jobs.Request
	if err := json.NewDecoder(r.Body).Decode(&request); err != nil {
		writeError(w, http.StatusBadRequest, "invalid JSON body")
		return
	}
	if request.Kind < jobs.KindCheck || request.Kind > jobs.KindRunAll {
		writeError(w, http.StatusBadRequest, "unknown job kind")
		return
	}
	started, jobID := s.Jobs.TryStart(context.Background(), request)
	if !started {
		writeJSON(w, http.StatusConflict, map[string]any{"busy": true, "job": s.Jobs.Snapshot()})
		return
	}
	w.Header().Set("Location", "/api/jobs/current")
	writeJSON(w, http.StatusAccepted, map[string]string{"job_id": jobID})
}

func (s *Server) currentJob(w http.ResponseWriter, r *http.Request) {
	writeJSON(w, http.StatusOK, s.Jobs.Snapshot())
}

func (s *Server) cancelJob(w http.ResponseWriter, r *http.Request) {
	id := r.PathValue("id")
	if s.Jobs.Cancel(id) {
		w.WriteHeader(http.StatusAccepted)
		return
	}
	w.WriteHeader(http.StatusNotFound)
}

func (s *Server) jobLog(w http.ResponseWriter, r *http.Request) {
	id := r.PathValue("id")
	since, _ := strconv.ParseInt(r.URL.Query().Get("since"), 10, 64)
	exists := s.Jobs.Snapshot().JobID
	entries := []jobs.LogEntry{}
	if exists != nil && *exists == id && s.Sink != nil {
		entries = s.Sink.Snapshot(id, since)
	}
	writeJSON(w, http.StatusOK, entries)
}
