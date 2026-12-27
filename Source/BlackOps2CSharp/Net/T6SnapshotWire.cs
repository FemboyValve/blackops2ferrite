using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;

namespace T6.Game;

// ============================================================================
// Snapshot framing over the retail codec (G1b): the svc_snapshot / svc_gamestate / svc_serverCommand messages the server
// writes for one client and the client parses, byte for byte over T6Msg (msg_t) and T6MsgDelta.
//
// Retail sources: SV_WriteSnapshotToClient 0069be60 (header bytes, the matchState / playerState deltas, SV_EmitPacketEntities
// 0069b9f0, SV_EmitPacketClients 006979b0, SV_EmitPacketActors 00697ba0), SV_SendClientGameState 006891b0,
// SV_UpdateServerCommandsToClient 00697cf0; the client parse is CL_ParseSnapshot / CL_ParsePacketEntities /
// CL_ParsePacketClients / CL_ParseGamestate (the reader below mirrors the writers' merge loops).
//
// snapshot message (raw msg_t bytes, before the transport's Huffman pass):
//     long   first long of the message                retail: client_t.lastClientCommand (SV_BeginClientSnapshot 006984c0); the netchan header is T6Netchan's. The unit tests of this
//                                                     file put the message sequence here; the transport (task A3) puts the real header long and sends
//                                                     [svc_gamestate section][svc_serverCommand x N][svc_snapshot ... svc_EOF] (see SerializingLoopbackTransport)
//     byte   svc_snapshot (12)
//     long   serverTime, long physicsTime             physicsTime: the port has no separate physics clock, serverTime is sent
//     byte   deltaNum                                 outgoingSequence - deltaMessage; 0 = a full snapshot (no delta frame)
//     byte   snapFlags
//     bit    delta?  + MSG_WriteDeltaMatchState       (lastEntityRef -1 before each section)
//     bit    delta?  + MSG_WriteDeltaPlayerstate
//     entity stream (10-bit index deltas, end marker 0x3ff), client stream (5-bit, end bit 0), actor stream (5-bit, end bit 0)
//     byte   svc_EOF (14)
//     NOT RETAIL extension block (everything below is the port's own, after retail's end marker):
//     byte   0xE1, byte flags, long timeDelta, long serverCommandSequence, entity generations, lane extensions
//
// PORT DIVERGENCES (all marked NOT RETAIL where they act):
//  * playerState: svsHeader.clientArchive is false on the wire (the origin / velocity / vehicle members are always sent): the
//    loopback has no uplink carrying clientHeader_t.predictedOrigin; G2 sets ClientArchive with the usercmd uplink.
//  * entity admission is the server's PresentationVisibleTo (svFlags / clientMask / linked ancestry), not retail's PVS: the port
//    clip map holds the cluster visibility data (clipMap_t.visibility / clusterBytes) but no server code evaluates it yet
//    (CM_ClusterPVS / SV_inPVS are not ported). Follow-up: port them and admit by cluster, then drop the NOT RETAIL note.
//  * svs.noDeltaEntities (the baseline snapshot's static entity list) is not modelled: the first snapshot to a client is a full one
//    against the zero baseline and entNeverChanges (eFlags bit 25) is not applied, so a static entity is never exempt from deltas.
//  * SV_WritePerformanceData is omitted; the entity generation (gentity_t.useCount) and TimeDelta travel in the extension block.
//  * configstrings use a plain (index, string) list; retail's run-length / compressed SV_WriteConfigStrings is not ported.
//    The two xor-ed security longs, the gfx world checksum, mapname / gametype strings, DynEnt / Destructible / Rope game state and
//    Com_GametypeSettings_Write are omitted (the transport interface carries none of them).
//  * fragmentation is the netchan's (T6Netchan, task A2): a message larger than one packet is cut there, not here.
//  * the svc_gamestate section ends with the gamestate id (NOT RETAIL: retail's client echoes the server id); it carries no svc_EOF of its own.
//
// RETAIL PEER (task G7, Docs/RetailInGameWire.md): a Ferrite client talking to a retail dedicated server does not use this framing. Behind
// T6RetailWire.Enabled it parses the retail forms with T6RetailGamestate.cs (svc_gamestate: coded configstrings, security longs, checksums,
// map / gametype, DynEnt / Destructible / Rope / Glass state, gametype settings), T6RetailSnapshot.cs (svc_snapshot: no extension block,
// cls.noDeltaSnapshot, glass, performance data) and T6RetailServerMessage.cs (CL_PacketEvent / CL_ParseServerMessage, feeding T6UplinkClient).
// Nothing in this file reads the gate: Ferrite-to-Ferrite bytes are unchanged (BlackOps2CSharpTests net-wire-retail, step "gate off").
// ============================================================================

/// <summary>What CL_ParseGamestate yields for the cgame.</summary>
internal readonly record struct T6WireGamestate(string[] Configstrings, int ServerCommandSequence, int TransportSequence,
    T6ClientFieldLayout ClientFields);

internal static class T6SnapshotWire
{
    /// <summary>PACKET_BACKUP: the client frames ring of both ends.</summary>
    public const int PacketBackup = 32;
    public const int PacketBackupMask = PacketBackup - 1;
    public const byte SvcGamestate = 1, SvcConfigstring = 2, SvcServerCommand = 10, SvcSnapshot = 12, SvcEof = 14;
    /// <summary>The first byte of the NOT RETAIL extension block.</summary>
    public const byte ExtensionMarker = 0xE1;
    /// <summary>MSG buffer of one message (retail 0x10000 plus the fragments; the port has no fragments yet).</summary>
    public const int MaxMessage = 0x10000;
    /// <summary>Netchan FRAGMENT_SIZE (1232, single source: T6Netchan.FragmentSize): a larger (compressed) message is sent in pieces of this size and reassembled by the receiver.</summary>
    public const int FragmentSize = T6Netchan.FragmentSize;

    /// <summary>
    /// SV_SendMessageToClient 00698340 + SV_Netchan_Transmit + CL_ParseServerMessage 004e8000 over the loopback: the first 4 bytes (the
    /// sequence) travel uncompressed, the rest is MSG_WriteBitsCompress-ed, cut into FragmentSize pieces, put together again and
    /// MSG_ReadBitsCompress-ed. MSG_ReadBitsCompress has no output length: it decodes until the bits run out, so the up to 7 padding
    /// bits of the last byte can decode into a few extra trailing symbols; retail ignores everything after svc_EOF and so does the
    /// receiver (it is given the real length). Returns the compressed length (with the 4 header bytes); <paramref name="received"/>
    /// holds the expanded message (needs MaxMessage + 32 bytes, wire needs MaxMessage + 8).
    /// </summary>
    internal static int Roundtrip(ReadOnlySpan<byte> raw, byte[] wire, byte[] received, out int fragments)
    {
        if (raw.Length > MaxMessage) throw new InvalidOperationException("snapshot wire: the message is " + raw.Length + " bytes, retail msg_t holds " + MaxMessage);
        raw[..4].CopyTo(wire);
        int packed = 4 + T6MsgHuffman.Compress(raw[4..], wire.AsSpan(4));
        fragments = (packed + FragmentSize - 1) / FragmentSize;
        received.AsSpan(0, 4).Fill(0);
        raw[..4].CopyTo(received);
        // netchan: the receiver gets the pieces in order and appends them (reassembly buffer is the expanded message area end)
        int expanded = T6MsgHuffman.Decompress(wire.AsSpan(4, packed - 4), received.AsSpan(4));
        if (expanded < raw.Length - 4 || !received.AsSpan(4, raw.Length - 4).SequenceEqual(raw[4..]))
            throw new InvalidDataException("snapshot wire: the Huffman pass did not return the message");
        return packed;
    }

    /// <summary>Whether a new listen host sends through the serializing loopback. Default ON (the retail byte path); the old
    /// record loopback stays reachable with T6_NET_SERIALIZE=0.</summary>
    internal static readonly bool SerializeDefault = true;
    internal static readonly bool SerializeEnabled = ReadSwitch();
    internal static readonly T6WireStats Stats = new();

    static bool ReadSwitch()
    {
        string? value = Environment.GetEnvironmentVariable("T6_NET_SERIALIZE");
        return string.IsNullOrEmpty(value) ? SerializeDefault : value != "0";
    }

    internal static int I32(ReadOnlySpan<byte> s, int offset = 0) => BinaryPrimitives.ReadInt32LittleEndian(s[offset..]);

    // ------------------------------------------------------------------ small codings

    internal static void WriteVarint(T6Msg m, int value)
    {
        uint u = (uint)value;
        while (u >= 0x80)
        {
            m.WriteByte((int)(u & 0x7f) | 0x80);
            u >>= 7;
        }
        m.WriteByte((int)u);
    }

    internal static int ReadVarint(T6Msg m)
    {
        uint result = 0;
        for (int shift = 0; shift <= 28; shift += 7)
        {
            int b = m.ReadByte();
            if (b < 0) throw new InvalidDataException("snapshot message: truncated varint");
            result |= (uint)(b & 0x7f) << shift;
            if ((b & 0x80) == 0) return (int)result;
        }
        throw new InvalidDataException("snapshot message: varint too long");
    }

    internal static void WriteString(T6Msg m, string text, ref byte[] scratch)
    {
        int max = Encoding.UTF8.GetMaxByteCount(text.Length);
        if (scratch.Length < max) scratch = new byte[Math.Max(max, scratch.Length * 2)];
        int n = Encoding.UTF8.GetBytes(text.AsSpan(), scratch.AsSpan());
        if (scratch.AsSpan(0, n).IndexOf((byte)0) >= 0) throw new InvalidDataException("snapshot message: a string holds a NUL");
        m.WriteData(scratch.AsSpan(0, n));
        m.WriteByte(0);
    }

    internal static string ReadString(T6Msg m)
    {
        int start = m.ReadCount;
        int end = start < m.CurSize ? Array.IndexOf(m.Data, (byte)0, start, m.CurSize - start) : -1;
        if (end < 0)
        {
            m.Overflowed = true;
            throw new InvalidDataException("snapshot message: unterminated string");
        }
        m.ReadCount = end + 1;
        return end == start ? "" : Encoding.UTF8.GetString(m.Data, start, end - start);
    }

    /// <summary>NOT RETAIL lane delta: the bytes of <paramref name="cur"/> as (same-as-old run, literal run)* against <paramref name="old"/> at the same offsets.</summary>
    internal static void WriteRunDelta(T6Msg m, ReadOnlySpan<byte> old, ReadOnlySpan<byte> cur)
    {
        WriteVarint(m, cur.Length);
        int pos = 0;
        while (pos < cur.Length)
        {
            int same = 0;
            while (pos + same < cur.Length && pos + same < old.Length && cur[pos + same] == old[pos + same]) ++same;
            WriteVarint(m, same);
            pos += same;
            if (pos >= cur.Length) break;
            int literal = 0;
            while (pos + literal < cur.Length)
            {
                int at = pos + literal;
                if (at + 4 <= cur.Length && at + 4 <= old.Length && cur.Slice(at, 4).SequenceEqual(old.Slice(at, 4))) break;
                ++literal;
            }
            if (literal == 0) literal = 1;
            WriteVarint(m, literal);
            m.WriteData(cur.Slice(pos, literal));
            pos += literal;
        }
    }

