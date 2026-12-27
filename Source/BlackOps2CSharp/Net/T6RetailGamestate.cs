using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace T6.Game;

// ============================================================================
// G7a: the RETAIL svc_gamestate, client side (a retail dedicated server is the peer). Used only behind T6RetailWire.Enabled
// (Plugins/T6Content/Source/T6Content/Ferrite/T6RetailWire.cs); the Ferrite wire (T6SnapshotWire) is untouched. Design note:
// Docs/RetailInGameWire.md.
//
// Sources (recomp, I:\github\BlackOps2, recovered source; addresses are the recomp's t6mp function labels):
//   reader  CL_ParseGamestate 004e7a60 + CL_ParseGamestate_Checksums 004e79a0 + CL_ParseConfigStrings_Internal 004e7730
//           (Game/Client/src/ClientCore/cl_parse.cpp:223-585), CCS_ValidateChecksums 006dbfe0 (Engine/src/Core/com_constantconfigstrings.cpp),
//           DynEnt_ReadGameState 005445d0 (Game/Shared/src/DynEntity/DynEntity_gamestate.cpp), MSG_ReadQuat 005440d0,
//           Destructible_ReadGameState 0072d300 (Game/Shared/src/Misc/destructible.cpp:2530), Rope_ReadGameState 0074cd00
//           (Game/Shared/src/Misc/rope_gamestate.cpp), GlassesClient::ParseSnapshot 007f5f60 (Game/Client/src/Misc/glass_client.cpp:1059),
//           Com_GametypeSettings_Read 006646d0 (Engine/src/Core/com_gametypesettings.cpp:202), CL_ServerIdChanged 004e7240,
//           MessageTextCodec (MSG_ReadString 006728b0 / MSG_ReadBigString 00672920, Engine/src/Network/MessageTextCodec.cpp),
//           StringTable_Checksum 006fb250 (Engine/src/Core/StringTableView.cpp:132), Com_BlockChecksumKey32 00756510.
//   writer  SV_SendClientGameState 006891b0 (Game/Server/src/ServerCore/sv_client_mp.cpp:1687), SV_WriteConfigStrings 00686d30
//           (sv_client.cpp:473), DynEnt_WriteGameState 005442b0, MSG_WriteQuat 00544010, Rope_WriteGameState 0074cbe0,
//           GlassesServer::WriteSnapshotToClient 007fc450, Com_GametypeSettings_Write 00664a40. The writer below
//           (T6RetailGamestateWriter) is a TEST MIRROR of the recomp's listen-server encoder, used to round-trip the reader; the retail
//           dedicated server binary is not an allowed source, so byte-exact proof waits for the capture corpus (Tests/Wire/, task R0).
//
// The message (after the netchan header and the raw header long, Huffman-expanded):
//   byte  svc_gamestate (1)
//   long  serverCommandSequence (client_t.reliableSequence)
//   str   mapname (MSG_ReadString, 0x20), str gametype (0x20)
//   long  x3 script checksums, each xor-ed with the low dword of the client's xuid
//   long  gfx world checksum (CL_CheckBSPCheckSum), long clientfield hash, long clientfield highest version
//   long  configStringTableChecksum (StringTable_Checksum of <mp>/configStrings/configStrings_<map>.csv; 0 for ui_mp / ui_zm)
//   then commands until svc_EOF (14):
//     2  configstrings, coded against that string table (see ReadConfigStrings)
//     3  long matchUIVisibilityFlags
//     4  entity baseline: 10-bit entity index delta, MSG_ReadDeltaEntityStruct from zero (the retail server writes none)
//     14 long clientNum (< 18), long checksumFeed, byte 6 DynEnt state, byte 7 Destructible state, byte 8 Rope state,
//        byte 9 Glass state (only when the map has glass), int64 (0), gametype settings (short length + zlib bytes),
//        long 0x30a5f3; the gamestate ends here (the message's own svc_EOF follows).
//
// NOT RETAIL / UNVERIFIED (each reconstructed from the recomp; corpus acceptance pending):
//  * the glass section is assumed present exactly when the map has glass (GlassCount > 0): the client parses it when clGlasses
//    is not null and the server writes nothing when svGlasses.numGlasses is 0; the case "clGlasses exists with 0 glasses" is not modelled.
//  * Com_GametypeSettings_Read's DDL association / validation (gts_validation_enabled) is not ported: the bytes are decompressed only.
//  * the script checksums are reported, not validated (retail sets hostCompromised on a mismatch elsewhere; open question in the doc).
//  * StringTable_LookupNearestRowNumForValue's hash-chain order (writer only): ties are broken toward the lower row.
// ============================================================================

/// <summary>Thrown where retail calls Com_Error(ERR_DROP, code): the connection must be dropped with that EXE_ code.</summary>
internal sealed class T6RetailWireDropException(string exeCode, string detail) : Exception(exeCode + ": " + detail)
{
    public string ExeCode { get; } = exeCode;
}

