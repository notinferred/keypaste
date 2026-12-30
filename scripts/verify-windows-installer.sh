#!/usr/bin/env bash
# Holds a built Windows installer to what release-targets.json declares about it.
#
# What it refuses:
#   - a file name other than the declared msi pattern expanded for this version;
#   - a ProductName, the Apps list's name, other than keypaste alone, which winget matches its package's name to;
#     a summary Subject or Keywords that drop the full version; a ProductVersion other than the numeric prefix; or a
#     publisher other than keypaste;
#   - an upgrade that would keep an installed file whose version number didn't change;
#   - a per-machine package, or a signature on a package the definition declares unsigned;
#   - Settings › Apps help, about and update links other than keypaste.com's help, home and download pages;
#   - a major upgrade that leaves an installed product of the same ProductVersion, such as a release
#     candidate of this version, beside this one rather than removing it;
#   - any Environment row but one appending the install folder to the per-user PATH, removed on
#     uninstall, from the UserPath component rather than the payload's;
#   - a Start menu shortcut without the AppUserModelID the app posts its notifications under;
#   - an uninstall, upgrade or repair that does not ask a running keypaste-app.exe to quit, with the end-session
#     message alone, before InstallValidate looks for files in use, or that kills it or schedules a reboot when it
#     stays, or a first install or an upgrade's removal of the old version that asks;
#   - an uninstall that does not run the installed keypaste uninstall --yes as the user, its failure ignored, before
#     the files are removed, or that runs it when an upgrade removes the old version;
#   - an uninstall that does not remove %LOCALAPPDATA%\keypaste once it is empty;
#   - a first install that does not open keypaste-app.exe, without waiting for it, once the install is committed, or that
#     opens it on an upgrade, a repair or an install with no window of its own;
#   - a package whose Registry table lacks .kdbx's ProgId and OpenWithProgids rows, or that sets the
#     default of .kdbx itself, which would take it from whoever holds it;
#   - an administrative extraction whose files differ from the staged payload, whose binary reports
#     another version than the payload's or fails --selftest, or whose binaries do not publish as keypaste;
#   - an extraction with no keypaste.exe beside the app answering mcp --help, which is what a client
#     connected from the app is told to start.
#
# The extraction uses `msiexec /a`, which lays the files out without installing, registering or
# running anything from the package; the extracted binaries are then run. Installing it is install-desktop.yml's job.
#
# <version> names the package; <binary-version> is what the payload reports. They differ only on a
# dispatch, where package.yml names the package <binary-version>-dryrun.
#
# Usage: verify-windows-installer.sh <msi> <version> <binary-version> <staged-payload-dir>
# Environment: KEYPASTE_RELEASE_DEFINITION  the definition to read (default: release-targets.json)
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
readonly ROOT
readonly DEFINITION="${KEYPASTE_RELEASE_DEFINITION:-$ROOT/release-targets.json}"
# shellcheck source=scripts/lib/rid.sh
. "$ROOT/scripts/lib/rid.sh"
RID="$(host_rid)"
readonly RID
readonly CR=$'\r'

die() { echo "::error::$*" >&2; exit 1; }
jqr() { command jq -r "$@" | tr -d "$CR"; }

[ $# -eq 4 ] || die "usage: verify-windows-installer.sh <msi> <version> <binary-version> <staged-payload-dir>"
msi="$1" version="$2" binary_version="$3" payload="$4"
[ -f "$msi" ] || die "no installer at $msi"
[ -d "$payload" ] || die "no staged payload at $payload"
case "$(uname -s)" in MINGW*|MSYS*|CYGWIN*) ;; *) die "an MSI can only be read and extracted on Windows" ;; esac

package=".components.app.targets[] | select(.rid == \"$RID\") | .packages // [] | .[] | select(.kind == \"msi\")"
pattern="$(jqr "[$package] | if length == 1 then .[0].pattern else empty end" "$DEFINITION")"
[ -n "$pattern" ] || die "$DEFINITION does not declare exactly one msi package for app/$RID"
signed="$(jqr "[$package][0].signed" "$DEFINITION")"

