package main

/*
#include <libproc.h>
#include <sys/proc_info.h>
#include <stdlib.h>
static int parent(int pid) { struct proc_bsdinfo b; if (proc_pidinfo(pid, PROC_PIDTBSDINFO, 0, &b, sizeof b) <= 0) return -1; return b.pbi_ppid; }
*/
import "C"

import (
	"os"
	"path/filepath"
	"unsafe"
)

func lookup(pid int) (string, int, bool) {
	parent := int(C.parent(C.int(pid)))
	if parent < 0 {
		return "", 0, false
	}
	b := make([]byte, 4096)
	n := C.proc_pidpath(C.int(pid), unsafe.Pointer(&b[0]), 4096)
	return filepath.Base(string(b[:n])), parent, true
}

func readers(path string) []int {
	c := C.CString(path)
	defer C.free(unsafe.Pointer(c))
	var b [1024]C.int
	n := C.proc_listpidspath(C.PROC_ALL_PIDS, 0, c, 0, unsafe.Pointer(&b[0]), C.int(unsafe.Sizeof(b)))
	var r []int
	for i := 0; i < int(n)/4; i++ {
		if p := int(b[i]); p != 0 && p != os.Getpid() {
			r = append(r, p)
		}
	}
	return r
}
