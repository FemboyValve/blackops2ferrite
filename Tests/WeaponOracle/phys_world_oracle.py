"""Physics world oracle (unicorn over t6mp.exe; no game, no executable launch).

Usage: python -I phys_world_oracle.py [out.g.cs] [op-count]
Writes Source/BlackOps2CSharp/Server/GPhysWorldOracle.g.cs (replayed by `BlackOps2CSharpTests hud <install> mp_raid phys-world`).

Part A runs Phys_Init (005df320) whole on a fresh image (physInited 02c02e29 clear) with only these stubbed:
  * the dvar registrars Dvar_RegisterFloat 005d2910, Dvar_RegisterVec3 005f3e40, Dvar_RegisterBool 005cadf0,
    Dvar_RegisterInt 006a1490, Dvar_RegisterEnum 004d84c0: each call's arguments are recorded (the registration
    table the suite checks the port's dvar system against) and a distinct fake dvar_t pointer is returned;
  * tlMemAlloc 009fe0b0 (the 0x380000-byte G_PHYSICS_TOTAL_MEMORY_BUFFER): returns BUF, a mapped block at the port's
    placeholder heap address (T6PhysWorld.BufferBase), so every pointer the routines store is the port's;
  * the InterlockedExchange import (b700e8) the memory manager's locks call: a stub doing the exchange;
  * the CRT sprintf 00a73d89 of Phys_InitSoundAliases (the image's CRT locale state is not set up): the one format it
    passes, "phy_impact_%s_%s", is formatted by the oracle. SND_HashName 00654b90 and its tolower 00a73d5d run.
  Everything else runs from the image: Phys_InitSoundAliases 004cbdc0 (sprintf + SND_HashName), Phys_EffectsInit 00591520,
  phys_memory_manager_init 00a01910, phys_task_manager_init 00a0e480, phys_sys::phys_init 00a056a0 (physics_system ctor
  00a0dae0, environment_rigid_body::set 00a0ad00), broad_phase_system_init 00a03f40, the phys_sys setters, the
  standard terrain query 006f5240, phys_set_debug_callback 00417c80, and the surface-type table (0068b390, 00555fc0,
  006cb130). The PHYS_IDENTITY_MATRIX dynamic initializer 00b4fae0 runs first, as the CRT does at startup.
  tlMemAlloc's memory is not cleared in retail: Part A runs twice, over a zero-filled and a 0xff-filled buffer, and a
  byte of the buffer is "written" when both runs agree on it. Only written bytes are oracle data (mask per dword).
Part B continues the zero-filled run with a scripted sequence of the world's memory operations, each a retail routine
called whole: PMM_ALLOC 00a01810, PMM_FREE 00a01830, PMM_PERM_ALLOCATE 00a017f0, the PhysObjUserData allocation 008e9ed0,
the PhysObjUserData unlink + free of Phys_ObjDestroy (005438ec..0054390d, run as a code range with ESI = the user data)
and phys_free_list<PhysObjUserData>::remove_all 0049ddc0 (physGlob's atexit destructor body); more than 28 distinct slot
sizes (the preallocated slot-pool headers run out), slot reuse after frees, and the linear buffer run to exhaustion.
Every routine here is instruction-identical to its t6zm twin (build/t6-PHYS-WORLD-20261011/twin_full.log).
"""
import os, random, struct, sys
sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'ViewOracle'))
from t6mp_image import T6mpImage
from unicorn import UC_HOOK_CODE
from unicorn.x86_const import UC_X86_REG_ESP, UC_X86_REG_EIP, UC_X86_REG_EAX, UC_X86_REG_ESI, UC_X86_REG_ECX

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = sys.argv[1] if len(sys.argv) > 1 else os.path.join(HERE, '..', '..', 'Source', 'BlackOps2CSharp', 'Server', 'GPhysWorldOracle.g.cs')
OPS = int(sys.argv[2]) if len(sys.argv) > 2 else 600

