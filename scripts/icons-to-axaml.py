#!/usr/bin/env python3
"""Converts the notinferred icons library's interface drawings into src/Keypaste.Desktop/Theme/Icons/Icons.axaml.

Each icon in ICONS or Theme/Icons/icon-meanings.json becomes a StreamGeometry keyed Icon.<id> on the library's 24-unit grid, and its small drawing, where the
library has one for 18 px and below, Icon.<id>.small. The geometry is an outline to be stroked, never filled: draw it
with Controls/KpIcon, which picks the small drawing by displayed size.

    python scripts/icons-to-axaml.py            # regenerate from ICONS below
    python scripts/icons-to-axaml.py id ...     # regenerate with extra icons added
"""

import hashlib
import json
import re
import sys
import xml.etree.ElementTree as ET
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
LIBRARY = ROOT / "third_party" / "notinferred-icons"
SOURCE = LIBRARY / "interface"
SMALL = LIBRARY / "small" / "interface"
SUMS = LIBRARY / "SHA256SUMS"
TARGET = ROOT / "src" / "Keypaste.Desktop" / "Theme" / "Icons" / "Icons.axaml"
# The icon each item kind and field type draws, shared with the design kit's generator.
MEANINGS = ROOT / "src" / "Keypaste.Desktop" / "Theme" / "Icons" / "icon-meanings.json"

ICONS = """
activity alert-triangle app-window arrow-down arrow-right arrow-up backspace bell book-open bot box braces bug calendar check
chevron-down chevron-left chevron-right chevron-up chevrons-up-down circle-check circle-dot clipboard-check clock copy cpu credit-card
database dice download ellipsis ethernet-port external-link eye eye-off file file-code file-down file-input file-key
file-lock-2 file-text file-up filter fingerprint folder folder-git-2 folder-input folder-open folder-pen folder-plus
folder-search globe hash history hourglass house id-card import inbox info key key-square laptop layers link
list-filter lock lock-open log-out mail menu minus moon network panel-left pencil play plug plus refresh-cw restore rotate-cw scan
search server settings sliders share-2 shield shield-check square-pen star sticky-note sun tag terminal ticket trash upload
return usb user users vault wifi x
""".split()

def verified():
    """Refuses to run unless every vendored file has the SHA-256 recorded from the pinned commit."""
    pinned = dict(reversed(line.split(maxsplit=1)) for line in SUMS.read_text(encoding="utf-8").splitlines())
    present = {str(f.relative_to(LIBRARY)) for f in LIBRARY.rglob("*") if f.is_file() and f.name not in ("SHA256SUMS", "UPSTREAM.md")}
    if present != set(pinned):
        sys.exit(f"vendored files differ from SHA256SUMS: {sorted(present ^ set(pinned))}")
    changed = [name for name, digest in pinned.items() if hashlib.sha256((LIBRARY / name).read_bytes()).hexdigest() != digest]
    if changed:
        sys.exit(f"vendored files changed since the pinned commit: {', '.join(sorted(changed))}")


NUMBER = re.compile(r"[-+]?(?:\d+\.?\d*|\.\d+)(?:[eE][-+]?\d+)?")
ARGS = {"m": 2, "l": 2, "h": 1, "v": 1, "c": 6, "s": 4, "q": 4, "t": 2, "a": 7, "z": 0}


def fmt(value):
    text = f"{value:.4f}".rstrip("0").rstrip(".")
    return "0" if text in ("", "-0") else text


def path_tokens(data):
    """Splits SVG path data, including arc flags written without separators ("a1 1 0 011 1")."""
    i, command, out = 0, None, []
    while i < len(data):
        ch = data[i]
        if ch.isspace() or ch == ",":
            i += 1
            continue
        if ch.isalpha():
            command = ch
            out.append(ch)
            i += 1
            count = 0
            continue
        if command is None:
            raise ValueError(f"number before a command in {data!r}")
        if command in "Mm" and count == 2:
            # Pairs after a moveto are line-tos; say so rather than rely on the parser knowing.
            command = "L" if command == "M" else "l"
            out.append(command)
            count = 0
        position = count % ARGS[command.lower()] if ARGS[command.lower()] else 0
        if command.lower() == "a" and position in (3, 4):
            out.append(ch)
            i += 1
        else:
            match = NUMBER.match(data, i)
            if not match:
                raise ValueError(f"cannot read {data[i:i + 12]!r}")
            out.append(fmt(float(match.group())))
            i = match.end()
        count += 1
    if out and out[0] == "m":
        out[0] = "M"
    return " ".join(out)


def geometry(source):
    """The drawing's path data on the library's 24 x 24 grid; every interface drawing is stroked paths alone, so anything else is refused."""
    svg = ET.fromstring(source.read_text(encoding="utf-8"))
    if svg.get("viewBox") != "0 0 24 24":
        raise ValueError(f"{source.name}: not on the 24 x 24 grid")
    figures = []
    for child in svg:
        tag = child.tag.split("}")[-1]
        if tag != "path":
            raise ValueError(f"{source.name}: unsupported element <{tag}>")
        figures.append(path_tokens(child.attrib["d"]))
    return " ".join(figures)


def main():
    verified()
    aliases = json.loads((LIBRARY / "interface-aliases.json").read_text(encoding="utf-8"))
    # A small drawing is used only where the library documents why it differs.
    notes = json.loads((LIBRARY / "small" / "notes.json").read_text(encoding="utf-8"))
    meanings = json.loads(MEANINGS.read_text(encoding="utf-8"))
    meant = {icon for table in ("kinds", "fieldTypes") for icon in meanings[table].values()}
    ids = sorted({aliases.get(name, name) for name in set(ICONS) | meant | set(sys.argv[1:])})
    missing = [name for name in ids if not (SOURCE / f"{name}.svg").exists()]
    if missing:
        sys.exit(f"not in the vendored interface family: {', '.join(missing)}")
    lines = [
        '<ResourceDictionary xmlns="https://github.com/avaloniaui"',
        '                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">',
        "",
        "  <!-- Generated by scripts/icons-to-axaml.py from third_party/notinferred-icons (AGPL-3.0-only). Do not edit;",
        "       add an id to the script and run it again. Stroke these with Controls/KpIcon. -->",
        "",
    ]
    small = 0
    for name in ids:
        lines.append(f'  <StreamGeometry x:Key="Icon.{name}">{geometry(SOURCE / f"{name}.svg")}</StreamGeometry>')
        if (SMALL / f"{name}.svg").exists():
            if f"interface/{name}" not in notes:
                sys.exit(f"small/interface/{name}.svg has no note in small/notes.json")
            lines.append(f'  <StreamGeometry x:Key="Icon.{name}.small">{geometry(SMALL / f"{name}.svg")}</StreamGeometry>')
            small += 1
    lines += ["", "</ResourceDictionary>", ""]
    with open(TARGET, "w", encoding="utf-8", newline="\n") as target:
        target.write("\n".join(lines))
    print(f"wrote {len(ids)} icons, {small} with a small drawing, to {TARGET.relative_to(ROOT)}")


if __name__ == "__main__":
    main()
