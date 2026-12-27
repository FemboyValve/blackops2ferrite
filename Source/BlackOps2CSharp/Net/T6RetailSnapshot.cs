using System.Buffers.Binary;

namespace T6.Game;

// ============================================================================
// G7b: the RETAIL svc_snapshot, client side (a retail dedicated server is the peer). Used only behind T6RetailWire.Enabled; the Ferrite
// snapshot framing (T6SnapshotWire: NOT RETAIL extension block after svc_EOF) is untouched. Design note: Docs/RetailInGameWire.md.
//
// Sources (recomp, recovered source; t6mp function labels):
//   reader  CL_ParseSnapshot 004e8810 (Game/Client/src/ClientCore/cl_parse_mp.cpp:8), CL_ParsePacketEntities 004e81f0 + CL_DeltaEntity 004e8150
//           + CL_ReadPerformanceData 004e85b0 (Engine/src/CIL_library/source_part28.cpp:238/2423/2703), CL_CheckForSnapshotValidity 004e8750
//           (source_part27.cpp:2384), CL_ParsePacketClients 004e6b90 / CL_ParsePacketActors 004e6ea0 / CL_ParsePacketMatchState 004e6950
//           (cl_parse.cpp:600-960), GlassesClient::ParseSnapshot 007f5f60.
//   writer  SV_WriteSnapshotToClient 0069be60 (Game/Server/src/ServerCore/sv_snapshot_mp.cpp:658), SV_EmitPacketEntities 0069b9f0,
//           SV_WritePerformanceData 0069be00, GlassesServer::WriteSnapshotToClient 007fc450. T6RetailSnapshotWriter below is a TEST MIRROR.
//   field codings: T6MsgDelta (MSG_ReadDeltaEntityStruct / MSG_ReadDeltaClient / MSG_ReadDeltaActor / MSG_ReadDeltaMatchState /
//           MSG_ReadDeltaPlayerstate) over the netfield tables of T6NetFields.g.cs (read from the retail t6mp.exe data sections).
//
// The section (after svc_snapshot 12; the message's svc_EOF follows it, there is NO extension block):
//   long serverTime, long physicsTime
//   byte delta: 0 = no delta frame (deltaNum -1), else deltaNum = serverMessageSequence - byte
//   byte snapFlags (0x10 SNAPFLAG_BASELINE: the snapshot becomes cls.noDeltaSnapshot; 0x02 not active; 0x01 rate delayed; the server bit)
//   bit + MSG_ReadDeltaMatchState (bit 1 = from the delta frame), bit + MSG_ReadDeltaPlayerstate (bit 1 = from the delta frame)
//   entities: 10-bit index deltas, MSG_ReadDeltaEntityStruct, end index 0x3ff
//   clients:  (bit 1, 5-bit index delta, MSG_ReadDeltaClient)* bit 0;  actors: the same with MSG_ReadDeltaActor
//   glass (only when the map has glass), performance data (bit [6 bits, byte, 10 bits, 10 bits, long], bit [byte, byte])
// A full snapshot (delta byte 0) without SNAPFLAG_BASELINE is a delta from cls.noDeltaSnapshot (the last BASELINE snapshot).
//
// NOT RETAIL / UNVERIFIED:
//  * every frame keeps its own copies of its entity / client / actor states (retail: indices into the parse ring buffers). The
//    "parseEntitiesIndex too old" checks of CL_CheckForSnapshotValidity therefore never fire; the frame-identity checks do.
//  * a BASELINE snapshot that is itself a delta (delta byte != 0): retail stores only the delta-read entities in cls.noDeltaEntities
//    while the copied ones go to the parse ring; here the frame holds the merged list. The retail server sends BASELINE snapshots
//    without a delta frame (SV_WriteSnapshotToClient clears the delta when the frame is a baseline), so the cases agree there.
//  * snap.ping (needs the uplink's outPackets) is the caller's (T6UplinkClient keeps the packet times).
// ============================================================================

/// <summary>clSnapshot_t as the retail client keeps it (one per cl.snapshots slot, plus cls.noDeltaSnapshot).</summary>
internal sealed class T6RetailClSnapshot
{
    public const int EntityBytes = GL.entityState_s.Size;
    public const int ClientBytes = GL.clientState_s.Size;
    public const int ActorBytes = T6MsgDelta.ActorStateSize;
    public const int MaxClients = 32, MaxActors = 32, MaxEntities = 1024;

