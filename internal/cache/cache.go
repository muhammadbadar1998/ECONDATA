package cache

import (
	"context"
	"sync"
	"time"
)

// ReadThroughCache is a single-flight TTL cache with generation-based invalidation.
type ReadThroughCache struct {
	ttl time.Duration

	mu       sync.Mutex
	cache    map[string]entry
	inflight map[string]*flight
	gen      uint64
}

type entry struct {
	value     any
	expiresAt time.Time
}

type flight struct {
	gen  uint64
	done chan struct{}
	val  any
	err  error
}

// New creates a cache with the given TTL.
func New(ttl time.Duration) *ReadThroughCache {
	return &ReadThroughCache{ttl: ttl, cache: map[string]entry{}, inflight: map[string]*flight{}}
}

// Get returns the cached value or runs load once per key concurrently. Loads run
// detached from the caller's cancellation so one cancelled request cannot poison
// other callers.
func (c *ReadThroughCache) Get(ctx context.Context, key string, load func(context.Context) (any, error)) (any, error) {
	c.mu.Lock()
	if e, ok := c.cache[key]; ok {
		if e.expiresAt.After(time.Now()) {
			c.mu.Unlock()
			return e.value, nil
		}
		delete(c.cache, key)
	}
	if f, ok := c.inflight[key]; ok && f.gen == c.gen {
		c.mu.Unlock()
		select {
		case <-f.done:
			return f.val, f.err
		case <-ctx.Done():
			return nil, ctx.Err()
		}
	}
	f := &flight{gen: c.gen, done: make(chan struct{})}
	c.inflight[key] = f
	c.mu.Unlock()

	go c.complete(key, f, load)

	select {
	case <-f.done:
		return f.val, f.err
	case <-ctx.Done():
		return nil, ctx.Err()
	}
}

func (c *ReadThroughCache) complete(key string, f *flight, load func(context.Context) (any, error)) {
	value, err := load(context.Background())
	c.mu.Lock()
	if f.gen == c.gen {
		if err == nil {
			c.cache[key] = entry{value: value, expiresAt: time.Now().Add(c.ttl)}
		}
		if current, ok := c.inflight[key]; ok && current == f {
			delete(c.inflight, key)
		}
	}
	c.mu.Unlock()
	f.val = value
	f.err = err
	close(f.done)
}

// Invalidate drops every cached value and detaches in-flight loads.
func (c *ReadThroughCache) Invalidate() {
	c.mu.Lock()
	c.gen++
	c.cache = map[string]entry{}
	c.inflight = map[string]*flight{}
	c.mu.Unlock()
}
