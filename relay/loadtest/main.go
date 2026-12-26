// loadtest 给中继施压：先挂上大量连接，再看小消息的延迟、大内容的速度，最后模拟只发不收的滥用。
//
//	go run ./loadtest -relay ws://127.0.0.1:8080 -code … -devices 2000 -mode idle|text|bulk|abuse
//
// 中继要放宽额度：-devices 100000 -per-address 100000 -daily-mb 0 -rate-kbps 0
package main

import (
	"crypto/ed25519"
	"crypto/rand"
	"crypto/tls"
	"encoding/binary"
	"encoding/hex"
	"flag"
	"fmt"
	"log"
	"net/http"
	"net/url"
	"os"
	"runtime"
	"slices"
	"sync"
	"sync/atomic"
	"time"

	"github.com/gorilla/websocket"
)

type message map[string]any

var (
	relay   = flag.String("relay", "ws://127.0.0.1:8080", "")
	codes   = flag.Int("codes", 1, "spread devices over this many codes: code-0, code-1…")
	code    = flag.String("code", "", "")
	devices = flag.Int("devices", 1000, "")
	bulks   = flag.Int("bulks", 50, "large transfers at the same time")
	mode    = flag.String("mode", "idle", "")
	seconds = flag.Int("seconds", 10, "")
	pool    sync.Pool
	dialer  = websocket.Dialer{HandshakeTimeout: 40 * time.Second, WriteBufferPool: &pool, ReadBufferSize: 1024, WriteBufferSize: 4096, TLSClientConfig: &tls.Config{InsecureSkipVerify: true}}
)

type device struct {
	ws     *websocket.Conn
	tag    string
	in     chan message
	writes sync.Mutex
}

func (d *device) send(m message) { d.writes.Lock(); d.ws.WriteJSON(m); d.writes.Unlock() }

func login(key ed25519.PrivateKey, code string) (*device, error) {
	ws, _, err := dialer.Dial(*relay+"/v1/control", nil)
	if err != nil {
		return nil, err
	}
	var m message
	if err := ws.ReadJSON(&m); err != nil {
		return nil, err
	}
	host, _ := url.Parse(*relay)
	raw := make([]byte, 16)
	rand.Read(raw)
	tag := hex.EncodeToString(raw)
	nonce, _ := hex.DecodeString(m["nonce"].(string))
	text := append(append([]byte("pasteplus-relay-v1\n"+host.Hostname()+"\n"), nonce...), tag...)
	ws.WriteJSON(message{"type": "auth", "v": 1, "access": code, "spaces": []message{{
		"key": hex.EncodeToString(key.Public().(ed25519.PublicKey)), "device": tag, "sig": hex.EncodeToString(ed25519.Sign(key, text)),
	}}})
	d := &device{ws: ws, tag: tag, in: make(chan message, 16)}
	if err := ws.ReadJSON(&m); err != nil || m["type"] != "ready" {
		return nil, fmt.Errorf("not signed in: %v %v", m, err)
	}
	go func() {
		defer close(d.in)
		for {
			var m message
			if ws.ReadJSON(&m) != nil {
				return
			}
			switch m["type"] {
			case "session", "incoming", "refused":
				d.in <- m
			}
		}
	}()
	go func() {
		for {
			time.Sleep(30 * time.Second)
			d.send(message{"type": "ping"})
		}
	}()
	return d, nil
}

func enter(token any) *websocket.Conn {
	ws, _, err := dialer.Dial(*relay+"/v1/session", http.Header{"Authorization": {"Bearer " + token.(string)}})
	if err != nil {
		return nil
	}
	return ws
}

func connect(a, b *device, kind string) (*websocket.Conn, *websocket.Conn, string) {
	a.send(message{"type": "open", "id": "1", "space": 0, "device": b.tag, "kind": kind})
	reply := <-a.in
	if reply["type"] != "session" {
		return nil, nil, fmt.Sprint(reply["reason"])
	}
	other := make(chan *websocket.Conn)
	go func() { other <- enter((<-b.in)["token"]) }()
	left := enter(reply["token"])
	return left, <-other, ""
}