    public bool Valid;
    public int MessageNum, ServerCommandNum, ServerTime, PhysicsTime, DeltaNum, SnapFlags;
    /// <summary>CL_ParsePacketEntities' count of entities read from the message (the lagometer's changed-entity sample).</summary>
    public int NumChangedEntities;
    public readonly byte[] Ps = new byte[GL.playerState_s.Size];
    public readonly byte[] Match = new byte[GL.MatchState.Size];

    public int EntityCount;
    public int[] EntityNumbers = new int[256];
    public byte[] Entities = new byte[256 * EntityBytes];
    public int ClientCount;
    public readonly byte[] Clients = new byte[MaxClients * ClientBytes];
    public int ActorCount;
    public readonly byte[] Actors = new byte[MaxActors * ActorBytes];

    public readonly T6RetailGlassUpdate Glass = new();
    public T6RetailPerformance Performance;

    public bool IsBaseline => (SnapFlags & T6RetailSnapshotReader.SnapFlagBaseline) != 0;
    public Span<byte> Entity(int i) => Entities.AsSpan(i * EntityBytes, EntityBytes);
    public Span<byte> Client(int i) => Clients.AsSpan(i * ClientBytes, ClientBytes);
    public Span<byte> Actor(int i) => Actors.AsSpan(i * ActorBytes, ActorBytes);
    public int ClientIndex(int i) => BinaryPrimitives.ReadInt32LittleEndian(Clients.AsSpan(i * ClientBytes));
    public int ActorIndex(int i) => BinaryPrimitives.ReadInt32LittleEndian(Actors.AsSpan(i * ActorBytes));

    public void ClearLists()
    {
        EntityCount = ClientCount = ActorCount = 0;
        NumChangedEntities = 0;
    }

    public void AppendEntity(int number, ReadOnlySpan<byte> image)
    {
        if (EntityCount >= MaxEntities) throw new InvalidDataException("retail snapshot: too many entities");
        if (EntityNumbers.Length <= EntityCount)
        {
            int capacity = Math.Min(MaxEntities, EntityNumbers.Length * 2);
            Array.Resize(ref EntityNumbers, capacity);
            Array.Resize(ref Entities, capacity * EntityBytes);
        }
        EntityNumbers[EntityCount] = number;
        image[..EntityBytes].CopyTo(Entity(EntityCount));
        ++EntityCount;
    }

    public void AppendClient(ReadOnlySpan<byte> image)
    {
        if (ClientCount >= MaxClients) throw new InvalidDataException("retail snapshot: too many clients");
        image[..ClientBytes].CopyTo(Client(ClientCount++));
    }

    public void AppendActor(ReadOnlySpan<byte> image)
    {
        if (ActorCount >= MaxActors) throw new InvalidDataException("retail snapshot: too many actors");
        image[..ActorBytes].CopyTo(Actor(ActorCount++));
    }

    /// <summary>memcpy(dst, src, sizeof(clSnapshot_t)) (cls.noDeltaSnapshot = newSnap).</summary>
    public void CopyFrom(T6RetailClSnapshot o)
    {
        Valid = o.Valid;
        MessageNum = o.MessageNum; ServerCommandNum = o.ServerCommandNum; ServerTime = o.ServerTime; PhysicsTime = o.PhysicsTime;
        DeltaNum = o.DeltaNum; SnapFlags = o.SnapFlags; NumChangedEntities = o.NumChangedEntities; Performance = o.Performance;
        o.Ps.CopyTo(Ps, 0);
        o.Match.CopyTo(Match, 0);
        EntityCount = 0;
        for (int i = 0; i < o.EntityCount; ++i) AppendEntity(o.EntityNumbers[i], o.Entity(i));
        ClientCount = o.ClientCount;
        o.Clients.AsSpan(0, o.ClientCount * ClientBytes).CopyTo(Clients);
        ActorCount = o.ActorCount;
        o.Actors.AsSpan(0, o.ActorCount * ActorBytes).CopyTo(Actors);
        Glass.Present = o.Glass.Present;
        Glass.Full = o.Glass.Full;
        Glass.Entries.Clear();
        Glass.Entries.AddRange(o.Glass.Entries);
    }

