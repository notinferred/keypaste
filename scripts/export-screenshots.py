#!/usr/bin/env python3
"""Exports the app's published screenshots from the screen renderer's frames, light and dark.

Runs Keypaste.App.Tests.Rendering.ScreenRenderer (about six minutes) and writes:

  assets/screenshots/approval-*.png  the approval prompt from the 200% frames, cut from the renderer's black
                                     window margin, with its rounded corners clear and without its time-left bar
  assets/screenshots/items-*.png     the Items screen with a login open, 1280 x 800
  assets/screenshots/share-receive-*.png  a share link opened in keypaste, its sheet over Items, 1280 x 800
  docs/help/images/<name>.png and <name>-dark.png  the part of a screen each Help page shows, light and dark

With --site, it also writes the same images into a keypaste-site checkout's public/app/, as prompt-*.png,
items-*.png and share-receive-*.png, the Environments screen and Activity's browser fills as env-*.png and
browser-fill-*.png, and the frames its promotional images show into brand/promo/frames/. --frames reuses a folder the
renderer already wrote instead of running it again. Items stays at 100%: the renderer's 200% frames zoom the
interface inside the same 1280 x 800 window, so they show less of the app, not the same view sharper. Needs Pillow.

    python scripts/export-screenshots.py [--site ../keypaste-site] [--frames <folder>]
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
RENDERER = "Keypaste.App.Tests.Rendering.ScreenRenderer"
PALETTES = ("light", "dark")
PROMPT_FRAME = "91-approval"
ITEMS_FRAME = "10-secrets-login"
RECEIVE_FRAME = "12-items-share-receive"
PROMPT_ZOOM = 2
# The prompt window's corner radius at 100%, KpRadiusDialog in Theme/Tokens.axaml.
DIALOG_RADIUS = 14
# At 100%, the time-left bar along the prompt's bottom edge and the 1 px window border under it; a still image
# drops the bar, which only means something while it drains.
TIME_BAR = 3
BORDER = 1
SUPERSAMPLE = 8
# The site's promotional images' frames: each output name, its frame, and the box kept, or None for all of it.
# At 150% their text stays readable where a store or gallery shows them scaled down.
PROMO_FRAMES = {
    "agents": ("zoom-150/light/21-agents-full", (0, 0, 1280, 800)),
    "browser": ("zoom-150/light/04-settings-browser", None),
    "browser-activity": ("light/04-settings-activity-log-browser", None),
    "share-receive": (f"zoom-150/light/{RECEIVE_FRAME}", None),
}

# Each Help page's image: its name, its frame under the palette's folder, and the box kept, or "prompt" for a prompt
# window cut from its black margin. Dialogs come from the 200% frames, so they stay sharp on a high-density screen.
HELP_IMAGES = {
    "first-screen": ("zoom-200/{palette}/00a-first-run-welcome", (340, 250, 1100, 720)),
    "unlock-touch-id": ("zoom-200/{palette}/00g-first-run-windows-hello", (560, 280, 1350, 760)),
    "connect-ai-tool": ("{palette}/24-agents-connect", (0, 32, 960, 440)),
    "agent-request": ("zoom-200/{palette}/91-approval", "prompt"),
    "pair-browser": ("zoom-200/{palette}/91m-pairing", "prompt"),
    "share-sheet": ("zoom-200/{palette}/12-items-share", (274, 41, 1169, 1001)),
    "receive-share": ("zoom-200/{palette}/12-items-share-receive", (233, 107, 1209, 938)),
    "share-links-status": ("zoom-200/{palette}/04-settings-share-links", (140, 180, 1400, 860)),
    "import-preview": ("zoom-200/{palette}/94-import-mapped", (190, 304, 1248, 737)),
    "restore-backup": ("zoom-200/{palette}/84-lock-restore", (620, 180, 1290, 900)),
}
HELP_IMAGES_DIR = ROOT / "docs" / "help" / "images"
# The site's home page figures beyond the prompt, Items and a received share: each name and its frame's box.
SITE_FRAMES = {
    "env": ("{palette}/40-env-staging", (0, 0, 1280, 800)),
    "browser-fill": ("{palette}/04-settings-activity-log-browser", (0, 0, 1280, 340)),
}


def render(frames):
    """Runs the screen renderer into the folder."""
    environment = dict(os.environ, KEYPASTE_SCREENS_OUT=str(frames))
    subprocess.run(["bash", "scripts/verify.sh", "test", RENDERER], cwd=ROOT, env=environment, check=True)


def prompt(frame):
    """The prompt window alone, without its time-left bar: the renderer draws a window's transparent margin black,
    so the window is the bounding box of everything else, and its corners are un-blended from that black into
    transparency."""
    image = Image.open(frame).convert("RGB")
    box = Image.eval(image.convert("L"), lambda value: 255 if value else 0).getbbox()
    window = image.crop(box)
    bar, border = TIME_BAR * PROMPT_ZOOM, BORDER * PROMPT_ZOOM
    trimmed = Image.new("RGB", (window.width, window.height - bar))
    trimmed.paste(window.crop((0, 0, window.width, window.height - bar - border)), (0, 0))
    trimmed.paste(window.crop((0, window.height - border, window.width, window.height)), (0, trimmed.height - border))
    window = trimmed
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
    parser.add_argument("--site", type=Path, help="a keypaste-site checkout whose public/app/ also takes the images")
    parser.add_argument("--frames", type=Path, help="a folder the screen renderer already wrote, instead of running it")
    options = parser.parse_args()

    targets = [(SCREENSHOTS, "approval")]
    if options.site:
        targets.append((options.site / "public" / "app", "prompt"))

    frames = options.frames or Path(tempfile.mkdtemp(prefix="keypaste-screens-"))
    try:
        if not options.frames:
            render(frames)
        for palette in PALETTES:
            approval = prompt(frames / f"zoom-{PROMPT_ZOOM * 100}" / palette / f"{PROMPT_FRAME}.png")
            items = frames / palette / f"{ITEMS_FRAME}.png"
            receive = frames / palette / f"{RECEIVE_FRAME}.png"
            for folder, prompt_name in targets:
                folder.mkdir(parents=True, exist_ok=True)
                approval.save(folder / f"{prompt_name}-{palette}.png", optimize=True)
                Image.open(items).convert("RGB").save(folder / f"items-{palette}.png", optimize=True)
                Image.open(receive).convert("RGB").save(folder / f"share-receive-{palette}.png", optimize=True)
                print(f"{folder}: {prompt_name}-{palette}.png {approval.size[0]} x {approval.size[1]}, items-{palette}.png, share-receive-{palette}.png")
            HELP_IMAGES_DIR.mkdir(parents=True, exist_ok=True)
            suffix = "" if palette == "light" else f"-{palette}"
            for name, (frame, box) in HELP_IMAGES.items():
                path = frames / f"{frame.format(palette=palette)}.png"
                image = prompt(path) if box == "prompt" else Image.open(path).convert("RGB").crop(box)
                image.save(HELP_IMAGES_DIR / f"{name}{suffix}.png", optimize=True)
            print(f"{HELP_IMAGES_DIR}: {len(HELP_IMAGES)} images{suffix}")
            if options.site:
                for name, (frame, box) in SITE_FRAMES.items():
                    image = Image.open(frames / f"{frame.format(palette=palette)}.png").convert("RGB")
                    (image.crop(box) if box else image).save(options.site / "public" / "app" / f"{name}-{palette}.png", optimize=True)
                print(f"{options.site / 'public' / 'app'}: {', '.join(f'{name}-{palette}.png' for name in SITE_FRAMES)}")
        if options.site:
            promo = options.site / "brand" / "promo" / "frames"
            promo.mkdir(parents=True, exist_ok=True)
            for name, (frame, box) in PROMO_FRAMES.items():
                image = Image.open(frames / f"{frame}.png").convert("RGB")
                (image.crop(box) if box else image).save(promo / f"{name}.png", optimize=True)
                print(f"{promo}: {name}.png")
    finally:
        if not options.frames:
            shutil.rmtree(frames)


if __name__ == "__main__":
    main()
