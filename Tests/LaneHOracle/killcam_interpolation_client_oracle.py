"""Execute unchanged client snapshot interpolation and follow prediction.

007b93d0 and 00487e80 run completely, including actual PS copy and angle
helpers. The follow-prediction caller 007b9fd0 observes only command-number
and demo-query CALL boundaries; interpolation and mover adjustment execute.
No image instructions are patched. Vehicle/linked mover geometry is outside
these ordinary-player fixtures.
"""
import os
import sys
sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_EAX, UC_X86_REG_EIP

t = T6mpImage()
cg, previous, following = t.alloc(0x90000), t.alloc(0x3000), t.alloc(0x3000)
t.w32(0x113f18c, cg)
t.w32(cg + 0x24, previous)
t.w32(cg + 0x28, following)

def seed():
    t.write(previous, bytes(0x3000))
    t.write(following, bytes(0x3000))
    t.w32(previous + 8, 1000)
    t.w32(following + 8, 1050)
    t.w32(previous + 0x10, 1000)
    t.w32(following + 0x10, 1050)
    t.w32(previous + 0x15c, 1023)  # vehicleState.entity
    t.w32(following + 0x15c, 1023)
    t.w32(following + 0xb8, 1023)  # moverEntityNum
    t.w32(previous + 0x18, 250)
    t.w32(following + 0x18, 5)
    t.wf(previous + 0x38, 10, 20, 30)
    t.wf(following + 0x38, 30, 40, 50)
    t.wf(previous + 0x208, 350, 10, 5)
    t.wf(following + 0x208, 10, 30, 15)
    t.wf(cg + 0x48084, .5)
    t.w32(cg + 0x4808c, 1025)

seed()
for now, expected in [(975, 0), (1025, .5), (1075, 1.5)]:
    t.w32(cg + 0x4808c, now)
    t.call(0x487e80, [0])
    assert t.rf(cg + 0x48084)[0] == expected
t.w32(following + 8, 1000)
t.call(0x487e80, [0])
assert t.rf(cg + 0x48084)[0] == 0
print('original frame interpolation: lower clamp, no upper clamp, zero denominator PASS')

seed()
t.call(0x7b93d0, [0, 0])
assert t.r32(cg + 0x480b0) == 255
assert t.rf(cg + 0x480d0, 3) == [20, 30, 40]
assert t.rf(cg + 0x482a0, 3) == [360, 20, 10]
assert t.r32(cg + 0x480a8) == 1050  # commandTime copies the next PS
t.w32(following + 0x28, 0x100)
t.call(0x7b93d0, [0, 0])
assert t.rf(cg + 0x482a0, 3) == [10, 30, 15]
t.w32(following + 8, 1000)
t.call(0x7b93d0, [0, 0])
assert t.r32(cg + 0x480b0) == 5
assert t.rf(cg + 0x480d0, 3) == [30, 40, 50]
print('original PS interpolation: bob wrap, full copy, origin, shortest angles, flag100, equal-time PASS')

# Complete ordinary-player interpolated fields, using authored ABI offsets.
seed()
for offset, left, right in [(52, (2, 4, 6), (6, 8, 10)),
                           (152, (350, 10, 5), (10, 30, 15)),
                           (1160, (350, 10, 5), (10, 30, 15))]:
    t.wf(previous + 0x10 + offset, *left)
    t.wf(following + 0x10 + offset, *right)
t.w32(previous + 0x10 + 1156, 4)  # previous linkFlags
for offset, left, right in [(144, .2, .6), (480, .2, .6),
                           (520, 40, 60), (1416, 10, 30)]:
    t.wf(previous + 0x10 + offset, left)
    t.wf(following + 0x10 + offset, right)
t.w32(following + 0x10 + 524, 1)
t.w32(following + 0x10 + 1172, 0)
t.w32(following + 0x10 + 1176, 23)
t.w32(following + 0x10 + 1180, 42)
t.call(0x7b93d0, [0, 0])
predicted = cg + 0x480a8
assert t.rf(predicted + 52, 3) == [4, 6, 8]
assert t.rf(predicted + 152, 3) == [360, 20, 10]
assert t.rf(predicted + 1160, 3) == [360, 20, 10]
assert abs(t.rf(predicted + 144)[0] - .4) < 1e-6
assert abs(t.rf(predicted + 480)[0] - .4) < 1e-6
assert t.rf(predicted + 520)[0] == 50
assert t.rf(predicted + 1416)[0] == 20
assert t.r32(predicted + 1176) == 0xffffffff
assert t.r32(predicted + 1180) == 1023
t.w32(following + 0x10 + 524, 0)
t.call(0x7b93d0, [0, 0])
assert t.rf(predicted + 520)[0] == 60
print('original ordinary-player fields: velocity, delta/link angles, lean, ADS, view height, spread, cursor reset PASS')

seed()
for snap in (previous, following):
    t.w32(snap + 0x10 + 260 + 72, 40)
    t.w32(snap + 0x10 + 260 + 76, 4)
for offset, left, right in [(0, (10, 20, 30), (30, 40, 50)),
                           (12, (350, 10, 5), (10, 30, 15)),
                           (36, (2, 4, 6), (6, 8, 10)),
                           (56, (2, 4), (6, 8))]:
    t.wf(previous + 0x10 + 260 + offset, *left)
    t.wf(following + 0x10 + 260 + offset, *right)
t.call(0x7b93d0, [0, 0])
assert t.rf(predicted + 260, 3) == [20, 30, 40]
assert t.rf(predicted + 260 + 12, 3) == [360, 20, 10]
assert t.rf(predicted + 260 + 36, 3) == [4, 6, 8]
assert t.rf(predicted + 260 + 48, 2) == [360, 20]
assert t.rf(predicted + 260 + 56, 2) == [4, 6]
print('original same-vehicle interpolation: origin, all angles, angular velocity, tilt/velocity PASS')

calls = []
boundaries = {0x7ba002: 0x5b9400, 0x7ba00e: 0x6e2cc0}
def hook(uc, address, size, user):
    if address in boundaries:
        raw = t.read(address, 5)
        assert raw[0] == 0xe8
        assert address + 5 + int.from_bytes(raw[1:], 'little', signed=True) == boundaries[address]
        uc.reg_write(UC_X86_REG_EAX, 0)
        uc.reg_write(UC_X86_REG_EIP, address + 5)
    if address in (0x7ba787, 0x7ba7ff):
        calls.append(address)
t.uc.hook_add(UC_HOOK_CODE, hook)
seed()
t.w32(following + 0x28, 2)
t.call(0x7b9fd0, [], regs={'edi': 0})
assert calls == [0x7ba787, 0x7ba7ff]
assert t.rf(cg + 0x480d0, 3) == [20, 30, 40]
print('original following prediction: interpolation then actual no-mover correction, no Pmove PASS')