    /// <summary>
    /// The glass lane (<see cref="T6ServerGame.GlassStateExtension"/>) of a retail snapshot: the retail glass section itself, re-written with the same bit coding
    /// (GlassesServer::WriteSnapshotToClient 007fc450 / GlassesClient::ParseSnapshot 007f5f60 are one format; the port's reader is T6ClientGjkEntities.GlassesClient_ParseSnapshot).
    /// Null when the snapshot carries no glass change.
    /// </summary>
    internal static byte[]? BuildGlassLane(T6RetailGlassUpdate update, int glassCount)
    {
        if (glassCount <= 0 || !update.Present)
            return null;
        var m = new T6Msg();
        byte[] buffer = new byte[0x10000];
        m.Init(buffer, buffer.Length);
        T6RetailGlassUpdate.Write(m, glassCount, update);
        return m.Overflowed ? null : buffer.AsSpan(0, m.CurSize).ToArray();
    }

    /// <summary>
    /// The missile lane (<see cref="T6ServerGame.MissileStateExtension"/>, version 2, the format GPlayerPresentation.BuildMissileStates writes) from the retail
    /// entity states of type 4 and the parents they link to. Retail entities carry no generation (0) and no server-sampled parent tag: a missile linked to a parent
    /// WITH a tag (clientLinkInfo flag 2 clear: a stuck grenade, a bolt in a body) is left out, because its state is relative to a bone pose the client cannot be
    /// handed here and drawing it at its relative coordinates would put it near the world origin (UNVERIFIED against a capture: the client may sample the bone itself).
    /// </summary>
    internal byte[]? BuildMissileLane()
    {
        var present = new Dictionary<int, int>();   // entity number -> index in this snapshot
        for (int i = 0; i < EntityCount; ++i)
            present[EntityNumbers[i]] = i;
        short ETypeOf(int i) => BinaryPrimitives.ReadInt16LittleEndian(Entity(i)[GL.entityState_s.eType..]);
        int ParentOf(int i) => BinaryPrimitives.ReadUInt16LittleEndian(Entity(i)[GL.entityState_s.clientLinkInfo..]) - 1;
        bool Tagged(int i) => (Entity(i)[GL.entityState_s.clientLinkInfo + 3] & 2) == 0;
        var slots = new SortedSet<int>();
        for (int i = 0; i < EntityCount; ++i)
        {
            if (ETypeOf(i) != 4)
                continue;
            int parent = ParentOf(i);
            if (parent is >= 0 and < 1023 && present.ContainsKey(parent) && Tagged(i))
                continue;
            slots.Add(EntityNumbers[i]);
        }
        if (slots.Count == 0)
            return null;
        var pending = new Queue<int>(slots);
        while (pending.TryDequeue(out int child))
        {
            int parent = ParentOf(present[child]);
            if (parent is >= 0 and < 1023 && present.ContainsKey(parent) && !Tagged(present[child]) && slots.Add(parent))
                pending.Enqueue(parent);
        }
        var stream = new MemoryStream();
        var output = new BinaryWriter(stream);
        output.Write(2);
        output.Write(slots.Count);
        foreach (int slot in slots)
        {
            int index = present[slot];
            output.Write(slot);
            output.Write(0);
            output.Write(EntityBytes);
            output.Write(Entities, index * EntityBytes, EntityBytes);
            int parent = ParentOf(index);
            bool valid = parent is >= 0 and < 1023 && slots.Contains(parent) && !Tagged(index);
            output.Write(valid);
            output.Write(valid ? 0 : -1);
            output.Write(false);   // never tagged: the tagged links were left out or cut (see the summary)
        }
        return stream.ToArray();
    }

