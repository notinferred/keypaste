# shellcheck shell=bash
# The stamp a native library build leaves beside what it built, sourced by build-libsodium.sh and build-argon2.sh:
#   . "$ROOT/scripts/lib/native-stamp.sh"
# Its first line names the pinned source and the build script; each further line is a built file's SHA-256 and name, so
# a file changed after its build, such as one restored from a CI cache, fails the stamp and is built again.

native_stamp_sha256() {
  if command -v sha256sum >/dev/null 2>&1; then sha256sum < "$1" | cut -d' ' -f1
  else shasum -a 256 < "$1" | cut -d' ' -f1
  fi
}

# native_stamp_write <stamp> <header> <dir> <file>...
native_stamp_write() {
  local stamp="$1" header="$2" dir="$3" name
  shift 3
  {
    echo "$header"
    for name in "$@"; do echo "$(native_stamp_sha256 "$dir/$name") $name"; done
  } > "$stamp.partial"
  mv "$stamp.partial" "$stamp"
}

# native_stamp_holds <stamp> <header> <dir> <file>...: whether the stamp names this header and every file as it is now.
native_stamp_holds() {
  local stamp="$1" header="$2" dir="$3" name recorded
  shift 3
  [ -f "$stamp" ] && [ "$(head -n 1 "$stamp")" = "$header" ] || return 1
  for name in "$@"; do
    [ -f "$dir/$name" ] || return 1
    recorded="$(awk -v name="$name" 'NR > 1 && $2 == name { print $1 }' "$stamp")"
    [ -n "$recorded" ] && [ "$recorded" = "$(native_stamp_sha256 "$dir/$name")" ] || return 1
  done
}