BUF, BUF_SIZE = 0x60000000, 0x380000          # T6PhysWorld.BufferBase, G_PHYSICS_TOTAL_MEMORY_BUFFER's size
PHYS_INIT, IDENTITY_INIT = 0x5df320, 0xb4fae0
REG_FLOAT, REG_VEC3, REG_BOOL, REG_INT, REG_ENUM = 0x5d2910, 0x5f3e40, 0x5cadf0, 0x6a1490, 0x4d84c0
TL_MEM_ALLOC, IAT_INTERLOCKED_EXCHANGE, SPRINTF = 0x9fe0b0, 0xb700e8, 0xa73d89
PMM_ALLOC, PMM_FREE, PMM_PERM = 0xa01810, 0xa01830, 0xa017f0
UD_ADD, UD_REMOVE_FROM, UD_REMOVE_TO, UD_REMOVE_ALL = 0x8e9ed0, 0x5438ec, 0x54390d, 0x49ddc0
PHYS_GLOB = 0xd67e58
# Globals Phys_Init writes (address, bytes): physInited, the surface-database break flag, the broad phase break flag, the
# memory manager's buffer / size / pointer, the physics system, G_BPM, the sweep-and-prune, the task manager, the debug
# callback, the sound alias table (36 dwords).
GLOBALS = [(0x2c02e29, 1), (0x2c02e28, 1), (0x3438304, 1), (0x34382a0, 4), (0x34382a4, 4), (0x34382a8, 4), (0x3438500, 4),
           (0x3438318, 4), (0x343831c, 4), (0x343861c, 4), (0x3438610, 4), (0x3438614, 4), (0x3438618, 4), (0x3438560, 4)]
SOUND_ALIASES = 0x2be2aa0
FAKE_DVAR = 0x0d000000


def build(fill):
    image = T6mpImage()
    uc = image.uc
    uc.mem_map(BUF, BUF_SIZE)
    uc.mem_write(BUF, bytes([fill]) * BUF_SIZE)
    stub = image.alloc(16)
    # InterlockedExchange(target, value) (stdcall): mov ecx,[esp+4]; mov eax,[esp+8]; xchg [ecx],eax; ret 8
    image.write(stub, bytes.fromhex('8b4c24048b4424088701c20800'))
    image.w32(IAT_INTERLOCKED_EXCHANGE, stub)
    regs = []

    def arg(i):
        return image.r32(uc.reg_read(UC_X86_REG_ESP) + 4 + 4 * i)

    def cstr(a):
        out = b''
        while True:
            c = image.read(a, 1)
            if c == b'\0':
                return out.decode('latin1')
            out += c
            a += 1

    def ret(value):
        sp = uc.reg_read(UC_X86_REG_ESP)
        uc.reg_write(UC_X86_REG_EAX, value & 0xffffffff)
        uc.reg_write(UC_X86_REG_EIP, image.r32(sp))
        uc.reg_write(UC_X86_REG_ESP, sp + 4)

    def hook(address, body):
        uc.hook_add(UC_HOOK_CODE, lambda u, a, s, d: body(), begin=address, end=address)

    def reg(kind, name, value, lo, hi, flags):
        regs.append((name, kind, value, lo, hi, flags))
        ret(FAKE_DVAR + 0x60 * len(regs))

    # The recorded type is the port's DvarType (Bool 1, Float 2, Float3 4, Int 6, Enum 7).
    # Dvar_RegisterFloat(name, value, min, max, flags, desc)
    hook(REG_FLOAT, lambda: reg(2, cstr(arg(0)), [arg(1), 0, 0, 0], arg(2), arg(3), arg(4)))
    # Dvar_RegisterVec3(name, x, y, z, min, max, flags, desc)
    hook(REG_VEC3, lambda: reg(4, cstr(arg(0)), [arg(1), arg(2), arg(3), 0], arg(4), arg(5), arg(6)))
    # Dvar_RegisterBool(name, value, flags, desc): the value is a byte argument
    hook(REG_BOOL, lambda: reg(1, cstr(arg(0)), [arg(1) & 0xff, 0, 0, 0], 0, 0, arg(2)))
    # Dvar_RegisterInt(name, value, min, max, flags, desc)
    hook(REG_INT, lambda: reg(6, cstr(arg(0)), [arg(1), 0, 0, 0], arg(2), arg(3), arg(4)))

    # Dvar_RegisterEnum(name, valueList, defaultIndex, flags, desc): min = the string count
    def enum():
        names, p = [], arg(1)
        while image.r32(p):
            names.append(cstr(image.r32(p)))
            p += 4
        reg(7, cstr(arg(0)), [arg(2), 0, 0, 0], len(names), 0, arg(3))
    hook(REG_ENUM, enum)

    # sprintf 00a73d89 (CRT; its locale state is not set up in the isolated image): the one format Phys_InitSoundAliases
    # passes, "phy_impact_%s_%s", formatted here.
    def sprintf():
        fmt = cstr(arg(1))
        assert fmt == 'phy_impact_%s_%s', fmt
        text = (fmt % (cstr(arg(2)), cstr(arg(3)))).encode('latin1') + b'\0'
        image.write(arg(0), text)
        ret(len(text) - 1)
    hook(SPRINTF, sprintf)

    tl = []

    def tl_mem_alloc():
        tl.append((arg(0), arg(1), arg(2)))
        ret(BUF)
    hook(TL_MEM_ALLOC, tl_mem_alloc)
    return image, regs, tl


