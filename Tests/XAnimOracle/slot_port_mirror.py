"""Line-for-line Python transcription of Source/BlackOps2CSharp/T6ViewModelAnimDefs.cs (T6ViewModelAnimDefs.SlotClips and its helpers),
replayed over Data/slots.json.gz: every case of both corpora (the original 1500 and the altmode corpus, with every S twin) must equal
what the retail client routine did (the created slot names, the "No idle anim" error, no tree, or a fault -> trap).

This is the check that does not need the C# build; ViewModelTests.SlotClipOracle is the same comparison over the C# port itself.
Run: python slot_port_mirror.py
"""
import gzip
import json
import os
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
SLOTS = 0x58
ALTMODE = 3


def expand_case(case):
    """The altmode corpus stores the animation arrays as presence masks (hex bit sets over the 0x58 slots); the names are
    'w<variant>_s<slot:02x>' (slot 1 'w<variant>_idle' when the variant's "idle" flag is set) for the weapon variants and
    'u<variant>_<unique>_s<slot:02x>' (empty when absent) for the attachment uniques. Returns the case with the lists."""
    out = dict(case)
    out['variants'] = {}
    for key, v in case['variants'].items():
        c = dict(v)
        mask = int(v['anims'], 16)
        c['anims'] = [None if not (mask >> i) & 1 else ('w%s_idle' % key if i == 1 and v['idle'] else 'w%s_s%02x' % (key, i))
                      for i in range(SLOTS)]
        del c['idle']
        c['uniques'] = {}
        for k, u in v['uniques'].items():
            if u is None:
                c['uniques'][k] = None
                continue
            m = int(u['anims'], 16)
            c['uniques'][k] = dict(u, anims=['u%s_%s_s%02x' % (key, k, i) if (m >> i) & 1 else '' for i in range(SLOTS)])
        out['variants'][key] = c
    return out


class Trap(Exception):
    def __init__(self, kind):
        super().__init__(kind)
        self.kind = kind


class Defs:
    """The fabricated tables as the C# test Defs / IT6WeaponDefs expose them."""

    def __init__(self, variants):
        self.v = {int(k): v for k, v in variants.items()}

    def variant(self, weapon):
        v = self.v.get(weapon & 0xff)
        if v is None:
            raise Trap('fault')
        return v

    def variant_or_none(self, weapon):
        return self.v.get(weapon & 0xff)

    def xanim(self, weapon, slot):
        name = self.variant(weapon)['anims'][slot]
        return name

    def attachment(self, weapon, field):
        return self.variant(weapon)['attachments'].get(str(field)) if 'attachments' in self.variant(weapon) else None

    def unique(self, weapon, index):
        v = self.variant(weapon)
        if 'uniques' not in v:
            return None
        return v['uniques'].get(str(index))


def field(weapon, i):
    return (weapon >> (8 + 6 * i)) & 0x3f


def attachments(defs, weapon):
    out = []
    for i in range(3):
        f = field(weapon, i)
        out.append(None if f == 0 else defs.attachment(weapon, f))
    return out


def is_dual(defs, weapon):
    if weapon == 0 or (weapon & 0xff) == 0:
        return False
    if defs.variant(weapon)['dual']:
        return True
    for a in attachments(defs, weapon):
        if a is None:
            return False
        if a['dual']:
            return True
    return False


def attachment_uniques(defs, weapon):
    lst = [None, None, None]
    f3 = field(weapon, 2)
    if f3 != 0:
        u0 = defs.unique(weapon, 0)
        lst[2] = defs.unique(weapon, f3)
        lst[0] = u0
        lst[1] = u0
    f2 = field(weapon, 1)
    if f2 != 0:
        u0 = defs.unique(weapon, 0)
        lst[1] = defs.unique(weapon, f2) or u0
        lst[0] = u0
    f1 = field(weapon, 0)
    if f1 != 0:
        lst[0] = defs.unique(weapon, f1) or defs.unique(weapon, 0)
    return lst


