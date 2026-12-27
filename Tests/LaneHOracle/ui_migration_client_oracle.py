"""Actual client IsMigrating00975810, omitted-controller lane.

The real controller mapper and Lua boolean publication execute unchanged.
Controlled input is the owned clientUIActives migration-state word only.
No image patches or mocked calls. This is a query fixture, not host migration.
"""
import os, sys
sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage

t = T6mpImage()
vm, stack = t.alloc(0x100), t.alloc(0x40)
t.w32(0x2560878, 0); t.w32(0x2560874, 0)
for state in (0, 1, 2, 3, -1):
    t.w32(vm + 0x24, stack); t.w32(vm + 0x28, stack)
    t.w32(0x11c7850, state)
    assert t.call(0x975810, [vm]) == 1
    assert t.r32(vm + 0x24) == stack + 8
    assert t.r32(stack) == 1 and t.r32(stack + 4) == int(state != 0)
    print('unchanged client migration query', state, 'PASS')
print('5 complete native query fixtures PASS; host migration and authored-menu playback untested')
