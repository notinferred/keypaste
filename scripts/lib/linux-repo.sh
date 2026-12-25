# shellcheck shell=bash
# Checks the signer and the publisher of keypaste's apt and dnf repository share, sourced by sign-linux-repo.sh and
# publish-linux-repo.sh, so the computer that signs and the runner that uploads refuse the same things in the same words.
# Each function fails through the caller's die.

# The app's Linux RIDs whose .deb and .rpm the one repository serves, as release-targets.json declares them.
linux_repo_rids() { # linux_repo_rids <definition>
  jq -r '.components.app.targets[] | select([.packages[]? | select(.kind == "deb")] | length > 0) | .rid' "$1" | tr -d '\r'
}

# A RID's architecture as apt and as rpm name it.
linux_repo_arches() { # linux_repo_arches <rid>
  case "$1" in
    linux-x64) echo 'amd64 x86_64' ;;
    linux-arm64) echo 'arm64 aarch64' ;;
    *) die "no .deb or .rpm architecture for $1" ;;
  esac
}

linux_repo_package_name() { # linux_repo_package_name <definition> <kind> <rid> <version>
  local name
  # shellcheck disable=SC2016 # jq expands these variables.
  name="$(jq -r --arg kind "$2" --arg rid "$3" '[.components.app.targets[] | select(.rid == $rid) | .packages[] | select(.kind == $kind)] | if length == 1 then .[0].pattern else empty end' "$1" \
    | tr -d '\r' | sed -e "s/{version}/$4/g" -e "s/{rid}/$3/g")"
  [ -n "$name" ] || die "$1 does not declare exactly one $2 package for app/$3"
  printf '%s\n' "$name"
}

linux_repo_metadata() {
  command -v python3 >/dev/null 2>&1 || die "no python3; the apt and dnf indexes cannot be checked"
  python3 -I -S "$ROOT/scripts/lib/linux-repo-metadata.py" "$@" || die "the Linux repository metadata did not verify"
}

# CI requires the current set of files. A published release has exactly the set verified for its tag by verify-provenance.sh.
linux_repo_check_packages() { # linux_repo_check_packages <definition> <version> <repository> <built|published> <deb-or-rpm>...
  local definition="$1" version="$2" repository="$3" mode="$4" pkgversion rid deb_arch rpm_arch deb_name rpm_name file deb rpm count=0
  local args=("$3" "$2")
  shift 4
  if [ "$mode" = built ]; then
    command -v dpkg-deb >/dev/null 2>&1 || die "no dpkg-deb; the .debs cannot be read"
    pkgversion="$("$ROOT/scripts/build-linux-packages.sh" --package-version "$version")"
  fi
  for rid in $(linux_repo_rids "$definition"); do
    read -r deb_arch rpm_arch <<<"$(linux_repo_arches "$rid")"
    deb_name="$(linux_repo_package_name "$definition" deb "$rid" "$version")"
    rpm_name="$(linux_repo_package_name "$definition" rpm "$rid" "$version")"
    deb='' rpm=''
    for file in "$@"; do
      case "${file##*/}" in
        "$deb_name") deb="$file" ;;
        "$rpm_name") rpm="$file" ;;
      esac
    done
    if [ "$mode" = published ] && [ -z "$deb$rpm" ]; then continue; fi
    [ -f "$deb" ] && [ -f "$rpm" ] || die "expected both $deb_name and $rpm_name"
    if [ "$mode" = built ]; then
      [ "$(dpkg-deb -f "$deb" Architecture)" = "$deb_arch" ] || die "$deb_name is not for $deb_arch"
      [ "$(sed -n 's/^Version: //p' "$repository/dists/stable/main/binary-$deb_arch/Packages")" = "$pkgversion-1" ] \
        || die "binary-$deb_arch's Packages does not name keypaste $pkgversion-1"
    fi
    args+=("$deb_arch" "$deb" "$rpm_arch" "$rpm")
    count=$((count + 2))
  done
  [ "$count" -gt 0 ] && [ "$count" -eq "$#" ] || die "expected one .deb and .rpm per Linux target"
  linux_repo_metadata "${args[@]}"
}

# Each architecture's apt indexes under <root>, relative to it, sorted.
linux_repo_indexes() { # linux_repo_indexes <root>
  (cd "$1" && find dists/stable/main -mindepth 2 -maxdepth 2 -path 'dists/stable/main/binary-*/Packages*' -type f | LC_ALL=C sort)
}

# The release's repository archive, with its unsigned metadata, as release-targets.json names it. One archive serves
# every CPU's packages and keeps the linux-x64 name it has had since its first release.
linux_repo_archive() { # linux_repo_archive <definition> <version>
  linux_repo_package_name "$1" repository linux-x64 "$2"
}

