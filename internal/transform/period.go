package transform

import (
	"regexp"
	"strconv"
	"strings"
	"time"
)

// PeriodResult is the parsed period range and detected frequency.
type PeriodResult struct {
	Start     time.Time
	End       time.Time
	Frequency string
	Valid     bool
}

// InvalidPeriod is the zero result for unparseable periods.
var InvalidPeriod = PeriodResult{}

var (
	dailyRe   = regexp.MustCompile(`^(\d{4})[-/](\d{1,2})[-/](\d{1,2})$`)
	monthRe   = regexp.MustCompile(`^(\d{4})[-/](\d{1,2})$`)
	yearQtrRe = regexp.MustCompile(`(?i)^(\d{4})[-/ ]?Q(?:tr)?(\d{1,2})$`)
	qtrYearRe = regexp.MustCompile(`(?i)^Q(?:tr)?(\d{1,2})[-/ ]?(\d{4})$`)
	weekRe    = regexp.MustCompile(`(?i)^(\d{4})-W(\d{1,2})$`)
	yearRe    = regexp.MustCompile(`^(\d{4})$`)
)

// ParsePeriod parses a DBnomics period literal into a typed date range.
func ParsePeriod(period string) PeriodResult {
	text := strings.TrimSpace(period)
	if text == "" {
		return InvalidPeriod
	}

	if m := dailyRe.FindStringSubmatch(text); m != nil {
		y, mo, d := atoi(m[1]), atoi(m[2]), atoi(m[3])
		if date, ok := makeDate(y, mo, d); ok {
			return PeriodResult{Start: date, End: date, Frequency: "Daily", Valid: true}
		}
	}

	if m := monthRe.FindStringSubmatch(text); m != nil {
		y, mo := atoi(m[1]), atoi(m[2])
		if mo >= 1 && mo <= 12 {
			start := time.Date(y, time.Month(mo), 1, 0, 0, 0, 0, time.UTC)
			end := time.Date(y, time.Month(mo), daysInMonth(y, mo), 0, 0, 0, 0, time.UTC)
			return PeriodResult{Start: start, End: end, Frequency: "Monthly", Valid: true}
		}
		return InvalidPeriod
	}

	if m := yearQtrRe.FindStringSubmatch(text); m != nil {
		y, q := atoi(m[1]), atoi(m[2])
		if q >= 1 && q <= 4 {
			return quarterResult(y, q)
		}
		return InvalidPeriod
	}

	if m := qtrYearRe.FindStringSubmatch(text); m != nil {
		q, y := atoi(m[1]), atoi(m[2])
		if q >= 1 && q <= 4 {
			return quarterResult(y, q)
		}
		return InvalidPeriod
	}

	if m := weekRe.FindStringSubmatch(text); m != nil {
		return weekResult(atoi(m[1]), atoi(m[2]))
	}

	if m := yearRe.FindStringSubmatch(text); m != nil {
		y := atoi(m[1])
		if y >= 1 && y <= 9999 {
			return PeriodResult{
				Start:     time.Date(y, 1, 1, 0, 0, 0, 0, time.UTC),
				End:       time.Date(y, 12, 31, 0, 0, 0, 0, time.UTC),
				Frequency: "Annual",
				Valid:     true,
			}
		}
	}

	return InvalidPeriod
}

func quarterResult(year, quarter int) PeriodResult {
	startMonth := ((quarter - 1) * 3) + 1
	endMonth := quarter * 3
	return PeriodResult{
		Start:     time.Date(year, time.Month(startMonth), 1, 0, 0, 0, 0, time.UTC),
		End:       time.Date(year, time.Month(endMonth), daysInMonth(year, endMonth), 0, 0, 0, 0, time.UTC),
		Frequency: "Quarterly",
		Valid:     true,
	}
}

func weekResult(year, week int) PeriodResult {
	if week < 1 || week > weeksInISOYear(year) {
		return InvalidPeriod
	}
	start := isoWeekStart(year, week)
	return PeriodResult{
		Start:     start,
		End:       start.AddDate(0, 0, 6),
		Frequency: "Weekly",
		Valid:     true,
	}
}

func makeDate(year, month, day int) (time.Time, bool) {
	if month < 1 || month > 12 || day < 1 || day > daysInMonth(year, month) {
		return time.Time{}, false
	}
	return time.Date(year, time.Month(month), day, 0, 0, 0, 0, time.UTC), true
}

func daysInMonth(year, month int) int {
	return time.Date(year, time.Month(month)+1, 0, 0, 0, 0, 0, time.UTC).Day()
}

func atoi(s string) int {
	n, _ := strconv.Atoi(s)
	return n
}

// FormatDate renders a date as yyyy-MM-dd.
func FormatDate(t time.Time) string {
	return t.UTC().Format("2006-01-02")
}

// isoWeekStart returns the Monday of the given ISO week.
func isoWeekStart(year, week int) time.Time {
	jan4 := time.Date(year, 1, 4, 0, 0, 0, 0, time.UTC)
	weekday := int(jan4.Weekday())
	if weekday == 0 {
		weekday = 7
	}
	week1Monday := jan4.AddDate(0, 0, -(weekday - 1))
	return week1Monday.AddDate(0, 0, (week-1)*7)
}

func weeksInISOYear(year int) int {
	// 53 ISO weeks when Jan 1 is Thursday, or Wednesday in a leap year.
	jan1 := time.Date(year, 1, 1, 0, 0, 0, 0, time.UTC)
	wd := int(jan1.Weekday())
	if wd == 0 {
		wd = 7
	}
	leap := (year%4 == 0 && year%100 != 0) || year%400 == 0
	if wd == 4 || (leap && wd == 3) {
		return 53
	}
	return 52
}

// ParseDate parses a yyyy-MM-dd date.
func ParseDate(s string) (time.Time, error) {
	return time.ParseInLocation("2006-01-02", s, time.UTC)
}

// FormatTimestamp renders a UTC timestamp with millisecond precision and Z.
func FormatTimestamp(t time.Time) string {
	return t.UTC().Format("2006-01-02T15:04:05.000Z")
}
