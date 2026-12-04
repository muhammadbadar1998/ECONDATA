package cli

import (
	"strconv"
	"strings"
)

// Arguments is a minimal hand-rolled --key value / --flag parser.
type Arguments struct {
	values       map[string]*string
	present      []string
	repeated     []string
	Positional   []string
	SawSeparator bool
}

// Parse parses args starting at startIndex.
func Parse(args []string, startIndex int) *Arguments {
	result := &Arguments{values: map[string]*string{}}
	seen := map[string]struct{}{}
	for i := startIndex; i < len(args); i++ {
		token := args[i]
		if !strings.HasPrefix(token, "--") {
			result.Positional = append(result.Positional, token)
			continue
		}
		if token == "--" {
			result.SawSeparator = true
			for i++; i < len(args); i++ {
				result.Positional = append(result.Positional, args[i])
			}
			break
		}
		name := token[2:]
		equals := strings.IndexByte(name, '=')
		key := name
		if equals >= 0 {
			key = name[:equals]
		}
		key = strings.ToLower(key)
		if _, dup := seen[key]; dup {
			result.repeated = append(result.repeated, key)
		}
		seen[key] = struct{}{}
		result.present = append(result.present, key)
		if equals >= 0 {
			value := name[equals+1:]
			result.values[key] = &value
			continue
		}
		if i+1 < len(args) && !strings.HasPrefix(args[i+1], "--") {
			value := args[i+1]
			i++
			result.values[key] = &value
		} else {
			result.values[key] = nil
		}
	}
	return result
}

// Repeated lists flags provided more than once.
func (a *Arguments) Repeated() []string { return a.repeated }

// Present lists flags provided, in order.
func (a *Arguments) Present() []string { return a.present }

// Has reports whether a flag was provided.
func (a *Arguments) Has(name string) bool {
	_, ok := a.values[strings.ToLower(name)]
	return ok
}

// Value returns a flag value or the fallback when unset.
func (a *Arguments) Value(name, fallback string) string {
	value, ok := a.values[strings.ToLower(name)]
	if ok && value != nil {
		return *value
	}
	return fallback
}

// IntValue returns an integer flag value or the fallback.
func (a *Arguments) IntValue(name string, fallback int) int {
	value, ok := a.values[strings.ToLower(name)]
	if !ok || value == nil {
		return fallback
	}
	parsed, err := strconv.Atoi(*value)
	if err != nil {
		return fallback
	}
	return parsed
}
