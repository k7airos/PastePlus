package main

import (
	"fmt"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"
)

type splitMix64 struct {
	state uint64
}

func (r *splitMix64) next() uint64 {
	r.state += 0x9E3779B97F4A7C15
	z := r.state
	z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9
	z = (z ^ (z >> 27)) * 0x94D049BB133111EB
	return z ^ (z >> 31)
}

func (r *splitMix64) intn(n int) int { return int(r.next() % uint64(n)) }
func (r *splitMix64) bool() bool     { return r.next()&1 != 0 }

// TestPlansBillingStatefulPBT 用随机操作序列（试用、兑换、续费、换卡、任意顺序退款、跨日/跨月结转、磁盘重启）
// 验证 relay 计费链表、名额控制、用量统计与磁盘持久化的核心不变量。
func TestPlansBillingStatefulPBT(t *testing.T) {
	const trials = 120
	sources := []string{"198.51.100.1", "198.51.100.2", "198.51.100.3", "198.51.100.4", "198.51.100.5"}

	for trial := range trials {
		rng := splitMix64{state: 0x5EED_0001 + uint64(trial)}
		folder := t.TempDir()
		cfg := &config{
			codesFile:    filepath.Join(folder, "codes.json"),
			usageFile:    filepath.Join(folder, "usage.json"),
			dailyMB:      100,
			monthlyMB:    1000,
			rateKBps:     2048,
			devices:      4,
			trialDays:    14,
			trialsPerDay: 6,
			trialsMax:    4,
		}

		// 准备 6 张付费码（不同天数），写入 codes.json
		paidCodes := make([]string, 6)
		entries := make([]codeEntry, 6)
		daysByHash := map[string]int{}
		for i := range paidCodes {
			days := []int{7, 14, 30, 30, 90, 365}[rng.intn(6)]
			paidCodes[i] = newCode()
			h := hashCode(paidCodes[i])
			daysByHash[h] = days
			entries[i] = codeEntry{Name: fmt.Sprintf("card-%d", i), Hash: h, Days: days}
		}

		writeList := func(modStep int) {
			if err := writeFile(cfg.codesFile, codeFile{Codes: entries}); err != nil {
				t.Fatalf("trial %d: write codes: %v", trial, err)
			}
			ts := time.Now().Add(time.Duration(modStep) * time.Second)
			_ = os.Chtimes(cfg.codesFile, ts, ts)
		}

		modSeq := 1
		writeList(modSeq)

		now := time.Date(2027, 1, 10, 12, 0, 0, 0, time.Local)
		reopen := func() *accounts {
			m := newMeter(100<<20, 1, now)
			acc, err := newAccounts(cfg, m)
			if err != nil {
				t.Fatalf("trial %d: reopen accounts: %v", trial, err)
			}
			return acc
		}

		acc := reopen()
		issuedTrials := []string{}
		knownCodes := append([]string{}, paidCodes...)
		disabledIdx := map[int]bool{}
		activatedPaid := map[int]bool{}
		seenUsed := map[int]bool{}

		checkInvariants := func(step int) {
			// 0. 用过的一直是用过的，续费、退款、到期、清理和重启都不能变回去
			for index, status := range acc.usedOrNot(paidCodes) {
				if status != "used" && (status != "unused" || seenUsed[index] || activatedPaid[index]) {
					t.Fatalf("trial %d step %d: card %d became %q after use", trial, step, index, status)
				}
				seenUsed[index] = status == "used"
			}

			acc.mu.Lock()
			defer acc.mu.Unlock()

			// 1. plans.Next 指针绝不能出现环（否则 lookup/cancel 会死循环或算错）
			for start := range acc.plans {
				visited := map[string]bool{}
				cur := start
				for cur != "" {
					if visited[cur] {
						t.Fatalf("trial %d step %d: cycle detected in plans.Next starting at %s", trial, step, start)
					}
					visited[cur] = true
					p := acc.plans[cur]
					if p == nil {
						break
					}
					cur = p.Next
				}
			}

			// 2. 每个仍在有效链头的付费 plan，其自身不应被标记为 Off（除非整条链已全部退款）
			for h, p := range acc.plans {
				if p.Next == "" && p.Off {
					// 若是链尾且已 Off，则不能存在未 Off 的前驱仍指向它
					for otherH, otherP := range acc.plans {
						if otherH != h && !otherP.Off && acc.current(otherH) == h {
							t.Fatalf("trial %d step %d: non-off predecessor %s still resolves to off tail %s", trial, step, otherH, h)
						}
					}
				}
			}
		}

		steps := 25 + rng.intn(20)
		for step := range steps {
			op := rng.intn(100)
			switch {
			case op < 18:
				// 领取试用：只有当前活跃名额 < trialsMax 时才允许发放新试用
				src := sources[rng.intn(len(sources))]
				acc.mu.Lock()
				beforeSeats := acc.trialSeats(now)
				acc.mu.Unlock()
				code, term, refusal := acc.trial(src, now)
				if refusal == "" {
					if cfg.trialsMax > 0 && beforeSeats >= cfg.trialsMax {
						t.Fatalf("trial %d step %d: issued new trial when beforeSeats=%d >= trialsMax=%d", trial, step, beforeSeats, cfg.trialsMax)
					}
					if code == "" || term == nil || !term.Trial {
						t.Fatalf("trial %d step %d: invalid trial response code=%q term=%v", trial, step, code, term)
					}
					issuedTrials = append(issuedTrials, code)
					knownCodes = append(knownCodes, code)
				} else if refusal != "trial" && refusal != "full" {
					t.Fatalf("trial %d step %d: unexpected trial refusal %q", trial, step, refusal)
				}

			case op < 48:
				// 兑换/续费/换卡
				cardIdx := rng.intn(len(paidCodes))
				code := paidCodes[cardIdx]
				prev := ""
				if rng.bool() && len(knownCodes) > 0 {
					prev = knownCodes[rng.intn(len(knownCodes))]
				}
				isRenewal := rng.bool()
				term, refusal := acc.redeem(code, prev, isRenewal, now)
				if disabledIdx[cardIdx] {
					// 已被退款停用的卡，除非它曾续过新卡（current 指向别处），否则绝不能被当成可用
					acc.mu.Lock()
					resolved, _, exists := acc.lookup(hashCode(code))
					acc.mu.Unlock()
					if !exists && refusal != "access" {
						t.Fatalf("trial %d step %d: disabled card %d expected access refusal, got %q", trial, step, cardIdx, refusal)
					}
					_ = resolved
				} else if refusal == "" {
					if term == nil || term.Until <= now.Unix() {
						t.Fatalf("trial %d step %d: accepted card with invalid term %+v at %d", trial, step, term, now.Unix())
					}
					activatedPaid[cardIdx] = true
				} else if refusal != "used" && refusal != "expired" && refusal != "access" {
					t.Fatalf("trial %d step %d: unexpected redeem refusal %q", trial, step, refusal)
				}

			case op < 62:
				// 任意顺序退款（模拟店铺调用 admin disable 或修改 codes.json）
				cardIdx := rng.intn(len(paidCodes))
				if !disabledIdx[cardIdx] {
					disabledIdx[cardIdx] = true
					entries[cardIdx].Disabled = true
					modSeq++
					writeList(modSeq)
					acc.mu.Lock()
					if err := acc.readList(now); err != nil {
						acc.mu.Unlock()
						t.Fatalf("trial %d step %d: readList after disable: %v", trial, step, err)
					}
					acc.review(now)
					acc.mu.Unlock()
					if err := acc.save(nil); err != nil {
						t.Fatalf("trial %d step %d: save after disable: %v", trial, step, err)
					}
					// 如果这张卡之前激活过，必须标记为 Off
					if activatedPaid[cardIdx] {
						acc.mu.Lock()
						p := acc.plans[hashCode(paidCodes[cardIdx])]
						acc.mu.Unlock()
						if p != nil && !p.Off {
							t.Fatalf("trial %d step %d: disabled active card %d not marked Off", trial, step, cardIdx)
						}
					}
				}

			case op < 78:
				// 登录查找 + 扣流量并检查日/月配额与文字保底
				if len(knownCodes) == 0 {
					continue
				}
				code := knownCodes[rng.intn(len(knownCodes))]
				account, _, refusal := acc.find(code, sources[0], now)
				if refusal == "" && account != nil {
					account.charge(int(rng.intn(25<<20) + 1))
					if account.spent(true) != "" && account.spent(false) == "" {
						t.Fatalf("trial %d step %d: text spent (%q) before bulk spent", trial, step, account.spent(true))
					}
				}

			case op < 90:
				// 推进时间（几小时到几天）并执行结转
				hours := []int{2, 12, 24, 36, 72, 24 * 10}[rng.intn(6)]
				now = now.Add(time.Duration(hours) * time.Hour)
				if err := acc.settle(now); err != nil {
					t.Fatalf("trial %d step %d: settle: %v", trial, step, err)
				}

			default:
				// 存盘并模拟重启，验证重开后每个已知码的 lookup 结果与到期时间一致
				if err := acc.save(nil); err != nil {
					t.Fatalf("trial %d step %d: save before reopen: %v", trial, step, err)
				}
				before := map[string]struct {
					until   int64
					refusal string
				}{}
				for _, c := range knownCodes {
					_, tm, ref := acc.find(c, sources[0], now)
					var u int64
					if tm != nil {
						u = tm.Until
					}
					before[c] = struct {
						until   int64
						refusal string
					}{u, ref}
				}
				if err := acc.save(nil); err != nil {
					t.Fatalf("trial %d step %d: save2 before reopen: %v", trial, step, err)
				}
				acc = reopen()
				for _, c := range knownCodes {
					_, tm, ref := acc.find(c, sources[0], now)
					var u int64
					if tm != nil {
						u = tm.Until
					}
					if before[c].until != u || before[c].refusal != ref {
						t.Fatalf("trial %d step %d: reopen diverged for code: before=%+v after={until:%d refusal:%q}", trial, step, before[c], u, ref)
					}
				}
			}

			checkInvariants(step)
		}
	}
}

