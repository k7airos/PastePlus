package main

import (
	"crypto/tls"
	"errors"
	"io"
	"net"
	"net/http"
	"strings"
	"sync"
	"sync/atomic"
	"time"

	"github.com/gorilla/websocket"
)

const (
	closePolicy = websocket.ClosePolicyViolation
	closeBusy   = websocket.CloseTryAgainLater

	// 平时连接只传文字和小图，给它的速度够用就行，不能拿来搬文件。
	mainRate  = 64 << 10
	mainBurst = 512 << 10
	// 一份额度下所有的平时连接合起来，最快是一条的几倍。只管一条一条的话，多开几条、断了再开就绕过去了。
	mainShare = 4
	// 一边断开后，留给另一边收完最后几句话的时间。
	linger = 2 * time.Second
	// 这段时间里最多再收这么多。不设上限的话，一直灌的人可以在这 2 秒里不限速。
	lingerBytes = 64 << 10
	// 今天的额度用完以后，文字还能传，只是慢。
	mainRateOverQuota = 8 << 10
	// 每转出去一条，除了内容还要付这么多：包头、加密，和对方的一次确认。不算的话，一条只发一个字节，
	// 用掉的流量是记下来的一百多倍。
	messageCost = 100
)

// seat 是一张入场券，用一次就作废。
type seat struct {
	session *session
	side    int
}

// seatOwner 是一边的控制连接，以及它怎么称呼另一边。
type seatOwner struct {
	control *control
	space   int
	peer    string
}

// session 把两台设备的连接接在一起，来什么字节就递过去什么字节，看不懂也不留。
type session struct {
	server  *server
	account *account
	isBulk  bool
	// 新电脑拿着连接码来加入时，是谁登记的连接码。别的时候没有。
	host   *control
	tokens [2]string
	timer  *time.Timer
	// 两边各是谁，用来告诉它们哪一头慢了。
	seats [2]seatOwner
	// 每一边一共发了多少，连同 messageCost。
	carried [2]atomic.Int64

	mu       sync.Mutex
	arrived  [2]bool
	conns    [2]*websocket.Conn
	isClosed bool
	// 两个方向各记两次：停下、收尾完毕。满 4 就结束。
	ended int
	// 两边都到了。
	met chan struct{}
	// 已经结束。
	gone chan struct{}
	// 每条连接结束时要做的事。
	cleanups []func()

	settled, released sync.Once
}

// reserve 占一个名额，满了返回 false。加入用的另外数：拿着连接码的人再怎么敲门，主人自己的电脑也照样连得上。
func (s *session) reserve() bool {
	if s.host != nil {
		if s.host.guests.Add(1) <= guestsPerInvite && s.host.knocks.allow(knockPause) {
			return true
		}
		s.host.guests.Add(-1)
		return false
	}
	a := s.account
	a.mu.Lock()
	defer a.mu.Unlock()
	// 平时连接每两台之间有一条，台数定得多的按台数的平方算。
	mains := max(mainsPerAccount, a.limits.devices*a.limits.devices)
	if a.pending >= pendingPerAccount || (s.isBulk && a.bulks >= bulksPerAccount) || (!s.isBulk && a.mains >= mains) {
		return false
	}
	a.pending++
	if s.isBulk {
		a.bulks++
	} else {
		a.mains++
	}
	return true
}

// settle 归还「等人」的名额：两边都到了，或者不等了。
func (s *session) settle() {
	s.settled.Do(func() {
		if s.host != nil {
			return
		}
		s.account.mu.Lock()
		s.account.pending--
		s.account.mu.Unlock()
	})
}

// release 归还全部名额。
func (s *session) release() {
	s.settle()
	s.released.Do(func() {
		if s.host != nil {
			s.host.guests.Add(-1)
			return
		}
		s.account.mu.Lock()
		if s.isBulk {
			s.account.bulks--
		} else {
			s.account.mains--
		}
		s.account.mu.Unlock()
		if s.isBulk {
			s.server.bulks.Add(-1)
		}
	})
}

