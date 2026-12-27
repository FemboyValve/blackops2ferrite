"""Complete original client async callback/pump transactions, no callees hooked.
These are state evidence, not actual file-I/O or zone lifetime acceptance.
"""
import hashlib,json,sys
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parent.parent/'ViewOracle'))
from t6mp_image import T6mpImage,T6MP
t=T6mpImage();request=t.alloc(40);bank=t.alloc(0x1300);entries=t.alloc(40)
d={'ImageSha256':hashlib.sha256(Path(T6MP).read_bytes()).hexdigest(),'Callbacks':[],'Completions':[]}
for status in range(9):
 t.write(request,bytes(40));t.w32(request+20,2)
 t.call(0x913c70,[17,status,64,request])
 d['Callbacks'].append(dict(Status=status,RequestState=t.r32(request+20)))
for name,active_state,alias_id,entry_ids,memory_offset in [
 ('completed-match',1,123,[123,456],128),('completed-no-match',1,789,[123,456],128),
 ('pending',2,123,[123,456],128),('unused',0,123,[123,456],128)]:
 t.write(bank,bytes(0x1300));t.write(entries,bytes(40))
 t.w32(bank+0x1270,len(entry_ids));t.w32(bank+0x1274,entries)
 for i,asset in enumerate(entry_ids):t.w32(entries+i*20,asset);t.w32(entries+i*20+8,0xffffffff)
 t.write(0x2efefc8,bytes(16*40));t.write(0x2eeafc8,bytes(40))
 t.w32(0x2eeafc0,1);t.w32(0x2eeafc4,88);t.w32(0x2eeafc8+36,77)
 t.w32(0x2efefc8+16,memory_offset);t.w32(0x2efefc8+20,active_state)
 t.w32(0x2efefc8+24,alias_id);t.w32(0x2efefc8+28,bank);t.w32(0x2efefc8+36,77)
 t.call(0x69f960)
 d['Completions'].append(dict(Name=name,InitialState=active_state,AssetId=alias_id,EntryIds=entry_ids,MemoryOffset=memory_offset,
  EntryOffsets=[t.r32(entries+i*20+8) for i in range(len(entry_ids))],LoadedCount=t.r32(bank+0x126c),
  ActiveState=t.r32(0x2efefc8+20),QueueCount=t.r32(0x2eeafc0),LoadId=t.r32(0x2eeafc4),
  ActiveBytes=t.read(0x2efefc8,40).hex()))
p=Path(__file__).resolve().parent/'Data'/'sound_bank_transition_client.json';p.write_text(json.dumps(d,indent=2)+'\n')
print('original sound bank transitions',len(d['Callbacks'])+len(d['Completions']),'complete transactions, no callees replaced')
