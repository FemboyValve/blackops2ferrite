"""Execute unchanged client mode4 immediate loads and empty-name returns.

No hooks, patches, file-loader substitution or renderer replacements. The named
cases use the authentic preloaded owner; file parsing/render publication remain
separate gates.
"""
import hashlib,json,os,random
from t6mp_image import T6mpImage,T6MP

def run():
    image=T6mpImage();cg=image.alloc(0x82000);image.w32(0x113f18c,cg)
    name=image.alloc(64);image.write(name,b"thermal\0")
    image.write(cg+0x7d9f8,b"THERMAL\0")
    empty=image.alloc(1);rows=[];rng=random.Random(7550)
    for index in range(64):
        original=bytes(rng.randrange(256) for _ in range(480))
        previous=bytes(rng.randrange(256) for _ in range(480))
        image.write(cg+0x7caf8,original);image.write(cg+0x7f9f8+4*480,previous)
        image.w32(cg+0x80904+4*16,6)
        image.call(0x592180,(0,4,6,name,0))
        actual=image.read(cg+0x7f9f8+4*480,480)
        assert actual==original and image.r32(cg+0x80904+4*16)==1
        image.call(0x592180,(0,4,6,empty,0))
        assert image.read(cg+0x7f9f8+4*480,480)==original
        assert image.r32(cg+0x80904+4*16)==1
        rows.append(dict(index=index,original=original.hex(),style=1,emptyPreserved=True))
    target=os.path.join(os.path.dirname(__file__),'Data','client_vision_owner.json')
    with open(target,'w') as out:json.dump(dict(imageSha256=hashlib.sha256(open(T6MP,'rb').read()).hexdigest(),hooks=[],patches=[],cases=rows),out,indent=2)
    print('128 unchanged client vision immediate-load and empty-name transactions PASS; no hooks or patches')
if __name__=='__main__':run()
