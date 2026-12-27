#!/usr/bin/env python3
"""
Generates Source/T6Content/LuiCod/DvarCatalog.g.cs: the retail client's boot-time dvar registrations.

Evidence
  * t6mp.exe (the unwrapped retail client, --t6mp): its boot is emulated (dvar_catalog.boot: WinMain's calls in order,
    every function that registers or sets dvars entered, the rest stubbed); every Dvar_RegisterVariant call is recorded
    with the exact value / domain words t6mp hands over, every inlined registration is read from the new s_dvarPool
    slot, every dvar setter call is recorded. One C# method per retail function, in retail call order.
  * CoDMPServer_s_PC.exe + its map (--server / --map): the two boot functions whose t6mp bodies are encrypted (Steam
    CEG protected calls 00518c70 BG_RegisterDvars, 00607d40 LiveStats_Init) come from the server compile of the same
    functions; their plain t6mp callees (Jump_RegisterDvars, Perks_RegisterDvars, ...) come from t6mp again.
  * the BlackOps2 reference (--reference): retail function names (the server's decompiled bodies, by the dvar names
    each function registers) where t6mp itself has no symbols.
Machine-dependent registrations (display modes, sound devices, CPU count, paths, configure.csv) are not generated:
the boot calls the hand transcriptions in Dvars.Boot.cs, which read the host's hardware facts.

Usage: python Tools/generate_dvar_catalog.py [--t6mp PATH] [--server PATH] [--map PATH] [--reference DIR]
                                             [--cache DIR] [--out FILE] [--report FILE]
"""
import argparse
import bisect
import glob
import os
import re
import struct
import sys
from collections import Counter, OrderedDict

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
from dvar_catalog import boot, server_emu, t6mp_image, t6mp_static  # noqa: E402

PLUGIN = os.path.dirname(HERE)

# The Dvars fields other code reads (Dvars.Registrations.cs): a registration of one of these names stores its result.
HANDLE_FIELDS = {n: n for n in (
    'developer', 'lui_checksum_enabled', 'lui_error_report', 'lui_error_report_delay', 'lui_timescale', 'lui_disable_blur',
    'ui_mapname', 'ui_gametype', 'ui_errorTitle', 'ui_errorMessage', 'ui_errorMessageDebug', 'r_fontResolution',
    'loc_language', 'splitscreen_playerCount', 'ls_status', 'ls_gametype', 'ls_mapname', 'ls_maplocation',
    'ls_demotitle')}
HANDLE_FIELDS['sv_cheats'] = 'dvar_cheats'

