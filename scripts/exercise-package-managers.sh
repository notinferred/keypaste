#!/usr/bin/env bash
# Installs keypaste through Homebrew on macOS or Scoop on Windows, checks each copy and uninstalls it, from the entries
# publish-package-managers.sh renders over the files a release is about to publish, or from the public tap or bucket.
#
# For each entry, Homebrew's cask and formula or Scoop's keypaste-app and keypaste, it refuses:
#   - an install that fails, as one whose file differs from the SHA-256 its entry names does;
#   - a keypaste on PATH that reports another version than the release's;
#   - an app entry that installed no app;
#   - a copy keypaste update does not say its route installed: the app for the cask, which updates itself, homebrew for
#     the formula, scoop for both of Scoop's;
#   - an uninstall that leaves the entry's folder or its command on PATH;
#   - a removal that leaves keypaste in an AI tool, browser fill for Chrome or Firefox, or on Windows Open at login, or
#     that takes ~/.keypaste (scripts/lib/registrations.sh). Each copy sets them up as a person does first. The cask's
#     zap and Scoop's uninstall run keypaste uninstall themselves; for the formula it is run
#     before brew uninstall, which runs no script, as a plain brew uninstall --cask runs none, as both caveats say;
#   - before a release, on macOS, a keypaste uninstall a person answers in a terminal that leaves keypaste itself, Homebrew's
#     record of it or any of keypaste's own files in ~/.keypaste, or takes a file there keypaste did not write: from the
#     cask, the formula, and the same app put in Applications without Homebrew, as from the disk image;
#   - a Scoop keypaste-app whose keypaste: links and .kdbx Open with do not open its current folder's app once installed
#     and once updated, or are left after its uninstall. A forced scoop update of the same version stands in for an
#     update, running the old copy's uninstaller and the new one's post_install, and must keep the registrations too.
#
# Usage:
#   exercise-package-managers.sh local <version> <origin-dir>    release.yml's preinstall: <origin-dir>/v<version>/ holds
#                                                                the files and manifests publish uploads, read as file:///
#   exercise-package-managers.sh public <version>                install.yml: notinferred's tap or bucket, naming <version>
#   exercise-package-managers.sh --selftest                      drives the checks' refusals with a fake keypaste
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
readonly ROOT
readonly OWNER='notinferred'
# Scoop itself, cloned at this release and checked against its commit, since its installer fetches whatever master holds.
readonly SCOOP_TAG='v0.6.0'
readonly SCOOP_COMMIT='e6aa3b366bdee8ed138c1e0f7b85192ebdd35d0f'

die() { echo "::error::$*" >&2; exit 1; }
# shellcheck source=scripts/lib/registrations.sh
. "$ROOT/scripts/lib/registrations.sh"
# shellcheck source=scripts/lib/rid.sh
. "$ROOT/scripts/lib/rid.sh"
# shellcheck source=scripts/lib/installed-cpu.sh
. "$ROOT/scripts/lib/installed-cpu.sh"
usage() { die "usage: exercise-package-managers.sh local <version> <origin-dir> | public <version> | --selftest"; }

# The entries for this version, rendered by the writer that pushes them, from a folder laid out as the origin is.
render_local() {
  local url="file://$origin"
  if command -v cygpath >/dev/null 2>&1; then url="file:///$(cygpath -m "$origin")"; fi
  KEYPASTE_DL_ORIGIN="$url" bash "$ROOT/scripts/publish-package-managers.sh" render "$version" "$work/entries"
}

# check <command> <route>: the version it reports and the route keypaste update names.
check() {
  local command="$1" route="$2" reported update by
  reported="$("$command" --version | tr -d '[:space:]')"
  [ "$reported" = "$version" ] || die "$command reports $reported, expected $version"
  # The latest version comes from dl.keypaste.com; how this copy was installed does not, so only that is read.
  update="$("$command" update --json 2>/dev/null || true)"
  by="$(jq -r '.installed_by // empty' <<<"$update" 2>/dev/null || true)"
  [ "$by" = "$route" ] || die "keypaste update says ${by:-nothing} installed $command, not $route: $update"
}

# scoop_links <expected>: what keypaste: links and .kdbx Open with name in the user's classes, or absent.
scoop_links() {
  local found
  found="$(registrations_powershell "$(cat <<'POWERSHELL'
$classes = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Software\Classes')
$found = @()
foreach ($class in 'keypaste', 'keypaste.Vault') {
  $command = $classes.OpenSubKey("$class\shell\open\command")
  if ($command) { $found += "$class=$($command.GetValue(''))" }
}
$link = $classes.OpenSubKey('keypaste')
if ($link -and $null -ne $link.GetValue('URL Protocol')) { $found += 'link' }
$progids = $classes.OpenSubKey('.kdbx\OpenWithProgids')
if ($progids -and $null -ne $progids.GetValue('keypaste.Vault')) { $found += 'open-with' }
if ($found) { $found -join ' | ' } else { 'absent' }
POWERSHELL
)")"
  [ "$found" = "$1" ] || die "keypaste: links and .kdbx Open with read [$found], expected [$1]"
}

