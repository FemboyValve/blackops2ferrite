import json, struct, sys
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import *
import probe_gjk as P
h = P.Harness(); img = h.img
cyl = h.cylinder([-15,-15,0],[15,15,50])
v = img.alloc(16); vert = img.alloc(16); ind = img.alloc(16)
img.wf(v, 27.848670959472656, -68.57535552978516, 94.48725128173828)
def hook(uc, a, sz, u):
    x = uc.reg_read(UC_X86_REG_XMM0); x1 = uc.reg_read(UC_X86_REG_XMM1)
    print(hex(a), struct.unpack('<d', struct.pack('<Q', x & (2**64-1))), struct.unpack('<f', struct.pack('<I', x & 0xffffffff)), 'eax', hex(uc.reg_read(UC_X86_REG_EAX)), 'edx', hex(uc.reg_read(UC_X86_REG_EDX)))
for a in (0x73bc0a, 0x73bc0f, 0x73bc3b, 0x73bc47, 0x73bd48):
    img.uc.hook_add(UC_HOOK_CODE, hook, begin=a, end=a)
img.call(0x73bbe0, args=[v, vert, ind], ecx=cyl)
print(struct.unpack('<3f', img.read(vert, 12)), img.r32(ind))
