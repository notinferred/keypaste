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
# The names are the ones src/Keypaste.Core/Install/InstallRoute.cs recognizes, so a copy these install names its own
# update command.
#
# winget renders winget's manifests for the signed MSI, from the same release manifest, into the folder a pull request to
# microsoft/winget-pkgs adds, and refuses a prerelease. Nothing here submits them: that pull request is opened by hand
# (docs/RELEASE.md).
#
#   microsoft/winget-pkgs           manifests/k/keypaste/keypaste/<version>/, keypaste.keypaste's three manifests
#
# Usage:
#   publish-package-managers.sh render <version> <dir>   writes both repositories' entries under <dir>
#   publish-package-managers.sh push <version>           writes them into each repository's main and pushes
#   publish-package-managers.sh winget <version> <dir>   writes winget's manifests under <dir>; never submits them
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
readonly WINGET_ID='keypaste.keypaste'
readonly WINGET_MANIFEST_VERSION='1.28.0'
# The MSI's Apps-list entry, the same in every version (packaging/windows/Package.wxs), which winget matches the
# installed app to its package by; the ProductCode changes with each build, so the UpgradeCode stands for it.
readonly MSI_DISPLAY_NAME='keypaste'
readonly MSI_PUBLISHER='keypaste'
readonly MSI_UPGRADE_CODE='{6F1D9A4E-2B7C-4C55-9D7E-1A3B5C7D9E01}'
# winget-cli's MIT-licensed schemas for that manifest version, vendored in scripts/fixtures/winget-schemas from its
# schemas/JSON/manifests/v1.28.0 at commit dafe5e7795c6b36e2a8cea86aa9fddec898df795, by SHA-256, so the selftest is offline.
readonly WINGET_SCHEMA_PINS='version 5c9fa37ebe70dd410114157d31e4d9e84451b2bb8890e1c4345b4c690406ee1a
installer 2caa4cd3a630c284b5ef750522e2e5861f751f376180b89cd29873eb30504ef4
defaultLocale 734c069c82470e3436d274fb381bfbe03e22f8fbfae2d2dd50df7dc055a3e061'
# keypaste uninstall removes only what keypaste wrote; on update Scoop runs this too, and registrations must survive it.
# Scoop reports a script's failure only if the script stops it, so a removal that did not finish keeps keypaste
# installed, with its command, for the person to finish and run scoop uninstall again, as a failing uninstaller does. Its
# exit 9 leaves only AI tools keypaste can't be taken out of, each named with its settings file, which hold nothing back.
# shellcheck disable=SC2016
readonly SCOOP_UNINSTALLER='if ($cmd -eq '\''uninstall'\'') { & "$dir\keypaste.exe" uninstall --yes; if ($LASTEXITCODE -and $LASTEXITCODE -ne 9) { abort '\''Scoop kept keypaste installed, since keypaste uninstall did not finish.'\'' $LASTEXITCODE } }'
# The app's keypaste: links and .kdbx Open with, as the MSI writes them (packaging/windows/Package.wxs). post_install
# runs on install and update once Scoop has linked current, which its $dir then is, so the keys follow each update.
# The .NET calls open a key that exists rather than replace it, so other programs' Open with entries stay.
SCOOP_APP_REGISTRATIONS="$(cat <<'POWERSHELL'
$classes = [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey('Software\Classes')
$program = "$dir\keypaste-app.exe"
foreach ($class in 'keypaste', 'keypaste.Vault') {
  $classes.CreateSubKey("$class\DefaultIcon").SetValue('', "$program,0")
  $classes.CreateSubKey("$class\shell\open\command").SetValue('', "`"$program`" `"%1`"")
}
$classes.CreateSubKey('keypaste').SetValue('', 'URL:keypaste link')
$classes.CreateSubKey('keypaste').SetValue('URL Protocol', '')
$classes.CreateSubKey('keypaste.Vault').SetValue('', 'KeePass vault')
$classes.CreateSubKey('.kdbx\OpenWithProgids').SetValue('keypaste.Vault', '')
POWERSHELL
)"
readonly SCOOP_APP_REGISTRATIONS
# Scoop stops an uninstall while a program in the app's folder runs, and its pre_uninstall runs before that check, so the
# app's asks a keypaste running from this app's folder, the parent of $dir, to quit as the MSI does (Package.wxs'
# CloseKeypaste): the end-session message to its windows, which it answers by locking its vaults and quitting in order,
# until one window refuses, which is keypaste quitting. It is never killed; one still running after 15 seconds is left
# to Scoop's own check, which names it. scoop update makes that check before any script, so there it still asks first.
SCOOP_APP_CLOSE="$(cat <<'POWERSHELL'
$ours = (Split-Path $dir) + ''
$running = @(Get-Process keypaste-app -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith($ours, [StringComparison]::OrdinalIgnoreCase) })
if ($running) {
  Add-Type -Namespace Keypaste -Name EndSession -MemberDefinition @'
public delegate bool WindowVisitor(IntPtr window, IntPtr state);
[DllImport("user32.dll")] static extern bool EnumWindows(WindowVisitor visit, IntPtr state);
[DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
[DllImport("user32.dll")] static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);
public static void AskToQuit(int process) {
  bool refused = false;
  EnumWindows(delegate (IntPtr window, IntPtr state) {
    uint owner;
    GetWindowThreadProcessId(window, out owner);
    if (owner != process) { return true; }
    IntPtr answer;
    // WM_QUERYENDSESSION with ENDSESSION_CLOSEAPP, as Restart Manager sends; SMTO_ABORTIFHUNG.
    refused = SendMessageTimeout(window, 0x0011, IntPtr.Zero, new IntPtr(1), 0x0002, 15000, out answer) != IntPtr.Zero && answer == IntPtr.Zero;
    return !refused;
  }, IntPtr.Zero);
}
'@
  foreach ($process in $running) { [Keypaste.EndSession]::AskToQuit($process.Id) }
  foreach ($process in $running) { [void]$process.WaitForExit(15000) }
}
POWERSHELL
)"
readonly SCOOP_APP_CLOSE
# They go on uninstall alone, after SCOOP_UNINSTALLER, which stops Scoop if keypaste uninstall fails. A class goes only
# while it opens a program in this app's folder, the parent of uninstall's versioned $dir, so the MSI's or another's stays.
SCOOP_APP_UNREGISTRATIONS="$(cat <<'POWERSHELL'
if ($cmd -eq 'uninstall') {
  $classes = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Software\Classes', $true)
  $ours = '"' + (Split-Path $dir) + '\'
  foreach ($class in 'keypaste', 'keypaste.Vault') {
    $command = $classes.OpenSubKey("$class\shell\open\command")
    if (-not $command) { continue }
    $opens = [string]$command.GetValue('')
    $command.Close()
    if (-not $opens.StartsWith($ours, [StringComparison]::OrdinalIgnoreCase)) { continue }
    $classes.DeleteSubKeyTree($class, $false)
    if ($class -eq 'keypaste.Vault') {
      $progids = $classes.OpenSubKey('.kdbx\OpenWithProgids', $true)
      if ($progids) { $progids.DeleteValue('keypaste.Vault', $false) }
    }
  }
}
POWERSHELL
)"
readonly SCOOP_APP_UNREGISTRATIONS

