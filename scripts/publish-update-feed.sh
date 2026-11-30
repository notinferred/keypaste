#!/usr/bin/env bash
# Writes latest.json at the root of dl.keypaste.com: the release the desktop app's updater offers (THREATS.md T-67).
#
# The feed names only a version and a line on what changed. The app builds every other address from that
# version, under the same origin, and installs nothing whose bytes miss the release's own published SHA-256
# or, on macOS and Windows, whose signature names another developer. So the feed decides only WHICH
# published release is offered, and this script holds that decision to what the release procedure already
# decided (docs/RELEASE.md):
#
#   - the version is a release, never a prerelease: a stable build is never offered one;
#   - release-targets.json records it published for the app and advertised, which a person sets by hand
#     after install verification, so no green run promotes itself into every installed copy;
#   - the bucket holds that version's desktop manifest, so the release it names is whole and public;
#   - the feed only moves forward: a version at or below the one it names now is refused;
#   - an unreadable current feed is a refusal, not a first publication.
#
# It is the one writer of latest.json and writes no other key; publish-release.sh writes the version prefixes.
#
# Usage:
#   publish-update-feed.sh <version> [notes]   notes: one printable line of at most 200 characters
#   publish-update-feed.sh --selftest          the refusals and the one write, against a fake aws and curl
#
# Env:
#   R2_BUCKET, R2_ACCOUNT_ID, AWS_ACCESS_KEY_ID, AWS_SECRET_ACCESS_KEY   as publish-release.sh
#   KEYPASTE_R2_ENDPOINT          override the endpoint
#   KEYPASTE_RELEASE_DEFINITION   the definition to read (default release-targets.json)
set -euo pipefail

readonly ORIGIN='https://dl.keypaste.com'
readonly FEED_KEY='latest.json'

die() { echo "::error::$*" >&2; exit 1; }

if [ "${1:-}" = --selftest ]; then
  self="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)/$(basename "${BASH_SOURCE[0]}")"
  work="$(mktemp -d)"
  trap 'rm -rf "$work"' EXIT
  mkdir -p "$work/shim" "$work/bucket/v1.0.1" "$work/bucket/v1.0.2"
  : > "$work/bucket/v1.0.1/keypaste-app-1.0.1-manifest.json"
  : > "$work/bucket/v1.0.2/keypaste-app-1.0.2-manifest.json"
  cat > "$work/definition.json" <<'JSON'
{"published": [
  {"version": "1.0.1", "component": "app", "advertised": true},
  {"version": "1.0.1", "component": "cli", "advertised": true},
  {"version": "1.0.2", "component": "app", "advertised": true},
  {"version": "1.0.3", "component": "app", "advertised": false},
  {"version": "1.0.4", "component": "cli", "advertised": true},
  {"version": "1.0.5-rc.1", "component": "app", "advertised": true},
  {"version": "1.0.6", "component": "app", "advertised": true}
]}
JSON
  # The fake records every call, serves the bucket from a folder, and fails as $FAULT says.
  cat > "$work/shim/aws" <<'FAKE'
#!/usr/bin/env bash
printf '%s\n' "$*" >> "$CALLS"
key=''; prev=''; out=''
for a in "$@"; do
  case "$prev" in --key) key="$a" ;; esac
  prev="$a"; out="$a"
done
case "${1:-} ${2:-}" in
  's3api head-object') [ -f "$BUCKET_DIR/$key" ] || { echo 'An error occurred (404) when calling the HeadObject operation: Not Found' >&2; exit 254; } ;;
  's3api get-object')
    [ "${FAULT:-}" != denied ] || { echo 'An error occurred (AccessDenied) when calling the GetObject operation: Access Denied' >&2; exit 254; }
    [ -f "$BUCKET_DIR/$key" ] || { echo 'An error occurred (NoSuchKey) when calling the GetObject operation: The specified key does not exist.' >&2; exit 254; }
    cp "$BUCKET_DIR/$key" "$out" ;;
  's3 cp') printf 'put %s\n' "$4" >> "$CALLS"; cp "$3" "$BUCKET_DIR/${4#s3://*/}" ;;
  *) echo "unexpected aws call: $*" >&2; exit 2 ;;
