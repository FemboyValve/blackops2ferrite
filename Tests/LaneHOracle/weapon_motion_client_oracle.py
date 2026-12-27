"""Complete unchanged client BG_CalculateWeaponMovement, including all callees.

Synthetic asset images and retained state are inputs, never logic substitutions.
Export raw IEEE words for managed differential replay; no game process is started.
"""
import json, os, re, struct, sys
sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage
from unicorn.x86_const import UC_X86_REG_EIP

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), '..', '..'))
layout = open(os.path.join(ROOT,'Plugins/T6Content/Source/T6Content/Loader/Layout.g.cs'),encoding='utf-8').read()
def offsets(name):
    body=layout.split('internal static class '+name+'\n')[1].split('\n    }')[0]
    return {n:int(v) for n,v in re.findall(r'public const int (\w+) = (\d+);',body)}
WD, WV = offsets('WeaponDef'), offsets('WeaponVariantDef')
t=T6mpImage();ps=t.alloc(0x2a08);ws=t.alloc(0xa0);angles=t.alloc(12);origin=t.alloc(12);view=t.alloc(0x20);viewangles=t.alloc(12)
definition=t.alloc(2448);variant=t.alloc(716);attachments=t.alloc(256)
t.w32(variant+8,definition);t.w32(variant+24,attachments)
t.w32(variant+28,t.alloc(95*4))
t.w32(0x326dd88+4,variant);t.w32(0x326e994,t.alloc(240))
DEF={
 'fStandMoveMinSpeed':10.,'fDuckedMoveMinSpeed':5.,'fProneMoveMinSpeed':2.,
 'fPosMoveRate':3.,'fPosRotRate':4.,'fPosProneMoveRate':5.,'fPosProneRotRate':6.,
 'vStandMove':[1.,2.,3.],'vStandRot':[4.,5.,6.],
 'vDuckedMove':[2.,3.,4.],'vDuckedRot':[5.,6.,7.],
 'vProneMove':[3.,4.,5.],'vProneRot':[6.,7.,8.],
 'vStrafeMove':[.2,.3,.4],'vStrafeRot':[.5,.6,.7],
 'vDuckedOfs':[1.,-1.,2.],'vProneOfs':[3.,-2.,1.],
 'vSprintOfs':[4.,5.,6.],'vSprintRot':[7.,8.,9.],
 'vDtpOfs':[2.,3.,4.],'vDtpRot':[5.,6.,7.],
 'vSlideOfs':[1.,4.,2.],'vSlideRot':[2.,6.,3.],
 'vRideOfs':[2.,-2.,3.],'vRideRot':[-2.,4.,1.],
 'sprintInTime':200,'sprintOutTime':300,'dtpInTime':250,'dtpOutTime':350,'slideInTime':200,
 'fAdsAimPitch':2.,'fHipIdleAmount':15.,'fAdsIdleAmount':7.,
 'fIdleProneFactor':.5,'fIdleCrouchFactor':.75,
 'swayMaxAngle':6.,'swayLerpSpeed':8.,'swayPitchScale':.4,'swayYawScale':.6,
 'swayHorizScale':.8,'swayVertScale':.9,'swayShellShockScale':3.,
 'adsSwayMaxAngle':3.,'adsSwayLerpSpeed':4.,'adsSwayPitchScale':.2,'adsSwayYawScale':.3,
 'fGunMaxPitch':10.,'fGunMaxYaw':8.,'fHipGunKickAccel':12.,'fHipGunKickSpeedMax':35.,
 'fHipGunKickSpeedDecay':3.,'fHipGunKickStaticDecay':2.,
 'fAdsGunKickAccel':6.,'fAdsGunKickSpeedMax':20.,'fAdsGunKickSpeedDecay':2.,'fAdsGunKickStaticDecay':1.,
 'fAdsBobFactor':.5,
 'vDtpBob':[1.2,.8],'vSprintBob':[1.5,1.25],
}
for name,value in DEF.items():
    address=definition+WD[name]
    if isinstance(value,list):t.wf(address,*value)
    elif isinstance(value,int):t.w32(address,value)
    else:t.wf(address,value)
t.wf(variant+WV['fAdsSwayHorizScale'],.25);t.wf(variant+WV['fAdsSwayVertScale'],.35)

