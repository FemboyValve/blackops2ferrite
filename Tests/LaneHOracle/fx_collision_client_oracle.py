"""Original t6mp FX collision response and dispatcher numeric evidence.

00819880 and all velocity/rest/orientation helpers execute unchanged; these are
explicit collision RESPONSE fixtures with supplied traces, not fake world trace
acceptance. Response helpers are unchanged; explicit caller/tree fixtures intercept only
query/publication boundaries. A real scene collision query
and generic rigid body ownership remain separate integration requirements.
"""
import os
import sys
sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage

t = T6mpImage()
update, definition, trace = t.alloc(0x80), t.alloc(292), t.alloc(64)
old_world, base_velocity, local_origin = t.alloc(12), t.alloc(12), t.alloc(12)
samples = t.alloc(192)
t.w32(update + 8, definition)
t.w32(update + 0x68, local_origin)
t.w32(update + 0x6c, base_velocity)
t.w32(update + 0x50, 1000)
t.w32(update + 0x54, 2000)
t.wf(update + 0x4c, 1000)
t.wf(update + 0x14, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1)
t.write(definition + 0xba, b'\x01')
t.w32(definition + 0xbc, samples)
t.wf(definition + 0xa4, .5, 0)

cases = [
    # kill-on-impact floors elapsed time; does not change base velocity/local origin.
    (0x400, .25, (0, 0, 1), (10, 20, -30), (10, 20, -30), 1012,
     [0x40200000, 0x40a00000, 0xc0f00000], [10, 20, -30], 255),
    (0, .25, (0, 0, 1), (10, 20, -30), (10, 20, -30), 1012,
     [0x40200000, 0x40a00000, 0xc0f00000], [5, 10, 15], 255),
    (0, .33, (1, 0, 0), (10, 20, -30), (10, 20, -30), 1016,
     [0x40533334, 0x40d33334, 0xc11e6667], [-5, 10, -15], 255),
    # zero-time low-speed floor impact terminates the remaining step and rests.
    (0, 0, (0, 0, 1), (.1, .1, -.1), (1, 2, 3), 1050,
     [0, 0, 0], [0, 0, 0], 1),
]
for flags, fraction, normal, velocity, end, expected_time, position_bits, expected_vel, rest in cases:
    t.w32(definition, flags)
    t.wf(trace, *normal)
    t.wf(trace + 16, fraction)
    t.wf(base_velocity, *velocity)
    t.wf(old_world, 0, 0, 0)
    t.wf(local_origin, 0, 0, 0)
    t.wf(update + 0x70, *end)
    t.w32(update + 0x10, 255)
    result = t.call(0x00819880, [0, trace, 1000, 1050, old_world], regs={'eax': update})
    assert result == expected_time
    assert t.rbits(update + 0x70, 3) == position_bits
    assert t.rf(base_velocity, 3) == expected_vel
    assert t.r32(update + 0x10) == rest
    if flags & 0x400:
        assert t.rf(local_origin, 3) == [0, 0, 0]
    elif rest == 255:
        assert t.rbits(local_origin, 3) == position_bits
        assert t.rbits(old_world, 3) == position_bits
    print('actual00819880 flags/fraction', hex(flags), fraction, 'time', result,
          'position bits', [hex(x) for x in position_bits], 'velocity', expected_vel,
          'atRestFraction', rest, 'PASS')

# Authenticated dispatcher: rigid model physics bypasses local integration even
# when authored colliding flag is also present. Its position belongs to physics.
t.write(definition + 0xb8, b'\x07')
t.w32(definition, 0x08000200)
t.wf(update + 0x70, 123, 456, 789)
t.wf(local_origin, 4, 5, 6)
before = t.read(update, 0x80), t.read(local_origin, 12), t.read(base_velocity, 12)
assert t.call(0x0081a160, [0], regs={'eax': update}) == 1
assert before == (t.read(update, 0x80), t.read(local_origin, 12), t.read(base_velocity, 12))
print('actual0081a160 physical model bypasses particle integration PASS')

