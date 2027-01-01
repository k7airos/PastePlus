package main

import (
	"maps"
	"strings"
	"time"
)

const (
	daySeconds = 24 * 3600
	// 同一个来源最多开几次试用，过了一个试用的长度再重新数。只记在内存里，地址不落盘。
	trialsPerSource = 5
	// 试用连着几天没有电脑连上来，名额就让给别人。它自己还能接着用到期。
	trialSeatDays = 3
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
	// 试用最近一次有电脑连着是什么时候。
	Seen int64 `json:"seen,omitempty"`

	// 改过以后还没有存盘。
	isUnsaved bool
}

// sourceTrials 是一个来源开过几次试用，数到什么时候为止。
type sourceTrials struct {
	count int
	until int64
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
	plan.Off, plan.isUnsaved = true, true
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
	a.plans[hash] = &plan{Name: entry.Name, Until: from + int64(entry.Days)*daySeconds, isUnsaved: true}
}

// unsaved 是这个准入码还没有存盘的期限，存好了的是 nil。
func (a *accounts) unsaved(hash string) *plan {
	if plan := a.plans[hash]; plan != nil && plan.isUnsaved {
		return plan
	}
	return nil
}

// 以上都要先拿到 accounts.mu。

// usedOrNot 看每个准入码有没有用过：used 是用过，unused 是从没用过，unknown 是名单里没有，或者没有记录可看。
//
// 只看它自己那一条记录，不能用 known 和 term：那两个会重读名单、开始计时。也不能顺着 Next 找，续费前后的两个码各算各的。
// 记录从第一次使用时才有，到期、续费、停用都留着；还在名单里的，forget 也不会清。所以 used 不会变回 unused。
func (a *accounts) usedOrNot(codes []string) []string {
	a.mu.Lock()
	defer a.mu.Unlock()
	results := make([]string, len(codes))
	for index, code := range codes {
		hash := hashCode(code)
		entry, isListed := a.byHash[hash]
		switch {
		case !isListed:
			results[index] = "unknown"
		case a.plans[hash] != nil:
			results[index] = "used"
		case entry.Days > 0:
			results[index] = "unused"
		default:
			// 不限天数的、写了固定到期日的，用了也不留记录。
			results[index] = "unknown"
		}
	}
	return results
}

// redeem 查一个准入码能不能用。第一次用的从现在开始计时。
//
// 原来用的是试用，没用完的天数接在后面：试用一定是自己领的。原来那个也是买的，要用户说了是续费（isRenewal）才接上：
// 它可能是朋友的，或者正和朋友一起用，两张并成一张就分不开了。
func (a *accounts) redeem(code, previous string, isRenewal bool, now time.Time) (*term, string) {
	term, fresh, refusal := a.activate(code, previous, isRenewal, now)
	if fresh != nil && a.save(fresh) != nil {
		return nil, "busy"
	}
	return term, refusal
}

func (a *accounts) activate(code, previous string, isRenewal bool, now time.Time) (*term, *plan, string) {
	a.mu.Lock()
	defer a.mu.Unlock()
	if a.config.open {
		return nil, nil, ""
	}
	hash, entry, exists := a.known(hashCode(code), now)
	if !exists {
		return nil, nil, "access"
	}
	old, _, isKnown := a.lookup(hashCode(previous))
	last := a.plans[old]
	switch {
	case entry.Days <= 0:
	case a.plans[hash] == nil:
		from := now.Unix()
		if isKnown && last != nil && (last.Trial || isRenewal) {
			from, last.Next = max(from, last.Until), hash
		}
		a.begin(hash, entry, from)
		a.review(now)
	case isRenewal && isKnown && (old != hash || hashCode(code) == hashCode(previous)):
		// 已经在用的不能拿来续费，填成了自己这一张也一样。刚续好、没收到回话又来问一遍的，old 就是新的这一张。
		return nil, nil, "used"
	}
	term := a.term(hash, entry, now)
	if term.isOver(now) {
		return term, nil, "expired"
	}
	return term, a.unsaved(hash), ""
}

// trial 发一个试用码。
func (a *accounts) trial(source string, now time.Time) (string, *term, string) {
	code, fresh, refusal := a.offer(source, now)
	if refusal != "" {
		return "", nil, refusal
	}
	if a.save(fresh) != nil {
		a.mu.Lock()
		defer a.mu.Unlock()
		delete(a.plans, hashCode(code))
		delete(a.trialSources, source)
		return "", nil, "busy"
	}
	return code, &term{fresh.Until, true}, ""
}

func (a *accounts) offer(source string, now time.Time) (string, *plan, string) {
	a.mu.Lock()
	defer a.mu.Unlock()
	length := a.config.trialDays * daySeconds
	tried := a.trialSources[source]
	if now.Unix() >= tried.until {
		tried = sourceTrials{until: now.Unix() + length}
	}
	if length <= 0 || tried.count >= trialsPerSource || a.meter.isTrialLow() {
		return "", nil, "trial"
	}
	midnight := time.Date(now.Year(), now.Month(), now.Day(), 0, 0, 0, 0, now.Location()).Unix()
	var today int64
	for _, plan := range a.plans {
		if plan.Trial && plan.Until-length >= midnight {
			today++
		}
	}
	if today >= a.config.trialsPerDay || a.config.trialsMax > 0 && a.trialSeats(now) >= a.config.trialsMax {
		return "", nil, "full"
	}
	code := newCode()
	hash := hashCode(code)
	plan := &plan{Name: trialPrefix + hash[:12], Until: now.Unix() + length, Trial: true, isUnsaved: true}
	a.plans[hash] = plan
	tried.count++
	a.trialSources[source] = tried
	return code, plan, ""
}

// trialSeats 是占着名额的试用有多少份。换成上网卡的、到期的、好几天没有人用的都不算。调用前要持有锁。
func (a *accounts) trialSeats(now time.Time) int64 {
	var seats int64
	for _, plan := range a.plans {
		last := max(plan.Seen, plan.Until-a.config.trialDays*daySeconds)
		if plan.Trial && plan.Next == "" && plan.Until > now.Unix() && now.Unix()-last < trialSeatDays*daySeconds {
			seats++
		}
	}
	return seats
}

// seeTrials 记下哪些试用正有电脑连着。一直不关机的电脑不会重新登录，要定时看。调用前要持有锁。
func (a *accounts) seeTrials(now time.Time) {
	for _, plan := range a.plans {
		if account := a.byName[plan.Name]; plan.Trial && account != nil && !account.isIdle() {
			plan.Seen = now.Unix()
		}
	}
}

// forget 每天清一次早就到期的。还在名单里的不能清：忘了它用过，就又可以从头用一遍。
func (a *accounts) forget(now time.Time) {
	for hash, plan := range a.plans {
		if _, isListed := a.byHash[hash]; !isListed && a.plans[plan.Next] == nil && now.Unix()-plan.Until > planMemory*daySeconds {
			delete(a.plans, hash)
		}
	}
	maps.DeleteFunc(a.trialSources, func(_ string, tried sourceTrials) bool { return now.Unix() >= tried.until })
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

// count 现在有多少份试用和付费的在有效期里，占着名额的试用又有多少。
func (a *accounts) count(now time.Time) (trials, paid int, seats int64) {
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
	return trials, paid, a.trialSeats(now)
}
