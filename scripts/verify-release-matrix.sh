#!/usr/bin/env bash
# Holds release-targets.json, the workflows, the csprojs and the download pages to one answer about
# what keypaste ships (docs/RELEASE.md requirement 1).
#
# THE DISTINCTION THIS FILE RESTS ON. release-targets.json holds two different records and they must
# not be confused:
#
#   .components[].targets  the ADVERTISED set - what the pipeline builds. It drives the matrices.
#   .published             an append-only record of releases that actually happened.
#
# The download pages advertise `.published`, never the tag. That is what stops a release candidate
# demanding rc filenames on the install page: a candidate carries -rc.1 through binaries, archives and the
# changelog while the install page keeps naming the last published version. docs/RELEASE.md
# requirement 5's "keep the last verified release advertised until its replacement passes" is the
# same rule seen from the other side, and it falls out of the shape rather than being a case here.
#
# WHAT CATCHES A BAD EDIT TO THE DEFINITION ITSELF. If the matrix, the asset count and the allowlist
# all read one file, dropping a target makes all three agree and it vanishes from a release with
# everything green. So:
#
#   - `published` is append-only, checked against GIT HISTORY, not only against itself. The in-file
#     rule (every published rid is still advertised) is one commit away from being edited around;
#     prior revisions of this file are not.
#   - `targets` and `source_only` must be DISJOINT. "An added target fails at build time" only
#     covers typos: a RID listed source_only is a real one that would build green on a real runner
#     and publish. Disjointness is what refuses each of them by name.
#   - An advertised target must CARRY ITS EVIDENCE - an OS floor with a named way it was
#     established, an install check or a written reason it has none. Silence is not an answer, so
#     adding a target is a wide edit rather than a one-line one.
#
# WHAT IT CANNOT HOLD, said here rather than left to be assumed:
#
#   - KEYPASTE.COM. The product builds and releases without the site, so this reads only the
#     product's own pages; the site's own repository checks its download page. Checking the public origin is publication evidence - docs/RELEASE.md
#     requirements 4 and 7.
#   - AUTHENTICITY. --with-public-origin proves a published asset is still fetchable, not that it is
#     the bytes this project produced; scripts/verify-provenance.sh checks that.
#
# Usage:
#   verify-release-matrix.sh                       fixtures, repository and git history
#   verify-release-matrix.sh --with-public-origin  those, plus an anonymous fetch of published assets
#
# --with-public-origin is run by install.yml alone, which is already weekly-cron plus dispatch and
# already network-bound. ci.yml and release.yml's guard deliberately do NOT run it: a Cloudflare
# blip must not redden main or block a tag, and an unreachable origin is not evidence about this
# file. It tells the two apart with a positive control, the way publish-release.sh does.
#
# NEGATIVE CONTROL: phase F runs the validator with its length check removed and requires it to
# ACCEPT a definition whose target list is null. If the weakened one refuses too, this gate fails: a
# fixture that cannot reproduce the condition proves nothing about the check.
set -euo pipefail

# The expected number is counted here rather than written down: a floor somebody raises by hand
# falls behind as cases are added, and a case that stops being driven then passes as a smaller suite.
readonly SELF="${BASH_SOURCE[0]}"
declared_cases() {
  local n
  n="$(grep -cE '^[[:space:]]*expect_(refusal|repo_refusal|history_refusal) ' "$SELF" || true)"
  case "$n" in "" | 0 | *[!0-9]*) echo "" ;; *) echo "$n" ;; esac
}

readonly DEFINITION="${KEYPASTE_RELEASE_DEFINITION:-release-targets.json}"
readonly PROPS="Directory.Build.props"
# docs/RELEASE.md owns what a floor_evidence value MEANS; this file owns what each one requires.
# Split that way on purpose: the definition carried the values and nothing carried their meaning,
# so "cited" could have been read as observation by anyone who never opened the script. The two
# lists are checked against each other in both directions below, so neither can grow alone.
readonly RELEASE_DOC="docs/RELEASE.md"
readonly FLOOR_RULES="container-check runner-image unverified cited none"

die() { echo "::error::$*" >&2; exit 1; }

MODE="${1:-}"
case "$MODE" in
  ""|--with-public-origin) ;;
  *) die "usage: verify-release-matrix.sh [--with-public-origin]" ;;
esac

command -v jq >/dev/null 2>&1 || die "no jq; this gate reads a JSON contract and cannot run without it"
[ -f "$DEFINITION" ] || die "no release definition at $DEFINITION"

PROBLEMS=()
note() { PROBLEMS+=("$*"); }

# Windows jq writes CRLF, and a CR riding on a key name turns .components."app" into a lookup that
# matches nothing - which reads exactly like a component with no targets. So this gate refused its
# own definition on the machine it is developed on and would have passed on every runner, which is
# the wrong way round for a check whose whole purpose is to be run here. Only the LAST key escapes
# it, because command substitution strips one trailing newline and nothing else.
#
# Stripped at the one place every read goes through rather than at each call site, because a call
# site is a thing somebody adds without.
CR="$(printf '\r')"
jqr() { command jq -r "$@" | tr -d "$CR"; }

# Repository files are read the same way: .editorconfig does not promise LF for every one of them.
noc() { tr -d "$CR"; }

# A jq read that must produce a NUMBER. jq 1.6 exits 0 on no output, so a check resting on
# `jq -e` failing is a check that passes on the emptiest possible answer. Require digits instead.
count_of() {
  local file="$1" filter="$2" n
  n="$(jqr "$filter // empty | length" "$file" 2>/dev/null || true)"
  case "$n" in
    "" | *[!0-9]*) echo "" ;;
    *) echo "$n" ;;
  esac
}

json_array() { jqr "$2 // empty | .[]" "$1" 2>/dev/null || true; }

# A comment naming a flag is prose about it, not a use of it, and these headers quote the very flags
# asserted present.
code_of() { grep -vE '^[[:space:]]*#' "$1" | noc; }

# Asks whether a workflow's code contains a string, WITHOUT a pipe to a reader that exits early.
# `grep -q` returns at its first match, and under `set -o pipefail` an upstream still writing into
# that closed pipe makes the pipeline 141 - so a string that IS present reads as absent, and which
# answer you get depends on who lost the race: one run of the guard reported a changelog lookup
# release.yml still makes as absent while another read the same commit correctly. `case` is what holds() already uses and starts no process to race with.
code_has() {
  local body
  body="$(code_of "$1")"
  case "$body" in *"$2"*) return 0 ;; esac
  return 1
}

# Space-delimited membership, so "$rid" never matches a longer neighbour.
holds() {
  local haystack=" $1 " needle="$2"
  case "$haystack" in *" $needle "*) return 0 ;; esac
  return 1
}

flatten() { tr "\n" " "; }

is_sha256() {
  case "$1" in *[!0-9a-f]*) return 1 ;; esac
  [ "${#1}" -eq 64 ]
}

# The permitted floor_evidence values, read out of docs/RELEASE.md rather than restated here, so
# the table a reader is sent to is the table the gate obeys. The header cell says `floor_evidence`,
# which carries an underscore and therefore cannot be mistaken for one of its own values.
floor_vocab_from_doc() {
  local doc="${1:-$RELEASE_DOC}"
  [ -f "$doc" ] || return 0
  # shellcheck disable=SC2016 # the sed pattern matches literal backticks
  awk '/^## Floor evidence/ { inside = 1; next } inside && /^## / { inside = 0 } inside' "$doc" \
    | noc | sed -n 's/^| `\([a-z][a-z-]*\)` |.*/\1/p'
}
FLOOR_VOCAB="$(floor_vocab_from_doc | flatten)"


# ---------------------------------------------------------------------------
# 1. The definition, judged on its own. Fixtures drive exactly this function.
# ---------------------------------------------------------------------------
validate_definition() {
  local def="$1" weakened="${2:-}"
  local before=${#PROBLEMS[@]}

  jq -e . "$def" >/dev/null 2>&1 || { note "$def is not parseable JSON"; return 1; }

  [ "$(jqr '.schema // empty' "$def")" = "1" ] || note "schema is not 1"

  local components
  components="$(jqr '.components // {} | keys[]' "$def" 2>/dev/null || true)"
  [ -n "$components" ] || { note "no components"; return 1; }

  local source_only
  source_only="$(json_array "$def" '.source_only' | flatten)"

  local c
  for c in $components; do
    local n
    n="$(count_of "$def" ".components.\"$c\".targets")"

    # THE check the negative control removes. A definition whose targets are null or missing reads
    # as an empty array to fromJSON, GitHub skips the job, skips publish through needs:, and reports
    # the workflow green - a release that built nothing and said so nowhere.
    if [ "$weakened" != "--weakened" ]; then
      [ -n "$n" ] || { note "$c: target count is not a number"; continue; }
      [ "$n" -ge 1 ] || { note "$c: no targets"; continue; }
    else
      [ -n "$n" ] || n=0
    fi

    local rids
    rids="$(json_array "$def" ".components.\"$c\".targets | map(.rid)" | flatten)"

    # One jq call for the whole component rather than one per field. Nine spawns per target across
    # nineteen fixtures is about fifteen hundred processes, which costs a minute on Windows and made
    # the gate something a person would rather not run - and a gate nobody runs catches nothing.
    #
    # Indexed rather than selected by rid: two targets sharing one rid is a case this has to name,
    # and `select(.rid == ...)` would answer about both of them at once and report the collision as
    # a nonsense field value instead.
    local seen="" rid i runner archive floor evidence caveat citation install absent advertised publish origin
    origin="$(jqr ".components.\"$c\".origin // empty" "$def")"

    # A component says which of its artifacts it publishes rather than this inferring it from
    # whether a target happens to declare a package: the two numbers require-release-assets.sh holds
    # a release to have to come from independent reads of the definition.
    local publishes declared_packages
    publishes="$(jqr ".components.\"$c\".publishes // empty" "$def")"
    case "$publishes" in
      archives | packages) ;;
      "") note "$c: does not say whether it publishes archives or packages" ;;
      *) note "$c: publishes '$publishes', which is neither archives nor packages" ;;
    esac
    declared_packages="$(count_of "$def" "[.components.\"$c\".targets[]? | (.packages // [])[]]")"
    if [ "$publishes" = packages ] && [ "${declared_packages:-0}" -eq 0 ]; then
      note "$c: publishes packages and declares none"
    fi

    # Whatever reaches a public origin is verified against a manifest and an attestation bundle, so
    # a component with an origin names both and names the workflow whose attestation covers them.
    # That is not always the workflow that built it: release.yml attests what it publishes.
    if [ -n "$origin" ]; then
      local pm pb pw
      pm="$(jqr ".components.\"$c\".provenance.manifest_pattern // empty" "$def")"
      pb="$(jqr ".components.\"$c\".provenance.bundle_pattern // empty" "$def")"
      pw="$(jqr ".components.\"$c\".provenance.workflow // .components.\"$c\".workflow // empty" "$def")"
      [ -n "$pw" ] || note "$c: has an origin and names no workflow to attest what it publishes"
      case "$pm" in
        "") note "$c: has an origin and no provenance manifest_pattern" ;;
        *"{version}"*) ;;
        *) note "$c: provenance manifest_pattern '$pm' does not carry {version}" ;;
      esac
      case "$pb" in
        "") note "$c: has an origin and no provenance bundle_pattern" ;;
        *"{version}"*) ;;
        *) note "$c: provenance bundle_pattern '$pb' does not carry {version}" ;;
      esac
    fi

    # Unit separator rather than @tsv: a tab is IFS *whitespace*, so bash collapses runs of them and
    # an absent os_floor beside an absent caveat silently shifts every later field one place left.
    while IFS=$'\037' read -r i rid runner archive floor evidence caveat citation install absent advertised publish; do
      [ -n "$i" ] || continue
      if [ -z "$rid" ]; then
        note "$c: target $i has no rid"
        continue
      fi
      if holds "$seen" "$rid"; then note "$c: $rid listed twice"; fi
      seen="$seen $rid"

      [ -n "$runner" ] || note "$c/$rid: no runner"
      [ -n "$archive" ] || note "$c/$rid: no archive format"

      # A target sitting in source_only is not a typo a build failure would catch: each RID there is
      # a valid one that would build and publish.
      if holds "$source_only" "$rid"; then
        note "$c/$rid: advertised and listed source_only; those sets must be disjoint"
      fi

      # An OS floor is a claim to a stranger about their machine. It carries how it was established
      # or it is not made at all. WHICH values exist is docs/RELEASE.md's answer, read at run time;
      # WHAT each one must carry is this block's. Neither half is worth much alone: the definition
      # held the values and nothing held their meaning, so `cited` - which is a citation and
      # explicitly not an observation - could be read as proof by anyone who never opened this file.
      if [ -n "$FLOOR_VOCAB" ] && ! holds "$FLOOR_VOCAB" "$evidence"; then
        note "$c/$rid: floor_evidence '$evidence' is not defined in $RELEASE_DOC"
      fi
      case "$evidence" in
        container-check | runner-image | unverified | cited)
          [ -n "$floor" ] || note "$c/$rid: floor_evidence $evidence but no os_floor" ;;
        none)
          [ -z "$floor" ] || note "$c/$rid: os_floor '$floor' with floor_evidence none" ;;
      esac

      # A floor no run backs carries the sentence that says so, and a cited one carries what it
      # cites. Both are published verbatim, which is what makes deleting either from a page visible.
      case "$evidence" in
        unverified | cited)
          [ -n "$caveat" ] || note "$c/$rid: floor_evidence $evidence with no floor_caveat to publish" ;;
      esac
      if [ "$evidence" = "cited" ] && [ -z "$citation" ]; then
        note "$c/$rid: floor_evidence cited with no floor_citation to point at"
      fi

      if [ -z "$install" ] && [ -z "$absent" ]; then
        note "$c/$rid: no install_check and no written reason it has none"
      fi

      if [ "$advertised" = "true" ] && [ -z "$origin" ]; then
        note "$c/$rid: advertised but the component has no origin to advertise"
      fi

      # scripts/lib/published-by.jq reads these two values, and any other would be read as published by every release.
      case "$publish" in
        "" | release | none) ;;
        *) note "$c/$rid: publish '$publish' is neither release nor none" ;;
      esac
    done <<TARGETS
