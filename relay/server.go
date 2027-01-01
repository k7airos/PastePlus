package main

import (
	"context"
	"crypto/ed25519"
	"crypto/rand"
	"crypto/sha256"
	"encoding/hex"
	"log"
	mathrand "math/rand/v2"
	"net"
	"net/http"
	"net/netip"
	"strings"
	"sync"
	"sync/atomic"
	"time"

	"github.com/gorilla/websocket"
)

type config struct {
	// 客户端填的地址里的主机名。登录签名里带着它，别的中继骗到的签名拿来这里用不了。
	host string
	// 三选一：名单、一个共用的准入码，或完全开放。
	codesFile string
	// 店铺用它生成和停用准入码，空的就没有这个接口。
	adminKey string
	// 这个接口只给哪些地址用，空的不限。
	adminFrom []netip.Prefix
	code      string
	open      bool
	// 飞书群机器人的地址，不对劲时发一条过去。空的只写日志。
	alertWebhook string

	usageFile  string
	trustProxy bool

	dailyMB, monthlyMB, rateKBps, devices int64
	// 免费试用几天，0 表示不提供；一天最多开多少份，同时最多有多少份在用。
	trialDays, trialsPerDay, trialsMax int64
	// 给这台中继起的名字，设备上会显示。
	name string
	// 整台服务器一个计费周期的流量，进出都算。
	serverMonthlyGB, serverMonthlyDay int64
	// 告诉客户端的上限：多大以内自动传，最大能传多大。中继看不懂内容，执行靠客户端，兜底靠每日额度。
	autoMB, transferMB int64
	bandwidthMbps      int64
	perAddress         int
	memory             int64

	// 测试时缩短。
	pairWait, controlIdle, sessionIdle, writeWait time.Duration
}

func (c *config) defaults() accountLimits {
	return accountLimits{daily: c.dailyMB << 20, monthly: c.monthlyMB << 20, rate: c.rateKBps << 10, devices: int(c.devices)}
}

const (
	protocolVersion = 1
	// 登录时一次最多报几个空间：现在的一把钥匙，加上 16 把还没过期的旧钥匙。
	maxSpaces = 17
	// 控制消息都很短，最长的是登录。登录以后的更短。
	maxControl = 8 << 10
	maxRequest = 1 << 10
	// 一条数据消息的长度上限。只是限制一帧的声明长度，中继从不把整条消息放进内存。
	maxMessage = 4 << 20

	mainsPerAccount    = 16
	bulksPerAccount    = 4
	pendingPerAccount  = 16
	devicesPerSpace    = 32
	controlQueueLength = 128

	// 用连接码加入时，两台电脑只交换几 KB，几秒就完。多留一些，但不能拿来传别的。
	pairingBytes = 64 << 10
	pairingTime  = time.Minute
	// 拿着同一个连接码的，最多几台同时在加入；一共可以连着敲几次门，之后隔多少秒才能再敲一次。
	guestsPerInvite = 3
	knocks          = 6
	knockPause      = 60
	// 每分钟最多记这么多个来源开了几条连接。
	arrivalSources = 50_000
)

type spaceKey [32]byte

// member 是一台在线设备在某个空间里的位置。
type member struct {
	control *control
	// 在它登录时报的空间里排第几，之后都用这个序号称呼。
	index int
}

type server struct {
	config   *config
	accounts *accounts
	guard    *memoryGuard
	meter    *meter
	// 猜错太多次的来源。店铺的钥匙分开记：谁猜准入码猜错了，都不该把店铺挡在外面。
	failures, adminFailures failures
	// 每个来源现在开着几条，最近一分钟新开了几条。
	perAddr, arrivals counters
	// 拒绝了谁不记，只记为什么、几次。
	refused  tally
	watchman watchman

	bandwidth *bucket
	maxConns  int64
	maxBulks  int64
	conns     atomic.Int64
	bulks     atomic.Int64
	forwarded atomic.Int64

	mu       sync.Mutex
	spaces   map[spaceKey]map[string]member
	pending  map[string]*seat
	sessions map[*session]struct{}
	controls map[*control]struct{}
	// 正等着新电脑来的，按连接码算出来的代号找。中继不知道连接码本身，所以加入时说了什么也看不懂。
	invites map[string]*control
	closing bool
}

