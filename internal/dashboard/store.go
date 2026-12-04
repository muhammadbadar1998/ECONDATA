package dashboard

import (
	"encoding/json"
	"fmt"
	"os"
	"path/filepath"
	"strings"
	"sync"
	"time"
)

// CurrentVersion is the layout schema version.
const CurrentVersion = 1

// MaxWidgets is the maximum widget count.
const MaxWidgets = 24

// GridColumns is the GridStack column count.
const GridColumns = 12

// AllowedTypes is the closed widget-type vocabulary.
var AllowedTypes = map[string]struct{}{
	"series": {}, "coverage": {}, "snapshot": {}, "runs": {}, "growth": {}, "ranking": {}, "correlation": {}, "freshness": {},
}

// Config is a widget configuration.
type Config struct {
	Entity    *string `json:"entity"`
	Metric    *string `json:"metric"`
	Category  *string `json:"category"`
	Kind      *string `json:"kind"`
	Period    *string `json:"period"`
	Direction *string `json:"direction"`
	MetricA   *string `json:"metric_a"`
	MetricB   *string `json:"metric_b"`
	Periods   *int    `json:"periods"`
}

// Widget is one dashboard widget.
type Widget struct {
	ID     string `json:"id"`
	Type   string `json:"type"`
	Title  string `json:"title"`
	X      int    `json:"x"`
	Y      int    `json:"y"`
	W      int    `json:"w"`
	H      int    `json:"h"`
	Config Config `json:"config"`
}

// Layout is the persisted dashboard.
type Layout struct {
	Version  int      `json:"version"`
	Widgets  []Widget `json:"widgets"`
	Revision int64    `json:"revision"`
}

// LoadResult is the layout plus recovery metadata.
type LoadResult struct {
	Layout     Layout
	Warning    *string
	BackupPath *string
}

// SaveResult is the compare-and-swap outcome.
type SaveResult struct {
	Saved    bool
	Revision int64
	Error    string
}

// Store persists the dashboard layout.
type Store struct {
	Path string
	mu   sync.Mutex
}

// NewStore constructs a layout store.
func NewStore(path string) *Store { return &Store{Path: path} }

// Load returns the layout, recovering corrupt files.
func (s *Store) Load() Layout { return s.LoadWithStatus().Layout }

// LoadWithStatus loads the layout and quarantines invalid files.
func (s *Store) LoadWithStatus() LoadResult {
	data, err := os.ReadFile(s.Path)
	if err != nil {
		if os.IsNotExist(err) {
			return LoadResult{Layout: DefaultLayout()}
		}
		return s.recover(err.Error())
	}
	var layout Layout
	if err := json.Unmarshal(data, &layout); err != nil {
		return s.recover(err.Error())
	}
	if problem := Validate(&layout); problem != "" {
		return s.recover(problem)
	}
	if layout.Widgets == nil {
		layout.Widgets = []Widget{}
	}
	return LoadResult{Layout: layout}
}

func (s *Store) recover(reason string) LoadResult {
	backup := s.Path + ".corrupt-" + time.Now().UTC().Format("20060102T150405000Z") + ".bak"
	if err := os.Rename(s.Path, backup); err != nil {
		warning := fmt.Sprintf("The dashboard layout was invalid (%s) and could not be backed up (%s); autosave is paused until you acknowledge.", reason, err)
		return LoadResult{Layout: DefaultLayout(), Warning: &warning}
	}
	warning := fmt.Sprintf("The dashboard layout was invalid (%s). A backup was saved to %s; autosave is paused until you acknowledge.", reason, backup)
	return LoadResult{Layout: DefaultLayout(), Warning: &warning, BackupPath: &backup}
}

func (s *Store) readRevision() int64 {
	data, err := os.ReadFile(s.Path)
	if err != nil {
		return 0
	}
	var layout Layout
	if json.Unmarshal(data, &layout) != nil {
		return 0
	}
	return layout.Revision
}

// Save writes a new revision.
func (s *Store) Save(layout Layout) error {
	if problem := Validate(&layout); problem != "" {
		return fmt.Errorf("%s", problem)
	}
	s.mu.Lock()
	defer s.mu.Unlock()
	revision := s.readRevision() + 1
	return s.writeLocked(layout, revision)
}

// TrySave writes only when the persisted revision matches.
func (s *Store) TrySave(layout Layout, expected int64) SaveResult {
	if problem := Validate(&layout); problem != "" {
		return SaveResult{Error: problem}
	}
	s.mu.Lock()
	defer s.mu.Unlock()
	current := s.readRevision()
	if current != expected {
		return SaveResult{Saved: false, Revision: current, Error: "The layout was changed in another tab."}
	}
	revision := current + 1
	if err := s.writeLocked(layout, revision); err != nil {
		return SaveResult{Error: err.Error()}
	}
	return SaveResult{Saved: true, Revision: revision}
}