/// <summary>MessageTextCodec (Engine/src/Network/MessageTextCodec.cpp): retail strings are bytes at readcount / cursize, NUL terminated.</summary>
internal static class T6RetailText
{
    /// <summary>MSG_WriteString's scratch (MAX_STRING_CHARS) and MSG_ReadString's usual capacity.</summary>
    public const int MaxStringChars = 1024;
    /// <summary>MSG_WriteBigString / MSG_ReadBigString (BIG_INFO_STRING).</summary>
    public const int BigInfoString = 20480;

    /// <summary>MessageTextCodec::Read: consumes up to and including the NUL; keeps at most capacity - 1 characters; 0x92 reads as '\''.
    /// replacePercent: '%' reads as '.' (ReadBigString / ReadStringLine); stopAtLineFeed: '\n' ends the string (ReadStringLine).</summary>
    public static string Read(T6Msg m, int capacity, bool replacePercent = false, bool stopAtLineFeed = false)
    {
        var sb = new StringBuilder();
        int written = 0;
        while (true)
        {
            int value;
            if (m.ReadCount < m.CurSize)
            {
                value = m.Data[m.ReadCount];
                m.ReadCount++;
                if (replacePercent && value == '%') value = '.';
                else if (stopAtLineFeed && value == '\n') value = 0;
            }
            else
            {
                m.Overflowed = true;
                value = 0;
            }
            if (value == 0)
                return sb.ToString();
            if (written < capacity - 1)
                sb.Append((char)(value == 0x92 ? '\'' : value));
            ++written;
        }
    }

    /// <summary>MessageTextCodec::Write: a string of capacity characters or more goes out empty (retail prints a warning); 0x92 is written as '\''.</summary>
    public static void Write(T6Msg m, string text, int capacity = MaxStringChars)
    {
        int length = text.IndexOf('\0');
        if (length < 0) length = text.Length;
        if (length >= capacity)
        {
            m.WriteByte(0);
            return;
        }
        Span<byte> bytes = length + 1 <= 512 ? stackalloc byte[length + 1] : new byte[length + 1];
        for (int i = 0; i < length; ++i)
        {
            char c = text[i];
            bytes[i] = (byte)(c == 0x92 ? '\'' : c < 256 ? c : '?');
        }
        bytes[length] = 0;
        m.WriteData(bytes);
    }

    /// <summary>The C runtime's atoi (CL_ServerIdChanged: cls.serverId = atoi(configstring 3)).</summary>
    public static int Atoi(string? text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        int i = 0;
        while (i < text.Length && (text[i] == ' ' || (text[i] >= '\t' && text[i] <= '\r'))) ++i;
        bool negative = false;
        if (i < text.Length && (text[i] == '-' || text[i] == '+')) negative = text[i++] == '-';
        long value = 0;
        while (i < text.Length && text[i] >= '0' && text[i] <= '9')
        {
            value = value * 10 + (text[i++] - '0');
            if (value > 0x80000000L) value = 0x80000000L;
        }
        return unchecked((int)(negative ? -value : value));
    }
}

/// <summary>Com_BlockChecksumKey32 00756510 / Com_CreateChecksumTable32 00756470: CRC-32 (reflected, 0xedb88320), chained through initialCrc.</summary>
internal static class T6ComChecksum32
{
    static readonly uint[] table = Build();

    static uint[] Build()
    {
        var t = new uint[256];
        for (uint i = 0; i < 256; ++i)
        {
            uint c = i;
            for (int k = 0; k < 8; ++k)
                c = (c & 1) != 0 ? (c >> 1) ^ 0xedb88320u : c >> 1;
            t[i] = c;
        }
        return t;
    }

    public static uint BlockChecksumKey32(ReadOnlySpan<byte> data, uint initialCrc)
    {
        uint crc = ~initialCrc;
        foreach (byte b in data)
            crc = (crc >> 8) ^ table[(b ^ crc) & 0xff];
        return ~crc;
    }
}

/// <summary>
/// The configstring StringTable (`&lt;mp&gt;/configStrings/configStrings_&lt;map&gt;.csv` from the map's fast file): what the retail configstring coding
/// refers to. Cells are the asset's bytes (row-major, null = no string). Build one from the content loader's T6StringTable with the cell callback.
/// </summary>
internal sealed class T6RetailStringTable
{
    public readonly string Name;
    public readonly int ColumnCount, RowCount;
    readonly byte[]?[] cells;
    readonly string[] column0;

    public T6RetailStringTable(string name, int columnCount, int rowCount, Func<int, int, byte[]?> cell)
    {
        Name = name;
        ColumnCount = columnCount;
        RowCount = rowCount;
        cells = new byte[Math.Max(0, columnCount * rowCount)][];
        column0 = new string[Math.Max(0, rowCount)];
        for (int row = 0; row < rowCount; ++row)
            for (int column = 0; column < columnCount; ++column)
                cells[row * columnCount + column] = cell(row, column);
        for (int row = 0; row < rowCount; ++row)
        {
            byte[]? text = columnCount > 0 ? cells[row * columnCount] : null;
            column0[row] = text is null ? "" : Encoding.Latin1.GetString(text);
        }
    }

