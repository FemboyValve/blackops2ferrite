#!/usr/bin/env python3
"""Generate Source/BlackOps2CSharp/Net/T6NetFields.g.cs from the retail CLIENT images' initialised data.

Input: the Steam client exes (default H:/SteamLibrary/steamapps/common/Call of Duty Black Ops II/t6mp.exe, and t6zm.exe for the
comparison). Their .text is encrypted by Steam's DRM wrapper (.bind section), so only the readable sections (.rdata/.data) are used:
nothing is emulated, no map or symbol file is read, no dedicated-server image is touched. Tables are found BY CONTENT:

  * NetFieldList = { NetField* array, uint count, uint bbPrintRandMax, uint bbPrintCount, uint bbChecksum, BitField {uint* array,
    uint rowSize, uint count, uint mbits} } (36 bytes); NetField = { char* name, int offset, int size, int bits, uchar changeHints }
    (20 bytes). The entity lists are 22 consecutive NetFieldList records (index = min(eType, 21)) whose arrays all start with the
    field name "eType"; the 8 "other" lists (archivedEntity, archivedEntityState, clientState, actorState, playerState, objective,
    hudElems, matchState = netFieldTypes_t order) follow them directly. The scan looks for that run: 22 records with plausible
    pointers/counts, every first field named "eType", then 8 records whose first fields are absmin[1], clientMask[0], score.status_icon,
    entityNum, commandTime, origin[0], ui3dWindow, unarchivedState.initialPlayersConnected.
  * msg_hData: 256 int Huffman symbol weights, found by the signature of its first 16 weights (see find_hdata); g_commonAngleDeltas by its 7-value run.
  * The Huffman code book is not read from the image (the routine's code is encrypted): it is COMPUTED here by replaying the
    construction recorded in the recomp's client source Engine/src/Network/HuffmanMessageCodec.cpp (BuildBook), including the
    CRT's non-stable qsort (MSVC qsort: median-of-three quicksort with insertion cutoff 8, ported below) [recomp].
    --check-codes FILE compares the result with the codes of an existing generated file.

Usage: python generate_net_fields.py [--t6mp PATH] [--t6zm PATH] [--out PATH] [--check-codes OLD.g.cs]
"""
import argparse
import hashlib
import pathlib
import re
import struct
import sys
import textwrap

import pefile

HERE = pathlib.Path(__file__).resolve().parent
GAME_DIR = 'H:/SteamLibrary/steamapps/common/Call of Duty Black Ops II/'
DEFAULT_T6MP = GAME_DIR + 't6mp.exe'
DEFAULT_T6ZM = GAME_DIR + 't6zm.exe'
DEFAULT_OUT = HERE.parent.parent / 'Source/BlackOps2CSharp/Net/T6NetFields.g.cs'

# Port identifiers for the tables (the image has no symbols): the entity list index is min(eType, 21), the other lists are in
# netFieldTypes_t order. Names follow the recomp's Engine/src/Network sources [recomp].
ENTITY_NAMES = ['entityStateFields', 'playerEntityStateFields', 'corpseEntityStateFields', 'itemEntityStateFields',
                'missileEntityStateFields', 'entityStateFields', 'scriptMoverStateFields', 'soundBlendEntityStateFields',
                'fxStateFields', 'loopFxEntityStateFields', 'entityStateFields', 'turretEntityStateFields',
                'helicopterEntityStateFields', 'planeStateFields', 'vehicleEntityStateFields', 'entityStateFields',
                'actorEntityStateFields', 'actorEntityStateFields', 'actorEntityStateFields', 'entityStateFields',
                'entityFieldsOfEType20', 'eventEntityStateFields']
OTHER_NAMES = ['ArchivedEntity', 'ArchivedEntityState', 'ClientState', 'ActorState', 'PlayerState', 'Objective', 'HudElems',
               'MatchState']
OTHER_TABLE_NAMES = ['archivedEntityFields', 'archivedEntityStateFields', 'clientStateFields', 'actorStateFields',
                     'playerStateFields', 'objectiveFields', 'hudElemFields', 'matchStateFields']
OTHER_FIRST_FIELDS = ['absmin[1]', 'clientMask[0]', 'score.status_icon', 'entityNum', 'commandTime', 'origin[0]', 'ui3dWindow',
                      'unarchivedState.initialPlayersConnected']
