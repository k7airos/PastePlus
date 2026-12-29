package main

import (
	"bytes"
	"context"
	"crypto/ed25519"
	"crypto/rand"
	"encoding/hex"
	"io"
	"net"
	"net/http"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"

	"github.com/gorilla/websocket"
)

type bench struct {
	t      *testing.T
	server *server
	host   string
}

func startRelay(t *testing.T, change func(*config)) *bench {
	t.Helper()
	c := &config{
		code: "test-code-0001", devices: 8, dailyMB: 0, rateKBps: 0, autoMB: 10, transferMB: 100, perAddress: 1000, memory: 256 << 20,
		pairWait: 2 * time.Second, controlIdle: 5 * time.Second, sessionIdle: 5 * time.Second, writeWait: 5 * time.Second,
	}
	if change != nil {
		change(c)
	}
	s, err := newServer(c)
	if err != nil {
		t.Fatal(err)
	}
	inner, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		t.Fatal(err)
	}
	web := newWebServer(s)
	go web.Serve(boundedListener{inner, s})
	t.Cleanup(func() { s.shutDown(); web.Close() })
	return &bench{t, s, inner.Addr().String()}
}

type client struct {
	b   *bench
	ws  *websocket.Conn
	tag string
}

func newTag() string {
	raw := make([]byte, 16)
	rand.Read(raw)
	return hex.EncodeToString(raw)
}

func (b *bench) login(code, host, tag string, keys ...ed25519.PrivateKey) *client {
	b.t.Helper()
	ws, _, err := websocket.DefaultDialer.Dial("ws://"+b.host+"/v1/control", nil)
	if err != nil {
		b.t.Fatal(err)
	}
	b.t.Cleanup(func() { ws.Close() })
	c := &client{b, ws, tag}
	nonce, _ := hex.DecodeString(c.expect("challenge").Nonce)
	login := message{Type: "auth", V: 1, Host: host, Access: code}
	for _, key := range keys {
		login.Spaces = append(login.Spaces, spaceClaim{
			Key: hex.EncodeToString(key.Public().(ed25519.PublicKey)), Device: tag, Signature: hex.EncodeToString(ed25519.Sign(key, signedText(hostName(host), nonce, tag))),
		})
	}
	ws.WriteJSON(login)
	return c
}

func (b *bench) join(tag string, keys ...ed25519.PrivateKey) (*client, message) {
	b.t.Helper()
	c := b.login("test-code-0001", b.host, tag, keys...)
	return c, c.expect("ready")
}

func (c *client) expect(kind string) message {
	c.b.t.Helper()
	c.ws.SetReadDeadline(time.Now().Add(5 * time.Second))
	for {
		var m message
		if err := c.ws.ReadJSON(&m); err != nil {
			c.b.t.Fatalf("waiting for %s: %v", kind, err)
		}
		if m.Type == kind {
			return m
		}
		if m.Type != "join" && m.Type != "leave" && m.Type != "pong" {
			c.b.t.Fatalf("expected %s, got %+v", kind, m)
		}
	}
}

func (b *bench) enter(token string) (*websocket.Conn, int) {
	ws, response, err := websocket.DefaultDialer.Dial("ws://"+b.host+"/v1/session", http.Header{"Authorization": {"Bearer " + token}})
	if err != nil {
		if response == nil {
			return nil, 0
		}
		return nil, response.StatusCode
	}
	b.t.Cleanup(func() { ws.Close() })
	return ws, 101
}

// connect 接通两台设备，返回两端。
func (b *bench) connect(from, to *client, kind string) (*websocket.Conn, *websocket.Conn) {
	b.t.Helper()
	from.ws.WriteJSON(message{Type: "open", ID: "1", Device: to.tag, Kind: kind})
	mine, theirs := from.expect("session").Token, to.expect("incoming")
	if theirs.Device != from.tag || theirs.Kind != kind {
		b.t.Fatalf("wrong caller: %+v", theirs)
	}
	other := make(chan *websocket.Conn)
	go func() { ws, _ := b.enter(theirs.Token); other <- ws }()
	left, _ := b.enter(mine)
	right := <-other
	if left == nil || right == nil {
		b.t.Fatal("not connected")
	}
	return left, right
}

