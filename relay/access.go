package main

import (
	"crypto/rand"
	"crypto/sha256"
	"encoding/base32"
	"encoding/hex"
	"encoding/json"
	"fmt"
	"os"
	"path/filepath"
	"slices"
	"strings"
	"sync"
	"time"
)

// codeEntry 是名单里的一个准入码。只存哈希，名单泄露了也还原不出准入码。
// 要卖的先成批生成，放到店里去；第一次使用才开始计时，之后的事中继自己记着（见 plans.go），不用再改名单。
type codeEntry struct {
	Name string `json:"name"`
	Hash string `json:"hash"`
	// 每天最多转发多少 MB。不写用服务器的默认值，0 表示不限。
	DailyMB *int64 `json:"dailyMB,omitempty"`
	// 每个自然月最多转发多少 MB，写法同上。
	MonthlyMB *int64 `json:"monthlyMB,omitempty"`
	// 传大内容最快每秒多少 KB。不写用默认值，0 表示不限。
	RateKBps *int64 `json:"rateKBps,omitempty"`
	// 同时在线几台设备。
	Devices int `json:"devices,omitempty"`
	// 从第一次使用起，有效多少天。
	Days int `json:"days,omitempty"`
	// 固定的到期日，例如 2027-03-01，当天仍可用。和 days 二选一。
	Expires  string `json:"expires,omitempty"`
	Disabled bool   `json:"disabled,omitempty"`
}

type codeFile struct {
	Codes []codeEntry `json:"codes"`
}

func hashCode(code string) string {
	cleaned := strings.ToUpper(strings.NewReplacer("-", "", " ", "").Replace(strings.TrimSpace(code)))
	sum := sha256.Sum256([]byte("pasteplus-relay-access|" + cleaned))
	return hex.EncodeToString(sum[:])
}

// newCode 有 100 比特，猜不出来。
func newCode() string {
	raw := make([]byte, 13)
	rand.Read(raw)
	text := base32.NewEncoding("0123456789ABCDEFGHJKMNPQRSTVWXYZ").WithPadding(base32.NoPadding).EncodeToString(raw)[:20]
	return text[:5] + "-" + text[5:10] + "-" + text[10:15] + "-" + text[15:]
}

// generate 照着 entry 加一批，返回新的准入码。同一个名字可以分几批加，接着往下编号。
func (f *codeFile) generate(entry codeEntry, count int, isNumbered bool) []string {
	taken := map[string]bool{}
	for _, old := range f.Codes {
		taken[old.Name] = true
	}
	var codes []string
	for number, name := 1, entry.Name; len(codes) < count; number++ {
		if isNumbered {
			if entry.Name = fmt.Sprintf("%s-%03d", name, number); taken[entry.Name] {
				continue
			}
		}
		code := newCode()
		entry.Hash = hashCode(code)
		f.Codes, codes = append(f.Codes, entry), append(codes, code)
	}
	return codes
}

// disable 停用一个，返回它的名字。名单里没有时返回空的。
func (f *codeFile) disable(code string) string {
	hash := hashCode(code)
	for index := range f.Codes {
		if strings.EqualFold(f.Codes[index].Hash, hash) {
			f.Codes[index].Disabled = true
			return f.Codes[index].Name
		}
	}
	return ""
}

func readCodes(path string) (codeFile, error) {
	var file codeFile
	data, err := os.ReadFile(path)
	if err != nil {
		return file, err
	}
	if err := json.Unmarshal(data, &file); err != nil {
		return file, fmt.Errorf("%s: %w", path, err)
	}
	seen := map[string]bool{}
	for _, entry := range file.Codes {
		if entry.Name == "" || len(entry.Hash) != 64 || seen[entry.Name] {
			return file, fmt.Errorf("%s: entry %q needs a unique name and a SHA-256 hash", path, entry.Name)
		}
		if entry.Expires != "" {
			if _, err := time.Parse(time.DateOnly, entry.Expires); err != nil {
				return file, fmt.Errorf("%s: %q: %w", path, entry.Name, err)
			}
			if entry.Days > 0 {
				return file, fmt.Errorf("%s: %q has both days and expires", path, entry.Name)
			}
		}
		seen[entry.Name] = true
	}
	return file, nil
}

func encode(value any) ([]byte, error) {
	data, err := json.MarshalIndent(value, "", "  ")
	return append(data, '\n'), err
}

func writeFile(path string, value any) error {
	data, err := encode(value)
	if err != nil {
		return err
	}
	return writeData(path, data)
}