# A version the definition records published for the app and advertised; the repository carries no other.
linux_repo_require_advertised() { # linux_repo_require_advertised <definition> <version>
  [[ "$2" =~ ^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$ ]] \
    || die "$2 is not a release version; the repository carries releases only, never a prerelease"
  # shellcheck disable=SC2016 # jq expands these variables, not bash.
  [ "$(jq -r --arg v "$2" '[.published[] | select(.version == $v and .component == "app" and .advertised == true)] | length' "$1" | tr -d '\r')" -ge 1 ] \
    || die "$1 does not record $2 published for the app and advertised"
}

# The release as published, attested by release.yml for its tag, with its unsigned metadata unpacked into <work>.
linux_repo_fetch() { # linux_repo_fetch <root> <definition> <version> <work>
  local archive
  archive="$(linux_repo_archive "$2" "$3")"
  KEYPASTE_RELEASE_DEFINITION="$2" bash "$1/scripts/verify-provenance.sh" --component app "$3" "$4/release" >&2
  [ -f "$4/release/$archive" ] || die "the published release holds no $archive"
  tar -xzf "$4/release/$archive" -C "$4" dists rpm keypaste.sources keypaste.repo
  [ ! -e "$4/dists/stable/InRelease" ] && [ ! -e "$4/dists/stable/Release.gpg" ] && [ ! -e "$4/rpm/repodata/repomd.xml.asc" ] \
    || die "$archive already carries a signature"
  linux_repo_check_packages "$2" "$3" "$4" published "$4/release/"*.deb "$4/release/"*.rpm
}

# Only forward: the live Packages names an earlier version, or there is none yet. With "same", the version the live
# Packages names may be this one, so a publication that stopped part way can run again; no older one is ever accepted,
# since older metadata keeps its valid signature for good. Only a 404 means there is none; any other failure is no answer.
# amd64's Packages is read for the live version, since every release carries amd64 and each index names the same one.
linux_repo_require_forward() { # linux_repo_require_forward <origin> <version> <work> <later|same>
  local status live
  status="$(curl -sS -H 'Cache-Control: no-cache' -o "$3/live-Packages" -w '%{http_code}' "$1/dists/stable/main/binary-amd64/Packages")" \
    || die "$1 did not answer for the live Packages; refusing without a verified answer"
  if [ "$status" = 200 ]; then
    live="$(sed -n 's|^Filename: v\([0-9.]*\)/.*|\1|p' "$3/live-Packages" | head -n 1)"
    [ -n "$live" ] || die "the live Packages names no version; refusing without a verified answer"
    [ "$live" != "$2" ] || [ "$4" = same ] || die "the live repository already carries $2"
    [ "$(printf '%s\n%s\n' "$live" "$2" | sort -V | tail -n 1)" = "$2" ] || die "the live repository carries $live, later than $2"
    echo "the live repository carries $live; moving it to $2" >&2
  elif [ "$status" = 404 ]; then
    echo "no live repository yet; publishing the first, $2" >&2
  else
    die "$1 answered $status for the live Packages; refusing without a verified answer"
  fi
}

# Each signature verifies with <public-key> alone and covers exactly the metadata in <work>: InRelease's signed text is
# Release as clear-signing carries it, without trailing blanks, so an InRelease signed over another Release is refused.
linux_repo_verify_signatures() { # linux_repo_verify_signatures <public-key> <work>
  local keyring="$2/verify-keyring.gpg"
  gpg --batch --dearmor < "$1" > "$keyring"
  gpgv --keyring "$keyring" "$2/dists/stable/Release.gpg" "$2/dists/stable/Release" 2>/dev/null || die "Release.gpg does not verify"
  gpgv --keyring "$keyring" "$2/rpm/repodata/repomd.xml.asc" "$2/rpm/repodata/repomd.xml" 2>/dev/null || die "repomd.xml.asc does not verify"
  gpgv --keyring "$keyring" --output - "$2/dists/stable/InRelease" 2>/dev/null > "$2/inrelease-text" || die "InRelease does not verify"
  sed -e 's/[[:blank:]]*$//' "$2/dists/stable/Release" | cmp -s - "$2/inrelease-text" || die "InRelease signs another Release than this release's"
  rm -f "$keyring" "$2/inrelease-text"
}

