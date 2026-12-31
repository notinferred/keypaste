#!/usr/bin/env python3
"""Renders every platform icon from the Iris mark, assets/brand/iris.svg, each on its platform's grid.

The mark is one master at every size, sized by its own box: an icon takes its space from where it sits, so the view box's clear
space, which a logo needs, is left out. Unboxed, the mark fills the canvas; on a tile it is 77% of the tile's width. Where the icon's
surroundings are unknown, as for an app icon in Windows' Explorer, Start and taskbar, a Linux launcher or the Dock, the mark
is light ink on keypaste's dark tile (DESIGN 1.8b's opaque export). A tray icon stays unboxed, light or dark ink, which
the running app picks from the system theme; macOS's menu bar takes a template image it inks itself. This writes

    src/Keypaste.Desktop/Assets/keypaste.ico             the app icon, PNG payloads at 16-256 px
    src/Keypaste.Desktop/Assets/keypaste-256.png         the app icon's tile alone, for Claude Desktop's extension
    src/Keypaste.Desktop/Assets/keypaste-tray-{light,dark}.ico   Windows' tray, PNG payloads at 16-64 px
    src/Keypaste.Desktop/Assets/keypaste-tray-{light,dark}.png   a Linux tray, 64 px
    src/Keypaste.Desktop/Assets/keypaste-menu-bar.png    macOS's menu bar template, black on transparent, 64 px
    packaging/linux/com.keypaste.app.svg and .png        the launcher icon on GNOME's grid
    packaging/macos/keypaste.icns                        the app icon on Apple's template, PNG payloads at 128-1024 px

Needs Pillow.

    python3 scripts/render-app-icon.py
"""

import io
import re
import struct
import xml.etree.ElementTree as ET
from pathlib import Path

from PIL import Image, ImageChops, ImageDraw, ImageFilter

ROOT = Path(__file__).resolve().parent.parent
IRIS = ROOT / "assets" / "brand" / "iris.svg"
ASSETS = ROOT / "src" / "Keypaste.Desktop" / "Assets"
LINUX_SVG = ROOT / "packaging" / "linux" / "com.keypaste.app.svg"
LINUX_PNG = LINUX_SVG.with_suffix(".png")
MACOS_ICNS = ROOT / "packaging" / "macos" / "keypaste.icns"

# The brand's light ink, and keypaste's window colour as the dark ink and the tile.
LIGHT_INK, DARK_INK, TILE = "#F2F2F0", "#03060C", "#03060C"
TILE_RADIUS = 15
MARK_ON_TILE = 0.77
SIZES = [16, 20, 24, 32, 40, 48, 64, 128, 256]
TRAY_SIZES = [16, 20, 24, 32, 40, 48, 64]
SUPERSAMPLE = 16
CURVE_STEPS = 24
ICNS_TYPES = {128: b"ic07", 256: b"ic08", 512: b"ic09", 1024: b"ic10"}
# Apple's macOS app icon template draws the tile at 824 of 1024 px with a 185.4 px radius, over a shadow 12 px down,
# blurred 28 px, of black at 50%, so the Dock and Finder show it at the size of its neighbours.
MACOS_TILE = 824 / 1024
MACOS_RADIUS = 185.4 / 824 * 64
MACOS_SHADOW = {"offset": 12 / 1024, "blur": 28 / 1024, "opacity": 0.5}
# GNOME's app icon template draws a square app icon at 104 of 128 px, centred.
LINUX_TILE = 104 / 128
SVG = "{http://www.w3.org/2000/svg}"


def iris():
    """The mark's path data and its contours on its 64-unit view box."""
    root = ET.parse(IRIS).getroot()
    if root.get("viewBox").split() != ["0", "0", "64", "64"]:
        raise SystemExit(f"{IRIS.name} must have the 64-unit view box")
    d = next(root.iter(f"{SVG}path")).get("d")
    return d, contours(d)


