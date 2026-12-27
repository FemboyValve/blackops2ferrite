using T6.Content.Hks;
using T6.Content.Loader;

namespace T6.Content.LuiCod;

// ============================================================================
// The client's DDL (data definition language) runtime as t6mp's hardware profile uses it, transcribed from the
// decrypted t6mp image (addresses in every banner). t6mp's DDL is a newer build than the dedicated server's recovered
// ddl_api.obj (reference Engine/Modules): same structures (ddlDef_t / ddlStructDef_t / ddlMemberDef_t / ddlEnumDef_t
// / ddlHash_t, ddlState_t {absoluteOffset, arrayIndex, member, ddl, returnCode}), different entry points (name lookup
// by hash, a leaf iterator by absolute offset).
//
// Definitions live in the zone memory (ASSET_TYPE_DDL 0x2d, XAssetDatabase.Memory); buffers are managed byte arrays
// (the engine's .bss buffers). Offsets are in bits, counted after the 0x180-bit (0x30-byte) buffer header.
// ============================================================================

/// <summary>ddlState_t (0x14 bytes): the member at a bit offset of a buffer laid out by a DDL definition.</summary>
internal struct LuiCodDdlState
{
    public int absoluteOffset;   // +0x00
    public int arrayIndex;       // +0x04
    public uint member;          // +0x08 ddlMemberDef_t *
    public uint ddl;             // +0x0c ddlDef_t *
    public int returnCode;       // +0x10 ddlReturnCodes_e
}

internal static class LuiCodDdl
{
    // ddlPrimitiveTypes_e / ddlReturnCodes_e (ghidra_types.h 17232-17256).
    public const int DDL_INT_TYPE = 3;
    public const int DDL_FLOAT_TYPE = 5;
    public const int DDL_FIXEDPOINT_TYPE = 6;
    public const int DDL_STRING_TYPE = 7;
    public const int DDL_STRUCT_TYPE = 8;
    public const int DDL_ENUM_TYPE = 9;
    public const int DDL_RC_SUCCESS = 0;
    public const int DDL_RC_BUFFER_IO_ERROR = -2;
    public const int DDL_RC_MEMBER_NULL = -4;
    public const int DDL_RC_MEMBER_INVALID = -5;
    public const int DDL_RC_OFFSET_INVALID = -6;

    // ddlDef_t / ddlStructDef_t / ddlMemberDef_t / ddlEnumDef_t / ddlHash_t (Loader Layout.g.cs, class L).
    const uint Def_version = 0, Def_size = 4, Def_structList = 8, Def_enumList = 16, Def_next = 24;
    const uint Struct_Size = 20, Struct_memberCount = 8, Struct_members = 12, Struct_hashTable = 16;
    const uint Member_Size = 44, Member_name = 0, Member_size = 4, Member_offset = 8, Member_type = 12,
        Member_externalIndex = 16, Member_min = 20, Member_arraySize = 32, Member_enumIndex = 36;
    const uint Enum_Size = 16, Enum_memberCount = 4, Enum_members = 8, Enum_hashTable = 12;

    static XMemory Z => (LuiCodEngine.Current.Assets ?? throw new InvalidOperationException("LuiCodEngine.Assets is not set"))
        .Database.Memory;

    static ReadOnlySpan<byte> ZString(uint address)
    {
        var tail = Z.Tail(address);
        int n = tail.IndexOf((byte)0);
        return n < 0 ? tail : tail[..n];
    }

    public static int MemberType(uint member) => Z.I32(member + Member_type);
    public static ReadOnlySpan<byte> MemberName(uint member) => ZString(Z.U32(member + Member_name));
    static int MemberSize(uint member) => Z.I32(member + Member_size);
    public static int MemberArraySize(uint member) => Z.I32(member + Member_arraySize);
    /// <summary>ddlMemberDef_t.size in bits (a struct: its whole size).</summary>
    public static int MemberSizeBits(uint member) => MemberSize(member);

    /// <summary>The member names of the struct a state stands on (empty for a leaf, an unindexed array or no member).</summary>
    public static List<byte[]> DDL_StructMemberNames(in LuiCodDdlState state)
    {
        var names = new List<byte[]>();
        uint member = state.member;
        if (member == 0 || MemberType(member) != DDL_STRUCT_TYPE || (MemberArraySize(member) > 1 && state.arrayIndex == -1))
            return names;
        uint child = Z.U32(state.ddl + Def_structList) + (uint)Z.I32(member + Member_externalIndex) * Struct_Size;
        int count = Z.I32(child + Struct_memberCount);
        uint members = Z.U32(child + Struct_members);
        for (int i = 0; i < count; ++i)
            names.Add(ZString(Z.U32(members + (uint)i * Member_Size + Member_name)).ToArray());
        return names;
    }
    public static int MemberEnumIndex(uint member) => Z.I32(member + Member_enumIndex);
    static int DefSize(uint ddl) => Z.I32(ddl + Def_size);

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 004ca0d0: DDL_LoadAsset(fileName): DB_FindXAssetHeader(ASSET_TYPE_DDL, name, 1, -1) (0060b610); the
    // ddlRoot's definition list (+4) is walked through next (+0x18) for the one with the highest version (a later
    // entry wins only when strictly greater: cmovg). NULL when the asset or its list is missing.
    // ---------------------------------------------------------------------------------------------------------------
    public static uint DDL_LoadAsset(string fileName)
    {
        var db = (LuiCodEngine.Current.Assets ?? throw new InvalidOperationException("LuiCodEngine.Assets is not set")).Database;
        uint root = db.FindXAssetHeader(XAssetType.Ddl, fileName);
        if (root == 0)
            return 0;
        uint best = Z.U32(root + 4);
        for (uint d = best; d != 0; d = Z.U32(d + Def_next))
        {
            if (Z.I32(d + Def_version) > Z.I32(best + Def_version))
                best = d;
        }
        return best;
    }

    // t6mp 00408fd0 (DDL_GetBufferSize): NULL -> 0; else the byte size of size + 0x180 bits, rounded up.
    public static int DDL_GetBufferSize(uint ddl)
    {
        if (ddl == 0)
            return 0;
        int bits = DefSize(ddl) + 0x180;
        return bits % 8 == 0 ? bits / 8 : bits / 8 + 1;
    }

    // t6mp 00469f50: DDL_ZeroState: member NULL, offset 0, arrayIndex -1, ddl NULL (returnCode untouched).
    public static void DDL_ZeroState(ref LuiCodDdlState state)
    {
        state.member = 0;
        state.absoluteOffset = 0;
        state.arrayIndex = -1;
        state.ddl = 0;
    }

    // t6mp 004770c0: DDL_GetRootState(state, ddl): DDL_ZeroState, then state.ddl = ddl.
    public static void DDL_GetRootState(ref LuiCodDdlState state, uint ddl)
    {
        DDL_ZeroState(ref state);
        state.ddl = ddl;
    }