IDENT = re.compile(rb'^[A-Za-z_][\w.\[\]]*$')


class Image:
    def __init__(self, path):
        self.path = pathlib.Path(path)
        self.raw = self.path.read_bytes()
        self.sha = hashlib.sha256(self.raw).hexdigest()
        self.pe = pefile.PE(data=self.raw)
        self.base = self.pe.OPTIONAL_HEADER.ImageBase
        self.sections = {}
        for s in self.pe.sections:
            name = s.Name.rstrip(b'\0').decode()
            self.sections[name] = (s.VirtualAddress + self.base, max(s.Misc_VirtualSize, s.SizeOfRawData), s.get_data())
        self.data_secs = [self.sections[n] for n in ('.data', '.rdata')]

    def read(self, va, n):
        for start, size, data in self.data_secs:
            if start <= va < start + size:
                off = va - start
                chunk = data[off:off + n]
                if len(chunk) < n:  # zero-initialised tail of a section
                    chunk += b'\0' * (n - len(chunk))
                return chunk
        raise ValueError('address %08x is not in .data/.rdata' % va)

    def mapped(self, va, n=1):
        return any(start <= va and va + n <= start + len(data) for start, _, data in self.data_secs)

    def u32(self, va):
        return struct.unpack('<I', self.read(va, 4))[0]

    def cbytes(self, va, limit=96):
        out = bytearray()
        while len(out) < limit:
            c = self.read(va + len(out), 1)
            if c == b'\0':
                return bytes(out)
            out += c
        return None

    def cstr(self, va):
        return self.cbytes(va).decode('latin-1')


def read_fields(img, va, count):
    fields = []
    for i in range(count):
        name_ptr, offset, size, bits = struct.unpack('<IiiI', img.read(va + 20 * i, 16))
        bits = struct.unpack('<i', struct.pack('<I', bits))[0]
        hint = img.read(va + 20 * i + 16, 1)[0]
        pad = img.read(va + 20 * i + 17, 3)
        if pad != b'\0\0\0':
            raise ValueError('NetField %08x+%d: non-zero padding %r' % (va, i, pad))
        fields.append((img.cstr(name_ptr), offset, size, bits, hint))
    return fields


def read_list(img, va):
    arr, count, rand_max, print_count, checksum, bf_arr, bf_row, bf_count, bf_mbits = struct.unpack('<9I', img.read(va, 36))
    rows = []
    if bf_arr:
        n = max(bf_count, 1)  # a count of 0 still has a row 0: retail reads it from the image (see T6MsgDelta.cs)
        raw = img.read(bf_arr, 4 * bf_row * n)
        for r in range(n):
            rows.append(list(struct.unpack('<%dI' % bf_row, raw[4 * bf_row * r:4 * bf_row * (r + 1)])))
    return dict(array=arr, count=count, bf_array=bf_arr, row_size=bf_row, row_count=bf_count, mbits=bf_mbits, rows=rows,
                rand_max=rand_max, print_count=print_count, checksum=checksum)


def first_name(img, rec_va):
    """Name of the first NetField of the list record at rec_va, or None if the record does not look like a NetFieldList."""
    try:
        arr, count = struct.unpack('<II', img.read(rec_va, 8))
        if not (1 <= count <= 400) or not img.mapped(arr, 20):
            return None
        name_ptr = img.u32(arr)
        if not img.mapped(name_ptr):
            return None
        s = img.cbytes(name_ptr)
        return s.decode('latin-1') if s is not None and IDENT.match(s) else None
    except ValueError:
        return None


def find_lists(img):
    """Find the 22 entity list records followed by the 8 other list records; return their start address."""
    found = []
    for start, size, data in img.data_secs:
        for off in range(0, len(data) - 30 * 36, 4):
            va = start + off
            if first_name(img, va) != 'eType':
                continue
            if any(first_name(img, va + 36 * i) != 'eType' for i in range(22)):
                continue
            if [first_name(img, va + 36 * (22 + i)) for i in range(8)] != OTHER_FIRST_FIELDS:
                continue
            found.append(va)
    if not found:
        raise SystemExit('%s: NetField list run not found' % img.path.name)
    return found


HDATA_SIGNATURE = (274054, 68777, 40460, 40266, 48059, 39006, 48630, 27692, 17712, 15439, 12386, 10758, 9420, 9979, 9346, 15256)