    /// <summary>The reader of <see cref="WriteRunDelta"/>: the result is written into <paramref name="dest"/> at <paramref name="at"/>.</summary>
    internal static int ApplyRunDelta(T6Msg m, ReadOnlySpan<byte> old, T6WireFrame.Buf dest, int at)
    {
        int newLength = ReadVarint(m);
        if ((uint)newLength > MaxMessage) throw new InvalidDataException("snapshot message: implausible lane length");
        dest.Ensure(at + newLength);
        Span<byte> d = dest.Data.AsSpan(at, newLength);
        int pos = 0;
        while (pos < newLength)
        {
            int same = ReadVarint(m);
            if (same < 0 || pos + same > newLength || pos + same > old.Length) throw new InvalidDataException("snapshot message: lane delta runs past its source");
            old.Slice(pos, same).CopyTo(d[pos..]);
            pos += same;
            if (pos >= newLength) break;
            int literal = ReadVarint(m);
            if (literal <= 0 || pos + literal > newLength) throw new InvalidDataException("snapshot message: lane delta literal run");
            m.ReadData(d.Slice(pos, literal));
            pos += literal;
        }
        if (m.Overflowed) throw new InvalidDataException("snapshot message: truncated lane delta");
        return newLength;
    }

    // ------------------------------------------------------------------ message kinds

    /// <summary>The svc byte of a raw message (after the 4-byte sequence).</summary>
    internal static int PeekType(byte[] data, int length) => length > 4 ? data[4] : -1;

    // ------------------------------------------------------------------ transport-visible equality (the --compare-transports harness)

    /// <summary>
    /// The first difference between the snapshot the record loopback delivers (<paramref name="raw"/>) and the one the byte
    /// path delivers (<paramref name="wire"/>), or null. "Equal" is the retail criterion per wire-visible member
    /// (MSG_ValuesAreEqual: the client's copy is right when it quantises like the server's); members that are in no netfield
    /// list are not carried by the wire and are only counted in <paramref name="unwired"/> (the coupling G2 must remove).
    /// </summary>
    internal static string? FirstDifference(ServerSnapshot raw, ServerSnapshot wire, T6WireUnwiredCounts? unwired = null, IReadOnlyCollection<int>? deferredEntities = null)
    {
        if (raw.TransportSequence != wire.TransportSequence) return $"TransportSequence {raw.TransportSequence} != {wire.TransportSequence}";
        if (raw.ServerTime != wire.ServerTime) return $"ServerTime {raw.ServerTime} != {wire.ServerTime}";
        if (raw.TimeDelta != wire.TimeDelta) return $"TimeDelta {raw.TimeDelta} != {wire.TimeDelta}";
        if (raw.SnapFlags != wire.SnapFlags) return $"SnapFlags {raw.SnapFlags} != {wire.SnapFlags}";
        if (raw.ServerCommandSequence != wire.ServerCommandSequence) return $"ServerCommandSequence {raw.ServerCommandSequence} != {wire.ServerCommandSequence}";
        if (PlayerStateDifference(raw.PlayerState, wire.PlayerState) is { } ps) return "playerState: " + ps;
        unwired?.AddPlayerState(UnwiredBytes(T6NetFields.PlayerState.Fields, PlayerStateWiredRanges, raw.PlayerState, wire.PlayerState));
        if (FieldsDifference(T6NetFields.MatchState.Fields, raw.MatchState, wire.MatchState) is { } ms) return "matchState: " + ms;
        if (raw.ClientStates.Count != wire.ClientStates.Count) return $"client count {raw.ClientStates.Count} != {wire.ClientStates.Count}";
        for (int i = 0; i < raw.ClientStates.Count; ++i)
        {
            if (FieldsDifference(T6NetFields.ClientState.Fields, raw.ClientStates[i], wire.ClientStates[i]) is { } cs)
                return $"clientState[{i}]: {cs}";
            unwired?.AddClient(UnwiredBytes(T6NetFields.ClientState.Fields, [], raw.ClientStates[i], wire.ClientStates[i]));
        }
        bool rawHas = raw.Extensions.TryGetValue(T6ServerGame.MovementEntityStateExtension, out byte[]? rawEntities);
        bool wireHas = wire.Extensions.TryGetValue(T6ServerGame.MovementEntityStateExtension, out byte[]? wireEntities);
        if (rawHas != wireHas) return $"entity extension present {rawHas} != {wireHas}";
        if (rawHas && EntitiesDifference(rawEntities!, wireEntities!, unwired, deferredEntities) is { } es) return "entities: " + es;
        rawHas = raw.Extensions.TryGetValue(T6ServerGame.ActorStateExtension, out byte[]? rawActors);
        wireHas = wire.Extensions.TryGetValue(T6ServerGame.ActorStateExtension, out byte[]? wireActors);
        if (rawHas != wireHas) return $"actor extension present {rawHas} != {wireHas}";
        if (rawHas && ActorsDifference(rawActors!, wireActors!) is { } acs) return "actors: " + acs;
        foreach (var (id, blob) in raw.Extensions)
        {
            if (id is T6ServerGame.MovementEntityStateExtension or T6ServerGame.ActorStateExtension) continue;
            if (!wire.Extensions.TryGetValue(id, out byte[]? other)) return $"extension '{id}' missing on the wire side";
            if (!blob.AsSpan().SequenceEqual(other))
            {
                int at = blob.AsSpan().CommonPrefixLength(other);
                return $"extension '{id}' differs at byte {at} (lengths {blob.Length} / {other.Length})";
            }
        }
        foreach (string id in wire.Extensions.Keys)
            if (!raw.Extensions.ContainsKey(id)) return $"extension '{id}' only on the wire side";
        return null;
    }

    static string? FieldsDifference(T6NetField[] fields, ReadOnlySpan<byte> raw, ReadOnlySpan<byte> wire, byte skipHint = 255)
    {
        foreach (var f in fields)
        {
            if (f.Hint == skipHint) continue;
            if (raw.Slice(f.Offset, f.Size).SequenceEqual(wire.Slice(f.Offset, f.Size))) continue;
            if (T6MsgDelta.ValuesAreEqual(f.Bits, f.Size, raw[f.Offset..], wire[f.Offset..])) continue;
            return $"{f.Name} (bits {f.Bits}) raw {Convert.ToHexString(raw.Slice(f.Offset, f.Size))} wire {Convert.ToHexString(wire.Slice(f.Offset, f.Size))}";
        }
        return null;
    }

    /// <summary>The playerState members MSG_WriteDeltaPlayerstate codes outside its field list.</summary>
    static readonly (int Offset, int Length)[] PlayerStateExtraRanges =
    [
        (GL.playerState_s.stats, 16),
        (GL.playerState_s.heldWeapons, 15 * GL.PlayerHeldWeapon.Size),
        (GL.playerState_s.ammoNotInClip, 120),
    ];

    /// <summary>Every playerState byte range the wire carries (the list's members plus the parts coded outside it).</summary>
    static readonly (int Offset, int Length)[] PlayerStateWiredRanges =
    [
        (GL.playerState_s.stats, 16),
        (GL.playerState_s.heldWeapons, 15 * GL.PlayerHeldWeapon.Size),
        (GL.playerState_s.ammoNotInClip, 120),
        (GL.playerState_s.objective, 32 * GL.objective_t.Size),
        (GL.playerState_s.hud, 62 * GL.hudelem_s.Size),
    ];

    static string? PlayerStateDifference(byte[] raw, byte[] wire)
    {
        // the vehicle group (hint 6) is not sent while no vehicle is attached (vehicleState.entity 1023), so the client keeps its old copy: nothing reads it then
        bool noVehicle = I32(raw, GL.playerState_s.vehicleState + GL.PlayerVehicleState.entity) == 1023 && I32(wire, GL.playerState_s.vehicleState + GL.PlayerVehicleState.entity) == 1023;
        if (FieldsDifference(T6NetFields.PlayerState.Fields, raw, wire, noVehicle ? (byte)6 : (byte)255) is { } f) return f;
        foreach (var (offset, length) in PlayerStateExtraRanges)
            if (!raw.AsSpan(offset, length).SequenceEqual(wire.AsSpan(offset, length)))
                return $"bytes at +{offset} ({length}) differ";
        for (int i = 0; i < 32; ++i)
        {
            int o = GL.playerState_s.objective + i * GL.objective_t.Size;
            if (I32(raw, o) != I32(wire, o)) return $"objective {i} state";
            if (FieldsDifference(T6NetFields.Objective.Fields, raw.AsSpan(o, GL.objective_t.Size), wire.AsSpan(o, GL.objective_t.Size)) is { } of)
                return $"objective {i}: {of}";
        }
        foreach (int arrayOffset in new[] { GL.playerState_s.hud, GL.playerState_s.hud + 31 * GL.hudelem_s.Size })
            for (int e = 0; e < 31; ++e)
            {
                int o = arrayOffset + e * GL.hudelem_s.Size;
                var r = raw.AsSpan(o, GL.hudelem_s.Size);
                var w = wire.AsSpan(o, GL.hudelem_s.Size);
                if (r[GL.hudelem_s.type] == 0)
                {
                    if (w[GL.hudelem_s.type] != 0) return $"hud element {e} beyond the count is not cleared";
                    continue;
                }
                if (FieldsDifference(T6NetFields.HudElems.Fields, r, w) is { } hf) return $"hud element {e}: {hf}";
            }
        return null;
    }

    static int UnwiredBytes(T6NetField[] fields, (int Offset, int Length)[] extra, ReadOnlySpan<byte> raw, ReadOnlySpan<byte> wire)
    {
        // bytes that differ and lie in no net field (informational: the client reads members the wire does not carry)
        int count = 0;
        Span<bool> covered = raw.Length <= 12288 ? stackalloc bool[raw.Length] : new bool[raw.Length];
        foreach (var f in fields)
            covered.Slice(f.Offset, f.Size).Fill(true);
        foreach (var (offset, length) in extra)
            covered.Slice(offset, length).Fill(true);
        for (int i = 0; i < raw.Length; ++i)
            if (!covered[i] && raw[i] != wire[i]) ++count;
        return count;
    }

    static string? EntitiesDifference(byte[] raw, byte[] wire, T6WireUnwiredCounts? unwired, IReadOnlyCollection<int>? deferred)
    {
        var a = T6MovementEntitySnapshot.Decode(raw);
        var b = T6MovementEntitySnapshot.Decode(wire);
        var byslot = new Dictionary<int, T6MovementEntitySnapshot.State>(b.Length);
        foreach (var s in b) byslot[s.Slot] = s;
        foreach (var s in a)
        {
            if (!byslot.Remove(s.Slot, out var other))
            {
                if (deferred is not null && deferred.Contains(s.Slot)) continue;   // eType changed in place: the sender removes it now and sends it new next snapshot
                return $"entity {s.Slot} missing on the wire side";
            }
            if (s.Generation != other.Generation) return $"entity {s.Slot} generation {s.Generation} != {other.Generation}";
            short eType = BinaryPrimitives.ReadInt16LittleEndian(s.Image.AsSpan(GL.entityState_s.eType));
            T6NetFieldList list = T6MsgDelta.EntityListForEType(eType);
            if (BinaryPrimitives.ReadInt16LittleEndian(other.Image.AsSpan(GL.entityState_s.eType)) != eType) return $"entity {s.Slot} eType differs";
            if (FieldsDifference(list.Fields, s.Image, other.Image) is { } d) return $"entity {s.Slot} (eType {eType}): {d}";
            unwired?.AddEntity(UnwiredBytes(list.Fields, [], s.Image, other.Image));
        }
        foreach (var rest in byslot.Keys) return $"entity {rest} only on the wire side";
        return null;
    }

