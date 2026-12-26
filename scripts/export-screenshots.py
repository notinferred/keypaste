#!/usr/bin/env python3
"""Exports the app's published screenshots from the screen renderer's frames, in the app's dark palette.

Runs ScreenExport and AgentScreensExport of Keypaste.Desktop.Tests.Rendering and writes:

  assets/screenshots/approval-*.png  the approval prompt from the 200% frames, cut from the renderer's black
                                     window margin, with its rounded corners clear
  assets/screenshots/items-*.png     the Items screen with a login open, 1280 x 800
  assets/screenshots/share-receive-*.png  a share link opened in keypaste, its sheet over Items, 1280 x 800
  docs/help/images/<name>-dark.png  the part of a screen each Help page shows

--frames reuses a folder the renderer already wrote instead of running it again. Items stays at 100%: the renderer's
200% frames zoom the interface inside the same 1280 x 800 window, so they show less of the app, not the same view
sharper. Needs Pillow.

    python scripts/export-screenshots.py [--frames <folder>]
"""

import argparse
import os
import shutil
import subprocess
import tempfile
from pathlib import Path

from PIL import Image, ImageDraw

ROOT = Path(__file__).resolve().parent.parent
SCREENSHOTS = ROOT / "assets" / "screenshots"
# Each renderer, the variable that names its folder, and that folder under the frames.
RENDERERS = (
    ("Keypaste.Desktop.Tests.Rendering.ScreenExport", "KEYPASTE_SCREENS_OUT", ""),
    ("Keypaste.Desktop.Tests.Rendering.AgentScreensExport", "KEYPASTE_AGENT_SCREENS_OUT", "agents"),
)
PALETTES = ("dark",)
PROMPT_FRAME = "91-approval"
ITEMS_FRAME = "10-secrets-login"
RECEIVE_FRAME = "12-items-share-receive"
PROMPT_ZOOM = 2
# The prompt window's corner radius at 100%, KpRadiusCard in Theme/Tokens/Tokens.axaml.
DIALOG_RADIUS = 12
SUPERSAMPLE = 8
# Each Help page's image: its name, its frame under the palette's folder, and the box kept, or "prompt" for a prompt
# window cut from its black margin. Dialogs come from the 200% frames, so they stay sharp on a high-density screen.
HELP_IMAGES = {
    "first-screen": ("zoom-200/{palette}/101-welcome-720-whole", (240, 880, 1200, 1830)),
    "unlock-touch-id": ("zoom-200/{palette}/00g-first-run-windows-hello", (240, 100, 1200, 850)),
    "connect-ai-tool": ("agents/AA1-connect-tools", (700, 120, 1860, 1136)),
    "agent-request": ("zoom-200/{palette}/91-approval", "prompt"),
    "pair-browser": ("zoom-200/{palette}/91m-pairing", "prompt"),
    "share-links-status": ("zoom-200/{palette}/03-security-shared-links", (140, 200, 1412, 966)),
    "import-preview": ("zoom-200/{palette}/93-import-locked", (186, 152, 1254, 524)),
    "restore-backup": ("zoom-200/{palette}/84-lock-restore", (240, 100, 1200, 890)),
}
HELP_IMAGES_DIR = ROOT / "docs" / "help" / "images"


def render(frames):
    """Runs the screen renderers into the folder."""
    for renderer, variable, folder in RENDERERS:
        environment = dict(os.environ, **{variable: str(frames / folder)})
        subprocess.run(["bash", "scripts/verify.sh", "test", renderer], cwd=ROOT, env=environment, check=True)


def prompt(frame):
    """The prompt window alone: the renderer draws a window's transparent margin black,
    so the window is the bounding box of everything else, and its corners are un-blended from that black into
    transparency."""
    image = Image.open(frame).convert("RGB")
    box = Image.eval(image.convert("L"), lambda value: 255 if value else 0).getbbox()
    window = image.crop(box)
    width, height = window.size

    mask = Image.new("L", (width * SUPERSAMPLE, height * SUPERSAMPLE), 0)
    ImageDraw.Draw(mask).rounded_rectangle(
        (0, 0, width * SUPERSAMPLE - 1, height * SUPERSAMPLE - 1), radius=DIALOG_RADIUS * PROMPT_ZOOM * SUPERSAMPLE, fill=255)
    mask = mask.resize((width, height), Image.LANCZOS)

    pixels, alpha = window.load(), mask.load()
    result = Image.new("RGBA", (width, height))
    out = result.load()
    for y in range(height):
        for x in range(width):
            coverage = alpha[x, y]
            if coverage == 0:
                out[x, y] = (0, 0, 0, 0)
            elif coverage == 255:
                out[x, y] = (*pixels[x, y], 255)
            else:
                out[x, y] = (*(min(255, round(channel * 255 / coverage)) for channel in pixels[x, y]), coverage)
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--frames", type=Path, help="a folder the screen renderer already wrote, instead of running it")
    options = parser.parse_args()

    frames = options.frames or Path(tempfile.mkdtemp(prefix="keypaste-screens-"))
    try:
        if not options.frames:
            render(frames)
        for palette in PALETTES:
            approval = prompt(frames / f"zoom-{PROMPT_ZOOM * 100}" / palette / f"{PROMPT_FRAME}.png")
            items = frames / palette / f"{ITEMS_FRAME}.png"
            receive = frames / palette / f"{RECEIVE_FRAME}.png"
            SCREENSHOTS.mkdir(parents=True, exist_ok=True)
            approval.save(SCREENSHOTS / f"approval-{palette}.png", optimize=True)
            Image.open(items).convert("RGB").save(SCREENSHOTS / f"items-{palette}.png", optimize=True)
            Image.open(receive).convert("RGB").save(SCREENSHOTS / f"share-receive-{palette}.png", optimize=True)
            print(f"{SCREENSHOTS}: approval-{palette}.png {approval.size[0]} x {approval.size[1]}, items-{palette}.png, share-receive-{palette}.png")
            HELP_IMAGES_DIR.mkdir(parents=True, exist_ok=True)
            suffix = "" if palette == "light" else f"-{palette}"
            for name, (frame, box) in HELP_IMAGES.items():
                path = frames / f"{frame.format(palette=palette)}.png"
                image = prompt(path) if box == "prompt" else Image.open(path).convert("RGB").crop(box)
                image.save(HELP_IMAGES_DIR / f"{name}{suffix}.png", optimize=True)
            print(f"{HELP_IMAGES_DIR}: {len(HELP_IMAGES)} images{suffix}")
    finally:
        if not options.frames:
            shutil.rmtree(frames)


if __name__ == "__main__":
    main()