$(jqr ".components.\"$c\".targets // [] | to_entries[] | [
     (.key | tostring),
     (.value.rid // \"\"), (.value.runner // \"\"), (.value.archive // \"\"),
     (.value.os_floor // \"\"), (.value.floor_evidence // \"\"), (.value.floor_caveat // \"\"),
     (.value.floor_citation // \"\"),
     (.value.install_check // \"\"), (.value.install_check_absent // \"\"),
     (.value.advertised | tostring), (.value.publish // \"\")
   ] | join(\"\u001f\")" "$def" 2>/dev/null || true)
TARGETS

    # Every RID the csproj declares is either packaged or explained. Silence would let a declared
    # target quietly stop being built.
    local declared reason
    declared="$(json_array "$def" ".components.\"$c\".runtime_identifiers" | flatten)"
    for rid in $declared; do
      if holds "$rids" "$rid"; then continue; fi
      reason="$(jqr ".components.\"$c\".declared_not_packaged[\"$rid\"] // empty" "$def")"
      [ -n "$reason" ] \
        || note "$c/$rid: declared in runtime_identifiers, not packaged, and no reason recorded"
    done
    for rid in $rids; do
      holds "$declared" "$rid" || note "$c/$rid: packaged but not in runtime_identifiers"
    done

    # An installer carries its version and target in its name, and while nothing of the component is
    # signed or published it says internal and unsigned in that name and in its record.
    local policy kind pattern internal signed tool_version tool_sha runtime_version runtime_sha tool_sha512 basis disclosed attested_by
    attested_by="$(jqr ".components.\"$c\".provenance.workflow // empty" "$def")"
    policy="$(jqr ".components.\"$c\".signing.policy // empty" "$def")"
    case "$policy" in none | authenticode) ;; *) note "$c: signing policy '$policy' is neither none nor authenticode" ;; esac
    case "$(jqr ".components.\"$c\".signing.macos // \"none\"" "$def")" in none | developer-id) ;; *) note "$c: macOS signing policy is neither none nor developer-id" ;; esac
    while IFS=$'\037' read -r rid kind pattern internal signed tool_version tool_sha runtime_version runtime_sha tool_sha512 basis disclosed; do
      [ -n "$rid" ] || continue
      # The exceptions to signed-or-unpublished: the Linux AppImages, attested as the Linux CLI is, and the Linux .deb and
      # .rpm with the one repository metadata archive, which apt and dnf check against the signed repository.
      if [ -n "$basis" ]; then
        case "$basis" in
          attestation)
            case "$kind:$rid" in appimage:linux-x64 | appimage:linux-arm64) true ;; *) false ;; esac \
              || note "$c/$rid: $kind package claims attestation in place of a signature, which only the linux-x64 and linux-arm64 AppImages may" ;;
          repository)
            case "$kind:$rid" in deb:linux-x64 | rpm:linux-x64 | deb:linux-arm64 | rpm:linux-arm64 | repository:linux-x64) true ;; *) false ;; esac \
              || note "$c/$rid: $kind package claims repository in place of a signature, which only the linux-x64 and linux-arm64 .deb and .rpm and the linux-x64 repository metadata may" ;;
          *) note "$c/$rid: $kind package names unsigned_basis '$basis'; the only bases are attestation and repository" ;;
        esac
        [ "$signed" = false ] || note "$c/$rid: $kind package names an unsigned_basis and is not recorded unsigned"
        [ -n "$attested_by" ] || note "$c/$rid: $kind package is published on its attestation and $c names no provenance workflow"
        [ "$disclosed" -ge 1 ] || note "$c/$rid: $kind package is published unsigned and names no page that discloses it"
      fi
      case "$pattern" in *"{version}"*"{rid}"*) ;; *) note "$c/$rid: $kind package '$pattern' does not carry {version} and {rid}" ;; esac
      if [ "$policy" = "none" ]; then
        [ "$signed" = "false" ] || note "$c/$rid: $kind package is not recorded unsigned while the $c signing policy is none"
        # Offering a package for publication is internal: false, and nothing may be offered while
        # nothing signs it. An origin is how a
        # component says where it WILL publish, so the policy is what says whether it may yet.
        [ "$internal" = "true" ] || note "$c/$rid: $kind package is not recorded internal while the $c signing policy is none"
        case "$pattern" in *internal*unsigned*) ;; *) note "$c/$rid: $kind package '$pattern' is not named internal and unsigned while the $c signing policy is none" ;; esac
      fi
      if [ -z "$origin" ]; then
        [ "$internal" = "true" ] || note "$c/$rid: $kind package is not recorded internal and $c has no origin to publish it"
      fi
      # An AppImage is built by a downloaded tool around a downloaded runtime, so both are held by
      # content hash rather than by a release name that can move.
      if [ "$kind" = "appimage" ]; then
        [ -n "$tool_version" ] && [ -n "$runtime_version" ] \
          || note "$c/$rid: appimage package does not name the appimagetool and runtime releases it uses"
        is_sha256 "$tool_sha" || note "$c/$rid: appimage package's appimagetool is not pinned by SHA-256"
        is_sha256 "$runtime_sha" || note "$c/$rid: appimage package's runtime is not pinned by SHA-256"
      fi
      # WixToolset.Sdk restores outside packages.lock.json, so its package is held by content hash.
      if [ "$kind" = "msi" ]; then
        case "$tool_sha512" in *[!A-Za-z0-9+/=]*) tool_sha512="" ;; esac
        [ "${#tool_sha512}" -eq 88 ] || note "$c/$rid: msi package's WixToolset.Sdk is not pinned by SHA-512"
      fi
    done <<PACKAGES
$(jqr ".components.\"$c\".targets // [] | .[] | .rid as \$rid | .packages // [] | .[] | [
     \$rid, (.kind // \"\"), (.pattern // \"\"), (.internal | tostring), (.signed | tostring),
     (.tool_version // \"\"), (.tool_sha256 // \"\"), (.runtime_version // \"\"), (.runtime_sha256 // \"\"),
     (.tool_sha512 // \"\"), (.unsigned_basis // \"\"), (.unsigned_disclosed_in // [] | length | tostring)
   ] | join(\"\")" "$def" 2>/dev/null || true)
PACKAGES
  done

  # The Artifact Signing dlib is restored by NuGet and held to both digests, for x64 signtool.
  local dlib_package dlib_version dlib_project dlib_sha512 dlib_path dlib_sha256
  IFS=$'\037' read -r dlib_package dlib_version dlib_project dlib_sha512 dlib_path dlib_sha256 <<DLIB || true
$(jqr '.signing.dlib // {} | [.package, .version, .project, .sha512, .path, .path_sha256] | map(. // "") | join("\u001f")' "$def" 2>/dev/null || true)
DLIB
  [ -n "$dlib_package" ] && [ -n "$dlib_version" ] && [ -n "$dlib_project" ] \
    || note "signing.dlib does not name the package, version and restore project it pins"
  case "$dlib_sha512" in *[!A-Za-z0-9+/=]*) dlib_sha512="" ;; esac
  [ "${#dlib_sha512}" -eq 88 ] || note "signing.dlib's package is not pinned by SHA-512"
  is_sha256 "$dlib_sha256" || note "signing.dlib's dll is not pinned by SHA-256"
  case "$dlib_path" in bin/x64/*.dll) ;; *) note "signing.dlib path '$dlib_path' is not the x64 dlib signtool x64 loads" ;; esac

  # Two components publishing into one prefix must not name the same manifest or bundle: the second
  # one written would silently replace the first, and a published prefix cannot be corrected.
  local pat dupes
  for pat in manifest_pattern bundle_pattern; do
    # shellcheck disable=SC2016 # the jq program names its own $variables
    dupes="$(jqr --arg f "$pat" '[.components[] | select(.origin != null) | .provenance[$f] // empty] | group_by(.) | map(select(length > 1)) | flatten | unique | join(", ")' "$def" 2>/dev/null || true)"
    [ -z "$dupes" ] || note "two components publish the same $pat: $dupes"
  done

  # A published component must still resolve to every RID and public package it recorded.
  local issues issue
  # shellcheck disable=SC2016 # the jq program names its own $variables
  issues="$(jqr -L scripts/lib '
    include "release-targets";
    .published[] as $p
    | select($p.provenance == true or .components[$p.component].publishes == "packages")
    | try (release_component($p.component; $p.version) | empty) catch .
  ' "$def")" || note "cannot check the published target sets"
  while IFS= read -r issue; do
    [ -z "$issue" ] || note "$issue"
  done <<< "$issues"

  # published: unique versions, and every rid it names is still advertised.
  local pubs
  pubs="$(count_of "$def" '.published')"
  [ -n "$pubs" ] || { note "published is not a list"; return 1; }
  [ "$pubs" -ge 1 ] || note "published is empty; the docs would have nothing to advertise"

  local versions="" i=0
  while [ "$i" -lt "$pubs" ]; do
    local v pc prid
    v="$(jqr ".published[$i].version // empty" "$def")"
    pc="$(jqr ".published[$i].component // empty" "$def")"
    if [ -z "$v" ]; then
      note "published[$i] has no version"
    else
      # Keyed on the component too: one version publishes the cli and the app as separate records
      # into one prefix, and those are two releases of two things, not one listed twice.
      if holds "$versions" "$v/$pc"; then note "published lists $v twice"; fi
      versions="$versions $v/$pc"
    fi
    if [ -n "$pc" ]; then
      local advertised_rids
      advertised_rids="$(json_array "$def" ".components.\"$pc\".targets | map(.rid)" | flatten)"
      for prid in $(json_array "$def" ".published[$i].rids"); do
        holds "$advertised_rids" "$prid" \
          || note "$v published $prid and it is no longer an advertised $pc target"
      done
    fi
    i=$((i + 1))
  done

  local ads
  ads="$(count_of "$def" '.published | map(select(.advertised == true))')"
  if { [ -z "$ads" ] || [ "$ads" -lt 1 ]; } && ! all_withdrawn "$def"; then
    note "no published release is marked advertised, and not every release is withdrawn; the download pages would have no version"
  fi

  [ ${#PROBLEMS[@]} -eq "$before" ]
}

# The release the download pages must name. Not the tag, not the last entry in file order, which an
# entry added out of order would make an older version, and not simply the highest published -
# 0.1.0-rc.1 is published and deliberately unadvertised.
ADVERTISED="$(cat scripts/lib/advertised-release.jq)"
readonly ADVERTISED
advertised_version() { jqr "$ADVERTISED | .version" "$1"; }
# Every release withdrawn, the state in which the pages offer only a source build (scripts/lib/all-withdrawn.jq).
all_withdrawn() { jq -e -f scripts/lib/all-withdrawn.jq "$1" > /dev/null 2>&1; }
advertised_origin() { jqr "$ADVERTISED | .origin" "$1"; }

archive_name() {
  local def="$1" c="$2" rid="$3" version="$4" ext
  ext="$(jqr ".components.\"$c\".targets[] | select(.rid == \"$rid\") | .archive" "$def")"
  jqr ".components.\"$c\".archive_pattern" "$def" \
    | sed -e "s/{version}/$version/g" -e "s/{rid}/$rid/g" -e "s/{ext}/$ext/g"
}

# What a published (component, rid) actually serves. A component publishing packages serves the
# package's name, not archive_pattern's, so asking the origin for the archive would report a
# published desktop release as missing.
published_name() {
  local def="$1" c="$2" rid="$3" version="$4" publishes
  # shellcheck disable=SC2016 # the jq program names its own $variables
  publishes="$(jqr --arg c "$c" '.components[$c].publishes // empty' "$def")"
  if [ "$publishes" = packages ]; then
    # shellcheck disable=SC2016 # the jq program names its own $variables
    jqr --arg c "$c" --arg rid "$rid" \
      '[.components[$c].targets[] | select(.rid == $rid) | (.packages // [])[] | select(.internal == false) | .pattern] | first // empty' "$def" \
      | sed -e "s/{version}/$version/g" -e "s/{rid}/$rid/g"
    return
  fi
  archive_name "$def" "$c" "$rid" "$version"
}

# ---------------------------------------------------------------------------
# 2. The definition against the repository: workflows, csprojs, documents.
# ---------------------------------------------------------------------------

# The RIDs a workflow will actually build. Two shapes are legitimate and each is checked as itself:
# a literal matrix, compared exactly; or a matrix derived from the definition, in which case
# equality holds by construction and what must be true is that no literal matrix survives beside it.
workflow_rids() {
  grep -oE "^[[:space:]]*-?[[:space:]]*rid:[[:space:]]*[A-Za-z0-9._-]+[[:space:]]*$" "$1" 2>/dev/null \
    | sed -E "s/.*rid:[[:space:]]*//; s/[[:space:]]*$//" | sort -u | flatten || true
}

validate_workflows() {
  local def="$1" root="$2" c workflow literal expected
  for c in $(jqr '.components | keys[]' "$def"); do
    workflow="$(jqr ".components.\"$c\".workflow" "$def")"
    if [ ! -f "$root/$workflow" ]; then
      note "$c: no workflow at $workflow"
      continue
    fi

    expected="$(json_array "$def" ".components.\"$c\".targets | map(.rid)" | sort -u | flatten)"
    literal="$(workflow_rids "$root/$workflow")"

    if [ -n "$literal" ]; then
      if [ "$literal" != "$expected" ]; then
        note "$workflow builds [$literal] and the definition advertises [$expected]"
      fi
    else
      grep -qF "release-targets.json" "$root/$workflow" \
        || note "$workflow has neither a literal rid matrix nor a read of release-targets.json"
    fi
  done
}

# A candidate needs every install check before its new targets can be advertised.
validate_install_jobs() {
  local def="$1" root="$2" candidate plan rows install line
  local workflow="$root/.github/workflows/install.yml"
  [ -f "$workflow" ] || { note "no install workflow at .github/workflows/install.yml"; return 1; }
  # shellcheck disable=SC2016 # these are literal workflow expressions
  for line in 'scripts/plan-install.sh --version "$REQUESTED"' 'installs: ${{ steps.plan.outputs.installs }}'; do
    code_has "$workflow" "$line" || note "install.yml does not publish its install plan through $line"
  done
  install="$(code_of "$workflow" | awk '/^  [^ ]/{inside = ($1 == "install:")} inside')"
  # shellcheck disable=SC2016 # these are literal workflow expressions
  for line in 'include: ${{ fromJSON(needs.origin.outputs.installs) }}' 'runs-on: ${{ matrix.os }}' \
    'TARGET: ${{ matrix.target }}' 'KEYPASTE_RID: ${{ matrix.rid }}' 'scripts/verify-install.sh "$TARGET"'; do
    case "$install" in *"$line"*) ;; *) note "install.yml does not use its install plan through $line" ;; esac
  done

  candidate="$(mktemp)"
  jq '.published = [{component:"cli", version:"9.9.9-rc.1", tag:"v9.9.9-rc.1", advertised:false,
                     provenance:true, rids:[.components.cli.targets[].rid]}]' "$def" > "$candidate"
  if ! plan="$(KEYPASTE_RELEASE_DEFINITION="$candidate" bash "$root/scripts/plan-install.sh" --version 9.9.9-rc.1 2>&1)"; then
    note "cannot plan the candidate install checks: $plan"
  else
    rows="$(printf '%s\n' "$plan" | noc | sed -n 's/^installs=//p')"
    # shellcheck disable=SC2016 # the jq program names its own $variables
    jq -e --argjson rows "$rows" '
      [.components.cli.targets[] | {rid, os:.install_runner, target:.install_check}] as $expected
      | ($expected | length) > 0 and ($rows | sort) == ($expected | sort)
        and all(.components[].targets[] | select(.advertised == true and .install_check != null);
                . as $t | any($rows[]; .rid == $t.rid and .os == $t.install_runner and .target == $t.install_check))
    ' "$def" >/dev/null || note "install plan does not pair each CLI RID and advertised install check with its runner"
  fi
  rm -f "$candidate"
}

validate_projects() {
  local def="$1" root="$2" c project declared actual union=""
  for c in $(jqr '.components | keys[]' "$def"); do
    declared="$(json_array "$def" ".components.\"$c\".runtime_identifiers" | tr " " "\n" | sort -u | flatten)"
    union="$union $declared"
    for project in $(json_array "$def" ".components.\"$c\".projects"); do
      if [ ! -f "$root/$project" ]; then
        note "$c: no project at $project"
        continue
      fi
      actual="$(grep -oE "<RuntimeIdentifiers>[^<]*</RuntimeIdentifiers>" "$root/$project" \
        | sed -E "s#</?RuntimeIdentifiers>##g" | tr ";" "\n" | sort -u | flatten)"
      [ "$actual" = "$declared" ] \
        || note "$project declares [$actual] and the definition says [$declared]"
    done
  done

  union="$(echo "$union" | tr " " "\n" | grep -v "^$" | sort -u | flatten)"
  for project in $(json_array "$def" '.shared_projects'); do
    [ -f "$root/$project" ] || { note "no shared project at $project"; continue; }
    actual="$(grep -oE "<RuntimeIdentifiers>[^<]*</RuntimeIdentifiers>" "$root/$project" \
      | sed -E "s#</?RuntimeIdentifiers>##g" | tr ";" "\n" | sort -u | flatten)"
    [ "$actual" = "$union" ] \
      || note "$project declares [$actual]; every component's RIDs together are [$union]"
  done
}

