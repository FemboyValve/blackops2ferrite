"""Static disassembly of the retail dedicated server (CoDMPServer_s_PC.exe) by MAP symbol or address (capstone).

  python sdis.py <symbol|0xaddr> [maxbytes]     one function, up to its int3 padding
  python sdis.py find <substring>               map symbols containing the text
Annotates direct call targets with their map symbol and float/dword constants read from .rdata.
"""
import os, re, struct, sys, bisect
import capstone, pefile

SERVER_DIR = os.environ.get('T6_SERVER_DIR', r'E:\GitHub\BlackOps2\Retail')
BASE = 0x400000
pe = pefile.PE(os.path.join(SERVER_DIR, 'CoDMPServer_s_PC.exe'), fast_load=True)
IMG = bytes(pe.get_memory_mapped_image())
SYMS = {}
for line in open(os.path.join(SERVER_DIR, 'CoDMPServer_s_PC.map'), encoding='latin-1'):
    m = re.match(r'\s*[0-9a-f]{4}:[0-9a-f]{8}\s+(\S+)\s+([0-9a-f]{8})\s', line)
    if m:
        SYMS.setdefault(m.group(1), int(m.group(2), 16))
BYADDR = {}
for k, v in SYMS.items():
    BYADDR.setdefault(v, k)
ADDRS = sorted(BYADDR)
MD = capstone.Cs(capstone.CS_ARCH_X86, capstone.CS_MODE_32)
MD.detail = False

def name_of(a):
    return BYADDR.get(a)

def u32(a):
    o = a - BASE
    return struct.unpack_from('<I', IMG, o)[0] if 0 <= o < len(IMG) - 4 else None

def dis(a, limit=0x3000):
    o = a - BASE
    end = o + limit
    i = o
    out = []
    while i < end:
        got = False
        for ins in MD.disasm(IMG[i:i + 15], BASE + i):
            got = True
            out.append(ins)
            i += ins.size
            break
        if not got:
            out.append(None)
            i += 1
        if out[-1] is not None and out[-1].mnemonic == 'int3':
            # padding after a ret ends the function
            if len(out) > 1 and out[-2] is not None and out[-2].mnemonic in ('ret', 'jmp', 'int3'):
                break
    return out

def main():
    if sys.argv[1] == 'find':
        for k in sorted(SYMS):
            if sys.argv[2].lower() in k.lower():
                print('%08x %s' % (SYMS[k], k))
        return
    t = sys.argv[1]
    a = int(t, 16) if t.lower().startswith('0x') else SYMS[t]
    limit = int(sys.argv[2], 0) if len(sys.argv) > 2 else 0x3000
    for ins in dis(a, limit):
        if ins is None:
            continue
        if ins.mnemonic == 'int3':
            continue
        ann = ''
        if ins.mnemonic == 'call' or ins.mnemonic.startswith('j'):
            try:
                tgt = int(ins.op_str, 16)
                n = name_of(tgt)
                if n and ins.mnemonic == 'call':
                    ann = '   ; ' + n
            except ValueError:
                pass
        m = re.search(r'\[(0x[0-9a-f]+)\]', ins.op_str)
        if m and ins.mnemonic not in ('call',):
            v = int(m.group(1), 16)
            if BASE <= v < BASE + len(IMG) - 4:
                n = name_of(v)
                raw = u32(v)
                f = struct.unpack('<f', struct.pack('<I', raw))[0] if raw is not None else None
                ann = '   ; %s dword %08x float %g' % (n or '', raw, f)
        print('%08x: %s %s%s' % (ins.address, ins.mnemonic, ins.op_str, ann))

main()