# At-rest colliding particles still transform retained local origin by the
# current orientation, without tracing or modifying velocity.
t.write(definition + 0xb8, b'\x00')
t.w32(definition, 0x200)
t.w32(update + 0x10, 1)
t.wf(update + 0x14, 10, 20, 30, 1, 0, 0, 0, 1, 0, 0, 0, 1)
t.wf(local_origin, 4, 5, 6)
before_velocity = t.read(base_velocity, 12)
assert t.call(0x0081a160, [0], regs={'eax': update}) == 1
assert t.rf(update + 0x70, 3) == [14, 25, 36]
assert t.read(base_velocity, 12) == before_velocity
print('actual00819e80 at-rest retained local origin transform PASS')

# Original rest helper is unbounded and caller stores only the low byte; no
# saturation to 254 or sentinel avoidance is present in the client.
import struct
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_XMM0, UC_X86_REG_EIP, UC_X86_REG_ESP
for impact_time, expected in [(1000, 0), (1001, 1), (1999, 255), (2000, 255), (2001, 256), (2100, 281)]:
    t.uc.reg_write(UC_X86_REG_XMM0, struct.unpack('<I', struct.pack('<f', impact_time))[0])
    t.call(0x008188b0, regs={'eax': update})
    assert int(t.st0()) == expected
    print('actual008188b0 rest absolute time', impact_time, 'raw', expected,
          'stored byte', expected & 255, 'PASS')

# Original impact orientation and command construction execute unchanged. Only
# its final deferred spawn queue insertion is captured, separately from the real
# sound queue proof. This establishes command values, not allocator acceptance.
system, effect, normal = t.alloc(0x380), t.alloc(0xc0), t.alloc(12)
t.w32(update, effect)
t.w32(effect + 0xb0, 17)
t.wf(update + 0x70, 2, 3, 4)
commands = []
def capture_spawn(uc, address, size, data):
    if address != 0x0055eba0:
        return
    sp = uc.reg_read(UC_X86_REG_ESP)
    commands.append(t.rbits(t.r32(sp + 8), 14))
    uc.reg_write(UC_X86_REG_EIP, t.r32(sp))
    uc.reg_write(UC_X86_REG_ESP, sp + 4)
hook = t.uc.hook_add(UC_HOOK_CODE, capture_spawn)
for direction, quat in [
    ((0, 0, 1), [0x3f3504f3, 0, 0x3f3504f3, 0]),
    ((1, 0, 0), [0xbf3504f3, 0x80000000, 0, 0x3f3504f3]),
    ((0, .6, .8), [0x3f2bbae3, 0x3e64f92f, 0x3f2bbae3, 0x3e64f92f]),
]:
    commands.clear()
    t.wf(normal, *direction)
    t.call(0x00819810, [system, 0x1234, 1012], regs={'eax': normal, 'ecx': update})
    assert commands == [quat + [0x40000000, 0x40400000, 0x40800000, 0,
                                0x1234, 1012, 17, 2047, 511, 1023]], commands
    print('actual00819810 impact direction', direction, 'quaternion bits',
          [hex(v) for v in quat], 'time1012/no-parent-bolt PASS')
t.uc.hook_del(hook)

# Complete original ordinary element caller. Supply an explicit controlled trace
# at the trace boundary; all caller/response/emission/attachment/death functions
# execute unchanged. This is lifecycle proof, not positive real-world collision.
caller_effect, effect_def, element = t.alloc(0x110), t.alloc(64), t.alloc(48)
t.w32(effect_def + 0x1c, definition)
t.write(effect_def + 8, struct.pack('<h', 1))
t.w32(definition, 0x640)
t.w32(definition + 0x30, 1000)
t.w32(definition + 0xe0, 0x1234)
t.w32(definition + 0xe4, 0x1235)
t.write(element + 2, b'\xff')
t.w32(element + 4, 1000)
t.wf(element + 8, 100, 0, 0)
for frame_offset in (0x30, 0x4c, 0x68):
    t.wf(caller_effect + frame_offset, 0, 0, 0, 1, 10, 20, 30)