    /// <summary>
    /// The port's snapshot record for the existing client (T6NetClientLink / cgame): the playerState, matchState, the client states, and the
    /// entities / actors in the lane blobs the cgame reads (T6ServerGame.MovementEntityStateExtension / ActorStateExtension, the formats
    /// T6WireFrame.WriteEntityBlob / WriteActorBlob write). Retail carries no entity generation (gentity_t.useCount): it is 0. Lanes the
    /// Ferrite wire adds: missiles (<see cref="BuildMissileLane"/>) and glass (<see cref="BuildGlassLane"/>; <paramref name="gamestateGlass"/> = the gamestate's glass state, handed over with the first snapshot after it) are built from the retail data; client fields travel inside the entity states and the gamestate layout; the player presentation lane is the caller's (see the parameter).
    /// New arrays every call (OwnsArrays): a steady-state allocation of one snapshot's size (TODO pool like T6WireReceiver's ring).
    /// The player presentation lane (<see cref="T6ServerGame.PlayerPresentationExtension"/>) is the client's own resolution of the players' DObjs
    /// (T6RetailPlayerPresentation: CG_SetNextSnap's clientinfo copy + BG_UpdatePlayerDObj): <paramref name="playerLane"/>, null = none (the lane
    /// is then absent, as before).
    /// </summary>
    public ServerSnapshot ToServerSnapshot(T6RetailGlassUpdate? gamestateGlass = null, int glassCount = 0, byte[]? playerLane = null)
    {
        var entities = new byte[8 + EntityCount * (12 + EntityBytes)];
        BinaryPrimitives.WriteInt32LittleEndian(entities, 1);
        BinaryPrimitives.WriteInt32LittleEndian(entities.AsSpan(4), EntityCount);
        int o = 8;
        for (int i = 0; i < EntityCount; ++i)
        {
            BinaryPrimitives.WriteInt32LittleEndian(entities.AsSpan(o), EntityNumbers[i]);
            BinaryPrimitives.WriteInt32LittleEndian(entities.AsSpan(o + 4), 0);
            BinaryPrimitives.WriteInt32LittleEndian(entities.AsSpan(o + 8), EntityBytes);
            Entity(i).CopyTo(entities.AsSpan(o + 12));
            o += 12 + EntityBytes;
        }
        var actors = new byte[4 + ActorCount * ActorBytes];
        BinaryPrimitives.WriteInt32LittleEndian(actors, ActorCount);
        Actors.AsSpan(0, ActorCount * ActorBytes).CopyTo(actors.AsSpan(4));
        var clients = new byte[ClientCount][];
        for (int i = 0; i < ClientCount; ++i) clients[i] = Client(i).ToArray();
        var extensions = new Dictionary<string, byte[]>
        {
            [T6ServerGame.MovementEntityStateExtension] = entities,
            [T6ServerGame.ActorStateExtension] = actors,
        };
        if (BuildMissileLane() is { } missileLane)
            extensions[T6ServerGame.MissileStateExtension] = missileLane;
        if (BuildGlassLane(Glass.Present ? Glass : gamestateGlass ?? Glass, glassCount) is { } glassLane)
            extensions[T6ServerGame.GlassStateExtension] = glassLane;
        if (playerLane is not null)
            extensions[T6ServerGame.PlayerPresentationExtension] = playerLane;
        return new ServerSnapshot
        {
            OwnsArrays = true,
            TransportSequence = MessageNum,
            SnapFlags = SnapFlags,
            ServerTime = ServerTime,
            TimeDelta = 0,
            ServerCommandSequence = ServerCommandNum,
            PlayerState = (byte[])Ps.Clone(),
            MatchState = (byte[])Match.Clone(),
            ClientStates = clients,
            Extensions = extensions,
        };
    }
}

/// <summary>CL_ReadPerformanceData 004e85b0 (the lagometer samples and the server frame time / bandwidth).</summary>
internal struct T6RetailPerformance
{
    public bool HasLagometer;
    public int LagometerBits, ServerBandwidth, EntitySamples, ArchivedEntitySamples, KillcamTime;
    public bool HasServerFrame;
    public int ServerFrameMs, ServerKbps;

    public static T6RetailPerformance Read(T6Msg m)
    {
        var p = new T6RetailPerformance();
        if (m.ReadBit() > 0)
        {
            p.HasLagometer = true;
            for (int i = 0; i < 6; ++i) p.LagometerBits |= Math.Max(0, m.ReadBit()) << i;
            p.ServerBandwidth = m.ReadByte();
            p.EntitySamples = m.ReadBits(10);
            p.ArchivedEntitySamples = m.ReadBits(10);
            p.KillcamTime = m.ReadLong();
        }
        if (m.ReadBit() > 0)
        {
            p.HasServerFrame = true;
            p.ServerFrameMs = m.ReadByte();
            p.ServerKbps = m.ReadByte();
        }
        return p;
    }

