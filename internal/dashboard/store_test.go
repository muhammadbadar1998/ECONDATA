package dashboard

import (
	"os"
	"path/filepath"
	"strings"
	"testing"
)

func TestValidateMessages(t *testing.T) {
	if got := Validate(nil); got != "Layout is required." {
		t.Fatalf("nil: %q", got)
	}
	layout := DefaultLayout()
	layout.Version = 9
	if got := Validate(&layout); got != "Unsupported layout version: 9." {
		t.Fatalf("version: %q", got)
	}
	layout = DefaultLayout()
	layout.Widgets = make([]Widget, 25)
	if got := Validate(&layout); got != "At most 24 widgets are allowed." {
		t.Fatalf("max: %q", got)
	}
	layout = DefaultLayout()
	layout.Widgets[0].Title = strings.Repeat("x", 121)
	if got := Validate(&layout); got != "Widget title must be at most 120 characters." {
		t.Fatalf("title: %q", got)
	}
	layout = DefaultLayout()
	layout.Widgets[0].X = 12
	if got := Validate(&layout); got != "Widget 'w_series' has an invalid position." {
		t.Fatalf("position: %q", got)
	}
	layout = DefaultLayout()
	layout.Widgets[0].Config.Metric = nil
	if got := Validate(&layout); got != "Widget 'w_series' is missing required config." {
		t.Fatalf("required: %q", got)
	}
}

func TestSaveRevisionsAndCAS(t *testing.T) {
	dir := t.TempDir()
	store := NewStore(filepath.Join(dir, "dashboards.json"))
	if store.Load().Revision != 0 {
		t.Fatal("expected missing file revision 0")
	}
	layout := DefaultLayout()
	if err := store.Save(layout); err != nil {
		t.Fatal(err)
	}
	if got := store.Load().Revision; got != 1 {
		t.Fatalf("revision = %d, want 1", got)
	}
	if err := store.Save(layout); err != nil {
		t.Fatal(err)
	}
	if got := store.Load().Revision; got != 2 {
		t.Fatalf("revision = %d, want 2", got)
	}
	result := store.TrySave(layout, 1)
	if result.Saved || result.Error != "The layout was changed in another tab." {
		t.Fatalf("stale CAS = %+v", result)
	}
	result = store.TrySave(layout, 2)
	if !result.Saved || result.Revision != 3 {
		t.Fatalf("CAS = %+v", result)
	}
}

func TestCorruptLayoutQuarantined(t *testing.T) {
	dir := t.TempDir()
	path := filepath.Join(dir, "dashboards.json")
	if err := os.WriteFile(path, []byte("{not json"), 0o644); err != nil {
		t.Fatal(err)
	}
	store := NewStore(path)
	result := store.LoadWithStatus()
	if result.Warning == nil || result.BackupPath == nil {
		t.Fatalf("expected recovery, got %+v", result)
	}
	if _, err := os.Stat(*result.BackupPath); err != nil {
		t.Fatalf("backup missing: %v", err)
	}
	if !strings.Contains(*result.BackupPath, ".corrupt-") {
		t.Fatalf("backup name: %s", *result.BackupPath)
	}
	if len(result.Layout.Widgets) != 4 {
		t.Fatalf("expected default layout, got %d widgets", len(result.Layout.Widgets))
	}
}
