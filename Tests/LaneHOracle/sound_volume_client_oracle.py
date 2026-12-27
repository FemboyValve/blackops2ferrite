"""Complete original client SND_GetBaseLevel0051d660, no intercepted code."""
import sys,struct
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parent.parent/'ViewOracle'))
from t6mp_image import T6mpImage
t=T6mpImage();voice=t.alloc(0x1c0);alias=t.alloc(96)
def bits(value):return struct.unpack('<I',struct.pack('<f',value))[0]
cases=[
    ('unity',65535,65535,0,1,1,1,1,1,0,(1,1,1,1,1)),
    ('fractional',16384,49152,.25,.75,.8,.6,.5,.9,0,(1,1,1,1,1)),
    ('sfx',65535,65535,0,1,1,1,1,1,0,(.5,.6,.7,.8,.9)),
    ('music',65535,65535,0,1,1,1,1,1,1,(.5,.6,.7,.8,.9)),
    ('voice',65535,65535,0,1,1,1,1,1,2,(.5,.6,.7,.8,.9)),
    ('ui',65535,65535,0,1,1,1,1,1,3,(.5,.6,.7,.8,.9)),
    ('cinematic',65535,65535,0,1,1,1,1,1,4,(.5,.6,.7,.8,.9)),
    ('other',65535,65535,0,1,1,1,1,1,5,(.5,.6,.7,.8,.9)),
    ('threshold-low',1,1,0,1,1,1,1,1,0,(1,1,1,1,1)),
    ('threshold-high',2,2,0,1,1,1,1,1,0,(1,1,1,1,1)),
    ('clamp-high',65535,65535,0,2,2,2,1,1,0,(1,1,1,1,1)),
    ('clamp-negative',65535,65535,0,-1,1,1,1,1,0,(1,1,1,1,1)),
]
outputs=[]
for case in cases:
    name,lo,hi,seed,start,group,duck,fade,script,category,scales=case
    t.write(voice,bytes(0x1c0));t.write(alias,bytes(96));t.w32(voice+0x68,alias)
    t.write(alias+60,struct.pack('<HH',lo,hi));t.write(alias+95,b'\x07')
    t.wf(voice+0xd8,seed,start);t.wf(voice+0xe8,group);t.wf(voice+0xf8,fade)
    t.wf(voice+0x104,script);t.w32(voice+0x140,category);t.wf(0x2e52000+7*4,duck)
    for address,value in zip([0x2e3db1c,0x2e3db18,0x2e3db14,0x2e3db24,0x2e3db20],scales):t.wf(address,value)
    t.call(0x51d660,[voice]);out=bits(t.st0());outputs.append(out)
    print(name,'%08x'%out)
expected=[0x3f800000,0x3cf8d5f7,0x3e4f5c28,0x3e954c98,0x3ecb3679,0x3e4f5c28,
          0x3f04b5dd,0x3f4f5c28,0,0x38000080,0x3f800000,0]
assert outputs==expected,([hex(v) for v in outputs],[hex(v) for v in expected])
print('original sound volume:',len(cases),'groups PASS')
