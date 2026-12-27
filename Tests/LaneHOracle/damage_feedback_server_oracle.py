"""Complete unchanged t6mp P_DamageFeedback006012f0 / SV_GetClientPing005001f0.

Real raw entity/client/svs images and dvar blocks supply all inputs. No game
callee is replaced, including angle construction and delay's native ping read.
"""
import contextlib,io,json,struct,sys
from unicorn.x86_const import UC_X86_REG_EIP
with contextlib.redirect_stdout(io.StringIO()):
    import weapon_motion_client_oracle as core
t=core.t;ent=t.alloc(0x320);client=t.alloc(0x7000);svclient=t.alloc(0x4e180)
out=[]
for name,pm,blood,world,perk,delay,count,age,health in [
 ('dead-no-write',10,30,0,False,False,9,700,100),
 ('empty-expired',0,0,0,False,False,9,700,100),
 ('directional',0,30,0,False,False,0,20,100),
 ('world',0,30,1,False,False,0,20,100),
 ('cap',0,999,0,False,False,0,20,100),
 ('perk',0,30,0,True,False,0,20,100),
 ('delay-first',0,30,0,False,True,0,20,100),
 ('delay-retained',0,30,0,False,True,9,20,100),
 ('invalid-health',0,30,0,False,False,0,20,0)]:
    core.init(aim=True)
    t.write(client,bytes(0x7000));t.write(client,t.read(core.ps,0x2a08))
    t.w32(ent+0x154,client);t.w32(client+4,pm)
    t.w32(client+0x54cc,health);t.w32(client+0x56b4,blood)
    t.wf(client+0x56b8,.2,-.5,.7);t.w32(client+0x56c4,world)
    t.w32(client+0x5754,1300-age);t.wf(client+0x5758,3.,-4.)
    t.w32(client+0x234,count);t.w32(client+0x228,11)
    t.w32(client+0x548,32 if perk else 0);t.w32(client+0x1a0,0)
    t.wf(client+0x588,250.)
    t.w32(0x2367318,1300);t.w32(0x291c0c0,svclient);t.w32(svclient+0x2f9f8,83)
    for j,off in enumerate([0x324f8dc,0x325fc4c,0x324f814,0x324fa1c]):
        t.w32(off,t.fake_dvar(2,[.25,.5,1.,8.][j]))
    d=t.alloc(0x60);t.w32(d+0x10,1);t.w32(d+0x18,1 if delay else 0);t.w32(0x324f8ec,d)
    try:t.call(0x6012f0,[ent])
    except Exception:
        print(name,hex(t.uc.reg_read(UC_X86_REG_EIP)));raise
    out.append(dict(Name=name,PmType=pm,Blood=blood,World=world,Perk=perk,
        Delay=delay,Count=count,Age=age,Health=health,
        PlayerDamage=t.rbits(client+0x228,4),AimSpread=t.r32(client+0x588),
        ClientDamage=t.rbits(client+0x5754,3),BloodAfter=t.r32(client+0x56b4),
        WorldAfter=t.r32(client+0x56c4)))
data=dict(Source='006012f0',SourcePing='005001f0',Cases=out)
if len(sys.argv)>1:
    with open(sys.argv[1],'w',encoding='utf-8') as f:json.dump(data,f,indent=2);f.write('\n')
print('unchanged paired server damage feedback: '+str(len(out))+' full transactions captured')