func newServer(config *config) (*server, error) {
	meter := newMeter(config.serverMonthlyGB*1_000_000_000, int(config.serverMonthlyDay), time.Now())
	accounts, err := newAccounts(config, meter)
	if err != nil {
		return nil, err
	}
	bytesPerSecond := config.bandwidthMbps * 1_000_000 / 8
	s := &server{
		config: config, accounts: accounts, meter: meter,
		bandwidth: newBucket(bytesPerSecond, bytesPerSecond/4),
		maxConns:  max(64, config.memory*6/10/connCost),
		maxBulks:  max(2, config.memory*3/10/bulkCost),
		spaces:    map[spaceKey]map[string]member{}, pending: map[string]*seat{},
		sessions: map[*session]struct{}{}, controls: map[*control]struct{}{}, invites: map[string]*control{},
	}
	s.guard = &memoryGuard{limit: config.memory, usage: func() int64 {
		return memoryInUse(s.conns.Load()*2*2*smallSocketBuffer + s.bulks.Load()*2*2*2*bulkSocketBuffer)
	}}
	return s, nil
}

func (s *server) handler() http.Handler {
	mux := http.NewServeMux()
	mux.HandleFunc("GET /healthz", func(w http.ResponseWriter, _ *http.Request) { w.Write([]byte("ok\n")) })
	mux.HandleFunc("GET /v1/control", s.serveControl)
	mux.HandleFunc("GET /v1/session", s.serveSession)
	if s.config.adminKey != "" {
		mux.HandleFunc("POST /v1/admin/codes", s.serveAdmin(s.createCodes))
		mux.HandleFunc("POST /v1/admin/codes/disable", s.serveAdmin(s.disableCodes))
		mux.HandleFunc("POST /v1/admin/codes/status", s.serveAdmin(s.codeStatuses))
	}
	return mux
}

// run 每隔一会儿看看内存、名单和日期，直到 ctx 结束。
func (s *server) run(ctx context.Context) {
	memory := time.NewTicker(250 * time.Millisecond)
	slow := time.NewTicker(10 * time.Second)
	defer memory.Stop()
	defer slow.Stop()
	for tick := 0; ; {
		select {
		case <-ctx.Done():
			s.shutDown()
			return
		case <-memory.C:
			if s.guard.check() >= shedding {
				s.shed()
			}
		case now := <-slow.C:
			if err := s.accounts.reload(); err != nil {
				log.Printf("access list not reloaded, keeping the previous one: %v", err)
			}
			s.expel()
			if tick++; tick%6 == 0 {
				s.arrivals.trim(0)
				if err := s.accounts.settle(now); err != nil {
					log.Printf("usage not saved: %v", err)
				}
				s.report()
			}
		}
	}
}

// report 只写总数，不写地址、设备和空间。
func (s *server) report() {
	s.mu.Lock()
	controls, sessions := len(s.controls), len(s.sessions)
	s.mu.Unlock()
	trials, paid, seats := s.accounts.count(time.Now())
	log.Printf("devices=%d sessions=%d bulk=%d connections=%d memory=%dMB forwarded=%dMB month=%.1fGB trials=%d (%.1fGB, %d/%d places) plans=%d",
		controls, sessions, s.bulks.Load(), s.conns.Load(), s.guard.usage()>>20, s.forwarded.Load()>>20, float64(s.meter.bytes.Load())/1e9,
		trials, float64(s.meter.trials.Load())/1e9, seats, s.config.trialsMax, paid)
	refused := s.refused.take()
	if len(refused) > 0 {
		log.Printf("refused %s", describe(refused))
	}
	seen := sample{refused: refused, memory: s.guard.worst(), traffic: s.meter.usage(), limit: s.meter.limit, seats: seats}
	if s.config.trialDays > 0 {
		seen.places = s.config.trialsMax
	}
	s.watch(time.Now(), seen)
}

