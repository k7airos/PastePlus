package main

import (
	"bytes"
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"log"
	"maps"
	"net/http"
	"net/url"
	"slices"
	"strings"
	"sync"
	"time"
)

// tally 数每一种拒绝发生了几次，写进每分钟的日志。
//
// 只有原因和次数，没有地址、设备和准入码。键都是代码里写好的字，对方说什么都不会多出一种，所以不占内存。
type tally struct {
	mu sync.Mutex
	m  map[string]int64
}

func (t *tally) add(where, reason string) {
	t.mu.Lock()
	defer t.mu.Unlock()
	if t.m == nil {
		t.m = map[string]int64{}
	}
	t.m[where+":"+reason]++
}

// take 取走这一分钟的，从头数。
func (t *tally) take() map[string]int64 {
	t.mu.Lock()
	defer t.mu.Unlock()
	taken := t.m
	t.m = nil
	return taken
}

func describe(refused map[string]int64) string {
	var parts []string
	for _, key := range slices.Sorted(maps.Keys(refused)) {
		parts = append(parts, fmt.Sprintf("%s=%d", key, refused[key]))
	}
	return strings.Join(parts, " ")
}

const (
	// 十分钟里一共猜错这么多次，就算每个来源都没猜满次数，也是有人在换着地址试。
	manyGuesses = 200
	// 一小时用掉的，是平均摊到每小时的几倍才算不正常。
	surgeFactor = 3
	// 整台服务器的流量、试用名额用到百分之几时提醒。
	trafficAlertAt = 80
	placesAlertAt  = 90
)

// sample 是每分钟看到的一眼。
type sample struct {
	refused       map[string]int64
	memory        pressure
	traffic       serverUsage
	limit         int64
	seats, places int64
}

// watchman 看每分钟的数字，不对劲时说一声。同一件事隔一阵子才再说。
type watchman struct {
	guesses [10]int64
	traffic [60]int64
	since   string
	minute  int
	told    map[string]time.Time
}

func (w *watchman) look(now time.Time, seen sample) (alerts []string) {
	tell := func(kind string, quiet time.Duration, format string, values ...any) {
		if last, isTold := w.told[kind]; isTold && now.Sub(last) < quiet {
			return
		}
		if w.told == nil {
			w.told = map[string]time.Time{}
		}
		w.told[kind] = now
		alerts = append(alerts, fmt.Sprintf(format, values...))
	}

	w.guesses[w.minute%len(w.guesses)] = seen.refused["signin:access"] + seen.refused["redeem:access"] + seen.refused["meet:invite"]
	var guesses int64
	for _, count := range w.guesses {
		guesses += count
	}
	if sources := seen.refused["guess:blocked"]; sources > 0 {
		tell("guess", time.Hour, "有人在反复试卡号或连接码，已经挡住 %d 个来源，最近十分钟一共试错 %d 次。", sources, guesses)
	} else if guesses >= manyGuesses {
		tell("guess", time.Hour, "最近十分钟卡号或连接码一共试错 %d 次，来自很多不同的地方。", guesses)
	}
	if seen.refused["guess:shop"] > 0 {
		tell("shop", time.Hour, "有人在试店铺用的那把钥匙，已经挡住。店铺自己连不上的话，核对一下两边填的是不是同一把。")
	}

	switch {
	case seen.memory >= noConnections:
		tell("full", time.Hour, "内存快用完了，已经不接新的连接。")
	case seen.memory >= noBulk:
		tell("memory", 6*time.Hour, "内存用得偏高，先不开始新的大文件，文字照常。")
	}

	// 换了计费周期，从头比。
	if w.since != seen.traffic.Since {
		w.since, w.traffic = seen.traffic.Since, [60]int64{}
	}
	hourAgo := &w.traffic[w.minute%len(w.traffic)]
	if used := seen.traffic.Bytes - *hourAgo; seen.limit > 0 {
		if *hourAgo > 0 && used >= seen.limit/(30*24)*surgeFactor {
			tell("surge", 6*time.Hour, "流量涨得不正常：最近一小时用了 %.1f GB，照这样 %.0f 小时后这个月的就用完了。", float64(used)/1e9, float64(max(0, seen.limit-seen.traffic.Bytes))/float64(used))
		}
		if seen.traffic.Bytes >= seen.limit/100*trafficAlertAt {
			tell("traffic", 24*time.Hour, "这个月的流量用了 %d%%。到 %d%% 会停掉图片和文件，用完就全部断开。", seen.traffic.Bytes/(seen.limit/100), lowAt)
		}
	}
	*hourAgo = seen.traffic.Bytes
	w.minute++

	if seen.places > 0 && seen.seats*100 >= seen.places*placesAlertAt {
		tell("places", 24*time.Hour, "试用名额快满了：%d 个用了 %d 个。满了以后，新来的人开不了试用。", seen.places, seen.seats)
	} else if seen.refused["trial:full"] > 0 {
		tell("today", 24*time.Hour, "今天的试用名额发完了，有人没领到，明天恢复。")
	}
	return alerts
}

var alertClient = &http.Client{Timeout: 10 * time.Second}

// sendAlert 发到飞书群的机器人。只有上面那些话，没有地址、设备和准入码。
func sendAlert(ctx context.Context, webhook, name string, alerts []string) error {
	text := "同步服务器提醒：" + strings.Join(alerts, "\n")
	if name != "" {
		text = name + text
	}
	body, err := json.Marshal(map[string]any{"msg_type": "text", "content": map[string]string{"text": text}})
	if err != nil {
		return err
	}
	request, err := http.NewRequestWithContext(ctx, http.MethodPost, webhook, bytes.NewReader(body))
	if err != nil {
		return errors.New("the address is not valid")
	}
	request.Header.Set("Content-Type", "application/json")
	response, err := alertClient.Do(request)
	if err != nil {
		// 原来的错误里带着整个地址，拿到地址的人就能往群里发消息，不能写进日志。
		if failure := (*url.Error)(nil); errors.As(err, &failure) {
			err = failure.Err
		}
		return err
	}
	defer response.Body.Close()
	// 飞书不收时也可能回 200，原因在 code 里。
	var answer struct {
		Code int `json:"code"`
	}
	json.NewDecoder(io.LimitReader(response.Body, 16<<10)).Decode(&answer)
	if response.StatusCode/100 != 2 || answer.Code != 0 {
		return fmt.Errorf("answered %d, code %d", response.StatusCode, answer.Code)
	}
	return nil
}

// watch 每分钟看一次，有事就发出去。发得慢也不耽误别的。
func (s *server) watch(now time.Time, seen sample) {
	alerts := s.watchman.look(now, seen)
	for _, alert := range alerts {
		log.Printf("alert: %s", alert)
	}
	if s.config.alertWebhook == "" || len(alerts) == 0 {
		return
	}
	go func() {
		if err := sendAlert(context.Background(), s.config.alertWebhook, s.config.name, alerts); err != nil {
			log.Printf("alert not sent: %v", err)
		}
	}()
}