    /// <summary>A table from text rows (tests; every row has the same column count).</summary>
    public static T6RetailStringTable FromRows(string name, IReadOnlyList<string[]> rows)
    {
        int columns = rows.Count == 0 ? 1 : rows[0].Length;
        return new T6RetailStringTable(name, columns, rows.Count, (r, c) => Encoding.Latin1.GetBytes(rows[r][c]));
    }

    /// <summary>The value CL_ParseConfigStrings_Internal stores for a table reference: column 0 of <paramref name="row"/>, "" when out of range / null.</summary>
    public string Row(int row) => ColumnCount < 1 || row < 0 || row >= RowCount ? "" : column0[row];

    /// <summary>StringTableView::Checksum (StringTable_Checksum 006fb250): CRC-32 of the name, then of every cell, column by column.</summary>
    public uint Checksum()
    {
        uint crc = T6ComChecksum32.BlockChecksumKey32(Encoding.Latin1.GetBytes(Name), 0);
        for (int column = 0; column < ColumnCount; ++column)
            for (int row = 0; row < RowCount; ++row)
                crc = T6ComChecksum32.BlockChecksumKey32(cells[row * ColumnCount + column] ?? [], crc);
        return crc;
    }

    /// <summary>StringTable_LookupNearestRowNumForValue 006fac20 (writer side only): the row whose column 0 equals <paramref name="value"/> nearest to
    /// <paramref name="row"/>, -1 when none. UNVERIFIED tie order (retail walks a hash chain): the lower row wins a tie.</summary>
    public int FindNearestRow(string value, int row)
    {
        int best = -1;
        for (int r = 0; r < RowCount; ++r)
        {
            if (column0[r] != value || (ColumnCount > 0 && cells[r * ColumnCount] is null)) continue;
            if (best == -1 || Math.Abs(r - row) < Math.Abs(best - row)) best = r;
        }
        return best;
    }
}

/// <summary>What the gamestate reader needs from the client's loaded world (the map the gamestate names; retail syncs the database first).</summary>
internal interface IT6RetailWorld
{
    /// <summary>StringTable_GetAsset_FastFile("&lt;mp&gt;/configStrings/configStrings_&lt;map&gt;.csv"); null when the map has none. Not asked for ui_mp / ui_zm.</summary>
    T6RetailStringTable? ConfigStringTable(string mapName);
    /// <summary>Rope_ReadGameState: for every constraint of type 8 (rope) in cm.constraints, one long per attach point of type 2 (attach_point_type1, then 2).</summary>
    int RopeTargetLongCount(string mapName);
    /// <summary>clGlasses-&gt;numGlasses of the map; 0 = the map has no glass (no glass section in the gamestate nor in snapshots).</summary>
    int GlassCount(string mapName);
}

/// <summary>A world with no rope, no glass and no configstring table (tests; a ui_mp gamestate).</summary>
internal sealed class T6RetailEmptyWorld : IT6RetailWorld
{
    public static readonly T6RetailEmptyWorld Instance = new();
    public T6RetailStringTable? Table;
    public int Ropes, Glasses;
    public T6RetailStringTable? ConfigStringTable(string mapName) => Table;
    public int RopeTargetLongCount(string mapName) => Ropes;
    public int GlassCount(string mapName) => Glasses;
}

/// <summary>One DynEnt_ReadGameState record: the pose (raw float bits, the quaternion's 4 bytes) and the optional physics state (6 raw longs, wire order).</summary>
internal readonly record struct T6RetailDynEnt(int Id, uint OriginX, uint OriginY, uint OriginZ, uint QuatBytes, bool HasPhysics,
    uint P0, uint P1, uint P2, uint P3, uint P4, uint P5)
{
    /// <summary>MSG_ReadQuat: (byte - 0x80) / 128 per component, normalised.</summary>
    public (float X, float Y, float Z, float W) Quat()
    {
        float s = BitConverter.UInt32BitsToSingle(0x3c000000u);
        float x = ((int)(QuatBytes & 0xff) - 0x80) * s, y = ((int)((QuatBytes >> 8) & 0xff) - 0x80) * s;
        float z = ((int)((QuatBytes >> 16) & 0xff) - 0x80) * s, w = ((int)(QuatBytes >> 24) - 0x80) * s;
        float length = MathF.Sqrt(x * x + y * y + z * z + w * w);
        if (length != 0) { float k = 1f / length; x *= k; y *= k; z *= k; w *= k; }
        return (x, y, z, w);
    }
}

/// <summary>One Destructible_ReadGameState record: the entity and the health of each piece.</summary>
internal sealed record T6RetailDestructible(int EntityNum, short[] PieceHealth);

/// <summary>One glass entry of GlassesClient::ParseSnapshot: the state (2 bits; 2 = shattered) and, when shattered, hit position and direction (raw float bits).</summary>
internal readonly record struct T6RetailGlass(int Index, int State, uint HitX, uint HitY, uint HitZ, uint DirX, uint DirY, uint DirZ)
{
    public const int Shattered = 2;
}