# Floor-shaped claims a download page can make. Anything matching one of these must be a value the
# definition holds - which is how "macOS 14 or later" appearing on the install page turns this red rather
# than becoming true by being written down.
readonly FLOOR_PATTERNS="glibc [0-9]+\.[0-9]+|macOS [0-9]+(\.[0-9]+)? or (later|newer)|Windows [0-9]+ or (later|newer)"

# A link is enough for past defects. While a withdrawal is active, SECURITY must warn readers directly too.
# The definition has no severity flag, so treat every active withdrawal as potentially security-related.
validate_upgrade_notices() {
  local def="$1" root="$2" current="$3" pages active version page
  pages="$(jqr '[.components[].upgrade_notice_on[]?] | unique | .[]' "$def")"
  # A withdrawn stable version stays ahead of the fallback until a replacement ships.
  # With no fallback, use each component's highest stable release as all-withdrawn.jq does.
  local withdrawals
  withdrawals="$(cat <<'JQ'
    def number: split(".") | map(tonumber);
    [.published[] | select(.version | test("^[0-9]+\\.[0-9]+\\.[0-9]+$"))]
    | if $current == "" then group_by(.component) | map(max_by(.version | number))
      else map(select((.version | number) > ($current | split("-")[0] | number))) end
    | map(select(.advertised == false and (.known_defects | length) > 0) | .version) | unique[]
JQ
)"
  active="$(jqr --arg current "$current" "$withdrawals" "$def")" \
    || { note "could not determine which withdrawals need a warning"; return; }
  while IFS= read -r version; do
    [ -n "$version" ] && [ "$version" != "$current" ] || continue
    if grep -qxF -- "$version" <<< "$active"; then
      check_warning "$def" "$root" "$version" SECURITY.md
    fi
    for page in $pages; do
      if [ "$page" = SECURITY.md ]; then
        awk '/^## / { updates = ($0 == "## Keep keypaste updated") }
             updates && /\[[^]]+\]\(CHANGELOG\.md\)/ { linked = 1 }
             END { exit !linked }' "$root/$page" \
          || note "$page no longer links to the changelog from its upgrade notice"
        page=CHANGELOG.md
      fi
      check_warning "$def" "$root" "$version" "$page"
    done
  done <<EOF
$(jqr '[.published[] | select((.known_defects // []) | length > 0) | .version] | unique | .[]' "$def")
EOF
}

# Keep the version and a recorded defect together so a heading alone cannot pass for a warning.
check_warning() {
  local def="$1" root="$2" version="$3" page="$4" version_pattern phrase
  # A warning for 0.2.0-rc.1 or 0.2.01 cannot stand in for one for 0.2.0.
  version_pattern="(^|[^0-9.])${version//./[.]}($|[^[:alnum:].+-]|[.]([[:space:]]|$))"
  [ -f "$root/$page" ] || { note "no page at $page to carry the $version upgrade notice"; return; }
  grep -qE -- "$version_pattern" "$root/$page" \
    || { note "$page no longer names $version, which people are still running and which is still broken"; return; }
  while IFS= read -r phrase; do
    [ -n "$phrase" ] || continue
    if grep -E -- "$version_pattern" "$root/$page" | grep -F -- "$phrase" >/dev/null; then return; fi
  done <<PHRASES
$(jqr --arg v "$version" "[.published[] | select(.version == \$v) | .known_defects[]?.phrase] | unique[]" "$def")
PHRASES
  note "$page names $version and none of what it does, which is a version number and not a warning"
}

# With every release withdrawn the pages that carried a download name none and send readers to a source build: each
# carries <!-- install:source --> and no other install block, names no published origin, and still warns the people
# running a withdrawn release. The OS floors go unchecked, since no page offers a package that has one.
validate_source_only_documents() {
  local def="$1" root="$2" page block origin
  for page in $(jqr '[.components[].targets[].advertised_on // [] | .[]] | unique | .[]' "$def"); do
    [ -f "$root/$page" ] || { note "no page at $page, which carried the download"; continue; }
    grep -qF -- "<!-- install:source -->" "$root/$page" \
      || note "$page has no <!-- install:source --> block, and with every release withdrawn a source build is all it can offer"
    while IFS= read -r block; do
      [ -n "$block" ] && [ "$block" != source ] || continue
      note "$page still carries <!-- install:$block -->, a download, though every release is withdrawn"
    done <<EOF
$(grep -oE '<!-- install:[^ ]+ -->' "$root/$page" 2>/dev/null | sed -E 's/^<!-- install:(.*) -->$/\1/' || true)
EOF
    for origin in $(jqr '[.published[].origin // empty] | unique | .[]' "$def"); do
      if grep -qF -- "$origin" "$root/$page"; then note "$page names $origin, though every release is withdrawn"; fi
    done
  done
  validate_upgrade_notices "$def" "$root" ""
}

validate_documents() {
  local def="$1" root="$2" version origin c rid page name claim
  version="$(advertised_version "$def")"
  origin="$(advertised_origin "$def")"
  if [ -z "$version" ] || [ "$version" = "null" ]; then
    all_withdrawn "$def" || { note "no advertised version to hold the pages to"; return 1; }
    validate_source_only_documents "$def" "$root"
    return
  fi

  # Every advertised target with an install check has a block naming its archive, on each page the
  # definition says carries that target. Which pages carry which target is a recorded fact rather
  # than an assumption: a page may deliberately publish some targets and send readers to the install
  # page for the rest, and a check that demanded every block there would be wrong about the product
  # rather than about the page.
  for c in $(jqr '.components | keys[]' "$def"); do
    for rid in $(json_array "$def" ".components.\"$c\".targets | map(select(.advertised == true) | .rid)"); do
      local check target
      target=".components.\"$c\".targets[] | select(.rid == \"$rid\")"
      check="$(jqr "$target | if .install_check == null then \"\" else .install_check end" "$def")"
      [ -n "$check" ] || continue
      name="$(archive_name "$def" "$c" "$rid" "$version")"

      local carried block reason sentinel
      carried="$(json_array "$def" "[$target] | map(.advertised_on // []) | add")"
      [ -n "$carried" ] || note "$c/$rid: advertised with an install check and no page recorded as carrying it"

      # A target may be installed from ANOTHER target's block. linux-arm64 is: the install page prints one
      # Linux block naming linux-x64 and tells an arm64 reader to substitute the filename, so
      # demanding an arm64 archive name on the page would be demanding a second block, and demanding
      # an arm64 sentinel would be demanding one that must not exist. What is required instead is
      # the borrowed block's sentinel and the rid itself, so the substitution is findable - plus a
      # recorded reason, because "this target has no block of its own" is a claim that should be
      # written down rather than inferred from a missing field.
      block="$(jqr "$target | .install_block // \"\"" "$def")"
      reason="$(jqr "$target | .install_block_reason // \"\"" "$def")"
      sentinel="$check"
      if [ -n "$block" ]; then
        sentinel="$block"
        [ -n "$reason" ] \
          || note "$c/$rid installs from $block's block and records no reason it has none of its own"
      fi

      for page in $carried; do
        [ -f "$root/$page" ] || { note "no page at $page, which is recorded as carrying $rid"; continue; }
        if [ -n "$block" ]; then
          grep -qF "$rid" "$root/$page" \
            || note "$page does not name $rid, so a reader cannot find the substitution it needs"
        else
          grep -qF "$name" "$root/$page" \
            || note "$page does not name $name, the advertised $rid asset"
        fi
        grep -qF "<!-- install:$sentinel -->" "$root/$page" \
          || note "$page has no <!-- install:$sentinel --> sentinel, so nothing can check that block"
        grep -qF "$origin" "$root/$page" \
          || note "$page does not name the advertised origin $origin"
      done
    done
  done

  # A floor claim on a page is a value in the definition or it is not made.
  for page in docs/install.md docs/RELEASE.md; do
    [ -f "$root/$page" ] || continue
    while IFS= read -r claim; do
      [ -n "$claim" ] || continue
      jq -e --arg c "$claim" '[.components[].targets[].os_floor] | index($c)' "$def" >/dev/null 2>&1 \
        || note "$page claims '$claim' and no target in the definition holds that floor"
    done <<EOF
$(grep -ohE "$FLOOR_PATTERNS" "$root/$page" 2>/dev/null | sort -u)
EOF
  done

  # docs/RELEASE.md owns the floor_evidence vocabulary, so the two lists are held against each
  # other in BOTH directions. A value the table defines and this gate has no rule for is a rule
  # nobody wrote; a rule here the table does not define is a meaning nobody published. Either way
  # the vocabulary has one owner and half its content lives somewhere else, which is the state this
  # check exists to make impossible.
  local doc_vocab v
  doc_vocab="$(floor_vocab_from_doc "$root/$RELEASE_DOC" | flatten)"
  if [ -z "$doc_vocab" ]; then
    note "$RELEASE_DOC defines no floor_evidence values, so nothing owns what they mean"
  else
    for v in $FLOOR_RULES; do
      holds "$doc_vocab" "$v" \
        || note "this gate has a rule for floor_evidence '$v' that $RELEASE_DOC does not define"
    done
    for v in $doc_vocab; do
      holds "$FLOOR_RULES" "$v" \
        || note "$RELEASE_DOC defines floor_evidence '$v' and this gate has no rule for it"
    done
    for v in $(jqr '[.components[].targets[].floor_evidence] | unique[]' "$def"); do
      holds "$doc_vocab" "$v" \
        || note "the definition uses floor_evidence '$v', which $RELEASE_DOC does not define"
    done
  fi

  # Every page that advertises a target STATES that target's floor, and where no run backs that
  # floor states that too. Required presence, not a conditional: the one-directional check above
  # only catches a page inventing a floor and would be perfectly happy with a page that had quietly
  # stopped mentioning one. Deleting the sentence and deleting the paragraph it lives in have to
  # fail the same way, or the check is satisfied by silence.
  #
  # Scoped to the pages a target is advertised ON rather than to all of them, because they do not
  # advertise the same set, and no page has any business carrying a desktop floor while nothing
  # desktop can be downloaded.
  for c in $(jqr '.components | keys[]' "$def"); do
    for rid in $(json_array "$def" ".components.\"$c\".targets | map(select(.advertised == true) | .rid)"); do
      local target floor evidence caveat pages
      target=".components.\"$c\".targets[] | select(.rid == \"$rid\")"
      floor="$(jqr "$target | .os_floor // empty" "$def")"
      [ -n "$floor" ] || continue
      evidence="$(jqr "$target | .floor_evidence // empty" "$def")"
      caveat="$(jqr "$target | .floor_caveat // empty" "$def")"
      pages="$(json_array "$def" "[$target] | map(.advertised_on // []) | add")"
      for page in $pages; do
        [ -f "$root/$page" ] || continue
        grep -qF "$floor" "$root/$page" \
          || note "$page advertises $rid and no longer states its floor: $floor"
        case "$evidence" in
          unverified | cited)
            grep -qF "$caveat" "$root/$page" \
              || note "$page states the $rid floor without the caveat that qualifies it: $caveat" ;;
        esac
      done
    done
  done

  # An unsigned policy is disclosed where it is downloaded from, for as long as it holds - and only
  # where there is something to download. The desktop app owes nobody that sentence yet because it
  # has no public release; its first public release is where it starts owing it, and the check turns itself on then
  # rather than being remembered.
  for c in $(jqr '.components | keys[]' "$def"); do
    [ "$(jqr ".components.\"$c\".signing.policy" "$def")" = "none" ] || continue
    local shipped
    shipped="$(count_of "$def" ".published | map(select(.component == \"$c\" and .advertised == true))")"
    if [ -z "$shipped" ] || [ "$shipped" -lt 1 ]; then
      continue
    fi
    for page in $(json_array "$def" ".components.\"$c\".signing.disclosed_in"); do
      [ -f "$root/$page" ] || { note "no page at $page to disclose the $c signing policy"; continue; }
      grep -qiF "unsigned" "$root/$page" \
        || note "$page no longer says the $c binaries are unsigned, and the policy is still none"
    done
    for workflow in $(jqr '.components[].workflow' "$def" | sort -u); do
      [ -f "$root/$workflow" ] || continue
      if grep -qE "signtool sign|codesign (-s|--sign)|notarytool submit" "$root/$workflow"; then
        note "$workflow signs a payload while the $c signing policy is none"
      fi
    done
  done

  # A package published unsigned says so on every page its record names, in the words a reader verifies it by.
  local unsigned_kind unsigned_basis disclosure
  # shellcheck disable=SC2016 # the jq program names its own $variables
  while IFS=$'\037' read -r c unsigned_kind unsigned_basis page; do
    [ -n "$page" ] || continue
    [ -f "$root/$page" ] || { note "no page at $page to disclose that the $c $unsigned_kind package is unsigned"; continue; }
    disclosure="AppImage is not signed"
    if [ "$unsigned_basis" = repository ]; then disclosure='The `.deb` and `.rpm` are not signed themselves'; fi
    grep -qF "$disclosure" "$root/$page" \
      || note "$page no longer says the $c $unsigned_kind package is not signed"
  done <<UNSIGNED
$(jqr '.components | to_entries[] | .key as $c | .value.targets[] | (.packages // [])[]
     | select(.unsigned_basis != null) | .kind as $k | .unsigned_basis as $b | (.unsigned_disclosed_in // [])[] | [$c, $k, $b, .] | join("\u001f")' "$def" 2>/dev/null || true)
UNSIGNED

  # What the advertised download is known to get wrong is disclosed where it is downloaded from, for
  # as long as it IS the advertised download. The list has ONE home - the definition, against the
  # version that carries it - because a list written out on three pages instead is three lists and
  # the copies drift.
  #
  # The staleness rule is about the DOWNLOAD'S defect block and nothing else, which is why it reads a
  # marker rather than looking for phrases. Once a release is superseded its defects still need
  # saying - somebody installed it and is still running it - so the pages carry an upgrade notice
  # that names those very defects on purpose. A rule that refused any mention of an old defect would
  # refuse exactly the sentence a person most needs to read. The marker separates the two: inside
  # `<!-- defects:VERSION -->` is a claim about the current download, and a marker naming anything
  # but the advertised version is the block outliving what it describes.
  local defect_component defect_pages defect marker
  defect_component="$(jqr "$ADVERTISED | .component" "$def")"
  if [ -n "$defect_component" ] && [ "$defect_component" != "null" ]; then
    defect_pages="$(json_array "$def" ".components.\"$defect_component\".defects_disclosed_in")"
    local defect_count
    defect_count="$(jqr "$ADVERTISED | (.known_defects // []) | length" "$def")"
    case "$defect_count" in '' | *[!0-9]*) defect_count=0 ;; esac

    if [ -z "$defect_pages" ] && [ "$defect_count" -gt 0 ]; then
      note "$version is recorded as carrying known defects and no page is recorded as disclosing them"
    fi

    # 1. The advertised release's defects are named, inside a block marked with its version.
    for page in $defect_pages; do
      [ -f "$root/$page" ] || { note "no page at $page to disclose what $version is known to get wrong"; continue; }
      if [ "$defect_count" -gt 0 ]; then
        grep -qF -- "<!-- defects:$version -->" "$root/$page" \
          || note "$page has no <!-- defects:$version --> block, so nothing marks what the advertised download gets wrong"
      fi
    done

    while IFS= read -r defect; do
      [ -n "$defect" ] || continue
      for page in $defect_pages; do
        [ -f "$root/$page" ] || continue
        grep -qF -- "$defect" "$root/$page" \
          || note "$page does not say that $defect, which the advertised $version is known to do"
      done
    done <<EOF
$(jqr "$ADVERTISED | (.known_defects // []) | .[].phrase" "$def")
EOF

    # 2. No page carries a defect block for a version that is not the advertised one. This is the
    #    rule that fires when the advertised version moves and the block does not move with it.
    for page in $defect_pages; do
      [ -f "$root/$page" ] || continue
      while IFS= read -r marker; do
        [ -n "$marker" ] || continue
        [ "$marker" = "$version" ] && continue
        note "$page marks a defect block for $marker, which is not the advertised $version"
      done <<EOF
$(grep -oE '<!-- defects:[^ ]+ -->' "$root/$page" 2>/dev/null | sed -E 's/^<!-- defects:(.*) -->$/\1/' || true)
EOF
    done
  fi
  validate_upgrade_notices "$def" "$root" "$version"

  # The advertised version has its own changelog section, matched as a whole line. `## 0.2.0` being
  # a substring of `## 0.2.0-rc.1` is exactly the confusion this contract exists to prevent.
  if [ -f "$root/CHANGELOG.md" ]; then
    grep -qxF -- "## $version" "$root/CHANGELOG.md" \
      || note "CHANGELOG.md has no '## $version' section for the advertised release"
  fi
}

# The source version may equal the advertised one - main is often exactly the published release -
# but it may never go backwards.
validate_source_version() {
  local def="$1" root="$2" prefix version
  [ -f "$root/$PROPS" ] || { note "no $PROPS"; return 1; }
  prefix="$(grep -oE "<VersionPrefix>[^<]*</VersionPrefix>" "$root/$PROPS" | sed -E "s#</?VersionPrefix>##g")"
  version="$(advertised_version "$def")"
  [ -n "$prefix" ] || { note "$PROPS declares no VersionPrefix"; return 1; }
  # With every release withdrawn nothing is advertised to stay ahead of.
  if [ -z "$version" ] || [ "$version" = "null" ]; then return 0; fi

  local lowest
  lowest="$(printf "%s\n%s\n" "$prefix" "${version%%-*}" | sort -V | head -n 1)"
  [ "$lowest" = "${version%%-*}" ] \
    || note "$PROPS declares $prefix, behind the advertised release $version"
}

# A release candidate must keep its full prerelease version everywhere, which needs the suffix to
# reach the build. release.yml passes it; app.yml, which packaged the desktop before ci.yml, did not,
# so every prerelease tag failed its own version check and no desktop candidate could be built. The
# build may live in a script the workflow runs, so the workflow is read with its scripts; where it
# runs package-desktop.sh, only that script and the scripts it runs, since the workflow's others
# build no package.
validate_prerelease_path() {
  local def="$1" root="$2" c workflow code
  for c in $(jqr '.components | keys[]' "$def"); do
    workflow="$(jqr ".components.\"$c\".workflow" "$def")"
    [ -f "$root/$workflow" ] || continue
    if runs_package_desktop "$root" "$workflow"; then
      code="$(package_desktop_code "$root")"
    else
      code="$(package_code "$root" "$workflow")"
    fi
    case "$code" in
      *"-p:VersionSuffix="*) ;;
      *) note "$workflow never passes -p:VersionSuffix=, so a prerelease tag cannot build its own version" ;;
    esac
  done

  # The changelog lookup the release runs, held to a whole-line match for the reason above.
  #
  # It follows the decision into the script. Scoped to the line that actually reads
  # CHANGELOG.md rather than to the file, for the reason it was scoped that way before: asking
  # whether "grep -qxF" appears anywhere in release.yml passed for the wrong reason the moment the
  # publish allowlist grew one of its own, so the lookup could be weakened back and this stayed
  # green. A check that names one thing and binds another is not a check.
  local release check lookup
  release="$root/.github/workflows/release.yml"
  check="$root/scripts/require-changelog-section.sh"
  if [ -f "$release" ]; then
    if ! code_has "$release" "require-changelog-section.sh"; then
      note "release.yml no longer looks a version up in CHANGELOG.md at all"
    elif [ ! -f "$check" ]; then
      note "release.yml calls require-changelog-section.sh and there is no such script"
    else
      lookup="$(code_of "$check" | grep -F "CHANGELOG" | grep -F "grep " || true)"
      if [ -z "$lookup" ]; then
        note "require-changelog-section.sh no longer greps the changelog for anything"
      elif case "$lookup" in *"-qxF"*) false ;; *) true ;; esac; then
        note "the changelog lookup is not a whole-line match; '## 0.2.0' would accept a '## 0.2.0-rc.1' heading"
      fi
    fi
  fi
}

