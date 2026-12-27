"""Unchanged paired t6mp SV_CalcPings004b50d0, complete retained state.

No game code or callee is replaced. Connection-log-only address type 4 is
excluded from these transactions; loopback0 and ordinary remote3 exercise the
same reducer without that separate telemetry owner.
"""
import json, os, struct, sys
sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage
t=T6mpImage(); clients=t.alloc(2*0x4e180); count=16
t.w32(0x291c0c0,clients);t.w32(0x291ba04,count)
cases=[]
inputs=[
 ('inactive-retains',0,4,True,3,[(10,20)]),
 ('no-entity-retains',0,5,False,3,[(10,20)]),
 ('local-no-samples',0,5,True,0,[]),
 ('remote-no-samples',0,5,True,3,[]),
 ('ordinary-average',0,5,True,3,[(100,141),(200,285),(300,359)]),
 ('upper-cap',0,5,True,3,[(100,1500),(200,1800)]),
 ('negative-not-clamped',0,5,True,3,[(500,100),(100,150)]),
 ('zero-acked-not-sample',0,5,True,3,[(100,0),(200,-1),(300,340)]),
 ('unacked-first-frame-quirk',0,5,True,3,[(100,150),(0,-1),(0,-1)]),
 ('unacked-first-unsent-quirk',0,5,True,3,[(0,-1),(200,-1),(300,340)]),
 ('second-client-index-quirk',1,5,True,3,[(0,-1),(200,240),(0,-1)]),
 ('sum-overflow',0,5,True,3,[(1,0x70000001),(1,0x70000001)]),
]
for name,slot,state,entity,address,frames in inputs:
 t.write(clients,bytes(2*0x4e180));cl=clients+slot*0x4e180
 t.w32(0x291ba00,slot+1);t.w32(cl,state);t.w32(cl+0x558c,0x40001000 if entity else 0)
 t.w32(cl+0x30,address)
 for j,v in enumerate([71,72,73,74]):t.w32(cl+0x2f9f8+4*j,v)
 for i,(sent,acked) in enumerate(frames):
  t.w32(cl+0x801c+i*0x2a40,sent);t.w32(cl+0x8020+i*0x2a40,acked)
 before=t.read(cl,0x4e180);t.call(0x4b50d0)
 after=t.read(cl,0x4e180)
 changed=[i for i,(a,b) in enumerate(zip(before,after)) if a!=b]
 if any(not (0x2f9f8<=i<0x2fa08) for i in changed):raise AssertionError(changed)
 cases.append(dict(Name=name,Slot=slot,State=state,HasEntity=entity,AddressType=address,
   Frames=[dict(Sent=s,Acked=a) for s,a in frames],Before=[71,72,73,74],
   After=[struct.unpack('<i',after[i:i+4])[0] for i in range(0x2f9f8,0x2fa08,4)]))
result=dict(Source='004b50d0',Caller='008938a2',PacketBackupCount=count,Cases=cases)
if len(sys.argv)>1:
 with open(sys.argv[1],'w',encoding='utf-8') as f:json.dump(result,f,indent=2);f.write('\n')
print('unchanged paired client latency: '+str(len(cases))+' complete transactions')
