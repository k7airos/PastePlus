package main

import (
	"strings"
	"time"
)

const (
	daySeconds = 24 * 3600
	// 同一个来源一天最多开几次试用。只记在内存里，地址不落盘。
	trialsPerSource = 5
	// 到期的试用再记多少天。记着才说得出「试用到期了」，而不是「准入码不对」。
	planMemory = 30
	// 记用量时，试用码的名字都以它开头。
	trialPrefix = "trial-"
)

// plan 是一个准入码用到什么时候。
//
// 成批生成的准入码从第一次使用才开始计时，试用码由中继自己发，它们都记在这里，和用量一起存盘。
type plan struct {
	Name  string `json:"name"`
	Until int64  `json:"until"`
	Trial bool   `json:"trial,omitempty"`
	// 续费时换成了哪一个（哈希）。其他电脑拿到新的之前，旧的照样能用。
	Next string `json:"next,omitempty"`
	// 退款停用了，天数已经扣掉。
	Off bool `json:"off,omitempty"`
}

// term 给设备看：用到什么时候，是不是试用。没有期限的准入码没有这一项。
type term struct {
	Until int64 `json:"until"`
	Trial bool  `json:"trial,omitempty"`
}

func (t *term) isOver(now time.Time) bool { return t != nil && now.Unix() >= t.Until }

// 以下都要先拿到 accounts.mu。

// entry 是一个准入码在名单里的样子。试用码不在名单里。
func (a *accounts) entry(hash string) (codeEntry, bool) {
	if entry, exists := a.byHash[hash]; exists {
		return entry, !entry.Disabled
	}
	if plan := a.plans[hash]; plan != nil && plan.Trial {
		return codeEntry{Name: plan.Name}, true
	}
	return codeEntry{}, false
}

// lookup 认出一个准入码。续过费的，顺着找到现在用的那一个。
//
// 先换成新的，再看能不能用：续过费以后只退了旧的那一笔，手里还是旧码的电脑也不该断。
func (a *accounts) lookup(hash string) (string, codeEntry, bool) {
	hash = a.current(hash)
	entry, exists := a.entry(hash)
	return hash, entry, exists
}

func (a *accounts) current(hash string) string {
	for range 100 {
		plan := a.plans[hash]
		if plan == nil || plan.Next == "" {
			break
		}
		hash = plan.Next
	}
	return hash
}

// cancel 退款停用时算清天数。几次续费的天数是一段接一段排的，只拿走退款的这一段里还没用掉的：
// 后面续的往前挪；后面没有续的，就回到前面买过、还没用完的那一个。
func (a *accounts) cancel(hash string, days int, now time.Time) {
	plan := a.plans[hash]
	plan.Off, a.isUrgent = true, true
	begins := plan.Until - int64(days)*daySeconds
	unused := max(0, plan.Until-max(now.Unix(), begins))
	plan.Until -= unused
	if last := a.current(hash); last != hash {
		for next := a.plans[plan.Next]; next != nil; next = a.plans[next.Next] {
			next.Until -= unused
		}
		return
	}
	previous := ""
	for older, plan := range a.plans {
		if older != hash && !plan.Off && a.current(older) == hash && (previous == "" || plan.Until > a.plans[previous].Until) {
			previous = older
		}
	}
	if previous != "" {
		a.plans[previous].Next, plan.Next = "", previous
	}
}

// known 同上。名单里没有的话，先看看是不是刚加进去，不用等下一次定时重读。
func (a *accounts) known(hash string, now time.Time) (string, codeEntry, bool) {
	if hash, entry, exists := a.lookup(hash); exists {
		return hash, entry, true
	}
	a.readList(now)
	return a.lookup(hash)
}

// term 是一个准入码的期限，没有期限的是 nil。还没用过的，从现在开始计时。
func (a *accounts) term(hash string, entry codeEntry, now time.Time) *term {
	if entry.Days > 0 && a.plans[hash] == nil {
		a.begin(hash, entry, now.Unix())
	}
	if plan := a.plans[hash]; plan != nil {
		return &term{plan.Until, plan.Trial}
	}
	if entry.Expires != "" {
		// 当天仍可用。日期写错的，读名单时就挡住了。
		last, _ := time.ParseInLocation(time.DateOnly, entry.Expires, time.Local)
		return &term{Until: last.AddDate(0, 0, 1).Unix()}
	}
	return nil
}

