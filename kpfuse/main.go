// Experiment only: a one-file filesystem of the person's own, whose file knows who opens it.
package main

import (
	"context"
	"fmt"
	"os"
	"path/filepath"
	"strconv"
	"strings"
	"syscall"
	"time"

	"github.com/hanwen/go-fuse/v2/fs"
	"github.com/hanwen/go-fuse/v2/fuse"
)

var data = []byte("FAKE_SETTING=FAKE_VALUE_123_served\nVITE_SETTING=FAKE_VALUE_123_served\n")

type file struct{ fs.Inode }
type root struct{ fs.Inode }

func who(pid int) string {
	var r []string
	for pid > 0 && len(r) < 20 {
		b, err := os.ReadFile(fmt.Sprintf("/proc/%d/stat", pid))
		if err != nil {
			break
		}
		s := string(b)
		i := strings.LastIndex(s, ")")
		n := s[strings.Index(s, "(")+1 : i]
		if e, err := os.Readlink(fmt.Sprintf("/proc/%d/exe", pid)); err == nil {
			n = filepath.Base(e)
		}
		r = append(r, n)
		pid, _ = strconv.Atoi(strings.Fields(s[i+2:])[1])
	}
	return strings.Join(r, " < ")
}

func (f *file) Getattr(_ context.Context, _ fs.FileHandle, o *fuse.AttrOut) syscall.Errno {
	o.Mode, o.Size = 0o400, uint64(len(data))
	return 0
}

func (f *file) Open(ctx context.Context, _ uint32) (fs.FileHandle, uint32, syscall.Errno) {
	c, _ := fuse.FromContext(ctx)
	t := time.Now()
	w := who(int(c.Pid))
	ok := !strings.Contains(w, "fake-agent") && !strings.HasPrefix(w, "cat ")
	l, _ := os.OpenFile(filepath.Join(os.Getenv("EE_HOME"), "asks.jsonl"), os.O_APPEND|os.O_CREATE|os.O_WRONLY, 0o600)
	fmt.Fprintf(l, "{\"way\":\"fuse\",\"who\":%q,\"readers\":1,\"ms\":%.3f,\"given\":%v}\n", w, float64(time.Since(t).Microseconds())/1000, ok)
	l.Close()
	if !ok {
		return nil, 0, syscall.EACCES
	}
	return nil, fuse.FOPEN_DIRECT_IO, 0
}

func (f *file) Read(_ context.Context, _ fs.FileHandle, b []byte, off int64) (fuse.ReadResult, syscall.Errno) {
	if off >= int64(len(data)) {
		return fuse.ReadResultData(nil), 0
	}
	return fuse.ReadResultData(data[off:min(int64(len(data)), off+int64(len(b)))]), 0
}

func (r *root) OnAdd(ctx context.Context) {
	r.AddChild("project.env", r.NewPersistentInode(ctx, &file{}, fs.StableAttr{Mode: syscall.S_IFREG}), true)
}

func main() {
	s, err := fs.Mount(os.Args[1], &root{}, &fs.Options{})
	if err != nil {
		fmt.Println("cannot mount:", err)
		os.Exit(1)
	}
	fmt.Println("ready")
	s.Wait()
}
