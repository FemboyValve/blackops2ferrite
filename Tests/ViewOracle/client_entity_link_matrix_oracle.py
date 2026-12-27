"""Unchanged client MatrixMultiply43 used by CG_LinkTransformForEntity."""
import hashlib
import json
import os
from t6mp_image import T6mpImage, T6MP


def run():
    image = T6mpImage()
    identity = [1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0]
    matrices = [
        identity,
        [0, 1, 0, -1, 0, 0, 0, 0, 1, 100, 200, 300],
        [1, 0, 0, 0, 1, 0, 0, 0, 1, 10, 20, 30],
        [.125, -.25, .5, -2, 4, -8, 16, -32, 64, -7, 11, -13],
        [1e8, 1, -1e8, -1e8, 1e8, 1, 1, -1e8, 1e8, 31, -37, 41],
    ]
    cases = []
    for left in matrices:
        for right in matrices:
            image.reset_heap()
            a, b, out = (image.alloc(48) for _ in range(3))
            image.wf(a, *left); image.wf(b, *right)
            image.call(0x6bf3e0, (a, b, out))
            cases.append(dict(leftBits=image.rbits(a, 12), rightBits=image.rbits(b, 12),
                              resultBits=image.rbits(out, 12)))
    path = os.path.join(os.path.dirname(__file__), 'Data', 'client_entity_link_matrix.json')
    with open(path, 'w') as output:
        json.dump(dict(imageSha256=hashlib.sha256(open(T6MP, 'rb').read()).hexdigest(),
                       function='0x006bf3e0', hooks=[], patches=[], cases=cases), output, indent=2)
    print('25 unchanged client link matrix transactions captured; no hooks/patches')


if __name__ == '__main__':
    run()