# A workflow that builds an installer builds only one the definition declares, names it from the
# definition, and builds it with the tool the definition pins. An undeclared installer is a package
# nothing else in this file can see. A build may live in a script the workflow runs,
# so those scripts are read with it, except this gate, whose fixtures name every package kind.
# package-desktop.sh is the body of ci.yml's package jobs, so the scripts it runs are read as well.
# sign-windows.sh names installers it signs and builds none, verify-desktop-candidate.sh names
# the ones it refuses and builds none either - which is what lets release.yml call it -
# macos-signing.sh and verify-macos-signature.sh notarize and check a DMG and build none, and
# install-keepassxc.sh installs KeePassXC's own disk image, or Ubuntu's package, for the gates.
scripts_run_by() { code_of "$1" | grep -oE 'scripts/[A-Za-z0-9._-]+\.sh' | sort -u || true; }

runs_package_desktop() {
  local scripts
  scripts="$(scripts_run_by "$1/$2")"
  # shellcheck disable=SC2086 # script paths hold no spaces or glob characters
  case " $(printf '%s ' $scripts)" in *" scripts/package-desktop.sh "*) return 0 ;; esac
  return 1
}

# package-desktop.sh and the scripts it runs.
package_desktop_code() {
  local root="$1" script
  [ -f "$root/scripts/package-desktop.sh" ] || return 0
  code_of "$root/scripts/package-desktop.sh"
  for script in $(scripts_run_by "$root/scripts/package-desktop.sh"); do
    if [ -f "$root/$script" ]; then code_of "$root/$script"; fi
  done
}

package_code() {
  local root="$1" workflow="$2" exempt="${3-sign-windows.sh verify-desktop-candidate.sh install-keepassxc.sh macos-signing.sh verify-macos-signature.sh}" script scripts
  code_of "$root/$workflow"
  scripts="$(scripts_run_by "$root/$workflow")"
  if runs_package_desktop "$root" "$workflow" && [ -f "$root/scripts/package-desktop.sh" ]; then
    scripts="$scripts $(scripts_run_by "$root/scripts/package-desktop.sh")"
  fi
  # shellcheck disable=SC2086 # script paths hold no spaces or glob characters
  for script in $(printf '%s\n' $scripts | sort -u); do
    case " $(basename "$SELF") $exempt " in *" $(basename "$script") "*) continue ;; esac
    if [ -f "$root/$script" ]; then code_of "$root/$script"; fi
  done
}

validate_packages() {
  local def="$1" root="$2" c workflow declared project tool tool_version sdk heat code kind ext pin
  for c in $(jqr '.components | keys[]' "$def"); do
    workflow="$(jqr ".components.\"$c\".workflow" "$def")"
    [ -f "$root/$workflow" ] || continue
    code="$(package_code "$root" "$workflow")"
    # The zipped keypaste.app the DMG is built from is a build intermediate, not a package.
    for kind in msi appimage dmg; do
      case "$kind" in msi) ext=".msi" ;; appimage) ext=".AppImage" ;; dmg) ext=".dmg" ;; esac
      case "$code" in *"$ext"*) ;; *) continue ;; esac
      declared="$(count_of "$def" "[.components.\"$c\".targets[]?.packages[]? | select(.kind == \"$kind\")]")"
      [ "${declared:-0}" -ge 1 ] \
        || note "$workflow builds an $kind package and $c declares none in the definition"
      case "$code" in
        *".packages[] | select(.kind == \"$kind\")"*) ;;
        *) note "$workflow builds an $kind package without reading its name from the definition" ;;
      esac
    done

    # A pin written into the workflow or its scripts as well as the definition is two pins, and the
    # copy nobody reads is the one that drifts.
    for pin in $(jqr ".components.\"$c\".targets[]?.packages[]? | (.tool_sha256 // empty), (.runtime_sha256 // empty), (.tool_sha512 // empty)" "$def"); do
      case "$code" in
        *"$pin"*) note "$workflow restates the pin $pin instead of reading it from the definition" ;;
      esac
    done

    while IFS=$'\037' read -r project tool tool_version; do
      [ -n "$project" ] || continue
      [ -f "$root/$project" ] || { note "$c: no installer project at $project"; continue; }
      sdk="$(grep -oE '<Project Sdk="[^"]*"' "$root/$project" | sed -E 's/.*Sdk="([^"]*)"/\1/' || true)"
      [ "$sdk" = "$tool/$tool_version" ] \
        || note "$project builds with '$sdk' and the definition pins $tool/$tool_version"
      if [ "$tool" = "WixToolset.Sdk" ]; then
        heat="$(grep -oE '<PackageVersion Include="WixToolset.Heat" Version="[^"]*"' "$root/Directory.Packages.props" 2>/dev/null \
          | sed -E 's/.*Version="([^"]*)"/\1/' || true)"
        [ "$heat" = "$tool_version" ] \
          || note "Directory.Packages.props holds WixToolset.Heat at '$heat' and the definition pins WiX $tool_version"
      fi
    done <<PROJECTS
$(jqr ".components.\"$c\".targets // [] | .[] | .packages // [] | .[] | [
     (.project // \"\"), (.tool // \"\"), (.tool_version // \"\")
   ] | join(\"\")" "$def" 2>/dev/null || true)
PROJECTS
  done
  # A component whose published bytes are attested by a workflow other than the one that built them
  # must TAKE that build's run rather than rebuild: what install-desktop.yml installed and
  # upgrade-desktop.yml upgraded is then what reaches the origin. The mechanism is resolving that run by id,
  # named as require-green-gates.sh names a workflow: its file name without .yml.
  local build_wf build_name attest_wf attest_code
  for c in $(jqr '.components | keys[]' "$def"); do
    [ -n "$(jqr ".components.\"$c\".origin // empty" "$def")" ] || continue
    build_wf="$(jqr ".components.\"$c\".workflow // empty" "$def")"
    attest_wf="$(jqr ".components.\"$c\".provenance.workflow // empty" "$def")"
    [ -n "$attest_wf" ] && [ "$attest_wf" != "$build_wf" ] || continue
    [ -f "$root/$attest_wf" ] || continue
    build_name="$(basename "$build_wf")"
    build_name="${build_name%.yml}"
    attest_code="$(code_of "$root/$attest_wf")"
    case "$attest_code" in
      *"--run-id $build_name "*) ;;
      *) note "$attest_wf publishes $c, which $build_wf builds, and never resolves that run; it would publish bytes nothing installed" ;;
    esac
  done

}

# The steps of a workflow, one per NUL-free record, split on a step's leading dash, each led by its job's id.
workflow_steps() {
  code_of "$1" | awk '
    /^jobs:/ { jobs = 1 }
    jobs && /^  [A-Za-z0-9_-]+:/ { job = $1; sub(/:.*/, "", job) }
    /^      - / { if (step != "") printf "%s\035", step; step = "job=" job " " }
    { step = step $0 " " }
    END { printf "%s\035", step }'
}

# A Windows build signs only through sign-windows.sh, which reads the policy from the definition, as a macOS build does
# through macos-signing.sh;
# a rehearsal signature lives only in ci.yml's dispatch and never reaches an upload or attestation.
validate_signing() {
  local def="$1" root="$2" c workflow code step project version pin pins
  pins="$(jqr '.signing.dlib.sha512 // empty, .signing.dlib.path_sha256 // empty' "$def")"
  for c in $(jqr '.components | keys[]' "$def"); do
    workflow="$(jqr ".components.\"$c\".workflow" "$def")"
    [ -f "$root/$workflow" ] || continue
    code="$(code_of "$root/$workflow")"

    if [ -n "$(jqr ".components.\"$c\".targets[]? | select(.rid | startswith(\"win-\")) | .rid" "$def")" ]; then
      case "$code" in
        *"scripts/sign-windows.sh --component $c "*) ;;
        *) note "$workflow builds a Windows target and never signs it through sign-windows.sh --component $c" ;;
      esac
      case "$code" in
        *"scripts/sign-windows.sh --restore-dlib"*) ;;
        *) note "$workflow builds a Windows target and never restores the pinned signing dlib" ;;
      esac
      case "$code" in
        *"'.components.$c.signing.policy'"*) ;;
        *) note "$workflow never resolves the $c signing policy from the definition" ;;
      esac
      # Azure admits keypaste's identity only from main and release tags, so a login on any other ref fails the job.
      case "$code" in
        *"scripts/sign-windows.sh --identity"*) ;;
        *) note "$workflow never asks sign-windows.sh whether keypaste's identity signs on this ref" ;;
      esac
      # A refused signature must stop the job before a package exists, and an installer is signed before anything leaves the job.
      # Only an upload in the installer's own job can carry it, since nothing else leaves a job.
      local logins=0 index=0 payload_signed=0 packaged=0 installer_signed=0 signed_after_upload=0 job="" uploaded_jobs=" "
      while IFS= read -r -d $'\035' step; do
        index=$((index + 1))
        job="${step%% *}"
        case "$step" in
          *"scripts/sign-windows.sh --component $c "*"artifacts/dist/"*)
            installer_signed="$index"
            case "$uploaded_jobs" in *" $job "*) signed_after_upload=1 ;; esac ;;
          *"scripts/sign-windows.sh --component $c "*) payload_signed="$index" ;;
        esac
        case "$step" in *"name: Package and hash"*) [ "$packaged" -gt 0 ] || packaged="$index" ;; esac
        case "$step" in
          *"uses: actions/upload-artifact"* | *"uses: actions/attest-build-provenance"*)
            uploaded_jobs="$uploaded_jobs$job " ;;
        esac
        case "$step" in *"uses: azure/login@"*) ;; *) continue ;; esac
        logins=$((logins + 1))
        case "$step" in
          *"steps.signing.outputs.policy == 'authenticode'"*"client-id: \${{ vars.KEYPASTE_SIGNING_CLIENT_ID }}"*"tenant-id: \${{ vars.KEYPASTE_SIGNING_TENANT_ID }}"*"allow-no-subscriptions: true"*)
            ;;
          *) note "$workflow signs in to Azure without the authenticode guard, the client and tenant variables and allow-no-subscriptions" ;;
        esac
        case "$step" in
          *"steps.signing.outputs.identity == 'keypaste'"*) ;;
          *) note "$workflow signs in to Azure on refs where keypaste's identity does not sign" ;;
        esac
      done < <(workflow_steps "$root/$workflow")
      [ "$logins" -ge 1 ] || note "$workflow has an authenticode path with no Azure login guarded by the resolved policy"
      [ "$packaged" -gt 0 ] || note "$workflow has no Package and hash step to sign the $c payload before"
      if [ "$payload_signed" -gt 0 ] && [ "$packaged" -gt 0 ] && [ "$payload_signed" -gt "$packaged" ]; then
        note "$workflow signs the $c payload after Package and hash, so a refused signature leaves a package behind"
      fi
      case "$code" in
        *".msi"*)
          if [ "$installer_signed" -eq 0 ]; then
            note "$workflow builds an installer and never signs it through sign-windows.sh --component $c"
          elif [ "$signed_after_upload" -eq 1 ]; then
            note "$workflow signs the $c installer after an upload or attestation step"
          fi ;;
      esac
    fi

    case "$code" in
      *"--rehearsal"* | *"rehearse-windows-signing.sh"* | *"signing_rehearsal"*)
        if [ "$workflow" != ".github/workflows/ci.yml" ]; then
          note "$workflow rehearses signing, which only ci.yml's dispatch may do"
        else
          # A rehearsal signature exists only in the job that makes it, so only that job's uploads can carry one.
          local rehearsing_jobs=" "
          while IFS= read -r -d $'\035' step; do
            case "$step" in *"--rehearsal"* | *"rehearse-windows-signing.sh"* | *"signing_rehearsal"* | *"steps.rehearsal."*) rehearsing_jobs="$rehearsing_jobs${step%% *} " ;; esac
          done < <(workflow_steps "$root/$workflow")
          while IFS= read -r -d $'\035' step; do
            case "$rehearsing_jobs" in *" ${step%% *} "*) ;; *) continue ;; esac
            case "$step" in
              *"uses: actions/upload-artifact"* | *"uses: actions/attest-build-provenance"*)
                case "$step" in
                  *"steps.rehearsal.outputs.trusted == ''"*) ;;
                  *) note "$workflow can upload or attest a rehearsal-signed file: $(printf '%s' "$step" | sed -E 's/ +/ /g' | cut -c1-80)" ;;
                esac ;;
            esac
          done < <(workflow_steps "$root/$workflow")
        fi ;;
    esac

    # A macOS build signs through sign-macos.sh with the identity macos-signing.sh takes as the definition's policy says.
    if [ -n "$(jqr ".components.\"$c\" | (.targets // .platforms)[]? | select(.rid | startswith(\"osx-\")) | .rid" "$def")" ]; then
      case "$code" in
        *"scripts/macos-signing.sh identity \"\$(jq -r '.components.$c.signing.macos'"*) ;;
        *) note "$workflow builds a macOS target and never takes its identity from the $c macOS signing policy" ;;
      esac
      case "$code" in
        *"scripts/sign-macos.sh "*) ;;
        *) note "$workflow builds a macOS target and never signs it through sign-macos.sh" ;;
      esac
    fi

    code="$(package_code "$root" "$workflow" "")"
    for pin in $pins; do
      case "$code" in
        *"$pin"*) note "$workflow restates the signing dlib pin $pin instead of reading it from the definition" ;;
      esac
    done
  done

  project="$(jqr '.signing.dlib.project // empty' "$def")"
  version="$(jqr '.signing.dlib.version // empty' "$def")"
  if [ -n "$project" ]; then
    if [ ! -f "$root/$project" ]; then
      note "no signing dlib restore project at $project"
    else
      grep -qF "<PackageDownload Include=\"$(jqr '.signing.dlib.package' "$def")\" Version=\"[$version]\" />" "$root/$project" \
        || note "$project does not download the signing dlib at the pinned $version"
    fi
  fi
}

