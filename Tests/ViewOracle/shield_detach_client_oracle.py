"""Unchanged detachshieldmodel -> DetachCmd -> G_EntDetach retail bodies.

Script transport, intern/configstring lookup, string reference release, error
formatting and DObj publication are explicit owner boundaries. All wrapper
flags, argument order, nineteen-slot compaction and collision stores execute
the original client instructions, without patching the image.
"""
import hashlib
import json
import os
import struct
import sys

sys.path.insert(0, os.path.dirname(__file__))
from t6mp_image import T6mpImage, T6MP, SENTINEL
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_EAX, UC_X86_REG_EIP, UC_X86_REG_ESP


def run():
    t = T6mpImage()
    ent = 0x21ef7c0
    client, model, error_buffer = t.alloc(0x5800), t.alloc(128), t.alloc(512)
    t.write(model, b't6_wpn_shield_carry_world\0')
    t.w32(0x24e5588, 55)
    current = {}
    releases, publications, errors = [], [], []

    def text_at(address):
        return t.read(address, 256).split(b'\0', 1)[0].decode('latin1')

    def ret(uc, value=0):
        sp = uc.reg_read(UC_X86_REG_ESP)
        uc.reg_write(UC_X86_REG_EAX, value)
        uc.reg_write(UC_X86_REG_EIP, t.r32(sp))
        uc.reg_write(UC_X86_REG_ESP, sp + 4)

    def hook(uc, address, size, user):
        sp = uc.reg_read(UC_X86_REG_ESP)
        if address == 0x54e990:  # Scr_GetString
            assert t.r32(sp + 4) == 0 and t.r32(sp + 8) == 0
            ret(uc, model)
        elif address == 0x6bc560:
            ret(uc, current['argc'])
        elif address == 0x5224b0:
            assert t.r32(sp + 4) == 0 and t.r32(sp + 8) == 1
            ret(uc, current['tag'])
        elif address == 0x576560:  # SL_FindLowercaseString
            assert t.r32(sp + 4) == model
            ret(uc, current['lookup'])
        elif address == 0x62a470:  # SV_GetConfigstringConst
            ret(uc, 900 if t.r32(sp + 4) == 0x436 + 42 else 901)
        elif address == 0x45c740:  # Scr_SetString owner boundary
            target, value = t.r32(sp + 4), t.r32(sp + 8)
            previous = struct.unpack('<H', t.read(target, 2))[0]
            releases.append([target - (client if target == client + 0x57ec else ent), previous, value])
            t.write(target, struct.pack('<H', value))
            ret(uc)
        elif address == 0x4bd5e0:  # Actual DObj owner, after all attachment stores
            assert t.r32(sp + 4) == ent
            publications.append(t.read(ent + 0x2ac, 76).hex())
            ret(uc)
        elif address == 0x4be5b0:
            assert t.r32(sp + 4) == current['tag']
            tag_text = t.alloc(32)
            t.write(tag_text, b'tag_weapon_left\0')
            ret(uc, tag_text)
        elif address == 0x539660:
            fmt = text_at(t.r32(sp + 4))
            message = fmt % (text_at(t.r32(sp + 8)), text_at(t.r32(sp + 12)))
            t.write(error_buffer, message.encode('latin1') + b'\0')
            ret(uc, error_buffer)
        elif address in (0x6303e0, 0x5bf5e0):
            errors.append(text_at(t.r32(sp + 8)))
            uc.reg_write(UC_X86_REG_EIP, SENTINEL)
            uc.emu_stop()

    t.uc.hook_add(UC_HOOK_CODE, hook)
    cases = [dict(slot=slot, mask=mask, argc=2, tag=10 + slot, lookup=900, entity_class=0, player=True)
             for slot in range(19) for mask in (0, 0x7ffff, 0xa5a5a5a5)]
    cases += [dict(slot=0, mask=0x7ffff, argc=1, tag=55, lookup=900, entity_class=0, player=True)]
    cases += [dict(slot=0, mask=0x7ffff, argc=2, tag=10, lookup=lookup, entity_class=0, player=True)
              for lookup in (0, 55, 902)]
    cases += [dict(slot=0, mask=0x7ffff, argc=2, tag=99, lookup=900, entity_class=0, player=True),
              dict(slot=0, mask=0x7ffff, argc=2, tag=10, lookup=900, entity_class=1, player=True),
              dict(slot=0, mask=0x7ffff, argc=2, tag=10, lookup=900, entity_class=0, player=False)]
    results = []
    for current in cases:
        t.write(ent, bytes(0x31c))
        t.w32(ent + 0x154, client if current['player'] else 0)
        t.w32(client + 0x18, 0x123456ff)
        t.write(client + 0x57ec, struct.pack('<H', 1000))
        models = list(range(1, 20)); models[current['slot']] = 42
        tags = list(range(10, 29))
        if current['argc'] == 1: tags[current['slot']] = 55
        t.write(ent + 0x2ac, struct.pack('<19H', *models))
        t.write(ent + 0x2d2, struct.pack('<19H', *tags))
        t.w32(ent + 0x180, current['mask'])
        releases.clear(); publications.clear(); errors.clear()
        t.call(0x844570, [current['entity_class'] << 16])
        succeeds = current['player'] and current['entity_class'] == 0 and current['lookup'] == 900 and (current['argc'] == 1 or current['tag'] == 10 + current['slot'])
        assert bool(publications) == succeeds
        assert bool(errors) != succeeds
        mutated = current['player'] and current['entity_class'] == 0
        assert t.r32(client + 0x18) == (0x1234567f if mutated else 0x123456ff)
        assert struct.unpack('<H', t.read(client + 0x57ec, 2))[0] == (0 if mutated else 1000)
        results.append(dict(**current, flags=t.r32(client + 0x18),
                            shield_tag=struct.unpack('<H', t.read(client + 0x57ec, 2))[0],
                            models=list(struct.unpack('<19H', t.read(ent + 0x2ac, 38))),
                            tags=list(struct.unpack('<19H', t.read(ent + 0x2d2, 38))),
                            final_mask=t.r32(ent + 0x180), releases=list(releases),
                            publications=list(publications), errors=list(errors)))
    with open(T6MP, 'rb') as source:
        digest = hashlib.file_digest(source, 'sha256').hexdigest()
    return dict(binary_sha256=digest, bodies=['00844570', '00844500', '00536800'], cases=results)


if __name__ == '__main__':
    result = run()
    if len(sys.argv) > 1:
        with open(sys.argv[1], 'w', encoding='utf-8') as output:
            json.dump(result, output, indent=2)
            output.write('\n')
    print(f"retail shield detach: {len(result['cases'])} complete original body transactions PASS; explicit owner boundaries")
