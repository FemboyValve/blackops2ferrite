#!/usr/bin/env python3
"""DX12-native vs Vulkan-translated Original-mode visual diff oracle (B11a).

Isolates DXBC->SPIR-V shader translator parity by comparing DX12 and Vulkan captures of the
same Original-mode world-programs frame using compare.py (SSIM, mean_abs_diff_255, bands).

Offline comparison mode:
    python projects/BlackOps2CSharp/Tools/gfx/world_programs_oracle.py \
        --dx12-png <dx12.png> --vulkan-png <vulkan.png> \
        [--max-mean-diff 2.0] [--min-ssim 0.99] [--max-pixel-diff 16] [--max-band-delta 0.02] \
        [--diff-image <diff.png>] [--json <oracle.json>]

Live capture mode (invokes capture.ps1 -WorldPrograms Original -Backend dx12,vulkan):
    python projects/BlackOps2CSharp/Tools/gfx/world_programs_oracle.py \
        --capture --pose raid-spawn [--label b11a-original] [--out-root <dir>] \
        [--max-mean-diff 2.0] [--diff-image <diff.png>] [--json <oracle.json>]

Exit codes:
    0  DX12 vs Vulkan diff is within all configured thresholds.
    1  DX12 vs Vulkan diff exceeded one or more thresholds.
    2  Invalid CLI arguments, missing files, or capture invocation error.
"""
import argparse
import json
import os
import shutil
import subprocess
import sys
from datetime import datetime, timezone
from pathlib import Path
from typing import Any, Dict, List, Optional

SCRIPT_DIR = Path(__file__).resolve().parent
if str(SCRIPT_DIR) not in sys.path:
    sys.path.insert(0, str(SCRIPT_DIR))

import compare as gfx_compare  # noqa: E402


SCHEMA_VERSION = 1
VALID_CAPTURE_POSES = ("raid-spawn", "prison-inspection")


class OracleInputError(ValueError):
    """Raised on invalid arguments, missing PNGs, or capture command failure (exit code 2)."""


def evaluate_pair(
    dx12_png: Path,
    vulkan_png: Path,
    max_mean_diff: Optional[float],
    min_ssim: Optional[float],
    max_pixel_diff: Optional[float],
    max_band_delta: Optional[float],
    diff_image: Optional[Path] = None,
    pose: Optional[str] = None,
) -> Dict[str, Any]:
    if not dx12_png.is_file():
        raise OracleInputError(f"DX12 PNG not found: {dx12_png}")
    if not vulkan_png.is_file():
        raise OracleInputError(f"Vulkan PNG not found: {vulkan_png}")

    if diff_image is not None:
        diff_image.parent.mkdir(parents=True, exist_ok=True)

    comparison = gfx_compare.compare(
        str(dx12_png),
        str(vulkan_png),
        str(diff_image) if diff_image is not None else None,
    )

    failures: List[str] = []
    if max_mean_diff is not None and comparison["mean_abs_diff_255"] > max_mean_diff:
        failures.append(
            f"mean_abs_diff_255 {comparison['mean_abs_diff_255']:.4f}/255 > --max-mean-diff {max_mean_diff:.4f}/255"
        )
    if min_ssim is not None and comparison["ssim"] < min_ssim:
        failures.append(f"ssim {comparison['ssim']:.6f} < --min-ssim {min_ssim:.6f}")
    if max_pixel_diff is not None and comparison["max_abs_diff_255"] > max_pixel_diff:
        failures.append(
            f"max_abs_diff_255 {comparison['max_abs_diff_255']}/255 > --max-pixel-diff {max_pixel_diff}/255"
        )
    if max_band_delta is not None:
        for band_name, band in comparison["bands"].items():
            if abs(band["delta"]) > max_band_delta:
                failures.append(
                    f"band '{band_name}' luma delta {band['delta']:+.6f} exceeds --max-band-delta {max_band_delta:.6f}"
                )

    return {
        "schema": SCHEMA_VERSION,
        "oracle": "world_programs_dx12_vs_vulkan",
        "world_programs_mode": "Original",
        "pose": pose,
        "generated_utc": datetime.now(timezone.utc).isoformat(),
        "dx12_png": str(dx12_png),
        "vulkan_png": str(vulkan_png),
        "diff_image": str(diff_image) if diff_image is not None else None,
        "thresholds": {
            "max_mean_diff": max_mean_diff,
            "min_ssim": min_ssim,
            "max_pixel_diff": max_pixel_diff,
            "max_band_delta": max_band_delta,
        },
        "comparison": comparison,
        "passed": len(failures) == 0,
        "status": "pass" if len(failures) == 0 else "fail",
        "failures": failures,
    }


def _find_powershell(preferred: Optional[str]) -> str:
    if preferred:
        return preferred
    for candidate in ("pwsh", "powershell", "powershell.exe"):
        found = shutil.which(candidate)
        if found:
            return found
    raise OracleInputError("Could not locate pwsh or powershell on PATH.")