    static string? ActorsDifference(byte[] raw, byte[] wire)
    {
        if (raw.Length != wire.Length) return $"lengths {raw.Length} != {wire.Length}";
        int count = I32(raw, 0);
        if (count != I32(wire, 0)) return "count";
        for (int i = 0; i < count; ++i)
        {
            int o = 4 + i * T6MsgDelta.ActorStateSize;
            if (FieldsDifference(T6NetFields.ActorState.Fields, raw.AsSpan(o, T6MsgDelta.ActorStateSize), wire.AsSpan(o, T6MsgDelta.ActorStateSize)) is { } d)
                return $"actor {i}: {d}";
        }
        return null;
    }
}

/// <summary>Counts of image bytes the wire does not carry (they differ between the record loopback and the byte path).</summary>
internal sealed class T6WireUnwiredCounts
{
    public long PlayerState, Client, Entity;
    public void AddPlayerState(int value) => PlayerState += value;
    public void AddClient(int value) => Client += value;
    public void AddEntity(int value) => Entity += value;
}

/// <summary>One client frame (clientSnapshot_t): the decoded state of a snapshot, kept in the 32-entry ring of both ends.</summary>
internal sealed class T6WireFrame
{
    public const int EntityBytes = GL.entityState_s.Size;
    public const int MaxClients = T6GameMemory.MAX_CLIENTS;
    public const int MaxActors = 32;

    /// <summary>The sequence number the frame holds (-1: empty).</summary>
    public int MessageNum = -1;
    public int ServerTime, TimeDelta, SnapFlags, ServerCommandSequence;
    public readonly byte[] Ps = new byte[GL.playerState_s.Size];
    public readonly byte[] Match = new byte[GL.MatchState.Size];
    public int ClientCount;
    public readonly byte[][] Clients = MakeImages(MaxClients, GL.clientState_s.Size);
    public int ActorCount;
    public readonly byte[][] Actors = MakeImages(MaxActors, T6MsgDelta.ActorStateSize);
    public bool HasEntities, HasActors;
    public int EntCount;
    public int[] EntNum = new int[InitialEntities];
    public int[] EntGen = new int[InitialEntities];
    public byte[] EntImg = new byte[InitialEntities * EntityBytes];
    // Pools are sized up front so a steady-state frame never allocates: entities 256 of the 1023 slots (growth to the cap only past that),
    // each known lane 16 KB of the 0x10000 message limit (a lane that grows past it, bounded by the message size, grows the buffer once).
    public const int InitialEntities = 256;
    public const int LaneCapacity = 16384;
    public readonly Dictionary<string, Buf> Ext = new(8, StringComparer.Ordinal);

    public T6WireFrame()
    {
        foreach (string id in new[] { T6ServerGame.PlayerPresentationExtension, T6ServerGame.MissileStateExtension, T6ServerGame.GlassStateExtension })
            Ext[id] = new Buf(LaneCapacity);
    }

    static byte[][] MakeImages(int count, int size)
    {
        var images = new byte[count][];
        for (int i = 0; i < count; ++i) images[i] = new byte[size];
        return images;
    }

    /// <summary>A pooled byte buffer of one lane extension.</summary>
    internal sealed class Buf
    {
        public byte[] Data;

        public Buf(int capacity = 0) => Data = capacity == 0 ? [] : new byte[capacity];
        public int Length;
        public bool Present;
        public ReadOnlySpan<byte> Span => Data.AsSpan(0, Length);

        public void Ensure(int capacity)
        {
            if (Data.Length < capacity) Array.Resize(ref Data, (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)Math.Max(capacity, 1024)));
        }

        public void Set(ReadOnlySpan<byte> bytes)
        {
            Ensure(bytes.Length);
            bytes.CopyTo(Data);
            Length = bytes.Length;
            Present = true;
        }
    }

    public void Begin(int messageNum)
    {
        MessageNum = messageNum;
        ClientCount = 0;
        ActorCount = 0;
        EntCount = 0;
        HasEntities = HasActors = false;
        foreach (Buf b in Ext.Values) b.Present = false;
    }

    public void EnsureEntities(int count)
    {
        if (EntNum.Length >= count) return;
        int capacity = Math.Max(count, EntNum.Length * 2);
        Array.Resize(ref EntNum, capacity);
        Array.Resize(ref EntGen, capacity);
        Array.Resize(ref EntImg, capacity * EntityBytes);
    }

    public Span<byte> EntImage(int index) => EntImg.AsSpan(index * EntityBytes, EntityBytes);

    public Buf ExtBuf(string id)
    {
        if (!Ext.TryGetValue(id, out Buf? b)) Ext[id] = b = new Buf();
        return b;
    }

    public Buf? FindExt(string id) => Ext.TryGetValue(id, out Buf? b) && b.Present ? b : null;

    /// <summary>Appends an entity (the receiver's merge loop).</summary>
    public void AppendEntity(int number, int generation, ReadOnlySpan<byte> image)
    {
        EnsureEntities(EntCount + 1);
        EntNum[EntCount] = number;
        EntGen[EntCount] = generation;
        image[..EntityBytes].CopyTo(EntImage(EntCount));
        ++EntCount;
    }

    /// <summary>Parses the movement entity extension blob (T6ServerGame.BuildMovementEntityStates) into the entity arrays.</summary>
    public void LoadEntities(byte[] blob)
    {
        ReadOnlySpan<byte> s = blob;
        if (s.Length < 8 || T6SnapshotWire.I32(s) != 1) throw new InvalidDataException("movement entity extension: unknown version");
        int count = T6SnapshotWire.I32(s, 4);
        if ((uint)count > T6GameMemory.MAX_GENTITIES - 1) throw new InvalidDataException("movement entity extension: bad count");
        EnsureEntities(count);
        int offset = 8;
        bool sorted = true;
        int previous = -1;
        for (int i = 0; i < count; ++i)
        {
            if (offset + 12 + EntityBytes > s.Length) throw new InvalidDataException("movement entity extension: truncated");
            int slot = T6SnapshotWire.I32(s, offset);
            int generation = T6SnapshotWire.I32(s, offset + 4);
            int size = T6SnapshotWire.I32(s, offset + 8);
            if ((uint)slot >= T6GameMemory.MAX_GENTITIES - 1 || size != EntityBytes)
                throw new InvalidDataException("movement entity extension: bad identity");
            ReadOnlySpan<byte> image = s.Slice(offset + 12, EntityBytes);
            if (T6SnapshotWire.I32(image) != slot) throw new InvalidDataException("movement entity extension: image number mismatch");
            if (slot <= previous) sorted = false;
            previous = slot;
            EntNum[i] = slot;
            EntGen[i] = generation;
            image.CopyTo(EntImage(i));
            offset += 12 + EntityBytes;
        }
        if (offset != s.Length) throw new InvalidDataException("movement entity extension: trailing bytes");
        EntCount = count;
        if (!sorted) SortEntities();
        for (int i = 1; i < count; ++i)
            if (EntNum[i] == EntNum[i - 1]) throw new InvalidDataException("movement entity extension: duplicate entity");
        HasEntities = true;
    }

    void SortEntities()
    {
        // The extension builders emit ascending slots; a producer that does not is sorted here (insertion sort, rare path).
        var tmp = new byte[EntityBytes];
        for (int i = 1; i < EntCount; ++i)
        {
            int j = i;
            while (j > 0 && EntNum[j - 1] > EntNum[j])
            {
                (EntNum[j - 1], EntNum[j]) = (EntNum[j], EntNum[j - 1]);
                (EntGen[j - 1], EntGen[j]) = (EntGen[j], EntGen[j - 1]);
                EntImage(j - 1).CopyTo(tmp);
                EntImage(j).CopyTo(EntImage(j - 1));
                tmp.CopyTo(EntImage(j));
                --j;
            }
        }
    }

    /// <summary>Parses the actor extension blob (count, then 100-byte actorState images) into the actor images.</summary>
    public void LoadActors(byte[] blob)
    {
        if (blob.Length < 4) throw new InvalidDataException("actor extension: truncated");
        int count = T6SnapshotWire.I32(blob);
        if ((uint)count > MaxActors || blob.Length != 4 + count * T6MsgDelta.ActorStateSize)
            throw new InvalidDataException("actor extension: bad size");
        int previous = -1;
        for (int i = 0; i < count; ++i)
        {
            blob.AsSpan(4 + i * T6MsgDelta.ActorStateSize, T6MsgDelta.ActorStateSize).CopyTo(Actors[i]);
            int index = T6SnapshotWire.I32(Actors[i]);
            if (index <= previous || index >= MaxActors) throw new InvalidDataException("actor extension: actor indices must ascend below 32");
            previous = index;
        }
        ActorCount = count;
        HasActors = true;
    }

    public int EntityBlobLength => 8 + EntCount * (12 + EntityBytes);

    /// <summary>The t6.movement entity blob into an array of exactly <see cref="EntityBlobLength"/> bytes.</summary>
    public void WriteEntityBlob(byte[] blob)
    {
        BinaryPrimitives.WriteInt32LittleEndian(blob, 1);
        BinaryPrimitives.WriteInt32LittleEndian(blob.AsSpan(4), EntCount);
        int o = 8;
        for (int i = 0; i < EntCount; ++i)
        {
            BinaryPrimitives.WriteInt32LittleEndian(blob.AsSpan(o), EntNum[i]);
            BinaryPrimitives.WriteInt32LittleEndian(blob.AsSpan(o + 4), EntGen[i]);
            BinaryPrimitives.WriteInt32LittleEndian(blob.AsSpan(o + 8), EntityBytes);
            EntImage(i).CopyTo(blob.AsSpan(o + 12));
            o += 12 + EntityBytes;
        }
    }

    public int ActorBlobLength => 4 + ActorCount * T6MsgDelta.ActorStateSize;

    public void WriteActorBlob(byte[] blob)
    {
        BinaryPrimitives.WriteInt32LittleEndian(blob, ActorCount);
        for (int i = 0; i < ActorCount; ++i)
            Actors[i].CopyTo(blob.AsSpan(4 + i * T6MsgDelta.ActorStateSize));
    }

    public byte[] BuildEntityBlob()
    {
        var blob = new byte[EntityBlobLength];
        WriteEntityBlob(blob);
        return blob;
    }

    public byte[] BuildActorBlob()
    {
        var blob = new byte[ActorBlobLength];
        WriteActorBlob(blob);
        return blob;
    }
}

/// <summary>The clientState_s images of a ring snapshot: a fixed pool of arrays and a count, shown as a list.</summary>
internal sealed class T6PooledStates : IReadOnlyList<byte[]>
{
    readonly byte[][] items = new byte[T6WireFrame.MaxClients][];

    public int Count { get; private set; }

    public byte[] this[int index] => (uint)index < (uint)Count ? items[index] : throw new ArgumentOutOfRangeException(nameof(index));

    public void Fill(byte[][] source, int count)
    {
        for (int i = 0; i < count; ++i)
        {
            byte[] image = items[i] ??= new byte[GL.clientState_s.Size];
            source[i].CopyTo(image, 0);
        }
        Count = count;
    }

