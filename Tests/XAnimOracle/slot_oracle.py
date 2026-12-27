"""Retail differential vectors for the viewmodel tree's slot -> animation-name mapping (Source/BlackOps2CSharp/T6ViewModelAnimDefs.cs),
computed by running the client routine CG_CreateWeaponViewModelXAnim(Defs) (t6mp 0x007de9f0, called from ChangeViewmodelDobj 0x007e2bdf)
over fabricated weapon variant / definition tables in the retail image (bg_weaponVariantDefs at 0x0326dd88). The engine's XAnim
builders are observed, not run: XAnimCreateAnims (0x004cef50) returns a handle, XAnimBlend (0x00458da0) and XAnimCreate (0x004fe340,
the per-slot leaf: anims, slot, name) are recorded. Everything else - BG_GetWeaponVariantDef, BG_IsDualWield, BG_GetDualWieldWeapon,
RemoveAltAttachmentFromWeapon (0x007de920), the attachment lookups, the animation-override mask / getter - is the retail code.
Writes Data/slots.json.gz: per case the weapons passed, the tables, and the (slot, name) list the routine created (or the error it
raised / that it created nothing / the fault it took).

The call is F(edi = ViewModelInfo, W = the viewmodel weapon, S = ps.lastWeaponAltModeSwitch (playerState +0x1c0, what ChangeViewmodelDobj
pushes at 0x007e2bd5, before W). Static disassembly of 0x007de9f0: every stack read of the routine ([esp+0x59c] at entry, +0x5a0 / +0x5a4
after its own pushes) is the FIRST argument, W; the second argument S is never read. The "altmode_cases" corpus proves it against the
retail code: each case lists extra S values (a different weapon, another weapon's attachment bits, raw 32-bit noise) and the routine is
re-run with every one; the created animations must equal the base case's byte for byte (generation fails otherwise).

Corpora in Data/slots.json.gz:
  cases          the original 1500 cases (single-weapon tables, no attachments; weapon / s small indexes). Reproduced bit for bit by SLOT_CASES=1500.
  altmode_cases  attachment / alternate-mode cases (ALT_CASES, default 1500): weapons with attachment fields (bits 8 / 14 / 20), variants with
                 real attachment and attachment-unique tables (links, type masks, alt / dual-wield indexes, animation overrides and the
                 unique animation arrays), ALTMODE definitions, dual wield through the definition or an attachment, bIgnoreAttachments.
                 Animation arrays are stored as presence masks (names are formula-derived, slot_port_mirror.expand_case). Per case: the retail branch labels the run went through ("path"), "s_twins" (the extra S values proven irrelevant) and,
                 for a read of an unmapped address, "fault" (the retail client would crash there; the port must trap).
"""
import gzip
import json
import os
import random
import struct

from unicorn import UC_HOOK_CODE, UcError
from unicorn.unicorn_const import UC_ERR_READ_UNMAPPED
from unicorn.x86_const import UC_X86_REG_EAX, UC_X86_REG_EIP, UC_X86_REG_ESP

from t6mp_image import T6mpImage

HERE = os.path.dirname(os.path.abspath(__file__))
CREATE_DEFS = 0x007de9f0
VARIANTS = 0x0326dd88
CREATE_ANIMS, XANIM_BLEND, XANIM_CREATE, PREPARE, COM_ERROR = 0x004cef50, 0x00458da0, 0x004fe340, 0x0048fe40, 0x004ecfd0
SLOTS = 0x58
# WeaponVariantDef: +0x00 szInternalName, +0x08 WeapDef*, +0x18 / +0x1c attachment tables, +0x20 szXAnims (char*[0x58]), +0x1d8 bIgnoreAttachments.
# WeaponDef: +0x04 gunXModel*, +0x08 handXModel, +0x2c inventoryType, +0x64f dual wield flag, +0x65c ADS-only flag, +0x67c alt weapon index.
INVENTORY_ALTMODE = 3
# Retail branch labels (addresses inside t6mp.exe; each is the first instruction of the branch's body).
LABELS = {
    0x007dea3d: 'dual_wield', 0x007dea59: 'single_hand', 0x007deab8: 'no_idle_error',
    0x007deaf0: 'altmode_definition', 0x007deb05: 'remove_alt_called',
    0x007deb34: 'no_unique_or_ignored', 0x007deb83: 'unique_no_first_attachment', 0x007deb99: 'override_path',
    0x007dec41: 'override_altmode_restore', 0x007dec75: 'override_dual', 0x007dec91: 'override_single',
    0x007de95a: 'ra_first_has_second', 0x007de972: 'ra_first_second_third', 0x007de981: 'ra_first_second', 0x007de988: 'ra_first_alone',
    0x007de992: 'ra_second_tested', 0x007de9b2: 'ra_second_match', 0x007de9ba: 'ra_second_third', 0x007de9ce: 'ra_second_alone',
    0x007de9d8: 'ra_clear_third',
    0x006e9cca: 'ov_slot_18', 0x006e9d10: 'ov_altmode_ads_slot', 0x006e9d30: 'ov_point_slot', 0x006e9d63: 'ov_point_hit',
    0x006e9d70: 'ov_general', 0x006e9db4: 'ov_first_hit', 0x006e9df6: 'ov_second_hit', 0x006e9e38: 'ov_third_hit', 0x006e9e46: 'ov_base_unique',
    0x005bcd22: 'ov18_first_hit', 0x005bcd8a: 'ov18_second_hit', 0x005bcde9: 'ov18_third_hit',
    0x0058e675: 'link_sibling_step', 0x0058e685: 'link_found',
}


