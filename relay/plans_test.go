package main

import (
	"bytes"
	"crypto/rand"
	"encoding/json"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"

	"github.com/gorilla/websocket"
)

// shop 是一份名单加一份用量。reopen 相当于重启中继。
type shop struct {
	t      *testing.T
	config *config
	*accounts
}

func openShop(t *testing.T, codes ...codeEntry) *shop {
	t.Helper()
	folder := t.TempDir()
	s := &shop{t: t, config: &config{codesFile: filepath.Join(folder, "codes.json"), usageFile: filepath.Join(folder, "usage.json"), trialDays: 14, trialsPerDay: 8, devices: 8}}
	s.list(codes...)
	return s.reopen()
}

func (s *shop) list(codes ...codeEntry) {
	if err := writeFile(s.config.codesFile, codeFile{codes}); err != nil {
		s.t.Fatal(err)
	}
	// 同一秒里改两次也要看得出来。
	os.Chtimes(s.config.codesFile, time.Now(), time.Now().Add(time.Duration(len(codes))*time.Minute))
}

func (s *shop) reopen() *shop {
	accounts, err := newAccounts(s.config, newMeter(0, 1, time.Now()))
	if err != nil {
		s.t.Fatal(err)
	}
	s.accounts = accounts
	return s
}

// left 是用这个准入码登录时还剩几天。
func (s *shop) left(code string, now time.Time) (float64, string) {
	_, term, refusal := s.find(code, "", now)
	if term == nil {
		return -1, refusal
	}
	return float64(term.Until-now.Unix()) / daySeconds, refusal
}

func (s *shop) expect(code string, now time.Time, days float64, refusal string) {
	s.t.Helper()
	if got, problem := s.left(code, now); got != days || problem != refusal {
		s.t.Fatalf("%v days left, %q", got, problem)
	}
}

func after(now time.Time, days int) time.Time { return now.Add(time.Duration(days) * 24 * time.Hour) }

func TestTrial(t *testing.T) {
	s := openShop(t)
	now := time.Now().Truncate(time.Second)
	code, term, refusal := s.trial("203.0.113.7", now)
	if refusal != "" || !term.Trial || term.Until != now.Unix()+14*daySeconds {
		t.Fatal(term, refusal)
	}
	s.expect(code, now, 14, "")
	// 重启以后还认得，到期以后说得出是到期。
	s.reopen().expect(code, after(now, 13), 1, "")
	s.expect(code, after(now, 14), 0, "expired")
	// 一个来源在一次试用的时间里、所有人在一天里，都有上限。
	for range trialsPerSource {
		if _, _, refusal := s.trial("203.0.113.7", now); refusal != "" {
			t.Fatal(refusal)
		}
	}
	if _, _, refusal := s.trial("203.0.113.7", now); refusal != "trial" {
		t.Fatal(refusal)
	}
	for _, source := range []string{"a", "b", "c"} {
		s.trial(source, now)
	}
	if _, _, refusal := s.trial("d", now); refusal != "full" {
		t.Fatal(refusal)
	}
	s.settle(after(now, 1))
	if _, _, refusal := s.trial("d", after(now, 1)); refusal != "" {
		t.Fatal(refusal)
	}
	if _, _, refusal := s.trial("203.0.113.7", after(now, 13)); refusal != "trial" {
		t.Fatal(refusal)
	}
	s.settle(after(now, 14))
	if _, _, refusal := s.trial("203.0.113.7", after(now, 14)); refusal != "" || len(s.trialSources) != 2 {
		t.Fatal(refusal, s.trialSources)
	}
	// 到期很久的不再记着。
	s.settle(after(now, 2*14+planMemory+2))
	if len(s.plans) != 0 || len(s.trialSources) != 0 {
		t.Fatal(s.plans, s.trialSources)
	}
	s.config.trialDays = 0
	if _, _, refusal := s.trial("e", now); refusal != "trial" {
		t.Fatal(refusal)
	}
}

