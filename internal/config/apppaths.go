package config

import (
	"path/filepath"

	"github.com/muhammadbadar1998/econdata/internal/paths"
)

// AppPaths are all resolved paths a host needs.
type AppPaths struct {
	Root               string
	SchemaPath         string
	SQLiteVectorPath   string
	SQLitePath         string
	MetricsConfigPath  string
	EntitiesConfigPath string
	OutputDir          string
	DashboardPath      string
	Lake               paths.LakePaths
}

// ResolvePaths resolves AppPaths from a root and config.
func ResolvePaths(root string, cfg AppConfig) AppPaths {
	output := paths.Resolve(root, cfg.OutputDir)
	return AppPaths{
		Root:               root,
		SchemaPath:         paths.Resolve(root, "sql/sqlite/schema.sql"),
		SQLiteVectorPath:   paths.Resolve(root, cfg.SQLiteVecExtensionPath),
		SQLitePath:         paths.Resolve(root, cfg.SQLitePath),
		MetricsConfigPath:  paths.Resolve(root, cfg.MetricsConfigPath),
		EntitiesConfigPath: paths.Resolve(root, cfg.EntitiesConfigPath),
		OutputDir:          output,
		DashboardPath:      filepath.Join(output, "dashboards.json"),
		Lake:               paths.ResolveLake(root, cfg.LakeDir),
	}
}