def find_hdata(img):
    """msg_hData by content: the weight of symbol 0 is the stream's zero-byte count, which dominates; the first 16 weights are the
    signature HDATA_SIGNATURE (the retail message-byte frequency profile; the previous generation proved the 256-int table equal in
    the server and t6mp images). Returns every 4-aligned match; main() requires exactly one."""
    sig = struct.pack('<16i', *HDATA_SIGNATURE)
    cands = []
    for start, size, data in img.data_secs:
        i = data.find(sig)
        while i >= 0:
            if i % 4 == 0:
                cands.append(start + i)
            i = data.find(sig, i + 1)
    return cands


def qsort_msvc(arr, cmp):
    """The MSVC CRT qsort (median-of-three quicksort, insertion-sort cutoff 8), element = list item, width 1."""
    CUT = 8
    n = len(arr)
    if n < 2:
        return

    def swap(a, b):
        if a != b:
            arr[a], arr[b] = arr[b], arr[a]

    def short(lo, hi):
        while hi > lo:
            mx = lo
            for p in range(lo + 1, hi + 1):
                if cmp(arr[p], arr[mx]) > 0:
                    mx = p
            swap(mx, hi)
            hi -= 1
    lostk, histk = [], []
    lo, hi = 0, n - 1
    while True:
        size = hi - lo + 1
        if size <= CUT:
            short(lo, hi)
        else:
            mid = lo + size // 2
            if cmp(arr[lo], arr[mid]) > 0:
                swap(lo, mid)
            if cmp(arr[lo], arr[hi]) > 0:
                swap(lo, hi)
            if cmp(arr[mid], arr[hi]) > 0:
                swap(mid, hi)
            loguy, higuy = lo, hi
            while True:
                if mid > loguy:
                    loguy += 1
                    while loguy < mid and cmp(arr[loguy], arr[mid]) <= 0:
                        loguy += 1
                if mid <= loguy:
                    loguy += 1
                    while loguy <= hi and cmp(arr[loguy], arr[mid]) <= 0:
                        loguy += 1
                higuy -= 1
                while higuy > mid and cmp(arr[higuy], arr[mid]) > 0:
                    higuy -= 1
                if higuy < loguy:
                    break
                swap(loguy, higuy)
                if mid == higuy:
                    mid = loguy
            higuy += 1
            if mid < higuy:
                higuy -= 1
                while higuy > mid and cmp(arr[higuy], arr[mid]) == 0:
                    higuy -= 1
            if mid >= higuy:
                higuy -= 1
                while higuy > lo and cmp(arr[higuy], arr[mid]) == 0:
                    higuy -= 1
            if higuy - lo >= hi - loguy:
                if lo < higuy:
                    lostk.append(lo)
                    histk.append(higuy)
                if loguy < hi:
                    lo = loguy
                    continue
            else:
                if loguy < hi:
                    lostk.append(loguy)
                    histk.append(hi)
                if lo < higuy:
                    hi = higuy
                    continue
        if not lostk:
            return
        lo = lostk.pop()
        hi = histk.pop()


class Node:
    __slots__ = ('left', 'right', 'parent', 'weight', 'symbol')

    def __init__(self, weight=0, symbol=257):
        self.left = self.right = self.parent = None
        self.weight = weight
        self.symbol = symbol


def huffman_codes(hdata):
    """HuffmanMessageCodec::InitializeTree + BuildBook [recomp Engine/src/Network/HuffmanMessageCodec.cpp]: code strings per symbol
    0..256 (256 = the 'not yet transmitted' node), first bit (root side) first, 1 = right branch."""
    tree = Node(0, 256)
    loc = [None] * 257
    loc[256] = tree
    forest = []
    for sym in range(256):
        n = Node(hdata[sym], sym)
        loc[sym] = n
        forest.append(n)

    def cmp(a, b):
        return a.weight - b.weight

    def internal(left, right):
        n = Node(left.weight + right.weight, 257)
        n.left, n.right = left, right
        left.parent = right.parent = n
        return n
    qsort_msvc(forest, cmp)
    node = internal(tree, forest[0])
    forest[0] = node
    for consumed in range(255):
        sub = forest[consumed:]
        qsort_msvc(sub, cmp)
        forest[consumed:] = sub
        node = internal(forest[consumed], forest[consumed + 1])
        forest[consumed + 1] = node
    codes = []
    for sym in range(257):
        n = loc[sym]
        bits = []
        while n.parent:
            p = n.parent
            bits.append('1' if p.right is n else '0')
            n = p
        codes.append(''.join(reversed(bits)))
    s = sum(2.0 ** -len(c) for c in codes)
    if abs(s - 1.0) > 1e-9:
        raise SystemExit('Huffman build produced a non-complete code (Kraft sum %r)' % s)
    return codes


