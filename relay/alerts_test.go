package main

import (
	"bytes"
	"context"
	"encoding/json"
	"log"
	"net/http"
	"net/http/httptest"
	"os"
	"strings"
	"testing"
	"time"
)

// 每一种拒绝都数到了，日志里只有原因和次数。
func TestRefusalsAreCountedWithoutNames(t *testing.T) {
	b := startRelay(t, func(c *config) { c.pairWait = 100 * time.Millisecond })
	tag := newTag()
	for range 3 {
		b.login("wrong-code-000", b.host, tag, newKey()).expect("denied")
	}
	key := newKey()
	one, _ := b.join(tag, key)
	one.ws.WriteJSON(message{Type: "open", ID: "a", Device: newTag(), Kind: "main"})
	one.expect("refused")
	b.enter("no-such-token")

	var output bytes.Buffer
	log.SetOutput(&output)
	defer log.SetOutput(os.Stderr)
	b.server.report()
	text := output.String()
	for _, want := range []string{"signin:access=3", "open:offline=1", "session:unknown=1"} {
		if !strings.Contains(text, want) {
			t.Errorf("%s is missing in %s", want, text)
		}
	}
	for _, secret := range []string{"127.0.0.1", tag, "wrong-code", "no-such-token"} {
		if strings.Contains(text, secret) {
			t.Errorf("%s must not be logged: %s", secret, text)
		}
	}
	output.Reset()
	b.server.report()
	if strings.Contains(output.String(), "refused") {
		t.Errorf("a quiet minute has nothing to say: %s", output.String())
	}
}

// 对方说什么都不会多出一种原因。
func TestRefusalsCannotGrow(t *testing.T) {
	b := startRelay(t, nil)
	for index := range 15 {
		ws := b.login("test-code-0001", b.host, newTag())
		ws.expect("denied")
		other := b.login("wrong"+strings.Repeat("x", index), b.host, newTag(), newKey())
		other.expect("denied")
	}
	if kinds := b.server.refused.take(); len(kinds) != 2 || kinds["signin:access"] != 15 || kinds["signin:version"] != 15 {
		t.Fatal(kinds)
	}
}

func TestBlockingASourceIsNoticedOnce(t *testing.T) {
	b := startRelay(t, nil)
	for range maxFailures {
		b.login("wrong-code-000", b.host, newTag(), newKey()).expect("denied")
	}
	refused := b.server.refused.take()
	if refused["guess:blocked"] != 1 {
		t.Fatal(refused)
	}
	var watchman watchman
	now := time.Now()
	if alerts := watchman.look(now, sample{refused: refused}); len(alerts) != 1 || !strings.Contains(alerts[0], "试错 20 次") {
		t.Fatal(alerts)
	}
	if alerts := watchman.look(now.Add(time.Minute), sample{refused: refused}); len(alerts) != 0 {
		t.Fatal("told again too soon", alerts)
	}
	if alerts := watchman.look(now.Add(2*time.Hour), sample{refused: refused}); len(alerts) != 1 {
		t.Fatal("still going on, worth another word")
	}
}

func TestWhatIsWorthAnAlert(t *testing.T) {
	const gb = 1_000_000_000
	now := time.Now()
	// 平常的一天：偶尔有人填错，流量照平均走，名额用了一半。
	var calm watchman
	for minute := range 24 * 60 {
		seen := sample{
			refused: map[string]int64{"signin:access": 1, "open:offline": 40, "session:quota": 2}, limit: 5000 * gb, seats: 50, places: 100,
			traffic: serverUsage{Since: "2026-12-01", Bytes: int64(minute) * 5000 * gb / 30 / 24 / 60},
		}
		if alerts := calm.look(now.Add(time.Duration(minute)*time.Minute), seen); len(alerts) > 0 {
			t.Fatal(minute, alerts)
		}
	}

	check := func(name, want string, seen ...sample) {
		t.Helper()
		var watchman watchman
		var alerts []string
		for minute, seen := range seen {
			alerts = append(alerts, watchman.look(now.Add(time.Duration(minute)*time.Minute), seen)...)
		}
		if len(alerts) != 1 || !strings.Contains(alerts[0], want) {
			t.Errorf("%s: %q", name, alerts)
		}
	}
	// 换着地址猜，每个来源都没猜满。
	check("many sources", "很多不同的地方", sample{refused: map[string]int64{"signin:access": 90}}, sample{refused: map[string]int64{"redeem:access": 60, "meet:invite": 60}})
	check("shop key", "店铺", sample{refused: map[string]int64{"guess:shop": 1}})
	check("memory", "偏高", sample{memory: noBulk})
	check("memory is full", "快用完", sample{memory: shedding})
	check("places", "100 个用了 90 个", sample{seats: 90, places: 100})
	check("no trials left today", "今天的试用名额", sample{seats: 30, places: 100, refused: map[string]int64{"trial:full": 1}})
	check("most of the month", "80%", sample{limit: 5000 * gb, traffic: serverUsage{Bytes: 4000 * gb}})
	surge := make([]sample, 80)
	for minute := range surge {
		surge[minute] = sample{limit: 5000 * gb, traffic: serverUsage{Since: "a", Bytes: gb + int64(minute)*gb/2}}
	}
	check("surge", "涨得不正常", surge...)
	// 到了新的计费周期从头算，不是涨了。
	check("new month", "80%", sample{limit: 5000 * gb, traffic: serverUsage{Since: "a", Bytes: 4000 * gb}}, sample{limit: 5000 * gb, traffic: serverUsage{Since: "b"}})
}

func TestAlertsReachTheGroup(t *testing.T) {
	var got struct {
		Type    string `json:"msg_type"`
		Content struct {
			Text string `json:"text"`
		} `json:"content"`
	}
	answer := `{"code":0}`
	group := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		json.NewDecoder(r.Body).Decode(&got)
		w.Write([]byte(answer))
	}))
	if err := sendAlert(context.Background(), group.URL+"/hook/secret", "早早集市", []string{"一", "二"}); err != nil {
		t.Fatal(err)
	}
	if got.Type != "text" || got.Content.Text != "早早集市同步服务器提醒：一\n二" {
		t.Fatalf("%+v", got)
	}
	answer = `{"code":19024,"msg":"Key Words Not Found"}`
	if err := sendAlert(context.Background(), group.URL+"/hook/secret", "", []string{"一"}); err == nil || !strings.Contains(err.Error(), "19024") {
		t.Fatal(err)
	}
	// 地址就是钥匙，发不出去时也不能写进日志。
	group.Close()
	if err := sendAlert(context.Background(), group.URL+"/hook/secret", "", []string{"一"}); err == nil || strings.Contains(err.Error(), "secret") {
		t.Fatal(err)
	}
}
