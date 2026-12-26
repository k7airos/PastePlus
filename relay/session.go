package main

import (
	"crypto/tls"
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
	// 一边断开后，留给另一边收完最后几句话的时间。
	linger = 2 * time.Second
	// 这段时间里最多再收这么多。不设上限的话，一直灌的人可以在这 2 秒里不限速、不计流量。
	lingerBytes = 1 << 20
	// 今天的额度用完以后，文字还能传，只是慢。
	mainRateOverQuota = 8 << 10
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
	// 新电脑拿着连接码来加入。
	isPairing bool
	tokens    [2]string
	timer     *time.Timer
	// 两边各是谁，用来告诉它们哪一头慢了。
	seats [2]seatOwner
	// 每一边一共发了多少。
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

// settle 归还「等人」的名额：两边都到了，或者不等了。
func (s *session) settle() {
	s.settled.Do(func() {
		s.account.mu.Lock()
		s.account.pending--
		s.account.mu.Unlock()
	})
}

// release 归还全部名额。
func (s *session) release() {
	s.settle()
	s.released.Do(func() {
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
	_, release, ok := s.admit(w, r)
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
	if s.isPairing {
		time.AfterFunc(pairingTime, func() { s.close(closePolicy, "timeout") })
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
	defer s.end(to, from)
	watch := &watch{sender: sender}
	idle, wait := s.server.config.sessionIdle, s.server.config.writeWait
	for {
		from.SetReadDeadline(time.Now().Add(idle))
		start := time.Now()
		kind, reader, err := from.NextReader()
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

// end 在一个方向停下时调用。
//
// 不能马上把两边都关掉：另一边还没读走的内容会跟着连接一起消失，而最后一句往往正是断开的原因。
// 所以先告诉另一边，再把它还在发的收下来扔掉，直到它自己断开，最多等 linger 这么久。
func (s *session) end(to, from *websocket.Conn) {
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
			s.bill(n)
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
		s.carried[watch.sender].Add(int64(n))
		if n > 0 {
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

// bill 记在这份额度头上。免费试用的再合起来记一笔，和整台服务器一样，进出各算一次。
func (s *session) bill(n int) {
	s.account.charge(n)
	if s.account.isTrial() {
		s.server.meter.trials.Add(2 * int64(n))
	}
}

// charge 记账，返回为了不超速要歇多久。额度在传的途中用完的，大内容立刻断开。
func (s *session) charge(n int, limit *bucket) time.Duration {
	s.bill(n)
	s.server.forwarded.Add(int64(n))
	global := s.server.bandwidth.take(n)
	spent := s.account.spent()
	if spent == "" && s.isBulk && s.server.isLow(s.account) {
		spent = "closed"
	}
	if s.isBulk {
		if spent != "" {
			go s.close(closePolicy, spent)
			return time.Second
		}
		return max(global, s.account.bulkRate.take(n))
	}
	if s.isPairing && s.carried[0].Load()+s.carried[1].Load() > pairingBytes {
		go s.close(closePolicy, "limit")
		return time.Second
	}
	// 小消息算进总带宽，但不为它等待，免得大文件把文字堵住。
	if spent != "" {
		limit.setRate(mainRateOverQuota, mainRateOverQuota*4)
	}
	return limit.take(n)
}

// 限制系统替连接攒数据 ————————————————————————————————————————

// boundedListener 在接受连接时就限制总数和系统缓冲，还没说话的连接也占不了多少。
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
		if l.server.conns.Add(1) > l.server.maxConns || l.server.guard.at(noConnections) {
			l.server.conns.Add(-1)
			conn.Close()
			continue
		}
		limitSocket(conn, smallSocketBuffer)
		return &countedConn{Conn: conn, server: l.server}, nil
	}
}

type countedConn struct {
	net.Conn
	server *server
	once   sync.Once
}

func (c *countedConn) Read(p []byte) (int, error) {
	n, err := c.Conn.Read(p)
	c.server.meter.add(n)
	return n, err
}

func (c *countedConn) Write(p []byte) (int, error) {
	n, err := c.Conn.Write(p)
	c.server.meter.add(n)
	return n, err
}

func (c *countedConn) Close() error {
	c.once.Do(func() { c.server.conns.Add(-1) })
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
	if secure, ok := conn.(*tls.Conn); ok {
		conn = secure.NetConn()
	}
	if counted, ok := conn.(*countedConn); ok {
		limitSocket(counted.Conn, size)
	}
}
