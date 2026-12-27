"""Unchanged client G_BuildWeaponState/G_SaveWeaponState and command packing.

All owner copies and signed conversion instructions execute from the original
image. Sentinel bytes check the complete write ownership, not just selected fields.
"""
import os, struct, sys
sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage

t=T6mpImage();client=t.alloc(0x5800);view=t.alloc(0x20);ws=t.alloc(0xa0);cmd=t.alloc(0x3c)
mapping={0xc:0x57a8,0x24:0x5784,0x30:0x5790,0x3c:0x579c,0x48:0x57b0,
         0x54:0x5778,0x60:0x576c,0x6c:0x5760}
source={0x14:0x5754,0x18:0x575c,0x1c:0x5758,0x84:0x590,0x88:0x594}
for w,c in mapping.items():
    for i in range(1 if w==0xc else 3):t.wf(client+c+i*4,(-1 if i&1 else 1)*(c+i)/16384.)
for w,c in source.items():t.w32(client+c,0x3f800000+(c&255))
t.w32(view,client);t.wf(view+0x14,112.,.05);t.w32(view+8,1300)
for pitch,roll in [(-32768,32767),(-1234,2345),(0,0),(32767,-32768)]:
    t.write(cmd+0x30,struct.pack('<hh',pitch,roll));t.write(ws,b'\x5a'*0xa0)
    expected=bytearray(t.read(ws,0xa0))
    def copy(at,data):expected[at:at+len(data)]=data
    copy(0,t.read(view,4));copy(4,t.read(view+0x14,8));copy(0x10,t.read(view+8,4));copy(0x9c,b'\1')
    for w,c in mapping.items():copy(w,t.read(client+c,4 if w==0xc else 12))
    for w,c in source.items():copy(w,t.read(client+c,4))
    copy(0x8c,struct.pack('<I',3000))
    copy(0x90,struct.pack('<fff',pitch*0.0054931640625,0.,roll*0.0054931640625))
    t.call(0x81f710,[client],regs={'eax':ws,'edx':view,'esi':cmd})
    assert t.read(ws,0xa0)==bytes(expected),'complete G_BuildWeaponState image differs'
    before=t.read(client,0x5800);saved=bytearray(before)
    for w,c in mapping.items():
        for i in range(1 if w==0xc else 3):t.wf(ws+w+i*4,(w+i+1)*.03125)
        saved[c:c+(4 if w==0xc else 12)]=t.read(ws+w,4 if w==0xc else 12)
    t.call(0x81f890,regs={'eax':client,'ecx':ws})
    assert t.read(client,0x5800)==bytes(saved),'complete G_SaveWeaponState ownership differs'

cg=t.alloc(0x65000);t.w32(0x113f18c,cg)
scale=t.rf(0xbd5500)[0]
for pitch,yaw,roll in [(0.,0.,0.),(3.25,-4.75,9.),(-181.,180.,-31.),(360.,-360.,11.)]:
    t.wf(cg+0x64a74,pitch,yaw,roll);t.write(cmd,b'\x6b'*0x3c)
    expected=bytearray(t.read(cmd,0x3c))
    # MULSS rounds before CVTTSS2SI; low word survives command packing.
    def packed(value):
        rounded=struct.unpack('<f',struct.pack('<f',value*scale))[0]
        return int(rounded)&0xffff
    expected[0x30:0x34]=struct.pack('<HH',packed(pitch),packed(yaw))
    t.call(0x44c1c0,[0,cmd])
    assert t.read(cmd,0x3c)==bytes(expected),'original X/Y command packing differs'
print('unchanged client weapon state: four complete build/save images and four X/Y command images PASS')
