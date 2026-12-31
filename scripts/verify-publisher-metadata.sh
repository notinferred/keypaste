#!/usr/bin/env bash
# Holds the packaged binaries to who this project says publishes them.
#
# The SDK fills `Company` from `Authors` when it is unset, a value no source file shows, so this
# reads the bytes that get archived, on the machine that built them, rather than the property
# they came from.
#
# tests/Keypaste.Core.Tests/PublisherMetadata.cs, compiled into each front end's test project,
# asserts the built assembly's
# Company/Product/Copyright on every operating system CI runs. This is the packaged half,
# including the NativeAOT binaries that have no managed assembly left to reflect over.
#
# What it can assert, per target, said out loud rather than implied:
#   - everywhere: the expected copyright line is in the file that carries metadata, and no
#     unaccounted-for copyright line is;
#   - Windows only: CompanyName, LegalCopyright and ProductName in the Win32 version resource,
#     exactly. There is no such resource on Linux or macOS and nothing to read there instead.
#
# A .NET apphost - `keypaste-app` beside `keypaste-app.dll` - is a launcher, not the program. On
# Windows the SDK stamps the version resource into it and it is checked; on Linux and macOS it
# carries no metadata at all, and demanding some would be demanding a field that does not exist.
# The managed assembly beside it is the artifact that carries the identity. A NativeAOT binary has
# no such sidecar, which is exactly how release.yml already tells the two apart. Nor has the
# single-file app published for macOS, whose executable carries its assemblies and is checked itself.
#
# The app's own file also carries the three legal texts About opens, and the third-party notices name every holder they
# credit. So keypaste-app, and no other binary, must hold each text byte for byte as this checkout has it, and one copy
# of each is set aside before its copyright lines are read. Everything else in it is held as strictly as the rest.
#
# Usage: verify-publisher-metadata.sh <staged-dir> [<staged-dir>...]
#
# NEGATIVE CONTROL: put a person's name in Directory.Build.props' Authors or Copyright, publish,
# and this must fail. The published v0.1.0 archives fail it too; that is the point. It must also fail when the app holds
# an unknown holder's copyright line outside the three texts, as plain text or as UTF-16; when one letter of a text in
# the app differs from this checkout's, or the app holds the notices twice; and when Keypaste.Core.dll holds a line of
# the notices that names a holder unknown to this check.
set -euo pipefail

readonly PROJECT='keypaste'
readonly PROJECT_COPYRIGHT='Copyright (c) 2026 keypaste'
readonly UPSTREAM='Dominik Reichl'
readonly UPSTREAM_COPYRIGHT='Copyright (c) 2003-2021 Dominik Reichl'
readonly APP='keypaste-app'
readonly APP_TEXTS=(THIRD_PARTY_NOTICES.md LICENSE PRIVACY.md)
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
readonly ROOT

die() { echo "::error::$*" >&2; exit 1; }

[ $# -ge 1 ] || die "usage: verify-publisher-metadata.sh <staged-dir> [<staged-dir>...]"

# A copyright notice reaches a binary as ASCII in the managed or ILC metadata and as UTF-16LE in a
# Windows version resource. Read both, rather than picking one and calling the other absent.
readable() { { LC_ALL=C cat "$1"; LC_ALL=C tr -d '\000' < "$1"; } | LC_ALL=C tr -c '[:print:]' '\n'; }

# Deliberately not `grep -q`: it exits at the first match, and the SIGPIPE that sends back up the
# pipeline is a failure under `pipefail`, so the answer would depend on how fast `cat` was.
holds() { readable "$1" | LC_ALL=C grep -cF -- "$2" > /dev/null; }

# Prints the app's file with one copy of each of its legal texts set aside, or fails naming the first it does not hold.
# A line end stands in for each, so nothing on either side of a text can join up.
without_app_texts() {
  local file="$1" name texts=()
  for name in "${APP_TEXTS[@]}"; do texts+=("$ROOT/$name"); done
  # shellcheck disable=SC2016 # perl reads these variables, not the shell
  perl -e '
    use strict;
    binmode STDOUT;
    my ($app, @texts) = map { local $/; open my $in, "<:raw", $_ or die "cannot read $_\n"; <$in> } @ARGV;
    for my $i (0 .. $#texts) {
      my $at = length $texts[$i] ? index $app, $texts[$i] : -1;
      die "$ARGV[0] does not carry $ARGV[$i + 1] byte for byte\n" if $at < 0;
      substr($app, $at, length $texts[$i]) = "\n";
    }
    print $app;
  ' "$file" "${texts[@]}"
}

# Every copyright-shaped string must be one this repository can account for. Comparing the set
# rather than searching for a name is what lets the check reject an identity nobody predicted -
# and what keeps the name it is removing out of the repository.
only_expected_copyrights() {
  local file="$1" read_from="${2:-$1}" line
  while IFS= read -r line; do
    case "$line" in
      "$PROJECT_COPYRIGHT"*|"$UPSTREAM_COPYRIGHT"*|'Copyright (c) .NET Foundation'*|'Copyright (c) Microsoft'*) ;;
      'Copyright (c) 2015-'[0-9][0-9][0-9][0-9]', App vNext'*) ;; # Polly.Core, retries in Keypaste.Core and Keypaste.Messages
      *) die "$file carries an unexpected copyright: $line" ;;
    esac
  done < <(readable "$read_from" | LC_ALL=C grep -oE 'Copyright \(c\) [0-9]{4}[ -][^ ].{0,48}' | sort -u)
}