    public IEnumerator<byte[]> GetEnumerator()
    {
        for (int i = 0; i < Count; ++i) yield return items[i];
    }

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>Record index of a t6.missile-states blob (records keyed by entity number), shared by the encoder and decoder.</summary>
internal sealed class T6WireMissileIndex
{
    // record: slot, generation, size(248), entityState image, valid(1), parentGeneration(4), tagged(1), [8 floats]
    const int Fixed = 12 + GL.entityState_s.Size + 1 + 4 + 1;
    const int TagBytes = 32;

    public int Count;
    public readonly int[] Slot = new int[T6GameMemory.MAX_GENTITIES];
    public readonly int[] Offset = new int[T6GameMemory.MAX_GENTITIES];
    public readonly int[] Length = new int[T6GameMemory.MAX_GENTITIES];
    readonly int[] byStamp = new int[T6GameMemory.MAX_GENTITIES];
    readonly int[] byIndex = new int[T6GameMemory.MAX_GENTITIES];
    int stamp;

    public bool Parse(ReadOnlySpan<byte> blob)
    {
        Count = 0;
        ++stamp;
        if (blob.Length < 8 || T6SnapshotWire.I32(blob) != 2) return false;
        int count = T6SnapshotWire.I32(blob, 4);
        if ((uint)count >= T6GameMemory.MAX_GENTITIES) return false;
        int offset = 8, previous = -1;
        for (int i = 0; i < count; ++i)
        {
            if (offset + Fixed > blob.Length) return false;
            int slot = T6SnapshotWire.I32(blob, offset);
            if ((uint)slot >= T6GameMemory.MAX_GENTITIES || slot <= previous || T6SnapshotWire.I32(blob, offset + 8) != GL.entityState_s.Size) return false;
            byte tagged = blob[offset + Fixed - 1];
            if (tagged > 1) return false;
            int length = Fixed + (tagged != 0 ? TagBytes : 0);
            if (offset + length > blob.Length) return false;
            Slot[i] = slot; Offset[i] = offset; Length[i] = length;
            byStamp[slot] = stamp; byIndex[slot] = i;
            previous = slot;
            offset += length;
        }
        Count = count;
        return offset == blob.Length;
    }

    public int Find(int slot) => (uint)slot < T6GameMemory.MAX_GENTITIES && byStamp[slot] == stamp ? byIndex[slot] : -1;
}

/// <summary>The server end of one client's message stream: frames ring, delta selection, the svc writers.</summary>
internal sealed class T6WireSender
{
    readonly T6WireFrame?[] frames = new T6WireFrame?[T6SnapshotWire.PacketBackup];
    readonly T6SnapshotInfo info = new() { ClientArchive = false };
    readonly T6Msg msg = new();
    readonly byte[] zeroEntity = new byte[T6WireFrame.EntityBytes];
    readonly T6WireMissileIndex missileNew = new(), missileOld = new();
    byte[] stringScratch = new byte[256];

    public T6WireSender()
    {
        for (int i = 0; i < frames.Length; ++i) frames[i] = new T6WireFrame();     // the whole ring is allocated up front
    }
    int lastSent = -1, commandSequence;

    /// <summary>The raw message the last Encode* produced.</summary>
    public readonly byte[] Buffer = new byte[T6SnapshotWire.MaxMessage];
    public int Length { get; private set; }
    /// <summary>Bytes written to the message under construction (SV_UpdateServerCommandsToClient_PreventOverflow 00697e60 stops at the size it is given).</summary>
    public int CurrentSize => msg.CurSize;
    /// <summary>Last message number the client acknowledged (client_t.deltaMessage); -1 = none.</summary>
    public int Ack = -1;
    /// <summary>The deltaNum of the last snapshot (0 = a full snapshot).</summary>
    public int LastDeltaNum { get; private set; }
    /// <summary>Bit positions where each section of the last snapshot ended: header, matchState, playerState, entities, clients, actors, svc_EOF, extension block.</summary>
    public readonly int[] SectionEnds = new int[8];
    /// <summary>The extension lanes of the last snapshot message: id, raw blob bytes and the bytes the lane took in the message (before Huffman).</summary>
    public readonly List<(string Id, int Raw, int Encoded)> LaneSizes = new(8);

    /// <summary>The message carried no snapshot: its sizes say nothing.</summary>
    public void ClearSizes()
    {
        Array.Clear(SectionEnds);
        LaneSizes.Clear();
    }

    /// <summary>The snapshot of the last message went out: its lane sizes join the global per-lane statistics (a discarded snapshot's do not).</summary>
    public void CommitLaneStats()
    {
        foreach (var (id, raw, encoded) in LaneSizes) T6SnapshotWire.Stats.RecordLane(id, raw, encoded);
    }

    /// <summary>A one-line size breakdown of the last snapshot message (sections in bytes, then each extension lane): the overflow warning's detail.</summary>
    public string DescribeSizes()
    {
        if (SectionEnds[0] == 0) return "no snapshot sections (a message without a snapshot)";
        var sb = new StringBuilder("sections:");
        int previous = 0;
        string[] names = ["head(message header+gamestate+commands+snapshot header)", "matchState", "playerState", "entities", "clients", "actors", "eof", "extensions"];
        for (int i = 0; i < SectionEnds.Length; ++i)
        {
            if (SectionEnds[i] == 0) break;
            sb.Append(' ').Append(names[i]).Append('=').Append((SectionEnds[i] - previous + 7) / 8);
            previous = SectionEnds[i];
        }
        foreach (var (id, raw, encoded) in LaneSizes) sb.Append(" lane ").Append(id).Append(" raw=").Append(raw).Append(" message=").Append(encoded);
        return sb.ToString();
    }
    /// <summary>Entity numbers whose in-place eType change was held back in the last snapshot (see DeferTypeChanges).</summary>
    public readonly List<int> Deferred = new(64);

    /// <summary>A new connection / gamestate: no frame is valid, commands count from <paramref name="serverCommandSequence"/>.</summary>
    public void Reset(int serverCommandSequence)
    {
        foreach (T6WireFrame? f in frames) if (f is not null) f.MessageNum = -1;
        Ack = -1;
        lastSent = -1;
        commandSequence = serverCommandSequence;
    }

    /// <summary>
    /// SV_BeginClientSnapshot 006984c0: starts a message with its first long (retail: client_t.lastClientCommand, the newest client command
    /// the server has executed, which the client takes as clc.reliableAcknowledge). The task A3 layout is: this header, the optional
    /// gamestate section, SV_UpdateServerCommandsToClient's svc_serverCommand entries, then the snapshot (or svc_EOF).
    /// </summary>
    public void BeginMessage(int firstLong)
    {
        msg.Init(Buffer, T6SnapshotWire.MaxMessage);
        msg.WriteLong(firstLong);
        Length = msg.CurSize;
    }

    /// <summary>SV_UpdateServerCommandsToClient 00697cf0, one entry: svc_serverCommand, the command's sequence, the string.</summary>
    public void AppendServerCommand(int sequence, string text)
    {
        msg.WriteByte(T6SnapshotWire.SvcServerCommand);
        msg.WriteLong(sequence);
        T6SnapshotWire.WriteString(msg, text, ref stringScratch);
    }

    /// <summary>The svc_EOF that ends a message without a snapshot (SV_EndClientSnapshot 00698580), then the finished length.</summary>
    public int EndMessage()
    {
        msg.WriteByte(T6SnapshotWire.SvcEof);
        return Finish();
    }

    /// <summary>The finished length of a message whose last section wrote its own svc_EOF (a snapshot).</summary>
    public int FinishMessage() => Finish();

    /// <summary>The svc_EOF of a message without a snapshot, for a caller that handles the overflow itself.</summary>
    public void AppendEof() => msg.WriteByte(T6SnapshotWire.SvcEof);

    /// <summary>False when the message overflowed (msg_t.overflowed); else <see cref="Length"/> is its finished length.</summary>
    public bool TryFinishMessage()
    {
        if (msg.Overflowed) return false;
        Length = msg.CurSize;
        return true;
    }

    /// <summary>The snapshot appended as message <paramref name="sequence"/> is not sent: its frame is no delta base. A client
    /// that acknowledges that message number therefore gets a full snapshot (retail: its clc_moveNoDelta, because
    /// cl.snap.messageNum is not clc.serverMessageSequence). Older acknowledged frames stay valid.</summary>
    public void DiscardSnapshot(int sequence)
    {
        if (frames[sequence & T6SnapshotWire.PacketBackupMask] is { } f && f.MessageNum == sequence) f.MessageNum = -1;
    }

    public int EncodeGamestate(IReadOnlyList<string> configstrings, int serverCommandSequence, int transportSequence, T6ClientFieldLayout layout)
    {
        Reset(serverCommandSequence);
        BeginMessage(transportSequence);
        AppendGamestate(configstrings, serverCommandSequence, transportSequence, layout);
        msg.WriteByte(T6SnapshotWire.SvcEof);
        return Finish();
    }

    /// <summary>
    /// The svc_gamestate section of SV_SendClientGameState 006891b0 (no svc_EOF: the message that carries it ends it). Does NOT reset the
    /// delta state: a resent gamestate must not make the next snapshot a full one. <paramref name="id"/> identifies the gamestate to the
    /// receiver (it processes each id once); NOT RETAIL: retail's client echoes the server id for this.
    /// </summary>
    public void AppendGamestate(IReadOnlyList<string> configstrings, int serverCommandSequence, int id, T6ClientFieldLayout layout)
    {
        msg.WriteByte(T6SnapshotWire.SvcGamestate);
        msg.WriteLong(serverCommandSequence);                       // clc.serverCommandSequence (client_t.reliableSequence)
        msg.WriteLong(unchecked((int)layout.Hash));                 // BG_GetClientFieldsHash
        msg.WriteLong(unchecked((int)layout.HighestVersion));       // BG_GetClientFieldsHighestVersionUsed
        msg.WriteByte(T6SnapshotWire.SvcConfigstring);
        msg.WriteShort(configstrings.Count);                        // NOT RETAIL: plain (index, string) list instead of SV_WriteConfigStrings' coding
        for (int i = 0; i < configstrings.Count; ++i)
        {
            string text = configstrings[i] ?? "";
            if (text.Length == 0) continue;
            msg.WriteShort(i);
            T6SnapshotWire.WriteString(msg, text, ref stringScratch);
        }
        msg.WriteShort(-1);
        msg.WriteLong(id);                                          // NOT RETAIL: the gamestate's id (the receiver's once-per-gamestate key)
    }

    public int EncodeServerCommand(string text)
    {
        msg.Init(Buffer, T6SnapshotWire.MaxMessage);
        msg.WriteLong(0);                                           // no packet of its own: reliable commands ride with the next packet in retail
        msg.WriteByte(T6SnapshotWire.SvcServerCommand);
        msg.WriteLong(++commandSequence);                           // SV_UpdateServerCommandsToClient: svc_serverCommand, sequence, string
        T6SnapshotWire.WriteString(msg, text, ref stringScratch);
        return Finish();
    }

    int Finish()
    {
        if (msg.Overflowed) throw new InvalidOperationException("snapshot wire: the message overflowed " + T6SnapshotWire.MaxMessage + " bytes");
        return Length = msg.CurSize;
    }

    /// <summary>A snapshot message on its own: the header long is the message sequence (the form the unit tests of the framing use).</summary>
    public int EncodeSnapshot(ServerSnapshot s)
    {
        BeginMessage(s.TransportSequence);
        AppendSnapshot(s);
        return Finish();
    }

