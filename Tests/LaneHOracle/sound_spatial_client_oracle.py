"""Complete original t6mp sound kernels; no instruction/callee interception.

Exports original transaction inputs and result bits for managed differential
checks. The actual immutable client speaker table is captured as input data.
This is isolated emulation, not a running game or an audible acceptance claim.
"""
import argparse, hashlib, json, struct, sys
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parent.parent/'ViewOracle'))
from t6mp_image import T6mpImage
from unicorn.x86_const import UC_X86_REG_XMM0

def bits(value):return struct.unpack('<I',struct.pack('<f',value))[0]
def bfloat(value):return struct.unpack('<f',struct.pack('<I',value))[0]
t=T6mpImage()
data={'ImageSha256':hashlib.sha256(Path(__import__('t6mp_image').T6MP).read_bytes()).hexdigest(),
      'Functions':{'Curve':'005c0a30','Distance':'00553fd0','Priority':'00603b20',
                   'Lowest':'00912f70','FindVoice':'0040a0b0','AuthoredPan':'004b9620',
                   'SpatialPan':'005b3140','StereoFixup':'006a76b0','Fader':'0048e470'},
      'Curves':[],'Distances':[],'Priorities':[],'Lowest':[],'FindVoice':[],
      'Authored':[],'Configs':[],'Spatial':[],'Fixup':[],'Faders':[],'ListenerPriority':[]}
curve=t.alloc(100);near=t.alloc(100);far=t.alloc(100);alias=t.alloc(96);pan=t.alloc(60);output=t.alloc(72)
points=[[i/7,1-i/7] for i in range(8)]
nearpoints=[[i/7,.25+i/14] for i in range(8)]
def putcurve(address,knots):
    t.write(address,bytes(100))
    for i,p in enumerate(knots):t.wf(address+36+i*8,*p)
for x in [-1,0,.1,1/7,.37,.75,1,2]:
    putcurve(curve,points);t.call(0x5c0a30,[curve,bits(x)])
    data['Curves'].append({'Points':points,'X':x,'Output':bits(t.st0())})
# Client diagnostics are compiled away; the full malformed-knot search returns0.
bad=[[0,1]]+[[.1,0] for _ in range(6)]+[[1,0]]
putcurve(curve,bad);t.call(0x5c0a30,[curve,bits(.5)])
data['Curves'].append({'Points':bad,'X':.5,'Output':bits(t.st0())})
for minimum,maximum,distance in [(10,100,-5),(10,100,0),(10,100,5),(10,100,10),(10,100,55),(10,100,100),(10,100,110),(0,100,50),(10,10,9)]:
    putcurve(near,nearpoints);putcurve(far,points)
    t.call(0x553fd0,[near,far,bits(minimum),bits(maximum),bits(distance)])
    data['Distances'].append({'Near':nearpoints,'Far':points,'Minimum':minimum,'Maximum':maximum,'Distance':distance,'Output':bits(t.st0())})
for lo,hi,lp,hp,volume in [(0,255,10,100,0),(0,255,10,100,.5),(64,192,20,80,.5),(64,192,20,80,.25),(64,192,20,80,.9),(128,128,33,44,.5),(192,64,80,20,.5)]:
    t.write(alias,bytes(96));t.write(alias+86,bytes([lo,hi]));t.write(alias+90,bytes([lp,hp]))
    t.call(0x603b20,[alias,bits(volume)])
    data['Priorities'].append({'Thresholds':[lo,hi],'Priorities':[lp,hp],'Volume':volume,'Output':bits(t.st0())})
priorityout=t.alloc(4);channelout=t.alloc(4)
for start,values in [(0,[3]*10),(10,[7]*58),(0,[20,11,11,12,14,16,19,12,11,25]),(10,[float('nan')]+[9]*56+[8])]:
    for i,v in enumerate(values):t.wf(0x2e3dc64+(i+start)*0x1c0,v)
    t.call(0x912f70,[len(values)],regs={'ecx':priorityout,'edi':channelout,'esi':start})
    data['Lowest'].append({'Start':start,'Priorities':[bits(v) for v in values],
                           'Output':t.r32(priorityout),'Channel':t.r32(channelout)})