class Oracle:
    def __init__(self):
        self.t = T6mpImage()
        self.created = []
        self.blends = []
        self.errors = []
        self.hits = set()
        uc = self.t.uc
        for address in LABELS:
            uc.hook_add(UC_HOOK_CODE, self.on_label, begin=address, end=address)
        for address, handler in ((CREATE_ANIMS, self.on_create_anims), (XANIM_BLEND, self.on_blend), (XANIM_CREATE, self.on_create),
                                 (PREPARE, self.on_nop), (COM_ERROR, self.on_error)):
            uc.hook_add(UC_HOOK_CODE, handler, begin=address, end=address)

    def args(self, count):
        esp = self.t.uc.reg_read(UC_X86_REG_ESP)
        return struct.unpack('<%dI' % (count + 1), self.t.read(esp, 4 * (count + 1)))

    def leave(self, eax=None):
        uc = self.t.uc
        esp = uc.reg_read(UC_X86_REG_ESP)
        uc.reg_write(UC_X86_REG_EIP, struct.unpack('<I', self.t.read(esp, 4))[0])
        uc.reg_write(UC_X86_REG_ESP, esp + 4)
        if eax is not None:
            uc.reg_write(UC_X86_REG_EAX, eax)

    def on_label(self, uc, address, size, user):
        self.hits.add(LABELS[address])

    def on_create_anims(self, uc, address, size, user):
        self.leave(self.anims)

    def on_blend(self, uc, address, size, user):
        a = self.args(7)
        self.blends.append({'index': a[2], 'children': (a[4], a[5]), 'flags': a[6]})
        self.leave()

    def on_create(self, uc, address, size, user):
        a = self.args(3)
        self.created.append((a[2], self.cstring(a[3])))
        self.leave()

    def on_nop(self, uc, address, size, user):
        self.leave()

    def on_error(self, uc, address, size, user):
        a = self.args(3)
        self.errors.append(self.cstring(a[2]))
        uc.emu_stop()

    def cstring(self, address):
        if address == 0:
            return None
        out = b''
        while True:
            b = self.t.read(address + len(out), 1)
            if b == b'\0':
                return out.decode('latin-1')
            out += b

    def string(self, text):
        a = self.t.alloc(len(text) + 1)
        self.t.write(a, text.encode('latin-1') + b'\0')
        return a

    def build_variant(self, index, v):
        t = self.t
        anims = t.alloc(4 * SLOTS)
        empty = self.string('')
        for slot in range(SLOTS):
            t.w32(anims + 4 * slot, self.string(v['anims'][slot]) if v['anims'][slot] is not None else empty)
        gun = t.alloc(16)
        t.w32(gun, 1 if v['gun'] else 0)
        definition = t.alloc(0x700)
        t.w32(definition + 4, gun)
        t.w32(definition + 8, 1 if v['hand'] else 0)
        t.w32(definition + 0x2c, v['inventory'])
        t.write(definition + 0x64f, bytes([1 if v['dual'] else 0]))
        t.write(definition + 0x65c, bytes([1 if v['adsonly'] else 0]))
        t.w32(definition + 0x67c, v['alt'])
        variant = t.alloc(0x200)
        t.w32(variant, self.string('variant%d' % index))
        t.w32(variant + 8, definition)
        t.w32(variant + 0x20, anims)
        t.write(variant + 0x1d8, bytes([1 if v['ignore'] else 0]))
        if 'uniques' not in v:
            # the original corpus: one shared all-NULL table is both the attachments and the attachment uniques
            table = t.alloc(4 * 64)
            t.w32(variant + 0x1c, table)
            t.w32(variant + 0x18, table)
        else:
            self.build_tables(variant, v)
        t.w32(VARIANTS + 4 * index, variant)
        return variant

    def build_tables(self, variant, v):
        """WeaponVariantDef +0x18 attachments (WeaponAttachment*: +0x0c attachmentPoint, +0x18 firstRaisePriority, +0x20 bAltWeaponAdsOnly,
        +0x31 bDualWield) and +0x1c attachmentUniques (WeaponAttachmentUnique*: +0x08 siblingLink, +0x0c childLink,
        +0x10 combinedAttachmentTypeMask, +0x18 altWeaponIndex, +0x20 dualWieldWeaponIndex, +0xe8 szXAnims, +0xec animationOverrides[3])."""
        t = self.t
        attachments = t.alloc(4 * 64)
        for field, a in v['attachments'].items():
            if a is None:
                continue
            p = t.alloc(0x80)
            t.w32(p + 0x0c, a['point'])
            t.w32(p + 0x18, a['prio'])
            t.write(p + 0x20, bytes([1 if a['adsonly'] else 0]))
            t.write(p + 0x31, bytes([1 if a['dual'] else 0]))
            t.w32(attachments + 4 * int(field), p)
        uniques = t.alloc(4 * 64)
        for k, u in v['uniques'].items():
            if u is None:
                continue
            p = t.alloc(0x120)
            t.w32(p + 8, u['sibling'])
            t.w32(p + 0x0c, u['child'])
            t.w32(p + 0x10, u['mask'])
            t.w32(p + 0x18, u['alt'])
            t.w32(p + 0x20, u['dualw'])
            anims = t.alloc(4 * SLOTS)
            for slot in range(SLOTS):
                t.w32(anims + 4 * slot, self.string(u['anims'][slot]))
            t.w32(p + 0xe8, anims)
            for i in range(3):
                t.w32(p + 0xec + 4 * i, u['overrides'][i])
            t.w32(uniques + 4 * int(k), p)
        t.w32(variant + 0x18, attachments)
        t.w32(variant + 0x1c, uniques)

    def run(self, case, s=None):
        t = self.t
        t.reset_heap()
        t.write(VARIANTS, bytes(4 * 256))
        for index, v in case['variants'].items():
            self.build_variant(int(index), v)
        info = t.alloc(0x200)
        self.anims = t.alloc(16)
        self.created, self.blends, self.errors = [], [], []
        self.hits = set()
        try:
            t.call(CREATE_DEFS, [case['weapon'], case['s'] if s is None else s], regs={'eax': info})
        except RuntimeError:
            if not self.errors:
                return {'fault': 'did not return'}
        except UcError as e:
            if e.errno == UC_ERR_READ_UNMAPPED:
                # the retail client dereferences a NULL table / entry here: it would crash. Recorded; the port must trap.
                return {'fault': 'read unmapped', 'path': sorted(self.hits)}
            return {'fault': str(e)}
        except Exception as e:  # an unemulated dependency: the case is unusable, say so
            return {'fault': str(e)}
        return {'created': self.created, 'blends': self.blends, 'errors': self.errors, 'path': sorted(self.hits)}