func newKey() ed25519.PrivateKey { _, key, _ := ed25519.GenerateKey(rand.Reader); return key }

func pair(t *testing.T, kind string, change func(*config)) (*bench, *websocket.Conn, *websocket.Conn) {
	b := startRelay(t, change)
	key := newKey()
	one, _ := b.join(newTag(), key)
	two, _ := b.join(newTag(), key)
	left, right := b.connect(one, two, kind)
	return b, left, right
}

func eventually(t *testing.T, what string, check func() bool) {
	t.Helper()
	for end := time.Now().Add(5 * time.Second); time.Now().Before(end); time.Sleep(10 * time.Millisecond) {
		if check() {
			return
		}
	}
	t.Fatal(what)
}

func readAll(ws *websocket.Conn, count int) ([]byte, error) {
	var out []byte
	ws.SetReadDeadline(time.Now().Add(20 * time.Second))
	for len(out) < count {
		_, part, err := ws.ReadMessage()
		if err != nil {
			return out, err
		}
		out = append(out, part...)
	}
	return out, nil
}

func TestBytesArriveUnchangedBothWays(t *testing.T) {
	_, left, right := pair(t, "bulk", nil)
	for _, size := range []int{1, 17, copyBuffer, copyBuffer + 1, 300_000, 1_500_000} {
		sent := make([]byte, size)
		rand.Read(sent)
		for _, way := range [][2]*websocket.Conn{{left, right}, {right, left}} {
			written := make(chan error)
			go func() { written <- way[0].WriteMessage(websocket.BinaryMessage, sent) }()
			if got, err := readAll(way[1], size); err != nil || !bytes.Equal(got, sent) {
				t.Fatalf("size %d: got %d bytes, %v", size, len(got), err)
			}
			if err := <-written; err != nil {
				t.Fatal(err)
			}
		}
	}
}

func TestPresence(t *testing.T) {
	b := startRelay(t, nil)
	key, old, stranger := newKey(), newKey(), newKey()
	one, ready := b.join(newTag(), key, old)
	if len(ready.Present) != 0 || ready.Limits.Transfer != 100<<20 {
		t.Fatalf("%+v", ready)
	}
	// 还拿着旧钥匙的设备，只在旧空间里见得到。
	two, ready := b.join(newTag(), old)
	if len(ready.Present) != 1 || ready.Present[0] != (present{0, one.tag}) {
		t.Fatalf("%+v", ready)
	}
	if m := one.expect0("join"); m.Space != 1 || m.Device != two.tag {
		t.Fatalf("%+v", m)
	}
	// 别的空间互相看不见，也连不上。
	other, ready := b.join(newTag(), stranger)
	if len(ready.Present) != 0 {
		t.Fatalf("%+v", ready)
	}
	other.ws.WriteJSON(message{Type: "open", ID: "x", Device: one.tag, Kind: "main"})
	if m := other.expect("refused"); m.Reason != "offline" || m.ID != "x" {
		t.Fatalf("%+v", m)
	}
	two.ws.Close()
	if m := one.expect0("leave"); m.Space != 1 || m.Device != two.tag {
		t.Fatalf("%+v", m)
	}
}

// expect0 不跳过上线和下线的消息。
func (c *client) expect0(kind string) message {
	c.b.t.Helper()
	c.ws.SetReadDeadline(time.Now().Add(5 * time.Second))
	var m message
	if err := c.ws.ReadJSON(&m); err != nil || m.Type != kind {
		c.b.t.Fatalf("expected %s, got %+v %v", kind, m, err)
	}
	return m
}

