//go:build unix

package main

import (
	"os"
	"syscall"
)

// lockFolder 占住一个文件夹，别的进程要等到放开。进程退出时系统会自动放开。
func lockFolder(path string) (unlock func(), err error) {
	folder, err := os.Open(path)
	if err != nil {
		return nil, err
	}
	if err := syscall.Flock(int(folder.Fd()), syscall.LOCK_EX); err != nil {
		folder.Close()
		return nil, err
	}
	return func() { folder.Close() }, nil
}
