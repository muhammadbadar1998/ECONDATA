package config

import (
	"encoding/json"
	"fmt"
	"os"
	"path/filepath"
	"runtime"
	"strconv"
	"strings"
)

// Defaults mirrored from the .NET AppConfig.
const (
	DefaultSQLitePath               = "./output/econdata.db"
	DefaultOutputDir                = "./output"
	DefaultLakeDir                  = "./output/lake"
	DefaultMetricsConfigPath        = "./config/metrics.json"
	DefaultEntitiesConfigPath       = "./config/entities.json"
	DefaultOllamaHost               = "http://127.0.0.1:11434"
	DefaultOllamaEmbeddingModel     = "nomic-embed-text"
	DefaultLLMBaseURL               = "http://127.0.0.1:11434/v1"
	DefaultLLMModel                 = "qwen2.5:7b-instruct"
	DefaultDBNomicsBaseURL          = "https://api.db.nomics.world/v22"
	DefaultOllamaTimeoutSeconds     = 60
	DefaultOllamaEmbeddingBatchSize = 32
	DefaultLLMTimeoutSeconds        = 120
	DefaultLLMTemperature           = 0.2
	DefaultRagTopK                  = 8
	DefaultRagRecentPoints          = 5
	DefaultRagMinSimilarity         = 0.0
	DefaultRagContextMaxChars       = 12000
	DefaultLLMMaxTokens             = 1024
	DefaultLogLevel                 = "INFO"
)

// AppConfig is the strongly typed application configuration.
type AppConfig struct {
	SQLitePath               string
	OutputDir                string
	LakeDir                  string
	MetricsConfigPath        string
	EntitiesConfigPath       string
	DBNomicsBaseURL          string
	FredAPIKey               string
	EiaAPIKey                string
	SQLiteVecExtensionPath   string
	OllamaHost               string
	OllamaEmbeddingModel     string
	OllamaTimeout            int
	OllamaEmbeddingBatchSize int
	LLMBaseURL               string
	LLMAPiKey                string
	LLMModel                 string
	LLMTimeout               int
	LLMTemperature           float64
	RagTopK                  int
	RagRecentPoints          int
	RagMinSimilarity         float64
	RagContextMaxChars       int
	LLMMaxTokens             int
	LogLevel                 string
}

// DefaultSQLiteVecExtensionPath returns the vendored native extension path for
// the current platform (kept for compatibility; the pure-Go build uses the
// embedded extension).
func DefaultSQLiteVecExtensionPath() string {
	rid, library := "linux-x64", "vec0.so"
	switch runtime.GOOS {
	case "windows":
		rid, library = "win-x64", "vec0.dll"
	case "darwin":
		rid, library = "osx-arm64", "vec0.dylib"
	}
	return filepath.Join("native", "sqlite-vec", rid, library)
}

// Default returns compiled defaults.
func Default() AppConfig {
	return AppConfig{
		SQLitePath:               DefaultSQLitePath,
		OutputDir:                DefaultOutputDir,
		LakeDir:                  DefaultLakeDir,
		MetricsConfigPath:        DefaultMetricsConfigPath,
		EntitiesConfigPath:       DefaultEntitiesConfigPath,
		DBNomicsBaseURL:          DefaultDBNomicsBaseURL,
		SQLiteVecExtensionPath:   DefaultSQLiteVecExtensionPath(),
		OllamaHost:               DefaultOllamaHost,
		OllamaEmbeddingModel:     DefaultOllamaEmbeddingModel,
		OllamaTimeout:            DefaultOllamaTimeoutSeconds,
		OllamaEmbeddingBatchSize: DefaultOllamaEmbeddingBatchSize,
		LLMBaseURL:               DefaultLLMBaseURL,
		LLMModel:                 DefaultLLMModel,
		LLMTimeout:               DefaultLLMTimeoutSeconds,
		LLMTemperature:           DefaultLLMTemperature,
		RagTopK:                  DefaultRagTopK,
		RagRecentPoints:          DefaultRagRecentPoints,
		RagMinSimilarity:         DefaultRagMinSimilarity,
		RagContextMaxChars:       DefaultRagContextMaxChars,
		LLMMaxTokens:             DefaultLLMMaxTokens,
		LogLevel:                 DefaultLogLevel,
	}
}

// Load reads config/appsettings.json (optional) then environment variables.
func Load(contentRoot string) AppConfig {
	if contentRoot == "" {
		contentRoot = "."
	}
	values := map[string]string{}
	path := filepath.Join(contentRoot, "config", "appsettings.json")
	if data, err := os.ReadFile(path); err == nil {
		var raw map[string]any
		if json.Unmarshal(data, &raw) == nil {
			for k, v := range raw {
				values[strings.ToUpper(k)] = fmt.Sprint(v)
			}
		}
	}
	for _, kv := range os.Environ() {
		idx := strings.IndexByte(kv, '=')
		if idx < 0 {
			continue
		}
		values[strings.ToUpper(kv[:idx])] = kv[idx+1:]
	}
	return FromValues(values)
}