    /// <summary>
    /// SV_WriteSnapshotToClient 0069be60: the svc_snapshot section (with its own svc_EOF and the NOT RETAIL extension block) appended
    /// to the message begun by <see cref="BeginMessage"/>. The message number <c>s.TransportSequence</c> is the delta frame's key.
    /// </summary>
    public void AppendSnapshot(ServerSnapshot s)
    {
        int seq = s.TransportSequence;
        if (seq <= lastSent)
        {
            // the sequence restarted (a reconnect without a gamestate): no frame of the old stream is a valid delta
            foreach (T6WireFrame? old0 in frames) if (old0 is not null) old0.MessageNum = -1;
            Ack = -1;
        }
        lastSent = seq;
        T6WireFrame f = frames[seq & T6SnapshotWire.PacketBackupMask] ??= new T6WireFrame();
        ClearSizes();
        f.Begin(seq);
        Load(f, s);

        T6WireFrame? delta = null;
        int deltaNum = 0;
        // SV_WriteSnapshotToClient: no delta when none was acked or the acked frame fell out of the PACKET_BACKUP window.
        if (Ack >= 0 && seq - Ack > 0 && seq - Ack < T6SnapshotWire.PacketBackup - 1)
        {
            T6WireFrame? candidate = frames[Ack & T6SnapshotWire.PacketBackupMask];
            if (candidate is not null && candidate.MessageNum == Ack)
            {
                delta = candidate;
                deltaNum = seq - Ack;
            }
        }
        LastDeltaNum = deltaNum;
        Deferred.Clear();
        if (delta is not null) DeferTypeChanges(delta, f);
        info.FromBaseline = false;
        info.Archived = false;
        info.PacketIsDelta = delta is not null;
        info.EntJustUnlinked = false;
        info.EntNeverChanges = false;       // NOT RETAIL: no svs.noDeltaEntities baseline list, so no entity is exempt from deltas
        info.ClientArchive = false;         // NOT RETAIL: origin / velocity / vehicle always sent (no uplink prediction record yet)
        int time = s.ServerTime;

        msg.WriteByte(T6SnapshotWire.SvcSnapshot);
        msg.WriteLong(s.ServerTime);
        msg.WriteLong(s.ServerTime);                                // physicsTime: NOT RETAIL, the port has one clock
        msg.WriteByte(deltaNum);
        if ((uint)s.SnapFlags > 0xff) throw new InvalidOperationException("snapshot wire: snapFlags " + s.SnapFlags + " does not fit the header byte");
        msg.WriteByte(s.SnapFlags);

        SectionEnds[0] = msg.BitPosition;                   // header: 4 + 1 + 4 + 4 + 1 + 1 bytes
        msg.LastEntityRef = -1;
        msg.WriteBit(delta is not null);
        T6MsgDelta.WriteDeltaMatchState(info, msg, time, delta is null ? ReadOnlySpan<byte>.Empty : delta.Match, f.Match);
        SectionEnds[1] = msg.BitPosition;                   // matchState
        msg.LastEntityRef = -1;
        msg.WriteBit(delta is not null);
        T6MsgDelta.WriteDeltaPlayerState(info, msg, time, delta is null ? ReadOnlySpan<byte>.Empty : delta.Ps, f.Ps);
        SectionEnds[2] = msg.BitPosition;                   // playerState
        EmitEntities(delta, f, time);
        SectionEnds[3] = msg.BitPosition;                   // entities
        EmitClients(delta, f, time);
        SectionEnds[4] = msg.BitPosition;                   // clients
        EmitActors(delta, f, time);
        SectionEnds[5] = msg.BitPosition;                   // actors
        msg.WriteByte(T6SnapshotWire.SvcEof);
        SectionEnds[6] = msg.BitPosition;                   // svc_EOF (byte)
        WriteExtensionBlock(s, delta, f);
        SectionEnds[7] = msg.BitPosition;                   // NOT RETAIL extension block
    }

    void Load(T6WireFrame f, ServerSnapshot s)
    {
        if (s.PlayerState.Length != GL.playerState_s.Size) throw new InvalidDataException($"snapshot wire: playerState image is {s.PlayerState.Length} bytes");
        if (s.MatchState.Length != GL.MatchState.Size) throw new InvalidDataException($"snapshot wire: matchState image is {s.MatchState.Length} bytes");
        f.ServerTime = s.ServerTime; f.TimeDelta = s.TimeDelta; f.SnapFlags = s.SnapFlags; f.ServerCommandSequence = s.ServerCommandSequence;
        s.PlayerState.CopyTo(f.Ps, 0);
        s.MatchState.CopyTo(f.Match, 0);
        if (s.ClientStates.Count > T6WireFrame.MaxClients) throw new InvalidDataException("snapshot wire: too many client states");
        int previous = -1;
        for (int i = 0; i < s.ClientStates.Count; ++i)
        {
            byte[] image = s.ClientStates[i];
            if (image.Length != GL.clientState_s.Size) throw new InvalidDataException("snapshot wire: clientState image size");
            int index = T6SnapshotWire.I32(image);
            // SV_EmitPacketClients merges by ascending clientIndex
            if (index <= previous || index >= 32) throw new InvalidDataException("snapshot wire: client states must ascend by clientIndex below 32 (got " + index + " after " + previous + ")");
            previous = index;
            image.CopyTo(f.Clients[i], 0);
        }
        f.ClientCount = s.ClientStates.Count;
        // a concrete Dictionary enumerates without allocating (the interface enumerator is boxed)
        if (s.Extensions is Dictionary<string, byte[]> concrete)
        {
            foreach (var (id, blob) in concrete) LoadLane(f, id, blob);
        }
        else
        {
            foreach (var (id, blob) in s.Extensions) LoadLane(f, id, blob);
        }
    }

    static void LoadLane(T6WireFrame f, string id, byte[] blob)
    {
        if (id == T6ServerGame.MovementEntityStateExtension) f.LoadEntities(blob);
        else if (id == T6ServerGame.ActorStateExtension) f.LoadActors(blob);
        else
        {
            if (id.Length > 255 || id.Length == 0) throw new InvalidDataException("snapshot wire: extension id length");
            f.ExtBuf(id).Set(blob);
        }
    }

    /// <summary>
    /// NOT RETAIL: an entity whose eType changed in place (same number, different type) is removed now and sent as a new entity in the
    /// next snapshot. The delta coding codes origin-type members relative to the OLD member bytes and the reader clears the entity on a
    /// type change, so the old bytes the server holds (another type's members) and the client's copy cannot be relied on to agree
    /// (retail has the same hazard; it rarely changes a live entity's type). Sending the removal first makes the next delta start from
    /// the zero baseline on both ends. <see cref="Deferred"/> lists the entity numbers held back in the last snapshot.
    /// RETAIL EVIDENCE (checked, no handling exists): SV_EmitPacketEntities 0069b9f0 merges the old and new lists by entity number only and
    /// calls MSG_WriteEntity with the old image as "from" (CIL_library/source_part125.cpp:2649); MSG_WriteEntity 00681510 only picks the list
    /// of to-&gt;eType (MSG_WriteEntityDeltaForEType 0067eab0) and MSG_WriteEntityDelta 00681170 builds its changed mask with
    /// MSG_ShouldSendEntityField(from, to) at the same offsets (Game/Server/src/ServerCore/sv_msg_write_mp.cpp:319-506); nothing compares
    /// from-&gt;eType with to-&gt;eType or substitutes a zero / baseline "from". Only the reader (MSG_ReadDeltaEntityStruct 00675e90) clears
    /// on a type change, so a writer/reader base mismatch is possible in retail and this deferral is a port safeguard.
    /// </summary>
    void DeferTypeChanges(T6WireFrame old, T6WireFrame f)
    {
        int oi = 0, write = 0;
        for (int ni = 0; ni < f.EntCount; ++ni)
        {
            int number = f.EntNum[ni];
            while (oi < old.EntCount && old.EntNum[oi] < number) ++oi;
            if (oi < old.EntCount && old.EntNum[oi] == number &&
                BinaryPrimitives.ReadInt16LittleEndian(old.EntImage(oi)[GL.entityState_s.eType..]) !=
                BinaryPrimitives.ReadInt16LittleEndian(f.EntImage(ni)[GL.entityState_s.eType..]))
            {
                Deferred.Add(number);
                continue;
            }
            if (write != ni)
            {
                f.EntNum[write] = f.EntNum[ni];
                f.EntGen[write] = f.EntGen[ni];
                f.EntImage(ni).CopyTo(f.EntImage(write));
            }
            ++write;
        }
        f.EntCount = write;
    }

    // SV_EmitPacketEntities 0069b9f0: merge of the delta frame's entity list and the new list, ascending by entity number.
    void EmitEntities(T6WireFrame? old, T6WireFrame f, int time)
    {
        msg.LastEntityRef = -1;
        int oc = old?.EntCount ?? 0, nc = f.EntCount, oi = 0, ni = 0;
        while (true)
        {
            int on = oi < oc ? old!.EntNum[oi] : 9999;
            int nn = ni < nc ? f.EntNum[ni] : 9999;
            if (on == 9999 && nn == 9999) break;
            if (on == nn)
            {
                T6MsgDelta.WriteEntity(info, msg, time, old!.EntImage(oi), f.EntImage(ni), false);
                ++oi; ++ni;
            }
            else if (on < nn)
            {
                // gone from the new frame: the removal (retail skips it for an entNeverChanges entity; NOT RETAIL here)
                T6MsgDelta.WriteEntity(info, msg, time, old!.EntImage(oi), ReadOnlySpan<byte>.Empty, true);
                ++oi;
            }
            else
            {
                // new to the client: delta from a zero image carrying the number, forced, FromBaseline
                Array.Clear(zeroEntity);
                BinaryPrimitives.WriteInt32LittleEndian(zeroEntity, nn);
                info.FromBaseline = true;
                T6MsgDelta.WriteEntity(info, msg, time, zeroEntity, f.EntImage(ni), true);
                info.FromBaseline = false;
                ++ni;
            }
        }
        T6MsgDelta.WriteEntityEnd(msg);
    }

    // SV_EmitPacketClients 006979b0
    void EmitClients(T6WireFrame? old, T6WireFrame f, int time)
    {
        msg.LastEntityRef = -1;
        int oc = old?.ClientCount ?? 0, nc = f.ClientCount, oi = 0, ni = 0;
        while (oi < oc || ni < nc)
        {
            int on = oi < oc ? T6SnapshotWire.I32(old!.Clients[oi]) : 9999;
            int nn = ni < nc ? T6SnapshotWire.I32(f.Clients[ni]) : 9999;
            if (on == nn)
            {
                T6MsgDelta.WriteDeltaClient(info, msg, time, old!.Clients[oi], f.Clients[ni], false);
                ++oi; ++ni;
            }
            else if (nn < on)
            {
                T6MsgDelta.WriteDeltaClient(info, msg, time, ReadOnlySpan<byte>.Empty, f.Clients[ni], true);
                ++ni;
            }
            else
            {
                T6MsgDelta.WriteDeltaClient(info, msg, time, old!.Clients[oi], ReadOnlySpan<byte>.Empty, true);
                ++oi;
            }
        }
        msg.WriteBit0();
    }

