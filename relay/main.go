// pasteplus-relay 让不在同一个网络里的设备也能同步：把两台设备的连接接在一起，只搬密文。
//
// 设备之间的加密在它们自己手里，这里没有任何钥匙。内容不落盘，也不排队。
package main

import (
	"context"
	"crypto/tls"
	"errors"
	"flag"
	"fmt"
	"log"
	"net"
	"net/http"
	"os"
	"os/signal"
	"runtime/debug"
	"slices"
	"strconv"
	"strings"
	"sync"
	"syscall"
	"time"

	"golang.org/x/crypto/acme"
	"golang.org/x/crypto/acme/autocert"
)

func main() {
	log.SetFlags(log.LstdFlags | log.LUTC)
	if len(os.Args) > 1 && os.Args[1] == "code" {
		if err := addCodes(os.Args[2:]); err != nil {
			log.Fatal(err)
		}
		return
	}
	if err := serve(os.Args[1:]); err != nil {
		log.Fatal(err)
	}
}

// text 和 number 先看环境变量，再给命令行覆盖，放在容器里也好配置。
func text(flags *flag.FlagSet, target *string, name, fallback, help string) {
	if value, ok := os.LookupEnv(variable(name)); ok {
		fallback = value
	}
	flags.StringVar(target, name, fallback, help+" ["+variable(name)+"]")
}

func number(flags *flag.FlagSet, target *int64, name string, fallback int64, help string) {
	if value, ok := os.LookupEnv(variable(name)); ok {
		parsed, err := strconv.ParseInt(value, 10, 64)
		if err != nil {
			log.Fatalf("%s: %v", variable(name), err)
		}
		fallback = parsed
	}
	flags.Int64Var(target, name, fallback, help+" ["+variable(name)+"]")
}

func toggle(flags *flag.FlagSet, target *bool, name, help string) {
	fallback, _ := strconv.ParseBool(os.Getenv(variable(name)))
	flags.BoolVar(target, name, fallback, help+" ["+variable(name)+"]")
}

func variable(name string) string {
	return "RELAY_" + strings.ToUpper(strings.ReplaceAll(name, "-", "_"))
}

