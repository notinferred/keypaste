#!/usr/bin/env python3
"""Scores how closely each of the app's headless frames matches its drawing, pixel by pixel, with a contrast diff each.

Usage:
  python3 scripts/visual-diff.py --reference <dir> --built <dir> --out <dir> [--tolerance N] [--baseline <scores.csv>]
                                 [--shots <name>...] [--states <states.json>] [--platform mac|windows|linux]
  python3 scripts/visual-diff.py --selftest

A reference is <id>.png, a picture of the drawing at the size the app draws its frame (1280 x 800 at 1x for a window, a
part's own box for a component). A built frame is <id>.png in --built, under the same state or component ID. For each ID
found in both, it finds each region of differences (8 x 8 cells holding at least 4 pixels off by more than the tolerance,
default 24 of 255, which anti-aliasing alone stays under, joined when they touch) and puts it in one class:

  text      text weight only: the same glyph ink at the same place, drawn heavier or lighter (Skia's text contrast draws
            text heavier than a browser); along the text, each few pixels line up within 2 px so that almost no pixel is
            full ink in one picture and background in the other, which a changed digit or letter leaves
  offset    the same shape moved by at most 2 px across and down: with both pictures softened by a 3 x 3 blur, so sub-pixel
            rounding and anti-aliasing match, some shift from -2 to 2 px in quarter pixels brings the region within the
            tolerance and leaves its colour, the summed difference, within it too
  real      anything else: an element on one side only, another colour, another size or a move of more than 2 px

Pixels can't tell every changed character from a heavier one, so with --states the words are compared too: when the
built frame has <id>.text beside it, the text the app shows, one run a line, each of its runs must be written in the runs
the list gives the state ("text", each once) and each of those in its runs, word for word, a run split in two or held
within a longer one still matching. Each line may carry, after tabs, its font size and where it starts, and each run the list
gives with its size and place ("runs") that the frame writes word for word in the same place, within 16 px across and 12 down,
must be drawn at that size, within a quarter pixel. An ID passes
when it has no real region, no changed word and is the reference's size; text and offset regions never fail it. That every
value comes from the design's tokens and parts is checked by the layer and literal tests, not here. It writes
<out>/<id>.png, the contrast diff: the drawing dimmed to a quarter, every off pixel drawn bright, and each region boxed and
numbered, red when real, amber when offset and blue when text. Then <out>/scores.csv has one line per ID:

  ssim      structural similarity of the two in grey, 1 for identical pictures, reported only
  off       the percentage of pixels off by more than the tolerance, reported only
  real, offset, text
            how many regions of each class
  words     how many runs of words the drawing writes that the frame doesn't, and the reverse; empty when unchecked
  size      the built frame's size when it is not the reference's; the two are then compared on their common area
  pass      whether the ID has no real region and the reference's size

With --states, the list of drawn states, it also writes <out>/states.md: every listed state, scored, failed or missing
(no built frame), not the app or superseded by a later decision (neither gated), and the count of each. The run exits 1
when a scored ID fails. With --baseline, a scores.csv written before a change, each line also gives the earlier scores,
and the run exits 1 when any ID has more real regions or changed words than before. With --states, each box the list's "masks" give for
--platform (default mac), a region of every listed window that the operating system draws rather than the app, such as
macOS's title-bar buttons, is taken from the drawing before scoring. A state whose list entry has "app" boxes, such as a page of
request cards over a desk, is scored only inside them: the app draws the cards and nothing around them, so the scene outside
(the desk, the menu bar, other apps' windows, a specimen's caption) is taken from the drawing, and only the runs that start
inside a box are the drawing's words. When the built frame has <id>.boxes beside it, the boxes the app's cards take in the frame
as a JSON list of [left, top, width, height], those are scored too, so a card drawn larger than its box, or elsewhere, is a real
region rather than taken from the drawing. A single "window" inside a larger page is compared at its own size, with masks and
text positions measured from its top left. Needs Pillow and numpy.
"""

from __future__ import annotations

import argparse
import csv
import json
import sys
import tempfile
from dataclasses import dataclass
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw, ImageFilter, ImageFont

DEFAULT_TOLERANCE = 24
FONTS = Path(__file__).resolve().parent.parent / "src" / "Keypaste.Desktop" / "Assets" / "Fonts"
SSIM_WINDOW = 8
# A region is built from cells this many pixels square, each holding at least CELL_PIXELS off pixels, so a stray
# anti-aliased pixel is no region but a word that moved is one.
CELL = 8
CELL_PIXELS = 4
# Ink is a pixel this far from its region's background in its largest channel; a region differs only in text weight when
# each picture's ink lies within INK_REACH pixels of the other's, its outline within OUTLINE pixels, its colour within the
# tolerance, and at most STRAY of either picture's ink is unmatched. Both reaches are the gate's 2 px, since glyph advances
# rounded another way drift a line of text that far without it being drawn elsewhere.
INK = 48
INK_REACH = 2
OUTLINE = 2
STRAY = 0.03
# Text weight also needs the same glyphs: along the text, in windows GLYPH_WINDOW pixels wide every GLYPH_STEP, some shift of
# at most INK_REACH across and 1 down, in half pixels, leaves fewer than GLYPH_MISSES pixels that are full ink (STRONG of the
# region's strongest) in one picture and background (FAINT) in the other. A heavier stroke only adds faint edge pixels, but a
# digit or letter drawn otherwise puts full ink where the other picture has none.
GLYPH_WINDOW = 8
GLYPH_STEP = 4
GLYPH_MISSES = 3
STRONG = 0.6
FAINT = 0.2
# A region is an offset when some shift of at most SHIFT pixels, in steps of SHIFT_STEP, brings the pixels within OFFSET_REACH
# of its differences within the tolerance, but for STRAY of them, both pictures softened first by a 3 x 3 blur whose centre
# weighs SOFTEN along each axis.
SHIFT = 2
SHIFT_STEP = 0.25
OFFSET_REACH = 2
SOFTEN = 0.5


@dataclass
class Score:
    shot: str
    ssim: float
    off: float
    real: int
    offset: int
    text: int
    size: str
    passed: bool = True
    real_boxes: tuple = ()
    words: int | None = None
    word_changes: tuple = ()


