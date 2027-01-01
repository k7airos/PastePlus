package main

import (
	"crypto/sha256"
	"crypto/subtle"
	"encoding/json"
	"errors"
	"fmt"
	"log"
	"net/http"
	"net/netip"
	"os"
	"path/filepath"
	"slices"
	"strings"
	"time"
)

// 给店铺用的接口：成批生成准入码，查有没有用过（没用过的才退款），退款后停用。
// 设了 -admin-key 才有，设了 -admin-from 就只有那几个地址看得到。
// 这把钥匙只能做这三件事。查到的只有用没用过，查不到谁在用、用了多少、用到哪天，更看不到内容。

const (
	maxAdminBody  = 64 << 10
	maxAdminCodes = 500
	minAdminKey   = 32
)

type adminRequest struct {
	// 生成：名字（后面接编号）、从第一次使用起有效几天（0 是一直有效）、要几个。
	Name  string `json:"name"`
	Days  int    `json:"days"`
	Count int    `json:"count"`
	// 停用、查有没有用过：哪些。
	Codes []string `json:"codes"`
}

type adminResult struct {
	Codes []string `json:"codes,omitempty"`
	// 和请求里的一一对应。停用：off 是停用了（早就停用的也算），unknown 是名单里没有。
	// 查有没有用过：used、unused、unknown，见 accounts.usedOrNot。
	Results []string `json:"results,omitempty"`
}

func (s *server) serveAdmin(handle func(adminRequest) (adminResult, error)) http.HandlerFunc {
	expected := sha256.Sum256([]byte(s.config.adminKey))
	return func(w http.ResponseWriter, r *http.Request) {
		address, _ := parseAddress(s.origin(r))
		if from := s.config.adminFrom; len(from) > 0 && !slices.ContainsFunc(from, func(range_ netip.Prefix) bool { return range_.Contains(address) }) {
			s.refused.add("shop", "address")
			http.NotFound(w, r)
			return
		}
		source, release, ok := s.admit(w, r, &s.adminFailures)
		if !ok {
			return
		}
		defer release()
		key, _ := strings.CutPrefix(r.Header.Get("Authorization"), "Bearer ")
		if got := sha256.Sum256([]byte(key)); subtle.ConstantTimeCompare(got[:], expected[:]) != 1 {
			s.refused.add("shop", "key")
			if s.adminFailures.add(source) {
				s.refused.add("guess", "shop")
			}
			http.Error(w, "unauthorized", http.StatusUnauthorized)
			return
		}
		http.NewResponseController(w).SetReadDeadline(time.Now().Add(10 * time.Second))
		decoder := json.NewDecoder(http.MaxBytesReader(w, r.Body, maxAdminBody))
		decoder.DisallowUnknownFields()
		var request adminRequest
		if err := decoder.Decode(&request); err != nil {
			http.Error(w, "bad request", http.StatusBadRequest)
			return
		}
		result, err := handle(request)
		if errors.Is(err, errBadRequest) {
			http.Error(w, err.Error(), http.StatusBadRequest)
			return
		}
		if err != nil {
			log.Printf("access list not changed: %v", err)
			http.Error(w, "access list not changed", http.StatusInternalServerError)
			return
		}
		w.Header().Set("Content-Type", "application/json")
		w.Header().Set("Cache-Control", "no-store")
		json.NewEncoder(w).Encode(result)
	}
}

var errBadRequest = errors.New("bad request")

func (s *server) createCodes(request adminRequest) (result adminResult, err error) {
	if request.Name == "" || len(request.Name) > 64 || request.Count < 1 || request.Count > maxAdminCodes || request.Days < 0 || request.Days > 3660 || len(request.Codes) > 0 {
		return result, fmt.Errorf("%w: name, count 1-%d and days 0-3660 are required", errBadRequest, maxAdminCodes)
	}
	err = s.accounts.edit(func(file *codeFile) error {
		result.Codes = file.generate(codeEntry{Name: request.Name, Days: request.Days}, request.Count, true)
		return nil
	})
	if err == nil {
		log.Printf("added %d codes for the shop", len(result.Codes))
	}
	return result, err
}

func (s *server) disableCodes(request adminRequest) (result adminResult, err error) {
	if len(request.Codes) < 1 || len(request.Codes) > maxAdminCodes {
		return result, fmt.Errorf("%w: 1-%d codes are required", errBadRequest, maxAdminCodes)
	}
	off := 0
	err = s.accounts.edit(func(file *codeFile) error {
		for _, code := range request.Codes {
			if file.disable(code) == "" {
				result.Results = append(result.Results, "unknown")
			} else {
				result.Results = append(result.Results, "off")
				off++
			}
		}
		return nil
	})
	if err != nil {
		return adminResult{}, err
	}
	// 正在用的马上断开，不等下一次定时检查。
	s.expel()
	log.Printf("turned off %d codes for the shop, %d unknown", off, len(request.Codes)-off)
	return result, nil
}

// codeStatuses 查有没有用过。只看内存里的记录，什么都不改。
func (s *server) codeStatuses(request adminRequest) (result adminResult, err error) {
	if len(request.Codes) < 1 || len(request.Codes) > maxAdminCodes {
		return result, fmt.Errorf("%w: 1-%d codes are required", errBadRequest, maxAdminCodes)
	}
	result.Results = s.accounts.usedOrNot(request.Codes)
	return result, nil
}

// edit 改名单并马上生效。
func (a *accounts) edit(change func(*codeFile) error) error {
	if err := editCodes(a.config.codesFile, change); err != nil {
		return err
	}
	a.mu.Lock()
	// 同一瞬间改两次，文件时间可能一样，不靠它判断。
	a.modified = time.Time{}
	a.mu.Unlock()
	if err := a.reload(); err != nil {
		return err
	}
	return a.save(nil)
}

// parsePrefixes 读 -admin-from：逗号分开的地址，或 203.0.113.0/24 这样的一段。
func parsePrefixes(text string) (prefixes []netip.Prefix, err error) {
	for part := range strings.SplitSeq(text, ",") {
		if part = strings.TrimSpace(part); part == "" {
			continue
		}
		prefix, err := netip.ParsePrefix(part)
		if address, isAddress := netip.ParseAddr(part); isAddress == nil {
			prefix, err = address.Prefix(address.BitLen())
		}
		if err != nil {
			return nil, fmt.Errorf("-admin-from: %q is neither an address nor a range", part)
		}
		prefixes = append(prefixes, prefix)
	}
	return prefixes, nil
}

// editCodes 命令行和接口可能同时改名单，先占住它所在的文件夹再读，免得后写的盖掉先写的。
func editCodes(path string, change func(*codeFile) error) error {
	unlock, err := lockFolder(filepath.Dir(path))
	if err != nil {
		return err
	}
	defer unlock()
	file, err := readCodes(path)
	if err != nil && !errors.Is(err, os.ErrNotExist) {
		return err
	}
	if err := change(&file); err != nil {
		return err
	}
	return writeFile(path, file)
}
