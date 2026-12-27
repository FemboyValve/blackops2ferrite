"""Match dedicated-server functions to their t6mp counterparts by constants (float/double/large immediates) and shape.
usage: python xmatch.py build            -> builds caches
       python xmatch.py <server-hex>...  -> prints the best t6mp candidates for each
"""
import math
import os
import pickle
import re
import struct
import sys
from collections import Counter, defaultdict

import capstone
import pefile

SERVER = r"E:/GitHub/BlackOps2/Retail/CoDMPServer_s_PC.exe"
SERVER_MAP = r"E:/GitHub/BlackOps2/Retail/CoDMPServer_s_PC.map"
T6MP = r"E:/GudStuff/t6mp.exe"
CACHE = os.path.join(__import__("tempfile").gettempdir(), "t6_xmatch_cache.pkl")

FLOAT_OPS = {'movss', 'mulss', 'addss', 'subss', 'divss', 'comiss', 'ucomiss', 'maxss', 'minss', 'andps', 'xorps', 'orps',
             'cvtss2sd', 'sqrtss'}
DOUBLE_OPS = {'movsd', 'mulsd', 'addsd', 'subsd', 'divsd', 'comisd', 'ucomisd', 'andpd', 'xorpd'}
X87_F = {'fld', 'fmul', 'fadd', 'fsub', 'fsubr', 'fdiv', 'fdivr', 'fcomp', 'fcom', 'fild'}


class Image:
    def __init__(self, path):
        pe = pefile.PE(path, fast_load=True)
        self.base = pe.OPTIONAL_HEADER.ImageBase
        self.img = bytes(pe.get_memory_mapped_image())
        self.sections = [(s.VirtualAddress + self.base, s.Misc_VirtualSize, s.Name.rstrip(b'\0').decode(),
                          s.Characteristics) for s in pe.sections]
        self.code = [(a, a + n) for a, n, name, ch in self.sections if ch & 0x20000000]

    def rd(self, va, n):
        o = va - self.base
        if 0 <= o and o + n <= len(self.img):
            return self.img[o:o + n]
        return None


def split_functions(im):
    """Function starts: 16-aligned addresses that follow int3/ret padding; ends at the next start."""
    starts = []
    for lo, hi in im.code:
        a = lo
        prev_pad = True
        while a < hi:
            b = im.img[a - im.base]
            if (a & 0xf) == 0 and prev_pad and b not in (0xcc,):
                starts.append(a)
            prev_pad = b == 0xcc or (prev_pad and False)
            # advance to next int3 run quickly
            a += 1
            # skip: use finditer instead for speed
            break
    return starts


def find_functions(im):
    """Fast: scan for int3 runs (>=2) followed by a 16-aligned non-int3 byte."""
    data = im.img
    out = []
    for lo, hi in im.code:
        seg = data[lo - im.base:hi - im.base]
        for m in re.finditer(rb'\xcc+', seg):
            end = m.end()
            va = lo + end
            if end < len(seg) and (va & 0xf) == 0:
                out.append(va)
        if (lo & 0xf) == 0:
            out.append(lo)
    out = sorted(set(out))
    return out


def features(im, md, start, end):
    data = im.rd(start, end - start)
    consts = Counter()
    calls = 0
    x87 = 0
    n = 0
    for i in md.disasm(data, start):
        n += 1
        mn = i.mnemonic
        if mn == 'call':
            calls += 1
        if mn.startswith('f') and mn not in ('fnstcw',):
            x87 += 1
        ops = i.op_str
        for tok in re.findall(r'\[(0x[0-9a-f]+)\]', ops):
            va = int(tok, 16)
            if mn in FLOAT_OPS or (mn in X87_F and 'dword' in ops):
                b = im.rd(va, 4)
                if b:
                    v = struct.unpack('<f', b)[0]
                    if v == v and abs(v) < 1e30:
                        consts['f%.6g' % v] += 1
            elif mn in DOUBLE_OPS or (mn in X87_F and 'qword' in ops):
                b = im.rd(va, 8)
                if b:
                    v = struct.unpack('<d', b)[0]
                    if v == v and abs(v) < 1e300:
                        consts['d%.8g' % v] += 1
        for tok in re.findall(r'(?:,|^|\s)(0x[0-9a-f]{3,8})(?=$|,|\s|\])', ops):
            v = int(tok, 16)
            if mn in ('push', 'mov', 'cmp', 'and', 'or', 'test', 'add', 'sub', 'lea') and not (0x400000 <= v < 0x3000000) \
                    and v not in (0xffffffff, 0xfffffff8, 0xfffffff0):
                consts['i%x' % v] += 1
    return consts, calls, x87, n


def build():
    out = {}
    for name, path in (('server', SERVER), ('t6mp', T6MP)):
        im = Image(path)
        md = capstone.Cs(capstone.CS_ARCH_X86, capstone.CS_MODE_32)
        md.detail = False
        starts = find_functions(im)
        funcs = {}
        for k, s in enumerate(starts):
            e = starts[k + 1] if k + 1 < len(starts) else s + 0x400
            e = min(e, s + 0x6000)
            funcs[s] = features(im, md, s, e)
        out[name] = funcs
        print(name, len(funcs), flush=True)
    pickle.dump(out, open(CACHE, 'wb'))


def load():
    return pickle.load(open(CACHE, 'rb'))


def idf_table(funcs):
    df = Counter()
    for consts, *_ in funcs.values():
        for k in consts:
            df[k] += 1
    n = len(funcs)
    return {k: math.log((n + 1) / (v + 1)) for k, v in df.items()}


def best(cache, saddr, top=5):
    s = cache['server'].get(saddr)
    if s is None:
        # find containing function
        cand = [a for a in cache['server'] if a <= saddr]
        saddr = max(cand)
        s = cache['server'][saddr]
    sc, scalls, sx87, sn = s
    idf = idf_table(cache['t6mp'])
    weights = {k: idf.get(k, 8.0) for k in sc}
    tot = sum(weights.values()) or 1.0
    res = []
    for ta, (tc, tcalls, tx87, tn) in cache['t6mp'].items():
        shared = sum(w for k, w in weights.items() if k in tc)
        if shared <= 0:
            continue
        score = shared / tot
        # penalise wildly different sizes / call counts
        score *= 1.0 / (1.0 + 0.15 * abs(scalls - tcalls)) * (1.0 / (1.0 + 0.002 * abs(sn - tn)))
        res.append((score, ta, tcalls, tx87, tn))
    res.sort(reverse=True)
    return saddr, (scalls, sx87, sn, len(sc)), res[:top]


if __name__ == '__main__':
    if sys.argv[1] == 'build':
        build()
        sys.exit(0)
    cache = load()
    names = {}
    for l in open(SERVER_MAP, errors='ignore'):
        m = re.match(r'\s*[0-9a-f]{4}:[0-9a-f]{8}\s+(\S+)\s+([0-9a-f]{8})', l)
        if m:
            names[int(m.group(2), 16)] = m.group(1)
    for a in sys.argv[1:]:
        sa, sinfo, res = best(cache, int(a, 16))
        print('server %08x %s calls/x87/insn/consts=%s' % (sa, names.get(sa, ''), sinfo))
        for score, ta, tcalls, tx87, tn in res:
            print('   t6mp %08x score %.3f calls %d x87 %d insn %d' % (ta, score, tcalls, tx87, tn))
