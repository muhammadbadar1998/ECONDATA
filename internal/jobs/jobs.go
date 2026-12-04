package jobs

import (
	"context"
	"fmt"
	"log/slog"
	"strings"
	"sync"
	"time"
)

// Kind identifies a job type (numeric on the wire).
type Kind int

const (
	KindCheck Kind = iota
	KindInit
	KindExtract
	KindVectorize
	KindRunAll
)

// State is the job lifecycle state (numeric on the wire).
type State int

const (
	StateIdle State = iota
	StateRunning
	StateSucceeded
	StateFailed
	StateCancelled
)

// Request is the incoming job request.
type Request struct {
	Kind     Kind     `json:"kind"`
	Metrics  []string `json:"metrics"`
	LoadToDB bool     `json:"load_to_db"`
	Reembed  bool     `json:"reembed"`
	Bronze   bool     `json:"bronze"`
	Silver   bool     `json:"silver"`
}

// ProgressUpdate is one progress event.
type ProgressUpdate struct {
	Phase      string
	Message    string
	Current    int
	Total      int
	MetricCode string
	Records    int
	Upserted   int
	Seconds    float64
	StepState  string
}

// StepLine is one metric row in the job status.
type StepLine struct {
	Index      int     `json:"index"`
	MetricCode string  `json:"metric_code"`
	Records    int     `json:"records"`
	Upserted   int     `json:"upserted"`
	Seconds    float64 `json:"seconds"`
	State      string  `json:"state"`
}

// Status is the job snapshot.
type Status struct {
	JobID      *string    `json:"job_id"`
	Kind       Kind       `json:"kind"`
	State      State      `json:"state"`
	StartedAt  *time.Time `json:"started_at"`
	FinishedAt *time.Time `json:"finished_at"`
	Error      *string    `json:"error"`
	Phase      *string    `json:"phase"`
	Message    *string    `json:"message"`
	Current    int        `json:"current"`
	Total      int        `json:"total"`
	Steps      []StepLine `json:"steps"`
}

// Executor runs one job.
type Executor interface {
	Execute(ctx context.Context, request Request, progress func(ProgressUpdate)) (string, bool)
}

// Service owns the single running job.
type Service struct {
	executor Executor
	sink     *Sink
	onDone   func()

	mu       sync.Mutex
	jobID    string
	counter  int64
	kind     Kind
	state    State
	started  *time.Time
	finished *time.Time
	errText  *string
	phase    *string
	message  *string
	current  int
	total    int
	steps    []StepLine
	cancel   context.CancelFunc
	running  chan struct{}
}

// NewService constructs a job service.
func NewService(executor Executor, sink *Sink, onDone func()) *Service {
	return &Service{executor: executor, sink: sink, onDone: onDone, state: StateIdle}
}

func strPtr(value string) *string { return &value }

func (s *Service) TryStart(parent context.Context, request Request) (bool, string) {
	s.mu.Lock()
	if s.state == StateRunning {
		id := s.jobID
		s.mu.Unlock()
		return false, id
	}
	s.counter++
	id := fmt.Sprintf("job_%d", s.counter)
	now := time.Now().UTC()
	s.jobID = id
	s.kind = request.Kind
	s.state = StateRunning
	s.started = &now
	s.finished = nil
	s.errText = nil
	s.phase = strPtr("starting")
	s.message = strPtr("Starting job")
	s.current = 0
	s.total = 0
	s.steps = nil
	ctx, cancel := context.WithCancel(parent)
	s.cancel = cancel
	done := make(chan struct{})
	s.running = done
	if s.sink != nil {
		s.sink.BeginJob(id)
	}
	s.mu.Unlock()

	go func() {
		defer close(done)
		defer cancel()
		message, success := s.executor.Execute(ctx, request, func(update ProgressUpdate) {
			s.applyProgress(id, update)
		})
		s.mu.Lock()
		if ctx.Err() != nil {
			s.state = StateCancelled
			s.errText = strPtr("Cancelled")
		} else if success {
			s.state = StateSucceeded
			s.message = strPtr(message)
		} else {
			s.state = StateFailed
			s.errText = strPtr(message)
			s.message = strPtr(message)
		}
		finished := time.Now().UTC()
		s.finished = &finished
		jobID := s.jobID
		s.mu.Unlock()
		if s.sink != nil {
			s.sink.EndJob(jobID)
		}
		if s.onDone != nil {
			s.onDone()
		}
	}()
	return true, id
}

func (s *Service) applyProgress(id string, update ProgressUpdate) {
	s.mu.Lock()
	defer s.mu.Unlock()
	if s.jobID != id {
		return
	}
	if update.Phase != "" {
		s.phase = strPtr(update.Phase)
	}
	if update.Message != "" {
		s.message = strPtr(update.Message)
	}
	s.current = update.Current
	s.total = update.Total
	if update.MetricCode != "" {
		stepState := update.StepState
		if stepState == "" {
			stepState = "running"
		}
		line := StepLine{Index: update.Current, MetricCode: update.MetricCode, Records: update.Records, Upserted: update.Upserted, Seconds: update.Seconds, State: stepState}
		found := false
		for i := range s.steps {
			if s.steps[i].Index == update.Current {
				s.steps[i] = line
				found = true
				break
			}
		}
		if !found {
			s.steps = append(s.steps, line)
		}
	}
}

// Snapshot returns the current status.
func (s *Service) Snapshot() Status {
	s.mu.Lock()
	defer s.mu.Unlock()
	steps := make([]StepLine, len(s.steps))
	copy(steps, s.steps)
	var jobID *string
	if s.jobID != "" {
		jobID = strPtr(s.jobID)
	}
	return Status{
		JobID: jobID, Kind: s.kind, State: s.state, StartedAt: s.started,
		FinishedAt: s.finished, Error: s.errText, Phase: s.phase, Message: s.message,
		Current: s.current, Total: s.total, Steps: steps,
	}
}

