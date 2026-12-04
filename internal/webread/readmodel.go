package webread

import (
	"context"
	"fmt"
	"time"

	"github.com/muhammadbadar1998/econdata/internal/analytics"
	"github.com/muhammadbadar1998/econdata/internal/cache"
)

// ReadModel is the shared single-flight cache in front of analytics/lake reads.
type ReadModel struct {
	Analytics *analytics.Service
	Lake      *analytics.LakeStatusService
	cache     *cache.ReadThroughCache
}

// New creates a read model with a 30-second TTL.
func New(a *analytics.Service, l *analytics.LakeStatusService) *ReadModel {
	return &ReadModel{Analytics: a, Lake: l, cache: cache.New(30 * time.Second)}
}

// Invalidate drops every cached value.
func (m *ReadModel) Invalidate() { m.cache.Invalidate() }

func get[T any](m *ReadModel, ctx context.Context, key string, bypass bool, load func(context.Context) (T, error)) (T, error) {
	if bypass {
		return load(ctx)
	}
	value, err := m.cache.Get(ctx, key, func(loadCtx context.Context) (any, error) {
		return load(loadCtx)
	})
	if err != nil {
		var zero T
		return zero, err
	}
	return value.(T), nil
}

// Overview returns high-level stats.
func (m *ReadModel) Overview(ctx context.Context, bypass bool) (analytics.OverviewStats, error) {
	return get(m, ctx, "overview", bypass, m.Analytics.Overview)
}

// Coverage returns per-metric coverage.
func (m *ReadModel) Coverage(ctx context.Context, bypass bool) ([]analytics.MetricCoverage, error) {
	return get(m, ctx, "coverage", bypass, m.Analytics.MetricCoverage)
}

// Entities returns entity summaries; search queries bypass the cache.
func (m *ReadModel) Entities(ctx context.Context, q, typ *string, limit int, bypass bool) ([]analytics.EntitySummary, error) {
	if bypass || (q != nil && *q != "") || (typ != nil && *typ != "") {
		return m.Analytics.Entities(ctx, q, typ, limit)
	}
	return get(m, ctx, fmt.Sprintf("entities:%d", limit), false, func(ctx context.Context) ([]analytics.EntitySummary, error) {
		return m.Analytics.Entities(ctx, nil, nil, limit)
	})
}

// Series returns observations for one entity/metric.
func (m *ReadModel) Series(ctx context.Context, entity, metric string, bypass bool) ([]analytics.SeriesPoint, error) {
	return get(m, ctx, "series:"+entity+"|"+metric, bypass, func(ctx context.Context) ([]analytics.SeriesPoint, error) {
		return m.Analytics.Series(ctx, entity, metric)
	})
}

// Snapshot returns the latest rows, optionally filtered.
func (m *ReadModel) Snapshot(ctx context.Context, entity, metric, category *string, limit int, bypass bool) ([]analytics.LatestSnapshotRow, error) {
	key := fmt.Sprintf("snapshot:%s|%s|%s|%d", deref(entity), deref(metric), deref(category), limit)
	return get(m, ctx, key, bypass, func(ctx context.Context) ([]analytics.LatestSnapshotRow, error) {
		return m.Analytics.LatestSnapshot(ctx, entity, metric, category, limit)
	})
}

// Runs returns recent pipeline runs.
func (m *ReadModel) Runs(ctx context.Context, limit int, bypass bool) ([]analytics.RunSummary, error) {
	return get(m, ctx, fmt.Sprintf("runs:%d", limit), bypass, func(ctx context.Context) ([]analytics.RunSummary, error) {
		return m.Analytics.Runs(ctx, limit)
	})
}

// Freshness returns per-metric freshness.
func (m *ReadModel) Freshness(ctx context.Context, bypass bool) ([]analytics.FreshnessRecord, error) {
	return get(m, ctx, "freshness", bypass, m.Analytics.Freshness)
}

// LakeStatus returns the lake status.
func (m *ReadModel) LakeStatus(ctx context.Context, bypass bool) (analytics.LakeStatus, error) {
	return get(m, ctx, "lake", bypass, func(ctx context.Context) (analytics.LakeStatus, error) {
		return m.Lake.Get(), nil
	})
}

func deref[T any](p *T) string {
	if p == nil {
		return ""
	}
	return fmt.Sprint(*p)
}
