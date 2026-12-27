"""Full unchanged paired CG_KickAngles007d58d0, including charge/stance math."""
import contextlib,io,json,struct,sys
with contextlib.redirect_stdout(io.StringIO()):
    import weapon_motion_client_oracle as core
t=core.t;cg=t.alloc(0x90000);out=[]
for name,ms,frac,charge,height,water,velocity,angles in [
 ('hip',17,0.,0,60,0,[12.,-8.,4.],[1.,-2.,3.]),
 ('ADS',17,.8,0,60,0,[12.,-8.,4.],[1.,-2.,3.]),
 ('prone',17,.8,0,11,0,[12.,-8.,4.],[1.,-2.,3.]),
 ('water-prone',17,.8,0,22,0,[12.,-8.,4.],[1.,-2.,3.]),
 ('water-crouch',17,.8,0,22,1,[12.,-8.,4.],[1.,-2.,3.]),
 ('swimming',17,.8,0,22,3,[12.,-8.,4.],[1.,-2.,3.]),
 ('charge',17,.8,3,60,0,[12.,-8.,4.],[1.,-2.,3.]),
 ('charge-min',17,.8,9,60,0,[12.,-8.,4.],[1.,-2.,3.]),
 ('overshoot',3,0.,0,60,0,[-100.,100.,0.],[.01,-.01,0.]),
 ('clamp',7,0.,0,60,0,[100.,-100.,0.],[9.99,-9.99,0.]),
 ('velocity-only',7,0.,0,60,0,[12.,-8.,4.],[0.,0.,0.]),
 ('zero-clock',0,.8,3,60,0,[12.,-8.,4.],[1.,-2.,3.])]:
    core.init(aim=True,frac=frac,height=height,water=water)
    t.write(cg,bytes(0x90000));t.write(cg+0x480a8,t.read(core.ps,0x2a08))
    t.w32(cg+0x48088,ms);t.w32(cg+0x480a8+0x4ec,charge)
    t.wf(cg+0x697bc,*velocity);t.wf(cg+0x697c8,*angles)
    t.wf(core.variant+core.WV['fAdsViewKickCenterSpeed'],40.)
    t.wf(core.variant+core.WV['fHipViewKickCenterSpeed'],30.)
    t.wf(core.definition+core.WD['fAdsViewKickCenterDuckedScale'],.75)
    t.wf(core.definition+core.WD['fAdsViewKickCenterProneScale'],.5)
    t.w32(core.definition+core.WD['fireType'],8 if charge else 0)
    t.w32(0x324f92c,t.fake_dvar(2,7.));t.w32(0x324fa04,t.fake_dvar(2,.25))
    t.call(0x7d58d0,regs={'eax':cg})
    out.append(dict(Name=name,Ms=ms,Fraction=frac,Charge=charge,Height=height,Water=water,
                    Velocity=velocity,Angles=angles,Output=t.rbits(cg+0x697bc,6)))
data=dict(Source='007d58d0',SourceCharge='006e78e0',Cases=out)
if len(sys.argv)>1:
    with open(sys.argv[1],'w',encoding='utf-8') as f:json.dump(data,f,indent=2);f.write('\n')
print('unchanged paired client camera kick: '+str(len(out))+' full transactions captured')