// TestMeterLimitsAndPacePBT 验证服务器流量表、计数器、慢速诊断器在随机序列下的不变量。
func TestMeterLimitsAndPacePBT(t *testing.T) {
	for trial := range 150 {
		rng := splitMix64{state: 0x11A1_0001 + uint64(trial)}
		billDay := 1 + rng.intn(28)
		limit := int64(100<<20) + int64(rng.intn(500))<<20
		now := time.Date(2028, time.Month(1+rng.intn(12)), 1+rng.intn(28), rng.intn(24), 0, 0, 0, time.Local)
		m := newMeter(limit, billDay, now)

		var prevBytes int64
		for range 30 {
			if rng.intn(4) == 0 {
				prevSince := m.usage().Since
				now = now.AddDate(0, 0, 1+rng.intn(35))
				m.roll(now)
				if m.usage().Since != prevSince {
					if m.usage().Bytes != 0 || m.usage().Trials != 0 {
						t.Fatalf("trial %d: meter did not reset on billing cycle rollover", trial)
					}
					prevBytes = 0
				}
			} else {
				n := 1 + rng.intn(2<<20)
				m.add(n)
				cur := m.usage().Bytes
				if cur < prevBytes+int64(n) {
					t.Fatalf("trial %d: meter undercounted raw bytes: prev=%d n=%d cur=%d", trial, prevBytes, n, cur)
				}
				prevBytes = cur
				if rng.bool() {
					m.trials.Add(int64(n))
				}
				if m.isEmpty() && !m.isLow() {
					t.Fatalf("trial %d: isEmpty without isLow", trial)
				}
				if m.isTrialEmpty() && !m.isTrialLow() {
					t.Fatalf("trial %d: isTrialEmpty without isTrialLow", trial)
				}
			}
		}

		// counters 归零即删，不攒键
		var c counters
		keys := []string{"ip1", "ip2", "ip3"}
		counts := map[string]int{}
		for range 40 {
			k := keys[rng.intn(len(keys))]
			if rng.bool() {
				if c.add(k, 5) {
					counts[k]++
				}
			} else if counts[k] > 0 {
				c.done(k)
				counts[k]--
				if counts[k] == 0 {
					delete(counts, k)
				}
			}
		}
		c.mu.Lock()
		if len(c.m) != len(counts) {
			t.Fatalf("trial %d: counters leaked keys: got=%v want=%v", trial, c.m, counts)
		}
		c.mu.Unlock()

		// pace 窗口与空闲重置
		var p pace
		pt := time.Unix(1000, 0)
		_, _ = p.verdict(pt)
		for range 15 {
			wait := time.Duration(rng.intn(3000)) * time.Millisecond
			p.read(wait)
			p.writing += time.Duration(rng.intn(500)) * time.Millisecond
			p.paused += time.Duration(rng.intn(500)) * time.Millisecond
			p.bytes += int64(rng.intn(2 << 20))
			pt = pt.Add(time.Duration(500+rng.intn(3500)) * time.Millisecond)
			if verdict, ok := p.verdict(pt); ok {
				if verdict != "" && verdict != "sender" && verdict != "receiver" && verdict != "limit" {
					t.Fatalf("trial %d: unexpected pace verdict %q", trial, verdict)
				}
			}
		}
	}
}

