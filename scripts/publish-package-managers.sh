#!/usr/bin/env bash
# Writes keypaste's Homebrew and Scoop entries for one release, from the manifests the public origin serves for it.
#
# update-feed.yml runs it once the feed has moved, forward or back to the last known good, so the package managers offer
# the release installed copies are offered (docs/RELEASE.md). A push refuses a version release-targets.json does not
# record published and advertised for both the app and the command, and a prerelease, which neither manager offers.
# Each entry names a published file and its SHA-256, read from that version's release manifests at dl.keypaste.com,
# so it can name only bytes the origin serves.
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
#
# Env:
#   GH_TOKEN                      for push: a token that can write contents to both repositories
#   KEYPASTE_DL_ORIGIN            the origin the manifests are read from (default https://dl.keypaste.com)
#   KEYPASTE_RELEASE_DEFINITION   the definition a push reads (default release-targets.json)
set -euo pipefail

readonly ORIGIN="${KEYPASTE_DL_ORIGIN:-https://dl.keypaste.com}"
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

usage() { die "usage: $0 render <version> <dir> | push <version>"; }

version_of() {
  case "$1" in
    *-*|*+*) die "$1 is a prerelease, which Homebrew and Scoop never offer" ;;
  esac
  [[ "$1" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || die "'$1' is not a release version"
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
  curl -fsS --proto '=https' --retry 3 "$ORIGIN/v$VERSION/$name" -o "$out" \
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

  url "https://dl.keypaste.com/v#{version}/keypaste-app-#{version}-osx-arm64.dmg"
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

    url "https://dl.keypaste.com/v#{version}/keypaste-#{version}-osx-arm64.tar.gz"
    sha256 "$mac_cli"
  end

  on_linux do
    on_intel do
      url "https://dl.keypaste.com/v#{version}/keypaste-#{version}-linux-x64.tar.gz"
      sha256 "$linux_x64"
    end

    on_arm do
      url "https://dl.keypaste.com/v#{version}/keypaste-#{version}-linux-arm64.tar.gz"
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

  jq -n --arg version "$VERSION" --arg hash "$msi" --arg description "$DESCRIPTION" --arg homepage "$HOMEPAGE" \
    --arg license "$LICENSE_ID" --arg uninstaller "$SCOOP_UNINSTALLER" '{
      version: $version,
      description: ($description + ". The desktop app, with the keypaste command."),
      homepage: $homepage,
      license: $license,
      architecture: {"64bit": {
        url: "https://dl.keypaste.com/v\($version)/keypaste-app-\($version)-win-x64.msi",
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

  jq -n --arg version "$VERSION" --arg hash "$win_cli" --arg description "$DESCRIPTION" --arg homepage "$HOMEPAGE" \
    --arg license "$LICENSE_ID" --arg uninstaller "$SCOOP_UNINSTALLER" '{
      version: $version,
      description: ($description + ". The keypaste command alone, which is also the MCP bridge."),
      homepage: $homepage,
      license: $license,
      architecture: {"64bit": {
        url: "https://dl.keypaste.com/v\($version)/keypaste-\($version)-win-x64.zip",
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

WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT

case "${1:-}" in
  render) [ $# -eq 3 ] || usage; VERSION="$(version_of "$2")"; render "$3" ;;
  push) [ $# -eq 2 ] || usage; VERSION="$(version_of "$2")"; push ;;
  *) usage ;;
esac
