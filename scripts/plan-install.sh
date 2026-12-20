#!/usr/bin/env bash
# Selects native install jobs from the files a published version actually carries.
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
definition="${KEYPASTE_RELEASE_DEFINITION:-$root/release-targets.json}"
die() { echo "::error::$*" >&2; exit 1; }

plan() {
  local version="$1" withdrawn=false
  if jq -e -f "$root/scripts/lib/all-withdrawn.jq" "$definition" >/dev/null; then withdrawn=true; fi
  if [ -z "$version" ]; then
    if [ "$withdrawn" = true ]; then
      echo "::notice::Every version is withdrawn. There are no published install instructions to run." >&2
      printf 'installs=[]\nroutes=[]\n'
      return
    fi
    version="$(jq -r -f "$root/scripts/lib/advertised-release.jq" "$definition" | jq -r '.version // empty' | tr -d '\r')"
    [ -n "$version" ] || die "no release is advertised and not every release is withdrawn"
  fi

  # A candidate has published records before its targets are advertised. Old versions have fewer files.
  # shellcheck disable=SC2016 # jq reads its own variables.
  jq -L "$root/scripts/lib" -er --arg v "$version" --argjson withdrawn "$withdrawn" '
    include "release-targets";
    # Keep the runner paired with the check it can perform. Linux x64 installs above its build floor.
    def native_install:
      {"linux-x64": ["linux", "ubuntu-24.04"], "linux-arm64": ["linux-arm64", "ubuntu-22.04-arm"],
       "linux-musl-x64": ["linux-musl-x64", "ubuntu-24.04"],
       "osx-arm64": ["macos", "macos-15"], "osx-x64": ["macos-intel", "macos-15-intel"],
       "win-x64": ["windows", "windows-2025"], "win-arm64": ["windows-arm64", "windows-11-arm"]}[.rid]
       == [.install_check, .install_runner];
    [.published[] | select(.component == "cli" and .version == $v)] as $cli
    | if ($cli | length) != 1 then error("\($v) needs one published CLI record")
      elif $withdrawn and $cli[0].tag != "v\($v)" then error("\($v) has no matching tag to read the install page from")
      else . end
    | [release_component("cli"; $v).targets[]
       | if (native_install | not)
         then error("cli/\(.rid) needs install_check and install_runner for a native install")
         else {rid, os: .install_runner, target: .install_check} end] as $installs
    | if any($installs[]; .rid == "linux-musl-x64") and
         ($cli[0].provenance != true or (any($installs[]; .target == "linux") | not))
      then error("Alpine needs the Linux provenance check") else . end
    | (if any(.published[]; .component == "app" and .version == $v)
       then release_component("app"; $v).targets else [] end) as $app
    | any($app[].packages[]; .kind == "repository") as $repository
    | [$app[]
       | [.packages[].kind] as $kinds
       | (if ($kinds | index("dmg")) then "Homebrew"
          elif ($kinds | index("msi")) then "Scoop"
          elif $repository and ($kinds | index("deb") and index("rpm")) then "apt and dnf"
          elif ($kinds | index("deb") or index("rpm")) then error("incomplete apt and dnf route for \(.rid)")
          else empty end) as $route
       | .rid as $rid
       | if $route != "apt and dnf" and (any($installs[]; .rid == $rid) | not)
         then error("\($route) needs both app and CLI for \($rid)") else . end
       | {rid, os: .runner, route: $route}] as $routes
    | "version=\($v)", "attested=\($cli[0].provenance == true)",
      "tag=\(if $withdrawn then $cli[0].tag else "" end)",
      "installs=\($installs | tojson)", "routes=\($routes | tojson)"
  ' "$definition" | tr -d '\r'
}

