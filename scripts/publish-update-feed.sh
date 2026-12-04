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
# --back-to is the one way back, for a withdrawn release: it moves the feed to the last known good version, the highest
# release (never a prerelease) the definition records published for the app and advertised, and only once the version
# the feed names now is no longer advertised there. Copies already on the withdrawn version are offered nothing until a
# later release.
#
# The production bucket is read back only from the production origin, and any other bucket only from another origin,
# so a rehearsal can neither write the public feed nor pass by reading it.
#
# It is the one writer of latest.json and writes no other key; publish-release.sh writes the version prefixes.
#
# Usage:
#   publish-update-feed.sh <version> [notes]             notes: one printable line of at most 200 characters
#   publish-update-feed.sh --back-to <version> [notes]   back to the last known good version, after a withdrawal
#   publish-update-feed.sh --selftest                    the refusals and the writes, against a fake aws and curl
#
# Env:
#   R2_BUCKET, R2_ACCOUNT_ID, AWS_ACCESS_KEY_ID, AWS_SECRET_ACCESS_KEY   as publish-release.sh
#   KEYPASTE_R2_ENDPOINT          override the endpoint
#   KEYPASTE_RELEASE_DEFINITION   the definition to read (default release-targets.json)
#   KEYPASTE_FEED_ORIGIN          the origin the write is read back from (default https://dl.keypaste.com), for a rehearsal bucket
set -euo pipefail