def dual_weapon(defs, weapon):
    v = defs.variant(weapon)
    if v['inventory'] != ALTMODE:
        lst = attachment_uniques(defs, weapon)
        if defs.unique(weapon, 0) is not None:
            for i in range(3):
                if lst[i] is None:
                    break
                if lst[i]['dualw'] != 0:
                    return (((lst[i]['dualw'] ^ weapon) & 0xff) ^ weapon)
    return (((v['alt'] ^ weapon) & 0xff) ^ weapon)


def ads_only(defs, weapon):
    if weapon == 0 or (weapon & 0xff) == 0:
        return False
    if defs.variant(weapon)['adsonly']:
        return True
    return any(a is not None and a['adsonly'] for a in attachments(defs, weapon))


def names_as_alt(defs, weapon, f):
    u = defs.unique(weapon, f)
    return u is not None and u['alt'] == (weapon & 0xff)


def remove_alt(defs, w):
    first = field(w, 0)
    if first != 0 and names_as_alt(defs, w, first):
        if (w & 0xfc000) == 0:
            return w & 0xffffc0ff
        moved = ((((w >> 6) ^ w) & 0x3f00) ^ w)
        if (w & 0x3f00000) == 0:
            return moved & 0xfff03fff
        return (moved & 0xfc003fff) | ((w >> 6) & 0xfc000)
    second = field(w, 1)
    if second != 0 and names_as_alt(defs, w, second):
        if (w & 0x3f00000) != 0:
            return (w & 0xfc003fff) | ((w >> 6) & 0xfc000)
        return w & 0xfff03fff
    return w & 0xfc0fffff


def override_mask(defs, w):
    mask = [0, 0, 0]
    for i in range(3):
        index = field(w, i)
        if index != 0:
            u = defs.unique(w, index)
            if u is not None:
                for word in range(3):
                    mask[word] |= u['overrides'][word]
    return mask


def attachment_entry(defs, w, index):
    a = defs.attachment(w, index)
    if a is None:
        raise Trap('fault')
    return a


def first_at_point_one(defs, w):
    for i in range(3):
        index = field(w, i)
        if index != 0 and attachment_entry(defs, w, index)['point'] == 1:
            return index
    return 0


def unique_entry(defs, w, index):
    u = defs.unique(w, index)
    if u is None:
        raise Trap('fault')
    return u


def overrides(u, slot):
    return (u['overrides'][slot >> 5] & (1 << (slot & 31))) != 0


def u32shl(n):
    return (1 << (n & 31)) & 0xffffffff


def linked_unique_index(defs, w, index):
    if index == 0:
        return 0
    present = u32shl(field(w, 2)) | u32shl(field(w, 1)) | u32shl(field(w, 0))
    present &= ~u32shl(index) & 0xffffffff
    present &= 0xfffffffe
    u = defs.unique(w, index)
    if u is None:
        return index
    link = u['child']
    if link == 0:
        return index
    walk = defs.unique(w, link)
    steps = 0
    while walk is not None:
        steps += 1
        if steps > 4096:
            raise Trap('fault')
        if (walk['mask'] & present) != 0:
            return link
        link = walk['sibling']
        if link == 0:
            return index
        walk = defs.unique(w, link)
    return index


def unique_name(defs, w, index, slot):
    u = defs.unique(w, index)
    return None if u is None else u['anims'][slot]


def first_raise_override(defs, w, slot):
    result = ''
    best = 0
    for fld in range(3):
        index = field(w, fld)
        link = linked_unique_index(defs, w, index)
        if link == 0 or defs.unique(w, link) is None:
            continue
        u = defs.unique(w, link)
        if fld == 0:
            priority = 0
        else:
            priority = attachment_entry(defs, w, index)['prio']
            if priority <= best:
                continue
        if not overrides(u, slot):
            continue
        result = unique_name(defs, w, link, slot)
        best = attachment_entry(defs, w, index)['prio'] if fld == 0 else priority
    return result