    /// <summary>SV_WritePerformanceData 0069be00 writes two 0 bits; the fuller form is only written by the test mirror.</summary>
    public readonly void Write(T6Msg m)
    {
        m.WriteBit(HasLagometer);
        if (HasLagometer)
        {
            for (int i = 0; i < 6; ++i) m.WriteBit(((LagometerBits >> i) & 1) != 0);
            m.WriteByte(ServerBandwidth);
            m.WriteBits(EntitySamples, 10);
            m.WriteBits(ArchivedEntitySamples, 10);
            m.WriteLong(KillcamTime);
        }
        m.WriteBit(HasServerFrame);
        if (HasServerFrame)
        {
            m.WriteByte(ServerFrameMs);
            m.WriteByte(ServerKbps);
        }
    }
}

/// <summary>The client's snapshot ring (cl.snapshots[PACKET_BACKUP], cl.snap, cls.noDeltaSnapshot) and CL_ParseSnapshot over it.</summary>
internal sealed class T6RetailSnapshotReader
{
    public const int PacketBackup = 32, PacketBackupMask = PacketBackup - 1;
    public const int SnapFlagBaseline = 0x10;

    readonly T6RetailClSnapshot[] ring = new T6RetailClSnapshot[PacketBackup];
    T6RetailClSnapshot scratch = new();
    readonly T6RetailClSnapshot noDelta = new();
    readonly byte[] zeroEntity = new byte[T6RetailClSnapshot.EntityBytes];
    readonly byte[] tmpClient = new byte[T6RetailClSnapshot.ClientBytes];
    readonly byte[] tmpActor = new byte[T6RetailClSnapshot.ActorBytes];
    readonly byte[] tmpEntity = new byte[T6RetailClSnapshot.EntityBytes];
    int snapMessageNum;

    /// <summary>clGlasses-&gt;numGlasses of the map (0: no glass section).</summary>
    public int GlassCount;
    /// <summary>The client's own predicted origin / vehicle history (MSG_ReadDeltaPlayerstate asks it when the server did not send them: svsHeader.clientArchive).</summary>
    public IT6PsPredictionSource? Prediction;
    /// <summary>cl.snap: the newest valid snapshot (a ring slot: refilled when the slot comes round again, 32 messages later).</summary>
    public T6RetailClSnapshot? Current { get; private set; }
    /// <summary>The BB_Print reason of the last discarded snapshot ("nobaseline", "invalid", "nooldmatchstate", "nooldplayerstate", "overflowactors", "overflowglass").</summary>
    public string? LastDiscardReason { get; private set; }
    public int Discarded;

    public T6RetailSnapshotReader()
    {
        for (int i = 0; i < PacketBackup; ++i) ring[i] = new T6RetailClSnapshot();
        Reset();
    }

    /// <summary>CL_ParseGamestate's memset of clientActive_t: no frame is valid, cl.snap is zero.</summary>
    public void Reset()
    {
        foreach (T6RetailClSnapshot s in ring) s.Valid = false;
        noDelta.Valid = false;
        Current = null;
        snapMessageNum = 0;
        LastDiscardReason = null;
    }

    T6RetailClSnapshot? Discard(T6Msg m, string reason)
    {
        LastDiscardReason = reason;
        ++Discarded;
        m.Overflowed = true;
        return null;
    }