func TestSignIn(t *testing.T) {
	b := startRelay(t, func(c *config) { c.host = "relay.example.com"; c.devices = 2 })
	key := newKey()
	if m := b.login("wrong-code-000", "relay.example.com", newTag(), key).expect("denied"); m.Reason != "access" {
		t.Fatal(m)
	}
	// 别的中继骗到的签名，写的是它自己的名字。
	if m := b.login("test-code-0001", "evil.example.com", newTag(), key).expect("denied"); m.Reason != "signature" {
		t.Fatal(m)
	}
	// 大小写、短横线、空格都不计较。
	first := newTag()
	one := b.login("TESTCODE 0001", "relay.example.com", first, key)
	one.expect("ready")
	b.login("test-code-0001", "relay.example.com", newTag(), key).expect("ready")
	if m := b.login("test-code-0001", "relay.example.com", newTag(), key).expect("denied"); m.Reason != "devices" || m.Quota.Devices != 2 || m.Quota.DeviceLimit != 2 {
		t.Fatalf("%+v", m)
	}
	// 名额满了，同一台设备重连仍然进得来，旧的那条让位。
	b.login("test-code-0001", "relay.example.com", first, key).expect("ready")
	if m := one.expect("denied"); m.Reason != "replaced" {
		t.Fatal(m)
	}
}

// 一个码分给两个人用：各看各的，但都看得到一共几台在线。
func TestEveryoneOnACodeSeesHowManyAreOnline(t *testing.T) {
	b := startRelay(t, func(c *config) { c.devices = 4 })
	mine, friends := newKey(), newKey()
	one, ready := b.join(newTag(), mine)
	if ready.Quota.Devices != 1 || ready.Quota.DeviceLimit != 4 {
		t.Fatalf("%+v", ready.Quota)
	}
	b.join(newTag(), friends)
	two, _ := b.join(newTag(), mine)
	one.expect0("join")
	one.ws.WriteJSON(message{Type: "ping"})
	if m := one.expect0("pong"); m.Quota == nil || m.Quota.Devices != 3 {
		t.Fatalf("%+v", m.Quota)
	}
	// 听到下线马上就问，数目已经是新的。
	two.ws.Close()
	one.expect0("leave")
	one.ws.WriteJSON(message{Type: "ping"})
	if m := one.expect0("pong"); m.Quota == nil || m.Quota.Devices != 2 {
		t.Fatalf("%+v", m.Quota)
	}
}

func TestManyWrongCodesAreBlocked(t *testing.T) {
	b := startRelay(t, nil)
	for range maxFailures {
		b.login("wrong-code-000", b.host, newTag(), newKey()).expect("denied")
	}
	_, response, err := websocket.DefaultDialer.Dial("ws://"+b.host+"/v1/control", nil)
	if err == nil || response.StatusCode != http.StatusTooManyRequests {
		t.Fatal("still allowed")
	}
}

func TestTokensWorkOnceAndExpire(t *testing.T) {
	b := startRelay(t, func(c *config) { c.pairWait = 300 * time.Millisecond })
	key := newKey()
	one, _ := b.join(newTag(), key)
	two, _ := b.join(newTag(), key)
	one.ws.WriteJSON(message{Type: "open", ID: "1", Device: two.tag, Kind: "main"})
	token := one.expect("session").Token
	// 另一台一直不来。
	if _, status := b.enter(token); status != http.StatusGatewayTimeout {
		t.Fatal(status)
	}
	if _, status := b.enter(token); status != http.StatusNotFound {
		t.Fatal(status)
	}
	if _, status := b.enter(two.expect("incoming").Token); status != http.StatusNotFound {
		t.Fatal(status)
	}
	b.expectIdle()
}

// expectIdle 所有名额都要还回来，否则用久了谁都连不上。
func (b *bench) expectIdle() {
	b.t.Helper()
	eventually(b.t, "slots were not returned", func() bool {
		b.server.accounts.mu.Lock()
		defer b.server.accounts.mu.Unlock()
		for _, account := range b.server.accounts.byName {
			account.mu.Lock()
			isBusy := account.mains != 0 || account.bulks != 0 || account.pending != 0
			account.mu.Unlock()
			if isBusy {
				return false
			}
		}
		b.server.mu.Lock()
		defer b.server.mu.Unlock()
		return b.server.bulks.Load() == 0 && len(b.server.sessions) == 0 && len(b.server.pending) == 0
	})
}

func TestSlotsAreReturned(t *testing.T) {
	b, left, right := pair(t, "bulk", nil)
	left.Close()
	if _, err := readAll(right, 1); err == nil {
		t.Fatal("the other side should be closed too")
	}
	b.expectIdle()
	eventually(t, "address slots were not returned", func() bool {
		b.server.perAddr.mu.Lock()
		defer b.server.perAddr.mu.Unlock()
		// 只剩两条控制连接。
		return b.server.perAddr.m["127.0.0.1"] == 2 && b.server.conns.Load() == 2
	})
}

