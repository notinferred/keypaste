#!/usr/bin/env bash
# Holds the built .deb and .rpm, and the one repository archive naming every CPU's, to what release-targets.json and
# packaging/linux declare.
#
# What it refuses of the packages, built on a runner of their own CPU:
#   - a file name other than the declared pattern expanded for this version and this machine's RID;
#   - a package not named keypaste, at another version or architecture, or without the glibc floor in its dependencies;
#   - a package with maintainer scripts: removal then takes away exactly the files the package installed;
#   - a /usr/lib/keypaste whose files differ from the staged payload, which verify-linux-appimage.sh holds the
#     AppImage's usr/bin to, so all three packages carry the same bytes;
#   - a /usr/bin/keypaste or /usr/bin/keypaste-app that is not a link to its program in /usr/lib/keypaste, a link handler
#     other than packaging/linux's, or a desktop entry other than the AppImage's less its AppImage line;
#   - a payload whose keypaste reports another version.
#
# What it refuses of the repository archive, with --repository:
#   - a file name other than the declared pattern, or a package given that is not a declared .deb or .rpm of this version;
#   - apt metadata whose binary-<arch>/Packages does not name each .deb at v<version>/ with its SHA-256, names another,
#     or whose Release does not hash every Packages and name exactly the .debs' architectures, and dnf metadata whose
#     repomd.xml does not hash the primary index naming exactly each .rpm by architecture, path and SHA-256;
#   - sources other than packaging/linux's, or a signature, which only sign-linux-repo.sh writes.
#
# Installing them is install-desktop.yml's job; this reads them as files.
#
# Usage: verify-linux-packages.sh <deb> <rpm> <version> <binary-version> <staged-payload-dir>
#        verify-linux-packages.sh --repository <repository.tar.gz> <version> <deb-or-rpm>...
#        verify-linux-packages.sh --selftest
# Environment: KEYPASTE_RELEASE_DEFINITION  the definition to read (default: release-targets.json)
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
readonly ROOT
readonly DEFINITION="${KEYPASTE_RELEASE_DEFINITION:-$ROOT/release-targets.json}"
readonly ID='com.keypaste.app'

die() { echo "::error::$*" >&2; exit 1; }
# shellcheck source=scripts/lib/linux-repo.sh
. "$ROOT/scripts/lib/linux-repo.sh"

if [ "${1:-}" = --selftest ]; then
  command -v python3 >/dev/null 2>&1 || die "no python3; the repository fixtures cannot be written"
  work="$(mktemp -d)"
  trap 'rm -rf "$work"' EXIT
  python3 -I -S "$ROOT/scripts/fixtures/linux-repo.py" "$work"
  # A fixture .deb holds its architecture alone, so the same checks run without dpkg on macOS.
  cat > "$work/dpkg-deb" <<'DPKG'
#!/usr/bin/env bash
[ "$1" = -f ] && [ "$3" = Architecture ] && cat "$2"
DPKG
  chmod +x "$work/dpkg-deb"
  archive="$work/keypaste-app-9.9.8-linux-x64-repository.tar.gz"
  check() {
    tar -czf "$archive" -C "$work/$1" dists rpm keypaste.sources keypaste.repo
    shift
    PATH="$work:$PATH" KEYPASTE_RELEASE_DEFINITION="$ROOT/release-targets.json" bash "$ROOT/scripts/verify-linux-packages.sh" \
      --repository "$archive" 9.9.8 "$@"
  }
  check published-both "$work/"*.rpm "$work/"*.deb
  if check published "$work/"*-x64.rpm "$work/"*-x64.deb > "$work/result" 2>&1; then
    die "accepted a build missing the arm64 packages"
  fi
  grep -q 'expected both .*linux-arm64.deb' "$work/result" || { cat "$work/result"; die "did not check for the missing packages"; }
  for case_name in wrong-apt-arch other-deb swap-arches swap-locations swap-digests missing extra duplicate wrong-base wrong-hash decoy two-primary; do
    if check "$case_name" "$work/"*.rpm "$work/"*.deb > "$work/result" 2>&1; then die "accepted $case_name"; fi
    grep -q 'Linux repository metadata:' "$work/result" || { cat "$work/result"; die "$case_name did not reach the metadata check"; }
  done
  echo "verify-linux-packages.sh checks both CPUs' records and the primary index repomd.xml names and hashes"
  exit 0