gone() {
  local path
  for path in "$@"; do
    [ ! -e "$path" ] && [ ! -L "$path" ] || die "uninstalling left $path"
  done
}

exercise_homebrew() {
  export HOMEBREW_NO_AUTO_UPDATE=1 HOMEBREW_NO_INSTALL_CLEANUP=1 HOMEBREW_NO_ANALYTICS=1 HOMEBREW_NO_ENV_HINTS=1
  local tap prefix
  prefix="$(brew --prefix)"
  if [ "$mode" = local ]; then
    render_local
    tap="keypaste-preinstall/keypaste"
    brew tap-new --no-git "$tap" >/dev/null
    mkdir -p "$(brew --repository "$tap")/Casks" "$(brew --repository "$tap")/Formula"
    cp "$work/entries/homebrew-keypaste/Casks/keypaste.rb" "$(brew --repository "$tap")/Casks/"
    cp "$work/entries/homebrew-keypaste/Formula/keypaste.rb" "$(brew --repository "$tap")/Formula/"
  else
    tap="$OWNER/keypaste"
    brew tap "$tap"
  fi
  # Homebrew 7 loads no formula or cask from a tap outside its own until the tap is trusted.
  brew trust --tap "$tap" >/dev/null
  [ "$(brew info --json=v2 --cask "$tap/keypaste" | jq -r '.casks[0].version')" = "$version" ] || die "$tap's cask does not name $version"
  [ "$(brew info --json=v2 --formula "$tap/keypaste" | jq -r '.formulae[0].versions.stable')" = "$version" ] || die "$tap's formula does not name $version"

  brew install --cask "$tap/keypaste"
  [ -x /Applications/keypaste.app/Contents/MacOS/keypaste-app ] || die "the cask installed no /Applications/keypaste.app"
  [ "$(command -v keypaste)" = "$prefix/bin/keypaste" ] || die "the cask linked no keypaste onto PATH at $prefix/bin"
  require_installed_cpu "$rid" /Applications/keypaste.app/Contents/MacOS/keypaste-app
  require_installed_cpu "$rid" "$prefix/bin/keypaste"
  check keypaste app
  register keypaste
  brew uninstall --cask --zap "$tap/keypaste"
  gone /Applications/keypaste.app "$prefix/bin/keypaste" "$prefix/Caskroom/keypaste"
  unregistered
  echo "Homebrew's cask from $tap: installed keypaste.app and the keypaste command at $version, which the app updates; its zap removed keypaste from an AI tool and the browsers, kept ~/.keypaste, and uninstalled both"

  brew install --formula "$tap/keypaste"
  require_installed_cpu "$rid" "$prefix/bin/keypaste"
  check keypaste homebrew
  register keypaste
  keypaste uninstall --yes
  brew uninstall --formula "$tap/keypaste"
  gone "$prefix/bin/keypaste" "$prefix/Cellar/keypaste" "$prefix/opt/keypaste"
  unregistered
  echo "Homebrew's formula from $tap: installed the keypaste command at $version, which brew upgrades; keypaste uninstall then brew uninstall left nothing of it but ~/.keypaste"

  # A published version may be older than the removal of keypaste itself.
  [ "$mode" = local ] || return 0

  brew install --formula "$tap/keypaste"
  register keypaste
  uninstall_whole keypaste
  gone "$prefix/bin/keypaste" "$prefix/Cellar/keypaste" "$prefix/opt/keypaste"
  unregistered
  home_removed

  brew install --cask "$tap/keypaste"
  register keypaste
  ditto /Applications/keypaste.app "$work/keypaste.app"
  uninstall_whole keypaste
  gone /Applications/keypaste.app "$prefix/bin/keypaste" "$prefix/Caskroom/keypaste"
  unregistered
  home_removed

  ditto "$work/keypaste.app" /Applications/keypaste.app
  register /Applications/keypaste.app/Contents/MacOS/keypaste
  uninstall_whole /Applications/keypaste.app/Contents/MacOS/keypaste
  gone /Applications/keypaste.app
  unregistered
  home_removed
  echo "keypaste uninstall, answered in a terminal, removed the formula, the cask and an app put in Applications by hand, each with keypaste's own files in ~/.keypaste, and kept a file there keypaste did not write"
}