# t6mp functions the reference names (t6mp address banners / citations in Game/Client/Executable and docs) or whose
# retail name follows from the server compile's call structure (the same callees in the same order).
CURATED = {
    0x45d6f0: 'Dvar_Init',                    # WinMain 0055d7c8 (client_main.cpp: Dvar_Init after SL_Init)
    0x52f770: 'Live_Base_Init',               # client_main.cpp: t6mp 0052f770 Live_Base_Init
    0x5cd100: 'LiveSteam_Init',               # live_steam_client.cpp: t6mp 005cd100
    0x563ad0: 'Com_Init',                     # client_com_init.cpp: t6mp 0x563AD0
    0x88d620: 'Com_Init_Try_Block_Function',  # client_com_init.cpp: t6mp 0x88D620 (server 00669d90)
    0x69c8d0: 'IK_InitSystem',                # try body 0088d65e (server Com_Init_Try_Block_Function order)
    0x540050: 'SND_Init',                     # snd_init_client.cpp: t6mp 00540050
    0x717f40: 'R_RegisterDvars',              # render_thread.cpp: R_RegisterDvars 00717f40
    0x4c54c0: 'FS_InitFilesystem',            # server order: FS_InitFilesystem -> SEH_InitLanguage, FS_Startup
    0x500d80: 'FS_Startup',
    0x6fa7f0: 'SEH_InitLanguage',
    0x598280: 'Com_SetRecommended',           # client_com_init.cpp: t6mp 00598280
    0x6b8cf0: 'ScrPlace_Init',                # cl_scrn_client.cpp: t6mp 006b8cf0
    0x533b40: 'CL_InitOnceForAllClients',     # server order: Con_Init, CL_InitInput, UI_EmblemRegisterCmds, ...
    0x625630: 'Con_Init',                     # server Con_Init + its tail call Con_OneTimeInit in one t6mp body
    0x693aa0: 'CL_RegisterCommands',          # cl_party_local.cpp: t6mp 00693aa0 entry
    0x587100: 'Flame_Init_Sources',
    0x45c960: 'Ragdoll_Register',
    0x4336a0: 'Scr_Init',
    0x5b4430: 'CL_Init',                      # client_com_init.cpp: t6mp 005b4430 CL_Init
    0x641600: 'CG_SndGameReset',              # client_com_init.cpp: t6mp 00641600
    0x7369e0: 'R_Init',                       # render_thread.cpp: t6mp 007369e0
    0x630dc0: 'Live_Init',
    0x5318b0: 'Netchan_Init',
    0x4316a0: 'CL_StartHunkUsers',            # client_com_init.cpp: t6mp 004316a0
    0x5e05e0: 'CL_InitUI',                    # cl_ui_client.cpp: t6mp 005e05e0
    0x5010c0: 'UI_InitOnceForAllClients',
    0x594e60: 'UI_Project_RegisterDvars',
    0x611380: 'CG_RegisterDvars_Project',
    0x5c1f70: 'CG_RegisterDvars',
    0x5edcb0: 'Voice_Init',                   # client_com_init.cpp: Voice_Init (005edcb0)
    0x63a080: 'CL_NET_Init',                  # cl_live_base_client.cpp: t6mp 0063a080
    0x8d86b0: 'Sys_RegisterInfoDvars',        # client_com_init.cpp: t6mp 008d86b0
    0x52a630: 'CG_RegisterScoreboardDvars',   # the MP scoreboard colours (server CG_RegisterScoreboardDvars 00473410)
    0x5f30d0: 'CG_ViewRegisterDvars',         # server CG_ViewRegisterDvars with its callee CG_KillcamRegisterDvars inlined
    0x593d50: 'CG_SetupSplitscreenDvars',     # server CG_RegisterDvars_Project's CG_SetupSplitscreenDvars call
    0x59d8d0: 'Con_InitChannels',             # client_main.cpp: WinMain's Con_InitChannels (con_gameMsgWindow%dFilter)
    0x49f300: 'DB_LoadXAssets',               # cl_ui_client.cpp: t6mp 0049f300 DB_LoadXAssets
    0x649f20: 'CL_Client_InitFrontendXAssets_desc',   # cl_ui_client.cpp: t6mp 00649f20 (descriptive)
    0x7ecc40: 'AllocatePerLocalClientMemory',  # lui_cod_functions_hud.cpp: t6mp 007ecc40
    0x66cfd0: 'Com_UnloadFrontEnd',           # cl_map_client.cpp: t6mp 0066cfd0
    0x557850: 'Live_Base_RegisterChallengeDvars_desc',   # laggedDamageTagThreshold, challengeResponse*, lanChallengeResponse
    0x7fc640: 'DB_RegisterGumpDvars_desc',    # gump_name0..3, restore_gump_name
    0x57f7d0: 'WebM_RegisterActivityDvars_desc',
    0x69bb60: 'WebM_Init_desc',               # livestreamcontrollerneeded, webm_render_* / webm_*
    0x61a700: 'YouTube_RegisterDvars_desc',
    0x64ec30: 'LiveVideo_RegisterDvars_desc', # liveVideoURL*
    0x5cdf90: 'Content_Init_desc',            # Content_RegisterContentDvars, then UI_LoadMaps
    0x6299c0: 'CL_InitInputDevices_desc',
    0x413ba0: 'IN_Init',                      # in_mouse (win_input_client.cpp: IN_Init registers in_mouse)
    0x570090: 'CL_GamepadRegisterDvars_desc', # gpad_*
    0x6590d0: 'Com_SetVersion_desc',          # the version banner
    0x535cf0: 'Emblem_RegisterDvars_desc',    # allEmblemsUnlocked, allEmblemsPurchased, checkEmblemForRank, tu6_hideDLCImages
    0x651a50: 'Com_LoadFrontEnd_desc',
    0x4f91b0: 'FreePerLocalClientMemory_desc',
    0x51f880: 'DB_InitFrontendXAssets',       # T6FrontEndScope.md: DB_InitFrontendXAssets 0051f880
}