/// <summary>The glass section of a gamestate or snapshot (GlassesClient::ParseSnapshot). Present = the leading bit was 1.</summary>
internal sealed class T6RetailGlassUpdate
{
    public bool Present, Full;
    public readonly List<T6RetailGlass> Entries = [];
    public const int EndMarker = 0x75ca;

    /// <summary>GlassesClient::ParseSnapshot 007f5f60. Throws InvalidDataException where retail marks the message overflowed (count mismatch, index range, end marker).</summary>
    public static void Read(T6Msg m, int glassCount, T6RetailGlassUpdate into)
    {
        into.Present = false;
        into.Full = false;
        into.Entries.Clear();
        if (m.ReadBit() == 1)
        {
            into.Present = true;
            if (m.ReadBit() == 1)
            {
                into.Full = true;
                int count = m.ReadShort();
                if (count != glassCount)
                    throw new InvalidDataException($"retail glass: number of glasses mismatch: {count} != {glassCount}");
                for (int index = 0; index < glassCount; ++index)
                    into.Entries.Add(ReadEntry(m, index));
            }
            else
            {
                int count = m.ReadShort();
                for (int n = 0; n < count && !m.Overflowed; ++n)
                {
                    int index = m.ReadBits(10);
                    if ((uint)index >= (uint)glassCount)
                        throw new InvalidDataException($"retail glass: glass index out of range: {index} >= {glassCount}");
                    into.Entries.Add(ReadEntry(m, index));
                }
            }
        }
        int end = m.ReadShort();
        if (end != EndMarker || m.Overflowed)
            throw new InvalidDataException($"retail glass: unexpected end of message: {end:x}");
    }

    static T6RetailGlass ReadEntry(T6Msg m, int index)
    {
        int state = m.ReadBits(2);
        Span<uint> hit = stackalloc uint[6];
        if (state == T6RetailGlass.Shattered)
        {
            for (int i = 0; i < 6; ++i)
            {
                int value = m.ReadLong();
                if (value == -1)
                {
                    // retail: a -1 bit pattern sets overflowed and substitutes -1.0f
                    m.Overflowed = true;
                    hit[i] = BitConverter.SingleToUInt32Bits(-1f);
                }
                else
                {
                    hit[i] = unchecked((uint)value);
                }
            }
        }
        return new T6RetailGlass(index, state, hit[0], hit[1], hit[2], hit[3], hit[4], hit[5]);
    }

    /// <summary>TEST MIRROR of GlassesServer::WriteSnapshotToClient 007fc450 for an explicit form: nothing when the map has no glass; else
    /// (bit 0) when <paramref name="update"/> is not Present, the full form (1, 1, short count, every glass) or the change list (1, 0, short count,
    /// 10-bit index + state each), then the end marker.</summary>
    public static void Write(T6Msg m, int glassCount, T6RetailGlassUpdate update)
    {
        if (glassCount == 0) return;
        if (!update.Present)
        {
            m.WriteBit0();
        }
        else if (update.Full)
        {
            m.WriteBit1();
            m.WriteBit1();
            m.WriteShort(glassCount);
            foreach (T6RetailGlass g in update.Entries) WriteEntry(m, g, false);
        }
        else
        {
            m.WriteBit1();
            m.WriteBit0();
            m.WriteShort(update.Entries.Count);
            foreach (T6RetailGlass g in update.Entries) WriteEntry(m, g, true);
        }
        m.WriteShort(EndMarker);
    }

    static void WriteEntry(T6Msg m, in T6RetailGlass g, bool withIndex)
    {
        if (withIndex) m.WriteBits(g.Index, 10);
        m.WriteBits(g.State, 2);
        if (g.State != T6RetailGlass.Shattered) return;
        m.WriteLong(unchecked((int)g.HitX)); m.WriteLong(unchecked((int)g.HitY)); m.WriteLong(unchecked((int)g.HitZ));
        m.WriteLong(unchecked((int)g.DirX)); m.WriteLong(unchecked((int)g.DirY)); m.WriteLong(unchecked((int)g.DirZ));
    }
}

/// <summary>Everything CL_ParseGamestate reads from a retail svc_gamestate.</summary>
internal sealed class T6RetailGamestate
{
    /// <summary>MAX_CONFIGSTRINGS: CL_ParseConfigStrings_Internal stops after index 0xaf5.</summary>
    public const int MaxConfigstrings = 0xaf6;
    /// <summary>The 32-bit trailer SV_SendClientGameState writes last.</summary>
    public const int TrailerMagic = 0x30a5f3;
    /// <summary>clientNum must be below this (MAX_CLIENTS).</summary>
    public const int MaxClients = 0x12;

