package api

import (
	"strconv"
	"strings"

	"github.com/muhammadbadar1998/econdata/internal/analytics"
)

const csvHeader = "entity_code,metric_code,period,value,unit,period_str,source_kind"

// renderCSV writes series points as RFC 4180-style CSV.
func renderCSV(points []analytics.SeriesPoint) string {
	var b strings.Builder
	b.WriteString(csvHeader)
	b.WriteByte('\n')
	for _, p := range points {
		fields := []string{
			csvField(p.EntityCode, true),
			csvField(p.MetricCode, true),
			csvField(p.Period, true),
			csvField(formatFloat(p.Value), false),
			csvField(derefString(p.Unit), true),
			csvField(derefString(p.PeriodStr), true),
			csvField(p.SourceKind, true),
		}
		b.WriteString(strings.Join(fields, ","))
		b.WriteByte('\n')
	}
	return b.String()
}

func csvField(value string, neutralizeFormula bool) string {
	if value == "" {
		return ""
	}
	safe := value
	if neutralizeFormula && (value[0] == '=' || value[0] == '+' || value[0] == '-' || value[0] == '@') {
		safe = "'" + value
	}
	if strings.ContainsAny(safe, ",\"\r\n") {
		return `"` + strings.ReplaceAll(safe, `"`, `""`) + `"`
	}
	return safe
}

func formatFloat(v float64) string {
	return strconv.FormatFloat(v, 'f', -1, 64)
}

func derefString(p *string) string {
	if p == nil {
		return ""
	}
	return *p
}