// isLow 剩下的流量要留给文字，这份额度先不传大内容。
func (s *server) isLow(account *account) bool {
	return s.meter.isLow() || (account.isTrial() && s.meter.isTrialLow())
}

// isClosed 整台服务器的流量用完了，或者它是试用，而试用的那一份用完了。
func (s *server) isClosed(account *account) bool {
	return s.meter.isEmpty() || (account.isTrial() && s.meter.isTrialEmpty())
}

// shed 随机断开一半正在传的大内容，把内存让出来。客户端会续传，不会丢东西。
func (s *server) shed() {
	s.mu.Lock()
	var bulks []*session
	for session := range s.sessions {
		if session.isBulk {
			bulks = append(bulks, session)
		}
	}
	s.mu.Unlock()
	mathrand.Shuffle(len(bulks), func(i, j int) { bulks[i], bulks[j] = bulks[j], bulks[i] })
	bulks = bulks[:(len(bulks)+1)/2]
	for _, session := range bulks {
		session.close(closeBusy, "busy")
	}
	log.Printf("memory is nearly full, closed %d bulk sessions", len(bulks))
}

// expel 断开准入码已经停用、到期或者换了的设备。流量用完时，断开用这一份的所有人。
func (s *server) expel() {
	refusal := func(account *account) string {
		if s.isClosed(account) {
			return "closed"
		}
		return account.refused()
	}
	s.mu.Lock()
	controls, sessions := map[*control]string{}, map[*session]string{}
	for control := range s.controls {
		if reason := refusal(control.account); reason != "" {
			controls[control] = reason
		}
	}
	for session := range s.sessions {
		if reason := refusal(session.account); reason != "" {
			sessions[session] = reason
		}
	}
	s.mu.Unlock()
	for control, reason := range controls {
		s.refused.add("drop", reason)
		control.deny(reason)
	}
	for session, reason := range sessions {
		session.close(closePolicy, reason)
	}
}

func (s *server) shutDown() {
	s.mu.Lock()
	s.closing = true
	controls, sessions := s.controls, s.sessions
	var open []func()
	for control := range controls {
		open = append(open, func() { control.ws.Close() })
	}
	for session := range sessions {
		open = append(open, func() { session.close(websocket.CloseGoingAway, "restarting") })
	}
	s.mu.Unlock()
	for _, close := range open {
		close()
	}
	if err := s.accounts.settle(time.Now()); err != nil {
		log.Printf("usage not saved: %v", err)
	}
}

// origin 是对方的地址，可能带着端口。
func (s *server) origin(r *http.Request) string {
	if s.config.trustProxy {
		// 只信最靠近我们的反向代理写的那一个，前面的可以随便伪造。
		forwarded := r.Header.Values("X-Forwarded-For")
		if len(forwarded) > 0 {
			parts := strings.Split(forwarded[len(forwarded)-1], ",")
			return strings.TrimSpace(parts[len(parts)-1])
		}
	}
	return r.RemoteAddr
}

// hostName 去掉端口：签名里只写主机名，反向代理换了端口也不受影响。
func hostName(text string) string {
	if host, _, err := net.SplitHostPort(text); err == nil {
		text = host
	}
	return strings.ToLower(strings.Trim(text, "[]"))
}

func parseAddress(text string) (netip.Addr, bool) {
	if host, _, err := net.SplitHostPort(text); err == nil {
		text = host
	}
	address, err := netip.ParseAddr(text)
	return address.Unmap().WithZone(""), err == nil
}

