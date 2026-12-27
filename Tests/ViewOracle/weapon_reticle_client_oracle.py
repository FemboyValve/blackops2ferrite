"""Execute unchanged client reticle owners; external draw/placement/BG boundaries are recorded.

DrawAdsOverlay and frame-surround execute original arithmetic. Placement is an
explicit centered identity boundary in this fixture, not a renderer substitute.
The original scissor update is executed as well. No retail executable is launched.
"""
import hashlib, itertools, json, os, struct, sys
sys.path.insert(0, os.path.dirname(__file__))
from t6mp_image import T6mpImage, T6MP
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import *
t=T6mpImage()
cg=t.alloc(0x84000); definition=t.alloc(0x990); variant=t.alloc(0x280)
placement=t.alloc(0x7c); color=t.alloc(16); crosshair=t.alloc(8)
cmd=t.alloc(0x40); result=t.alloc(4); scratch=t.alloc(32)
t.w32(0x113f18c,cg);t.w32(0x343e404,cmd)
t.w32(0x11d0744,640);t.w32(0x11d0748,480)
rows=[]; records=[]; inputs={}; mode=''
def ret(value=0):
    sp=t.uc.reg_read(UC_X86_REG_ESP)
    t.uc.reg_write(UC_X86_REG_EAX,value & 0xffffffff)
    t.uc.reg_write(UC_X86_REG_EIP,t.r32(sp))
    t.uc.reg_write(UC_X86_REG_ESP,sp+4)
def fargs(sp,start,n):return t.rf(sp+start,n)
def hook(uc,a,size,_):
    sp=uc.reg_read(UC_X86_REG_ESP)
    if a in (0x5846f0,0x40b960):ret(definition if a==0x5846f0 else variant)
    elif a==0x625770:ret(7)
    elif a==0x68fc50:ret(inputs.get('reticle',0))
    elif a==0x6e3e30:ret(inputs.get('normal',0))
    elif a==0x6eef10:ret(inputs.get('low',0))
    elif a==0x657f00:ret(inputs.get('lowResolution',False))
    elif a==0x5ffce0:ret(inputs.get('infrared',False))
    elif a==0x5912b0:ret(inputs.get('emp',False))
    elif a==0x7e2450 and mode=='draw':ret(inputs['material'])
    elif a==0x478710:ret(inputs.get('dual',False))
    elif a==0x4c7ef0:ret(placement)
    elif a in (0x4debe0,0x6b4b80):
        # Execute an original fld instruction to return the explicit BG boundary
        # float on ST0. Original zoom consumes it with fstp; no Python arithmetic.
        t.wf(scratch,inputs['fraction'])
        thunk=scratch+16;t.write(thunk,b'\xd9\x05'+struct.pack('<I',scratch)+b'\xc3')
        uc.reg_write(UC_X86_REG_EIP,thunk)
    elif a==0x6dd470:
        bounds=fargs(sp,8,4);bounds[0]+=320;bounds[1]+=240
        records.append(dict(bounds=bounds,uv=fargs(sp,32,4),material=t.r32(sp+52)))
        ret()
    elif a==0x6313b0:
        # Identity scale, explicit source screen center. Input ptrs x/y/w/h.
        t.wf(t.r32(sp+8),t.rf(t.r32(sp+8))[0]+320)
        t.wf(t.r32(sp+12),t.rf(t.r32(sp+12))[0]+240)
        ret()
    elif a==0x5e9e50:
        if t.rf(t.r32(sp+36)+12)[0]!=0:
            records.append(dict(bounds=fargs(sp,4,4),uv=fargs(sp,20,4),material=t.r32(sp+40)))
        ret()
t.uc.hook_add(UC_HOOK_CODE,hook)
assert t.rf(0xbdd120)[0]==320 and t.rf(0xc07934)[0]==240
assert t.rf(0xd30a00)[0]==2 and t.rf(0xbd2234)[0]==.5
assert t.rf(0xc04a54)[0]==struct.unpack('<f',struct.pack('<f',.99))[0]
mode='selection'
selection=[]
for lowResolution,low,normal,infrared,emp,empMaterial in itertools.product((False,True),(0,101),(0,102),(False,True),(False,True),(0,103)):
    inputs=dict(lowResolution=lowResolution,low=low,normal=normal,infrared=infrared,emp=emp)
    t.w32(0x113f1ec,empMaterial)
    value=t.call(0x7e2450,[0,7])
    selection.append(dict(**inputs,empMaterial=empMaterial,result=value))
mode='zoom';zoom=[]
for reticle,normal,position,fraction in itertools.product((0,1),(0,102),(0,.2,.7,.705,1,1.3),(0,.3,1)):
    inputs=dict(reticle=reticle,normal=normal,fraction=fraction)
    t.wf(cg+0x48288,position);t.w32(cg+0x4ae38,1)
    value=t.call(0x43f390,[cg,result])
    zoom.append(dict(**inputs,position=position,active=bool(value&255),result=t.rf(result)[0]))
mode='draw'
for width,height,dual,alpha,migration,material,generic in [
    (200,180,False,1,False,102,False),(320,240,False,1,False,102,False),
    (321,240,False,1,False,102,False),(200,180,True,1,False,102,True),
    (640,480,False,.99,False,102,False),(640,480,False,1,False,102,True),
    (400,300,False,0,False,102,False),(400,300,False,1,True,102,False),
    (400,300,False,1,False,0,False)]:
    inputs=dict(material=material,dual=dual)
    t.wf(definition+0x59c,width,height);t.wf(color,1,1,1,alpha);t.wf(crosshair,13,-7)
    t.w32(0x11c7850,migration);t.w32(cg+0x8112c,generic)
    t.write(cg+0x81dc8,b'\0'*36)
    refdef=cg+0x4d890;t.write(refdef,b'\0'*16);t.w32(refdef+8,640);t.w32(refdef+12,480)
    t.write(refdef+0x16d60,b'\0'*20);records.clear()
    t.call(0x79cf40,[0,7,crosshair],regs={'eax':color})
    rows.append(dict(width=width,height=height,dual=dual,alpha=alpha,migration=migration,
        material=material,generic=generic,quads=list(records),genericParams=t.rf(cg+0x81dc8,8),
        genericEnabled=bool(t.read(cg+0x81de8,1)[0]),scissorEnabled=bool(t.read(refdef+0x16d70,1)[0]),
        scissor=[t.r32(refdef+0x16d60+i*4) for i in range(4)]))
assert len(rows[0]['quads'])==8 and len(rows[2]['quads'])==5
assert rows[5]['scissorEnabled'] and not rows[4]['scissorEnabled']
document=dict(clientSha256=hashlib.sha256(open(T6MP,'rb').read()).hexdigest(),
    authority={'selection':'007e2450','zoom':'0043f390','draw':'0079cf40','surround':'0079cc10','scissor':'0079ce30'},
    boundaries='BG accessors, lowres/infrared/EMP predicates, display query, identity centered placement and draw command recording',
    selection=selection,zoom=zoom,draw=rows)
if len(sys.argv)>1:
    with open(sys.argv[1],'w') as output:json.dump(document,output,indent=2)
print(f'Unchanged client scope: {len(selection)} selection, {len(zoom)} zoom, {len(rows)} complete draw transactions PASS')
