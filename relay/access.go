package main

import (
	"crypto/rand"
	"crypto/sha256"
	"encoding/base32"
	"encoding/hex"
	"encoding/json"
	"errors"
	"fmt"
	"os"
	"path/filepath"
	"strings"
	"sync"
	"time"
)

// codeEntry 是名单里的一个准入码。只存哈希，名单泄露了也还原不出准入码。
// 以后收费时，由收费系统改写这份名单：开通就加一条，到期就改日期。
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
	// 到期日，例如 2027-03-01，当天仍可用。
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

func (e codeEntry) usable(now time.Time) bool {
	if e.Disabled {
		return false
	}
	if e.Expires == "" {
		return true
	}
	last, err := time.ParseInLocation(time.DateOnly, e.Expires, time.Local)
	return err == nil && now.Before(last.AddDate(0, 0, 1))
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
		}
		seen[entry.Name] = true
	}
	return file, nil
}

func writeFile(path string, value any) error {
	data, err := json.MarshalIndent(value, "", "  ")
	if err != nil {
		return err
	}
	temporary, err := os.CreateTemp(filepath.Dir(path), ".relay-*")
	if err != nil {
		return err
	}
	defer os.Remove(temporary.Name())
	if _, err = temporary.Write(append(data, '\n')); err == nil {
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

	mu     sync.Mutex
	limits accountLimits
	usable bool
	used   int64
	// 这个月里，今天以前用掉的。
	before  int64
	devices int
	mains   int
	bulks   int
	pending int
	// 传大内容的速度，这份额度下的所有设备一起算。
	bulkRate *bucket
}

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
func (a *account) spent() string {
	a.mu.Lock()
	defer a.mu.Unlock()
	switch {
	case a.limits.monthly > 0 && a.before+a.used >= a.limits.monthly:
		return "month"
	case a.limits.daily > 0 && a.used >= a.limits.daily:
		return "quota"
	}
	return ""
}

// quota 给设备看，用来画出还剩多少。
func (a *account) quota() *quota {
	a.mu.Lock()
	defer a.mu.Unlock()
	return &quota{Day: a.used, DayLimit: a.limits.daily, Month: a.before + a.used, MonthLimit: a.limits.monthly}
}

func (a *account) isUsable() bool {
	a.mu.Lock()
	defer a.mu.Unlock()
	return a.usable
}

func (a *account) apply(limits accountLimits, usable bool) {
	a.mu.Lock()
	a.limits, a.usable = limits, usable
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
}

type serverUsage struct {
	Since string `json:"since"`
	Bytes int64  `json:"bytes"`
}

var errAccess = errors.New("access")

// openAccounts 是开放模式下最多同时记多少个来源，免得有人换着地址把内存撑大。
const openAccounts = 50_000

type accounts struct {
	config *config
	meter  *meter

	mu       sync.Mutex
	byName   map[string]*account
	byHash   map[string]codeEntry
	modified time.Time
	day      string
	months   map[string]map[string]int64
	isDirty  bool
}

func newAccounts(config *config, meter *meter) (*accounts, error) {
	a := &accounts{config: config, meter: meter, byName: map[string]*account{}, byHash: map[string]codeEntry{}, months: map[string]map[string]int64{}}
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
	created := &account{name: name, bulkRate: newBucket(0, 0), before: a.months[a.day[:7]][name]}
	created.apply(a.config.defaults(), true)
	a.byName[name] = created
	return created
}

// reload 读一遍名单。改坏了就继续用原来的，不能因为少写一个逗号把所有人赶下线。
func (a *accounts) reload() error {
	if a.config.codesFile == "" {
		return nil
	}
	info, err := os.Stat(a.config.codesFile)
	if err != nil {
		return err
	}
	a.mu.Lock()
	defer a.mu.Unlock()
	if !info.ModTime().Equal(a.modified) {
		file, err := readCodes(a.config.codesFile)
		if err != nil {
			return err
		}
		a.modified = info.ModTime()
		a.byHash = map[string]codeEntry{}
		if a.config.code != "" {
			a.byHash[hashCode(a.config.code)] = codeEntry{Name: "shared"}
		}
		for _, entry := range file.Codes {
			a.byHash[strings.ToLower(entry.Hash)] = entry
		}
	}
	// 到期不需要改名单，所以每次都重新看一遍。
	current := map[string]codeEntry{}
	for _, entry := range a.byHash {
		current[entry.Name] = entry
	}
	for name, account := range a.byName {
		entry, exists := current[name]
		account.apply(a.limits(entry), exists && entry.usable(time.Now()))
	}
	return nil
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

// find 认出准入码。开放模式下不看准入码，按来源地址算额度。
func (a *accounts) find(code, source string) (*account, error) {
	a.mu.Lock()
	defer a.mu.Unlock()
	if a.config.open {
		name := "ip:" + source
		if a.byName[name] == nil && len(a.byName) >= openAccounts {
			return nil, errAccess
		}
		return a.named(name), nil
	}
	entry, exists := a.byHash[hashCode(code)]
	if !exists || !entry.usable(time.Now()) {
		return nil, errAccess
	}
	found := a.named(entry.Name)
	found.apply(a.limits(entry), true)
	return found, nil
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
	a.mu.Lock()
	defer a.mu.Unlock()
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
	}
	a.meter.roll(now)
	if a.config.usageFile == "" {
		return nil
	}
	server := a.meter.usage()
	saved := usage{Day: a.day, Today: map[string]int64{}, Months: a.months, Server: &server}
	for name, account := range a.byName {
		account.mu.Lock()
		// 开放模式按地址算额度，地址不落盘。
		if account.used > 0 && !a.config.open {
			saved.Today[name] = account.used
		}
		account.mu.Unlock()
	}
	return writeFile(a.config.usageFile, saved)
}