def contours(d):
    """The path's closed contours as point lists, each curve flattened; a command's numbers may repeat it, as SVG allows."""
    tokens = re.findall(r"[A-Za-z]|-?[0-9]*\.?[0-9]+", d)
    arity = {"M": 2, "L": 2, "H": 1, "V": 1, "Q": 4, "Z": 0}
    shapes, points, index, command = [], [], 0, None
    while index < len(tokens):
        if tokens[index].isalpha():
            command = tokens[index]
            index += 1
            if command not in arity:
                raise SystemExit(f"{IRIS.name} has a '{command}' segment; this renderer draws M, L, H, V, Q and Z")
            if command == "Z":
                shapes.append(points)
                points = []
                continue
        values = [float(token) for token in tokens[index:index + arity[command]]]
        index += arity[command]
        here = points[-1] if points else (0.0, 0.0)
        if command == "M":
            if points:
                shapes.append(points)
            points = [(values[0], values[1])]
        elif command == "L":
            points.append((values[0], values[1]))
        elif command == "H":
            points.append((values[0], here[1]))
        elif command == "V":
            points.append((here[0], values[0]))
        else:
            control, end = values[0:2], values[2:4]
            for step in range(1, CURVE_STEPS + 1):
                t = step / CURVE_STEPS
                points.append(tuple((1 - t) ** 2 * a + 2 * (1 - t) * t * c + t * t * b for a, c, b in zip(here, control, end)))
    if points:
        shapes.append(points)
    return shapes


def mark_box(shapes):
    """The mark's own centre and width on its view box."""
    xs, ys = zip(*(point for shape in shapes for point in shape))
    return (min(xs) + max(xs)) / 2, (min(ys) + max(ys)) / 2, max(xs) - min(xs)


def render(shapes, size, ink, tile=None, radius=TILE_RADIUS, supersample=SUPERSAMPLE):
    """The mark at size px in ink, centred and as wide as the canvas, or on a rounded tile when one is given."""
    big = size * supersample
    unit = big / 64
    image = Image.new("RGBA", (big, big), (0, 0, 0, 0))
    if tile:
        ImageDraw.Draw(image).rounded_rectangle((0, 0, big - 1, big - 1), radius=radius * unit, fill=tile)
    # Even-odd: each contour toggles coverage; the blades are apart, so each fills whole.
    mask = Image.new("1", (big, big), 0)
    cx, cy, width = mark_box(shapes)
    scale = (MARK_ON_TILE if tile else 1) * big / width
    for shape in shapes:
        contour = Image.new("1", (big, big), 0)
        ImageDraw.Draw(contour).polygon([(big / 2 + (x - cx) * scale, big / 2 + (y - cy) * scale) for x, y in shape], fill=1)
        mask = ImageChops.logical_xor(mask, contour)
    image.paste(Image.new("RGBA", (big, big), ink), (0, 0), mask.convert("L"))
    return image.resize((size, size), Image.Resampling.LANCZOS)


def png(image):
    buffer = io.BytesIO()
    image.save(buffer, format="PNG", optimize=True)
    return buffer.getvalue()


def ico(images):
    """An ICO container holding PNG payloads, which every Windows since Vista reads."""
    payloads = [png(image) for image in images]
    header = struct.pack("<HHH", 0, 1, len(images))
    offset = 6 + 16 * len(images)
    entries = b""
    for image, payload in zip(images, payloads):
        side = image.width if image.width < 256 else 0
        entries += struct.pack("<BBBBHHII", side, side, 0, 0, 1, 32, len(payload), offset)
        offset += len(payload)
    return header + entries + b"".join(payloads)


def icns(images):
    """An ICNS container holding PNG payloads under the ic07-ic10 types, which macOS 10.7 and later read."""
    chunks = b"".join(
        ICNS_TYPES[image.width] + struct.pack(">I", 8 + len(payload)) + payload
        for image in images
        for payload in [png(image)]
    )
    return b"icns" + struct.pack(">I", 8 + len(chunks)) + chunks