def grey(picture: np.ndarray) -> np.ndarray:
    return picture[..., 0] * 0.299 + picture[..., 1] * 0.587 + picture[..., 2] * 0.114


def load(path: Path) -> np.ndarray:
    return np.asarray(Image.open(path).convert("RGB"), dtype=np.float64)


def common(reference: np.ndarray, built: np.ndarray) -> tuple[np.ndarray, np.ndarray]:
    height, width = min(reference.shape[0], built.shape[0]), min(reference.shape[1], built.shape[1])
    return reference[:height, :width], built[:height, :width]


def box_mean(image: np.ndarray, size: int) -> np.ndarray:
    """The mean of every size x size window, by a summed-area table, so the result is (h - size + 1) x (w - size + 1)."""
    table = np.pad(image, ((1, 0), (1, 0))).cumsum(0).cumsum(1)
    return (table[size:, size:] - table[:-size, size:] - table[size:, :-size] + table[:-size, :-size]) / (size * size)


def ssim(reference: np.ndarray, built: np.ndarray) -> float:
    """Mean structural similarity over square windows of the two pictures in grey (Wang et al., 2004)."""
    x, y = grey(reference), grey(built)
    if min(x.shape) < SSIM_WINDOW:
        return 1.0 if np.array_equal(x, y) else 0.0
    c1, c2 = (0.01 * 255) ** 2, (0.03 * 255) ** 2
    mx, my = box_mean(x, SSIM_WINDOW), box_mean(y, SSIM_WINDOW)
    vx = box_mean(x * x, SSIM_WINDOW) - mx * mx
    vy = box_mean(y * y, SSIM_WINDOW) - my * my
    cxy = box_mean(x * y, SSIM_WINDOW) - mx * my
    index = ((2 * mx * my + c1) * (2 * cxy + c2)) / ((mx * mx + my * my + c1) * (vx + vy + c2))
    return float(index.mean())


def off_mask(reference: np.ndarray, built: np.ndarray, tolerance: int) -> np.ndarray:
    return np.abs(reference - built).max(axis=2) > tolerance