// 同时在用的试用有名额。到期、换成上网卡、连着三天没有人用，都会空出来；没有人用的那份自己还能用到期。
func TestTrialPlaces(t *testing.T) {
	paid := newCode()
	s := openShop(t, codeEntry{Name: "a", Hash: hashCode(paid), Days: 30})
	s.config.trialsMax = 3
	now := time.Now().Truncate(time.Second)
	start := func(source string, day int, want string) string {
		t.Helper()
		code, _, refusal := s.trial(source, after(now, day))
		if refusal != want {
			t.Fatalf("%q, want %q", refusal, want)
		}
		return code
	}
	online, idle, buyer := start("a", 0, ""), start("b", 0, ""), start("c", 0, "")
	start("d", 0, "full")
	// 满了的那次不算他试过，买了卡的不受影响。
	if s.trialSources["d"].count != 0 {
		t.Fatal(s.trialSources)
	}
	if _, refusal := s.redeem(paid, buyer, false, now); refusal != "" {
		t.Fatal(refusal)
	}
	fourth := start("d", 0, "")
	start("e", 0, "full")

	// 一台电脑一直连着，中间没有再登录过；另一份第 2 天还用过；还有一份再也没有人用。
	account, _, _ := s.find(online, "", now)
	account.devices = 1
	s.settle(after(now, 2))
	s.expect(fourth, after(now, 2), 12, "")
	s.find(fourth, "", after(now, 2))
	start("e", 2, "full")
	s.settle(after(now, 3))
	start("e", 3, "")
	start("f", 3, "full")
	// 重启以后也记得谁在用。
	s.settle(after(now, 3))
	s.reopen()
	start("f", 3, "full")
	// 让出名额的那份回来，照样能用到期。
	s.expect(idle, after(now, 13), 1, "")
	s.config.trialsMax = 0
	start("f", 3, "")
}

func TestCodesCountFromTheFirstUse(t *testing.T) {
	year, second := newCode(), newCode()
	list := []codeEntry{{Name: "year-001", Hash: hashCode(year), Days: 365}, {Name: "year-002", Hash: hashCode(second), Days: 365}}
	s := openShop(t, list...)
	// 在店里放了两个月才卖出去。
	now := after(time.Now().Truncate(time.Second), 60)
	if term, refusal := s.redeem(year, "", false, now); refusal != "" || term.Until != now.Unix()+365*daySeconds || term.Trial {
		t.Fatal(term, refusal)
	}
	// 再查一次、重启一次，都不会重新计时。
	s.reopen().redeem(year, "", false, after(now, 5))
	s.expect(year, after(now, 5), 360, "")
	s.expect(year, after(now, 365), 0, "expired")
	// 到期很久也记着，否则忘了它用过，就又能从头用一遍。
	s.settle(after(now, 800))
	s.expect(year, after(now, 800), -435, "expired")
	// 没有先查，直接登录的，也从这时开始计时。
	s.expect(second, now, 365, "")
	if _, refusal := s.redeem("AAAAA-AAAAA-AAAAA-AAAAA", year, true, now); refusal != "access" {
		t.Fatal(refusal)
	}
	// 退款后停用。
	list[1].Disabled = true
	s.list(append(list, codeEntry{Name: "x", Hash: hashCode("x")})...)
	if err := s.reload(); err != nil {
		t.Fatal(err)
	}
	if _, refusal := s.left(second, now); refusal != "access" {
		t.Fatal(refusal)
	}
}

func TestRenewing(t *testing.T) {
	first, second, forever := newCode(), newCode(), newCode()
	s := openShop(t, codeEntry{Name: "a", Hash: hashCode(first), Days: 30}, codeEntry{Name: "b", Hash: hashCode(second), Days: 365}, codeEntry{Name: "c", Hash: hashCode(forever)})
	now := time.Now().Truncate(time.Second)
	trial, _, _ := s.trial("203.0.113.7", now)
	// 试用没用完的 10 天接在后面。
	now = after(now, 4)
	if term, _ := s.redeem(first, trial, false, now); term.Until != now.Unix()+40*daySeconds || term.Trial {
		t.Fatal(term)
	}
	// 其他电脑手里还是试用码，照样进得来，算的也是新的那一份。
	account, term, refusal := s.find(trial, "", now)
	if refusal != "" || account.name != "a" || term.Trial {
		t.Fatal(account.name, term, refusal)
	}
	// 已经连着的那台要重新登录，拿的还是旧码，到原来的期限也不会被断开。
	if _, refusal := s.redeem(second, first, true, now); refusal != "" {
		t.Fatal(refusal)
	}
	if account.refused() != "moved" {
		t.Fatal(account.refused())
	}
	s.expect(first, after(now, 41), 364, "")
	s.reopen().expect(trial, now, 405, "")
	// 没收到回话又来问一遍，不会多接一段，也不会说已经用过了。
	if term, refusal := s.redeem(second, first, true, now); refusal != "" || term.Until != now.Unix()+405*daySeconds {
		t.Fatal(term, refusal)
	}
	// 没有期限的不并，那可能是很多人共用的。
	if term, refusal := s.redeem(forever, second, true, now); term != nil || refusal != "" {
		t.Fatal(term, refusal)
	}
	s.expect(second, now, 405, "")
	trial, _, _ = s.trial("203.0.113.8", now)
	s.redeem(second, trial, false, now)
	s.expect(second, now, 405, "")
	s.expect(trial, now, 14, "")
}

