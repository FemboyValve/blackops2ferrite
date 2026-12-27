"""colgeom_visitor_inlined_t<300>::update (server 0x004711e0) over real maps, isolated in unicorn.

The retail `cm` (clipMap_t at 0x017f9800) is rebuilt in emulated memory from a "t6.clipmap" dump
(T6ContentTests world <install> <map> --dump-clipmap=<dir>), with the per-thread trace checkcount the walk
reads through fs:[0x2c]. Each scenario runs a sequence of updates on one persistent visitor (so both the
cached and the re-walk paths are exercised) and records the prims (type, index), overflow, bounds and mask.

usage: probe_visitor.py <clipmap dir> <out.json.gz> map [map ...]
"""
import gzip
import json
import os
import random
import struct
import sys

from clipmap_blob import ClipMapBlob
from retail_image import RetailImage, TEB

UPDATE = 0x004711e0
VTABLE = 0x00ae4604
CM = 0x017f9800
INFO = CM + 8


def f32(v):
    return struct.unpack('<f', struct.pack('<f', v))[0]


def bits(v):
    return struct.unpack('<I', struct.pack('<f', v))[0]


class RetailClipMap:
    def __init__(self, img, blob):
        self.img, self.m = img, blob
        m = blob
        w = img.write
        planes = img.alloc(20 * max(1, len(m.planes)))
        for i, p in enumerate(m.planes):
            w(planes + 20 * i, p)
        nodes = img.alloc(8 * max(1, len(m.nodes)))
        for i, (plane, c0, c1) in enumerate(m.nodes):
            w(nodes + 8 * i, struct.pack('<Ihh', planes + 20 * plane, c0, c1))
        leafs = img.alloc(44 * max(1, len(m.leafs)))
        for i, leaf in enumerate(m.leafs):
            w(leafs + 44 * i, leaf)
        leaf_brushes = img.alloc(2 * max(1, len(m.leaf_brushes)))
        w(leaf_brushes, struct.pack('<%dH' % len(m.leaf_brushes), *m.leaf_brushes))
        brush_nodes = img.alloc(20 * max(1, len(m.brush_nodes)))
        for i in range(len(m.brush_nodes)):
            axis, count, contents, data = m.brush_node(i)
            if count > 0:
                first = struct.unpack_from('<I', data, 0)[0]
                data = struct.pack('<III', leaf_brushes + 2 * first, 0, 0)
            w(brush_nodes + 20 * i, struct.pack('<BBhi', axis, 0, count, contents) + data)
        materials = img.alloc(12 * max(1, len(m.materials)))
        for i, (sf, cf) in enumerate(m.materials):
            w(materials + 12 * i, struct.pack('<Iii', 0, sf, cf))
        brushes = img.alloc(96 * max(1, len(m.brushes)))
        for i, b in enumerate(m.brushes):
            w(brushes + 96 * i, b[0:12] + b[12:16] + b[16:28] + b[28:32])
        trees = img.alloc(32 * max(1, len(m.aabb_trees)))
        for i, t in enumerate(m.aabb_trees):
            w(trees + 32 * i, t)
        partitions = img.alloc(16 * max(1, len(m.partitions)))
        for i, p in enumerate(m.partitions):
            w(partitions + 16 * i, p)
        img.write(CM, b'\0' * 332)
        w32 = img.w32
        w32(INFO + 0, len(m.planes)); w32(INFO + 4, planes)
        w32(INFO + 8, len(m.materials)); w32(INFO + 12, materials)
        w32(INFO + 24, len(m.brush_nodes)); w32(INFO + 28, brush_nodes)
        w32(INFO + 32, len(m.leaf_brushes)); w32(INFO + 36, leaf_brushes)
        w(INFO + 56, struct.pack('<H', len(m.brushes))); w32(INFO + 60, brushes)
        w32(CM + 92, len(m.nodes)); w32(CM + 96, nodes)
        w32(CM + 100, len(m.leafs)); w32(CM + 104, leafs)
        w32(CM + 128, len(m.partitions)); w32(CM + 132, partitions)
        w32(CM + 136, len(m.aabb_trees)); w32(CM + 140, trees)
        self.brushes, self.trees = brushes, trees
        # TraceThreadInfo: fs:[0x2c] -> TLS array -> [0] block -> +0x14 -> +0xc -> checkcount
        # { ushort global; ushort *partitions (+4); ushort *brushes (+8); ... }.
        cc = img.alloc(0x20)
        w32(cc + 4, img.alloc(2 * max(1, len(m.partitions))))
        w32(cc + 8, img.alloc(2 * max(1, len(m.brushes))))
        inner = img.alloc(0x20)
        w32(inner + 0xc, cc)
        block = img.alloc(0x20)
        w32(block + 0x14, inner)
        array = img.alloc(0x10)
        w32(array, block)
        img.w32(TEB + 0x2c, array)

    def prim(self, type_, ptr):
        if type_ == 1:
            return [1, (ptr - self.brushes) // 96]
        return [0, (ptr - self.trees) // 32]


def main():
    clip_dir, out_path, maps = sys.argv[1], sys.argv[2], sys.argv[3:]
    img = RetailImage()
    # intersect_box's leafList overflow only logs (Com_Printf, cdecl): return at once in the isolated harness.
    img.write(0x00665f50, bytes([0xc3]))
    rng = random.Random(11)
    output = []
    for name in maps:
        blob = ClipMapBlob(open(os.path.join(clip_dir, name + '.t6cm'), 'rb').read())
        img.reset_heap()
        cm = RetailClipMap(img, blob)
        centers = []
        for b in blob.brushes:
            mn = struct.unpack_from('<3f', b, 0)
            mx = struct.unpack_from('<3f', b, 16)
            if all(abs(v) < 60000 for v in mn + mx):
                centers.append([(a + c) * 0.5 for a, c in zip(mn, mx)])
        scenarios = []
        for s in range(150):
            visitor = img.alloc(0x88 + 8 * 300 + 16)
            img.w32(visitor, VTABLE)
            img.wfbits(visitor + 0x10, *([bits(1e38)] * 3))
            img.wfbits(visitor + 0x20, *([bits(-1e38)] * 3))
            base = rng.choice(centers)
            calls = []
            position = [f32(c + rng.uniform(-150, 150)) for c in base]
            for c in range(8):
                step = [rng.uniform(-40, 40) for _ in range(3)] if rng.random() < 0.8 else \
                    [rng.uniform(-400, 400) for _ in range(3)]
                position = [f32(p + d) for p, d in zip(position, step)]
                half = [15.0, 15.0]
                mn = [f32(position[0] - 15), f32(position[1] - 15), f32(position[2])]
                mx = [f32(position[0] + 15), f32(position[1] + 15), f32(position[2] + rng.choice([30.0, 50.0, 70.0]))]
                if rng.random() < 0.1:
                    # a long sweep's box: large enough to overflow the 300 prims
                    grow = rng.uniform(300, 1500)
                    mn = [f32(v - grow) for v in mn]
                    mx = [f32(v + grow) for v in mx]
                mask = rng.choice([0x3818813 | 0x2818011, 0x3818813, 0x2818011, 0x3818813 | 0x810011])
                expand = [70.0, 70.0, 20.0]
                a_mn, a_mx, a_ex = img.alloc(16), img.alloc(16), img.alloc(16)
                img.wf(a_mn, *mn); img.wf(a_mx, *mx); img.wf(a_ex, *expand)
                img.call(UPDATE, (a_mn, a_mx, mask, a_ex), ecx=visitor)
                count = img.r32(visitor + 0x80)
                prims = []
                for i in range(count):
                    t, p = struct.unpack('<II', img.read(visitor + 0x88 + 8 * i, 8))
                    prims.append(cm.prim(t, p))
                calls.append({
                    'mn': [bits(v) for v in mn], 'mx': [bits(v) for v in mx], 'mask': mask,
                    'overflow': img.read(visitor + 0x84, 1)[0], 'prims': prims,
                    'vmn': img.rfbits(visitor + 0x10, 3), 'vmx': img.rfbits(visitor + 0x20, 3),
                    'vmask': img.r32(visitor + 0x74),
                })
            scenarios.append(calls)
        output.append({'map': name, 'scenarios': scenarios})
        print(name, sum(len(c['prims']) for s in scenarios for c in s), 'prims')
    with gzip.open(out_path, 'wt') as out:
        json.dump(output, out)


if __name__ == '__main__':
    main()