    // SV_EmitPacketActors 00697ba0
    void EmitActors(T6WireFrame? old, T6WireFrame f, int time)
    {
        msg.LastEntityRef = -1;
        int oc = old?.ActorCount ?? 0, nc = f.ActorCount, oi = 0, ni = 0;
        while (oi < oc || ni < nc)
        {
            int on = oi < oc ? T6SnapshotWire.I32(old!.Actors[oi]) : 9999;
            int nn = ni < nc ? T6SnapshotWire.I32(f.Actors[ni]) : 9999;
            if (on == nn)
            {
                T6MsgDelta.WriteDeltaActor(info, msg, time, old!.Actors[oi], f.Actors[ni], false);
                ++oi; ++ni;
            }
            else if (nn < on)
            {
                T6MsgDelta.WriteDeltaActor(info, msg, time, ReadOnlySpan<byte>.Empty, f.Actors[ni], true);
                ++ni;
            }
            else
            {
                T6MsgDelta.WriteDeltaActor(info, msg, time, old!.Actors[oi], ReadOnlySpan<byte>.Empty, true);
                ++oi;
            }
        }
        msg.WriteBit0();
    }

    // NOT RETAIL: everything the retail snapshot has no form for.
    void WriteExtensionBlock(ServerSnapshot s, T6WireFrame? old, T6WireFrame f)
    {
        msg.WriteByte(T6SnapshotWire.ExtensionMarker);
        // bit 4: the writer suppressed viewangles (retail never sends them for a normal live player); the client fills its own
        bool viewAnglesSuppressed = T6MsgDelta.PsViewAnglesSuppressed(info, f.Ps, old is null ? ReadOnlySpan<byte>.Empty : old.Ps);
        msg.WriteByte((f.HasEntities ? 1 : 0) | (f.HasActors ? 2 : 0) | (viewAnglesSuppressed ? 4 : 0));
        msg.WriteLong(s.TimeDelta);
        msg.WriteLong(s.ServerCommandSequence);

        // entity generations (gentity_t.useCount): only those that are new or changed against the delta frame
        int countAt = msg.CurSize;
        msg.WriteShort(0);
        int generations = 0, oi = 0, oc = old?.EntCount ?? 0;
        for (int ni = 0; ni < f.EntCount; ++ni)
        {
            int num = f.EntNum[ni];
            while (oi < oc && old!.EntNum[oi] < num) ++oi;
            bool had = oi < oc && old!.EntNum[oi] == num;
            if (had && old!.EntGen[oi] == f.EntGen[ni]) continue;
            msg.WriteShort(num);
            msg.WriteLong(f.EntGen[ni]);
            ++generations;
        }
        if (!msg.Overflowed) BinaryPrimitives.WriteInt16LittleEndian(Buffer.AsSpan(countAt), (short)generations);

        LaneSizes.Clear();
        int lanes = s.Extensions.Count;
        if (s.Extensions.ContainsKey(T6ServerGame.MovementEntityStateExtension)) --lanes;
        if (s.Extensions.ContainsKey(T6ServerGame.ActorStateExtension)) --lanes;
        msg.WriteByte(lanes);
        if (s.Extensions is Dictionary<string, byte[]> concrete)
        {
            foreach (var (id, blob) in concrete) WriteLane(old, id, blob);
        }
        else
        {
            foreach (var (id, blob) in s.Extensions) WriteLane(old, id, blob);
        }
    }

    void WriteLane(T6WireFrame? old, string id, byte[] blob)
    {
        {
            if (id == T6ServerGame.MovementEntityStateExtension || id == T6ServerGame.ActorStateExtension) return;
            msg.WriteByte(id.Length);
            for (int i = 0; i < id.Length; ++i)
            {
                if (id[i] > 127) throw new InvalidDataException("snapshot wire: extension ids are ASCII");
                msg.WriteByte(id[i]);
            }
            int laneStart = msg.CurSize;
            WriteLaneBody(old, id, blob);
            int encoded = msg.CurSize - laneStart;
            LaneSizes.Add((id, blob.Length, encoded));
        }
    }

    void WriteLaneBody(T6WireFrame? old, string id, byte[] blob)
    {
        {
            T6WireFrame.Buf? before = old?.FindExt(id);
            if (before is not null && before.Span.SequenceEqual(blob))
                msg.WriteByte(0);                                   // unchanged against the delta frame
            else if (id == T6ServerGame.MissileStateExtension && TryWriteMissileDelta(before, blob))
            {
            }
            else if (before is not null)
            {
                msg.WriteByte(2);                                   // opaque run delta against the same lane of the delta frame
                T6SnapshotWire.WriteRunDelta(msg, before.Span, blob);
            }
            else
            {
                msg.WriteByte(1);                                   // full lane
                T6SnapshotWire.WriteVarint(msg, blob.Length);
                msg.WriteData(blob);
            }
        }
    }

    /// <summary>NOT RETAIL: t6.missile-states as per-entity records keyed by entity number against the delta frame's records.</summary>
    bool TryWriteMissileDelta(T6WireFrame.Buf? before, byte[] blob)
    {
        if (!missileNew.Parse(blob)) return false;
        ReadOnlySpan<byte> oldBlob = before is null ? default : before.Span;
        bool haveOld = before is not null && missileOld.Parse(oldBlob);
        msg.WriteByte(3);
        T6SnapshotWire.WriteVarint(msg, missileNew.Count);
        for (int i = 0; i < missileNew.Count; ++i)
        {
            int slot = missileNew.Slot[i];
            ReadOnlySpan<byte> record = blob.AsSpan(missileNew.Offset[i], missileNew.Length[i]);
            int o = haveOld ? missileOld.Find(slot) : -1;
            msg.WriteShort(slot);
            if (o >= 0)
            {
                ReadOnlySpan<byte> oldRecord = oldBlob.Slice(missileOld.Offset[o], missileOld.Length[o]);
                if (oldRecord.SequenceEqual(record))
                {
                    msg.WriteByte(0);
                    continue;
                }
                msg.WriteByte(2);
                T6SnapshotWire.WriteRunDelta(msg, oldRecord, record);
            }
            else
            {
                msg.WriteByte(2);
                T6SnapshotWire.WriteRunDelta(msg, default, record);
            }
        }
        return true;
    }
}

/// <summary>The client end: parses the messages into frames and the cgame-side structures.</summary>
internal sealed class T6WireReceiver
{
    readonly T6WireFrame?[] frames = new T6WireFrame?[T6SnapshotWire.PacketBackup];
    readonly T6Msg msg = new();
    readonly byte[] tmpEntity = new byte[T6WireFrame.EntityBytes];
    readonly byte[] baseline = new byte[T6WireFrame.EntityBytes];
    readonly byte[] tmpClient = new byte[GL.clientState_s.Size];
    readonly byte[] tmpActor = new byte[T6MsgDelta.ActorStateSize];
    readonly T6WireMissileIndex missileOld = new();
    int commandSequence;

    public T6WireReceiver()
    {
        for (int i = 0; i < frames.Length; ++i) frames[i] = new T6WireFrame();
    }

    /// <summary>
    /// The client's OWN view angles (pitch, yaw, roll: 12 bytes) for a snapshot whose writer suppressed viewangles (retail never sends them
    /// for a normal live player: CL_PredictPlayerState takes them from the client's usercmds). The loopback host sets it from its own input
    /// state; the serializing loopback stands in with the angles the server holds for that client (the ones its usercmds carried).
    /// When unset the decoded playerState keeps the previous frame's angles.
    /// </summary>
    public readonly byte[] OwnViewAngles = new byte[12];
    public bool HasOwnViewAngles;

    /// <summary>The newest decoded message number (what the client acknowledges).</summary>
    public int LastMessageNum { get; private set; } = -1;

    public void Reset(int serverCommandSequence)
    {
        foreach (T6WireFrame? f in frames) if (f is not null) f.MessageNum = -1;
        LastMessageNum = -1;
        commandSequence = serverCommandSequence;
    }

    T6Msg Open(byte[] data, int length, byte expectedType)
    {
        msg.InitReadOnly(data, length);
        msg.ReadLong();                                             // netchan sequence (callers read it from the header)
        int svc = msg.ReadByte();
        if (svc != expectedType) throw new InvalidDataException($"snapshot wire: expected svc {expectedType}, got {svc}");
        return msg;
    }

    static void Check(T6Msg m, string what)
    {
        if (m.Overflowed) throw new InvalidDataException("snapshot wire: " + what + " is truncated");
    }

    public T6WireGamestate DecodeGamestate(byte[] data, int length)
    {
        T6Msg m = Open(data, length, T6SnapshotWire.SvcGamestate);
        T6WireGamestate state = ReadGamestateBody(m);
        if (m.ReadByte() != T6SnapshotWire.SvcEof) throw new InvalidDataException("snapshot wire: gamestate without svc_EOF");
        Reset(state.ServerCommandSequence);
        return state;
    }

    // CL_ParseGamestate 004e7a60 (after the svc byte): the sequence, the field layout, the configstring table, the gamestate id.
    T6WireGamestate ReadGamestateBody(T6Msg m)
    {
        int serverCommandSequence = m.ReadLong();
        uint hash = unchecked((uint)m.ReadLong());
        uint version = unchecked((uint)m.ReadLong());
        if (m.ReadByte() != T6SnapshotWire.SvcConfigstring) throw new InvalidDataException("snapshot wire: gamestate without svc_configstring");
        int count = m.ReadShort();
        Check(m, "gamestate");
        if (count < 0) throw new InvalidDataException("snapshot wire: configstring count");
        var table = new string[count];
        Array.Fill(table, "");
        while (true)
        {
            int index = m.ReadShort();
            Check(m, "gamestate");
            if (index == -1) break;
            if ((uint)index >= (uint)count) throw new InvalidDataException("snapshot wire: configstring index " + index);
            table[index] = T6SnapshotWire.ReadString(m);
        }
        int id = m.ReadLong();
        Check(m, "gamestate");
        return new T6WireGamestate(table, serverCommandSequence, id, new T6ClientFieldLayout(hash, version));
    }

    public string DecodeServerCommand(byte[] data, int length)
    {
        T6Msg m = Open(data, length, T6SnapshotWire.SvcServerCommand);
        int sequence = m.ReadLong();
        Check(m, "server command");
        if (sequence != commandSequence + 1)
            throw new InvalidDataException($"snapshot wire: server command {sequence} arrived after {commandSequence} (reliable commands are in order)");
        commandSequence = sequence;
        return T6SnapshotWire.ReadString(m);
    }

    /// <summary>The newest server command sequence the receiver holds (clc.serverCommandSequence): what the client acknowledges as reliableAcknowledge.</summary>
    public int CommandSequence => commandSequence;

    /// <summary>The id of the last gamestate processed (int.MinValue: none).</summary>
    public int LastGamestateId { get; private set; } = int.MinValue;

    /// <summary>A new connection: every ring frame, the command numbering and the gamestate id are forgotten.</summary>
    public void ResetSession()
    {
        Reset(0);
        LastGamestateId = int.MinValue;
    }