func serve(arguments []string) error {
	c := &config{pairWait: 12 * time.Second, controlIdle: 90 * time.Second, sessionIdle: 90 * time.Second, writeWait: 45 * time.Second}
	var listen, certificate, key, certificates, directory, adminFrom string
	var memoryMB, perAddress int64
	flags := flag.NewFlagSet("pasteplus-relay", flag.ExitOnError)
	text(flags, &listen, "listen", ":8080", "address to listen on")
	text(flags, &certificate, "tls-cert", "", "certificate file, if you do not use -auto-tls")
	text(flags, &key, "tls-key", "", "certificate key file")
	text(flags, &certificates, "auto-tls", "", "get and renew a free certificate for -host and keep it in this folder; port 443 must be reachable")
	text(flags, &directory, "acme-directory", acme.LetsEncryptURL, "certificate authority used by -auto-tls")
	text(flags, &c.host, "host", "", "public host name clients connect to, for example relay.example.com")
	text(flags, &c.codesFile, "codes", "", "access list, one code per user (see: pasteplus-relay code)")
	text(flags, &c.code, "code", "", "a single access code shared by all your devices")
	text(flags, &c.adminKey, "admin-key", "", "lets a shop create codes, check whether they have been used and turn them off over HTTPS; at least 32 characters, empty for off")
	text(flags, &adminFrom, "admin-from", "", "addresses that may use -admin-key, separated by commas, for example 203.0.113.7 or 203.0.113.0/24; everyone else gets 404, empty for anyone")
	text(flags, &c.alertWebhook, "alert-webhook", "", "Feishu or Lark group bot address that gets a message when something looks wrong, empty for log only")
	toggle(flags, &c.open, "open", "let anyone in without a code; quotas then apply per address")
	text(flags, &c.usageFile, "usage", "", "file that keeps daily and monthly traffic per code")
	toggle(flags, &c.trustProxy, "trust-proxy", "take the client address from X-Forwarded-For")
	number(flags, &c.dailyMB, "daily-mb", 1024, "traffic per code per day, 0 for no limit")
	number(flags, &c.monthlyMB, "monthly-mb", 0, "traffic per code per calendar month, 0 for no limit")
	number(flags, &c.serverMonthlyGB, "server-monthly-gb", 0, "traffic of this whole server per billing month, in and out added together; it stops before going over, 0 for no limit")
	number(flags, &c.serverMonthlyDay, "server-monthly-day", 1, "day of the month your provider resets the traffic, 1-28")
	text(flags, &c.name, "name", "", "a name for this relay, shown in PastePlus")
	number(flags, &c.rateKBps, "rate-kbps", 2048, "large-content speed per code in KB/s, 0 for no limit")
	number(flags, &c.devices, "devices", 8, "devices online at the same time per code")
	number(flags, &c.trialDays, "trial-days", 0, "offer a free trial of this many days without a code, 0 for none; all trials together get at most 30% of -server-monthly-gb")
	number(flags, &c.trialsPerDay, "trials-per-day", 30, "most free trials started per day")
	number(flags, &c.trialsMax, "trials-max", 100, "most free trials in use at the same time, 0 for no limit; one that nobody uses for 3 days, runs out or turns into a paid code makes room")
	number(flags, &c.autoMB, "auto-mb", 10, "content above this size asks before it is sent through the relay")
	number(flags, &c.transferMB, "transfer-mb", 100, "largest single copy clients may send through the relay")
	number(flags, &c.bandwidthMbps, "bandwidth-mbps", 0, "total large-content speed of this server, 0 for no limit")
	number(flags, &perAddress, "per-address", 128, "connections per client address")
	number(flags, &memoryMB, "memory-mb", 0, "memory this process may use, 0 to detect")
	flags.Parse(arguments)

	if c.alertWebhook != "" && !strings.HasPrefix(c.alertWebhook, "https://") {
		return errors.New("-alert-webhook must start with https://")
	}
	c.host = hostName(c.host)
	c.perAddress = int(perAddress)
	c.memory = memoryMB << 20
	if c.memory <= 0 {
		c.memory = availableMemory()
	}
	if c.open && (c.code != "" || c.codesFile != "") {
		return errors.New("-open cannot be combined with -code or -codes")
	}
	if !c.open && c.code == "" && c.codesFile == "" {
		return errors.New("set -code or -codes so strangers cannot use your bandwidth, or pass -open to let anyone in")
	}
	if c.code != "" && len(c.code) < 12 {
		return errors.New("-code must have at least 12 characters")
	}
	if c.adminKey != "" && (len(c.adminKey) < minAdminKey || c.codesFile == "" || c.usageFile == "") {
		return fmt.Errorf("-admin-key must have at least %d characters and needs -codes and -usage", minAdminKey)
	}
	var err error
	if c.adminFrom, err = parsePrefixes(adminFrom); err != nil {
		return err
	}
	if c.memory < 96<<20 {
		return errors.New("at least 96 MB of memory is needed")
	}
	if c.host == "" {
		log.Print("warning: -host is not set, so sign-ins are not tied to this server's name")
	}
	if c.serverMonthlyGB > 0 && c.usageFile == "" {
		return errors.New("-server-monthly-gb needs -usage, otherwise a restart would forget what was used")
	}
	if c.trialDays > 0 && (c.open || c.usageFile == "") {
		return errors.New("-trial-days needs -usage, otherwise a restart would forget the trials, and does nothing with -open")
	}
	if certificates != "" && c.host == "" {
		return errors.New("-auto-tls needs -host")
	}
	// 垃圾回收在到顶之前就更勤快一些。
	debug.SetMemoryLimit(c.memory * 6 / 10)

	s, err := newServer(c)
	if err != nil {
		return err
	}
	inner, err := net.Listen("tcp", listen)
	if err != nil {
		return err
	}
	var listener net.Listener = boundedListener{inner, s}
	switch {
	case certificates != "":
		listener = tls.NewListener(listener, automaticTLS(certificates, directory, c.host))
	case certificate != "" || key != "":
		loader := &certificateLoader{certificate: certificate, key: key}
		if _, err := loader.get(nil); err != nil {
			return err
		}
		listener = tls.NewListener(listener, &tls.Config{MinVersion: tls.VersionTLS12, GetCertificate: loader.get, NextProtos: []string{"http/1.1"}})
	}
	web := newWebServer(s)

	ctx, stop := signal.NotifyContext(context.Background(), os.Interrupt, syscall.SIGTERM)
	defer stop()
	stopped := make(chan struct{})
	go func() {
		s.run(ctx)
		web.Close()
		close(stopped)
	}()
	log.Printf("listening on %s, memory %d MB, at most %d connections and %d large transfers", inner.Addr(), c.memory>>20, s.maxConns, s.maxBulks)
	if err := web.Serve(listener); !errors.Is(err, http.ErrServerClosed) {
		return err
	}
	<-stopped
	return nil
}

// automaticTLS 自己申请和续期证书。放在中继里做，不在前面另加反向代理：那样多出来的一层不归 memoryGuard 管，
// 压测时先被撑爆的就是它。
func automaticTLS(folder, directory, host string) *tls.Config {
	manager := &autocert.Manager{
		Prompt: autocert.AcceptTOS, Cache: autocert.DirCache(folder), HostPolicy: autocert.HostWhitelist(host),
		Client: &acme.Client{DirectoryURL: directory},
	}
	return &tls.Config{MinVersion: tls.VersionTLS12, GetCertificate: manager.GetCertificate, NextProtos: []string{"http/1.1", acme.ALPNProto}}
}