exercise_scoop() {
  local home="$HOME/scoop" bucket
  if [ ! -f "$home/apps/scoop/current/bin/scoop.ps1" ]; then
    git clone --quiet --depth 1 --branch "$SCOOP_TAG" https://github.com/ScoopInstaller/Scoop "$home/apps/scoop/current"
    [ "$(git -C "$home/apps/scoop/current" rev-parse HEAD)" = "$SCOOP_COMMIT" ] || die "Scoop $SCOOP_TAG is not commit $SCOOP_COMMIT"
  fi
  export SCOOP
  SCOOP="$(cygpath -w "$home")"
  export PATH="$home/shims:$PATH"
  run_scoop() { pwsh -NoProfile -ExecutionPolicy Bypass -File "$(cygpath -w "$home/apps/scoop/current/bin/scoop.ps1")" "$@"; }

  if [ "$mode" = local ]; then
    render_local
    bucket=keypaste-preinstall
    git -C "$work/entries/scoop-keypaste" init --quiet --initial-branch main
    git -C "$work/entries/scoop-keypaste" add -A
    git -C "$work/entries/scoop-keypaste" -c user.name=keypaste -c user.email=contact@keypaste.com commit --quiet -m "keypaste $version"
    # Scoop takes a bucket only as a URL, so the local one is a file URL, as render_local's origin is.
    run_scoop bucket add "$bucket" "file:///$(cygpath -m "$work/entries/scoop-keypaste")"
  else
    bucket=keypaste
    run_scoop bucket add "$bucket" "https://github.com/$OWNER/scoop-keypaste"
  fi

  local app opens
  for app in keypaste-app keypaste; do
    [ "$(jq -r .version "$home/buckets/$bucket/bucket/$app.json")" = "$version" ] || die "$bucket's $app does not name $version"
    # --no-update-scoop keeps Scoop at the commit cloned above.
    run_scoop install "$bucket/$app" --no-update-scoop
    # Scoop puts its own shim on PATH. Read the installed files behind it.
    require_installed_cpu "$rid" "$home/apps/$app/current/keypaste.exe"
    if [ "$app" = keypaste-app ]; then require_installed_cpu "$rid" "$home/apps/$app/current/keypaste-app.exe"; fi
    check keypaste scoop
    if [ "$app" = keypaste-app ]; then register keypaste "$home/apps/$app/current/keypaste-app.exe"; else register keypaste; fi
    if [ "$app" = keypaste-app ]; then
      opens="\"$(cygpath -w "$home/apps/$app/current/keypaste-app.exe")\" \"%1\""
      scoop_links "keypaste=$opens | keypaste.Vault=$opens | link | open-with"
      # A last update this recent keeps scoop update from updating Scoop and its buckets past the pinned commit.
      run_scoop config last_update "$(date -u +%Y-%m-%dT%H:%M:%SZ)"
      run_scoop update "$app" --force
      require_installed_cpu "$rid" "$home/apps/$app/current/keypaste-app.exe"
      require_installed_cpu "$rid" "$home/apps/$app/current/keypaste.exe"
      registered
      scoop_links "keypaste=$opens | keypaste.Vault=$opens | link | open-with"
    fi
    run_scoop uninstall "$app"
    gone "$home/apps/$app" "$home/shims/keypaste.exe" "$home/shims/keypaste.shim"
    unregistered
    if [ "$app" = keypaste-app ]; then
      scoop_links absent
      echo "Scoop's $app from $bucket: installed keypaste $version, which scoop updates, with keypaste: links and .kdbx Open with, which a forced update kept with keypaste's other registrations; its uninstall removed them and keypaste from an AI tool, the browsers and Open at login, kept ~/.keypaste, and uninstalled it"
    else
      echo "Scoop's $app from $bucket: installed keypaste $version, which scoop updates; its uninstall removed keypaste from an AI tool, the browsers and Open at login, kept ~/.keypaste, and uninstalled it"
    fi
  done
}

selftest() {
  local failed=0 platform cpu other
  mkdir -p "$work/bin"
  # A keypaste that reports FAKE_VERSION and says FAKE_ROUTE installed it.
  cat > "$work/bin/keypaste" <<'FAKE'
#!/usr/bin/env bash
case "$1" in
  --version) echo "$FAKE_VERSION" ;;
  update) printf '{"installed": "%s", "installed_by": "%s"}\n' "$FAKE_VERSION" "$FAKE_ROUTE"; exit 1 ;;