func main() {
	flag.Parse()
	pairs := make([][2]*device, *devices/2)
	links := make([][2]*websocket.Conn, *devices/2)
	var failed atomic.Int64
	var group sync.WaitGroup
	gate := make(chan struct{}, 200)
	start := time.Now()
	for i := range pairs {
		gate <- struct{}{}
		group.Go(func() {
			defer func() { <-gate }()
			_, key, _ := ed25519.GenerateKey(rand.Reader)
			access := *code
			if *codes > 1 {
				access = fmt.Sprintf("load-test-code-%d", i%*codes)
			}
			one, err1 := login(key, access)
			two, err2 := login(key, access)
			if err1 != nil || err2 != nil {
				if failed.Add(1) == 1 {
					log.Print(err1, err2)
				}
				return
			}
			pairs[i] = [2]*device{one, two}
			links[i][0], links[i][1], _ = connect(one, two, "main")
			if links[i][0] == nil || links[i][1] == nil {
				failed.Add(1)
			}
		})
	}
	group.Wait()
	fmt.Printf("%d devices, %d pairs failed, %.1f s\n", *devices, failed.Load(), time.Since(start).Seconds())
	if failed.Load() == int64(len(pairs)) {
		os.Exit(1)
	}
	duration := time.Duration(*seconds) * time.Second
	switch *mode {
	case "text":
		text(links, duration)
	case "bulk", "abuse":
		large(pairs, links, duration, *mode == "abuse")
	default:
		time.Sleep(duration)
	}
}

// text 每秒发 2000 条 1 KB 的消息。
func text(links [][2]*websocket.Conn, duration time.Duration) {
	var mu sync.Mutex
	var waits []float64
	for _, link := range links {
		if link[1] == nil {
			continue
		}
		go func() {
			for {
				_, data, err := link[1].ReadMessage()
				if err != nil {
					return
				}
				waited := float64(time.Now().UnixNano()-int64(binary.BigEndian.Uint64(data))) / 1e6
				mu.Lock()
				waits = append(waits, waited)
				mu.Unlock()
			}
		}()
	}
	n := 0
	for end := time.Now().Add(duration); time.Now().Before(end); time.Sleep(10 * time.Millisecond) {
		for range 20 {
			if ws := links[(n*7919)%len(links)][0]; ws != nil {
				data := make([]byte, 1024)
				binary.BigEndian.PutUint64(data, uint64(time.Now().UnixNano()))
				ws.WriteMessage(websocket.BinaryMessage, data)
			}
			n++
		}
	}
	mu.Lock()
	slices.Sort(waits)
	fmt.Printf("text: %d messages, median %.2f ms, p99 %.2f ms\n", len(waits), waits[len(waits)/2], waits[len(waits)*99/100])
}

// large 大内容能传多快。滥用时只发不收，而且平时连接也一起灌。
func large(pairs [][2]*device, links [][2]*websocket.Conn, duration time.Duration, isAbuse bool) {
	var received, sent, refused, started atomic.Int64
	push := func(ws *websocket.Conn) {
		block := make([]byte, 256<<10)
		for ws.WriteMessage(websocket.BinaryMessage, block) == nil {
			sent.Add(int64(len(block)))
		}
	}
	for i := range min(*bulks, len(pairs)) {
		if pairs[i][0] == nil {
			continue
		}
		go func() {
			left, right, reason := connect(pairs[i][0], pairs[i][1], "bulk")
			if reason != "" || left == nil || right == nil {
				refused.Add(1)
				return
			}
			started.Add(1)
			go push(left)
			if isAbuse {
				// 一直连着但不读。没有人引用的连接会被回收、断开，那就不是在测这个了。
				time.Sleep(duration)
				runtime.KeepAlive(right)
				return
			}
			for {
				_, reader, err := right.NextReader()
				if err != nil {
					return
				}
				buffer := make([]byte, 32<<10)
				for {
					n, err := reader.Read(buffer)
					received.Add(int64(n))
					if err != nil {
						break
					}
				}
			}
		}()
	}
	if isAbuse {
		for _, link := range links {
			if link[0] != nil {
				go push(link[0])
			}
		}
	}
	time.Sleep(duration)
	fmt.Printf("%s: %d started, %d refused, pushed %d MB, received %.0f MB/s\n", *mode, started.Load(), refused.Load(), sent.Load()>>20,
		float64(received.Load())/duration.Seconds()/1e6)
}