t.w32(caller_effect + 0xb0, 17)
commands.clear()
def controlled_trace(uc, address, size, data):
    if address != 0x005cae50:
        return
    sp = uc.reg_read(UC_X86_REG_ESP)
    trace_address = t.r32(sp + 4)
    t.write(trace_address, bytes(64))
    t.wf(trace_address, 0, 0, 1)
    t.wf(trace_address + 16, .25)
    uc.reg_write(UC_X86_REG_EIP, t.r32(sp))
    uc.reg_write(UC_X86_REG_ESP, sp + 4)
trace_hook = t.uc.hook_add(UC_HOOK_CODE, controlled_trace)
spawn_hook = t.uc.hook_add(UC_HOOK_CODE, capture_spawn)
result = t.call(0x0081a790, [system, caller_effect, effect_def, 1000, 1050], regs={'esi': element})
t.uc.hook_del(trace_hook)
t.uc.hook_del(spawn_hook)
assert result == 0
assert commands == [
    [0x3f3504f3, 0, 0x3f3504f3, 0, 0x41340000, 0x41a00000, 0x41f00000, 0,
     0x1234, 1012, 17, 2047, 511, 1023],
    [0, 0, 0, 0x3f800000, 0x41200000, 0x41a00000, 0x41f00000, 0,
     0x1235, 1000, 17, 2047, 511, 1023],
], commands
print('actual0081a790 REMOVE: impact time1012 clipped11.25,20,30; death time1000 retained10,20,30; unbolted owner17 PASS')

# Authenticate CM shape setup independently of collision response. The unchanged
# initializer, wrapper and CM_Trace execute with real TLS; only the downstream
# tree/position boundary is observed. This proves shape transport, not contacts.
from t6mp_image import TEB
q = T6mpImage()
tls_array, tls_block, tls_values, trace_thread, models = [q.alloc(128) for _ in range(5)]
q.w32(TEB + 0x2c, tls_array)
q.w32(0x01337984, 0)
q.w32(tls_array, tls_block)
q.w32(tls_block + 0x58, tls_values)
q.w32(tls_values + 12, trace_thread)
q.w32(0x02531d90, 1)
q.w32(0x02531d94, models)
assert q.call(0x00635ef0, [3]) == trace_thread
captured = []
def shape_boundary(uc, address, size, data):
    if address not in (0x00885b00, 0x008846c0):
        return
    sp = uc.reg_read(UC_X86_REG_ESP)
    tw = q.r32(sp + 4)
    captured.append((address, q.rf(tw + 0x40, 3), q.rf(tw + 0x70, 3),
        q.rf(tw + 0xc0, 2), q.rf(tw + 0x80, 3), q.rf(tw + 0x90, 3),
        q.r32(tw + 0xb8), q.read(tw + 0xbc, 1)[0]))
    uc.reg_write(UC_X86_REG_EIP, q.r32(sp))
    uc.reg_write(UC_X86_REG_ESP, sp + 4)