esac
FAKE
  chmod +x "$work/bin/keypaste"
  expect() { # expect <accepted|refused> <what> <command...>
    local want="$1" what="$2" got=accepted
    shift 2
    # shellcheck disable=SC2329 # check and gone call this die.
    (die() { echo "$*" >&2; exit 1; }; "$@") >"$work/out" 2>&1 || got=refused
    if [ "$got" != "$want" ]; then echo "FAIL: $what $got, expected $want" >&2; cat "$work/out" >&2; failed=1
    else echo "ok: $what $got"; fi
  }
  version=9.9.9
  # shellcheck disable=SC2329 # expect runs it.
  fake() { FAKE_VERSION="$1" FAKE_ROUTE="$2" check "$work/bin/keypaste" "$3"; }
  expect accepted 'the release, installed by its route, even when dl.keypaste.com does not answer' fake 9.9.9 scoop scoop
  expect refused 'another version' fake 9.9.8 scoop scoop
  expect refused 'another route' fake 9.9.9 archive homebrew
  expect refused 'no route' fake 9.9.9 '' app
  mkdir -p "$work/left"
  ln -s "$work/nowhere" "$work/dangling"
  expect accepted 'nothing left' gone "$work/absent"
  expect refused 'a folder left' gone "$work/absent" "$work/left"
  expect refused 'a dangling link left' gone "$work/dangling"
  # shellcheck disable=SC2016 # sh expands its own variables.
  local asks='[ -t 0 ] || exit 3; printf "Remove? [y/N] "; read -r said; [ "$said" = y ]'
  expect accepted 'a question answered y in a terminal' answered sh -c "$asks"
  expect refused 'a command that asked nothing' answered true
  expect refused 'a command that failed after its answer' answered sh -c "$asks && exit 2"
  # shellcheck disable=SC2329 # expect and home_removed run these.
  left_of_home() { local home="$1"; registrations_kept() { printf '%s' "$home/kept-through-removal"; }; home_removed; }
  mkdir -p "$work/home-kept" "$work/home-left/agents"
  touch "$work/home-kept/kept-through-removal" "$work/home-left/kept-through-removal"
  expect accepted 'a home left with the one file keypaste did not write' left_of_home "$work/home-kept"
  expect accepted 'no home left' left_of_home "$work/no-home"
  expect refused 'a home with a folder of keypaste left' left_of_home "$work/home-left"
  # Only the CPU fields are read. Both PE fixtures put their signature at byte 80.
  printf 'MZ%58s\x50\0\0\0%16sPE\0\0\x64\x86' '' '' > "$work/win-x64"
  printf 'MZ%58s\x50\0\0\0%16sPE\0\0\x64\xaa' '' '' > "$work/win-arm64"
  printf '\xcf\xfa\xed\xfe\x07\0\0\x01' > "$work/osx-x64"
  printf '\xcf\xfa\xed\xfe\x0c\0\0\x01' > "$work/osx-arm64"
  printf '\x7fELF\x02\x01%12s\x3e\0' '' > "$work/linux-x64"
  printf '\x7fELF\x02\x01%12s\xb7\0' '' > "$work/linux-arm64"
  for platform in win osx linux; do
    for cpu in x64 arm64; do
      if [ "$cpu" = x64 ]; then other=arm64; else other=x64; fi
      expect accepted "$platform-$cpu on $cpu" require_installed_cpu "$platform-$cpu" "$work/$platform-$cpu"
      expect refused "$platform-$other on $cpu" require_installed_cpu "$platform-$cpu" "$work/$platform-$other"
    done
  done
  expect refused 'a shim in place of the installed executable' require_installed_cpu win-arm64 "$work/bin/keypaste"
  [ "$failed" -eq 0 ] || die "exercise-package-managers.sh does not refuse what it should"
  echo "exercise-package-managers.sh refuses another version, another route and anything an uninstall leaves"
}

command -v jq >/dev/null 2>&1 || die "no jq on this computer"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

[ $# -ge 1 ] || usage
if [ "${1:-}" = --selftest ]; then
  [ $# -eq 1 ] || usage
  selftest
  exit 0
fi
[ $# -ge 2 ] || usage
mode="$1" version="$2"
case "$mode" in
  local) [ $# -eq 3 ] || usage; origin="$(cd "$3" && pwd)"; [ -d "$origin/v$version" ] || die "no v$version in $origin" ;;
  public) [ $# -eq 2 ] || usage ;;
  *) usage ;;
esac

rid="$(host_rid)"
case "$(uname -s)" in
  Darwin) exercise_homebrew ;;
  MINGW* | MSYS* | CYGWIN*) exercise_scoop ;;
  *) die "Homebrew is exercised on macOS and Scoop on Windows; Linux installs through apt and dnf (exercise-linux-packages.sh)" ;;
esac
