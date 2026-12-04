package transform

import "testing"

func TestParsePeriod(t *testing.T) {
	cases := []struct {
		in        string
		valid     bool
		frequency string
		start     string
		end       string
	}{
		{"2024", true, "Annual", "2024-01-01", "2024-12-31"},
		{"2024-03", true, "Monthly", "2024-03-01", "2024-03-31"},
		{"2024-02", true, "Monthly", "2024-02-01", "2024-02-29"},
		{"2024-Q2", true, "Quarterly", "2024-04-01", "2024-06-30"},
		{"Q3-2023", true, "Quarterly", "2023-07-01", "2023-09-30"},
		{"2024-01-15", true, "Daily", "2024-01-15", "2024-01-15"},
		{"2024-W05", true, "Weekly", "2024-01-29", "2024-02-04"},
		{"garbage", false, "", "", ""},
	}
	for _, tc := range cases {
		got := ParsePeriod(tc.in)
		if got.Valid != tc.valid {
			t.Fatalf("%s valid = %v, want %v", tc.in, got.Valid, tc.valid)
		}
		if !tc.valid {
			continue
		}
		if got.Frequency != tc.frequency || FormatDate(got.Start) != tc.start || FormatDate(got.End) != tc.end {
			t.Fatalf("%s = %s %s..%s, want %s %s..%s", tc.in, got.Frequency, FormatDate(got.Start), FormatDate(got.End), tc.frequency, tc.start, tc.end)
		}
	}
}

func TestNormalize(t *testing.T) {
	value, err := Normalize(1500, "x/1000")
	if err != nil || value != 1.5 {
		t.Fatalf("normalize = %v, %v", value, err)
	}
	if _, err := Normalize(1, "x; DROP TABLE"); err == nil {
		t.Fatal("expected unsafe expression error")
	}
}
