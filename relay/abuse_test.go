package main

import (
	"errors"
	"io"
	"net"
	"net/http"
	"net/netip"
	"os"
	"path/filepath"
	"strings"
	"sync/atomic"
	"testing"
	"time"

	"github.com/gorilla/websocket"
)

// 有人想多占位置、多用流量的时候。

// listed 是一台按名单放人进来的中继。
func listed(t *testing.T, change func(*config), codes ...codeEntry) *bench {
	t.Helper()
	folder := t.TempDir()
	path := filepath.Join(folder, "codes.json")
	if err := writeFile(path, codeFile{codes}); err != nil {
		t.Fatal(err)
	}
	return startRelay(t, func(c *config) {
		c.code, c.codesFile, c.usageFile, c.trialDays, c.trialsPerDay = "", path, filepath.Join(folder, "usage.json"), 14, 200
		if change != nil {
			change(c)
		}
	})
}

func flood(ws *websocket.Conn, size int) {
	block := make([]byte, size)
	for ws.WriteMessage(websocket.BinaryMessage, block) == nil {
	}
}

func swallow(ws *websocket.Conn) error {
	for {
		if _, _, err := ws.ReadMessage(); err != nil {
			return err
		}
	}
}

// 平时连接开得再多，也只有那么快；额度用完以后更慢，留给文字的也用完就断开。
func TestEverydayConnectionsShareOneLimit(t *testing.T) {
	b := startRelay(t, func(c *config) { c.dailyMB, c.devices, c.sessionIdle, c.controlIdle = 1, 4, time.Minute, time.Minute })
	key := newKey()
	one, _ := b.join(newTag(), key)
	two, _ := b.join(newTag(), key)
	account := b.server.accounts.byName["shared"]
	account.charge(2 << 20)
	reasons := make(chan error, mainsPerAccount)
	for range mainsPerAccount {
		left, right := b.connect(one, two, "main")
		go flood(left, 4<<10)
		go func() { reasons <- swallow(right) }()
	}
	one.ws.WriteJSON(message{Type: "open", ID: "1", Device: two.tag, Kind: "main"})
	if m := one.expect("refused"); m.Reason != "busy" {
		t.Fatal(m)
	}
	// 先让允许的那一小段突发过去。
	time.Sleep(time.Second)
	before, start := b.server.forwarded.Load(), time.Now()
	time.Sleep(2 * time.Second)
	speed := float64(b.server.forwarded.Load()-before) / time.Since(start).Seconds()
	if most := float64(mainRateOverQuota * mainShare); speed > 1.5*most {
		t.Fatalf("%.0f KB/s over quota, at most %.0f", speed/1024, most/1024)
	}
	account.charge(minTextReserve)
	for range mainsPerAccount {
		if err := <-reasons; !websocket.IsCloseError(err, closePolicy) || !strings.Contains(err.Error(), "quota") {
			t.Fatal(err)
		}
	}
	one.ws.WriteJSON(message{Type: "open", ID: "1", Device: two.tag, Kind: "main"})
	if m := one.expect("refused"); m.Reason != "quota" {
		t.Fatal(m)
	}
	b.expectIdle()
	// 第二天恢复，也不再慢。
	b.server.accounts.settle(time.Now().AddDate(0, 0, 1))
	left, right := b.connect(one, two, "main")
	go left.WriteMessage(websocket.BinaryMessage, make([]byte, 200<<10))
	start = time.Now()
	if _, err := readAll(right, 200<<10); err != nil || time.Since(start) > 2*time.Second {
		t.Fatal(time.Since(start), err)
	}
}

// 断了再开也不会多出一份。
func TestReopeningDoesNotBringNewAllowance(t *testing.T) {
	b := startRelay(t, nil)
	key := newKey()
	one, _ := b.join(newTag(), key)
	two, _ := b.join(newTag(), key)
	start := time.Now()
	for time.Since(start) < 3*time.Second {
		left, right := b.connect(one, two, "main")
		right.SetReadDeadline(time.Now().Add(time.Second))
		go left.WriteMessage(websocket.BinaryMessage, make([]byte, mainBurst))
		readAll(right, mainBurst)
		left.Close()
		right.Close()
	}
	most := int64(mainShare * (mainBurst + mainRate*4))
	if sent := b.server.forwarded.Load(); sent > most+1<<20 {
		t.Fatalf("%d KB went through, at most %d", sent>>10, most>>10)
	}
}

