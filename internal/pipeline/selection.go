package pipeline

import (
	"strings"

	"github.com/muhammadbadar1998/econdata/internal/config"
)

// ResolveSelection filters requested metric codes to known, de-duplicated codes.
func ResolveSelection(catalog *config.MetricsCatalog, requested []string) []string {
	if len(requested) == 0 {
		return append([]string(nil), catalog.Codes...)
	}
	seen := map[string]struct{}{}
	resolved := make([]string, 0, len(requested))
	for _, code := range requested {
		if strings.TrimSpace(code) == "" {
			continue
		}
		if _, ok := catalog.Get(code); !ok {
			continue
		}
		if _, dup := seen[code]; dup {
			continue
		}
		seen[code] = struct{}{}
		resolved = append(resolved, code)
	}
	return resolved
}

// ParseSelection parses the --metrics option ("all"/empty means the catalog).
func ParseSelection(metricsOption *string, catalog *config.MetricsCatalog) []string {
	trimmed := ""
	if metricsOption != nil {
		trimmed = strings.TrimSpace(*metricsOption)
	}
	if trimmed == "" || strings.EqualFold(trimmed, "all") {
		return append([]string(nil), catalog.Codes...)
	}
	return ResolveSelection(catalog, strings.Split(trimmed, ","))
}