    public int ServerCommandSequence;
    public string MapName = "", Gametype = "";
    /// <summary>cls.gameState.scr_checksum as on the wire, and after the client's xor with the low dword of its xuid (CL_ParseGamestate_Checksums).</summary>
    public readonly int[] ScrChecksumWire = new int[3], ScrChecksum = new int[3];
    public uint GfxWorldChecksum, ClientFieldHash, ClientFieldHighestVersion;
    /// <summary>The server's configStringTableChecksum and the client's own (StringTable_Checksum; 0 without a table).</summary>
    public int ConfigStringTableChecksum, LocalConfigStringTableChecksum;
    public readonly string[] Configstrings = new string[MaxConfigstrings];
    /// <summary>svc 4 entity baselines (index -&gt; entityState_s image); the retail server sends none.</summary>
    public readonly Dictionary<int, byte[]> Baselines = new();
    public int MatchUIVisibilityFlags;
    public int ClientNum, ChecksumFeed;
    /// <summary>The marker bytes read before DynEnt / Destructible / Rope / Glass state (retail reads and ignores them; the server writes 6, 7, 8, 9).</summary>
    public readonly int[] SectionMarkers = new int[4];
    public readonly List<T6RetailDynEnt> DynEnts = [];
    public readonly List<T6RetailDestructible> Destructibles = [];
    public int[] RopeTargets = [];
    public readonly T6RetailGlassUpdate Glass = new();
    public ulong Reserved64;
    /// <summary>Com_GametypeSettings_Read: the zlib bytes as sent and the decompressed settings buffer (up to 0xc00 bytes).</summary>
    public byte[] GametypeSettingsCompressed = [];
    public byte[] GametypeSettings = [];
    public int Trailer;

    public T6RetailGamestate() => Array.Fill(Configstrings, "");

    /// <summary>CL_ServerIdChanged 004e7240: cls.serverId = atoi(configstring 3) (the byte every clc message starts with).</summary>
    public int ServerId => T6RetailText.Atoi(Configstrings[3]);

    /// <summary>The port's gamestate record for the existing client connection (T6NetClientLink / IT6ServerMessageSink.Gamestate).</summary>
    public T6WireGamestate ToWireGamestate(int transportSequence) =>
        new((string[])Configstrings.Clone(), ServerCommandSequence, transportSequence, new T6ClientFieldLayout(ClientFieldHash, ClientFieldHighestVersion));
}

/// <summary>CL_ParseGamestate 004e7a60 over a retail message (the svc_gamestate byte already read by the message loop).</summary>
internal static class T6RetailGamestateReader
{
    public const byte SvcGamestate = 1, SvcConfigstring = 2, SvcMatchUIVisibility = 3, SvcBaseline = 4, SvcEof = 14;

    /// <summary>True for the front-end maps that have no configstring table (CL_ParseGamestate: "ui_mp" / "ui_zm").</summary>
    public static bool IsFrontEndMap(string map) => map == "ui_mp" || map == "ui_zm";

    /// <summary>
    /// Reads the gamestate. <paramref name="xuid"/> = the signed-in user's xuid (retail xors the script checksums with its low dword only while
    /// the controller is signed in: null = not signed in, no xor). Throws <see cref="T6RetailWireDropException"/> for retail's ERR_DROP cases
    /// (configstring checksum, gametype settings) and InvalidDataException for an illegible message (retail: overflowed, the message is ignored).
    /// </summary>
    public static T6RetailGamestate Read(T6Msg m, IT6RetailWorld world, ulong? xuid)
    {
        var g = new T6RetailGamestate();
        m.LastEntityRef = -1;
        g.ServerCommandSequence = m.ReadLong();
        g.MapName = T6RetailText.Read(m, 0x20);
        g.Gametype = T6RetailText.Read(m, 0x20);
        // CL_ParseGamestate_Checksums 004e79a0
        for (int i = 0; i < 3; ++i)
            g.ScrChecksumWire[i] = m.ReadLong();
        g.GfxWorldChecksum = unchecked((uint)m.ReadLong());
        g.ClientFieldHash = unchecked((uint)m.ReadLong());
        g.ClientFieldHighestVersion = unchecked((uint)m.ReadLong());
        int xor = xuid is { } x ? unchecked((int)(uint)x) : 0;
        for (int i = 0; i < 3; ++i)
            g.ScrChecksum[i] = g.ScrChecksumWire[i] ^ xor;
        g.ConfigStringTableChecksum = m.ReadLong();
        if (m.Overflowed) throw new InvalidDataException("retail gamestate: truncated header");

        T6RetailStringTable? table = IsFrontEndMap(g.MapName) ? null : world.ConfigStringTable(g.MapName);
        g.LocalConfigStringTableChecksum = table is null ? 0 : unchecked((int)table.Checksum());
        ValidateConfigChecksums(g.ConfigStringTableChecksum, g.LocalConfigStringTableChecksum);

        Span<byte> zero = stackalloc byte[GL.entityState_s.Size];
        while (true)
        {
            int command = m.ReadByte();
            if (command < 0) throw new InvalidDataException("retail gamestate: bad command byte -1 (truncated)");
            switch (command)
            {
                case SvcEof:
                    ReadTrailer(m, g, world);
                    return g;
                case SvcConfigstring:
                    ReadConfigStrings(m, table, g.Configstrings);
                    if (m.Overflowed) throw new InvalidDataException("retail gamestate: truncated configstrings");
                    break;
                case SvcBaseline:
                {
                    int number = T6MsgDelta.ReadEntityIndex(m, 10);
                    if (number < 0 || number > 0x3ff) throw new T6RetailWireDropException("EXE_ERR", "Baseline number out of range: " + number);
                    var image = new byte[GL.entityState_s.Size];
                    zero.Clear();
                    T6MsgDelta.ReadDeltaEntity(m, 0, zero, image, number);
                    g.Baselines[number] = image;
                    break;
                }
                case SvcMatchUIVisibility:
                    g.MatchUIVisibilityFlags = m.ReadLong();
                    break;
                default:
                    throw new InvalidDataException("retail gamestate: CL_ParseGamestate: bad command byte " + command);
            }
            if (m.Overflowed) throw new InvalidDataException("retail gamestate: truncated");
        }
    }

