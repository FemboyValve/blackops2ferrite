#!/usr/bin/env python3
"""
Oracle for the sound / camera / screen-effect builtins (Docs/T6SoundFxPort.md): runs t6mp's own handlers (cdecl (scr_entref_t,
inst), Source/BlackOps2CSharp/Server/GSoundBuiltins.cs / GScreenEffects.cs) in unicorn on the player oracle's hand-built script stack and
game world (player_oracle.PlayerOracle: entities 0..23, clients 0..1, level.time 5000, the CEG tamper checks stubbed) and prints what each
leaves behind: the value pushed or the script error text, the bytes the handler changed in the watched memory (entities 0..23, clients 0..1)
and the server commands it sent (SV_GameSendServerCommand 006b2920 is hooked to record "c<client>:<text>"; no command is sent over a wire).
The C# suite `BlackOps2CSharpTests hud <install> mp_raid soundfxoracle` replays the same cases through the port and compares byte for byte
(Server/GSoundFxOracle.g.cs is this script's --emit-cs output).

Covered: the handlers whose whole effect is entity / playerState state, an entity event or a server command: setdepthoffield, viewkick,
setblur, setburn, starttanning / stopburning, startpoisoning / stoppoisoning, setdrawinfrared, setinfraredvision, useservervisionset, ghost,
setvisionsetforplayer, resetfov, the camera commands with vector parameters, playloopsound / stoploopsound / stopsounds. The handlers that
create temp entities or touch the sound / configstring systems are covered by the rig suite `soundfx`.

Usage: python Tools/soundfx_oracle.py [--t6mp PATH] [--list] [--emit-cs PATH]
"""
import argparse
import hashlib
import os
import random
import struct
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
from dvar_catalog import t6mp_image  # noqa: E402
import gsc_builtins_oracle as o  # noqa: E402
import player_oracle as po  # noqa: E402
from player_oracle import P, ent, cl  # noqa: E402

SV_GAME_SEND_SERVER_COMMAND = 0x6b2920

# playerState members (t6mp client offsets)
PS_ORIGIN = 0x28
PS_OTHER_FLAGS = 0x18
PS_EFLAGS, PS_EFLAGS2 = 0xfc, 0x100
PS_POISONED = 0x5e0
PS_DOF = 0x598
PS_LOOP = 0x20
ENT_EFLAGS, ENT_EFLAGS2 = 4, 8
ENT_MAXHEALTH = 0x1ac
ENT_CLIENTNUM = 0xf3
CL_DAMAGE_BLOOD, CL_DAMAGE_FROM = 0x56b4, 0x56b8

# entityState_s members (entity offsets)
ENT_LOOP_ID, ENT_LOOP_FADE, ENT_BROADCAST_TIME, ENT_SVFLAGS = 0x84, 0xee, 0xfc, 0xfa
ENT_EVENT_SEQ, ENT_EVENTS = 0xf0, 0xc0


class SoundFxOracle(po.PlayerOracle):
    def __init__(self):
        super().__init__()
        self.commands = []
        self.m.uc.hook_add(o.UC_HOOK_CODE, self._send, begin=SV_GAME_SEND_SERVER_COMMAND, end=SV_GAME_SEND_SERVER_COMMAND)

    def _send(self, uc, address, size, user):
        # SV_GameSendServerCommand(clientNum, type, text) (cdecl): recorded, not delivered.
        esp = uc.reg_read(o.UC_X86_REG_ESP)
        ret, client, kind, text = struct.unpack('<IiiI', uc.mem_read(esp, 16))
        if client == -1 or 0 <= client < 18:        # SV_GameSendServerCommand ignores any other client number (level.maxclients 18)
            self.commands.append((client, bytes(uc.mem_read(text, 0x400)).split(b'\0')[0].decode('latin1')))
        uc.reg_write(o.UC_X86_REG_ESP, esp + 4)
        uc.reg_write(o.UC_X86_REG_EIP, ret)

    def run_case(self, handler, entnum, vm_args, patches):
        self.commands = []
        result, changed = super().run_case(handler, entnum, vm_args, patches)
        sent = ' '.join('cmd:%d:%s' % (c, t.replace(' ', '\\x20')) for c, t in sorted(self.commands, key=lambda e: e[0]))
        return result, (changed + ' ' + sent).strip()