def names(rng, prefix, idle):
    out = [None] * SLOTS
    for slot in range(1, SLOTS):
        if rng.random() < 0.45:
            out[slot] = '%s_s%02x' % (prefix, slot)
    if rng.random() < idle:
        out[1] = '%s_idle' % prefix
    return out


def generate(rng, oracle, count):
    cases = []
    while len(cases) < count:
        # half the cases stress the dual-wield / missing-idle branches (the error and the "no tree" paths)
        stress = len(cases) % 2 == 1
        idle, dual = (0.5, 0.7) if stress else (0.85, 0.3)
        indexes = rng.sample(range(1, 40), 4)
        variants = {}
        for k, i in enumerate(indexes):
            variants[i] = {
                'anims': names(rng, 'w%d' % i, idle), 'gun': rng.random() < (0.5 if stress else 0.9), 'hand': rng.random() < (0.5 if stress else 0.9),
                'inventory': rng.choice([0, 1, 1, 2, INVENTORY_ALTMODE]), 'dual': rng.random() < dual,
                'adsonly': rng.random() < 0.4, 'alt': rng.choice(indexes), 'ignore': False,
            }
        weapon = rng.choice(indexes)
        s = rng.choice([weapon, weapon, rng.choice(indexes)])
        case = {'variants': {str(k): v for k, v in variants.items()}, 'weapon': weapon, 's': s}
        result = oracle.run(case)
        if 'fault' in result:
            continue
        result.pop('path')      # the original corpus keeps its original shape
        case['result'] = result
        cases.append(case)
    return cases


