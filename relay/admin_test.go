package main

import (
	"bytes"
	"encoding/json"
	"io"
	"log"
	"net/http"
	"os"
	"path/filepath"
	"strings"
	"sync"
	"testing"
	"time"
)

// refund 停用一个，和店铺退款后做的一样，只是时间可以自己定。
func (s *shop) refund(code string, now time.Time) {
	s.t.Helper()
	if err := editCodes(s.config.codesFile, func(file *codeFile) error {
		if file.disable(code) == "" {
			s.t.Fatal("not listed")
		}
		return nil
	}); err != nil {
		s.t.Fatal(err)
	}
	s.modified = time.Time{}
	if err := s.readList(now); err != nil {
		s.t.Fatal(err)
	}
}

func TestRefundsTakeBackOnlyTheirOwnDays(t *testing.T) {
	now := time.Now().Truncate(time.Second)
	first, second, third := newCode(), newCode(), newCode()
	open := func() (*shop, string) {
		s := openShop(t, codeEntry{Name: "a", Hash: hashCode(first), Days: 30}, codeEntry{Name: "b", Hash: hashCode(second), Days: 365}, codeEntry{Name: "c", Hash: hashCode(third), Days: 30})
		trial, _, _ := s.trial("203.0.113.7", now)
		s.redeem(first, trial, false, now) // 试用 14 天，接 30 天
		s.redeem(second, first, true, now) // 再接 365 天
		s.expect(second, now, 409, "")
		return s, trial
	}

	// 退掉后买的：回到先买的那一个，手里是哪个码都一样。
	s, trial := open()
	s.refund(second, after(now, 10))
	for _, code := range []string{trial, first, second} {
		s.expect(code, after(now, 10), 34, "")
		s.expect(code, after(now, 44), 0, "expired")
	}
	// 重启、再停用一次，都不会再扣。之后还能照常续费。
	s = s.reopen()
	s.refund(second, after(now, 11))
	s.expect(second, after(now, 11), 33, "")
	if term, refusal := s.redeem(third, second, true, after(now, 11)); refusal != "" || term.Until != now.Unix()+74*daySeconds {
		t.Fatal(term, refusal)
	}
	s.expect(first, after(now, 11), 63, "")

	// 退掉先买的：用过的 6 天不追回，没用的 24 天从后面扣掉，后买的照样能用。
	s, trial = open()
	s.refund(first, after(now, 20))
	for _, code := range []string{trial, first, second} {
		s.expect(code, after(now, 20), 365, "")
	}
	// 两个都退掉，试用也早就过了。
	s.refund(second, after(now, 21))
	s.expect(second, after(now, 21), -7, "expired")

	// 两个都退掉的时候，试用还没用完：接着试用。
	s, _ = open()
	s.refund(first, after(now, 1))
	s.refund(second, after(now, 1))
	s.expect(second, after(now, 1), 13, "")

	// 没有别的可用：直接停掉。没用过的也一样。
	s = openShop(t, codeEntry{Name: "a", Hash: hashCode(first), Days: 30}, codeEntry{Name: "b", Hash: hashCode(second), Days: 30})
	s.redeem(first, "", false, now)
	for _, code := range []string{first, second} {
		s.refund(code, now)
		if _, refusal := s.left(code, now); refusal != "access" {
			t.Fatal(refusal)
		}
	}
	if _, paid, _ := s.count(now); paid != 0 {
		t.Fatal(paid)
	}
}

func TestShopInterface(t *testing.T) {
	key := strings.Repeat("k", minAdminKey)
	folder := t.TempDir()
	b := startRelay(t, func(c *config) {
		c.code, c.codesFile, c.usageFile, c.adminKey = "", filepath.Join(folder, "codes.json"), filepath.Join(folder, "usage.json"), key
		if err := writeFile(c.codesFile, codeFile{[]codeEntry{{Name: "friend", Hash: hashCode("FRIEND-CODE-1234")}}}); err != nil {
			t.Fatal(err)
		}
	})
	call := func(key, path, body string) (int, adminResult) {
		t.Helper()
		request, _ := http.NewRequest("POST", "http://"+b.host+path, bytes.NewBufferString(body))
		request.Header.Set("Authorization", "Bearer "+key)
		response, err := http.DefaultClient.Do(request)
		if err != nil {
			t.Fatal(err)
		}
		defer response.Body.Close()
		var result adminResult
		data, _ := io.ReadAll(response.Body)
		json.Unmarshal(data, &result)
		return response.StatusCode, result
	}
	status, made := call(key, "/v1/admin/codes", `{"name":"year","days":365,"count":3}`)
	if status != 200 || len(made.Codes) != 3 {
		t.Fatal(status, made)
	}
	// 马上就能用，停用后马上断开。
	device := b.login(made.Codes[0], b.host, newTag(), newKey())
	device.expect("ready")
	for range 2 {
		if status, result := call(key, "/v1/admin/codes/disable", `{"codes":["`+made.Codes[0]+`","AAAAA-AAAAA-AAAAA-AAAAA"]}`); status != 200 || strings.Join(result.Results, " ") != "off unknown" {
			t.Fatal(status, result)
		}
	}
	if last := device.expect0("denied"); last.Reason != "access" {
		t.Fatal(last)
	}
	for name, body := range map[string]string{
		"no count": `{"name":"year","days":365}`, "too many": `{"name":"year","days":365,"count":501}`, "no name": `{"count":1}`,
		"negative": `{"name":"x","days":-1,"count":1}`, "unknown field": `{"name":"x","count":1,"dailyMB":0}`, "not json": `x`,
		"too long": `{"name":"` + strings.Repeat("x", maxAdminBody) + `","count":1}`,
	} {
		if status, _ := call(key, "/v1/admin/codes", body); status != 400 {
			t.Fatal(name, status)
		}
	}
	if status, _ := call(key, "/v1/admin/codes/disable", `{"codes":[]}`); status != 400 {
		t.Fatal(status)
	}

	// 同时改名单，谁的也不丢；命令行也走同一把锁。
	var group sync.WaitGroup
	for range 8 {
		group.Go(func() { call(key, "/v1/admin/codes", `{"name":"many","days":30,"count":5}`) })
		group.Go(func() {
			editCodes(filepath.Join(folder, "codes.json"), func(file *codeFile) error { file.generate(codeEntry{Name: "cli"}, 5, true); return nil })
		})
	}
	group.Wait()
	file, err := readCodes(filepath.Join(folder, "codes.json"))
	if err != nil || len(file.Codes) != 1+3+80 {
		t.Fatal(len(file.Codes), err)
	}
	if data, _ := os.ReadFile(filepath.Join(folder, "codes.json")); strings.Contains(string(data), made.Codes[1]) {
		t.Fatal("the list must only hold hashes")
	}

	// 钥匙不对的进不来，猜多了连对的也先不让进。
	for range maxFailures {
		if status, _ := call("wrong", "/v1/admin/codes", `{"name":"x","count":1}`); status != 401 {
			t.Fatal(status)
		}
	}
	if status, _ := call(key, "/v1/admin/codes", `{"name":"x","count":1}`); status != 429 {
		t.Fatal(status)
	}
}