def cases():
    """(name, handler address, entity number, vm args [(kind, value)], patches)."""
    F, I, S, V = 'f', 'i', 's', 'v'
    out = []
    rnd = random.Random(0x50f)

    def add(name, handler, entnum, args=(), patches=()):
        out.append((name, handler, entnum, list(args), list(patches)))

    nan = float('nan')
    inf = float('inf')

    # setdepthoffield(nearStart, nearEnd, farStart, farEnd, nearBlur, farBlur): the grid of boundaries plus random draws.
    base = [0.0, 10.0, 100.0, 200.0, 6.0, 3.0]
    add('setdepthoffield', 0x008529c0, 0, [(F, v) for v in base])
    add('setdepthoffield', 0x008529c0, 100, [(F, v) for v in base])
    add('setdepthoffield', 0x008529c0, 0x10000, [(F, v) for v in base])
    pools = [(0.0, 5.0, -1.0, 20.0, 10.0, nan, -0.0), (10.0, 0.0, -2.0, 5.0, 10.0, 20.0, inf), (100.0, 5.0, -3.0, 0.0, 50.0, 150.0, nan),
             (200.0, 50.0, 0.0, -1.0, 100.0, 200.0, inf), (6.0, 4.0, 10.0, 3.9, 10.1, -1.0, 4.0000001), (3.0, 0.0, 6.0, 7.0, -1.0, 2.0, 1.0)]
    for i in range(6):
        for v in pools[i]:
            args = list(base)
            args[i] = v
            add('setdepthoffield', 0x008529c0, 0, [(F, x) for x in args])
    for _ in range(300):
        args = [rnd.choice(p) for p in pools]
        add('setdepthoffield', 0x008529c0, 0, [(F, x) for x in args])

    # viewkick(damage, origin): damage * maxHealth rounded to /100, damage_from = origin - parameter
    for mh in (0, 1, 100, 150, 2147483647, -100):
        for dmg in (0, 1, 49, 50, 51, 100, 1000, -1, -100, 2147483647, -2147483648):
            add('viewkick', 0x00852cb0, 0, [(I, dmg), (V, (1.0, -2.5, 300.25))],
                [P(ent(0, ENT_MAXHEALTH), 'i', mh), P(cl(0, PS_ORIGIN), '3f', 10.0, 20.5, -30.0)])
    add('viewkick', 0x00852cb0, 0, [(F, 12.0), (V, (0.0, 0.0, 0.0))], [P(ent(0, ENT_MAXHEALTH), 'i', 100)])
    add('viewkick', 0x00852cb0, 20, [(I, 10), (V, (0.0, 0.0, 0.0))], [P(ent(20, ENT_MAXHEALTH), 'i', 100)])
    add('viewkick', 0x00852cb0, 0x10000, [(I, 10), (V, (0.0, 0.0, 0.0))])

    # setblur(blur, seconds) and setburn(seconds): the command goes to the entity's number
    # (the blur value is printed with %f: the oracle's printf is Python's, which differs from the CRT's for NaN and for numbers above 17 digits)
    floats = [0.0, 0.5, 1.0, 2.0, 1.5, 0.001, 100.0, 4.0e6, -0.0, -0.5, -1.0]
    for blur in floats:
        for seconds in (0.0, 0.25, 2.0, 7.0, 1.0e6, 3.4e38, -1.0, nan):
            add('setblur', 0x00855b80, 0, [(F, blur), (F, seconds)])
    for seconds in floats:
        add('setburn', 0x0084ecd0, 0, [(F, seconds)])
        add('setburn', 0x0084ecd0, 1, [(F, seconds)])
    add('setblur', 0x00855b80, 20, [(F, 1.0), (F, 1.0)])
    add('setburn', 0x0084ecd0, 20, [(F, 1.0)])
    add('setburn', 0x0084ecd0, 100, [(F, 1.0)])
    add('setburn', 0x0084ecd0, 0, [(I, 3)])

    # flag setters: the playerState of a client, the entity state of anything else
    for entnum in (0, 20):
        for flags in (0, 0x200000, 0xffffffff, 0x20000000, 0xdfdfffff):
            patches = [P(cl(0, PS_EFLAGS2), 'I', flags), P(ent(20, ENT_EFLAGS2), 'I', flags), P(ent(0, ENT_EFLAGS2), 'I', flags)]
            add('starttanning', 0x0084ef70, entnum, patches=patches)
            add('stopburning', 0x0084f030, entnum, patches=patches)
            for v in (0, 1, -1, 7):
                add('setdrawinfrared', 0x00843180, entnum, [(I, v)], patches)
    add('starttanning', 0x0084ef70, 0x10000)
    add('setdrawinfrared', 0x00843180, 0x10000, [(I, 1)])
    for flags in (0, 0x1000, 0x800, 0x1800, 0xffffffff, 0xffffe7ff):
        patches = [P(cl(0, PS_OTHER_FLAGS), 'I', flags)]
        for v in (0, 1, 5):
            add('setinfraredvision', 0x00844d00, 0, [(I, v)], patches)
            add('useservervisionset', 0x00844c80, 0, [(I, v)], patches)
    add('setinfraredvision', 0x00844d00, 20, [(I, 1)])
    add('useservervisionset', 0x00844c80, 100, [(I, 1)])
    for poisoned in (0, 1, 5):
        patches = [P(cl(0, PS_POISONED), 'i', poisoned)]
        add('startpoisoning', 0x00850200, 0, patches=patches)
        add('stoppoisoning', 0x00850260, 0, patches=patches)
    add('startpoisoning', 0x00850200, 20)
    add('stoppoisoning', 0x00850260, 20)
    for flags in (0, 0x20, 0xffffffff):
        add('ghost', 0x0058cb00, 0, patches=[P(cl(0, PS_EFLAGS), 'I', flags), P(ent(0, ENT_EFLAGS), 'I', flags)])
        add('ghost', 0x0058cb00, 20, patches=[P(ent(20, ENT_EFLAGS), 'I', flags)])

    # setvisionsetforplayer(name [, seconds])
    for name in ('mpIntro', '', 'a_very_long_vision_set_name_that_goes_on'):
        add('setvisionsetforplayer', 0x00844bb0, 0, [(S, name)])
        for seconds in (0.0, 0.5, 2.5, 1.0, 1e6, -3.0, 1e10, 3.4e38, nan, 0.0009999):
            add('setvisionsetforplayer', 0x00844bb0, 0, [(S, name), (F, seconds)])
        add('setvisionsetforplayer', 0x00844bb0, 0, [(S, name), (F, 1.0), (I, 1)])
    add('setvisionsetforplayer', 0x00844bb0, 20, [(S, 'x')])
    add('setvisionsetforplayer', 0x00844bb0, 1, [(S, 'x'), (F, 2.0)], [P(ent(1, ENT_CLIENTNUM), 'B', 1)])

    # resetfov: no entity check, the command goes to the reference's number
    for entnum in (0, 1, 5, 20, 100):
        add('resetfov', 0x00845240, entnum)

    # the camera commands with vector parameters
    vecs = [(1.0, 2.0, 3.0), (0.0, 0.0, 0.0), (-1.5, 1e6, 3.4e5), (0.1, 0.2, 0.30000001)]
    add('cameraactivate', 0x00822970, 0, [(I, 1)])
    add('cameraactivate', 0x00822970, 0, [(I, 0)])
    add('cameraactivate', 0x00822970, 1, [(I, 7)], [P(ent(1, ENT_CLIENTNUM), 'B', 1)])
    add('cameraactivate', 0x00822970, 20, [(I, 1)])
    for a in vecs:
        add('camerasetposition', 0x00822a00, 0, [(V, a)])
        add('camerasetlookat', 0x00822b80, 0, [(V, a)])
        for b in vecs:
            add('camerasetposition', 0x00822a00, 0, [(V, a), (V, b)])
        add('camerasetposition', 0x00822a00, 0, [(V, a), (F, 3.0)])
    add('camerasetlookat', 0x00822b80, 0)
    add('camerasetlookat', 0x00822b80, 1, patches=[P(ent(1, ENT_CLIENTNUM), 'B', 1)])
    add('camerasetposition', 0x00822a00, 20, [(V, (1.0, 2.0, 3.0))])

    # playloopsound(alias [, fade]) / stoploopsound([fade]) / stopsounds()
    for alias in ('loop_a', '', 'MIXED_Case'):
        for flags in (0, 1, 0xff):
            add('playloopsound', 0x0084a270, 20, [(S, alias)], [P(ent(20, ENT_SVFLAGS), 'B', flags)])
        for fade in (0.0, 0.5, 2.5, 32.0, 32.0001, 33.0, -0.1, -0.0, 1.0e-4, 3.4e5, nan):
            add('playloopsound', 0x0084a270, 20, [(S, alias), (F, fade)], [P(ent(20, ENT_SVFLAGS), 'B', 1)])
    add('playloopsound', 0x0084a270, 20, [(S, 'loop_a'), (F, 1.0), (I, 1)])
    add('playloopsound', 0x0084a270, 0x10000, [(S, 'loop_a')])
    add('playloopsound', 0x0084a270, 0, [(S, 'loop_a'), (F, 2.0)])
    for fade in (0.0, 0.5, 2.5, 32.0, 32.0001, 33.0, -0.1, 1.0e-4, 3.4e5, nan):
        add('stoploopsound', 0x0084a340, 20, [(F, fade)], [P(ent(20, ENT_LOOP_ID), 'I', 0x1234), P(ent(20, ENT_LOOP_FADE), 'H', 77)])
    add('stoploopsound', 0x0084a340, 20, [], [P(ent(20, ENT_LOOP_ID), 'I', 0x1234), P(ent(20, ENT_LOOP_FADE), 'H', 77)])
    add('stoploopsound', 0x0084a340, 0x10000)
    for flags in (0, 1, 0xff):
        for seq in (0, 1, 3, 255):
            add('stopsounds', 0x0084a400, 20, patches=[P(ent(20, ENT_SVFLAGS), 'B', flags), P(ent(20, ENT_EVENT_SEQ), 'H', seq)])
            add('stopsounds', 0x0084a400, 0, patches=[P(ent(0, ENT_SVFLAGS), 'B', flags), P(cl(0, po.PS_UNPREDICTABLE_SEQ), 'h', seq)])
    add('stopsounds', 0x0084a400, 0x10000)
    return out


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--t6mp', default=os.environ.get('T6MP_EXE', r'E:\GudStuff\t6mp.exe'))
    ap.add_argument('--list', action='store_true')
    ap.add_argument('--emit-cs', default=None)
    a = ap.parse_args()
    t6mp_image.load(a.t6mp)
    oracle = SoundFxOracle()
    lines, rows = [], []
    for name, handler, entnum, args, patches in cases():
        try:
            result, changed = oracle.run_case(handler, entnum, args, patches)
        except Exception as e:
            from unicorn.x86_const import UC_X86_REG_EIP
            print('CASE FAILED', name, hex(handler), entnum, args, 'eip', hex(oracle.m.uc.reg_read(UC_X86_REG_EIP)), e)
            raise
        patch_text = ' '.join('%x:%s' % (addr, ('#' + data.name) if isinstance(data, po.Const) else data.hex()) for addr, data in patches)
        lines.append('%s(%s) ent=%d [%s] -> %s | %s' % (name, ', '.join(o.fmt_arg(k, v) for k, v in args), entnum, patch_text, result, changed))
        rows.append((name, handler, entnum, [o.arg_token(k, v) for k, v in args], patch_text, result, changed))
    if a.list:
        print('\n'.join(lines))
    digest = hashlib.sha1('\n'.join(lines).encode()).hexdigest()
    print('soundfx %d cases sha1 %s' % (len(lines), digest))
    if a.emit_cs:
        out = ['// <auto-generated>',
               "// Tools/soundfx_oracle.py --emit-cs: t6mp's own sound / screen-effect handlers on these parameters and worlds (unicorn).",
               '// Do not edit; regenerate.',
               '// </auto-generated>',
               'namespace T6.Game;',
               '',
               'internal static class SoundFxOracle',
               '{',
               '    public const string Sha1 = "%s";' % digest,
               '',
               '    /// <summary>(builtin, handler, entity number, arguments, patches "address:hex ..." applied to the base world, result, changed '
               'bytes "address:hex ..." and the commands sent "cmd:client:text").</summary>',
               '    public static readonly (string Name, uint Handler, int Entity, string[] Args, string Patches, string Result, string Changed)[] Cases =',
               '    [']
        for name, handler, entnum, args, patch_text, result, changed in rows:
            out.append('        (%s, 0x%08x, %d, [%s], "%s", %s, %s),' % (o.cs_literal(name), handler, entnum,
                                                                        ', '.join(o.cs_literal(x) for x in args), patch_text,
                                                                        o.cs_literal(result), o.cs_literal(changed)))
        out += ['    ];', '}']
        open(a.emit_cs, 'w', encoding='utf-8', newline='\n').write('\n'.join(out) + '\n')


if __name__ == '__main__':
    main()
