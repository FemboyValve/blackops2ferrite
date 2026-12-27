using System.Buffers.Binary;
using T6.Content.Hks;
using static T6.Content.Gsc.GscSys;

namespace T6.Content.Gsc;

// ============================================================================
// cscr_stringlist: the script strings. A script string is a memory-tree allocation (GscMemoryTree) holding a RefString
// — dword data (refcount in the low 16 bits, the user bits in byte 2, the low byte of the length incl. the NUL in byte
// 3), then the characters — and its value is the node index. gScrStringGlob.hashTable (HashEntry[0xc000]: status_next
// = next index (low 16) | status (bits 16-17: 2 = the head of a used bucket, 1 = a chained entry, 0 = free), u = the
// string value, or the previous free entry) indexes them by content (GetHashCode); entry 0 heads the free list.
// Shared by both script instances. Critical section 0x1b (t6mp Sys_EnterCriticalSection 00453100).
//
// Transcribed from t6mp (every function carries its address; the ones t6mp inlines everywhere say so): GetHashCode
// 008f2850, SL_Init 0061a670, SL_GetStringOfSize 00608260 (4 arguments in t6mp: str, user, len, the MT_AllocIndex type;
// the wrappers fix the type: 6 for the plain getters, 0xf for the number / vector formatters, 7 for canonical
// filenames), SL_FreeString 008f2950 and the rest below. Verified against t6mp itself by Tools/gsc_strings_oracle.py
// (T6ContentTests gsc-strings). The server build (BlackOps2 reference, cscr_stringlist.obj) differs in signatures:
// SL_ConvertToLowercase / SL_TransferSystem take extra arguments in t6mp. t6mp globals: gScrStringGlob.hashTable
// 00d6fd80, .inited 00d6fd84, .nextFreeEntry 00d6fd88.
// ============================================================================

internal sealed class GscStringList
{
    public const int HASH_TABLE_SIZE = 0xc000;
    const int CRITSECT_SCRIPT_STRING = 0x1b;
    const uint HASH_STAT_MASK = 0x30000, HASH_STAT_HEAD = 0x20000, HASH_STAT_MOVABLE = 0x10000, HASH_STAT_FREE = 0;
    const uint HASH_NEXT_MASK = 0xffff;

    public readonly GscMemoryTree mt;

    /// <summary>gScrStringGlob.hashTable[i].status_next.</summary>
    public readonly uint[] status_next = new uint[HASH_TABLE_SIZE];
    /// <summary>gScrStringGlob.hashTable[i].u (u.prev / the string value).</summary>
    public readonly uint[] u = new uint[HASH_TABLE_SIZE];
    /// <summary>gScrStringGlob.inited.</summary>
    public bool inited;
    /// <summary>gScrStringGlob.nextFreeEntry (the entry index; -1 for NULL).</summary>
    public int nextFreeEntry = -1;

    /// <summary>The dump of the script threads the "exceeded maximum number of script strings" error runs first (t6mp
    /// 0067a7b0(0) then 00909e90(0)), registered by the VM.</summary>
    public Action<ScriptInstance>? Scr_DumpScriptThreads;

    static readonly object s_atomic = new();

    public GscStringList(GscMemoryTree mt) => this.mt = mt;

    // RefString at mt_buffer + stringValue * 0x18.
    int RefOffset(uint stringValue) => (int)stringValue * GscMemoryTree.NODE_SIZE;

    /// <summary>RefString.data of a string (refcount | user << 16 | len byte << 24).</summary>
    public uint RefData(uint stringValue) => BinaryPrimitives.ReadUInt32LittleEndian(mt.nodes.AsSpan(RefOffset(stringValue)));

    void SetRefData(uint stringValue, uint data) =>
        BinaryPrimitives.WriteUInt32LittleEndian(mt.nodes.AsSpan(RefOffset(stringValue)), data);

    byte LenByte(uint stringValue) => mt.nodes[RefOffset(stringValue) + 3];
    byte UserByte(uint stringValue) => mt.nodes[RefOffset(stringValue) + 2];

