using System.Runtime.Intrinsics.X86;
using T6.Content.Gsc;

namespace T6.Content.LuiCod;

// ============================================================================
// bg_clientfields (Docs/T6HudPort.md "Client fields"): the replicated client-field system both halves of the game
// share -- the server game (T6.Game, bgs = level_bgs 0234b770) and the cgame (its own bgs) keep one bgsClientFields_s
// (t6mp pClientFields: 12 sets of up to 160 registered fields, a hash and the highest registered version) and register
// the same fields through the same code. A field is a bit range (1..32 bits, an int or a float quantised over
// [floatMin, floatMax]) of one 32-bit word of the replicated state of its set (the world's match state, an entity's
// lerp state, the player state ...); the registration packs the fields into the set's words (BG_AllocateBitSpaceToFields)
// and hashes the layout (BG_BuildHashFromClientFieldSystem) so a client can refuse a server whose fields differ.
//
// The value words live in the host's state (game memory on the server, the received snapshot on the client): the system
// reaches them only through IClientFieldWords (a ref to the 32-bit word at a byte offset of the set's state record), so
// the transport and a later network layer feed the same code. Layout of the system as t6mp keeps it (ghidra_types.h
// bgsClientFields_s, verified against 00616fb0 / 0054b4a0 / 005218e0):
//     +0x000 bRegistrationFinished  +0x004 set[12] x 0x28c {numFields, pFields[160], numWords, pWords}
//     +0x1e90 (end of the sets)     +0x1e94 fieldHash  +0x1e98 highestVersionUsed  +0x1e9c pPendingCallbacks
// clientField_s (0x38): +0x0c nameHash, +0x10 fieldOffset, +0x14 fieldType, +0x18 floatMin, +0x1c floatMax,
// +0x20 accessMask, +0x2c bitOffset, +0x2d obsolete, +0x30 numBits, +0x34 version.
// ============================================================================

/// <summary>The client field sets (BG_GetClientFieldSetFromSetName 00662370 / BG_GetClientFieldSetName 00685360).</summary>
internal static class ClientFieldSet
{
    public const int World = 0, Actor = 1, Vehicle = 2, AllPlayersClient = 3, AllPlayersServer = 4, ToPlayer = 5,
        ScriptMover = 6, Helicopter = 7, Plane = 8, Turret = 9, Missile = 10, ZBarrier = 11;

    public const int Count = 12;
    public const int MaxFieldsInSet = 160;                   // MAX_CLIENTFIELD_FIELDS_IN_SET (0054b5f5: cmp ecx, 0xa0)

    /// <summary>The name a script uses for a set (00685360); "unknown" past the last.</summary>
    public static string Name(int set) => set switch
    {
        World => "world", Actor => "actor", Vehicle => "vehicle", AllPlayersClient or AllPlayersServer => "allplayers",
        ToPlayer => "toplayer", ScriptMover => "scriptmover", Helicopter => "helicopter", Plane => "plane",
        Turret => "turret", Missile => "missile", ZBarrier => "zbarrier", _ => "unknown",
    };
}

/// <summary>The kinds of a client field (BG_GetClientFieldTypeFromTypeName 0067a760).</summary>
internal static class ClientFieldType
{
    public const uint Int = 0, Float = 1;
}

/// <summary>One registered client field (clientField_s, 0x38).</summary>
internal sealed class ClientField
{
    public int scriptCallbackFunc;      // +0x00
    public ushort nameHash;             // +0x0c (the field name as a script string)
    public uint fieldOffset;            // +0x10 (byte offset of its word in the set's state record)
    public uint fieldType;              // +0x14
    public float floatMin;              // +0x18
    public float floatMax;              // +0x1c
    public uint accessMask;             // +0x20
    public int bSplitscreenHostOnly;    // +0x24
    public int bCallbacksFor0WhenNew;   // +0x28
    public byte bitOffset;              // +0x2c
    public bool obsolete;               // +0x2d (a negative version registers the field as obsolete)
    public uint numBits;                // +0x30
    public uint version;                // +0x34
}