// LoadWithOverrides reads config/appsettings.json, then environment variables,
// then the supplied overrides (highest precedence).
func LoadWithOverrides(contentRoot string, overrides map[string]string) AppConfig {
	values := map[string]string{}
	path := filepath.Join(contentRoot, "config", "appsettings.json")
	if data, err := os.ReadFile(path); err == nil {
		var raw map[string]any
		if json.Unmarshal(data, &raw) == nil {
			for k, v := range raw {
				values[strings.ToUpper(k)] = fmt.Sprint(v)
			}
		}
	}
	for _, kv := range os.Environ() {
		idx := strings.IndexByte(kv, '=')
		if idx < 0 {
			continue
		}
		values[strings.ToUpper(kv[:idx])] = kv[idx+1:]
	}
	for k, v := range overrides {
		values[strings.ToUpper(k)] = v
	}
	return FromValues(values)
}

// FromValues builds AppConfig from a case-insensitive key/value map.
func FromValues(values map[string]string) AppConfig {
	get := func(key string) (string, bool) {
		v, ok := values[strings.ToUpper(key)]
		return v, ok
	}
	str := func(key, fallback string) string {
		if v, ok := get(key); ok {
			return v
		}
		return fallback
	}
	trimRightSlash := func(key, fallback string) string {
		return strings.TrimRight(str(key, fallback), "/")
	}
	trim := func(key, fallback string) string {
		return strings.TrimSpace(str(key, fallback))
	}
	getInt := func(key string, fallback int) int {
		if v, ok := get(key); ok {
			if n, err := strconv.Atoi(strings.TrimSpace(v)); err == nil {
				return n
			}
		}
		return fallback
	}
	getFloat := func(key string, fallback float64) float64 {
		if v, ok := get(key); ok {
			if n, err := strconv.ParseFloat(strings.TrimSpace(v), 64); err == nil {
				return n
			}
		}
		return fallback
	}

	eiaKey := str("EIA_API_KEY", "")
	if eiaKey == "" {
		eiaKey = str("EIA_API", "")
	}

	return AppConfig{
		SQLitePath:               str("ECONDATA_SQLITE_PATH", DefaultSQLitePath),
		OutputDir:                str("OUTPUT_DIR", DefaultOutputDir),
		LakeDir:                  str("ECONDATA_LAKE_DIR", DefaultLakeDir),
		MetricsConfigPath:        str("CONFIG_PATH", DefaultMetricsConfigPath),
		EntitiesConfigPath:       str("ECONDATA_ENTITIES_PATH", DefaultEntitiesConfigPath),
		DBNomicsBaseURL:          trimRightSlash("DBNOMICS_BASE_URL", DefaultDBNomicsBaseURL),
		FredAPIKey:               trim("FRED_API_KEY", ""),
		EiaAPIKey:                strings.TrimSpace(eiaKey),
		SQLiteVecExtensionPath:   str("ECONDATA_SQLITE_VEC_PATH", DefaultSQLiteVecExtensionPath()),
		OllamaHost:               trimRightSlash("OLLAMA_HOST", DefaultOllamaHost),
		OllamaEmbeddingModel:     str("OLLAMA_EMBEDDING_MODEL", DefaultOllamaEmbeddingModel),
		OllamaTimeout:            getInt("OLLAMA_TIMEOUT", DefaultOllamaTimeoutSeconds),
		OllamaEmbeddingBatchSize: getInt("OLLAMA_EMBEDDING_BATCH_SIZE", DefaultOllamaEmbeddingBatchSize),
		LLMBaseURL:               trimRightSlash("LLM_BASE_URL", DefaultLLMBaseURL),
		LLMAPiKey:                trim("LLM_API_KEY", ""),
		LLMModel:                 str("LLM_MODEL", DefaultLLMModel),
		LLMTimeout:               getInt("LLM_TIMEOUT", DefaultLLMTimeoutSeconds),
		LLMTemperature:           getFloat("LLM_TEMPERATURE", DefaultLLMTemperature),
		RagTopK:                  getInt("RAG_TOP_K", DefaultRagTopK),
		RagRecentPoints:          getInt("RAG_RECENT_POINTS", DefaultRagRecentPoints),
		RagMinSimilarity:         getFloat("RAG_MIN_SIMILARITY", DefaultRagMinSimilarity),
		RagContextMaxChars:       getInt("RAG_CONTEXT_MAX_CHARS", DefaultRagContextMaxChars),
		LLMMaxTokens:             getInt("LLM_MAX_TOKENS", DefaultLLMMaxTokens),
		LogLevel:                 strings.ToUpper(str("LOG_LEVEL", DefaultLogLevel)),
	}
}