    /// <summary>The characters of a string from its first byte to the end of the node array (a C string view).</summary>
    public ReadOnlySpan<byte> Chars(uint stringValue) => mt.nodes.AsSpan(RefOffset(stringValue) + 4);

    // ===== t6mp 008f2850: GetHashCode =====
    // (eax = len, edx = str): len >= 0x100: (len >> 2) % 0xbfff + 1; else hash = hash * 31 + (signed char)c over the
    // len bytes, hash % 0xbfff + 1 (unsigned).
    public static uint GetHashCode(ReadOnlySpan<byte> str, uint len)
    {
        if (len >= 0x100)
            return (len >> 2) % 0xbfff + 1;
        uint hash = 0;
        for (int i = 0; i < len; ++i)
            hash = hash * 31 + (uint)(sbyte)str[i];
        return hash % 0xbfff + 1;
    }

    // ===== t6mp 0061a670: SL_Init (server 00774130) =====
    // MT_Init, then (under the string section) every entry free: entry 0 heads a doubly linked free list 1 .. 0xbfff
    // (status_next = next, u = previous; entry 0's u = the last).
    public void SL_Init()
    {
        mt.MT_Init();
        Sys_EnterCriticalSection(CRITSECT_SCRIPT_STRING);
        try
        {
            status_next[0] = 0;
            uint prev = 0;
            uint i = 1;
            do
            {
                status_next[i] = 0;
                status_next[prev] |= i;
                u[i] = prev;
                prev = i;
                ++i;
            }
            while (i < HASH_TABLE_SIZE);
            u[0] = prev;
            inited = true;
        }
        finally
        {
            Sys_LeaveCriticalSection(CRITSECT_SCRIPT_STRING);
        }
    }

    // The byte comparison both lookups inline: len bytes of str against the RefString characters (dword steps, then the
    // last 1..3 bytes).
    bool SameChars(uint stringValue, ReadOnlySpan<byte> str, uint len) =>
        mt.nodes.AsSpan(RefOffset(stringValue) + 4, (int)len).SequenceEqual(str[..(int)len]);

    // ===== t6mp 008f28a0: SL_AddUserInternal (server 007745a0) =====
    // (ecx = refStr, eax = user): unless the string already has one of these user bits, OR them in and add a reference.
    public void SL_AddUserInternal(uint stringValue, uint user)
    {
        lock (s_atomic)
        {
            if ((UserByte(stringValue) & (byte)user) != 0)
                return;
            uint data = RefData(stringValue) | (user << 16);
            SetRefData(stringValue, data + 1);
        }
    }