q.uc.hook_add(UC_HOOK_CODE, shape_boundary)
result, start, end, mins, maxs, context = [q.alloc(128) for _ in range(6)]
q.w32(context, 0x811)
for label, lo, hi, destination, mask, radius, offset in [
    ('asymmetric', (-2,-4,-6),(4,8,10),(40,50,60),0x2811,3,5),
    ('zero-x', (0,-2,-3),(0,2,3),(40,50,60),0x2811,0,3),
    ('zero-y', (-1,0,-3),(1,0,3),(40,50,60),0x2811,1,2),
    ('point', (0,0,0),(0,0,0),(40,50,60),0x2811,0,0),
    ('alternate-mask', (-1,-2,-3),(1,2,3),(40,50,60),0x2c11,1,2),
    ('stationary', (-1,-2,-3),(1,2,3),(10,20,30),0x2811,1,2),
]:
    captured.clear()
    q.wf(start,10,20,30); q.wf(end,*destination)
    q.wf(mins,*lo); q.wf(maxs,*hi)
    q.call(0x005cae50,[result,start,end,mins,maxs,mask,context])
    assert len(captured) == 1
    address, half, radius_offset, values, a, b, contents, point = captured[0]
    center = [(x+y)*.5 for x,y in zip(lo,hi)]
    assert half == [(y-x)*.5 for x,y in zip(lo,hi)]
    assert a == [x+y for x,y in zip((10,20,30),center)]
    assert b == [x+y for x,y in zip(destination,center)]
    assert values == [radius,offset] and contents == mask
    stationary = destination == (10,20,30)
    assert address == (0x008846c0 if stationary else 0x00885b00)
    assert radius_offset == ([0,0,0] if stationary else [radius,radius,radius+offset])
    assert point == (0 if stationary else int(sum(half)==0))
    print('actual00556490',label,'center',center,'half',half,'radius/offset',values,
          'contents',hex(contents),'point',point,'PASS')

# Positive original CM tree contacts. Unlike the boundary observer above this
# is a complete scratch BSP scene: no instruction/callee is intercepted.
r = T6mpImage()
tls, block, values, thread = [r.alloc(128) for _ in range(4)]
r.w32(TEB+44,tls); r.w32(0x1337984,0); r.w32(tls,block)
r.w32(block+88,values); r.w32(values+12,thread)
visited = r.alloc(128); r.w32(thread+4,visited)
cm = 0x2531d00
nodes, plane, leaf, leafnodes, indices, brush, model = [r.alloc(128) for _ in range(7)]
r.w32(cm+144,1); r.w32(cm+148,model)
r.w32(cm+92,1); r.w32(cm+96,nodes); r.w32(cm+100,1); r.w32(cm+104,leaf)
r.w32(nodes,plane); r.write(nodes+4,struct.pack('<2h',-1,-1)); r.wf(plane,1,0,0,0)
r.wf(leaf+12,-100,-100,-10); r.wf(leaf+24,100,100,0); r.w32(leaf+4,1); r.w32(leaf+36,1)
r.w32(cm+8+24,2); r.w32(cm+8+28,leafnodes); r.w32(cm+8+60,brush)
r.write(cm+8+56,struct.pack('<H',1)); r.write(leafnodes+22,struct.pack('<h',1))
r.w32(leafnodes+24,1); r.w32(leafnodes+28,indices); r.write(indices,struct.pack('<H',0))
r.wf(brush,-100,-100,-10); r.w32(brush+12,1); r.wf(brush+16,100,100,0)
for side in range(6): r.w32(brush+36+side*4,1); r.w32(brush+60+side*4,0x123)
result, start, end, mins, maxs, context = [r.alloc(128) for _ in range(6)]
r.w32(context,0x811)
for name,a,b,expected,solid,allsolid in [
    ('brush-floor',(2,2,10),(2,2,-10),0x3eb00000,False,False),
    ('brush-end-touch',(2,2,10),(2,2,3),0x3f800000,False,False),
    ('brush-inside',(2,2,-5),(2,2,-4),0,True,True),
    ('brush-escape',(2,2,-5),(2,2,10),0x3f800000,True,False),
]:
    r.wf(start,*a); r.wf(end,*b); r.wf(mins,-1,-2,-3); r.wf(maxs,1,2,3)
    r.call(0x5cae50,[result,start,end,mins,maxs,0x2811,context])
    actual = r.r32(result+16)
    assert actual==expected and bool(r.read(result+43,1)[0])==solid and bool(r.read(result+42,1)[0])==allsolid
    print('actual005cae50 full-BSP',name,'fraction_bits=%08x'%actual,'normal',r.rf(result,3),'start/all',solid,allsolid,'PASS')