    /// <summary>CCS_ValidateChecksums 006dbfe0.</summary>
    public static void ValidateConfigChecksums(int serverChecksum, int clientChecksum)
    {
        if (serverChecksum == 0)
        {
            if (clientChecksum != 0) throw new T6RetailWireDropException("EXE_CONFIGSTRINGMISMATCH2", $"the server sent no config checksum but we have one ({clientChecksum})");
            return;
        }
        if (clientChecksum == 0) throw new T6RetailWireDropException("EXE_CONFIGSTRINGMISMATCH3", $"the server sent a config checksum ({serverChecksum}) but we have none");
        if (serverChecksum != clientChecksum) throw new T6RetailWireDropException("EXE_CONFIGSTRINGMISMATCH", $"our config string checksum {clientChecksum} does not match the server's {serverChecksum}");
    }

    /// <summary>
    /// CL_ParseConfigStrings_Internal 004e7730: per entry (until index 0xaf5 is stored):
    ///   1 + signed exp-Golomb d   the table row (row += d), one string
    ///   0 1 + exp-Golomb n        n + 1 empty strings
    ///   0 0 1 + big string        one literal string (MSG_ReadBigString: '%' reads as '.')
    ///   0 0 0 + exp-Golomb n      n + 1 strings, each the next table row (row += 1)
    /// The row cursor starts at 0.
    /// </summary>
    public static void ReadConfigStrings(T6Msg m, T6RetailStringTable? table, string[] into)
    {
        int index = 0, row = 0;
        while (index <= 0xaf5)
        {
            int first = m.ReadBit();
            if (first < 0) return;
            if (first == 1)
            {
                row += m.ReadSignedExpGolomb0();
                Store(into, ref index, table?.Row(row) ?? "");
                continue;
            }
            int second = m.ReadBit();
            if (second < 0) return;
            if (second == 1)
            {
                uint n = m.ReadExpGolomb0();
                for (long k = 0; k <= n && !m.Overflowed; ++k)
                    Store(into, ref index, "");
                continue;
            }
            int third = m.ReadBit();
            if (third < 0) return;
            if (third == 1)
            {
                Store(into, ref index, T6RetailText.Read(m, T6RetailText.BigInfoString, replacePercent: true));
            }
            else
            {
                uint n = m.ReadExpGolomb0();
                for (long k = 0; k <= n && !m.Overflowed; ++k)
                {
                    ++row;
                    Store(into, ref index, table?.Row(row) ?? "");
                }
            }
        }
    }

    static void Store(string[] into, ref int index, string value)
    {
        // retail StoreConfigString 004e76a0 writes past 0xaf5 only when a run overshoots (a well-formed server never does); the port drops those.
        if ((uint)index < (uint)into.Length) into[index] = value;
        ++index;
    }

    // the svc_EOF arm of CL_ParseGamestate: clientNum, checksumFeed, then the world state blocks.
    static void ReadTrailer(T6Msg m, T6RetailGamestate g, IT6RetailWorld world)
    {
        g.ClientNum = m.ReadLong();
        if (m.Overflowed || g.ClientNum < 0 || g.ClientNum >= T6RetailGamestate.MaxClients)
            throw new InvalidDataException("retail gamestate: CL_ParseGamestate: bad clientNum " + g.ClientNum);
        g.ChecksumFeed = m.ReadLong();
        g.SectionMarkers[0] = m.ReadByte();
        ReadDynEnts(m, g.DynEnts);
        g.SectionMarkers[1] = m.ReadByte();
        ReadDestructibles(m, g.Destructibles);
        g.SectionMarkers[2] = m.ReadByte();
        int ropes = world.RopeTargetLongCount(g.MapName);
        g.RopeTargets = new int[Math.Max(0, ropes)];
        for (int i = 0; i < g.RopeTargets.Length; ++i) g.RopeTargets[i] = m.ReadLong();
        g.SectionMarkers[3] = m.ReadByte();
        int glasses = world.GlassCount(g.MapName);
        if (glasses > 0) T6RetailGlassUpdate.Read(m, glasses, g.Glass);
        g.Reserved64 = m.ReadInt64();
        if (!ReadGametypeSettings(m, g))
            throw new T6RetailWireDropException("EXE_GAMESETTINGS", "Com_GametypeSettings_Read failed");
        g.Trailer = m.ReadLong();
        if (m.Overflowed) throw new InvalidDataException("retail gamestate: truncated trailer");
    }

