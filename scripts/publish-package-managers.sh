#!/usr/bin/env bash
# Writes keypaste's Homebrew and Scoop entries for one release, from the manifests the public origin serves for it.
#
# update-feed.yml runs it once the feed has moved, forward or back to the last known good, so the package managers offer
# the release installed copies are offered (docs/RELEASE.md). A push refuses a version release-targets.json does not
# record published and advertised for both the app and the command, and a prerelease, which neither manager offers;
# a render takes a prerelease too, so a release candidate's entries are tested before it publishes.
# Each entry names a published file and its SHA-256, read from that version's release manifests at dl.keypaste.com,
# so it can name only bytes the origin serves. Withdrawing a release moves both back the same way: update-feed.yml's
# move back to the last known good runs push with that version.
#
# release.yml's preinstall job renders the same entries from a file:// origin holding the files publish is about to
# upload, and installs through them, so the entries tested before publication are the ones pushed after it.
#
#   notinferred/homebrew-keypaste   Casks/keypaste.rb (the app) and Formula/keypaste.rb (the command alone)
#   notinferred/scoop-keypaste      bucket/keypaste-app.json (the app) and bucket/keypaste.json (the command alone)
#
# The names are the ones src/Keypaste.Core/Updates/InstallRoute.cs recognizes, so a copy these install names its own
# update command.
#
# Usage:
#   publish-package-managers.sh render <version> <dir>   writes both repositories' entries under <dir>
#   publish-package-managers.sh push <version>           writes them into each repository's main and pushes
#   publish-package-managers.sh --selftest               renders from fixtures through a fake curl; no network
#
# Env:
#   GH_TOKEN                      for push: a token that can write contents to both repositories
#   KEYPASTE_DL_ORIGIN            the origin the manifests are read from and the entries download from: https, or a
#                                 file:/// folder for release.yml's preinstall (default https://dl.keypaste.com)
#   KEYPASTE_RELEASE_DEFINITION   the definition a push reads (default release-targets.json)
set -euo pipefail

readonly ORIGIN="${KEYPASTE_DL_ORIGIN:-https://dl.keypaste.com}"
case "$ORIGIN" in
  https://*) PROTOCOL='=https' ;;
  file:///*) PROTOCOL='=file' ;;
  *) echo "::error::KEYPASTE_DL_ORIGIN must be https or a file:/// folder, not $ORIGIN" >&2; exit 1 ;;
esac
readonly PROTOCOL
readonly DEFINITION="${KEYPASTE_RELEASE_DEFINITION:-release-targets.json}"
readonly OWNER='notinferred'
readonly TAP='homebrew-keypaste'
readonly BUCKET='scoop-keypaste'
readonly DESCRIPTION='Password vault that gives AI agents a secret only when you allow it'
readonly HOMEPAGE='https://keypaste.com/'
readonly LICENSE_ID='AGPL-3.0-only'
# keypaste uninstall removes only what keypaste wrote; on update Scoop runs this too, and registrations must survive it.
# shellcheck disable=SC2016
readonly SCOOP_UNINSTALLER='if ($cmd -eq '\''uninstall'\'') { & "$dir\keypaste.exe" uninstall --yes }'

die() { echo "::error::$*" >&2; exit 1; }

usage() { die "usage: $0 render <version> <dir> | push <version> | --selftest"; }

version_of() {
  [[ "$1" =~ ^[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.]+)?$ ]] || die "'$1' is not a release version"
  printf '%s\n' "$1"
}

require_advertised() {
  local component
  for component in app cli; do
    jq -e --arg v "$VERSION" --arg c "$component" \
      'any(.published[]; .version == $v and .component == $c and .advertised == true)' "$DEFINITION" >/dev/null \
      || die "$DEFINITION does not record $component $VERSION published and advertised"
  done
}

# The manifest is read whole before any entry is written, so a missing asset writes nothing.
fetch_manifest() {
  local name="$1" out="$2"
  curl -fsS --proto "$PROTOCOL" --retry 3 "$ORIGIN/v$VERSION/$name" -o "$out" \
    || die "$ORIGIN/v$VERSION/$name could not be read"
  jq -e --arg v "$VERSION" '.version == $v' "$out" >/dev/null \
    || die "$name does not record version $VERSION"
}

sha256_of() {
  local manifest="$1" asset="$2" hash
  hash="$(jq -r --arg n "$asset" '[.assets[] | select(.name == $n) | .sha256] | if length == 1 then .[0] else "" end' "$manifest")"
  [[ "$hash" =~ ^[0-9a-f]{64}$ ]] || die "$(basename "$manifest") records no single SHA-256 for $asset"
  printf '%s\n' "$hash"
}

