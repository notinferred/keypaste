#!/usr/bin/env python3
"""Writes the geometry BrandMark and BrandWordmark draw from the brand's own artwork.

Reads assets/brand/iris.svg, the Iris mark in one inherited colour, and assets/brand/wordmark.svg, the outlined
wordmark with its lettering and its square dot, and writes src/Keypaste.Desktop/Theme/Icons/BrandOutlines.axaml: each
mark's paths as written, and its full view box, so the clear space around the mark stays part of its size.

    python3 scripts/brand-outlines.py
"""

import xml.etree.ElementTree as ET
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
BRAND = ROOT / "assets" / "brand"
TARGET = ROOT / "src" / "Keypaste.Desktop" / "Theme" / "Icons" / "BrandOutlines.axaml"
SVG = "{http://www.w3.org/2000/svg}"


def read(name):
    """The file's view box and each path's fill and data."""
    root = ET.parse(BRAND / name).getroot()
    box = root.get("viewBox").split()
    return box, [(path.get("fill"), path.get("d")) for path in root.iter(f"{SVG}path")]


def geometry(key, d):
    # F1 is SVG's default nonzero fill rule; Avalonia's path markup otherwise fills even-odd.
    return f'  <StreamGeometry x:Key="{key}">F1 {d}</StreamGeometry>\n'


def view_box(key, box):
    return f'  <Rect x:Key="{key}">{",".join(box)}</Rect>\n'


def main():
    iris_box, iris = read("iris.svg")
    if len(iris) != 1 or iris[0][0] != "currentColor":
        raise SystemExit("iris.svg must be one path in currentColor")
    wordmark_box, wordmark = read("wordmark.svg")
    if len(wordmark) != 2:
        raise SystemExit("wordmark.svg must be two paths: the lettering, then the dot")

    TARGET.write_text(
        '<ResourceDictionary xmlns="https://github.com/avaloniaui"\n'
        '                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">\n\n'
        "  <!-- Written by scripts/brand-outlines.py from assets/brand/iris.svg and wordmark.svg; regenerate rather than edit.\n"
        "       Units are each file's own, and each view box keeps the mark's clear space. -->\n"
        + view_box("KpIrisViewBox", iris_box)
        + geometry("KpIrisGeometry", iris[0][1])
        + view_box("KpWordmarkViewBox", wordmark_box)
        + geometry("KpWordmarkInkGeometry", wordmark[0][1])
        + geometry("KpWordmarkDotGeometry", wordmark[1][1])
        + "\n</ResourceDictionary>\n",
        encoding="utf-8",
        newline="\n",
    )
    print(f"wrote {TARGET.relative_to(ROOT)}")


if __name__ == "__main__":
    main()