    /// <summary>
    /// CL_ParseSnapshot 004e8810 after the svc_snapshot byte. <paramref name="messageNum"/> = clc.serverMessageSequence (the netchan sequence of
    /// this message), <paramref name="serverCommandNum"/> = clc.serverCommandSequence. Returns the new cl.snap, or null when retail discards
    /// the snapshot (the message is then illegible: <paramref name="m"/> is marked overflowed and the caller restores the sequences).
    /// </summary>
    public T6RetailClSnapshot? Parse(T6Msg m, int messageNum, int serverCommandNum)
    {
        T6RetailClSnapshot n = scratch;
        n.Valid = false;
        n.ClearLists();
        n.ServerCommandNum = serverCommandNum;
        n.ServerTime = m.ReadLong();
        n.PhysicsTime = m.ReadLong();
        n.MessageNum = messageNum;
        int deltaByte = m.ReadByte();
        n.DeltaNum = deltaByte == 0 ? -1 : deltaByte < 0 ? messageNum + 1 : messageNum - deltaByte;
        n.SnapFlags = m.ReadByte();
        if (m.Overflowed) return Discard(m, "truncated");

        T6RetailClSnapshot? old;
        if (n.DeltaNum < 1)
        {
            if (!n.IsBaseline)
            {
                if (!noDelta.Valid) return Discard(m, "nobaseline");
                old = noDelta;
            }
            else
            {
                old = null;
            }
        }
        else
        {
            old = ring[n.DeltaNum & PacketBackupMask];
            // CL_CheckForSnapshotValidity 004e8750 (the parse-buffer age checks have no counterpart: frames own their states)
            if (!old.Valid || old.MessageNum != n.DeltaNum) return Discard(m, "invalid");
        }
        int time = n.ServerTime;

        m.LastEntityRef = -1;
        if (m.ReadBit() < 1)
        {
            Array.Clear(n.Match);
            T6MsgDelta.ReadDeltaMatchState(m, time, ReadOnlySpan<byte>.Empty, n.Match);
        }
        else
        {
            if (old is null) return Discard(m, "nooldmatchstate");
            old.Match.CopyTo(n.Match, 0);
            T6MsgDelta.ReadDeltaMatchState(m, time, old.Match, n.Match);
        }

        m.LastEntityRef = -1;
        ReadOnlySpan<byte> psFrom = ReadOnlySpan<byte>.Empty;
        if (m.ReadBit() >= 1)
        {
            if (old is null) return Discard(m, "nooldplayerstate");
            psFrom = old.Ps;
        }
        if (!T6MsgDelta.ReadDeltaPlayerState(m, time, psFrom, n.Ps, true, Prediction))
            return Discard(m, "playerstate");

        m.LastEntityRef = -1;
        ParseEntities(m, time, old, n);
        m.LastEntityRef = -1;
        ParseClients(m, time, old, n);
        m.LastEntityRef = -1;
        ParseActors(m, time, old, n);
        m.LastEntityRef = -1;
        if (m.Overflowed) return Discard(m, "overflowactors");
        if (GlassCount > 0)
        {
            try
            {
                T6RetailGlassUpdate.Read(m, GlassCount, n.Glass);
            }
            catch (InvalidDataException)
            {
                return Discard(m, "overflowglass");
            }
        }
        else
        {
            n.Glass.Present = false;
            n.Glass.Entries.Clear();
        }
        if (m.Overflowed) return Discard(m, "overflowglass");
        n.Performance = T6RetailPerformance.Read(m);
        n.Valid = true;

        // invalidate the frames the server skipped (they can never be delta bases)
        int oldMessageNum = snapMessageNum + 1;
        if (n.MessageNum - oldMessageNum >= PacketBackup) oldMessageNum = n.MessageNum - PacketBackup;
        for (; oldMessageNum < n.MessageNum; ++oldMessageNum)
        {
            int slot = oldMessageNum & PacketBackupMask;
            if (slot != (n.MessageNum & PacketBackupMask)) ring[slot].Valid = false;
        }
        if (n.IsBaseline) noDelta.CopyFrom(n);
        // cl.snap = newSnap; cl.snapshots[messageNum & mask] = cl.snap (the ring slot's object is swapped in; the evicted one is the next scratch)
        int at = n.MessageNum & PacketBackupMask;
        scratch = ring[at];
        ring[at] = n;
        Current = n;
        snapMessageNum = n.MessageNum;
        return n;
    }

