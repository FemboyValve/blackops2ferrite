# Static facts about t6mp.exe the boot emulation needs: function starts, direct branch targets, and the functions that
# register or set dvars directly (they are entered, not stubbed, when the boot reaches them).
import bisect
import os
import pickle
import re
import struct

from . import t6mp_image as T

RV = 0x8c9660   # Dvar_RegisterVariant (name in edi; type, flags, value, domain, description on the stack)
# t6mp dvar setters (cdecl, dvar first): Dvar_SetBool 0059d510, Dvar_SetInt 004100c0, Dvar_SetIntFromSource 00413900,
# Dvar_SetFloat 00508300, Dvar_SetFloatFromSource 006bedc0, Dvar_SetStringFromSource 0047f0a0
SETTER_ADDRS = {0x59d510, 0x4100c0, 0x413900, 0x508300, 0x6bedc0, 0x47f0a0}
TEXT_END = 0x401000 + 0x753240

starts = None       # sorted function starts (CC-padding boundaries and aligned / padded call targets)
targets = None      # {branch target: [E8 / E9 sites]}
direct = None       # functions that call a registration wrapper, Dvar_RegisterVariant or a setter directly


def _compute():
    img = T.IMG
    B = T.BASE
    text = img[0x1000:TEXT_END - B]
    st = set()
    for m in re.finditer(b'\xcc+', text):
        e = m.end() + 0x1000
        if (B + e) % 16 == 0:
            st.add(B + e)
    tg = {}
    for m in re.finditer(b'[\xe8\xe9]', text):
        o = m.start() + 0x1000
        t = B + o + 5 + struct.unpack_from('<i', img, o + 1)[0]
        if 0x401000 <= t < TEXT_END:
            tg.setdefault(t, []).append(B + o)
    for t, sites in tg.items():
        if any(img[s - B] == 0xe8 for s in sites) and (img[t - B - 1] in (0xcc, 0xc3, 0x90) or t % 16 == 0):
            st.add(t)
    st = sorted(st)

    def fstart(a):
        return st[bisect.bisect_right(st, a) - 1]

    def fsize(f):
        return st[bisect.bisect_right(st, f)] - f

    # registration wrappers: small functions that reach Dvar_RegisterVariant with at most two external calls
    wrappers = {RV}
    frontier = [RV]
    while frontier:
        t = frontier.pop()
        for site in tg.get(t, []):
            f = fstart(site)
            if f in wrappers:
                continue
            nsites = sum(1 for w in wrappers for s in tg.get(w, []) if fstart(s) == f)
            if fsize(f) <= 0x130 and nsites <= 2:
                wrappers.add(f)
                frontier.append(f)
    d = set()
    for w in wrappers:
        for s in tg.get(w, []):
            f = fstart(s)
            if f not in wrappers:
                d.add(f)
    # small registering functions the size heuristic took for wrappers (ScrPlace_Init 006b8cf0, ...): the emulator's
    # own wrapper test (no dvar name inside) keeps the real wrappers running inline
    d |= wrappers - {RV}
    for t, sites in tg.items():
        if t in SETTER_ADDRS:
            for s in sites:
                if img[s - B] == 0xe8:
                    d.add(fstart(s))
    return st, tg, d


def load(cache_dir):
    global starts, targets, direct
    if starts is not None:
        return
    path = os.path.join(cache_dir, 't6mp_static.pkl')
    if os.path.exists(path):
        starts, targets, direct = pickle.load(open(path, 'rb'))
        return
    starts, targets, direct = _compute()
    pickle.dump((starts, targets, direct), open(path, 'wb'))
