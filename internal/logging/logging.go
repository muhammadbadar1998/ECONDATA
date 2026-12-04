package logging

import (
	"context"
	"io"
	"log/slog"
	"os"
	"path/filepath"
	"strconv"
	"strings"
	"sync"
	"time"
)

// Options configures the shared logging host.
type Options struct {
	OutputDir    string
	SolutionPath string
	Basename     string
	MinLevel     slog.Level
	ConsoleOut   io.Writer
	ConsoleErr   io.Writer
	Extra        slog.Handler
}

// CloseFunc flushes and closes the file sinks.
type CloseFunc func()

// New builds a slog logger that appends to the dated/latest/solution log files,
// mirrors console output (stdout below ERROR, stderr at ERROR+), and optionally
// fans out to an extra handler such as the in-memory job sink.
func New(opts Options) (*slog.Logger, CloseFunc) {
	if opts.Basename == "" {
		opts.Basename = "pipeline"
	}
	logsDir := filepath.Join(opts.OutputDir, "logs")
	_ = os.MkdirAll(logsDir, 0o755)
	date := time.Now().UTC().Format("2006-01-02")
	dated := newRotatingFile(filepath.Join(logsDir, opts.Basename+"_"+date+".log"), 50*1024*1024, 5)
	latest := newRotatingFile(filepath.Join(opts.OutputDir, opts.Basename+".log"), 5*1024*1024, 5)
	var solution *rotatingFile
	if opts.SolutionPath != "" {
		_ = os.MkdirAll(filepath.Dir(opts.SolutionPath), 0o755)
		solution = newRotatingFile(opts.SolutionPath, 20*1024*1024, 14)
	}
	handler := &handler{
		minLevel: opts.MinLevel,
		basename: opts.Basename,
		dated:    dated,
		latest:   latest,
		solution: solution,
		out:      opts.ConsoleOut,
		err:      opts.ConsoleErr,
		extra:    opts.Extra,
	}
	return slog.New(handler), func() {
		dated.close()
		latest.close()
		if solution != nil {
			solution.close()
		}
	}
}

// SolutionPath resolves the shared solution log path, honouring ECONDATA_LOG_DIR.
func SolutionPath(root, overrideDir string) string {
	if strings.TrimSpace(overrideDir) != "" {
		return filepath.Join(overrideDir, "econdata.txt")
	}
	return filepath.Join(root, "logs", "econdata.txt")
}

// ParseLevel mirrors AppConfig's LOG_LEVEL vocabulary.
func ParseLevel(name string) (slog.Level, bool) {
	switch strings.ToUpper(strings.TrimSpace(name)) {
	case "VERBOSE", "TRACE", "DEBUG":
		return slog.LevelDebug, false
	case "INFO":
		return slog.LevelInfo, false
	case "WARN", "WARNING":
		return slog.LevelWarn, false
	case "ERROR":
		return slog.LevelError, false
	case "FATAL", "CRITICAL":
		return slog.LevelError, false
	default:
		return slog.LevelInfo, true
	}
}

type handler struct {
	minLevel slog.Level
	basename string
	attrs    []slog.Attr
	group    string
	dated    *rotatingFile
	latest   *rotatingFile
	solution *rotatingFile
	out      io.Writer
	err      io.Writer
	extra    slog.Handler
}

func (h *handler) Enabled(_ context.Context, level slog.Level) bool { return level >= h.minLevel }

func (h *handler) WithAttrs(attrs []slog.Attr) slog.Handler {
	next := *h
	next.attrs = append(append([]slog.Attr{}, h.attrs...), attrs...)
	return &next
}

func (h *handler) WithGroup(name string) slog.Handler {
	next := *h
	if name != "" {
		if next.group == "" {
			next.group = name
		} else {
			next.group += "." + name
		}
	}
	return &next
}

func (h *handler) Handle(ctx context.Context, record slog.Record) error {
	if record.Level < h.minLevel {
		return nil
	}
	line := h.format(record)
	payload := []byte(line + "\n")
	h.dated.write(payload)
	h.latest.write(payload)
	if h.solution != nil {
		h.solution.write(payload)
	}
	switch {
	case record.Level >= slog.LevelError && h.err != nil:
		_, _ = h.err.Write(payload)
	case h.out != nil:
		_, _ = h.out.Write(payload)
	case h.err != nil:
		_, _ = h.err.Write(payload)
	}
	if h.extra != nil {
		_ = h.extra.Handle(ctx, record)
	}
	return nil
}

func (h *handler) format(record slog.Record) string {
	var b strings.Builder
	b.WriteString(record.Time.UTC().Format("2006-01-02 15:04:05.0000"))
	b.WriteString(" [")
	b.WriteString(levelName(record.Level))
	b.WriteString("] ")
	b.WriteString(h.basename)
	b.WriteString(": ")
	b.WriteString(record.Message)
	for _, attr := range h.attrs {
		b.WriteString(" ")
		b.WriteString(attr.Key)
		b.WriteString("=")
		b.WriteString(attr.Value.String())
	}
	record.Attrs(func(attr slog.Attr) bool {
		b.WriteString(" ")
		if h.group != "" {
			b.WriteString(h.group)
			b.WriteString(".")
		}
		b.WriteString(attr.Key)
		b.WriteString("=")
		b.WriteString(attr.Value.String())
		return true
	})
	return b.String()
}

func levelName(level slog.Level) string {
	switch {
	case level >= slog.LevelError:
		return "ERROR"
	case level >= slog.LevelWarn:
		return "WARN"
	case level >= slog.LevelInfo:
		return "INFO"
	default:
		return "DEBUG"
	}
}

// rotatingFile appends to a file, rotating to numbered backups when it grows.
type rotatingFile struct {
	mu       sync.Mutex
	path     string
	maxBytes int64
	backups  int
	file     *os.File
	size     int64
}

func newRotatingFile(path string, maxBytes int64, backups int) *rotatingFile {
	return &rotatingFile{path: path, maxBytes: maxBytes, backups: backups}
}

func (r *rotatingFile) write(payload []byte) {
	r.mu.Lock()
	defer r.mu.Unlock()
	if r.file == nil {
		r.open()
	}
	if r.file == nil {
		return
	}
	if r.size+int64(len(payload)) > r.maxBytes {
		r.rotate()
		if r.file == nil {
			return
		}
	}
	n, err := r.file.Write(payload)
	if err == nil {
		r.size += int64(n)
	}
}

func (r *rotatingFile) open() {
	file, err := os.OpenFile(r.path, os.O_CREATE|os.O_WRONLY|os.O_APPEND, 0o644)
	if err != nil {
		return
	}
	info, err := file.Stat()
	if err != nil {
		file.Close()
		return
	}
	r.file = file
	r.size = info.Size()
}

func (r *rotatingFile) rotate() {
	if r.file != nil {
		_ = r.file.Close()
		r.file = nil
	}
	for i := r.backups - 1; i >= 1; i-- {
		_ = os.Rename(r.path+"."+strconv.Itoa(i), r.path+"."+strconv.Itoa(i+1))
	}
	_ = os.Rename(r.path, r.path+".1")
	r.size = 0
	r.open()
}

func (r *rotatingFile) close() {
	r.mu.Lock()
	defer r.mu.Unlock()
	if r.file != nil {
		_ = r.file.Close()
		r.file = nil
	}
}