    // CL_ParsePacketEntities 004e81f0 + CL_DeltaEntity 004e8150
    void ParseEntities(T6Msg m, int time, T6RetailClSnapshot? old, T6RetailClSnapshot n)
    {
        int oc = old?.EntityCount ?? 0, oi = 0;
        int oldNumber = oc > 0 ? old!.EntityNumbers[0] : 99999;
        Array.Clear(zeroEntity);
        while (!m.Overflowed)
        {
            int number = T6MsgDelta.ReadEntityIndex(m, 10);
            if (m.Overflowed || number < 0 || number == 0x3ff) break;
            while (oldNumber < number)
            {
                n.AppendEntity(oldNumber, old!.Entity(oi));
                ++oi;
                oldNumber = oi < oc ? old.EntityNumbers[oi] : 99999;
            }
            int removed;
            if (oldNumber == number)
            {
                removed = T6MsgDelta.ReadDeltaEntity(m, time, old!.Entity(oi), tmpEntity, number);
                ++oi;
                oldNumber = oi < oc ? old.EntityNumbers[oi] : 99999;
            }
            else
            {
                removed = T6MsgDelta.ReadDeltaEntity(m, time, zeroEntity, tmpEntity, number);
            }
            if (removed == 0 && !m.Overflowed) n.AppendEntity(number, tmpEntity);
            ++n.NumChangedEntities;
        }
        while (!m.Overflowed && oi < oc)
            n.AppendEntity(old!.EntityNumbers[oi], old.Entity(oi++));
    }

    // CL_ParsePacketClients 004e6b90 + CL_DeltaClient 004e69a0
    void ParseClients(T6Msg m, int time, T6RetailClSnapshot? old, T6RetailClSnapshot n)
    {
        int oc = old?.ClientCount ?? 0, oi = 0;
        int oldIndex = oc > 0 ? old!.ClientIndex(0) : 99999;
        while (!m.Overflowed)
        {
            if (m.ReadBit() != 1) break;
            int index = T6MsgDelta.ReadEntityIndex(m, 5);
            if (index < 0) break;
            while (oldIndex < index)
            {
                n.AppendClient(old!.Client(oi));
                ++oi;
                oldIndex = oi < oc ? old.ClientIndex(oi) : 99999;
            }
            ReadOnlySpan<byte> from;
            if (oldIndex == index)
            {
                from = old!.Client(oi);
                ++oi;
                oldIndex = oi < oc ? old.ClientIndex(oi) : 99999;
            }
            else
            {
                from = ReadOnlySpan<byte>.Empty;
            }
            if (from.IsEmpty) Array.Clear(tmpClient); else from.CopyTo(tmpClient);
            if (T6MsgDelta.ReadDeltaClient(m, time, from, tmpClient, index) == 0 && !m.Overflowed) n.AppendClient(tmpClient);
        }
        while (!m.Overflowed && oi < oc)
            n.AppendClient(old!.Client(oi++));
    }

    // CL_ParsePacketActors 004e6ea0
    void ParseActors(T6Msg m, int time, T6RetailClSnapshot? old, T6RetailClSnapshot n)
    {
        int oc = old?.ActorCount ?? 0, oi = 0;
        int oldIndex = oc > 0 ? old!.ActorIndex(0) : 99999;
        while (!m.Overflowed)
        {
            if (m.ReadBit() != 1) break;
            int index = T6MsgDelta.ReadEntityIndex(m, 5);
            if (index < 0) break;
            while (oldIndex < index)
            {
                n.AppendActor(old!.Actor(oi));
                ++oi;
                oldIndex = oi < oc ? old.ActorIndex(oi) : 99999;
            }
            ReadOnlySpan<byte> from;
            if (oldIndex == index)
            {
                from = old!.Actor(oi);
                ++oi;
                oldIndex = oi < oc ? old.ActorIndex(oi) : 99999;
            }
            else
            {
                from = ReadOnlySpan<byte>.Empty;
            }
            if (from.IsEmpty) Array.Clear(tmpActor); else from.CopyTo(tmpActor);
            if (T6MsgDelta.ReadDeltaActor(m, time, from, tmpActor, index) == 0 && !m.Overflowed) n.AppendActor(tmpActor);
        }
        while (!m.Overflowed && oi < oc)
            n.AppendActor(old!.Actor(oi++));
    }
}

/// <summary>
/// TEST MIRROR of SV_WriteSnapshotToClient 0069be60's svc_snapshot section (the server side; the client never writes one), over the T6MsgDelta
/// writers. <paramref name="from"/> = the delta frame (null = none: full matchState / playerState, entities from the zero baseline).
/// svsHeader.clientArchive is false (origin / velocity always sent) unless the caller's <paramref name="info"/> says otherwise.
/// </summary>
internal static class T6RetailSnapshotWriter
{
    public const byte SvcSnapshot = 12;