// 最要紧的一条：一直发、对方一直不收，中继手里也只有一点点，发送方会被堵住。
func TestSlowReceiverStopsTheSender(t *testing.T) {
	b, left, _ := pair(t, "bulk", nil)
	block := make([]byte, 256<<10)
	sent := 0
	left.SetWriteDeadline(time.Now().Add(1500 * time.Millisecond))
	for left.WriteMessage(websocket.BinaryMessage, block) == nil {
		if sent += len(block); sent > 64<<20 {
			t.Fatal("the sender was never held back")
		}
	}
	if held := b.server.forwarded.Load(); held > 8<<20 {
		t.Fatalf("took in %d MB without anyone reading", held>>20)
	}
}

func TestQuotaStopsLargeContentButNotText(t *testing.T) {
	b, left, right := pair(t, "bulk", func(c *config) { c.dailyMB = 1 })
	go func() {
		for left.WriteMessage(websocket.BinaryMessage, make([]byte, 256<<10)) == nil {
		}
	}()
	_, err := readAll(right, 8<<20)
	if closed, ok := err.(*websocket.CloseError); !ok || closed.Text != "quota" {
		t.Fatal(err)
	}
	key := newKey()
	one, _ := b.join(newTag(), key)
	two, _ := b.join(newTag(), key)
	one.ws.WriteJSON(message{Type: "open", ID: "1", Device: two.tag, Kind: "bulk"})
	if m := one.expect("refused"); m.Reason != "quota" {
		t.Fatal(m)
	}
	left, right = b.connect(one, two, "main")
	left.WriteMessage(websocket.BinaryMessage, []byte("text"))
	if got, _ := readAll(right, 4); string(got) != "text" {
		t.Fatal("text should still get through")
	}
}

func TestSpeedLimits(t *testing.T) {
	_, left, right := pair(t, "bulk", func(c *config) { c.rateKBps = 1024 })
	start := time.Now()
	go left.WriteMessage(websocket.BinaryMessage, make([]byte, 2<<20))
	if _, err := readAll(right, 2<<20); err != nil {
		t.Fatal(err)
	}
	if took := time.Since(start); took < 1500*time.Millisecond || took > 4*time.Second {
		t.Fatalf("2 MB at 1 MB/s took %v", took)
	}
	// 平时连接不能拿来搬文件。
	_, left, right = pair(t, "main", nil)
	go left.WriteMessage(websocket.BinaryMessage, make([]byte, mainBurst+mainRate))
	start = time.Now()
	if _, err := readAll(right, mainBurst+mainRate); err != nil {
		t.Fatal(err)
	}
	if took := time.Since(start); took < 800*time.Millisecond {
		t.Fatalf("main connection is too fast: %v", took)
	}
}

func TestMemoryPressure(t *testing.T) {
	b, _, right := pair(t, "bulk", nil)
	key := newKey()
	one, _ := b.join(newTag(), key)
	two, _ := b.join(newTag(), key)
	used := b.server.guard.limit * 75 / 100
	b.server.guard.usage = func() int64 { return used }
	b.server.guard.check()
	one.ws.WriteJSON(message{Type: "open", ID: "1", Device: two.tag, Kind: "bulk"})
	if m := one.expect("refused"); m.Reason != "busy" {
		t.Fatal(m)
	}
	b.connect(one, two, "main")
	used = b.server.guard.limit * 95 / 100
	if b.server.guard.check() != shedding {
		t.Fatal("should shed")
	}
	b.server.shed()
	if _, err := readAll(right, 1); !websocket.IsCloseError(err, closeBusy) {
		t.Fatal(err)
	}
	if ws, _, err := websocket.DefaultDialer.Dial("ws://"+b.host+"/v1/control", nil); err == nil {
		ws.Close()
		t.Fatal("new connections should be refused")
	}
}