def fbits(value):return struct.unpack('<I',struct.pack('<f',value))[0]
def init(eflags=0,state=0,frac=0.,damage=0,shock=0,roll=15.,aim=False,scope=False,lean=.3,bob=False,pmflags=0,height=60,water=0):
    scalar={0x324fa4c:.25,0x324d61c:.05,0x324f888:1.,0x324f988:1.5,0x324d6c4:8.}
    vectors={0x324d6f0:(4.,4.),0x324d758:(.002,.002),0x324d760:(.02,.005),
             0x324d678:(.045,.025),0x324f910:(.02,.014),0x324fa40:(.055,.025)}
    for address,value in scalar.items():t.w32(address,t.fake_dvar(2,value) if bob else 0)
    for address,value in vectors.items():t.w32(address,t.fake_dvar(5,*value) if bob else 0)
    t.write(ps,bytes(0x2a08));t.write(ws,bytes(0xa0));t.write(angles,bytes(12))
    t.w32(ps+0x1b8,1);t.w32(ps+0xfc,eflags);t.w32(ps+0x94,190)
    t.w32(ps+0x1d0,state);t.w32(ps+0x4c,100)
    t.wf(ps+0x1e0,frac);t.wf(ps+0x1f8,12.,65.,roll)
    t.wf(ps+0x34,50.,100.,0.);t.wf(ps+0x90,lean);t.w32(ps+0x5c,1200)
    t.w32(ps+8,83);t.w32(ps+0xc,pmflags);t.w32(ps+0x204,height);t.w32(ps+0x5b8,water)
    t.w32(ws,ps);t.wf(ws+4,112.,.05,.8);t.w32(ws+0x10,1300);t.w32(ws+0x14,damage)
    t.wf(ws+0x18,3.,-4.);t.wf(ws+0x24,1.,2.,3.);t.wf(ws+0x30,4.,5.,6.)
    t.wf(ws+0x3c,.8,-.6,.4);t.wf(ws+0x48,2.,-3.,.5)
    t.wf(ws+0x54,.3,-.4,.2);t.wf(ws+0x60,.1,-.2,.3)
    t.wf(ws+0x6c,10.,62.,0.);t.w32(ws+0x84,1000);t.w32(ws+0x88,shock);t.w32(ws+0x8c,3000)
    t.write(ws+0x9c,b'\1');t.write(definition+WD['aimDownSight'],bytes([aim]))
    t.w32(definition+WD['overlayReticle'],int(scope))
    return dict(EFlags=eflags,Weaponstate=state,FWeaponPosFrac=frac,DamageTime=damage,
                ShellShockDuration=shock,ViewanglesRoll=roll,Aim=aim,Scope=scope,Leanf=lean,
                Bob=bob,PmFlags=pmflags,ViewHeightTarget=height,Waterlevel=water)

out=[]
for name,kwargs in [
 ('standing',{}),('crouch',{'eflags':4}),('prone',{'eflags':8}),
 ('sprint-in',{'state':0x24}),('sprint-out',{'state':0x26}),
 ('dtp-in',{'state':0x31}),('dtp-out',{'state':0x33}),('slide',{'state':0x34}),
 ('ride',{'eflags':0x4000}),('ADS',{'aim':True,'frac':.65}),
 ('scope',{'aim':True,'scope':True,'frac':.65}),
 ('shock',{'shock':1800}),('damage-rise',{'damage':1275}),
 ('damage-fade',{'damage':1100}),('damage-ended',{'damage':700}),
 ('damage-negative',{'damage':1400}),('zero-roll',{'roll':0.}),
 ('negative-lean',{'lean':-.65}),
 ('bob-stand',{'bob':True}),('bob-crouch',{'bob':True,'height':40}),
 ('bob-prone',{'bob':True,'height':11}),('bob-dive',{'bob':True,'pmflags':0x200000}),
 ('bob-sprint',{'bob':True,'pmflags':0x8000}),('bob-swimming',{'bob':True,'water':4}),
 ('bob-ADS',{'bob':True,'aim':True,'frac':.65}),
 ('bob-scope',{'bob':True,'aim':True,'scope':True,'frac':.65}),
]:
    inputs=init(**kwargs)
    initial=t.rbits(ws,40)
    try:t.call(0x6456b0,[ws,origin,angles])
    except Exception:
        print('source transaction failed:',name,hex(t.uc.reg_read(UC_X86_REG_EIP)))
        raise
    t.w32(view,ps);t.w32(view+4,inputs['DamageTime']);t.w32(view+8,1300)
    t.wf(view+0xc,3.,-4.,112.,.05,.8)
    t.call(0x661480,[view,viewangles,0])
    out.append(dict(Name=name,Input=inputs,Initial=initial,Output=t.rbits(ws,40),Angles=t.rbits(angles,3),Origin=t.rbits(origin,3),ViewAngles=t.rbits(viewangles,3)))
data=dict(Definition=DEF,Cases=out)
if __name__=='__main__' and len(sys.argv)>1:
    os.makedirs(os.path.dirname(os.path.abspath(sys.argv[1])),exist_ok=True)
    with open(sys.argv[1],'w',encoding='utf-8') as f:json.dump(data,f,indent=2);f.write('\n')
print('unchanged client complete weapon motion: '+str(len(out))+' source transactions captured')
print([(c['Name'],[struct.unpack('<f',struct.pack('<I',x))[0] for x in c['Angles']]) for c in out])