windows() { case "$(uname -s)" in MINGW*|MSYS*|CYGWIN*) return 0 ;; *) return 1 ;; esac; }

# One PowerShell start per file, given no stdin and two minutes: on windows-11-arm, Windows PowerShell started once per
# property left the step running until the job's timeout. PowerShell 7 starts faster where the runner has it.
version_resources() {
  local shell=powershell
  if command -v pwsh >/dev/null 2>&1; then shell=pwsh; fi
  timeout 120 "$shell" -NoProfile -NonInteractive -Command \
    "\$ErrorActionPreference='Stop'; \$v = (Get-Item -LiteralPath '$1').VersionInfo; \$v.CompanyName; \$v.LegalCopyright; \$v.ProductName" \
    < /dev/null | tr -d '\r' || die "$shell did not read the version resource of $1 within two minutes"
}

check_windows_resource() {
  local file="$1" company="$2" copyright="$3" product="$4" actual
  windows || return 0
  command -v powershell >/dev/null 2>&1 || die "no powershell on a Windows runner; the resource would go unchecked"

  actual="$(version_resources "$file")" || exit 1
  [ "$(sed -n 1p <<<"$actual")" = "$company" ] || die "$file reports CompanyName '$(sed -n 1p <<<"$actual")', expected '$company'"
  [ "$(sed -n 2p <<<"$actual")" = "$copyright" ] || die "$file reports LegalCopyright '$(sed -n 2p <<<"$actual")', expected '$copyright'"
  [ "$(sed -n 3p <<<"$actual")" = "$product" ] || die "$file reports ProductName '$(sed -n 3p <<<"$actual")', expected '$product'"
}

# Counted rather than echoed: `die` inside $( ) would only kill the subshell, and the script
# would carry on with an empty count and a confusing arithmetic error instead of the message.
checked=0

check_metadata() {
  local file="$1" read_from="${2:-$1}"
  holds "$read_from" "$PROJECT_COPYRIGHT" || die "$file does not carry '$PROJECT_COPYRIGHT'"
  only_expected_copyrights "$file" "$read_from"
  checked=$((checked + 1))
}

# One shipped program: either a NativeAOT binary, or an apphost plus the managed assembly it loads.
check_program() {
  local dir="$1" name="$2" host="" identity

  if   [ -f "$dir/$name.exe" ]; then host="$dir/$name.exe"
  elif [ -f "$dir/$name" ];     then host="$dir/$name"
  else return 0
  fi

  # The managed assembly beside an apphost is where the identity lives; a NativeAOT binary has no
  # such sidecar and carries it itself.
  if [ -f "$dir/$name.dll" ]; then
    identity="$dir/$name.dll"
  else
    identity="$host"
  fi

  if [ "$name" = "$APP" ]; then
    without_app_texts "$identity" > "$work/app" || die "$identity does not carry its legal texts as this checkout has them"
    check_metadata "$identity" "$work/app"
  else
    check_metadata "$identity"
  fi

  case "$host" in *.exe) check_windows_resource "$host" "$PROJECT" "$PROJECT_COPYRIGHT" "$PROJECT" ;; esac
}

check_library() {
  local file="$1"
  [ -f "$file" ] || return 0
  check_metadata "$file"
  check_windows_resource "$file" "$PROJECT" "$PROJECT_COPYRIGHT" "$PROJECT"
}

check_vendored() {
  local file="$1"
  [ -f "$file" ] || return 0
  holds "$file" "$UPSTREAM_COPYRIGHT" || die "$file does not carry upstream's '$UPSTREAM_COPYRIGHT'"
  if holds "$file" "$PROJECT_COPYRIGHT"; then die "$file claims keypaste's copyright over vendored code"; fi
  only_expected_copyrights "$file"
  check_windows_resource "$file" "$UPSTREAM" "$UPSTREAM_COPYRIGHT" 'KeePassLib'
  checked=$((checked + 1))
}

check_notices() {
  local dir="$1"
  [ -s "$dir/LICENSE" ] || die "$dir ships no LICENSE"
  [ -s "$dir/THIRD_PARTY_NOTICES.md" ] || die "$dir ships no THIRD_PARTY_NOTICES.md"
  grep -qF 'KeePassLib' "$dir/THIRD_PARTY_NOTICES.md" || die "$dir's notices do not name KeePassLib"
  grep -qF "$UPSTREAM" "$dir/THIRD_PARTY_NOTICES.md" || die "$dir's notices do not name upstream's holder"
}

work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

for dir in "$@"; do
  [ -d "$dir" ] || die "not a directory: $dir"

  checked=0
  for name in keypaste "$APP"; do
    check_program "$dir" "$name"
  done
  check_library "$dir/Keypaste.Core.dll"
  check_library "$dir/Keypaste.Infrastructure.dll"
  check_library "$dir/Keypaste.Local.dll"
  check_library "$dir/Keypaste.Model.dll"
  check_library "$dir/Keypaste.Projects.dll"
  check_library "$dir/Keypaste.Access.dll"
  check_library "$dir/Keypaste.Messages.dll"
  check_vendored "$dir/KeePassLib.dll"

  # Zero would mean the staging directory moved and every assertion above was vacuously satisfied.
  [ "$checked" -gt 0 ] || die "$dir holds none of the binaries this gate exists to check"

  check_notices "$dir"
  echo "$dir: $checked binaries publish as $PROJECT, with upstream's notice intact."
done