esac
FAKE
  cat > "$work/shim/curl" <<'FAKE'
#!/usr/bin/env bash
out=/dev/stdout; prev=''
for a in "$@"; do
  case "$prev" in -o) out="$a" ;; esac
  case "$a" in https://*) url="$a" ;; esac
  prev="$a"
done
[ "${url:-}" = "https://dl.keypaste.com/latest.json" ] || exit 22
cp "$BUCKET_DIR/latest.json" "$out"
FAKE
  chmod +x "$work/shim/aws" "$work/shim/curl"
  export BUCKET_DIR="$work/bucket" CALLS="$work/calls" KEYPASTE_RELEASE_DEFINITION="$work/definition.json"
  export R2_BUCKET=fixture R2_ACCOUNT_ID=fixture AWS_ACCESS_KEY_ID=fixture AWS_SECRET_ACCESS_KEY=fixture KEYPASTE_FEED_READ_ATTEMPTS=1

  failures=0
  expect() { # expect <refused|written> <what> <args...>
    local want="$1" what="$2" rc=0; shift 2
    : > "$CALLS"
    PATH="$work/shim:$PATH" bash "$self" "$@" > "$work/out" 2>&1 || rc=$?
    local wrote; wrote="$(grep -c '^put ' "$CALLS" || true)"
    if { [ "$want" = refused ] && { [ "$rc" -eq 0 ] || [ "$wrote" -ne 0 ]; }; } \
      || { [ "$want" = written ] && { [ "$rc" -ne 0 ] || [ "$wrote" -ne 1 ]; }; }; then
      echo "FAIL: $what (exit $rc, $wrote write(s))"; sed 's/^/    /' "$work/out"; failures=$((failures + 1))
    else
      echo "ok: $what"
    fi
  }

  expect refused 'no version' ''
  expect refused 'a prerelease' 1.0.5-rc.1
  expect refused 'a version published only for the CLI' 1.0.4
  expect refused 'a version not advertised' 1.0.3
  expect refused 'an advertised version the bucket does not hold' 1.0.6
  expect refused 'notes over two lines' 1.0.1 "$(printf 'one\ntwo')"
  expect refused 'notes over 200 characters' 1.0.1 "$(printf '%0201d' 0)"
  FAULT=denied expect refused 'a current feed that cannot be read' 1.0.1
  expect written 'the first feed' 1.0.1 'Fixes the idle lock.'
  [ "$(jq -c . "$BUCKET_DIR/latest.json")" = '{"schema":1,"version":"1.0.1","notes":"Fixes the idle lock."}' ] \
    || { echo "FAIL: the feed reads $(cat "$BUCKET_DIR/latest.json")"; failures=$((failures + 1)); }
  expect refused 'the same version again' 1.0.1
  expect written 'a later version, with no notes' 1.0.2
  [ "$(jq -c . "$BUCKET_DIR/latest.json")" = '{"schema":1,"version":"1.0.2"}' ] \
    || { echo "FAIL: the feed reads $(cat "$BUCKET_DIR/latest.json")"; failures=$((failures + 1)); }
  expect refused 'a move back' 1.0.1
  grep -v '^put \|^s3 cp\|^s3api' "$CALLS" && { echo 'FAIL: an aws call outside the allowed verbs'; failures=$((failures + 1)); }

  [ "$failures" -eq 0 ] || die "$failures update feed case(s) failed"
  echo "publish-update-feed.sh: every refusal held and the feed only moved forward"
  exit 0
fi

