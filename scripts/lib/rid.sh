# shellcheck shell=bash
# The .NET runtime identifier of this machine, which a NativeAOT or self-contained publish must target.
host_rid() {
  local os arch
  case "$(uname -s)" in
    Darwin) os=osx ;;
    Linux) os=linux ;;
    MINGW*|MSYS*|CYGWIN*) os=win ;;
    *) echo "::error::no RID for $(uname -s)" >&2; return 1 ;;
  esac
  # Git Bash runs as x64 under emulation on Windows on Arm, where Windows still names the machine's own CPU.
  case "$os:${PROCESSOR_IDENTIFIER:-}" in win:ARM*) echo "$os-arm64"; return ;; esac
  case "$(uname -m)" in
    x86_64|amd64) arch=x64 ;;
    arm64|aarch64) arch=arm64 ;;
    *) echo "::error::no RID for $(uname -m)" >&2; return 1 ;;
  esac
  # A glibc machine can also have musl's loader installed. Check the system libc.
  if [ "$os" = linux ]; then
    case "$(ldd --version 2>&1 || true)" in *"musl libc"*) os=linux-musl ;; esac
  fi
  echo "$os-$arch"
}

# Fails loudly unless $1, the RID a workflow asks for, is this machine's.
require_host_rid() {
  local host
  host="$(host_rid)" || return 1
  [ "$1" = "$host" ] || { echo "::error::asked to build $1 on this $host machine" >&2; return 1; }
}
