package extract

import (
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"log/slog"
	"math"
	"net/http"
	"regexp"
	"strconv"
	"strings"
	"time"

	"github.com/muhammadbadar1998/econdata/internal/config"
)

// RawSeries is a raw provider series document. Period and value tokens stay as
// text so the transformer can apply the same parse/skip semantics.
type RawSeries struct {
	Dimensions map[string]string
	Periods    []*string
	Values     []*string
	SeriesName *string
}

// SeriesSource fetches raw series for a metric.
type SeriesSource interface {
	FetchMetricSeries(ctx context.Context, metricCode string, catalog *config.MetricsCatalog, limit int) ([]RawSeries, error)
}

// HttpStatusError reports a non-success HTTP response.
type HttpStatusError struct {
	StatusCode int
	RetryAfter *time.Duration
}

func (e *HttpStatusError) Error() string { return fmt.Sprintf("HTTP %d", e.StatusCode) }

// Fetcher is the shared JSON GET for keyed HTTP providers.
type Fetcher struct {
	Client     *http.Client
	Logger     *slog.Logger
	RetryDelay func(attempt int) time.Duration
}

// NewFetcher creates a fetcher with exponential backoff.
func NewFetcher(client *http.Client, logger *slog.Logger) *Fetcher {
	return &Fetcher{
		Client: client,
		Logger: logger,
		RetryDelay: func(attempt int) time.Duration {
			return time.Duration(math.Pow(2, float64(attempt))) * time.Second
		},
	}
}

const maxRetries = 3

var secretQuery = regexp.MustCompile(`(?i)(api_key|apikey|c)=([^&]+)`)

// GetJSON fetches and parses a JSON document with retries for transient failures.
func (f *Fetcher) GetJSON(ctx context.Context, requestURI string) (any, error) {
	for attempt := 1; ; attempt++ {
		if err := ctx.Err(); err != nil {
			return nil, err
		}
		value, err := f.fetchOnce(ctx, requestURI)
		if err == nil {
			return value, nil
		}
		if ctx.Err() != nil {
			return nil, ctx.Err()
		}
		var statusErr *HttpStatusError
		if errors.As(err, &statusErr) && !isTransient(statusErr.StatusCode) {
			return nil, err
		}
		// Retry transient HTTP statuses, network errors, timeouts, and bad JSON.
		f.Logger.Warn("request failed", "attempt", attempt, "max", maxRetries, "url", redact(requestURI), "error", err)
		if attempt == maxRetries {
			return nil, err
		}
		wait := f.RetryDelay(attempt)
		if statusErr != nil && statusErr.RetryAfter != nil {
			wait = *statusErr.RetryAfter
		}
		select {
		case <-ctx.Done():
			return nil, ctx.Err()
		case <-time.After(wait):
		}
	}
}

func isTransient(status int) bool {
	return status == http.StatusRequestTimeout || status == http.StatusTooManyRequests || status >= 500
}

func redact(uri string) string {
	return secretQuery.ReplaceAllString(uri, "$1=***")
}

func (f *Fetcher) fetchOnce(ctx context.Context, requestURI string) (any, error) {
	req, err := http.NewRequestWithContext(ctx, http.MethodGet, requestURI, nil)
	if err != nil {
		return nil, err
	}
	resp, err := f.Client.Do(req)
	if err != nil {
		return nil, err
	}
	defer resp.Body.Close()
	if resp.StatusCode < 200 || resp.StatusCode >= 300 {
		statusErr := &HttpStatusError{StatusCode: resp.StatusCode}
		if retryAfter := parseRetryAfter(resp.Header.Get("Retry-After")); retryAfter != nil {
			statusErr.RetryAfter = retryAfter
		}
		return nil, statusErr
	}
	data, err := io.ReadAll(resp.Body)
	if err != nil {
		return nil, err
	}
	decoder := json.NewDecoder(strings.NewReader(string(data)))
	decoder.UseNumber()
	var value any
	if err := decoder.Decode(&value); err != nil {
		return nil, err
	}
	return value, nil
}

func parseRetryAfter(value string) *time.Duration {
	value = strings.TrimSpace(value)
	if value == "" {
		return nil
	}
	if seconds, err := strconv.Atoi(value); err == nil {
		d := time.Duration(seconds) * time.Second
		return &d
	}
	if when, err := http.ParseTime(value); err == nil {
		d := time.Until(when)
		if d < 0 {
			d = 0
		}
		return &d
	}
	return nil
}

func scalarArray(doc map[string]any, property string) []*string {
	array, ok := doc[property].([]any)
	if !ok {
		return nil
	}
	values := make([]*string, 0, len(array))
	for _, item := range array {
		switch v := item.(type) {
		case string:
			s := v
			values = append(values, &s)
		case json.Number:
			s := v.String()
			values = append(values, &s)
		case nil:
			values = append(values, nil)
		default:
			s := fmt.Sprint(v)
			values = append(values, &s)
		}
	}
	return values
}

func stringValue(v any) string {
	switch value := v.(type) {
	case string:
		return value
	case json.Number:
		return value.String()
	case nil:
		return ""
	default:
		return fmt.Sprint(value)
	}
}
