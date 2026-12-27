"""Unchanged client0061bae0 header/link admission and00540900 raw PCM.

Only checksum diagnostic formatting is controlled. No bank policy is patched.
Existing actual PCM/FLAC files are surveyed read-only; no game/device runs.
"""
import os,sys,struct,json,hashlib
sys.path.insert(0,os.path.join(os.path.dirname(__file__),'..','ViewOracle'))
from t6mp_image import T6mpImage
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_EIP
t=T6mpImage(); header=t.alloc(2048); expected=t.alloc(16); filename=t.alloc(32)
t.write(filename,b'controlled_bank.sabl\0');t.write(expected,bytes(range(16)))
def boundary(uc,a,n,_):
    if a in (0x61bbad,0x61bbbb): uc.reg_write(UC_X86_REG_EIP,a+5) # diagnostic only
t.uc.hook_add(UC_HOOK_CODE,boundary)
base=bytearray(2048)
struct.pack_into('<8I3Q',base,0,0x23585532,14,20,16,64,2,0,0,4096,2048,2088)
base[56:72]=bytes(range(16))
cases=[('valid',None,None,True),('badmagic',0,0,False),('incomplete',0,0xdeadbeef,False),
       ('version',4,13,False),('entrysize',8,19,False),('filesize',32,4095,False),
       ('missingTOC',40,0,False),('TOCbeyond',40,4097,False),('checksumbeyond',48,4097,False),
       ('sourceTOCatEOF',40,4096,True)]
for name,offset,value,wanted in cases:
    h=bytearray(base)
    if offset is not None:struct.pack_into('<I',h,offset,value)
    t.write(header,h);actual=bool(t.call(0x61bae0,[filename,header,4096,0,expected])&255)
    assert actual==wanted,(name,actual,wanted)
    print('actual0061bae0',name,actual,'PASS')
t.write(header,base);t.write(expected,b'x'+bytes(range(1,16)))
assert t.call(0x61bae0,[filename,header,4096,0,expected])&255==0
assert t.call(0x61bae0,[filename,header,4096,0,0])&255==1
decoder,pcm,data=[t.alloc(n) for n in (64,32,16)]
t.w32(decoder+4,pcm);t.w32(pcm,2);t.write(data,struct.pack('<8h',100,-100,200,-200,300,-300,400,-400))
t.call(0x540900,[decoder,data,16,1])
assert t.r32(pcm+8)==data and t.r32(pcm+16)==4 and t.r32(decoder+0x14)==1
print('actual00540900 raw stereo PCM submit four authored frames PASS')
install=os.environ.get('T6_GAME_DIR',r'C:/Program Files (x86)/Steam/steamapps/common/Call of Duty Black Ops II')
for name in ('mpl_raid.all.sabl','mpl_raid.all.sabs'):
    with open(os.path.join(install,'sound',name),'rb') as f:
        h=f.read(2048); count=struct.unpack_from('<I',h,20)[0];eo,co=struct.unpack_from('<2Q',h,40)
        f.seek(eo);entries=f.read(count*20);f.seek(co);checksums=f.read(count*16)
        rows=[]
        for i in range(count):
            e=struct.unpack_from('<4I4B',entries,i*20);f.seek(e[2]);payload=f.read(e[1])
            assert hashlib.md5(payload).digest()==checksums[i*16:(i+1)*16]
            row={'id':e[0],'bytes':e[1],'frames':e[3],'rateIndex':e[4],'channels':e[5],'loop':e[6],'format':e[7]}
            if e[7]==0:assert e[1]==e[3]*e[5]*2
            else:
                assert e[7]==8 and payload[:4]==b'fLaC';packed=int.from_bytes(payload[18:26],'big')
                row['flacBits']=((packed>>36)&31)+1
                assert row['flacBits']==16 and packed>>44==48000 and ((packed>>41)&7)+1==e[5] and packed&0xfffffffff==e[3]
            rows.append(row)
        print(json.dumps({'actualBank':name,'entries':rows,'diskSorted':rows==sorted(rows,key=lambda r:r['id'])}))
print('original bank policy:12 header/link cases plus PCM submit PASS; actual Raid PCM12/FLAC2 payload checksum+metadata PASS')