die() { echo "::error::$*" >&2; exit 1; }

usage() { die "usage: $0 render <version> <dir> | push <version> | winget <version> <dir> | --selftest"; }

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

# A file a release may not carry, such as a CPU's package added after it: its SHA-256, or nothing when it is absent.
sha256_if_published() {
  if jq -e --arg n "$2" 'any(.assets[]; .name == $n)' "$1" >/dev/null; then sha256_of "$1" "$2"; fi
}

render() {
  local dir="$1"
  fetch_manifest "keypaste-app-$VERSION-manifest.json" "$WORK/app.json"
  fetch_manifest "keypaste-$VERSION-manifest.json" "$WORK/cli.json"

  local dmg dmg_intel msi msi_arm mac_cli mac_cli_intel linux_x64 linux_arm64 win_cli win_cli_arm
  dmg="$(sha256_of "$WORK/app.json" "keypaste-app-$VERSION-osx-arm64.dmg")"
  dmg_intel="$(sha256_if_published "$WORK/app.json" "keypaste-app-$VERSION-osx-x64.dmg")"
  msi="$(sha256_of "$WORK/app.json" "keypaste-app-$VERSION-win-x64.msi")"
  msi_arm="$(sha256_if_published "$WORK/app.json" "keypaste-app-$VERSION-win-arm64.msi")"
  mac_cli="$(sha256_of "$WORK/cli.json" "keypaste-$VERSION-osx-arm64.tar.gz")"
  mac_cli_intel="$(sha256_if_published "$WORK/cli.json" "keypaste-$VERSION-osx-x64.tar.gz")"
  linux_x64="$(sha256_of "$WORK/cli.json" "keypaste-$VERSION-linux-x64.tar.gz")"
  linux_arm64="$(sha256_of "$WORK/cli.json" "keypaste-$VERSION-linux-arm64.tar.gz")"
  win_cli="$(sha256_of "$WORK/cli.json" "keypaste-$VERSION-win-x64.zip")"
  win_cli_arm="$(sha256_if_published "$WORK/cli.json" "keypaste-$VERSION-win-arm64.zip")"

  mkdir -p "$dir/$TAP/Casks" "$dir/$TAP/Formula" "$dir/$BUCKET/bucket"

  # A release before Intel Macs had their own DMG offers Apple silicon's alone.
  local cask_package cask_arch mac_requirements
  if [ -n "$dmg_intel" ]; then
    cask_package="$(cat <<RUBY
  arch arm: "arm64", intel: "x64"

  version "$VERSION"
  sha256 arm:   "$dmg",
         intel: "$dmg_intel"

  url "$ORIGIN/v#{version}/keypaste-app-#{version}-osx-#{arch}.dmg"
RUBY
)"
    cask_arch=''
  else
    cask_package="$(cat <<RUBY
  version "$VERSION"
  sha256 "$dmg"

  url "$ORIGIN/v#{version}/keypaste-app-#{version}-osx-arm64.dmg"
RUBY
)"
    cask_arch=$'\n  depends_on arch: :arm64'
  fi
  if [ -n "$mac_cli_intel" ]; then
    mac_requirements="$(cat <<RUBY
