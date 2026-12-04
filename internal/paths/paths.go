package paths

import (
	"os"
	"path/filepath"
)

// Root discovers the repository root by walking up from start for go.mod. If no
// marker is found, start is returned unchanged.
func Root(start string) string {
	if start == "" {
		start = "."
	}
	abs, err := filepath.Abs(start)
	if err != nil {
		return start
	}
	dir := abs
	for {
		if _, err := os.Stat(filepath.Join(dir, "go.mod")); err == nil {
			return dir
		}
		parent := filepath.Dir(dir)
		if parent == dir {
			return abs
		}
		dir = parent
	}
}

// RootFromCWD discovers the root from the current working directory.
func RootFromCWD() string {
	cwd, err := os.Getwd()
	if err != nil {
		return "."
	}
	return Root(cwd)
}

// Resolve returns path unchanged when absolute, otherwise joined to root.
func Resolve(root, path string) string {
	if filepath.IsAbs(path) {
		return path
	}
	return filepath.Join(root, path)
}

// LakePaths are the resolved bronze/silver/lake output locations.
type LakePaths struct {
	LakeDir   string
	BronzeDir string
	SilverDir string
}

// ResolveLake resolves the lake directory relative to root.
func ResolveLake(root, lakeDir string) LakePaths {
	base := Resolve(root, lakeDir)
	return LakePaths{
		LakeDir:   base,
		BronzeDir: filepath.Join(base, "bronze"),
		SilverDir: filepath.Join(base, "silver"),
	}
}
