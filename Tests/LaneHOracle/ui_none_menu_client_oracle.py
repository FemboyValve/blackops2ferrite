"""Execute unchanged PC UI_SetActiveMenu(0), including its actual callees.

The caller owns the uiDC registry, menu/window records and cl_paused dvar.
Key_RemoveCatcher, Dvar_SetInt and Menus_CloseAll all execute retail bytes.
No instruction patches or mocked call boundaries. No legacy menu is open.
"""
import os
import sys

sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage

t = T6mpImage()
dc = 0x2956228
paused = t.alloc(0x60)
name = t.alloc(16)
t.write(name, b'cl_paused\0')
t.w32(paused, name)
t.w32(paused + 0x10, 6)
t.w32(paused + 0x48, 0)
t.w32(paused + 0x4c, 1)
t.w32(0x2562b70, paused)
menus = [t.alloc(0x300), t.alloc(0x300)]
for index, menu in enumerate(menus):
    t.w32(dc + 0x238 + index * 8, menu)
cases = 0
for count in (0, 1, 2):
    for catchers in (8, 0x18, 0x28, 0x58):
        t.w32(dc, 0)  # Actual PC UI_CONTEXT_FRONTEND.
        t.w32(dc + 0x14f4, count)
        t.w32(dc + 0x1578, 0)
        t.w32(dc + 0x230, 9)
        t.w32(0x11c7844, catchers)
        t.w32(0x11c7854, 0x60)
        t.w32(paused + 0x18, 1)
        flags = (0x1006, 0xfffffff7)
        for menu, value in zip(menus, flags):
            t.w32(menu + 84, value)
        result = t.call(0x5c2cb0, [0, 0])
        assert result == int(count > 0)
        assert t.r32(0x11c7844) == (catchers & ~8 if count else catchers)
        assert t.r32(paused + 0x18) == (0 if count else 1)
        for index, (menu, value) in enumerate(zip(menus, flags)):
            assert t.r32(menu + 84) == (value & ~6 if index < count else value)
        assert t.r32(dc + 0x230) == (0xffffffff if count else 9)
        cases += 1
print(f'{cases} unchanged client UI_NONE registry/catcher/pause/window fixtures PASS')
