"""Complete unchanged CG_DamageFeedback007b7280, including direction/random math.

The only external binding is the imported CRT rand result (seed1 gives41).
Game math, source ring selection, health notification and state stores execute
unaltered. The already-showing health menu uses its ordinary timestamp gate.
"""
import contextlib,io,json,os,struct,sys
with contextlib.redirect_stdout(io.StringIO()):
    import weapon_motion_client_oracle as core
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_EAX,UC_X86_REG_EIP,UC_X86_REG_ESP
t=core.t;cg=t.alloc(0x90000);snap=t.alloc(64)
def crt_rand(uc,address,size,user):
    if address!=0xa75028:return
    # Actual imported CRT owner boundary, with a deterministic source seed1.
    sp=uc.reg_read(UC_X86_REG_ESP)
    uc.reg_write(UC_X86_REG_EAX,41)
    uc.reg_write(UC_X86_REG_EIP,t.r32(sp))
    uc.reg_write(UC_X86_REG_ESP,sp+4)
t.uc.hook_add(UC_HOOK_CODE,crt_rand,begin=0xa75028,end=0xa75028)
out=[]
for name,yaw,pitch,damage,perk in [('world',255,255,10,False),('forward-preserves',0,0,10,False),
    ('side',64,0,10,False),('vertical',0,64,10,False),('angled',223,18,10,False),
    ('minimum',64,21,1,False),('maximum',71,212,100,False),('perk',64,11,10,True)]:
    core.init(aim=True)
    t.write(cg,bytes(0x90000));t.write(cg+0x480a8,t.read(core.ps,0x2a08))
    t.w32(0x113f18c,cg);t.w32(cg+0x24,snap);t.w32(snap+8,1275)
    t.w32(cg+0x4808c,1300);t.w32(cg+0x6986c,1300)
    t.wf(cg+0x697a8,3.,-4.)
    t.wf(cg+0x4d8d4,1.,0.,0.,0.,-1.,0.,0.,0.,1.)
    t.w32(cg+0x480a8+0x548,32 if perk else 0)
    for j,off in enumerate([0x324f8dc,0x325fc4c,0x324f814,0x324fa1c]):
        t.w32(off,t.fake_dvar(2,[.25,.5,1.,8.][j]))
    # Nonzero oldest slot, including a tie that must preserve earliest index.
    times=[22,13,15,7,7,17,18,20]
    for j,x in enumerate(times):t.w32(cg+0x69710+12*j,x)
    t.call(0x7b7280,[0,pitch,damage],regs={'eax':yaw})
    out.append(dict(Name=name,Yaw=yaw,Pitch=pitch,Damage=damage,Perk=perk,
                    Output=t.rbits(cg+0x697a8,3),DamageTime=t.r32(cg+0x69770),
                    VDamageTime=t.r32(cg+0x697a4),ViewDamage=t.rbits(cg+0x69710,24),
                    HealthFadeTime=t.r32(cg+0x6986c)))
data=dict(Source='007b7280',CrtSeed=1,CrtRand=41,Cases=out)
if len(sys.argv)>1:
    with open(sys.argv[1],'w',encoding='utf-8') as f:json.dump(data,f,indent=2);f.write('\n')
print('unchanged paired CG damage feedback: '+str(len(out))+' full transactions captured')
