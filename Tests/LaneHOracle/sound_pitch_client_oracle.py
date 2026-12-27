"""Complete original client SND_GetPitch0060c530, no intercepted instructions."""
import sys,struct
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parent.parent/'ViewOracle'))
from t6mp_image import T6mpImage
t=T6mpImage();voice=t.alloc(0x1c0);alias=t.alloc(96)
def bits(value):return struct.unpack('<I',struct.pack('<f',value))[0]
cases=[
    ('unity',32767,32767,0,0,1,1,0,False),
    ('fractional',16384,32767,.25,0,1,1,0,False),
    ('timescale',32767,32767,.75,0x100,.5,1,0,False),
    ('script-doppler',16384,32767,.25,8,1,.75,.125,False),
    ('maximum',65535,65535,.5,0,1,1,0,False),
    ('minimum',0,0,.5,0,1,1,0,False),
    ('epsilon-snap',32767,32767,.5,0,1,1.00001,0,False),
    ('sticky-shift',32767,32767,.5,0,1,1,0,True),
]
expected=[(0x3f800000,False),(0x3f2000c0,True),(0x3f600000,True),
          (0x3f180090,True),(0x3ff33333,True),(0x3c23d70a,True),
          (0x3f800000,False),(0x3f800000,True)]
for case,want in zip(cases,expected):
    name,lo,hi,seed,flags,timescale,script,doppler,shift=case
    t.write(voice,bytes(0x1c0));t.write(alias,bytes(96));t.w32(voice+0x68,alias)
    t.write(alias+64,struct.pack('<HH',lo,hi));t.w32(alias+24,flags)
    t.wf(voice+0xe0,seed);t.wf(voice+0x110,script);t.wf(voice+0xec,doppler)
    t.write(voice+0x1bc,bytes([shift]));t.wf(0x2e3d88c,timescale)
    t.call(0x60c530,[voice]);actual=(bits(t.st0()),bool(t.read(voice+0x1bc,1)[0]))
    print(name,'%08x'%actual[0],actual[1])
    assert actual==want,(name,actual,want)
print('original sound pitch:',len(cases),'groups PASS')