render() {
  local dir="$1"
  fetch_manifest "keypaste-app-$VERSION-manifest.json" "$WORK/app.json"
  fetch_manifest "keypaste-$VERSION-manifest.json" "$WORK/cli.json"

  local dmg msi mac_cli linux_x64 linux_arm64 win_cli
  dmg="$(sha256_of "$WORK/app.json" "keypaste-app-$VERSION-osx-arm64.dmg")"
  msi="$(sha256_of "$WORK/app.json" "keypaste-app-$VERSION-win-x64.msi")"
  mac_cli="$(sha256_of "$WORK/cli.json" "keypaste-$VERSION-osx-arm64.tar.gz")"
  linux_x64="$(sha256_of "$WORK/cli.json" "keypaste-$VERSION-linux-x64.tar.gz")"
  linux_arm64="$(sha256_of "$WORK/cli.json" "keypaste-$VERSION-linux-arm64.tar.gz")"
  win_cli="$(sha256_of "$WORK/cli.json" "keypaste-$VERSION-win-x64.zip")"

  mkdir -p "$dir/$TAP/Casks" "$dir/$TAP/Formula" "$dir/$BUCKET/bucket"

  cat > "$dir/$TAP/Casks/keypaste.rb" <<RUBY
cask "keypaste" do
  version "$VERSION"
  sha256 "$dmg"

  url "$ORIGIN/v#{version}/keypaste-app-#{version}-osx-arm64.dmg"
  name "keypaste"
  desc "$DESCRIPTION"
  homepage "$HOMEPAGE"

  livecheck do
    url "https://dl.keypaste.com/latest.json"
    strategy :json do |json|
      json["version"]
    end
  end

  auto_updates true
  depends_on arch: :arm64

  app "keypaste.app"
  # The command the app carries, linked onto PATH as the app's own Settings link does; the app updates both.
  binary "#{appdir}/keypaste.app/Contents/MacOS/keypaste"

  uninstall quit: "com.keypaste.app"

  # keypaste uninstall removes what keypaste added outside its folder, and keeps vaults and ~/.keypaste.
  zap script: {
        executable: "#{appdir}/keypaste.app/Contents/MacOS/keypaste",
        args:       ["uninstall", "--yes"],
      },
      trash:  "~/Library/Preferences/com.keypaste.app.plist"
end
RUBY

  cat > "$dir/$TAP/Formula/keypaste.rb" <<RUBY
class Keypaste < Formula
  desc "$DESCRIPTION"
  homepage "$HOMEPAGE"
  version "$VERSION"
  license "$LICENSE_ID"

  on_macos do
    depends_on arch: :arm64
    depends_on macos: :sonoma

    url "$ORIGIN/v#{version}/keypaste-#{version}-osx-arm64.tar.gz"
    sha256 "$mac_cli"
  end

  on_linux do
    on_intel do
      url "$ORIGIN/v#{version}/keypaste-#{version}-linux-x64.tar.gz"
      sha256 "$linux_x64"
    end

    on_arm do
      url "$ORIGIN/v#{version}/keypaste-#{version}-linux-arm64.tar.gz"
      sha256 "$linux_arm64"
    end
  end

  livecheck do
    url "https://dl.keypaste.com/latest.json"
    strategy :json do |json|
      json["version"]
    end
  end

  def install
    # libargon2 must sit beside keypaste, and a library in bin would be linked onto PATH.
    libexec.install "keypaste"
    libexec.install Dir["libargon2*"]
    bin.install_symlink libexec/"keypaste"
    prefix.install "LICENSE", "THIRD_PARTY_NOTICES.md"
  end

  test do
    assert_match version.to_s, shell_output("#{bin}/keypaste --version")
  end
end
RUBY

  jq -n --arg version "$VERSION" --arg origin "$ORIGIN" --arg hash "$msi" --arg description "$DESCRIPTION" --arg homepage "$HOMEPAGE" \
    --arg license "$LICENSE_ID" --arg uninstaller "$SCOOP_UNINSTALLER" '{
      version: $version,
      description: ($description + ". The desktop app, with the keypaste command."),
      homepage: $homepage,
      license: $license,
      architecture: {"64bit": {
        url: "\($origin)/v\($version)/keypaste-app-\($version)-win-x64.msi",
        hash: $hash
      }},
      extract_dir: "LocalApp\\Programs\\keypaste",
      bin: "keypaste.exe",
      shortcuts: [["keypaste-app.exe", "keypaste"]],
      uninstaller: {script: $uninstaller},
      checkver: {url: "https://dl.keypaste.com/latest.json", jsonpath: "$.version"},
      autoupdate: {architecture: {"64bit": {
        url: "https://dl.keypaste.com/v$version/keypaste-app-$version-win-x64.msi",
        hash: {url: "$url.sha256"}
      }}}
    }' > "$dir/$BUCKET/bucket/keypaste-app.json"

  jq -n --arg version "$VERSION" --arg origin "$ORIGIN" --arg hash "$win_cli" --arg description "$DESCRIPTION" --arg homepage "$HOMEPAGE" \
    --arg license "$LICENSE_ID" --arg uninstaller "$SCOOP_UNINSTALLER" '{
      version: $version,
      description: ($description + ". The keypaste command alone, which is also the MCP bridge."),
      homepage: $homepage,
      license: $license,
      architecture: {"64bit": {
        url: "\($origin)/v\($version)/keypaste-\($version)-win-x64.zip",
        hash: $hash
      }},
      bin: "keypaste.exe",
      uninstaller: {script: $uninstaller},
      checkver: {url: "https://dl.keypaste.com/latest.json", jsonpath: "$.version"},
      autoupdate: {architecture: {"64bit": {
        url: "https://dl.keypaste.com/v$version/keypaste-$version-win-x64.zip",
        hash: {url: "$url.sha256"}
      }}}
    }' > "$dir/$BUCKET/bucket/keypaste.json"

  echo "rendered keypaste $VERSION into $dir/$TAP and $dir/$BUCKET"
}

