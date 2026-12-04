package store

import (
	"database/sql"
	"fmt"
	"net/url"
	"os"
	"path/filepath"
	"strings"

	_ "modernc.org/sqlite"
	_ "modernc.org/sqlite/vec"
)

const busyTimeoutMS = 5000

// Factory creates SQLite connections for a database file with the pragmas the
// pipeline relies on.
type Factory struct {
	Path     string
	rw       *sql.DB
	ro       *sql.DB
	inMemory bool
}

// NewFactory creates a factory and ensures the parent directory exists.
func NewFactory(databasePath string) (*Factory, error) {
	if strings.TrimSpace(databasePath) == "" {
		return nil, fmt.Errorf("database path is required")
	}
	inMemory := strings.EqualFold(databasePath, ":memory:")
	if !inMemory {
		abs, err := filepath.Abs(databasePath)
		if err == nil {
			databasePath = abs
		}
		if err := os.MkdirAll(filepath.Dir(databasePath), 0o755); err != nil {
			return nil, err
		}
	}
	return &Factory{Path: databasePath, inMemory: inMemory}, nil
}

func (f *Factory) rwDSN() string {
	pragmas := []string{
		"busy_timeout(" + fmt.Sprint(busyTimeoutMS) + ")",
		"foreign_keys(1)",
		"journal_mode(WAL)",
		"synchronous(NORMAL)",
		"query_only(0)",
	}
	return f.dsn("rwc", pragmas)
}

func (f *Factory) roDSN() string {
	if f.inMemory {
		return f.rwDSN()
	}
	return f.dsn("ro", []string{"busy_timeout(" + fmt.Sprint(busyTimeoutMS) + ")", "query_only(1)"})
}

func (f *Factory) dsn(mode string, pragmas []string) string {
	var b strings.Builder
	b.WriteString("file:")
	if f.inMemory {
		b.WriteString(":memory:")
	} else {
		b.WriteString(f.Path)
	}
	b.WriteString("?mode=")
	b.WriteString(mode)
	b.WriteString("&_time_format=sqlite")
	for _, p := range pragmas {
		b.WriteString("&_pragma=")
		b.WriteString(url.QueryEscape(p))
	}
	return b.String()
}

// Open returns the read-write handle (created lazily).
func (f *Factory) Open() (*sql.DB, error) {
	if f.rw != nil {
		return f.rw, nil
	}
	db, err := sql.Open("sqlite", f.rwDSN())
	if err != nil {
		return nil, err
	}
	db.SetMaxOpenConns(1)
	if f.inMemory {
		db.SetMaxIdleConns(1)
	}
	if err := db.Ping(); err != nil {
		db.Close()
		return nil, err
	}
	f.rw = db
	return db, nil
}

// OpenReadOnlyRaw opens a read-only handle without query_only, so VACUUM INTO
// can write a destination while never modifying the source.
func (f *Factory) OpenReadOnlyRaw() (*sql.DB, error) {
	if f.inMemory {
		return f.Open()
	}
	db, err := sql.Open("sqlite", f.dsn("ro", []string{"busy_timeout(" + fmt.Sprint(busyTimeoutMS) + ")"}))
	if err != nil {
		return nil, err
	}
	db.SetMaxOpenConns(1)
	if err := db.Ping(); err != nil {
		db.Close()
		return nil, err
	}
	return db, nil
}

// OpenReadOnly returns the read-only handle.
func (f *Factory) OpenReadOnly() (*sql.DB, error) {
	if f.ro != nil {
		return f.ro, nil
	}
	if f.inMemory {
		return f.Open()
	}
	db, err := sql.Open("sqlite", f.roDSN())
	if err != nil {
		return nil, err
	}
	db.SetMaxOpenConns(1)
	if err := db.Ping(); err != nil {
		db.Close()
		return nil, err
	}
	f.ro = db
	return db, nil
}

// Close closes both handles.
func (f *Factory) Close() error {
	var first error
	if f.rw != nil {
		if err := f.rw.Close(); err != nil {
			first = err
		}
		f.rw = nil
	}
	if f.ro != nil {
		if err := f.ro.Close(); err != nil && first == nil {
			first = err
		}
		f.ro = nil
	}
	return first
}

// IsInMemory reports whether the factory targets an in-memory database.
func (f *Factory) IsInMemory() bool { return f.inMemory }
