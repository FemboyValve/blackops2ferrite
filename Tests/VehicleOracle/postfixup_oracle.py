"""Differential oracle for VehicleDef_PostLoadFixUp (server 00862600; t6mp 00503650) and SND_HashName (server 007cee40;
t6mp 00654b90).

Runs the retail dedicated server's fix-up (unicorn, the one routine and the Key_StringToKeynum / SND_HashName it calls;
never the game) over randomly filled VehicleDefs and records the whole struct before and after. The managed port
(`BlackOps2CSharpTests vehicles --oracle <cases.bin>`) replays the same bytes and compares every byte.

  python postfixup_oracle.py <cases.bin> [caseCount] [seed]

cases.bin (little endian): u32 'VDF1', u32 caseCount, then per case
  u32 blockAddress, u32 blockLength, u32 defOffset (the VehicleDef inside the block), u32 defSize,
  block bytes before, block bytes after.
The block holds the name strings first and the 2604-byte def after them; every name pointer in the def points into it.
Graph names (steerGraphName / accelGraphName) are NULL or "" only: a non-empty name reaches GraphFloat_Load (rawfile
parsing), which neither side runs here.
"""
import os
import random
import struct
import sys

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', 'GjkOracle'))
from retail_image import RetailImage  # noqa: E402

VEHICLEDEF_SIZE = 2604
POST_LOAD_FIXUP = 0x00862600
SND_HASH_NAME = 0x007cee40

# VehicleDef members that hold a name pointer (offsets from the loader layout, Layout.g.cs L.VehicleDef)
SND_NAMES = 664                      # char*[2]
BUTTON_NAMES = [1112, 1120, 1128, 1136, 1144, 1152, 1160, 1168, 1176]
GRAPH_NAMES = [1184, 1192]
DRIVE_BY = 1600                      # VehicleDriveBySound[40]: apex, name, alias (12 bytes)
ENGINE = 2088                        # VehicleEngine: onload[5] at +48, offload[5] at +188, VehicleEngineSound 28 bytes

KEY_NAMES = [b'BUTTON_LTRIG', b'BUTTON_RTRIG', b'BUTTON_A', b'MOUSE1', b'mouse2', b'SPACE', b'space', b'ENTER', b'F1',
             b'none', b'a', b'Z', b'~', b'0x1f', b'0xzz', b'0x', b'0xAB', b'0xab', b'UPARROW', b'SHIFT', b'CTRL',
             b'BUTTON_LSTICK', b'DPAD_UP', b'APAD_RIGHT', b'\x80', b'\xe9', b'\xff\xfe']


KEY_NAMES_TABLE = 0x00fd85b8   # char*[256], filled by CL_InitKeyCommands (004da530) at run time
CL_INIT_KEY_COMMANDS = (0x004da530, 0x004db080)


def install_key_names(img):
    """The server fills its key-name table in CL_InitKeyCommands (static initialisers of the image are not run by the
    harness): the table's stores are read off that function's own `mov [table + 4 * keynum], offset name` instructions."""
    import capstone
    from capstone.x86 import X86_OP_IMM, X86_OP_MEM
    md = capstone.Cs(capstone.CS_ARCH_X86, capstone.CS_MODE_32)
    md.detail = True
    start, end = CL_INIT_KEY_COMMANDS
    code = bytes(img.read(start, end - start))
    stores = 0
    for ins in md.disasm(code, start):
        if ins.mnemonic != 'mov' or len(ins.operands) != 2:
            continue
        dest, source = ins.operands
        if dest.type == X86_OP_MEM and source.type == X86_OP_IMM and dest.mem.base == 0 and dest.mem.index == 0                 and KEY_NAMES_TABLE <= dest.mem.disp < KEY_NAMES_TABLE + 0x400:
            img.w32(dest.mem.disp, source.imm)
            stores += 1
    if stores < 100:
        raise RuntimeError(f'only {stores} key-name stores found in CL_InitKeyCommands')


def random_name(rng):
    kind = rng.random()
    if kind < 0.45:
        return rng.choice(KEY_NAMES)
    length = rng.randint(1, 40)
    alphabet = b'abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_./\\ '
    if kind < 0.85:
        return bytes(rng.choice(alphabet) for _ in range(length))
    return bytes(rng.randint(1, 255) for _ in range(length))


def build_case(img, rng):
    block = bytearray()

    # every name slot of the def
    slots = [SND_NAMES + 4 * i for i in range(2)] + BUTTON_NAMES
    slots += [DRIVE_BY + 12 * i + 4 for i in range(40)]
    slots += [ENGINE + 48 + 28 * i for i in range(5)] + [ENGINE + 188 + 28 * i for i in range(5)]
    choices = []
    for _ in slots:
        r = rng.random()
        if r < 0.25:
            choices.append(None)       # NULL pointer
        elif r < 0.4:
            choices.append(b'')        # ""
        else:
            choices.append(random_name(rng))
    graph_choices = [rng.choice([None, b'']) for _ in GRAPH_NAMES]

    # lay the strings out
    placed = []
    for text in choices + graph_choices:
        if text is None:
            placed.append(None)
            continue
        placed.append(len(block))
        block += text + b'\0'
    while len(block) % 16:
        block += b'\0'
    def_offset = len(block)
    block += bytes(rng.getrandbits(8) for _ in range(VEHICLEDEF_SIZE))
    base = img.alloc(len(block))
    for slot, place in zip(slots + GRAPH_NAMES, placed):
        pointer = 0 if place is None else base + place
        struct.pack_into('<I', block, def_offset + slot, pointer)
    return base, bytes(block), def_offset


def main():
    out = sys.argv[1]
    count = int(sys.argv[2]) if len(sys.argv) > 2 else 200
    seed = int(sys.argv[3]) if len(sys.argv) > 3 else 1
    rng = random.Random(seed)
    img = RetailImage()
    install_key_names(img)
    cases = []
    for _ in range(count):
        img.reset_heap()
        base, block, def_offset = build_case(img, rng)
        img.write(base, block)
        img.call(POST_LOAD_FIXUP, [], regs={"eax": base + def_offset})  # usercall: the def in eax
        after = img.read(base, len(block))
        cases.append((base, len(block), def_offset, block, after))
    with open(out, 'wb') as f:
        f.write(struct.pack('<II', 0x31464456, len(cases)))
        for base, length, def_offset, before, after in cases:
            f.write(struct.pack('<IIII', base, length, def_offset, VEHICLEDEF_SIZE))
            f.write(before)
            f.write(after)
    changed = sum(1 for c in cases if c[3] != c[4])
    print(f'{len(cases)} cases written to {out} ({changed} changed the def)')


if __name__ == '__main__':
    main()