// 查有没有用过：只看，不改。用过的无论后来怎样，都不会变回没用过。
func TestUsedOrNot(t *testing.T) {
	fresh, first, renewal, spare, returned, forever, dated := newCode(), newCode(), newCode(), newCode(), newCode(), newCode(), newCode()
	s := openShop(t,
		codeEntry{Name: "fresh", Hash: hashCode(fresh), Days: 30}, codeEntry{Name: "first", Hash: hashCode(first), Days: 30},
		codeEntry{Name: "renewal", Hash: hashCode(renewal), Days: 30}, codeEntry{Name: "spare", Hash: hashCode(spare), Days: 30},
		codeEntry{Name: "returned", Hash: hashCode(returned), Days: 30}, codeEntry{Name: "forever", Hash: hashCode(forever)},
		codeEntry{Name: "dated", Hash: hashCode(dated), Expires: "2099-01-01"})
	now := time.Now().Truncate(time.Second)
	trial, _, _ := s.trial("203.0.113.7", now)
	all := []string{fresh, first, renewal, spare, returned, forever, dated, trial, "AAAAA-AAAAA-AAAAA-AAAAA"}
	// 每次都看两遍：查询前后要存盘的内容一样，硬盘上的两个文件也没有动过；重启以后答案不变。
	expect := func(want string) {
		t.Helper()
		if err := s.save(nil); err != nil {
			t.Fatal(err)
		}
		files := func() (text string) {
			for _, path := range []string{s.config.codesFile, s.config.usageFile} {
				data, err := os.ReadFile(path)
				info, _ := os.Stat(path)
				if err != nil {
					t.Fatal(err)
				}
				text += info.ModTime().String() + string(data)
			}
			return text
		}
		memory := func() string { return string(must(encode(s.snapshot()))) }
		for range 2 {
			disk, kept := files(), memory()
			for range 2 {
				if got := strings.Join(s.usedOrNot(all), " "); got != want {
					t.Fatalf("got  %s\nwant %s", got, want)
				}
			}
			if files() != disk || memory() != kept {
				t.Fatal("asking changed something")
			}
			s.reopen()
		}
	}
	expect("unused unused unused unused unused unknown unknown unknown unknown")

	// 直接登录的、先查再登录的都算。没有期限的用了也没有记录。
	s.expect(first, now, 30, "")
	s.redeem(spare, "", false, now)
	for _, code := range []string{forever, dated} {
		if _, refusal := s.left(code, now); refusal != "" {
			t.Fatal(refusal)
		}
	}
	expect("unused used unused used unused unknown unknown unknown unknown")

	// 续费：新的算用过，旧的也还是。没用过的码当作「原来那个」填进来，不算用过。
	if _, refusal := s.redeem(renewal, first, true, now); refusal != "" {
		t.Fatal(refusal)
	}
	s.redeem(spare, fresh, true, now)
	expect("unused used used used unused unknown unknown unknown unknown")

	// 没用过就停用，之后再来登录也不算。用过再停用，续费的前后两张都一样。
	s.refund(returned, now)
	s.expect(returned, now, -1, "access")
	s.refund(renewal, after(now, 1))
	expect("unused used used used unused unknown unknown unknown unknown")
	s.refund(first, after(now, 1))
	expect("unused used used used unused unknown unknown unknown unknown")

	// 到期很久、清理过以后也一样。小写、不带横线的是同一个码。
	s.settle(after(now, 800))
	s.expect(spare, after(now, 800), -770, "expired")
	if s.plans[hashCode(trial)] != nil {
		t.Fatal("nothing was forgotten")
	}
	all[1] = strings.ToLower(strings.ReplaceAll(first, "-", ""))
	expect("unused used used used unused unknown unknown unknown unknown")

	// 查了这么多次，没用过的仍然从第一次使用才开始计时。
	s.expect(fresh, after(now, 800), 30, "")

	// 接在试用后面的，停用后手里的电脑回到试用，它自己仍然是用过的。
	s = openShop(t, codeEntry{Name: "first", Hash: hashCode(first), Days: 30})
	trial, _, _ = s.trial("203.0.113.7", now)
	s.redeem(first, trial, false, now)
	s.refund(first, now)
	s.expect(first, now, 14, "")
	all = []string{first, trial}
	expect("used unknown")
}

