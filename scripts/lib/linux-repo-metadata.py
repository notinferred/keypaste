"""Check the apt and dnf indexes against the packages or the published repository they replace."""

from collections import Counter
import gzip
import hashlib
from pathlib import Path
import re
import sys
import xml.etree.ElementTree as ET
import zlib


REPO = "{http://linux.duke.edu/metadata/repo}"
COMMON = "{http://linux.duke.edu/metadata/common}"
BASE = "{http://www.w3.org/XML/1998/namespace}base"


def require(condition, reason):
    if not condition:
        raise ValueError(reason)


def sha256(path):
    digest = hashlib.sha256()
    with path.open("rb") as stream:
        for chunk in iter(lambda: stream.read(1024 * 1024), b""):
            digest.update(chunk)
    return digest.hexdigest()


def field(text, name):
    values = re.findall(rf"^{name}:.*$", text, re.MULTILINE | re.IGNORECASE)
    require(len(values) == 1 and values[0].startswith(f"{name}: "), f"expected one {name} field")
    return values[0][len(name) + 2:]


def deb_records(root):
    stable = root / "dists/stable"
    release = (stable / "Release").read_text()
    require(field(release, "Suite") == "stable", "Release does not name the suite stable")
    folders = sorted((stable / "main").glob("binary-*"))
    arches = [folder.name[len("binary-"):] for folder in folders]
    require(arches and field(release, "Architectures") == " ".join(arches),
            "Release does not name exactly the indexed architectures")
    hashes = re.findall(r"^SHA256:[ \t]*\n((?: [^\n]*(?:\n|$))+)", release, re.MULTILINE)
    require(len(hashes) == 1, "expected one SHA256 section in Release")
    entries = [row.split() for row in hashes[0].splitlines()]
    require(all(len(row) == 3 for row in entries), "invalid SHA256 entry in Release")
    for folder, arch in zip(folders, arches):
        packages = folder / "Packages"
        compressed = folder / "Packages.gz"
        for index in (packages, compressed):
            name = index.relative_to(stable).as_posix()
            matches = [row for row in entries if row[2] == name]
            require(matches == [[sha256(index), str(index.stat().st_size), name]], f"Release does not hash {name}")
        data = packages.read_bytes()
        require(gzip.decompress(compressed.read_bytes()) == data, f"binary-{arch}'s Packages.gz is not its Packages")
        text = data.decode().strip("\n")
        require("\n\n" not in text and field(text, "Package") == "keypaste", f"expected only keypaste in binary-{arch}")
        require(field(text, "Architecture") == arch, f"wrong Architecture in binary-{arch}'s Packages")
        yield "deb", arch, field(text, "Filename"), field(text, "SHA256")


def one(element, tag):
    matches = element.findall(tag)
    require(len(matches) == 1, f"expected one {tag} in {element.tag}")
    return matches[0]


def read_repomd(root):
    index = ET.parse(root / "rpm/repodata/repomd.xml").getroot()
    require(index.tag == REPO + "repomd", "invalid repomd.xml")
    return index


def revision(root):
    node = one(read_repomd(root), REPO + "revision")
    require(len(node) == 0 and re.fullmatch("[0-9]+", node.text or ""),
            "expected a numeric dnf revision in repomd.xml")
    return int(node.text)


def read_primary(root):
    repomd = read_repomd(root)
    primary = one(repomd, REPO + "data[@type='primary']")
    location = one(primary, REPO + "location")
    path = location.get("href", "")
    require(re.fullmatch(r"repodata/(?:[\w.-]+-)?primary\.xml\.gz", path)
            and all(BASE not in node.attrib for node in (repomd, primary, location)),
            "invalid primary location in repomd.xml")
    compressed = (root / "rpm" / path).read_bytes()
    checksum = one(primary, REPO + "checksum")
    require(checksum.get("type") == "sha256" and checksum.text == hashlib.sha256(compressed).hexdigest(),
            f"repomd.xml does not hash {path} by SHA-256")
    data = gzip.decompress(compressed)
    if primary.find(REPO + "open-checksum") is not None:
        checksum = one(primary, REPO + "open-checksum")
        require(checksum.get("type") == "sha256" and checksum.text == hashlib.sha256(data).hexdigest(),
                f"repomd.xml does not hash the contents of {path}")

    return f"rpm/{path}", data


def rpm_records(root):
    _, data = read_primary(root)
    metadata = ET.fromstring(data)
    require(metadata.tag == COMMON + "metadata" and len(metadata) > 0
            and metadata.get("packages") == str(len(metadata)), "wrong package count in primary.xml")
    for package in metadata:
        require(package.tag == COMMON + "package" and package.get("type") == "rpm"
                and one(package, COMMON + "name").text == "keypaste", "unexpected package in primary.xml")
        arch = one(package, COMMON + "arch").text
        location = one(package, COMMON + "location")
        checksum = one(package, COMMON + "checksum")
        require(arch and location.get(BASE) and location.get("href"), "missing RPM architecture or location")
        require(checksum.get("type") == "sha256" and checksum.get("pkgid") == "YES"
                and re.fullmatch("[0-9a-f]{64}", checksum.text or ""),
                "expected a SHA-256 package ID in primary.xml")
        yield "rpm", arch, location.get(BASE), location.get("href"), checksum.text


def records(root):
    # Rebuilding can reorder packages. A duplicate record must still count twice.
    return Counter([*deb_records(root), *rpm_records(root)])


def expected(version, packages):
    require(packages and len(packages) % 4 == 0, "expected architecture and file for each .deb and .rpm")
    for i in range(0, len(packages), 4):
        apt_arch, deb, rpm_arch, rpm = packages[i:i + 4]
        yield "deb", apt_arch, f"v{version}/{Path(deb).name}", sha256(Path(deb))
        yield "rpm", rpm_arch, f"https://dl.keypaste.com/v{version}/", Path(rpm).name, sha256(Path(rpm))


if __name__ == "__main__":
    try:
        if sys.argv[1] == "--primary":
            path, _ = read_primary(Path(sys.argv[2]))
            print(path)
            sys.exit(0)
        if sys.argv[1] == "--rebuilt":
            published, rebuilt = Path(sys.argv[2]), Path(sys.argv[3])
            require(revision(rebuilt) > revision(published),
                    "the rebuilt dnf revision is not later than the published one")
            wanted = records(published)
            actual = records(rebuilt)
        else:
            wanted = Counter(expected(sys.argv[2], sys.argv[3:]))
            actual = records(Path(sys.argv[1]))
        if actual != wanted:
            raise ValueError(f"package indexes differ\nmissing {list((wanted - actual).elements())}"
                             f"\nunexpected {list((actual - wanted).elements())}")
    except (ValueError, OSError, EOFError, ET.ParseError, zlib.error) as error:
        sys.exit(f"Linux repository metadata: {error}")