    // DynEnt_ReadGameState 005445d0: (short id, 3 x 32 bits origin, quat 4 bytes, bit physics [6 x 32 bits])* until id -1.
    static void ReadDynEnts(T6Msg m, List<T6RetailDynEnt> into)
    {
        Span<byte> q = stackalloc byte[4];
        Span<uint> p = stackalloc uint[6];
        int id = m.ReadShort();
        while (id != -1 && !m.Overflowed)
        {
            uint ox = unchecked((uint)m.ReadBits(32)), oy = unchecked((uint)m.ReadBits(32)), oz = unchecked((uint)m.ReadBits(32));
            for (int i = 0; i < 4; ++i)
            {
                int b = m.ReadByte();
                q[i] = (byte)(b < 0 ? 0xff : b);   // retail: an exhausted read is 0xffffffff
            }
            bool physics = m.ReadBit() == 1;
            p.Clear();
            if (physics)
                for (int i = 0; i < 6; ++i) p[i] = unchecked((uint)m.ReadBits(32));
            into.Add(new T6RetailDynEnt(id & 0xffff, ox, oy, oz, BinaryPrimitives.ReadUInt32LittleEndian(q), physics, p[0], p[1], p[2], p[3], p[4], p[5]));
            id = m.ReadShort();
        }
    }

    // Destructible_ReadGameState 0072d300: (short entityNum, byte pieces, pieces x short health)* until entityNum 0x3ff.
    static void ReadDestructibles(T6Msg m, List<T6RetailDestructible> into)
    {
        int entity = m.ReadShort();
        while (entity != 0x3ff && !m.Overflowed)
        {
            int pieces = m.ReadByte();
            if (pieces < 0) break;
            var health = new short[pieces];
            for (int i = 0; i < pieces; ++i) health[i] = (short)m.ReadShort();
            into.Add(new T6RetailDestructible(entity, health));
            entity = m.ReadShort();
        }
    }

    // Com_GametypeSettings_Read 006646d0: short length (signed read, above 0xc00 fails), the bytes, Com_DecompressWithZLib into 0xc00 bytes (<= 0 fails).
    static bool ReadGametypeSettings(T6Msg m, T6RetailGamestate g)
    {
        int length = m.ReadShort();
        if ((uint)length > 0xc00u) return false;
        var bytes = new byte[length];
        m.ReadData(bytes);
        g.GametypeSettingsCompressed = bytes;
        // Com_DecompressWithZLib 00667de0 -> RecoveredZlib123Decompress: inflateInit2(-13), a RAW deflate stream without the zlib header
        // (recomp Engine/Support/zlib123_adapter.c:53). A zlib-header reader refuses every retail gamestate (live 2026-12-04: EXE_GAMESETTINGS).
        var output = new byte[0xc00];
        int total = T6Zlib123.Decompress(bytes, output);
        if (total <= 0) return false;
        g.GametypeSettings = output.AsSpan(0, total).ToArray();
        return true;
    }
}