func TestLimitsOnLargeTransfers(t *testing.T) {
	b := startRelay(t, nil)
	key := newKey()
	one, _ := b.join(newTag(), key)
	two, _ := b.join(newTag(), key)
	for range bulksPerAccount {
		b.connect(one, two, "bulk")
	}
	one.ws.WriteJSON(message{Type: "open", ID: "1", Device: two.tag, Kind: "bulk"})
	if m := one.expect("refused"); m.Reason != "busy" {
		t.Fatal(m)
	}
}

func TestAccessList(t *testing.T) {
	path := filepath.Join(t.TempDir(), "codes.json")
	usagePath := filepath.Join(t.TempDir(), "usage.json")
	code, small := newCode(), int64(1)
	entry := codeEntry{Name: "beta-001", Hash: hashCode(code), DailyMB: &small}
	if err := writeFile(path, codeFile{[]codeEntry{entry}}); err != nil {
		t.Fatal(err)
	}
	b := startRelay(t, func(c *config) { c.code, c.codesFile, c.usageFile = "", path, usagePath })
	key := newKey()
	one := b.login(code, b.host, newTag(), key)
	one.expect("ready")
	account, _, _ := b.server.accounts.find(code, "", time.Now())
	account.charge(2 << 20)
	if account.spent(false) != "quota" || account.spent(true) != "" {
		t.Fatal("quota from the list is not used")
	}
	// 重启不会把用掉的额度还回来。
	b.server.accounts.settle(time.Now())
	again, err := newAccounts(b.server.config, newMeter(0, 1, time.Now()))
	if err != nil {
		t.Fatal(err)
	}
	if found, _, _ := again.find(code, "", time.Now()); found.spent(false) != "quota" {
		t.Fatal("usage was lost")
	}
	again.settle(time.Now().AddDate(0, 0, 1))
	if found, _, _ := again.find(code, "", time.Now()); found.spent(false) != "" {
		t.Fatal("a new day should start from zero")
	}
	// 改坏了就继续用原来的。
	os.WriteFile(path, []byte("{oops"), 0o644)
	os.Chtimes(path, time.Now(), time.Now().Add(time.Minute))
	if b.server.accounts.reload() == nil || account.refused() != "" {
		t.Fatal("a broken list should change nothing")
	}
	// 停用后立刻断开。
	entry.Disabled = true
	writeFile(path, codeFile{[]codeEntry{entry}})
	os.Chtimes(path, time.Now(), time.Now().Add(2*time.Minute))
	if err := b.server.accounts.reload(); err != nil {
		t.Fatal(err)
	}
	b.server.expel()
	if m := one.expect("denied"); m.Reason != "access" {
		t.Fatal(m)
	}
	if m := b.login(code, b.host, newTag(), key).expect("denied"); m.Reason != "access" {
		t.Fatal(m)
	}
}

func TestSourceKey(t *testing.T) {
	for text, want := range map[string]string{
		"203.0.113.7:5555": "203.0.113.7", "[::ffff:203.0.113.7]:1": "203.0.113.7",
		"[2001:db8:1:2ff::9]:1": "2001:db8:1:200::/56", "nonsense": "unknown",
	} {
		if got := sourceKey(text); got != want {
			t.Errorf("%s: %s", text, got)
		}
	}
	s := &server{config: &config{trustProxy: true}}
	r := &http.Request{RemoteAddr: "127.0.0.1:1", Header: http.Header{"X-Forwarded-For": {"1.1.1.1, 203.0.113.7"}}}
	if got := sourceKey(s.origin(r)); got != "203.0.113.7" {
		t.Error(got)
	}
}

func TestShutDownClosesEveryone(t *testing.T) {
	b, left, _ := pair(t, "main", nil)
	ctx, cancel := context.WithCancel(context.Background())
	cancel()
	b.server.run(ctx)
	if _, err := readAll(left, 1); err == nil || strings.Contains(err.Error(), "timeout") || err == io.EOF {
		t.Fatal(err)
	}
	b.expectIdle()
}