func (a *accounts) begin(hash string, entry codeEntry, from int64) {
	a.plans[hash] = &plan{Name: entry.Name, Until: from + int64(entry.Days)*daySeconds}
	a.isUrgent = true
}

// 以上都要先拿到 accounts.mu。

// redeem 查一个准入码能不能用。第一次用的从现在开始计时，原来那个没用完的天数接在后面，试用的也算。
func (a *accounts) redeem(code, previous string, now time.Time) (*term, string) {
	a.mu.Lock()
	defer a.mu.Unlock()
	if a.config.open {
		return nil, ""
	}
	hash, entry, exists := a.known(hashCode(code), now)
	if !exists {
		return nil, "access"
	}
	if entry.Days > 0 && a.plans[hash] == nil {
		from := now.Unix()
		if old, _, exists := a.lookup(hashCode(previous)); exists && a.plans[old] != nil {
			from = max(from, a.plans[old].Until)
			a.plans[old].Next = hash
		}
		a.begin(hash, entry, from)
	}
	term := a.term(hash, entry, now)
	if term.isOver(now) {
		return term, "expired"
	}
	return term, a.saveIfUrgent()
}

// trial 发一个试用码。
func (a *accounts) trial(source string, now time.Time) (string, *term, string) {
	a.mu.Lock()
	defer a.mu.Unlock()
	if a.config.trialDays <= 0 || a.trialSources[source] >= trialsPerSource || a.meter.isTrialShareUsed() {
		return "", nil, "trial"
	}
	length := a.config.trialDays * daySeconds
	midnight := time.Date(now.Year(), now.Month(), now.Day(), 0, 0, 0, 0, now.Location()).Unix()
	var today int64
	for _, plan := range a.plans {
		if plan.Trial && plan.Until-length >= midnight {
			today++
		}
	}
	if today >= a.config.trialsPerDay {
		return "", nil, "busy"
	}
	code := newCode()
	hash := hashCode(code)
	plan := &plan{Name: trialPrefix + hash[:12], Until: now.Unix() + length, Trial: true}
	a.plans[hash], a.isUrgent = plan, true
	if refusal := a.saveIfUrgent(); refusal != "" {
		delete(a.plans, hash)
		return "", nil, refusal
	}
	a.trialSources[source]++
	return code, &term{plan.Until, true}, ""
}

// saveIfUrgent 刚开通的马上存盘，中继这时重启也不会忘。存不进去就不算开通，过一会儿可以再来。
func (a *accounts) saveIfUrgent() string {
	if !a.isUrgent {
		return ""
	}
	if err := a.save(); err != nil {
		return "busy"
	}
	a.isUrgent = false
	return ""
}

// forget 每天清一次早就到期的。还在名单里的不能清：忘了它用过，就又可以从头用一遍。
func (a *accounts) forget(now time.Time) {
	for hash, plan := range a.plans {
		if _, isListed := a.byHash[hash]; !isListed && a.plans[plan.Next] == nil && now.Unix()-plan.Until > planMemory*daySeconds {
			delete(a.plans, hash)
		}
	}
	clear(a.trialSources)
}

// mergeTrials 过去几个月的用量里，试用的各合成一行，免得账本越来越长。
func (a *accounts) mergeTrials() {
	for month, used := range a.months {
		if month == a.day[:7] {
			continue
		}
		for name, bytes := range used {
			if strings.HasPrefix(name, trialPrefix) {
				used["trials"] += bytes
				delete(used, name)
			}
		}
	}
}

// count 现在有多少份试用和付费的在有效期里。
func (a *accounts) count(now time.Time) (trials, paid int) {
	a.mu.Lock()
	defer a.mu.Unlock()
	for _, plan := range a.plans {
		switch {
		case plan.Until <= now.Unix() || plan.Next != "" || plan.Off:
		case plan.Trial:
			trials++
		default:
			paid++
		}
	}
	return trials, paid
}