// sourceKey 是用来计数的来源。IPv6 一个家庭通常有一整段，按 /56 算。
func sourceKey(text string) string {
	address, isValid := parseAddress(text)
	if !isValid {
		return "unknown"
	}
	if address.Is6() {
		prefix, _ := address.Prefix(56)
		return prefix.String()
	}
	return address.String()
}

// welcome 给一个来源占一条连接。一分钟里新开的也有上限：光是握手就要好几 KB，反复连、反复断也很费流量。
func (s *server) welcome(source string) bool {
	if source == "" {
		return true
	}
	if !s.perAddr.add(source, s.config.perAddress) {
		return false
	}
	s.arrivals.trim(arrivalSources)
	if !s.arrivals.add(source, 2*s.config.perAddress) {
		s.perAddr.done(source)
		return false
	}
	return true
}

// admit 在升级成 WebSocket 之前检查。通过时返回来源和用完要调用的函数。
func (s *server) admit(w http.ResponseWriter, r *http.Request, failures *failures) (string, func(), bool) {
	source := sourceKey(s.origin(r))
	if s.guard.at(noConnections) {
		s.refused.add("connect", "memory")
		w.Header().Set("Retry-After", "30")
		http.Error(w, "busy", http.StatusServiceUnavailable)
		return "", nil, false
	}
	if failures.blocked(source) {
		s.refused.add("connect", "blocked")
		http.Error(w, "too many attempts", http.StatusTooManyRequests)
		return "", nil, false
	}
	// 没有反向代理的，接受连接时就数过了。
	if !s.config.trustProxy {
		return source, func() {}, true
	}
	if !s.welcome(source) {
		s.refused.add("connect", "crowded")
		http.Error(w, "too many connections", http.StatusTooManyRequests)
		return "", nil, false
	}
	return source, func() { s.perAddr.done(source) }, true
}

// 写缓冲只在写的那一刻借用，空闲的连接不占。
var writeBuffers sync.Pool

var upgrader = websocket.Upgrader{
	HandshakeTimeout: 10 * time.Second,
	ReadBufferSize:   1024,
	WriteBufferSize:  copyBuffer + 64,
	WriteBufferPool:  &writeBuffers,
	// 客户端不是网页，不会带 Origin。带了的一定是网页，拒绝。
	CheckOrigin: func(r *http.Request) bool { return r.Header.Get("Origin") == "" },
}

// 控制连接 ————————————————————————————————————————————————

type message struct {
	Type   string `json:"type"`
	V      int    `json:"v,omitempty"`
	Nonce  string `json:"nonce,omitempty"`
	Host   string `json:"host,omitempty"`
	Access string `json:"access,omitempty"`
	ID     string `json:"id,omitempty"`
	Space  int    `json:"space"`
	Device string `json:"device,omitempty"`
	Kind   string `json:"kind,omitempty"`
	Token  string `json:"token,omitempty"`
	Reason string `json:"reason,omitempty"`
	// 原来用的准入码。Renews 是用户说了要给它续费，见 accounts.redeem。
	Previous string `json:"previous,omitempty"`
	Renews   bool   `json:"renews,omitempty"`
	Plan     *term  `json:"plan,omitempty"`

	Spaces  []spaceClaim `json:"spaces,omitempty"`
	Present []present    `json:"present,omitempty"`
	Limits  *limits      `json:"limits,omitempty"`

	// 这台中继的名字，由架它的人起。
	Name  string `json:"name,omitempty"`
	Quota *quota `json:"quota,omitempty"`
	// 谁慢了：self 是收到这条消息的设备，peer 是另一台，limit 是限速，空的表示又快了。
	Slow *string `json:"slow,omitempty"`
}

