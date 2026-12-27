"""Unchanged CG_Respawn direct state stores, saved-state routines and memory primitives.
Subsystem calls are recorded at boundaries; their bodies are independent integration gates.
"""
import os, sys, struct
sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_ESP, UC_X86_REG_EIP, UC_X86_REG_EAX

t=T6mpImage(); cg=t.alloc(0x90000); snap=t.alloc(0x30000); ents=t.alloc(18*0x380)
t.w32(0x113f18c,cg); t.w32(0x1140878,ents); t.w32(0x2562bc0,t.fake_dvar(6,0))
events=[]
# Source stance/flag, offhand, full-screen, third-person/profile and CScr consumers.
consumers={0x60f9b0:'stance',0x42bd00:'client-flags',0x684370:'equipped-offhand',
           0x47f770:'breath',0x4c5db0:'fullscreen',0x69c7e0:'third-person',
           0x523b50:'script-int',0x53bdb0:'script-notify',0x42e800:'third-person-gate'}
def hook(uc,address,size,_):
    if address not in consumers: return
    sp=uc.reg_read(UC_X86_REG_ESP)
    events.append((consumers[address],t.r32(sp+4),t.r32(sp+8)))
    uc.reg_write(UC_X86_REG_EAX,0)
    uc.reg_write(UC_X86_REG_EIP,t.r32(sp)); uc.reg_write(UC_X86_REG_ESP,sp+4)
t.uc.hook_add(UC_HOOK_CODE,hook)
zero_words=[0x696c4,0x695f8,0x695fc,0x69660,0x69770,0x697a8,0x697ac,0x697b0,
            0x697b8,0x69924,0x69784,0x695d8]
zero_words+=list(range(0x64a38,0x64a74,4))+list(range(0x697bc,0x697d4,4))
zero_words+=list(range(0x4ae68,0x4ae74,4))
for mode in (0,1,7):
 for team_changes in (False,True):
    t.write(cg,bytes([0xa5])*0x90000); t.write(snap,bytes(0x30000)); t.write(ents,bytes([0xa5])*(18*0x380))
    t.w32(cg,0); t.w32(cg+0x24,snap); t.w32(cg+0x4808c,123456)
    t.w32(cg+0x81034,0x3f123456); t.w32(cg+0x876a8,1); t.w32(cg+0x69a8c,2 if team_changes else 1)
    old=bytearray(0x2a08); new=bytearray(0x2a08)
    struct.pack_into('<I',old,0,654321); struct.pack_into('<3f',old,0x28,1,2,3)
    struct.pack_into('<3f',old,0x1f8,4,5,6)
    struct.pack_into('<I',old,0x18,0x12345678); struct.pack_into('<I',old,0x228,77)
    struct.pack_into('<H',old,0x158,65530); struct.pack_into('<H',old,0x17c,253)
    struct.pack_into('<4I',old,0x15c,100,101,102,103); struct.pack_into('<4I',old,0x180,200,201,202,203)
    struct.pack_into('<I',new,0x1a4,0x12345678)
    t.write(cg+0x480a8,old); t.write(snap+0x10,new)
    t.write(0x1068870,bytes([0xa5])*0x90); events.clear()
    t.call(0x45c3d0,(0,mode))
    assert t.read(cg+0x480a8,0x2a08)==new
    assert t.r32(cg+0x69678)==123456 and t.r32(cg+0x696cc)==0x12345678
    for offset in zero_words: assert t.r32(cg+offset)==0,hex(offset)
    assert t.read(cg+0x4ae34,0x30)==bytes(0x30)
    assert t.read(cg+0x69710,0x60)==bytes(0x60)
    assert t.read(0x1068870,0x90)==bytes(0x90)
    assert t.r32(cg+0x81038)==0x3f123456 and t.r32(cg+0x4d888)==0x7f7fffff
    assert t.r32(cg+0x84438)==0x3ff and t.read(cg+0x84448,2)==bytes(2)
    assert t.r32(cg+0x80b60)==(654321 if mode else 0)
    assert t.rf(cg+0x80b64,3)==([1,2,3] if mode else [0,0,0])
    assert t.rf(cg+0x80b70,3)==([4,5,6] if mode else [0,0,0])
    trans=cg+0x80b7c
    assert t.r32(trans)==(0x12345678 if mode else 0) and t.r32(trans+4)==(77 if mode else 0)
    assert struct.unpack('<H',t.read(trans+8,2))[0]==(65530 if mode else 0)
    assert struct.unpack('<H',t.read(trans+0x1c,2))[0]==(253 if mode else 0)
    assert t.r32(trans+0x18)==(103 if mode else 0) and t.r32(trans+0x2c)==(203 if mode else 0)
    assert t.r32(ents+0x368)==0 and t.read(ents+0x36c,1)==b'\0'
    assert [e[0] for e in events]==(['stance','client-flags','equipped-offhand','breath','fullscreen','third-person-gate','third-person']+
        (['script-int','script-notify'] if team_changes else [])+['script-int','script-notify'])
    assert t.r32(cg+0x69680)==0xa5a5a5a5, 'CG_Respawn must preserve weaponSelect'
    assert t.r32(cg+0x876a8)==(2 if team_changes else 1)
    print('original0045c3d0 mode',mode,'teamChange',team_changes,'direct stores, saved state, consumer order PASS')
print('6 original respawn direct-state groups PASS; consumer implementations remain independent gates')
