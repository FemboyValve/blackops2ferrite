"""Execute the unchanged client killcam-entity gate outside demo playback."""
import hashlib
import json
import os
from t6mp_image import T6mpImage, T6MP


def run():
    image = T6mpImage()
    cg = image.alloc(0x69940)
    image.w32(0x113f18c, cg)
    # No demo session: the genuine nested playback predicates execute normally.
    image.w32(0x31a4a00, 0)
    rows = []
    for active in (0, 1, 2):
        for kind in (0, 1, 2, 3, 12):
            image.w32(cg + 0x69928, active)
            image.w32(cg + 0x6993c, kind)
            result = image.call(0x56c870) & 255
            assert bool(result) == bool(active and kind)
            rows.append(dict(inKillcam=active, entityType=kind, result=result))
    with open(T6MP, 'rb') as source:
        checksum = hashlib.sha256(source.read()).hexdigest()
    path = os.path.join(os.path.dirname(__file__), 'Data', 'killcam_entity_gate_client.json')
    with open(path, 'w') as output:
        json.dump(dict(imageSha256=checksum, routines=['0056c870', '0045b0a0'],
                       hooks=[], cases=rows), output, indent=2)
    print(f'{len(rows)} unchanged client killcam gate transactions PASS; no hooks')


if __name__ == '__main__':
    run()