    // ===== t6mp 00608260: SL_GetStringOfSize (server 007745c0) =====
    // The existing string with these len bytes (the bucket head, or a chained entry moved to the head), adding the user;
    // else a new RefString of len + 4 bytes (MT_AllocIndex(len + 4, type)) linked into the bucket: an empty bucket takes
    // it (unlinking the entry from the free list), an occupied head (status 2) chains it after itself on a free entry,
    // an entry of another bucket (status 1) sitting in this slot is moved out to a free entry first. No free entry:
    // Scr_DumpScriptThreads, then Com_Error(ERR_DROP, "\x15exceeded maximum number of script strings\n").
    // The new RefString: refcount 1, user byte, length byte, the characters copied.
    public uint SL_GetStringOfSize(ReadOnlySpan<byte> str, uint user, uint len, int type)
    {
        uint hash = GetHashCode(str, len);
        Sys_EnterCriticalSection(CRITSECT_SCRIPT_STRING);
        try
        {
            uint stringValue;
            uint status = status_next[hash] & HASH_STAT_MASK;
            if (status == HASH_STAT_HEAD)
            {
                stringValue = u[hash];
                if (LenByte(stringValue) == (len & 0xff) && SameChars(stringValue, str, len))
                {
                    lock (s_atomic)
                    {
                        if ((UserByte(stringValue) & (byte)user) == 0)
                            SetRefData(stringValue, (RefData(stringValue) | (user << 16)) + 1);
                    }
                    return stringValue;
                }
                uint prev = hash;
                uint next = status_next[hash] & HASH_NEXT_MASK;
                while (next != hash)
                {
                    uint candidate = u[next];
                    if (LenByte(candidate) == (len & 0xff) && SameChars(candidate, str, len))
                    {
                        status_next[prev] = (status_next[prev] & HASH_STAT_MASK) | (status_next[next] & HASH_NEXT_MASK);
                        status_next[next] = (status_next[next] & HASH_STAT_MASK) | (status_next[hash] & HASH_NEXT_MASK);
                        status_next[hash] = (status_next[hash] & HASH_STAT_MASK) | next;
                        u[next] = u[hash];
                        u[hash] = candidate;
                        SL_AddUserInternal(candidate, user);
                        return candidate;
                    }
                    prev = next;
                    next = status_next[next] & HASH_NEXT_MASK;
                }

                uint newIndex = status_next[0];
                if (newIndex == 0)
                    ExceededMaximum();
                uint node = mt.MT_AllocIndex((int)len + 4, type);
                uint nextFree = status_next[newIndex] & HASH_NEXT_MASK;
                status_next[0] = nextFree;
                u[nextFree] = 0;
                status_next[newIndex] = (status_next[hash] & HASH_NEXT_MASK) | HASH_STAT_MOVABLE;
                status_next[hash] = (status_next[hash] & HASH_STAT_MASK) | (newIndex & 0xffff);
                u[newIndex] = u[hash];
                stringValue = node;
            }
            else
            {
                uint node;
                if (status == HASH_STAT_FREE)
                {
                    node = mt.MT_AllocIndex((int)len + 4, type);
                    uint next = status_next[hash] & HASH_NEXT_MASK;
                    uint prev = u[hash];
                    status_next[prev] = (status_next[prev] & HASH_STAT_MASK) | next;
                    u[next] = prev;
                }
                else
                {
                    // A chained entry of another bucket occupies this slot: find its predecessor, move it to a free entry.
                    uint first = status_next[hash] & HASH_NEXT_MASK;
                    uint pred = first;
                    uint link = status_next[first] & HASH_NEXT_MASK;
                    while (link != hash)
                    {
                        pred = link;
                        link = status_next[link] & HASH_NEXT_MASK;
                    }
                    uint newIndex = status_next[0];
                    if (newIndex == 0)
                        ExceededMaximum();
                    node = mt.MT_AllocIndex((int)len + 4, type);
                    uint nextFree = status_next[newIndex] & HASH_NEXT_MASK;
                    status_next[0] = nextFree;
                    u[nextFree] = 0;
                    status_next[pred] = (status_next[pred] & HASH_STAT_MASK) | newIndex;
                    status_next[newIndex] = first | HASH_STAT_MOVABLE;
                    u[newIndex] = u[hash];
                }
                status_next[hash] = hash | HASH_STAT_HEAD;
                stringValue = node;
            }
            u[hash] = stringValue;
            int o = RefOffset(stringValue);
            str[..(int)len].CopyTo(mt.nodes.AsSpan(o + 4));
            mt.nodes[o + 2] = (byte)user;
            BinaryPrimitives.WriteUInt16LittleEndian(mt.nodes.AsSpan(o), 1);
            mt.nodes[o + 3] = (byte)len;
            return stringValue;
        }
        finally
        {
            Sys_LeaveCriticalSection(CRITSECT_SCRIPT_STRING);
        }
    }

    // t6mp 00608414 / 00608568: the full table.
    void ExceededMaximum()
    {
        Action<ScriptInstance> dump = Scr_DumpScriptThreads ?? throw new GscTrapException(0x0067a7b0,
            "Scr_DumpScriptThreads (the VM is not registered)");
        dump(ScriptInstance.SCRIPTINSTANCE_SERVER);
        Com_Error(ERR_DROP, "\x15" + "exceeded maximum number of script strings\n");
    }

