# shellcheck shell=bash
# Checks the installed executable's CPU because a foreign binary can run under emulation.

installed_header() {
  od -An -v -tx1 -j "$2" -N "$3" "$1" | tr -d '[:space:]'
}

require_installed_cpu() {
  local rid="$1" file="$2" header offset
  [ -f "$file" ] || die "no installed executable at $file"
  header="$(installed_header "$file" 0 8)"
  case "$rid:$header" in
    # PE stores the offset of its signature and machine type at byte 60, little endian on every runner.
    win-*:4d5a*)
      offset="$(od -An -tu4 -j 60 -N 4 "$file" | tr -d '[:space:]')"
      [ -n "$offset" ] || die "$file has no PE header offset"
      header="$(installed_header "$file" "$offset" 6)" ;;
    # A 64-bit little-endian ELF names its machine at byte 18.
    linux-*:7f454c460201*) header="$(installed_header "$file" 18 2)" ;;
    # A single-CPU Mach-O names its CPU directly after the magic number.
    osx-*:cffaedfe*) ;;
    *) die "$file has no executable header for $rid" ;;
  esac
  case "$rid:$header" in
    win-x64:504500006486 | win-arm64:5045000064aa) ;;
    linux-x64:3e00 | linux-musl-x64:3e00 | linux-arm64:b700) ;;
    osx-x64:cffaedfe07000001 | osx-arm64:cffaedfe0c000001) ;;
    *) die "$file does not contain a native $rid executable (header $header)" ;;
  esac
}