// 说完最后一句马上断开，另一边即使还在发，也要收得到这一句。
func TestLastWordsArrive(t *testing.T) {
	b, _, _ := pair(t, "main", nil)
	key, one, two := newKey(), newTag(), newTag()
	from, _ := b.join(one, key)
	to, _ := b.join(two, key)
	for range 40 {
		left, right := b.connect(from, to, "main")
		stopped := make(chan struct{})
		go func() {
			defer close(stopped)
			for left.WriteMessage(websocket.BinaryMessage, make([]byte, 1000)) == nil {
				time.Sleep(50 * time.Microsecond)
			}
		}()
		time.Sleep(time.Millisecond)
		right.WriteMessage(websocket.BinaryMessage, []byte("bye"))
		right.Close()
		if got, err := readAll(left, 3); err != nil || string(got) != "bye" {
			t.Fatalf("last words lost: %q %v", got, err)
		}
		left.Close()
		<-stopped
	}
}

// 一边走了以后，另一边不能趁着收尾的那一小会儿不限速地灌。
func TestLeavingDoesNotOpenTheGate(t *testing.T) {
	b, left, right := pair(t, "bulk", nil)
	right.Close()
	sent := 0
	for left.WriteMessage(websocket.BinaryMessage, make([]byte, 64<<10)) == nil {
		sent += 64 << 10
	}
	// 收下来扔掉的那些，加上两头的系统缓冲。
	if sent > 8<<20 {
		t.Fatalf("%d MB went through after the other side left", sent>>20)
	}
	b.server.accounts.mu.Lock()
	defer b.server.accounts.mu.Unlock()
	for _, account := range b.server.accounts.byName {
		if account.quota().Day == 0 {
			t.Fatal("traffic was not counted")
		}
	}
}

func TestMonthlyShare(t *testing.T) {
	path := filepath.Join(t.TempDir(), "usage.json")
	today := time.Now()
	c := &config{code: "test-code-0001", devices: 8, monthlyMB: 3, usageFile: path}
	a, _ := newAccounts(c, newMeter(0, 1, today))
	account, _, _ := a.find(c.code, "", time.Now())
	account.charge(2 << 20)
	// 换了一天，用掉的还算在这个月里；换了一个月，从头开始。
	first := time.Date(today.Year(), today.Month(), 1, 12, 0, 0, 0, time.Local)
	a.day = first.Format(time.DateOnly)
	a.settle(first.AddDate(0, 0, 1))
	account, _, _ = a.find(c.code, "", time.Now())
	account.charge(1 << 20)
	if account.spent(false) != "month" || account.quota().Month != 3<<20 || account.quota().Day != 1<<20 {
		t.Fatal(account.spent(false), *account.quota())
	}
	a.settle(first.AddDate(0, 1, 0))
	account, _, _ = a.find(c.code, "", time.Now())
	if account.spent(false) != "" || account.quota().Month != 0 {
		t.Fatal("a new month should start from zero", *account.quota())
	}
	if a.months[first.Format("2006-01")]["shared"] != 3<<20 {
		t.Fatal(a.months)
	}
}

func TestMeterFollowsTheBillingDay(t *testing.T) {
	day := func(month time.Month, day int) time.Time { return time.Date(2027, month, day, 1, 0, 0, 0, time.Local) }
	m := newMeter(1000, 15, day(3, 14))
	if m.since != "2027-02-15" {
		t.Fatal(m.since)
	}
	m.bytes.Store(960)
	if !m.isLow() || m.isEmpty() {
		t.Fatal("the last 5% is kept for text")
	}
	m.roll(day(3, 14))
	if m.bytes.Load() != 960 {
		t.Fatal("same period")
	}
	m.roll(day(3, 15))
	if m.bytes.Load() != 0 || m.since != "2027-03-15" {
		t.Fatal("new period")
	}
}

func TestMeterCountsPacketHeaders(t *testing.T) {
	m := newMeter(0, 1, time.Now())
	m.add(0)
	m.add(-1)
	m.add(40)
	if m.bytes.Load() != 40+2*66 {
		t.Fatal("a small message costs a packet and its acknowledgement", m.bytes.Load())
	}
	before := m.bytes.Load()
	m.add(1 << 20)
	if extra := m.bytes.Load() - before - 1<<20; extra < 1<<20*4/100 || extra > 1<<20*8/100 {
		t.Fatal("large content has a few percent of overhead", extra)
	}
}

