#!/usr/bin/env python3
"""Scores how closely each of the app's headless frames matches its drawing, pixel by pixel, with a contrast diff each.

Usage:
  python3 scripts/visual-diff.py --reference <dir> --built <dir> --out <dir> [--tolerance N] [--baseline <scores.csv>]
                                 [--shots <name>...] [--states <states.json>] [--max-regions N] [--max-off P] [--platform mac|windows|linux]
  python3 scripts/visual-diff.py --selftest

A reference is <id>.png, a picture of the drawing at the size the app draws its frame (1280 x 800 at 1x for a window, a
part's own box for a component). A built frame is <id>.png in --built, under the same state or component ID. For each ID
found in both, it writes <out>/<id>.png, the contrast diff: the drawing dimmed to a quarter, every pixel off by more than
the tolerance drawn bright, and each region of differences boxed and numbered, so a reviewer can name each one. Then
<out>/scores.csv has one line per ID:

  ssim      structural similarity of the two in grey, 1 for identical pictures
  off       the percentage of pixels whose largest channel differs by more than the tolerance (default 24 of 255, which
            anti-aliasing alone stays under)
  regions   how many separate regions differ: 8 x 8 cells holding at least 4 off pixels, joined when they touch
  size      the built frame's size when it is not the reference's; the two are then compared on their common area
  pass      whether the ID is within its bar: at most --max-regions regions (default 3) and --max-off percent off (default 0.5)

A drawing and its build differ "very few and clear" when a reviewer can name every difference: so the bar counts regions,
a few at most, and allows only a small share of pixels off, about two words of body text in a window.

With --states, the list of drawn states, it also writes <out>/states.md: every listed state, scored, failed or missing
(no built frame), not the app or superseded by a later decision (neither gated), and the count of each; a state's own "max_regions" or "max_off" in the list overrides the bar. The run
exits 1 when a scored ID misses its bar. With --baseline, a scores.csv written before a change, each line also gives the
earlier scores, and the run exits 1 when any ID got worse by more than noise (ssim down 0.002, off up 0.2 points or more
regions). With --states, each box the list's "masks" give for --platform (default mac), a region of every listed window that the
operating system draws rather than the app, such as macOS's title-bar buttons, is taken from the drawing before scoring. Needs
Pillow and numpy.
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
from PIL import Image, ImageDraw

DEFAULT_TOLERANCE = 24
SSIM_WINDOW = 8
# A region is built from cells this many pixels square, each holding at least CELL_PIXELS off pixels, so a stray
# anti-aliased pixel is no region but a word that moved is one.
CELL = 8
CELL_PIXELS = 4
MAX_REGIONS = 3
MAX_OFF = 0.5
# How much worse an ID may score than its baseline before the run fails: below these the change is rendering noise.
WORSE_SSIM = 0.002
WORSE_OFF = 0.2


@dataclass
class Score:
    shot: str
    ssim: float
    off: float
    regions: int
    size: str
    passed: bool = True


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


def contrast_diff(reference: np.ndarray, built: np.ndarray, mask: np.ndarray, boxes: list) -> Image.Image:
    """The drawing dimmed to a quarter, each off pixel bright by how far it is off, and each region boxed and numbered."""
    shade = grey(reference) * 0.25
    picture = np.stack([shade, shade, shade], axis=2)
    strength = np.abs(reference - built).max(axis=2)
    bright = (150 + strength * 105 / 255)[mask]
    picture[mask] = np.stack([bright, bright, bright * 0.2], axis=1)
    image = Image.fromarray(picture.clip(0, 255).astype(np.uint8))
    draw = ImageDraw.Draw(image)
    for number, (left, top, right, bottom) in enumerate(boxes, 1):
        draw.rectangle((left - 2, top - 2, right + 2, bottom + 2), outline=(255, 60, 60))
        draw.text((left, max(top - 13, 0)), str(number), fill=(255, 60, 60))
    return image


def score(shot: str, reference_path: Path, built_path: Path, out: Path, tolerance: int, bar: tuple[int, float],
          masked: list[tuple[int, int, int, int]] = ()) -> Score:
    reference, built = load(reference_path), load(built_path)
    size = "" if reference.shape == built.shape else f"{built.shape[1]}x{built.shape[0]}"
    reference, built = common(reference, built)
    # What the operating system draws over the window, never the app, is taken from the drawing, so it counts as no difference.
    for left, top, width, height in masked:
        built[top:top + height, left:left + width] = reference[top:top + height, left:left + width]
    mask = off_mask(reference, built, tolerance)
    boxes = regions(mask)
    contrast_diff(reference, built, mask, boxes).save(out / f"{shot}.png")
    off = float(mask.mean() * 100)
    return Score(shot, ssim(reference, built), off, len(boxes), size, len(boxes) <= bar[0] and off <= bar[1] and not size)


def read_scores(path: Path) -> dict[str, Score]:
    with path.open(newline="", encoding="utf-8") as file:
        return {row["shot"]: Score(row["shot"], float(row["ssim"]), float(row["off"]), int(row.get("regions") or 0),
                                   row.get("size", "")) for row in csv.DictReader(file)}


def worse(now: Score, before: Score) -> bool:
    return now.ssim < before.ssim - WORSE_SSIM or now.off > before.off + WORSE_OFF or now.regions > before.regions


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
            detail = f"{found.regions} regions, {found.off:.2f}% off, ssim {found.ssim:.4f}" + (f", {found.size}" if found.size else "")
        counts[result] += 1
        lines.append(f"| `{state['id']}` | {result} | {detail} |")
    summary = (f"{len(states)} drawn states: {counts['pass'] + counts['fail']} rendered ({counts['pass']} pass, {counts['fail']} fail), "
               f"{counts['missing']} missing, {counts['not the app']} not the app, {counts['superseded']} superseded.")
    (out / "states.md").write_text(summary + "\n\n| State | Result | Detail |\n| --- | --- | --- |\n" + "\n".join(lines) + "\n",
                                   encoding="utf-8")
    print(summary)


def run(reference: Path, built: Path, out: Path, tolerance: int, baseline: Path | None, shots: list[str] | None,
        states: Path | None = None, bar: tuple[int, float] = (MAX_REGIONS, MAX_OFF), platform: str = "mac") -> int:
    out.mkdir(parents=True, exist_ok=True)
    listed = read_states(states) if states else []
    bars = {state["id"]: (state.get("max_regions", bar[0]), state.get("max_off", bar[1])) for state in listed}
    masked = read_masks(states, platform) if states else []
    windows = {state["id"] for state in listed}
    names = sorted(path.stem for path in reference.glob("*.png") if (built / path.name).exists())
    if shots:
        names = [name for name in names if name in shots]
    if not names:
        print("no ID has both a reference and a built frame", file=sys.stderr)
        return 2
    scores = [score(name, reference / f"{name}.png", built / f"{name}.png", out, tolerance, bars.get(name, bar),
                    masked if name in windows else []) for name in names]
    before = read_scores(baseline) if baseline else {}
    regressions = []
    with (out / "scores.csv").open("w", newline="", encoding="utf-8") as file:
        columns = ["shot", "ssim", "off", "regions", "size", "pass"] + (["ssim_before", "off_before", "regions_before"] if before else [])
        writer = csv.writer(file)
        writer.writerow(columns)
        for item in scores:
            row = [item.shot, f"{item.ssim:.4f}", f"{item.off:.2f}", item.regions, item.size, "yes" if item.passed else "no"]
            earlier = before.get(item.shot)
            if earlier:
                row += [f"{earlier.ssim:.4f}", f"{earlier.off:.2f}", earlier.regions]
                if worse(item, earlier):
                    regressions.append(item.shot)
            writer.writerow(row)
            change = f"  (was {earlier.ssim:.4f}, {earlier.off:.2f}%, {earlier.regions} regions)" if earlier else ""
            print(f"{item.shot:40} {'pass' if item.passed else 'FAIL'}  regions {item.regions:3}  off {item.off:6.2f}%  "
                  f"ssim {item.ssim:.4f}{'  ' + item.size if item.size else ''}{change}")
    if listed:
        states_table(listed, {item.shot: item for item in scores}, out)
    failed = [item.shot for item in scores if not item.passed]
    if failed:
        print("over the bar: " + ", ".join(failed), file=sys.stderr)
    if regressions:
        print("worse than the baseline: " + ", ".join(regressions), file=sys.stderr)
    return 1 if failed or regressions else 0


def selftest() -> int:
    """Scores made-up pictures with known differences; returns the exit code."""
    failures = []

    def check(condition: bool, what: str) -> None:
        if not condition:
            failures.append(what)

    with tempfile.TemporaryDirectory() as temp:
        root = Path(temp)
        reference, built, out, later = root / "reference", root / "built", root / "out", root / "later"
        for folder in (reference, built):
            folder.mkdir()
        canvas = np.zeros((80, 120, 3), dtype=np.uint8)
        canvas[20:40, 30:90] = (200, 210, 230)
        Image.fromarray(canvas).save(reference / "same.png")
        Image.fromarray(canvas).save(built / "same.png")
        Image.fromarray(canvas).save(reference / "moved.png")
        Image.fromarray(np.roll(canvas, 6, axis=1)).save(built / "moved.png")
        Image.fromarray(canvas).save(reference / "smaller.png")
        Image.fromarray(canvas[:60, :100]).save(built / "smaller.png")
        Image.fromarray(canvas).save(reference / "only-reference.png")
        speckled = canvas.copy()
        speckled[5, 5] = speckled[70, 110] = (255, 255, 255)
        Image.fromarray(canvas).save(reference / "speckled.png")
        Image.fromarray(speckled).save(built / "speckled.png")
        apart = canvas.copy()
        apart[2:10, 2:10] = apart[2:10, 100:110] = apart[60:70, 2:10] = apart[60:70, 100:110] = (255, 255, 255)
        Image.fromarray(canvas).save(reference / "apart.png")
        Image.fromarray(apart).save(built / "apart.png")

        check(run(reference, built, out, DEFAULT_TOLERANCE, None, None, bar=(100, 100)) == 1,
              "a frame of another size misses the bar")
        scores = read_scores(out / "scores.csv")
        check(set(scores) == {"same", "moved", "smaller", "speckled", "apart"}, "only IDs with both pictures are scored")
        check(abs(scores["same"].ssim - 1) < 1e-9 and scores["same"].off == 0 and scores["same"].regions == 0,
              "identical pictures score 1, 0% and no region")
        check(scores["moved"].ssim < 0.95 and scores["moved"].off > 1, "a moved block scores lower and is off")
        check(scores["moved"].regions == 2, "a moved block differs at its two edges, two regions")
        check(scores["speckled"].regions == 0, "stray pixels make no region")
        check(scores["apart"].regions == 4, "four patches apart are four regions")
        check(scores["smaller"].size == "100x60", "a built frame of another size names its size")
        diff = np.asarray(Image.open(out / "moved.png"))
        check(diff[30, 32, 0] > 150 and diff[30, 32, 2] < 100, "the contrast diff draws off pixels bright")
        check(diff[70, 60].max() < 20, "the contrast diff dims what matches")

        check(run(reference, built, later, DEFAULT_TOLERANCE, None, ["same", "speckled"]) == 0, "pictures within the bar pass")
        check(run(reference, built, later, DEFAULT_TOLERANCE, None, ["apart"], bar=(3, 100)) == 1, "four regions miss a bar of three")
        states = root / "states.json"
        states.write_text(json.dumps({"states": [{"id": "apart", "max_regions": 4}, {"id": "same"}, {"id": "only-drawn"},
                                                 {"id": "tray", "not_app": "the system draws it"},
                                                 {"id": "welcome", "superseded": "a later decision"}]}))
        check(run(reference, built, later, DEFAULT_TOLERANCE, None, ["apart", "same"], states, bar=(3, 100)) == 0,
              "a state's own bar overrides the default")
        table = (later / "states.md").read_text()
        check("5 drawn states: 2 rendered (2 pass, 0 fail), 1 missing, 1 not the app, 1 superseded." in table, "states.md counts each result")
        check("| `only-drawn` | missing |" in table, "a listed state with no frame is missing")
        masked = root / "masked.json"
        masked.write_text(json.dumps({"masks": {"os-buttons": {"why": "the system draws them", "mac": [[0, 0, 12, 12]], "windows": []}},
                                      "states": [{"id": "apart"}]}))
        check(run(reference, built, later, DEFAULT_TOLERANCE, None, ["apart"], masked, bar=(3, 100)) == 0,
              "a masked box counts as no difference on its platform")
        check(run(reference, built, later, DEFAULT_TOLERANCE, None, ["apart"], masked, bar=(3, 100), platform="windows") == 1,
              "a mask applies only on its own platform")

        Image.fromarray(canvas).save(built / "moved.png")
        run(reference, built, out, DEFAULT_TOLERANCE, None, ["moved"])
        Image.fromarray(np.roll(canvas, 12, axis=1)).save(built / "moved.png")
        check(run(reference, built, later, DEFAULT_TOLERANCE, out / "scores.csv", ["moved"], bar=(100, 100)) == 1,
              "an ID worse than its baseline fails the run")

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
    parser.add_argument("--max-regions", type=int, default=MAX_REGIONS)
    parser.add_argument("--max-off", type=float, default=MAX_OFF)
    parser.add_argument("--platform", choices=["mac", "windows", "linux"], default="mac")
    parser.add_argument("--selftest", action="store_true")
    arguments = parser.parse_args()
    if arguments.selftest:
        return selftest()
    if not (arguments.reference and arguments.built and arguments.out):
        parser.error("--reference, --built and --out are required")
    return run(arguments.reference, arguments.built, arguments.out, arguments.tolerance, arguments.baseline, arguments.shots,
               arguments.states, (arguments.max_regions, arguments.max_off), arguments.platform)


if __name__ == "__main__":
    sys.exit(main())