    // ===== t6mp 008f2950: SL_FreeString (server 00774bc0) =====
    // (eax = refStr, ecx = stringValue, len): only when the refcount is 0: free the MT block (len + 4 bytes) and the
    // hash entry — the bucket head takes its successor's value when it was the head (nextFreeEntry = the head), else
    // the entry is unlinked from its chain — and the freed entry goes to the front of the free list.
    public void SL_FreeString(uint stringValue, uint len)
    {
        uint hash = GetHashCode(Chars(stringValue), len);
        Sys_EnterCriticalSection(CRITSECT_SCRIPT_STRING);
        try
        {
            if ((RefData(stringValue) & 0xffff) != 0)
                return;
            mt.MT_FreeIndex((int)stringValue, (int)len + 4);
            uint next = status_next[hash] & HASH_NEXT_MASK;
            uint freed;
            if (u[hash] == stringValue)
            {
                if (next != hash)
                {
                    status_next[hash] = (status_next[next] & HASH_NEXT_MASK) | HASH_STAT_HEAD;
                    u[hash] = u[next];
                    nextFreeEntry = (int)hash;
                    freed = next;
                }
                else
                {
                    freed = hash;
                }
            }
            else
            {
                uint prev = hash;
                uint entry = next;
                while (u[entry] != stringValue)
                {
                    prev = entry;
                    entry = status_next[entry] & HASH_NEXT_MASK;
                }
                status_next[prev] = (status_next[prev] & HASH_STAT_MASK) | (status_next[entry] & HASH_NEXT_MASK);
                freed = entry;
            }
            uint firstFree = status_next[0];
            status_next[freed] = firstFree;
            u[freed] = 0;
            u[firstFree] = freed;
            status_next[0] = freed;
        }
        finally
        {
            Sys_LeaveCriticalSection(CRITSECT_SCRIPT_STRING);
        }
    }

    // ===== SL_GetStringLen (server 007740b0; inlined everywhere in t6mp, e.g. 00536580, 005ff4b3) =====
    // The length without the NUL: the length byte - 1, then + 0x100 while the character there is not the NUL.
    public int SL_GetStringLen(uint stringValue)
    {
        int o = RefOffset(stringValue);
        int len = (mt.nodes[o + 3] - 1) & 0xff;
        while (mt.nodes[o + 4 + len] != 0)
            len += 0x100;
        return len;
    }

    // ===== t6mp 00536580: the RefString length read + SL_FreeString (inlined as SL_RemoveRefToString's tail in the
    // server build) =====
    public void SL_FreeStringOfRefStr(uint stringValue) => SL_FreeString(stringValue, (uint)SL_GetStringLen(stringValue) + 1);

    /// <summary>SL_AddRefToString (inlined everywhere in retail: lock xadd +1 on RefString.data).</summary>
    public void SL_AddRefToString(uint stringValue)
    {
        lock (s_atomic)
            SetRefData(stringValue, RefData(stringValue) + 1);
    }

    /// <summary>SL_RemoveRefToString (inlined in retail: lock xadd -1; when the low 16 bits reach 0, the length read and
    /// SL_FreeString, t6mp 00536580).</summary>
    public void SL_RemoveRefToString(uint stringValue)
    {
        uint after;
        lock (s_atomic)
        {
            after = RefData(stringValue) - 1;
            SetRefData(stringValue, after);
        }
        if ((after & 0xffff) == 0)
            SL_FreeStringOfRefStr(stringValue);
    }

    /// <summary>SL_RemoveRefToStringOfSize (t6mp 006c4710: lock xadd -1 on the RefString; at 0, SL_FreeString with the
    /// caller's length).</summary>
    public void SL_RemoveRefToStringOfSize(uint stringValue, uint len)
    {
        uint after;
        lock (s_atomic)
        {
            after = RefData(stringValue) - 1;
            SetRefData(stringValue, after);
        }
        if ((after & 0xffff) == 0)
            SL_FreeString(stringValue, len);
    }

