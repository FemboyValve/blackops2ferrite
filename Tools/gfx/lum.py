#!/usr/bin/env python3
"""Luma statistics of a capture (T6 graphics port plan, M0; Docs/T6SceneRadianceContract.md section 5 item 4).

The numbers are Rec.709 luma of the stored 8-bit values (0..1, no linearisation), the same measure as the contract's
"before" table (csc_scene/lum.py of the 2026-10-06 trial): whole frame, the sky band (top 15 % of the rows) and the mid
band (rows 35..80 %). Also per-channel means, luma percentiles and a 16-bin luma histogram, so a brightness regression
shows as a number and not only as a picture.

    python lum.py <image> [<image> ...] [--json <out.json>] [--crop-hud]

With one image and --json, writes that file; with several, writes one JSON object keyed by file name. Without --json,
prints the JSON. --crop-hud ignores the bottom 12 % of the rows (the HUD / viewmodel band) in the band statistics' "world"
entry. Needs numpy and Pillow.
"""
import argparse
import json
import os
import sys

import numpy as np
from PIL import Image

# Rec.709 luma weights (the contract's trial used these).
REC709 = np.array([0.2126, 0.7152, 0.0722], dtype=np.float64)

# Row bands as fractions of the image height: (name, top, bottom).
BANDS = (
    ("frame", 0.0, 1.0),
    ("sky", 0.0, 0.15),        # top 15 %
    ("mid", 0.35, 0.80),       # rows 35..80 %
    ("upper", 0.15, 0.35),
    ("lower", 0.80, 1.0),
)


def load_rgb(path):
    """The image as float64 RGB in 0..1 (alpha dropped)."""
    with Image.open(path) as image:
        rgb = np.asarray(image.convert("RGB"), dtype=np.float64) / 255.0
    return rgb


def luma(rgb):
    return rgb @ REC709


def band_rows(height, top, bottom):
    first = int(round(height * top))
    last = max(first + 1, int(round(height * bottom)))
    return first, min(last, height)


def stats(path, crop_hud=False):
    rgb = load_rgb(path)
    y = luma(rgb)
    height, width = y.shape
    result = {
        "file": os.path.basename(path),
        "width": width,
        "height": height,
        "measure": "Rec.709 luma of the stored 8-bit values, 0..1",
        "bands": {},
    }
    for name, top, bottom in BANDS:
        first, last = band_rows(height, top, bottom)
        band = y[first:last]
        result["bands"][name] = {
            "rows": [first, last],
            "mean": round(float(band.mean()), 6),
            "std": round(float(band.std()), 6),
        }
    if crop_hud:
        first, last = band_rows(height, 0.0, 0.88)
        result["bands"]["world"] = {"rows": [first, last], "mean": round(float(y[first:last].mean()), 6),
                                    "std": round(float(y[first:last].std()), 6)}
    result["mean"] = result["bands"]["frame"]["mean"]
    result["channels"] = {c: round(float(rgb[..., i].mean()), 6) for i, c in enumerate("rgb")}
    result["percentiles"] = {str(p): round(float(np.percentile(y, p)), 6) for p in (1, 5, 25, 50, 75, 95, 99)}
    histogram, _ = np.histogram(y, bins=16, range=(0.0, 1.0))
    result["histogram16"] = [round(float(h) / y.size, 6) for h in histogram]
    result["clipped"] = {"black": round(float((y <= 0.5 / 255).mean()), 6),
                         "white": round(float((y >= 254.5 / 255).mean()), 6)}
    return result


def main(argv):
    parser = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    parser.add_argument("images", nargs="+")
    parser.add_argument("--json", help="output file")
    parser.add_argument("--crop-hud", action="store_true")
    args = parser.parse_args(argv)
    results = [stats(path, args.crop_hud) for path in args.images]
    payload = results[0] if len(results) == 1 else {r["file"]: r for r in results}
    text = json.dumps(payload, indent=2)
    if args.json:
        with open(args.json, "w", encoding="utf-8", newline="\n") as out:
            out.write(text + "\n")
    else:
        print(text)
    for r in results:
        b = r["bands"]
        print(f"{r['file']}: frame {b['frame']['mean']:.3f}  sky {b['sky']['mean']:.3f}  mid {b['mid']['mean']:.3f}",
              file=sys.stdout if args.json else sys.stderr)
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