func TestFixedDates(t *testing.T) {
	code := newCode()
	s := openShop(t, codeEntry{Name: "zhang", Hash: hashCode(code), Expires: "2027-03-01"})
	day := time.Date(2027, 3, 1, 23, 0, 0, 0, time.Local)
	if _, refusal := s.left(code, day); refusal != "" {
		t.Fatal("the last day should still count")
	}
	if _, refusal := s.left(code, day.Add(2*time.Hour)); refusal != "expired" {
		t.Fatal("the next day should not count")
	}
}

func TestTrialUsageIsMergedAfterTheMonth(t *testing.T) {
	s := openShop(t)
	now := time.Date(2027, 1, 20, 12, 0, 0, 0, time.Local)
	s.settle(now)
	for _, source := range []string{"a", "b"} {
		code, _, _ := s.trial(source, now)
		account, _, _ := s.find(code, "", now)
		account.charge(100)
	}
	s.settle(after(now, 1))
	if used := s.months["2027-01"]; len(used) != 2 {
		t.Fatal(used)
	}
	s.settle(after(now, 20))
	if used := s.months["2027-01"]; len(used) != 1 || used["trials"] != 200 {
		t.Fatal(used)
	}
}

func TestMakingCodes(t *testing.T) {
	path := filepath.Join(t.TempDir(), "codes.json")
	make := func(arguments ...string) []string {
		t.Helper()
		out := os.Stdout
		read, write, _ := os.Pipe()
		os.Stdout = write
		err := addCodes(append([]string{"-file", path}, arguments...))
		os.Stdout = out
		write.Close()
		var text bytes.Buffer
		text.ReadFrom(read)
		if err != nil {
			t.Fatal(err)
		}
		return strings.Fields(text.String())
	}
	batch := make("-name", "year", "-count", "3", "-days", "365")
	more := make("-name", "year", "-count", "2", "-days", "365")
	one := make("-name", "zhang", "-until", "2027-03-01")
	file, err := readCodes(path)
	if err != nil || len(batch) != 3 || len(more) != 2 || len(one) != 1 || len(file.Codes) != 6 {
		t.Fatal(batch, more, one, err)
	}
	if last := file.Codes[4]; last.Name != "year-005" || last.Hash != hashCode(more[1]) || last.Days != 365 {
		t.Fatalf("%+v", last)
	}
	make("-disable", strings.ToLower(batch[0]))
	if file, _ := readCodes(path); !file.Codes[0].Disabled || file.Codes[1].Disabled {
		t.Fatal("the wrong code was turned off")
	}
	if addCodes([]string{"-file", path, "-name", "li", "-until", "tomorrow"}) == nil {
		t.Fatal("a wrong date should be refused")
	}
}

// ask 不登录，只问一句。
func (b *bench) ask(question message) message {
	b.t.Helper()
	ws, _, err := websocket.DefaultDialer.Dial("ws://"+b.host+"/v1/control", nil)
	if err != nil {
		b.t.Fatal(err)
	}
	defer ws.Close()
	c := &client{b, ws, ""}
	c.expect("challenge")
	question.V = protocolVersion
	ws.WriteJSON(question)
	var answer message
	if err := ws.ReadJSON(&answer); err != nil {
		b.t.Fatal(err)
	}
	return answer
}

