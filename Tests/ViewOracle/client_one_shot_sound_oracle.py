"""Actual SND_Playback005e57b0 disabled-driver return; no hooks/patches."""
import hashlib
import json
import os
from t6mp_image import T6mpImage, T6MP


def run():
    image = T6mpImage()
    image.w32(0x2e3d884, 0)
    rows = []
    for alias in (0, 1, 0x12345678, 0xffffffff):
        for fade in (0, 1, 32000, 0xffff8000):
            result = image.call(0x5e57b0, (alias, fade, 0x3f800000, 0x80ffe, 0xdead0000, 0, 0, 0))
            assert result == 0xffffffff
            rows.append(dict(alias=alias, fade=fade, result=result))
    target = os.path.join(os.path.dirname(__file__), 'Data', 'client_one_shot_sound.json')
    with open(target, 'w') as out:
        json.dump(dict(imageSha256=hashlib.sha256(open(T6MP, 'rb').read()).hexdigest(),
                       hooks=[], patches=[], cases=rows), out, indent=2)
    print('16 unchanged disabled source playback transactions PASS; no hooks/patches')


if __name__ == '__main__':
    run()