# Hand transcriptions (Dvars.Boot.cs) and the boot steps the host runs (IDvarBootHost), by the name boot.HAND gives.
HAND_METHODS = {'SEH_UpdateLanguageInfo': 'SEH_UpdateLanguageInfo_Dvars', 'R_BringUpGameWindow': 'R_BringUpGameWindow_Dvars', 'SND_InitAfterGlobals': 'SND_InitAfterGlobals_Dvars',
                'FS_RegisterDvars': 'FS_RegisterDvars', 'Com_SetRecommended': 'Com_SetRecommended_Dvars',
                'Sys_CheckHardwareChanged': 'Sys_CheckHardwareChanged_Dvars',
                'Com_Init_DisplayDvars': 'Com_Init_DisplayDvars'}
# Registrations replaced by a hand transcription (the value or the count depends on the machine).
GROUPS = [(re.compile(rb'r_smp_worker_thread\d+$'), 'R_RegisterDvars_WorkerThreads')]
VALUE_OVERRIDE = {
    'r_smp_worker_threads': 'R_GetWorkerThreadCount()',
    # Working reconstruction BG/bg_misc.cpp: actual sSessionModeState bit0x10.
    # The extraction boots the dedicated image in MP; its observed zero is not
    # the Zombies default. Preserve this branch in generated catalogues.
    'tu13_zm_check_traversal_max_z': '(BootHost.SessionModeState & 0x10) != 0 ? 24f : 0f',
    'vehicle_riding': '(BootHost.SessionModeState & 0x10) != 0',
    # Party_Init: t6zm 004df931 registers party_maxplayers with default 8 (t6mp 18), domain [1, 19].
    'party_maxplayers': '(BootHost.SessionModeState & 0x10) != 0 ? 8 : 18',
    # AimTarget_RegisterDvars (CG_Init): t6mp 00793d80 registers it true, t6zm 007919a6 `push 0` false.
    'tu7_aim_assist_workaround_enabled': '!LuiCodEngine.Current.ModeProfile.IsZombies',
    # AimAssist_RegisterDvars (CG_Init): t6zm 0066f750 differs from t6mp 004e04a0 in three defaults.
    'aim_target_closest_first': 'LuiCodEngine.Current.ModeProfile.IsZombies',      # t6zm `push 1`
    'aim_autoaim_enabled': 'LuiCodEngine.Current.ModeProfile.IsZombies',           # t6zm `push 1`
    'aim_automelee_range': 'LuiCodEngine.Current.ModeProfile.IsZombies ? 120.0f : 1e+02f',   # t6zm 0066feb0 [00c2b17c]
}
# Setter calls whose value comes from the machine / the install: (function, dvar) -> C# statement.
OP_OVERRIDE = {('SEH_InitLanguage', b'loc_language'): 'Dvar_SetIntFromSource(loc_language, BootHost.LanguageIndex, DvarSetSource.Internal);',
               ('SEH_InitLanguage', b'language'): 'Dvar_SetStringFromSource(Dvar_FindVar("language"u8), BootHost.LanguageName);'}


# ---------------------------------------------------------------------------------------------------------------------
# Reference names
# ---------------------------------------------------------------------------------------------------------------------

def reference_name_index(reference):
    """{dvar name (lowercase): [retail function names]} from the reference's decompiled registration call sites."""
    banner = re.compile(r'^// ===== ([0-9a-fA-F]+): (\S+)', re.M)
    call = re.compile(r'\b_?Dvar_Register\w*\s*\(\s*(?:\(char \*\))?"([A-Za-z0-9_]+)"')
    index = {}
    for root in ('Engine/Modules', 'Game/Client/Modules', 'Game/Server/Modules'):
        for path in glob.glob(os.path.join(reference, root, '**', '*.cpp'), recursive=True):
            text = open(path, encoding='latin1').read()
            marks = [(m.start(), m.group(2)) for m in banner.finditer(text)]
            pos = [p for p, _ in marks]
            for m in call.finditer(text):
                i = bisect.bisect_right(pos, m.start()) - 1
                if i >= 0:
                    index.setdefault(m.group(1).lower(), []).append(marks[i][1])
    return index


# ---------------------------------------------------------------------------------------------------------------------
# The call tree
# ---------------------------------------------------------------------------------------------------------------------

