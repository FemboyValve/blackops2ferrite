"""Paired original client bank-state transactions. No code patches or callee hooks.
Absent linker lanes and an exhausted native notification pool are explicit fixtures;
this does not prove file I/O, device mixing, or publication under a live queue.
"""
import hashlib,json,sys
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parent.parent/'ViewOracle'))
from t6mp_image import T6mpImage,T6MP

t=T6mpImage();bank=t.alloc(0x1300);other=t.alloc(0x1300)
out={'ImageSha256':hashlib.sha256(Path(T6MP).read_bytes()).hexdigest(),
 'Routine':'004ecac0','QueueFixture':'notification free pool exhausted (no callees replaced)', 'Cases':[], 'ReadCallbacks':[], 'ShouldInit':[], 'GlobalUpdates':[]}
cases=[('new-empty-linker',0,False,0,0),('new-other-header-owner',0,False,0,1),('stream-header-pending',1,True,0,0),
 ('stream-header-absent',1,False,0,0),('stream-toc-pending',2,True,0,0),
 ('stream-toc-absent-no-resident',2,False,0,0),('resident-header-pending',3,True,0,0),
 ('resident-header-absent',3,False,0,0),('resident-toc-pending',4,True,0,0),
 ('resident-toc-absent',4,False,0,0),('resident-wait-empty',5,False,0,0),
 ('resident-loading-incomplete',6,False,2,0),('resident-loading-complete-empty',6,False,0,0),
 ('ready-terminal',7,False,2,0),('error-terminal',8,False,2,0)]
for name,state,pending,count,shared in cases:
 t.write(bank,bytes(0x1300));t.w32(bank+0x1288,state);t.write(bank+0x1290,bytes([int(pending),0,0]))
 t.w32(bank+0x1270,count);t.w32(0x2eff248,other if shared else 0 if state==0 else bank)
 t.w32(0x2e7c378,0);t.w32(0x2e7c37c,0);t.w32(0x2eeafc0,0)
 t.call(0x4ecac0,[bank])
 out['Cases'].append(dict(Name=name,InitialState=state,Pending=pending,EntryCount=count,
  OtherSequentialOwner=bool(shared),State=t.r32(bank+0x1288),
  SequentialOwner= 'other' if t.r32(0x2eff248)==other else 'bank' if t.r32(0x2eff248)==bank else 'none',
  BankBytes=t.read(bank,0x1300).hex(),QueueCount=t.r32(0x2eeafc0)))
for status in range(9):
 t.write(bank,bytes(0x1300));t.write(bank+0x1290,bytes([1,0]))
 t.call(0x913f60,[19,status,2048,bank])
 out['ReadCallbacks'].append(dict(Status=status,Pending=t.read(bank+0x1290,1)[0],IoError=t.read(bank+0x1291,1)[0]))
dvar=t.alloc(0x60);t.write(dvar+0x10,bytes([6]));t.w32(0x2562bc0,dvar)
for dedicated,no_sound in [(0,0),(0,1),(1,0),(1,1),(2,0)]:
 t.w32(dvar+0x18,dedicated);t.write(0x2b6d914,bytes([no_sound]))
 out['ShouldInit'].append(dict(Dedicated=dedicated,NoSound=bool(no_sound),Result=bool(t.call(0x65c130)&255)))
t.write(bank,bytes(0x1300));t.write(other,bytes(0x1300));t.write(0x2eeaf18,bytes(128));t.w32(0x2eeaf18,bank);t.w32(0x2eeaf1c,other);t.w32(0x2eeaf10,2)
t.write(0x2eeafbe,bytes([0]));t.w32(0x2eeafc0,0);t.write(0x2efefc8,bytes(640));t.w32(0x2eff248,0);t.w32(0x2e7c378,0)
for i in range(8):
 result=bool(t.call(0x56c3b0)&255)
 out['GlobalUpdates'].append(dict(Update=i,Result=result,States=[t.r32(bank+0x1288),t.r32(other+0x1288)],SequentialOwner='bank' if t.r32(0x2eff248)==bank else 'other' if t.r32(0x2eff248)==other else 'none',LoadPercentBits=t.r32(0x2f02a8c)))
p=Path(__file__).resolve().parent/'Data'/'sound_bank_state_client.json';p.write_text(json.dumps(out,indent=2)+'\n')
print('original client bank state:',len(out['Cases']),'full transactions; no hooks')