func writeData(path string, data []byte) error {
	temporary, err := os.CreateTemp(filepath.Dir(path), ".relay-*")
	if err != nil {
		return err
	}
	defer os.Remove(temporary.Name())
	if _, err = temporary.Write(data); err == nil {
		err = temporary.Sync()
	}
	if closed := temporary.Close(); err == nil {
		err = closed
	}
	if err != nil {
		return err
	}
	// 里面只有哈希和用量，中继常常用另一个用户运行，要让它读得到。
	if err := os.Chmod(temporary.Name(), 0o644); err != nil {
		return err
	}
	return os.Rename(temporary.Name(), path)
}

// account 是一份额度：一个准入码，或开放模式下的一个来源地址。额度跟着它走，换空间密钥也重置不了。
type account struct {
	name string
	// 现在用的是哪个准入码。开放模式和重启后还没有人登录过的没有。由 accounts.mu 保护。
	hash string

	mu     sync.Mutex
	limits accountLimits
	// 用到什么时候。没有期限的是 nil。
	term *term
	// 不能再用的原因：access 是停用了，expired 是到期了，moved 是续费或退款后换成了另一份额度，重新登录就好。空的表示能用。
	refusal string
	used    int64
	// 这个月里，今天以前用掉的。
	before  int64
	devices int
	mains   int
	bulks   int
	pending int
	// 传大内容的速度，这份额度下的所有设备一起算。平时连接的也是。
	bulkRate, mainRate *bucket
}

// minTextReserve 额度定得很小时，也给文字留够用的。
const minTextReserve = 16 << 20

type accountLimits struct {
	daily, monthly, rate int64
	devices              int
}

func (a *account) charge(n int) {
	a.mu.Lock()
	a.used += int64(n)
	a.mu.Unlock()
}

// spent 是哪一份额度用完了：quota 是今天的，month 是这个月的，空的表示都还有。
//
// 用完以后文字照常，但只再留十分之一。不封顶的话，拿平时连接搬文件的人能一直搬到整台服务器的流量用光。
func (a *account) spent(isText bool) string {
	a.mu.Lock()
	defer a.mu.Unlock()
	isOver := func(used, limit int64) bool {
		if limit > 0 && isText {
			limit += max(limit/10, minTextReserve)
		}
		return limit > 0 && used >= limit
	}
	switch {
	case isOver(a.before+a.used, a.limits.monthly):
		return "month"
	case isOver(a.used, a.limits.daily):
		return "quota"
	}
	return ""
}

// quota 给设备看，用来画出还剩多少。
func (a *account) quota() *quota {
	a.mu.Lock()
	defer a.mu.Unlock()
	return &quota{
		Day: a.used, DayLimit: a.limits.daily, Month: a.before + a.used, MonthLimit: a.limits.monthly,
		Devices: a.devices, DeviceLimit: a.limits.devices,
	}
}

func (a *account) refused() string {
	a.mu.Lock()
	defer a.mu.Unlock()
	return a.refusal
}

func (a *account) isTrial() bool {
	plan := a.plan()
	return plan != nil && plan.Trial
}

func (a *account) plan() *term {
	a.mu.Lock()
	defer a.mu.Unlock()
	return a.term
}

func (a *account) apply(limits accountLimits, term *term, refusal string) {
	a.mu.Lock()
	a.limits, a.term, a.refusal = limits, term, refusal
	a.mu.Unlock()
	a.bulkRate.setRate(limits.rate, max(limits.rate, 256<<10))
}

func (a *account) isIdle() bool {
	a.mu.Lock()
	defer a.mu.Unlock()
	return a.devices == 0 && a.mains == 0 && a.bulks == 0 && a.pending == 0
}

// usage 是存盘的用量。按月的那份以后收费对账用，不含地址、设备和内容。
type usage struct {
	Day    string                      `json:"day"`
	Today  map[string]int64            `json:"today"`
	Months map[string]map[string]int64 `json:"months"`
	// 整台服务器这个计费周期进出一共多少字节。
	Server *serverUsage `json:"server,omitempty"`
	// 每个准入码用到什么时候，按哈希记。
	Plans map[string]*plan `json:"plans,omitempty"`
}

type serverUsage struct {
	Since  string `json:"since"`
	Bytes  int64  `json:"bytes"`
	Trials int64  `json:"trials,omitempty"`
}

// openAccounts 是开放模式下最多同时记多少个来源，免得有人换着地址把内存撑大。
const openAccounts = 50_000

