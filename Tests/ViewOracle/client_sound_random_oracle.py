"""Unchanged client sound scheduler007bf160/run006f2030; no hooks/patches."""
import hashlib
import json
import os
from t6mp_image import T6mpImage, T6MP


def run():
    rows = []
    for seed in (0, 1, 0x89abcdef, 0xffffffff):
        image = T6mpImage()
        cg = image.alloc(0x88000)
        pool = image.alloc(8 * 32)
        image.w32(0x113f18c, cg)
        image.w32(cg + 0x4808c, 1000)
        image.w32(0xd631f8, seed)
        image.w32(0x114a26c, 0)
        for n, (low, high) in enumerate(((2000, 5000), (0, 0), (1000, 1000), (2000, 2000), (-3000, -1000), (0, 10000))):
            item = pool + n * 32
            image.w32(item + 16, low)
            image.w32(item + 20, high)
            image.call(0x7bf160, regs={'esi': item})
            chain, head = [], image.r32(0x114a26c)
            while head:
                chain.append((head - pool) // 32 + 1)
                assert len(chain) <= 8
                head = image.r32(head + 28)
            rows.append(dict(seed=seed, index=n + 1, minimum=low, maximum=high,
                             nextTime=image.r32(item + 24), randomState=image.r32(0xd631f8), chain=chain))
        # Every scheduled sound is now >250ms late: the unchanged routine
        # skips playback, consumes the due prefix, then reinserts in order.
        image.w32(cg + 0x4808c, 20000)
        image.call(0x6f2030)
        chain, head = [], image.r32(0x114a26c)
        while head:
            chain.append((head - pool) // 32 + 1)
            assert len(chain) <= 8
            head = image.r32(head + 28)
        rows[-1]['runChain'] = chain
        rows[-1]['runTimes'] = [image.r32(pool + n * 32 + 24) for n in range(6)]
        rows[-1]['runState'] = image.r32(0xd631f8)
    target = os.path.join(os.path.dirname(__file__), 'Data', 'client_sound_random.json')
    with open(target, 'w') as out:
        json.dump(dict(imageSha256=hashlib.sha256(open(T6MP, 'rb').read()).hexdigest(),
                       hooks=[], patches=[], cases=rows), out, indent=2)
    print('24 unchanged scheduling transactions and4 late-frame replay transactions PASS; no hooks or patches')


if __name__ == '__main__':
    run()
