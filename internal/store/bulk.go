package store

import (
	"context"
	"database/sql"
	"fmt"
	"strings"
)

// MaxParametersPerStatement keeps chunked upserts well under SQLite's parameter cap.
const MaxParametersPerStatement = 900

// UpsertOptions describe a chunked INSERT ... ON CONFLICT statement.
type UpsertOptions struct {
	Table           string
	Columns         []string
	Rows            [][]any
	ConflictColumns []string
	UpdateColumns   []string
}

// BulkUpsert writes rows in one transaction, splitting statements by parameter cap.
func BulkUpsert(factory *Factory, opts UpsertOptions) (int, error) {
	if len(opts.Rows) == 0 {
		return 0, nil
	}
	db, err := factory.Open()
	if err != nil {
		return 0, err
	}
	ctx := context.Background()
	tx, err := db.BeginTx(ctx, nil)
	if err != nil {
		return 0, err
	}
	total, err := ExecUpsert(ctx, tx, opts)
	if err != nil {
		tx.Rollback()
		return 0, err
	}
	if err := tx.Commit(); err != nil {
		return 0, err
	}
	return total, nil
}

// ExecUpsert writes rows on a caller-owned transaction; it does not commit.
func ExecUpsert(ctx context.Context, tx *sql.Tx, opts UpsertOptions) (int, error) {
	if len(opts.Rows) == 0 {
		return 0, nil
	}
	conflict := ""
	if len(opts.ConflictColumns) > 0 {
		conflict = strings.Join(opts.ConflictColumns, ", ")
	}
	action := "DO NOTHING"
	if len(opts.UpdateColumns) > 0 {
		parts := make([]string, len(opts.UpdateColumns))
		for i, c := range opts.UpdateColumns {
			parts[i] = c + " = excluded." + c
		}
		action = "DO UPDATE SET " + strings.Join(parts, ", ")
	}

	header := fmt.Sprintf("INSERT INTO %s (%s) VALUES ", opts.Table, strings.Join(opts.Columns, ", "))
	chunkSize := MaxParametersPerStatement / len(opts.Columns)
	if chunkSize < 1 {
		chunkSize = 1
	}
	total := 0
	for offset := 0; offset < len(opts.Rows); offset += chunkSize {
		count := len(opts.Rows) - offset
		if count > chunkSize {
			count = chunkSize
		}
		var b strings.Builder
		b.WriteString(header)
		args := make([]any, 0, count*len(opts.Columns))
		for i := 0; i < count; i++ {
			if i > 0 {
				b.WriteString(", ")
			}
			b.WriteByte('(')
			for c := range opts.Columns {
				if c > 0 {
					b.WriteString(", ")
				}
				b.WriteByte('?')
				row := opts.Rows[offset+i]
				var value any
				if c < len(row) {
					value = row[c]
				}
				args = append(args, value)
			}
			b.WriteByte(')')
		}
		if conflict == "" {
			b.WriteString(";")
		} else {
			b.WriteString(" ON CONFLICT (")
			b.WriteString(conflict)
			b.WriteString(") ")
			b.WriteString(action)
			b.WriteString(";")
		}
		if _, err := tx.ExecContext(ctx, b.String(), args...); err != nil {
			return total, err
		}
		total += count
	}
	return total, nil
}

// LoadCodeMap reads a code→id map from the given sql and id/code columns.
func LoadCodeMap(factory *Factory, sqlText string) (map[string]int, error) {
	db, err := factory.Open()
	if err != nil {
		return nil, err
	}
	return LoadCodeMapFrom(context.Background(), db, sqlText)
}

// Queryer is satisfied by *sql.DB and *sql.Tx.
type Queryer interface {
	QueryContext(ctx context.Context, query string, args ...any) (*sql.Rows, error)
}

// LoadCodeMapFrom reads a code→id map using an existing handle or transaction.
func LoadCodeMapFrom(ctx context.Context, db Queryer, sqlText string) (map[string]int, error) {
	rows, err := db.QueryContext(ctx, sqlText)
	if err != nil {
		return nil, err
	}
	defer rows.Close()
	out := map[string]int{}
	for rows.Next() {
		var id int
		var code string
		if err := rows.Scan(&id, &code); err != nil {
			return nil, err
		}
		out[code] = id
	}
	return out, rows.Err()
}
