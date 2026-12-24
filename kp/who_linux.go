package main

import (
	"fmt"
	"os"
	"path/filepath"
	"strconv"
	"strings"
	"syscall"
)

func lookup(pid int) (string, int, bool) {
	b, err := os.ReadFile(fmt.Sprintf("/proc/%d/stat", pid))
	if err != nil {
		return "", 0, false
	}
	s := string(b)
	i := strings.LastIndex(s, ")")
	f := strings.Fields(s[i+2:])
	parent, _ := strconv.Atoi(f[1])
	name := s[strings.Index(s, "(")+1 : i]
	if e, err := os.Readlink(fmt.Sprintf("/proc/%d/exe", pid)); err == nil {
		name = filepath.Base(e)
	}
	return name, parent, true
}

func readers(path string) []int {
	var want syscall.Stat_t
	if syscall.Stat(path, &want) != nil {
		return nil
	}
	var r []int
	d, _ := os.ReadDir("/proc")
	for i := len(d) - 1; i >= 0; i-- {
		pid, err := strconv.Atoi(d[i].Name())
		if err != nil || pid == os.Getpid() {
			continue
		}
		fds, err := os.ReadDir(fmt.Sprintf("/proc/%d/fd", pid))
		if err != nil {
			continue
		}
		for _, f := range fds {
			var st syscall.Stat_t
			if syscall.Stat(fmt.Sprintf("/proc/%d/fd/%s", pid, f.Name()), &st) == nil && st.Ino == want.Ino && st.Dev == want.Dev {
				r = append(r, pid)
				break
			}
		}
	}
	return r
}
