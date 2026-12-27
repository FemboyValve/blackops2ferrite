"""Reader for the "t6.clipmap" provider query data (Plugins/T6Content/Docs/T6ClipMapQueryData.md, format 1)."""
import struct

MAGIC = 0x4D433654


class ClipMapBlob:
    def __init__(self, data):
        self.data = data
        self.o = 0
        if self.u32() != MAGIC:
            raise ValueError('bad t6.clipmap magic')
        self.planes = self.array(20, lambda b: b)            # raw cplane_s
        self.nodes = self.array(8, lambda b: struct.unpack('<Ihh', b))
        self.leafs = self.array(44, lambda b: b)             # raw cLeaf_s
        self.brush_nodes = self.array(20, lambda b: b)       # axis, pad, count, contents, 12 data bytes
        self.leaf_brushes = self.array(2, lambda b: struct.unpack('<H', b)[0])
        self.materials = self.array(8, lambda b: struct.unpack('<ii', b))
        self.brushes = self.array(96, lambda b: b)
        self.sides = self.array(12, lambda b: struct.unpack('<Iii', b))
        self.brush_verts = self.array(12, lambda b: b)
        self.aabb_trees = self.array(32, lambda b: b)
        self.partitions = self.array(16, lambda b: b)
        self.verts = self.array(12, lambda b: b)
        count = self.u32()
        self.tri_indices = [struct.unpack_from('<H', data, self.o + 2 * i)[0] for i in range(count * 3)]
        self.o += count * 6
        self.uinds = self.array(2, lambda b: struct.unpack('<H', b)[0])
        if self.o != len(data):
            raise ValueError('trailing bytes')

    def u32(self):
        v = struct.unpack_from('<I', self.data, self.o)[0]
        self.o += 4
        return v

    def array(self, size, conv):
        n = self.u32()
        out = [conv(self.data[self.o + i * size:self.o + (i + 1) * size]) for i in range(n)]
        self.o += n * size
        return out

    def brush_node(self, index):
        b = self.brush_nodes[index]
        axis, count, contents = b[0], struct.unpack_from('<h', b, 2)[0], struct.unpack_from('<i', b, 4)[0]
        return axis, count, contents, b[8:20]