# Replace the leaf with a source triangle partition; visit stamp lives in real TLS.
tree, material, partition, verts, tris, walk = [r.alloc(128) for _ in range(6)]
r.w32(leaf+4,0); r.w32(leaf+8,1); r.write(leaf+2,struct.pack('<H',1))
r.w32(cm+8+12,material); r.w32(material+8,1); r.w32(material+4,0x456)
r.w32(cm+136,1); r.w32(cm+140,tree)
r.wf(tree,5,5,0); r.wf(tree+16,5,5,.1)
r.w32(cm+128,1); r.w32(cm+132,partition); r.write(partition,b'\x01')
r.w32(cm+108,3); r.w32(cm+112,verts); r.wf(verts,0,0,0,0,10,0,10,0,0)
r.w32(cm+116,1); r.w32(cm+120,tris); r.write(tris,struct.pack('<3H',0,1,2))
r.w32(cm+124,walk); r.w32(walk,7)
# Authentic dynamic initializer (reading edition source_part01:2211).
# movaps c82c80 ->2a0fe20, unchanged client B4F7A0; no invented BSS mask.
r.call(0x00b4f7a0)
assert r.rbits(0x02a0fe20,4)==[0xffffffff,0xffffffff,0xffffffff,0]
for name,a,b,expected,solid in [
    ('triangle-face',(2,2,10),(2,2,-10),0x3eb00000,False),
    ('triangle-edge',(5,-.5,10),(5,-.5,-10),0x3eb30032,False),
    ('triangle-vertex',(-.5,-.5,10),(-.5,-.5,-10),0x3eb66666,False),
    ('triangle-start',(2,2,2.5),(2,2,-10),0,True),
]:
    r.wf(start,*a); r.wf(end,*b)
    r.call(0x5cae50,[result,start,end,mins,maxs,0x2811,context])
    actual=r.r32(result+16)
    assert actual==expected and bool(r.read(result+43,1)[0])==solid,(name,hex(actual))
    print('actual005cae50 full-BSP',name,'fraction_bits=%08x'%actual,'normal',r.rf(result,3),'startsolid',solid,'PASS')

# Original traversal order and material association, unchanged CM calls.
r.w32(leaf+4,1); r.w32(leaf+8,0); r.write(leaf+2,struct.pack('<H',0))
old_brush=brush; brush=r.alloc(256); r.write(brush,r.read(old_brush,96))
r.w32(cm+8+60,brush); r.write(cm+8+56,struct.pack('<H',2))
r.write(brush+96,r.read(brush,96))
for side in range(6): r.w32(brush+96+60+side*4,0x789)
r.write(leafnodes+22,struct.pack('<h',2)); r.write(indices,struct.pack('<2H',1,0))
r.wf(start,2,2,10); r.wf(end,2,2,-10)
r.call(0x5cae50,[result,start,end,mins,maxs,0x2811,context])
assert r.r32(result+16)==0x3eb00000 and r.r32(result+20)==0x789
print('actual005cae50 equal-distance brush order1,0 surface789 PASS')
r.wf(start,2,2,-5); r.wf(end,2,2,-5)
r.call(0x5cae50,[result,start,end,mins,maxs,0x2811,context])
assert r.r32(result+16)==0 and r.read(result+42,2)==b'\x01\x01'
print('actual005cae50 stationary full BSP brush start/allsolid PASS')
r.w32(leaf+4,0); r.w32(leaf+8,1); r.write(leaf+2,struct.pack('<H',2))
r.w32(cm+136,2); r.write(tree+32,r.read(tree,32)); r.write(tree+12,struct.pack('<H',1))
r.w32(material+12+8,1); r.w32(material+12+4,0x789)
r.wf(start,2,2,10); r.wf(end,2,2,-10)
r.call(0x5cae50,[result,start,end,mins,maxs,0x2811,context])
assert r.r32(result+16)==0x3eb00000 and r.r32(result+20)==0x789
print('actual005cae50 shared partition root material1 then0 surface789 PASS')
r.wf(start,2,2,2.5); r.wf(end,2,2,2.5)
r.call(0x5cae50,[result,start,end,mins,maxs,0x2811,context])
assert r.r32(result+16)==0 and r.read(result+42,2)==b'\x01\x01' and r.r32(result+20)==0x789
print('actual005cae50 stationary full BSP shared terrain start/all/material789 PASS')

