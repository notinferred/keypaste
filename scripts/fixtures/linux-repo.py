"""Write tiny x64 and two-CPU repositories with independently changeable apt and dnf records."""

import gzip
from hashlib import sha256
from pathlib import Path
from shutil import copy
import sys


root = Path(sys.argv[1])
sources = Path(__file__).resolve().parents[2] / "packaging/linux"
published = "Tue, 01 Dec 2026 10:00:00 +0000"
later = "Wed, 09 Dec 2026 10:00:00 UTC"
targets = [("linux-x64", "amd64", "x86_64"), ("linux-arm64", "arm64", "aarch64")]


def fixture(case, date=later, cpus=targets, revision="10"):
    folder = root / case
    stable = folder / "dists/stable"
    repodata = folder / "rpm/repodata"
    repodata.mkdir(parents=True)
    for name in ("keypaste.repo", "keypaste.sources"):
        copy(sources / name, folder)
    architectures = " ".join(cpu[1] for cpu in cpus)
    release = f"Suite: stable\nDate: {date}\nArchitectures: {architectures}\nSHA256:\n"
    rpms = []
    for rid, apt_arch, rpm_arch in cpus:
        name = f"keypaste-app-9.9.8-{rid}"
        deb = root / f"{name}.deb"
        rpm = root / f"{name}.rpm"
        deb.write_text(apt_arch + "\n")
        rpm.write_text(rpm_arch + "\n")
        rpms.append([rpm_arch, rpm.name, sha256(rpm.read_bytes()).hexdigest()])
        index = stable / f"main/binary-{apt_arch}"
        index.mkdir(parents=True)
        arch = "amd64" if case == "wrong-apt-arch" else apt_arch
        path = "v9.9.7" if case == "other-deb" and apt_arch == "arm64" else "v9.9.8"
        data = (f"Package: keypaste\nVersion: 9.9.8-1\nArchitecture: {arch}\nFilename: {path}/{deb.name}\n"
                f"SHA256: {sha256(deb.read_bytes()).hexdigest()}\n\n").encode()
        for file, content in [("Packages", data), ("Packages.gz", gzip.compress(data, mtime=0))]:
            (index / file).write_bytes(content)
            release += f" {sha256(content).hexdigest()} {len(content):16} {(index / file).relative_to(stable).as_posix()}\n"
    (stable / "Release").write_text(release)

    swapped = {"swap-arches": 0, "swap-locations": 1, "swap-digests": 2}
    if case in swapped:
        field = swapped[case]
        rpms[0][field], rpms[1][field] = rpms[1][field], rpms[0][field]
    if case == "extra":
        rpms.append(rpms[0])
    if case == "missing":
        rpms.pop()
    if case == "duplicate":
        rpms[1] = rpms[0]
    if case == "later-both":
        rpms.reverse()
    base = "https://dl.keypaste.com/v9.9.7/" if case == "wrong-base" else "https://dl.keypaste.com/v9.9.8/"
    xml = f'<metadata xmlns="http://linux.duke.edu/metadata/common" packages="{len(rpms)}">\n'
    for arch, href, digest in rpms:
        xml += (f'<package type="rpm">\n<name>keypaste</name>\n<arch>{arch}</arch>\n'
                f'<checksum type="sha256" pkgid="YES">{digest}</checksum>\n'
                f'<location xml:base="{base}" href="{href}"/>\n</package>\n')
    xml += "</metadata>\n"
    if case == "decoy":
        (repodata / "a-primary.xml.gz").write_bytes(gzip.compress(xml.encode(), mtime=0))
        xml = xml.replace("aarch64", "x86_64")
    if case == "later-both":
        (repodata / "a-primary.xml.gz").write_bytes(gzip.compress(b"<metadata/>", mtime=0))
    data = gzip.compress(xml.encode(), mtime=0)
    (repodata / "b-primary.xml.gz").write_bytes(data)
    digest = "0" * 64 if case == "wrong-hash" else sha256(data).hexdigest()
    primary = (f'<data type="primary"><checksum type="sha256">{digest}</checksum>'
               f'<open-checksum type="sha256">{sha256(xml.encode()).hexdigest()}</open-checksum>'
               '<location href="repodata/b-primary.xml.gz"/></data>')
    if case == "two-primary":
        primary += primary
    number = f"<revision>{revision}</revision>" if revision is not None else ""
    if case == "two-revisions":
        number += number
    (repodata / "repomd.xml").write_text(f'<repomd xmlns="http://linux.duke.edu/metadata/repo">{number}{primary}</repomd>\n')


fixture("published", published, targets[:1], "9")
fixture("later", later, targets[:1])
fixture("published-both", published, revision="9")
fixture("same-date", published)
fixture("same-revision", revision="9")
fixture("older-revision", revision="8")
fixture("bad-revision", revision="10x")
fixture("bad-original", published, revision="none")
fixture("missing-revision", revision=None)
fixture("two-revisions")
for change in ("later-both", "other-deb", "wrong-apt-arch", "swap-arches", "swap-locations", "swap-digests",
               "missing", "extra", "duplicate", "wrong-base", "wrong-hash", "decoy", "two-primary"):
    fixture(change)
