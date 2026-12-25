#!/usr/bin/env bash
# Installs the .deb or .rpm the way install instructions will: from the release's repository metadata, signed here with a
# throwaway key and served as https://dl.keypaste.com from inside a throwaway container that install-desktop.yml starts
# as root with that name pointed at itself. Then it checks what was installed and removes it. With --public it installs
# instead from the live repository at dl.keypaste.com, whose key must have the fingerprint given, for install.yml's record
# of a published release.
#
# What it refuses:
#   - metadata changed after signing that apt or dnf still accepts: the signature check must be real;
#   - a package the system's package manager cannot install through the signed repository with its own dependencies,
#     apt reading Filename from the origin's root (gpgv on Ubuntu, sqv on Debian 13) and dnf the metadata's xml:base,
#     with repo_gpgcheck=1;
#   - a /usr/bin/keypaste that reports another version, or an app whose --selftest fails or derives Argon2 in managed
#     code, which would mean the package's dependencies missed the system libargon2;
#   - a missing desktop entry, link handler or icon;
#   - a copy keypaste update does not say apt or dnf installed, which is what turns the app's updater off;
#   - a removal that leaves any file the package installed;
#   - before a release, a keypaste uninstall a person answers in a terminal that leaves the package, a file it installed, the
#     source and key added by hand or any of keypaste's own files in ~/.keypaste, or takes a file there keypaste did not write;
#   - a removal in the documented order, keypaste uninstall and then apt purge or dnf remove, that leaves keypaste in an
#     AI tool, browser fill for Chrome or Firefox or Open at login, set up first as a person does
#     (scripts/lib/registrations.sh), or anything else of keypaste's but ~/.keypaste, the first original of the AI
#     tool's file, and the source and key added by hand, which the docs say to delete; or that takes ~/.keypaste.
#
# Usage: exercise-linux-packages.sh <deb|rpm> <package-file> <repository-archive> <version> <binary-version>
#        exercise-linux-packages.sh --public <deb|rpm> <version> <key-fingerprint>
set -euo pipefail

die() { echo "::error::$*" >&2; exit 1; }
# shellcheck source=scripts/lib/registrations.sh
. "$(dirname "${BASH_SOURCE[0]}")/lib/registrations.sh"
# shellcheck source=scripts/lib/rid.sh
. "$(dirname "${BASH_SOURCE[0]}")/lib/rid.sh"
# shellcheck source=scripts/lib/installed-cpu.sh
. "$(dirname "${BASH_SOURCE[0]}")/lib/installed-cpu.sh"
usage() { die "usage: exercise-linux-packages.sh <deb|rpm> <package-file> <repository-archive> <version> <binary-version> | --public <deb|rpm> <version> <key-fingerprint>"; }

[ "$(id -u)" = 0 ] || die "run as root inside a throwaway container"
if [ "${1:-}" = --public ]; then
  [ $# -eq 4 ] || usage
  public=true kind="$2" version="$3" binary_version="$3" fingerprint="$4"
else
  [ $# -eq 5 ] || usage
  public=false kind="$1" package="$2" repository="$3" version="$4" binary_version="$5"
  [ -f "$package" ] && [ -f "$repository" ] || die "no package at $package or repository archive at $repository"
  # Only the IPv4 answer counts, since the origin below listens on 127.0.0.1.
  [ "$(getent ahostsv4 dl.keypaste.com | awk '{print $1; exit}')" = 127.0.0.1 ] \
    || die "dl.keypaste.com must point at this container: start it with --add-host. It resolves to: $(getent ahosts dl.keypaste.com | awk '{print $1}' | sort -u | tr '\n' ' ')"
fi

fetch() { curl -fsS --proto '=https' "$1" -o "$2" || die "$1 could not be fetched"; }

# The source exactly as people are given it: the origin's keypaste.sources or keypaste.repo, fetched as they fetch it,
# never a copy written here, with its signature check on. apt's key, downloaded first, goes where the install steps put
# it, so a Signed-By naming another keyring fails here as it would for them.
readonly KEYRING=/etc/apt/keyrings/keypaste.gpg
add_source() {
  case "$kind" in
    deb)
      [ -f /tmp/keypaste.gpg ] || fetch https://dl.keypaste.com/keypaste.gpg /tmp/keypaste.gpg
      install -d -m 0755 "$(dirname "$KEYRING")"
      install -m 0644 /tmp/keypaste.gpg "$KEYRING"
      fetch https://dl.keypaste.com/keypaste.sources /etc/apt/sources.list.d/keypaste.sources
      [ "$(sed -n 's/^Signed-By: //p' /etc/apt/sources.list.d/keypaste.sources)" = "$KEYRING" ] \
        || die "keypaste.sources does not name $KEYRING, where the install steps put the key, as its Signed-By keyring" ;;
    rpm)
      fetch https://dl.keypaste.com/keypaste.repo /etc/yum.repos.d/keypaste.repo
      grep -qx 'repo_gpgcheck=1' /etc/yum.repos.d/keypaste.repo || die "keypaste.repo does not turn on repo_gpgcheck" ;;
  esac
}