/// <summary>One 32-bit word of a set's state that fields are packed into: {bits already used, byte offset}.</summary>
internal sealed class ClientFieldWord(uint offset)
{
    public uint bitsUsed;               // +0x00 of the 8-byte entry
    public readonly uint offset = offset;   // +0x04
}

/// <summary>The 32-bit words of one state record (the world's match state, an entity's lerp state, a player state):
/// <see cref="Word"/> is the word at <paramref name="byteOffset"/> (a field's fieldOffset). The server game maps it onto
/// its game memory, the cgame onto the received snapshot.</summary>
internal interface IClientFieldWords
{
    ref uint Word(uint byteOffset);
}

/// <summary>The bgs_clientfieldapi_t the registration asks (ghidra_types.h; bgs + 0x12fc0): the host's say in whether a
/// field may (re-)register under a version.</summary>
internal interface IBgClientFieldApi
{
    /// <summary>+0x12fc0 CompareHashToGameState: called with the finalized hash; null/no-op where retail stores NULL.</summary>
    void CompareHashToGameState(uint hash) { }

    /// <summary>+0x12fc4 AllowVersionReRegistration: whether a field already in the set may register again.</summary>
    bool AllowVersionReRegistration();

    /// <summary>+0x12fc8 FieldVersionAllowsRegistration(field, version).</summary>
    bool FieldVersionAllowsRegistration(ClientField field, uint version);

    /// <summary>+0x12fcc ServerVersionAllowsRegistration(version).</summary>
    bool ServerVersionAllowsRegistration(uint version);
}

/// <summary>level_bgs's API (G_InitGame t6mp 006a233d..006a2351: 0042e800 returns false, 00684540 returns true twice,
/// CompareHashToGameState NULL): the server accepts every version and never re-registers.</summary>
internal sealed class LevelBgsClientFieldApi : IBgClientFieldApi
{
    public bool AllowVersionReRegistration() => false;                                          // 0042e800
    public bool FieldVersionAllowsRegistration(ClientField field, uint version) => true;      // 00684540
    public bool ServerVersionAllowsRegistration(uint version) => true;                         // 00684540
}

/// <summary>
/// The replicated field system of one bgs. The state words each set packs into are fixed by the game's netfield tables
/// (t6mp matchStateFields 00c79d80, 00c79fc4, playerStateFields 00d567b8: BG_InitClientFields looks the offsets up by
/// netfield name; <see cref="Layout"/> holds what those lookups return, taken from running 00616fb0).
/// </summary>
internal sealed class BgClientFields
{
    /// <summary>The state words of each set, as BG_InitClientFields (t6mp 00616fb0) leaves them (oracle-verified): the
    /// byte offsets within the set's state record. World: matchState.archivedState.worldFields[0..7] (netfield names
    /// "archivedState.worldFields[n]", offsets within MatchState); the entity sets: the lerp state's "clientFields"
    /// (offset within entityState_s.lerp); allplayers (server): the player state's entityStateClientFields; toplayer:
    /// playerState.clientFields and clientFields2 (clientFields3 is looked up and dropped: the set takes two words).</summary>
    public static class Layout
    {
        public const uint WorldFields0 = 0x14, WorldFieldsStride = 4, WorldFieldCount = 8;
        public const uint EntityClientFields = 0x78;
        public const uint PlayerEntityStateClientFields = 0x508;
        public const uint PlayerClientFields = 0x4fc, PlayerClientFields2 = 0x500;

        /// <summary>The words of a set: BG_InitClientFields' template (system, count, offsets).</summary>
        public static uint[] WordsOf(int set) => set switch
        {
            ClientFieldSet.World => [.. Enumerable.Range(0, (int)WorldFieldCount).Select(i => WorldFields0 + (uint)i * WorldFieldsStride)],
            ClientFieldSet.AllPlayersServer => [PlayerEntityStateClientFields],
            ClientFieldSet.ToPlayer => [PlayerClientFields, PlayerClientFields2],
            _ => [EntityClientFields],
        };
    }

    readonly GscStringList sl_;
    readonly IBgClientFieldApi api_;

    /// <summary>bRegistrationFinished (+0x000).</summary>
    public bool Finalized { get; private set; }

