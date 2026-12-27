# The retail client boot as the catalog sees it: t6mp's WinMain (0055d6c0) calls in order, run in one emulated
# process (t6mp_emu), entering every callee that registers or sets dvars.
import os
import pickle

from . import probes, t6mp_emu, t6mp_image, t6mp_static

# t6mp WinMain 0055d6c0: its direct calls in order after the single-instance / crash-handler checks (0055d6f2..0055d7b1
# early-exit arms not taken; the reference's client_main.cpp mirrors the same order). 00619630 (the CRT-level setup
# between SetUnhandledExceptionFilter and 00582650) is not run: it registers nothing and faults the emulator.
WINMAIN = [0x538260, 0x582650, 0x4b2980, 0x7367d0, 0x7367e0, 0x6efc70, 0x43b6d0, 0x41ec50, 0x6a4780,
           0x61a670, 0x45d6f0, 0x65ee10, 0x8d87c0, 0x8d8a40, 0x5bd480, 0x909e90, 0x631780, 0x59d8d0, 0x6793c0,
           0x52f770, 0x67e600, 0x6a9690, 0x8d8ac0, 0x563ad0]

# Boot intermediates a depth-limited probe does not see through: CL_StartHunkUsers (004316a0), CL_InitUI (005e05e0) and
# CL_Init(0) (005b4430: sets the local client's UI flag 2, which CL_StartHunkUsers tests).
FORCE_ENTER = {0x4316a0, 0x5e05e0, 0x5b4430}

# Stub results: 006587f0 (the single-instance check WinMain requires to pass) = 1; 0041b190 (the worker-thread count
# ladder over s_cpuCount) = 8, so R_RegisterDvars' r_smp_worker_thread%d loop is recorded for its largest count (the
# catalog replays the loop with the host's CPU count).
# The arguments WinMain pushes: R_SetIsMultiplayer(1) 0055d72a, R_SetIsZombie(0) 0055d730, Win_InitLocalization(0)
# 0055d737 (client_main.cpp).
ROOT_ARGS = {0x7367d0: (1,), 0x7367e0: (0,), 0x6efc70: (0,)}

STUB_RET = {0x6587f0: 1, 0x41b190: 8}

# CL_InitRenderer (0048b220) raises rgRegisteredEvent and blocks until the Backend thread has run R_Init (007369e0,
# render_thread.cpp): the boot runs R_Init at that call.
REDIRECT = {0x48b220: 0x7369e0}

# Callees recorded by name and skipped:
#   hand: registrations that depend on the machine, transcribed by hand in C# (Dvars.Boot.cs) with the host's
#         hardware facts;
#   ceg:  Steam CEG protected calls (the target's body is encrypted in t6mp): the server image supplies the function;
#   step: other subsystems' boot steps at their retail position (the host runs them).
HAND = {
    0x7366c0: ('hand', 'R_BringUpGameWindow'),       # R_EnumAdaptersAndModes (r_mode...), window + device dvars
    0x4fed70: ('hand', 'SND_InitAfterGlobals'),      # SD_Init -> SD_XAudio2InitPC (sound devices)
    0x8c6830: ('hand', 'FS_RegisterDvars'),          # fs_basepath / fs_homepath (the install and user paths)
    0x598280: ('hand', 'Com_SetRecommended'),        # configure.csv against sys_info (Sys_RegisterInfoDvars)
    0x420230: ('hand', 'Sys_CheckHardwareChanged'),  # the com_recommendedSet arm's hardware check
    0x734760: ('hand', 'Com_Init_DisplayDvars'),     # 0088d967..0088d9cb: hiDef / wideScreen, default_<res>.cfg
    0x6f0030: ('hand', 'SEH_UpdateLanguageInfo'),    # loc_language / language from the install's language
    0x4ccf30: ('step', 'Content_InitPacks'),         # Content_Init's first call: the content-pack registry (ContentPacks.cs)
    0x6a1e10: ('step', 'UI_LoadMaps'),               # the UI map list (mp/mapsTable.csv, content packs) -> ui_mapCount
    0x518c70: ('ceg', 'BG_RegisterDvars'),
    0x607d40: ('ceg', 'LiveStats_Init'),
    0x5216b0: ('step', 'GamerProfile_InitOnce'),
    0x4ebb10: ('step', 'LUI_CoD_InitMemory'),
    0x4de8d0: ('step', 'InitHardwareProfile'),
    0x6d8e50: ('step', 'InitGamerProfiles'),
    0x52c560: ('step', 'Com_GametypeSettings_Init'),  # the gametype settings DDL + set_gametype / gametype_setting
    0x5ca120: ('step', 'Perks_CalculateStringHashes'),
    0x5bdf70: ('step', 'Cbuf_AddText'),
    0x56d1b0: ('step', 'Cbuf_Execute'),
}


def run(t6mp_path, cache_dir, log=print):
    path = os.path.join(cache_dir, 'boot_events.pkl')
    if os.path.exists(path):
        return pickle.load(open(path, 'rb'))
    t6mp_image.load(t6mp_path)
    t6mp_static.load(cache_dir)
    prober = probes.Prober(t6mp_path, cache_dir)
    known = {a: True for a in FORCE_ENTER}
    unknown = set()

    def enter(a):
        if a in t6mp_static.direct:
            return True
        if a in known:
            return known[a]
        unknown.add(a)
        return False
    hand = {a: v for a, v in HAND.items()}
    for it in range(30):
        unknown.clear()
        machine = t6mp_emu.Machine()
        redirect = dict(REDIRECT)
        events = []
        for r in WINMAIN:
            events.append(('ROOT', r))
            events += t6mp_emu.emulate(r, machine, max_blocks=50000000, enter=enter, stub_ret=STUB_RET, hand=hand,
                                       redirect=redirect, args=ROOT_ARGS.get(r, ()))
        log('boot pass %d: %d registrations, %d callees to probe' %
            (it, sum(1 for e in events if e[0] in ('REG', 'INLINEREG')), len(unknown)))
        if not unknown:
            break
        known.update(prober.registers(sorted(unknown)))
    pickle.dump(events, open(path, 'wb'))
    return events


def emulate_function(t6mp_path, cache_dir, address):
    """One t6mp function on its own (the plain callees of a CEG-protected function)."""
    t6mp_image.load(t6mp_path)
    return t6mp_emu.emulate(address, max_blocks=400000, hand=HAND, stub_ret=STUB_RET)