fi

if [ "${1:-}" = --repository ]; then
  [ $# -ge 4 ] || die "usage: verify-linux-packages.sh --repository <repository.tar.gz> <version> <deb-or-rpm>..."
  repository="$2" version="$3"
  shift 3
  [ -f "$repository" ] || die "no file at $repository"
  want="$(linux_repo_archive "$DEFINITION" "$version")"
  [ "$(basename "$repository")" = "$want" ] || die "the repository file is named $(basename "$repository"); the definition names it $want"
  work="$(mktemp -d)"
  trap 'rm -rf "$work"' EXIT
  mkdir -p "$work/repository"
  tar -xzf "$repository" -C "$work/repository"
  dists="$work/repository/dists/stable"
  [ -f "$dists/Release" ] || die "the repository archive holds no dists/stable/Release"
  [ ! -e "$dists/InRelease" ] && [ ! -e "$dists/Release.gpg" ] || die "the repository archive carries a signature, which only sign-linux-repo.sh writes"
  for source in keypaste.sources keypaste.repo; do
    cmp -s "$work/repository/$source" "$ROOT/packaging/linux/$source" || die "the repository archive's $source is not packaging/linux's"
  done
  grep -qx 'repo_gpgcheck=1' "$work/repository/keypaste.repo" || die "keypaste.repo does not turn on repo_gpgcheck"

  repodata="$work/repository/rpm/repodata"
  [ -f "$repodata/repomd.xml" ] || die "the repository archive holds no rpm/repodata/repomd.xml"
  [ ! -e "$repodata/repomd.xml.asc" ] || die "the repository archive carries a signature, which only sign-linux-repo.sh writes"
  linux_repo_check_packages "$DEFINITION" "$version" "$work/repository" built "$@"
  arches="$(sed -n 's/^Architectures: //p' "$dists/Release")"
  echo "$(basename "$repository") names $# packages at v$version/ for $arches, unsigned."
  exit 0
fi

# shellcheck source=scripts/lib/rid.sh
. "$ROOT/scripts/lib/rid.sh"
RID="$(host_rid)" || exit 1
readonly RID
read -r deb_arch rpm_arch <<<"$(linux_repo_arches "$RID")"

[ $# -eq 5 ] || die "usage: verify-linux-packages.sh <deb> <rpm> <version> <binary-version> <staged-payload-dir>"
deb="$1" rpm="$2" version="$3" binary_version="$4" payload="$5"
for file in "$deb" "$rpm"; do [ -f "$file" ] || die "no file at $file"; done
[ -d "$payload" ] || die "no staged payload at $payload"
for tool in dpkg-deb rpm rpm2cpio cpio; do command -v "$tool" >/dev/null 2>&1 || die "no $tool; the packages cannot be read"; done

for kind in deb rpm; do
  file="$deb"
  [ "$kind" = deb ] || file="$rpm"
  want="$(linux_repo_package_name "$DEFINITION" "$kind" "$RID" "$version")"
  [ "$(basename "$file")" = "$want" ] || die "the $kind file is named $(basename "$file"); the definition names it $want"
done

pkgversion="$("$ROOT/scripts/build-linux-packages.sh" --package-version "$version")"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

# Package records.
[ "$(dpkg-deb -f "$deb" Package)" = keypaste ] || die "the .deb is not the package keypaste"
[ "$(dpkg-deb -f "$deb" Version)" = "$pkgversion-1" ] || die "the .deb is version $(dpkg-deb -f "$deb" Version), not $pkgversion-1"
[ "$(dpkg-deb -f "$deb" Architecture)" = "$deb_arch" ] || die "the .deb is not for $deb_arch"
case ", $(dpkg-deb -f "$deb" Depends), " in *", libc6 (>= 2.39), "*) ;; *) die "the .deb does not depend on libc6 (>= 2.39)" ;; esac
[ "$(rpm -qp --queryformat '%{NAME} %{VERSION} %{RELEASE} %{ARCH}' "$rpm" 2>/dev/null)" = "keypaste $pkgversion 1 $rpm_arch" ] \
  || die "the .rpm is $(rpm -qp --queryformat '%{NAME} %{VERSION} %{RELEASE} %{ARCH}' "$rpm" 2>/dev/null), not keypaste $pkgversion 1 $rpm_arch"