def part_a(fill):
    image, regs, tl = build(fill)
    image.call(IDENTITY_INIT)
    image.call(PHYS_INIT)
    assert tl == [(0x380000, 0x10, 0)], tl
    manager = image.r32(0x34382a8)
    used = image.r32(manager + 8) - BUF        # phys_memory_manager.m_buffer_cur
    return image, regs, image.read(BUF, used), image.read(PHYS_GLOB, 0x54)


image, regs, zero_bytes, glob = part_a(0x00)
_, regs_ff, ff_bytes, glob_ff = part_a(0xff)
assert regs == regs_ff and glob == glob_ff and len(zero_bytes) == len(ff_bytes)
init_rows = []                       # [offset, value, byte mask] per dword of the used region with a written byte
for o in range(0, len(zero_bytes), 4):
    z, f = zero_bytes[o:o + 4], ff_bytes[o:o + 4]
    mask = sum(0xff << (8 * k) for k in range(4) if z[k] == f[k])
    if mask:
        init_rows.append([o, struct.unpack('<I', z)[0] & mask, mask])
glob_rows = list(struct.unpack('<21I', glob))
global_rows = []
for address, size in GLOBALS:
    value = image.r32(address) if size == 4 else image.read(address, 1)[0]
    global_rows.append([address, size, value])
alias_rows = image.rbits(SOUND_ALIASES, 36)
used_after_init = len(zero_bytes)

# ---- Part B: the world's memory operations on the zero-filled run
uc = image.uc
r = random.Random(0x380000)
keys = [(s, a) for s, a in [(0x10, 4), (0x14, 4), (0x18, 8), (0x20, 0x10), (0x24, 4), (0x28, 4), (0x30, 0x10), (0x34, 4),
                             (0x40, 0x10), (0x48, 8), (0x50, 0x10), (0x58, 4), (0x60, 0x10), (0x70, 0x10), (0x80, 0x10),
                             (0x90, 0x10), (0xa0, 0x10), (0xb0, 8), (0xc0, 0x10), (0xd0, 0x10), (0xe0, 0x10), (0xf0, 0x10),
                             (0x100, 0x10), (0x110, 0x10), (0x120, 0x10), (0x130, 0x10), (0x140, 0x10), (0x160, 0x10),
                             (0x170, 0x10), (0x180, 0x10), (0x1a0, 0x10), (0x1c0, 0x10), (0x1e0, 0x10), (0x200, 0x10),
                             (0x8, 4), (0xc, 4), (0x1c, 4), (0x2c, 4), (0x3c, 4), (0x44, 4)]]
live, udata = [], []
op_rows = []                          # [kind, a, b, c, result]


def code_range(start, end, esi):
    sp = 0x20000000 - 0x200
    uc.reg_write(UC_X86_REG_ESP, sp)
    uc.reg_write(UC_X86_REG_ESI, esi)
    uc.emu_start(start, end, count=100000)
    assert uc.reg_read(UC_X86_REG_EIP) == end


for i in range(OPS):
    k = r.random()
    if k < 0.40 or not (live or udata):
        size, align = r.choice(keys)
        a = image.call(PMM_ALLOC, args=(size, align))
        op_rows.append([1, size, align, 0, a])
        if a:
            live.append((a, size, align))
    elif k < 0.62 and live:
        a, size, align = live.pop(r.randrange(len(live)))
        image.call(PMM_FREE, args=(a, size, align))
        op_rows.append([2, a, size, align, 0])
    elif k < 0.70:
        size, align = r.choice([(0x24, 4), (0x40, 0x10), (0x13, 1), (0x100, 8), (0x7, 2)])
        a = image.call(PMM_PERM, args=(size, align))
        op_rows.append([3, size, align, 0, a])
    elif k < 0.85:
        a = image.call(UD_ADD)
        op_rows.append([4, 0, 0, 0, a])
        udata.append(a)
    elif k < 0.98 and udata:
        a = udata.pop(r.randrange(len(udata)))
        code_range(UD_REMOVE_FROM, UD_REMOVE_TO, a)
        op_rows.append([5, a, 0, 0, 0])
    else:
        image.call(UD_REMOVE_ALL, regs={'ecx': PHYS_GLOB})
        op_rows.append([6, 0, 0, 0, 0])
        udata.clear()
