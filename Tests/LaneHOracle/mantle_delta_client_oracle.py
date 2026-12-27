"""Unchanged paired client XAnimGetAbsDelta00620410 and all delta callees.

Synthetic asset streams are inputs; no callbacks, callee hooks or math replacements.
Entry zero is the actual PLAYER_MANTLE blend root, the other ten are leaves.
"""
import json, os, struct, sys
sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage
t = T6mpImage()
# CRT startup normally runs this unchanged initializer. Bare image mapping does
# not: leaving g_keepXYZ zero silently erases every original translation.
t.call(0xb4f7a0)
assert t.rbits(0x2a0fe20,4) == [0xffffffff,0xffffffff,0xffffffff,0]
anims=t.alloc(0x14+11*16);parts=t.alloc(104);delta=t.alloc(12);rot=t.alloc(16);pos=t.alloc(16)
t.write(anims+0x14+2,struct.pack('<H',10))
t.w32(anims+0x14+16+12,parts);t.w32(parts+100,delta)
cases=[]
for frames,small,size,enabled,constant in [(60,True,3,True,False),(300,False,3,True,False),(60,True,0,True,True),(60,True,0,False,False)]:
    t.write(parts+14,struct.pack('<H',frames));t.write(parts+17,bytes([int(enabled)]))
    trans=t.alloc(36+(size+1)*2);t.w32(delta,trans)
    t.write(trans,struct.pack('<HBB',size,int(small),0))
    minimum=[-4.25,2.5,-7.];scale=[.125,.375,.0625]
    keys=[0,frames//5,frames//2,frames] if size else []
    values=[[3,8,14],[14,31,8],[71,5,44],[119,61,80]] if size else []
    if size:
        t.wf(trans+4,*minimum,*scale);data=t.alloc((size+1)*(3 if small else 6)+8);t.w32(trans+28,data)
        t.write(trans+32,struct.pack('<'+('B' if frames<256 else 'H')*len(keys),*keys))
        t.write(data,struct.pack('<'+('B' if small else 'H')*(len(values)*3),*(x for v in values for x in v)))
    else: t.wf(trans+4,8.25,-3.5,17.)
    for time in [0.,.125,.2,.35,.5,.9,1.]:
        t.write(pos,b'\x55'*16);t.write(rot,b'\xaa'*16)
        t.call(0x620410,[anims,1,rot,pos,struct.unpack('<I',struct.pack('<f',time))[0]])
        cases.append(dict(frames=frames,small=small,size=size,enabled=enabled,constant=[8.25,-3.5,17.],minimum=minimum,scale=scale,keys=keys,values=values,time=time,result=t.rbits(pos,3)))
t.call(0x620410,[anims,0,rot,pos,0x3f000000]);root=t.rbits(pos,3)
result=dict(address='00620410',cases=cases,root=root)
output=sys.argv[1] if len(sys.argv)>1 else os.path.join(os.path.dirname(__file__),'Data/mantle_delta_client.json')
os.makedirs(os.path.dirname(os.path.abspath(output)),exist_ok=True)
with open(output,'w') as f:json.dump(result,f,indent=2)
print('Original complete client mantle delta transactions:',len(cases)+1)