class Func:
    def __init__(self, key, address, origin):
        self.key = key                # t6mp address, or ('server', name)
        self.address = address        # t6mp address (None for a server-only function)
        self.origin = origin          # 't6mp' / 'server'
        self.items = []               # ('reg', ev) / ('call', key) / ('op', ev) / ('hand', kind, name, args, strs)
        self.name = None
        self.server_address = None
        self.faults = []


def build_tree(events):
    funcs = OrderedDict()
    roots = []
    stack = []
    for e in events:
        if e[0] == 'ROOT':
            f = funcs.setdefault(e[1], Func(e[1], e[1], 't6mp'))
            roots.append(e[1])
            stack = [(f, True)]
            continue
        if not stack:
            continue
        top, recording = stack[-1]
        if e[0] == 'ENTER':
            first = e[1] not in funcs
            f = funcs.setdefault(e[1], Func(e[1], e[1], 't6mp'))
            if recording:
                top.items.append(('call', e[1]))
            stack.append((f, first))
        elif e[0] == 'LEAVE':
            if len(stack) > 1:
                stack.pop()
        elif not recording:
            continue
        elif e[0] in ('REG', 'INLINEREG'):
            top.items.append(('reg', e))
        elif e[0] == 'DVAROP':
            top.items.append(('op', e))
        elif e[0] == 'HAND':
            top.items.append(('hand', e[1][0], e[1][1], e[3], e[4]))
        elif e[0] == 'FAULT':
            top.faults.append(e[1])
    return funcs, roots


def has_content(funcs, key, memo):
    if key in memo:
        return memo[key]
    memo[key] = False
    r = any(it[0] in ('reg', 'op', 'hand') or (it[0] == 'call' and has_content(funcs, it[1], memo))
            for it in funcs[key].items)
    memo[key] = r
    return r


# ---------------------------------------------------------------------------------------------------------------------
# C# emission
# ---------------------------------------------------------------------------------------------------------------------

def f32(bits):
    """An exact C# float literal for the float32 bits."""
    v = struct.unpack('<f', struct.pack('<I', bits))[0]
    if v != v or v in (float('inf'), float('-inf')) or (v == 0 and bits != 0):
        return 'BitConverter.UInt32BitsToSingle(0x%08xu)' % bits
    if bits == 0x7f7fffff:
        return 'float.MaxValue'
    if bits == 0xff7fffff:
        return '-float.MaxValue'
    for p in range(1, 10):
        s = '%.*g' % (p, v)
        try:
            same = struct.unpack('<I', struct.pack('<f', float(s)))[0] == bits
        except OverflowError:
            same = False
        if same:
            if 'e' not in s and '.' not in s and 'inf' not in s:
                s += '.0'
            return s + 'f'
    raise ValueError(bits)


def u8lit(b):
    if b is None:
        return 'default'
    if all(32 <= c < 127 for c in b):
        return '"%s"u8' % b.decode('ascii').replace('\\', '\\\\').replace('"', '\\"')
    if all(c < 128 for c in b):
        esc = ''.join(ch if 32 <= ord(ch) < 127 and ch not in '\\"' else '\\u%04x' % ord(ch) for ch in b.decode('ascii'))
        return '"%s"u8' % esc
    return 'new byte[] { %s }' % ', '.join('0x%02x' % c for c in b)


def strlit(b):
    if b is None:
        return 'null'
    s = b.decode('latin1')
    return '"%s"' % ''.join(ch if 32 <= ord(ch) < 127 and ch not in '\\"' else '\\u%04x' % ord(ch) for ch in s)


TYPE_NAMES = {1: 'Bool', 2: 'Float', 3: 'Float2', 4: 'Float3', 5: 'Float4', 6: 'Int', 7: 'Enum', 8: 'String',
              9: 'Color', 10: 'Int64', 11: 'LinearColorRgb', 12: 'ColorXyz'}


