"""Execute client PM_GetMeleeChargeFriction 00940a90; only the external entity-pose service is supplied."""
import gzip, json, os, random, struct, sys
HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(HERE, '..', 'ViewOracle'))
from t6mp_image import T6mpImage
def bits(f): return struct.unpack('<I', struct.pack('<f', f))[0]
def f32(f): return struct.unpack('<f', struct.pack('<f', f))[0]
t = T6mpImage(); r = random.Random(940090)
ps, pm, pml, callback = t.alloc(0x5800), t.alloc(0x400), t.alloc(0x100), t.alloc(64)
calc, friction = t.fake_dvar(1, 1), t.fake_dvar(2, 1200)
t.w32(0x0324d720, calc); t.w32(0x0324f930, friction)
rows = []
for n in range(1800):
    origin = [f32(r.uniform(-2000, 2000)) for _ in range(3)]
    target = [f32(origin[i] + r.uniform(-50, 50)) for i in range(3)]
    velocity = [f32(r.uniform(-500, 500)) for _ in range(3)]
    state = r.choice([0, 0x12, 0x13, 0x14, 0x15, 0x16, 0x35])
    delay, left = r.choice([-1, 0, 1, 100]), r.choice([-1, 0, 1, 100])
    time = r.choice([0, -1, 1, 16, 50, 100, 300, 1000])
    ent = r.choice([7, 7, 1023]); enabled = n % 7 != 0
    available = n % 8 != 0; success = n % 9 != 0
    frame = f32(r.choice([.016, .05, .1, 0, -.016]))
    coefficient = f32(r.choice([1200, 1, 5000, r.uniform(1, 5000)]))
    t.w32(pm, ps); t.w32(pm + 0x260, 0); t.write(pm + 0x25c, b'\x00')
    t.w32(ps+0x1d0, state); t.w32(ps+0x50, delay); t.w32(ps+0x58, left)
    t.w32(ps+0x538, time); t.w32(ps+0x530, ent)
    t.wf(ps+0x28, *origin); t.wf(ps+0x34, *velocity); t.wf(pml+0x24, frame)
    t.w32(calc+0x18, int(enabled)); t.wf(friction+0x18, coefficient)
    # cdecl getEntityOriginAngles: write authentic supplied pose, return its availability.
    code = b'\x8b\x44\x24\x0c'
    for i, value in enumerate(target):
        code += b'\xc7\x40' + bytes([i*4]) + struct.pack('<f', value)
    code += b'\xb8' + struct.pack('<I', int(success)) + b'\xc3'
    t.write(callback, code)
    t.uc.ctl_remove_cache(callback, callback + 64)
    t.w32(0x010498d8, callback if available else 0)
    t.call(0x00940a90, [pml], regs={'eax': pm})
    rows.append(dict(origin=list(map(bits,origin)), target=list(map(bits,target)), velocity=list(map(bits,velocity)),
        state=state, delay=delay, left=left, time=time, ent=ent, enabled=enabled, pose=available and success,
        frame=bits(frame), friction=bits(coefficient), result=bits(t.st0())))
path = os.path.join(HERE, 'Data', 'lanehc.json.gz')
with gzip.open(path, 'rt') as stream: data=json.load(stream)
data['meleeFriction'] = rows
lifecycle = []
for address, value in [(0x0324f8f4, t.fake_dvar(1, 1)), (0x0324f7d4, t.fake_dvar(1, 1)),
                       (0x0324fa34, t.fake_dvar(2, 240)), (0x0324d738, t.fake_dvar(1, 1)),
                       (0x0324fa74, t.fake_dvar(2, 300)), (0x0324f7a8, t.fake_dvar(2, 55)),
                       (0x0324d6cc, t.fake_dvar(2, 800))]:
    t.w32(address,value)
    if address in (0x0324f8f4,0x0324f7d4,0x0324d738): t.w32(value+0x18,1)
t.w32(calc+0x18, 0)
t.wf(friction+0x18, 1200)
velocity_callback=t.alloc(64)
for n in range(1500):
    t.write(ps, bytes(0x5800))
    flags = r.choice([0, 0x20000, 0x20000, 0x20004])
    pmtype = r.choice([0,0,0,1]); eflags = r.choice([0,0,0,0x100])
    ground = r.choice([0,1023]); speed = r.choice([190,220]); time = r.choice([1,16,100,1000])
    velocity = [f32(r.uniform(-500,500)), f32(r.uniform(-500,500)), f32(r.uniform(-50,350))]
    msec = r.choice([1,16,50,200]); ent = r.choice([7,1023]); dist = r.randrange(255)
    target = [100.0,0.0,0.0]
    if n >= 900:
        flags=0x20000; pmtype=eflags=ground=0; time=0; ent=7
        velocity=[0.0,0.0,0.0]
        target=[f32(r.uniform(-500,500)),f32(r.uniform(-500,500)),0.0]
    target_velocity=[0.0,0.0,0.0]; delay=state=0
    if n >=1200:
        time=1000; state=0x13;delay=r.choice([50,100,300]);target=[f32(r.uniform(60,500)),f32(r.uniform(-100,100)),f32(r.uniform(-50,50))]
        target_velocity=[f32(r.uniform(-100,100)),f32(r.uniform(-100,100)),0.0]
    t.w32(calc+0x18,int(n>=1200));t.w32(ps+0x1d0,state);t.w32(ps+0x50,delay);t.wf(pml+0x24,.016)
    code=b'\x8b\x44\x24\x0c'
    for i,value in enumerate(target): code+=b'\xc7\x40'+bytes([i*4])+struct.pack('<f',value)
    code+=b'\xb8\x01\x00\x00\x00\xc3'
    t.write(callback,code);t.uc.ctl_remove_cache(callback,callback+64);t.w32(0x010498d8,callback)
    code=b'\x8b\x44\x24\x0c'
    for i,value in enumerate(target_velocity):code+=b'\xc7\x40'+bytes([i*4])+struct.pack('<f',value)
    code+=b'\xb8\x01\x00\x00\x00\xc3'
    t.write(velocity_callback,code);t.uc.ctl_remove_cache(velocity_callback,velocity_callback+64);t.w32(0x010498dc,velocity_callback)
    t.w32(ps+4,pmtype); t.w32(ps+0xc,flags); t.w32(ps+0xfc,eflags); t.w32(ps+0xa4,ground)
    t.w32(ps+0x94,speed); t.w32(ps+0x530,ent); t.w32(ps+0x534,dist); t.w32(ps+0x538,time)
    t.wf(ps+0x34,*velocity); t.w32(pml+0x28,msec)
    t.call(0x00943ae0,[pml],regs={'eax':pm})
    lifecycle.append(dict(flags=flags, pmtype=pmtype, eflags=eflags, ground=ground,speed=speed,time=time,
        velocity=list(map(bits,velocity)),target=list(map(bits,target)),targetVelocity=list(map(bits,target_velocity)),
        delay=delay,state=state,catchup=n>=1200,msec=msec,ent=ent,dist=dist,
        result=[t.r32(ps+offset) for offset in [0xc,0x530,0x534,0x538,0x34,0x38,0x3c]]))
data['meleeLifecycle'] = lifecycle
with gzip.open(path, 'wt') as stream: json.dump(data, stream)
print('Melee friction client vectors:',len(rows))
