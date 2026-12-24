//go:build windows

package main

import (
	"fmt"
	"os"
	"os/exec"
	"os/signal"
	"path/filepath"
	"strings"
	"syscall"
	"unsafe"
)

var suffixes = []string{".exe", ".cmd", ".bat"}

func lookup(pid int) (string, int, bool) {
	s, err := syscall.CreateToolhelp32Snapshot(syscall.TH32CS_SNAPPROCESS, 0)
	if err != nil {
		return "", 0, false
	}
	defer syscall.CloseHandle(s)
	var e syscall.ProcessEntry32
	e.Size = uint32(unsafe.Sizeof(e))
	for err = syscall.Process32First(s, &e); err == nil; err = syscall.Process32Next(s, &e) {
		if int(e.ProcessID) == pid {
			return syscall.UTF16ToString(e.ExeFile[:]), int(e.ParentProcessID), true
		}
	}
	return "", 0, false
}

func serve(string, []string) { fmt.Println("not on Windows") }

// tail is the command line after the program's own name, exactly as it was typed.
func tail() string {
	l := syscall.UTF16ToString((*[1 << 15]uint16)(unsafe.Pointer(syscall.GetCommandLine()))[:])
	if strings.HasPrefix(l, `"`) {
		return l[strings.Index(l[1:], `"`)+2:]
	}
	if i := strings.IndexAny(l, " \t"); i >= 0 {
		return l[i:]
	}
	return ""
}

func replace(real string, env []string) {
	line := `"` + real + `"` + tail()
	run := real
	if strings.HasSuffix(real, ".cmd") {
		name := strings.TrimSuffix(filepath.Base(real), ".cmd")
		cli := filepath.Join(filepath.Dir(real), "node_modules", "npm", "bin", name+"-cli.js")
		node := filepath.Join(filepath.Dir(real), "node.exe")
		if _, err := os.Stat(cli); err == nil {
			run, line = node, `"`+node+`" "`+cli+`"`+tail()
		} else {
			run = os.Getenv("ComSpec")
			line = `"` + run + `" /d /s /c "` + line + `"`
		}
	}
	k := syscall.NewLazyDLL("kernel32.dll")
	job, _, _ := k.NewProc("CreateJobObjectW").Call(0, 0)
	info := make([]byte, 144)
	*(*uint32)(unsafe.Pointer(&info[16])) = 0x2000 | 0x1000 // end the program with this process; its own children may leave
	k.NewProc("SetInformationJobObject").Call(job, 9, uintptr(unsafe.Pointer(&info[0])), 144)
	self, _ := syscall.GetCurrentProcess()
	k.NewProc("AssignProcessToJobObject").Call(job, uintptr(self))
	signal.Ignore(os.Interrupt)
	c := exec.Command(run)
	c.Env = env
	c.SysProcAttr = &syscall.SysProcAttr{CmdLine: line}
	c.Stdin, c.Stdout, c.Stderr = os.Stdin, os.Stdout, os.Stderr
	if err := c.Run(); c.ProcessState == nil {
		fmt.Fprintln(os.Stderr, err)
		os.Exit(126)
	}
	os.Exit(c.ProcessState.ExitCode())
}
