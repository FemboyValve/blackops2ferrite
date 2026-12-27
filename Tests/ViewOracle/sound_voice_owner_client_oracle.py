"""Original client SD pool transactions. Source/decoder I/O are declared boundaries.

No main-function patches. Windows InterlockedCompareExchange import is an x86
LOCK CMPXCHG stdcall adapter; the parameter free/pop bodies execute unchanged.
Pointer words normalize to one-based pool identities, never to managed addresses.
"""
import argparse, base64, hashlib, json, struct, zlib
from pathlib import Path
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_EAX, UC_X86_REG_ESP, UC_X86_REG_EIP
from t6mp_image import T6mpImage

VP, PP, RING = 0xde6100, 0xdd9900, 0xdefd00
PENDING, CURRENT, YEARN, HEAD = 0xdef900, 0xdefb00, 0xdef700, 0xdd98a0
PUSE, VUSE = 0x1016a2c, 0x1016a30

def packed(b): return base64.b64encode(zlib.compress(b, 9)).decode('ascii')
def index(p): return 0 if not p else (p - PP)//256 + 1
def snapshot(im, decoder):
    voices = bytearray(im.read(VP,38400)); params=bytearray(im.read(PP,51200))
    for i in range(100):
        p=struct.unpack_from('<I',voices,i*384+80)[0]
        struct.pack_into('<I',voices,i*384+80,0 if not p else (p-RING)//16384+1)
        p=struct.unpack_from('<I',voices,i*384+76)[0]
        struct.pack_into('<I',voices,i*384+76,int(p != 0))
    for i in range(200):
        p=struct.unpack_from('<I',params,i*256+4)[0]
        struct.pack_into('<I',params,i*256+4,index(p))
    def ptrs(a): return struct.pack('<100I',*(index(im.r32(a+i*4)) for i in range(100)))
    return dict(voices=packed(voices),params=packed(params),pending=packed(ptrs(PENDING)),
        current=packed(ptrs(CURRENT)),yearns=packed(im.read(YEARN,400)),
        rings=packed(im.read(RING,1638400)),head=index(im.r32(HEAD)),
        paramInUse=im.r32(PUSE),voiceInUse=im.r32(VUSE),decoder=packed(im.read(decoder,36)))

def case(mode):
    im=T6mpImage(); log=[]; decoder=im.alloc(36)
    # Authenticated OS atomic import only; preserves original callers and free body.
    atomic=im.alloc(32); im.write(atomic,bytes.fromhex('8b4c24048b5424088b44240cf00fb111c20c00'))
    im.w32(0xb7011c,atomic)
    im.write(VP,b'\x5a'*38400);im.write(PP,b'\x3c'*51200);im.write(RING,b'\xa5'*1638400)
    im.write(PENDING,bytes(400));im.write(CURRENT,bytes(400));im.write(YEARN,bytes(400))
    im.w32(PUSE,0);im.w32(VUSE,0)
    im.call(0x467350,limit=20_000_000)
    if mode=='init':
        # Capture full before image separately so the actual initializer is tested.
        im.write(VP,b'\x5a'*38400);im.write(PP,b'\x3c'*51200);im.write(RING,b'\xa5'*1638400)
        # Avoid normalizing poisoned pointer fields as pointers.
        for i in range(100):im.w32(VP+i*384+80,RING+i*16384);im.w32(VP+i*384+76,0)
        for i in range(200):im.w32(PP+i*256+4,0)
    elif mode.startswith('allocate'):
        if mode=='allocate-last':
            for i in range(99):im.w32(VP+i*384,2)
            im.w32(VUSE,99)
    else:
        im.w32(VP,2);im.w32(VUSE,1)
        for i in range(3):im.call(0x5e3460)
        im.w32(CURRENT,PP);im.w32(PENDING,PP+256)
        # Third parameter is an owned worker parameter until SetParam publishes it.
        if mode.startswith('active'):
            im.w32(VP+76,decoder);im.w32(decoder+24,int(mode=='active-decoder-error'))
            im.w32(VP+60,int(mode!='active-unprimed'));im.w32(VP+88,64 if mode=='active-pump-tail' else 0)
        elif mode.startswith('freed'):
            im.w32(VP,3 if mode=='freed-state' else 2)
            im.w32(YEARN,int(mode!='freed-state'))
            if mode=='freed-decoder':im.w32(VP+76,decoder)
            if mode=='freed-empty':im.w32(PENDING,0)
    def finish(uc, result=0):
        sp=uc.reg_read(UC_X86_REG_ESP);ret=im.r32(sp)
        uc.reg_write(UC_X86_REG_EAX,result);uc.reg_write(UC_X86_REG_ESP,sp+4);uc.reg_write(UC_X86_REG_EIP,ret)
    def boundary(uc,address,size,user):
        sp=uc.reg_read(UC_X86_REG_ESP)
        if address==0x6b1050:log.append('preload');finish(uc)
        elif address==0x615b10:log.append('update:0');finish(uc)
        elif address==0x47f6c0:log.append('error:0');finish(uc,int(mode=='active-source-error'))
        elif address==0x4e0050:log.append('pump:0');finish(uc,int(mode in ('active-pump-done','active-pump-tail')))
        elif address==0x66d080:log.append('free-decoder:0');finish(uc)
    # Explicit external source/decoder boundaries. No claims about decoder internals.
    im.uc.hook_add(UC_HOOK_CODE,boundary)
    before=snapshot(im,decoder)
    if mode=='init':im.call(0x467350,limit=20_000_000);result=0
    elif mode.startswith('allocate'):result=(im.call(0x659600)-VP)//384+1
    elif mode=='param-allocate':result=index(im.call(0x5e3460))
    elif mode=='set':im.call(0x62b1b0,[VP,PP+512]);result=0
    elif mode=='update':im.call(0x9147d0,regs={'eax':VP});result=0
    elif mode=='started':result=im.call(0x4fb860,[VP])&255
    elif mode.startswith('active'):im.call(0x914840);result=0
    elif mode.startswith('freed'):im.call(0x5c5500);result=0
    else:raise ValueError(mode)
    return dict(mode=mode,before=before,after=snapshot(im,decoder),result=result,boundaries=log)

def main():
    p=argparse.ArgumentParser();p.add_argument('--output',required=True);args=p.parse_args()
    modes=['init','allocate-first','allocate-last','param-allocate','set','update','started',
        'active-unprimed','active-source-error','active-decoder-error','active-pump-live',
        'active-pump-done','active-pump-tail','freed-state','freed-yearns','freed-decoder','freed-empty']
    cases=[case(m) for m in modes];im=T6mpImage()
    Path(args.output).write_text(json.dumps(dict(imageSha256=hashlib.sha256(im.img).hexdigest(),
        source='original complete SD owner routines, OS atomic adapter; declared source/decoder I/O boundaries',
        encoding='base64(zlib(full pool images)); pointer words one-based pool identities',cases=cases),indent=2)+'\n')
    print(f'{len(cases)} original complete SD owner transactions, explicit external I/O boundaries')
if __name__=='__main__':main()