// quota 是这个准入码用了多少，单位是字节。上限为 0 表示不限。
type quota struct {
	Day        int64 `json:"day"`
	DayLimit   int64 `json:"dayLimit"`
	Month      int64 `json:"month"`
	MonthLimit int64 `json:"monthLimit"`
	// 现在几台在线，最多几台。只有数目：同一个码可以分给朋友，别人的是哪几台不能说。
	Devices     int `json:"devices"`
	DeviceLimit int `json:"deviceLimit"`
}

type spaceClaim struct {
	Key       string `json:"key"`
	Device    string `json:"device"`
	Signature string `json:"sig"`
}

type present struct {
	Space  int    `json:"space"`
	Device string `json:"device"`
}

type limits struct {
	Automatic int64 `json:"auto"`
	Transfer  int64 `json:"transfer"`
}

// control 是一台设备常驻的控制连接：登录、谁在线、请求与另一台设备接通。内容不走这里。
type control struct {
	ws      *websocket.Conn
	account *account
	spaces  []spaceKey
	devices []string
	out     chan message
	done    chan struct{}
	once    sync.Once
	rate    *bucket
	// 它登记的连接码的代号。由 server.mu 保护。
	invite string
	// 拿着这个连接码来敲门的次数，和正在加入的有几台。每敲一次，这台电脑就要多开一条连接。
	knocks *bucket
	guests atomic.Int32
}

// send 不等待：对方来不及收控制消息，说明连接已经不行了，断开让它重连。
func (c *control) send(m message) {
	select {
	case c.out <- m:
	case <-c.done:
	default:
		c.close()
	}
}

// mention 说一句可有可无的话：对方忙不过来就算了，不为它断开。
func (c *control) mention(m message) {
	if len(c.out) < cap(c.out)/2 {
		c.send(m)
	}
}

func (c *control) close() {
	c.once.Do(func() {
		close(c.done)
		c.ws.Close()
	})
}

func (c *control) deny(reason string) {
	c.send(message{Type: "denied", Reason: reason})
	time.AfterFunc(time.Second, c.close)
}

// signedText 是登录时要签名的内容。
func signedText(host string, nonce []byte, device string) []byte {
	text := append([]byte("pasteplus-relay-v1\n"+host+"\n"), nonce...)
	return append(text, device...)
}

func isTag(text string) bool {
	raw, err := hex.DecodeString(text)
	return err == nil && len(raw) == 16 && strings.ToLower(text) == text
}

func (s *server) serveControl(w http.ResponseWriter, r *http.Request) {
	source, release, ok := s.admit(w, r, &s.failures)
	if !ok {
		return
	}
	host := s.config.host
	if host == "" {
		host = hostName(r.Host)
	}
	ws, err := upgrader.Upgrade(w, r, nil)
	if err != nil {
		release()
		return
	}
	// 换到新的协程里，原来那个连同 HTTP 请求的内存就可以放掉了。
	go func() {
		defer release()
		defer ws.Close()
		s.converse(ws, host, source)
	}()
}