push() {
  case "$VERSION" in *-*) die "$VERSION is a prerelease, which Homebrew and Scoop never offer" ;; esac
  [ -n "${GH_TOKEN:-}" ] || die "GH_TOKEN is not set, so nothing can be pushed"
  require_advertised
  local repo auth
  # Sent as a header, as actions/checkout does, so the token is never written into a remote URL or .git/config.
  auth="AUTHORIZATION: basic $(printf 'x-access-token:%s' "$GH_TOKEN" | base64 | tr -d '\n')"

  for repo in "$TAP" "$BUCKET"; do
    git -c http.extraheader="$auth" clone --quiet --depth 1 --branch main "https://github.com/$OWNER/$repo.git" "$WORK/$repo"
  done

  render "$WORK"

  for repo in "$TAP" "$BUCKET"; do
    if [ -z "$(git -C "$WORK/$repo" status --porcelain)" ]; then
      echo "$OWNER/$repo already offers keypaste $VERSION"
      continue
    fi
    git -C "$WORK/$repo" add -A
    git -C "$WORK/$repo" -c user.name=keypaste -c user.email=contact@keypaste.com \
      commit --quiet --signoff -m "keypaste $VERSION"
    git -C "$WORK/$repo" -c http.extraheader="$auth" push --quiet origin HEAD:main
    echo "$OWNER/$repo now offers keypaste $VERSION"
  done
}

# Renders a release from fixture manifests through a curl that reads them from a folder, and checks each refusal.
selftest() {
  local self="$0" fixtures="$WORK/origin" failed=0 entry file asset sha
  mkdir -p "$fixtures/v9.9.9" "$WORK/bin"
  digest() { printf '%064d' "$1"; }
  jq -n --arg v 9.9.9 --arg dmg "$(digest 1)" --arg msi "$(digest 2)" '{version: $v, assets: [
    {name: "keypaste-app-\($v)-osx-arm64.dmg", sha256: $dmg}, {name: "keypaste-app-\($v)-win-x64.msi", sha256: $msi}]}' \
    > "$fixtures/v9.9.9/keypaste-app-9.9.9-manifest.json"
  jq -n --arg v 9.9.9 --arg mac "$(digest 3)" --arg x64 "$(digest 4)" --arg arm "$(digest 5)" --arg win "$(digest 6)" '{version: $v, assets: [
    {name: "keypaste-\($v)-osx-arm64.tar.gz", sha256: $mac}, {name: "keypaste-\($v)-linux-x64.tar.gz", sha256: $x64},
    {name: "keypaste-\($v)-linux-arm64.tar.gz", sha256: $arm}, {name: "keypaste-\($v)-win-x64.zip", sha256: $win}]}' \
    > "$fixtures/v9.9.9/keypaste-9.9.9-manifest.json"
  cat > "$WORK/bin/curl" <<'CURL'
