"""Unchanged client bot A* and path publication fixtures. External publication
boundary is explicitly intercepted for search-only cases; no image patches.
"""
import os
import sys
import struct
sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_ESP, UC_X86_REG_EIP, UC_X86_REG_EAX, UC_X86_REG_ECX

t = T6mpImage()
world = t.alloc(64)
nodes = t.alloc(144 * 48)
smooth = t.alloc(288)
t.w32(0xd70874, world)
t.w32(world + 8, 48); t.w32(world + 12, nodes); t.w32(world + 32, smooth)
path = t.alloc(0x414); start = t.alloc(12); goal = t.alloc(12)
find = t.alloc(0x40); custom = t.alloc(12)
t.w32(find, path); t.w32(find + 4, start); t.w32(find + 8, goal)
t.w32(find + 12, nodes); t.w32(find + 16, nodes + 3 * 144)
t.w32(find + 24, 1); t.w32(find + 36, 1023); t.w32(find + 40, 1)
t.w32(path + 0x408, 1023); t.w32(path + 0x3d0, 0x80380)
t.w32(custom, nodes + 3 * 144); t.w32(custom + 4, 1); t.w32(custom + 8, 1023)
t.write(0x24e59cc, struct.pack('<H', 65535)) # canonical nopatrol constant, distinct from unnamed nodes

def graph(edges, positions):
    t.write(nodes, bytes(144 * 48))
    for i, position in enumerate(positions):
        node = nodes + i * 144
        t.wf(node + 24, *position)
        outgoing = edges.get(i, [])
        links = t.alloc(max(16, len(outgoing) * 16))
        t.write(node + 60, struct.pack('<H', len(outgoing)))
        t.write(node + 104, struct.pack('<h', len(outgoing)))
        t.w32(node + 64, links)
        for j, (target, cost) in enumerate(outgoing):
            t.wf(links + j * 16, cost)
            t.write(links + j * 16 + 4, struct.pack('<H', target))

search_routes = []
def publication_boundary(uc, address, size, user):
    if address != 0x902a10: return
    sp = uc.reg_read(UC_X86_REG_ESP)
    node = t.r32(sp + 12) # nodeTo, after stack goal/from/to
    chain = []
    while nodes <= node < nodes + 48 * 144:
        chain.append((node - nodes) // 144)
        node = t.r32(node + 128)
    search_routes.append(chain)
    uc.reg_write(UC_X86_REG_EAX, 1)
    uc.reg_write(UC_X86_REG_EIP, t.r32(sp)); uc.reg_write(UC_X86_REG_ESP, sp + 24)

handle = t.uc.hook_add(UC_HOOK_CODE, publication_boundary)
for name, edges, expected in [
    ('equal_cost_newest_first', {0: [(1, 1), (2, 1)], 1: [(3, 1)], 2: [(3, 1)]}, [3, 2, 0]),
    ('lower_cost_replaces_open', {0: [(1, 8), (2, 1)], 1: [(3, 1)], 2: [(1, 1), (3, 10)]}, [3, 1, 2, 0]),
]:
    graph(edges, [(-100, 0, 0), (0, 0, 0), (0, 0, 0), (0, 0, 0)])
    t.wf(goal, 0, 0, 0)
    before = len(search_routes)
    result = t.call(0x904cf0, [find, 1, custom, 0])
    assert result == 1 and len(search_routes) == before + 1
    assert search_routes[-1] == expected, (name, search_routes[-1])
    print(name, search_routes[-1])
t.uc.hook_del(handle)

published = []
def lookahead_boundary(uc, address, size, user):
    if address != 0x58a910: return
    sp = uc.reg_read(UC_X86_REG_ESP)
    assert uc.reg_read(UC_X86_REG_ECX) == path
    assert [t.r32(sp + 4 * i) for i in range(1, 5)] == [0, 0, 1, 0]
    published.append(t.read(path, 0x414))
    uc.reg_write(UC_X86_REG_EIP, t.r32(sp)); uc.reg_write(UC_X86_REG_ESP, sp + 20)
handle = t.uc.hook_add(UC_HOOK_CODE, lookahead_boundary)
sentinel_node = t.alloc(144)
for name, count, goal_position, expected_length, expected_first in [
    ('exact_node', 4, (300, 0, 0), 4, 3),
    ('off_node', 4, (350, 0, 0), 5, -1),
    ('equal_xy_different_z', 4, (300, 0, 45), 4, 3),
    ('truncated40', 40, (3900, 0, 0), 32, 31),
]:
    graph({i: [(i + 1, 100)] for i in range(count - 1)}, [(i * 100, 0, 0) for i in range(count)])
    for i in range(count): t.w32(nodes + i * 144 + 128, nodes + (i - 1) * 144 if i else sentinel_node)
    t.write(path, bytes(0x414)); t.w32(path + 0x3d0, 0x80380); t.w32(path + 0x408, 1023)
    t.wf(path + 0x3c4, 32768); t.wf(start, 0, 0, 0); t.wf(goal, *goal_position)
    end_node = nodes + (count - 1) * 144
    t.w32(find + 16, end_node)
    before = len(published)
    assert t.call(0x902a10, [goal, nodes, end_node, 1, find], regs={'ecx': path, 'edx': start}) == 1
    assert len(published) == before + 1
    length = struct.unpack('<h', t.read(path + 0x380, 2))[0]
    first = struct.unpack('<i', t.read(path + 24, 4))[0]
    assert length == expected_length and first == expected_first, (name, length, first)
    print(name, 'length', length, 'first', first, 'flags', hex(t.r32(path + 0x3d0)), 'final', t.rf(path + 0x390, 3))
t.uc.hook_del(handle)
for name, dangerous, disconnected, expected in [
    ('authored_smooth_cache', False, False, [3, 0]),
    ('danger_blocks_smoothing', True, False, [3, 2, 1, 0]),
    ('disconnected_blocks_smoothing', False, True, [3, 2, 1, 0]),
]:
    graph({0: [(1, 100)], 1: [(2, 100)], 2: [(3, 100)]}, [(i * 100, 0, 0) for i in range(4)])
    for i in range(4): t.w32(nodes + i * 144 + 128, nodes + (i - 1) * 144 if i else sentinel_node)
    t.write(smooth, bytes(288))
    bit = 3 * 48
    t.write(smooth + (bit >> 3), bytes([1 << (bit & 7)]))
    if dangerous: t.w32(nodes + 3 * 144 + 88, 1)
    if disconnected: t.write(nodes + 104, struct.pack('<h', 0))
    t.call(0x900b00, [nodes, nodes + 3 * 144, 1])
    node = nodes + 3 * 144; chain = []
    while nodes <= node < nodes + 48 * 144:
        chain.append((node - nodes) // 144); node = t.r32(node + 128)
    assert chain == expected, (name, chain)
    print(name, chain)
print('native source A*/publication boundary fixtures PASS; downstream lookahead and gameplay separate')
