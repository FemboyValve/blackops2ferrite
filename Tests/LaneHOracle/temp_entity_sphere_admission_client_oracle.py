"""Unchanged t6mp G_TempEntity admission; stop at external G_Spawn boundary.

The actual Dvar_GetInt executes for null/int/bool/float values. Dummy output
captures its entire image, including preserved caller data outside clientMask[0].
"""
import base64,json,os,struct,sys
sys.path.insert(0,os.path.join(os.path.dirname(__file__),'..','ViewOracle'))
from t6mp_image import T6mpImage
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_ESP

t=T6mpImage(); dvar=t.alloc(0x80); origin=t.alloc(12)
DUMMY=0x247aae0; COUNTER=0x2370b94; DVAR_GLOBAL=0x28e5f44
class SpawnBoundary(Exception):pass
def hook(uc,address,size,data):
 if address==0x593230:raise SpawnBoundary()
t.uc.hook_add(UC_HOOK_CODE,hook)
rows=[]
for ev in (0x58,0x57):
 for value in (-2147483648,-2,-1,0,1,2,100,2147483647):
  for counter in (-1,0,1,2,2147483647):
   for kind in ('null','int','bool','float'):
    t.write(DUMMY,b'\xa5'*0x31c);t.w32(COUNTER,counter)
    t.write(dvar,b'\0'*0x80);t.w32(DVAR_GLOBAL,0 if kind=='null' else dvar)
    t.w32(dvar+0x10,{'null':6,'int':6,'bool':1,'float':2}[kind])
    if kind=='float':t.wf(dvar+0x18,float(value))
    else:t.w32(dvar+0x18,value)
    allocation=False;returned=None
    try:returned=t.call(0x6e8150,[origin,ev])
    except SpawnBoundary:allocation=True
    rows.append(dict(event=ev,kind=kind,value=value,counter=counter,
      allocate=allocation,returned=returned,counterAfter=t.r32(COUNTER),
      dummy=base64.b64encode(t.read(DUMMY,0x31c)).decode()))
with open(sys.argv[1],'w') as f:json.dump(dict(cases=rows),f,separators=(',',':'))
print('unchanged client sphere event admission:',len(rows),'transactions captured')
