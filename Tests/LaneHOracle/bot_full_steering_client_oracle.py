"""Unchanged client steering input0081ea30 through real turn rates0081e730.
No turn-rate/LinearTrack/dvar call is intercepted. Controlled native input storage only.
"""
from pathlib import Path
import sys,struct
sys.path.insert(0,str(Path(__file__).resolve().parents[1] / 'ViewOracle'))
from t6mp_image import T6mpImage
t=T6mpImage()
for p,v in [(0x1065de8,90),(0x1065894,55),(0x1065864,260),(0x1065e08,90),(0x21c468c,1),(0x1065e38,1200)]:t.w32(p,t.fake_dvar(2,v))
for p,v in [(0x1065e30,1),(0x1065854,1),(0x1065e3c,0),(0x1065ddc,0)]:
 d=t.fake_dvar(1,0);t.w32(d+24,v);t.w32(p,d)
s=t.alloc(32);a=t.alloc(8)
expected=[([0,1114636288],[3265527808,0]),([0,1114636288],[3225419776,0]),([1114636288,1110823284],[1074885725,1077936128]),([1090518904,0],[0,1127442022]),([1114636288,1114636288],[1082130432,1065353216]),([1095394470,1109393408],[1073741824,1059187231])]
for index,(avgp,avgy,p,y,ads) in enumerate( [(0,0,-85,0,0),(-85,0,0,0,0),(10,45,0,0,1),(0,-179,0,179,0),(25,40,1,-2,.35),(10,5,0,0,0)]):
 t.write(s,bytes(32));t.wf(s+8,avgp,avgy);t.wf(a,p,y);t.call(0x81ea30,[struct.unpack('<I',struct.pack('<f',ads))[0]],regs={'eax':s,'edi':a});assert (t.rbits(s+24,2),t.rbits(a,2))==expected[index],(index,t.rbits(s+24,2),t.rbits(a,2))

from unicorn.x86_const import UC_X86_REG_EAX
t=T6mpImage();b=t.alloc(0x510);ent=t.alloc(0x31c)
speeds=[0,63,95,63,125,127,123]
for index,(length,distance,look,desired,base) in enumerate( [(0,999,0,0,0),(1,32,0,0,0),(1,48,0,0,0),(1,80,0,35,0),(1,80,0,1,0),(1,80,1,90,0),(1,63.99,0,179,-179)]):
 t.write(b,bytes(0x510));t.w32(b,ent);t.write(b+0x438,length.to_bytes(2,'little'));t.write(b+0x440,bytes.fromhex("ffff"));t.wf(b+0x478,distance);t.w32(b+0x50c,128 if look else 0);t.wf(b+0x9c,desired);t.wf(b+0xac,base);t.call(0x81e370,regs={'edi':b});assert t.uc.reg_read(UC_X86_REG_EAX)==speeds[index]

print("unchanged client:6 full steering and7 max speed fixtures PASS")