type accounts struct {
	config *config
	meter  *meter

	// 存盘时占着，一次只写一份。要和 mu 一起拿的话，先拿它。
	saving sync.Mutex

	mu       sync.Mutex
	byName   map[string]*account
	byHash   map[string]codeEntry
	modified time.Time
	day      string
	months   map[string]map[string]int64
	plans    map[string]*plan
	// 各个来源开过几次试用。
	trialSources map[string]sourceTrials
}

func newAccounts(config *config, meter *meter) (*accounts, error) {
	a := &accounts{
		config: config, meter: meter, byName: map[string]*account{}, byHash: map[string]codeEntry{}, months: map[string]map[string]int64{},
		plans: map[string]*plan{}, trialSources: map[string]sourceTrials{},
	}
	a.day = time.Now().Format(time.DateOnly)
	if config.usageFile != "" {
		if data, err := os.ReadFile(config.usageFile); err == nil {
			var saved usage
			if err := json.Unmarshal(data, &saved); err != nil {
				return nil, fmt.Errorf("%s: %w", config.usageFile, err)
			}
			if saved.Months != nil {
				a.months = saved.Months
			}
			if saved.Server != nil {
				meter.restore(*saved.Server)
			}
			if saved.Plans != nil {
				a.plans = saved.Plans
			}
			// 停机时跨过了一天：那天的用量还没有并进当月。
			if saved.Day != a.day && len(saved.Day) == len(time.DateOnly) {
				a.archive(saved.Day, saved.Today)
			}
			if saved.Day == a.day {
				for name, used := range saved.Today {
					a.named(name).used = used
				}
			}
		} else if !os.IsNotExist(err) {
			return nil, err
		}
	}
	a.mergeTrials()
	if config.code != "" {
		a.byHash[hashCode(config.code)] = codeEntry{Name: "shared"}
	}
	return a, a.reload()
}

// named 找到或新建一份额度，调用前要持有锁（启动时除外）。
func (a *accounts) named(name string) *account {
	if found := a.byName[name]; found != nil {
		return found
	}
	created := &account{name: name, bulkRate: newBucket(0, 0), mainRate: newBucket(mainRate*mainShare, mainBurst*mainShare), before: a.months[a.day[:7]][name]}
	created.apply(a.config.defaults(), nil, "")
	a.byName[name] = created
	return created
}

// reload 读一遍名单。改坏了就继续用原来的，不能因为少写一个逗号把所有人赶下线。
func (a *accounts) reload() error {
	a.mu.Lock()
	defer a.mu.Unlock()
	now := time.Now()
	err := a.readList(now)
	// 名单没有、没改或者写坏了，也照样有人会到期。
	a.review(now)
	return err
}

func (a *accounts) readList(now time.Time) error {
	if a.config.codesFile == "" {
		return nil
	}
	info, err := os.Stat(a.config.codesFile)
	if err != nil || info.ModTime().Equal(a.modified) {
		return err
	}
	file, err := readCodes(a.config.codesFile)
	if err != nil {
		return err
	}
	if a.config.usageFile == "" && slices.ContainsFunc(file.Codes, func(entry codeEntry) bool { return entry.Days > 0 }) {
		return fmt.Errorf("%s: codes with days need -usage, otherwise a restart would forget when they were first used", a.config.codesFile)
	}
	a.modified = info.ModTime()
	a.byHash = map[string]codeEntry{}
	if a.config.code != "" {
		a.byHash[hashCode(a.config.code)] = codeEntry{Name: "shared"}
	}
	for _, entry := range file.Codes {
		a.byHash[strings.ToLower(entry.Hash)] = entry
	}
	for hash, entry := range a.byHash {
		if plan := a.plans[hash]; entry.Disabled && plan != nil && !plan.Off {
			a.cancel(hash, entry.Days, now)
		}
	}
	return nil
}

// review 重新看一遍正在用的准入码：停用了、到期了、换成了别的，或者改了上限。
func (a *accounts) review(now time.Time) {
	for _, account := range a.byName {
		if account.hash == "" {
			continue
		}
		hash, entry, exists := a.lookup(account.hash)
		if !exists {
			account.apply(a.config.defaults(), nil, "access")
			continue
		}
		term, refusal := a.term(hash, entry, now), ""
		switch {
		case entry.Name != account.name:
			// 还连在原来那份额度上的要重新登录。两份都留着的话，位置和流量就翻倍了。
			refusal = "moved"
		case term.isOver(now):
			refusal = "expired"
		}
		account.apply(a.limits(entry), term, refusal)
	}
}