func (s *server) converse(ws *websocket.Conn, host, source string) {
	ws.SetReadLimit(maxControl)
	nonce := make([]byte, 32)
	rand.Read(nonce)
	ws.SetWriteDeadline(time.Now().Add(s.config.writeWait))
	if ws.WriteJSON(message{Type: "challenge", V: protocolVersion, Nonce: hex.EncodeToString(nonce)}) != nil {
		return
	}
	ws.SetReadDeadline(time.Now().Add(15 * time.Second))
	var login message
	if ws.ReadJSON(&login) != nil {
		return
	}
	// 说完这一句就断开。
	purpose := "signin"
	finish := func(last message) {
		code := websocket.CloseNormalClosure
		if last.Reason != "" {
			s.refused.add(purpose, last.Reason)
			code = closePolicy
		}
		// 猜错太多次的，先不让它再猜。
		if last.Reason == "access" || last.Reason == "invite" || last.Reason == "signature" {
			if s.failures.add(source) {
				s.refused.add("guess", "blocked")
			}
		}
		ws.WriteJSON(last)
		ws.WriteControl(websocket.CloseMessage, websocket.FormatCloseMessage(code, last.Reason), time.Now().Add(time.Second))
		// 等对方听完、先断开。这边马上断的话，连接可能被重置，它一个字也听不到。
		ws.SetReadDeadline(time.Now().Add(2 * time.Second))
		for {
			if _, _, err := ws.NextReader(); err != nil {
				return
			}
		}
	}
	deny := func(reason string) { finish(message{Type: "denied", Reason: reason}) }
	if login.V != protocolVersion {
		deny("version")
		return
	}
	if s.meter.isEmpty() {
		deny("closed")
		return
	}
	switch login.Type {
	case "trial":
		purpose = "trial"
		code, term, refusal := s.accounts.trial(source, time.Now())
		finish(result(message{Type: "redeemed", Access: code, Plan: term}, refusal))
		return
	case "redeem":
		purpose = "redeem"
		term, refusal := s.accounts.redeem(login.Access, login.Previous, login.Renews, time.Now())
		if refusal == "" {
			// 还连在原来那份额度上的，马上换过来。
			s.expel()
		}
		finish(result(message{Type: "redeemed", Plan: term}, refusal))
		return
	case "meet":
		purpose = "meet"
		token, refusal := s.meet(login.ID)
		finish(result(message{Type: "session", Token: token}, refusal))
		return
	}
	if login.Type != "auth" || len(login.Spaces) == 0 || len(login.Spaces) > maxSpaces {
		deny("version")
		return
	}
	account, term, refusal := s.accounts.find(login.Access, source, time.Now())
	if refusal == "" && s.isClosed(account) {
		refusal = "closed"
	}
	if refusal != "" {
		finish(message{Type: "denied", Reason: refusal, Plan: term})
		return
	}
	ws.SetReadLimit(maxRequest)
	c := &control{
		ws: ws, account: account, out: make(chan message, controlQueueLength), done: make(chan struct{}), rate: newBucket(1, 120),
		knocks: newBucket(1, knocks*knockPause),
	}
	claimed := map[spaceKey]bool{}
	for _, claim := range login.Spaces {
		key, err1 := hex.DecodeString(claim.Key)
		signature, err2 := hex.DecodeString(claim.Signature)
		if err1 != nil || err2 != nil || len(key) != ed25519.PublicKeySize || !isTag(claim.Device) ||
			!ed25519.Verify(key, signedText(host, nonce, claim.Device), signature) {
			deny("signature")
			return
		}
		space := spaceKey(sha256.Sum256(key))
		if claimed[space] {
			deny("version")
			return
		}
		claimed[space] = true
		c.spaces, c.devices = append(c.spaces, space), append(c.devices, claim.Device)
	}
	account.mu.Lock()
	hasRoom := account.devices < account.limits.devices
	if hasRoom {
		account.devices++
	}
	account.mu.Unlock()
	if !hasRoom {
		// 断线重连时，旧的那条可能还没被发现已经断了。同一台设备就顶替它。
		if hasRoom = s.isReconnecting(c); hasRoom {
			account.mu.Lock()
			account.devices++
			account.mu.Unlock()
		}
	}
	if !hasRoom {
		finish(message{Type: "denied", Reason: "devices", Quota: account.quota()})
		return
	}
	giveBack := func() {
		account.mu.Lock()
		account.devices--
		account.mu.Unlock()
	}
	if !s.enter(c) {
		giveBack()
		deny("busy")
		return
	}
	// 先让出位置再告诉同组的设备，它们马上来问几台在线时才是对的。
	defer func() {
		c.close()
		giveBack()
		s.leave(c)
	}()
	go c.write(s.config.writeWait)

	ws.SetReadDeadline(time.Now().Add(s.config.controlIdle))
	var told quota
	toldPlan := term
	for {
		var m message
		if ws.ReadJSON(&m) != nil {
			return
		}
		ws.SetReadDeadline(time.Now().Add(s.config.controlIdle))
		if c.rate.take(1) > 5*time.Second {
			return
		}
		switch m.Type {
		case "ping":
			answer := message{Type: "pong"}
			// 心跳很频繁，份额没变就不带。
			if quota := c.account.quota(); *quota != told {
				answer.Quota, told = quota, *quota
			}
			// 另一台电脑续了费。
			if plan := c.account.plan(); plan != nil && (toldPlan == nil || *plan != *toldPlan) {
				answer.Plan, toldPlan = plan, plan
			}
			c.send(answer)
		case "open":
			s.open(c, m)
		case "invite":
			s.invite(c, m.ID)
		}
	}
}