    // ===== t6mp 0049d6f0: SL_FindStringOfSize (server 00774190) =====
    // The existing string with these len bytes or 0; a chained hit moves to the bucket head. No reference is added.
    public uint SL_FindStringOfSize(ReadOnlySpan<byte> str, uint len)
    {
        uint hash = GetHashCode(str, len);
        Sys_EnterCriticalSection(CRITSECT_SCRIPT_STRING);
        try
        {
            if ((status_next[hash] & HASH_STAT_MASK) != HASH_STAT_HEAD)
                return 0;
            uint stringValue = u[hash];
            if (LenByte(stringValue) == (len & 0xff) && SameChars(stringValue, str, len))
                return stringValue;
            uint prev = hash;
            uint next = status_next[hash] & HASH_NEXT_MASK;
            while (next != hash)
            {
                uint candidate = u[next];
                if (LenByte(candidate) == (len & 0xff) && SameChars(candidate, str, len))
                {
                    status_next[prev] = (status_next[prev] & HASH_STAT_MASK) | (status_next[next] & HASH_NEXT_MASK);
                    status_next[next] = (status_next[next] & HASH_STAT_MASK) | (status_next[hash] & HASH_NEXT_MASK);
                    status_next[hash] = (status_next[hash] & HASH_STAT_MASK) | next;
                    u[next] = u[hash];
                    u[hash] = candidate;
                    return candidate;
                }
                prev = next;
                next = status_next[next] & HASH_NEXT_MASK;
            }
            return 0;
        }
        finally
        {
            Sys_LeaveCriticalSection(CRITSECT_SCRIPT_STRING);
        }
    }

    // ===== t6mp 00576560: SL_FindLowercaseString (server 00774380) =====
    // len = strlen + 1; more than 0x2000: 0. The CRT-lowercased copy (tolower of each signed byte, into an 8 KB frame
    // buffer) looked up like SL_FindStringOfSize (inlined: GetHashCode, the bucket head, the chain with the move to
    // the head); no reference is added.
    public uint SL_FindLowercaseString(ReadOnlySpan<byte> str)
    {
        int len = CLen(str) + 1;
        if (len > 0x2000)
            return 0;
        Span<byte> lower = stackalloc byte[0x2000];
        for (int i = 0; i < len; ++i)
            lower[i] = CrtToLower((byte)At(str, i));
        return SL_FindStringOfSize(lower, (uint)len);
    }

    // ===== t6mp 005c0680: SL_FindString (server 00774360) =====
    public uint SL_FindString(ReadOnlySpan<byte> str) => SL_FindStringOfSize(str, (uint)CLen(str) + 1);

    // ===== t6mp 005e8b20: SL_GetString (server 007749d0) =====
    // (str, user, type): SL_GetStringOfSize(str, user, strlen + 1, type). t6mp also has the type-6 specialisations
    // SL_GetString_ (004dc3a0: str, user) and 00501a60 (str; user 1: the scr_const path through 00479b40).
    public uint SL_GetString(ReadOnlySpan<byte> str, uint user, int type) =>
        SL_GetStringOfSize(str, user, (uint)CLen(str) + 1, type);

    // ===== t6mp 004dc3a0: SL_GetString_ (server 007749a0) =====
    public uint SL_GetString_(ReadOnlySpan<byte> str, uint user) => SL_GetStringOfSize(str, user, (uint)CLen(str) + 1, 6);

    // ===== t6mp 00440840: SL_TransferRefToUser (inlined in the server build) =====
    // The string already has one of the user bits: drop the caller's reference (lock xadd -1; never frees: the user's
    // reference remains). Else OR the bits in (lock or user << 16): the caller's reference becomes the user's.
    public void SL_TransferRefToUser(uint stringValue, uint user)
    {
        lock (s_atomic)
        {
            if ((UserByte(stringValue) & (byte)user) != 0)
                SetRefData(stringValue, RefData(stringValue) - 1);
            else
                SetRefData(stringValue, RefData(stringValue) | (user << 16));
        }
    }

    // ===== t6mp 008f28c0: SL_GetLowercaseStringOfSize (server 00774a00) =====
    // len > 0x2000: Com_Error(ERR_DROP, "max string length exceeded: \"%s\"", str) (the copy then overruns in retail:
    // the port stops at the error). CRT tolower of each (signed) byte into an 8 KB buffer, then SL_GetStringOfSize.
    public uint SL_GetLowercaseStringOfSize(ReadOnlySpan<byte> str, uint user, uint len, int type)
    {
        if (len > 0x2000)
            Com_Error(ERR_DROP, $"max string length exceeded: \"{Latin1(str)}\"");
        Span<byte> lower = stackalloc byte[0x2000];
        for (int i = 0; i < len; ++i)
            lower[i] = CrtToLower(str[i]);
        return SL_GetStringOfSize(lower, user, len, type);
    }