    /// <summary>fieldHash (+0x1e94): the layout hash BG_FinalizeClientFieldRegistration stores.</summary>
    public uint FieldHash { get; private set; }

    /// <summary>highestVersionUsed (+0x1e98).</summary>
    public uint HighestVersionUsed { get; private set; }

    readonly List<ClientField>[] fields_ = new List<ClientField>[ClientFieldSet.Count];
    readonly ClientFieldWord[][] words_ = new ClientFieldWord[ClientFieldSet.Count][];

    public BgClientFields(GscStringList sl, IBgClientFieldApi api)
    {
        sl_ = sl;
        api_ = api;
        InitClientFields();
    }

    public IReadOnlyList<ClientField> FieldsOf(int set) => fields_[set];
    public IReadOnlyList<ClientFieldWord> WordsOfSet(int set) => words_[set];

    // ===== t6mp 00616fb0: BG_InitClientFields (server 004096b0) =====
    // The system zeroed (bRegistrationFinished 0, fieldHash, highest version, no fields), then per set its words from
    // the netfield lookups, each {bits used 0, offset}. The pending-callback array pointer (+0x1e9c, the client's) is
    // kept as it was (the memset 0x1ea0 / memset 0x1804 pair), which is why this class has no state for it.
    void InitClientFields()
    {
        Finalized = false;
        FieldHash = 0;
        HighestVersionUsed = 0;
        for (int set = 0; set < ClientFieldSet.Count; ++set)
        {
            fields_[set] = [];
            // The client's bgs has "allplayers" at set 3 and the server's at 4; both are initialised by the same code
            // (every bgs gets all twelve templates), so Layout.WordsOf is per set number.
            words_[set] = [.. Layout.WordsOf(set).Select(o => new ClientFieldWord(o))];
        }
    }

    // ===== t6mp 0054b4a0: BG_RegisterClientFieldInternal (server 0040b2c0) =====
    // (system, name, version, numBits, type, scriptCallbackFunc, bSplitscreenHostOnly, bCallbacksFor0WhenNew).
    // The registration after finalization is Com_Error "Attempt to register Client Field %s post finalization of Client
    // Field registration period failed."; a name already in the set must pass AllowVersionReRegistration (else Com_Error
    // "Attempt to register ClientField %s failed.  Client Field set '%s' either already contains a field called %s, or a
    // hash collision has occurred."); the version must pass ServerVersionAllowsRegistration and (for an existing field)
    // FieldVersionAllowsRegistration; bits outside 1..32 return NULL silently (t6mp has no print); a new field needs a free
    // slot (160: Com_Error "Failed to alloc client field %s:%s - MAX_CLIENTFIELD_FIELDS_IN_SET exceeded."). The field is
    // zeroed, filled, appended (not for a re-registration), its name interned with SL_GetString_ (user 0, type 6), the
    // obsolete flag is version < 0 and version is |version|; highestVersionUsed grows.
    public ClientField? RegisterClientFieldInternal(int system, string name, int version, uint numBits, uint type,
        int scriptCallbackFunc, int bSplitscreenHostOnly, int bCallbacksFor0WhenNew)
    {
        uint absVersion = (uint)(version ^ (version >> 31)) - (uint)(version >> 31);
        if (Finalized)
        {
            GscSys.Com_Error(GscSys.ERR_DROP,
                $"Attempt to register Client Field {name} post finalization of Client Field registration period failed.");
            return null;
        }
        ClientField? existing = GetClientField(system, name);
        if (existing != null && !api_.AllowVersionReRegistration())
        {
            string setName = ClientFieldSet.Name(system);
            GscSys.Com_Error(GscSys.ERR_DROP,
                $"Attempt to register ClientField {name} failed.  Client Field set '{setName}' either already contains a field called {name}, or a hash collision has occurred.");
            return null;
        }
        if (!api_.ServerVersionAllowsRegistration(absVersion))
            return null;
        if (existing != null && !api_.FieldVersionAllowsRegistration(existing, absVersion))
            return null;
        if (numBits - 1 > 0x1f)
            return null;
        ClientField field;
        if (existing == null)
        {
            if (fields_[system].Count >= ClientFieldSet.MaxFieldsInSet)
            {
                GscSys.Com_Error(GscSys.ERR_DROP,
                    $"Failed to alloc client field {ClientFieldSet.Name(system)}:{name} - MAX_CLIENTFIELD_FIELDS_IN_SET exceeded.");
                return null;
            }
            field = new ClientField();
            fields_[system].Add(field);
        }
        else
        {
            field = existing;
            ResetField(field);
        }
        field.nameHash = (ushort)sl_.SL_GetString_(Z(name), 0);
        field.fieldType = type;
        field.scriptCallbackFunc = scriptCallbackFunc;
        field.numBits = numBits;
        field.bCallbacksFor0WhenNew = bCallbacksFor0WhenNew;
        field.obsolete = version < 0;
        field.bSplitscreenHostOnly = bSplitscreenHostOnly;
        field.version = absVersion;
        if (absVersion > HighestVersionUsed)
            HighestVersionUsed = absVersion;
        return field;
    }