// Cancel cancels the running job with the given id.
func (s *Service) Cancel(jobID string) bool {
	s.mu.Lock()
	defer s.mu.Unlock()
	if s.state != StateRunning || s.jobID != jobID || s.cancel == nil {
		return false
	}
	s.cancel()
	s.message = strPtr("Cancelling")
	return true
}

// Stop waits for a running job to finish.
func (s *Service) Stop() {
	s.mu.Lock()
	cancel := s.cancel
	running := s.running
	s.mu.Unlock()
	if cancel != nil {
		cancel()
	}
	if running != nil {
		<-running
	}
}

// String renders a progress kind name.
func (k Kind) String() string {
	switch k {
	case KindCheck:
		return "check"
	case KindInit:
		return "init"
	case KindExtract:
		return "extract"
	case KindVectorize:
		return "vectorize"
	case KindRunAll:
		return "run_all"
	default:
		return "unknown"
	}
}

// Sink is a bounded in-memory log feed tagged with the active job.
type Sink struct {
	mu       sync.Mutex
	capacity int
	entries  []LogEntry
	sequence int64
	jobID    string
}

// LogEntry is one captured log line.
type LogEntry struct {
	Sequence  int64     `json:"sequence"`
	Timestamp time.Time `json:"timestamp"`
	Level     string    `json:"level"`
	Message   string    `json:"message"`
	JobID     *string   `json:"job_id"`
}

// NewSink creates a log sink with the given capacity.
func NewSink(capacity int) *Sink { return &Sink{capacity: capacity} }

// BeginJob tags subsequent entries.
func (s *Sink) BeginJob(jobID string) { s.mu.Lock(); s.jobID = jobID; s.mu.Unlock() }

// EndJob clears the tag only when it still matches.
func (s *Sink) EndJob(jobID string) {
	s.mu.Lock()
	if s.jobID == jobID {
		s.jobID = ""
	}
	s.mu.Unlock()
}

// Add appends one entry.
func (s *Sink) Add(level, message string) {
	s.mu.Lock()
	defer s.mu.Unlock()
	s.sequence++
	var job *string
	if s.jobID != "" {
		job = strPtr(s.jobID)
	}
	s.entries = append(s.entries, LogEntry{Sequence: s.sequence, Timestamp: time.Now().UTC(), Level: level, Message: message, JobID: job})
	if len(s.entries) > s.capacity {
		s.entries = s.entries[len(s.entries)-s.capacity:]
	}
}

// Snapshot returns entries for a job after a sequence.
func (s *Sink) Snapshot(jobID string, since int64) []LogEntry {
	s.mu.Lock()
	defer s.mu.Unlock()
	result := make([]LogEntry, 0)
	for _, entry := range s.entries {
		if entry.Sequence > since && entry.JobID != nil && *entry.JobID == jobID {
			result = append(result, entry)
		}
	}
	return result
}

// Handler adapts the sink to slog.
type Handler struct {
	sink  *Sink
	attrs []slog.Attr
	group string
}

// NewHandler wraps a sink as a slog handler.
func NewHandler(sink *Sink) *Handler { return &Handler{sink: sink} }

func (h *Handler) Enabled(context.Context, slog.Level) bool { return true }
func (h *Handler) WithAttrs(attrs []slog.Attr) slog.Handler {
	return &Handler{sink: h.sink, attrs: append(append([]slog.Attr{}, h.attrs...), attrs...), group: h.group}
}
func (h *Handler) WithGroup(name string) slog.Handler {
	group := name
	if h.group != "" {
		group = h.group + "." + name
	}
	return &Handler{sink: h.sink, attrs: append([]slog.Attr{}, h.attrs...), group: group}
}
func (h *Handler) Handle(_ context.Context, record slog.Record) error {
	parts := make([]string, 0, len(h.attrs))
	for _, attr := range h.attrs {
		parts = append(parts, attr.Key+"="+attr.Value.String())
	}
	record.Attrs(func(attr slog.Attr) bool {
		parts = append(parts, attr.Key+"="+attr.Value.String())
		return true
	})
	message := record.Message
	if len(parts) > 0 {
		message += " " + strings.Join(parts, " ")
	}
	h.sink.Add(record.Level.String(), message)
	return nil
}

// MultiHandler fans a record out to several handlers.
type MultiHandler struct{ handlers []slog.Handler }

// NewMultiHandler combines handlers.
func NewMultiHandler(handlers ...slog.Handler) *MultiHandler {
	return &MultiHandler{handlers: handlers}
}

func (m *MultiHandler) Enabled(ctx context.Context, level slog.Level) bool {
	for _, handler := range m.handlers {
		if handler.Enabled(ctx, level) {
			return true
		}
	}
	return false
}
func (m *MultiHandler) Handle(ctx context.Context, record slog.Record) error {
	for _, handler := range m.handlers {
		_ = handler.Handle(ctx, record.Clone())
	}
	return nil
}
func (m *MultiHandler) WithAttrs(attrs []slog.Attr) slog.Handler {
	next := make([]slog.Handler, 0, len(m.handlers))
	for _, handler := range m.handlers {
		next = append(next, handler.WithAttrs(attrs))
	}
	return &MultiHandler{handlers: next}
}
func (m *MultiHandler) WithGroup(name string) slog.Handler {
	next := make([]slog.Handler, 0, len(m.handlers))
	for _, handler := range m.handlers {
		next = append(next, handler.WithGroup(name))
	}
	return &MultiHandler{handlers: next}
}
