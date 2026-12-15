#!/usr/bin/env python3
"""Builds one static HTML page comparing the ratified design pictures with the app's headless renders, screen by screen.

Usage:
  python3 scripts/compare-screens.py --design <dir> [--design <dir> ...] --built <dir> --out <dir>
                                     [--differences <file.json>] [--title <text>]
  python3 scripts/compare-screens.py --selftest

A design picture is named <shot>.<jpg|png>; a built render is <shot>.png, or <shot>--<note>.png for an extra
frame of the same shot. Built renders sit in the built dir itself or in one subfolder per palette.
The output folder holds index.html and copies of every picture it shows, so it can be moved or shared whole.
"""

from __future__ import annotations

import argparse
import base64
import datetime
import html
import json
import re
import shutil
import sys
import tempfile
from dataclasses import dataclass, field
from pathlib import Path

DESIGN_SUFFIXES = (".jpg", ".jpeg", ".png")
APP_PREFIX = "app-"
APP_SHOT = re.compile(r"^\d\d-")
LEADING_NUMBER = re.compile(r"^(\d+)")
IN_SCOPE_RANGES = ((101, 199), (201, 299), (301, 399), (401, 499), (501, 599), (601, 699), (1101, 1199))
APP_SCOPE = range(1, 10)
SKIPPED_APP_SHOTS = {"00-today"}
FIRST_PALETTE = "dark"


@dataclass
class BuiltFrame:
    """One built render: its palette (empty when the built dir has no subfolders), source file and note."""

    palette: str
    source: Path
    note: str = ""


@dataclass
class Shot:
    """One shot ID with its design picture, if any, and its built frames."""

    shot_id: str
    design: Path | None = None
    frames: list[BuiltFrame] = field(default_factory=list)


def is_app_shot_dir(directory: Path, stems: list[str]) -> bool:
    """A design dir holds the app's two-digit shots if its name says so or every stem is two-digit."""
    if directory.name.endswith("app-shots"):
        return True
    return bool(stems) and all(APP_SHOT.match(stem) for stem in stems)


def read_designs(directories: list[Path]) -> dict[str, Path]:
    """Maps each shot ID to its design picture; the first dir naming a shot wins."""
    designs: dict[str, Path] = {}
    for directory in directories:
        pictures = sorted(p for p in directory.iterdir() if p.is_file() and p.suffix.lower() in DESIGN_SUFFIXES)
        app_dir = is_app_shot_dir(directory, [p.stem for p in pictures])
        for picture in pictures:
            if picture.stem in SKIPPED_APP_SHOTS:
                continue
            shot_id = APP_PREFIX + picture.stem if app_dir else picture.stem
            designs.setdefault(shot_id, picture)
    return designs


def palette_order(name: str) -> tuple[int, str]:
    return (0 if name == FIRST_PALETTE else 1, name)


def read_built(directory: Path) -> dict[str, list[BuiltFrame]]:
    """Maps each shot ID to its built frames: palettes in order, each palette's main frame before its extras."""
    palettes = sorted((d.name for d in directory.iterdir() if d.is_dir()), key=palette_order)
    sources = [(name, directory / name) for name in palettes] if palettes else [("", directory)]
    built: dict[str, list[BuiltFrame]] = {}
    for palette, folder in sources:
        for png in sorted(folder.glob("*.png"), key=lambda p: ("--" in p.stem, p.stem)):
            shot_id, _, note = png.stem.partition("--")
            built.setdefault(shot_id, []).append(BuiltFrame(palette, png, note))
    return built


def is_app_id(shot_id: str) -> bool:
    return shot_id.startswith(APP_PREFIX) and bool(APP_SHOT.match(shot_id[len(APP_PREFIX):]))


def shot_number(shot_id: str) -> int | None:
    """The shot's leading digits as a number, after the app prefix for app shots; None when it has none."""
    match = LEADING_NUMBER.match(shot_id[len(APP_PREFIX):] if is_app_id(shot_id) else shot_id)
    return int(match.group(1)) if match else None


