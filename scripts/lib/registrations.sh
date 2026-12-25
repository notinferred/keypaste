# shellcheck shell=bash
# What keypaste adds to a computer outside its own folder, made as a person's setup makes it, for the exercises that
# then remove keypaste the way it was installed and check that nothing of it is left but ~/.keypaste and vaults.
# Each dies with die, which the sourcing script defines.
#
#   register <keypaste> [<app>]    connects a stand-in Cursor, whose folder and empty mcp.json are all keypaste looks
#                                  for, with `keypaste setup`; turns browser fill on for Chrome and Firefox with
#                                  `keypaste browser on`; with <app>, on Windows and Linux, writes Open at login for it
#                                  exactly as the app does; and leaves a file in ~/.keypaste. macOS's Open at login is
#                                  the app's own registration with the system, which only the app makes
#   registered                     dies unless each of those is there
#   unregistered                   dies unless each is gone and ~/.keypaste, with that file, is kept
#   uninstall_whole <keypaste>...  runs that command's `uninstall` as a person does, in a terminal and answering y, which
#                                  removes keypaste itself too; macOS and Linux only, and it needs python3
#   home_removed                   dies unless ~/.keypaste holds nothing but that file, which keypaste did not write
#
# The first original of Cursor's file that `keypaste setup` keeps beside it is the person's, so it may stay.

registrations_platform() {
  case "$(uname -s)" in
    Darwin) echo macos ;;
    MINGW* | MSYS* | CYGWIN*) echo windows ;;
    *) echo linux ;;
  esac
}

# The home AI tools, browsers and keypaste read: USERPROFILE on Windows, HOME elsewhere.
registrations_home() {
  if [ "$(registrations_platform)" = windows ]; then cygpath -u "$USERPROFILE"; else printf '%s' "$HOME"; fi
}

registrations_kept() { printf '%s/.keypaste/kept-through-removal' "$(registrations_home)"; }

registrations_cursor() { printf '%s/.cursor/mcp.json' "$(registrations_home)"; }

# Each browser's manifest file, one per line; on Windows the files sit in keypaste's own folder and a key names each.
registrations_manifests() {
  local home
  home="$(registrations_home)"
  case "$(registrations_platform)" in
    macos) printf '%s\n' "$home/Library/Application Support/Google/Chrome/NativeMessagingHosts/com.keypaste.browser.json" \
      "$home/Library/Application Support/Mozilla/NativeMessagingHosts/com.keypaste.browser.json" ;;
    linux) printf '%s\n' "${XDG_CONFIG_HOME:-$home/.config}/google-chrome/NativeMessagingHosts/com.keypaste.browser.json" \
      "$home/.mozilla/native-messaging-hosts/com.keypaste.browser.json" ;;
    windows) printf '%s\n' "$(cygpath -u "$LOCALAPPDATA")/keypaste/NativeMessagingHosts/com.keypaste.browser_chrome.json" \
      "$(cygpath -u "$LOCALAPPDATA")/keypaste/NativeMessagingHosts/com.keypaste.browser_firefox.json" ;;
  esac
}

readonly REGISTRATIONS_KEYS="'HKCU:\\Software\\Google\\Chrome\\NativeMessagingHosts\\com.keypaste.browser', 'HKCU:\\Software\\Mozilla\\NativeMessagingHosts\\com.keypaste.browser'"
readonly REGISTRATIONS_RUN_KEY='HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'

registrations_powershell() { powershell -NoProfile -NonInteractive -Command "$1" | tr -d '\r'; }

# Open at login where this exercise writes it: the Run value on Windows, the autostart entry on Linux; none on macOS.
registrations_login() {
  case "$(registrations_platform)" in
    windows) registrations_powershell "if (Test-Path '$REGISTRATIONS_RUN_KEY') { (Get-Item '$REGISTRATIONS_RUN_KEY').GetValue('keypaste', 'absent') } else { 'absent' }" ;;
    linux) local file="${XDG_CONFIG_HOME:-$(registrations_home)/.config}/autostart/keypaste.desktop"
      if [ -f "$file" ]; then cat "$file"; else echo absent; fi ;;
    macos) echo absent ;;
  esac
}