    public static void Write(T6Msg m, T6SnapshotInfo info, int deltaByte, T6RetailClSnapshot? from, T6RetailClSnapshot to, int glassCount)
    {
        int time = to.ServerTime;
        info.PacketIsDelta = from is not null;
        info.FromBaseline = false;
        info.EntNeverChanges = false;
        m.WriteByte(SvcSnapshot);
        m.WriteLong(to.ServerTime);
        m.WriteLong(to.PhysicsTime);
        m.WriteByte(deltaByte);
        m.WriteByte(to.SnapFlags);
        m.LastEntityRef = -1;
        m.WriteBit(from is not null);
        T6MsgDelta.WriteDeltaMatchState(info, m, time, from is null ? ReadOnlySpan<byte>.Empty : from.Match, to.Match);
        m.LastEntityRef = -1;
        m.WriteBit(from is not null);
        T6MsgDelta.WriteDeltaPlayerState(info, m, time, from is null ? ReadOnlySpan<byte>.Empty : from.Ps, to.Ps);
        m.LastEntityRef = -1;
        EmitEntities(m, info, time, from, to);
        m.LastEntityRef = -1;
        EmitStates(m, info, time, from?.ClientCount ?? 0, i => from!.Client(i).ToArray(), to.ClientCount, i => to.Client(i).ToArray(), true);
        m.LastEntityRef = -1;
        EmitStates(m, info, time, from?.ActorCount ?? 0, i => from!.Actor(i).ToArray(), to.ActorCount, i => to.Actor(i).ToArray(), false);
        m.LastEntityRef = -1;
        T6RetailGlassUpdate.Write(m, glassCount, to.Glass);
        to.Performance.Write(m);
    }

    // SV_EmitPacketEntities 0069b9f0: merge by entity number; removals; new entities from the zero image with the number set (FromBaseline).
    static void EmitEntities(T6Msg m, T6SnapshotInfo info, int time, T6RetailClSnapshot? from, T6RetailClSnapshot to)
    {
        int oc = from?.EntityCount ?? 0, nc = to.EntityCount, oi = 0, ni = 0;
        var zero = new byte[T6RetailClSnapshot.EntityBytes];
        while (oi < oc || ni < nc)
        {
            int on = oi < oc ? from!.EntityNumbers[oi] : 9999;
            int nn = ni < nc ? to.EntityNumbers[ni] : 9999;
            if (on == nn)
            {
                T6MsgDelta.WriteEntity(info, m, time, from!.Entity(oi), to.Entity(ni), false);
                ++oi; ++ni;
            }
            else if (on < nn)
            {
                T6MsgDelta.WriteEntity(info, m, time, from!.Entity(oi), ReadOnlySpan<byte>.Empty, true);
                ++oi;
            }
            else
            {
                Array.Clear(zero);
                BinaryPrimitives.WriteInt32LittleEndian(zero, nn);
                info.FromBaseline = true;
                T6MsgDelta.WriteEntity(info, m, time, zero, to.Entity(ni), true);
                info.FromBaseline = false;
                ++ni;
            }
        }
        T6MsgDelta.WriteEntityEnd(m);
    }

    // SV_EmitPacketClients 006979b0 / SV_EmitPacketActors 00697ba0
    static void EmitStates(T6Msg m, T6SnapshotInfo info, int time, int oc, Func<int, byte[]> old, int nc, Func<int, byte[]> cur, bool clients)
    {
        int oi = 0, ni = 0;
        while (oi < oc || ni < nc)
        {
            int on = oi < oc ? BinaryPrimitives.ReadInt32LittleEndian(old(oi)) : 9999;
            int nn = ni < nc ? BinaryPrimitives.ReadInt32LittleEndian(cur(ni)) : 9999;
            ReadOnlySpan<byte> f, t;
            bool force;
            if (on == nn) { f = old(oi++); t = cur(ni++); force = false; }
            else if (nn < on) { f = ReadOnlySpan<byte>.Empty; t = cur(ni++); force = true; }
            else { f = old(oi++); t = ReadOnlySpan<byte>.Empty; force = true; }
            if (clients) T6MsgDelta.WriteDeltaClient(info, m, time, f, t, force);
            else T6MsgDelta.WriteDeltaActor(info, m, time, f, t, force);
        }
        m.WriteBit0();
    }
}
