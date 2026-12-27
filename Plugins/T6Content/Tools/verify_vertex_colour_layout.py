"""Verify the client input-layout evidence used by retail vertex colour decoding."""
import argparse
import hashlib
import struct
from pathlib import Path


def verify(path):
    data = path.read_bytes()
    digest = hashlib.sha256(data).hexdigest()
    expected = "7abd1a532487b68d86462caec7ee8bf8b5d3642882347ebfd2b300da771a8752"
    if digest != expected:
        raise ValueError("unverified client image: establish its declaration-table evidence first")
    pe = struct.unpack_from("<I", data, 0x3C)[0]
    optional = pe + 24
    image_base = struct.unpack_from("<I", data, optional + 28)[0]
    count = struct.unpack_from("<H", data, pe + 6)[0]
    optional_size = struct.unpack_from("<H", data, pe + 20)[0]
    sections = []
    for index in range(count):
        header = optional + optional_size + index * 40
        _, address, raw_size, raw_offset = struct.unpack_from("<IIII", data, header + 8)
        sections.append((address, raw_size, raw_offset))

    def offset(address):
        relative = address - image_base
        for start, size, raw in sections:
            if start <= relative < start + size:
                return raw + relative - start
        raise ValueError(f"address {address:#x} is not backed by image bytes")

    # The declaration constructor at 0x733957/0x7339da/0x7339e2
    # reads (stream, byte offset, DXGI format), three bytes per source.
    sources = offset(0xD2AFE0)
    # MaterialVertexDeclType: PACKED=1, PACKED_WORLD=4; STREAM_SRC_COLOR=1.
    for declaration in (1, 4):
        entry = sources + (declaration * 11 + 1) * 3
        actual = tuple(data[entry:entry + 3])
        if actual != (0, 16, 28):
            raise ValueError(f"declaration {declaration}: unexpected colour descriptor {actual}")
    semantics = offset(0xD2B288)
    name, semantic_index = struct.unpack_from("<II", data, semantics)
    name_offset = offset(name)
    if data[name_offset:name_offset + 6] != b"COLOR\0" or semantic_index != 0:
        raise ValueError("unexpected colour semantic")
    print(f"PASS {digest}: PACKED/PACKED_WORLD stream 0 colour +16, DXGI RGBA8 UNORM (28), COLOR0")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("client", type=Path)
    verify(parser.parse_args().client)