    // ===== t6mp 00500d00: SL_GetLowercaseString (server 00774a80) =====
    // (str, user, type): SL_GetLowercaseStringOfSize(str, user, strlen + 1, type).
    public uint SL_GetLowercaseString(ReadOnlySpan<byte> str, uint user, int type) =>
        SL_GetLowercaseStringOfSize(str, user, (uint)CLen(str) + 1, type);

    // ===== t6mp 006587c0: SL_GetLowercaseString (the type-6 specialisation: str, user) =====
    public uint SL_GetLowercaseString(ReadOnlySpan<byte> str, uint user) =>
        SL_GetLowercaseStringOfSize(str, user, (uint)CLen(str) + 1, 6);

    // ===== t6mp 005ff490: SL_ConvertToLowercase (server 00774aa0; t6mp takes the user and the MT type) =====
    // A string of more than 0x2000 bytes (NUL included) is returned unchanged; else its CRT-lowercased copy
    // (SL_GetStringOfSize(copy, user, len, type)), then one reference of the original released.
    public uint SL_ConvertToLowercase(uint stringValue, uint user, int type)
    {
        uint len = (uint)SL_GetStringLen(stringValue) + 1;
        if (len > 0x2000)
            return stringValue;
        Span<byte> lower = stackalloc byte[0x2000];
        ReadOnlySpan<byte> chars = Chars(stringValue);
        for (int i = 0; i < len; ++i)
            lower[i] = CrtToLower(chars[i]);
        uint result = SL_GetStringOfSize(lower, user, len, type);
        SL_RemoveRefToString(stringValue);
        return result;
    }

    // ===== SL_ConvertToString (server 00774090; inlined everywhere in t6mp: mt_buffer + value * 0x18 + 4) =====
    /// <summary>The characters of a string (NUL-terminated, excluding the NUL); empty for the NULL of value 0.</summary>
    public ReadOnlySpan<byte> SL_ConvertToString(uint stringValue) =>
        stringValue == 0 ? [] : Chars(stringValue)[..SL_GetStringLen(stringValue)];

    // ===== t6mp 00573d00: SL_GetStringForFloat (server 00774ef0) =====
    // sprintf(buf, "%g", (double)f) (the VS2010 CRT), SL_GetStringOfSize(buf, 0, strlen + 1, 0xf).
    public uint SL_GetStringForFloat(float f) => GetFormatted(Hks.Hks.hks_sprintf("%g"u8, [(double)f]));

    // ===== t6mp 004b6190: SL_GetStringForInt (server 00774f40) =====
    // Com_ItoA(i, buf, 0x80) (004f8510), then SL_GetStringOfSize(buf, 0, strlen + 1, 0xf).
    public uint SL_GetStringForInt(int i)
    {
        var buffer = new byte[0x80];
        Com_ItoA(i, buffer);
        return SL_GetStringOfSize(buffer, 0, (uint)CLen(buffer) + 1, 0xf);
    }

    // ===== t6mp 004f8510: Com_ItoA (value, buffer, size) =====
    // A buffer below 12 bytes gets "0". Else the digits of |value| from the least significant, '-' for a negative
    // value, the NUL, then the digits reversed in place.
    static void Com_ItoA(int value, Span<byte> buffer)
    {
        if (buffer.Length < 12)
        {
            buffer[0] = (byte)'0';
            buffer[1] = 0;
            return;
        }
        uint v = (uint)((value ^ (value >> 31)) - (value >> 31));
        int n = 0;
        do
        {
            uint q = v / 10;
            buffer[n++] = (byte)(v - q * 10 + '0');
            v = q;
        }
        while (v != 0);
        if (value < 0)
            buffer[n++] = (byte)'-';
        buffer[n] = 0;
        buffer[..n].Reverse();
    }