if [ "$public" = true ]; then
  case "$kind" in
    deb)
      export DEBIAN_FRONTEND=noninteractive
      apt-get update -qq
      apt-get install -y -qq --no-install-recommends gpg curl ca-certificates >/dev/null
      fetch https://dl.keypaste.com/keypaste.gpg /tmp/keypaste.gpg
      key=/tmp/keypaste.gpg ;;
    rpm)
      dnf install -y -q gnupg2 curl ca-certificates >/dev/null
      fetch https://dl.keypaste.com/keypaste.asc /tmp/keypaste.asc
      key=/tmp/keypaste.asc ;;
    *) die "no package kind $kind; use deb or rpm" ;;
  esac
  served="$(gpg --batch --with-colons --show-keys "$key" | awk -F: '$1 == "fpr" {print $10; exit}')"
  [ "$served" = "$fingerprint" ] || die "dl.keypaste.com serves the key $served, not $fingerprint"
  add_source
  case "$kind" in
    deb) apt-get update -qq; apt-get install -y -qq --no-install-recommends keypaste; installed_by=apt; files="$(dpkg -L keypaste | sort)" ;;
    rpm) dnf install -y -q keypaste; installed_by=dnf; files="$(rpm -ql keypaste | sort)" ;;
  esac
  package="keypaste $version from https://dl.keypaste.com"
fi

if [ "$public" = false ]; then
  # The tools that sign and serve, which keypaste does not need.
  case "$kind" in
    deb)
      export DEBIAN_FRONTEND=noninteractive
      apt-get update -qq
      apt-get install -y -qq --no-install-recommends gpg gpg-agent openssl python3 curl ca-certificates sudo >/dev/null ;;
    rpm) dnf install -y -q gnupg2 openssl python3 curl ca-certificates sudo >/dev/null ;;
    *) die "no package kind $kind; use deb or rpm" ;;
  esac

  # The origin: the archive's metadata, the package in its version's folder, the public key, behind a certificate this
  # container trusts for dl.keypaste.com.
  root=/srv/dl
  mkdir -p "$root/v$version"
  tar -xzf "$repository" -C "$root" dists rpm keypaste.sources keypaste.repo
  cp "$package" "$root/v$version/"
  export GNUPGHOME=/tmp/gnupg
  mkdir -m 700 "$GNUPGHOME"
  gpg --batch --quiet --passphrase '' --quick-generate-key 'throwaway repository key' ed25519 sign 1d
  sign=(gpg --batch --yes --digest-algo SHA512)
  "${sign[@]}" --clearsign -o "$root/dists/stable/InRelease" "$root/dists/stable/Release"
  "${sign[@]}" --detach-sign --armor -o "$root/dists/stable/Release.gpg" "$root/dists/stable/Release"
  "${sign[@]}" --detach-sign --armor -o "$root/rpm/repodata/repomd.xml.asc" "$root/rpm/repodata/repomd.xml"
  gpg --batch --armor --export > "$root/keypaste.asc"
  gpg --batch --export > "$root/keypaste.gpg"

  openssl req -x509 -newkey ec -pkeyopt ec_paramgen_curve:P-256 -nodes -days 1 -subj /CN=dl.keypaste.com \
    -addext subjectAltName=DNS:dl.keypaste.com -keyout /tmp/origin.key -out /tmp/origin.crt 2>/dev/null
  if [ "$kind" = deb ]; then
    cp /tmp/origin.crt /usr/local/share/ca-certificates/dl.keypaste.com.crt && update-ca-certificates >/dev/null
  else
    cp /tmp/origin.crt /etc/pki/ca-trust/source/anchors/dl.keypaste.com.crt && update-ca-trust
  fi
  python3 - "$root" <<'SERVE' > /tmp/origin.log 2>&1 &
import functools, http.server, ssl, sys
# OpenSSL 3 clients, such as Debian 13's apt, refuse a connection closed without TLS close_notify as a truncation.
class Origin(http.server.ThreadingHTTPServer):
    def shutdown_request(self, request):
        try:
            request.settimeout(5)
            request.unwrap()
        except (OSError, ValueError):
            pass
        super().shutdown_request(request)