def sort_key(shot_id: str) -> tuple[int, int, str]:
    """App shots first, then numbered shots by number and the rest of the ID, then anything unnumbered."""
    number = shot_number(shot_id)
    if is_app_id(shot_id):
        return (0, number or 0, shot_id)
    if number is None:
        return (2, 0, shot_id)
    return (1, number, LEADING_NUMBER.sub("", shot_id))


def in_scope(shot_id: str) -> bool:
    """Whether a shot is one of the app's screens."""
    number = shot_number(shot_id)
    if number is None:
        return False
    if is_app_id(shot_id):
        return number in APP_SCOPE
    return any(low <= number <= high for low, high in IN_SCOPE_RANGES)


def text(value: str) -> str:
    return html.escape(value, quote=True)


def picture_link(href: str, alt: str, css_class: str = "") -> str:
    """A picture that opens full size in a new tab."""
    class_attr = f' class="{css_class}"' if css_class else ""
    return (f'<a href="{text(href)}" target="_blank" rel="noopener">'
            f'<img{class_attr} src="{text(href)}" alt="{text(alt)}" loading="lazy"></a>')


class PageWriter:
    """Copies the pictures into the output folder and writes index.html."""

    def __init__(self, out: Path):
        self.out = out
        (out / "design").mkdir(parents=True, exist_ok=True)
        (out / "built").mkdir(parents=True, exist_ok=True)

    def design_href(self, shot: Shot) -> str:
        target = self.out / "design" / f"{shot.shot_id}{shot.design.suffix.lower()}"
        shutil.copyfile(shot.design, target)
        return target.relative_to(self.out).as_posix()

    def built_href(self, frame: BuiltFrame) -> str:
        folder = self.out / "built" / frame.palette if frame.palette else self.out / "built"
        folder.mkdir(parents=True, exist_ok=True)
        target = folder / frame.source.name
        shutil.copyfile(frame.source, target)
        return target.relative_to(self.out).as_posix()

    def built_cell(self, shot: Shot) -> str:
        parts = []
        for frame in shot.frames:
            caption = " · ".join(part for part in (frame.palette, frame.note) if part)
            figure = picture_link(self.built_href(frame), f"{shot.shot_id} {caption}".strip())
            if caption:
                figure += f"<figcaption>{text(caption)}</figcaption>"
            parts.append(f"<figure>{figure}</figure>")
        return "".join(parts)

    def write(self, title: str, compared: list[Shot], not_built: list[Shot], unmatched: list[Shot],
              out_of_scope: list[str], differences: dict[str, str]) -> Path:
        """Writes index.html and returns its path."""
        rows = []
        for shot in compared:
            note = differences.get(shot.shot_id, "").strip()
            notes = f'<div class="notes">{text(note)}</div>' if note else '<span class="muted">Not reviewed yet</span>'
            rows.append(
                f'<tr id="{text(shot.shot_id)}"><th scope="row">{text(shot.shot_id)}</th>'
                f"<td>{picture_link(self.design_href(shot), shot.shot_id + ' design')}</td>"
                f"<td>{self.built_cell(shot)}</td><td>{notes}</td></tr>")
        waiting = "".join(
            f'<figure class="thumb">{picture_link(self.design_href(s), s.shot_id + " design")}'
            f"<figcaption>{text(s.shot_id)}</figcaption></figure>" for s in not_built)
        orphans = "".join(
            f'<figure class="thumb">{picture_link(self.built_href(f), s.shot_id)}'
            f"<figcaption>{text(f.source.name if not f.palette else f.palette + '/' + f.source.name)}</figcaption></figure>"
            for s in unmatched for f in s.frames)
        outside = "".join(f"<li>{text(shot_id)}</li>" for shot_id in out_of_scope)
        generated = datetime.datetime.now().astimezone().strftime("%Y-%m-%d %H:%M %Z")
        in_scope_count = len(compared) + len(not_built)
        page = f"""<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>{text(title)}</title>
<style>
body {{ margin: 0; padding: 24px; background: #05080f; color: #e6ebf3;
  font: 14px/1.5 Inter, system-ui, -apple-system, "Segoe UI", sans-serif; }}
h1 {{ font-size: 22px; margin: 0 0 4px; }}
h2 {{ font-size: 17px; margin: 40px 0 12px; }}
a {{ color: inherit; }}
img {{ max-width: 100%; height: auto; display: block; border: 1px solid #1c2433; }}
.muted, figcaption, .meta {{ color: #8a94a7; }}
.counts {{ margin: 8px 0 24px; }}
.counts span {{ margin-right: 20px; }}
table {{ width: 100%; border-collapse: collapse; table-layout: fixed; }}
th, td {{ border-top: 1px solid #1c2433; padding: 12px; vertical-align: top; text-align: left; }}
thead th {{ position: sticky; top: 0; background: #05080f; z-index: 1; }}
th[scope=row] {{ width: 140px; font-weight: 600; word-break: break-word; }}
td:last-child {{ width: 26%; }}
figure {{ margin: 0 0 12px; }}
.notes {{ white-space: pre-wrap; }}
.grid {{ display: grid; grid-template-columns: repeat(auto-fill, minmax(180px, 1fr)); gap: 16px; }}
details summary {{ cursor: pointer; font-size: 17px; font-weight: 600; margin: 40px 0 12px; }}
</style>
</head>
<body>
<h1>{text(title)}</h1>
<div class="meta">Generated {text(generated)}</div>
<div class="counts"><span>Shots in scope: {in_scope_count}</span><span>Built: {len(compared)}</span><span>Not built yet: {len(not_built)}</span></div>
<table>
<thead><tr><th scope="col">Shot</th><th scope="col">Design</th><th scope="col">Built</th><th scope="col">Differences</th></tr></thead>
<tbody>
{chr(10).join(rows)}
</tbody>
</table>
<h2>Not built yet</h2>
<div class="grid">{waiting or '<span class="muted">None</span>'}</div>
<h2>Built with no design</h2>
<div class="grid">{orphans or '<span class="muted">None</span>'}</div>
<details>
<summary>Out of this comparison</summary>
<ul>{outside or '<li class="muted">None</li>'}</ul>
</details>
</body>
</html>
"""
        index = self.out / "index.html"
        index.write_text(page, encoding="utf-8")
        return index