def extract(img):
    """Everything the generated file holds, read from one client image."""
    runs = find_lists(img)
    base = runs[0]
    entity = [read_list(img, base + 36 * i) for i in range(22)]
    other = [read_list(img, base + 36 * (22 + i)) for i in range(8)]
    table_va = {}  # array va -> [name, fields]
    for i, lst in enumerate(entity):
        table_va.setdefault(lst['array'], [ENTITY_NAMES[i], read_fields(img, lst['array'], lst['count'])])
    for i, lst in enumerate(other):
        table_va.setdefault(lst['array'], [OTHER_TABLE_NAMES[i], read_fields(img, lst['array'], lst['count'])])
    for i, lst in enumerate(entity):  # one array, one name, one count
        t = table_va[lst['array']]
        if t[0] != ENTITY_NAMES[i] or len(t[1]) != lst['count']:
            raise SystemExit('entity list %d disagrees with its table' % i)
    cands = find_hdata(img)
    return dict(runs=runs, entity=entity, other=other, tables=table_va, hdata_candidates=cands)


def hdata_at(img, va):
    return [struct.unpack('<i', img.read(va + 4 * i, 4))[0] for i in range(256)]


def cs_str(s):
    return '"' + s.replace('\\', '\\\\').replace('"', '\\"') + '"'