// 只有一个字节的消息、心跳、空的消息，用掉的流量都要记上。
func TestEveryByteIsCounted(t *testing.T) {
	for name, send := range map[string]func(*websocket.Conn) error{
		"tiny messages": func(ws *websocket.Conn) error { return ws.WriteMessage(websocket.BinaryMessage, []byte{1}) },
		"pings": func(ws *websocket.Conn) error {
			return ws.WriteControl(websocket.PingMessage, make([]byte, 125), time.Now().Add(time.Second))
		},
		// 一条消息拆成很多段，每一段都是空的。
		"empty pieces": func(ws *websocket.Conn) error {
			_, err := ws.NetConn().Write([]byte(strings.Repeat("\x00\x80\x01\x02\x03\x04", 1000)))
			return err
		},
	} {
		t.Run(name, func(t *testing.T) {
			t.Parallel()
			b, left, right := pair(t, "main", func(c *config) { c.dailyMB = 1 })
			go swallow(right)
			go swallow(left)
			if name == "empty pieces" {
				left.NetConn().Write([]byte("\x02\x81\x01\x02\x03\x04\x00"))
			}
			account := b.server.accounts.byName["shared"]
			before := b.server.meter.bytes.Load()
			stop := time.Now().Add(2 * time.Second)
			for time.Now().Before(stop) && send(left) == nil {
			}
			used, wire := account.quota().Day, b.server.meter.bytes.Load()-before
			if wire > 6*used+64<<10 {
				t.Fatalf("%d KB counted, %d KB on the wire", used>>10, wire>>10)
			}
			// 用到头就断开，不会一直收下去。
			if most := int64(1<<20 + minTextReserve + 1<<20); used > most {
				t.Fatalf("%d KB counted, at most %d", used>>10, most>>10)
			}
		})
	}
}

// 登录以后只说短话。说得又长又多的，不是正经的客户端。
func TestControlConnectionIsNotForContent(t *testing.T) {
	b := startRelay(t, nil)
	one, _ := b.join(newTag(), newKey())
	one.ws.WriteJSON(message{Type: "ping", Name: strings.Repeat("x", maxRequest)})
	if _, _, err := one.ws.ReadMessage(); err == nil {
		t.Fatal("a long message was accepted")
	}
	two, _ := b.join(newTag(), newKey())
	go swallow(two.ws)
	before := b.server.meter.bytes.Load()
	for range 50_000 {
		if two.ws.WriteControl(websocket.PongMessage, make([]byte, 125), time.Now().Add(time.Second)) != nil {
			break
		}
	}
	if took := b.server.meter.bytes.Load() - before; took > 1<<20 {
		t.Fatalf("took in %d KB", took>>10)
	}
}

// 一个来源占不满所有位置，还没说话的连接也算。
func TestOneSourceCannotTakeEveryPlace(t *testing.T) {
	b := startRelay(t, func(c *config) { c.perAddress = 8 })
	dial := func(count int) (accepted int) {
		var open []net.Conn
		for range count {
			conn, err := net.Dial("tcp", b.host)
			if err != nil {
				t.Fatal(err)
			}
			open = append(open, conn)
		}
		for _, conn := range open {
			conn.SetReadDeadline(time.Now().Add(50 * time.Millisecond))
			if _, err := conn.Read(make([]byte, 1)); errors.Is(err, os.ErrDeadlineExceeded) {
				accepted++
			}
		}
		for _, conn := range open {
			conn.Close()
		}
		eventually(t, "places were not returned", func() bool { return b.server.conns.Load() == 0 })
		return accepted
	}
	if accepted := dial(100); accepted != 8 {
		t.Fatal(accepted)
	}
	// 走了几条，就能再进来几条，但一分钟里新开的有上限。
	if accepted := dial(8); accepted != 8 {
		t.Fatal(accepted)
	}
	if accepted := dial(8); accepted != 0 {
		t.Fatal(accepted)
	}
	b.server.arrivals.trim(0)
	if accepted := dial(1); accepted != 1 {
		t.Fatal("a new minute should start from zero")
	}
}

// 前面有反向代理时，看它写的地址来数。
func TestSourcesBehindAProxy(t *testing.T) {
	b := startRelay(t, func(c *config) { c.perAddress, c.trustProxy = 2, true })
	dial := func(from string) *http.Response {
		ws, response, err := websocket.DefaultDialer.Dial("ws://"+b.host+"/v1/control", http.Header{"X-Forwarded-For": {from}})
		if err == nil {
			t.Cleanup(func() { ws.Close() })
		}
		return response
	}
	dial("203.0.113.7")
	dial("203.0.113.7")
	if response := dial("203.0.113.7"); response.StatusCode != http.StatusTooManyRequests {
		t.Fatal(response.Status)
	}
	if response := dial("203.0.113.8"); response.StatusCode != http.StatusSwitchingProtocols {
		t.Fatal(response.Status)
	}
}