# ---------------------------------------------------------------------------
# 3. published, against git history rather than against itself.
# ---------------------------------------------------------------------------
validate_published_changes() {
  local prior="$1" current="$2" revision="$3" changes change
  # Package kinds were first recorded after the RID lists. Once present, both sets are immutable.
  # shellcheck disable=SC2016 # the jq program names its own $variables
  changes="$(jqr --slurpfile current "$current" '
    .published[]? as $old
    | ($old.component // "cli") as $c
    | [$current[0].published[] | select(.version == $old.version and (.component // "cli") == $c)] as $now
    | if ($now | length) != 1 then "published \($old.version) (\($c)) and its unique record is missing"
      elif ($old.rids | sort) != ($now[0].rids | sort)
        or ($old.provenance == true and $now[0].provenance != true)
        or ($old.desktop_extension == true) != ($now[0].desktop_extension == true)
        or (($old | has("package_kinds")) and
            ($old.package_kinds | map_values(sort)) != ($now[0].package_kinds | map_values(sort)))
      then "recorded a different published set for \($old.version) (\($c))"
      else empty end
  ' "$prior")" || { note "cannot compare published releases with $revision"; return 1; }
  while IFS= read -r change; do
    [ -z "$change" ] || note "$revision $change"
  done <<< "$changes"
}

validate_history() {
  local root="$1" file="$2" revs
  # Asked of git, and a git that cannot answer FAILS rather than skips: with actions/checkout's
  # default fetch-depth of 1 the prior revisions are simply absent, and a check that treated that
  # as "nothing to compare" would pass vacuously on every runner. That is the whole defect.
  revs="$(git -C "$root" rev-list --count HEAD -- "$file" 2>/dev/null || true)"
  case "$revs" in
    "" | *[!0-9]*)
      die "cannot read the history of $file. This needs a full checkout (actions/checkout with fetch-depth: 0); an unreadable history is indistinguishable from a clean one." ;;
  esac

  if [ "$revs" -le 1 ]; then
    echo "  history: $file has no prior revision (seeding commit); nothing to compare"
    return 0
  fi

  local rev prior current
  current="$root/$file"
  # Include the latest committed definition when checking a working tree edit.
  for rev in $(git -C "$root" rev-list HEAD -- "$file"); do
    prior="$(mktemp)"
    if ! git -C "$root" show "$rev:$file" > "$prior" 2>/dev/null; then
      rm -f "$prior"
      continue
    fi
    jq -e . "$prior" >/dev/null 2>&1 || { rm -f "$prior"; continue; }

    validate_published_changes "$prior" "$current" "${rev:0:8}"
    rm -f "$prior"
  done
}

# ---------------------------------------------------------------------------
# 4. The public origin. install.yml's mode, and nobody else's.
# ---------------------------------------------------------------------------
validate_public_origin() {
  local def="$1" control origin version c rid name url code reachable=0

  origin="$(advertised_origin "$def")"
  # With every release withdrawn its files still stay at their paths, so the last published one is the control.
  if [ -z "$origin" ] || [ "$origin" = "null" ]; then origin="$(jqr '[.published[].origin // empty] | last' "$def")"; fi
  control="${origin}SHA256SUMS"

  # publish-release.sh's positive control, inverted. Without it a DNS failure and a deleted asset are
  # one answer, and the wrong one of the two would redden a branch that changed nothing.
  code="$(curl -sS -o /dev/null -w "%{http_code}" --max-time 20 "$control" 2>/dev/null || echo "000")"
  if [ "$code" != "200" ]; then
    echo "  origin: $control answered '$code'; the origin is not reachable from here."
    echo "  origin: reporting rather than failing - an unreachable origin is not evidence about $DEFINITION."
    return 0
  fi
  reachable=1
  echo "  origin: control $control is 200; a 404 below is now a real absence"

  local i pubs
  pubs="$(count_of "$def" '.published')"
  i=0
  while [ "$i" -lt "$pubs" ]; do
    origin="$(jqr ".published[$i].origin" "$def")"
    version="$(jqr ".published[$i].version" "$def")"
    c="$(jqr ".published[$i].component" "$def")"
    for rid in $(json_array "$def" ".published[$i].rids"); do
      name="$(published_name "$def" "$c" "$rid" "$version")"
      [ -n "$name" ] || { note "$DEFINITION says $version published $c/$rid and names no asset for it"; continue; }
      url="${origin}${name}.sha256"
      code="$(curl -sS -o /dev/null -w "%{http_code}" --max-time 20 "$url" 2>/dev/null || echo "000")"
      case "$code" in
        200) echo "  origin: $version $rid present" ;;
        000) echo "  origin: $url could not be reached; not counted against the definition" ;;
        *) note "$url answered $code from a reachable origin; $DEFINITION says $version published $rid" ;;
      esac
    done
    i=$((i + 1))
  done
  [ "$reachable" = "1" ]
}

# ---------------------------------------------------------------------------
# 5. Run it: the repository first, then the fixtures that prove the checks bite.
# ---------------------------------------------------------------------------
ROOT="$(pwd)"

echo "== the definition itself"
validate_definition "$DEFINITION" || true

echo "== workflows, projects, documents"
validate_workflows "$DEFINITION" "$ROOT" || true
validate_projects "$DEFINITION" "$ROOT" || true
validate_install_jobs "$DEFINITION" "$ROOT" || true
validate_documents "$DEFINITION" "$ROOT" || true
validate_source_version "$DEFINITION" "$ROOT" || true
validate_prerelease_path "$DEFINITION" "$ROOT" || true
validate_packages "$DEFINITION" "$ROOT" || true
validate_signing "$DEFINITION" "$ROOT" || true

echo "== published, against git history"
validate_history "$ROOT" "$DEFINITION" || true

if [ "$MODE" = "--with-public-origin" ]; then
  echo "== the public origin"
  command -v curl >/dev/null 2>&1 || die "--with-public-origin needs curl and there is none"
  validate_public_origin "$DEFINITION" || true
fi

REPO_PROBLEMS=("${PROBLEMS[@]+"${PROBLEMS[@]}"}")

# ---------------------------------------------------------------------------
# 6. The fixtures. Every case is a definition that must be refused; the count is asserted, so a
#    case that silently stops being driven is not the same as a case that passes.
# ---------------------------------------------------------------------------
WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT

refusals=0
cases=0

# Each case names the problem it exists to provoke. "Something was refused" is not the claim - a
# fixture that trips a different check than the one it is testing leaves that check unproven while
# looking green, which is how a gate quietly stops gating.
expected_problem() {
  local want="$1" p
  for p in ${PROBLEMS[@]+"${PROBLEMS[@]}"}; do
    case "$p" in *"$want"*) return 0 ;; esac
  done
  return 1
}

