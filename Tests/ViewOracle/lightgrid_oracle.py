"""Actual t6mp compressed-row lookup and model-lighting texel writer fixtures."""
import base64, json, pathlib, random, struct
from t6mp_image import T6mpImage
from unicorn.x86_const import UC_X86_REG_XMM0, UC_X86_REG_XMM2
from unicorn import UC_HOOK_MEM_INVALID
from unicorn.x86_const import UC_X86_REG_EIP

im = T6mpImage()
im.uc.hook_add(UC_HOOK_MEM_INVALID, lambda uc, access, address, size, value, user: print('lightgrid unmapped',hex(uc.reg_read(UC_X86_REG_EIP)),hex(address),size))
world = im.alloc(0x1000)
grid = world + 464
rows = im.alloc(16)
raw = im.alloc(512)
entries = im.alloc(1024)
position = im.alloc(12)
weights = im.alloc(32)
corners = im.alloc(32)
fallback = im.alloc(4)
rng = random.Random(0x759730)
cases = []
for axis in (0, 1):
    for tall in (False, True):
        im.write(grid, bytes(72))
        im.w32(grid, 1)
        im.write(grid + 4, struct.pack('<3H', 4094, 4094, 2047))
        im.write(grid + 10, struct.pack('<3H', 4096, 4100, 2047 + (300 if tall else 6)))
        im.w32(grid + 20, axis)
        im.w32(grid + 24, 1-axis)
        im.w32(grid + 28, rows)
        im.w32(grid + 32, 512)
        im.w32(grid + 36, raw)
        im.w32(grid + 40, 256)
        im.w32(grid + 44, entries)
        for i in range(256):
            im.write(entries + i*4, struct.pack('<HBB', i % 9, (0,1,2,255)[i%4], i%256))
        for row in range(3):
            row_blob = struct.pack('<4HI', 4094, 7, 2047, 300 if tall else 6, row*10)
            def run(width, height, start):
                return bytes((width,height)) + (struct.pack('<H',start) if tall else bytes((start,))) if height else bytes((width,0))
            row_blob += run(2,3,0) + run(2,0,0) + run(2,2,1) + run(1,0,0) + b'\0'*8
            im.write(rows + row*2, struct.pack('<H', row*16))
            im.write(raw + row*64, row_blob)
        memory = base64.b64encode(im.read(world, entries+1024-world)).decode()
        samples=[]
        for sample in range(220):
            pos=[rng.uniform(-96,96),rng.uniform(-96,160),rng.uniform(-96,192)]
            if sample < 32: pos=[(-64,-32,0,32)[sample%4],(-64,-32,0,32)[sample//4%4],(-64,0)[sample//16]]
            im.wf(position,*pos)
            im.write(weights,bytes(32)); im.write(corners,bytes(32)); im.w32(fallback,1)
            primary=im.call(0x75aba0,args=(grid,corners,fallback),regs={'eax':position,'ecx':weights}) & 255
            samples.append({'position':im.rf(position,3),'weights':im.rbits(weights,8),'entries':im.rbits(corners,8),'fallback':im.r32(fallback),'primary':primary})
        cases.append({'base':world,'memory':memory,'samples':samples})

encode=[]
source=im.alloc(56*16);dest=im.alloc(256)
im.w32(0x036437fc,16);im.w32(0x036123d4,16)
for sample in range(50):
    values=[rng.uniform(0,40) for _ in range(56*3)]
    for i in range(56):im.wf(source+i*16,*values[i*3:i*3+3],0)
    im.call(0x757e60,regs={'eax':dest,'esi':source})
    encode.append({'colors':[im.rf(source+i*16,3) for i in range(56)],'texels':im.rbits(dest,64)})

decode=[]
packed=im.alloc(168); coefficients=im.alloc(108); decoded=im.alloc(56*16)
im.call(0x7612a0)
# Runtime SIMD KeepXYZ mask, initialized by the client before this leaf routine.
im.write(0x02a0fe20,struct.pack('<4I',0xffffffff,0xffffffff,0xffffffff,0))
for coeff in (False,True):
    for sample in range(60):
        blob=bytes(rng.randrange(256) for _ in range(54 if coeff else 168))
        weight=struct.unpack('<f',struct.pack('<f',rng.uniform(0,1)))[0]
        im.write(packed,blob); im.write(decoded,bytes(56*16)); im.write(coefficients,bytes(108))
        bits=struct.unpack('<I',struct.pack('<f',weight))[0]
        im.uc.reg_write(UC_X86_REG_XMM2 if coeff else UC_X86_REG_XMM0,bits)
        if coeff: im.call(0x757a60,args=(decoded,),regs={'eax':coefficients,'ecx':packed})
        else: im.call(0x757b30,regs={'eax':packed,'ecx':decoded})
        decode.append({'coeff':coeff,'packed':base64.b64encode(blob).decode(),'weight':weight,
                       'colors':[im.rbits(decoded+i*16,3) for i in range(56)],'coefficients':im.rbits(coefficients,27)})
tweaks=[]
intensity_dvar=im.fake_dvar(2,1); contrast_dvar=im.fake_dvar(2,0)
im.w32(0x034557ac,intensity_dvar); im.w32(0x034558a0,contrast_dvar)
for sample in range(30):
    intensity=rng.uniform(0,2);contrast=rng.uniform(0,2)
    if sample < 3: intensity=(0,1,2)[sample];contrast=0
    im.wf(intensity_dvar+24,intensity);im.wf(contrast_dvar+24,contrast)
    values=[rng.uniform(0,32) for _ in range(168)]
    for i in range(56): im.wf(decoded+i*16,*values[i*3:i*3+3],0)
    before=[im.rf(decoded+i*16,3) for i in range(56)]
    im.call(0x7618d0,regs={'eax':decoded})
    tweaks.append({'intensity':im.rf(intensity_dvar+24)[0],'contrast':im.rf(contrast_dvar+24)[0],
                   'input':before,'output':[im.rbits(decoded+i*16,3) for i in range(56)]})
hero=[]
hero_dvar=im.fake_dvar(1,0);im.w32(hero_dvar+24,1)
tweak_dvar=im.fake_dvar(1,0)
im.w32(0x034558d0,hero_dvar);im.w32(0x03455a1c,tweak_dvar);im.w32(0x035cf280,world)
hero_light=im.alloc(56)
im.w32(world+1004,1);im.w32(world+1008,0);im.w32(world+1012,hero_light)
for sample in range(80):
    im.write(hero_light,bytes(56));im.write(hero_light,bytes((5 if sample%2 else 2,)))
    im.wf(hero_light+4,*[rng.uniform(0,10) for _ in range(3)])
    im.wf(hero_light+16,0,0,1)
    im.wf(hero_light+28,*[rng.uniform(-100,100) for _ in range(3)])
    im.wf(hero_light+40,150,0.5,0.8,1)
    im.wf(position,0,0,0);im.write(decoded,bytes(56*16))
    blob=base64.b64encode(im.read(hero_light,56)).decode()
    im.call(0x761ac0,args=(decoded,position))
    hero.append({'light':blob,'position':[0,0,0],'output':[im.rbits(decoded+i*16,3) for i in range(56)]})
# R_GetAverageLightingAtPoint (client 0075b050, cdecl (point, primaryLightFraction, outColor)): the FX lighting
# average over the same compressed rows. Globals it reads: rgp.world (035cf280; grid at world+0x1d0, sunCd at
# world+0x88), comWorld.primaryLights (02560790, 0xc4-byte ComPrimaryLight) and, on the extrapolation path only,
# r_showMissingLightGrid (03455964). Each fixture is one GfxWorld + its rows / colours / coefficients / primary
# lights in one contiguous block; the C# side maps it and supplies a ComWorld over the same primaryLights array.
average=[]
missing_dvar=im.fake_dvar(1,0); im.w32(missing_dvar+24,0); im.w32(0x03455964,missing_dvar)
out_color=im.alloc(16)
for config,(coeff,light_type) in enumerate(((False,2),(True,1),(False,1),(True,2))):
    block=im.alloc(0x4000)
    world_a=block; grid_a=world_a+464
    rows_a=block+0x400; raw_a=block+0x440; entries_a=block+0x700; colors_a=block+0xb00; coeffs_a=block+0x1300
    lights_a=block+0x1600
    im.write(grid_a,bytes(72))
    im.write(grid_a,bytes((1,)))  # sunPrimaryLightIndex: the sun
    im.write(grid_a+4,struct.pack('<3H',4094,4094,2047))
    im.write(grid_a+10,struct.pack('<3H',4096,4100,2047+6))
    im.w32(grid_a+20,config&1); im.w32(grid_a+24,1-(config&1))
    im.w32(grid_a+28,rows_a); im.w32(grid_a+32,512); im.w32(grid_a+36,raw_a)
    im.w32(grid_a+40,256); im.w32(grid_a+44,entries_a)
    im.w32(grid_a+48,9); im.w32(grid_a+52,colors_a)
    im.w32(grid_a+56,9 if coeff else 0); im.w32(grid_a+60,coeffs_a)
    for i in range(256):
        im.write(entries_a+i*4,struct.pack('<HBB',(i*5)%9,(0,1,2,255)[i%4],(i*37+11)%256))
    for row in range(3):
        row_blob=struct.pack('<4HI',4094,7,2047,6,row*10)
        row_blob+=bytes((2,3,0))+bytes((2,0))+bytes((2,2,1))+bytes((1,0))+b'\0'*8
        im.write(rows_a+row*2,struct.pack('<H',row*16)); im.write(raw_a+row*64,row_blob)
    im.write(colors_a,bytes(rng.randrange(256) for _ in range(9*168)))
    im.write(coeffs_a,bytes(rng.randrange(256) for _ in range(9*54)))
    im.wf(world_a+0x88,rng.uniform(0,2),rng.uniform(0,2),rng.uniform(0,2),rng.uniform(0.5,4))
    for index in range(4):
        light=lights_a+index*0xc4
        im.write(light,bytes(0xc4)); im.write(light,bytes((light_type,)))
        d=[rng.uniform(-1,1) for _ in range(3)]; n=sum(v*v for v in d)**.5
        im.wf(light+0x14,*[v/n for v in d])
        im.wf(light+0x20,rng.uniform(-150,150),rng.uniform(-150,200),rng.uniform(-100,250))
        im.wf(light+0x2c,rng.uniform(150,500),rng.uniform(0.2,0.6),rng.uniform(0.7,0.95))
        im.wf(light+0x50,rng.uniform(0,3),rng.uniform(0,3),rng.uniform(0,3))
    im.w32(0x035cf280,world_a); im.w32(0x02560790,lights_a)
    points=[[-40.0,-30.0,-20.0],[5.0,20.0,30.0],[500.0,500.0,500.0]]
    points+=[[rng.uniform(-64,24),rng.uniform(-64,150),rng.uniform(-64,300)] for _ in range(13)]
    samples=[]
    for pos in points:
        im.wf(position,*pos)
        fraction=rng.uniform(0,1.5)
        im.write(weights,bytes(32)); im.write(corners,bytes(32))
        primary=im.call(0x75aba0,args=(grid_a,corners,fallback),regs={'eax':position,'ecx':weights}) & 255
        im.write(out_color,bytes(16))
        fraction_bits=struct.unpack('<I',struct.pack('<f',fraction))[0]
        im.call(0x75b050,args=(position,fraction_bits,out_color))
        samples.append({'position':im.rf(position,3),'fraction':struct.unpack('<f',struct.pack('<I',fraction_bits))[0],
                        'lookupPrimary':primary,'output':im.rbits(out_color,3)})
    average.append({'base':block,'memory':base64.b64encode(im.read(block,0x4000)).decode(),
                    'primaryLights':lights_a,'primaryLightCount':4,'coeff':coeff,'lightType':light_type,'samples':samples})
out=pathlib.Path('build/t6-retail-lightgrid-oracle.json')
out.write_text(json.dumps({'lookupAddress':'0x75aba0','encodeAddress':'0x757e60','averageAddress':'0x75b050','cases':cases,'encode':encode,'decode':decode,'tweaks':tweaks,'hero':hero,'average':average}))
print('retail lightgrid: 880 lookups and 50 encoded blocks ->',out)
print('retail average lighting:',sum(len(f['samples']) for f in average),'samples; lookup primaries',
      sorted({s['lookupPrimary'] for f in average for s in f['samples']}))
