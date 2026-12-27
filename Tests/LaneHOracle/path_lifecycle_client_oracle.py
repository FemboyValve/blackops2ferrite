"""Unchanged original path area and backtracking routines; no intercepted helpers."""
import os
import sys,struct
sys.path.insert(0,os.path.join(os.path.dirname(__file__),'..','ViewOracle'))
from t6mp_image import T6mpImage
t=T6mpImage();p=t.alloc(0x414);o=t.alloc(12)
def setup(origin,amount,length=3):
 t.write(p,bytes(0x414));t.write(p+0x380,struct.pack('<hhhh',length,5,0,0));t.wf(p+0x3a8,-1,0,0);t.wf(p+0x3c4,amount);t.wf(p+0x3e0,100);t.wf(p+0x3e4,(length-1)*100,0,0);t.wf(o,*origin)
 for i in range(5):t.wf(p+i*28,i*100,0,0,-1,0,100)
def state():return {'length':struct.unpack('<h',t.read(p+0x380,2))[0],'amount':t.rf(p+0x3c4,1)[0],'current':t.rf(p+0x3e4,3),'segment':t.rf(p+0x3e0,1)[0],'flags':hex(t.r32(p+0x3d0))}
expectedAmounts=[[35268,6000,2600,35268],[27768,64,64,27768],[33705.5,1132.352783203125,1037.5,32768]]
for group,(fn,regs) in enumerate([(0x658560,{'ecx':p,'edx':o}),(0x900830,{'ecx':p,'eax':o}),(0x901290,{'eax':p,'ecx':o})]):
 for case,(origin,amount) in enumerate([((250,25,0),32768),((450,25,0),1000),((250,25,0),100),((250,25,100),32768)]):
  setup(origin,amount);t.call(fn,[],regs=regs);assert state()['amount']==expectedAmounts[group][case],(fn,case,state())

print('unchanged client: twelve retained original-length area/backtracking transactions PASS')

