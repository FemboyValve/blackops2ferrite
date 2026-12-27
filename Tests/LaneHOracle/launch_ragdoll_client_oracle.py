"""Unchanged paired-client launchragdoll and complete original hit-location lookup.

Only VM argument/error and external event allocator/linker boundaries are supplied.
No launch routine or hit-location instruction is replaced.
"""
import base64,json,os,struct,sys
sys.path.insert(0,os.path.join(os.path.dirname(__file__),'..','ViewOracle'))
from t6mp_image import T6mpImage
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_EAX,UC_X86_REG_EIP,UC_X86_REG_ESP
t=T6mpImage();ent=t.alloc(0x31c);event=t.alloc(0x31c)
# Source has 21 entries; the production fixture consumes its actual table order.
for i in range(21):t.write(0x21c5044+i*2,struct.pack('<H',1000+i))
params=[];records=[];bad_vector=False;bad_string=False;authenticate_string=False
error_text=t.alloc(64);t.write(error_text,b'cannot cast undefined to string\0')
class ScriptError(Exception):pass
def ret(uc,value=0):
 sp=uc.reg_read(UC_X86_REG_ESP);uc.reg_write(UC_X86_REG_EAX,value);uc.reg_write(UC_X86_REG_EIP,t.r32(sp));uc.reg_write(UC_X86_REG_ESP,sp+4)
def hook(uc,address,size,data):
 sp=uc.reg_read(UC_X86_REG_ESP)
 if address==0x6be970:
  records.append('vector')
  if bad_vector:raise ScriptError('vector')
  t.wf(t.r32(sp+12),1.25,-2.5,3.75);ret(uc)
 elif address==0x6e8150:
  records.append(['event',t.r32(sp+8),t.rbits(t.r32(sp+4),3)]);ret(uc,event)
 elif address==0x6bc560:ret(uc,len(params))
 elif address==0x5224b0 and not authenticate_string:
  records.append('string')
  if bad_string:raise ScriptError('string')
  ret(uc,params[1])
 elif address==0x6303e0:raise ScriptError('entity')
 elif address==0x539660:ret(uc,error_text) # external varargs error formatter
 elif address==0x4b6190:ret(uc,1999) # external integer string interning
 elif address==0x8f3ef0:raise ScriptError('string') # VM non-local error boundary
t.uc.hook_add(UC_HOOK_CODE,hook)
# Authenticate rejected argument types with the unchanged client cast/getter.
# Integers are valid string inputs; undefined is the error fixture's input.
value=t.alloc(16)
t.write(value,struct.pack('<II',7,7))
assert t.call(0x4b8180,[0,value]) & 0xff == 1
assert t.r32(value)==2 and t.r32(value+4)==1999
t.write(value,struct.pack('<II',0,0))
assert t.call(0x4b8180,[0,value]) & 0xff == 0
assert t.r32(value)==0
t.write(0x2e1a5e0,struct.pack('<I',value+8));t.write(0x2e1a5ec,struct.pack('<I',2))
authenticate_string=True
try:
 t.call(0x5224b0,[0,1])
 raise AssertionError('original lowercase-string getter accepted undefined')
except ScriptError as e:assert str(e)=='string'
finally:authenticate_string=False
assert t.r32(0x2e1a50c)==2
rows=[]
cases=[(ty,None,False,False,0) for ty in (0,11,12,13,14,15,255)]
cases += [(12,i,False,False,0) for i in range(21)]
cases += [(14,99,False,False,0),(12,None,True,False,0),(12,1,False,True,0),(11,1,True,True,0),(12,None,False,False,1)]
for ty,loc,bad_vector,bad_string,entity_class in cases:
 before=bytearray(b'\xa5'*0x31c);struct.pack_into('<H',before,0,18);before[12]=ty
 # Use the actual original entity resolver, not a substituted entity pointer.
 actual=0x21ef7c0+18*0x31c;t.write(actual,before);t.write(event,b'\xa5'*0x31c)
 params=[0] if loc is None else [0,1000+loc];records.clear();error=None
 try:t.call(0x473bb0,[18|(entity_class<<16),0])
 except ScriptError as e:error=str(e)
 rows.append(dict(type=ty,location=loc,vectorError=bad_vector,stringError=bad_string,entityClass=entity_class,error=error,
  entity=base64.b64encode(t.read(actual,0x31c)).decode(),event=base64.b64encode(t.read(event,0x31c)).decode(),records=list(records)))
 # Prove the source never edits the original entity, including error paths.
 assert t.read(actual,0x31c)==before
with open(sys.argv[1],'w') as f:json.dump(dict(cases=rows),f,separators=(',',':'))
print('unchanged launchragdoll + actual entity resolver/hitloc lookup:',len(rows),'complete entity/event transactions PASS')
