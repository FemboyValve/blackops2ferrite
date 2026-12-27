#!/usr/bin/env python3
"""Compare two captures: SSIM and per-band luma (T6 graphics port plan, M0).

    python compare.py <reference> <candidate> [--json out.json] [--diff-image diff.png]
                      [--min-ssim S] [--max-mean-diff D] [--max-pixel-diff P] [--max-band-delta B]

* reference: a retail screenshot (build/t6-gfx-ref/<pose>.png) or an earlier port capture;
  candidate: the port capture at the same pose. A candidate of another size is resampled (Lanczos) to the reference's.
* SSIM: Wang et al. 2004 on Rec.709 luma (8-bit scale, Gaussian window 11 x 11, sigma 1.5, K1 0.01, K2 0.03), the
  mean over the valid window positions; 1.0 = identical.
* Per band (lum.py's bands: frame, sky = top 15 %, mid = rows 35..80 %, upper, lower): both means and the delta
  candidate - reference (0..1 luma).
* Pixel differences in 1/255 steps: mean and max absolute difference over the RGB channels, and the share of pixels
  with any channel more than 1/255 apart.

Gates (each optional; exit status 1 when one fails, 0 otherwise): --min-ssim, --max-mean-diff and --max-pixel-diff
(1/255 steps), --max-band-delta (0..1 luma, every band). The determinism check of M0 is
`--max-mean-diff 1`: two captures of the same build are identical or within 1/255 on average.
Needs numpy and Pillow.
"""
import argparse
import json
import os
import sys

import numpy as np
from PIL import Image

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from lum import BANDS, REC709, band_rows  # noqa: E402


def load(path, size=None):
    with Image.open(path) as image:
        image = image.convert("RGB")
        resampled = size is not None and image.size != size
        if resampled:
            image = image.resize(size, Image.LANCZOS)
        return np.asarray(image, dtype=np.float64), resampled


def gaussian_kernel(size=11, sigma=1.5):
    x = np.arange(size, dtype=np.float64) - (size - 1) / 2.0
    k = np.exp(-(x * x) / (2.0 * sigma * sigma))
    return k / k.sum()


def filter_valid(image, kernel):
    """Separable correlation over the valid region (no padding)."""
    n = kernel.size
    rows = np.lib.stride_tricks.sliding_window_view(image, n, axis=0) @ kernel
    return np.lib.stride_tricks.sliding_window_view(rows, n, axis=1) @ kernel


def ssim(a, b):
    """Mean SSIM of two luma images on the 0..255 scale."""
    c1, c2 = (0.01 * 255) ** 2, (0.03 * 255) ** 2
    k = gaussian_kernel()
    mu_a, mu_b = filter_valid(a, k), filter_valid(b, k)
    aa, bb, ab = filter_valid(a * a, k), filter_valid(b * b, k), filter_valid(a * b, k)
    var_a, var_b, cov = aa - mu_a * mu_a, bb - mu_b * mu_b, ab - mu_a * mu_b
    numerator = (2 * mu_a * mu_b + c1) * (2 * cov + c2)
    denominator = (mu_a * mu_a + mu_b * mu_b + c1) * (var_a + var_b + c2)
    return float((numerator / denominator).mean())


def compare(reference_path, candidate_path, diff_image=None):
    reference, _ = load(reference_path)
    height, width = reference.shape[:2]
    candidate, resampled = load(candidate_path, (width, height))
    ya, yb = reference @ REC709, candidate @ REC709
    difference = np.abs(reference - candidate)
    result = {
        "reference": os.path.basename(reference_path),
        "candidate": os.path.basename(candidate_path),
        "size": [width, height],
        "candidate_resampled": resampled,
        "ssim": round(ssim(ya, yb), 6),
        "mean_abs_diff_255": round(float(difference.mean()), 4),
        "max_abs_diff_255": int(round(float(difference.max()))),
        "pixels_over_1_255": round(float((difference.max(axis=2) > 1.0).mean()), 6),
        "identical": bool(difference.max() == 0),
        "bands": {},
    }
    for name, top, bottom in BANDS:
        first, last = band_rows(height, top, bottom)
        a, b = float(ya[first:last].mean()) / 255.0, float(yb[first:last].mean()) / 255.0
        result["bands"][name] = {"rows": [first, last], "reference": round(a, 6), "candidate": round(b, 6),
                                 "delta": round(b - a, 6)}
    if diff_image:
        # Amplified absolute difference (x8), for looking at where two frames part.
        Image.fromarray(np.clip(difference * 8.0, 0, 255).astype(np.uint8)).save(diff_image)
    return result


def main(argv):
    parser = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    parser.add_argument("reference")
    parser.add_argument("candidate")
    parser.add_argument("--json")
    parser.add_argument("--diff-image")
    parser.add_argument("--min-ssim", type=float)
    parser.add_argument("--max-mean-diff", type=float, help="1/255 steps")
    parser.add_argument("--max-pixel-diff", type=float, help="1/255 steps")
    parser.add_argument("--max-band-delta", type=float, help="0..1 luma")
    args = parser.parse_args(argv)
    result = compare(args.reference, args.candidate, args.diff_image)
    failures = []
    if args.min_ssim is not None and result["ssim"] < args.min_ssim:
        failures.append(f"ssim {result['ssim']} < {args.min_ssim}")
    if args.max_mean_diff is not None and result["mean_abs_diff_255"] > args.max_mean_diff:
        failures.append(f"mean |diff| {result['mean_abs_diff_255']}/255 > {args.max_mean_diff}/255")
    if args.max_pixel_diff is not None and result["max_abs_diff_255"] > args.max_pixel_diff:
        failures.append(f"max |diff| {result['max_abs_diff_255']}/255 > {args.max_pixel_diff}/255")
    if args.max_band_delta is not None:
        for name, band in result["bands"].items():
            if abs(band["delta"]) > args.max_band_delta:
                failures.append(f"band {name} delta {band['delta']} beyond {args.max_band_delta}")
    result["gates"] = {"passed": not failures, "failures": failures}
    text = json.dumps(result, indent=2)
    if args.json:
        with open(args.json, "w", encoding="utf-8", newline="\n") as out:
            out.write(text + "\n")
    else:
        print(text)
    b = result["bands"]
    print(f"{result['candidate']} vs {result['reference']}: ssim {result['ssim']:.4f}  mean|d| "
          f"{result['mean_abs_diff_255']:.3f}/255  max|d| {result['max_abs_diff_255']}/255  frame {b['frame']['delta']:+.4f}  "
          f"sky {b['sky']['delta']:+.4f}  mid {b['mid']['delta']:+.4f}  {'PASS' if not failures else 'FAIL: ' + '; '.join(failures)}",
          file=sys.stdout if args.json else sys.stderr)
    return 0 if not failures else 1


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
