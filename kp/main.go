// Experiment only: serves a made-up value through a .env pipe, or to stand-ins for node, npm and others.
package main

import (
	"encoding/json"
	"fmt"
	"net"
	"os"
	"os/exec"
	"path/filepath"
	"strconv"
	"strings"
	"time"
)

type proc struct {
	Pid  int
	Name string
}

func home() string { return os.Getenv("EE_HOME") }

func note(o map[string]any) {
	b, _ := json.Marshal(o)
	f, err := os.OpenFile(filepath.Join(home(), "asks.jsonl"), os.O_APPEND|os.O_CREATE|os.O_WRONLY, 0o600)
	if err == nil {
		f.Write(append(b, '\n'))
		f.Close()
	}
}

func chain(pid int) []proc {
	var r []proc
	for i := 0; i < 20 && pid > 0; i++ {
		name, parent, ok := lookup(pid)
		if !ok {
			break
		}
		r = append(r, proc{pid, name})
		if parent == pid {
			break
		}
		pid = parent
	}
	return r
}

func names(c []proc) string {
	var s []string
	for _, p := range c {
		s = append(s, p.Name)
	}
	return strings.Join(s, " < ")
}

// decide answers for the made-up policy: "yes" for a program that runs projects, started below a known terminal or
// editor; "ask" when nothing known started it; "no" for an agent, and for anything that only reads or copies.
func decide(c []proc) string {
	if len(c) == 0 {
		return "ask"
	}
	for _, p := range c {
		if strings.HasPrefix(p.Name, "fake-agent") {
			return "no"
		}
	}
	runs := false
	for _, a := range []string{"node", "npm", "npx", "pnpm", "yarn", "python", "Python", "docker", "app-reader", "dotnet", "kp"} {
		runs = runs || strings.HasPrefix(c[0].Name, a)
	}
	if !runs {
		return "no"
	}
	for _, k := range strings.Split(os.Getenv("EE_KNOWN"), ",") {
		for _, p := range c[1:] {
			if k != "" && strings.HasPrefix(p.Name, k) {
				return "yes"
			}
		}
	}
	return "ask"
}

func vault() {
	sock := filepath.Join(home(), "s")
	os.Remove(sock)
	l, err := net.Listen("unix", sock)
	if err != nil {
		panic(err)
	}
	fmt.Println("ready")
	for {
		c, err := l.Accept()
		if err != nil {
			return
		}
		go func() {
			defer c.Close()
			b := make([]byte, 64)
			n, _ := c.Read(b)
			pid, _ := strconv.Atoi(strings.TrimSpace(string(b[:n])))
			t := time.Now()
			ch := chain(pid)
			answer := decide(ch)
			ok := answer == "yes"
			note(map[string]any{"way": "standin", "who": names(ch), "ms": float64(time.Since(t).Microseconds()) / 1000, "given": ok, "answer": answer})
			if ok {
				c.Write([]byte("FAKE_SETTING=FAKE_VALUE_123_standin\nVITE_SETTING=FAKE_VALUE_123_standin\n"))
			} else {
				c.Write([]byte("DENIED"))
			}
		}()
	}
}

func linked() string {
	cwd, err := os.Getwd()
	if err != nil {
		return ""
	}
	b, _ := os.ReadFile(filepath.Join(home(), "linked.txt"))
	for _, f := range strings.Split(strings.TrimSpace(string(b)), "\n") {
		f = strings.TrimSpace(f)
		if f != "" && (cwd == f || strings.HasPrefix(cwd, f+string(filepath.Separator))) {
			return f
		}
	}
	return ""
}

func standin(name string) {
	self, _ := os.Executable()
	me, _ := os.Stat(self)
	real := ""
	for _, d := range filepath.SplitList(os.Getenv("PATH")) {
		for _, ext := range suffixes {
			p := filepath.Join(d, name+ext)
			s, err := os.Stat(p)
			if err != nil || s.IsDir() || os.SameFile(s, me) || (ext == "" && s.Mode()&0o111 == 0) {
				continue
			}
			if b, err := os.ReadFile(p + ".standin"); err == nil && len(b) > 0 {
				continue
			}
			real = p
			break
		}
		if real != "" {
			break
		}
	}
	if real == "" {
		fmt.Fprintf(os.Stderr, "%s: command not found\n", name)
		os.Exit(127)
	}
	env := os.Environ()
	if f := linked(); f != "" && os.Getenv("EE_LOADED") != f {
		c, err := net.DialTimeout("unix", filepath.Join(home(), "s"), time.Second)
		if err != nil {
			fmt.Fprintln(os.Stderr, "The helper isn't running, so this folder's values are missing.")
		} else {
			fmt.Fprintf(c, "%d\n", os.Getpid())
			b := make([]byte, 4096)
			n, _ := c.Read(b)
			c.Close()
			if string(b[:n]) == "DENIED" {
				fmt.Fprintln(os.Stderr, "The helper refused this program.")
			} else {
				env = append(env, strings.Split(strings.TrimSpace(string(b[:n])), "\n")...)
			}
			env = append(env, "EE_LOADED="+f)
		}
	}
	replace(real, env)
}

func main() {
	name := strings.TrimSuffix(filepath.Base(os.Args[0]), ".exe")
	if name == "app-reader" {
		b, _ := os.ReadFile(os.Args[1])
		os.Stdout.Write(b)
		return
	}
	if name != "kp" && !strings.HasPrefix(name, "fake-agent") {
		standin(name)
		return
	}
	if strings.HasPrefix(name, "fake-agent") {
		c := exec.Command(os.Args[1], os.Args[2:]...)
		c.Stdin, c.Stdout, c.Stderr = os.Stdin, os.Stdout, os.Stderr
		c.Run()
		os.Exit(c.ProcessState.ExitCode())
	}
	switch os.Args[1] {
	case "vault":
		vault()
	case "serve":
		serve(os.Args[2], os.Args[3:])
	}
}
