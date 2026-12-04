package config

import (
	"encoding/json"
	"fmt"
	"os"
	"strings"
)

// EntitySeedRow is a canonical entity row from config/entities.json.
type EntitySeedRow struct {
	EntityCode       string  `json:"entity_code"`
	EntityName       string  `json:"entity_name"`
	EntityType       string  `json:"entity_type"`
	IsAggregate      bool    `json:"is_aggregate"`
	ParentEntityCode *string `json:"parent_entity_code"`
}

// EntitySeedAlias maps a provider code to a canonical entity.
type EntitySeedAlias struct {
	Provider     string `json:"provider"`
	ProviderCode string `json:"provider_code"`
	EntityCode   string `json:"entity_code"`
}

// EntitySeed holds entities, aliases, and aggregate memberships.
type EntitySeed struct {
	Entities    []EntitySeedRow
	Aliases     []EntitySeedAlias
	Memberships map[string][]string
}

// MembershipCount is the total number of aggregate membership pairs.
func (s *EntitySeed) MembershipCount() int {
	total := 0
	for _, members := range s.Memberships {
		total += len(members)
	}
	return total
}

type entitySeedFile struct {
	Entities    []EntitySeedRow     `json:"entities"`
	Aliases     []EntitySeedAlias   `json:"aliases"`
	Memberships map[string][]string `json:"memberships"`
}

// LoadEntitySeed reads and validates config/entities.json.
func LoadEntitySeed(path string) (*EntitySeed, error) {
	if path == "" {
		return nil, fmt.Errorf("entity seed path is required")
	}
	data, err := os.ReadFile(path)
	if err != nil {
		return nil, fmt.Errorf("Entity seed file not found: %s", path)
	}
	var file entitySeedFile
	if err := json.Unmarshal(data, &file); err != nil {
		return nil, fmt.Errorf("Entity seed file is empty or invalid: %s: %w", path, err)
	}
	codes := make(map[string]struct{}, len(file.Entities))
	for _, e := range file.Entities {
		if strings.TrimSpace(e.EntityCode) == "" {
			return nil, fmt.Errorf("Entity entry has an empty entity_code.")
		}
		if _, dup := codes[e.EntityCode]; dup {
			return nil, fmt.Errorf("Duplicate entity_code '%s'.", e.EntityCode)
		}
		codes[e.EntityCode] = struct{}{}
		if _, ok := EntityTypes[e.EntityType]; !ok {
			return nil, fmt.Errorf("Entity '%s' has invalid entity_type '%s'. Expected one of: %s.", e.EntityCode, e.EntityType, strings.Join(EntityTypeOrder, ", "))
		}
	}
	aliasKeys := make(map[string]struct{}, len(file.Aliases))
	for _, a := range file.Aliases {
		if strings.TrimSpace(a.Provider) == "" || strings.TrimSpace(a.ProviderCode) == "" {
			return nil, fmt.Errorf("Alias for entity '%s' has an empty provider or provider_code.", a.EntityCode)
		}
		if _, ok := codes[a.EntityCode]; !ok {
			return nil, fmt.Errorf("Alias '%s:%s' references unknown entity '%s'.", a.Provider, a.ProviderCode, a.EntityCode)
		}
		key := a.Provider + "\x00" + a.ProviderCode
		if _, dup := aliasKeys[key]; dup {
			return nil, fmt.Errorf("Duplicate alias '%s:%s'.", a.Provider, a.ProviderCode)
		}
		aliasKeys[key] = struct{}{}
	}
	for aggregate, members := range file.Memberships {
		if _, ok := codes[aggregate]; !ok {
			return nil, fmt.Errorf("Aggregate membership references unknown entity '%s'.", aggregate)
		}
		for _, member := range members {
			if _, ok := codes[member]; !ok {
				return nil, fmt.Errorf("Aggregate '%s' membership references unknown entity '%s'.", aggregate, member)
			}
		}
	}
	if file.Memberships == nil {
		file.Memberships = map[string][]string{}
	}
	return &EntitySeed{Entities: file.Entities, Aliases: file.Aliases, Memberships: file.Memberships}, nil
}