depends_on macos: :sequoia

    on_intel do
      url "$ORIGIN/v#{version}/keypaste-#{version}-osx-x64.tar.gz"
      sha256 "$mac_cli_intel"
    end
RUBY
)"
  else
    mac_requirements=$'depends_on arch: :arm64\n    depends_on macos: :sequoia'
  fi

  cat > "$dir/$TAP/Casks/keypaste.rb" <<RUBY
cask "keypaste" do
$cask_package
  name "keypaste"
  desc "$DESCRIPTION"
  homepage "$HOMEPAGE"

  livecheck do
    url "https://dl.keypaste.com/latest.json"
    strategy :json do |json|
      json["version"]
    end
  end

  auto_updates true$cask_arch
  depends_on macos: :sequoia

  app "keypaste.app"
  # The command the app carries, linked onto PATH as the app's own Settings link does; the app updates both.
  binary "#{appdir}/keypaste.app/Contents/MacOS/keypaste"

  uninstall quit: "com.keypaste.app"

  # keypaste uninstall removes what keypaste added outside its folder, and keeps vaults and ~/.keypaste. Homebrew runs
  # uninstall's script on every upgrade and reinstall too, so it runs only under zap, after uninstall's quit has let
  # go of the app, which keypaste uninstall refuses to remove beneath.
  # Its exit 9 leaves only AI tools it has named for the person, so zap goes on; any other failure still stops it.
  # Homebrew before 463e924193 (2026-10-08) moves the app back to its staged path before zap, so either path is tried.
  zap script: {
        executable: "/bin/sh",
        args:       ["-c", 'for k; do [ -x "\$k" ] || continue; "\$k" uninstall --yes || [ \$? = 9 ]; exit; done', "sh",
                     "#{appdir}/keypaste.app/Contents/MacOS/keypaste",
                     "#{staged_path}/keypaste.app/Contents/MacOS/keypaste"],
      },
      trash:  "~/Library/Preferences/com.keypaste.app.plist"

  caveats <<~EOS
    To remove all of keypaste, use Help › Uninstall keypaste… in the app, or run \`keypaste uninstall\`:
    it takes keypaste out of your AI tools and your browsers and runs this cask's uninstall itself.
    \`brew uninstall --cask keypaste\` alone leaves those. Your vaults stay.
  EOS
end
RUBY

  cat > "$dir/$TAP/Formula/keypaste.rb" <<RUBY
class Keypaste < Formula
  desc "$DESCRIPTION"
  homepage "$HOMEPAGE"
  # Apple silicon's archive is the formula's own url, since an on_macos block may hold none; on_intel and on_linux
  # name the others. It names the version itself, as Ruby reads #{version} here before the version line sets it.
  url "$ORIGIN/v$VERSION/keypaste-$VERSION-osx-arm64.tar.gz"
  version "$VERSION"
  sha256 "$mac_cli"
  license "$LICENSE_ID"

  livecheck do
    url "https://dl.keypaste.com/latest.json"
    strategy :json do |json|
      json["version"]
    end
  end

  on_macos do
    $mac_requirements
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

  def install
    # libargon2 must sit beside keypaste, and a library in bin would be linked onto PATH.
    libexec.install "keypaste"
    libexec.install Dir["libargon2*"]
    bin.install_symlink libexec/"keypaste"
    prefix.install "LICENSE", "THIRD_PARTY_NOTICES.md"
  end

  def caveats
    <<~EOS
      To remove all of keypaste, run \`keypaste uninstall\`: it takes keypaste out of your AI tools
      and your browsers and runs this formula's uninstall itself. \`brew uninstall keypaste\` alone
      leaves those. Your vaults stay.
    EOS
  end

  test do
    assert_match version.to_s, shell_output("#{bin}/keypaste --version")
  end
end
RUBY

  # Scoop's architecture names, each with its file; arm64 only where the release publishes Windows on Arm's.
  jq -n --arg version "$VERSION" --arg origin "$ORIGIN" --arg hash "$msi" --arg arm "$msi_arm" --arg description "$DESCRIPTION" --arg homepage "$HOMEPAGE" \
    --arg license "$LICENSE_ID" --arg uninstaller "$SCOOP_UNINSTALLER" --arg registrations "$SCOOP_APP_REGISTRATIONS" \
    --arg unregistrations "$SCOOP_APP_UNREGISTRATIONS" --arg close "$SCOOP_APP_CLOSE" '{
      version: $version,
      description: ($description + ". The desktop app, with the keypaste command."),
      homepage: $homepage,
      license: $license,
      architecture: ({"64bit": {
        url: "\($origin)/v\($version)/keypaste-app-\($version)-win-x64.msi",
        hash: $hash
      }} + if $arm == "" then {} else {arm64: {
        url: "\($origin)/v\($version)/keypaste-app-\($version)-win-arm64.msi",
        hash: $arm
      }} end),
      extract_dir: "LocalApp\\Programs\\keypaste",
      bin: "keypaste.exe",
      shortcuts: [["keypaste-app.exe", "keypaste"]],
      post_install: ($registrations | split("\n")),
      pre_uninstall: ($close | split("\n")),
      uninstaller: {script: ([$uninstaller] + ($unregistrations | split("\n")))},
      checkver: {url: "https://dl.keypaste.com/latest.json", jsonpath: "$.version"},
      autoupdate: {architecture: ({"64bit": {
        url: "https://dl.keypaste.com/v$version/keypaste-app-$version-win-x64.msi",
        hash: {url: "$url.sha256"}
      }} + if $arm == "" then {} else {arm64: {
        url: "https://dl.keypaste.com/v$version/keypaste-app-$version-win-arm64.msi",
        hash: {url: "$url.sha256"}
      }} end)}
    }' > "$dir/$BUCKET/bucket/keypaste-app.json"

  jq -n --arg version "$VERSION" --arg origin "$ORIGIN" --arg hash "$win_cli" --arg arm "$win_cli_arm" --arg description "$DESCRIPTION" --arg homepage "$HOMEPAGE" \
    --arg license "$LICENSE_ID" --arg uninstaller "$SCOOP_UNINSTALLER" '{
      version: $version,
      description: ($description + ". The keypaste command alone, which is also the MCP bridge."),
      homepage: $homepage,
      license: $license,
      architecture: ({"64bit": {
        url: "\($origin)/v\($version)/keypaste-\($version)-win-x64.zip",
        hash: $hash
      }} + if $arm == "" then {} else {arm64: {
        url: "\($origin)/v\($version)/keypaste-\($version)-win-arm64.zip",
        hash: $arm
      }} end),
      bin: "keypaste.exe",
      uninstaller: {script: $uninstaller},
      checkver: {url: "https://dl.keypaste.com/latest.json", jsonpath: "$.version"},
      autoupdate: {architecture: ({"64bit": {
        url: "https://dl.keypaste.com/v$version/keypaste-$version-win-x64.zip",
        hash: {url: "$url.sha256"}
      }} + if $arm == "" then {} else {arm64: {
        url: "https://dl.keypaste.com/v$version/keypaste-$version-win-arm64.zip",
        hash: {url: "$url.sha256"}
      }} end)}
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

# YAML_OF_JSON: a manifest's JSON as the block YAML winget-pkgs holds, each value a JSON string, which YAML reads as the same
# string. It covers what these manifests hold: strings, lists of strings and lists of objects of strings.
readonly YAML_OF_JSON='to_entries[] | if (.value | type) == "array" then "\(.key):", (.value[] | if type == "object"
  then (to_entries | ("- \(.[0].key): \(.[0].value | tojson)", (.[1:][] | "  \(.key): \(.value | tojson)")))
  else "- \(tojson)" end) else "\(.key): \(.value | tojson)" end'

# write_winget <json> <kind> <file>: one manifest, headed by the schema line winget-pkgs' manifests carry.
write_winget() {
  # shellcheck disable=SC2016 # the schema line's own $schema.
  { printf '# yaml-language-server: $schema=https://aka.ms/winget-manifest.%s.%s.schema.json\n\n' "$2" "$WINGET_MANIFEST_VERSION"
    jq -r "$YAML_OF_JSON" <<<"$1"; } > "$3"
}

# The per-user MSI, which installs the app and the keypaste command and then updates itself, as any installed copy does.
render_winget() {
  local dir="$1" msi msi_arm folder common
  case "$ORIGIN" in https://*) ;; *) die "winget installs only from https, not $ORIGIN" ;; esac
  # The MSI's own version drops a prerelease's suffix, so winget could not match the installed app to the manifest.
  case "$VERSION" in *-*) die "$VERSION is a prerelease, which winget's manifests never name" ;; esac
  fetch_manifest "keypaste-app-$VERSION-manifest.json" "$WORK/app.json"
  msi="$(sha256_of "$WORK/app.json" "keypaste-app-$VERSION-win-x64.msi" | tr '[:lower:]' '[:upper:]')"
  msi_arm="$(sha256_if_published "$WORK/app.json" "keypaste-app-$VERSION-win-arm64.msi" | tr '[:lower:]' '[:upper:]')"
  folder="$dir/winget-pkgs/manifests/${WINGET_ID:0:1}/${WINGET_ID//.//}/$VERSION"
  mkdir -p "$folder"
  common="$(jq -n --arg id "$WINGET_ID" --arg version "$VERSION" '{PackageIdentifier: $id, PackageVersion: $version}')"

  write_winget "$(jq --arg manifest "$WINGET_MANIFEST_VERSION" \
    '. + {DefaultLocale: "en-US", ManifestType: "version", ManifestVersion: $manifest}' <<<"$common")" \
    version "$folder/$WINGET_ID.yaml"

  write_winget "$(jq --arg manifest "$WINGET_MANIFEST_VERSION" --arg origin "$ORIGIN" --arg hash "$msi" --arg arm "$msi_arm" \
    --arg name "$MSI_DISPLAY_NAME" --arg publisher "$MSI_PUBLISHER" --arg upgrade "$MSI_UPGRADE_CODE" '. + {
      Platform: ["Windows.Desktop"],
      InstallerType: "wix",
      Scope: "user",
      UpgradeBehavior: "install",
      Commands: ["keypaste"],
      Protocols: ["keypaste"],
      FileExtensions: ["kdbx"],
      AppsAndFeaturesEntries: [{DisplayName: $name, Publisher: $publisher, UpgradeCode: $upgrade}],
      Installers: ([{
        Architecture: "x64",
        MinimumOSVersion: "10.0.17763.0",
        InstallerUrl: "\($origin)/v\(.PackageVersion)/keypaste-app-\(.PackageVersion)-win-x64.msi",
        InstallerSha256: $hash
      }] + if $arm == "" then [] else [{
        Architecture: "arm64",
        MinimumOSVersion: "10.0.22000.0",
        InstallerUrl: "\($origin)/v\(.PackageVersion)/keypaste-app-\(.PackageVersion)-win-arm64.msi",
        InstallerSha256: $arm
      }] end),
      ManifestType: "installer",
      ManifestVersion: $manifest
    }' <<<"$common")" installer "$folder/$WINGET_ID.installer.yaml"

  write_winget "$(jq --arg manifest "$WINGET_MANIFEST_VERSION" --arg publisher "$MSI_PUBLISHER" --arg name "$MSI_DISPLAY_NAME" \
    --arg homepage "$HOMEPAGE" --arg license "$LICENSE_ID" --arg description "$DESCRIPTION" '. + {
      PackageLocale: "en-US",
      Publisher: $publisher,
      PublisherUrl: $homepage,
      PublisherSupportUrl: "\($homepage)help/",
      PackageName: $name,
      PackageUrl: $homepage,
      License: $license,
      LicenseUrl: "https://github.com/notinferred/keypaste/blob/main/LICENSE",
      ShortDescription: $description,
      Description: ($description + ". The desktop app, with the keypaste command."),
      Moniker: "keypaste",
      ReleaseNotesUrl: "https://github.com/notinferred/keypaste/blob/main/CHANGELOG.md#\(.PackageVersion | gsub("\\."; ""))",
      ManifestType: "defaultLocale",
      ManifestVersion: $manifest
    }' <<<"$common")" defaultLocale "$folder/$WINGET_ID.locale.en-US.yaml"

  echo "rendered winget's $WINGET_ID $VERSION into $folder"
}

# check_winget_schemas <folder>: each manifest, read as YAML, against winget-cli's vendored schema for its kind. ruby reads
# the YAML and pwsh's Test-Json checks the schema; winget validate runs only on Windows.
check_winget_schemas() {
  local folder="$1" schemas kind pin manifest status=0
  schemas="$(dirname "$0")/fixtures/winget-schemas"
  while read -r kind pin; do
    [ "$(if command -v sha256sum >/dev/null; then sha256sum; else shasum -a 256; fi < "$schemas/manifest.$kind.$WINGET_MANIFEST_VERSION.json" | cut -d' ' -f1)" = "$pin" ] \
      || { echo "FAIL: $schemas holds no $kind schema with its pinned SHA-256" >&2; return 1; }
  done <<<"$WINGET_SCHEMA_PINS"
  for manifest in "$folder"/*.yaml; do
    case "$manifest" in *.installer.yaml) kind=installer ;; *.locale.*.yaml) kind=defaultLocale ;; *) kind=version ;; esac
    ruby -ryaml -rjson -e 'puts JSON.generate(YAML.safe_load(File.read(ARGV[0])))' "$manifest" > "$WORK/manifest.json"
    # shellcheck disable=SC2016 # PowerShell's own variables.
    KEYPASTE_MANIFEST="$WORK/manifest.json" KEYPASTE_SCHEMA="$schemas/manifest.$kind.$WINGET_MANIFEST_VERSION.json" pwsh -NoProfile -NonInteractive -Command '
      try { [void](Test-Json -Path $env:KEYPASTE_MANIFEST -SchemaFile $env:KEYPASTE_SCHEMA -ErrorAction Stop) }
      catch { $_.Exception.Message; exit 1 }' >"$WORK/lint" 2>&1 \
      || { echo "FAIL: $(basename "$manifest") is not a $kind manifest by winget's $WINGET_MANIFEST_VERSION schema" >&2; cat "$WORK/lint" >&2; status=1; }
  done
  [ "$status" -eq 0 ] && echo "ok: winget's three manifests match winget-cli's $WINGET_MANIFEST_VERSION schemas"
  return "$status"
}

# lint_homebrew <cask> <formula>: Homebrew's own rules, offline. brew audit reads only a tap's entries, so they go into a
# tap of their own, trusted in a configuration under WORK and untapped however this ends.
lint_homebrew() (
  local tap="keypaste-selftest/lint$$" repository status=0
  export HOMEBREW_NO_AUTO_UPDATE=1 HOMEBREW_NO_ANALYTICS=1 HOMEBREW_NO_ENV_HINTS=1 XDG_CONFIG_HOME="$WORK/config"
  brew style "$1" "$2" >"$WORK/lint" 2>&1 || { echo "FAIL: brew style flags the cask or formula" >&2; cat "$WORK/lint" >&2; status=1; }
  trap 'brew untap "$tap" >/dev/null 2>&1 || true' EXIT
  brew tap-new --no-git "$tap" >/dev/null
  repository="$(brew --repository "$tap")"
  cp "$1" "$repository/Casks/keypaste.rb"
  cp "$2" "$repository/Formula/keypaste.rb"
  brew trust --tap "$tap" >/dev/null
  brew audit --strict --cask "$tap/keypaste" >"$WORK/lint" 2>&1 || { echo "FAIL: brew audit flags the cask" >&2; cat "$WORK/lint" >&2; status=1; }
  brew audit --strict --formula "$tap/keypaste" >"$WORK/lint" 2>&1 || { echo "FAIL: brew audit flags the formula" >&2; cat "$WORK/lint" >&2; status=1; }
  [ "$status" -eq 0 ] && echo "ok: brew style and brew audit --strict pass the cask and formula"
  return "$status"
)

# Renders a release from fixture manifests through a curl that reads them from a folder, and checks each refusal.
selftest() {
  local self="$0" fixtures="$WORK/origin" failed=0 entry file asset sha app command value winget
  mkdir -p "$fixtures/v9.9.9" "$fixtures/v9.9.6" "$WORK/bin"
  digest() { printf '%064d' "$1"; }
  jq -n --arg v 9.9.9 --arg dmg "$(digest 1)" --arg msi "$(digest 2)" --arg intel "$(digest 7)" --arg arm "$(digest 9)" '{version: $v, assets: [
    {name: "keypaste-app-\($v)-osx-arm64.dmg", sha256: $dmg}, {name: "keypaste-app-\($v)-win-x64.msi", sha256: $msi},
    {name: "keypaste-app-\($v)-osx-x64.dmg", sha256: $intel}, {name: "keypaste-app-\($v)-win-arm64.msi", sha256: $arm}]}' \
    > "$fixtures/v9.9.9/keypaste-app-9.9.9-manifest.json"
  jq -n --arg v 9.9.9 --arg mac "$(digest 3)" --arg x64 "$(digest 4)" --arg arm "$(digest 5)" --arg win "$(digest 6)" --arg intel "$(digest 8)" --arg winarm "$(digest 10)" '{version: $v, assets: [
    {name: "keypaste-\($v)-osx-arm64.tar.gz", sha256: $mac}, {name: "keypaste-\($v)-linux-x64.tar.gz", sha256: $x64},
    {name: "keypaste-\($v)-linux-arm64.tar.gz", sha256: $arm}, {name: "keypaste-\($v)-win-x64.zip", sha256: $win},
    {name: "keypaste-\($v)-osx-x64.tar.gz", sha256: $intel}, {name: "keypaste-\($v)-win-arm64.zip", sha256: $winarm}]}' \
    > "$fixtures/v9.9.9/keypaste-9.9.9-manifest.json"
  # A release from before the CPUs 1.1.0 added, which keeps the entries it had.
  for manifest in keypaste-app keypaste; do
    jq '.version = "9.9.6" | .assets |= map(select(.name | test("osx-x64|win-arm64") | not) | .name |= sub("9\\.9\\.9"; "9.9.6"))' \
      "$fixtures/v9.9.9/$manifest-9.9.9-manifest.json" > "$fixtures/v9.9.6/$manifest-9.9.6-manifest.json"
  done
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
  has "$cask" 'arch arm: "arm64", intel: "x64"'
  has "$cask" 'url "https://dl.example.test/v#{version}/keypaste-app-#{version}-osx-#{arch}.dmg"'
  has "$cask" "sha256 arm:   \"$(digest 1)\","
  has "$cask" "intel: \"$(digest 7)\""
  has "$cask" 'binary "#{appdir}/keypaste.app/Contents/MacOS/keypaste"'
  has "$cask" 'uninstall quit: "com.keypaste.app"'
  has "$cask" 'zap script: {'
  has "$cask" "args:       [\"-c\", 'for k; do [ -x \"\$k\" ] || continue; \"\$k\" uninstall --yes || [ \$? = 9 ]; exit; done', \"sh\","
  # shellcheck disable=SC2016 # the backquotes are the caveat's own.
  has "$cask" 'To remove all of keypaste, use Help › Uninstall keypaste… in the app, or run `keypaste uninstall`:'
  # shellcheck disable=SC2016 # the backquotes are the caveat's own.
  has "$formula" 'To remove all of keypaste, run `keypaste uninstall`: it takes keypaste out of your AI tools'
  for n in 3 4 5 8; do has "$formula" "sha256 \"$(digest "$n")\""; done
  has "$formula" 'url "https://dl.example.test/v#{version}/keypaste-#{version}-osx-x64.tar.gz"'
  if grep -qF 'depends_on arch: :arm64' "$cask" "$formula"; then echo "FAIL: a release with Intel's files still requires Apple silicon" >&2; failed=1; fi
  has "$formula" 'url "https://dl.example.test/v#{version}/keypaste-#{version}-linux-arm64.tar.gz"'
  has "$formula" 'url "https://dl.example.test/v9.9.9/keypaste-9.9.9-osx-arm64.tar.gz"'
  has "$cask" 'depends_on macos: :sequoia'
  for entry in "keypaste-app.json 64bit keypaste-app-9.9.9-win-x64.msi $(digest 2)" "keypaste.json 64bit keypaste-9.9.9-win-x64.zip $(digest 6)" \
    "keypaste-app.json arm64 keypaste-app-9.9.9-win-arm64.msi $(digest 9)" "keypaste.json arm64 keypaste-9.9.9-win-arm64.zip $(digest 10)"; do
    read -r file architecture asset sha <<<"$entry"
    jq -e --arg a "$architecture" --arg url "https://dl.example.test/v9.9.9/$asset" --arg hash "$sha" '.architecture[$a] == {url: $url, hash: $hash}' \
      "$WORK/good/$BUCKET/bucket/$file" >/dev/null || { echo "FAIL: $file does not name $asset at its hash for $architecture" >&2; failed=1; }
    jq -e --arg a "$architecture" --arg url "https://dl.keypaste.com/v\$version/${asset//9.9.9/\$version}" \
      '.autoupdate.architecture[$a].url == $url' "$WORK/good/$BUCKET/bucket/$file" >/dev/null \
      || { echo "FAIL: $file does not update $architecture from its own file" >&2; failed=1; }
  done
  app="$WORK/good/$BUCKET/bucket/keypaste-app.json" command="$WORK/good/$BUCKET/bucket/keypaste.json"
  jq -e --arg script "$SCOOP_UNINSTALLER" '.uninstaller == {script: $script} and (has("post_install") | not)' "$command" >/dev/null \
    || { echo "FAIL: keypaste.json does not run keypaste uninstall alone, on uninstall alone, stopping Scoop when it fails" >&2; failed=1; }
  jq -e --arg script "$SCOOP_UNINSTALLER" --arg registrations "$SCOOP_APP_REGISTRATIONS" --arg unregistrations "$SCOOP_APP_UNREGISTRATIONS" \
    '.post_install == ($registrations | split("\n")) and .uninstaller == {script: ([$script] + ($unregistrations | split("\n")))}' "$app" >/dev/null \
    || { echo "FAIL: keypaste-app.json does not register links and Open with on install, and remove them after keypaste uninstall" >&2; failed=1; }
  jq -e --arg close "$SCOOP_APP_CLOSE" '.pre_uninstall == ($close | split("\n"))' "$app" >/dev/null \
    || { echo "FAIL: keypaste-app.json does not ask the running app to quit before Scoop's check for running programs" >&2; failed=1; }
  # The MSI asks the same way, so both ways of installing close keypaste alike.
  grep -qF 'EndSessionMessage="yes"' "$(dirname "$self")/../packaging/windows/Package.wxs" \
    || { echo "FAIL: the MSI no longer asks keypaste to quit with the end-session message, as keypaste-app.json does" >&2; failed=1; }
  for value in 'URL:keypaste link' 'KeePass vault'; do
    if ! grep -qF -- "Value=\"$value\"" "$(dirname "$self")/../packaging/windows/Package.wxs" \
      || ! jq -e --arg value "'$value'" 'any(.post_install[]; contains($value))' "$app" >/dev/null; then
      echo "FAIL: keypaste-app.json and the MSI do not both write $value" >&2; failed=1
    fi
  done
  if command -v pwsh >/dev/null 2>&1; then
    # Parsed, never run: Scoop joins each array's lines and runs them as one script.
    for entry in post_install pre_uninstall uninstaller.script; do
      jq -r ".$entry | if type == \"array\" then join(\"\\n\") else . end" "$app" > "$WORK/script.ps1"
      # shellcheck disable=SC2016 # PowerShell's own variables.
      KEYPASTE_SCRIPT="$WORK/script.ps1" pwsh -NoProfile -NonInteractive -Command '$errors = $null
        [void][System.Management.Automation.Language.Parser]::ParseFile($env:KEYPASTE_SCRIPT, [ref]$null, [ref]$errors)
        if ($errors) { $errors | ForEach-Object Message; exit 1 }' \
        || { echo "FAIL: keypaste-app.json's $entry is not PowerShell" >&2; failed=1; }
    done
  else
    echo "the Scoop scripts' PowerShell: skipped, since pwsh is not installed"
  fi
  if command -v ruby >/dev/null 2>&1; then
    if ! ruby -c "$cask" >/dev/null || ! ruby -c "$formula" >/dev/null; then echo "FAIL: the cask or formula is not Ruby" >&2; failed=1; fi
  fi
  if command -v brew >/dev/null 2>&1; then
    lint_homebrew "$cask" "$formula" || failed=1
  else
    echo "brew style and brew audit: skipped, since Homebrew is not installed"
  fi
  expect accepted 'a release from before Intel Macs and Windows on Arm had their own files' https://dl.example.test render 9.9.6 "$WORK/older"
  has "$WORK/older/$TAP/Casks/keypaste.rb" 'url "https://dl.example.test/v#{version}/keypaste-app-#{version}-osx-arm64.dmg"'
  has "$WORK/older/$TAP/Casks/keypaste.rb" 'depends_on arch: :arm64'
  has "$WORK/older/$TAP/Formula/keypaste.rb" 'depends_on arch: :arm64'
  if grep -qF 'osx-x64' "$WORK/older/$TAP/Casks/keypaste.rb" "$WORK/older/$TAP/Formula/keypaste.rb"; then
    echo "FAIL: a release without Intel's files names them" >&2; failed=1
  fi
  if command -v brew >/dev/null 2>&1; then lint_homebrew "$WORK/older/$TAP/Casks/keypaste.rb" "$WORK/older/$TAP/Formula/keypaste.rb" || failed=1; fi
  for file in keypaste-app.json keypaste.json; do
    jq -e '(.architecture | keys) == ["64bit"] and (.autoupdate.architecture | keys) == ["64bit"]' "$WORK/older/$BUCKET/bucket/$file" >/dev/null \
      || { echo "FAIL: $file names an arm64 file for a release without one" >&2; failed=1; }
  done
  expect accepted "winget's manifests from https" https://dl.example.test winget 9.9.9 "$WORK/winget"
  winget="$WORK/winget/winget-pkgs/manifests/k/keypaste/keypaste/9.9.9"
  has "$winget/$WINGET_ID.yaml" 'DefaultLocale: "en-US"'
  has "$winget/$WINGET_ID.locale.en-US.yaml" 'winget-manifest.defaultLocale.1.28.0.schema.json'
  has "$winget/$WINGET_ID.installer.yaml" 'InstallerUrl: "https://dl.example.test/v9.9.9/keypaste-app-9.9.9-win-x64.msi"'
  has "$winget/$WINGET_ID.installer.yaml" "InstallerSha256: \"$(digest 2)\""
  has "$winget/$WINGET_ID.installer.yaml" 'Architecture: "arm64"'
  has "$winget/$WINGET_ID.installer.yaml" 'InstallerUrl: "https://dl.example.test/v9.9.9/keypaste-app-9.9.9-win-arm64.msi"'
  has "$winget/$WINGET_ID.installer.yaml" "InstallerSha256: \"$(digest 9)\""
  if ! awk -F'"' '
      /^- Architecture:/ { cpu = $2 }
      /^  MinimumOSVersion:/ { floor[cpu] = $2 }
      END { exit !(floor["x64"] == "10.0.17763.0" && floor["arm64"] == "10.0.22000.0") }
    ' "$winget/$WINGET_ID.installer.yaml"; then
    echo "FAIL: winget must offer x64 from Windows 10 1809 and arm64 from Windows 11" >&2
    failed=1
  fi
  has "$winget/$WINGET_ID.installer.yaml" 'Scope: "user"'
  has "$winget/$WINGET_ID.installer.yaml" "UpgradeCode: \"$MSI_UPGRADE_CODE\""
  has "$winget/$WINGET_ID.locale.en-US.yaml" 'ReleaseNotesUrl: "https://github.com/notinferred/keypaste/blob/main/CHANGELOG.md#999"'
  # The Apps-list entry winget matches by is the one the MSI writes.
  for value in "Name=\"$MSI_DISPLAY_NAME\"" "Manufacturer=\"$MSI_PUBLISHER\"" "UpgradeCode=\"$(tr -d '{}' <<<"$MSI_UPGRADE_CODE")\""; do
    grep -qiF -- "$value" "$(dirname "$self")/../packaging/windows/Package.wxs" \
      || { echo "FAIL: packaging/windows/Package.wxs does not write $value, which winget's manifest names" >&2; failed=1; }
  done
  if command -v pwsh >/dev/null 2>&1 && command -v ruby >/dev/null 2>&1; then
    check_winget_schemas "$winget" || failed=1
  else
    echo "winget's schemas: skipped, since pwsh or ruby is not installed"
  fi
  expect accepted "winget before Windows on Arm" https://dl.example.test winget 9.9.6 "$WORK/older"
  file="$WORK/older/winget-pkgs/manifests/k/keypaste/keypaste/9.9.6/$WINGET_ID.installer.yaml"
  has "$file" 'MinimumOSVersion: "10.0.17763.0"'
  if grep -qF 'arm64' "$file"; then echo "FAIL: winget offers arm64 for a release without it" >&2; failed=1; fi
  expect refused "winget's manifests from a file:/// folder" "file://$fixtures" winget 9.9.9 "$WORK/winget-folder"
  expect refused "winget's manifests of a prerelease" https://dl.example.test winget 9.9.9-rc.1 "$WORK/winget-prerelease"
  grep -q 'prerelease' "$WORK/out" || { echo "FAIL: a prerelease's winget manifests were refused for another reason" >&2; failed=1; }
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
  expect refused "winget's manifests without the MSI" https://dl.example.test winget 9.9.9 "$WORK/winget-partial"
  [ ! -e "$WORK/winget-partial" ] || { echo "FAIL: a refused winget render wrote manifests" >&2; failed=1; }

  [ "$failed" -eq 0 ] || die "publish-package-managers.sh does not render or refuse as it should"
  echo "publish-package-managers.sh renders each entry from the manifests' hashes at its origin and refuses what it should"
}

WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT

case "${1:-}" in
  --selftest) [ $# -eq 1 ] || usage; selftest ;;
  render) [ $# -eq 3 ] || usage; VERSION="$(version_of "$2")"; render "$3" ;;
  push) [ $# -eq 2 ] || usage; VERSION="$(version_of "$2")"; push ;;
  winget) [ $# -eq 3 ] || usage; VERSION="$(version_of "$2")"; render_winget "$3" ;;
  *) usage ;;
esac
