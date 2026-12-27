"""Original client creation descriptor boundary capture; no solver acceptance claim.
DObj lookup, bone-index/base-pose immutable captured data and native object allocation
are supplied boundaries. Original source creation geometry arguments/quaternion/
shape center/mass/friction and missing-bone policy execute unchanged.
"""
import base64,json,sys,struct,pathlib
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import *
exec(pathlib.Path(__file__).with_name('ragdoll_definition_client_oracle.py').read_text().split("t.write(0x2c12a58, bytes")[0])
capture=json.load(open(sys.argv[1]))
t.write(0x2c12a58,bytes(0xf08*2))
for line in base64.b64decode(capture['Payload']).decode('ascii').splitlines():
    line=line.split('//',1)[0].strip()
    if line and not line.startswith('ragdoll_clear '):command(line.split())
# Supply definition SL token binding from the real captured command names; binding
# routine itself remains a separate gate. Do not label this object creation proof.
for i in range(12):
    d=0x2c12a58+0xf08+8+i*0x50
    for j in range(2):
        name=t.read(d+j*20,20).split(b'\0')[0].decode('ascii')
        token=string_tokens.setdefault(name,len(string_tokens)+100) if name else 0
        t.w32(d+0x28+j*4,token)
obj=t.alloc(0x100);pose=t.alloc(0x100);entity=t.alloc(0x400)
records=[];current={};active_model=None
def ret(value=0):
    uc=t.uc;sp=uc.reg_read(UC_X86_REG_ESP)
    uc.reg_write(UC_X86_REG_EAX,value);uc.reg_write(UC_X86_REG_EIP,t.r32(sp));uc.reg_write(UC_X86_REG_ESP,sp+4)
def boundary(uc,address,size,data):
    sp=uc.reg_read(UC_X86_REG_ESP)
    if address==0x5fb100:ret(obj)
    elif address==0x4928a0:ret(pose)
    elif address==0x69d870:ret(entity)
    elif address==0x50bd80:
        name=next((k for k,v in string_tokens.items() if v==t.r32(sp+8)),None)
        index=next((i for i,b in enumerate(active_model['Bones']) if b['Name']==name),None)
        t.write(t.r32(sp+12),bytes([255 if index is None else index]));ret(int(index is not None))
    elif address==0x592400:
        b=active_model['Bones'][t.r32(sp+8)&255]
        t.write(t.r32(sp+12),struct.pack('<8I',*b['RotationBits'],*b['TranslationBits'],1065353216));ret()
    elif address==0x4dc2d0:
        current['geometry']=dict(centerBits=t.rbits(t.r32(sp+4),3),radiusBits=t.r32(sp+8),halfLengthBits=t.r32(sp+12),args=[t.r32(sp+i*4) for i in range(4,7)])
        ret(t.alloc(0x80))
    elif address==0x5cfbd0:
        current['object']=dict(originBits=t.rbits(t.r32(sp+4),3),quaternionBits=t.rbits(t.r32(sp+8),4),presetImage=base64.b64encode(t.read(t.r32(sp+16),0x54)).decode(),ownerArgs=[t.r32(sp+i*4) for i in range(6,10)])
        ret(t.alloc(0x200))
t.uc.hook_add(UC_HOOK_CODE,boundary)
for model in capture['Models']:
    active_model=model
    for index in range(12):
        body=t.alloc(0xdac);t.w32(body+0x1c,1);bone=body+0x3c+index*0x1c
        current=dict(model=model['Name'],definitionIndex=1,boneIndex=index)
        try: result=t.call(0x8edfb0,(body,0x2c12a58+0xf08+8+index*0x50,bone))
        except Exception:
            print('FAILED',model['Name'],index,hex(t.uc.reg_read(UC_X86_REG_EIP)));raise
        current['returnValue']=result&255;current['boneImage']=base64.b64encode(t.read(bone,0x1c)).decode();records.append(current)
with open(sys.argv[2],'w') as output:json.dump(dict(captureSha256=capture['Sha256'],records=records),output)
print('Original client creation descriptor transactions',len(records))