# ---------------------------------------------------------------------------------------------------------------------
# The attachment / alternate-mode corpus.
# ---------------------------------------------------------------------------------------------------------------------
FIELDS = 8                      # attachment field values 1..FIELDS exist in the variants' tables
SPECIAL_SLOTS = [0x18, 0x1a, 0x1b, 0x3d, 0x3e, 0x3f, 0x40, 0x55, 0x56, 0x57]


def unique_names(rng, tag):
    return [('%s_s%02x' % (tag, slot)) if rng.random() < 0.55 else '' for slot in range(SLOTS)]


def override_bits(rng):
    """animationOverrides[3]: a sparse bit set over the 0x58 slots, the special slots (0x18, ADS, point) favoured."""
    words = [0, 0, 0]
    for slot in range(SLOTS):
        if rng.random() < 0.18 or (slot in SPECIAL_SLOTS and rng.random() < 0.5):
            words[slot >> 5] |= 1 << (slot & 31)
    return words


def make_unique(rng, index, owner, k, pool, alt_hit):
    # links only point to higher entries, so a chain cannot loop (retail would not return either)
    higher = [j for j in range(k + 1, FIELDS + 1)]
    return {
        'sibling': rng.choice(higher) if higher and rng.random() < 0.45 else 0,
        'child': rng.choice(higher) if higher and rng.random() < 0.5 else 0,
        'mask': sum(1 << rng.randint(1, FIELDS) for _ in range(rng.randint(0, 3))) if rng.random() < 0.85 else rng.getrandbits(32),
        'alt': owner if rng.random() < alt_hit else rng.choice(pool + [0, 0]),
        'dualw': rng.choice(pool + [0, 0, 0]) if rng.random() < 0.3 else 0,
        'anims': unique_names(rng, 'u%d_%d' % (index, k)),
        'overrides': override_bits(rng) if rng.random() < 0.8 else [0, 0, 0],
    }


def attachment_variant(rng, index, pool, stress):
    v = {
        'anims': names(rng, 'w%d' % index, 0.9 if not stress else 0.6), 'gun': rng.random() < 0.9, 'hand': rng.random() < 0.9,
        'inventory': rng.choice([0, 1, 2, INVENTORY_ALTMODE, INVENTORY_ALTMODE, INVENTORY_ALTMODE]),
        'dual': rng.random() < 0.2, 'adsonly': rng.random() < 0.25,
        # the dual wield / alt weapon index of the definition: mostly a registered weapon, now and then an unregistered one
        'alt': rng.choice(pool) if rng.random() < 0.9 else rng.randint(60, 90), 'ignore': rng.random() < 0.15,
    }
    v['attachments'] = {}
    for field in range(1, FIELDS + 1):
        v['attachments'][str(field)] = None if rng.random() < 0.08 else {
            'point': rng.choice([0, 1, 1, 2, 3]), 'prio': rng.randint(-2, 6), 'adsonly': rng.random() < 0.12, 'dual': rng.random() < 0.12}
    v['uniques'] = {}
    for k in range(0, FIELDS + 1):
        none = 0.1 if k == 0 else 0.25
        v['uniques'][str(k)] = None if rng.random() < none else make_unique(rng, index, index, k, pool, 0.4)
    return v


def attachment_weapon(rng, index):
    def field():
        return rng.randint(1, FIELDS) if rng.random() < 0.75 else 0
    w = index | (field() << 8) | (field() << 14) | (field() << 20)
    if rng.random() < 0.06:
        w |= rng.getrandbits(6) << 26       # raw bits above the attachment fields travel untouched
    return w


