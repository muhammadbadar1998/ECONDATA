package entities

import (
	"testing"

	"github.com/muhammadbadar1998/econdata/internal/config"
)

func testSeed() *config.EntitySeed {
	parent := "EUU"
	return &config.EntitySeed{
		Entities: []config.EntitySeedRow{
			{EntityCode: "USA", EntityName: "United States", EntityType: "country"},
			{EntityCode: "GRC", EntityName: "Greece", EntityType: "country"},
			{EntityCode: "EUU", EntityName: "European Union", EntityType: "aggregate", IsAggregate: true},
			{EntityCode: "WLD", EntityName: "World", EntityType: "aggregate", IsAggregate: true, ParentEntityCode: &parent},
		},
		Aliases: []config.EntitySeedAlias{
			{Provider: "Eurostat", ProviderCode: "EL", EntityCode: "GRC"},
			{Provider: "Eurostat", ProviderCode: "EU27_2020", EntityCode: "EUU"},
			{Provider: "WB", ProviderCode: "WLD", EntityCode: "WLD"},
		},
	}
}

func TestResolveCode(t *testing.T) {
	resolver := NewResolver(testSeed(), nil)
	cases := []struct{ provider, code, want string }{
		{"Eurostat", "EL", "GRC"},
		{"Eurostat", "EU27_2020", "EUU"},
		{"WB", "WLD", "WLD"},
		{"WB", "FRA", "FRA"},   // ISO3 heuristic
		{"IMF", "CAN", "CAN"},  // ISO3 heuristic
		{"Eurostat", "ZZ", ""}, // unknown two-letter code
	}
	for _, tc := range cases {
		if got := resolver.ResolveCode(tc.provider, tc.code); got != tc.want {
			t.Fatalf("ResolveCode(%s,%s) = %q, want %q", tc.provider, tc.code, got, tc.want)
		}
	}
}

func TestRegisterUnknown(t *testing.T) {
	resolver := NewResolver(testSeed(), nil)
	if got := resolver.RegisterUnknown("DBnomics", "ANNUAL", nil); got != "" {
		t.Fatalf("refused token = %q", got)
	}
	if got := resolver.RegisterUnknown("DBnomics", "xyz", nil); got != "XYZ" {
		t.Fatalf("registered = %q", got)
	}
	if resolver.EntityName("XYZ") != "DBnomics:XYZ" {
		t.Fatalf("name = %q", resolver.EntityName("XYZ"))
	}
	if !resolver.IsKnownEntity("XYZ") {
		t.Fatal("registered entity should be known")
	}
	if resolver.ResolveCode("DBnomics", "XYZ") != "XYZ" {
		t.Fatal("alias cache not updated")
	}
	label := "Custom Land"
	if got := resolver.RegisterUnknown("Other", "QQQ", &label); got != "QQQ" || resolver.EntityName("QQQ") != "Custom Land" {
		t.Fatalf("labelled = %q name %q", got, resolver.EntityName("QQQ"))
	}
}