def build(designs_dirs: list[Path], built_dir: Path, out: Path, differences_file: Path | None, title: str) -> Path:
    """Reads the inputs, sorts every shot into its section and writes the page; returns index.html's path."""
    designs = read_designs(designs_dirs)
    built = read_built(built_dir)
    differences = json.loads(differences_file.read_text(encoding="utf-8")) if differences_file else {}

    compared, not_built, out_of_scope = [], [], []
    for shot_id in sorted(designs, key=sort_key):
        if not in_scope(shot_id):
            out_of_scope.append(shot_id)
        elif shot_id in built:
            compared.append(Shot(shot_id, designs[shot_id], built[shot_id]))
        else:
            not_built.append(Shot(shot_id, designs[shot_id]))
    unmatched = [Shot(shot_id, None, built[shot_id]) for shot_id in sorted(built, key=sort_key) if shot_id not in designs]

    return PageWriter(out).write(title, compared, not_built, unmatched, out_of_scope, differences)


# A 1x1 transparent PNG, enough for the self-test's fixtures.
TINY_PNG = base64.b64decode(
    "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==")


def selftest() -> int:
    """Builds a page from fixture dirs and checks each section; returns the exit code."""
    failures = []

    def check(condition: bool, what: str) -> None:
        if not condition:
            failures.append(what)

    with tempfile.TemporaryDirectory() as temp:
        root = Path(temp)
        finals, app_shots, built = root / "finals", root / "app-shots", root / "built"
        for folder in (finals, app_shots, built / "dark", built / "high-contrast-dark"):
            folder.mkdir(parents=True)
        for name in ("101-welcome.jpg", "1101a-add-field-menu.png", "151b-focus-labels.png", "202-vault.png",
                     "701-site-home.png", "990-map.png"):
            (finals / name).write_bytes(TINY_PNG)
        for name in ("00-today.png", "01-main.png", "09-agents.png"):
            (app_shots / name).write_bytes(TINY_PNG)
        for name in ("101-welcome.png", "101-welcome--hover.png", "app-01-main.png", "1101a-add-field-menu.png",
                     "999-orphan.png"):
            (built / "dark" / name).write_bytes(TINY_PNG)
        (built / "high-contrast-dark" / "101-welcome.png").write_bytes(TINY_PNG)
        differences = root / "differences.json"
        differences.write_text(json.dumps({"101-welcome": "Button <wider>\nTitle smaller"}), encoding="utf-8")

        designs = read_designs([finals, app_shots])
        check("app-01-main" in designs and "01-main" not in designs, "app shots get the app- prefix")
        check("app-00-today" not in designs and "00-today" not in designs, "00-today is skipped")
        check(in_scope("1101a-add-field-menu") and in_scope("app-09-agents"), "app shots and 1101 are in scope")
        check(not in_scope("701-site-home") and not in_scope("990-map"), "7xx and 990 are out of scope")
        frames = read_built(built)["101-welcome"]
        check([(f.palette, f.note) for f in frames] == [("dark", ""), ("dark", "hover"), ("high-contrast-dark", "")],
              "palettes in order, dark first, extra frame after its main one")
        check(sorted(designs, key=sort_key)[:3] == ["app-01-main", "app-09-agents", "101-welcome"],
              "app shots sort before numbered shots")

        out = root / "out"
        page = build([finals, app_shots], built, out, differences, "Selftest").read_text(encoding="utf-8")
        for shot_id in ("app-01-main", "101-welcome", "1101a-add-field-menu", "151b-focus-labels", "202-vault",
                        "app-09-agents", "999-orphan", "701-site-home", "990-map"):
            check(shot_id in page, f"page names {shot_id}")
        compared = page.split("<h2>Not built yet</h2>")[0]
        not_built = page.split("<h2>Not built yet</h2>")[1].split("<h2>Built with no design</h2>")[0]
        no_design = page.split("<h2>Built with no design</h2>")[1].split("<details>")[0]
        outside = page.split("<details>")[1]
        check('id="101-welcome"' in compared and 'id="app-01-main"' in compared, "built shots are compared")
        check(all(s in not_built for s in ("151b-focus-labels", "202-vault", "app-09-agents")),
              "not-built list holds the shots with no render")
        check("1101a-add-field-menu" not in not_built, "a built shot is not in the not-built list")
        check("999-orphan" in no_design, "a render with no design is listed")
        check("701-site-home" in outside and "701-site-home" not in compared, "out-of-scope shots are only listed")
        check("Button &lt;wider&gt;" in compared, "differences are escaped")
        check("Not reviewed yet" in compared, "unreviewed rows say so")
        check("Shots in scope: 6" in page and "Built: 3" in page and "Not built yet: 3" in page, "counts")
        check((out / "built" / "high-contrast-dark" / "101-welcome.png").is_file()
              and (out / "built" / "dark" / "101-welcome--hover.png").is_file()
              and (out / "design" / "101-welcome.jpg").is_file(), "pictures are copied into the output")
        check("http://" not in page and "https://" not in page, "no external resources")

    for failure in failures:
        print(f"compare-screens: selftest failed: {failure}", file=sys.stderr)
    if failures:
        return 1
    print("compare-screens: selftest passed.")
    return 0


def main() -> int:
    parser = argparse.ArgumentParser(description="Compare the design pictures with the app's renders, screen by screen.")
    parser.add_argument("--design", action="append", type=Path, default=[], help="a folder of design pictures; repeatable")
    parser.add_argument("--built", type=Path, help="the folder of built renders, flat or one subfolder per palette")
    parser.add_argument("--out", type=Path, help="the folder to write index.html and its pictures to")
    parser.add_argument("--differences", type=Path, help='JSON of {"<shot>": "differences text"}')
    parser.add_argument("--title", default="Design | built | differences")
    parser.add_argument("--selftest", action="store_true", help="check the script against fixtures and exit")
    args = parser.parse_args()

    if args.selftest:
        return selftest()
    if not args.design or not args.built or not args.out:
        parser.error("--design, --built and --out are required")
    for folder in [*args.design, args.built]:
        if not folder.is_dir():
            parser.error(f"not a folder: {folder}")
    index = build(args.design, args.built, args.out, args.differences, args.title)
    print(f"compare-screens: wrote {index}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