handler = functools.partial(http.server.SimpleHTTPRequestHandler, directory=sys.argv[1])
server = Origin(("127.0.0.1", 443), handler)
context = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
context.load_cert_chain("/tmp/origin.crt", "/tmp/origin.key")
server.socket = context.wrap_socket(server.socket, server_side=True)
server.serve_forever()
SERVE
  for _ in $(seq 1 50); do
    if (echo > /dev/tcp/127.0.0.1/443) 2>/dev/null; then break; fi
    sleep 0.1
  done

  unreachable() {
    { echo '/etc/hosts:'; cat /etc/hosts; echo 'getent ahosts dl.keypaste.com:'; getent ahosts dl.keypaste.com || true
      echo 'origin log:'; tail -n 20 /tmp/origin.log; } >&2
    die "apt could not read the repository at this container's origin"
  }

  # The source as the install page will write it; then metadata changed after signing must be refused before it is accepted.
  tamper() { cp "$1" "$1.signed"; printf '\n' >> "$1"; }
  untamper() { mv "$1.signed" "$1"; }
  case "$kind" in
    deb)
      add_source
      tamper "$root/dists/stable/main/binary-$(dpkg --print-architecture)/Packages"
      tamper "$root/dists/stable/InRelease"
      tamper "$root/dists/stable/Release"
      apt-get update -qq >/tmp/tampered.log 2>&1 || true
      # A refusal counts only if apt reached this origin; one it never reached refuses nothing.
      grep -q 'GET /dists/stable/InRelease' /tmp/origin.log || { cat /tmp/tampered.log >&2; unreachable; }
      if grep -q 'Candidate: [0-9]' <<<"$(apt-cache policy keypaste 2>/dev/null)"; then
        cat /tmp/tampered.log >&2; die "apt accepted a repository whose signed files were changed"
      fi
      untamper "$root/dists/stable/Release"; untamper "$root/dists/stable/InRelease"; untamper "$root/dists/stable/main/binary-$(dpkg --print-architecture)/Packages"
      rm -rf /var/lib/apt/lists/dl.keypaste.com_*
      apt-get update -qq || { apt-get update || true; unreachable; }
      apt-get install -y -qq --no-install-recommends keypaste
      installed_by=apt
      files="$(dpkg -L keypaste | sort)" ;;
    rpm)
      add_source
      tamper "$root/rpm/repodata/repomd.xml"
      # dnf drops a repository whose repomd.xml signature fails and still exits 0 from makecache, so what is checked is
      # that the install finds no keypaste and that dnf says why.
      dnf install -y --repo keypaste keypaste >/tmp/tampered.log 2>&1 || true
      if rpm -q keypaste >/dev/null 2>&1; then cat /tmp/tampered.log >&2; die "dnf installed keypaste from a repomd.xml changed after signing"; fi
      grep -q 'repomd.xml GPG signature verification error: Bad PGP signature' /tmp/tampered.log \
        || { cat /tmp/tampered.log >&2; die "dnf refused the changed repomd.xml without saying its signature is bad"; }
      untamper "$root/rpm/repodata/repomd.xml"
      dnf clean all -q >/dev/null
      dnf install -y -q keypaste
      installed_by=dnf
      files="$(rpm -ql keypaste | sort)" ;;
  esac
  grep -q "GET /v$version/$(basename "$package")" /tmp/origin.log || die "the package was not fetched from v$version/ at the origin"
fi

rid="${KEYPASTE_RID:-$(host_rid)}"
require_host_rid "$rid"
require_installed_cpu "$rid" /usr/bin/keypaste
require_installed_cpu "$rid" /usr/bin/keypaste-app
reported="$(keypaste --version | tr -d '[:space:]')"
[ "$reported" = "$binary_version" ] || die "keypaste reports $reported, expected $binary_version"
selftest="$(keypaste-app --selftest)" || die "keypaste-app --selftest failed"
printf '%s\n' "$selftest"
grep -q '^keypaste-app: Argon2 derived natively by ' <<<"$selftest" || die "the app derived Argon2 in managed code: the system libargon2 did not load"
for file in /usr/share/applications/com.keypaste.app.desktop /usr/share/applications/com.keypaste.app.links.desktop \
  /usr/share/icons/hicolor/256x256/apps/com.keypaste.app.png /usr/share/metainfo/com.keypaste.app.appdata.xml; do
  [ -f "$file" ] || die "the package installed no $file"
done

# The answer about the latest version needs the real dl.keypaste.com, which this container hides; how this copy was
# installed does not.
update="$(keypaste update --json 2>/dev/null || true)"
printf '%s\n' "$update"
grep -q "\"installed_by\": *\"$installed_by\"" <<<"$update" || die "keypaste update does not say $installed_by installed this copy"