    static void ResetField(ClientField f)
    {
        f.scriptCallbackFunc = 0;
        f.nameHash = 0;
        f.fieldOffset = 0;
        f.fieldType = 0;
        f.floatMin = 0;
        f.floatMax = 0;
        f.accessMask = 0;
        f.bSplitscreenHostOnly = 0;
        f.bCallbacksFor0WhenNew = 0;
        f.bitOffset = 0;
        f.obsolete = false;
        f.numBits = 0;
        f.version = 0;
    }

    // ===== t6mp 004c4b30: BG_GetClientField(system, name) (server 0040b1f0) =====
    // The name interned (SL_GetString_), then released at once (the lock xadd -1 / SL_FreeString of 004c4b58..004c4b66),
    // the first field of the set whose name string equals it; NULL when there is none.
    public ClientField? GetClientField(int system, string name)
    {
        uint id = sl_.SL_GetString_(Z(name), 0);
        sl_.SL_RemoveRefToString(id);
        ushort hash = (ushort)id;
        foreach (ClientField f in fields_[system])
        {
            if (f.nameHash == hash)
                return f;
        }
        return null;
    }

    // ===== t6mp 0054d240: BG_GetClientFieldVersion(setName, fieldName) (server 0040afc0) =====
    // The set from its name (-1: 0); the field name interned with SL_GetString_ and NOT released (t6mp keeps the
    // reference); the field's version, 0 when the set has no such field.
    public uint GetClientFieldVersion(string setName, string fieldName)
    {
        int system = GetClientFieldSetFromSetName(setName);
        if (system == -1)
            return 0;
        ushort hash = (ushort)sl_.SL_GetString_(Z(fieldName), 0);
        foreach (ClientField f in fields_[system])
        {
            if (f.nameHash == hash)
                return f.version;
        }
        return 0;
    }

    // ===== t6mp 00662370: BG_GetClientFieldSetFromSetName (server 0040a930) =====
    // Case-insensitive names (I_stricmp 005b9a00): world 0, actor 1, vehicle 2, allplayers 3 on the client's bgs and 4 on
    // level_bgs (the test is the bgs pointer: <paramref name="isLevelBgs"/>), toplayer 5, scriptmover 6, helicopter 7,
    // plane 8, turret 9, missile 10, zbarrier 11; anything else -1.
    public int GetClientFieldSetFromSetName(string setName) => GetClientFieldSetFromSetName(setName, IsLevelBgs);

    /// <summary>Whether this is the server's level_bgs (allplayers is set 4) rather than a client bgs (set 3).</summary>
    public bool IsLevelBgs { get; init; } = true;