    // ===== t6mp 00622320: SL_GetStringForVector (server 00774fd0) =====
    // sprintf(buf, "(%g, %g, %g)", ...), SL_GetStringOfSize(buf, 0, strlen + 1, 0xf).
    public uint SL_GetStringForVector(ReadOnlySpan<float> v) =>
        GetFormatted(Hks.Hks.hks_sprintf("(%g, %g, %g)"u8, [(double)v[0], (double)v[1], (double)v[2]]));

    uint GetFormatted(byte[] text)
    {
        var buffer = new byte[text.Length + 1];
        text.CopyTo(buffer, 0);
        return SL_GetStringOfSize(buffer, 0, (uint)text.Length + 1, 0xf);
    }

    // ===== t6mp 00447bc0: SL_CreateCanonicalFilename (server 00775190) =====
    // Leading '\\' and '/' skipped, each run of separators folded to one '/', characters lowercased; the output is
    // NUL-terminated. Running out of count: Com_Error(ERR_DROP, "\x15Filename '%s' exceeds maximum length of %d",
    // <the rest of the name>, 0) (retail passes 0 as the length).
    public static void SL_CreateCanonicalFilename(Span<byte> newFilename, ReadOnlySpan<byte> filename, int count)
    {
        int src = 0, dst = 0;
        int c;
        while (true)
        {
            do
                c = At(filename, src++);
            while (c == '\\' || c == '/');
            while (c > 0x1f)
            {
                while (true)
                {
                    newFilename[dst++] = CrtToLower((byte)c);
                    if (--count == 0)
                        Com_Error(ERR_DROP, $"\x15Filename '{Latin1(filename[src..])}' exceeds maximum length of 0");
                    if (c == '/')
                        goto separator;
                    c = At(filename, src++);
                    if (c != '\\')
                        break;
                    c = '/';
                }
            }
        separator:
            if (c == 0)
            {
                newFilename[dst] = 0;
                return;
            }
        }
    }

    // ===== t6mp 006e2a00: Scr_CreateCanonicalFilename (server 00775200) =====
    // SL_CreateCanonicalFilename into 0x400 bytes, then SL_GetStringOfSize(canonical, 0, strlen + 1, 7).
    public uint Scr_CreateCanonicalFilename(ReadOnlySpan<byte> filename)
    {
        Span<byte> canonical = stackalloc byte[0x400];
        SL_CreateCanonicalFilename(canonical, filename, 0x400);
        return SL_GetStringOfSize(canonical, 0, (uint)CLen(canonical) + 1, 7);
    }

    // ===== t6mp 0045c740: Scr_SetString (server 00774e00) =====
    // Add a reference to from, release the old value of *to, store from.
    public void Scr_SetString(ref ushort to, uint from)
    {
        if (from != 0)
            SL_AddRefToString(from);
        if (to != 0)
            SL_RemoveRefToString(to);
        to = (ushort)from;
    }

    // ===== t6mp 0048b660: Scr_SetStringFromCharString (server 00774e70) =====
    // Release the old value of *to, then *to = SL_GetStringOfSize(from, 0, strlen + 1, 6).
    public void Scr_SetStringFromCharString(ref ushort to, ReadOnlySpan<byte> from)
    {
        if (to != 0)
            SL_RemoveRefToString(to);
        to = (ushort)SL_GetStringOfSize(from, 0, (uint)CLen(from) + 1, 6);
    }