func TestTrialAndRenewalOverTheWire(t *testing.T) {
	folder := t.TempDir()
	codes, code := filepath.Join(folder, "codes.json"), newCode()
	writeFile(codes, codeFile{[]codeEntry{{Name: "year-001", Hash: hashCode(code), Days: 365}}})
	b := startRelay(t, func(c *config) {
		c.code, c.codesFile, c.usageFile, c.trialDays, c.trialsPerDay = "", codes, filepath.Join(folder, "usage.json"), 14, 200
	})
	trial := b.ask(message{Type: "trial"})
	if trial.Type != "redeemed" || trial.Access == "" || !trial.Plan.Trial {
		t.Fatalf("%+v", trial)
	}
	key := newKey()
	one := b.login(trial.Access, b.host, newTag(), key)
	if ready := one.expect("ready"); !ready.Plan.Trial {
		t.Fatalf("%+v", ready)
	}
	// 另一台电脑上续了费，这台马上重新登录，手里还是试用码也进得来。
	paid := b.ask(message{Type: "redeem", Access: code, Previous: trial.Access})
	if paid.Type != "redeemed" || paid.Plan.Trial || paid.Plan.Until < trial.Plan.Until+365*daySeconds-5 {
		t.Fatalf("%+v", paid)
	}
	if m := one.expect0("denied"); m.Reason != "moved" {
		t.Fatalf("%+v", m)
	}
	one = b.login(trial.Access, b.host, newTag(), key)
	if ready := one.expect("ready"); *ready.Plan != *paid.Plan {
		t.Fatalf("%+v", ready)
	}
	one.ws.WriteJSON(message{Type: "ping"})
	if pong := one.expect0("pong"); pong.Plan != nil {
		t.Fatal("told twice")
	}
	if wrong := b.ask(message{Type: "redeem", Access: "wrong-code-000"}); wrong.Reason != "access" {
		t.Fatalf("%+v", wrong)
	}
	// 到期时断开，说得出是到期。名单这时候写坏了也一样。
	b.server.accounts.mu.Lock()
	for _, plan := range b.server.accounts.plans {
		plan.Until = time.Now().Unix() - 1
	}
	b.server.accounts.mu.Unlock()
	os.WriteFile(codes, []byte("{"), 0o600)
	os.Chtimes(codes, time.Now(), time.Now().Add(time.Minute))
	if b.server.accounts.reload() == nil {
		t.Fatal("a broken list was accepted")
	}
	b.server.expel()
	if m := one.expect("denied"); m.Reason != "expired" {
		t.Fatalf("%+v", m)
	}
	if m := b.login(code, b.host, newTag(), key).expect("denied"); m.Reason != "expired" || m.Plan == nil {
		t.Fatalf("%+v", m)
	}
}

// 白用的人再多，也不能把付费用户的流量用光。
func TestTrialsShareOnePartOfTheTraffic(t *testing.T) {
	folder := t.TempDir()
	codes, usage := filepath.Join(folder, "codes.json"), filepath.Join(folder, "usage.json")
	paid := newCode()
	writeFile(codes, codeFile{[]codeEntry{{Name: "paid", Hash: hashCode(paid), Days: 365}}})
	b := startRelay(t, func(c *config) {
		c.code, c.codesFile, c.usageFile, c.trialDays, c.trialsPerDay, c.serverMonthlyGB = "", codes, usage, 14, 200, 1
	})
	trial := b.ask(message{Type: "trial"}).Access
	pair := func(code string) (*client, *client) {
		key := newKey()
		one, two := b.login(code, b.host, newTag(), key), b.login(code, b.host, newTag(), key)
		one.expect("ready")
		two.expect("ready")
		return one, two
	}
	send := func(one, two *client, kind string) {
		t.Helper()
		left, right := b.connect(one, two, kind)
		left.WriteMessage(websocket.BinaryMessage, make([]byte, 1000))
		if _, err := readAll(right, 1000); err != nil {
			t.Fatal(kind, err)
		}
	}
	free, other := pair(trial)
	send(free, other, "bulk")
	meter := b.server.meter
	used := meter.trials.Load()
	if used < 2000 || used > 2500 {
		t.Fatal("in and out should both count", used)
	}
	customer, laptop := pair(paid)
	send(customer, laptop, "bulk")
	if meter.trials.Load() != used {
		t.Fatal("only trials count")
	}

	// 快用完时先停大内容，剩下的留给文字。
	meter.trials.Store(285_000_000)
	free.ws.WriteJSON(message{Type: "open", ID: "1", Device: other.tag, Kind: "bulk"})
	if m := free.expect("refused"); m.Reason != "closed" {
		t.Fatal(m)
	}
	if m := b.ask(message{Type: "trial"}); m.Reason != "trial" {
		t.Fatal(m)
	}
	send(free, other, "main")
	send(customer, laptop, "bulk")

	// 用完了就全部断开，不能靠传文字的连接接着用。付费的照常。
	left, _ := b.connect(free, other, "main")
	meter.trials.Store(300_000_000)
	for left.WriteMessage(websocket.BinaryMessage, make([]byte, 1000)) == nil {
		time.Sleep(time.Millisecond)
	}
	free.ws.WriteJSON(message{Type: "open", ID: "1", Device: other.tag, Kind: "main"})
	if m := free.expect("refused"); m.Reason != "closed" {
		t.Fatal(m)
	}
	b.server.expel()
	if m := free.expect("denied"); m.Reason != "closed" {
		t.Fatal(m)
	}
	if m := b.login(trial, b.host, newTag(), newKey()).expect("denied"); m.Reason != "closed" || !m.Plan.Trial {
		t.Fatal(m)
	}
	send(customer, laptop, "bulk")

	// 重启不会忘，下个月从头算。
	b.server.accounts.settle(time.Now())
	again := newMeter(1_000_000_000, 1, time.Now())
	newAccounts(b.server.config, again)
	if !again.isTrialEmpty() {
		t.Fatal("a restart forgot the trials")
	}
	again.roll(time.Now().AddDate(0, 1, 0))
	if again.isTrialLow() {
		t.Fatal("a new month should start from zero")
	}

	// 付了钱马上恢复，手里还是试用码的电脑也一样。
	code := newCode()
	writeFile(codes, codeFile{[]codeEntry{{Name: "paid", Hash: hashCode(paid), Days: 365}, {Name: "new", Hash: hashCode(code), Days: 365}}})
	os.Chtimes(codes, time.Now(), time.Now().Add(time.Minute))
	if m := b.ask(message{Type: "redeem", Access: code, Previous: trial}); m.Type != "redeemed" {
		t.Fatal(m)
	}
	free, other = pair(trial)
	send(free, other, "bulk")
}

