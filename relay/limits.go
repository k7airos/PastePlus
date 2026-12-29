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
	// 设给系统的值，Linux 实际按两倍计。一个来回里最多有这么多数据在路上，所以距离越远，它越决定快慢：
	// 来回 0.18 秒时，128 KB 传 3 MB 要 4.6 秒，208 KB 要 2 秒多。再大也没用，Linux 默认最多给 208 KB。
	smallSocketBuffer = 32 << 10
	bulkSocketBuffer  = 208 << 10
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

// allow 够才拿，不够就算了，也不欠着。
func (b *bucket) allow(n int) bool {
	b.mu.Lock()
	defer b.mu.Unlock()
	now := time.Now()
	b.tokens = min(b.burst, b.tokens+now.Sub(b.last).Seconds()*b.rate)
	b.last = now
	if b.tokens < float64(n) {
		return false
	}
	b.tokens -= float64(n)
	return true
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
	// 上次问过以后，最紧张的时候到了哪一步。
	peak atomic.Int32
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
	if int32(level) > g.peak.Load() {
		g.peak.Store(int32(level))
	}
	return level
}

func (g *memoryGuard) worst() pressure { return pressure(g.peak.Swap(g.level.Load())) }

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

// trim 记的来源多过 most 时全部忘掉，从头数。
func (c *counters) trim(most int) {
	c.mu.Lock()
	defer c.mu.Unlock()
	if len(c.m) > most {
		c.m = nil
	}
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

// add 记一次。刚好猜满次数、从现在起不再理它时返回 true。
func (f *failures) add(key string) bool {
	f.mu.Lock()
	defer f.mu.Unlock()
	if f.m == nil {
		f.m = map[string]*failure{}
	}
	if entry := f.m[key]; entry != nil && time.Since(entry.since) < failureWindow {
		entry.count++
		return entry.count == maxFailures
	}
	if len(f.m) >= failureEntries {
		for old, entry := range f.m {
			if delete(f.m, old); time.Since(entry.since) < failureWindow || rand.IntN(2) == 0 {
				break
			}
		}
	}
	f.m[key] = &failure{count: 1, since: time.Now()}
	return false
}

func (f *failures) blocked(key string) bool {
	f.mu.Lock()
	defer f.mu.Unlock()
	entry := f.m[key]
	return entry != nil && entry.count >= maxFailures && time.Since(entry.since) < failureWindow
}

// meter 是整台服务器的流量表，按网卡上进出的量来记，加密、协议和网络包头的开销都算。
//
// 云服务器多半按月给流量，有的进、出都算，用完就停机。所以要在它之前自己停下来。
// trialShare 是免费试用加起来最多能用掉的份额（百分比）。白用的人再多，也不能把付费用户的流量用光。
const trialShare = 30

type meter struct {
	// 一个计费周期最多用多少，0 表示不限。
	limit int64
	// 每月几号重新开始算。
	day int

	bytes atomic.Int64
	// 其中免费试用的。
	trials atomic.Int64
	mu     sync.Mutex
	since  string
}

func newMeter(limit int64, day int, now time.Time) *meter {
	m := &meter{limit: limit, day: min(max(day, 1), 28)}
	m.since = m.start(now)
	return m
}

func (m *meter) start(now time.Time) string {
	first := time.Date(now.Year(), now.Month(), m.day, 0, 0, 0, 0, now.Location())
	if now.Before(first) {
		first = first.AddDate(0, -1, 0)
	}
	return first.Format(time.DateOnly)
}

// add 记一次收或发。包头和对方的确认也要付钱：空闲设备的心跳里，它们比内容还多几倍。
func (m *meter) add(n int) {
	if n <= 0 {
		return
	}
	const header, room = 66, 1448
	packets := (n + room - 1) / room
	m.bytes.Add(int64(n + (packets+(packets+1)/2)*header))
}

func (m *meter) restore(saved serverUsage) {
	m.mu.Lock()
	defer m.mu.Unlock()
	if saved.Since == m.since {
		m.bytes.Store(saved.Bytes)
		m.trials.Store(saved.Trials)
	}
}

func (m *meter) roll(now time.Time) {
	m.mu.Lock()
	defer m.mu.Unlock()
	if since := m.start(now); since != m.since {
		m.since = since
		m.bytes.Store(0)
		m.trials.Store(0)
	}
}

func (m *meter) usage() serverUsage {
	m.mu.Lock()
	defer m.mu.Unlock()
	return serverUsage{m.since, m.bytes.Load(), m.trials.Load()}
}

// lowAt 用到百分之几时，剩下的都留给文字，不再传大内容。
const lowAt = 95

func (m *meter) isLow() bool { return m.limit > 0 && m.bytes.Load() >= m.limit/100*lowAt }

func (m *meter) isEmpty() bool { return m.limit > 0 && m.bytes.Load() >= m.limit }

// isTrialLow 免费试用的那一份快用完了：试用的只传文字，也不再开新的试用。
func (m *meter) isTrialLow() bool {
	return m.limit > 0 && m.trials.Load() >= m.limit/100*trialShare/100*lowAt
}

// isTrialEmpty 用完了：试用的全部断开，到下个月再来。付费的不受影响。
func (m *meter) isTrialEmpty() bool { return m.limit > 0 && m.trials.Load() >= m.limit/100*trialShare }

// pace 看一份大内容是被哪一头拖慢的，好告诉用户该怎么办。
//
// 等着读，是发的一方慢；写不出去，是收的一方慢；自己歇着，是限速。
type pace struct {
	started                  time.Time
	reading, writing, paused time.Duration
	bytes                    int64
	// 这个方向只有零星的回话，内容在往另一个方向走。
	isMinor bool
}

const (
	paceWindow = 3 * time.Second
	// 比这个快就不必说谁慢了。
	paceFast = 1 << 20
	// 等了这么久才来数据，多半是刚才没有东西要传，不算慢。
	paceIdle = 2 * time.Second
)

// read 记下等一条消息用了多久。
func (p *pace) read(waited time.Duration) {
	if waited > paceIdle {
		*p = pace{}
		return
	}
	p.reading += waited
}

// verdict 每隔 paceWindow 给一次结论：sender、receiver、limit，或空的表示都不慢。
func (p *pace) verdict(now time.Time) (string, bool) {
	if p.started.IsZero() {
		*p = pace{started: now}
		return "", false
	}
	passed := now.Sub(p.started)
	if passed < paceWindow {
		return "", false
	}
	result := ""
	switch {
	case p.isMinor:
	case p.paused > passed*3/10:
		result = "limit"
	case float64(p.bytes)/passed.Seconds() >= paceFast:
	case p.writing > passed/2:
		result = "receiver"
	case p.reading > passed/2:
		result = "sender"
	}
	*p = pace{started: now}
	return result, true
}
