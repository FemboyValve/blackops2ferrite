"""Author the BO2 character preset with square, independently clamped move axes.

The neutral authoring preset uses a unit-circle movement action. BO2's pmove
normalizes the command itself, so keyboard diagonals must retain both full axes.
"""
import argparse
from pathlib import Path
import struct
import subprocess
import tempfile
import os


def configure_move(content_root: Path) -> bool:
    path = content_root / "Input" / "IA_Move.fasset"
    data = bytearray(path.read_bytes())
    # FAS1 version 2 (standard FNV-1a 64 asset ids) header + single IAA0 directory entry + the fixed IAA1 v1 payload.
    # Fail closed if the authoring format changes; preserve all identity/flags.
    if len(data) != 64:
        raise ValueError(f"{path}: expected a single 24-byte input-action payload")
    magic, version, asset_id, chunks = struct.unpack_from("<IIQI", data)
    tag, offset, size = struct.unpack_from("<IQQ", data, 20)
    payload_magic, payload_version, flags, value_type, policy, reserved, action_id = struct.unpack_from(
        "<IIIBBHQ", data, 40)
    if (magic, version, chunks, tag, offset, size, payload_magic, payload_version,
        value_type, reserved) != (0x31534146, 2, 1, 0x30414149, 40, 24, 0x31414149, 1, 2, 0):
        raise ValueError(f"{path}: unexpected input-action container or codec")
    if asset_id != 0x54321C13124CD752 or action_id != asset_id or flags & ~1 or policy not in (2, 3, 4):
        raise ValueError(f"{path}: invalid /Game/Input/IA_Move identity or policy")
    if policy == 3:
        return False
    data[53] = 3  # InputActionAggregationPolicy::Clamp: each axis stays in [-1, 1].
    # Atomic replacement: an interrupted run cannot publish a truncated package.
    temporary = None
    try:
        with tempfile.NamedTemporaryFile(dir=path.parent, delete=False) as stream:
            temporary = Path(stream.name)
            stream.write(data)
        os.replace(temporary, path)
        temporary = None
    finally:
        if temporary is not None:
            temporary.unlink(missing_ok=True)
    return True


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--content-root", type=Path, required=True)
    parser.add_argument("--world-import", type=Path,
                        help="FerriteWorldImport.exe; omit with --configure-only")
    parser.add_argument("--configure-only", action="store_true",
                        help="configure an existing authored character without regenerating it")
    args = parser.parse_args()
    if not args.configure_only:
        if args.world_import is None:
            parser.error("--world-import is required unless --configure-only is supplied")
        subprocess.run([str(args.world_import.resolve()), "--author-character",
                        str(args.content_root.resolve()), "Managed::BlackOps2CSharp::T6::Game::WalkingCharacter"], check=True)
    changed = configure_move(args.content_root.resolve())
    print(f"IA_Move: per-axis Clamp ({'updated' if changed else 'already configured'})")


if __name__ == "__main__":
    main()