    // ===== t6mp 005697d0: Scr_SetStringLiveUpdateSafe (server 00774c80) =====
    // *to unset: *to = SL_GetStringOfSize(from, 0, strlen + 1, 6). Else: equal to from (I_stricmp 005b9a00): nothing.
    // A current value starting "pf" or "me" that has a '_' (I_stristr 005f7b20): the new text is its prefix up to and
    // including that '_' followed by from (I_strncpyz 0049b6a0, a 0x80-byte buffer); equal to the current value
    // (I_stricmp): nothing. Then the old value is released unless it has user bit 4, and *to =
    // SL_GetStringOfSize(text, 0, strlen + 1, 6).
    public void Scr_SetStringLiveUpdateSafe(ref ushort to, ReadOnlySpan<byte> from)
    {
        if (to == 0)
        {
            to = (ushort)SL_GetStringOfSize(from, 0, (uint)CLen(from) + 1, 6);
            return;
        }
        ReadOnlySpan<byte> current = Chars(to);
        if (GscQShared.I_stricmp(current, from) == 0)
            return;
        var buffer = new byte[0x80];
        ReadOnlySpan<byte> text = from;
        if (((current[0] == 'p' && current[1] == 'f') || (current[0] == 'm' && current[1] == 'e'))
            && GscQShared.I_stristr(current, "_"u8) is int found && found >= 0)
        {
            int prefix = found + 2;   // the characters up to and including the '_', plus I_strncpyz's terminator
            GscQShared.I_strncpyz(buffer, current, prefix);
            GscQShared.I_strncpyz(buffer.AsSpan(prefix - 1), from, 0x80 - prefix);
            if (GscQShared.I_stricmp(current, buffer) == 0)
                return;
            text = buffer;
        }
        if ((UserByte(to) & 4) == 0)
            SL_RemoveRefToString(to);
        to = (ushort)SL_GetStringOfSize(text, 0, (uint)CLen(text) + 1, 6);
    }

    // ===== t6mp 004aff00: SL_TransferSystem (server 00775130 transfers 4 -> 8 only) =====
    // (from, to): every used entry whose string has one of the from bits: user = (user & ~from) | to.
    public void SL_TransferSystem(uint from, uint to)
    {
        Sys_EnterCriticalSection(CRITSECT_SCRIPT_STRING);
        try
        {
            for (uint i = 1; i < HASH_TABLE_SIZE; ++i)
            {
                if ((status_next[i] & HASH_STAT_MASK) == 0)
                    continue;
                int o = RefOffset(u[i]);
                if ((mt.nodes[o + 2] & (byte)from) != 0)
                    mt.nodes[o + 2] = (byte)((mt.nodes[o + 2] & (byte)~from) | (byte)to);
            }
        }
        finally
        {
            Sys_LeaveCriticalSection(CRITSECT_SCRIPT_STRING);
        }
    }

    // ===== t6mp 00704440: SL_ShutdownSystem (server 00775040) =====
    // For each used entry (1 .. 0xbfff): while its string has one of the user bits, clear them and release one
    // reference; stop at the entry when the release freed nothing into it (nextFreeEntry stays NULL) or the entry
    // became free.
    public void SL_ShutdownSystem(uint user)
    {
        Sys_EnterCriticalSection(CRITSECT_SCRIPT_STRING);
        try
        {
            for (uint i = 1; i < HASH_TABLE_SIZE; ++i)
            {
                if ((status_next[i] & HASH_STAT_MASK) == 0)
                    continue;
                while (true)
                {
                    uint stringValue = u[i];
                    int o = RefOffset(stringValue);
                    if ((mt.nodes[o + 2] & (byte)user) == 0)
                        break;
                    mt.nodes[o + 2] &= (byte)~user;
                    nextFreeEntry = -1;
                    SL_RemoveRefToString(stringValue);
                    if (nextFreeEntry == -1 || (status_next[i] & HASH_STAT_MASK) == 0)
                        break;
                }
            }
        }
        finally
        {
            Sys_LeaveCriticalSection(CRITSECT_SCRIPT_STRING);
        }
    }

    // CRT tolower in the C locale over a (signed) char: only 'A'..'Z' change.
    static byte CrtToLower(byte c) => c is >= (byte)'A' and <= (byte)'Z' ? (byte)(c + 0x20) : c;

    static int At(ReadOnlySpan<byte> s, int i) => i < s.Length ? s[i] : 0;

    /// <summary>strlen of a NUL-terminated span (the whole span when it has no NUL).</summary>
    public static int CLen(ReadOnlySpan<byte> s)
    {
        int n = s.IndexOf((byte)0);
        return n < 0 ? s.Length : n;
    }

    static string Latin1(ReadOnlySpan<byte> s) => System.Text.Encoding.Latin1.GetString(s[..CLen(s)]);
}
