"""Complete original client master-pool allocation/publication/handoff.

Only the Windows InterlockedCompareExchange import is adapted with its actual
LOCK CMPXCHG stdcall implementation. No recovered function is replaced.
Initialization executes complete SD_MixInit; evidence intentionally captures the
master-owner slice, not the separately owned bus/reverb/master DSP resets.
"""
import argparse, base64, hashlib, json, struct, zlib
from pathlib import Path
from t6mp_image import T6mpImage

POOL, PENDING, ACTIVE, USE, ALLOC = 0x1007080, 0x1007000, 0x1007004, 0x1016a34, 0x1016a38
def packed(b): return base64.b64encode(zlib.compress(b, 9)).decode('ascii')
def identity(p): return 0 if not p else (p - POOL)//512+1
def snapshot(im):
    return dict(pool=packed(im.read(POOL, 2048)),pending=identity(im.r32(PENDING)),
        active=identity(im.r32(ACTIVE)),inUse=im.r32(USE),allocated=im.r32(ALLOC))
def run(mode):
    im=T6mpImage()
    atomic=im.alloc(32); im.write(atomic,bytes.fromhex('8b4c24048b5424088b44240cf00fb111c20c00')); im.w32(0xb7011c,atomic)
    im.write(POOL,bytes((i*17+39)%256 for i in range(2048)))
    for i in range(4):im.w32(POOL+i*512+112,0)
    im.w32(PENDING,0);im.w32(ACTIVE,0);im.w32(USE,0);im.w32(ALLOC,0)
    target=0
    if mode.startswith('allocate-'):
        masks={'first':0,'second':1,'third':3,'fourth':7,'hole':13,'exhausted':15}
        mask=masks[mode[9:]]
        for i in range(4):im.w32(POOL+i*512+112,int(bool(mask & (1<<i))))
        im.w32(USE,mask.bit_count());im.w32(ALLOC,11)
    elif mode=='init':
        im.w32(PENDING,POOL+512);im.w32(ACTIVE,POOL);im.w32(USE,4);im.w32(ALLOC,99)
    elif mode.startswith('set-'):
        if mode!='set-null':
            target=POOL+1024;im.w32(target+112,1);im.w32(USE,1)
            if mode in ('set-replace','set-with-active'):
                im.w32(PENDING,POOL+512);im.w32(POOL+512+112,1);im.w32(USE,2)
            if mode=='set-with-active':
                im.w32(ACTIVE,POOL);im.w32(POOL+112,1);im.w32(USE,3)
    elif mode.startswith('update-'):
        if mode!='update-empty':
            im.w32(PENDING,POOL+512);im.w32(POOL+512+112,1);im.w32(USE,1)
        if mode in ('update-replace','update-no-pending-active'):
            im.w32(ACTIVE,POOL);im.w32(POOL+112,1);im.w32(USE,2 if mode=='update-replace' else 1)
            if mode=='update-no-pending-active':im.w32(PENDING,0);im.w32(POOL+512+112,0)
    before=snapshot(im);result=0
    if mode.startswith('allocate-'):result=identity(im.call(0x58e2d0))
    elif mode.startswith('set-'):im.call(0x663cd0,[target])
    elif mode.startswith('update-'):im.call(0x54e870)
    else:im.call(0x415b60,limit=20_000_000)
    return dict(mode=mode,before=before,after=snapshot(im),result=result,target=identity(target))
def main():
    p=argparse.ArgumentParser();p.add_argument('--output',required=True);a=p.parse_args()
    modes=['init']+['allocate-'+x for x in ('first','second','third','fourth','hole','exhausted')]+[
        'set-null','set-first','set-replace','set-with-active','update-empty','update-first','update-replace','update-no-pending-active']
    cases=[run(x) for x in modes];im=T6mpImage()
    Path(a.output).write_text(json.dumps(dict(imageSha256=hashlib.sha256(im.img).hexdigest(),
        source='whole original client functions; Windows atomic import adapter only',
        encoding='base64(zlib(full 2048-byte pool)); pointer words normalized to one-based identities',cases=cases),indent=2)+'\n')
    print(f'{len(cases)} complete original master-owner transactions')
if __name__=='__main__':main()