def on_canvas(shapes, size, margin, radius=TILE_RADIUS, shadow=None):
    """The tile centred on a transparent canvas of size px, margin px in from each edge, over its shadow if it has one."""
    side = size - 2 * margin
    image = render(shapes, side, LIGHT_INK, TILE, radius, supersample=4 if side > 256 else SUPERSAMPLE)
    canvas = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    if shadow:
        alpha = image.getchannel("A").point(lambda value: round(value * shadow["opacity"]))
        cast = Image.new("RGBA", (size, size), (0, 0, 0, 0))
        cast.paste(Image.new("RGBA", image.size, (0, 0, 0, 255)), (margin, margin + round(size * shadow["offset"])), alpha)
        # A blur of b px, as design tools give it, is a Gaussian whose standard deviation is b / 2.
        canvas = cast.filter(ImageFilter.GaussianBlur(size * shadow["blur"] / 2))
    canvas.alpha_composite(image, (margin, margin))
    return canvas


def windows_margin(size):
    """Fluent's plated icons fill most of the canvas: 2 px in at 48 px, in whole pixels so the edge stays crisp, never 0."""
    return max(1, round(size / 24))


def share_margin(size, share):
    return round(size * (1 - share) / 2)


def linux_svg(d, shapes):
    """The launcher icon as a drawing at 256 px: the tile on GNOME's grid, the mark on it."""
    cx, cy, width = mark_box(shapes)
    offset = 64 * (1 - LINUX_TILE) / 2
    return (
        '<svg xmlns="http://www.w3.org/2000/svg" width="256" height="256" viewBox="0 0 64 64" role="img" aria-label="keypaste">\n'
        "  <!-- Written by scripts/render-app-icon.py from assets/brand/iris.svg; regenerate rather than edit. -->\n"
        f'  <g transform="translate({offset:g} {offset:g}) scale({LINUX_TILE:g})">\n'
        f'    <rect width="64" height="64" rx="{TILE_RADIUS}" fill="{TILE}"/>\n'
        f'    <path fill="{LIGHT_INK}" transform="translate(32 32) scale({MARK_ON_TILE * 64 / width:.6g}) translate({-cx:.6g} {-cy:.6g})" d="{d}"/>\n'
        "  </g>\n</svg>\n"
    )


def main():
    d, shapes = iris()
    (ASSETS / "keypaste.ico").write_bytes(ico([on_canvas(shapes, size, windows_margin(size)) for size in SIZES]))
    render(shapes, 256, LIGHT_INK, TILE).save(ASSETS / "keypaste-256.png", format="PNG", optimize=True)
    for name, ink in (("light", LIGHT_INK), ("dark", DARK_INK)):
        (ASSETS / f"keypaste-tray-{name}.ico").write_bytes(ico([render(shapes, size, ink) for size in TRAY_SIZES]))
        render(shapes, 64, ink).save(ASSETS / f"keypaste-tray-{name}.png", format="PNG", optimize=True)
    render(shapes, 64, "#000000").save(ASSETS / "keypaste-menu-bar.png", format="PNG", optimize=True)
    LINUX_SVG.write_text(linux_svg(d, shapes), encoding="utf-8", newline="\n")
    on_canvas(shapes, 256, share_margin(256, LINUX_TILE)).save(LINUX_PNG, format="PNG", optimize=True)
    macos = [on_canvas(shapes, size, share_margin(size, MACOS_TILE), MACOS_RADIUS, MACOS_SHADOW) for size in ICNS_TYPES]
    MACOS_ICNS.parent.mkdir(exist_ok=True)
    MACOS_ICNS.write_bytes(icns(macos))
    print("wrote keypaste.ico, keypaste-256.png, the tray icons, keypaste-menu-bar.png, "
          f"{LINUX_SVG.name}, {LINUX_PNG.name} and {MACOS_ICNS.name}")


if __name__ == "__main__":
    main()