class Emitter:
    def __init__(self):
        self.enum_fields = OrderedDict()   # tuple(strings) -> field name
        self.out = []

    def enum_field(self, name, strings):
        key = tuple(strings)
        if key not in self.enum_fields:
            self.enum_fields[key] = 's_enum_' + re.sub(r'[^A-Za-z0-9_]', '_', name)
        return self.enum_fields[key]

    def registration(self, e, server_origin=False):
        kind = e[0]
        name, typ, flags, desc = e[1], e[2], e[3], (b'' if server_origin else e[4])
        value, domain = e[5], e[6]
        strings = e[7] if kind == 'REG' else None
        sval = e[8]
        w = struct.unpack('<4I', value)
        d = struct.unpack('<4I', domain)
        n = u8lit(name)
        ds = strlit(desc)
        nm = (name or b'').decode('latin1')
        if nm in VALUE_OVERRIDE:
            vexpr = VALUE_OVERRIDE[nm]
        else:
            vexpr = None
        if typ == 1:
            call = 'Dvar_RegisterBool(%s, %s, 0x%x, %s)' % (n, vexpr or ('true' if (w[0] & 0xff) else 'false'), flags, ds)
        elif typ == 2:
            call = 'Dvar_RegisterFloat(%s, %s, %s, %s, 0x%x, %s)' % (n, vexpr or f32(w[0]), f32(d[0]), f32(d[1]), flags, ds)
        elif typ == 6:
            call = 'Dvar_RegisterInt(%s, %s, %d, %d, 0x%x, %s)' % (n, vexpr or str(struct.unpack('<i', value[:4])[0]),
                                                                  struct.unpack('<i', domain[:4])[0],
                                                                  struct.unpack('<i', domain[4:8])[0], flags, ds)
        elif typ == 7:
            if strings is None:
                raise ValueError('enum %s without its list' % nm)
            call = 'Dvar_RegisterEnum(%s, %s, %d, 0x%x, %s)' % (n, self.enum_field(nm, strings),
                                                                 struct.unpack('<i', value[:4])[0], flags, ds)
        elif typ == 8:
            call = 'Dvar_RegisterString(%s, %s, 0x%x, %s)' % (n, u8lit(sval if sval is not None else b''), flags, ds)
        elif typ == 9:
            call = 'Dvar_RegisterColorPacked(%s, 0x%08xu, 0x%x, %s)' % (n, w[0], flags, ds)
        elif typ in (3, 4, 5, 11, 12):
            comps = {3: 2, 4: 3, 5: 4, 11: 3, 12: 3}[typ]
            vs = [f32(w[i]) if i < comps else '0f' for i in range(4)]
            call = 'Dvar_RegisterVector(%s, DvarType.%s, %s, %s, %s, 0x%x, %s)' % (
                n, TYPE_NAMES[typ], ', '.join(vs), f32(d[0]), f32(d[1]), flags, ds)
        elif typ == 10:
            q = struct.unpack('<qqq', value[:8] + domain)
            call = 'Dvar_RegisterInt64(%s, %dL, %dL, %dL, 0x%x, %s)' % (n, q[0], q[1], q[2], flags, ds)
        else:
            raise ValueError('dvar %s: type %d' % (nm, typ))
        if nm in HANDLE_FIELDS:
            return '%s = %s;' % (HANDLE_FIELDS[nm], call)
        return call + ';'

    def dvarop(self, e):
        _, kind, name, args, sval, _ = e
        if name is None:
            return '// %s on a NULL dvar (no effect)' % kind
        dv = 'Dvar_FindVar(%s)' % u8lit(name)
        src = {0: 'DvarSetSource.Internal', 1: 'DvarSetSource.External', 2: 'DvarSetSource.Script',
               3: 'DvarSetSource.Devgui'}
        if kind == 'Dvar_SetBool':
            return 'Dvar_SetBoolFromSource(%s, %s, DvarSetSource.Internal);' % (dv, 'true' if args[1] & 0xff else 'false')
        if kind == 'Dvar_SetInt':
            return 'Dvar_SetIntFromSource(%s, %d, DvarSetSource.Internal);' % (dv, struct.unpack('<i', struct.pack('<I', args[1]))[0])
        if kind == 'Dvar_SetIntFromSource':
            return 'Dvar_SetIntFromSource(%s, %d, %s);' % (dv, struct.unpack('<i', struct.pack('<I', args[1]))[0], src[args[2]])
        if kind == 'Dvar_SetFloat':
            return 'Dvar_SetFloatFromSource(%s, %s, DvarSetSource.Internal);' % (dv, f32(args[1]))
        if kind == 'Dvar_SetFloatFromSource':
            return 'Dvar_SetFloatFromSource(%s, %s, %s);' % (dv, f32(args[1]), src[args[2]])
        if kind == 'Dvar_SetStringFromSource':
            return 'Dvar_SetStringFromSource(%s, %s);' % (dv, u8lit(sval if sval is not None else b''))
        raise ValueError(kind)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--t6mp', default=os.environ.get('T6MP_EXE', r'C:\Users\USER\Downloads\t6mp.exe'))
    ap.add_argument('--server', default=r'E:\GitHub\BlackOps2\Retail\CoDMPServer_s_PC.exe')
    ap.add_argument('--map', default=r'E:\GitHub\BlackOps2\Retail\CoDMPServer_s_PC.map')
    ap.add_argument('--reference', default=r'E:\GitHub\BlackOps2')
    ap.add_argument('--cache', default=os.path.join(os.environ.get('TEMP', '/tmp'), 't6_dvar_catalog'))
    ap.add_argument('--out', default=os.path.join(PLUGIN, 'Source', 'T6Content', 'LuiCod', 'DvarCatalog.g.cs'))
    ap.add_argument('--report', default=None)
    a = ap.parse_args()
    os.makedirs(a.cache, exist_ok=True)
    log = print

    events = boot.run(a.t6mp, a.cache, log)
    t6mp_image.load(a.t6mp)
    t6mp_static.load(a.cache)
    funcs, roots = build_tree(events)

    # --- the CEG-protected functions from the server compile -----------------------------------------------------
    server = server_emu.ServerImage(a.server, a.map)
    starts = t6mp_static.starts

    def t6mp_function_registering(name):
        """The t6mp function whose code pushes the name's string (its first registration)."""
        i = t6mp_image.IMG.find(name + b'\0')
        if i < 0:
            return None
        pat = b'\x68' + struct.pack('<I', t6mp_image.BASE + i)
        o = t6mp_image.IMG.find(pat)
        if o < 0 or t6mp_image.BASE + o >= t6mp_static.TEXT_END:
            return None
        return starts[bisect.bisect_right(starts, t6mp_image.BASE + o) - 1]

    report = []
    for key in list(funcs):
        for it in list(funcs[key].items):
            if it[0] == 'hand' and it[1] == 'ceg':
                sname = it[2]
                skey = ('server', sname)
                if skey in funcs:
                    continue
                sf = Func(skey, None, 'server')
                sf.name = sname
                sf.server_address = server.fn[sname]
                for e in server.emulate(sname):
                    if e[0] == 'REG':
                        sf.items.append(('reg', ('REG',) + e[1:] + ((),)))
                    elif e[0] == 'EXT':
                        callee = e[1]
                        if callee in ('LiveStats_SetupStates', 'BG_UnlockableItemsInit'):
                            sf.items.append(('hand', 'step', callee, (), []))
                            continue
                        sub = server.emulate(callee)
                        subregs = [x for x in sub if x[0] == 'REG']
                        if not subregs:
                            continue
                        t = t6mp_function_registering(subregs[0][1])
                        if t is None:
                            report.append('server %s -> %s: no plain t6mp body; server registrations used' % (sname, callee))
                            cf = Func(('server', callee), None, 'server')
                            cf.name = callee
                            cf.server_address = server.fn[callee]
                            cf.items = [('reg', ('REG',) + x[1:] + ((),)) for x in subregs]
                            funcs[cf.key] = cf
                            sf.items.append(('call', cf.key))
                            continue
                        if t not in funcs:
                            f = Func(t, t, 't6mp')
                            f.name = callee
                            f.server_address = server.fn[callee]
                            sub_ev = boot.emulate_function(a.t6mp, a.cache, t)
                            sub_funcs, _ = build_tree([('ROOT', t)] + sub_ev)
                            f.items = sub_funcs[t].items
                            tn = [x[1] for x in sub_ev if x[0] in ('REG', 'INLINEREG')]
                            sn = [x[1] for x in subregs]
                            if not tn:
                                # the plain t6mp body did not run on its own: the server compile's registrations
                                report.append('%s: t6mp %08x registered nothing on its own; server registrations used'
                                              % (callee, t))
                                f = Func(('server', callee), None, 'server')
                                f.name = callee
                                f.server_address = server.fn[callee]
                                f.items = [('reg', ('REG',) + x[1:] + ((),)) for x in subregs]
                                funcs[f.key] = f
                                sf.items.append(('call', f.key))
                                continue
                            if tn != sn:
                                report.append('%s: t6mp %08x registers %d names, server %d; t6mp used' %
                                              (callee, t, len(tn), len(sn)))
                            funcs[t] = f
                        sf.items.append(('call', t))
                funcs[skey] = sf

    # --- names ----------------------------------------------------------------------------------------------------
    index = reference_name_index(a.reference)
    used = Counter()
    for key, f in funcs.items():
        if f.name:
            continue
        if f.address in CURATED:
            f.name = CURATED[f.address]
        else:
            votes = Counter()
            for it in f.items:
                if it[0] == 'reg' and it[1][1]:
                    for n in set(index.get(it[1][1].decode('latin1').lower(), [])):
                        votes[n] += 1
            regs = sum(1 for it in f.items if it[0] == 'reg')
            if votes and votes.most_common(1)[0][1] * 2 >= regs:
                f.name = votes.most_common(1)[0][0]
            else:
                f.name = 'Sub_%08x_desc' % f.address
        if f.server_address is None and f.name in server.fn:
            f.server_address = server.fn[f.name]
    for f in funcs.values():
        used[f.name] += 1
    for f in funcs.values():
        if used[f.name] > 1 and f.address is not None:
            f.name = '%s_%08x' % (f.name, f.address)

    # --- emission -------------------------------------------------------------------------------------------------
    memo = {}
    for k in list(funcs):
        has_content(funcs, k, memo)
    em = Emitter()
    order = []
    seen = set()

    def visit(k):
        if k in seen or not memo.get(k):
            return
        seen.add(k)
        order.append(k)
        for it in funcs[k].items:
            if it[0] == 'call':
                visit(it[1])
            elif it[0] == 'hand' and it[1] == 'ceg':
                visit(('server', it[2]))
    for r in roots:
        visit(r)

    body = []
    total = Counter()
    for k in order:
        f = funcs[k]
        body.append('')
        body.append('    // ' + '-' * 113)
        where = []
        if f.address is not None:
            where.append('t6mp %08x' % f.address)
        if f.server_address is not None:
            where.append('server %08x' % f.server_address)
        src = 'the server compile (the t6mp body is CEG-encrypted)' if f.origin == 'server' else 't6mp'
        body.append('    // %s: %s. Registrations from %s.' % (', '.join(where), f.name, src))
        if f.faults:
            body.append('    // (the emulated body stopped early after its registrations: %s)' % '; '.join(sorted(set(f.faults))))
        body.append('    // ' + '-' * 113)
        body.append('    internal void %s()' % f.name)
        body.append('    {')
        group_done = set()
        items = f.items
        skip_until_hwprofile = False
        display_block = False
        for idx, it in enumerate(items):
            if it[0] == 'reg':
                e = it[1]
                g = next((gname for rx, gname in GROUPS if rx.match(e[1] or b'')), None)
                if g:
                    if g not in group_done:
                        group_done.add(g)
                        body.append('        %s();' % g)
                    continue
                body.append('        ' + em.registration(e, f.origin == 'server'))
                total[f.name] += 1
            elif it[0] == 'call':
                if memo.get(it[1]):
                    body.append('        %s();' % funcs[it[1]].name)
            elif it[0] == 'op':
                if (f.name, it[1][2]) in OP_OVERRIDE:
                    body.append('        ' + OP_OVERRIDE[(f.name, it[1][2])])
                    continue
                if display_block and it[1][2] in (b'hiDef', b'wideScreen'):
                    continue   # part of Com_Init_DisplayDvars
                body.append('        ' + em.dvarop(it[1]))
            elif it[0] == 'hand':
                kind, name, args, strs = it[1], it[2], it[3], it[4]
                if kind == 'ceg':
                    body.append('        %s();   // t6mp: a CEG-protected call' % name)
                elif kind == 'hand':
                    body.append('        %s();' % HAND_METHODS[name])
                    if name == 'Com_Init_DisplayDvars':
                        display_block = True
                elif name == 'Cbuf_AddText':
                    text = strs[1] if strs and strs[1] is not None else None
                    if text is None:
                        # a formatted text (va): the emulation recorded the format; the startup configs group handles it
                        text = b''
                    if text.startswith(b'exec default_mp.cfg'):
                        # t6mp 0088d717..0088d7cd, the startup configs: the host runs them (controls-language probe)
                        body.append('        BootHost.ExecStartupConfigs();')
                        skip_until_hwprofile = True
                        continue
                    if skip_until_hwprofile:
                        continue
                    if re.match(rb'exec default_(480|720)p\.cfg', text):
                        continue   # part of Com_Init_DisplayDvars
                    body.append('        BootHost.Cbuf_AddText(%d, %s);' % (struct.unpack('<i', struct.pack('<I', args[0]))[0], u8lit(text)))
                elif name == 'Cbuf_Execute':
                    if skip_until_hwprofile:
                        continue
                    body.append('        BootHost.Cbuf_Execute();')
                else:
                    if name == 'InitHardwareProfile':
                        skip_until_hwprofile = False
                    body.append('        BootHost.%s();' % name)
        body.append('    }')

    # entry points the host calls (LuiCodHost): WinMain's registering calls after Dvar_Init (which the Dvars constructor
    # runs), and Com_Init's statements after CL_StartHunkUsers.
    body.append('')
    body.append('    // ' + '-' * 113)
    body.append('    // t6mp WinMain 0055d6c0: its registering calls after Dvar_Init (the Dvars constructor runs Dvar_Init), up to')
    body.append('    // Com_Init.')
    body.append('    // ' + '-' * 113)
    body.append('    internal void WinMain_RegisterDvars()')
    body.append('    {')
    for r in roots:
        if memo.get(r) and funcs[r].name not in ('Dvar_Init', 'Com_Init'):
            body.append('        %s();' % funcs[r].name)
    body.append('    }')
    com_init = next(funcs[r] for r in roots if funcs[r].name == 'Com_Init')
    tail = []
    after = False
    for it in com_init.items:
        if it[0] == 'call' and funcs[it[1]].name == 'CL_StartHunkUsers':
            after = True
            continue
        if after:
            if it[0] == 'op':
                tail.append('        ' + em.dvarop(it[1]))
            elif it[0] == 'call' and memo.get(it[1]):
                tail.append('        %s();' % funcs[it[1]].name)
            elif it[0] in ('reg', 'hand'):
                raise SystemExit('Com_Init tail: unexpected %r' % (it[0],))
    body.append('')
    body.append('    // ' + '-' * 113)
    body.append('    // t6mp Com_Init 00563ad0: the statements after CL_StartHunkUsers (00563bf4..00563c32).')
    body.append('    // ' + '-' * 113)
    body.append('    internal void Com_Init_Tail()')
    body.append('    {')
    body.extend(tail)
    body.append('    }')

    enum_lines = []
    for strings, field in em.enum_fields.items():
        enum_lines.append('    static readonly byte[][] %s = [%s];' % (field, ', '.join(u8lit(s) + '.ToArray()' for s in strings)))

    head = [
        '// <auto-generated>',
        '// Generated by Tools/generate_dvar_catalog.py from the retail client image (t6mp.exe) and, for the two',
        '// CEG-encrypted boot functions, the dedicated server image. Do not edit; regenerate.',
        '// </auto-generated>',
        'namespace T6.Content.LuiCod;',
        '',
        '// The retail client\'s boot-time dvar registrations, one method per retail function in retail call order',
        '// (see Tools/generate_dvar_catalog.py for the evidence). Machine-dependent parts call the hand transcriptions',
        '// of Dvars.Boot.cs; other subsystems\' boot steps go to bootHost (IDvarBootHost) at their retail position.',
        'internal sealed partial class Dvars',
        '{',
    ]
    text = '\n'.join(head + enum_lines + body) + '\n}\n'
    open(a.out, 'w', encoding='utf-8', newline='\n').write(text)
    log('%s: %d functions, %d registrations' % (a.out, len(order), sum(total.values())))
    for k in order:
        f = funcs[k]
        log('  %-40s %4d' % (f.name, total[f.name]))
    for r in report:
        log('  note: ' + r)
    if a.report:
        open(a.report, 'w').write('\n'.join('%s %d' % (funcs[k].name, total[funcs[k].name]) for k in order) + '\n' +
                                  '\n'.join(report) + '\n')


if __name__ == '__main__':
    main()
