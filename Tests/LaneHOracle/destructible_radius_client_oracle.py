"""Unchanged paired MP client radius-damage transactions, with external owners recorded."""
import base64, json, os, struct, sys, random
sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage, HEAP
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_ESP, UC_X86_REG_EIP, UC_X86_REG_EAX, UC_X86_REG_EDI

t = T6mpImage()
records = []
events = []
event = 0
def ret(uc, value=0):
    sp = uc.reg_read(UC_X86_REG_ESP)
    uc.reg_write(UC_X86_REG_EAX, value)
    uc.reg_write(UC_X86_REG_EIP, t.r32(sp))
    uc.reg_write(UC_X86_REG_ESP, sp+4)
def boundary(uc, address, size, data):
    sp = uc.reg_read(UC_X86_REG_ESP)
    if address == 0x6e8150:
        records.append(['temp',t.r32(sp+8),t.rbits(t.r32(sp+4),3)])
        t.write(event,bytes([0xa5])*0x31c);events.append(event);ret(uc,event)
    elif address == 0x4bd5e0:
        records.append(['model',t.r32(sp+4)]);ret(uc)
    elif address == 0x8e9020:
        records.append(['broken',*[t.r32(sp+i) for i in (4,8,12,16)],uc.reg_read(UC_X86_REG_EDI)]);ret(uc)
    elif address == 0x8e8fc0:
        records.append(['breakafter',*[t.r32(sp+i) for i in (4,8,12,16)],uc.reg_read(UC_X86_REG_EAX)]);ret(uc)
    elif address in (0x6a4790,0x4099d0,0x415b40):
        records.append([hex(address),*[t.r32(sp+i) for i in (4,8,12)]]);ret(uc)
    elif address == 0x52b4c0:
        # No external DObj exists in these isolated fixtures; the captured base
        # XModel has no named bone, so original GetBoneIndex drives origin fallback.
        ret(uc)
    elif address == 0x458190:
        ret(uc)
    elif address == 0x463390:
        records.append(['damage_notify',t.r32(sp+24)]);ret(uc)
    elif address == 0x6a98e0:
        records.append(['direct',t.r32(sp+20)])
t.uc.hook_add(UC_HOOK_CODE,boundary)
rows=[]
cases=[]
for distance in (0,.0005,.001,1,50,399.999,400,401):
    for inner,outer in ((100,10),(26,10),(0,0),(-5,10)):
        cases.append((distance,inner,outer,False,False))
cases += [(25,100,10,True,False),(25,100,10,False,True),(25,1000,10,False,False)]
for distance,inner,outer,client_only,treads in cases:
    t.reset_heap()
    ent=t.alloc(0x31c);instance=t.alloc(0x70);definition=t.alloc(24)
    pieces=t.alloc(3*0x138+0x100);states=t.alloc(3*24);model=t.alloc(0xf8)
    point=t.alloc(12);event=t.alloc(0x31c)
    t.w32(ent,610);t.w32(ent+0x164,instance);t.wf(ent+0x134,distance,0,0)
    t.w32(instance+4,states);t.w32(instance+0x14,definition);t.w32(instance+0x10,3)
    t.w32(definition+4,model);t.w32(definition+12,3);t.w32(definition+16,pieces);t.w32(definition+20,int(client_only))
    for p in range(3):
        base=pieces+p*0x138;t.w32(base+0x110,100);t.write(states+p*24,struct.pack('<h',100))
        t.write(base+0xf0,bytes([255]));t.wf(base+0xf4,.5)
        for offset,scale in ((0xf8,1.25),(0xfc,.75+p*.25),(0x100,2),(0x104,.5),(0x108,.25+p*.25)):
            t.wf(base+offset,scale)
        if treads and p:t.write(base+0x120,struct.pack('<H',100+p))
        for s,fraction in enumerate((1,.75,.5,.25,0)):
            t.write(base+s*48,struct.pack('<H',412+p*5+s));t.wf(base+s*48+4,fraction);t.w32(base+s*48+12,8)
            label=t.alloc(16);t.write(label,b'piece_broken\0');t.w32(base+s*48+24,label)
    t.wf(point,0,0,0);t.w32(0x2367318,95600);t.w32(0xd51934,1);t.w32(0x2be1abc,0)
    t.write(0x24e5964,struct.pack('<H',123));t.write(0x24e5968,struct.pack('<H',125))
    for a,v in ((0x24e561e,101),(0x24e564c,102),(0x24e58d0,201),(0x24e58d2,202),(0x24e58d4,203)):
        t.write(a,struct.pack('<H',v))
    t.w32(0x2366a7c,t.fake_dvar(2,.25))
    before=base64.b64encode(t.read(HEAP,t.heap-HEAP)).decode();records.clear();events.clear()
    bits=lambda f:struct.unpack('<I',struct.pack('<f',f))[0]
    t.call(0x6cd2f0,[ent,point,bits(inner),bits(outer),bits(400),3,0,255])
    result=bits(t.st0())
    rows.append(dict(distance=distance,inner=inner,outer=outer,radius=400,clientOnly=client_only,treads=treads,
        entity=ent,instance=instance,definition=definition,pieces=pieces,states=states,event=event,
        heap=before,after=base64.b64encode(t.read(HEAP,t.heap-HEAP)).decode(),result=result,
        seed=t.r32(0xd51934),records=list(records),eventCount=len(events)))