func (s *session) close(code int, reason string) {
	s.mu.Lock()
	if s.isClosed {
		s.mu.Unlock()
		return
	}
	s.isClosed = true
	conns, cleanups, timer := s.conns, s.cleanups, s.timer
	close(s.gone)
	s.mu.Unlock()

	timer.Stop()
	server := s.server
	if code == closePolicy || code == closeBusy {
		server.refused.add("session", reason)
	}
	server.mu.Lock()
	delete(server.sessions, s)
	for _, token := range s.tokens {
		delete(server.pending, token)
	}
	server.mu.Unlock()
	for _, ws := range conns {
		if ws == nil {
			continue
		}
		// 对方不收的话，这一句最多等一会儿，不能拖住别的。
		go func() {
			ws.WriteControl(websocket.CloseMessage, websocket.FormatCloseMessage(code, reason), time.Now().Add(time.Second))
			ws.Close()
		}()
	}
	for _, cleanup := range cleanups {
		cleanup()
	}
	s.release()
}

// serveSession 等两边都到了才算连上，在那之前不读对方发来的任何内容。
func (s *server) serveSession(w http.ResponseWriter, r *http.Request) {
	_, release, ok := s.admit(w, r, &s.failures)
	if !ok {
		return
	}
	token := strings.TrimPrefix(r.Header.Get("Authorization"), "Bearer ")
	s.mu.Lock()
	seat := s.pending[token]
	delete(s.pending, token)
	s.mu.Unlock()
	if seat == nil {
		release()
		s.refused.add("session", "unknown")
		http.Error(w, "unknown session", http.StatusNotFound)
		return
	}
	session := seat.session
	session.mu.Lock()
	session.arrived[seat.side] = true
	if session.arrived[0] && session.arrived[1] {
		close(session.met)
	}
	session.mu.Unlock()
	select {
	case <-session.met:
	case <-session.gone:
		release()
		http.Error(w, "the other device did not come", http.StatusGatewayTimeout)
		return
	case <-r.Context().Done():
		release()
		session.close(closePolicy, "gone")
		return
	}
	if session.isBulk {
		setSocketBuffers(r, bulkSocketBuffer)
	}
	ws, err := upgrader.Upgrade(w, r, nil)
	if err != nil {
		release()
		session.close(closePolicy, "gone")
		return
	}
	ws.SetReadLimit(maxMessage)
	session.join(ws, seat.side, release)
}

// join 记下这一边的连接。两边都就位后开始对接。
func (s *session) join(ws *websocket.Conn, side int, release func()) {
	s.mu.Lock()
	if s.isClosed {
		s.mu.Unlock()
		ws.Close()
		release()
		return
	}
	s.conns[side] = ws
	s.cleanups = append(s.cleanups, release)
	conns := s.conns
	s.mu.Unlock()
	if conns[1-side] == nil {
		return
	}
	s.settle()
	if s.host != nil {
		time.AfterFunc(pairingTime, func() { s.close(closePolicy, "timeout") })
	}
	for _, ws := range conns {
		if conn := counted(ws.NetConn()); conn != nil {
			conn.payer.Store(s.account)
		}
	}
	limit := newBucket(mainRate, mainBurst)
	go s.pump(conns[1], conns[0], 0, limit)
	go s.pump(conns[0], conns[1], 1, limit)
}

var copyBuffers = sync.Pool{New: func() any { return new([copyBuffer]byte) }}

// pump 是中继唯一搬内容的地方：读一小块，写一小块，写完才读下一块。
//
// 收的一方慢了，写就会停住，于是不再读发的一方，它的系统缓冲满了自然就停。
// 所以不管文件多大、两边速度差多少，这里都只占一块固定大小的缓冲。不要在这里加队列。
func (s *session) pump(to, from *websocket.Conn, sender int, limit *bucket) {
	var err error
	defer func() { s.end(to, from, err) }()
	watch := &watch{sender: sender}
	idle, wait := s.server.config.sessionIdle, s.server.config.writeWait
	for {
		from.SetReadDeadline(time.Now().Add(idle))
		start := time.Now()
		var kind int
		var reader io.Reader
		kind, reader, err = from.NextReader()
		watch.read(time.Since(start))
		if err != nil || kind != websocket.BinaryMessage {
			return
		}
		// 有内容来了才借缓冲，空闲的连接不占。
		buffer := copyBuffers.Get().(*[copyBuffer]byte)
		err = s.copy(to, from, reader, buffer[:], limit, watch, idle, wait)
		copyBuffers.Put(buffer)
		if err != nil {
			return
		}
	}
}

// watch 盯着一个方向的快慢。慢的时候每隔几秒说一次，快了再说一次。
type watch struct {
	pace
	sender int
	isSlow bool
	// 上一次看时，另一个方向一共走了多少。
	other int64
}