startinfo=t.alloc(0x54)
for flags,occupied,priority in [(0,[],10),(0,[0,1],10),(0x8000,[],10),(0x8000,[10,11],10),(0,list(range(10)),5),(0x8000,list(range(10,68)),5)]:
    t.write(alias,bytes(96));t.w32(alias+24,flags);t.write(alias+90,bytes([priority,priority]))
    t.write(startinfo,bytes(0x54));t.w32(startinfo,alias)
    for i in range(68):t.w32(0x2e45280+i*4,int(i in occupied));t.wf(0x2e3dc64+i*0x1c0,10)
    result=t.call(0x40a0b0,[startinfo])
    data['FindVoice'].append({'Flags':flags,'Occupied':occupied,'Priority':priority,'Output':result})
for channels,front,back,left,right in [(1,1,0,.7,.3),(1,1,1,.8,.4),(1,-1,0,.8,.4),(2,1,0,1,.5),(2,1,1,.8,.4)]:
    t.write(pan,bytes(60));t.wf(pan+36,front,back,0,0,left,right)
    t.call(0x4b9620,[channels,2,pan,bits(0),output])
    data['Authored'].append({'Channels':channels,'Front':front,'Back':back,'Left':left,'Right':right,'Output':t.rbits(output+8,channels*2)})
position=t.alloc(12);forward=t.alloc(12);listener=t.alloc(12)
for index in range(4):
    address=0x1020278+index*84;count=t.r32(address+8);number=t.r32(address+16)
    conf={'Format':t.r32(address+4),'Count':count,'Speakers':[
        {'Flag':t.r32(address+20+i*8),'Angle':t.rf(address+24+i*8)[0]} for i in range(number)]}
    data['Configs'].append(conf)
    for name,pos,fwd,center,lfe,omni in [('colocated',[0,0,20],[1,0,0],0,0,0),('forward',[100,0,0],[1,0,0],0,0,0),
            ('left',[0,100,0],[1,0,0],0,0,0),('right',[0,-100,0],[1,0,0],0,0,0),
            ('rear',[-100,0,0],[1,0,0],.1,.2,0),('near',[1,2,10],[1,0,0],.1,.2,.25),
            ('omni',[30,70,0],[.6,.8,0],.2,0,.8)]:
        t.wf(position,*pos);t.wf(forward,*fwd);t.wf(listener,0,0,0);t.write(output,bytes(72))
        t.call(0x5b3140,[address,position,forward,listener,bits(center),bits(lfe),bits(omni),output])
        data['Spatial'].append({'Name':name,'Config':index,'Position':pos,'Forward':fwd,'Listener':[0,0,0],
                               'Center':center,'Lfe':lfe,'Omni':omni,'Output':t.rbits(output+8,count)})
for count in [2,6,8]:
    t.write(output,bytes(72));t.w32(output+4,count);t.wf(output+8,*[float(i+1) for i in range(count*2)])
    t.call(0x6a76b0,[output])
    data['Fixup'].append({'Count':count,'Output':t.rbits(output+8,count*2)})
fader=t.alloc(12)
for value,goal,rate,dt in [(0,1,2,.1),(1,0,2,.1),(.8,1,2,.5),(.3,.8,0,.1),(.3,.8,-1,.1)]:
    t.wf(fader,value,goal,rate);t.call(0x48e470,[fader,bits(dt)])
    data['Faders'].append({'Value':value,'Goal':goal,'Rate':rate,'Seconds':dt,'Output':t.r32(fader)})