def capture_original_pair(
    pose: str,
    label: str,
    out_root: Path,
    game_dir: Optional[str],
    pwsh_exe: Optional[str],
    extra_args: List[str],
) -> tuple[Path, Path]:
    if pose not in VALID_CAPTURE_POSES:
        raise OracleInputError(f"Unsupported capture pose '{pose}'; expected one of {', '.join(VALID_CAPTURE_POSES)}")

    capture_script = SCRIPT_DIR / "capture.ps1"
    if not capture_script.is_file():
        raise OracleInputError(f"capture.ps1 not found at {capture_script}")

    shell = _find_powershell(pwsh_exe)
    out_root.mkdir(parents=True, exist_ok=True)

    cmd = [
        shell,
        "-NoProfile",
        "-ExecutionPolicy",
        "Bypass",
        "-File",
        str(capture_script),
        "-Backend",
        "dx12,vulkan",
        "-Pose",
        pose,
        "-Label",
        label,
        "-OutRoot",
        str(out_root),
        "-WorldPrograms",
        "Original",
    ]
    if game_dir:
        cmd.extend(["-GameDirectory", game_dir])
    if extra_args:
        cmd.extend(extra_args)

    env = os.environ.copy()
    env["T6_WORLD_PROGRAMS"] = "Original"

    proc = subprocess.run(cmd, env=env, check=False)
    if proc.returncode != 0:
        raise OracleInputError(f"capture.ps1 failed with exit code {proc.returncode} for pose '{pose}'")

    dx12_png = out_root / label / "dx12" / f"{pose}.png"
    vulkan_png = out_root / label / "vulkan" / f"{pose}.png"
    return dx12_png, vulkan_png


def build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(
        description="DX12-native vs Vulkan-translated Original-mode visual diff oracle (B11a)."
    )
    parser.add_argument("--dx12-png", type=Path, help="Offline DX12 Original-mode PNG path")
    parser.add_argument("--vulkan-png", type=Path, help="Offline Vulkan Original-mode PNG path")
    parser.add_argument(
        "--capture",
        action="store_true",
        help="Capture DX12 and Vulkan Original-mode frames via capture.ps1 -WorldPrograms Original",
    )
    parser.add_argument(
        "--pose",
        choices=VALID_CAPTURE_POSES,
        help="Capture pose when --capture is set (raid-spawn or prison-inspection)",
    )
    parser.add_argument(
        "--label",
        default="b11a-original",
        help="Capture label passed to capture.ps1 (default: b11a-original)",
    )
    parser.add_argument(
        "--out-root",
        type=Path,
        default=None,
        help="Capture output root directory passed to capture.ps1",
    )
    parser.add_argument("--game-dir", default=None, help="Optional T6 game directory override for capture.ps1")
    parser.add_argument("--pwsh", default=None, help="PowerShell executable to invoke capture.ps1")
    parser.add_argument(
        "--max-mean-diff",
        type=float,
        default=2.0,
        help="Maximum allowed mean_abs_diff_255 in 1/255 RGB steps (default: 2.0)",
    )
    parser.add_argument("--min-ssim", type=float, default=None, help="Optional minimum allowed SSIM (0..1)")
    parser.add_argument("--max-pixel-diff", type=float, default=None, help="Optional max_abs_diff_255 ceiling")
    parser.add_argument("--max-band-delta", type=float, default=None, help="Optional per-band luma delta ceiling")
    parser.add_argument("--diff-image", type=Path, default=None, help="Optional amplified (x8) diff PNG output path")
    parser.add_argument("--json", dest="json_out", type=Path, default=None, help="Optional JSON report output path")
    parser.add_argument(
        "--capture-arg",
        action="append",
        default=[],
        help="Extra argument forwarded to capture.ps1 (repeatable)",
    )
    return parser


def main(argv: Optional[List[str]] = None) -> int:
    parser = build_parser()
    args = parser.parse_args(argv)

    try:
        if args.capture:
            if args.dx12_png or args.vulkan_png:
                raise OracleInputError("Use either --capture --pose <pose> OR --dx12-png/--vulkan-png, not both.")
            if not args.pose:
                raise OracleInputError("--capture requires --pose (raid-spawn or prison-inspection).")
            out_root = args.out_root
            if out_root is None:
                engine_root = SCRIPT_DIR.parents[3]
                stamp = datetime.now(timezone.utc).strftime("%Y%m%d-%H%M%S")
                out_root = engine_root / "build" / f"t6-oracle-b11a-{stamp}"
            dx12_png, vulkan_png = capture_original_pair(
                pose=args.pose,
                label=args.label,
                out_root=out_root,
                game_dir=args.game_dir,
                pwsh_exe=args.pwsh,
                extra_args=args.capture_arg,
            )
        else:
            if not args.dx12_png or not args.vulkan_png:
                raise OracleInputError("Provide both --dx12-png and --vulkan-png, or pass --capture --pose <pose>.")
            dx12_png, vulkan_png = args.dx12_png, args.vulkan_png

        report = evaluate_pair(
            dx12_png=dx12_png,
            vulkan_png=vulkan_png,
            max_mean_diff=args.max_mean_diff,
            min_ssim=args.min_ssim,
            max_pixel_diff=args.max_pixel_diff,
            max_band_delta=args.max_band_delta,
            diff_image=args.diff_image,
            pose=args.pose,
        )
    except OracleInputError as exc:
        print(f"ERROR: {exc}", file=sys.stderr)
        return 2

    payload = json.dumps(report, indent=2) + "\n"
    if args.json_out:
        args.json_out.parent.mkdir(parents=True, exist_ok=True)
        args.json_out.write_text(payload, encoding="utf-8", newline="\n")
    else:
        print(payload, end="")

    c = report["comparison"]
    b = c["bands"]
    verdict = "PASS" if report["passed"] else "FAIL: " + "; ".join(report["failures"])
    print(
        f"DX12 vs Vulkan (Original): ssim={c['ssim']:.4f}  mean|d|={c['mean_abs_diff_255']:.3f}/255  "
        f"max|d|={c['max_abs_diff_255']}/255  frame={b['frame']['delta']:+.4f}  "
        f"sky={b['sky']['delta']:+.4f}  mid={b['mid']['delta']:+.4f}  {verdict}",
        file=sys.stdout if args.json_out else sys.stderr,
    )
    return 0 if report["passed"] else 1


if __name__ == "__main__":
    sys.exit(main())
