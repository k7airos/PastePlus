package main

import (
	"errors"
	"io/fs"
	"os"
	"path/filepath"
	"time"
)

// lockFolder 占住一个文件夹。Windows 没有 flock，用一个只能由一方建出来的文件代替；上次没来得及删掉的，过一会儿就不算数。
func lockFolder(path string) (unlock func(), err error) {
	name := filepath.Join(path, ".codes.lock")
	for {
		file, err := os.OpenFile(name, os.O_CREATE|os.O_EXCL, 0o600)
		if err == nil {
			return func() { file.Close(); os.Remove(name) }, nil
		}
		// 对方正在删它的那一刻，Windows 说的是没有权限。
		if !errors.Is(err, fs.ErrExist) && !errors.Is(err, fs.ErrPermission) {
			return nil, err
		}
		if info, statErr := os.Stat(name); statErr == nil && time.Since(info.ModTime()) > 10*time.Second {
			os.Remove(name)
		}
		time.Sleep(20 * time.Millisecond)
	}
}