readonly PRODUCTION_ORIGIN='https://dl.keypaste.com'
readonly PRODUCTION_BUCKET='keypaste-public-dl'
readonly ORIGIN="${KEYPASTE_FEED_ORIGIN:-$PRODUCTION_ORIGIN}"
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
[ "${url:-}" = "${KEYPASTE_FEED_ORIGIN:-https://dl.keypaste.com}/latest.json" ] || exit 22
cp "$BUCKET_DIR/latest.json" "$out"
FAKE
  chmod +x "$work/shim/aws" "$work/shim/curl"
  export BUCKET_DIR="$work/bucket" CALLS="$work/calls" KEYPASTE_RELEASE_DEFINITION="$work/definition.json"
  export R2_BUCKET=keypaste-public-dl R2_ACCOUNT_ID=fixture AWS_ACCESS_KEY_ID=fixture AWS_SECRET_ACCESS_KEY=fixture KEYPASTE_FEED_READ_ATTEMPTS=1

  failures=0
  # A refusal case can name the refusal it must reach in SAYS, so a check that another one shadows is noticed when removed.
  expect() { # expect <refused|written> <what> <args...>
    local want="$1" what="$2" rc=0; shift 2
    : > "$CALLS"
    PATH="$work/shim:$PATH" bash "$self" "$@" > "$work/out" 2>&1 || rc=$?
    local wrote; wrote="$(grep -c '^put ' "$CALLS" || true)"
    if { [ "$want" = refused ] && { [ "$rc" -eq 0 ] || [ "$wrote" -ne 0 ]; }; } \
      || { [ "$want" = written ] && { [ "$rc" -ne 0 ] || [ "$wrote" -ne 1 ]; }; } \
      || { [ -n "${SAYS:-}" ] && ! grep -qF -- "$SAYS" "$work/out"; }; then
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
  SAYS='still advertises 1.0.2' expect refused 'a move back while the version the feed names is still advertised' --back-to 1.0.1
  SAYS='read back only from' KEYPASTE_FEED_ORIGIN=https://rehearsal.example \
    expect refused 'the production bucket read back from another origin' 1.0.1
  SAYS='read back only from' R2_BUCKET=rehearsal expect refused 'another bucket read back from the production origin' 1.0.1

  # 1.0.2 is withdrawn: no longer advertised, so 1.0.1 is the last known good, though a backport, 0.9.9, comes after it.
  jq '.published |= map(if .version == "1.0.2" then .advertised = false else . end | select(.version != "1.0.6"))
      | .published = [{"version": "1.0.0", "component": "app", "advertised": true}] + .published
        + [{"version": "0.9.9", "component": "app", "advertised": true}]' \
    "$work/definition.json" > "$work/withdrawn.json"
  for v in 1.0.0 0.9.9; do mkdir -p "$BUCKET_DIR/v$v" && : > "$BUCKET_DIR/v$v/keypaste-app-$v-manifest.json"; done
  KEYPASTE_RELEASE_DEFINITION="$work/withdrawn.json" expect refused 'a withdrawn version, forward' 1.0.2
  SAYS='makes that 1.0.1' KEYPASTE_RELEASE_DEFINITION="$work/withdrawn.json" \
    expect refused 'a move back past the last known good' --back-to 1.0.0
  SAYS='makes that 1.0.1' KEYPASTE_RELEASE_DEFINITION="$work/withdrawn.json" \
    expect refused 'a move back to a backport listed after the last known good' --back-to 0.9.9
  R2_BUCKET=rehearsal KEYPASTE_RELEASE_DEFINITION="$work/withdrawn.json" KEYPASTE_FEED_ORIGIN=https://rehearsal.example \
    expect written 'a move back to the last known good, in a rehearsal bucket read back from its origin' --back-to 1.0.1
  [ "$(jq -c . "$BUCKET_DIR/latest.json")" = '{"schema":1,"version":"1.0.1"}' ] \
    || { echo "FAIL: the feed reads $(cat "$BUCKET_DIR/latest.json")"; failures=$((failures + 1)); }
  KEYPASTE_RELEASE_DEFINITION="$work/withdrawn.json" expect refused 'a move back to the version the feed names' --back-to 1.0.1
  expect written 'forward again once the version is advertised again' 1.0.2
  grep -v '^put \|^s3 cp\|^s3api' "$CALLS" && { echo 'FAIL: an aws call outside the allowed verbs'; failures=$((failures + 1)); }

  [ "$failures" -eq 0 ] || die "$failures update feed case(s) failed"
  echo "publish-update-feed.sh: every refusal held, and the feed moved back only to the last known good"
  exit 0
fi

back=false
if [ "${1:-}" = --back-to ]; then
  back=true
  shift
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
[ "$bucket" = "$PRODUCTION_BUCKET" ] && [ "$ORIGIN" = "$PRODUCTION_ORIGIN" ] \
  || { [ "$bucket" != "$PRODUCTION_BUCKET" ] && [ "$ORIGIN" != "$PRODUCTION_ORIGIN" ]; } \
  || die "$PRODUCTION_BUCKET is read back only from $PRODUCTION_ORIGIN, and another bucket only from another origin; $bucket and $ORIGIN disagree"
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
  later="$(printf '%s\n%s\n' "$current" "$version" | sort -t. -k1,1n -k2,2n -k3,3n | tail -n 1)"
  if [ "$back" = true ]; then
    [ "$current" != "$version" ] && [ "$later" = "$current" ] \
      || die "the feed names $current; --back-to moves it only to an earlier version, and $version is not earlier"
    jq -e --arg v "$current" '[.published[] | select(.version == $v and .component == "app" and .advertised == true)] | length == 0' \
      "$definition" >/dev/null \
      || die "$definition still advertises $current for the app; withdraw it there first (docs/RELEASE.md)"
    last_known_good="$(jq -r '[.published[] | select(.component == "app" and .advertised == true and (.version | test("^[0-9]+\\.[0-9]+\\.[0-9]+$")))]
      | sort_by(.version | split(".") | map(tonumber)) | last | .version' "$definition")"
    [ "$version" = "$last_known_good" ] \
      || die "$version is not the last known good; $definition makes that $last_known_good, the highest release advertised for the app"
  else
    [ "$current" != "$version" ] && [ "$later" = "$version" ] \
      || die "the feed names $current; it only moves forward, and $version is not later"
  fi
  echo "the feed moves from $current to $version"
elif [ "$back" = true ] && grep -q 'NoSuchKey' "$work/err"; then
  die "there is no feed to move back"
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