selftest() (
  work="$(mktemp -d)"
  trap 'rm -rf "$work"' EXIT
  definition="$work/releases.json"
  # Keep the advertised version fixed even after a newer release ships.
  jq '
    .published = [.published[] | select(.version == "0.2.0" or .version == "1.0.0" or .version == "1.0.2")
                  | .advertised = (.version == "1.0.2")] + [
      {component:"cli", version:"9.9.9", advertised:false, provenance:true, rids:[.components.cli.targets[].rid]},
      {component:"cli", version:"9.9.9-rc.1", advertised:false, provenance:true,
       rids:[.components.cli.targets[].rid | select(. != "linux-musl-x64")]},
      {component:"app", version:"9.9.9-rc.1", advertised:false, provenance:true, rids:[.components.app.targets[].rid],
       package_kinds: ([.components.app.targets[] | {key:.rid, value:[.packages[].kind]}] | from_entries)}
    ]
  ' "$root/release-targets.json" > "$definition"

  check_rows() {
    local output
    output="$(plan "$1")"
    echo "$output" | sed -n "s/^$2=//p" | jq -e "$3" >/dev/null || die "wrong $2 for $1: $output"
  }
  check_rows 0.2.0 routes 'length == 0'
  check_rows 1.0.0 routes 'map(.route) | sort == ["Homebrew","Scoop"]'
  check_rows '' installs 'map(.rid) | sort == ["linux-arm64","linux-x64","osx-arm64","win-x64"]'
  check_rows '' routes 'map(.rid) | sort == ["linux-x64","osx-arm64","win-x64"]'
  check_rows 9.9.9-rc.1 installs 'map(.rid) | sort == ["linux-arm64","linux-x64","osx-arm64","osx-x64","win-arm64","win-x64"]'
  check_rows 9.9.9 installs '
    length == 7 and any(.[]; . == {rid:"linux-musl-x64", os:"ubuntu-24.04", target:"linux-musl-x64"})'
  check_rows 9.9.9-rc.1 routes '
    map([.rid,.os,.route]) | sort == [
      ["linux-arm64","ubuntu-24.04-arm","apt and dnf"], ["linux-x64","ubuntu-24.04","apt and dnf"],
      ["osx-arm64","macos-15","Homebrew"], ["osx-x64","macos-15-intel","Homebrew"],
      ["win-arm64","windows-11-arm","Scoop"], ["win-x64","windows-2025","Scoop"]
    ]'

  refuse() {
    jq "$1" "$definition" > "$work/bad.json"
    if definition="$work/bad.json" plan "${3:-9.9.9-rc.1}" > "$work/output" 2>&1; then die "accepted $1"; fi
    grep -qF "$2" "$work/output" || die "unexpected refusal of $1: $(cat "$work/output")"
  }
  refuse '.published |= map(select(.version != "9.9.9-rc.1"))' 'needs one published CLI record'
  refuse '(.components.cli.targets[] | select(.rid == "win-arm64")).install_runner = "windows-2025"' 'needs install_check and install_runner'
  refuse '(.components.cli.targets[] | select(.rid == "osx-x64")).install_check = "macos"' 'needs install_check and install_runner'
  refuse '(.components.cli.targets[] | select(.rid == "linux-musl-x64")).install_runner = "ubuntu-24.04-arm"' 'needs install_check and install_runner' 9.9.9
  refuse '.published[-3].provenance = false' 'Alpine needs the Linux provenance check' 9.9.9
  refuse '.published[-3].rids -= ["linux-x64"]' 'Alpine needs the Linux provenance check' 9.9.9
  refuse '.published[-1].package_kinds["linux-arm64"] = ["appimage","rpm"]' 'incomplete apt and dnf route'
  refuse '.published[-2].rids -= ["win-arm64"]' 'Scoop needs both app and CLI'

  jq '.published[] |= (.advertised = false | .known_defects = [{phrase:"withdrawn"}])' "$definition" > "$work/withdrawn.json"
  definition="$work/withdrawn.json"
  check_rows '' installs 'length == 0'
  [ "$(plan 1.0.2 | sed -n 's/^tag=//p')" = v1.0.2 ] || die "the withdrawn release lost its install page"
  echo "Install jobs match the published archives and package managers before and after promotion or withdrawal."
)

case "${1:-}" in
  --selftest) selftest ;;
  --version) [ "$#" -eq 2 ] || die 'use --version "" for the advertised release'; plan "$2" ;;
  *) die 'usage: plan-install.sh --version <version> | --selftest' ;;
esac