func (s *session) report(w *watch) {
	if !s.isBulk {
		return
	}
	other := s.carried[1-w.sender].Load()
	w.isMinor = other-w.other > w.bytes
	verdict, isReady := w.verdict(time.Now())
	if !isReady {
		return
	}
	w.other = other
	if verdict == "" && !w.isSlow {
		return
	}
	w.isSlow = verdict != ""
	for side, seat := range s.seats {
		slow := verdict
		if verdict == "sender" || verdict == "receiver" {
			slow = "peer"
			if (verdict == "sender") == (side == w.sender) {
				slow = "self"
			}
		}
		seat.control.mention(message{Type: "pace", Space: seat.space, Device: seat.peer, Slow: &slow})
	}
}

// end 在一个方向停下时调用，err 是停下的原因。
//
// 不能马上把两边都关掉：另一边还没读走的内容会跟着连接一起消失，而最后一句往往正是断开的原因。
// 所以先告诉另一边，再把它还在发的收下来扔掉，直到它自己断开，最多等 linger 这么久。
func (s *session) end(to, from *websocket.Conn, err error) {
	if errors.Is(err, errTooMuch) {
		s.close(closePolicy, s.spent())
		return
	}
	s.mu.Lock()
	if s.isClosed {
		// 是中继自己要断开的，原因由 close 告诉两边。
		s.mu.Unlock()
		return
	}
	s.ended++
	if s.ended == 1 {
		s.timer = time.AfterFunc(linger, func() { s.close(websocket.CloseNormalClosure, "") })
	}
	s.mu.Unlock()
	to.WriteControl(websocket.CloseMessage, websocket.FormatCloseMessage(websocket.CloseNormalClosure, ""), time.Now().Add(time.Second))
	from.SetReadDeadline(time.Now().Add(linger))
	if !s.drain(from) {
		// 还在一直发，不再理它，等 linger 到了断开。
		return
	}
	s.mu.Lock()
	s.ended++
	isOver := s.ended == 4
	s.mu.Unlock()
	if isOver {
		s.close(websocket.CloseNormalClosure, "")
	}
}

// drain 把 from 还在发的收下来扔掉，直到它断开。超过 lingerBytes 就不再读，返回 false。
func (s *session) drain(from *websocket.Conn) bool {
	buffer := copyBuffers.Get().(*[copyBuffer]byte)
	defer copyBuffers.Put(buffer)
	for left := lingerBytes; left > 0; {
		_, reader, err := from.NextReader()
		if err != nil {
			return true
		}
		for err == nil && left > 0 {
			var n int
			n, err = reader.Read(buffer[:])
			left -= n
		}
	}
	return false
}

func (s *session) copy(to, from *websocket.Conn, reader io.Reader, buffer []byte, limit *bucket, watch *watch, idle, wait time.Duration) error {
	for {
		start := time.Now()
		// 凑满一块或到这条消息结尾再转，短消息不会被拆开。
		n, err := io.ReadFull(reader, buffer)
		watch.reading += time.Since(start)
		watch.bytes += int64(n)
		if n > 0 {
			s.carried[watch.sender].Add(int64(n + messageCost))
			if pause := s.charge(n, limit); pause > 0 {
				watch.paused += pause
				select {
				case <-time.After(pause):
				case <-s.gone:
					return net.ErrClosed
				}
			}
			start = time.Now()
			to.SetWriteDeadline(start.Add(wait))
			// 一条长消息会拆成几条短的转出去。两端把它当成连续的字节流，不看消息的边界。
			if err := to.WriteMessage(websocket.BinaryMessage, buffer[:n]); err != nil {
				return err
			}
			watch.writing += time.Since(start)
			s.report(watch)
			from.SetReadDeadline(time.Now().Add(idle))
		}
		if err == io.EOF || err == io.ErrUnexpectedEOF {
			return nil
		}
		if err != nil {
			return err
		}
	}
}

// bill 记在这份额度头上，这份额度不能再用时返回 false。
// 免费试用的再合起来记一笔，和整台服务器一样，进出各算一次。
func (s *server) bill(account *account, n int) bool {
	account.charge(n)
	if account.isTrial() {
		s.meter.trials.Add(2 * int64(n))
	}
	return !s.isClosed(account) && account.spent(true) == ""
}

// spent 是这一条为什么不能再传了，空的表示还能。
func (s *session) spent() string {
	switch {
	case s.host != nil && s.carried[0].Load()+s.carried[1].Load() > pairingBytes:
		return "limit"
	case s.server.isClosed(s.account), s.isBulk && s.server.isLow(s.account):
		return "closed"
	}
	return s.account.spent(!s.isBulk)
}

