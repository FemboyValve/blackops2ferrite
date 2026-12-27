"""Unchanged paired-client audio helper admission; zero hooks and patches.

This covers the actual native disabled-device returns, not VM wrappers, authored
sound playback, or an initialized mixer. Wrapper argument/state order is paired
disassembly plus the separate managed instance1 dispatch fixture.
"""
import json
import sys
from t6mp_image import T6mpImage

t = T6mpImage()
t.w32(0x2e3d884, 0)  # Actual source g_snd.init, read by00673ff0.
name = t.alloc(64)
t.uc.mem_write(name, b'missing_source_patch\0')
position = t.alloc(12)
cases = []
for address, args in [
    (0x6f0df0, [name, 0]),
    (0x477e70, [1, name, 0, 0x3f800000]),
    (0x66f5e0, [name]),
]:
    for pointer in (name, 0):
        values = args.copy()
        values[1 if address == 0x477e70 else 0] = pointer
        t.call(address, values)
        assert t.uc.mem_read(0x2e3d884, 4) == b'\0'*4
        cases.append(dict(Address=f'{address:08x}', Name='nonnull' if pointer else 'null', Initialized=False))
for fade in (0, 1, 1250, 32000, -32000):
    # Nonnull actual origin avoids the helper's separate cgame pose lookup;
    # the source local-client count defaults zero and its <=1 path admits it.
    result = t.call(0x5bb060, [0, 1024, position, fade & 0xffffffff, 0x3f800000, 0x12345678])
    assert result == 0xffffffff
    cases.append(dict(Address='005bb060', Fade=fade, Result=-1, Initialized=False))
if len(sys.argv) > 1:
    with open(sys.argv[1], 'w', encoding='utf-8') as output:
        json.dump(dict(Hooks=0, Patches=0, Scope='disabled-device helper admission only', Cases=cases), output, indent=2)
        output.write('\n')
print(f'unchanged paired client ambient helpers: {len(cases)} transactions passed; hooks=0 patches=0')
