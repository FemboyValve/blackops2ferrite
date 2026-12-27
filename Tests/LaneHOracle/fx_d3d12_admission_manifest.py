"""Prepare checksum-verified PSO pairs from the actual FX material census.

Does not compile or execute the native fixture. The coordinator owns that gate.
"""
import argparse
import hashlib
import json
import pathlib
import struct


def prepare(census, output):
    census = pathlib.Path(census).resolve()
    directory = pathlib.Path(str(census) + ".programs")
    rows = []
    programs = set()
    for material in json.loads(census.read_text(encoding="utf-8-sig")):
        for index, shader_pass in enumerate(material["Passes"]):
            pair = []
            for stage in ("Vertex", "Pixel"):
                program = shader_pass[stage]
                digest = program["Sha256"]
                if len(digest) != 64 or any(c not in "0123456789ABCDEF" for c in digest):
                    raise ValueError("Invalid SHA256 program identity")
                path = directory / (digest + ".dxbc")
                data = path.read_bytes()
                if hashlib.sha256(data).hexdigest().upper() != digest or len(data) != program["Size"]:
                    raise ValueError(f"Program changed: {path}")
                if data[:4] != b"DXBC":
                    raise ValueError(f"Missing DXBC container: {path}")
                tokens = []
                for n in range(struct.unpack_from("<I", data, 28)[0]):
                    offset = struct.unpack_from("<I", data, 32 + n * 4)[0]
                    if data[offset:offset + 4] in (b"SHDR", b"SHEX"):
                        tokens.append(struct.unpack_from("<I", data, offset + 8)[0])
                expected = 0x10040 if stage == "Vertex" else 0x40
                if tokens != [expected]:
                    raise ValueError(f"Expected unchanged {stage} SM4.0 program: {tokens}")
                pair.append(path.name)
                programs.add(path.name)
            name = material["Name"] + "_pass" + str(index)
            if any(c.isspace() for c in name):
                raise ValueError("Material identity contains whitespace")
            rows.append("\t".join([name, *pair, f'{shader_pass["LoadBits0"]:08x}',
                                   f'{shader_pass["LoadBits1"]:08x}']))
    if len(programs) != 8:
        raise ValueError(f"Expected eight authenticated source programs, found {len(programs)}")
    pathlib.Path(output).write_text("\n".join(rows) + "\n", encoding="ascii")
    print(f"Authenticated {len(programs)} original SM4 programs across {len(rows)} material passes.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("census")
    parser.add_argument("output")
    args = parser.parse_args()
    prepare(args.census, args.output)