# apt's Release over dists/stable's indexes, with the fields keypaste's repository has always carried, dated now, naming
# the architectures it holds indexes for.
linux_repo_write_release() { # linux_repo_write_release <dists/stable folder>
  local architectures
  architectures="$(find "$1/main" -mindepth 1 -maxdepth 1 -type d -name 'binary-*' | sed 's|.*/binary-||' | LC_ALL=C sort | tr '\n' ' ' | sed 's/ $//')"
  [ -n "$architectures" ] || die "$1 holds no binary-<arch> indexes"
  apt-ftparchive \
    -o APT::FTPArchive::Release::Origin=keypaste -o APT::FTPArchive::Release::Label=keypaste \
    -o APT::FTPArchive::Release::Suite=stable -o APT::FTPArchive::Release::Codename=stable \
    -o APT::FTPArchive::Release::Architectures="$architectures" -o APT::FTPArchive::Release::Components=main \
    release "$1" > "$1.Release"
  mv "$1.Release" "$1/Release"
}

# The release a withdrawal moves the repository back to: the live repository names a later version that the definition
# no longer advertises, and <version> is the last known good, the highest version advertised for the app.
linux_repo_require_back_to() { # linux_repo_require_back_to <origin> <definition> <version> <work> <root>
  local status live good
  status="$(curl -sS -H 'Cache-Control: no-cache' -o "$4/live-Packages" -w '%{http_code}' "$1/dists/stable/main/binary-amd64/Packages")" \
    || die "$1 did not answer for the live Packages; refusing without a verified answer"
  [ "$status" = 200 ] || die "$1 answered $status for the live Packages; there is no live repository to move back"
  live="$(sed -n 's|^Filename: v\([0-9.]*\)/.*|\1|p' "$4/live-Packages" | head -n 1)"
  [ -n "$live" ] || die "the live Packages names no version; refusing without a verified answer"
  [ "$live" != "$3" ] && [ "$(printf '%s\n%s\n' "$live" "$3" | sort -V | tail -n 1)" = "$live" ] \
    || die "the live repository carries $live, not a version later than $3, so there is nothing to move back from"
  # shellcheck disable=SC2016 # jq expands these variables, not bash.
  [ "$(jq -r --arg v "$live" '[.published[] | select(.version == $v and .component == "app" and .advertised == true)] | length' "$2" | tr -d '\r')" = 0 ] \
    || die "$2 still advertises $live; withdraw it there first"
  good="$(jq '{published: [.published[] | select(.component == "app")]}' "$2" | jq -f "$5/scripts/lib/advertised-release.jq" | jq -r '.version // empty' | tr -d '\r')"
  [ "$good" = "$3" ] || die "$3 is not the last known good; the definition's is ${good:-none}"
  echo "the live repository carries $live, withdrawn; moving it back to $3" >&2
}

# A move back must keep the same packages and advance both the apt date and dnf revision to rule out a replay.
linux_repo_check_rebuilt() { # linux_repo_check_rebuilt <published> <rebuilt>
  local index was now
  [ "$(linux_repo_indexes "$1")" = "$(linux_repo_indexes "$2")" ] || die "the rebuilt metadata holds other architectures' indexes than the published one"
  for index in $(linux_repo_indexes "$1") keypaste.sources keypaste.repo; do
    cmp -s "$1/$index" "$2/$index" || die "the rebuilt $index is not the published one"
  done
  was="$(linux_repo_release_date "$1")" now="$(linux_repo_release_date "$2")"
  if [ -z "$was" ] || [ -z "$now" ] || [ "$now" -le "$was" ]; then die "the rebuilt Release is not dated later than the published one"; fi
  linux_repo_metadata --rebuilt "$1" "$2"
}

linux_repo_check_served_primary() { # linux_repo_check_served_primary <origin> <work>
  local key
  key="$(linux_repo_metadata --primary "$2")" || die "could not verify the dnf primary index"
  curl -fsS -H 'Cache-Control: no-cache' -o "$2/served-primary" "$1/$key" || die "$1/$key is not served"
  cmp -s "$2/served-primary" "$2/$key" || die "$1/$key is not the verified dnf primary index"
}

linux_repo_release_date() { # a Release's Date, in seconds since 1970
  local date
  date="$(sed -n 's/^Date: //p' "$1/dists/stable/Release" | head -n 1)"
  [ -n "$date" ] || return 0
  # BSD date uses distinct formats for apt's numeric +0000 and named UTC zones.
  LC_ALL=C date -u -d "$date" +%s 2>/dev/null \
    || LC_ALL=C date -u -j -f '%a, %d %b %Y %H:%M:%S %z' "$date" +%s 2>/dev/null \
    || LC_ALL=C date -u -j -f '%a, %d %b %Y %H:%M:%S %Z' "$date" +%s
}