func result(answer message, refusal string) message {
	if refusal != "" {
		return message{Type: "denied", Reason: refusal, Plan: answer.Plan}
	}
	return answer
}

func (c *control) write(wait time.Duration) {
	defer c.close()
	for {
		select {
		case <-c.done:
			return
		case m := <-c.out:
			c.ws.SetWriteDeadline(time.Now().Add(wait))
			if c.ws.WriteJSON(m) != nil {
				return
			}
		}
	}
}

func (s *server) isReconnecting(c *control) bool {
	s.mu.Lock()
	defer s.mu.Unlock()
	old, exists := s.spaces[c.spaces[0]][c.devices[0]]
	return exists && old.control.account == c.account
}

// enter 登记在线，并告诉同一空间的其他设备。
func (s *server) enter(c *control) bool {
	s.mu.Lock()
	defer s.mu.Unlock()
	if s.closing {
		return false
	}
	for index, space := range c.spaces {
		if members := s.spaces[space]; len(members) >= devicesPerSpace && members[c.devices[index]].control == nil {
			return false
		}
	}
	s.controls[c] = struct{}{}
	ready := message{Type: "ready", Limits: &limits{Automatic: s.config.autoMB << 20, Transfer: s.config.transferMB << 20}, Name: s.config.name, Quota: c.account.quota(), Plan: c.account.plan()}
	replaced := map[*control]bool{}
	for index, space := range c.spaces {
		members := s.spaces[space]
		if members == nil {
			members = map[string]member{}
			s.spaces[space] = members
		}
		device := c.devices[index]
		if old := members[device].control; old != nil {
			replaced[old] = true
		}
		for other, there := range members {
			if other == device {
				continue
			}
			ready.Present = append(ready.Present, present{index, other})
			there.control.send(message{Type: "join", Space: there.index, Device: device})
		}
		members[device] = member{c, index}
	}
	for old := range replaced {
		old.deny("replaced")
	}
	c.send(ready)
	return true
}

func (s *server) leave(c *control) {
	s.mu.Lock()
	defer s.mu.Unlock()
	delete(s.controls, c)
	s.withdraw(c)
	for index, space := range c.spaces {
		members := s.spaces[space]
		if members[c.devices[index]].control != c {
			continue
		}
		delete(members, c.devices[index])
		if len(members) == 0 {
			delete(s.spaces, space)
		}
		for _, there := range members {
			there.control.send(message{Type: "leave", Space: there.index, Device: c.devices[index]})
		}
	}
}

// open 给两台设备各发一张一次性的入场券，让它们各开一条连接过来接通。
func (s *server) open(c *control, m message) {
	refuse := func(reason string) {
		s.refused.add("open", reason)
		c.send(message{Type: "refused", ID: m.ID, Reason: reason})
	}
	isBulk := m.Kind == "bulk"
	if len(m.ID) == 0 || len(m.ID) > 32 || m.Space < 0 || m.Space >= len(c.spaces) || (!isBulk && m.Kind != "main") {
		c.close()
		return
	}
	session := &session{isBulk: isBulk}
	tokens, refusal := s.arrange(session, c.account, func() ([2]seatOwner, bool) {
		there, exists := s.spaces[c.spaces[m.Space]][m.Device]
		return [2]seatOwner{{c, m.Space, m.Device}, {there.control, there.index, c.devices[m.Space]}}, exists && there.control != c
	})
	if refusal != "" {
		refuse(refusal)
		return
	}
	c.send(message{Type: "session", ID: m.ID, Token: tokens[0]})
	there := session.seats[1]
	there.control.send(message{Type: "incoming", Space: there.space, Device: there.peer, Kind: m.Kind, Token: tokens[1]})
}