    /// <summary>
    /// CL_ParseServerMessage 004e7fe0 over an expanded message (the Huffman pass already undone by T6Netchan.UnpackMessage): the header
    /// long (retail: clc.reliableAcknowledge, the newest client command the server executed; returned), then svc_serverCommand /
    /// svc_gamestate / svc_snapshot sections until svc_EOF. <paramref name="sequence"/> is the netchan sequence of the message
    /// (clc.serverMessageSequence), the key of the snapshot's delta frame.
    /// Commands the receiver already holds (sequence not above clc.serverCommandSequence) are read and dropped (CL_ParseCommandString
    /// 004e7f60); a gamestate it processed already (same id) is read and dropped; everything else goes to <paramref name="sink"/> in
    /// message order. Throws InvalidDataException for a message CL_ParseServerMessage would call illegible.
    /// </summary>
    public int ParseMessage(byte[] data, int length, int sequence, IT6ServerMessageSink sink)
    {
        msg.InitReadOnly(data, length);
        int lastClientCommand = msg.ReadLong();
        Check(msg, "message header");
        for (int sections = 0; sections < 4096; ++sections)
        {
            int svc = msg.ReadByte();
            if (svc < 0 || msg.Overflowed) throw new InvalidDataException("snapshot wire: the message ends without svc_EOF");
            switch (svc)
            {
                case 0:
                    break;
                case T6SnapshotWire.SvcEof:
                    return lastClientCommand;
                case T6SnapshotWire.SvcServerCommand:
                {
                    int number = msg.ReadLong();
                    Check(msg, "server command");
                    string text = T6SnapshotWire.ReadString(msg);
                    if (number > commandSequence)
                    {
                        commandSequence = number;
                        sink.ServerCommand(number, text);
                    }
                    break;
                }
                case T6SnapshotWire.SvcGamestate:
                {
                    T6WireGamestate state = ReadGamestateBody(msg);
                    if (state.TransportSequence != LastGamestateId)
                    {
                        Reset(state.ServerCommandSequence);
                        LastGamestateId = state.TransportSequence;
                        sink.Gamestate(state);
                    }
                    break;
                }
                case T6SnapshotWire.SvcSnapshot:
                {
                    ServerSnapshot snapshot = DecodeSnapshotBody(sequence);
                    sink.Snapshot(snapshot);
                    return lastClientCommand;
                }
                default:
                    throw new InvalidDataException("snapshot wire: illegible server message " + svc);
            }
        }
        throw new InvalidDataException("snapshot wire: too many sections in one message");
    }

    public ServerSnapshot DecodeSnapshot(byte[] data, int length)
    {
        Open(data, length, T6SnapshotWire.SvcSnapshot);
        return DecodeSnapshotBody(BinaryPrimitives.ReadInt32LittleEndian(data));
    }

    // ------------------------------------------------------------------ the receiving side's snapshot ring (retail cl.snapshots[PACKET_BACKUP])

    sealed class RingSlot
    {
        public readonly ServerSnapshot Snapshot;
        public readonly T6PooledStates States = new();
        public readonly Dictionary<string, byte[]> Extensions = new(8, StringComparer.Ordinal);

        public RingSlot()
        {
            Snapshot = new ServerSnapshot
            {
                OwnsArrays = true,
                RingOwned = true,
                PlayerState = new byte[GL.playerState_s.Size],
                MatchState = new byte[GL.MatchState.Size],
                ClientStates = States,
                Extensions = Extensions,
            };
        }
    }

    readonly RingSlot?[] ring = new RingSlot?[T6SnapshotWire.PacketBackup];
    // Exact-length blobs of finished ring slots, by length: the lanes' consumers read the array length, so a blob is reusable only for
    // the same length. Bounded (see ReturnBlob); a length not seen before allocates once.
    readonly Dictionary<int, Stack<byte[]>> blobs = new();
    long pooledBytes;
    const long MaxPooledBytes = 24L << 20;
    const int MaxPerLength = 4;
    /// <summary>Blob arrays a decode had to allocate because the pool held none of that length (0 in steady state of a stable world).</summary>
    public long BlobAllocations;

    byte[] RentBlob(int length)
    {
        if (length == 0) return [];
        if (blobs.TryGetValue(length, out Stack<byte[]>? stack) && stack.Count > 0)
        {
            pooledBytes -= length;
            return stack.Pop();
        }
        ++BlobAllocations;
        return new byte[length];
    }

    void ReturnBlob(byte[] blob)
    {
        if (blob.Length == 0 || pooledBytes + blob.Length > MaxPooledBytes) return;
        if (!blobs.TryGetValue(blob.Length, out Stack<byte[]>? stack))
            blobs[blob.Length] = stack = new Stack<byte[]>(MaxPerLength);
        if (stack.Count >= MaxPerLength) return;
        stack.Push(blob);
        pooledBytes += blob.Length;
    }

    // CL_ParseSnapshot 004e8810 (after the svc byte).
    ServerSnapshot DecodeSnapshotBody(int seq)
    {
        T6Msg m = msg;
        int serverTime = m.ReadLong();
        m.ReadLong();                                               // physicsTime
        int deltaNum = m.ReadByte();
        int snapFlags = m.ReadByte();
        Check(m, "snapshot header");
        T6WireFrame f = frames[seq & T6SnapshotWire.PacketBackupMask] ??= new T6WireFrame();
        T6WireFrame? old = null;
        if (deltaNum > 0)
        {
            if (deltaNum >= T6SnapshotWire.PacketBackup - 1) throw new InvalidDataException("snapshot wire: deltaNum " + deltaNum + " is outside the packet backup");
            old = frames[(seq - deltaNum) & T6SnapshotWire.PacketBackupMask];
            // CL_ParseSnapshot: "Delta from a too old frame" / "Delta parse_entities too old"
            if (old is null || old.MessageNum != seq - deltaNum) throw new InvalidDataException($"snapshot wire: delta frame {seq - deltaNum} is not in the ring");
        }
        f.Begin(seq);
        f.ServerTime = serverTime;
        f.SnapFlags = snapFlags;

        int time = serverTime;
        msg.LastEntityRef = -1;
        bool matchDelta = m.ReadBit() == 1;
        if (matchDelta != (old is not null)) throw new InvalidDataException("snapshot wire: matchState delta flag disagrees with deltaNum");
        if (old is not null) old.Match.CopyTo(f.Match, 0); else Array.Clear(f.Match);
        T6MsgDelta.ReadDeltaMatchState(m, time, old is null ? ReadOnlySpan<byte>.Empty : old.Match, f.Match);
        Check(m, "matchState");

        msg.LastEntityRef = -1;
        bool psDelta = m.ReadBit() == 1;
        if (psDelta != (old is not null)) throw new InvalidDataException("snapshot wire: playerState delta flag disagrees with deltaNum");
        if (!T6MsgDelta.ReadDeltaPlayerState(m, time, old is null ? ReadOnlySpan<byte>.Empty : old.Ps, f.Ps, true, null))
            throw new InvalidDataException("snapshot wire: damaged playerState");
        Check(m, "playerState");

        DecodeEntities(old, f, time);
        DecodeClients(old, f, time);
        DecodeActors(old, f, time);
        if (m.ReadByte() != T6SnapshotWire.SvcEof) throw new InvalidDataException("snapshot wire: snapshot without svc_EOF");
        int timeDelta = DecodeExtensionBlock(old, f);
        f.TimeDelta = timeDelta;

        LastMessageNum = seq;
        // The decoded frame is copied into the ring slot of this sequence: the slot's object and arrays are the client's own and are
        // refilled in place, so a steady-state decode allocates nothing (blobs: see RentBlob).
        RingSlot slot = ring[seq & T6SnapshotWire.PacketBackupMask] ??= new RingSlot();
        foreach (byte[] blob in slot.Extensions.Values) ReturnBlob(blob);
        slot.Extensions.Clear();
        ServerSnapshot o = slot.Snapshot;
        o.TransportSequence = seq;
        o.SnapFlags = snapFlags;
        o.ServerTime = serverTime;
        o.TimeDelta = timeDelta;
        o.ServerCommandSequence = f.ServerCommandSequence;
        f.Ps.CopyTo(o.PlayerState, 0);
        f.Match.CopyTo(o.MatchState, 0);
        slot.States.Fill(f.Clients, f.ClientCount);
        if (f.HasEntities)
        {
            byte[] blob = RentBlob(f.EntityBlobLength);
            T6MovementEntitySnapshot.Forget(blob);   // Decode caches by array identity
            f.WriteEntityBlob(blob);
            slot.Extensions[T6ServerGame.MovementEntityStateExtension] = blob;
        }
        if (f.HasActors)
        {
            byte[] blob = RentBlob(f.ActorBlobLength);
            f.WriteActorBlob(blob);
            slot.Extensions[T6ServerGame.ActorStateExtension] = blob;
        }
        foreach (var (id, buf) in f.Ext)
        {
            if (!buf.Present) continue;
            byte[] blob = RentBlob(buf.Length);
            buf.Span.CopyTo(blob);
            slot.Extensions[id] = blob;
        }
        return o;
    }

    // CL_ParsePacketEntities: copy old entities below the next index, then the delta / removal / new entity.
    void DecodeEntities(T6WireFrame? old, T6WireFrame f, int time)
    {
        msg.LastEntityRef = -1;
        int oc = old?.EntCount ?? 0, oi = 0;
        f.EntCount = 0;
        f.HasEntities = true;
        while (true)
        {
            int number = T6MsgDelta.ReadEntityIndex(msg, 10);
            if (number < 0 || msg.Overflowed) throw new InvalidDataException("snapshot wire: truncated entity stream");
            if (number == 0x3ff) break;
            while (oi < oc && old!.EntNum[oi] < number)
            {
                f.AppendEntity(old.EntNum[oi], old.EntGen[oi], old.EntImage(oi));
                ++oi;
            }
            bool had = oi < oc && old!.EntNum[oi] == number;
            int removed;
            if (had)
                removed = T6MsgDelta.ReadDeltaEntity(msg, time, old!.EntImage(oi), tmpEntity, number);
            else
            {
                Array.Clear(baseline);
                BinaryPrimitives.WriteInt32LittleEndian(baseline, number);
                removed = T6MsgDelta.ReadDeltaEntity(msg, time, baseline, tmpEntity, number);
            }
            if (msg.Overflowed) throw new InvalidDataException("snapshot wire: truncated entity delta");
            if (removed == 0) f.AppendEntity(number, had ? old!.EntGen[oi] : 0, tmpEntity);
            if (had) ++oi;
        }
        while (oi < oc)
        {
            f.AppendEntity(old!.EntNum[oi], old.EntGen[oi], old.EntImage(oi));
            ++oi;
        }
    }

    // CL_ParsePacketClients
    void DecodeClients(T6WireFrame? old, T6WireFrame f, int time)
    {
        msg.LastEntityRef = -1;
        int oc = old?.ClientCount ?? 0, oi = 0;
        f.ClientCount = 0;
        while (true)
        {
            int more = msg.ReadBit();
            if (more < 0) throw new InvalidDataException("snapshot wire: truncated client stream");
            if (more == 0) break;
            int index = T6MsgDelta.ReadEntityIndex(msg, 5);
            if (index < 0) throw new InvalidDataException("snapshot wire: truncated client index");
            while (oi < oc && T6SnapshotWire.I32(old!.Clients[oi]) < index) AppendClient(f, old.Clients[oi++]);
            bool had = oi < oc && T6SnapshotWire.I32(old!.Clients[oi]) == index;
            ReadOnlySpan<byte> from = had ? old!.Clients[oi] : ReadOnlySpan<byte>.Empty;
            if (had) from.CopyTo(tmpClient); else Array.Clear(tmpClient);
            int removed = T6MsgDelta.ReadDeltaClient(msg, time, from, tmpClient, index);
            if (msg.Overflowed) throw new InvalidDataException("snapshot wire: truncated client delta");
            if (removed == 0) AppendClient(f, tmpClient);
            if (had) ++oi;
        }
        while (oi < oc) AppendClient(f, old!.Clients[oi++]);
    }