report() {
  local name="$1" want="$2"
  if [ ${#PROBLEMS[@]} -eq 0 ]; then
    echo "::error::fixture '$name' was accepted and must not be"
    return 1
  fi
  if ! expected_problem "$want"; then
    echo "::error::fixture '$name' was refused, but not for '$want'. It reported:"
    local p
    for p in "${PROBLEMS[@]}"; do echo "::error::    $p"; done
    return 1
  fi
  refusals=$((refusals + 1))
  echo "  refused: $name -- $want"
}

expect_refusal() {
  local name="$1" want="$2" file="$3"
  cases=$((cases + 1))
  PROBLEMS=()
  validate_definition "$file" || true
  report "$name" "$want"
}

expect_history_refusal() {
  local name="$1" want="$2" prior="$3" current="$4"
  cases=$((cases + 1))
  PROBLEMS=()
  validate_published_changes "$prior" "$current" fixture || true
  report "$name" "$want"
}

expect_repo_refusal() {
  local name="$1" want="$2" file="$3" root="$4"
  cases=$((cases + 1))
  PROBLEMS=()
  validate_workflows "$file" "$root" || true
  validate_projects "$file" "$root" || true
  validate_install_jobs "$file" "$root" || true
  validate_documents "$file" "$root" || true
  validate_prerelease_path "$file" "$root" || true
  validate_packages "$file" "$root" || true
  validate_signing "$file" "$root" || true
  report "$name" "$want"
}

# The fixtures start from a fixed definition and install page, 1.0.0's, and not from the repository's: once every
# release is withdrawn the repository advertises none and its page holds no install block, and a fixture built on that
# would stop provoking what it names. Refresh both together from a release's tagged files when a fixture needs a newer one.
readonly BASELINE="scripts/fixtures/release-matrix/release-targets.json"
readonly BASELINE_INSTALL="scripts/fixtures/release-matrix/install.md"
mutate() { jq "$2" "$BASELINE" > "$WORK/$1.json"; echo "$WORK/$1.json"; }

# The desktop as it was before signing: the policy none and every package internal, unsigned and named so.
# The rules for that state are proven on it, since the definition no longer holds it.
UNSIGNED_APP='.components.app.signing.policy = "none"
  | .components.app.targets |= map(if .packages then .packages |= map(.internal = true | .signed = false | del(.unsigned_basis, .unsigned_disclosed_in)
      | .pattern = (if (.pattern | test("-internal-unsigned")) then .pattern
                    else (.pattern | sub("\\.(?<ext>[A-Za-z]+)$"; "-internal-unsigned.\(.ext)")) end)) else . end)'
mutate_unsigned() { mutate "$1" "$UNSIGNED_APP | $2"; }

echo "== fixtures: definitions that must be refused"

printf 'not json at all' > "$WORK/unparseable.json"
expect_refusal "unparseable" "is not parseable JSON" "$WORK/unparseable.json"

expect_refusal "targets-null" "cli: target count is not a number" \
  "$(mutate targets-null '.components.cli.targets = null')"
expect_refusal "targets-empty" "cli: no targets" \
  "$(mutate targets-empty '.components.cli.targets = []')"
expect_refusal "no-rid" "target 0 has no rid" \
  "$(mutate no-rid '.components.cli.targets[0] |= del(.rid)')"
expect_refusal "no-runner" "no runner" \
  "$(mutate no-runner '.components.cli.targets[0].runner = ""')"
expect_refusal "duplicate-rid" "listed twice" \
  "$(mutate duplicate-rid '.components.cli.targets[1].rid = .components.cli.targets[0].rid')"
expect_refusal "source-only-collision" "those sets must be disjoint" \
  "$(mutate source-only-collision '.source_only += [.components.cli.targets[0].rid]')"
expect_refusal "floor-without-evidence" "with floor_evidence none" \
  "$(mutate floor-without-evidence '.components.cli.targets[0].floor_evidence = "none"')"
expect_refusal "unverified-without-caveat" "no floor_caveat to publish" \
  "$(mutate unverified-without-caveat '.components.cli.targets[1] |= del(.floor_caveat)')"
expect_refusal "cited-without-citation" "no floor_citation to point at" \
  "$(mutate cited-without-citation '.components.cli.targets |= map(if .floor_evidence == "cited" then del(.floor_citation) else . end)')"
expect_refusal "cited-without-caveat" "no floor_caveat to publish" \
  "$(mutate cited-without-caveat '.components.cli.targets |= map(if .floor_evidence == "cited" then del(.floor_caveat) else . end)')"
expect_refusal "floor-evidence-undefined" "is not defined in docs/RELEASE.md" \
  "$(mutate floor-evidence-undefined '.components.cli.targets[0].floor_evidence = "observed"')"
expect_refusal "no-install-check-and-no-reason" "no written reason it has none" \
  "$(mutate no-install-check-and-no-reason '.components.cli.targets[1] |= (del(.install_check_absent) | .install_check = null)')"
expect_refusal "publish-undefined" "is neither release nor none" \
  "$(mutate publish-undefined '.components.cli.targets[1].publish = "candidate"')"
expect_refusal "declared-not-packaged-unexplained" "no reason recorded" \
  "$(mutate declared-not-packaged-unexplained '.components.app.targets |= map(select(.rid != "linux-arm64"))')"
expect_refusal "published-rid-dropped" "is no longer an advertised cli target" \
  "$(mutate published-rid-dropped '.components.cli.targets |= map(select(.rid != "linux-arm64"))')"
expect_refusal "published-package-kinds-missing" "package kinds for exactly its published RIDs" \
  "$(mutate published-package-kinds-missing '(.published[] | select(.component == "app")) |= del(.package_kinds)')"
expect_refusal "published-package-kind-unknown" "needs one public misspelled for linux-x64" \
  "$(mutate published-package-kind-unknown '(.published[] | select(.component == "app").package_kinds["linux-x64"]) = ["misspelled"]')"
expect_refusal "published-package-kind-repeated" "needs distinct package kinds for linux-x64" \
  "$(mutate published-package-kind-repeated '(.published[] | select(.component == "app").package_kinds["linux-x64"]) += ["appimage"]')"
expect_refusal "published-rid-repeated" "needs distinct published RIDs" \
  "$(mutate published-rid-repeated '(.published[] | select(.component == "cli" and .version == "1.0.0").rids[1]) = "linux-x64"')"
expect_history_refusal "published-package-replaced" "different published set for 1.0.0 (app)" "$BASELINE" \
  "$(mutate published-package-replaced '(.published[] | select(.component == "app").package_kinds["linux-x64"]) = ["deb"]')"
expect_history_refusal "published-package-removed" "different published set for 1.0.0 (app)" \
  "$(mutate published-package-added '(.published[] | select(.component == "app").package_kinds["linux-x64"]) += ["deb"]')" "$BASELINE"
expect_history_refusal "published-cli-rid-replaced" "different published set for 1.0.0 (cli)" "$BASELINE" \
  "$(mutate published-cli-rid-replaced '(.published[] | select(.component == "cli" and .version == "1.0.0").rids[0]) = "osx-x64"')"
expect_history_refusal "published-cli-extension-added" "different published set for 1.0.0 (cli)" "$BASELINE" \
  "$(mutate published-cli-extension-added '(.published[] | select(.component == "cli" and .version == "1.0.0")).desktop_extension = true')"
expect_history_refusal "published-cli-attestation-removed" "different published set for 1.0.0 (cli)" "$BASELINE" \
  "$(mutate published-cli-attestation-removed '(.published[] | select(.component == "cli" and .version == "1.0.0")) |= del(.provenance)')"
expect_refusal "published-empty" "published is empty" \
  "$(mutate published-empty '.published = []')"
expect_refusal "nothing-advertised" "no published release is marked advertised" \
  "$(mutate nothing-advertised '.published |= map(.advertised = false)')"
# Withdrawn for one component only: the other's highest release, unadvertised with no defect, was never withdrawn, so
# the pages still have no state to be held to.
expect_refusal "one-component-withdrawn-and-nothing-advertised" "not every release is withdrawn" \
  "$(mutate one-component-withdrawn-and-nothing-advertised '.published |= map(.advertised = false)
    | (.published[] | select(.version == "1.0.0" and .component == "app") | .known_defects) = [{"id":"F.X","phrase":"x"}]')"
expect_refusal "duplicate-published-version" "published lists 0.1.0 twice" \
  "$(mutate duplicate-published-version '.published[0].version = .published[1].version')"
expect_refusal "installer-name-drops-the-label" "is not named internal and unsigned" \
  "$(mutate_unsigned installer-name-drops-the-label '(.components.app.targets[] | select(.rid == "win-x64") | .packages[0].pattern) = "keypaste-app-{version}-{rid}.msi"')"
expect_refusal "installer-recorded-signed" "is not recorded unsigned" \
  "$(mutate_unsigned installer-recorded-signed '(.components.app.targets[] | select(.rid == "win-x64") | .packages[0].signed) = true')"
expect_refusal "installer-recorded-public" "is not recorded internal" \
  "$(mutate_unsigned installer-recorded-public '(.components.app.targets[] | select(.rid == "win-x64") | .packages[0].internal) = false')"
expect_refusal "installer-name-drops-the-version" "does not carry {version} and {rid}" \
  "$(mutate installer-name-drops-the-version '(.components.app.targets[] | select(.rid == "win-x64") | .packages[0].pattern) = "keypaste-app-{rid}-internal-unsigned.msi"')"
expect_refusal "appimage-name-drops-the-label" "is not named internal and unsigned" \
  "$(mutate_unsigned appimage-name-drops-the-label '(.components.app.targets[] | select(.rid == "linux-x64") | .packages[0].pattern) = "keypaste-app-{version}-{rid}.AppImage"')"
expect_refusal "appimage-recorded-signed" "is not recorded unsigned" \
  "$(mutate_unsigned appimage-recorded-signed '(.components.app.targets[] | select(.rid == "linux-x64") | .packages[0].signed) = true')"
expect_refusal "appimage-recorded-public" "is not recorded internal" \
  "$(mutate_unsigned appimage-recorded-public '(.components.app.targets[] | select(.rid == "linux-x64") | .packages[0].internal) = false')"
expect_refusal "appimage-tool-unpinned" "appimagetool is not pinned by SHA-256" \
  "$(mutate appimage-tool-unpinned '(.components.app.targets[] | select(.rid == "linux-x64") | .packages[0]) |= del(.tool_sha256)')"
expect_refusal "appimage-runtime-unpinned" "runtime is not pinned by SHA-256" \
  "$(mutate appimage-runtime-unpinned '(.components.app.targets[] | select(.rid == "linux-x64") | .packages[0].runtime_sha256) = "continuous"')"
expect_refusal "dmg-name-drops-the-label" "is not named internal and unsigned" \
  "$(mutate_unsigned dmg-name-drops-the-label '(.components.app.targets[] | select(.rid == "osx-arm64") | .packages[] | select(.kind == "dmg") | .pattern) = "keypaste-app-{version}-{rid}.dmg"')"
expect_refusal "dmg-recorded-signed" "is not recorded unsigned" \
  "$(mutate_unsigned dmg-recorded-signed '(.components.app.targets[] | select(.rid == "osx-arm64") | .packages[] | select(.kind == "dmg") | .signed) = true')"
expect_refusal "dmg-recorded-public" "is not recorded internal" \
  "$(mutate_unsigned dmg-recorded-public '(.components.app.targets[] | select(.rid == "osx-arm64") | .packages[] | select(.kind == "dmg") | .internal) = false')"
expect_refusal "attested-msi" "claims attestation in place of a signature" \
  "$(mutate attested-msi '(.components.app.targets[] | select(.rid == "win-x64") | .packages[0]) |= (.signed = false | .unsigned_basis = "attestation" | .unsigned_disclosed_in = ["docs/RELEASE.md"])')"
expect_refusal "attested-dmg" "claims attestation in place of a signature" \
  "$(mutate attested-dmg '(.components.app.targets[] | select(.rid == "osx-arm64") | .packages[] | select(.kind == "dmg")) |= (.signed = false | .unsigned_basis = "attestation" | .unsigned_disclosed_in = ["docs/RELEASE.md"])')"
expect_refusal "attested-appimage-recorded-signed" "names an unsigned_basis and is not recorded unsigned" \
  "$(mutate attested-appimage-recorded-signed '(.components.app.targets[] | select(.rid == "linux-x64") | .packages[0].signed) = true')"
expect_refusal "attested-appimage-other-basis" "the only bases are attestation and repository" \
  "$(mutate attested-appimage-other-basis '(.components.app.targets[] | select(.rid == "linux-x64") | .packages[0].unsigned_basis) = "checksum"')"
expect_refusal "appimage-claims-repository" "claims repository in place of a signature" \
  "$(mutate appimage-claims-repository '(.components.app.targets[] | select(.rid == "linux-x64") | .packages[0].unsigned_basis) = "repository"')"
expect_refusal "msi-claims-repository" "claims repository in place of a signature" \
  "$(mutate msi-claims-repository '(.components.app.targets[] | select(.rid == "win-x64") | .packages[0]) |= (.signed = false | .unsigned_basis = "repository" | .unsigned_disclosed_in = ["docs/RELEASE.md"])')"
expect_refusal "deb-claims-attestation" "claims attestation in place of a signature" \
  "$(mutate deb-claims-attestation '(.components.app.targets[] | select(.rid == "linux-x64") | .packages[] | select(.kind == "deb") | .unsigned_basis) = "attestation"')"
expect_refusal "deb-recorded-signed" "names an unsigned_basis and is not recorded unsigned" \
  "$(mutate deb-recorded-signed '(.components.app.targets[] | select(.rid == "linux-x64") | .packages[] | select(.kind == "deb") | .signed) = true')"
expect_refusal "attested-appimage-undisclosed" "names no page that discloses it" \
  "$(mutate attested-appimage-undisclosed '(.components.app.targets[] | select(.rid == "linux-x64") | .packages[0]) |= del(.unsigned_disclosed_in)')"
expect_refusal "installer-sdk-unpinned" "WixToolset.Sdk is not pinned by SHA-512" \
  "$(mutate installer-sdk-unpinned '(.components.app.targets[] | select(.rid == "win-x64") | .packages[0]) |= del(.tool_sha512)')"
expect_refusal "publishes-unstated" "does not say whether it publishes archives or packages" \
  "$(mutate publishes-unstated '.components.app |= del(.publishes)')"
expect_refusal "publishes-unknown" "which is neither archives nor packages" \
  "$(mutate publishes-unknown '.components.app.publishes = "installers"')"
expect_refusal "publishes-packages-and-declares-none" "publishes packages and declares none" \
  "$(mutate publishes-packages-and-declares-none '.components.app.targets |= map(del(.packages))')"
expect_refusal "origin-without-a-manifest" "has an origin and no provenance manifest_pattern" \
  "$(mutate origin-without-a-manifest '.components.app.provenance |= del(.manifest_pattern)')"
expect_refusal "origin-without-a-bundle" "has an origin and no provenance bundle_pattern" \
  "$(mutate origin-without-a-bundle '.components.app.provenance |= del(.bundle_pattern)')"
expect_refusal "provenance-manifest-drops-the-version" "does not carry {version}" \
  "$(mutate provenance-manifest-drops-the-version '.components.app.provenance.manifest_pattern = "keypaste-app-manifest.json"')"
expect_refusal "provenance-workflow-missing" "names no workflow to attest what it publishes" \
  "$(mutate provenance-workflow-missing '.components.app |= (del(.provenance.workflow) | del(.workflow))')"
expect_refusal "two-components-one-manifest" "publish the same manifest_pattern" \
  "$(mutate two-components-one-manifest '.components.app.provenance.manifest_pattern = .components.cli.provenance.manifest_pattern')"
expect_refusal "two-components-one-bundle" "publish the same bundle_pattern" \
  "$(mutate two-components-one-bundle '.components.app.provenance.bundle_pattern = .components.cli.provenance.bundle_pattern')"
expect_refusal "duplicate-published-component" "published lists 0.3.0 twice" \
  "$(mutate duplicate-published-component '.published += [(.published[] | select(.version == "0.3.0"))]')"
expect_refusal "signing-policy-unknown" "is neither none nor authenticode" \
  "$(mutate signing-policy-unknown '.components.app.signing.policy = "rehearsal"')"
expect_refusal "signing-dlib-package-unpinned" "package is not pinned by SHA-512" \
  "$(mutate signing-dlib-package-unpinned '.signing.dlib |= del(.sha512)')"
expect_refusal "signing-dlib-unpinned" "dll is not pinned by SHA-256" \
  "$(mutate signing-dlib-unpinned '.signing.dlib.path_sha256 = "latest"')"
expect_refusal "signing-dlib-not-x64" "is not the x64 dlib" \
  "$(mutate signing-dlib-not-x64 '.signing.dlib.path = "bin/x86/Azure.CodeSigning.Dlib.dll"')"

echo "== fixtures: a definition the repository contradicts"

# A complete fake tree, so the only thing wrong with it is the thing being tested. A missing file
# would refuse for its own reason and prove nothing about the check above it.
FAKE="$WORK/root"
mkdir -p "$FAKE/.github/workflows"
cp "$BASELINE" "$FAKE/release-targets.json"
cp CHANGELOG.md SECURITY.md "$PROPS" Directory.Packages.props "$FAKE/"
cp "$FAKE/CHANGELOG.md" "$WORK/baseline-changelog.md"
mkdir -p "$FAKE/docs"
cp docs/RELEASE.md docs/desktop.md "$FAKE/docs/"
cp "$BASELINE_INSTALL" "$FAKE/docs/install.md"
cp .github/workflows/release.yml .github/workflows/ci.yml .github/workflows/install.yml "$FAKE/.github/workflows/"
mkdir -p "$FAKE/scripts/lib"
cp scripts/plan-install.sh "$FAKE/scripts/"
cp scripts/lib/advertised-release.jq scripts/lib/all-withdrawn.jq scripts/lib/release-targets.jq scripts/lib/published-by.jq "$FAKE/scripts/lib/"
cp scripts/verify.sh scripts/require-changelog-section.sh scripts/package-desktop.sh scripts/build-linux-appimage.sh scripts/build-windows-installer.sh scripts/sign-windows.sh \
  scripts/build-macos-app.sh scripts/build-macos-dmg.sh scripts/verify-windows-signature.sh scripts/rehearse-windows-signing.sh "$FAKE/scripts/"
DLIB_PROJECT="$(jqr '.signing.dlib.project' "$BASELINE")"
mkdir -p "$FAKE/$(dirname "$DLIB_PROJECT")"
cp "$DLIB_PROJECT" "$FAKE/$DLIB_PROJECT"
for project in $(jqr '.components[].projects[], .shared_projects[], (.components[].targets[].packages[]?.project // empty)' "$BASELINE"); do
  mkdir -p "$FAKE/$(dirname "$project")"
  cp "$project" "$FAKE/$project"
done

expect_repo_refusal "target-nothing-else-declares" "and the definition says" \
  "$(mutate target-nothing-else-declares '.components.cli.targets += [{"rid":"linux-musl-x64","runner":"ubuntu-22.04","archive":"tar.gz","cpu":"x64","advertised":false,"os_floor":null,"floor_evidence":"none","install_check":null,"install_check_absent":"fixture"}] | .components.cli.runtime_identifiers += ["linux-musl-x64"] | .source_only -= ["linux-musl-x64"]')" \
  "$FAKE"

expect_repo_refusal "csproj-and-definition-disagree" "and the definition says" \
  "$(mutate csproj-and-definition-disagree '.components.app.runtime_identifiers -= ["linux-arm64"] | .components.app.targets |= map(select(.rid != "linux-arm64"))')" \
  "$FAKE"

expect_repo_refusal "installer-undeclared" "builds an msi package and app declares none" \
  "$(mutate installer-undeclared '.components.app.targets |= map(del(.packages))')" \
  "$FAKE"

expect_repo_refusal "appimage-undeclared" "builds an appimage package and app declares none" \
  "$(mutate appimage-undeclared '(.components.app.targets[] | select(.rid | startswith("linux-"))) |= del(.packages)')" \
  "$FAKE"

expect_repo_refusal "dmg-undeclared" "builds an dmg package and app declares none" \
  "$(mutate dmg-undeclared '(.components.app.targets[] | select(.rid | startswith("osx-")) | .packages) |= map(select(.kind != "dmg"))')" \
  "$FAKE"

expect_repo_refusal "installer-tool-unpinned" "and the definition pins WixToolset.Sdk/6.0.2" \
  "$(mutate installer-tool-unpinned '(.components.app.targets[] | select(.rid == "win-x64") | .packages[0].tool_version) = "6.0.2"')" \
  "$FAKE"

# `sed -i` is not portable and these fixtures had never met a sed that says so. GNU takes the backup
# suffix attached to the flag; BSD requires it as a separate argument, so `sed -i EXPR file` on macOS
# reads EXPR as the suffix and dies with "invalid command code". ci.yml runs this on Linux only, and
# the one macOS caller is install.yml, whose weekly cron last fired before any of these fixtures
# existed - so the gate was broken on macOS until an install run showed it.
sed_inplace() {
  local expr="$1" file="$2" tmp
  tmp="$(mktemp)"
  sed "$expr" "$file" > "$tmp" && mv "$tmp" "$file"
}

expect_repo_refusal "candidate-install-runner-missing" "cli/osx-x64 needs install_check and install_runner" \
  "$(mutate candidate-install-runner-missing '(.components.cli.targets[] | select(.rid == "osx-x64")) |= del(.install_runner)')" "$FAKE"
expect_repo_refusal "candidate-install-check-missing" "cli/win-arm64 needs install_check and install_runner" \
  "$(mutate candidate-install-check-missing '(.components.cli.targets[] | select(.rid == "win-arm64")) |= del(.install_check)')" "$FAKE"
expect_repo_refusal "unmatched-advertised-install" "does not pair each CLI RID and advertised install check" \
  "$(mutate unmatched-advertised-install '.components.app.targets[0] |= (.advertised = true | .install_check = "app-linux" | .install_runner = .runner)')" "$FAKE"
sed_inplace 's/os: \.install_runner/os: .runner/' "$FAKE/scripts/plan-install.sh"
expect_repo_refusal "install-on-build-runner" "does not pair each CLI RID" "$BASELINE" "$FAKE"
cp scripts/plan-install.sh "$FAKE/scripts/"
sed_inplace 's/needs.origin.outputs.installs/needs.origin.outputs.routes/g' "$FAKE/.github/workflows/install.yml"
expect_repo_refusal "install-plan-replaced" "does not use its install plan through include" "$BASELINE" "$FAKE"
cp .github/workflows/install.yml "$FAKE/.github/workflows/"

cp "$BASELINE_INSTALL" "$FAKE/docs/install.md"
printf '\nmacOS 16 or later is required.\n' >> "$FAKE/docs/install.md"
expect_repo_refusal "doc-claims-a-floor-nothing-holds" "no target in the definition holds that floor" \
  "$FAKE/release-targets.json" "$FAKE"
cp "$BASELINE_INSTALL" "$FAKE/docs/install.md"

# A page that stops mentioning a floor and a page that never had one look identical to a check that
# only reads what is written. These two are why the presence rule is required rather than conditional.
sed_inplace '/^\*\*macOS 15 or later\.\*\*/d' "$FAKE/docs/install.md"
expect_repo_refusal "doc-drops-a-floor" "no longer states its floor" \
  "$FAKE/release-targets.json" "$FAKE"
cp "$BASELINE_INSTALL" "$FAKE/docs/install.md"

sed_inplace 's/no run backs this floor/it has been checked/g' "$FAKE/docs/install.md"
expect_repo_refusal "doc-drops-the-caveat" "without the caveat that qualifies it" \
  "$FAKE/release-targets.json" "$FAKE"
cp "$BASELINE_INSTALL" "$FAKE/docs/install.md"

# The vocabulary lives in docs/RELEASE.md and the values live in the definition. Deleting a row
# from the table is how one of them silently stops meaning anything.
# shellcheck disable=SC2016 # the sed pattern matches literal backticks
sed_inplace '/^| `cited` |/d' "$FAKE/docs/RELEASE.md"
expect_repo_refusal "release-doc-drops-a-floor-value" "which docs/RELEASE.md does not define" \
  "$FAKE/release-targets.json" "$FAKE"
cp docs/RELEASE.md "$FAKE/docs/RELEASE.md"

sed_inplace 's/AppImage is not signed/AppImage is fine/g' "$FAKE/docs/RELEASE.md"
expect_repo_refusal "appimage-disclosure-deleted" "no longer says the app appimage package is not signed" \
  "$FAKE/release-targets.json" "$FAKE"
cp docs/RELEASE.md "$FAKE/docs/RELEASE.md"

sed_inplace 's/unsigned/perfectly ordinary/g' "$FAKE/docs/install.md"
expect_repo_refusal "signing-disclosure-deleted" "no longer says the cli binaries are unsigned" \
  "$(mutate cli-unsigned '.components.cli.signing |= (.policy = "none" | .disclosed_in = ["docs/install.md"])')" "$FAKE"
cp "$BASELINE_INSTALL" "$FAKE/docs/install.md"

sed_inplace 's/| \.packages\[\] | select(\.kind == "msi")/| .installer | select(.kind == "msi")/' "$FAKE/scripts/build-windows-installer.sh"
expect_repo_refusal "installer-name-not-read-from-the-definition" "builds an msi package without reading its name from the definition" \
  "$FAKE/release-targets.json" "$FAKE"
cp scripts/build-windows-installer.sh "$FAKE/scripts/build-windows-installer.sh"

sed_inplace 's/| \.packages\[\] | select(\.kind == "appimage")/| .appimage | select(.kind == "appimage")/' "$FAKE/scripts/build-linux-appimage.sh"
expect_repo_refusal "appimage-name-not-read-from-the-definition" "builds an appimage package without reading its name from the definition" \
  "$FAKE/release-targets.json" "$FAKE"
cp scripts/build-linux-appimage.sh "$FAKE/scripts/build-linux-appimage.sh"

sed_inplace 's/| \.packages\[\] | select(\.kind == "dmg")/| .image | select(.kind == "dmg")/' "$FAKE/scripts/build-macos-dmg.sh"
expect_repo_refusal "dmg-name-not-read-from-the-definition" "builds an dmg package without reading its name from the definition" \
  "$FAKE/release-targets.json" "$FAKE"
cp scripts/build-macos-dmg.sh "$FAKE/scripts/build-macos-dmg.sh"

printf 'readonly TOOL_SHA256=%s\n' "$(jqr '.components.app.targets[] | select(.rid == "linux-x64") | .packages[0].tool_sha256' "$BASELINE")" \
  >> "$FAKE/scripts/build-linux-appimage.sh"
expect_repo_refusal "appimage-pin-restated" "restates the pin" \
  "$FAKE/release-targets.json" "$FAKE"
cp scripts/build-linux-appimage.sh "$FAKE/scripts/build-linux-appimage.sh"

printf 'readonly WIX_SDK_SHA512=%s\n' "$(jqr '.components.app.targets[] | select(.rid == "win-x64") | .packages[0].tool_sha512' "$BASELINE")" \
  >> "$FAKE/scripts/build-windows-installer.sh"
expect_repo_refusal "installer-pin-restated" "restates the pin" \
  "$FAKE/release-targets.json" "$FAKE"
cp scripts/build-windows-installer.sh "$FAKE/scripts/build-windows-installer.sh"

# verify.sh, which ci.yml also runs, passes a suffix to the CLI's publish; only package-desktop.sh's
# own reaches the desktop package.
sed_inplace 's/-p:VersionSuffix=/-p:NoSuffix=/g' "$FAKE/scripts/package-desktop.sh"
expect_repo_refusal "desktop-package-without-the-suffix" "ci.yml never passes -p:VersionSuffix=" \
  "$FAKE/release-targets.json" "$FAKE"
cp scripts/package-desktop.sh "$FAKE/scripts/package-desktop.sh"

# The rehearsal's guard is the only thing between a runner-trusted signature and an uploaded artifact.
sed_inplace "s/^      - if: steps.rehearsal.outputs.trusted == ''$/      - if: always()/" "$FAKE/.github/workflows/ci.yml"
expect_repo_refusal "rehearsal-reaches-upload" "can upload or attest a rehearsal-signed file" \
  "$FAKE/release-targets.json" "$FAKE"
cp .github/workflows/ci.yml "$FAKE/.github/workflows/ci.yml"

sed_inplace "s/ \&\& steps.rehearsal.outputs.trusted == ''//" "$FAKE/.github/workflows/ci.yml"
expect_repo_refusal "rehearsal-reaches-attestation" "can upload or attest a rehearsal-signed file" \
  "$FAKE/release-targets.json" "$FAKE"
cp .github/workflows/ci.yml "$FAKE/.github/workflows/ci.yml"

# shellcheck disable=SC2016 # the sed replacement writes a literal $THUMB
sed_inplace 's|run: scripts/sign-windows.sh --component cli |run: scripts/sign-windows.sh --component cli --rehearsal "$THUMB" |' "$FAKE/.github/workflows/release.yml"
expect_repo_refusal "rehearsal-in-release-workflow" "which only ci.yml's dispatch may do" \
  "$FAKE/release-targets.json" "$FAKE"
cp .github/workflows/release.yml "$FAKE/.github/workflows/release.yml"

sed_inplace '/run: scripts\/sign-windows.sh --component cli /d' "$FAKE/.github/workflows/release.yml"
expect_repo_refusal "windows-build-never-signs" "never signs it through sign-windows.sh --component cli" \
  "$FAKE/release-targets.json" "$FAKE"
cp .github/workflows/release.yml "$FAKE/.github/workflows/release.yml"

sed_inplace '/run: scripts\/sign-windows.sh --restore-dlib/d' "$FAKE/.github/workflows/release.yml"
expect_repo_refusal "windows-build-without-the-dlib" "never restores the pinned signing dlib" \
  "$FAKE/release-targets.json" "$FAKE"
cp .github/workflows/release.yml "$FAKE/.github/workflows/release.yml"

insert_step_before() {
  local anchor="$1" step="$2" file="$3" tmp
  tmp="$(mktemp)"
  ANCHOR="$anchor" STEP="$step" awk '$0 == ENVIRON["ANCHOR"] { print ENVIRON["STEP"] } { print }' "$file" > "$tmp" && mv "$tmp" "$file"
}

insert_step_before "      - name: Sign the binaries as the definition's policy says (Windows)" \
  "      - name: Package and hash
        run: true
" "$FAKE/.github/workflows/release.yml"
expect_repo_refusal "sign-after-package" "signs the cli payload after Package and hash" \
  "$FAKE/release-targets.json" "$FAKE"
cp .github/workflows/release.yml "$FAKE/.github/workflows/release.yml"

insert_step_before "      - name: Build and check the internal installer the definition declares" \
  "      - if: steps.rehearsal.outputs.trusted == ''
        uses: actions/upload-artifact@043fb46d1a93c77aae656e7c1c64a875d1fc6a0a # v7.0.1
        with:
          name: early
" "$FAKE/.github/workflows/ci.yml"
# A release that publishes the desktop without taking the ci run's packages would publish bytes
# nothing ever installed, and the .sha256 beside them would agree with it perfectly.
sed '/--run-id ci /d' .github/workflows/release.yml > "$FAKE/.github/workflows/release.yml"
grep -q -- '--run-id ci ' "$FAKE/.github/workflows/release.yml" \
  && die "the fixture release workflow still resolves the ci run"
expect_repo_refusal "desktop-published-without-resolving-the-ci-run" "never resolves that run" \
  "$FAKE/release-targets.json" "$FAKE"
cp .github/workflows/release.yml "$FAKE/.github/workflows/release.yml"

expect_repo_refusal "msi-sign-after-upload" "signs the app installer after an upload or attestation step" \
  "$FAKE/release-targets.json" "$FAKE"
cp .github/workflows/ci.yml "$FAKE/.github/workflows/ci.yml"

sed_inplace 's|uses: azure/login@|uses: azure/logout@|' "$FAKE/.github/workflows/release.yml"
expect_repo_refusal "authenticode-without-login" "has an authenticode path with no Azure login" \
  "$FAKE/release-targets.json" "$FAKE"
cp .github/workflows/release.yml "$FAKE/.github/workflows/release.yml"

sed_inplace "s/ \&\& steps.signing.outputs.policy == 'authenticode'$//" "$FAKE/.github/workflows/release.yml"
expect_repo_refusal "login-unguarded" "signs in to Azure without the authenticode guard" \
  "$FAKE/release-targets.json" "$FAKE"
cp .github/workflows/release.yml "$FAKE/.github/workflows/release.yml"

sed_inplace "s/ \&\& steps.signing.outputs.identity == 'keypaste'//" "$FAKE/.github/workflows/release.yml"
expect_repo_refusal "login-on-every-ref" "signs in to Azure on refs where keypaste's identity does not sign" \
  "$FAKE/release-targets.json" "$FAKE"
cp .github/workflows/release.yml "$FAKE/.github/workflows/release.yml"

sed_inplace '/scripts\/sign-windows.sh --identity/d' "$FAKE/.github/workflows/ci.yml"
expect_repo_refusal "identity-never-asked" "never asks sign-windows.sh whether keypaste's identity signs" \
  "$FAKE/release-targets.json" "$FAKE"
cp .github/workflows/ci.yml "$FAKE/.github/workflows/ci.yml"

sed_inplace '/tenant-id: /d' "$FAKE/.github/workflows/ci.yml"
expect_repo_refusal "login-without-tenant" "signs in to Azure without the authenticode guard" \
  "$FAKE/release-targets.json" "$FAKE"
cp .github/workflows/ci.yml "$FAKE/.github/workflows/ci.yml"

printf '        run: signtool sign /fd SHA256 artifacts/release/win-x64/keypaste.exe\n' >> "$FAKE/.github/workflows/release.yml"
expect_repo_refusal "workflow-signs-directly" "signs a payload while the cli signing policy is none" \
  "$WORK/cli-unsigned.json" "$FAKE"
cp .github/workflows/release.yml "$FAKE/.github/workflows/release.yml"

printf 'readonly DLIB_SHA256=%s\n' "$(jqr '.signing.dlib.path_sha256' "$BASELINE")" >> "$FAKE/scripts/sign-windows.sh"
expect_repo_refusal "signing-dlib-pin-restated" "restates the signing dlib pin" \
  "$FAKE/release-targets.json" "$FAKE"
cp scripts/sign-windows.sh "$FAKE/scripts/sign-windows.sh"

expect_repo_refusal "signing-dlib-project-on-another-version" "does not download the signing dlib at the pinned 1.0.115" \
  "$(mutate signing-dlib-project-on-another-version '.signing.dlib.version = "1.0.115"')" \
  "$FAKE"

# A target that borrows another's block has to say so, and the page has to name it - otherwise an
# arm64 reader is told to substitute something the page never spells out.
expect_repo_refusal "borrowed-block-with-no-reason" "records no reason it has none of its own" \
  "$(mutate borrowed-block-with-no-reason '(.components.cli.targets[] | select(.rid == "linux-arm64") | .install_block_reason) |= ""')" \
  "$FAKE"

# shellcheck disable=SC2016 # the sed pattern matches literal backticks
sed_inplace 's/For arm64, substitute `linux-arm64`/For arm64, substitute the other one/' "$FAKE/docs/install.md"
expect_repo_refusal "borrowed-block-and-the-rid-is-not-named" "cannot find the substitution it needs" \
  "$FAKE/release-targets.json" "$FAKE"
cp "$BASELINE_INSTALL" "$FAKE/docs/install.md"

# A page that drops one defect from the list still looks complete to a reader, which is why the
# check reads the list from the definition rather than counting what it finds.
#
# The defect comes from the fixture rather than from whatever the repository happens to advertise
# today: an advertised release with no known defects is the normal case, and a fixture that can only
# fire while one has them stops testing the rule the moment a clean version ships - silently, and
# exactly when the next release would want it working.
expect_repo_refusal "defect-not-disclosed" "does not say that" \
  "$(mutate defect-not-disclosed '(.published[] | select(.advertised == true) | .known_defects) = [{"id":"F.X","phrase":"this sentence is on no page"}]')" \
  "$FAKE"

# And the stale direction: the advertised version moves on and the download's defect block does not
# move with it. Nothing about the pages changes here - only which release the definition advertises -
# so this is the case a warning written by hand cannot fail. It is the MARKER that is wrong, not the
# presence of an old defect's words, which an upgrade notice is supposed to keep saying.
printf '\n<!-- defects:0.0.1 -->\n' >> "$FAKE/docs/install.md"
expect_repo_refusal "defect-block-marks-a-version-that-is-not-advertised" \
  "which is not the advertised" \
  "$FAKE/release-targets.json" "$FAKE"
cp "$BASELINE_INSTALL" "$FAKE/docs/install.md"

# The pages are held to the highest advertised version, not to the last entry in file order: a newer
# release listed before the current one must still be the one they are held to.
expect_repo_refusal "advertised-newer-release-listed-first" "no '## 99.0.0' section for the advertised release" \
  "$(mutate advertised-newer-release-listed-first '.published = [(.published[] | select(.advertised == true)) | .version = "99.0.0"] + .published')" \
  "$FAKE"

# A warning nobody can find from the policy is missing, even when its wording is intact.
sed_inplace 's/(CHANGELOG\.md)/(README.md)/g' "$FAKE/SECURITY.md"
expect_repo_refusal "upgrade-notice-unlinked" "no longer links to the changelog" \
  "$FAKE/release-targets.json" "$FAKE"
cp SECURITY.md "$FAKE/SECURITY.md"

# Give the release a heading, but attach its warning only to a release candidate.
sed_inplace 's/0\.2\.0/0.2.0-rc.1/g' "$FAKE/CHANGELOG.md"
printf '\n## 0.2.0\n' >> "$FAKE/CHANGELOG.md"
expect_repo_refusal "upgrade-notice-for-another-release" "names 0.2.0 and none of what it does" \
  "$FAKE/release-targets.json" "$FAKE"
cp "$WORK/baseline-changelog.md" "$FAKE/CHANGELOG.md"

# A changelog heading alone cannot warn anyone. Supply a defect the changelog never mentions,
# since removing only one phrase would leave the other defects to satisfy the check.
expect_repo_refusal "upgrade-notice-without-the-defect" "a version number and not a warning" \
  "$(mutate upgrade-notice-without-the-defect '(.published[] | select(.version == "0.1.0") | .known_defects) = [{"id":"F.X","phrase":"this warning was never written down"}]')" \
  "$FAKE"

# And the notice disappearing altogether. People who installed the broken version are the only ones
# the disclosure was ever for, and they are exactly who a flip drops silently.
sed_inplace 's/0\.1\.0/0.1.9/g' "$FAKE/CHANGELOG.md"
expect_repo_refusal "upgrade-notice-deleted" "which people are still running and which is still broken" \
  "$FAKE/release-targets.json" "$FAKE"
cp "$WORK/baseline-changelog.md" "$FAKE/CHANGELOG.md"

# With a fallback still advertised, a candidate's warning or a bare version cannot cover the withdrawn app.
ROLLBACK="$(mutate rollback '.published += [(.published[] | select(.component == "app" and .version == "1.0.0")
  | .version = "1.0.9" | .advertised = false | .known_defects = [{"phrase":"this version exposes notes"}])]')"
