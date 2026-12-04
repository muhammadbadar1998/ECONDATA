package entities

import (
	"context"
	"database/sql"
	"strings"

	"github.com/muhammadbadar1998/econdata/internal/config"
	"github.com/muhammadbadar1998/econdata/internal/store"
)

var refusedCodes = map[string]struct{}{
	"ANNUAL": {}, "QUARTERLY": {}, "MONTHLY": {}, "YEAR": {}, "NA": {}, "N/A": {},
}

// Resolver maps provider dimension codes to canonical entity codes.
type Resolver struct {
	Factory        *store.Factory
	aliasCache     map[string]string
	canonicalCodes map[string]struct{}
	entityNames    map[string]string
}

// NewResolver builds a resolver from the entity seed.
func NewResolver(seed *config.EntitySeed, factory *store.Factory) *Resolver {
	r := &Resolver{
		Factory:        factory,
		aliasCache:     map[string]string{},
		canonicalCodes: map[string]struct{}{},
		entityNames:    map[string]string{},
	}
	for _, entity := range seed.Entities {
		r.canonicalCodes[entity.EntityCode] = struct{}{}
		r.entityNames[entity.EntityCode] = entity.EntityName
	}
	for _, alias := range seed.Aliases {
		r.aliasCache[alias.Provider+"\x00"+alias.ProviderCode] = alias.EntityCode
	}
	return r
}

// ResolveCode resolves a provider code to a canonical entity, or "" if unknown.
func (r *Resolver) ResolveCode(provider, providerCode string) string {
	key := provider + "\x00" + providerCode
	if cached, ok := r.aliasCache[key]; ok {
		return cached
	}
	if dbCode := r.lookupDBAlias(provider, providerCode); dbCode != "" {
		r.aliasCache[key] = dbCode
		return dbCode
	}
	if (provider == "WB" || provider == "OECD" || provider == "IMF") && looksLikeISO3(providerCode) {
		canonical := strings.ToUpper(providerCode)
		r.aliasCache[key] = canonical
		return canonical
	}
	return ""
}

// IsKnownEntity reports whether the code is a canonical seeded entity.
func (r *Resolver) IsKnownEntity(code string) bool {
	_, ok := r.canonicalCodes[code]
	return ok
}

// EntityName returns the display name or the code when unknown.
func (r *Resolver) EntityName(code string) string {
	if name, ok := r.entityNames[code]; ok {
		return name
	}
	return code
}

// RegisterUnknown registers a genuinely unknown provider code, or returns "" for
// codes known not to be entities (period tokens such as ANNUAL).
func (r *Resolver) RegisterUnknown(provider, providerCode string, label *string) string {
	code := strings.ToUpper(providerCode)
	if _, refused := refusedCodes[code]; refused {
		return ""
	}
	if _, exists := r.canonicalCodes[code]; exists {
		r.aliasCache[provider+"\x00"+strings.ToUpper(providerCode)] = code
		return code
	}
	name := ""
	if label != nil {
		name = strings.TrimSpace(*label)
	}
	if name == "" {
		name = provider + ":" + code
	}
	r.canonicalCodes[code] = struct{}{}
	r.entityNames[code] = name
	r.aliasCache[provider+"\x00"+strings.ToUpper(providerCode)] = code
	return code
}

func (r *Resolver) lookupDBAlias(provider, providerCode string) string {
	if r.Factory == nil {
		return ""
	}
	db, err := r.Factory.Open()
	if err != nil {
		return ""
	}
	var code string
	err = db.QueryRowContext(context.Background(),
		"SELECT e.entity_code FROM dbe_entity_aliases a JOIN dbe_entities e ON e.entity_id = a.entity_id WHERE a.provider = ? AND a.provider_code = ?",
		provider, providerCode).Scan(&code)
	if err != nil {
		if err == sql.ErrNoRows {
			return ""
		}
		return ""
	}
	return code
}

func looksLikeISO3(code string) bool {
	if len(code) != 3 {
		return false
	}
	for _, ch := range code {
		if ch < 'A' || ch > 'Z' {
			return false
		}
	}
	return true
}