grep -qxF 'glibc >= 2.39' <<<"$(rpm -qp --requires "$rpm" 2>/dev/null)" || die "the .rpm does not require glibc >= 2.39"

dpkg-deb --ctrl-tarfile "$deb" | tar -t | sed 's|^\./||; /^$/d' | sort > "$work/control"
printf '%s\n' control md5sums | diff - "$work/control" >&2 || die "the .deb carries control files beyond control and md5sums"
[ -z "$(rpm -qp --scripts "$rpm" 2>/dev/null)" ] || die "the .rpm carries scriptlets"

# Package contents.
mkdir -p "$work/deb" "$work/rpm"
dpkg-deb -x "$deb" "$work/deb"
# rpm2cpio reads the package before cpio changes folder, so a relative path still names it.
rpm2cpio "$rpm" | (cd "$work/rpm" && cpio -idm --quiet)

listing() { (cd "$1" && find . -type f -exec sha256sum {} + | sort -k2); }
expected_desktop="$work/$ID.desktop"
sed -e "s/{version}/$version/g" -e '/^X-AppImage-Version=/d' "$ROOT/packaging/linux/$ID.desktop" > "$expected_desktop"
for kind in deb rpm; do
  root="$work/$kind"
  diff <(listing "$payload") <(listing "$root/usr/lib/keypaste") > "$work/$kind.diff" \
    || { cat "$work/$kind.diff" >&2; die "the .$kind's /usr/lib/keypaste is not the staged payload"; }
  [ "$(readlink "$root/usr/bin/keypaste")" = /usr/lib/keypaste/keypaste ] || die "the .$kind's /usr/bin/keypaste is not a link to /usr/lib/keypaste/keypaste"
  [ "$(readlink "$root/usr/bin/keypaste-app")" = /usr/lib/keypaste/keypaste-app ] || die "the .$kind's /usr/bin/keypaste-app is not a link to /usr/lib/keypaste/keypaste-app"
  cmp -s "$root/usr/share/applications/$ID.desktop" "$expected_desktop" || die "the .$kind's desktop entry is not the AppImage's less its AppImage line"
  cmp -s "$root/usr/share/applications/$ID.links.desktop" "$ROOT/packaging/linux/$ID.links.desktop" || die "the .$kind's link handler is not packaging/linux's"
  [ -f "$root/usr/share/metainfo/$ID.appdata.xml" ] || die "the .$kind holds no AppStream record"
  [ -f "$root/usr/share/icons/hicolor/256x256/apps/$ID.png" ] && [ -f "$root/usr/share/icons/hicolor/scalable/apps/$ID.svg" ] \
    || die "the .$kind holds no icons"
done
reported="$("$work/deb/usr/lib/keypaste/keypaste" --version | tr -d '[:space:]')"
[ "$reported" = "$binary_version" ] || die "the packaged keypaste reports $reported, expected $binary_version"

echo "$(basename "$deb") and $(basename "$rpm"): keypaste $pkgversion for $deb_arch, $(listing "$payload" | wc -l | tr -d ' ') payload files byte-identical to the AppImage's, no maintainer scripts."