printf '\n1.0.9 is withdrawn because this version exposes notes.\n' >> "$FAKE/CHANGELOG.md"
printf '\n1.0.9 is withdrawn.\n1.0.9-rc.1 is withdrawn because this version exposes notes.\n' >> "$FAKE/SECURITY.md"
expect_repo_refusal "rollback-without-direct-warning" "SECURITY.md names 1.0.9 and none of what it does" "$ROLLBACK" "$FAKE"
printf '\n1.0.9 is withdrawn because this version exposes notes.\n' >> "$FAKE/SECURITY.md"
PROBLEMS=()
validate_documents "$ROLLBACK" "$FAKE" || true
if [ ${#PROBLEMS[@]} -gt 0 ]; then
  printf '::error::  %s\n' "${PROBLEMS[@]}"
  die "a withdrawal with a fallback and both warnings was refused"
fi
echo "  accepted: withdrawal with a fallback and both warnings"
cp SECURITY.md "$FAKE/SECURITY.md"
cp "$WORK/baseline-changelog.md" "$FAKE/CHANGELOG.md"

# Every release withdrawn: each component's highest release unadvertised and carrying its defect, as RELEASE.md's step 1
# leaves it. The pages then offer a source build alone and still warn the people running the withdrawn release.
# Each advertised release, and each component's highest release, unadvertised with a defect: the highest can be a release
# recorded as published and not yet advertised, so withdrawing it alone would leave the advertised one on the page.
# shellcheck disable=SC2016 # the jq program names its own $variables
readonly WITHDRAW_EVERY_RELEASE='([.published[] | select(.version | test("^[0-9]+\\.[0-9]+\\.[0-9]+$"))] | group_by(.component)
    | map(max_by(.version | split(".") | map(tonumber)) | [.version, .component])) as $highest
  | .published |= map(if .advertised or ([.version, .component] | IN($highest[])) then .advertised = false
    | .known_defects = [{"id":"F.X","phrase":"this withdrawn build loses the vault"}] else . end)'
WITHDRAWN="$(mutate every-release-withdrawn "$WITHDRAW_EVERY_RELEASE")"
SOURCE_ONLY_PAGE='# Install keypaste

Every release is withdrawn. <!-- install:source --> Build from source.
'
WITHDRAWN_NOTICE='1.0.0 is withdrawn: this withdrawn build loses the vault.'

# A page that still offers the withdrawn download is refused, though nothing else about the state is wrong.
printf '\n%s\n' "$WITHDRAWN_NOTICE" >> "$FAKE/CHANGELOG.md"
expect_repo_refusal "withdrawn-and-the-page-still-offers-it" "a download, though every release is withdrawn" "$WITHDRAWN" "$FAKE"
printf '%s' "$SOURCE_ONLY_PAGE" | sed 's/<!-- install:source -->//' > "$FAKE/docs/install.md"
expect_repo_refusal "withdrawn-and-no-source-block" "has no <!-- install:source --> block" "$WITHDRAWN" "$FAKE"
# Without the fixture's notice, which a repository whose releases are all withdrawn carries already.
grep -vxF -- "$WITHDRAWN_NOTICE" "$WORK/baseline-changelog.md" > "$FAKE/CHANGELOG.md" || true
printf '%s' "$SOURCE_ONLY_PAGE" > "$FAKE/docs/install.md"
expect_repo_refusal "withdrawn-and-no-notice" "a version number and not a warning" "$WITHDRAWN" "$FAKE"
printf '%s\nhttps://dl.keypaste.com/v1.0.0/\n' "$SOURCE_ONLY_PAGE" > "$FAKE/docs/install.md"
expect_repo_refusal "withdrawn-and-an-origin-named" "though every release is withdrawn" "$WITHDRAWN" "$FAKE"
printf '%s' "$SOURCE_ONLY_PAGE" > "$FAKE/docs/install.md"

# The policy must warn people even when the changelog already does.
printf '\n%s\n' "$WITHDRAWN_NOTICE" >> "$FAKE/CHANGELOG.md"
sed_inplace '/1\.0\.0/d' "$FAKE/SECURITY.md"
expect_repo_refusal "withdrawn-and-only-a-link" "SECURITY.md no longer names 1.0.0" "$WITHDRAWN" "$FAKE"
printf '\n%s\n' "$WITHDRAWN_NOTICE" >> "$FAKE/SECURITY.md"

# With the warning in both places, the last download can be withdrawn safely.
PROBLEMS=()
validate_definition "$WITHDRAWN" || true
validate_documents "$WITHDRAWN" "$FAKE" || true
if [ ${#PROBLEMS[@]} -gt 0 ]; then
  printf '::error::  %s\n' "${PROBLEMS[@]}"
  die "every release withdrawn, with source-only pages, was refused; the pages would have nowhere to go"
fi
echo "  accepted: every release withdrawn, with pages that offer only a source build"
PROBLEMS=()
cp "$WORK/baseline-changelog.md" "$FAKE/CHANGELOG.md"
cp "$BASELINE_INSTALL" "$FAKE/docs/install.md"
cp SECURITY.md "$FAKE/SECURITY.md"

# ---------------------------------------------------------------------------
# 7. NEGATIVE CONTROL. The check that stops an empty matrix reporting success, removed.
#
#    Driven against a definition stripped to nothing BUT that one question, so the weakened
#    validator has no second reason to refuse. Reusing targets-null here would prove the opposite of
#    what it looks like: its published record still names four rids the emptied component no longer
#    advertises, so both validators refuse it and the fixture would quietly stop isolating anything.
# ---------------------------------------------------------------------------
echo "== negative control"
cat > "$WORK/only-length.json" <<'ONLY'
{
  "schema": 1,
  "components": {
    "cli": {
      "projects": [],
      "runtime_identifiers": [],
      "declared_not_packaged": {},
      "archive_pattern": "x-{version}-{rid}.{ext}",
      "publishes": "archives",
      "origin": "https://example.invalid/v{version}/",
      "workflow": ".github/workflows/release.yml",
      "provenance": { "repository": "x/y", "workflow": ".github/workflows/release.yml",
        "manifest_pattern": "x-{version}-manifest.json",
        "bundle_pattern": "x-{version}-provenance.sigstore.jsonl" },
      "signing": { "policy": "none", "disclosed_in": [] },
      "targets": null
    }
  },
  "signing": {
    "dlib": { "package": "x", "version": "1.0.0", "project": "x.csproj", "path": "bin/x64/x.dll",
      "sha512": "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA==",
      "path_sha256": "0000000000000000000000000000000000000000000000000000000000000000" }
  },
  "shared_projects": [],
  "source_only": [],
  "published": [
    { "version": "1.0.0", "tag": "v1.0.0", "component": "cli", "date": "2026-01-01",
      "origin": "https://example.invalid/v1.0.0/", "rids": [], "advertised": true }
  ]
}
ONLY

PROBLEMS=()
validate_definition "$WORK/only-length.json" || true
if [ ${#PROBLEMS[@]} -eq 0 ]; then
  die "the real validator accepted a definition with null targets; the check under test is gone"
fi
echo "  the real validator refuses null targets: ${PROBLEMS[0]}"

PROBLEMS=()
if validate_definition "$WORK/only-length.json" --weakened; then
  echo "  the weakened one accepts it, so that check is what refuses it and nothing else is"
else
  echo "::error::the weakened validator ALSO refused a definition whose only fault is null targets:"
  for problem in "${PROBLEMS[@]}"; do echo "::error::    $problem"; done
  echo "::error::The length check is then not what refuses it, and this fixture is not reproducing"
  echo "::error::the condition the gate exists to catch."
  exit 1
fi

# ---------------------------------------------------------------------------
# 7b. NEGATIVE CONTROL. The reader that exits early, put back.
#
#    Not a taste question and not a hypothetical: a guard run refused this repository for a
#    changelog lookup release.yml has never stopped making, while a ci run read the same commit
#    correctly an hour earlier. `grep -q` returns at its first match and the
#    upstream, still writing, takes SIGPIPE; `pipefail` then makes the pipeline 141 and a present
#    string reads as absent. Which answer a run gets depends on who lost the race, so the fixture
#    forces the losing side: the needle is on line 1 and the remainder is far past any pipe buffer.
#    If the old shape FINDS it here, this control is not reproducing the condition and proves
#    nothing.
# ---------------------------------------------------------------------------
RACE="$WORK/race.yml"
{
  echo "        run: scripts/require-changelog-section.sh"
  awk 'BEGIN { for (i = 0; i < 20000; i++) print "  key" i ": value" }'
} > "$RACE"

# shellcheck disable=SC2337 # the pipe is the race this control reproduces
if code_of "$RACE" | grep -qF "require-changelog-section.sh"; then
  die "the early-exit reader found a string 20000 lines above its own exit; this control is not
reproducing the race it exists for, so nothing here shows why code_has does not use a pipe"
fi
echo "  the early-exit reader reports a present string as absent, which is the run 34400224237 saw"

code_has "$RACE" "require-changelog-section.sh"   || die "code_has missed a string that is in the file; the repair does not work"
echo "  code_has reads the text first and finds it, so the answer no longer depends on a race"

# ---------------------------------------------------------------------------
# 7b. The whole script, against this repository set to every release withdrawn: the definition, install.md and an
#     upgrade notice as RELEASE.md's withdrawal leaves them. Its own fixtures must still pass there, or the withdrawal
#     commit could never be green and no replacement could be tagged.
# ---------------------------------------------------------------------------
if [ -z "${KEYPASTE_MATRIX_WITHDRAWN_RUN:-}" ]; then
  echo "== the whole script, with every release withdrawn"
  WITHDRAWN_REPO="$WORK/withdrawn-repo"
  git clone --quiet --shared "$ROOT" "$WITHDRAWN_REPO" || die "could not clone $ROOT to set every release withdrawn"
  # The working tree's files, so an uncommitted change to this script is the one run.
  git -C "$ROOT" ls-files -z --cached --others --exclude-standard -- scripts docs .github release-targets.json CHANGELOG.md SECURITY.md \
    | (cd "$ROOT" && xargs -0 tar -cf -) | tar -C "$WITHDRAWN_REPO" -xf -
  # Its own phrase, so the notices below, one per release it withdraws, are never the fixtures' own notice.
  whole_phrase='every release is withdrawn here, and this one loses the vault'
  jq "${WITHDRAW_EVERY_RELEASE//this withdrawn build loses the vault/$whole_phrase}" "$WITHDRAWN_REPO/release-targets.json" > "$WORK/withdrawn-repo.json"
  mv "$WORK/withdrawn-repo.json" "$WITHDRAWN_REPO/release-targets.json"
  printf '%s' "$SOURCE_ONLY_PAGE" > "$WITHDRAWN_REPO/docs/install.md"
  printf '\n%s\n' "$WITHDRAWN_NOTICE" >> "$WITHDRAWN_REPO/CHANGELOG.md"
  jq -r --arg p "$whole_phrase" '[.published[] | select(.known_defects == [{"id":"F.X","phrase":$p}]) | .version] | unique | .[]' \
    "$WITHDRAWN_REPO/release-targets.json" | while IFS= read -r withdrawn; do
    printf '\n%s is withdrawn: %s.\n' "$withdrawn" "$whole_phrase"
  done | tee -a "$WITHDRAWN_REPO/SECURITY.md" >> "$WITHDRAWN_REPO/CHANGELOG.md"
  (cd "$WITHDRAWN_REPO" && KEYPASTE_MATRIX_WITHDRAWN_RUN=1 bash scripts/verify-release-matrix.sh) > "$WORK/withdrawn-run.log" 2>&1 \
    || { grep -E '::error' "$WORK/withdrawn-run.log" >&2 || true; die "the script fails with every release withdrawn"; }
  echo "  the script and its fixtures pass with every release withdrawn"
fi

# ---------------------------------------------------------------------------
# 8. The verdict.
# ---------------------------------------------------------------------------
DECLARED="$(declared_cases)"
[ -n "$DECLARED" ] || die "no fixture lines found in $SELF; the count this gate checks itself against is derived from them"
[ "$cases" -eq "$DECLARED" ] || die "$cases fixture cases ran, but $DECLARED are written in $SELF; a case is defined and not driven"
[ "$refusals" -eq "$cases" ] || die "$refusals of $cases fixtures refused"

echo
echo "$cases fixture cases, all refused; the negative control reproduces the fail-open"

if [ ${#REPO_PROBLEMS[@]} -gt 0 ]; then
  echo
  echo "::error::the repository and $DEFINITION disagree:"
  for problem in "${REPO_PROBLEMS[@]}"; do
    echo "::error::  - $problem"
  done
  exit 1
fi

echo "ok: $DEFINITION, the workflows, the projects and the download pages hold one answer"