// FuzzReadCodes 对 codes.json 解析做原生模糊测试：任何畸形输入绝不能 panic，且通过校验的条目必须满足字段不变量。
func FuzzReadCodes(f *testing.F) {
	f.Add([]byte(`{"codes":[{"name":"a","hash":"` + strings.Repeat("0", 64) + `","days":30}]}`))
	f.Add([]byte(`{"codes":[{"name":"a","hash":"bad"}]}`))
	f.Add([]byte(`{"codes":[{"name":"a","hash":"` + strings.Repeat("a", 64) + `","days":30,"expires":"2027-01-01"}]}`))
	f.Add([]byte(`{}`))
	f.Add([]byte(`not-json`))

	f.Fuzz(func(t *testing.T, data []byte) {
		path := filepath.Join(t.TempDir(), "codes.json")
		if err := os.WriteFile(path, data, 0o600); err != nil {
			t.Fatal(err)
		}
		file, err := readCodes(path)
		if err != nil {
			return
		}
		seen := map[string]bool{}
		for _, entry := range file.Codes {
			if entry.Name == "" || len(entry.Hash) != 64 || seen[entry.Name] {
				t.Fatalf("readCodes accepted invalid entry: %+v", entry)
			}
			if entry.Days > 0 && entry.Expires != "" {
				t.Fatalf("readCodes accepted both days and expires: %+v", entry)
			}
			seen[entry.Name] = true
		}
	})
}

// FuzzHashCode 验证准入码哈希永不 panic，且对 ASCII 大小写、横线与空白规范化保持不变性。
func FuzzHashCode(f *testing.F) {
	f.Add("K7M2P-9QXRT-12345-ABCDE")
	f.Add("  k7m2p 9qxrt  ")
	f.Add("")

	f.Fuzz(func(t *testing.T, raw string) {
		h1 := hashCode(raw)
		if len(h1) != 64 {
			t.Fatalf("hashCode len=%d, want 64", len(h1))
		}
		// 仅对可打印 ASCII 输入验证大小写/横线/空格等价（排除控制空白字符被 TrimSpace 吃掉的边界）。
		for i := range len(raw) {
			if raw[i] < 0x20 || raw[i] > 0x7E {
				return
			}
		}
		h2 := hashCode("  " + strings.ToLower(strings.ReplaceAll(raw, "-", " ")) + "  ")
		if h1 != h2 {
			t.Fatalf("hashCode not invariant to ASCII whitespace/case/hyphens: %q -> %s vs %s", raw, h1, h2)
		}
	})
}