/// <summary>
/// TEST MIRROR of the retail svc_gamestate encoder (SV_SendClientGameState 006891b0 + SV_WriteConfigStrings 00686d30 + the world-state writers),
/// written only to round-trip <see cref="T6RetailGamestateReader"/>. The client never sends a gamestate.
/// </summary>
internal static class T6RetailGamestateWriter
{
    /// <summary>Writes svc_gamestate through the trailer long (the message's own svc_EOF is the caller's). <paramref name="xuid"/> = the client's xuid
    /// (the script checksums are xor-ed with its low dword). <paramref name="writeBaselines"/>: also emit g.Baselines as svc 4 (retail never does).</summary>
    public static void Write(T6Msg m, T6RetailGamestate g, T6RetailStringTable? table, ulong xuid, int ropeLongs, int glassCount, bool writeBaselines = false)
    {
        m.WriteByte(T6RetailGamestateReader.SvcGamestate);
        m.WriteLong(g.ServerCommandSequence);
        T6RetailText.Write(m, g.MapName);
        T6RetailText.Write(m, g.Gametype);
        int low = unchecked((int)(uint)xuid);
        for (int i = 0; i < 3; ++i) m.WriteLong(g.ScrChecksum[i] ^ low);
        m.WriteLong(unchecked((int)g.GfxWorldChecksum));
        m.WriteLong(unchecked((int)g.ClientFieldHash));
        m.WriteLong(unchecked((int)g.ClientFieldHighestVersion));
        m.WriteLong(table is null ? 0 : unchecked((int)table.Checksum()));
        m.WriteByte(T6RetailGamestateReader.SvcConfigstring);
        WriteConfigStrings(m, g.Configstrings, table);
        if (writeBaselines)
        {
            m.LastEntityRef = -1;
            var zero = new byte[GL.entityState_s.Size];
            var info = new T6SnapshotInfo { FromBaseline = true };
            foreach (int number in g.Baselines.Keys.Order())
            {
                m.WriteByte(T6RetailGamestateReader.SvcBaseline);
                BinaryPrimitives.WriteInt32LittleEndian(zero, number);
                // MSG_WriteEntity writes the index itself; the reader reads it before the struct (same stream)
                T6MsgDelta.WriteEntity(info, m, 0, zero, g.Baselines[number], true);
            }
        }
        m.WriteByte(T6RetailGamestateReader.SvcMatchUIVisibility);
        m.WriteLong(g.MatchUIVisibilityFlags);
        m.WriteByte(T6RetailGamestateReader.SvcEof);
        m.WriteLong(g.ClientNum);
        m.WriteLong(g.ChecksumFeed);
        m.WriteByte(6);
        foreach (T6RetailDynEnt d in g.DynEnts)
        {
            m.WriteShort(d.Id);
            m.WriteBits(unchecked((int)d.OriginX), 32);
            m.WriteBits(unchecked((int)d.OriginY), 32);
            m.WriteBits(unchecked((int)d.OriginZ), 32);
            m.WriteByte((int)(d.QuatBytes & 0xff)); m.WriteByte((int)((d.QuatBytes >> 8) & 0xff));
            m.WriteByte((int)((d.QuatBytes >> 16) & 0xff)); m.WriteByte((int)(d.QuatBytes >> 24));
            m.WriteBit(d.HasPhysics);
            if (d.HasPhysics)
                foreach (uint p in new[] { d.P0, d.P1, d.P2, d.P3, d.P4, d.P5 }) m.WriteBits(unchecked((int)p), 32);
        }
        m.WriteShort(-1);
        m.WriteByte(7);
        foreach (T6RetailDestructible d in g.Destructibles)
        {
            m.WriteShort(d.EntityNum);
            m.WriteByte(d.PieceHealth.Length);
            foreach (short h in d.PieceHealth) m.WriteShort(h);
        }
        m.WriteShort(0x3ff);
        m.WriteByte(8);
        for (int i = 0; i < ropeLongs; ++i) m.WriteLong(i < g.RopeTargets.Length ? g.RopeTargets[i] : -1);
        m.WriteByte(9);
        T6RetailGlassUpdate.Write(m, glassCount, g.Glass);
        m.WriteInt64(0);
        byte[] settings = Compress(g.GametypeSettings);
        m.WriteShort(settings.Length);
        m.WriteData(settings);
        m.WriteLong(T6RetailGamestate.TrailerMagic);
    }

    // Com_CompressWithZLib: raw deflate (deflateInit2 level 1, window -13), as the server writes it.
    static byte[] Compress(byte[] data)
    {
        var output = new byte[data.Length + 64 + data.Length / 8];
        int n = T6Zlib123.Compress(data, output);
        if (n <= 0) throw new InvalidOperationException("Com_CompressWithZLib failed");
        return output.AsSpan(0, n).ToArray();
    }

    /// <summary>SV_WriteConfigStrings 00686d30 (index 1 is never an "empty" entry: retail writes Dvar_InfoString_Big there).</summary>
    public static void WriteConfigStrings(T6Msg m, IReadOnlyList<string> configstrings, T6RetailStringTable? table)
    {
        int row = 0, empties = 0, matches = 0;
        for (int index = 0; index <= 0xaf5; ++index)
        {
            string value = index < configstrings.Count ? configstrings[index] ?? "" : "";
            if (value.Length == 0 && index != 1)
            {
                if (matches != 0) { FlushMatches(m, matches); matches = 0; }
                ++empties;
                continue;
            }
            if (empties != 0) { FlushEmpties(m, empties); empties = 0; }
            string next = table?.Row(row + 1) ?? "";
            if (value == next)
            {
                ++matches;
                ++row;
                continue;
            }
            if (matches != 0) { FlushMatches(m, matches); matches = 0; }
            int found = table is null ? -1 : table.FindNearestRow(value, row);
            if (found < row || found < 0)
            {
                m.WriteBit0(); m.WriteBit0(); m.WriteBit1();
                T6RetailText.Write(m, value, T6RetailText.BigInfoString);
            }
            else
            {
                m.WriteBit1();
                m.WriteSignedExpGolomb0(found - row);
                row = found;
            }
        }
        if (empties != 0) FlushEmpties(m, empties);
        if (matches != 0) FlushMatches(m, matches);
    }

    static void FlushEmpties(T6Msg m, int count)
    {
        m.WriteBit0(); m.WriteBit1();
        m.WriteExpGolomb0((uint)(count - 1));
    }

    static void FlushMatches(T6Msg m, int count)
    {
        m.WriteBit0(); m.WriteBit0(); m.WriteBit0();
        m.WriteExpGolomb0((uint)(count - 1));
    }
}
