package api

import (
	"bytes"
	"compress/gzip"
	"log/slog"
	"net/http"
	"strconv"
	"strings"
	"time"
)

var noisyPrefixes = []string{"/vendor", "/js", "/_framework", "/_content", "/api/jobs"}
var staticExtensions = []string{".css", ".js", ".map", ".png", ".ico", ".svg", ".woff", ".woff2"}

// ShouldLogPath reports whether a request path deserves an INFO line.
func ShouldLogPath(path string) bool {
	if path == "" {
		return true
	}
	for _, prefix := range noisyPrefixes {
		if strings.HasPrefix(strings.ToLower(path), prefix) {
			return false
		}
	}
	for _, ext := range staticExtensions {
		if strings.HasSuffix(strings.ToLower(path), ext) {
			return false
		}
	}
	return true
}

// ShouldLog logs errors on any path, plus non-noisy successful requests.
func ShouldLog(path string, status int) bool {
	return status >= 400 || ShouldLogPath(path)
}

type statusRecorder struct {
	http.ResponseWriter
	status int
}

func (r *statusRecorder) WriteHeader(status int) {
	r.status = status
	r.ResponseWriter.WriteHeader(status)
}

func (r *statusRecorder) Write(b []byte) (int, error) {
	if r.status == 0 {
		r.status = http.StatusOK
	}
	return r.ResponseWriter.Write(b)
}

// LoggingMiddleware emits the HTTP access log line used by the .NET host.
func LoggingMiddleware(logger *slog.Logger, next http.Handler) http.Handler {
	return http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		started := time.Now()
		recorder := &statusRecorder{ResponseWriter: w}
		next.ServeHTTP(recorder, r)
		if recorder.status == 0 {
			recorder.status = http.StatusOK
		}
		if ShouldLog(r.URL.Path, recorder.status) {
			logger.Info("HTTP", "method", r.Method, "path", r.URL.Path, "status", recorder.status,
				"elapsed_ms", float64(time.Since(started).Microseconds())/1000.0)
		}
	})
}

type bufferedResponse struct {
	header http.Header
	status int
	body   []byte
}

func (b *bufferedResponse) Header() http.Header    { return b.header }
func (b *bufferedResponse) WriteHeader(status int) { b.status = status }
func (b *bufferedResponse) Write(p []byte) (int, error) {
	if b.status == 0 {
		b.status = http.StatusOK
	}
	b.body = append(b.body, p...)
	return len(p), nil
}

func compressible(contentType string) bool {
	contentType = strings.ToLower(contentType)
	for _, prefix := range []string{"text/", "application/json", "application/javascript", "image/svg+xml"} {
		if strings.HasPrefix(contentType, prefix) {
			return true
		}
	}
	return false
}

// CompressionMiddleware gzips compressible text responses when the client opts in.
// Static vendor assets are passed through untouched so Range requests keep working.
func CompressionMiddleware(next http.Handler) http.Handler {
	return http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if !strings.Contains(strings.ToLower(r.Header.Get("Accept-Encoding")), "gzip") ||
			strings.HasPrefix(r.URL.Path, "/vendor/") || strings.HasPrefix(r.URL.Path, "/js/") {
			next.ServeHTTP(w, r)
			return
		}
		buffer := &bufferedResponse{header: http.Header{}}
		next.ServeHTTP(buffer, r)
		if buffer.status == 0 {
			buffer.status = http.StatusOK
		}
		contentType := buffer.header.Get("Content-Type")
		if !compressible(contentType) || len(buffer.body) < 1024 || buffer.header.Get("Content-Encoding") != "" {
			for key, values := range buffer.header {
				for _, value := range values {
					w.Header().Add(key, value)
				}
			}
			w.WriteHeader(buffer.status)
			_, _ = w.Write(buffer.body)
			return
		}
		var compressed bytes.Buffer
		writer := gzip.NewWriter(&compressed)
		if _, err := writer.Write(buffer.body); err != nil {
			w.WriteHeader(http.StatusInternalServerError)
			return
		}
		if err := writer.Close(); err != nil {
			w.WriteHeader(http.StatusInternalServerError)
			return
		}
		for key, values := range buffer.header {
			for _, value := range values {
				w.Header().Add(key, value)
			}
		}
		w.Header().Set("Content-Encoding", "gzip")
		w.Header().Set("Vary", "Accept-Encoding")
		w.Header().Set("Content-Length", strconv.Itoa(compressed.Len()))
		w.WriteHeader(buffer.status)
		_, _ = w.Write(compressed.Bytes())
	})
}