files_gone() {
  local file left=0
  while IFS= read -r file; do
    [ -n "$file" ] && [ "$file" != / ] || continue
    # Shared folders such as /usr/share/applications stay for other packages; only keypaste's own files must go.
    if [ -e "$file" ] && [ ! -d "$file" ]; then echo "::error::removal left $file" >&2; left=1; fi
  done <<<"$files"
  [ ! -e /usr/lib/keypaste ] || { echo "::error::removal left /usr/lib/keypaste" >&2; left=1; }
  [ "$left" -eq 0 ] || die "removing the $kind left files it installed"
}

# A published version may be older than the removal of keypaste itself. Installed again after it, the package goes on to
# the removal by hand.
if [ "$public" = false ]; then
  register keypaste "$(readlink -f "$(command -v keypaste-app)")"
  uninstall_whole keypaste
  hash -r
  unregistered
  home_removed
  files_gone
  case "$kind" in
    deb) [ ! -e "$KEYRING" ] && [ ! -e /etc/apt/sources.list.d/keypaste.sources ] || die "keypaste uninstall left apt's source or key"
      if dpkg -s keypaste >/dev/null 2>&1; then die "dpkg still knows keypaste after keypaste uninstall"; fi ;;
    rpm) [ ! -e /etc/yum.repos.d/keypaste.repo ] || die "keypaste uninstall left dnf's repository"
      if rpm -q keypaste >/dev/null 2>&1; then die "rpm still knows keypaste after keypaste uninstall"; fi ;;
  esac
  trashed="/root/.local/share/Trash/files/keypaste settings and activity log"
  [ -d "$trashed" ] || die "keypaste uninstall put nothing of ~/.keypaste in the Trash"
  rm -r "$trashed" "/root/.local/share/Trash/info/$(basename "$trashed").trashinfo"

  add_source
  case "$kind" in
    deb) apt-get update -qq; apt-get install -y -qq --no-install-recommends keypaste ;;
    rpm) dnf install -y -q keypaste ;;
  esac
fi

register keypaste "$(readlink -f "$(command -v keypaste-app)")"
keypaste uninstall --yes || die "keypaste uninstall failed before removing the $kind"
case "$kind" in
  deb) apt-get purge -y -qq keypaste ;;
  rpm) dnf remove -y -q keypaste ;;
esac
unregistered
files_gone

# This container's certificate for its origin is the harness's, not keypaste's: withdrawn through the system's own tool,
# every copy the trust store derived from it goes too, such as Fedora's directory-hash file named after its subject.
if [ "$public" = false ]; then
  case "$kind" in
    deb) rm /usr/local/share/ca-certificates/dl.keypaste.com.crt && update-ca-certificates --fresh >/dev/null ;;
    rpm) rm /etc/pki/ca-trust/source/anchors/dl.keypaste.com.crt && update-ca-trust ;;
  esac
fi

# What may stay: keypaste's own folder, the first original of the AI tool's file, the source and key added by hand and
# the package manager's copies of that source's metadata and downloads.
kept='^(/root/\.keypaste(/.*)?|/root/\.cursor/mcp\.json\.keypaste-backup'
kept="$kept|/etc/apt/sources\.list\.d/keypaste\.sources|$KEYRING|/var/lib/apt/lists/dl\.keypaste\.com_.*|/var/cache/apt/archives/keypaste_.*"
kept="$kept|/etc/yum\.repos\.d/keypaste\.repo|/var/cache/(dnf|libdnf5)/keypaste-.*)$"
stray="$(find /root /etc /usr /opt /var/lib /var/cache -xdev -iname '*keypaste*' 2>/dev/null | grep -Ev "$kept" || true)"
[ -z "$stray" ] || die "keypaste uninstall and then removing the $kind left: $(tr '\n' ' ' <<<"$stray")"

system="$(sed -n 's/^PRETTY_NAME="\{0,1\}\([^"]*\)"\{0,1\}$/\1/p' /etc/os-release)"
if [ "$public" = true ]; then
  echo "$package on $system: installed by $installed_by through the live signed repository with its dependencies; reports $binary_version, passes --selftest with native Argon2, says $installed_by updates it, and removes every file it installed; keypaste uninstall first leaves only ~/.keypaste and the source and key."
else
  echo "$(basename "$package") on $system: refused once its signed metadata changed, then installed by $installed_by through the signed repository with its dependencies; reports $binary_version, passes --selftest with native Argon2, says $installed_by updates it, and removes every file it installed; keypaste uninstall answered in a terminal removes the package, its source and key and keypaste's own files in ~/.keypaste, and with --yes before the package manager leaves only ~/.keypaste and the source and key."
fi
