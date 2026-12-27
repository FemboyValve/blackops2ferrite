"""Unchanged paired CG_BuildWeaponState007e0d60 / CG_SaveWeaponState007e0f70.

Synthetic complete CG/PS/assets are inputs. No math or owner callee is replaced.
This captures independent hip idle clocks, reset settling and source retention.
"""
import contextlib, io, json, os, struct, sys
with contextlib.redirect_stdout(io.StringIO()):
    import weapon_motion_client_oracle as core
t=core.t
cg=t.alloc(0x90000);ws=t.alloc(0xa0);parms=t.alloc(0x204)
cases=[]
for name,frac,reset,damage,shock in [
    ('hip-clock',0.,False,900,True),('ADS-clock',.65,False,900,True),
    ('reset-settling',0.,True,900,True),('zero-damage-null-shock',.65,False,0,False)]:
    core.init(aim=True,frac=frac)
    image=bytearray((i*37+19)&255 for i in range(0x90000))
    image[0x480a8:0x480a8+0x2a08]=t.read(core.ps,0x2a08)
    t.write(cg,image)
    t.w32(0x113f18c,cg)
    t.w32(cg+0x4808c,1300);t.w32(cg+0x48088,50)
    t.w32(cg+0x81f74,1 if reset else 0)
    t.wf(cg+0x697b8,112.)
    t.wf(cg+0x4ae48,.8)
    t.w32(cg+0x69770,damage)
    t.wf(cg+0x697a8,3.,-4.)
    t.w32(cg+0x69890,1000);t.w32(cg+0x69894,1800)
    t.w32(parms+0x14,3000);t.w32(cg+0x6988c,parms if shock else 0)
    t.w32(cg+0x69790,731)
    t.wf(cg+0x480a8+0x4e0,1.25)
    t.wf(core.definition+core.WD['hipIdleSpeed'],2.5)
    t.w32(cg+0x480a8+0x5c,217)
    # Seven distinct retained vectors plus damage are recognizable source bytes.
    for j,off in enumerate([0x4ae4c,0x4ae58,0x64a38,0x64a44,0x64a50,0x64a5c,0x64a68,0x64a74]):
        t.wf(cg+off,j+.125,-j-.25,j+.5)
    t.write(ws,bytes((i*13+7)&255 for i in range(0xa0)))
    before=t.rbits(ws,40)
    t.call(0x7e0d60,regs={'eax':ws,'ecx':cg})
    built=t.rbits(ws,40)
    built[0]=0 # Pointer output belongs to the original input CG PS; normalize only its identity.
    buildcg={hex(o):t.rbits(cg+o,3 if o==0x64a38 else 1) for o in [0x81f74,0x69790,0x64a38,0x480a8+0x5c]}
    # Source save is independent of calculate: apply an arbitrary complete image.
    for off in [0x0c,0x30,0x3c,0x48,0x54,0x60,0x6c,0x90]:
        t.wf(ws+off,off+.125,-off-.25,off+.5) if off!=0x0c else t.wf(ws+off,.375)
    savedws=t.rbits(ws,40)
    t.call(0x7e0f70,regs={'eax':cg,'ecx':ws})
    savecg={hex(o):t.rbits(cg+o,1 if o==0x4ae48 else 3) for o in [0x4ae48,0x4ae4c,0x4ae58,0x64a38,0x64a44,0x64a50,0x64a5c,0x64a68,0x64a74]}
    cases.append(dict(Name=name,Fraction=frac,Reset=reset,Damage=damage,Shock=shock,
                      InitialWs=before,Built=built,BuildCg=buildcg,SaveWs=savedws,SaveCg=savecg))
out=dict(SourceBuild='007e0d60',SourceSave='007e0f70',Cases=cases)
if len(sys.argv)>1:
    with open(sys.argv[1],'w',encoding='utf-8') as f:json.dump(out,f,indent=2);f.write('\n')
print('unchanged paired CG build/save: '+str(len(cases))+' complete transactions captured')