geometry=[]
damage_flags=[]
for flag in (0,16):
    t.write(HEAP,base64.b64decode(rows[0]['heap']))
    t.heap=HEAP+len(base64.b64decode(rows[0]['heap']))
    ent=rows[0]['entity'];event=rows[0]['event'];direction=t.alloc(12);point=t.alloc(12)
    t.wf(direction,1,0,0);t.wf(point,0,0,0)
    t.write(ent+0x16f,b'\x01');t.w32(ent+0x1a8,1000);t.write(ent+0x176,struct.pack('<H',65535))
    t.w32(0x2366b6c,0);t.w32(0xd4d314,0)
    before=base64.b64encode(t.read(HEAP,t.heap-HEAP)).decode();records.clear();events.clear()
    t.call(0x4bb630,[ent,ent,ent,direction,point,30,flag,3,0,2,0,412,0,0])
    damage_flags.append(dict(flags=flag,entity=ent,event=event,heap=before,
        after=base64.b64encode(t.read(HEAP,t.heap-HEAP)).decode(),records=list(records),eventCount=len(events),seed=t.r32(0xd51934)))
rng=random.Random(610)
for i in range(40):
    t.reset_heap()
    pose=t.alloc(32);offset=t.alloc(12);local=t.alloc(12);axis=t.alloc(48);world=t.alloc(12)
    # Raw, deliberately non-unit quaternion and transWeight exercise the
    # original arithmetic rather than a normalized Vector3 shortcut.
    t.wf(pose,*[rng.uniform(-1,1) for _ in range(4)],*[rng.uniform(-100,100) for _ in range(3)],rng.uniform(.2,3))
    t.wf(offset,*[rng.uniform(-10,10) for _ in range(3)])
    t.wf(axis,*[rng.uniform(-1,1) for _ in range(9)],*[rng.uniform(-1000,1000) for _ in range(3)])
    t.call(0x6bd3f0,[offset,pose,local]);t.call(0x5f0230,[local,axis,world])
    geometry.append(dict(pose=t.rbits(pose,8),offset=t.rbits(offset,3),axis=t.rbits(axis,12),world=t.rbits(world,3)))
with open(sys.argv[1],'w') as f:json.dump(dict(cases=rows,geometry=geometry,damageFlags=damage_flags),f,separators=(',',':'))
print('unchanged client radius destructible transactions:',len(rows))
print('unchanged client raw bone/world geometry:',len(geometry))
print('unchanged complete G_Damage direct-piece flag branches:',len(damage_flags))
