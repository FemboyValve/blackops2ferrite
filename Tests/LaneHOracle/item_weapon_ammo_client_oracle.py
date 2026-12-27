"""Unchanged itemweaponsetammo + original BG_GetClipSize.

Only script argument/entity/error boundaries are provided by the fixture.
The item method, asset lookup, attachment walk, clip rounding and all writes
execute original client instructions. Complete sentinel images verify ownership.
"""
import os,struct,sys
sys.path.insert(0,os.path.join(os.path.dirname(__file__),'..','ViewOracle'))
from t6mp_image import T6mpImage
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_EAX,UC_X86_REG_EIP,UC_X86_REG_ESP
t=T6mpImage();entity=t.alloc(0x31c);variant=t.alloc(716);attachment=t.alloc(256)
t.w32(variant+24,attachment);t.w32(0x326dd88+4,variant);t.w32(0x324d704,t.fake_dvar(2,1.))
params=[]
class ScriptError(Exception):pass
def string(address):
    out=bytearray()
    while t.read(address,1)!=b'\0':out+=t.read(address,1);address+=1
    return out.decode('latin1')
def hook(uc,address,size,data):
    sp=uc.reg_read(UC_X86_REG_ESP)
    if address==0x57df30:value=entity
    elif address==0x4e5920:value=params[t.r32(sp+8)]
    elif address==0x6bc560:value=len(params)
    elif address==0x539660:
        value=t.alloc(80);t.write(value,b'Value out of range.  Allowed values: 0 to 2\0')
    elif address==0x5bf5e0:raise ScriptError((-1,string(t.r32(sp+8))))
    elif address==0x645aa0:raise ScriptError((t.r32(sp+8),string(t.r32(sp+12))))
    else:return
    uc.reg_write(UC_X86_REG_EAX,value&0xffffffff);uc.reg_write(UC_X86_REG_EIP,t.r32(sp));uc.reg_write(UC_X86_REG_ESP,sp+4)
t.uc.hook_add(UC_HOOK_CODE,hook)
cases=[([99,123],0,1,3,False),([2,999,1],1,1,3,False),([0,0],0,1,3,False),
       ([99,123],0,0,3,False),([99,123],0,0x100,3,False),
       ([-1,123],0,1,3,True),([99,-1],0,1,3,True),([1,2,-1],0,1,3,True),
       ([1,2,2],0,1,3,True),([1,2],0,1,0,True)]
for params,index,weapon,etype,error in cases:
    before=bytearray(b'\xa5'*0x31c);struct.pack_into('<h',before,0xd8,etype)
    struct.pack_into('<I',before,0x234+index*12,weapon);t.write(entity,before)
    t.w32(variant+0x1dc,17);expected=bytearray(before)
    if not error and weapon&255:
        struct.pack_into('<ii',expected,0x22c+index*12,params[1],min(params[0],17))
    try:
        t.call(0x855db0,[0,0]);assert not error
    except ScriptError as e:
        assert error
        index,message=e.args[0]
        if etype!=3:assert (index,message)==(-1,'Entity is not an item.')
        elif params[0]<0:assert (index,message)==(0,'Ammo count must not be negative')
        elif params[1]<0:assert (index,message)==(1,'Ammo count must not be negative')
        else:assert (index,message)==(2,'Value out of range.  Allowed values: 0 to 2')
    assert t.read(entity,0x31c)==bytes(expected)
print('unchanged client itemweaponsetammo: ten complete item/error images and actual clip-size helper PASS')