// arrange 备好一次接通：占一个名额，给两边各备一张入场券。find 在锁里调用，说出两边是谁，另一边不在时返回 false。
func (s *server) arrange(session *session, account *account, find func() ([2]seatOwner, bool)) (tokens [2]string, refusal string) {
	isBulk := session.isBulk
	switch {
	case account.refused() != "":
		return tokens, "access"
	case s.isClosed(account), isBulk && s.isLow(account):
		return tokens, "closed"
	case account.spent(!isBulk) != "":
		return tokens, account.spent(!isBulk)
	case isBulk && s.guard.at(noBulk), s.guard.at(noConnections):
		return tokens, "busy"
	}
	session.server, session.account, session.met, session.gone = s, account, make(chan struct{}), make(chan struct{})
	if !session.reserve() {
		return tokens, "busy"
	}
	if isBulk && s.bulks.Add(1) > s.maxBulks {
		session.release()
		return tokens, "busy"
	}
	s.mu.Lock()
	defer s.mu.Unlock()
	seats, exists := find()
	if !exists || s.closing {
		session.release()
		return tokens, "offline"
	}
	session.seats = seats
	session.mu.Lock()
	session.timer = time.AfterFunc(s.config.pairWait, func() {
		select {
		case <-session.met:
		default:
			session.close(closePolicy, "timeout")
		}
	})
	session.mu.Unlock()
	s.sessions[session] = struct{}{}
	for side := range tokens {
		raw := make([]byte, 24)
		rand.Read(raw)
		tokens[side] = hex.EncodeToString(raw)
		session.tokens[side] = tokens[side]
		s.pending[tokens[side]] = &seat{session, side}
	}
	return tokens, ""
}

// invite 登记一个连接码：拿着它的新电脑来了，就和这台接通。每台只记一个，断开就作废。空的表示不等了。
func (s *server) invite(c *control, id string) {
	if id != "" && !isTag(id) {
		c.close()
		return
	}
	s.mu.Lock()
	s.withdraw(c)
	// 断线重连时，旧的那条可能还没被发现已经断了。
	old := s.invites[id]
	isFree := old == nil || old.account == c.account
	if id != "" && isFree {
		if old != nil {
			old.invite = ""
		}
		s.invites[id], c.invite = c, id
	}
	s.mu.Unlock()
	answer := message{Type: "invited", ID: id}
	if !isFree {
		s.refused.add("invite", "taken")
		answer.Reason = "taken"
	}
	c.send(answer)
}

func (s *server) withdraw(c *control) {
	if c.invite != "" {
		delete(s.invites, c.invite)
		c.invite = ""
	}
}

// meet 让拿着连接码的新电脑和登记它的那台接通。新电脑还没有准入码，流量算在那台头上。
func (s *server) meet(id string) (token, refusal string) {
	s.mu.Lock()
	host := s.invites[id]
	s.mu.Unlock()
	if host == nil {
		return "", "invite"
	}
	tokens, refusal := s.arrange(&session{host: host}, host.account, func() ([2]seatOwner, bool) {
		return [2]seatOwner{{}, {control: host}}, s.invites[id] == host
	})
	if refusal != "" {
		return "", refusal
	}
	host.send(message{Type: "incoming", ID: id, Kind: "pair", Token: tokens[1]})
	return tokens[0], ""
}