// charge 在转出去之前看还能不能传，返回为了不超速要歇多久。内容本身在收到时已经记过账了。
//
// 额度在途中用完的，大内容立刻断开，文字慢下来；连留给文字的那一份也用完了，文字也断开。
func (s *session) charge(n int, limit *bucket) time.Duration {
	s.server.forwarded.Add(int64(n))
	n += messageCost
	s.server.bill(s.account, messageCost)
	global := s.server.bandwidth.take(n)
	if spent := s.spent(); spent != "" {
		go s.close(closePolicy, spent)
		return time.Second
	}
	if s.isBulk {
		return max(global, s.account.bulkRate.take(n))
	}
	// 小消息算进总带宽，但不为它等待，免得大文件把文字堵住。
	rate, burst := int64(mainRate), int64(mainBurst)
	if s.server.isLow(s.account) || s.account.spent(false) != "" {
		rate, burst = mainRateOverQuota, mainRateOverQuota*4
	}
	limit.setRate(rate, burst)
	s.account.mainRate.setRate(rate*mainShare, burst*mainShare)
	return max(limit.take(n), s.account.mainRate.take(n))
}

// 限制系统替连接攒数据 ————————————————————————————————————————

// boundedListener 在接受连接时就限制总数、每个来源的数目和系统缓冲，还没说话的连接也占不了多少。
type boundedListener struct {
	net.Listener
	server *server
}

func (l boundedListener) Accept() (net.Conn, error) {
	for {
		conn, err := l.Listener.Accept()
		if err != nil {
			return nil, err
		}
		s, source := l.server, ""
		// 前面有反向代理时，这里看到的都是它，等读到请求再数，见 admit。
		if !s.config.trustProxy {
			source = sourceKey(conn.RemoteAddr().String())
		}
		reason := ""
		switch {
		case s.conns.Add(1) > s.maxConns:
			reason = "full"
		case s.guard.at(noConnections):
			reason = "memory"
		case !s.welcome(source):
			reason = "crowded"
		}
		if reason != "" {
			s.refused.add("connect", reason)
			s.conns.Add(-1)
			conn.Close()
			continue
		}
		limitSocket(conn, smallSocketBuffer)
		return &countedConn{Conn: conn, server: s, source: source, chatter: newBucket(chatterRate, chatterBurst)}, nil
	}
}

// 没有接通另一台的连接只说几句短话：登录、心跳、请求接通，或者店铺来要一批码。平时一秒两三个字节。
const (
	chatterRate  = 128
	chatterBurst = maxAdminBody + 32<<10
)

var errTooMuch = errors.New("sent more than allowed")

// countedConn 按网线上真正收发的字节记账。只数内容的话，心跳、空的消息就都漏掉了，有人能靠它们把整台服务器的流量用光。
type countedConn struct {
	net.Conn
	server *server
	source string
	once   sync.Once
	// 接通以前最多收多少。
	chatter *bucket
	// 接通以后收到的都记在它头上。
	payer atomic.Pointer[account]
}

func (c *countedConn) Read(p []byte) (int, error) {
	n, err := c.Conn.Read(p)
	c.server.meter.add(n)
	if n == 0 {
		return n, err
	}
	if payer := c.payer.Load(); payer != nil {
		if !c.server.bill(payer, n) {
			return 0, errTooMuch
		}
	} else if c.chatter.take(n) > 0 {
		return 0, errTooMuch
	}
	return n, err
}

func (c *countedConn) Write(p []byte) (int, error) {
	n, err := c.Conn.Write(p)
	c.server.meter.add(n)
	return n, err
}

func (c *countedConn) Close() error {
	c.once.Do(func() {
		c.server.conns.Add(-1)
		if c.source != "" {
			c.server.perAddr.done(c.source)
		}
	})
	return c.Conn.Close()
}

func limitSocket(conn net.Conn, size int) {
	if tcp, ok := conn.(*net.TCPConn); ok {
		tcp.SetReadBuffer(size)
		tcp.SetWriteBuffer(size)
	}
}

type connKey struct{}

func setSocketBuffers(r *http.Request, size int) {
	conn, _ := r.Context().Value(connKey{}).(net.Conn)
	if inner := counted(conn); inner != nil {
		limitSocket(inner.Conn, size)
	}
}

func counted(conn net.Conn) *countedConn {
	if secure, ok := conn.(*tls.Conn); ok {
		conn = secure.NetConn()
	}
	found, _ := conn.(*countedConn)
	return found
}
