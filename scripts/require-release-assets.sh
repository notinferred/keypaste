#!/usr/bin/env bash
# Decides whether a staged directory is a complete, publishable release, and nothing else.
#
# This is the last thing between a directory and a public bucket. It was three step bodies in
# release.yml's publish job, which runs only when guard says publish=true - so it ran only on a tag
# and only against the one directory a real release built. A decision only a tag reaches belongs in a script a fixture can drive, applied to the steps with
# the most to lose: the decision is here, a fixture drives it, and the workflow calls it.
#
# What it refuses, and why each is not covered by the others:
#   - a checksum that does not verify. The archives were built on a machine per target and travelled
#     through artifact storage; a corrupt transport is otherwise invisible.
#   - the wrong assets, against a number and a floor, per component. Equality with the number
#     release-targets.json advertises catches a target that failed to build. A floor of every RID that
#     component has already published catches the edit that drops a target from the definition, which
#     equality alone would happily agree with, even when the same edit adds another target. The number
#     counts only the targets this version publishes (scripts/lib/published-by.jq), and the floor still
#     holds every RID already published.
#   - a file that is not a release asset. The upload is recursive, so a stray vault fixture, a build
#     log or an .env picked up by a future edit to packaging would be published silently. The
#     expected names come from the definition, not from a list written out here.
#   - an asset with no checksum beside it, and a checksum with no asset beside it. An allowlist
#     alone is satisfied by an empty directory and by half a release.
#   - a release without its manifest or its attestation bundle, or without the source, the Claude Desktop extension and SHA256SUMS
#     they vouch for. Once published a prefix cannot be completed, so a version uploaded without
#     its provenance could never be verified.
#   - a PACKAGE offered for publication that is not signed. A package is a thing a stranger
#     double-clicks, so it is published signed or it is not published at all. The cli
#     declares no packages, so this rule cannot reach it; it starts deciding the day the definition
#     offers one. Two exceptions, by name: the linux-x64 and linux-arm64 AppImages, which Linux gives no
#     platform signature to check, publish unsigned when they record unsigned_basis "attestation" and their
#     component names the provenance that attests them, as the Linux CLI archives do; and the linux-x64 and
#     linux-arm64 .deb and .rpm with the linux-x64 repository metadata, which record unsigned_basis
#     "repository": apt and dnf check them against the repository metadata signed on a local computer after
#     publication (docs/RELEASE.md), and
#     their component names the provenance that attests them until then. Any other package claiming
#     either basis is refused.
#
# One invocation covers every component being published, because they share one directory and one
# upload: asked about the cli alone, this would see the desktop packages as strays. The allowlist is
# therefore the union, while the two counts stay per component.
#
# Usage:
#   require-release-assets.sh [--component <c>]... <version> <dir>
#   require-release-assets.sh --component <c> --publishable
#
# --publishable answers whether a component may be published at all, without looking at a directory:
#   0  every package it offers is public and signed, or is one of the two exceptions, or it publishes archives
#   2  it is declared and not yet publishable, in the one recorded shape: the policy is none, every
#      package is internal and unsigned, and signing.until names the step that lifts it
#   1  anything else, including a half-signed mixture. A component does not drop out of a release
#      quietly.
#
# Environment:
#   KEYPASTE_RELEASE_DEFINITION  the definition to read (default: release-targets.json)
set -euo pipefail

readonly DEFINITION="${KEYPASTE_RELEASE_DEFINITION:-release-targets.json}"
LIB="$(cd "$(dirname "${BASH_SOURCE[0]}")/lib" && pwd)"
readonly LIB

die() { echo "::error::$*" >&2; exit 1; }

# Windows jq writes CRLF, and a CR riding on a filename makes every advertised archive both absent
# and unrecognised at once - which reads like a broken release rather than a broken read. Stripped
# at every jq call here for the reason verify-release-matrix.sh strips it at one: a call site is a
# thing somebody adds without.
CR="$(printf '\r')"
US="$(printf '\037')"
jqr() { command jq -r "$@" | tr -d "$CR"; }

COMPONENTS=()
PUBLISHABLE=false
while [ $# -gt 0 ]; do
  case "$1" in
    --component) [ $# -ge 2 ] || die "--component needs a component name"; COMPONENTS+=("$2"); shift 2 ;;
    --publishable) PUBLISHABLE=true; shift ;;
    *) break ;;
  esac