# Two actual BSP leaves: first child selects brush1, independent of global brush index.
r.w32(leaf+4,1);r.w32(leaf+8,0);r.write(leaf+2,struct.pack('<H',0))
r.write(leaf+44,r.read(leaf,44));r.w32(leaf+44+36,2)
r.w32(cm+100,2);r.write(nodes+4,struct.pack('<2h',-1,-2));r.wf(plane,0,0,1,0);r.write(plane+16,b'\x02')
r.write(leafnodes+22,struct.pack('<h',1));r.write(leafnodes+40,r.read(leafnodes+20,20));r.w32(leafnodes+48,indices+2)
r.w32(cm+8+24,3)
r.wf(start,2,2,10);r.wf(end,2,2,-10)
r.call(0x5cae50,[result,start,end,mins,maxs,0x2811,context])
assert r.r32(result+16)==0x3eb00000 and r.r32(result+20)==0x789
print('actual005cae50 two-leaf BSP split first-child brush1, full primitive segment PASS')

# Actual leaf-brush node split, not a flattened candidate loop.
r.write(nodes+4,struct.pack('<2h',-1,-1));r.w32(cm+100,1)
r.write(leafnodes+40,r.read(leafnodes+20,20));r.write(leafnodes+60,r.read(leafnodes+40,20))
r.w32(leafnodes+48,indices);r.w32(leafnodes+68,indices+2)
r.write(leafnodes+20,b'\x02\x00\x00\x00');r.w32(leafnodes+24,1);r.wf(leafnodes+28,0,0)
r.write(leafnodes+36,struct.pack('<2H',1,2));r.w32(cm+8+24,4)
r.call(0x5cae50,[result,start,end,mins,maxs,0x2811,context])
assert r.r32(result+16)==0x3eb00000 and r.r32(result+20)==0x789
print('actual005cae50 leaf-brush split first-child brush1 full primitive segment PASS')

# Observe actual child/partition call order without replacing any native function.
r.w32(leaf+4,0);r.w32(leaf+8,1);r.write(leaf+2,struct.pack('<H',1))
r.w32(cm+100,1);r.wf(plane,1,0,0,0);r.write(plane+16,b'\x00')
new_tree=r.alloc(128);r.write(new_tree,r.read(tree,32));tree=new_tree
r.write(tree+14,struct.pack('<H',2));r.w32(tree+28,1)
for i,p in [(1,1),(2,0)]:
    r.wf(tree+i*32,5,5,0);r.wf(tree+i*32+16,5,5,.1);r.w32(tree+i*32+28,p)
r.w32(cm+136,3);r.w32(cm+140,tree)
r.write(partition+16,r.read(partition,16));r.w32(partition+20,1);r.w32(cm+128,2)
r.write(tris+6,r.read(tris,6));r.w32(cm+116,2);r.w32(walk,63)
from unicorn.x86_const import UC_X86_REG_ECX
order=[]
def observe_partition(uc,address,size,data):
    if address==0x008838e0: order.append(r.r32(uc.reg_read(UC_X86_REG_ECX)+28))
hook=r.uc.hook_add(UC_HOOK_CODE,observe_partition)
# Activate observation in already translated Unicorn blocks; bytes remain unchanged.
r.uc.ctl_remove_cache(0x400000,0xc00000)
r.call(0x5cae50,[result,start,end,mins,maxs,0x2811,context]);r.uc.hook_del(hook)
assert order==[1,0] and r.r32(result+16)==0x3eb00000 and r.r32(result+20)==0x789,order
print('actual008839c0 unchanged AABB children visit partitions1,0 full CM clip PASS')
