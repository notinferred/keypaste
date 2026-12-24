//go:build unix

package main

import (
	"fmt"
	"os"
	"path/filepath"
	"strings"
	"syscall"
	"time"
)

var suffixes = []string{""}

// replace turns this process into the real program, so its number, signals and exit code are the program's own.
func replace(real string, env []string) {
	seen := map[string]int{}
	var e []string
	for _, v := range env {
		k := strings.SplitN(v, "=", 2)[0]
		if i, ok := seen[k]; ok {
			e[i] = v
		} else {
			seen[k] = len(e)
			e = append(e, v)
		}
	}
	fmt.Fprintln(os.Stderr, syscall.Exec(real, append([]string{os.Args[0]}, os.Args[1:]...), e))
	os.Exit(126)
}

func fresh(path string, i int) string {
	p := filepath.Join(home(), fmt.Sprintf("pipe%d", i))
	os.Remove(p)
	if err := syscall.Mkfifo(p, 0o600); err != nil {
		panic(err)
	}
	t := filepath.Join(home(), "next")
	os.Remove(t)
	if err := os.Link(p, t); err != nil {
		panic(err)
	}
	if err := os.Rename(t, path); err != nil {
		panic(err)
	}
	return p
}

// serve answers each reader of a named pipe. With "swap" the path gets a new pipe before the reader is looked up,
// so nobody can join the reader being answered. With "locked" it waits, then answers nothing.
func serve(path string, opt []string) {
	has := func(s string) bool { return strings.Contains(strings.Join(opt, " "), s) }
	os.Remove(path)
	n := 0
	p := fresh(path, n)
	fmt.Println("ready")
	for {
		fd, err := syscall.Open(p, syscall.O_WRONLY, 0)
		if err == syscall.EINTR {
			continue
		}
		if err != nil {
			panic(err)
		}
		t := time.Now()
		old := p
		if has("swap") {
			n++
			p = fresh(path, n)
		}
		var who []int
		for i := 0; i < 40 && len(who) == 0; i++ {
			who = readers(old)
			if len(who) == 0 {
				time.Sleep(500 * time.Microsecond)
			}
		}
		if has("twice") {
			time.Sleep(3 * time.Millisecond)
			who = readers(old)
		}
		answer := "yes"
		var s []string
		if len(who) == 0 {
			answer = "ask"
		}
		for _, w := range who {
			c := chain(w)
			if a := decide(c); a == "no" || answer == "yes" {
				answer = a
			}
			s = append(s, names(c))
		}
		ok := answer == "yes"
		ms := float64(time.Since(t).Microseconds()) / 1000
		if has("locked") {
			time.Sleep(3 * time.Second)
			ok = false
		}
		var werr error
		if ok {
			_, werr = syscall.Write(fd, []byte("FAKE_SETTING=FAKE_VALUE_123_served\nVITE_SETTING=FAKE_VALUE_123_served\n"))
		}
		syscall.Close(fd)
		note(map[string]any{"way": "pipe", "who": strings.Join(s, " | "), "readers": len(who), "ms": ms, "given": ok, "answer": answer, "error": fmt.Sprint(werr)})
		if has("swap") {
			os.Remove(old)
		} else {
			time.Sleep(2 * time.Millisecond) // lets the reader see the end before the next open
		}
	}
}