func (a *accounts) limits(entry codeEntry) accountLimits {
	limits := a.config.defaults()
	if entry.DailyMB != nil {
		limits.daily = *entry.DailyMB << 20
	}
	if entry.MonthlyMB != nil {
		limits.monthly = *entry.MonthlyMB << 20
	}
	if entry.RateKBps != nil {
		limits.rate = *entry.RateKBps << 10
	}
	if entry.Devices > 0 {
		limits.devices = entry.Devices
	}
	return limits
}

// find 认出准入码，不能用时说明原因。开放模式下不看准入码，按来源地址算额度。
func (a *accounts) find(code, source string, now time.Time) (*account, *term, string) {
	found, term, fresh, refusal := a.recognize(code, source, now)
	if fresh != nil && a.save(fresh) != nil {
		return nil, nil, "busy"
	}
	return found, term, refusal
}

func (a *accounts) recognize(code, source string, now time.Time) (*account, *term, *plan, string) {
	a.mu.Lock()
	defer a.mu.Unlock()
	if a.config.open {
		name := "ip:" + source
		if a.byName[name] == nil && len(a.byName) >= openAccounts {
			return nil, nil, nil, "access"
		}
		return a.named(name), nil, nil, ""
	}
	hash, entry, exists := a.known(hashCode(code), now)
	if !exists {
		return nil, nil, nil, "access"
	}
	term := a.term(hash, entry, now)
	if term.isOver(now) {
		return nil, term, nil, "expired"
	}
	if plan := a.plans[hash]; plan != nil && plan.Trial {
		plan.Seen = now.Unix()
	}
	found := a.named(entry.Name)
	found.hash = hash
	found.apply(a.limits(entry), term, "")
	return found, term, a.unsaved(hash), ""
}

// archive 把一天的用量并进它所在的月份。
func (a *accounts) archive(day string, used map[string]int64) {
	if len(used) == 0 {
		return
	}
	month := a.months[day[:7]]
	if month == nil {
		month = map[string]int64{}
		a.months[day[:7]] = month
	}
	for name, bytes := range used {
		month[name] += bytes
	}
}

// settle 换日时清零，并把用量存盘。
func (a *accounts) settle(now time.Time) error {
	a.roll(now)
	return a.save(nil)
}

func (a *accounts) roll(now time.Time) {
	a.mu.Lock()
	defer a.mu.Unlock()
	a.seeTrials(now)
	today := now.Format(time.DateOnly)
	if today != a.day {
		finished := map[string]int64{}
		for name, account := range a.byName {
			account.mu.Lock()
			if account.used > 0 && !a.config.open {
				finished[name] = account.used
			}
			account.before += account.used
			if today[:7] != a.day[:7] {
				account.before = 0
			}
			account.used = 0
			account.mu.Unlock()
			if account.isIdle() {
				delete(a.byName, name)
			}
		}
		a.archive(a.day, finished)
		a.day = today
		a.mergeTrials()
		a.forget(now)
	}
	a.meter.roll(now)
}

// save 把用量和期限存盘。在锁里只抄一份，写盘在锁外：硬盘慢的时候，要登录的人不用跟着等。
//
// 刚开通的马上存盘，中继这时重启也不会忘；存不进去就不算开通，过一会儿可以再来。fresh 就是正等着的那一份，
// 排队时要是已经被别人一起存好了，就不用再写。定时存的没有它。
func (a *accounts) save(fresh *plan) error {
	if a.config.usageFile == "" {
		return nil
	}
	a.saving.Lock()
	defer a.saving.Unlock()
	a.mu.Lock()
	if fresh != nil && !fresh.isUnsaved {
		a.mu.Unlock()
		return nil
	}
	data, err := encode(a.snapshot())
	var changed []*plan
	for _, plan := range a.plans {
		if plan.isUnsaved {
			changed = append(changed, plan)
			plan.isUnsaved = false
		}
	}
	a.mu.Unlock()
	if err == nil {
		err = writeData(a.config.usageFile, data)
	}
	if err != nil {
		a.mu.Lock()
		for _, plan := range changed {
			plan.isUnsaved = true
		}
		a.mu.Unlock()
	}
	return err
}

// snapshot 是要存盘的内容，调用前要持有锁。
func (a *accounts) snapshot() usage {
	server := a.meter.usage()
	saved := usage{Day: a.day, Today: map[string]int64{}, Months: a.months, Server: &server, Plans: a.plans}
	for name, account := range a.byName {
		account.mu.Lock()
		// 开放模式按地址算额度，地址不落盘。
		if account.used > 0 && !a.config.open {
			saved.Today[name] = account.used
		}
		account.mu.Unlock()
	}
	return saved
}