func newWebServer(s *server) *http.Server {
	web := &http.Server{
		Handler:           s.handler(),
		ReadHeaderTimeout: 10 * time.Second,
		IdleTimeout:       10 * time.Second,
		MaxHeaderBytes:    8 << 10,
		TLSNextProto:      map[string]func(*http.Server, *tls.Conn, http.Handler){},
		ConnContext: func(ctx context.Context, conn net.Conn) context.Context {
			return context.WithValue(ctx, connKey{}, conn)
		},
		// 握手失败之类的日志里带着来源地址，不记。
		ErrorLog: log.New(discard{}, "", 0),
	}
	// 普通请求答完就断开，不留着占位置。WebSocket 不受影响。
	web.SetKeepAlivesEnabled(false)
	return web
}

type discard struct{}

func (discard) Write(p []byte) (int, error) { return len(p), nil }

// certificateLoader 证书续期后自动换上新的，不用重启、不断开任何人。
type certificateLoader struct {
	certificate, key string

	mu       sync.Mutex
	loaded   *tls.Certificate
	modified time.Time
	checked  time.Time
}

func (l *certificateLoader) get(*tls.ClientHelloInfo) (*tls.Certificate, error) {
	l.mu.Lock()
	defer l.mu.Unlock()
	if l.loaded != nil && time.Since(l.checked) < time.Minute {
		return l.loaded, nil
	}
	l.checked = time.Now()
	info, err := os.Stat(l.certificate)
	if err == nil && (l.loaded == nil || !info.ModTime().Equal(l.modified)) {
		var pair tls.Certificate
		if pair, err = tls.LoadX509KeyPair(l.certificate, l.key); err == nil {
			l.loaded, l.modified = &pair, info.ModTime()
		}
	}
	if l.loaded == nil {
		return nil, err
	}
	return l.loaded, nil
}

// addCodes 生成准入码，写进名单。准入码只在这里显示一次：一行一个，可以直接贴到店铺的自动发货里。
func addCodes(arguments []string) error {
	flags := flag.NewFlagSet("pasteplus-relay code", flag.ExitOnError)
	path := flags.String("file", "codes.json", "access list to add to")
	name := flags.String("name", "", "label, for example zhang; with -count a number is added")
	count := flags.Int("count", 1, "how many codes to create")
	days := flags.Int("days", 0, "valid for this many days, counted from the first use, 0 for no end")
	until := flags.String("until", "", "or valid through this date, for example 2027-03-01")
	daily := flags.Int64("daily-mb", -1, "traffic per day, -1 for the server default")
	monthly := flags.Int64("monthly-mb", -1, "traffic per month, -1 for the server default")
	devices := flags.Int("devices", 0, "devices online at the same time, 0 for the server default")
	disable := flags.String("disable", "", "turn off this code instead of adding any, for example after a refund")
	flags.Parse(arguments)
	if *disable != "" {
		var name string
		err := editCodes(*path, func(file *codeFile) error {
			if name = file.disable(*disable); name == "" {
				return fmt.Errorf("this code is not in %s", *path)
			}
			return nil
		})
		if err == nil {
			fmt.Fprintf(os.Stderr, "%q is off. A running relay picks it up within 10 seconds.\n", name)
		}
		return err
	}
	if *name == "" || *count < 1 || (*days > 0 && *until != "") {
		return errors.New("-name is required, -count must be at least 1, and only one of -days and -until can be used")
	}
	if _, err := time.Parse(time.DateOnly, *until); *until != "" && err != nil {
		return err
	}
	entry := codeEntry{Name: *name, Devices: *devices, Days: *days, Expires: *until}
	if *daily >= 0 {
		entry.DailyMB = daily
	}
	if *monthly >= 0 {
		entry.MonthlyMB = monthly
	}
	var codes []string
	err := editCodes(*path, func(file *codeFile) error {
		if *count == 1 && slices.ContainsFunc(file.Codes, func(entry codeEntry) bool { return entry.Name == *name }) {
			return fmt.Errorf("%q is already in %s", *name, *path)
		}
		codes = file.generate(entry, *count, *count > 1)
		return nil
	})
	if err != nil {
		return err
	}
	fmt.Println(strings.Join(codes, "\n"))
	fmt.Fprintf(os.Stderr, "Added %d to %s. Codes are shown only once. A running relay picks them up within 10 seconds.\n", len(codes), *path)
	return nil
}
