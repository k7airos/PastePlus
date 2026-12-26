package main

import (
	"bytes"
	"math/rand/v2"
	"os"
	"runtime"
	"strconv"
	"strings"
	"sync"
	"sync/atomic"
	"time"
)

// 内存的账这样算，和文件多大没有关系：
//
//	每个方向只有一块 copyBuffer，读一块、写一块，写不出去就不再读。
//	系统替每条连接攒的数据也有上限（socketBuffer），不让它自己涨到几兆。
//
// 这样每份正在传的大内容最多占 bulkCost，再按总预算限制同时传几份。万一估错了，memoryGuard 按真实占用刹车。
const (
	copyBuffer = 32 << 10
	// 设给系统的值，Linux 实际按两倍计。大内容用大一点的，远距离线路才跑得满 2 MB/s。
	smallSocketBuffer = 32 << 10
	bulkSocketBuffer  = 128 << 10
	// 一份大内容的最坏情况：两条连接，收发各一份系统缓冲，再加上自己的缓冲和加密状态。
	bulkCost = 2*(2*2*bulkSocketBuffer) + 2*copyBuffer + 128<<10
	// 一条平时连接大约占多少。带 TLS 的压测是 44 KB，留一些余量。
	connCost = 60 << 10
)

// bucket 是令牌桶：先放行，再告诉调用方要歇多久。
type bucket struct {
	mu     sync.Mutex
	rate   float64
	burst  float64
	tokens float64
	last   time.Time
}

func newBucket(perSecond, burst int64) *bucket {
	return &bucket{rate: float64(perSecond), burst: float64(burst), tokens: float64(burst), last: time.Now()}
}

// take 记下用了 n，返回要等多久才能接着来。rate 为 0 表示不限。
func (b *bucket) take(n int) time.Duration {
	b.mu.Lock()
	defer b.mu.Unlock()
	if b.rate <= 0 {
		return 0
	}
	now := time.Now()
	b.tokens = min(b.burst, b.tokens+now.Sub(b.last).Seconds()*b.rate) - float64(n)
	b.last = now
	if b.tokens >= 0 {
		return 0
	}
	return time.Duration(-b.tokens / b.rate * float64(time.Second))
}

func (b *bucket) setRate(perSecond, burst int64) {
	b.mu.Lock()
	b.rate, b.burst = float64(perSecond), float64(burst)
	b.tokens = min(b.tokens, b.burst)
	b.mu.Unlock()
}

type pressure int32

const (
	calm pressure = iota
	// 不再开始传新的大内容。
	noBulk
	// 新的连接一概不接。
	noConnections
	// 断开一部分正在传的大内容，客户端会从断开的地方续传。
	shedding
)

// memoryGuard 盯着真实占用，包括系统替连接攒着的数据。
type memoryGuard struct {
	limit int64
	usage func() int64
	level atomic.Int32
}

func (g *memoryGuard) check() pressure {
	used := g.usage()
	level := calm
	switch {
	case used >= g.limit*90/100:
		level = shedding
	case used >= g.limit*80/100:
		level = noConnections
	case used >= g.limit*70/100:
		level = noBulk
	}
	g.level.Store(int32(level))
	return level
}

func (g *memoryGuard) at(level pressure) bool { return pressure(g.level.Load()) >= level }

// memoryInUse 是进程自己的内存，加上系统替连接攒着的数据。
//
// 在容器里能读到只属于这个容器的数字。直接跑在系统上时只有整台机器的总数，别的程序的也算在里面，
// 所以再用 ours 封顶：我们的连接最多能攒这么多。
func memoryInUse(ours int64) int64 {
	if statm, err := os.ReadFile("/proc/self/statm"); err == nil {
		page := int64(os.Getpagesize())
		var total int64
		if fields := strings.Fields(string(statm)); len(fields) > 1 {
			pages, _ := strconv.ParseInt(fields[1], 10, 64)
			total = pages * page
		}
		return total + min(socketMemory(page), ours)
	}
	// macOS 等只用来开发，粗略一些没关系。
	var stats runtime.MemStats
	runtime.ReadMemStats(&stats)
	return int64(stats.Sys - stats.HeapReleased)
}

func socketMemory(page int64) int64 {
	if stat, err := os.ReadFile("/sys/fs/cgroup/memory.stat"); err == nil {
		for line := range strings.Lines(string(stat)) {
			if value, found := strings.CutPrefix(line, "sock "); found {
				if used, err := strconv.ParseInt(strings.TrimSpace(value), 10, 64); err == nil {
					return used
				}
			}
		}
	}
	data, err := os.ReadFile("/proc/net/sockstat")
	if err != nil {
		return 0
	}
	for line := range strings.Lines(string(data)) {
		if fields := strings.Fields(line); len(fields) > 2 && fields[0] == "TCP:" {
			for i := 1; i+1 < len(fields); i += 2 {
				if fields[i] == "mem" {
					pages, _ := strconv.ParseInt(fields[i+1], 10, 64)
					return pages * page
				}
			}
		}
	}
	return 0
}

// availableMemory 是这个进程最多能用多少：容器的上限，或整台机器的四分之三。
func availableMemory() int64 {
	total := int64(1 << 30)
	if info, err := os.ReadFile("/proc/meminfo"); err == nil {
		for line := range strings.Lines(string(info)) {
			if fields := strings.Fields(line); len(fields) > 1 && fields[0] == "MemTotal:" {
				kb, _ := strconv.ParseInt(fields[1], 10, 64)
				total = kb << 10 * 3 / 4
			}
		}
	}
	for _, path := range []string{"/sys/fs/cgroup/memory.max", "/sys/fs/cgroup/memory/memory.limit_in_bytes"} {
		if data, err := os.ReadFile(path); err == nil {
			if limit, err := strconv.ParseInt(string(bytes.TrimSpace(data)), 10, 64); err == nil && limit > 0 && limit < total {
				total = limit
			}
		}
	}
	return total
}

// counters 按来源计数，归零就删掉，不会越攒越多。
type counters struct {
	mu sync.Mutex
	m  map[string]int
}

func (c *counters) add(key string, limit int) bool {
	c.mu.Lock()
	defer c.mu.Unlock()
	if c.m == nil {
		c.m = map[string]int{}
	}
	if c.m[key] >= limit {
		return false
	}
	c.m[key]++
	return true
}

func (c *counters) done(key string) {
	c.mu.Lock()
	defer c.mu.Unlock()
	if c.m[key]--; c.m[key] <= 0 {
		delete(c.m, key)
	}
}

// failures 记最近谁登录失败太多次。最多记这么多个来源，满了随便忘掉一个。
type failures struct {
	mu sync.Mutex
	m  map[string]*failure
}

type failure struct {
	count int
	since time.Time
}

const (
	maxFailures    = 20
	failureWindow  = 10 * time.Minute
	failureEntries = 20_000
)

func (f *failures) add(key string) {
	f.mu.Lock()
	defer f.mu.Unlock()
	if f.m == nil {
		f.m = map[string]*failure{}
	}
	if entry := f.m[key]; entry != nil && time.Since(entry.since) < failureWindow {
		entry.count++
		return
	}
	if len(f.m) >= failureEntries {
		for old, entry := range f.m {
			if delete(f.m, old); time.Since(entry.since) < failureWindow || rand.IntN(2) == 0 {
				break
			}
		}
	}
	f.m[key] = &failure{count: 1, since: time.Now()}
}

func (f *failures) blocked(key string) bool {
	f.mu.Lock()
	defer f.mu.Unlock()
	entry := f.m[key]
	return entry != nil && entry.count >= maxFailures && time.Since(entry.since) < failureWindow
}