func TestPlainRequestsDoNotHoldAPlace(t *testing.T) {
	b := startRelay(t, nil)
	response, err := http.Get("http://" + b.host + "/healthz")
	if err != nil || !response.Close {
		t.Fatal("the connection should end with the answer", err)
	}
	if text, _ := io.ReadAll(response.Body); string(text) != "ok\n" {
		t.Fatal(string(text))
	}
	eventually(t, "still connected", func() bool { return b.server.conns.Load() == 0 })
}

// 一直用朋友的卡，后来自己买了一张：没说是续费，就各是各的。
func TestAnotherPassIsNotMergedUnlessAsked(t *testing.T) {
	now := time.Now().Truncate(time.Second)
	friends, mine, third := newCode(), newCode(), newCode()
	s := openShop(t, codeEntry{Name: "a", Hash: hashCode(friends), Days: 365}, codeEntry{Name: "b", Hash: hashCode(mine), Days: 365}, codeEntry{Name: "c", Hash: hashCode(third), Days: 365})
	s.redeem(friends, "", false, now)
	now = after(now, 100)
	if term, refusal := s.redeem(mine, friends, false, now); refusal != "" || term.Until != now.Unix()+365*daySeconds {
		t.Fatal(term, refusal)
	}
	s.expect(friends, now, 265, "")
	if account, _, _ := s.find(friends, "", now); account.name != "a" {
		t.Fatal(account.name)
	}
	// 已经在用的不能拿来续另一张，也不能续它自己。
	for _, previous := range []string{friends, mine} {
		if _, refusal := s.redeem(mine, previous, true, now); refusal != "used" {
			t.Fatal(refusal)
		}
	}
	s.expect(friends, now, 265, "")
	// 说了是续费才接上，旧的那张照样能用。
	if term, refusal := s.redeem(third, friends, true, now); refusal != "" || term.Until != now.Unix()+630*daySeconds {
		t.Fatal(term, refusal)
	}
	if account, _, _ := s.find(friends, "", now); account.name != "c" {
		t.Fatal(account.name)
	}
}

// 续费和退款都不会让一张卡多出几个位置：还连在原来那一份上的，要重新登录。
func TestChangingPassesDoesNotDoubleTheSeats(t *testing.T) {
	first, second := newCode(), newCode()
	key := strings.Repeat("k", minAdminKey)
	b := listed(t, func(c *config) { c.devices, c.adminKey = 2, key }, codeEntry{Name: "first", Hash: hashCode(first), Days: 365}, codeEntry{Name: "second", Hash: hashCode(second), Days: 365})
	fill := func(code string) (devices []*client) {
		t.Helper()
		for range 2 {
			device := b.login(code, b.host, newTag(), newKey())
			device.expect("ready")
			devices = append(devices, device)
		}
		for _, other := range []string{first, second} {
			if m := b.login(other, b.host, newTag(), newKey()).expect("denied"); m.Reason != "devices" {
				t.Fatalf("%+v", m)
			}
		}
		return devices
	}
	b.ask(message{Type: "redeem", Access: first})
	device := b.login(first, b.host, newTag(), newKey())
	device.expect("ready")
	if m := b.ask(message{Type: "redeem", Access: second, Previous: first, Renews: true}); m.Type != "redeemed" {
		t.Fatalf("%+v", m)
	}
	if m := device.expect("denied"); m.Reason != "moved" {
		t.Fatalf("%+v", m)
	}
	device.ws.Close()
	devices := fill(first)
	// 退掉后买的，回到先买的那一份。
	request, _ := http.NewRequest("POST", "http://"+b.host+"/v1/admin/codes/disable", strings.NewReader(`{"codes":["`+second+`"]}`))
	request.Header.Set("Authorization", "Bearer "+key)
	if response, err := http.DefaultClient.Do(request); err != nil || response.StatusCode != 200 {
		t.Fatal(response, err)
	}
	for _, device := range devices {
		if m := device.expect("denied"); m.Reason != "moved" {
			t.Fatalf("%+v", m)
		}
	}
	fill(second)
}

