package api

import (
	"encoding/json"
	"net/http"
	"strconv"

	"github.com/muhammadbadar1998/econdata/internal/dashboard"
)

func (s *Server) getDashboardLayout(w http.ResponseWriter, r *http.Request) {
	writeJSON(w, http.StatusOK, s.Dashboard.Load())
}

func (s *Server) putDashboardLayout(w http.ResponseWriter, r *http.Request) {
	var layout *dashboard.Layout
	if err := json.NewDecoder(r.Body).Decode(&layout); err != nil {
		writeError(w, http.StatusBadRequest, "invalid JSON body")
		return
	}
	if problem := dashboard.Validate(layout); problem != "" {
		writeError(w, http.StatusBadRequest, problem)
		return
	}
	if expectedRaw := r.URL.Query().Get("expected_revision"); expectedRaw != "" {
		expected, err := strconv.ParseInt(expectedRaw, 10, 64)
		if err != nil {
			writeError(w, http.StatusBadRequest, "invalid expected_revision")
			return
		}
		result := s.Dashboard.TrySave(*layout, expected)
		if !result.Saved {
			writeJSON(w, http.StatusConflict, map[string]any{"error": result.Error, "revision": result.Revision})
			return
		}
		w.Header().Set("X-Layout-Revision", strconv.FormatInt(result.Revision, 10))
		w.WriteHeader(http.StatusNoContent)
		return
	}
	if err := s.Dashboard.Save(*layout); err != nil {
		writeError(w, http.StatusBadRequest, err.Error())
		return
	}
	w.Header().Set("X-Layout-Revision", strconv.FormatInt(s.Dashboard.Load().Revision, 10))
	w.WriteHeader(http.StatusNoContent)
}
