#!/usr/bin/env python3
"""The window the macOS disk image opens in: keypaste.app on the left, Applications on the right, an arrow
between them and one line saying what to do, over a background in the app's light surface colours.

The geometry lives here once, for both of its uses:

    python scripts/macos-dmg-window.py background
        Renders packaging/macos/dmg-background.tiff, the background at 1x and 2x combined by tiffutil so a
        Retina screen draws it sharp. Needs Pillow and macOS's tiffutil; run it after changing the art, and
        commit the TIFF.

    python3 -I scripts/macos-dmg-window.py layout <volume> <library-dir>...
        Writes <volume>/.DS_Store, which Finder reads for the window's size, background and icon positions.
        The volume must be mounted, since the background is referred to by an alias of the file on it.
        build-macos-dmg.sh runs this with the pinned ds_store and mac_alias it unpacks in <library-dir>.
"""

import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
BACKGROUND = ROOT / "packaging" / "macos" / "dmg-background.tiff"
# Where build-macos-dmg.sh puts the background on the volume; a dot keeps it out of Finder's window.
BACKGROUND_ON_VOLUME = ".background/background.tiff"
# The notinferred icons library's interface drawings (third_party/notinferred-icons/UPSTREAM.md), which the app draws its icons from.
ICONS = ROOT / "third_party" / "notinferred-icons" / "interface"

WIDTH, HEIGHT = 600, 380
ICON_SIZE = 128
LABEL_SIZE = 13
# Finder places each icon by its centre; its name sits below it.
APP = (150, 170)
APPLICATIONS = (450, 170)
INSTRUCTION = "Drag keypaste to Applications to install"
INSTRUCTION_BASELINE = 322
INSTRUCTION_SIZE = 15
ARROW_BOX = 64
SUPERSAMPLE = 4

# Light, since Finder draws the icons' names black on a background picture in either appearance. From
# src/Keypaste.Desktop/Theme/Tokens/Tokens.axaml's light theme: KpBgPanel, KpTextSecondary and KpBorderControl.
SURFACE = (0xF5, 0xF5, 0xF7)
TEXT = "#515154"
ARROW = "#86868B"
# The desktop draws words in the interface face, Helvetica Neue on macOS, so the installer window matches the app.
FONT = "/System/Library/Fonts/HelveticaNeue.ttc"


def icon_polylines(name):
    """The icon's paths as polylines on the library's 24-unit grid; its arrows use only M, L, H and V."""
    import re
    import xml.etree.ElementTree as ET

    lines = []
    for path in ET.parse(ICONS / f"{name}.svg").getroot().iter("{http://www.w3.org/2000/svg}path"):
        tokens = re.findall(r"[MmLlHhVv]|-?[0-9.]+", path.get("d"))
        x = y = 0.0
        command, index = None, 0
        while index < len(tokens):
            if tokens[index].isalpha():
                command = tokens[index]
                index += 1
            arity = 2 if command in "MmLl" else 1
            values = [float(token) for token in tokens[index:index + arity]]
            index += arity
            relative = command.islower()
            if command in "MmLl":
                x, y = (x + values[0], y + values[1]) if relative else values
            elif command in "Hh":
                x = x + values[0] if relative else values[0]
            else:
                y = y + values[0] if relative else values[0]
            if command in "Mm":
                lines.append([(x, y)])
                command = "l" if relative else "L"
            else:
                lines[-1].append((x, y))
    return lines


def render(scale):
    """The background at the given scale, as a Pillow image, drawn SUPERSAMPLE times larger and reduced so edges are smooth."""
    from PIL import Image, ImageDraw, ImageFont

    pixels = scale * SUPERSAMPLE
    image = Image.new("RGB", (WIDTH * pixels, HEIGHT * pixels), SURFACE)
    draw = ImageDraw.Draw(image)

    # The library's arrow-right, its 24-unit grid scaled uniformly to ARROW_BOX and centred between the icons; its 1.6-unit
    # stroke, round caps and round joins scale with it.
    unit = ARROW_BOX / 24 * pixels
    left = ((APP[0] + APPLICATIONS[0]) / 2 - ARROW_BOX / 2) * pixels
    top = (APP[1] - ARROW_BOX / 2) * pixels
    radius = 0.8 * unit
    for line in icon_polylines("arrow-right"):
        points = [(left + x * unit, top + y * unit) for x, y in line]
        draw.line(points, fill=ARROW, width=round(2 * radius))
        for px, py in points:
            draw.ellipse([px - radius, py - radius, px + radius, py + radius], fill=ARROW)

    font = ImageFont.truetype(FONT, INSTRUCTION_SIZE * pixels, index=0)
    draw.text((WIDTH * pixels / 2, INSTRUCTION_BASELINE * pixels), INSTRUCTION, font=font, fill=TEXT, anchor="ms")
    return image.resize((WIDTH * scale, HEIGHT * scale), Image.LANCZOS)


def background():
    import subprocess
    import tempfile

    with tempfile.TemporaryDirectory() as work:
        one, two = Path(work) / "background.png", Path(work) / "background@2x.png"
        render(1).save(one, dpi=(72, 72))
        render(2).save(two, dpi=(144, 144))
        subprocess.run(["/usr/bin/tiffutil", "-cathidpicheck", one, two, "-out", BACKGROUND], check=True)
    print(BACKGROUND)


def layout(volume, libraries):
    sys.path[:0] = libraries
    from ds_store import DSStore
    from mac_alias import Alias

    volume = Path(volume)
    picture = volume / BACKGROUND_ON_VOLUME
    if not picture.is_file():
        sys.exit(f"no background at {picture}")
    # Finder sizes the window from its bounds, so the background fills it exactly; the origin is where it opens.
    bounds = "{{200, 120}, {%d, %d}}" % (WIDTH, HEIGHT)
    browser = {
        "WindowBounds": bounds,
        "ShowStatusBar": False, "ShowToolbar": False, "ShowPathbar": False, "ShowTabView": False,
        "ShowSidebar": False, "ContainerShowSidebar": False, "SidebarWidth": 0, "PreviewPaneVisibility": False,
    }
    icons = {
        "viewOptionsVersion": 1,
        "backgroundType": 2,
        "backgroundImageAlias": Alias.for_file(str(picture)).to_bytes(),
        "backgroundColorRed": SURFACE[0] / 255, "backgroundColorGreen": SURFACE[1] / 255,
        "backgroundColorBlue": SURFACE[2] / 255,
        "arrangeBy": "none",
        "gridOffsetX": 0.0, "gridOffsetY": 0.0, "gridSpacing": 100.0,
        "iconSize": float(ICON_SIZE), "textSize": float(LABEL_SIZE), "labelOnBottom": True,
        "showIconPreview": False, "showItemInfo": False,
        "scrollPositionX": 0.0, "scrollPositionY": 0.0,
    }
    with DSStore.open(str(volume / ".DS_Store"), "w+") as store:
        store["."]["vSrn"] = ("long", 1)
        store["."]["bwsp"] = browser
        store["."]["icvp"] = icons
        store["."]["icvl"] = (b"type", b"icnv")
        store["keypaste.app"]["Iloc"] = APP
        store["Applications"]["Iloc"] = APPLICATIONS


if __name__ == "__main__":
    if sys.argv[1:] == ["background"]:
        background()
    elif len(sys.argv) >= 4 and sys.argv[1] == "layout":
        layout(sys.argv[2], sys.argv[3:])
    else:
        sys.exit(__doc__)