expected_name="$(printf '%s' "$pattern" | sed -e "s/{version}/$version/g" -e "s/{rid}/$RID/g")"
[ "$(basename "$msi")" = "$expected_name" ] \
  || die "installer is named $(basename "$msi"); the definition names it $expected_name"

numeric="${version%%-*}"
case "$numeric" in
  [0-9]*.[0-9]*.[0-9]*) ;;
  *) die "version $version has no numeric prefix an MSI ProductVersion can carry" ;;
esac

msi_win="$(cygpath -w "$msi")"
# WiX names its close action for the package's platform.
case "$RID" in win-arm64) close_action=Wix4CloseApplications_A64 ;; *) close_action=Wix4CloseApplications_X64 ;; esac

# One PowerShell process reads every property, so a missing one prints <absent> rather than failing.
# Each PowerShell here is given no stdin and a time limit, and is PowerShell 7 where the runner has it: on windows-11-arm,
# Windows PowerShell left a step running until the job's timeout.
shell=powershell
if command -v pwsh >/dev/null 2>&1; then shell=pwsh; fi
readings="$(timeout 300 "$shell" -NoProfile -NonInteractive -Command "
  \$ErrorActionPreference = 'Stop'
  \$i = New-Object -ComObject WindowsInstaller.Installer
  \$db = \$i.GetType().InvokeMember('OpenDatabase', 'InvokeMethod', \$null, \$i, @('$msi_win', 0))
  foreach (\$p in 'ProductName', 'ProductVersion', 'Manufacturer', 'ALLUSERS', 'MSIINSTALLPERUSER', 'ARPHELPLINK', 'ARPURLINFOABOUT', 'ARPURLUPDATEINFO') {
    \$v = \$db.GetType().InvokeMember('OpenView', 'InvokeMethod', \$null, \$db, @(\"SELECT Value FROM Property WHERE Property='\$p'\"))
    [void]\$v.GetType().InvokeMember('Execute', 'InvokeMethod', \$null, \$v, \$null)
    \$r = \$v.GetType().InvokeMember('Fetch', 'InvokeMethod', \$null, \$v, \$null)
    \$value = if (\$r) { \$r.GetType().InvokeMember('StringData', 'GetProperty', \$null, \$r, 1) } else { '<absent>' }
    \"\$p=\$value\"
  }
  \$s = \$i.GetType().InvokeMember('SummaryInformation', 'GetProperty', \$null, \$i, @('$msi_win', 0))
  'Subject=' + \$s.GetType().InvokeMember('Property', 'GetProperty', \$null, \$s, 3)
  'Keywords=' + \$s.GetType().InvokeMember('Property', 'GetProperty', \$null, \$s, 5)
  'Signature=' + (Get-AuthenticodeSignature -LiteralPath '$msi_win').Status
  function Rows(\$sql, \$columns) {
    \$v = \$db.GetType().InvokeMember('OpenView', 'InvokeMethod', \$null, \$db, @(\$sql))
    [void]\$v.GetType().InvokeMember('Execute', 'InvokeMethod', \$null, \$v, \$null)
    while (\$r = \$v.GetType().InvokeMember('Fetch', 'InvokeMethod', \$null, \$v, \$null)) {
      (1..\$columns | ForEach-Object { \$r.GetType().InvokeMember('StringData', 'GetProperty', \$null, \$r, \$_) }) -join ' '
    }
  }
  \$environment = @()
  if (Rows \"SELECT Name FROM _Tables WHERE Name='Environment'\" 1) { \$environment = @(Rows 'SELECT Name, Value, Component_ FROM Environment' 3) }
  'EnvironmentRows=' + \$environment.Count
  \$environment | ForEach-Object { 'Environment=' + \$_ }
  Rows 'SELECT \`Root\`, \`Key\`, \`Name\`, \`Value\` FROM \`Registry\`' 4 | ForEach-Object { 'Registry=' + \$_ }
  Rows 'SELECT Shortcut_, PropertyKey, PropVariantValue FROM MsiShortcutProperty' 3 | ForEach-Object { 'ShortcutProperty=' + \$_ }
  Rows \"SELECT Source, Target FROM CustomAction WHERE Action='SetREINSTALLMODE'\" 2 | ForEach-Object { 'UpgradeFileMode=' + \$_ }
  Rows \"SELECT Condition FROM InstallExecuteSequence WHERE Action='SetREINSTALLMODE'\" 1 | ForEach-Object { 'UpgradeFileModeSequence=' + \$_ }
  Rows \"SELECT Sequence FROM InstallExecuteSequence WHERE Action='SetREINSTALLMODE'\" 1 | ForEach-Object { 'UpgradeFileModeAt=' + \$_ }
  Rows \"SELECT Sequence FROM InstallExecuteSequence WHERE Action='CostInitialize'\" 1 | ForEach-Object { 'CostInitializeAt=' + \$_ }
  Rows \"SELECT Sequence FROM InstallExecuteSequence WHERE Action='FindRelatedProducts'\" 1 | ForEach-Object { 'FindRelatedProductsAt=' + \$_ }
  Rows \"SELECT VersionMax, Attributes FROM Upgrade WHERE ActionProperty='WIX_UPGRADE_DETECTED'\" 2 | ForEach-Object { 'Upgrade=' + \$_ }
  Rows \"SELECT Type, Source, Target FROM CustomAction WHERE Action='RemoveRegistrations'\" 3 | ForEach-Object { 'RegistrationsAction=' + \$_ }
  Rows \"SELECT \`Condition\` FROM InstallExecuteSequence WHERE Action='RemoveRegistrations'\" 1 | ForEach-Object { 'RegistrationsCondition=' + \$_ }
  Rows \"SELECT \`Sequence\` FROM InstallExecuteSequence WHERE Action='RemoveRegistrations'\" 1 | ForEach-Object { 'RegistrationsSequence=' + \$_ }
  Rows \"SELECT \`Sequence\` FROM InstallExecuteSequence WHERE Action='RemoveFiles'\" 1 | ForEach-Object { 'RemoveFilesSequence=' + \$_ }
  Rows \"SELECT Target, Attributes, Timeout, \`Condition\` FROM Wix4CloseApplication\" 4 | ForEach-Object { 'CloseApplication=' + \$_ }
  Rows \"SELECT \`Sequence\` FROM InstallExecuteSequence WHERE Action='$close_action'\" 1 | ForEach-Object { 'CloseSequence=' + \$_ }
  Rows \"SELECT \`Sequence\` FROM InstallExecuteSequence WHERE Action='InstallValidate'\" 1 | ForEach-Object { 'InstallValidateSequence=' + \$_ }
  Rows \"SELECT \`Directory\`, \`Directory_Parent\`, \`DefaultDir\` FROM \`Directory\` WHERE \`Directory\`='KeypasteDataFolder'\" 3 | ForEach-Object { 'DataFolder=' + \$_ }
  Rows \"SELECT \`DirProperty\`, \`InstallMode\` FROM RemoveFile WHERE FileKey='RemoveKeypasteDataFolder'\" 2 | ForEach-Object { 'DataFolderRemoval=' + \$_ }
  Rows \"SELECT Type, Source, Target FROM CustomAction WHERE Action='OpenAfterFirstInstall'\" 3 | ForEach-Object { 'OpenAction=' + \$_ }
  Rows \"SELECT \`Condition\` FROM InstallExecuteSequence WHERE Action='OpenAfterFirstInstall'\" 1 | ForEach-Object { 'OpenCondition=' + \$_ }
  Rows \"SELECT \`Sequence\` FROM InstallExecuteSequence WHERE Action='OpenAfterFirstInstall'\" 1 | ForEach-Object { 'OpenSequence=' + \$_ }
  Rows \"SELECT \`Sequence\` FROM InstallExecuteSequence WHERE Action='InstallFinalize'\" 1 | ForEach-Object { 'InstallFinalizeSequence=' + \$_ }
" < /dev/null | tr -d "$CR")"

reading() {
  local line
  while IFS= read -r line; do
    case "$line" in "$1="*) printf '%s' "${line#*=}"; return 0 ;; esac
  done <<< "$readings"
  die "the installer database gave no $1 reading"
}

expect() { [ "$2" = "$3" ] || die "$(basename "$msi") reports $1 '$2', expected '$3'"; }

expect ProductName "$(reading ProductName)" "keypaste"
expect ProductVersion "$(reading ProductVersion)" "$numeric"
expect Manufacturer "$(reading Manufacturer)" "keypaste"
expect Subject "$(reading Subject)" "keypaste $version installer"
expect Keywords "$(reading Keywords)" "keypaste;$version"
expect ALLUSERS "$(reading ALLUSERS)" "<absent>"
expect MSIINSTALLPERUSER "$(reading MSIINSTALLPERUSER)" "<absent>"
expect "Settings › Apps help link" "$(reading ARPHELPLINK)" "https://keypaste.com/help/"
expect "Settings › Apps about link" "$(reading ARPURLINFOABOUT)" "https://keypaste.com/"
expect "Settings › Apps update link" "$(reading ARPURLUPDATEINFO)" "https://keypaste.com/download/"
if [ "$signed" = "false" ]; then
  expect Signature "$(reading Signature)" "NotSigned"
fi
expect "Environment rows" "$(reading EnvironmentRows)" "1"
expect "Environment (name, value, component)" "$(reading Environment)" "=-PATH [~];[INSTALLFOLDER] UserPath"
expect "shortcut property" "$(reading ShortcutProperty)" "KeypasteShortcut System.AppUserModel.ID com.keypaste.app"

# 512 is msidbUpgradeAttributesVersionMaxInclusive, which makes an installed product of this very version one to remove.
upgrade="$(reading Upgrade)"
expect "major upgrade's VersionMax" "${upgrade% *}" "$numeric"
(( ${upgrade##* } & 512 )) || die "$(basename "$msi") would install beside a product of its own version rather than upgrade it"
expect "an upgrade's file mode" "$(reading UpgradeFileMode)" "REINSTALLMODE amus"
expect "when an upgrade's file mode is set" "$(reading UpgradeFileModeSequence)" "WIX_UPGRADE_DETECTED"
(( $(reading FindRelatedProductsAt) < $(reading UpgradeFileModeAt) && $(reading UpgradeFileModeAt) < $(reading CostInitializeAt) )) || die "$(basename "$msi") chooses an upgrade's file mode before it knows of the installed version, or after it has judged its files"

# 1122 is an EXE run from a directory (34), deferred (1024), its exit code ignored (64), and impersonating, which has no bit.
expect "keypaste uninstall's action (type, directory, command)" "$(reading RegistrationsAction)" '1122 INSTALLFOLDER "[INSTALLFOLDER]keypaste.exe" uninstall --yes'
expect "keypaste uninstall's condition" "$(reading RegistrationsCondition)" 'REMOVE~="ALL" AND NOT UPGRADINGPRODUCTCODE'
registrations_at="$(reading RegistrationsSequence)"
files_at="$(reading RemoveFilesSequence)"
(( registrations_at < files_at )) || die "$(basename "$msi") runs keypaste uninstall after its files are removed"

# 8 is the end-session message alone: no reboot prompt (2) and no TerminateProcess (32), which could cut a save short.
expect "the running app's close (target, attributes, timeout, condition)" "$(reading CloseApplication)" \
  'keypaste-app.exe 8 15000 (Installed OR WIX_UPGRADE_DETECTED) AND NOT UPGRADINGPRODUCTCODE'
(( $(reading CloseSequence) < $(reading InstallValidateSequence) )) \
  || die "$(basename "$msi") asks keypaste to quit only after InstallValidate has found its files in use"

# A RemoveFile row with no file name removes its folder only while it is empty; InstallMode 2 is on uninstall.
# A Directory row's name is "short|long" where the two differ.
case "$(reading DataFolder)" in
  'KeypasteDataFolder LocalAppDataFolder keypaste' | 'KeypasteDataFolder LocalAppDataFolder '*'|keypaste') ;;
  *) die "$(basename "$msi") reports %LOCALAPPDATA%\\keypaste's folder (id, parent, name) '$(reading DataFolder)'" ;;
esac
expect "%LOCALAPPDATA%\\keypaste's removal (folder, mode)" "$(reading DataFolderRemoval)" 'KeypasteDataFolder 2'

# 226 is an EXE run from a directory (34), its exit code ignored (64) and not waited for (128), immediate, after the commit.
expect "the first install's open (type, directory, command)" "$(reading OpenAction)" '226 INSTALLFOLDER "[INSTALLFOLDER]keypaste-app.exe"'
expect "the first install's open condition" "$(reading OpenCondition)" 'NOT Installed AND NOT WIX_UPGRADE_DETECTED AND UILevel = 5'
(( $(reading OpenSequence) > $(reading InstallFinalizeSequence) )) || die "$(basename "$msi") opens keypaste before the install is committed"

# Root 1 is HKCU; a key's default value has no Name, and OpenWithProgids holds a named empty value.
registry_row() { grep -qxF -- "Registry=1 $1" <<< "$readings" || die "$(basename "$msi") has no Registry row: $1"; }
registry_row 'Software\Classes\keypaste.Vault  KeePass vault'
registry_row 'Software\Classes\keypaste.Vault\DefaultIcon  [INSTALLFOLDER]keypaste-app.exe,0'
registry_row 'Software\Classes\keypaste.Vault\shell\open\command  "[INSTALLFOLDER]keypaste-app.exe" "%1"'
registry_row 'Software\Classes\.kdbx\OpenWithProgids keypaste.Vault '
if grep -qE '^Registry=-?[0-9]+ Software\\Classes\\\.kdbx ' <<< "$readings"; then
  die "$(basename "$msi") sets the default of .kdbx, which belongs to whoever holds it"
fi

work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
timeout 300 "$shell" -NoProfile -NonInteractive -Command "
  \$p = Start-Process -FilePath msiexec.exe -Wait -PassThru -ArgumentList @('/a', '\"$msi_win\"', '/qn', 'TARGETDIR=\"$(cygpath -w "$work")\"', '/l*v', '\"$(cygpath -w "$work")\\extract.log\"')
  exit \$p.ExitCode
" < /dev/null || die "msiexec /a could not extract $(basename "$msi"); see its log"

host="$(find "$work" -type f -name keypaste-app.exe)"
[ "$(printf '%s\n' "$host" | grep -c .)" = "1" ] || die "extraction holds no single keypaste-app.exe: [$host]"
# Mixed form, because verify-publisher-metadata.sh hands this path to PowerShell, which cannot resolve /tmp.
extracted="$(cygpath -m "$(dirname "$host")")"

listing() { (cd "$1" && find . -type f ! -name extract.log -exec sha256sum {} + | sort -k2); }
diff <(listing "$payload") <(listing "$extracted") > "$work/payload.diff" \
  || { cat "$work/payload.diff" >&2; die "the extracted files are not the staged payload"; }

"$host" --selftest || die "the extracted keypaste-app.exe failed --selftest"
expect "the extracted binary's version" "$("$host" --version | tr -d '[:space:]')" "$binary_version"
bridge="$(dirname "$host")/keypaste.exe"
[ -f "$bridge" ] || die "the extraction carries no keypaste.exe beside keypaste-app.exe for a connected client to start"
case "$("$bridge" mcp --help 2>&1)" in "the MCP server your AI tools start"*) ;; *) die "the extracted keypaste.exe does not answer mcp --help" ;; esac
"$ROOT/scripts/verify-publisher-metadata.sh" "$extracted"

echo "$(basename "$msi"): keypaste $version, per-user, signed after this check as the definition says; $(listing "$payload" | wc -l | tr -d ' ') payload files extract byte-identical and pass --selftest."