def regions(mask: np.ndarray) -> list[tuple[int, int, int, int]]:
    """Each region of differences as (left, top, right, bottom) in pixels: touching cells that hold enough off pixels."""
    rows, columns = -(-mask.shape[0] // CELL), -(-mask.shape[1] // CELL)
    padded = np.zeros((rows * CELL, columns * CELL), dtype=bool)
    padded[: mask.shape[0], : mask.shape[1]] = mask
    cells = padded.reshape(rows, CELL, columns, CELL).sum(axis=(1, 3)) >= CELL_PIXELS
    label = np.zeros(cells.shape, dtype=np.int32)
    boxes = []
    for start in zip(*np.nonzero(cells)):
        if label[start]:
            continue
        label[start] = len(boxes) + 1
        stack, box = [start], [start[1], start[0], start[1], start[0]]
        while stack:
            row, column = stack.pop()
            box = [min(box[0], column), min(box[1], row), max(box[2], column), max(box[3], row)]
            for near_row in range(max(row - 1, 0), min(row + 2, rows)):
                for near_column in range(max(column - 1, 0), min(column + 2, columns)):
                    if cells[near_row, near_column] and not label[near_row, near_column]:
                        label[near_row, near_column] = label[start]
                        stack.append((near_row, near_column))
        boxes.append((box[0] * CELL, box[1] * CELL, min((box[2] + 1) * CELL, mask.shape[1]) - 1,
                      min((box[3] + 1) * CELL, mask.shape[0]) - 1))
    return boxes


def grow(mask: np.ndarray, reach: int) -> np.ndarray:
    """The mask with every set pixel spread to the square of side 2 x reach + 1 around it."""
    grown = mask.copy()
    for dy in range(-reach, reach + 1):
        for dx in range(-reach, reach + 1):
            shifted = np.zeros_like(mask)
            shifted[max(dy, 0): mask.shape[0] + min(dy, 0), max(dx, 0): mask.shape[1] + min(dx, 0)] = \
                mask[max(-dy, 0): mask.shape[0] + min(-dy, 0), max(-dx, 0): mask.shape[1] + min(-dx, 0)]
            grown |= shifted
    return grown


def ink(picture: np.ndarray) -> np.ndarray:
    """The pixels of a patch that stand off its background, the patch's median colour."""
    background = np.median(picture.reshape(-1, 3), axis=0)
    return np.abs(picture - background).max(axis=2) > INK


def text_weight_only(reference: np.ndarray, built: np.ndarray, box: tuple[int, int, int, int], tolerance: int) -> bool:
    """Whether a region differs only in how heavy its text is: both pictures hold ink at the same places, in the same outline
    and colour, so the glyphs are the same and only their stroke width differs. A word changed, moved or recoloured fails."""
    left, top, right, bottom = box
    pad = OUTLINE + 1
    top, left = max(top - pad, 0), max(left - pad, 0)
    bottom, right = min(bottom + pad + 1, reference.shape[0]), min(right + pad + 1, reference.shape[1])
    a, b = reference[top:bottom, left:right], built[top:bottom, left:right]
    ink_a, ink_b = ink(a), ink(b)
    if ink_a.sum() < 4 or ink_b.sum() < 4:
        return False
    if (ink_a & ~grow(ink_b, INK_REACH)).sum() > STRAY * ink_a.sum() or (ink_b & ~grow(ink_a, INK_REACH)).sum() > STRAY * ink_b.sum():
        return False
    rows_a, columns_a = np.nonzero(ink_a)
    rows_b, columns_b = np.nonzero(ink_b)
    outline = np.abs(np.array([rows_a.min(), rows_a.max(), columns_a.min(), columns_a.max()])
                     - np.array([rows_b.min(), rows_b.max(), columns_b.min(), columns_b.max()]))
    if outline.max() > OUTLINE:
        return False
    core = ink_a & ink_b
    if core.sum() < 4:
        return False
    if not same_glyphs(a, b):
        return False
    strongest = lambda patch, background: patch[core][np.argsort(np.abs(patch[core] - background).max(axis=1))[-max(core.sum() // 4, 1):]].mean(axis=0)
    background_a, background_b = np.median(a.reshape(-1, 3), axis=0), np.median(b.reshape(-1, 3), axis=0)
    return bool(np.abs(strongest(a, background_a) - strongest(b, background_b)).max() <= tolerance
                and np.abs(background_a - background_b).max() <= tolerance)


def same_glyphs(a: np.ndarray, b: np.ndarray) -> bool:
    """Whether two patches of text hold the same glyphs, whatever their weight: each window along the text lines up, within
    INK_REACH pixels, so that fewer than GLYPH_MISSES pixels are full ink in one and background in the other."""
    def strength(patch: np.ndarray) -> np.ndarray:
        level = np.abs(patch - np.median(patch.reshape(-1, 3), axis=0)).max(axis=2)
        return level / max(level.max(), 1)

    strength_a, strength_b = strength(a), strength(b)
    columns = np.nonzero((strength_a > FAINT).any(axis=0) | (strength_b > FAINT).any(axis=0))[0]
    if not len(columns):
        return True
    rows = np.arange(a.shape[0], dtype=np.float64)
    shifts = sorted(((down, across) for down in np.arange(-1, 1.25, 0.5) for across in np.arange(-INK_REACH, INK_REACH + 0.25, 0.5)),
                    key=lambda shift: abs(shift[0]) + abs(shift[1]))
    for start in range(columns.min(), columns.max() + 1, GLYPH_STEP):
        window = np.arange(start, min(start + GLYPH_WINDOW, a.shape[1]))
        drawn = strength_a[:, window]
        if not any((((drawn >= STRONG) & (moved <= FAINT)) | ((moved >= STRONG) & (drawn <= FAINT))).sum() < GLYPH_MISSES
                   for moved in (sample(strength_b[..., None], rows + down, window + across)[..., 0] for down, across in shifts)):
            return False
    return True


def soften(picture: np.ndarray) -> np.ndarray:
    """The picture through a 3 x 3 blur, so an edge drawn a fraction of a pixel apart or anti-aliased another way reads alike."""
    side = (1 - SOFTEN) / 2
    padded = np.pad(picture, ((1, 1), (1, 1), (0, 0)), mode="edge")
    across = side * padded[:, :-2] + SOFTEN * padded[:, 1:-1] + side * padded[:, 2:]
    return side * across[:-2] + SOFTEN * across[1:-1] + side * across[2:]


def sample(picture: np.ndarray, rows: np.ndarray, columns: np.ndarray) -> np.ndarray:
    """The picture read at fractional rows and columns, each between its four nearest pixels, clamped at the edges."""
    rows = np.clip(rows, 0, picture.shape[0] - 1)[:, None]
    columns = np.clip(columns, 0, picture.shape[1] - 1)[None, :]
    top, left = np.floor(rows).astype(int), np.floor(columns).astype(int)
    bottom, right = np.minimum(top + 1, picture.shape[0] - 1), np.minimum(left + 1, picture.shape[1] - 1)
    down, across = (rows - top)[..., None], (columns - left)[..., None]
    return ((picture[top, left] * (1 - across) + picture[top, right] * across) * (1 - down)
            + (picture[bottom, left] * (1 - across) + picture[bottom, right] * across) * down)


def offset_only(soft_reference: np.ndarray, soft_built: np.ndarray, mask: np.ndarray, box: tuple[int, int, int, int],
                tolerance: int) -> bool:
    """Whether a region is the same shape moved by at most SHIFT pixels: some shift brings every softened pixel near its
    differences within the tolerance, but for STRAY of them, and the summed difference per off pixel within it too, so a
    thin line in another colour, which the blur dims, still fails. Pictures already softened, so the blur is done once."""
    left, top, right, bottom = box
    pad = SHIFT + OFFSET_REACH + 1
    top, left = max(top - pad, 0), max(left - pad, 0)
    bottom, right = min(bottom + pad + 1, mask.shape[0]), min(right + pad + 1, mask.shape[1])
    near = grow(mask[top:bottom, left:right], OFFSET_REACH)
    off = max(int(mask[top:bottom, left:right].sum()), 1)
    a = soft_reference[top:bottom, left:right][near]
    rows, columns = np.arange(top, bottom, dtype=np.float64), np.arange(left, right, dtype=np.float64)
    steps = np.arange(-SHIFT, SHIFT + SHIFT_STEP / 2, SHIFT_STEP)
    for down, across in sorted(((d, c) for d in steps for c in steps), key=lambda shift: abs(shift[0]) + abs(shift[1])):
        difference = a - sample(soft_built, rows + down, columns + across)[near]
        if ((np.abs(difference).max(axis=1) > tolerance).sum() <= STRAY * len(a)
                and (np.abs(difference.sum(axis=0)) / off).max() <= tolerance):
            return True
    return False


REAL_COLOUR, OFFSET_COLOUR, TEXT_COLOUR = (255, 60, 60), (255, 176, 0), (80, 140, 255)


def contrast_diff(reference: np.ndarray, built: np.ndarray, mask: np.ndarray, boxes: list, classes: list[str]) -> Image.Image:
    """The drawing dimmed to a quarter, each off pixel bright by how far it is off, and each region boxed and numbered in its
    class's colour: red when real, amber when offset, blue when text."""
    shade = grey(reference) * 0.25
    picture = np.stack([shade, shade, shade], axis=2)
    strength = np.abs(reference - built).max(axis=2)
    bright = (150 + strength * 105 / 255)[mask]
    picture[mask] = np.stack([bright, bright, bright * 0.2], axis=1)
    image = Image.fromarray(picture.clip(0, 255).astype(np.uint8))
    draw = ImageDraw.Draw(image)
    colours = {"real": REAL_COLOUR, "offset": OFFSET_COLOUR, "text": TEXT_COLOUR}
    for number, ((left, top, right, bottom), kind) in enumerate(zip(boxes, classes), 1):
        colour = colours[kind]
        draw.rectangle((left - 2, top - 2, right + 2, bottom + 2), outline=colour)
        draw.text((left, max(top - 13, 0)), str(number), fill=colour)
    return image


def classify(reference: np.ndarray, built: np.ndarray, mask: np.ndarray, boxes: list, tolerance: int) -> list[str]:
    """Each region's class, offset, text or real, in the order of the boxes. Offset is tried first, since a shape moved a pixel
    also has its ink within text weight's reach."""
    soft_reference, soft_built = soften(reference), soften(built)
    return ["offset" if offset_only(soft_reference, soft_built, mask, box, tolerance)
            else "text" if text_weight_only(reference, built, box, tolerance)
            else "real" for box in boxes]


def score(shot: str, reference_path: Path, built_path: Path, out: Path, tolerance: int,
          masked: list[tuple[int, int, int, int]] = (), drawn_text: list[str] | None = None,
          drawn_runs: list | None = None, app: list[tuple[int, int, int, int]] = (), window: tuple[int, int] | None = None) -> Score:
    reference, built = load(reference_path), load(built_path)
    if window:
        if len(app) != 1 or app[0][2:] != window:
            raise ValueError(f"{shot}: the window needs one app box of its own size")
        left, top, width, height = app[0]
        if min(left, top) < 0 or min(width, height) <= 0 or left + width > reference.shape[1] or top + height > reference.shape[0]:
            raise ValueError(f"{shot}: the window lies outside the drawing")
        reference = reference[top:top + height, left:left + width]
        app = [(0, 0, width, height)]
        if drawn_runs is not None:
            drawn_runs = [[text, size, x - left, y - top] for text, size, x, y in drawn_runs]
    size = "" if reference.shape == built.shape else f"{built.shape[1]}x{built.shape[0]}"
    reference, built = common(reference, built)
    # What the operating system draws over the window, never the app, is taken from the drawing, so it counts as no difference.
    for left, top, width, height in masked:
        built[top:top + height, left:left + width] = reference[top:top + height, left:left + width]
    # Where the app draws only some boxes of the picture, the scene around them is the drawing's, and so are its words.
    if app:
        scene = np.ones(reference.shape[:2], dtype=bool)
        for left, top, width, height in app:
            left, top = max(left, 0), max(top, 0)
            scene[top:top + height, left:left + width] = False
        built[scene] = reference[scene]
        if drawn_runs is not None:
            drawn_runs = [run for run in drawn_runs if inside(run, app)]
            drawn_text = list(dict.fromkeys(run[0] for run in drawn_runs))
    mask = off_mask(reference, built, tolerance)
    boxes = regions(mask)
    classes = classify(reference, built, mask, boxes, tolerance)
    contrast_diff(reference, built, mask, boxes, classes).save(out / f"{shot}.png")
    real = tuple((number, box) for number, (box, kind) in enumerate(zip(boxes, classes), 1) if kind == "real")
    # The frame's text as the app holds it, beside its picture, against the runs the drawing writes.
    shown = built_path.with_suffix(".text")
    changes = None
    if drawn_text is not None and shown.exists():
        lines = [line.split("\t") for line in shown.read_text(encoding="utf-8").splitlines()]
        shown_text = [line[0] for line in lines]
        shown_sizes = [float(line[1]) if len(line) > 1 and line[1] else None for line in lines]
        shown_places = [(float(line[2]), float(line[3])) if len(line) > 3 else None for line in lines]
        changes = word_changes(drawn_text, shown_text) + size_changes(drawn_runs, shown_text, shown_sizes, shown_places)
    return Score(shot, ssim(reference, built), float(mask.mean() * 100), len(real), classes.count("offset"),
                 classes.count("text"), size, not real and not size and not changes, real,
                 None if changes is None else len(changes), changes or ())


def built_boxes(built: Path, name: str) -> list[tuple[int, int, int, int]]:
    """The boxes the built frame's own cards take, from <id>.boxes beside it, or none."""
    path = built / f"{name}.boxes"
    return [tuple(round(value) for value in box) for box in json.loads(path.read_text(encoding="utf-8"))] if path.exists() else []


def inside(run: list, boxes: list[tuple[int, int, int, int]]) -> bool:
    """Whether a drawn run, [text, size, x, y], starts within one of the boxes."""
    return any(left <= run[2] < left + width and top <= run[3] < top + height for left, top, width, height in boxes)


def pieces(runs: set[tuple[str, ...]]) -> set[tuple[str, ...]]:
    """Every run of consecutive words within some runs."""
    return {run[start:end] for run in runs for start in range(len(run)) for end in range(start + 1, len(run) + 1)}


def written(run: tuple[str, ...], found: set[tuple[str, ...]]) -> bool:
    """Whether a run's words are written among other runs: in pieces of them, one after another, so a run the other side
    splits in two, or holds within a longer one, is still written."""
    reach = [True] + [False] * len(run)
    for end in range(1, len(run) + 1):
        reach[end] = any(reach[start] and run[start:end] in found for start in range(end))
    return reach[-1]


def word_changes(drawn: list[str], shown: list[str]) -> tuple[str, ...]:
    """Each run the drawing writes whose words the frame doesn't, "-run", and each the frame shows whose words the drawing
    doesn't, "+run". Runs compare by their words, so a run split, joined or repeated otherwise still matches, and a changed
    digit or letter is a run missing and one extra."""
    expected, found = ({tuple(run.split()) for run in runs if run.split()} for runs in (drawn, shown))
    within_found, within_expected = pieces(found), pieces(expected)
    return tuple([f'-"{" ".join(run)}"' for run in sorted(expected) if not written(run, within_found)]
                 + [f'+"{" ".join(run)}"' for run in sorted(found) if not written(run, within_expected)])


# How far a run's font size may differ from the drawing's before it is another size: Skia and the browser both lay out at
# the size asked for, so a whole pixel, the smallest step the design's scale takes, is always one.
SIZE_TOLERANCE = 0.25
# How far apart the drawing's run and the frame's may start and still be the same run: a browser places a run's text and Avalonia
# its text block, a few pixels apart, and nothing the design draws repeats a word closer than this.
PLACE_REACH = (16, 12)


def size_changes(drawn_runs: list | None, shown: list[str], shown_sizes: list[float | None],
                 shown_places: list[tuple[float, float] | None]) -> tuple[str, ...]:
    """Each run the drawing writes, at its computed font size and place, that the frame writes word for word in the same place at
    another size: "~run drawn→shown". Pixels pass a short label one size off as text weight, but its size is in both lists. A run
    is matched by its words and its place, so a label at the wrong size fails though the same word stands elsewhere at the right
    one; a run the frame splits, joins or moves is left to the word check and the pixels."""
    if not drawn_runs:
        return ()
    changes = []
    for text, size, left, top in drawn_runs:
        near = [(abs(place[0] - left) + abs(place[1] - top), at) for run, at, place in zip(shown, shown_sizes, shown_places)
                if run.strip() == text and at is not None and place is not None
                and abs(place[0] - left) <= PLACE_REACH[0] and abs(place[1] - top) <= PLACE_REACH[1]]
        if near and abs(min(near)[1] - size) > SIZE_TOLERANCE:
            changes.append(f'~"{text}" {size:g}→{min(near)[1]:g}')
    return tuple(changes)


def read_scores(path: Path) -> dict[str, Score]:
    with path.open(newline="", encoding="utf-8") as file:
        return {row["shot"]: Score(row["shot"], float(row["ssim"]), float(row["off"]), int(row["real"]), int(row["offset"]),
                                   int(row["text"]), row["size"],
                                   words=int(row["words"]) if row.get("words") else None) for row in csv.DictReader(file)}


def worse(now: Score, before: Score) -> bool:
    """Whether an ID has more real regions or more changed words than its baseline; text and offset regions are rendering
    noise either way."""
    return now.real > before.real or (now.words or 0) > (before.words or 0)


def read_states(path: Path) -> list[dict]:
    listed = json.loads(path.read_text(encoding="utf-8"))
    return listed["states"] if isinstance(listed, dict) else listed


def read_masks(path: Path, platform: str) -> list[tuple[int, int, int, int]]:
    """The boxes the list's masks give for a platform: each a region of a window frame the operating system draws, not the app."""
    listed = json.loads(path.read_text(encoding="utf-8"))
    masks = listed.get("masks", {}) if isinstance(listed, dict) else {}
    return [tuple(box) for mask in masks.values() for box in mask.get(platform, [])]


def states_table(states: list[dict], scores: dict[str, Score], out: Path) -> None:
    """Writes states.md: every listed state with its result, and how many were drawn, scored, failed and missing."""
    lines, counts = [], {"pass": 0, "fail": 0, "missing": 0, "not the app": 0, "superseded": 0}
    for state in states:
        found = scores.get(state["id"])
        if state.get("superseded"):
            result, detail = "superseded", state["superseded"]
        elif state.get("not_app"):
            result, detail = "not the app", state["not_app"]
        elif found is None:
            result, detail = "missing", "the app renders no frame of this state yet"
        else:
            result = "pass" if found.passed else "fail"
            detail = (f"{found.real} real, {found.offset} offset, {found.text} text, "
                      + ("words unchecked" if found.words is None else f"{found.words} words changed") + ", "
                      + f"{found.off:.2f}% off, ssim {found.ssim:.4f}"
                      + (f", {found.size}" if found.size else "")
                      + (f" ({' '.join(found.word_changes)})" if found.word_changes else ""))
        counts[result] += 1
        lines.append(f"| `{state['id']}` | {result} | {detail} |")
    summary = (f"{len(states)} drawn states: {counts['pass'] + counts['fail']} rendered ({counts['pass']} pass, {counts['fail']} fail), "
               f"{counts['missing']} missing, {counts['not the app']} not the app, {counts['superseded']} superseded.")
    (out / "states.md").write_text(summary + "\n\n| State | Result | Detail |\n| --- | --- | --- |\n" + "\n".join(lines) + "\n",
                                   encoding="utf-8")
    print(summary)


def run(reference: Path, built: Path, out: Path, tolerance: int, baseline: Path | None, shots: list[str] | None,
        states: Path | None = None, platform: str = "mac") -> int:
    out.mkdir(parents=True, exist_ok=True)
    listed = read_states(states) if states else []
    masked = read_masks(states, platform) if states else []
    windows = {state["id"] for state in listed}
    drawn_text = {state["id"]: state["text"] for state in listed if isinstance(state.get("text"), list)}
    drawn_runs = {state["id"]: state["runs"] for state in listed if isinstance(state.get("runs"), list)}
    app = {state["id"]: [tuple(box) for box in state["app"]] for state in listed if state.get("app")}
    sizes = {state["id"]: tuple(state["window"]) for state in listed if state.get("window")}
    names = sorted(path.stem for path in reference.glob("*.png") if (built / path.name).exists())
    if shots:
        names = [name for name in names if name in shots]
    if not names:
        print("no ID has both a reference and a built frame", file=sys.stderr)
        return 2
    scores = [score(name, reference / f"{name}.png", built / f"{name}.png", out, tolerance, masked if name in windows else [],
                    drawn_text.get(name), drawn_runs.get(name), app[name] + built_boxes(built, name) if name in app else (), sizes.get(name))
              for name in names]
    before = read_scores(baseline) if baseline else {}
    regressions = []
    with (out / "scores.csv").open("w", newline="", encoding="utf-8") as file:
        columns = (["shot", "ssim", "off", "real", "offset", "text", "words", "size", "pass"]
                   + (["ssim_before", "off_before", "real_before", "offset_before", "text_before", "words_before"] if before else []))
        writer = csv.writer(file)
        writer.writerow(columns)
        for item in scores:
            row = [item.shot, f"{item.ssim:.4f}", f"{item.off:.2f}", item.real, item.offset, item.text,
                   "" if item.words is None else item.words, item.size, "yes" if item.passed else "no"]
            earlier = before.get(item.shot)
            if earlier:
                row += [f"{earlier.ssim:.4f}", f"{earlier.off:.2f}", earlier.real, earlier.offset, earlier.text,
                        "" if earlier.words is None else earlier.words]
                if worse(item, earlier):
                    regressions.append(item.shot)
            writer.writerow(row)
            change = f"  (was {earlier.real} real)" if earlier else ""
            print(f"{item.shot:40} {'PASS' if item.passed else 'FAIL'}  real {item.real:3}  offset {item.offset:3}  text {item.text:3}  "
                  f"words {'-' if item.words is None else item.words:>3}  "
                  f"off {item.off:6.2f}%  ssim {item.ssim:.4f}{'  ' + item.size if item.size else ''}{change}")
            for number, (left, top, right, bottom) in item.real_boxes:
                print(f"    real #{number}: x {left}-{right}, y {top}-{bottom}")
            if item.word_changes:
                print("    words: " + " ".join(item.word_changes))
    if listed:
        states_table(listed, {item.shot: item for item in scores}, out)
    failed = [item.shot for item in scores if not item.passed]
    if failed:
        print("real differences: " + ", ".join(failed), file=sys.stderr)
    if regressions:
        print("more real regions than the baseline: " + ", ".join(regressions), file=sys.stderr)
    return 1 if failed or regressions else 0


def selftest() -> int:
    """Scores made-up pictures with known differences, one of each class; returns the exit code."""
    failures = []

    def check(condition: bool, what: str) -> None:
        if not condition:
            failures.append(what)

    with tempfile.TemporaryDirectory() as temp:
        root = Path(temp)
        reference, built, out, later = root / "reference", root / "built", root / "out", root / "later"
        for folder in (reference, built):
            folder.mkdir()

        def pair(name: str, drawn: np.ndarray, rendered: np.ndarray) -> None:
            Image.fromarray(drawn.astype(np.uint8)).save(reference / f"{name}.png")
            Image.fromarray(rendered.astype(np.uint8)).save(built / f"{name}.png")

        canvas = np.zeros((80, 120, 3), dtype=np.uint8)
        canvas[20:40, 30:90] = (200, 210, 230)
        pair("same", canvas, canvas)
        Image.fromarray(canvas).save(reference / "only-reference.png")
        pair("smaller", canvas, canvas[:60, :100])
        speckled = canvas.copy()
        speckled[5, 5] = speckled[70, 110] = (255, 255, 255)
        pair("speckled", canvas, speckled)
        for pixels in (1, 2, 3):
            pair(f"shift-{pixels}", canvas, np.roll(np.roll(canvas, pixels, axis=1), pixels, axis=0))
        pair("half-pixel", canvas, (canvas.astype(np.float64) + np.roll(canvas, 1, axis=1)) / 2)
        pair("blurred", canvas, np.asarray(Image.fromarray(canvas).filter(ImageFilter.GaussianBlur(0.5))))
        recoloured_block = canvas.copy()
        recoloured_block[20:40, 30:90] = (200, 150, 150)
        pair("recoloured-block", canvas, recoloured_block)
        line = np.zeros_like(canvas)
        line[50, 10:110] = (200, 200, 200)
        dimmer_line = line.copy()
        dimmer_line[50, 10:110] = (150, 150, 150)
        pair("recoloured-line", line, dimmer_line)
        badge = canvas.copy()
        badge[55:65, 95:110] = (230, 90, 90)
        pair("missing", badge, canvas)
        pair("extra", canvas, badge)
        apart = canvas.copy()
        apart[2:10, 2:10] = apart[2:10, 100:110] = apart[60:70, 2:10] = apart[60:70, 100:110] = (255, 255, 255)
        pair("apart", canvas, apart)

        word = np.zeros((80, 120, 3), dtype=np.uint8)
        for column in range(20, 100, 6):
            word[30:44, column:column + 2] = (220, 220, 230)
        heavier = word.copy()
        for column in range(20, 100, 6):
            heavier[30:44, column:column + 3] = (220, 220, 230)
        other_word = np.zeros_like(word)
        other_word[30:44, 20:100:5] = (220, 220, 230)
        recoloured = np.where(heavier > 0, np.array([230, 90, 90], dtype=np.uint8), heavier)
        for name, picture in (("heavier", heavier), ("other-word", other_word), ("recoloured-word", recoloured),
                              ("shifted-word", np.roll(heavier, 5, axis=1))):
            pair(name, word, picture)

        # Real glyphs in the app's own face: the drawing's regular weight against the build's medium.
        def written(text: str, size: int = 13, weight: str = "Regular") -> np.ndarray:
            picture = Image.new("RGB", (4 * 120, 4 * 80), (20, 40, 90))
            face = ImageFont.truetype(str(FONTS / f"Gantari-{weight}.ttf"), 4 * size)
            ImageDraw.Draw(picture).text((4 * 20, 4 * 30), text, font=face, fill=(225, 230, 240))
            return np.asarray(picture.resize((120, 80), Image.BOX))

        for name, drawn, shown in (("medium", written("Changed"), written("Changed", weight="Medium")),
                                   ("other-digit", written("2 times"), written("3 times", weight="Medium")),
                                   ("other-letter", written("Changed"), written("Charged", weight="Medium")),
                                   ("size-off", written("Agents"), written("Agents", size=14))):
            pair(name, drawn, shown)

        check(run(reference, built, out, DEFAULT_TOLERANCE, None, None) == 1, "a run with a real region fails")
        scores = read_scores(out / "scores.csv")
        check(set(scores) == {"same", "smaller", "speckled", "shift-1", "shift-2", "shift-3", "half-pixel", "blurred",
                              "recoloured-block", "recoloured-line", "missing", "extra", "apart", "heavier", "other-word",
                              "recoloured-word", "shifted-word", "medium", "other-digit", "other-letter", "size-off"},
              "only IDs with both pictures are scored")
        passed = lambda name: scores[name].real == 0 and not scores[name].size
        check(abs(scores["same"].ssim - 1) < 1e-9 and scores["same"].off == 0
              and scores["same"].real + scores["same"].offset + scores["same"].text == 0, "identical pictures score 1, 0% and no region")
        check(scores["speckled"].real + scores["speckled"].offset + scores["speckled"].text == 0, "stray pixels make no region")
        check(scores["smaller"].size == "100x60", "a built frame of another size names its size")
        check(scores["heavier"].text == 1 and passed("heavier"), "the same text drawn heavier is one text region and passes")
        for pixels in (1, 2):
            check(scores[f"shift-{pixels}"].offset >= 1 and passed(f"shift-{pixels}"),
                  f"a block moved {pixels} px across and down is an offset and passes")
        check(scores["shift-3"].real >= 1, "a block moved 3 px is real")
        check(passed("half-pixel"), "a block moved half a pixel, its edge drawn between two pixels, passes")
        check(passed("blurred"), "a block blurred below a pixel passes")
        check(scores["recoloured-block"].real >= 1, "a block in another colour is real")
        check(scores["recoloured-line"].real == 1, "a one-pixel line in another colour is real, though the blur dims it")
        check(scores["missing"].real == 1, "an element only in the drawing is real")
        check(scores["extra"].real == 1, "an element only in the build is real")
        check(scores["apart"].real == 4, "four patches apart are four real regions")
        check(scores["other-word"].real >= 1 and scores["other-word"].text == 0, "other text in the same place is real")
        check(scores["recoloured-word"].real >= 1, "text in another colour is real")
        check(scores["shifted-word"].real >= 1, "text moved 5 px along its line is real")
        check(passed("medium") and scores["medium"].text >= 1, "a word set in medium where the drawing has regular passes as text")
        check(scores["other-digit"].real >= 1, "a changed digit is real, though its ink lies within reach")
        check(scores["other-letter"].real >= 1, "a changed letter is real, though its ink lies within reach")
        check(scores["size-off"].real >= 1, "a short word one size off is real")
        check(scores["shift-3"].ssim < 0.95 and scores["shift-3"].off > 1, "a moved block scores lower and is off")
        diff = np.asarray(Image.open(out / "shift-3.png"))
        check(diff[20, 31, 0] > 150 and diff[20, 31, 2] < 100, "the contrast diff draws off pixels bright")
        check(diff[70, 60].max() < 20, "the contrast diff dims what matches")
        colours = lambda name: {tuple(pixel) for pixel in np.asarray(Image.open(out / f"{name}.png")).reshape(-1, 3)}
        check(REAL_COLOUR in colours("missing"), "a real region is boxed red")
        check(OFFSET_COLOUR in colours("shift-1") and REAL_COLOUR not in colours("shift-1"), "an offset region is boxed amber")
        check(TEXT_COLOUR in colours("heavier") and REAL_COLOUR not in colours("heavier"), "a text region is boxed blue")

        check(run(reference, built, later, DEFAULT_TOLERANCE, None, ["same", "speckled", "shift-1", "blurred", "heavier"]) == 0,
              "a run of text and offset regions only passes")
        states = root / "states.json"
        states.write_text(json.dumps({"states": [{"id": "apart"}, {"id": "same"}, {"id": "only-drawn"},
                                                 {"id": "tray", "not_app": "the system draws it"},
                                                 {"id": "welcome", "superseded": "a later decision"}]}))
        run(reference, built, later, DEFAULT_TOLERANCE, None, ["apart", "same"], states)
        table = (later / "states.md").read_text()
        check("5 drawn states: 2 rendered (1 pass, 1 fail), 1 missing, 1 not the app, 1 superseded." in table, "states.md counts each result")
        check("| `apart` | fail | 4 real, 0 offset, 0 text," in table, "states.md gives each class's count")
        check("| `only-drawn` | missing |" in table, "a listed state with no frame is missing")
        masked = root / "masked.json"
        masked.write_text(json.dumps({"masks": {"os-buttons": {"why": "the system draws them", "mac": [[0, 0, 12, 12]], "windows": []}},
                                      "states": [{"id": "apart"}]}))
        run(reference, built, later, DEFAULT_TOLERANCE, None, ["apart"], masked)
        check(read_scores(later / "scores.csv")["apart"].real == 3, "a masked box counts as no difference on its platform")
        run(reference, built, later, DEFAULT_TOLERANCE, None, ["apart"], masked, platform="windows")
        check(read_scores(later / "scores.csv")["apart"].real == 4, "a mask applies only on its own platform")

        # The app draws just the window. Its system buttons and text positions are relative to that window.
        narrow = root / "narrow.json"
        narrow.write_text(json.dumps({"masks": {"buttons": {"mac": [[0, 0, 12, 12]]}},
                                      "states": [{"id": "narrow", "window": [70, 50], "app": [[30, 15, 70, 50]],
                                                  "text": ["Heading", "Desk"], "runs": [["Heading", 13, 45, 30], ["Desk", 13, 4, 6]]}]}))
        frame = canvas[15:65, 30:100].copy()
        frame[:12, :12] = 255
        pair("narrow", canvas, frame)
        (built / "narrow.text").write_text("Heading\t13\t15\t15\n", encoding="utf-8")
        check(run(reference, built, later, DEFAULT_TOLERANCE, None, ["narrow"], narrow) == 0, "the mask follows the window")
        (built / "narrow.text").write_text("Heading\t14\t15\t15\n", encoding="utf-8")
        run(reference, built, later, DEFAULT_TOLERANCE, None, ["narrow"], narrow, platform="windows")
        measured = read_scores(later / "scores.csv")["narrow"]
        check(measured.real > 0 and measured.words == 1, "an unmasked control and a changed text size both count")
        (built / "narrow.text").write_text("Heading\t13\t15\t15\n", encoding="utf-8")
        pair("narrow", canvas, frame[:, :-1])
        check(run(reference, built, later, DEFAULT_TOLERANCE, None, ["narrow"], narrow) == 1, "a wrong window size fails")
        check(read_scores(later / "scores.csv")["narrow"].size == "69x50", "the wrong window size is reported")

        # A state the app draws only boxes of: the scene around them is the drawing's, pixels and words alike.
        carded = root / "carded.json"
        carded.write_text(json.dumps({"states": [{"id": "apart", "app": [[0, 0, 60, 80]], "text": ["Desk", "Card"],
                                                  "runs": [["Desk", 13, 90, 10], ["Card", 13, 10, 10]]}]}))
        (built / "apart.text").write_text("Card\t13\t10\t10\n", encoding="utf-8")
        run(reference, built, later, DEFAULT_TOLERANCE, None, ["apart"], carded)
        carded_score = read_scores(later / "scores.csv")["apart"]
        check(carded_score.real == 2, "a state's differences outside its app boxes count as none, and those inside still count")
        check(carded_score.words == 0, "a drawn run outside the app boxes isn't expected in the frame")
        (built / "apart.text").write_text("Card\t13\t10\t10\nPanel\t13\t10\t30\n", encoding="utf-8")
        run(reference, built, later, DEFAULT_TOLERANCE, None, ["apart"], carded)
        check(read_scores(later / "scores.csv")["apart"].words == 1, "a word the frame adds inside the app boxes still counts")
        (built / "apart.text").unlink()
        # A built card larger than its drawn box: what it draws past the box is scored, not taken from the drawing.
        (built / "apart.boxes").write_text("[[0, 0, 120, 80]]", encoding="utf-8")
        run(reference, built, later, DEFAULT_TOLERANCE, None, ["apart"], carded)
        check(read_scores(later / "scores.csv")["apart"].real == 4, "a built card's own box past the drawn one is scored too")
        (built / "apart.boxes").unlink()

        # The frame's text against the drawing's runs, word by word, whatever the pictures.
        worded = root / "worded.json"
        worded.write_text(json.dumps({"states": [{"id": "same", "text": ["Changed", "12 Aug 2026", "Claude Code · 2 times"]},
                                                 {"id": "speckled", "text": ["Changed", "12 Aug 2026", "Claude Code · 2 times"]},
                                                 {"id": "blurred", "text": ["Agents"]}]}))
        (built / "same.text").write_text("Changed\n12 Aug\n2026\nClaude Code · 2 times\nChanged\n", encoding="utf-8")
        (built / "speckled.text").write_text("Charged\n13 Aug 2026\nClaude Code · 2 times\n", encoding="utf-8")
        check(run(reference, built, later, DEFAULT_TOLERANCE, None, ["same", "speckled", "blurred"], worded) == 1,
              "a frame whose words differ from the drawing's fails the run")
        worded_scores = read_scores(later / "scores.csv")
        check(worded_scores["same"].words == 0, "the same words split into other runs, or repeated, are no change")
        check(worded_scores["speckled"].words == 4, "a changed letter and a changed digit are a run missing and one extra each")
        check(worded_scores["blurred"].words is None, "a frame with no text beside it leaves its words unchecked")
        check('(-"12 Aug 2026" -"Changed" +"13 Aug 2026" +"Charged")' in (later / "states.md").read_text(encoding="utf-8"),
              "states.md names the runs that changed")
        (built / "same.text").unlink()
        (built / "speckled.text").unlink()

        # Each run's font size and place beside it, against the size the drawing computes for the run in that place: a label one
        # size off fails, though the same word stands elsewhere at the drawn size.
        sized = root / "sized.json"
        drawn_runs = [["Changed", 12.5, 100, 40], ["Changed", 12.5, 600, 300], ["3", 11.5, 200, 90]]
        sized.write_text(json.dumps({"states": [{"id": "same", "text": ["Changed", "3"], "runs": drawn_runs},
                                                {"id": "speckled", "text": ["Changed", "3"], "runs": drawn_runs}]}))
        (built / "same.text").write_text("Changed\t12.5\t102\t44\nChanged\t12.5\t601\t303\n3\t11.5\t200\t90\n3\t13\t900\t90\n",
                                         encoding="utf-8")
        (built / "speckled.text").write_text("Changed\t13.5\t102\t44\nChanged\t12.5\t601\t303\n3\t11.5\t200\t90\n", encoding="utf-8")
        run(reference, built, later, DEFAULT_TOLERANCE, None, ["same", "speckled"], sized)
        sized_scores = read_scores(later / "scores.csv")
        check(sized_scores["same"].words == 0, "runs at the drawing's sizes in its places, a word elsewhere at another size too, are no change")
        check(sized_scores["speckled"].words == 1 and '~"Changed" 12.5→13.5' in (later / "states.md").read_text(encoding="utf-8"),
              "a label one size off is a change though the same word stands elsewhere at the drawn size")
        (built / "same.text").unlink()
        (built / "speckled.text").unlink()

        run(reference, built, out, DEFAULT_TOLERANCE, None, ["missing", "same"])
        pair("same", canvas, np.roll(canvas, 1, axis=1))
        check(run(reference, built, later, DEFAULT_TOLERANCE, out / "scores.csv", ["same"]) == 0,
              "more offset regions than the baseline don't fail the run")
        check(read_scores(later / "scores.csv")["same"].offset >= 1, "the baseline run still counts offset regions")
        pair("missing", badge, apart)
        before, now = read_scores(out / "scores.csv")["missing"], score("missing", reference / "missing.png", built / "missing.png", later, DEFAULT_TOLERANCE)
        check(now.real > before.real and worse(now, before), "more real regions than the baseline are worse")
        check(not worse(Score("x", 0.5, 9.0, 1, 5, 5, ""), before), "as many real regions as the baseline aren't worse, whatever the noise")

    for failure in failures:
        print(f"selftest failed: {failure}", file=sys.stderr)
    print("selftest passed" if not failures else f"{len(failures)} selftest checks failed")
    return 1 if failures else 0


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__.split("\n", 1)[0])
    parser.add_argument("--reference", type=Path)
    parser.add_argument("--built", type=Path)
    parser.add_argument("--out", type=Path)
    parser.add_argument("--tolerance", type=int, default=DEFAULT_TOLERANCE)
    parser.add_argument("--baseline", type=Path)
    parser.add_argument("--shots", nargs="+")
    parser.add_argument("--states", type=Path)
    parser.add_argument("--platform", choices=["mac", "windows", "linux"], default="mac")
    parser.add_argument("--selftest", action="store_true")
    arguments = parser.parse_args()
    if arguments.selftest:
        return selftest()
    if not (arguments.reference and arguments.built and arguments.out):
        parser.error("--reference, --built and --out are required")
    return run(arguments.reference, arguments.built, arguments.out, arguments.tolerance, arguments.baseline, arguments.shots,
               arguments.states, arguments.platform)


if __name__ == "__main__":
    sys.exit(main())