register() {
  local command="$1" app="${2:-}" cursor
  cursor="$(registrations_cursor)"
  mkdir -p "$(dirname "$cursor")" "$(dirname "$(registrations_kept)")"
  printf '{}\n' > "$cursor"
  "$command" setup --tool cursor --yes || die "keypaste setup could not connect the stand-in Cursor"
  "$command" browser on chrome firefox || die "keypaste browser on could not turn browser fill on"
  echo 'keypaste uninstall must keep this' > "$(registrations_kept)"
  if [ -n "$app" ]; then
    case "$(registrations_platform)" in
      windows) registrations_powershell "if (-not (Test-Path '$REGISTRATIONS_RUN_KEY')) { New-Item -Path '$REGISTRATIONS_RUN_KEY' -Force | Out-Null }
          New-ItemProperty -Path '$REGISTRATIONS_RUN_KEY' -Name keypaste -Value '\"$(cygpath -w "$app")\" --background' -PropertyType String -Force | Out-Null" \
          || die "Open at login's Run value could not be written" ;;
      # XdgAutostart's document for a program needing no escapes: a quoted path, then --background.
      linux) local dir="${XDG_CONFIG_HOME:-$(registrations_home)/.config}/autostart"
        mkdir -p "$dir"
        printf '[Desktop Entry]\nType=Application\nName=keypaste\nComment=Starts keypaste locked in the tray\nExec="%s" --background\nTerminal=false\nX-GNOME-Autostart-enabled=true\n' "$app" \
          > "$dir/keypaste.desktop" ;;
    esac
  fi
  registered
  REGISTERED_LOGIN="$(registrations_login)"
  # unregistered checks Open at login only once it was written, so a write that left nothing must not pass unseen.
  if [ -n "$app" ] && [ "$(registrations_platform)" != macos ] && [ "$REGISTERED_LOGIN" = absent ]; then
    die "Open at login was not written for $app"
  fi
}

registered() {
  local manifest
  grep -q '"keypaste"' "$(registrations_cursor)" || die "keypaste setup left no keypaste entry in $(registrations_cursor)"
  while IFS= read -r manifest; do
    [ -f "$manifest" ] || die "keypaste browser on wrote no $manifest"
  done < <(registrations_manifests)
  if [ "$(registrations_platform)" = windows ]; then
    [ "$(registrations_powershell "@($REGISTRATIONS_KEYS | Where-Object { Test-Path \$_ }).Count")" = 2 ] \
      || die "keypaste browser on wrote no key for Chrome or Firefox"
  fi
}

unregistered() {
  local manifest left=''
  if grep -q '"keypaste"' "$(registrations_cursor)"; then left="$left keypaste in $(registrations_cursor);"; fi
  while IFS= read -r manifest; do
    if [ -e "$manifest" ]; then left="$left $manifest;"; fi
  done < <(registrations_manifests)
  if [ "$(registrations_platform)" = windows ] \
    && [ "$(registrations_powershell "@($REGISTRATIONS_KEYS | Where-Object { Test-Path \$_ }).Count")" != 0 ]; then
    left="$left a browser's key naming keypaste;"
  fi
  if [ "${REGISTERED_LOGIN:-absent}" != absent ] && [ "$(registrations_login)" != absent ]; then left="$left Open at login;"; fi
  [ -z "$left" ] || die "removing keypaste left:$left"
  [ -f "$(registrations_kept)" ] || die "removing keypaste did not keep $(registrations_kept)"
}

# answered <command> [<argument>...]: runs it in a terminal of its own and answers its one [y/N] question with y; its exit code.
answered() {
  python3 -c '
import os, pty, sys
child, terminal = pty.fork()
if child == 0:
    os.execvp(sys.argv[1], sys.argv[1:])
said, asked = b"", False
while True:
    try:
        more = os.read(terminal, 4096)
    except OSError:
        break
    if not more:
        break
    os.write(1, more)
    said += more
    if not asked and b"[y/N] " in said:
        os.write(terminal, b"y\r")
        asked = True
sys.exit(os.waitstatus_to_exitcode(os.waitpid(child, 0)[1]) if asked else 97)
' "$@"
}

uninstall_whole() { answered "$@" uninstall || die "$* uninstall, answered y, exited $?"; }

home_removed() {
  local kept left
  kept="$(registrations_kept)"
  left="$(find "$(dirname "$kept")" -mindepth 1 2>/dev/null | grep -vxF "$kept" || true)"
  [ -z "$left" ] || die "keypaste removed itself and left: $(tr '\n' ' ' <<<"$left")"
}