    static void AppendClient(T6WireFrame f, byte[] image)
    {
        if (f.ClientCount >= T6WireFrame.MaxClients) throw new InvalidDataException("snapshot wire: too many clients");
        image.CopyTo(f.Clients[f.ClientCount++], 0);
    }

    // CL_ParsePacketActors
    void DecodeActors(T6WireFrame? old, T6WireFrame f, int time)
    {
        msg.LastEntityRef = -1;
        int oc = old?.ActorCount ?? 0, oi = 0;
        f.ActorCount = 0;
        f.HasActors = true;
        while (true)
        {
            int more = msg.ReadBit();
            if (more < 0) throw new InvalidDataException("snapshot wire: truncated actor stream");
            if (more == 0) break;
            int index = T6MsgDelta.ReadEntityIndex(msg, 5);
            if (index < 0) throw new InvalidDataException("snapshot wire: truncated actor index");
            while (oi < oc && T6SnapshotWire.I32(old!.Actors[oi]) < index) AppendActor(f, old.Actors[oi++]);
            bool had = oi < oc && T6SnapshotWire.I32(old!.Actors[oi]) == index;
            ReadOnlySpan<byte> from = had ? old!.Actors[oi] : ReadOnlySpan<byte>.Empty;
            if (had) from.CopyTo(tmpActor); else Array.Clear(tmpActor);
            int removed = T6MsgDelta.ReadDeltaActor(msg, time, from, tmpActor, index);
            if (msg.Overflowed) throw new InvalidDataException("snapshot wire: truncated actor delta");
            if (removed == 0) AppendActor(f, tmpActor);
            if (had) ++oi;
        }
        while (oi < oc) AppendActor(f, old!.Actors[oi++]);
    }

    static void AppendActor(T6WireFrame f, byte[] image)
    {
        if (f.ActorCount >= T6WireFrame.MaxActors) throw new InvalidDataException("snapshot wire: too many actors");
        image.CopyTo(f.Actors[f.ActorCount++], 0);
    }

    int DecodeExtensionBlock(T6WireFrame? old, T6WireFrame f)
    {
        if (msg.ReadByte() != T6SnapshotWire.ExtensionMarker) throw new InvalidDataException("snapshot wire: missing extension block");
        int flags = msg.ReadByte();
        int timeDelta = msg.ReadLong();
        f.ServerCommandSequence = msg.ReadLong();
        int generations = msg.ReadShort();
        Check(msg, "extension header");
        if (generations < 0) throw new InvalidDataException("snapshot wire: generation count");
        for (int i = 0; i < generations; ++i)
        {
            int number = msg.ReadShort();
            int generation = msg.ReadLong();
            Check(msg, "generation list");
            int at = Array.BinarySearch(f.EntNum, 0, f.EntCount, number);
            if (at < 0) throw new InvalidDataException("snapshot wire: generation for entity " + number + " which is not in the snapshot");
            f.EntGen[at] = generation;
        }
        if ((flags & 4) != 0 && HasOwnViewAngles) OwnViewAngles.CopyTo(f.Ps, GL.playerState_s.viewangles);
        if ((flags & 1) == 0) { f.HasEntities = false; f.EntCount = 0; }
        if ((flags & 2) == 0) { f.HasActors = false; f.ActorCount = 0; }
        int lanes = msg.ReadByte();
        Check(msg, "extension header");
        Span<char> id = stackalloc char[255];
        for (int lane = 0; lane < lanes; ++lane)
        {
            int idLength = msg.ReadByte();
            if (idLength <= 0) throw new InvalidDataException("snapshot wire: extension id");
            for (int i = 0; i < idLength; ++i) id[i] = (char)msg.ReadByte();
            string name = Intern(id[..idLength]);
            int kind = msg.ReadByte();
            Check(msg, "extension lane");
            T6WireFrame.Buf target = f.ExtBuf(name);
            T6WireFrame.Buf? before = old?.FindExt(name);
            switch (kind)
            {
                case 0:
                    if (before is null) throw new InvalidDataException($"snapshot wire: lane '{name}' unchanged but absent from the delta frame");
                    target.Set(before.Span);
                    break;
                case 1:
                {
                    int length = T6SnapshotWire.ReadVarint(msg);
                    if ((uint)length > T6SnapshotWire.MaxMessage) throw new InvalidDataException("snapshot wire: lane length");
                    target.Ensure(length);
                    msg.ReadData(target.Data.AsSpan(0, length));
                    Check(msg, "extension lane");
                    target.Length = length;
                    target.Present = true;
                    break;
                }
                case 2:
                    target.Length = T6SnapshotWire.ApplyRunDelta(msg, before is null ? default : before.Span, target, 0);
                    target.Present = true;
                    break;
                case 3:
                    DecodeMissiles(before, target);
                    break;
                default:
                    throw new InvalidDataException("snapshot wire: unknown lane coding " + kind);
            }
        }
        return timeDelta;
    }

    static readonly Dictionary<string, string> ids = new(StringComparer.Ordinal);

    // lane ids repeat every snapshot: one string each, found without allocating
    static string Intern(ReadOnlySpan<char> id)
    {
        lock (ids)
        {
            var lookup = ids.GetAlternateLookup<ReadOnlySpan<char>>();
            if (lookup.TryGetValue(id, out string? known)) return known;
            string created = id.ToString();
            ids[created] = created;
            return created;
        }
    }

    void DecodeMissiles(T6WireFrame.Buf? before, T6WireFrame.Buf target)
    {
        ReadOnlySpan<byte> oldBlob = before is null ? default : before.Span;
        bool haveOld = before is not null && missileOld.Parse(oldBlob);
        int count = T6SnapshotWire.ReadVarint(msg);
        if ((uint)count >= T6GameMemory.MAX_GENTITIES) throw new InvalidDataException("snapshot wire: missile record count");
        target.Ensure(8);
        BinaryPrimitives.WriteInt32LittleEndian(target.Data, 2);
        BinaryPrimitives.WriteInt32LittleEndian(target.Data.AsSpan(4), count);
        int at = 8;
        for (int i = 0; i < count; ++i)
        {
            int slot = msg.ReadShort();
            int mode = msg.ReadByte();
            Check(msg, "missile lane");
            int o = haveOld ? missileOld.Find(slot) : -1;
            ReadOnlySpan<byte> oldRecord = o >= 0 ? oldBlob.Slice(missileOld.Offset[o], missileOld.Length[o]) : default;
            if (mode == 0)
            {
                if (o < 0) throw new InvalidDataException("snapshot wire: unchanged missile record without a source");
                target.Ensure(at + oldRecord.Length);
                oldRecord.CopyTo(target.Data.AsSpan(at));
                at += oldRecord.Length;
            }
            else if (mode == 2)
                at += T6SnapshotWire.ApplyRunDelta(msg, oldRecord, target, at);
            else
                throw new InvalidDataException("snapshot wire: missile record mode " + mode);
        }
        target.Length = at;
        target.Present = true;
    }
}

/// <summary>Per-snapshot encoded bytes, encode / decode CPU and allocations of the serializing transport.</summary>
internal sealed class T6WireStats
{
    readonly int[] samples = new int[1 << 15];
    int sampleCount;
    public long Snapshots, FullSnapshots, Gamestates, ServerCommands, Decoded, Dropped, GamestateResends;
    public long RawBytes, WireBytes, EncodeTicks, DecodeTicks, EncodeAllocBytes, DecodeAllocBytes;
    public int MinWire = int.MaxValue, MaxWire;
    /// <summary>Per extension lane: snapshots carrying it, total / max raw blob bytes and total / max bytes it took in the message (before Huffman).</summary>
    readonly Dictionary<string, (long N, long RawTotal, int RawMax, long EncTotal, int EncMax)> lanes = new(StringComparer.Ordinal);

    public void RecordLane(string id, int raw, int encoded)
    {
        lanes.TryGetValue(id, out var l);
        lanes[id] = (l.N + 1, l.RawTotal + raw, Math.Max(l.RawMax, raw), l.EncTotal + encoded, Math.Max(l.EncMax, encoded));
    }

    public void Reset()
    {
        lanes.Clear();
        sampleCount = 0;
        Snapshots = FullSnapshots = Gamestates = ServerCommands = Decoded = Dropped = GamestateResends = 0;
        RawBytes = WireBytes = EncodeTicks = DecodeTicks = EncodeAllocBytes = DecodeAllocBytes = 0;
        MinWire = int.MaxValue;
        MaxWire = 0;
    }

    public void RecordSnapshot(int raw, int wire, bool delta, long encodeTicks, long decodeTicks, long encodeAlloc, long decodeAlloc)
    {
        ++Snapshots;
        if (!delta) ++FullSnapshots;
        RawBytes += raw;
        WireBytes += wire;
        EncodeTicks += encodeTicks;
        DecodeTicks += decodeTicks;
        EncodeAllocBytes += encodeAlloc;
        DecodeAllocBytes += decodeAlloc;
        if (wire < MinWire) MinWire = wire;
        if (wire > MaxWire) MaxWire = wire;
        if (sampleCount < samples.Length) samples[sampleCount++] = wire;
    }

    /// <summary>The receive half of a snapshot (the client decoded it): CPU and allocation of CL_ParseServerMessage's work.</summary>
    public void RecordDecode(long decodeTicks, long decodeAlloc)
    {
        ++Decoded;
        DecodeTicks += decodeTicks;
        DecodeAllocBytes += decodeAlloc;
    }

    /// <summary>One line: the snapshots, min / avg / max / p99 of the Huffman-compressed bytes, raw average, CPU per snapshot, allocations.</summary>
    public string? Summary()
    {
        if (Snapshots == 0) return null;
        int[] sorted = samples.AsSpan(0, sampleCount).ToArray();
        Array.Sort(sorted);
        int p99 = sorted.Length == 0 ? 0 : sorted[Math.Min(sorted.Length - 1, (int)(sorted.Length * 0.99))];
        double ms = 1000.0 / Stopwatch.Frequency;
        return $"net wire: {Snapshots} snapshots ({FullSnapshots} full), {Gamestates} gamestates, {ServerCommands} commands; " +
            $"wire bytes min {MinWire} avg {WireBytes / Snapshots} max {MaxWire} p99 {p99} (raw avg {RawBytes / Snapshots}); " +
            $"encode {EncodeTicks * ms / Snapshots:F3} ms/snapshot, decode {DecodeTicks * ms / Math.Max(Decoded, 1):F3} ms/snapshot ({Decoded} decoded, {Dropped} not delivered, {GamestateResends} gamestate resends); " +
            $"alloc encode {EncodeAllocBytes / Snapshots} B/snapshot, decode {DecodeAllocBytes / Math.Max(Decoded, 1)} B/snapshot" +
            string.Concat(lanes.OrderBy(l => l.Key, StringComparer.Ordinal).Select(l =>
                $"; lane {l.Key}: raw avg {l.Value.RawTotal / l.Value.N} max {l.Value.RawMax}, in message avg {l.Value.EncTotal / l.Value.N} max {l.Value.EncMax} ({l.Value.N} snapshots)"));
    }
}