    public static int GetClientFieldSetFromSetName(string setName, bool isLevelBgs)
    {
        static bool Is(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        if (Is(setName, "world")) return ClientFieldSet.World;
        if (Is(setName, "actor")) return ClientFieldSet.Actor;
        if (Is(setName, "vehicle")) return ClientFieldSet.Vehicle;
        if (Is(setName, "allplayers")) return isLevelBgs ? ClientFieldSet.AllPlayersServer : ClientFieldSet.AllPlayersClient;
        if (Is(setName, "toplayer")) return ClientFieldSet.ToPlayer;
        if (Is(setName, "scriptmover")) return ClientFieldSet.ScriptMover;
        if (Is(setName, "helicopter")) return ClientFieldSet.Helicopter;
        if (Is(setName, "plane")) return ClientFieldSet.Plane;
        if (Is(setName, "turret")) return ClientFieldSet.Turret;
        if (Is(setName, "missile")) return ClientFieldSet.Missile;
        return Is(setName, "zbarrier") ? ClientFieldSet.ZBarrier : -1;
    }

    // ===== t6mp 00432060: BG_FinalizeClientFieldRegistration (server 0040b160) =====
    // Finalizing twice is Com_Error "Re-finalization of clientfield registration not allowed."; else: finished = 1,
    // BG_RemoveObsoleteClientFields (006ae810), BG_PerformClientFieldSort (00424d90), BG_AllocateBitSpaceToFields
    // (005218e0), fieldHash = BG_BuildHashFromClientFieldSystem (00690140), then CompareHashToGameState(hash) when the
    // bgs API has one.
    public void FinalizeRegistration()
    {
        if (Finalized)
        {
            GscSys.Com_Error(GscSys.ERR_DROP, "Re-finalization of clientfield registration not allowed.");
            return;
        }
        Finalized = true;
        RemoveObsoleteClientFields();
        PerformClientFieldSort();
        AllocateBitSpaceToFields();
        FieldHash = BuildHashFromClientFieldSystem();
        api_.CompareHashToGameState(FieldHash);
    }

    // ===== t6mp 006ae810: BG_RemoveObsoleteClientFields (server 0040ae70) =====
    // Per set, every field with the obsolete flag is released (its name string reference, SL_RemoveRefToString), zeroed
    // and removed, the later fields shifting down.
    void RemoveObsoleteClientFields()
    {
        foreach (List<ClientField> set in fields_)
        {
            for (int i = 0; i < set.Count;)
            {
                ClientField f = set[i];
                if (!f.obsolete)
                {
                    ++i;
                    continue;
                }
                sl_.SL_RemoveRefToString(f.nameHash);
                ResetField(f);
                set.RemoveAt(i);
            }
        }
    }

    // ===== t6mp 00424d90: BG_PerformClientFieldSort (server 0040af80) =====
    // qsort(fields, count, 4, 007954f0) per set: the comparator is I_stricmp (005b9a00) of the two names. MSVC's qsort is
    // not stable: two distinct fields whose names differ only in case would order by its partitioning, which the port
    // does not reproduce -- that case is a loud trap (names are unique per set by string id, so only a script registering
    // "Foo" and "foo" reaches it).
    void PerformClientFieldSort()
    {
        foreach (List<ClientField> set in fields_)
        {
            for (int a = 0; a < set.Count; ++a)
            {
                for (int b = a + 1; b < set.Count; ++b)
                {
                    if (string.Equals(NameOf(set[a]), NameOf(set[b]), StringComparison.OrdinalIgnoreCase))
                        GscSys.Trap(0x007954f0, $"BG_PerformClientFieldSort: client fields '{NameOf(set[a])}' and '{NameOf(set[b])}' compare equal (MSVC qsort order of ties is not ported)");
                }
            }
            set.Sort((x, y) => GscQShared.I_stricmp(sl_.SL_ConvertToString(x.nameHash), sl_.SL_ConvertToString(y.nameHash)));
        }
    }

    // ===== t6mp 005218e0: BG_AllocateBitSpaceToFields (server 0040b040) =====
    // Per set, per field in order: the first word with room (bitsUsed + numBits <= 32); none is Com_Error "Trying to
    // assign %i bits for netfield %s but Client Field Set %s is out of space."; bitOffset = the word's bitsUsed,
    // fieldOffset = its offset, accessMask = (2^numBits - 1) << bitOffset (numBits 0: 0), then bitsUsed += numBits.
    void AllocateBitSpaceToFields()
    {
        for (int set = 0; set < ClientFieldSet.Count; ++set)
        {
            foreach (ClientField f in fields_[set])
            {
                int w = 0;
                while (w < words_[set].Length && words_[set][w].bitsUsed + f.numBits > 0x20)
                    ++w;
                if (w >= words_[set].Length)
                {
                    GscSys.Com_Error(GscSys.ERR_DROP,
                        $"Trying to assign {(int)f.numBits} bits for netfield {NameOf(f)} but Client Field Set {ClientFieldSet.Name(set)} is out of space.");
                    return;
                }
                ClientFieldWord word = words_[set][w];
                f.bitOffset = (byte)word.bitsUsed;
                f.fieldOffset = word.offset;
                uint mask = 0;
                for (uint bit = 0; bit < f.numBits; ++bit)
                    mask |= 1u << (int)(bit & 0x1f);
                f.accessMask = mask << (f.bitOffset & 0x1f);
                word.bitsUsed += f.numBits;
            }
        }
    }

    // ===== t6mp 00690140: BG_BuildHashFromClientFieldSystem (server 0040abd0) =====
    // A CRC-32 (006b0f60: the standard reflected table, ~ in / ~ out per call) over every field of every set in order:
    // the name's bytes (its length, no NUL), numBits (4 bytes), fieldType (4 bytes); a float field also floatMin and
    // floatMax (their 4-byte bit patterns); then fieldType again.
    uint BuildHashFromClientFieldSystem()
    {
        uint crc = 0;
        Span<byte> four = stackalloc byte[4];
        foreach (List<ClientField> set in fields_)
        {
            foreach (ClientField f in set)
            {
                crc = Crc32(sl_.SL_ConvertToString(f.nameHash), crc);
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(four, f.numBits);
                crc = Crc32(four, crc);
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(four, f.fieldType);
                crc = Crc32(four, crc);
                if (f.fieldType == ClientFieldType.Float)
                {
                    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(four, BitConverter.SingleToUInt32Bits(f.floatMin));
                    crc = Crc32(four, crc);
                    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(four, BitConverter.SingleToUInt32Bits(f.floatMax));
                    crc = Crc32(four, crc);
                }
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(four, f.fieldType);
                crc = Crc32(four, crc);
            }
        }
        return crc;
    }

    // ===== t6mp 006b0f60: the CRC-32 update (buf, len, crc) =====
    static readonly uint[] s_crcTable = BuildCrcTable();

    static uint[] BuildCrcTable()
    {
        var t = new uint[256];
        for (uint i = 0; i < 256; ++i)
        {
            uint c = i;
            for (int k = 0; k < 8; ++k)
                c = (c & 1) != 0 ? 0xedb88320u ^ (c >> 1) : c >> 1;
            t[i] = c;
        }
        return t;
    }

    static uint Crc32(ReadOnlySpan<byte> data, uint crc)
    {
        crc = ~crc;
        foreach (byte b in data)
            crc = (crc >> 8) ^ s_crcTable[(b ^ crc) & 0xff];
        return ~crc;
    }

    // ---- values ----

    // ===== t6mp 0044e3b0: BG_GetClientFieldIntVal(system, name, data) =====
    // (word at fieldOffset & accessMask) >> bitOffset; a missing field is retail's NULL dereference: a loud trap.
    public uint GetClientFieldIntVal(int system, string name, IClientFieldWords data)
    {
        ClientField f = GetClientField(system, name) ?? throw MissingField(0x0044e3b0, system, name);
        return (data.Word(f.fieldOffset) & f.accessMask) >> (f.bitOffset & 0x1f);
    }

    // ===== t6mp 00642d20: BG_GetClientFieldFloatVal(system, name, data) (server 0040b5b0) =====
    // The raw bits as an unsigned 32-bit number (a negative int32 gets 2^32 added), v = min + (max - min) / (2^bits - 1) *
    // bits, computed on the x87 stack in double precision (53-bit control word) and returned as a float by the caller's
    // fstp dword. numBits 32: the divisor is 0 (1 << 32 is 1 on x86), as retail.
    public float GetClientFieldFloatVal(int system, string name, IClientFieldWords data)
    {
        ClientField f = GetClientField(system, name) ?? throw MissingField(0x00642d20, system, name);
        uint bits = (data.Word(f.fieldOffset) & f.accessMask) >> (f.bitOffset & 0x1f);
        ClientField g = GetClientField(system, name) ?? throw MissingField(0x00642d20, system, name);
        double range = (double)g.floatMax - (double)g.floatMin;
        int divisor = (int)((1u << (int)(g.numBits & 0x1f)) - 1);
        double scale = range / divisor;
        double value = (int)bits;
        if ((int)bits < 0)
            value += 4294967296.0;
        return (float)((double)g.floatMin + scale * value);
    }

    // ===== t6mp 004f5cb0: BG_SetClientFieldIntVal(system, field, data, value) (server 0040b530) =====
    // v = min(value, 1 << numBits) (signed; the clamp is to 2^numBits, not 2^numBits - 1, as retail), a non-positive
    // v is 0; the word = (word & ~accessMask) | (v << bitOffset) -- the shifted value is not masked.
    public static void SetClientFieldIntVal(ClientField f, IClientFieldWords data, int value)
    {
        int limit = (int)(1u << (int)(f.numBits & 0x1f));
        int v = value < limit ? value : limit;
        v = v > 0 ? v : 0;
        uint shifted = (uint)v << (f.bitOffset & 0x1f);
        ref uint word = ref data.Word(f.fieldOffset);
        word = (~f.accessMask & word) | shifted;
    }

    // ===== t6mp 004840e0: BG_SetClientFieldFloatVal(system, field, data, value) (server 0040b620) =====
    // SSE single precision: n = (float)(2^numBits - 1) (cvtsi2ss), limit = cvttss2si(n), q = n / (max - min) * (value -
    // min) + 0.5f, v = min(limit, cvttss2si(q)) (signed), a non-positive v is 0; stored as the integer setter does.
    public static void SetClientFieldFloatVal(ClientField f, IClientFieldWords data, float value)
    {
        float range = f.floatMax - f.floatMin;
        int maxInt = (int)((1u << (int)(f.numBits & 0x1f)) - 1);
        float n = maxInt;
        int limit = TruncateFloatToInt32(n);
        float q = n / range;
        q *= value - f.floatMin;
        q += 0.5f;
        int scaled = TruncateFloatToInt32(q);
        int v = scaled < limit ? scaled : limit;
        v = v > 0 ? v : 0;
        uint shifted = (uint)v << (f.bitOffset & 0x1f);
        ref uint word = ref data.Word(f.fieldOffset);
        word = (~f.accessMask & word) | shifted;
    }

    // ---- helpers ----

    static int TruncateFloatToInt32(float value) => Sse.IsSupported
        ? Sse.ConvertToInt32WithTruncation(System.Runtime.Intrinsics.Vector128.CreateScalarUnsafe(value))
        // CVTTSS2SI returns the integer-indefinite value for NaN and out-of-range inputs.
        : !float.IsFinite(value) || value >= 2147483648f || value < -2147483648f
            ? int.MinValue : (int)value;

    /// <summary>NOT RETAIL, diagnostics: one line per registered field, "set:name bits=N type=T version=V" (finalized order), for comparing two registries when their hashes differ.</summary>
    public List<string> Describe()
    {
        var lines = new List<string>();
        for (int set = 0; set < ClientFieldSet.Count; ++set)
            foreach (ClientField f in fields_[set])
                lines.Add($"{ClientFieldSet.Name(set)}:{NameOf(f)} bits={f.numBits} type={f.fieldType} version={f.version}" + (f.fieldType == ClientFieldType.Float ? $" min={f.floatMin} max={f.floatMax}" : ""));
        return lines;
    }

    string NameOf(ClientField f) => f.nameHash == 0 ? "" : System.Text.Encoding.Latin1.GetString(sl_.SL_ConvertToString(f.nameHash));

    static byte[] Z(string s) => [.. System.Text.Encoding.Latin1.GetBytes(s), 0];

    static GscTrapException MissingField(uint address, int system, string name) =>
        new(address, $"client field '{name}' is not registered in set {ClientFieldSet.Name(system)}: retail dereferences the NULL field");
}