distanceout=t.alloc(4)
for name,positions,active,count,at,flags,flat in [
 ('near',[[0,0,0]]*4,[True,False,False,False],1,[10,0,0],2,False),
 ('far',[[0,0,0]]*4,[True,False,False,False],1,[300,0,0],2,False),
 ('flat',[[0,0,0]]*4,[True,False,False,False],1,[10,0,0],2,True),
 ('nearest',[[30,0,0],[10,0,0],[20,0,0],[40,0,0]],[True]*4,4,[0,0,0],2,False),
 ('equal',[[10,0,0],[-10,0,0],[30,0,0],[50,0,0]],[True]*4,4,[0,0,0],2,False),
 ('inactive',[[0,0,0],[30,0,0],[20,0,0],[10,0,0]],[False,True,True,True],3,[0,0,0],2,False),
 ('nonspatial',[[0,0,0]]*4,[True,False,False,False],1,[10,0,0],0,False),
 ('single-listener-quirk',[[30,0,0],[10,0,0],[20,0,0],[40,0,0]],[False,True,False,False],1,[0,0,0],2,False)]:
    t.write(alias,bytes(96));t.w32(alias+24,flags);t.w32(alias+28,(1<<2)|(2<<8))
    t.write(alias+68,struct.pack('<HHH',10,100,100));t.wf(position,*at);t.w32(0x2e3d8d4,count)
    for i,pos in enumerate(positions):
        t.wf(0x2e3da00+i*60,*pos);t.write(0x2e3da34+i*60,bytes([active[i]]))
    for i in range(64):t.w32(0x2e3d8d8+i*4,int(flat and i==1))
    nearest=t.call(0x669060,[position,distanceout]);distancebits=t.r32(distanceout)
    t.call(0x912e70,regs={'esi':alias,'edx':position})
    outputbits=t.uc.reg_read(UC_X86_REG_XMM0)&0xffffffff
    data['ListenerPriority'].append(dict(Name=name,Positions=positions,Active=active,Count=count,Origin=at,
        Flags=flags,Flat=flat,Nearest=nearest,Distance=distancebits,Volume=outputbits))
data['Functions']['Nearest']='00669060';data['Functions']['PriorityVolume']='00912e70'
# Full original limit guard transactions include the complete GetPlayingInfo
# callee. Cases requiring a source stop are tested by the managed lifetime owner
# separately; no native cleanup call is replaced by a hook.
data['LimitGuards']=[]
for name,kind,maximum,entity_only,current_frame,incoming,occupied in [
 ('unlimited',0,0,False,2,10,True),('below-capacity',2,2,False,2,10,True),
 ('reject-policy',2,1,False,2,10,True),('priority-denied',3,1,False,2,13,True),
 ('duplicate-frame',1,2,True,1,10,True),('other-entity',2,1,True,2,10,False),
 ('oldest-empty',1,0,False,2,10,False)]:
    for i in range(68):t.w32(0x2e45280+i*4,0)
    if occupied:
        t.w32(0x2e45280,123);t.w32(0x2e3db94,7);t.w32(0x2e3dba4,100)
        t.w32(0x2e3dba8,1);t.wf(0x2e3dc64,10)
    t.w32(0x2e3d8a0,current_frame)
    result=t.call(0x913ae0,[123,maximum,7,int(entity_only),bits(incoming)],regs={'esi':kind})&255
    data['LimitGuards'].append(dict(Name=name,Type=kind,Maximum=maximum,EntityOnly=entity_only,
        CurrentFrame=current_frame,Incoming=incoming,Occupied=occupied,Accepted=bool(result)))
data['Functions']['Limit']='00913ae0';data['Functions']['GetPlayingInfo']='009132d0'

path=Path(__file__).resolve().parent/'Data'/'sound_spatial_client.json'
path.write_text(json.dumps(data,indent=2)+'\n')
print('original source audio:',sum(len(data[k]) for k in ['Curves','Distances','Priorities','Lowest','FindVoice','Authored','Spatial','Fixup','Faders'])+2*len(data['ListenerPriority'])+len(data['LimitGuards']),'transactions; complete callees unmodified; exported',path)