func (s *Store) writeLocked(layout Layout, revision int64) error {
	if err := os.MkdirAll(filepath.Dir(s.Path), 0o755); err != nil {
		return err
	}
	layout.Revision = revision
	data, err := json.MarshalIndent(layout, "", "  ")
	if err != nil {
		return err
	}
	temp := s.Path + ".tmp"
	if err := os.WriteFile(temp, data, 0o644); err != nil {
		return err
	}
	return os.Rename(temp, s.Path)
}

func tooLong(value *string) bool { return value != nil && len(*value) > 64 }

// Validate returns the first user-visible problem, or "" when valid.
func Validate(layout *Layout) string {
	if layout == nil {
		return "Layout is required."
	}
	if layout.Version != CurrentVersion {
		return fmt.Sprintf("Unsupported layout version: %d.", layout.Version)
	}
	if layout.Widgets == nil {
		return "Widgets are required."
	}
	if len(layout.Widgets) > MaxWidgets {
		return fmt.Sprintf("At most %d widgets are allowed.", MaxWidgets)
	}
	ids := map[string]struct{}{}
	for _, widget := range layout.Widgets {
		if strings.TrimSpace(widget.ID) == "" || len(widget.ID) > 64 {
			return "Widget id must be between 1 and 64 characters."
		}
		if _, dup := ids[widget.ID]; dup {
			return fmt.Sprintf("Duplicate widget id: %s.", widget.ID)
		}
		ids[widget.ID] = struct{}{}
		if _, ok := AllowedTypes[widget.Type]; !ok {
			return fmt.Sprintf("Unknown widget type: %s.", widget.Type)
		}
		if len(widget.Title) > 120 {
			return "Widget title must be at most 120 characters."
		}
		if widget.X < 0 || widget.X >= GridColumns || widget.Y < 0 || widget.Y > 1000 {
			return fmt.Sprintf("Widget '%s' has an invalid position.", widget.ID)
		}
		if widget.W < 1 || widget.W > GridColumns || widget.H < 1 || widget.H > GridColumns {
			return fmt.Sprintf("Widget '%s' has an invalid size.", widget.ID)
		}
		config := widget.Config
		if tooLong(config.Entity) || tooLong(config.Metric) || tooLong(config.Category) || tooLong(config.Kind) ||
			tooLong(config.Period) || tooLong(config.Direction) || tooLong(config.MetricA) || tooLong(config.MetricB) {
			return fmt.Sprintf("Widget '%s' has an invalid config value.", widget.ID)
		}
		if widget.Type == "growth" && config.Periods != nil && (*config.Periods < 1 || *config.Periods > 50) {
			return fmt.Sprintf("Widget '%s' has an invalid periods value.", widget.ID)
		}
		var required []*string
		switch widget.Type {
		case "series":
			required = []*string{config.Entity, config.Metric}
		case "snapshot":
			required = []*string{config.Entity}
		case "growth":
			required = []*string{config.Entity, config.Metric}
		case "ranking":
			required = []*string{config.Metric, config.Period}
		case "correlation":
			required = []*string{config.MetricA, config.MetricB, config.Period}
		}
		for _, value := range required {
			if value == nil || strings.TrimSpace(*value) == "" {
				return fmt.Sprintf("Widget '%s' is missing required config.", widget.ID)
			}
		}
		if widget.Type == "growth" && (config.Kind == nil || (*config.Kind != "yoy" && *config.Kind != "cagr")) {
			return fmt.Sprintf("Widget '%s' has an invalid growth kind.", widget.ID)
		}
		if widget.Type == "ranking" && (config.Direction == nil || (*config.Direction != "asc" && *config.Direction != "desc")) {
			return fmt.Sprintf("Widget '%s' has an invalid ranking direction.", widget.ID)
		}
	}
	return ""
}

func sp(value string) *string { return &value }

// DefaultLayout is the four-widget starting dashboard.
func DefaultLayout() Layout {
	return Layout{Version: CurrentVersion, Widgets: []Widget{
		{ID: "w_series", Type: "series", Title: "USA - GDP (current US$)", X: 0, Y: 0, W: 6, H: 3, Config: Config{Entity: sp("USA"), Metric: sp("gdp_usd")}},
		{ID: "w_coverage", Type: "coverage", Title: "Observations by metric", X: 6, Y: 0, W: 6, H: 3, Config: Config{}},
		{ID: "w_snapshot", Type: "snapshot", Title: "USA - latest values", X: 0, Y: 3, W: 6, H: 3, Config: Config{Entity: sp("USA")}},
		{ID: "w_runs", Type: "runs", Title: "Execution seconds per run", X: 6, Y: 3, W: 6, H: 3, Config: Config{}},
	}}
}