    // =============================================================================================================
    // Buffer bits
    // =============================================================================================================

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0049d2e0: DDL_Buffer_ReadBits(buffer, bitOffset, bitCount): little-endian bit order after the 0x180-bit
    // header; a leading partial byte, whole bytes, a trailing partial byte.
    // ---------------------------------------------------------------------------------------------------------------
    public static uint DDL_Buffer_ReadBits(byte[] buffer, int offset, int bits)
    {
        int bit = offset + 0x180;
        int pos = bit >> 3;
        int shift = bit & 7;
        uint value = 0;
        int got = 0;
        if (shift != 0)
        {
            got = 8 - shift;
            if (bits < got)
                got = bits;
            value = (uint)(buffer[pos] >> shift) & ((1u << got) - 1);
            bits -= got;
            ++pos;
        }
        int tail = bits & 7;
        bits -= tail;
        while (got < bits)   // retail compares the running shift with the whole-byte bit count
        {
            value |= (uint)buffer[pos] << got;
            got += 8;
            ++pos;
        }
        if (tail != 0)
            value |= ((uint)buffer[pos] & ((1u << tail) - 1)) << got;
        return value;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 004ccbe0: DDL_Buffer_WriteBits(buffer, bitOffset, bitCount, value): bit by bit from the value's low bit
    // (the mask rotates), after the 0x180-bit header.
    // ---------------------------------------------------------------------------------------------------------------
    public static void DDL_Buffer_WriteBits(byte[] buffer, int offset, int bits, uint value)
    {
        int bit = offset + 0x180;
        int pos = bit >> 3;
        int shift = bit & 7;
        uint mask = 1;
        for (int i = 0; i < bits; ++i)
        {
            byte b = (byte)(1 << shift);
            if ((value & mask) != 0)
                buffer[pos] |= b;
            else
                buffer[pos] &= (byte)~b;
            if (++shift == 8)
            {
                shift = 0;
                ++pos;
            }
            mask = (mask << 1) | (mask >> 31);
        }
    }

    // =============================================================================================================
    // Buffer header and reset
    // =============================================================================================================

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00570ce0: DDL_ResetBuffer(buffer, size, ddl): memset(buffer, 0, size); a size below DDL_GetBufferSize
    // prints Com_Printf(1, "DDL: Buffer validation error - buffer is not large enough to accommodate this DDL. %d bytes
    // required.\n") (00c11748); then 008f9760 (DDL_ResetBufferInternal).
    // ---------------------------------------------------------------------------------------------------------------
    public static void DDL_ResetBuffer(byte[] buffer, int size, uint ddl)
    {
        Array.Clear(buffer, 0, size);
        int need = DDL_GetBufferSize(ddl);
        if (size < need)
            LuiCodSeam.Print($"DDL: Buffer validation error - buffer is not large enough to accommodate this DDL. {need} bytes required.\n");
        DDL_ResetBufferInternal(buffer, size, ddl);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 008f9760: DDL_ResetBufferInternal (buffer in ESI, ddl in EDI, size in EAX): with a buffer and a ddl,
    // memset(buffer, 0, size) and the header {0, ddl->version, flags 0, codeVersion 2, magic 0xbeef} written by
    // 0048ade0 (DDL_WriteHeader: the magic and code version are checked first, "Tried to write a ddl header where
    // magic marker wasn't DDL_MAGIC_MARKER ..." otherwise) / 008fa120 (big-endian dwords at +0 and +4, the byte at +8,
    // byte-swapped words at +0xa and +0xc).
    // ---------------------------------------------------------------------------------------------------------------
    public static void DDL_ResetBufferInternal(byte[]? buffer, int size, uint ddl)
    {
        if (buffer == null || ddl == 0)
            return;
        Array.Clear(buffer, 0, size);
        uint version = Z.U32(ddl + Def_version);
        buffer[0] = buffer[1] = buffer[2] = buffer[3] = 0;
        buffer[4] = (byte)(version >> 24);
        buffer[5] = (byte)(version >> 16);
        buffer[6] = (byte)(version >> 8);
        buffer[7] = (byte)version;
        buffer[8] = 0;
        buffer[0xa] = 0x00;
        buffer[0xb] = 0x02;
        buffer[0xc] = 0xbe;
        buffer[0xd] = 0xef;
    }

    /// <summary>ddlHeader_t as 008fa120 reads it out of a buffer (the dwords and words byte-swapped).</summary>
    public struct LuiCodDdlHeader
    {
        public uint header;        // +0
        public uint version;       // +4
        public byte flags;         // +8
        public ushort codeVersion; // +0xa
        public ushort magic;       // +0xc
    }

    // t6mp 00704e40 -> 008fa120: DDL_ReadHeader(buffer, header): the big-endian dwords at +0 / +4, the byte at +8 and the
    // big-endian words at +0xa / +0xc.
    public static LuiCodDdlHeader DDL_ReadHeader(byte[] buffer) => new()
    {
        header = (uint)(buffer[0] << 24 | buffer[1] << 16 | buffer[2] << 8 | buffer[3]),
        version = (uint)(buffer[4] << 24 | buffer[5] << 16 | buffer[6] << 8 | buffer[7]),
        flags = buffer[8],
        codeVersion = (ushort)(buffer[0xa] << 8 | buffer[0xb]),
        magic = (ushort)(buffer[0xc] << 8 | buffer[0xd]),
    };

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 005a24a0: DDL_ValidateBuffer(buffer, size, ddl, ddlName, altDdlName): 006fc980; a failed validation resets
    // the buffer (008f9760(buffer, size, ddl)). Returns 006fc980's result.
    // ---------------------------------------------------------------------------------------------------------------
    public static bool DDL_ValidateBuffer(byte[] buffer, int size, uint ddl, ReadOnlySpan<byte> ddlName, ReadOnlySpan<byte> altDdlName)
    {
        bool valid = DDL_ValidateBufferInternal(buffer, size, ddl, ddlName, altDdlName);
        if (!valid)
            DDL_ResetBufferInternal(buffer, size, ddl);
        return valid;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 006fc980: the buffer size check (DDL_GetBufferSize inlined; NULL ddl -> 0): a smaller buffer prints
    // Com_Printf(1, "DDL: Buffer validation error - buffer is not large enough to accommodate this DDL. %d bytes
    // required.\n") (00c11748) and goes on; then 008fa060. A failed check with tu3_resetStatsOnFailedValidate
    // (02f64af0; Dvar_GetBool 00478710) set also resets the buffer (008f9760).
    // ---------------------------------------------------------------------------------------------------------------
    static bool DDL_ValidateBufferInternal(byte[] buffer, int size, uint ddl, ReadOnlySpan<byte> ddlName, ReadOnlySpan<byte> altDdlName)
    {
        int need = DDL_GetBufferSize(ddl);
        if (size < need)
            LuiCodSeam.Print($"DDL: Buffer validation error - buffer is not large enough to accommodate this DDL. {need} bytes required.\n");
        bool valid = DDL_CheckVersion(buffer, size, ddl, ddlName, altDdlName);
        if (!valid && Dvars.Dvar_GetBool(Dvars.Current.Dvar_FindVar("tu3_resetStatsOnFailedValidate"u8)))
            DDL_ResetBufferInternal(buffer, size, ddl);
        return valid;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 008fa060: the header test: the header (008fa120) must have codeVersion 2 and a non-zero version, else 0.
    // version == ddl->version: 1. A different version is converted from the named DDL asset's older definition
    // (0045f4a0 / 004b3150 a LargeLocal of `size` bytes, 008f9fe0 per non-empty name: 00575c90 finds the definition
    // of the buffer's version, 005cb950 converts; 1 on success, else the next name; 00451460 frees): the DDL
    // converter (ddl_converter.obj) is not transcribed, a loud trap (reached only with a file from another version).
    // ---------------------------------------------------------------------------------------------------------------
    static bool DDL_CheckVersion(byte[] buffer, int size, uint ddl, ReadOnlySpan<byte> ddlName, ReadOnlySpan<byte> altDdlName)
    {
        LuiCodDdlHeader header = DDL_ReadHeader(buffer);
        if (header.codeVersion != 2 || header.version == 0)
            return false;
        if (header.version == Z.U32(ddl + Def_version))
            return true;
        throw new HksTrapException(0x008fa09d,
            $"DDL_ValidateBuffer: a buffer of version {header.version} for {System.Text.Encoding.Latin1.GetString(ddlName)} (current {Z.U32(ddl + Def_version)}) needs the DDL converter (008f9fe0), not transcribed");
    }

    // =============================================================================================================
    // Lookup
    // =============================================================================================================

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 006ba1d0: the member of a struct by name. The name is copied (I_strncpyz, 0x100) and lowercased (I_strlwr
    // 005ae190: 'A'..'Z'); its hash (0x1505, * 33 + signed char) is binary-searched in the struct's hash table for
    // the FIRST entry with that hash; a following entry with the same hash (a collision) resolves by name (008fa260:
    // from that entry on, the member whose name strcmp-equals (00555a80) the lowercased name, else NULL). Without a
    // collision the member is taken on the hash alone.
    // ---------------------------------------------------------------------------------------------------------------
    static uint DDL_Lookup_FindMember(ReadOnlySpan<byte> name, uint structDef)
    {
        int len = name.IndexOf((byte)0);
        if (len < 0)
            len = name.Length;
        if (len > 0xff)
            len = 0xff;
        Span<byte> lower = stackalloc byte[len];
        for (int i = 0; i < len; ++i)
        {
            byte c = name[i];
            lower[i] = (byte)((sbyte)c - 0x41 is >= 0 and <= 0x19 ? c + 0x20 : c);
        }
        int hash = 0x1505;
        foreach (byte c in lower)
            hash = unchecked(hash * 33 + (sbyte)c);
        int count = Z.I32(structDef + Struct_memberCount);
        uint table = Z.U32(structDef + Struct_hashTable);
        uint members = Z.U32(structDef + Struct_members);
        int lo = 0, hi = count - 1;
        while (lo <= hi)
        {
            int mid = (lo + hi) / 2;
            int h = Z.I32(table + (uint)mid * 8);
            if (hash > h)
            {
                lo = mid + 1;
                continue;
            }
            if (hash < h || (mid > 0 && Z.I32(table + (uint)(mid - 1) * 8) == h))
            {
                hi = mid - 1;
                continue;
            }
            if (mid + 1 != count && Z.I32(table + (uint)(mid + 1) * 8) == h)
            {
                for (int i = mid; i < count; ++i)
                {
                    uint m = members + (uint)Z.I32(table + (uint)i * 8 + 4) * Member_Size;
                    if (StrCmpSigned(MemberName(m), lower) == 0)
                        return m;
                }
                return 0;
            }
            return members + (uint)Z.I32(table + (uint)mid * 8 + 4) * Member_Size;
        }
        return 0;
    }

    // t6mp 00555a80 (strcmp over signed chars; 0 when equal).
    static int StrCmpSigned(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        for (int i = 0; ; ++i)
        {
            int ca = i < a.Length ? (sbyte)a[i] : 0, cb = i < b.Length ? (sbyte)b[i] : 0;
            if (ca != cb)
                return ca >= cb ? 1 : -1;
            if (ca == 0)
                return 0;
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 004b3940: DDL_MoveToName(from, name, out) (0 when either state is NULL -- both are references here).
    //   * No member yet (a root state): the root struct's (structList[0]) member by name; out = {offset = its
    //     offset, arrayIndex -1}.
    //   * An array member (arraySize > 1) not yet indexed (arrayIndex -1): with an enum index, the enum's entry by
    //     Com_HashString(name, 0) (binary search for the first entry of that hash; a collision resolves with
    //     I_stricmp from there (008fa2b0), -1 when none); otherwise atoi(name), rejected when >= arraySize (a
    //     negative index is not rejected). out = {member, arrayIndex = index, offset + (size / arraySize) * index}.
    //   * Otherwise a struct or enum member descends into structList[externalIndex] by name; out = {offset = from's
    //     offset + the member's offset, arrayIndex -1}. Any other member: 0.
    // out.ddl = from.ddl on success; 1 / 0.
    // ---------------------------------------------------------------------------------------------------------------
    public static bool DDL_MoveToName(in LuiCodDdlState from, ReadOnlySpan<byte> name, ref LuiCodDdlState result)
    {
        uint member = from.member;
        if (member == 0)
        {
            if (from.ddl == 0)
                throw new HksTrapException(0x004b3940,
                    $"DDL_MoveToName(\"{System.Text.Encoding.Latin1.GetString(name)}\") on a root state without a definition: retail dereferences NULL (the definition's owner was never initialised)");
            uint m = DDL_Lookup_FindMember(name, Z.U32(from.ddl + Def_structList));
            result.member = m;
            if (m == 0)
                return false;
            result.arrayIndex = -1;
            result.absoluteOffset = Z.I32(m + Member_offset);
            result.ddl = from.ddl;
            return true;
        }
        int arraySize = MemberArraySize(member);
        if (arraySize > 1 && from.arrayIndex == -1)
        {
            int enumIndex = Z.I32(member + Member_enumIndex);
            int index;
            if (enumIndex > -1)
            {
                uint enumDef = Z.U32(from.ddl + Def_enumList) + (uint)enumIndex * Enum_Size;
                index = DDL_Lookup_FindEnumIndex(enumDef, name);
                if (index == -1)
                    return false;
            }
            else
            {
                index = LuiCodSeam.atoi(LuiCStr.Copy(name));
                if (index >= arraySize)
                    return false;
            }
            result.member = member;
            result.absoluteOffset = MemberSize(member) / arraySize * index + from.absoluteOffset;
            result.arrayIndex = index;
            result.ddl = from.ddl;
            return true;
        }
        int type = MemberType(member);
        if (type != DDL_STRUCT_TYPE && type != DDL_ENUM_TYPE)
            return false;
        uint child = Z.U32(from.ddl + Def_structList) + (uint)Z.I32(member + Member_externalIndex) * Struct_Size;
        uint found = DDL_Lookup_FindMember(name, child);
        result.member = found;
        if (found == 0)
            return false;
        result.arrayIndex = -1;
        result.absoluteOffset = Z.I32(found + Member_offset) + from.absoluteOffset;
        result.ddl = from.ddl;
        return true;
    }

    // The enum-entry search of 004b39b0..004b3a54 (binary search on Com_HashString(name, 0) (005baac0), collision
    // walk 008fa2b0 with I_stricmp (005b9a00)): the entry's index, or -1.
    static int DDL_Lookup_FindEnumIndex(uint enumDef, ReadOnlySpan<byte> name)
    {
        int count = Z.I32(enumDef + Enum_memberCount);
        uint table = Z.U32(enumDef + Enum_hashTable);
        int hash = Ui.T6UiAssets.ComHashString(name);
        int lo = 0, hi = count - 1;
        while (lo <= hi)
        {
            int mid = (lo + hi) / 2;
            int h = Z.I32(table + (uint)mid * 8);
            if (hash > h)
            {
                lo = mid + 1;
                continue;
            }
            if (hash < h || (mid > 0 && Z.I32(table + (uint)(mid - 1) * 8) == h))
            {
                hi = mid - 1;
                continue;
            }
            if (mid + 1 != count && Z.I32(table + (uint)(mid + 1) * 8) == h)
            {
                uint names = Z.U32(enumDef + Enum_members);
                for (int i = mid; i < count; ++i)
                {
                    int index = Z.I32(table + (uint)i * 8 + 4);
                    if (Ui.T6UiAssets.IStrEqual(ZString(Z.U32(names + (uint)index * 4)), name))
                        return index;
                }
                return -1;
            }
            return Z.I32(table + (uint)mid * 8 + 4);
        }
        return -1;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00653580: DDL_MoveToIndex(from, index, result, noBoundsCheck): no member -> 0. Without noBoundsCheck an
    // index >= member->arraySize (signed) -> 0. Else result = {offset = (size / arraySize) * index + from's offset,
    // arrayIndex = index, member, ddl = from's}; 1. (Every profile caller passes noBoundsCheck 1.)
    // ---------------------------------------------------------------------------------------------------------------
    public static bool DDL_MoveToIndex(in LuiCodDdlState from, int index, ref LuiCodDdlState result, bool noBoundsCheck)
    {
        uint member = from.member;
        if (member == 0)
            return false;
        if (!noBoundsCheck && index >= MemberArraySize(member))
            return false;
        int fromOffset = from.absoluteOffset;
        uint ddl = from.ddl;
        result.member = member;
        result.absoluteOffset = MemberSize(member) / MemberArraySize(member) * index + fromOffset;
        result.arrayIndex = index;
        result.ddl = ddl;
        return true;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 005f3ae0: DDL_MoveTo(from, result, count, names...): result = from (offset, arrayIndex, ddl, member), then
    // DDL_MoveToName(result, name, result) for each name; 0 at the first failure, else 1.
    // ---------------------------------------------------------------------------------------------------------------
    public static bool DDL_MoveTo(in LuiCodDdlState from, ref LuiCodDdlState result, params ReadOnlySpan<byte[]> names)
    {
        result.absoluteOffset = from.absoluteOffset;
        result.arrayIndex = from.arrayIndex;
        result.ddl = from.ddl;
        result.member = from.member;
        foreach (byte[] name in names)
        {
            LuiCodDdlState current = result;
            if (!DDL_MoveToName(current, name, ref result))
                return false;
        }
        return true;
    }

    // =============================================================================================================
    // Leaf iteration (by absolute offset)
    // =============================================================================================================

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00590470: the leaf member of a struct at an absolute bit offset (recursive): struct members recurse into
    // structList[externalIndex] once per array element (base + offset + (size / arraySize) * i); a leaf matches when
    // offset + base + (size / arraySize) * i == target, and reports i as the array index (-1 when arraySize <= 1).
    // ---------------------------------------------------------------------------------------------------------------
    static uint DDL_FindLeafAtOffset(uint structDef, uint ddl, int baseOffset, int target, out int arrayIndex)
    {
        int count = Z.I32(structDef + Struct_memberCount);
        uint members = Z.U32(structDef + Struct_members);
        for (int k = 0; k < count; ++k)
        {
            uint m = members + (uint)k * Member_Size;
            int arraySize = MemberArraySize(m);
            if (MemberType(m) == DDL_STRUCT_TYPE)
            {
                uint child = Z.U32(ddl + Def_structList) + (uint)Z.I32(m + Member_externalIndex) * Struct_Size;
                for (int i = 0; i < arraySize; ++i)
                {
                    uint r = DDL_FindLeafAtOffset(child, ddl, MemberSize(m) / arraySize * i + Z.I32(m + Member_offset) + baseOffset,
                        target, out arrayIndex);
                    if (r != 0)
                        return r;
                }
            }
            else
            {
                int cur = baseOffset;
                for (int i = 0; i < arraySize; ++i)
                {
                    if (target == Z.I32(m + Member_offset) + cur)
                    {
                        arrayIndex = arraySize > 1 ? i : -1;
                        return m;
                    }
                    cur += MemberSize(m) / arraySize;
                }
            }
        }
        arrayIndex = 0;
        return 0;
    }

    // t6mp 00421180: the first leaf of a definition: state = {offset 0, ddl}, the leaf at offset 0 of the root struct
    // (structList[0]) with its array index; true when one exists.
    public static bool DDL_IterateLeavesFirst(ref LuiCodDdlState state, uint ddl)
    {
        state.ddl = ddl;
        state.absoluteOffset = 0;
        uint m = DDL_FindLeafAtOffset(Z.U32(ddl + Def_structList), ddl, 0, 0, out int index);
        state.member = m;
        state.arrayIndex = index;
        return m != 0;
    }

    // t6mp 0051aad0: the next leaf: the one at offset + (size / arraySize) of the current member; found: that state,
    // true. Not found: the result keeps the current state, false.
    public static bool DDL_IterateLeavesNext(in LuiCodDdlState current, ref LuiCodDdlState result)
    {
        uint m = current.member;
        int target = MemberSize(m) / MemberArraySize(m) + current.absoluteOffset;
        uint ddl = current.ddl;
        uint next = DDL_FindLeafAtOffset(Z.U32(ddl + Def_structList), ddl, 0, target, out int index);
        result.ddl = ddl;
        if (next != 0)
        {
            result.member = next;
            result.absoluteOffset = target;
            result.arrayIndex = index;
            return true;
        }
        result.member = current.member;
        result.absoluteOffset = current.absoluteOffset;
        result.arrayIndex = current.arrayIndex;
        return false;
    }

    // =============================================================================================================
    // Get / set
    // =============================================================================================================

    // The common prologue of the t6mp getters / setters: no buffer -> fail (no return code); no member ->
    // DDL_RC_MEMBER_NULL; a struct / enum member -> DDL_RC_MEMBER_INVALID; offset >= ddl->size ->
    // DDL_RC_OFFSET_INVALID.
    static bool DDL_CheckLeaf(ref LuiCodDdlState state, byte[]? buffer)
    {
        if (buffer == null)
            return false;
        if (state.member == 0)
        {
            state.returnCode = DDL_RC_MEMBER_NULL;
            return false;
        }
        int type = MemberType(state.member);
        if (type == DDL_STRUCT_TYPE || type == DDL_ENUM_TYPE)
        {
            state.returnCode = DDL_RC_MEMBER_INVALID;
            return false;
        }
        if (state.absoluteOffset >= DefSize(state.ddl))
        {
            state.returnCode = DDL_RC_OFFSET_INVALID;
            return false;
        }
        return true;
    }

    static int ElementBits(uint member) => MemberSize(member) / MemberArraySize(member);

    // Written values mark the buffer header's +8 byte (bit 0: modified).
    static void MarkModified(byte[] buffer) => buffer[8] |= 1;

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 005d8c00: DDL_GetString(state, buffer): the common prologue (a failed one returns "" (00c18f98)), then
    // 0041b830 at the state's offset.
    // ---------------------------------------------------------------------------------------------------------------
    static readonly byte[][] s_stringResult = [.. Enumerable.Range(0, 64).Select(_ => new byte[65])];
    static int s_currentStringResult;

    public static LuiCStr DDL_GetString(ref LuiCodDdlState state, byte[]? buffer)
    {
        if (!DDL_CheckLeaf(ref state, buffer))
            return LuiCStr.Copy(""u8);
        return DDL_ReadStringValueInternal(ref state, state.absoluteOffset, buffer!);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0041b830: DDL_ReadStringValueInternal(state, offset, buffer): the next of 64 rotating 65-byte results
    // (02e28098, index 02e290d8), its first 0x40 bytes zeroed; at most min(0x40, (size / max(arraySize, 1)) / 8) bytes
    // up to a NUL, then a NUL at that limit; a negative offset returns the zeroed result with DDL_RC_BUFFER_IO_ERROR.
    // The index advances after the read.
    // ---------------------------------------------------------------------------------------------------------------
    static LuiCStr DDL_ReadStringValueInternal(ref LuiCodDdlState state, int offset, byte[] buffer)
    {
        int slot = s_currentStringResult & 63;
        s_currentStringResult = slot;
        byte[] result = s_stringResult[slot];
        Array.Clear(result, 0, 0x40);
        uint member = state.member;
        int arraySize = MemberArraySize(member);
        int bytes = MemberSize(member) / (arraySize > 1 ? arraySize : 1) / 8;
        int limit = bytes < 0x40 ? bytes : 0x40;
        if (offset < 0)
        {
            s_currentStringResult = slot + 1;
            state.returnCode = DDL_RC_BUFFER_IO_ERROR;
            return LuiCStr.At(result);
        }
        for (int i = 0; i < limit; ++i)
        {
            byte c = (byte)DDL_Buffer_ReadBits(buffer, offset, 8);
            offset += 8;
            result[i] = c;
            if (c == 0)
                break;
        }
        result[limit] = 0;
        s_currentStringResult = slot + 1;
        state.returnCode = DDL_RC_SUCCESS;
        return LuiCStr.At(result);
    }

    /// <summary>ddlValue_t (8 bytes): the int / uint / float / fixed-point / int64 value (the dwords) or, for a
    /// string, the pointer DDL_ReadStringValueInternal returned.</summary>
    public struct LuiCodDdlValue
    {
        public uint w0, w1;
        public LuiCStr stringValue;
        public readonly int intValue => (int)w0;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0054e470: DDL_GetValue(state, value, buffer): no buffer -> 0 (no return code); no member ->
    // DDL_RC_MEMBER_NULL, 0; a struct / enum member -> DDL_RC_MEMBER_INVALID, 0; offset >= ddl->size ->
    // DDL_RC_OFFSET_INVALID, 0; else 008f9ef0 (offset in EAX, buffer in ECX), which reads by type (jump table
    // 008f9fc0): BYTE / SHORT / UINT (0..2) 008f9ce0, INT (3) 008f9d20, INT64 (4) 008f9d90, FLOAT (5) 008f9e00,
    // FIXEDPOINT (6) 008f9e70, STRING (7) 0041b830; 1. A type above 7 returns 0.
    // ---------------------------------------------------------------------------------------------------------------
    public static bool DDL_GetValue(ref LuiCodDdlState state, ref LuiCodDdlValue value, byte[]? buffer)
    {
        if (!DDL_CheckLeaf(ref state, buffer))
            return false;
        int offset = state.absoluteOffset;
        switch (MemberType(state.member))
        {
            case 0:
            case 1:
            case 2:
                value.w0 = DDL_ReadUIntValueInternal(ref state, offset, buffer!);
                return true;
            case DDL_INT_TYPE:
                value.w0 = (uint)DDL_ReadIntValueInternal(ref state, offset, buffer!);
                return true;
            case 4:
                (value.w0, value.w1) = DDL_ReadInt64ValueInternal(ref state, offset, buffer!);
                return true;
            case DDL_FLOAT_TYPE:
                value.w0 = BitConverter.SingleToUInt32Bits(DDL_ReadFloatValueInternal(ref state, offset, buffer!));
                return true;
            case 6:
                value.w0 = BitConverter.SingleToUInt32Bits(DDL_ReadFixedPointValueInternal(ref state, offset, buffer!));
                return true;
            case DDL_STRING_TYPE:
                value.stringValue = DDL_ReadStringValueInternal(ref state, offset, buffer!);
                return true;
            default:
                return false;
        }
    }

    // t6mp 008f9ce0: DDL_ReadUIntValueInternal: element bits (size / arraySize) outside 1..32 or a negative offset:
    // DDL_RC_BUFFER_IO_ERROR, 0; else DDL_RC_SUCCESS and the bits.
    static uint DDL_ReadUIntValueInternal(ref LuiCodDdlState state, int offset, byte[] buffer)
    {
        int bits = ElementBits(state.member);
        if (offset < 0 || (uint)(bits - 1) > 0x1f)
        {
            state.returnCode = DDL_RC_BUFFER_IO_ERROR;
            return 0;
        }
        state.returnCode = DDL_RC_SUCCESS;
        return DDL_Buffer_ReadBits(buffer, offset, bits);
    }

    // t6mp 008f9d20: DDL_ReadIntValueInternal: as 008f9ce0, the bits sign-extended with shl / sar by
    // (0x20 - member->size) & 0x1f (the member's whole size, as retail).
    static int DDL_ReadIntValueInternal(ref LuiCodDdlState state, int offset, byte[] buffer)
    {
        int bits = ElementBits(state.member);
        if (offset < 0 || (uint)(bits - 1) > 0x1f)
        {
            state.returnCode = DDL_RC_BUFFER_IO_ERROR;
            return 0;
        }
        state.returnCode = DDL_RC_SUCCESS;
        uint v = DDL_Buffer_ReadBits(buffer, offset, bits);
        int shift = (0x20 - MemberSize(state.member)) & 0x1f;
        return (int)(v << shift) >> shift;
    }

    // t6mp 008f9d90: DDL_ReadInt64ValueInternal: half = (size / arraySize) / 2 (cdq / sub / sar: toward zero); a
    // negative offset or half outside 1..32: DDL_RC_BUFFER_IO_ERROR, 0. Else the low dword from `half` bits at the
    // offset and the high dword from `half` bits at offset + 32; DDL_RC_SUCCESS.
    static (uint Low, uint High) DDL_ReadInt64ValueInternal(ref LuiCodDdlState state, int offset, byte[] buffer)
    {
        int half = ElementBits(state.member) / 2;
        if (offset < 0 || half <= 0 || half > 0x20)
        {
            state.returnCode = DDL_RC_BUFFER_IO_ERROR;
            return (0, 0);
        }
        uint low = DDL_Buffer_ReadBits(buffer, offset, half);
        uint high = DDL_Buffer_ReadBits(buffer, offset + 0x20, half);
        state.returnCode = DDL_RC_SUCCESS;
        return (low, high);
    }

    // t6mp 008f9e00: DDL_ReadFloatValueInternal: as 008f9ce0, the bits as a float.
    static float DDL_ReadFloatValueInternal(ref LuiCodDdlState state, int offset, byte[] buffer)
    {
        int bits = ElementBits(state.member);
        if (offset < 0 || (uint)(bits - 1) > 0x1f)
        {
            state.returnCode = DDL_RC_BUFFER_IO_ERROR;
            return 0.0f;
        }
        state.returnCode = DDL_RC_SUCCESS;
        return BitConverter.UInt32BitsToSingle(DDL_Buffer_ReadBits(buffer, offset, bits));
    }

    // t6mp 008f9e70: DDL_ReadFixedPointValueInternal: as 008f9ce0; on success the bits (as an unsigned 32-bit integer:
    // fild plus 2^32 (00c0d670) when negative) times 1 / (1 << member[+0x14]) on the x87 (exact: a power of two),
    // stored as a float; 0.0 on error.
    static float DDL_ReadFixedPointValueInternal(ref LuiCodDdlState state, int offset, byte[] buffer)
    {
        int bits = ElementBits(state.member);
        if (offset < 0 || (uint)(bits - 1) > 0x1f)
        {
            state.returnCode = DDL_RC_BUFFER_IO_ERROR;
            return 0.0f;
        }
        state.returnCode = DDL_RC_SUCCESS;
        uint v = DDL_Buffer_ReadBits(buffer, offset, bits);
        double scale = 1.0 / (int)(1u << (Z.I32(state.member + Member_min) & 0x1f));
        double d = (int)v;
        if ((int)v < 0)
            d += 4294967296.0;
        return (float)(d * scale);
    }

    // t6mp 00432590 -> 008f9e00: DDL_GetFloat: element bits outside 1..32 or a negative offset:
    // DDL_RC_BUFFER_IO_ERROR, 0; else the bits read as a float. A failed prologue returns 0.
    public static float DDL_GetFloat(ref LuiCodDdlState state, byte[]? buffer)
    {
        if (!DDL_CheckLeaf(ref state, buffer))
            return 0.0f;
        int bits = ElementBits(state.member);
        if (state.absoluteOffset < 0 || (uint)(bits - 1) > 0x1f)
        {
            state.returnCode = DDL_RC_BUFFER_IO_ERROR;
            return 0.0f;
        }
        state.returnCode = DDL_RC_SUCCESS;
        return BitConverter.UInt32BitsToSingle(DDL_Buffer_ReadBits(buffer!, state.absoluteOffset, bits));
    }

    // t6mp 006f6f00: DDL_GetFixedPoint: the DDL_CheckLeaf prologue (0.0 on failure), then
    // DDL_ReadFixedPointValueInternal at the state's offset (008f9e70).
    public static float DDL_GetFixedPoint(ref LuiCodDdlState state, byte[]? buffer)
    {
        if (!DDL_CheckLeaf(ref state, buffer))
            return 0.0f;
        return DDL_ReadFixedPointValueInternal(ref state, state.absoluteOffset, buffer!);
    }

    // t6mp 005dc7f0 -> 008f9d20: DDL_GetInt: the bits sign-extended with shl / sar by (0x20 - member->size) & 0x1f
    // (the member's whole size, as retail); out-of-range bits or a negative offset: DDL_RC_BUFFER_IO_ERROR, 0.
    public static int DDL_GetInt(ref LuiCodDdlState state, byte[]? buffer)
    {
        if (!DDL_CheckLeaf(ref state, buffer))
            return 0;
        int bits = ElementBits(state.member);
        if (state.absoluteOffset < 0 || (uint)(bits - 1) > 0x1f)
        {
            state.returnCode = DDL_RC_BUFFER_IO_ERROR;
            return 0;
        }
        state.returnCode = DDL_RC_SUCCESS;
        uint v = DDL_Buffer_ReadBits(buffer!, state.absoluteOffset, bits);
        int shift = (0x20 - MemberSize(state.member)) & 0x1f;
        return (int)(v << shift) >> shift;
    }

    // t6mp 0067de00: DDL_GetUInt: the bits as read; out-of-range bits or a negative offset: DDL_RC_BUFFER_IO_ERROR, 0.
    public static uint DDL_GetUInt(ref LuiCodDdlState state, byte[]? buffer)
    {
        if (!DDL_CheckLeaf(ref state, buffer))
            return 0;
        int bits = ElementBits(state.member);
        if (state.absoluteOffset < 0 || (uint)(bits - 1) > 0x1f)
        {
            state.returnCode = DDL_RC_BUFFER_IO_ERROR;
            return 0;
        }
        state.returnCode = DDL_RC_SUCCESS;
        return DDL_Buffer_ReadBits(buffer!, state.absoluteOffset, bits);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0040c760 -> 008f9a90: DDL_SetString(state, text, buffer): n = strlen(text), capped at the element's bytes
    // ((size / arraySize) / 8); shorter texts include their NUL. A negative offset: DDL_RC_BUFFER_IO_ERROR, false.
    // The n bytes are written 8 bits each, the header marked modified, DDL_RC_SUCCESS, true.
    // ---------------------------------------------------------------------------------------------------------------
    public static bool DDL_SetString(ref LuiCodDdlState state, ReadOnlySpan<byte> text, byte[]? buffer)
    {
        if (!DDL_CheckLeaf(ref state, buffer))
            return false;
        int len = text.IndexOf((byte)0);
        if (len < 0)
            len = text.Length;
        int max = ElementBits(state.member) / 8;
        int n = (uint)len > (uint)max ? max : (uint)len < (uint)max ? len + 1 : len;
        int offset = state.absoluteOffset;
        if (offset < 0)
        {
            state.returnCode = DDL_RC_BUFFER_IO_ERROR;
            return false;
        }
        for (int i = 0; i < n; ++i)
        {
            DDL_Buffer_WriteBits(buffer!, offset, 8, i < len ? text[i] : (byte)0);
            offset += 8;
        }
        MarkModified(buffer!);
        state.returnCode = DDL_RC_SUCCESS;
        return true;
    }

    // t6mp 0069e0c0 -> 008f9970 (float) and 0043b230 -> 00440d60 (int): element bits outside 1..32 or a negative
    // offset: DDL_RC_BUFFER_IO_ERROR, false. The value is written (and the header marked modified) only when the bits
    // read differ; DDL_RC_SUCCESS, true either way.
    static bool DDL_SetBitsIfChanged(ref LuiCodDdlState state, uint value, byte[]? buffer)
    {
        if (!DDL_CheckLeaf(ref state, buffer))
            return false;
        int bits = ElementBits(state.member);
        int offset = state.absoluteOffset;
        if (offset < 0 || (uint)(bits - 1) > 0x1f)
        {
            state.returnCode = DDL_RC_BUFFER_IO_ERROR;
            return false;
        }
        if (DDL_Buffer_ReadBits(buffer!, offset, bits) != value)
        {
            DDL_Buffer_WriteBits(buffer!, offset, bits, value);
            MarkModified(buffer!);
        }
        state.returnCode = DDL_RC_SUCCESS;
        return true;
    }

    public static bool DDL_SetFloat(ref LuiCodDdlState state, float value, byte[]? buffer) =>
        DDL_SetBitsIfChanged(ref state, BitConverter.SingleToUInt32Bits(value), buffer);

    public static bool DDL_SetInt(ref LuiCodDdlState state, int value, byte[]? buffer) =>
        DDL_SetBitsIfChanged(ref state, (uint)value, buffer);

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 004bee70 -> 008f99e0: DDL_SetFixedPoint(state, value, buffer): the DDL_SetFloat prologue; then on the x87
    // value / (1 / (1 << member[+0x14])) truncated (control word | 0xc00) to a 64-bit integer, whose low dword is the
    // element's bits; written as DDL_SetFloat writes (element bits outside 1..32 or a negative offset:
    // DDL_RC_BUFFER_IO_ERROR, false).
    // ---------------------------------------------------------------------------------------------------------------
    public static bool DDL_SetFixedPoint(ref LuiCodDdlState state, float value, byte[]? buffer)
    {
        if (!DDL_CheckLeaf(ref state, buffer))
            return false;
        double scale = 1.0 / (int)(1u << (Z.I32(state.member + Member_min) & 0x1f));
        double scaled = Math.Truncate(value / scale);
        long fixedPoint = scaled >= -9223372036854775808.0 && scaled < 9223372036854775808.0 ? (long)scaled : long.MinValue;
        return DDL_SetBitsIfChanged(ref state, (uint)fixedPoint, buffer);
    }

    // =============================================================================================================
    // DDL_SetValue / DDL_Increment (the typed value the LUI leaf userdata writes; ddl_lua.obj's callees)
    // =============================================================================================================

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00421a60: DDL_SetValue(state, value (two dwords), buffer). member->arraySize > 1 with arrayIndex -1 (a whole
    // array): 0, no return code (retail reads member->arraySize before the NULL test: a NULL member faults there, a
    // loud trap here). No buffer: 0. A struct / enum member: DDL_RC_MEMBER_INVALID, 0. offset >= ddl->size:
    // DDL_RC_OFFSET_INVALID, 0. Else 008f9b30 (state in EAX, offset in ECX): by type (jump table 008f9be0) BYTE /
    // SHORT / UINT (0..2) 00440d60, INT (3) 008f9840, INT64 (4) 008f98d0, FLOAT (5) 008f9970, FIXEDPOINT (6)
    // 008f99e0, STRING (7) 008f9a90 (the value's first dword is the text); a type above 7 returns 0.
    // ---------------------------------------------------------------------------------------------------------------
    public static bool DDL_SetValue(ref LuiCodDdlState state, in LuiCodDdlValue value, byte[]? buffer)
    {
        uint member = state.member;
        if (member == 0)
            throw new HksTrapException(0x00421a64, "DDL_SetValue: a NULL member (retail reads member->arraySize first: an access violation)");
        if (MemberArraySize(member) > 1 && state.arrayIndex == -1)
            return false;
        if (buffer == null)
            return false;
        int type = MemberType(member);
        if (type == DDL_STRUCT_TYPE || type == DDL_ENUM_TYPE)
        {
            state.returnCode = DDL_RC_MEMBER_INVALID;
            return false;
        }
        int offset = state.absoluteOffset;
        if (offset >= DefSize(state.ddl))
        {
            state.returnCode = DDL_RC_OFFSET_INVALID;
            return false;
        }
        switch (type)
        {
            case 0:
            case 1:
            case 2:
                return DDL_WriteUIntValueInternal(ref state, offset, value.w0, buffer);
            case DDL_INT_TYPE:
                return DDL_WriteIntValueInternal(ref state, offset, value.w0, buffer);
            case 4:
                return DDL_WriteInt64ValueInternal(ref state, offset, value.w0, value.w1, buffer);
            case DDL_FLOAT_TYPE:
                return DDL_WriteUIntValueInternal(ref state, offset, value.w0, buffer);
            case DDL_FIXEDPOINT_TYPE:
                return DDL_WriteFixedPointValueInternal(ref state, offset, BitConverter.UInt32BitsToSingle(value.w0), buffer);
            case DDL_STRING_TYPE:
                return DDL_WriteStringValueInternal(ref state, offset, value.stringValue.Bytes, buffer);
            default:
                return false;
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00440d60 (BYTE / SHORT / UINT) and 008f9970 (FLOAT, the value's bits): bits = size / arraySize (idiv); a
    // negative offset or bits outside 1..32: DDL_RC_BUFFER_IO_ERROR, 0. The bits are written (and the header marked
    // modified) only when the bits read differ from the whole value; DDL_RC_SUCCESS, 1.
    // ---------------------------------------------------------------------------------------------------------------
    static bool DDL_WriteUIntValueInternal(ref LuiCodDdlState state, int offset, uint value, byte[] buffer)
    {
        int bits = ElementBits(state.member);
        if (offset < 0 || (uint)(bits - 1) > 0x1f)
        {
            state.returnCode = DDL_RC_BUFFER_IO_ERROR;
            return false;
        }
        if (DDL_Buffer_ReadBits(buffer, offset, bits) != value)
        {
            DDL_Buffer_WriteBits(buffer, offset, bits, value);
            MarkModified(buffer);
        }
        state.returnCode = DDL_RC_SUCCESS;
        return true;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 008f9840 (INT): as 00440d60 with the value masked first: value & ((1 << bits) - 1), the shift a 64-bit one
    // (_allshl 00a777f0 of 1 by the low byte of bits, computed before the range test), so 32 bits keep the whole value.
    // ---------------------------------------------------------------------------------------------------------------
    static bool DDL_WriteIntValueInternal(ref LuiCodDdlState state, int offset, uint value, byte[] buffer)
    {
        int bits = ElementBits(state.member);
        int count = bits & 0xff;
        ulong one = count >= 64 ? 0 : 1ul << count;
        uint masked = (uint)(one - 1) & value;
        if (offset < 0 || (uint)(bits - 1) > 0x1f)
        {
            state.returnCode = DDL_RC_BUFFER_IO_ERROR;
            return false;
        }
        if (DDL_Buffer_ReadBits(buffer, offset, bits) != masked)
        {
            DDL_Buffer_WriteBits(buffer, offset, bits, masked);
            MarkModified(buffer);
        }
        state.returnCode = DDL_RC_SUCCESS;
        return true;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 008f98d0 (INT64): half = (size / arraySize) / 2 (toward zero); a negative offset or half outside 1..32:
    // DDL_RC_BUFFER_IO_ERROR, 0. The low dword goes to `half` bits at the offset, the high dword to `half` bits at
    // offset + 32, each only when it differs (marking the header); offset + 32 negative (after the low write):
    // DDL_RC_BUFFER_IO_ERROR, 0. DDL_RC_SUCCESS, 1.
    // ---------------------------------------------------------------------------------------------------------------
    static bool DDL_WriteInt64ValueInternal(ref LuiCodDdlState state, int offset, uint low, uint high, byte[] buffer)
    {
        int half = ElementBits(state.member) / 2;
        if (offset < 0 || (uint)(half - 1) > 0x1f)
        {
            state.returnCode = DDL_RC_BUFFER_IO_ERROR;
            return false;
        }
        if (DDL_Buffer_ReadBits(buffer, offset, half) != low)
        {
            DDL_Buffer_WriteBits(buffer, offset, half, low);
            MarkModified(buffer);
        }
        offset += 0x20;
        if (offset < 0)
        {
            state.returnCode = DDL_RC_BUFFER_IO_ERROR;
            return false;
        }
        if (DDL_Buffer_ReadBits(buffer, offset, half) != high)
        {
            DDL_Buffer_WriteBits(buffer, offset, half, high);
            MarkModified(buffer);
        }
        state.returnCode = DDL_RC_SUCCESS;
        return true;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 008f99e0 (FIXEDPOINT): value / (1 / (1 << member[+0x14])) on the x87, truncated (control word | 0xc00) to a
    // 64-bit integer whose low dword is written as 00440d60 writes (the conversion comes before the range test).
    // ---------------------------------------------------------------------------------------------------------------
    static bool DDL_WriteFixedPointValueInternal(ref LuiCodDdlState state, int offset, float value, byte[] buffer)
    {
        double scale = 1.0 / (int)(1u << (Z.I32(state.member + Member_min) & 0x1f));
        double scaled = Math.Truncate(value / scale);
        long fixedPoint = scaled >= -9223372036854775808.0 && scaled < 9223372036854775808.0 ? (long)scaled : long.MinValue;
        return DDL_WriteUIntValueInternal(ref state, offset, (uint)fixedPoint, buffer);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 008f9a90 (STRING; the text in EAX): n = strlen(text); bytes = (size / arraySize) / 8 (toward zero); n > bytes
    // -> bytes, n < bytes -> n + 1 (the NUL), else n. A negative offset: DDL_RC_BUFFER_IO_ERROR, 0. The n bytes are
    // written 8 bits each, the header marked modified, DDL_RC_SUCCESS, 1.
    // ---------------------------------------------------------------------------------------------------------------
    static bool DDL_WriteStringValueInternal(ref LuiCodDdlState state, int offset, ReadOnlySpan<byte> text, byte[] buffer)
    {
        int len = text.IndexOf((byte)0);
        if (len < 0)
            len = text.Length;
        int max = ElementBits(state.member) / 8;
        int n = (uint)len > (uint)max ? max : (uint)len < (uint)max ? len + 1 : len;
        if (offset < 0)
        {
            state.returnCode = DDL_RC_BUFFER_IO_ERROR;
            return false;
        }
        for (int i = 0; i < n; ++i)
        {
            DDL_Buffer_WriteBits(buffer, offset, 8, i < len ? text[i] : (byte)0);
            offset += 8;
        }
        MarkModified(buffer);
        state.returnCode = DDL_RC_SUCCESS;
        return true;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 004259c0: DDL_Increment_desc(state, amount, buffer): no state / member / buffer: 0. Only the integer types:
    // BYTE / SHORT / UINT (0..2) unsigned, INT (3) signed; any other: 0. DDL_GetValue (a failure: 0); then
    // v = value + amount: unsigned: v > member->rangeLimit (+0x14, unsigned compare) -> 0; signed: v > rangeLimit or
    // v < -rangeLimit (signed compares) -> 0. Else DDL_SetValue(state, {v, the read value's second dword}, buffer).
    // ---------------------------------------------------------------------------------------------------------------
    public static bool DDL_Increment_desc(ref LuiCodDdlState state, int amount, byte[]? buffer)
    {
        if (state.member == 0 || buffer == null)
            return false;
        int type = MemberType(state.member);
        bool unsignedType;
        if (type < 0)
            return false;
        if (type <= 2)
            unsignedType = true;
        else if (type == DDL_INT_TYPE)
            unsignedType = false;
        else
            return false;
        var value = default(LuiCodDdlValue);
        if (!DDL_GetValue(ref state, ref value, buffer))
            return false;
        int v = unchecked((int)value.w0 + amount);
        int rangeLimit = Z.I32(state.member + Member_min);
        if (unsignedType)
        {
            if ((uint)v > (uint)rangeLimit)
                return false;
        }
        else if (v > rangeLimit || v < unchecked(-rangeLimit))
        {
            return false;
        }
        var next = new LuiCodDdlValue { w0 = (uint)v, w1 = value.w1 };
        return DDL_SetValue(ref state, next, buffer);
    }
}
