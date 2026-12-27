"""Complete unchanged t6mp BG_PlayerStateToEntityState, snap0/handler0.
No hooks or patched bytes. Owned WeaponVariantDef/WeaponDef and TLS image inputs.
"""
import sys, os, json, struct, hashlib, re
sys.path.insert(0, os.path.dirname(__file__))
from t6mp_image import T6mpImage, T6MP, TEB
from pathlib import Path
layout=Path(__file__).parents[2]/'Source/BlackOps2CSharp/Server/GameLayout.g.cs'
text=layout.read_text()
def offsets(name):
 body=text.split('internal static class '+name+'\n')[1].split('    }')[0]
 return {k:int(v,0) for k,v in re.findall(r'const int (\w+) = (0x[0-9a-fA-F]+|[0-9]+);',body)}
psl=offsets('playerState_s'); esl=offsets('entityState_s')
t=T6mpImage(); ps=t.alloc(psl['Size']); ent=t.alloc(esl['Size']); variant=t.alloc(64); weapon=t.alloc(0x600)
t.w32(variant+8,weapon);t.w32(0x326dd88,variant)
tls=t.alloc(0x1b00);tlsarray=t.alloc(16);t.w32(TEB+0x2c,tlsarray);t.w32(tlsarray,tls);t.w32(0x343aa74,0)
cases=[]
for n in range(72):
 image=bytearray(psl['Size'])
 def w(key,v):struct.pack_into('<I',image,psl[key],v&0xffffffff)
 def f(key,v):struct.pack_into('<f',image,psl[key],v)
 w('clientNum',n%18);w('pm_type',[0,10,5][n%3]);w('pm_flags',0x10 if n&1 else 0)
 w('otherFlags',2 if n&2 else 0);w('eFlags',0x4000 if n&4 else 0);w('eFlags2',n*13);w('entityStateClientFields',0x76543210+n)
 w('groundEntityNum',1023);w('loopSoundId',n+50);w('loopSoundFade',n+9)
 w('viewHeightTarget',11 if n&8 else 22);w('waterlevel',n%3);f('fTorsoPitch',35+n);f('fWaistPitch',-47-n);f('proneDirection',-350+n)
 for key,value in [('origin',1.25),('viewangles',-20.0)]:
  for k in range(3):struct.pack_into('<f',image,psl[key]+k*4,value+k+n)
 if n>=24:
  w('eFlags',[0,0x100,0x200,0x300,0x4000,0xc0000][n%6])
  struct.pack_into('<I',image,psl['vehicleState'],1023 if n%2 else 21)
  struct.pack_into('<h',image,psl['movementDir'],[-32768,-1,0,32767][n%4])
  struct.pack_into('<h',image,psl['legsAnim'],-123);struct.pack_into('<h',image,psl['torsoAnim'],321)
  struct.pack_into('<h',image,psl['viewlocked_entNum'],300+n)
  w('vehicleAnimBoneIndex',n+270);w('vehiclePos',n+256);w('vehicleType',n+255)
  w('commandTime',1000);w('viewHeightLerpTime',800+n);w('viewHeightLerpTarget',[11,40,22][n%3]);w('viewHeightLerpDown',n%2)
  f('fTorsoPitch',[-720,-180,180,720][n%4]);f('fWaistPitch',-181.125+n);f('proneDirection',-720.125+n*15)
 if n>=48:
  for prefix,seq,old in [('predictable',4,0),('unpredictable',3,250)]:
   struct.pack_into('<h',image,psl[prefix+'EventSequence'],seq)
   struct.pack_into('<h',image,psl[prefix+'EventSequenceOld'],old)
   for k,event in enumerate([0,23,234,100+n]):
    struct.pack_into('<I',image,psl[prefix+'Events']+k*4,event)
    struct.pack_into('<I',image,psl[prefix+'EventParms']+k*4,0xdead0000+n*4+k)
 prior=bytes([0x5a])*esl['Size'];t.write(ps,image);t.write(ent,prior)
 t.call(0x4ea960,[ps,ent,0,0])
 cases.append(dict(playerState=image.hex(),previous=prior.hex(),entity=t.read(ent,esl['Size']).hex(),postPlayerState=t.read(ps,psl['Size']).hex()))
out=Path(__file__).parent/'Data/client_player_entity_projection.json';out.write_text(json.dumps(dict(imageSha256=hashlib.sha256(open(T6MP,'rb').read()).hexdigest(),entry='004ea960',hooks=[],completeBody=True,cases=cases),indent=2))
print(f'{len(cases)} complete unchanged player-state projection transactions; no hooks.')