def animation_override(defs, w, slot, point):
    if slot == 0x18:
        return first_raise_override(defs, w, slot)
    if defs.variant(w)['inventory'] == ALTMODE and ads_only(defs, w) and (slot in (0x1a, 0x1b) or 0 <= slot - 0x55 <= 2):
        return defs.xanim(w, slot)
    if ((0x3d <= slot <= 0x40) or 0 <= slot - 0x55 <= 2) and point != 0:
        link = linked_unique_index(defs, w, point)
        if overrides(unique_entry(defs, w, link), slot):
            return unique_name(defs, w, link, slot)
    for fld in range(3):
        link = linked_unique_index(defs, w, field(w, fld))
        if link == 0:
            break
        u = defs.unique(w, link)
        if u is not None and overrides(u, slot):
            return unique_name(defs, w, link, slot)
    if defs.unique(w, 0) is None:
        raise Trap('fault')
    return unique_name(defs, w, 0, slot)


def create(array, dw_array):
    clips = [''] * 0x58
    for slot in range(1, 0x58):
        arr = dw_array if 0x4e <= slot < 0x4e + 7 else array
        name = arr(slot)
        if not name:
            name = arr(1)
        clips[slot] = name or ''
    return clips


def slot_clips(defs, weapon, s):
    variant = defs.variant(weapon)
    dual = is_dual(defs, weapon)
    dual_w = 0
    dual_variant = False
    if dual:
        dual_w = dual_weapon(defs, weapon)
        dual_variant = defs.variant_or_none(dual_w) is not None
    elif not defs.xanim(weapon, 1):
        return None
    if not defs.xanim(weapon, 1) and variant['gun'] and variant['hand']:
        raise Trap('idle')
    if 'uniques' not in variant:
        # the original corpus has an all-NULL unique table (a table, no entries)
        pass
    patched = weapon
    if variant['inventory'] == ALTMODE and not ads_only(defs, weapon):
        patched = remove_alt(defs, weapon)
    main = lambda slot: defs.xanim(weapon, slot)
    dual_array = lambda slot: defs.xanim(dual_w, slot)
    if defs.unique(patched, 0) is None or variant['ignore']:
        return create(main, dual_array if dual_variant else main)
    if field(weapon, 0) == 0:
        return create(main, dual_array if dual_variant else (lambda slot: unique_name(defs, patched, 0, slot)))
    copy = [main(slot) for slot in range(0x58)]
    mask = override_mask(defs, patched)
    point = first_at_point_one(defs, patched)
    for slot in range(0x58):
        if (mask[slot >> 5] & (1 << (slot & 31))) != 0:
            copy[slot] = animation_override(defs, patched, slot, point)
    if variant['inventory'] == ALTMODE:
        copy[0x1a] = main(0x1a)
        copy[0x1b] = main(0x1b)
        copy[0x56] = main(0x56)
    copied = lambda slot: copy[slot]
    return create(copied, dual_array if dual_variant else copied)


def check(case):
    defs = Defs(case['variants'])
    result = case['result']
    svalues = [case['s']] + case.get('s_twins', [])
    for s in svalues:
        try:
            actual = slot_clips(defs, case['weapon'], s)
            trap = None
        except Trap as t:
            actual, trap = None, t.kind
        if 'fault' in result:
            ok = trap == 'fault'
        elif result['errors']:
            ok = trap == 'idle'
        elif not result['created']:
            ok = trap is None and actual is None
        else:
            ok = trap is None and actual is not None and len(result['created']) == 0x57 and all(
                actual[slot] == (name if name is not None else '') for slot, name in result['created'])
        if not ok:
            return False
    return True


def main():
    path = os.path.join(HERE, 'Data', 'slots.json.gz')
    with gzip.open(path, 'rt') as f:
        data = json.load(f)
    bad = {}
    for corpus in ('cases', 'altmode_cases'):
        cases = data[corpus]
        if corpus == 'altmode_cases':
            cases = [expand_case(c) for c in cases]
        failures = [i for i, c in enumerate(cases) if not check(c)]
        print(corpus, len(cases), 'cases,', len(failures), 'mismatches', failures[:10])
        bad[corpus] = failures
    return 1 if any(bad.values()) else 0


if __name__ == '__main__':
    sys.exit(main())
