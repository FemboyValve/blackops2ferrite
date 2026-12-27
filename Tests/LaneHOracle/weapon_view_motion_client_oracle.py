"""Original complete BG_CalculateViewMovement over the core fixture inputs."""
import contextlib,io,json,os,struct,sys
# Import executes the unchanged weapon core first; retain its complete asset image.
with contextlib.redirect_stdout(io.StringIO()):
    import weapon_motion_client_oracle as core
t=core.t;view=t.alloc(0x20);angles=t.alloc(12)
out=[]
for case in core.out:
    inp=case['Input']
    args=dict(eflags=inp['EFlags'],state=inp['Weaponstate'],frac=inp['FWeaponPosFrac'],
        damage=inp['DamageTime'],shock=inp['ShellShockDuration'],roll=inp['ViewanglesRoll'],
        aim=inp['Aim'],scope=inp['Scope'],lean=inp['Leanf'],bob=inp['Bob'],
        pmflags=inp['PmFlags'],height=inp['ViewHeightTarget'],water=inp['Waterlevel'])
    core.init(**args)
    t.w32(view,core.ps);t.w32(view+4,inp['DamageTime']);t.w32(view+8,1300)
    t.wf(view+0xc,3.,-4.,112.,.05,.8)
    t.call(0x661480,[view,angles,0])
    out.append(dict(Name=case['Name'],Input=inp,ViewState=t.rbits(view,8),Angles=t.rbits(angles,3)))
if len(sys.argv)>1:
    with open(sys.argv[1],'w',encoding='utf-8') as f:json.dump(dict(Cases=out),f,indent=2);f.write('\n')
print('unchanged complete client view movement: '+str(len(out))+' transactions captured')
print([(c['Name'],[struct.unpack('<f',struct.pack('<I',x))[0] for x in c['Angles']]) for c in out])