done
[ ${#COMPONENTS[@]} -gt 0 ] || COMPONENTS=(cli)

[ -f "$DEFINITION" ] || die "no release definition at $DEFINITION"
command -v jq >/dev/null 2>&1 || die "no jq; this gate reads the definition and cannot run without it"

for c in "${COMPONENTS[@]}"; do
  # shellcheck disable=SC2016 # the jq program names its own $variables
  [ "$(jqr --arg c "$c" '.components | has($c)' "$DEFINITION")" = "true" ] \
    || die "$DEFINITION declares no component $c"
done

# ---------------------------------------------------------------------------
# --publishable: a question about the definition alone.
# ---------------------------------------------------------------------------
if [ "$PUBLISHABLE" = true ]; then
  [ ${#COMPONENTS[@]} -eq 1 ] || die "--publishable answers about one component at a time"
  c="${COMPONENTS[0]}"
  # shellcheck disable=SC2016 # the jq program names its own $variables
  packages='.components[$c].targets[] | (.packages // [])[]'
  total="$(jqr --arg c "$c" "[$packages] | length" "$DEFINITION")"
  offered="$(jqr --arg c "$c" "[$packages | select(.internal == false)] | length" "$DEFINITION")"
  held="$(jqr --arg c "$c" "[$packages | select(.internal == true and .signed == false)] | length" "$DEFINITION")"
  # The two exceptions are the only unsigned packages that count as publishable; unsigned_allowed below is the same rule.
  # shellcheck disable=SC2016 # the jq program names its own $variables
  unsigned="$(jqr --arg c "$c" '.components[$c] as $comp | [$comp.targets[] | .rid as $rid | (.packages // [])[]
    | select(.internal == false and .signed != true)
    | select((($rid == "linux-x64" or $rid == "linux-arm64") and .signed == false and ($comp.provenance.workflow // "") != ""
              and ((.kind == "appimage" and .unsigned_basis == "attestation")
                   or ((.kind == "deb" or .kind == "rpm") and .unsigned_basis == "repository")
                   or (.kind == "repository" and $rid == "linux-x64" and .unsigned_basis == "repository"))) | not)] | length' "$DEFINITION")"
  # shellcheck disable=SC2016 # the jq program names its own $variables
  policy="$(jqr --arg c "$c" '.components[$c].signing.policy // ""' "$DEFINITION")"
  # shellcheck disable=SC2016 # the jq program names its own $variables
  origin="$(jqr --arg c "$c" '.components[$c].origin // ""' "$DEFINITION")"
  # shellcheck disable=SC2016 # the jq program names its own $variables
  lifts="$(jqr --arg c "$c" '[.components[$c].signing.until // []] | flatten | length' "$DEFINITION")"

  [ -n "$origin" ] || { echo "::error::$c has no origin, so nothing of it can be published" >&2; exit 1; }

  if [ "$total" -eq 0 ] || { [ "$offered" -eq "$total" ] && [ "$unsigned" -eq 0 ] && [ "$policy" != none ]; }; then
    echo "  ok  $c is publishable"
    exit 0
  fi
  if [ "$policy" = none ] && [ "$held" -eq "$total" ] && [ "$lifts" -ge 1 ]; then
    # shellcheck disable=SC2016 # the jq program names its own $variables
    echo "  $c is declared and not yet publishable: the signing policy is none and all $total package(s) stay internal and unsigned until $(jqr --arg c "$c" '.components[$c].signing.until | join(", ")' "$DEFINITION")"
    exit 2
  fi
  echo "::error::$c is neither publishable nor in the one recorded not-yet state: policy $policy, $offered of $total package(s) offered, $unsigned of those unsigned" >&2
  exit 1
fi

VERSION="${1:-}"
DIR="${2:-}"
[ -n "$VERSION" ] || die "usage: require-release-assets.sh [--component <c>]... <version> <dir>"
[ -n "$DIR" ] || die "usage: require-release-assets.sh [--component <c>]... <version> <dir>"
[ -d "$DIR" ] || die "no directory at $DIR"

# ---------------------------------------------------------------------------
# What each component contributes, and the number and the floor it is held to.
# ---------------------------------------------------------------------------

# rid and name, so the floor below can be about RIDs rather than about however many files a RID
# happens to carry. A component publishing two packages for one RID must not read as two RIDs.
pairs_of() {
  # shellcheck disable=SC2016 # the jq program names its own $variables
  jqr -L "$LIB" --arg v "$VERSION" --arg c "$1" '
    include "published-by";
    .components[$c] as $comp
    | if ($comp.publishes // "") == "packages"
      then $comp.targets[] | . as $t | (.packages // [])[] | select(.internal == false)
           | .pattern
           | split("{version}") | join($v)
           | split("{rid}")     | join($t.rid)
           | [$t.rid, .]
      else $comp.targets[] | select(published_by($v)) | . as $t | $comp.archive_pattern
           | split("{version}") | join($v)
           | split("{rid}")     | join($t.rid)
           | split("{ext}")     | join($t.archive)
           | [$t.rid, .]
      end
    | @tsv' "$DEFINITION"
}

want_of() {
  # shellcheck disable=SC2016 # the jq program names its own $variables
  jqr -L "$LIB" --arg v "$VERSION" --arg c "$1" '
    include "published-by";
    .components[$c] as $comp
    | if ($comp.publishes // "") == "packages"
      then [$comp.targets[] | [(.packages // [])[] | select(.internal == false)] | length] | add // 0
      else [$comp.targets[] | select(published_by($v))] | length
      end' "$DEFINITION"
}

# jq's max of an empty list is null, and a component that has published nothing yet has exactly that.
# `// 0` makes an unpublished component the number zero rather than an unreadable answer.
floor_of() {
  # shellcheck disable=SC2016 # the jq program names its own $variables
  jqr --arg c "$1" '[.published[] | select(.component == $c) | .rids[]] | unique | .[]' "$DEFINITION"
}

provenance_name() {
  # shellcheck disable=SC2016 # the jq program names its own $variables
  jqr --arg v "$VERSION" --arg f "$1" --arg c "$2" \
    '.components[$c].provenance[$f] // empty | split("{version}") | join($v)' "$DEFINITION"
}

# A package is offered for publication by recording internal: false, and that flag is the only thing
# read here. It flips when signing turns on, so this same code refuses the desktop today
# - nothing is offered - and demands a signature then, rather than being remembered.
offered_packages() {
  local c
  for c in "${COMPONENTS[@]}"; do
    # shellcheck disable=SC2016 # the jq program names its own $variables
    jqr --arg c "$c" '
      .components[$c] as $comp
      | $comp.targets[] | . as $t
      | (.packages // [])[] | select(.internal == false)
      | [$c, $t.rid, (.kind // ""), ($comp.signing.policy // ""), (.signed | tostring),
         (.unsigned_basis // ""), ($comp.provenance.workflow // "")]
      | join("")' "$DEFINITION"
  done
}

# The unsigned packages that may publish: the linux-x64 and linux-arm64 AppImages, attested in place of a signature, and
# their .deb and .rpm with the one linux-x64 repository metadata, which apt and dnf check against the signed repository.
unsigned_allowed() {
  case "$rid" in linux-x64 | linux-arm64) ;; *) return 1 ;; esac
  [ "$signed" = false ] && [ -n "$attested_by" ] || return 1
  case "$kind:$basis:$rid" in
    appimage:attestation:* | deb:repository:* | rpm:repository:* | repository:repository:linux-x64) return 0 ;;
    *) return 1 ;;
  esac
}

bad=0

while IFS="$US" read -r c rid kind policy signed basis attested_by; do
  [ -n "$c" ] || continue
  # One line each, so a fixture can delete either and get a working script that fails open, rather
  # than a syntax error. A control that cannot reproduce the old answer proves nothing.
  [ "$signed" = "true" ] || unsigned_allowed || { echo "::error::$c/$rid: the $kind package is offered for publication and is not recorded signed" >&2; bad=1; }
  [ -z "$basis" ] || unsigned_allowed || { echo "::error::$c/$rid: the $kind package claims $basis in place of a signature, which only the attested linux-x64 and linux-arm64 AppImages, their .deb and .rpm, and the linux-x64 repository metadata may" >&2; bad=1; }
  [ "$policy" != none ] || { echo "::error::$c/$rid: the $kind package is offered for publication while the $c signing policy is none" >&2; bad=1; }
done < <(offered_packages)

expected=""
source_archive="keypaste-${VERSION}-source.tar.gz"
desktop_extension="keypaste-${VERSION}.mcpb"
# macOS's bash 3.2 has no associative arrays, so each component's values are variables named after it.
put() {
  case "$2" in '' | *[!A-Za-z0-9_]*) die "component name $2 is not a plain word" ;; esac
  printf -v "$1_$2" '%s' "$3"
}
got() { local name="$1_$2"; printf '%s' "${!name}"; }

for c in "${COMPONENTS[@]}"; do
  pairs="$(pairs_of "$c")"
  put NAMES_OF "$c" "$(printf '%s\n' "$pairs" | sed '/^$/d' | cut -f2)"
  put RIDS_OF "$c" "$(printf '%s\n' "$pairs" | sed '/^$/d' | cut -f1)"
  put WANT "$c" "$(want_of "$c")"
  put FLOOR "$c" "$(floor_of "$c")"
  case "$(got WANT "$c")" in '' | *[!0-9]*) die "$DEFINITION gave no count for $c; refusing without a verified answer" ;; esac

  manifest="$(provenance_name manifest_pattern "$c")"
  bundle="$(provenance_name bundle_pattern "$c")"
  [ -n "$manifest" ] && [ -n "$bundle" ] \
    || die "$DEFINITION names no manifest or attestation bundle for $c $VERSION"
  expected="$(printf '%s\n%s\n%s' "$expected" "$manifest" "$bundle")"
  [ -z "$(got NAMES_OF "$c")" ] || expected="$(printf '%s\n%s' "$expected" "$(got NAMES_OF "$c")")"

  # The corresponding source, the Claude Desktop extension and the aggregate SHA256SUMS belong to the release rather than to a
  # component, and ride with whichever one publishes the archives.
  # shellcheck disable=SC2016 # the jq program names its own $variables
  if [ "$(jqr --arg c "$c" '.components[$c].publishes // ""' "$DEFINITION")" = archives ]; then
    expected="$(printf '%s\n%s\n%s\nSHA256SUMS' "$expected" "$source_archive" "$desktop_extension")"
  fi
done
expected="$(printf '%s\n' "$expected" | sed '/^$/d')"

cd "$DIR"

# dotglob is load-bearing: bash's * skips dotfiles and `aws s3 cp --recursive` uploads them, so
# without it a planted .env walks past this and onto a public origin. Observed once.
shopt -s dotglob nullglob

built=0
for f in *; do
  [ -f "$f" ] || { echo "::error::$f is not a regular file" >&2; bad=1; continue; }
  case "$f" in
    *.sha256)
      [ -f "${f%.sha256}" ] || { echo "::error::$f has no asset beside it" >&2; bad=1; }
      continue
      ;;
  esac
  if grep -qxF -- "$f" <<<"$expected"; then
    built=$((built + 1))
  else
    echo "::error::$f is not a release asset and must not be published" >&2
    bad=1
  fi
done

while IFS= read -r f; do
  [ -n "$f" ] || continue
  [ -f "$f" ] || { echo "::error::$f is missing, and a release published without it can never be verified" >&2; bad=1; }
done < <(printf '%s\n' "$expected" | grep -E '(-source\.tar\.gz|\.mcpb$|^SHA256SUMS$|-manifest\.json$|\.sigstore\.jsonl$)' || true)

# Every advertised asset is present, with its checksum, and that checksum verifies. Counted per
# component, and by RID, so one component's surplus cannot cover another's gap.
for c in "${COMPONENTS[@]}"; do
  present=0
  while IFS= read -r a; do
    [ -n "$a" ] || continue
    [ -f "$a" ] || { echo "::error::$a is advertised and missing from this release" >&2; bad=1; continue; }
    [ -f "$a.sha256" ] || { echo "::error::$a has no checksum beside it" >&2; bad=1; continue; }
    if command -v sha256sum >/dev/null 2>&1; then
      sha256sum -c "$a.sha256" >/dev/null 2>&1 || { echo "::error::$a does not match its checksum" >&2; bad=1; }
    else
      shasum -a 256 -c "$a.sha256" >/dev/null 2>&1 || { echo "::error::$a does not match its checksum" >&2; bad=1; }
    fi
    present=$((present + 1))
  done < <(printf '%s\n' "$(got NAMES_OF "$c")")

  covered=""
  while IFS= read -r r; do
    [ -n "$r" ] || continue
    case " $covered " in *" $r "*) ;; *) covered="$covered $r" ;; esac
  done < <(printf '%s\n' "$(got RIDS_OF "$c")")

  # Both on one line each, so verify-release-preflight.sh can delete the floor and get the shape
  # equality alone agrees with, rather than a syntax error. A control that cannot reproduce the old
  # answer proves nothing about the new one.
  [ "$present" -eq "$(got WANT "$c")" ] || { echo "::error::$present built $c assets, $DEFINITION advertises $(got WANT "$c")" >&2; bad=1; }
  for r in $(got FLOOR "$c"); do case " $covered " in *" $r "*) ;; *) echo "::error::$c $r was already published and is not built; a release cannot shrink" >&2; bad=1 ;; esac; done
done

[ "$bad" -eq 0 ] || die "refusing to publish $DIR"
echo "  ok  $built advertised assets, their checksums, the corresponding source, the Claude Desktop extension, SHA256SUMS, and a manifest and bundle for: ${COMPONENTS[*]}"