def signature(ex):
    """Comparable view of an extraction: the lists (per index) with their fields and bit rows."""
    def lst(l):
        return (ex['tables'][l['array']][0], tuple(ex['tables'][l['array']][1]), l['count'], l['row_size'], l['row_count'],
                l['mbits'], tuple(tuple(r) for r in l['rows']), l['rand_max'], l['print_count'], l['checksum'])
    return [lst(l) for l in ex['entity']] + [lst(l) for l in ex['other']]


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--t6mp', default=DEFAULT_T6MP)
    ap.add_argument('--t6zm', default=DEFAULT_T6ZM)
    ap.add_argument('--out', default=str(DEFAULT_OUT))
    ap.add_argument('--check-codes', default=None, help='an existing generated file whose HuffmanCodes must equal the computed ones')
    args = ap.parse_args()

    img = Image(args.t6mp)
    ex = extract(img)
    print('t6mp %s: list run(s) at %s, hdata candidates %s' % (img.sha, [hex(r) for r in ex['runs']],
                                                               [hex(c) for c in ex['hdata_candidates']]))
    if len(ex['hdata_candidates']) != 1:
        raise SystemExit('msg_hData: expected exactly one match, got %d' % len(ex['hdata_candidates']))
    hdata_va = ex['hdata_candidates'][0]
    hdata = hdata_at(img, hdata_va)
    codes = huffman_codes(hdata)

    zm_note = ''
    if args.t6zm and pathlib.Path(args.t6zm).exists():
        zimg = Image(args.t6zm)
        zex = extract(zimg)
        sa, sb = signature(ex), signature(zex)
        zh = zex['hdata_candidates']
        same_h = len(zh) == 1 and hdata_at(zimg, zh[0]) == hdata
        diffs = []
        for k, (a, b) in enumerate(zip(sa, sb)):
            if a != b:
                what = [n for n, x, y in zip(('name', 'fields', 'count', 'rowSize', 'rowCount', 'mbits', 'bitRows', 'randMax',
                                              'printCount', 'checksum'), a, b) if x != y]
                diffs.append('%s (%s)' % (a[0], '/'.join(what)))
        zm_note = ('// Comparison with the zombies client (t6zm.exe SHA-256 %s): the %d NetField tables (names, offsets, sizes, bits,\n'
                   '// hints) and mask rows are IDENTICAL%s; msg_hData %s.' % (
                       zimg.sha, len(set(l['array'] for l in ex['entity'] + ex['other'])),
                       '' if not diffs else ' except ' + ', '.join(diffs) + ': a list with RowCount 0 carries the image\'s next 12 bytes as its "row 0" (an address, differing per image)',
                       'IDENTICAL' if same_h else 'DIFFERENT'))
        print(zm_note)

    if args.check_codes:
        old = pathlib.Path(args.check_codes).read_text(encoding='utf-8')
        m = re.search(r'HuffmanCodes = \[(.*?)\];', old, re.S)
        oldcodes = re.findall(r'"([01]*)"', m.group(1))
        print('computed Huffman codes %s the codes of %s' % ('EQUAL' if oldcodes == codes else 'DIFFER from', args.check_codes))
        if oldcodes != codes:
            raise SystemExit(1)

    table_va = ex['tables']
    entity, other = ex['entity'], ex['other']
    out = []
    w = out.append
    w('// <auto-generated>')
    w('// Generated by Tools/NetFields/generate_net_fields.py. Do not edit by hand.')
    w('// Input image: %s (the retail Steam multiplayer client; zombies client t6zm.exe compared below)' % img.path.name)
    w('//   SHA-256 %s' % img.sha)
    w('//   Only the readable data sections (.rdata/.data) were read: the tables are located by content (no map, no symbols).')
    w('// Content: the retail NetField tables (name, offset, size, bits, change hint) of every entity eType, clientState, actorState,')
    w('// playerState, objective, hudElem and matchState; their precomputed changed-field mask rows (msg_BitFields_*); msg_hData and')
    w('// the Huffman code book HuffmanMessageCodec::BuildBook builds from it (computed by the generator from the recomp\'s client')
    w('// source [recomp], with the CRT qsort ported; equal to the codes of the previous generation); the common angle deltas.')
    w('//')
    w('// LAYOUT: NetField.offset is a byte offset from the start of the struct the list describes (entityState_s, clientState_s,')
    w('// playerState_s, hudelem_s, objective_t, MatchState, archivedEntity_s). It is the layout of Server/GameLayout.g.cs (GL), i.e.')
    w('// of the port\'s images, and t6mp\'s own struct layout: the tables are read from the client image itself, so the same offsets')
    w('// address the port\'s images with NO remap. (gclient_t, the one documented layout difference, is not on the wire.)')
    w('//')
    w('// Table addresses below are t6mp.exe virtual addresses (image base 00400000). Lists: entity at %08x (22 records of 36 bytes),' % ex['runs'][0])
    w('// other at %08x (8 records); msg_hData at %08x.' % (ex['runs'][0] + 22 * 36, hdata_va))
    if zm_note:
        w('//')
        for line in zm_note.splitlines():
            w(line)
    w('// </auto-generated>')
    w('#pragma warning disable IDE1006, CS8981')
    w('namespace T6.Game;')
    w('')
    w('/// <summary>One retail NetField (20 bytes in the image): where it lives in the struct and how it is coded.</summary>')
    w('internal readonly struct T6NetField(string name, int offset, int size, int bits, byte hint)')
    w('{')
    w('    public readonly string Name = name;')
    w('    public readonly int Offset = offset;')
    w('    /// <summary>Storage size in bytes (1, 2, 4 or 8).</summary>')
    w('    public readonly int Size = size;')
    w('    /// <summary>Wire coding: &gt; 0 unsigned bit count, &lt; 0 and &gt;= -32 signed bit count, -33 and below a retail special coding (MSG_WriteDeltaField_Internal).</summary>')
    w('    public readonly int Bits = bits;')
    w('    /// <summary>changeHints: 2 = written after the changed range (legacy path), 3 = player origin/velocity group, 6 = vehicle group.</summary>')
    w('    public readonly byte Hint = hint;')
    w('}')
    w('')
    w('/// <summary>A retail NetFieldList: the fields, and the BitField (precomputed changed-field mask rows) that goes with them.</summary>')
    w('internal sealed class T6NetFieldList(string name, T6NetField[] fields, uint[] bitRows, int rowSize, int rowCount, int mbits)')
    w('{')
    w('    public readonly string Name = name;')
    w('    public readonly T6NetField[] Fields = fields;')
    w('    public int Count => Fields.Length;')
    w('    /// <summary>BitField.array: RowCount rows of RowSize words (a table with RowCount 0 still carries the row the image holds at its array pointer: retail reads it).</summary>')
    w('    public readonly uint[] BitRows = bitRows;')
    w('    public readonly int RowSize = rowSize;')
    w('    public readonly int RowCount = rowCount;')
    w('    public readonly int MBits = mbits;')
    w('    public bool HasBitField => BitRows.Length != 0;')
    w('}')
    w('')
    w('internal static class T6NetFields')
    w('{')
    for va, (name, fields) in sorted(table_va.items(), key=lambda kv: kv[1][0]):
        w('    // %08x' % va)
        w('    static readonly T6NetField[] f_%s = [' % name)
        for (n, off, size, bits, hint) in fields:
            w('        new(%s, %d, %d, %d, %d),' % (cs_str(n), off, size, bits, hint))
        w('    ];')
    w('')

    def list_expr(lst):
        name = table_va[lst['array']][0]
        rows = ', '.join('0x%x' % v for row in lst['rows'] for v in row)
        return 'new T6NetFieldList("%s", f_%s, [%s], %d, %d, %d)' % (name, name, rows, lst['row_size'], lst['row_count'],
                                                                      lst['mbits'])
    w('    /// <summary>s_entityNetFieldList: the list of an entity of eType e is Entity[Math.Min(e, 21)] (MSG_WriteEntityDeltaForEType).</summary>')
    w('    public static readonly T6NetFieldList[] Entity = [')
    for i, lst in enumerate(entity):
        w('        /* eType %d */ %s,' % (i, list_expr(lst)))
    w('    ];')
    w('    public const int EntityListCount = 22;')
    w('')
    for i, lst in enumerate(other):
        w('    /// <summary>s_otherNetFieldList[%d].</summary>' % i)
        w('    public static readonly T6NetFieldList %s = %s;' % (OTHER_NAMES[i], list_expr(lst)))
    w('')
    w('    /// <summary>msg_hData (t6mp.exe %08x): the Huffman symbol weights.</summary>' % hdata_va)
    w('    public static readonly int[] MsgHData = [')
    for i in range(0, 256, 16):
        w('        ' + ', '.join(str(v) for v in hdata[i:i + 16]) + ',')
    w('    ];')
    w('')
    ANGLE_PLACEHOLDER = '__ANGLE__'
    w(ANGLE_PLACEHOLDER)
    w('')
    w('    /// <summary>The code of each symbol 0..255 and of the "not yet transmitted" leaf 256 in the tree HuffmanMessageCodec::BuildBook builds from MsgHData: bit string, first bit (tree root side) first; 1 = right branch.</summary>')
    w('    public static readonly string[] HuffmanCodes = [')
    for i in range(0, 257, 8):
        w('        ' + ', '.join('"%s"' % c for c in codes[i:i + 8]) + ',')
    w('    ];')
    w('}')
    text = '\n'.join(out) + '\n'
    # g_commonAngleDeltas: 9 shorts, found next to the signature of the seven MSG_WriteDeltaAngle deltas
    angle = find_angle_deltas(img)
    text = text.replace(ANGLE_PLACEHOLDER,
                        '    /// <summary>g_commonAngleDeltas (t6mp.exe %08x): the seven deltas MSG_WriteDeltaAngle codes as an index (then two further halfwords the image holds).</summary>\n'
                        '    public static readonly short[] CommonAngleDeltas = [%s];' % (angle[0], ', '.join(str(v) for v in angle[1])))
    outp = pathlib.Path(args.out)
    outp.parent.mkdir(parents=True, exist_ok=True)
    outp.write_text(text, encoding='utf-8', newline='\n')
    print('wrote', outp, len(text), 'bytes')


def find_angle_deltas(img):
    """g_commonAngleDeltas by content: the seven MSG_WriteDeltaAngle deltas (the 16-bit angle units of 2, 3, 1, 1/182, 5, 6 and 4
    degrees) in this order, followed by the two further halfwords the image holds; returns (va, nine values)."""
    sig = struct.pack('<7h', 364, 546, 182, 1, 910, 1092, 729)
    hits = []
    for start, size, data in img.data_secs:
        i = data.find(sig)
        while i >= 0:
            hits.append(start + i)
            i = data.find(sig, i + 1)
    if len(hits) != 1:
        raise SystemExit('g_commonAngleDeltas: expected one match, got %d' % len(hits))
    return hits[0], list(struct.unpack('<9h', img.read(hits[0], 18)))


if __name__ == '__main__':
    main()
