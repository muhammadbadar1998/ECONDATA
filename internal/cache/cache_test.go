package cache

import (
	"context"
	"sync"
	"sync/atomic"
	"testing"
	"time"
)

func TestSingleFlightAndInvalidate(t *testing.T) {
	c := New(time.Minute)
	var calls int32
	var wg sync.WaitGroup
	start := make(chan struct{})
	for i := 0; i < 10; i++ {
		wg.Add(1)
		go func() {
			defer wg.Done()
			<-start
			value, err := c.Get(context.Background(), "k", func(context.Context) (any, error) {
				atomic.AddInt32(&calls, 1)
				time.Sleep(20 * time.Millisecond)
				return "v", nil
			})
			if err != nil || value != "v" {
				t.Errorf("Get = %v, %v", value, err)
			}
		}()
	}
	close(start)
	wg.Wait()
	if calls != 1 {
		t.Fatalf("loads = %d, want 1", calls)
	}

	c.Invalidate()
	value, err := c.Get(context.Background(), "k", func(context.Context) (any, error) {
		atomic.AddInt32(&calls, 1)
		return "v2", nil
	})
	if err != nil || value != "v2" {
		t.Fatalf("after invalidate = %v, %v", value, err)
	}
	if calls != 2 {
		t.Fatalf("loads = %d, want 2", calls)
	}
}

func TestCallerCancellationDoesNotPoison(t *testing.T) {
	c := New(time.Minute)
	ctx, cancel := context.WithCancel(context.Background())
	cancel()
	if _, err := c.Get(ctx, "k", func(context.Context) (any, error) {
		time.Sleep(10 * time.Millisecond)
		return "v", nil
	}); err == nil {
		t.Fatal("expected cancellation")
	}
	value, err := c.Get(context.Background(), "k", func(context.Context) (any, error) {
		return "v", nil
	})
	if err != nil || value != "v" {
		t.Fatalf("second Get = %v, %v", value, err)
	}
}
