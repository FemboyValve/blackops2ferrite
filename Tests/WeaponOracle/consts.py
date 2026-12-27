"""Prints the float / dword at retail data symbols or addresses: python consts.py NAME_OR_ADDR ..."""
import os, re, struct, sys
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', 'GjkOracle'))
from retail_image import RetailImage, BASE
img = RetailImage()
for n in sys.argv[1:]:
    if re.fullmatch(r'[0-9a-fA-F]{8}', n):
        a = int(n, 16); label = n
    else:
        hits = [(k, v) for k, v in img.symbols.items() if n in k]
        if not hits:
            print(n, 'not found'); continue
        for k, v in hits[:4]:
            raw = img.read(v, 8)
            f, = struct.unpack('<f', raw[:4]); d, = struct.unpack('<d', raw)
            print('%s @%08x dword %08x float %r double %r' % (k, v, struct.unpack('<I', raw[:4])[0], f, d))
        continue
    raw = img.read(a, 8)
    f, = struct.unpack('<f', raw[:4]); d, = struct.unpack('<d', raw)
    print('%s dword %08x float %r double %r' % (label, struct.unpack('<I', raw[:4])[0], f, d))