def generate_altmode(rng, oracle, count):
    cases = []
    attempts = 0
    while len(cases) < count:
        attempts += 1
        stress = attempts % 7 == 0
        pool = rng.sample(range(1, 40), rng.randint(3, 6))
        variants = {str(i): attachment_variant(rng, i, pool, stress) for i in pool}
        weapon = attachment_weapon(rng, rng.choice(pool))
        # S: independent of W: the weapon itself, another registered weapon (with its own attachments), or raw noise
        s = rng.choice([weapon, attachment_weapon(rng, rng.choice(pool)), rng.getrandbits(32)])
        case = {'variants': variants, 'weapon': weapon, 's': s}
        result = oracle.run(case)
        if 'fault' in result and result['fault'] != 'read unmapped':
            continue
        # keep the faults to a share a reader of the fixture can see (they are real retail crashes, not the interesting path)
        if 'fault' in result and rng.random() < 0.6:
            continue
        twins = []
        for twin in (weapon, attachment_weapon(rng, rng.choice(pool)), rng.getrandbits(32), 0, 0xffffffff):
            if twin == s or twin in twins:
                continue
            other = oracle.run(case, twin)
            keys = ('created', 'errors', 'fault')
            if any(other.get(k) != result.get(k) for k in keys):
                raise AssertionError('the retail routine reads its second argument: weapon %#x S %#x vs %#x' % (weapon, s, twin))
            twins.append(twin)
        case['s_twins'] = twins
        case['result'] = result
        cases.append(case)
    return cases


def compact_case(case):
    """The altmode corpus stores animation arrays as presence masks: a name is formula-derived (see expand_case in slot_port_mirror.py),
    which keeps the fixture a fraction of the size. The retail results keep their literal names."""
    def mask(names, test):
        return '%x' % sum(1 << i for i, n in enumerate(names) if test(n))
    out = dict(case)
    out['variants'] = {}
    for key, v in case['variants'].items():
        c = dict(v)
        names = v['anims']
        assert all(n is None or n == 'w%s_s%02x' % (key, i) or (i == 1 and n == 'w%s_idle' % key) for i, n in enumerate(names)), key
        c['anims'] = mask(names, lambda n: n is not None)
        c['idle'] = names[1] == 'w%s_idle' % key
        c['uniques'] = {}
        for k, u in v['uniques'].items():
            if u is None:
                c['uniques'][k] = None
                continue
            assert all(n == ('u%s_%s_s%02x' % (key, k, i) if n else '') for i, n in enumerate(u['anims'])), (key, k)
            c['uniques'][k] = dict(u, anims=mask(u['anims'], bool))
        out['variants'][key] = c
    return out


def main():
    oracle = Oracle()
    rng = random.Random(0x736c6f74)
    cases = generate(rng, oracle, int(os.environ.get('SLOT_CASES', '1500')))
    alt_rng = random.Random(0x616c746d)
    alt_cases = generate_altmode(alt_rng, oracle, int(os.environ.get('ALT_CASES', '1500')))
    path = os.path.join(HERE, 'Data', 'slots.json.gz')
    from slot_port_mirror import expand_case
    packed = [compact_case(c) for c in alt_cases]
    for before, after in zip(alt_cases, packed):
        assert expand_case(json.loads(json.dumps(after))) == json.loads(json.dumps(before)), 'compact round trip'
    with gzip.open(path, 'wt') as f:
        json.dump({'cases': cases, 'altmode_cases': packed}, f, separators=(',', ':'))
    kinds = {'created': 0, 'nothing': 0, 'error': 0}
    for c in cases:
        r = c['result']
        kinds['error' if r['errors'] else 'created' if r['created'] else 'nothing'] += 1
    print(path, len(cases), kinds)
    alt_kinds = {'created': 0, 'nothing': 0, 'error': 0, 'fault': 0}
    labels = {}
    for c in alt_cases:
        r = c['result']
        alt_kinds['fault' if 'fault' in r else 'error' if r['errors'] else 'created' if r['created'] else 'nothing'] += 1
        for label in r.get('path', []):
            labels[label] = labels.get(label, 0) + 1
    print('altmode', len(alt_cases), alt_kinds)
    print(' '.join('%s=%d' % kv for kv in sorted(labels.items())))
    print('unhit:', sorted(set(LABELS.values()) - set(labels)))


if __name__ == '__main__':
    main()