// 拿着连接码的人一直来敲门，主人自己的电脑照样连得上。
func TestKnockingAgainAndAgain(t *testing.T) {
	b := startRelay(t, func(c *config) { c.pairWait = time.Second })
	key := newKey()
	host, _ := b.join(newTag(), key)
	other, _ := b.join(newTag(), key)
	id := newTag()
	host.ws.WriteJSON(message{Type: "invite", ID: id})
	host.expect("invited")
	knock := func() (accepted int) {
		for range 10 {
			if b.ask(message{Type: "meet", ID: id}).Token != "" {
				accepted++
			}
		}
		return accepted
	}
	if accepted := knock(); accepted != guestsPerInvite {
		t.Fatal(accepted)
	}
	for range pendingPerAccount {
		other.ws.WriteJSON(message{Type: "open", ID: "1", Device: host.tag, Kind: "main"})
		other.expect("session")
	}
	// 走了又来，也有个头。
	eventually(t, "the places were not returned", func() bool { return b.server.controlOf(host.tag).guests.Load() == 0 })
	if accepted := knock(); accepted != knocks-guestsPerInvite {
		t.Fatal(accepted)
	}
}

func (s *server) controlOf(tag string) *control {
	s.mu.Lock()
	defer s.mu.Unlock()
	for control := range s.controls {
		if control.devices[0] == tag {
			return control
		}
	}
	return nil
}

// 店铺的钥匙和用户的准入码分开算猜错的次数，也可以只让店铺的地址看到这个接口。
func TestShopInterfaceStandsApart(t *testing.T) {
	key := strings.Repeat("k", minAdminKey)
	call := func(b *bench) int {
		request, _ := http.NewRequest("POST", "http://"+b.host+"/v1/admin/codes", strings.NewReader(`{"name":"x","count":1}`))
		request.Header.Set("Authorization", "Bearer "+key)
		response, err := http.DefaultClient.Do(request)
		if err != nil {
			t.Fatal(err)
		}
		return response.StatusCode
	}
	b := listed(t, func(c *config) { c.adminKey = key })
	for range maxFailures {
		b.login("wrong-code-000", b.host, newTag(), newKey()).expect("denied")
	}
	if status := call(b); status != 200 {
		t.Fatal(status)
	}
	for text, want := range map[string]int{"": 200, "203.0.113.7": 404, "203.0.113.0/24, 127.0.0.0/8": 200, "127.0.0.1": 200} {
		b := listed(t, func(c *config) { c.adminKey, c.adminFrom = key, must(parsePrefixes(text)) })
		if status := call(b); status != want {
			t.Fatal(text, status)
		}
	}
	if _, err := parsePrefixes("example.com"); err == nil {
		t.Fatal("a host name is not an address")
	}
}

func must(prefixes []netip.Prefix, err error) []netip.Prefix {
	if err != nil {
		panic(err)
	}
	return prefixes
}

// 硬盘写得慢的时候，已经开通的人照样马上登录；存不进去的试用不算数。
func TestSlowDiskDoesNotHoldUpSignIn(t *testing.T) {
	now := time.Now()
	code := newCode()
	s := openShop(t, codeEntry{Name: "a", Hash: hashCode(code), Days: 30})
	if _, refusal := s.redeem(code, "", false, now); refusal != "" {
		t.Fatal(refusal)
	}
	s.saving.Lock()
	var isWaiting atomic.Bool
	isWaiting.Store(true)
	done := make(chan string)
	go func() {
		_, _, refusal := s.trial("203.0.113.7", now)
		isWaiting.Store(false)
		done <- refusal
	}()
	eventually(t, "the trial was not registered", func() bool {
		s.mu.Lock()
		defer s.mu.Unlock()
		return s.trialSources["203.0.113.7"].count == 1
	})
	signedIn := make(chan struct{})
	go func() {
		s.find(code, "", now)
		close(signedIn)
	}()
	select {
	case <-signedIn:
	case <-time.After(2 * time.Second):
		t.Fatal("signing in waited for the disk")
	}
	if !isWaiting.Load() {
		t.Fatal("the trial was given out before it was saved")
	}
	s.saving.Unlock()
	if refusal := <-done; refusal != "" {
		t.Fatal(refusal)
	}

	before := len(s.plans)
	s.config.usageFile = filepath.Join(t.TempDir(), "missing", "usage.json")
	if _, _, refusal := s.trial("203.0.113.8", now); refusal != "busy" || len(s.plans) != before || s.trialSources["203.0.113.8"].count != 0 {
		t.Fatal(refusal, len(s.plans), s.trialSources)
	}
}