version="${1:-}"
notes="${2:-}"
[[ "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] \
  || die "'$version' is not a release version; the feed offers no prerelease and no empty version"
if [ -n "$notes" ]; then
  [ "${#notes}" -le 200 ] || die "the notes run to ${#notes} characters; the app draws at most 200"
  [[ "$notes" =~ ^[[:print:]]+$ ]] || die "the notes must be one line of printable characters"
fi

definition="${KEYPASTE_RELEASE_DEFINITION:-release-targets.json}"
command -v jq >/dev/null 2>&1 || die "no jq on this machine; the definition cannot be read"
command -v aws >/dev/null 2>&1 || die "no aws CLI on this machine; the bucket cannot be read"
jq -e --arg v "$version" '[.published[] | select(.version == $v and .component == "app" and .advertised == true)] | length == 1' \
  "$definition" >/dev/null \
  || die "$definition does not record $version published for the app and advertised; advertise it there first (docs/RELEASE.md)"

bucket="${R2_BUCKET:-}"
[ -n "$bucket" ] || die "R2_BUCKET is not set"
endpoint="${KEYPASTE_R2_ENDPOINT:-}"
if [ -z "$endpoint" ]; then
  [ -n "${R2_ACCOUNT_ID:-}" ] || die "R2_ACCOUNT_ID is not set and no KEYPASTE_R2_ENDPOINT was given"
  endpoint="https://${R2_ACCOUNT_ID}.r2.cloudflarestorage.com"
fi
export AWS_PAGER=''

work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

manifest="v${version}/keypaste-app-${version}-manifest.json"
aws s3api head-object --bucket "$bucket" --key "$manifest" --endpoint-url "$endpoint" >/dev/null 2>"$work/err" \
  || { sed -n '1,5p' "$work/err" >&2; die "the bucket does not show $manifest, so $version is not a whole public release"; }

if aws s3api get-object --bucket "$bucket" --key "$FEED_KEY" --endpoint-url "$endpoint" "$work/current.json" >/dev/null 2>"$work/err"; then
  current="$(jq -er 'select(.schema == 1) | .version' "$work/current.json")" \
    || die "the current $FEED_KEY does not read; fix it by hand before moving the feed"
  [[ "$current" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || die "the current $FEED_KEY names '$current', which is not a release version"
  [ "$current" != "$version" ] && [ "$(printf '%s\n%s\n' "$current" "$version" | sort -t. -k1,1n -k2,2n -k3,3n | tail -n 1)" = "$version" ] \
    || die "the feed names $current; it only moves forward, and $version is not later"
  echo "the feed moves from $current to $version"
elif grep -q 'NoSuchKey' "$work/err"; then
  echo "no feed yet; $version is the first"
else
  sed -n '1,5p' "$work/err" >&2
  die "the current $FEED_KEY could not be read; refusing rather than taking it for absent"
fi

if [ -n "$notes" ]; then
  jq -n --arg v "$version" --arg n "$notes" '{schema: 1, version: $v, notes: $n}' > "$work/$FEED_KEY"
else
  jq -n --arg v "$version" '{schema: 1, version: $v}' > "$work/$FEED_KEY"
fi
cat "$work/$FEED_KEY"

aws s3 cp "$work/$FEED_KEY" "s3://${bucket}/${FEED_KEY}" --endpoint-url "$endpoint" \
  --content-type application/json --cache-control 'no-cache' --no-progress

# The origin must now serve exactly what was written; a cache can lag, so it is asked a few times.
for attempt in $(seq 1 "${KEYPASTE_FEED_READ_ATTEMPTS:-6}"); do
  if curl -fsS --proto '=https' "$ORIGIN/$FEED_KEY" -o "$work/served.json" 2>/dev/null \
    && [ "$(jq -c . "$work/served.json" 2>/dev/null)" = "$(jq -c . "$work/$FEED_KEY")" ]; then
    echo "$ORIGIN/$FEED_KEY now offers $version"
    exit 0
  fi
  [ "$attempt" -eq "${KEYPASTE_FEED_READ_ATTEMPTS:-6}" ] || sleep 10
done
die "$ORIGIN/$FEED_KEY does not yet serve what was written; check it before announcing the release"