#!/usr/bin/env bash
out='' url=''
while [ $# -gt 0 ]; do case "$1" in -o) out="$2"; shift 2 ;; --proto | --retry) shift 2 ;; -*) shift ;; *) url="$1"; shift ;; esac; done
cp "$FIXTURES/${url#"$KEYPASTE_DL_ORIGIN"/}" "$out" 2>/dev/null
CURL
  chmod +x "$WORK/bin/curl"
  run() { # run <origin> <command> <version> [dir]
    PATH="$WORK/bin:$PATH" FIXTURES="$fixtures" KEYPASTE_DL_ORIGIN="$1" GH_TOKEN='' bash "$self" "${@:2}" >"$WORK/out" 2>&1
  }
  expect() { # expect <accepted|refused> <what> <origin> <command> <version> [dir]
    local want="$1" what="$2" got=accepted
    run "${@:3}" || got=refused
    if [ "$got" != "$want" ]; then echo "FAIL: $what $got, expected $want" >&2; cat "$WORK/out" >&2; failed=1
    else echo "ok: $what $got"; fi
  }
  has() { # has <file> <text>
    grep -qF -- "$2" "$1" || { echo "FAIL: $(basename "$1") lacks: $2" >&2; failed=1; }
  }

  expect accepted 'a release from https' https://dl.example.test render 9.9.9 "$WORK/good"
  cask="$WORK/good/$TAP/Casks/keypaste.rb" formula="$WORK/good/$TAP/Formula/keypaste.rb"
  has "$cask" 'url "https://dl.example.test/v#{version}/keypaste-app-#{version}-osx-arm64.dmg"'
  has "$cask" "sha256 \"$(digest 1)\""
  has "$cask" 'binary "#{appdir}/keypaste.app/Contents/MacOS/keypaste"'
  for n in 3 4 5; do has "$formula" "sha256 \"$(digest "$n")\""; done
  has "$formula" 'url "https://dl.example.test/v#{version}/keypaste-#{version}-linux-arm64.tar.gz"'
  for entry in "keypaste-app.json keypaste-app-9.9.9-win-x64.msi $(digest 2)" "keypaste.json keypaste-9.9.9-win-x64.zip $(digest 6)"; do
    read -r file asset sha <<<"$entry"
    jq -e --arg url "https://dl.example.test/v9.9.9/$asset" --arg hash "$sha" '.architecture."64bit" == {url: $url, hash: $hash}' \
      "$WORK/good/$BUCKET/bucket/$file" >/dev/null || { echo "FAIL: $file does not name $asset at its hash" >&2; failed=1; }
  done
  if command -v ruby >/dev/null 2>&1; then
    if ! ruby -c "$cask" >/dev/null || ! ruby -c "$formula" >/dev/null; then echo "FAIL: the cask or formula is not Ruby" >&2; failed=1; fi
  fi
  expect accepted 'a release from a file:/// folder' "file://$fixtures" render 9.9.9 "$WORK/folder"
  expect refused 'an origin over http' http://dl.example.test render 9.9.9 "$WORK/plain"
  expect refused 'a version that is not one' https://dl.example.test render 9.9.9_1 "$WORK/malformed"
  expect refused 'a version with no manifests' https://dl.example.test render 9.9.8 "$WORK/missing"
  expect refused 'a push of a prerelease' https://dl.example.test push 9.9.9-rc.1
  grep -q 'prerelease' "$WORK/out" || { echo "FAIL: a prerelease's push was refused for another reason" >&2; failed=1; }
  jq '.assets |= map(select(.name | endswith(".msi") | not))' "$fixtures/v9.9.9/keypaste-app-9.9.9-manifest.json" > "$WORK/app.json"
  mv "$WORK/app.json" "$fixtures/v9.9.9/keypaste-app-9.9.9-manifest.json"
  expect refused 'a manifest without the MSI' https://dl.example.test render 9.9.9 "$WORK/partial"
  [ ! -e "$WORK/partial" ] || { echo "FAIL: a refused render wrote entries" >&2; failed=1; }

  [ "$failed" -eq 0 ] || die "publish-package-managers.sh does not render or refuse as it should"
  echo "publish-package-managers.sh renders each entry from the manifests' hashes at its origin and refuses what it should"
}

WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT

case "${1:-}" in
  --selftest) [ $# -eq 1 ] || usage; selftest ;;
  render) [ $# -eq 3 ] || usage; VERSION="$(version_of "$2")"; render "$3" ;;
  push) [ $# -eq 2 ] || usage; VERSION="$(version_of "$2")"; push ;;
  *) usage ;;
esac
