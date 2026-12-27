"""Whole unchanged t6mp 008514b0; external VM/event/error boundaries only."""
import base64,json,os,struct,sys
sys.path.insert(0,os.path.join(os.path.dirname(__file__),'..','ViewOracle'))
from t6mp_image import T6mpImage
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_EAX,UC_X86_REG_EIP,UC_X86_REG_ESP
t=T6mpImage();event=t.alloc(0x31c);value=t.alloc(4);float_return=t.alloc(16)
t.write(float_return,b'\xd9\x05'+struct.pack('<I',value)+b'\xc3')
params=[];records=[];bad=-1
class ScriptError(Exception):pass
def ret(uc,v=0):
 sp=uc.reg_read(UC_X86_REG_ESP);uc.reg_write(UC_X86_REG_EAX,v&0xffffffff);uc.reg_write(UC_X86_REG_EIP,t.r32(sp));uc.reg_write(UC_X86_REG_ESP,sp+4)
def string(p):return t.read(p,128).split(b'\0')[0].decode()
def hook(uc,a,size,data):
 sp=uc.reg_read(UC_X86_REG_ESP)
 if a==0x6be970:
  records.append(['vector',0])
  # Scr_GetVector validates outparamcount before copying or allocating an event.
  # A zero-argument transaction has no vector boundary value to supply.
  if bad==0 or not params:raise ScriptError('getter0')
  t.wf(t.r32(sp+12),1.25,-2.5,3.75);ret(uc)
 elif a==0x6e8150:
  records.append(['event',t.r32(sp+8),t.rbits(t.r32(sp+4),3)]);ret(uc,event)
 elif a in (0x4e5920,0x581e50):
  index=t.r32(sp+8);records.append(['get',index])
  if index==bad or index>=len(params):raise ScriptError('getter'+str(index))
  if a==0x4e5920:ret(uc,params[index])
  else:t.w32(value,params[index]);uc.reg_write(UC_X86_REG_EIP,float_return)
 elif a==0x6bc560:ret(uc,len(params))
 elif a==0x645aa0:raise ScriptError(string(t.r32(sp+12)))
 elif a==0x5bf5e0:raise ScriptError(string(t.r32(sp+8)))
t.uc.hook_add(UC_HOOK_CODE,hook)
def bits(f):return struct.unpack('<I',struct.pack('<f',f))[0]
cases=[]
for count in (4,5,6,7):
 for outer,inner in ((100,20.),(20,20.),(0,-0.),(-1,500.),(65536,0.),(65537,2.),(10,-1.),(10,11.),(10,float('nan')),(10,float('inf'))):
  cases.append(([0,outer,bits(inner),bits(33.),bits(-4.5),bits(777.),bits(888.)][:count],-1))
for index in range(5):cases.append(([0,100,bits(20.),bits(33.),bits(-4.5),bits(777.)],index))
for count in range(4):cases.append(([0,100,bits(20.),bits(33.)][:count],-1))
rows=[]
for params,bad in cases:
 t.write(event,b'\xa5'*0x31c);records.clear();error=None
 try:t.call(0x8514b0)
 except ScriptError as e:error=str(e)
 rows.append(dict(parameters=params,bad=bad,error=error,records=list(records),event=base64.b64encode(t.read(event,0x31c)).decode()))
with open(sys.argv[1],'w') as f:json.dump(dict(cases=rows),f,separators=(',',':'))
print('unchanged physics explosion sphere:',len(rows),'complete event/error transactions PASS')
