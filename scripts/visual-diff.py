#!/usr/bin/env python3
"""Scores how closely each of the app's headless frames matches its design reference, pixel by pixel, with a heatmap each.

Usage:
  python3 scripts/visual-diff.py --reference <dir> --built <dir> --out <dir> [--tolerance N] [--baseline <scores.csv>]
                                 [--shots <name>...]
  python3 scripts/visual-diff.py --selftest

A reference is <shot>.png, a picture of the design drawn at the size the app draws its frame (1280 x 800 at 1x for a
window). A built frame is <shot>.png in --built, as ScreenExport's design folder names them. For each shot found in both,
it writes <out>/<shot>.png, the heatmap: the reference in grey with every pixel off by more than the tolerance in red, and
<out>/scores.csv with one line per shot:

  ssim      structural similarity of the two in grey, 1 for identical pictures
  off       the percentage of pixels whose largest channel differs by more than the tolerance (default 24 of 255)
  size      the built frame's size when it is not the reference's; the two are then compared on their common area

With --baseline, a scores.csv written before a change, each line also gives the earlier scores, and the run exits 1 when
any shot got worse by more than noise (ssim down 0.002 or off up 0.2 points), so a change to a shared part is kept only
when no shot that uses it gets worse. Needs Pillow and numpy.
"""

from __future__ import annotations

import argparse
import csv
import sys
import tempfile
from dataclasses import dataclass
from pathlib import Path

import numpy as np
from PIL import Image

DEFAULT_TOLERANCE = 24
SSIM_WINDOW = 8
# How much worse a shot may score than its baseline before the run fails: below these the change is rendering noise.
WORSE_SSIM = 0.002
WORSE_OFF = 0.2


@dataclass
class Score:
    shot: str
    ssim: float
    off: float
    size: str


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
    c1, c2 = (0.01 * 255) ** 2, (0.03 * 255) ** 2
    mx, my = box_mean(x, SSIM_WINDOW), box_mean(y, SSIM_WINDOW)
    vx = box_mean(x * x, SSIM_WINDOW) - mx * mx
    vy = box_mean(y * y, SSIM_WINDOW) - my * my
    cxy = box_mean(x * y, SSIM_WINDOW) - mx * my
    index = ((2 * mx * my + c1) * (2 * cxy + c2)) / ((mx * mx + my * my + c1) * (vx + vy + c2))
    return float(index.mean())


def off_mask(reference: np.ndarray, built: np.ndarray, tolerance: int) -> np.ndarray:
    return np.abs(reference - built).max(axis=2) > tolerance


def heatmap(reference: np.ndarray, mask: np.ndarray) -> Image.Image:
    shade = grey(reference) * 0.45
    picture = np.stack([shade, shade, shade], axis=2)
    picture[mask] = (255, 40, 40)
    return Image.fromarray(picture.clip(0, 255).astype(np.uint8))


def score(shot: str, reference_path: Path, built_path: Path, out: Path, tolerance: int) -> Score:
    reference, built = load(reference_path), load(built_path)
    size = "" if reference.shape == built.shape else f"{built.shape[1]}x{built.shape[0]}"
    reference, built = common(reference, built)
    mask = off_mask(reference, built, tolerance)
    heatmap(reference, mask).save(out / f"{shot}.png")
    return Score(shot, ssim(reference, built), float(mask.mean() * 100), size)


def read_scores(path: Path) -> dict[str, Score]:
    with path.open(newline="", encoding="utf-8") as file:
        return {row["shot"]: Score(row["shot"], float(row["ssim"]), float(row["off"]), row.get("size", ""))
                for row in csv.DictReader(file)}


def worse(now: Score, before: Score) -> bool:
    return now.ssim < before.ssim - WORSE_SSIM or now.off > before.off + WORSE_OFF


def run(reference: Path, built: Path, out: Path, tolerance: int, baseline: Path | None, shots: list[str] | None) -> int:
    out.mkdir(parents=True, exist_ok=True)
    names = sorted(path.stem for path in reference.glob("*.png") if (built / path.name).exists())
    if shots:
        names = [name for name in names if name in shots]
    if not names:
        print("no shot has both a reference and a built frame", file=sys.stderr)
        return 2
    scores = [score(name, reference / f"{name}.png", built / f"{name}.png", out, tolerance) for name in names]
    before = read_scores(baseline) if baseline else {}
    regressions = []
    with (out / "scores.csv").open("w", newline="", encoding="utf-8") as file:
        columns = ["shot", "ssim", "off", "size"] + (["ssim_before", "off_before"] if before else [])
        writer = csv.writer(file)
        writer.writerow(columns)
        for item in scores:
            row = [item.shot, f"{item.ssim:.4f}", f"{item.off:.2f}", item.size]
            earlier = before.get(item.shot)
            if earlier:
                row += [f"{earlier.ssim:.4f}", f"{earlier.off:.2f}"]
                if worse(item, earlier):
                    regressions.append(item.shot)
            writer.writerow(row)
            change = f"  (was {earlier.ssim:.4f}, {earlier.off:.2f}%)" if earlier else ""
            print(f"{item.shot:40} ssim {item.ssim:.4f}  off {item.off:6.2f}%{'  ' + item.size if item.size else ''}{change}")
    if regressions:
        print("worse than the baseline: " + ", ".join(regressions), file=sys.stderr)
        return 1
    return 0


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

        check(run(reference, built, out, DEFAULT_TOLERANCE, None, None) == 0, "a first run passes")
        scores = read_scores(out / "scores.csv")
        check(set(scores) == {"same", "moved", "smaller"}, "only shots with both pictures are scored")
        check(abs(scores["same"].ssim - 1) < 1e-9 and scores["same"].off == 0, "identical pictures score 1 and 0%")
        check(scores["moved"].ssim < 0.95 and scores["moved"].off > 1, "a moved block scores lower and is off")
        check(scores["smaller"].size == "100x60", "a built frame of another size names its size")
        check((out / "moved.png").exists(), "a heatmap is written per shot")
        mask = np.asarray(Image.open(out / "moved.png"))
        check(bool((mask[30, 32] == (255, 40, 40)).all()) and not (mask[5, 5] == (255, 40, 40)).all(),
              "the heatmap marks off pixels red and leaves the rest grey")

        Image.fromarray(np.roll(canvas, 12, axis=1)).save(built / "moved.png")
        check(run(reference, built, later, DEFAULT_TOLERANCE, out / "scores.csv", None) == 1,
              "a shot worse than its baseline fails the run")
        Image.fromarray(canvas).save(built / "moved.png")
        check(run(reference, built, later, DEFAULT_TOLERANCE, out / "scores.csv", None) == 0,
              "a shot better than its baseline passes")
        check(run(reference, built, later, DEFAULT_TOLERANCE, None, ["same"]) == 0
              and set(read_scores(later / "scores.csv")) == {"same"}, "--shots limits the run")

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
    parser.add_argument("--selftest", action="store_true")
    arguments = parser.parse_args()
    if arguments.selftest:
        return selftest()
    if not (arguments.reference and arguments.built and arguments.out):
        parser.error("--reference, --built and --out are required")
    return run(arguments.reference, arguments.built, arguments.out, arguments.tolerance, arguments.baseline, arguments.shots)


if __name__ == "__main__":
    sys.exit(main())
