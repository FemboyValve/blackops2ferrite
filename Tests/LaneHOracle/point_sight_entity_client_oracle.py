"""Execute unchanged client SV_SightTracePointToEntity004223a0 admission.

Actual entity, owner, contents, server DObj lookup and physics-map getters run;
no instructions or external callees are replaced. Geometry-negative fixtures
prove gates and the no-collmap fallback, not positive authored geometry or pose.
"""
import os, sys, struct
sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage

t = T6mpImage()
entities = t.alloc(0x31c * 3)
t.w32(0x28efd98, entities)
t.w32(0x28efd9c, 0x31c)
context = t.alloc(0x30)
models = t.alloc(4)
model = t.alloc(0xe8)
t.w32(models, model)
entity = entities + 0x31c
t.w32(entity, 1)
# DObj map index 1: actual Com_GetServerDObj returns this image-owned slot.
obj = 0x25ef1b8 + 0x7c
t.write(obj, bytes(0x7c))
t.write(obj + 9, b'\x01')
t.w32(obj + 0x78, models)
t.wf(context, -100, 15, 40, 100, 15, 40)

cases = [
    ('mask miss', 0, 0, 0, 1023, 1023, False),
    ('self0', 1, 0, 0, 1, 1023, False),
    ('self1', 1, 0, 0, 1023, 1, False),
    ('owner0', 1, 0, 1, 0, 1023, False),
    ('owner1', 1, 0, 1, 1023, 0, False),
    ('ordinary no object', 1, 0, 0, 1023, 1023, False),
    ('flags2 no object', 1, 2, 0, 1023, 1023, False),
    ('flags4 no object', 1, 4, 0, 1023, 1023, False),
    ('flags6 no object', 1, 6, 0, 1023, 1023, False),
    ('flags2 object without physics map', 1, 2, 0, 1023, 1023, True),
    ('flags6 object without physics map', 1, 6, 0, 1023, 1023, True),
]
for name, mask, flags, owner, pass0, pass1, has_object in cases:
    t.w32(entity + 0x118, 1)
    t.write(entity + 0xfa, bytes([flags]))
    t.write(entity + 0x14c, struct.pack('<H', owner))
    t.write(0x25ee1b8 + 2, struct.pack('<H', int(has_object)))
    t.w32(context + 0x18, pass0)
    t.w32(context + 0x1c, pass1)
    t.w32(context + 0x20, mask)
    t.w32(context + 0x24, 1)
    t.w32(context + 0x28, 0)
    assert t.call(0x4223a0, [context, 1]) == 0, name
    print(name, 'PASS')
# Full authored-physics fallback, including the actual TLS clip handle setter
# and CM_TransformedBoxSightTrace. No call interception and no movement kernel.
tls_array, tls_block, tls_values, trace_context, cell = [t.alloc(0x80) for _ in range(5)]
t.w32(0x7ff00000 + 0x2c, tls_array)
t.w32(0x343aa74, 0)
t.w32(tls_array, tls_block)
t.w32(tls_block + 0x58, tls_values)
t.w32(tls_values + 3 * 4, trace_context)
t.w32(trace_context + 0x14, cell)
collmaps, geom_list, geom, brush = t.alloc(4), t.alloc(12), t.alloc(0x44), t.alloc(0x60)
t.w32(model + 0xe0, collmaps)
t.write(model + 0xdc, b'\x01')
t.w32(collmaps, geom_list)
t.w32(geom_list, 1)
t.w32(geom_list + 4, geom)
t.w32(geom_list + 8, 1)
t.w32(geom, brush)
t.wf(brush, -10, -10, -10)
t.w32(brush + 12, 1)
t.wf(brush + 16, 10, 10, 10)
t.write(entity + 0xfa, b'\x02')
t.write(entity + 0x14c, b'\x00\x00')
t.w32(context + 0x18, 1023)
t.w32(context + 0x1c, 1023)
t.w32(context + 0x20, 1)
for name, start, end, expected in [
    ('physics entry', (-20, 0, 0), (0, 0, 0), 0xffffffff),
    ('physics miss', (-20, 20, 0), (20, 20, 0), 0),
    ('physics start inside', (0, 0, 0), (20, 0, 0), 0xffffffff),
]:
    t.wf(context, *start, *end)
    assert t.call(0x4223a0, [context, 1]) == expected, name
    print(name, 'PASS')
print('unchanged client point sight entity: 11 admission and 3 complete authored-physics fixtures PASS; posed DObj remains a separate gate')