func TestInvites(t *testing.T) {
	b := startRelay(t, nil)
	host, _ := b.join(newTag(), newKey())
	id := newTag()
	if m := b.ask(message{Type: "meet", ID: id}); m.Reason != "invite" {
		t.Fatalf("%+v", m)
	}
	host.ws.WriteJSON(message{Type: "invite", ID: id})
	if m := host.expect("invited"); m.ID != id || m.Reason != "" {
		t.Fatalf("%+v", m)
	}
	// 别人不能把它抢走。
	b.server.accounts.byHash[hashCode("other-code-0002")] = codeEntry{Name: "other"}
	other := b.login("other-code-0002", b.host, newTag(), newKey())
	other.expect("ready")
	other.ws.WriteJSON(message{Type: "invite", ID: id})
	if m := other.expect("invited"); m.Reason != "taken" {
		t.Fatalf("%+v", m)
	}
	// 拿着连接码的新电脑没有准入码，也没有登录，直接和对方接通。
	mine := b.ask(message{Type: "meet", ID: id})
	theirs := host.expect("incoming")
	if mine.Token == "" || theirs.ID != id || theirs.Kind != "pair" {
		t.Fatalf("%+v %+v", mine, theirs)
	}
	joined := make(chan *websocket.Conn)
	go func() { ws, _ := b.enter(mine.Token); joined <- ws }()
	left, _ := b.enter(theirs.Token)
	right := <-joined
	right.WriteMessage(websocket.BinaryMessage, []byte("hello"))
	if got, err := readAll(left, 5); string(got) != "hello" {
		t.Fatal(got, err)
	}
	// 只够加入用，传不了别的。
	go func() {
		filler := make([]byte, 64<<10)
		rand.Read(filler)
		for right.WriteMessage(websocket.BinaryMessage, filler) == nil {
		}
	}()
	if got, err := readAll(left, 2*pairingBytes); err == nil || len(got) > pairingBytes {
		t.Fatal(len(got), err)
	}
	b.expectIdle()
	// 用过以后收回；断开的自动作废。
	host.ws.WriteJSON(message{Type: "invite"})
	host.expect("invited")
	if m := b.ask(message{Type: "meet", ID: id}); m.Reason != "invite" {
		t.Fatalf("%+v", m)
	}
	host.ws.WriteJSON(message{Type: "invite", ID: id})
	host.expect("invited")
	host.ws.Close()
	eventually(t, "the invite should go with its device", func() bool { return b.ask(message{Type: "meet", ID: id}).Reason == "invite" })
}

func TestPlansOnDiskHoldNoCodes(t *testing.T) {
	s := openShop(t)
	code, _, _ := s.trial("203.0.113.7", time.Now())
	data, err := os.ReadFile(s.config.usageFile)
	if err != nil || !json.Valid(data) || bytes.Contains(data, []byte(code)) || bytes.Contains(data, []byte("203.0.113.7")) {
		t.Fatalf("%s %v", data, err)
	}
}
