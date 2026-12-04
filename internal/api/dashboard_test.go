package api_test

import (
	"bytes"
	"encoding/json"
	"io"
	"log/slog"
	"net/http"
	"net/http/httptest"
	"path/filepath"
	"strings"
	"testing"

	"github.com/muhammadbadar1998/econdata/internal/api"
	"github.com/muhammadbadar1998/econdata/internal/dashboard"
)

func dashboardServer(t *testing.T) (*httptest.Server, *dashboard.Store) {
	t.Helper()
	store := dashboard.NewStore(filepath.Join(t.TempDir(), "dashboards.json"))
	server := httptest.NewServer((&api.Server{Dashboard: store, Logger: slog.New(slog.NewTextHandler(io.Discard, nil))}).Handler())
	t.Cleanup(server.Close)
	return server, store
}

func putLayout(t *testing.T, url string, layout dashboard.Layout) *http.Response {
	t.Helper()
	payload, _ := json.Marshal(layout)
	request, _ := http.NewRequest(http.MethodPut, url, bytes.NewReader(payload))
	request.Header.Set("Content-Type", "application/json")
	resp, err := http.DefaultClient.Do(request)
	if err != nil {
		t.Fatal(err)
	}
	return resp
}

func TestDashboardCAS(t *testing.T) {
	server, store := dashboardServer(t)

	resp, err := http.Get(server.URL + "/api/dashboard/layout")
	if err != nil {
		t.Fatal(err)
	}
	var loaded dashboard.Layout
	_ = json.NewDecoder(resp.Body).Decode(&loaded)
	resp.Body.Close()
	if loaded.Version != 1 || len(loaded.Widgets) != 4 || loaded.Revision != 0 {
		t.Fatalf("default layout = %+v", loaded)
	}

	resp = putLayout(t, server.URL+"/api/dashboard/layout?expected_revision=0", loaded)
	resp.Body.Close()
	if resp.StatusCode != http.StatusNoContent {
		t.Fatalf("first CAS status = %d", resp.StatusCode)
	}
	if got := store.Load().Revision; got != 1 {
		t.Fatalf("revision = %d, want 1", got)
	}

	resp = putLayout(t, server.URL+"/api/dashboard/layout?expected_revision=0", loaded)
	body, _ := io.ReadAll(resp.Body)
	resp.Body.Close()
	if resp.StatusCode != http.StatusConflict || !strings.Contains(string(body), "The layout was changed in another tab.") {
		t.Fatalf("stale CAS = %d %s", resp.StatusCode, body)
	}

	resp = putLayout(t, server.URL+"/api/dashboard/layout?expected_revision=1", loaded)
	resp.Body.Close()
	if resp.StatusCode != http.StatusNoContent {
		t.Fatalf("second CAS status = %d", resp.StatusCode)
	}

	bad := dashboard.DefaultLayout()
	bad.Version = 9
	resp = putLayout(t, server.URL+"/api/dashboard/layout", bad)
	body, _ = io.ReadAll(resp.Body)
	resp.Body.Close()
	if resp.StatusCode != http.StatusBadRequest || !strings.Contains(string(body), "Unsupported layout version: 9.") {
		t.Fatalf("validation = %d %s", resp.StatusCode, body)
	}
}
