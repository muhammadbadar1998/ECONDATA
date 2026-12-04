package catalog

import (
	"crypto/sha256"
	"encoding/binary"
	"encoding/hex"
	"encoding/json"
	"fmt"
	"math"
	"strconv"
	"strings"
)

// Document is a catalog document destined for dbe_embeddings.
type Document struct {
	DocKey         string
	DocType        string
	Content        string
	Metadata       map[string]any
	EmbeddingModel string
	DocHash        string
	MetadataJSON   string
}

// NewDocument hashes the embedding model plus content.
func NewDocument(docKey, docType, content string, metadata map[string]any, embeddingModel string) *Document {
	if embeddingModel == "" {
		embeddingModel = "nomic-embed-text"
	}
	sum := sha256.Sum256([]byte(embeddingModel + "\n" + content))
	metadataJSON, _ := json.Marshal(metadata)
	return &Document{
		DocKey:         docKey,
		DocType:        docType,
		Content:        content,
		Metadata:       metadata,
		EmbeddingModel: embeddingModel,
		DocHash:        hex.EncodeToString(sum[:]),
		MetadataJSON:   string(metadataJSON),
	}
}

// EncodeVector encodes float32 values as little-endian bytes for sqlite-vec.
func EncodeVector(vector []float32) []byte {
	bytes := make([]byte, len(vector)*4)
	for i, value := range vector {
		binary.LittleEndian.PutUint32(bytes[i*4:], math.Float32bits(value))
	}
	return bytes
}

// FormatValue renders a value deterministically for document text.
func FormatValue(value any, baseUnit string) string {
	number, ok := toDouble(value)
	if !ok {
		if value == nil {
			return "n/a"
		}
		return fmt.Sprint(value)
	}
	if math.IsNaN(number) || math.IsInf(number, 0) {
		return "n/a"
	}
	unit := strings.TrimSpace(baseUnit)
	if unit == "%" {
		return formatThousands(number, 2) + "%"
	}
	if number == math.Trunc(number) {
		asLong := int64(number)
		if absInt64(asLong) >= 1000 {
			return formatThousands(float64(asLong), 0)
		}
		return strconv.FormatInt(asLong, 10)
	}
	return formatThousands(number, 2)
}

func toDouble(value any) (float64, bool) {
	switch v := value.(type) {
	case float64:
		return v, true
	case float32:
		return float64(v), true
	case int:
		return float64(v), true
	case int64:
		return float64(v), true
	case json.Number:
		f, err := v.Float64()
		return f, err == nil
	case string:
		f, err := strconv.ParseFloat(v, 64)
		return f, err == nil
	default:
		return 0, false
	}
}

func absInt64(v int64) int64 {
	if v < 0 {
		return -v
	}
	return v
}

// formatThousands formats with the given decimals and thousands separators.
func formatThousands(value float64, decimals int) string {
	negative := value < 0
	if negative {
		value = -value
	}
	text := strconv.FormatFloat(value, 'f', decimals, 64)
	parts := strings.SplitN(text, ".", 2)
	integer := parts[0]
	var b strings.Builder
	for i, ch := range integer {
		if i > 0 && (len(integer)-i)%3 == 0 {
			b.WriteByte(',')
		}
		b.WriteRune(ch)
	}
	result := b.String()
	if len(parts) == 2 {
		result += "." + parts[1]
	}
	if negative {
		result = "-" + result
	}
	return result
}

// ParseRecentPoints normalizes stored recent-point JSON into year/value pairs.
func ParseRecentPoints(raw any) []map[string]any {
	switch value := raw.(type) {
	case nil:
		return nil
	case []any:
		points := make([]map[string]any, 0, len(value))
		for _, item := range value {
			object, ok := item.(map[string]any)
			if !ok {
				continue
			}
			points = append(points, map[string]any{"year": readNumber(object["year"]), "value": readNumber(object["value"])})
		}
		return points
	case string:
		var parsed []any
		if json.Unmarshal([]byte(value), &parsed) == nil {
			return ParseRecentPoints(parsed)
		}
		return nil
	default:
		return nil
	}
}

func readNumber(value any) any {
	switch v := value.(type) {
	case json.Number:
		if n, err := v.Int64(); err == nil {
			return n
		}
		f, _ := v.Float64()
		return f
	case float64:
		if v == math.Trunc(v) {
			return int64(v)
		}
		return v
	default:
		return value
	}
}