// 整台服务器的流量用完时，先停大内容，再断开所有人，并且重启也不会忘。
func TestServerMonthlyTraffic(t *testing.T) {
	path := filepath.Join(t.TempDir(), "usage.json")
	b := startRelay(t, func(c *config) { c.serverMonthlyGB, c.serverMonthlyDay, c.usageFile = 1, 1, path })
	key := newKey()
	one, _ := b.join(newTag(), key)
	two, _ := b.join(newTag(), key)
	left, right := b.connect(one, two, "bulk")
	before := b.server.meter.bytes.Load()
	left.WriteMessage(websocket.BinaryMessage, make([]byte, 1<<20))
	readAll(right, 1<<20)
	if counted := b.server.meter.bytes.Load() - before; counted < 2<<20 || counted > (2<<20)*115/100 {
		t.Fatalf("in and out should both count: %d", counted)
	}
	b.server.meter.bytes.Store(960_000_000)
	left.WriteMessage(websocket.BinaryMessage, make([]byte, 1<<20))
	if _, err := readAll(right, 2<<20); err == nil {
		t.Fatal("large content should stop")
	}
	one.ws.WriteJSON(message{Type: "open", ID: "1", Device: two.tag, Kind: "bulk"})
	if m := one.expect("refused"); m.Reason != "closed" {
		t.Fatal(m)
	}
	left, right = b.connect(one, two, "main")
	left.WriteMessage(websocket.BinaryMessage, []byte("text"))
	if got, _ := readAll(right, 4); string(got) != "text" {
		t.Fatal("text should still get through")
	}
	b.server.meter.bytes.Store(1_000_000_000)
	b.server.expel()
	if m := one.expect("denied"); m.Reason != "closed" {
		t.Fatal(m)
	}
	b.server.accounts.settle(time.Now())
	again := newMeter(1_000_000_000, 1, time.Now())
	newAccounts(b.server.config, again)
	if !again.isEmpty() {
		t.Fatal("a restart forgot the traffic")
	}
}

// 哪一头慢，两边都要知道，而且说的是同一头。
func TestSlowSideIsNamed(t *testing.T) {
	for _, slow := range []string{"sender", "receiver", "limit"} {
		t.Run(slow, func(t *testing.T) {
			t.Parallel()
			b := startRelay(t, func(c *config) {
				c.controlIdle = 20 * time.Second
				if slow == "limit" {
					c.rateKBps = 200
				}
			})
			key := newKey()
			one, _ := b.join(newTag(), key)
			two, _ := b.join(newTag(), key)
			left, right := b.connect(one, two, "bulk")
			stop := time.Now().Add(8 * time.Second)
			go func() {
				for time.Now().Before(stop) && left.WriteMessage(websocket.BinaryMessage, make([]byte, 32<<10)) == nil {
					if slow == "sender" {
						time.Sleep(200 * time.Millisecond)
					}
				}
			}()
			go func() {
				for time.Now().Before(stop) {
					if _, _, err := right.ReadMessage(); err != nil {
						return
					}
					if slow == "receiver" {
						time.Sleep(100 * time.Millisecond)
					}
				}
			}()
			// 收的一方一直在回话，量很小，不能因此说它慢。
			go func() {
				for time.Now().Before(stop) && right.WriteMessage(websocket.BinaryMessage, make([]byte, 64)) == nil {
					time.Sleep(100 * time.Millisecond)
				}
			}()
			go func() {
				for {
					if _, _, err := left.ReadMessage(); err != nil {
						return
					}
				}
			}()
			first, second := one.expect("pace"), two.expect("pace")
			want := map[string][2]string{"sender": {"self", "peer"}, "receiver": {"peer", "self"}, "limit": {"limit", "limit"}}[slow]
			if *first.Slow != want[0] || *second.Slow != want[1] || first.Device != two.tag || second.Device != one.tag {
				t.Fatal(*first.Slow, *second.Slow)
			}
			// 还慢着就一直说，设备才知道没有过时。
			if again := one.expect("pace"); *again.Slow != want[0] {
				t.Fatal(*again.Slow)
			}
		})
	}
}