// 店铺查有没有用过：进门的规矩和停用一样，只回答三种状态，不打扰正在用的人，日志里没有码。
func TestShopAsksWhetherCodesWereUsed(t *testing.T) {
	key := strings.Repeat("k", minAdminKey)
	used, fresh := newCode(), newCode()
	entries := []codeEntry{{Name: "used", Hash: hashCode(used), Days: 365}, {Name: "fresh", Hash: hashCode(fresh), Days: 365}}
	call := func(b *bench, key, body string) (int, string) {
		t.Helper()
		request, _ := http.NewRequest("POST", "http://"+b.host+"/v1/admin/codes/status", strings.NewReader(body))
		if key != "" {
			request.Header.Set("Authorization", "Bearer "+key)
		}
		response, err := http.DefaultClient.Do(request)
		if err != nil {
			t.Fatal(err)
		}
		defer response.Body.Close()
		data, _ := io.ReadAll(response.Body)
		return response.StatusCode, strings.TrimSpace(string(data))
	}
	ask := func(codes ...string) string {
		data, _ := json.Marshal(map[string][]string{"codes": codes})
		return string(data)
	}
	var logged bytes.Buffer
	log.SetOutput(&logged)
	defer log.SetOutput(os.Stderr)

	b := listed(t, func(c *config) { c.adminKey = key }, entries...)
	device := b.login(used, b.host, newTag(), newKey())
	device.expect("ready")
	question := ask(fresh, used, "AAAAA-AAAAA-AAAAA-AAAAA", used)
	for range 3 {
		if status, answer := call(b, key, question); status != 200 || answer != `{"results":["unused","used","unknown","used"]}` {
			t.Fatal(status, answer)
		}
	}
	device.ws.WriteJSON(message{Type: "ping"})
	device.expect0("pong")

	// 一次最多 500 个。
	many := make([]string, maxAdminCodes)
	for index := range many {
		many[index] = fresh
	}
	if status, answer := call(b, key, ask(many...)); status != 200 || strings.Count(answer, `"unused"`) != maxAdminCodes {
		t.Fatal(status, answer)
	}
	for name, body := range map[string]string{"none": ask(), "too many": ask(append(many, fresh)...), "not json": "x", "unknown field": `{"codes":["x"],"usage":true}`} {
		if status, _ := call(b, key, body); status != 400 {
			t.Fatal(name, status)
		}
	}

	// 没有钥匙、钥匙不对的都进不来，和停用一起算猜错的次数。
	for index := range maxFailures {
		if status, answer := call(b, []string{"", "wrong"}[index%2], question); status != 401 || strings.Contains(answer, "used") {
			t.Fatal(status, answer)
		}
	}
	if status, _ := call(b, key, question); status != 429 {
		t.Fatal(status)
	}
	// 来源不对的，有钥匙也当作没有这个地址。
	elsewhere := listed(t, func(c *config) { c.adminKey, c.adminFrom = key, must(parsePrefixes("203.0.113.7")) }, entries...)
	if status, answer := call(elsewhere, key, question); status != 404 || strings.Contains(answer, "used") {
		t.Fatal(status, answer)
	}
	for _, secret := range []string{used, fresh, hashCode(used), hashCode(fresh)} {
		if strings.Contains(logged.String(), secret) {
			t.Fatal("a code was logged")
		}
	}
}

func TestShopInterfaceIsOffByDefault(t *testing.T) {
	b := startRelay(t, nil)
	for path, body := range map[string]string{"": `{"name":"x","count":1}`, "/disable": `{"codes":["x"]}`, "/status": `{"codes":["x"]}`} {
		response, err := http.Post("http://"+b.host+"/v1/admin/codes"+path, "application/json", strings.NewReader(body))
		if err != nil || response.StatusCode != 404 {
			t.Fatal(path, response, err)
		}
	}
}
