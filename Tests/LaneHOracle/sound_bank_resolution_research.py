"""Read-only actual installed SAB availability and original TOC search research.
No runtime bank registration/readiness is inferred from file enumeration.
"""
import hashlib,json,struct,sys
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parent.parent/'ViewOracle'))
from t6mp_image import T6mpImage,T6MP
root=Path('C:/Program Files (x86)/Steam/steamapps/common/Call of Duty Black Ops II')
census=json.loads(Path('build/t6-selected-sound-census.json').read_text())
selected={v['AssetId'] for v in census['Variants'] if v['AssetId']}
result={'InstallRoot':str(root),'CensusSha256':hashlib.sha256(Path('build/t6-selected-sound-census.json').read_bytes()).hexdigest(),
 'ImageSha256':hashlib.sha256(Path(T6MP).read_bytes()).hexdigest(),'RuntimeRegistrationCaptured':False,
 'Files':[],'Payloads':[],'OriginalTocSearch':[]}
for path in sorted((root/'sound').iterdir()):
 if path.suffix not in ('.sabs','.sabl'):continue
 with path.open('rb') as f:
  h=f.read(2048);size=path.stat().st_size
  magic,version,entrysize,checksumsize,dependencywidth,count,dependencies=struct.unpack_from('<7I',h)
  total,tocoffset,checksumoffset=struct.unpack_from('<3Q',h,32)
  assert (magic,version,entrysize,checksumsize,dependencywidth)==(0x23585532,14,20,16,64)
  assert total==size and tocoffset+count*20<=size and checksumoffset+count*16<=size
  f.seek(tocoffset);toc=f.read(count*20);f.seek(checksumoffset);checks=f.read(count*16)
  names=[h[72+i*64:72+(i+1)*64].split(b'\0')[0].decode('latin1') for i in range(dependencies)]
  result['Files'].append(dict(Name=path.name,Entries=count,Bytes=size,HeaderSha256=hashlib.sha256(h).hexdigest(),
   LinkChecksum=h[56:72].hex(),Dependencies=names))
  for i in range(count):
   asset,bytesize,offset,frames,rateindex,channels,loop,fmt=struct.unpack_from('<IIIIBBBB',toc,i*20)
   if asset not in selected:continue
   assert offset>=2048 and offset+bytesize<=size
   f.seek(offset);payload=f.read(bytesize);md5=hashlib.md5(payload).digest();assert md5==checks[i*16:(i+1)*16]
   rate=[8000,12000,16000,24000,32000,44100,48000,96000,192000][rateindex]
   bitdepth=16 if fmt==0 else None
   if fmt==0:assert frames*channels*2==bytesize
   elif fmt==8:
    assert payload[:8]==b'fLaC\x00\x00\x00\x22' or payload[:8]==b'fLaC\x80\x00\x00\x22'
    packed=int.from_bytes(payload[18:26],'big');bitdepth=((packed>>36)&31)+1
    assert packed>>44==rate and ((packed>>41)&7)+1==channels and packed&0xfffffffff==frames
   result['Payloads'].append(dict(File=path.name,Id=asset,Offset=offset,Bytes=bytesize,Frames=frames,Rate=rate,
     Channels=channels,Looping=loop,Format=fmt,Bits=bitdepth,EncodedMd5=md5.hex(),Sha256=hashlib.sha256(payload).hexdigest()))
t=T6mpImage();entries=t.alloc(100);out=t.alloc(4)
for i,asset in enumerate([1,5,20,0x80000000,0xfffffffe]):t.w32(entries+i*20,asset)
for count,asset in [(0,1),(5,1),(5,5),(5,20),(5,0x80000000),(5,0xfffffffe),(5,0),(5,6),(5,0xffffffff)]:
 t.w32(out,0x12345678);accepted=bool(t.call(0x528330,[asset,entries,count,out])&255)
 result['OriginalTocSearch'].append(dict(Ids=[1,5,20,0x80000000,0xfffffffe][:count],Query=asset,
  Accepted=accepted,Index=(t.r32(out)-entries)//20 if accepted else None,UnchangedOutput=not accepted and t.r32(out)==0x12345678))
found={x['Id'] for x in result['Payloads']};result['MissingInstalledIds']=sorted(selected-found)
result['SelectedDistinctIds']=len(selected)
outpath=Path(__file__).resolve().parent/'Data'/'sound_bank_resolution_research.json'
outpath.write_text(json.dumps(result,indent=2)+'\n')
print('SAB installed candidates',len(result['Files']),'selected IDs',len(selected),'available',len(found),
 'missing',len(selected-found),'checksum-authenticated payloads',len(result['Payloads']),
 'original unhooked TOC transactions',len(result['OriginalTocSearch']))