# The capacity: permanent blocks until the linear buffer is exhausted, then a new slot size and a big slot (the
# allocation fails: 0), then the freed slots of an existing size are still handed out.
for size in (0x100000, 0x100000, 0x100000, 0x7ffff0):
    op_rows.append([3, size, 0x10, 0, image.call(PMM_PERM, args=(size, 0x10))])
while True:                           # 64 KB blocks until one does not fit
    a = image.call(PMM_PERM, args=(0x10000, 0x10))
    op_rows.append([3, 0x10000, 0x10, 0, a])
    if not a:
        break
op_rows.append([3, 0x10, 0x10, 0, image.call(PMM_PERM, args=(0x10, 0x10))])
for size, align in ((0x1f0, 0x10), (0x40000, 0x10), (0x210, 0x10)):
    op_rows.append([1, size, align, 0, image.call(PMM_ALLOC, args=(size, align))])
for a, size, align in live[:6]:
    image.call(PMM_FREE, args=(a, size, align))
    op_rows.append([2, a, size, align, 0])
    op_rows.append([1, size, align, 0, image.call(PMM_ALLOC, args=(size, align))])
a = image.call(UD_ADD)
op_rows.append([4, 0, 0, 0, a])

manager = image.r32(0x34382a8)
end = image.r32(manager + 8)
final = image.read(BUF, end - BUF)
final_rows = []
for o in range(0, len(final), 4):
    v = struct.unpack('<I', final[o:o + 4])[0]
    if v:
        final_rows.append([o, v])
final_glob = list(struct.unpack('<21I', image.read(PHYS_GLOB, 0x54)))


def block(name, rows, per=8):
    values = [v for row in rows for v in row]
    lines = ['    static readonly uint[] %s =' % name, '    [']
    for i in range(0, len(values), per):
        lines.append('        ' + ' '.join('0x%x,' % v for v in values[i:i + per]))
    lines.append('    ];')
    return '\n'.join(lines)


with open(OUT, 'w', newline='\n') as f:
    f.write('// Generated by Tests/WeaponOracle/phys_world_oracle.py from t6mp.exe (unicorn); do not edit.\n')
    f.write('namespace T6.Game;\n\ninternal sealed partial class T6ServerGame\n{\n')
    f.write('    const uint PhysWorldOracleBuffer = 0x%x;\n' % BUF)
    f.write('    const int PhysWorldOracleUsedAfterInit = 0x%x;\n' % used_after_init)
    f.write('    const int PhysWorldOracleUsedFinal = 0x%x;\n\n' % (end - BUF))
    f.write('    /// <summary>Phys_Init\'s registrations in call order: name, the port DvarType, value words, min, max, flags.</summary>\n')
    f.write('    static readonly (string Name, int Type, uint V0, uint V1, uint V2, uint Min, uint Max, uint Flags)[] PhysWorldOracleDvars =\n    [\n')
    for name, kind, value, lo, hi, flags in regs:
        f.write('        ("%s", %d, 0x%x, 0x%x, 0x%x, 0x%x, 0x%x, 0x%x),\n' % (name, kind, value[0], value[1], value[2], lo, hi, flags))
    f.write('    ];\n\n')
    f.write(block('PhysWorldOracleInit', init_rows, 9) + '\n\n')
    f.write(block('PhysWorldOracleGlob', [glob_rows], 7) + '\n\n')
    f.write(block('PhysWorldOracleGlobals', global_rows, 9) + '\n\n')
    f.write(block('PhysWorldOracleSoundAliases', [alias_rows], 6) + '\n\n')
    f.write(block('PhysWorldOracleOps', op_rows, 10) + '\n\n')
    f.write(block('PhysWorldOracleFinal', final_rows, 8) + '\n\n')
    f.write(block('PhysWorldOracleFinalGlob', [final_glob], 7) + '\n')
    f.write('}\n')
print('wrote', OUT, len(regs), 'registrations,', len(init_rows), 'init dwords (0x%x used),' % used_after_init,
      len(op_rows), 'ops,', len(final_rows), 'final dwords (0x%x used)' % (end - BUF))
