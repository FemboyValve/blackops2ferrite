using System.Buffers.Binary;
using System.Numerics;

namespace T6.Game;

// ============================================================================
// Lag compensation of clients and vehicles (retail g_weapon.obj / sv_snapshot):
//
//   SV_SendClientMessages (server 0069c8e0)  writes sv.clientsPositionArchive[sv.nextClientsPositionArchive]: the time and,
//                                            per client, the entity's lerp origin / angles when it is sent to others;
//   G_AntiLagRewindClientPos (t6mp 005f52d0) for a shot older than 50 ms (at most 400 ms) moves every connected, playing
//                                            client to where it was at the shot's time and relinks it;
//   G_AntiLag_RestoreClientPos               puts them back (server 006281f0).
//
// The positions come from SV_GetClientPositionsAtTime (t6mp 006ab770): the position archive (00895ea0) and, when its search
// fails, the cached snapshot fallback (SV_GetClientPositionsAtTimeInternal, t6mp 00895860 / server 0069aa80).
//
// Vehicle lag compensation (G_ArchiveVehicleAntilagFrame 00629380, G_AntiLag_RewindVehiclePos 004fa020 / 00629150,
// G_AntiLag_RestoreVehiclePos 006292f0) archives twenty frames of level.vehicles in level.vehicleAntilagFrames and
// rewinds / restores active vehicles around bullet traces.
// ============================================================================
internal sealed partial class T6ServerGame
{
    /// <summary>clientsPositionArchive_t (0x1d8 bytes): one SV_SendClientMessages call.</summary>
    internal sealed class ClientsPositionArchive
    {
        public int time;                                                        // +0x00
        public readonly bool[] valid = new bool[T6GameMemory.MAX_CLIENTS];      // +0x04
        public readonly byte[] flags = new byte[T6GameMemory.MAX_CLIENTS];      // +0x16
        public readonly Vector3[] positions = new Vector3[T6GameMemory.MAX_CLIENTS];    // +0x28
        public readonly Vector3[] angles = new Vector3[T6GameMemory.MAX_CLIENTS];       // +0x100

        public void Clear()
        {
            time = 0;
            Array.Clear(valid); Array.Clear(flags); Array.Clear(positions); Array.Clear(angles);
        }
    }

    /// <summary>AntilagClientStore (0x1c4 bytes): the real poses of the clients a rewind moved.</summary>
    internal sealed class AntilagClientStore
    {
        public readonly Vector3[] realClientPositions = new Vector3[T6GameMemory.MAX_CLIENTS];
        public readonly Vector3[] realClientAngles = new Vector3[T6GameMemory.MAX_CLIENTS];
        public readonly bool[] clientMoved = new bool[T6GameMemory.MAX_CLIENTS];

        public void Clear()
        {
            Array.Clear(realClientPositions); Array.Clear(realClientAngles); Array.Clear(clientMoved);
        }
    }

    /// <summary>sv.clientsPositionArchive[100] and sv.nextClientsPositionArchive (t6mp 028eff98 / 028eff94).</summary>
    internal const int ClientsPositionArchiveCount = 100;
    internal readonly ClientsPositionArchive[] sv_clientsPositionArchive = CreatePositionArchive();
    internal int sv_nextClientsPositionArchive;

    static ClientsPositionArchive[] CreatePositionArchive()
    {
        var archive = new ClientsPositionArchive[ClientsPositionArchiveCount];
        for (int i = 0; i < archive.Length; ++i)
            archive[i] = new ClientsPositionArchive();
        return archive;
    }

    /// <summary>The memset of sv (SV_ClearServer): the archive belongs to the running server.</summary>
    internal void SV_ClearClientsPositionArchive()
    {
        foreach (ClientsPositionArchive frame in sv_clientsPositionArchive)
            frame.Clear();
        sv_nextClientsPositionArchive = 0;
    }

    // ===== SV_SendClientMessages, the position archive (server 0069c8e0: 0069cd1e..0069cf2c) =====
    // The frame takes svs.time. Per client: flags = the low byte of header.state, or'ed with the reason it has no pose:
    // 0x10 not yet connected (state < 3), 0x20 no gentity, 0x30 not linked, 0x40 SVF_NOCLIENT (svFlags & 1), 0x50 svFlags
    // & 0x80; the last two only for an entity that is not broadcast (r.broadcastTime == 0 and clientLinkInfo.flags & 1
    // clear). Otherwise the pose is s.lerp.pos.trBase / s.lerp.apos.trBase and the client is valid.
    internal void SV_ArchiveClientsPositions()
    {
        ClientsPositionArchive frame = sv_clientsPositionArchive[sv_nextClientsPositionArchive];
        frame.time = svs_time;
        Array.Clear(frame.valid);
        Array.Clear(frame.flags);
        for (int i = 0; i < level_maxclients; ++i)
        {
            client_t cl = svs_clients[i];
            byte state = (byte)cl.state;
            frame.flags[i] = state;
            if (cl.state < CS_CONNECTED)
            {
                frame.flags[i] = (byte)(state | 0x10);
                continue;
            }
            uint ent = cl.gameEntity;
            if (ent == 0)
            {
                frame.flags[i] = (byte)(state | 0x20);
                continue;
            }
            if (mem.U8(ent + GE.r_linked) == 0)
            {
                frame.flags[i] = (byte)(state | 0x30);
                continue;
            }
            if (mem.I32(ent + (uint)(GL.gentity_t.r + GL.entityShared_t.broadcastTime)) == 0 &&
                (mem.U8(ent + (uint)(GL.gentity_t.s + GL.entityState_s.clientLinkInfo + GL.clientLinkInfo_t.flags)) & 1) == 0)
            {
                byte svFlags = mem.U8(ent + GE.r_svFlags);
                if ((svFlags & 1) != 0)
                {
                    frame.flags[i] = (byte)(state | 0x40);
                    continue;
                }
                if ((svFlags & 0x80) != 0)
                {
                    frame.flags[i] = (byte)(state | 0x50);
                    continue;
                }
            }
            frame.positions[i] = AntiLagVector(ent + GE.s_pos + GL.trajectory_t.trBase);
            frame.angles[i] = AntiLagVector(ent + GE.s_apos + GL.trajectory_t.trBase);
            frame.valid[i] = true;
        }
        if ((uint)++sv_nextClientsPositionArchive > ClientsPositionArchiveCount - 1)
            sv_nextClientsPositionArchive = 0;
    }

    // ===== t6mp 00895ea0: SV_GetClientPositionsAtTimeFromClientPositionArchive(eax = gametime, pos, angles, success, flags)
    //      (server 0069af70) =====
    // The newest frame is the one before next, the oldest is next. A time after the newest takes the newest alone, one
    // before the oldest the oldest alone. Otherwise the pair with earlier.time < gametime <= later.time is searched
    // backwards from the newest, at most 100 steps (false when there is none). With a pair: a client valid in both is
    // interpolated (the angles by the shortest way, then normalized to -180..180); valid in one takes that one; valid in
    // neither fails. Pitch and roll are zeroed: only the yaw is rewound.
    internal bool SV_GetClientPositionsAtTimeFromClientPositionArchive(int gametime, Vector3[] pos, Vector3[] angles,
        bool[] success, int[] flags)
    {
        ClientsPositionArchive[] archive = sv_clientsPositionArchive;
        int next = sv_nextClientsPositionArchive;
        int current = next != 0 ? next - 1 : ClientsPositionArchiveCount - 1;
        ClientsPositionArchive? earlier = null;
        ClientsPositionArchive later;
        if (gametime > archive[current].time)
            later = archive[current];
        else if (gametime < archive[next].time)
            later = archive[next];
        else
        {
            uint steps = 0;
            while (true)
            {
                int previous = current != 0 ? current - 1 : ClientsPositionArchiveCount - 1;
                if (gametime > archive[previous].time && gametime <= archive[current].time)
                {
                    earlier = archive[previous];
                    later = archive[current];
                    break;
                }
                ++steps;
                current = previous;
                if (steps >= 100)
                    return false;
            }
        }
        if (earlier is null)
        {
            // 0089646b: one frame.
            for (int i = 0; i < T6GameMemory.MAX_CLIENTS; ++i)
            {
                flags[i] = later.flags[i];
                if (!later.valid[i])
                {
                    flags[i] |= 0x60000;
                    success[i] = false;
                    continue;
                }
                success[i] = true;
                flags[i] |= 0x50000;
                pos[i] = later.positions[i];
                angles[i] = new Vector3(0.0f, later.angles[i].Y, 0.0f);
            }
            return true;
        }
        float fraction = (float)(gametime - earlier.time) / (float)(later.time - earlier.time);
        for (int i = 0; i < T6GameMemory.MAX_CLIENTS; ++i)
        {
            flags[i] = later.flags[i] | earlier.flags[i] << 8;
            Vector3 angle;
            if (earlier.valid[i] && later.valid[i])
            {
                success[i] = true;
                Vector3 a = earlier.positions[i], b = later.positions[i];
                pos[i] = new Vector3((b.X - a.X) * fraction + a.X, (b.Y - a.Y) * fraction + a.Y, (b.Z - a.Z) * fraction + a.Z);
                Vector3 from = earlier.angles[i], to = later.angles[i];
                angle = new Vector3(AntiLagNormalize180(AntiLagLerpAngle(from.X, to.X, fraction)),
                    AntiLagNormalize180(AntiLagLerpAngle(from.Y, to.Y, fraction)),
                    AntiLagNormalize180(AntiLagLerpAngle(from.Z, to.Z, fraction)));
                flags[i] |= 0x10000;
            }
            else if (earlier.valid[i])
            {
                success[i] = true;
                flags[i] |= 0x20000;
                pos[i] = earlier.positions[i];
                angle = earlier.angles[i];
            }
            else if (later.valid[i])
            {
                success[i] = true;
                flags[i] |= 0x30000;
                pos[i] = later.positions[i];
                angle = later.angles[i];
            }
            else
            {
                success[i] = false;
                flags[i] |= 0x40000;
                angle = angles[i];
            }
            // 0089644f: pitch and roll are cleared for every client, also one that failed.
            angles[i] = new Vector3(0.0f, angle.Y, 0.0f);
        }
        return true;
    }

    Vector3 AntiLagVector(uint address) => new(mem.F32(address), mem.F32(address + 4), mem.F32(address + 8));
    void AntiLagVector(uint address, Vector3 value)
    {
        mem.F32(address) = value.X; mem.F32(address + 4) = value.Y; mem.F32(address + 8) = value.Z;
    }

    // ((to - from) / 360 - floor((to - from) / 360 + 0.5)) * 360 * fraction + from (1 / 360 = 3b360b61).
    static float AntiLagLerpAngle(float from, float to, float fraction)
    {
        float turns = (to - from) * 0.002777777845039964f;
        return (turns - MathF.Floor(turns + 0.5f)) * 360.0f * fraction + from;
    }

    // AngleNormalize180: (a / 360 - floor(a / 360 + 0.5)) * 360.
    static float AntiLagNormalize180(float angle)
    {
        float turns = angle * 0.002777777845039964f;
        return (turns - MathF.Floor(turns + 0.5f)) * 360.0f;
    }

    // ===== t6mp 006ab770: SV_GetClientPositionsAtTime(gametime, pos, angles, success) =====
    // The position archive first; when its search fails, SV_GetClientPositionsAtTimeInternal (t6mp 00895860, server
    // 0069aa80) over the cached snapshots.
    internal bool SV_GetClientPositionsAtTime(int gametime, Vector3[] pos, Vector3[] angles, bool[] success)
    {
        int[] flags = new int[T6GameMemory.MAX_CLIENTS];
        if (SV_GetClientPositionsAtTimeFromClientPositionArchive(gametime, pos, angles, success, flags))
            return true;
        return SV_GetClientPositionsAtTimeInternal(gametime, pos, angles, success, flags);
    }

    // ===== server 0069a9b0: SV_GetClientPositionsFromCachedSnap(frame, pos, angles, success) =====
    static void SV_GetClientPositionsFromCachedSnap(T6SnapshotArchive.Frame frame, Vector3[] pos, Vector3[] angles, bool[] success)
    {
        foreach (T6SnapshotArchive.Client c in frame.Clients)
        {
            if (c.Slot < 0 || c.Slot >= T6GameMemory.MAX_CLIENTS || c.PlayerState is not { } ps ||
                ps.Length < GL.playerState_s.viewangles + 12)
                continue;
            success[c.Slot] = true;
            pos[c.Slot] = new Vector3(
                BinaryPrimitives.ReadSingleLittleEndian(ps.AsSpan(GL.playerState_s.origin, 4)),
                BinaryPrimitives.ReadSingleLittleEndian(ps.AsSpan(GL.playerState_s.origin + 4, 4)),
                BinaryPrimitives.ReadSingleLittleEndian(ps.AsSpan(GL.playerState_s.origin + 8, 4)));
            float yaw = BinaryPrimitives.ReadSingleLittleEndian(ps.AsSpan(GL.playerState_s.viewangles + 4, 4));
            angles[c.Slot] = new Vector3(0.0f, yaw, 0.0f);
        }
    }

    // ===== t6mp 00895860: SV_GetClientPositionsAtTimeInternal(gametime, pos, angles, success, flags) (server 0069aa80) =====
    internal bool SV_GetClientPositionsAtTimeInternal(int gametime, Vector3[] pos, Vector3[] angles, bool[] success, int[] flags)
    {
        int offset = svs_time - gametime;
        int nextEnd = (offset / 0x32 + 1) * 0x32;
        int endOffset = nextEnd;
        int nextStart = (offset / 0x32 + 2) * 0x32;
        int startOffset = nextStart;
        T6SnapshotArchive.Frame? frameStart = snapshotArchive.Select(ref startOffset);
        T6SnapshotArchive.Frame? frameEnd = snapshotArchive.Select(ref endOffset);
        if (frameStart is null && frameEnd is null)
            return false;
        while (frameEnd is not null && gametime > frameEnd.Time)
        {
            frameStart = frameEnd;
            startOffset = endOffset;
            nextEnd -= 0x32;
            endOffset = nextEnd;
            frameEnd = snapshotArchive.Select(ref endOffset);
        }
        while (frameStart is not null && gametime < frameStart.Time)
        {
            nextStart += 0x32;
            startOffset = nextStart;
            frameStart = snapshotArchive.Select(ref startOffset);
        }
        var startSuccess = new bool[T6GameMemory.MAX_CLIENTS];
        var endSuccess = new bool[T6GameMemory.MAX_CLIENTS];
        var startPos = new Vector3[T6GameMemory.MAX_CLIENTS];
        var endPos = new Vector3[T6GameMemory.MAX_CLIENTS];
        var startAngles = new Vector3[T6GameMemory.MAX_CLIENTS];
        var endAngles = new Vector3[T6GameMemory.MAX_CLIENTS];
        if (frameStart is not null)
            SV_GetClientPositionsFromCachedSnap(frameStart, startPos, startAngles, startSuccess);
        if (frameEnd is not null)
            SV_GetClientPositionsFromCachedSnap(frameEnd, endPos, endAngles, endSuccess);
        float frac = frameStart is not null && frameEnd is not null && startOffset != endOffset && frameEnd.Time != frameStart.Time
            ? (float)(gametime - frameStart.Time) / (float)(frameEnd.Time - frameStart.Time)
            : 0.0f;
        for (int i = 0; i < T6GameMemory.MAX_CLIENTS; ++i)
        {
            if (startSuccess[i])
            {
                if (endSuccess[i])
                {
                    success[i] = true;
                    Vector3 a = startPos[i], b = endPos[i];
                    pos[i] = new Vector3((b.X - a.X) * frac + a.X, (b.Y - a.Y) * frac + a.Y, (b.Z - a.Z) * frac + a.Z);
                    Vector3 from = startAngles[i], to = endAngles[i];
                    angles[i] = new Vector3(
                        AntiLagNormalize180(AntiLagLerpAngle(from.X, to.X, frac)),
                        AntiLagNormalize180(AntiLagLerpAngle(from.Y, to.Y, frac)),
                        AntiLagNormalize180(AntiLagLerpAngle(from.Z, to.Z, frac)));
                    flags[i] = 1;
                }
                else
                {
                    success[i] = true;
                    pos[i] = startPos[i];
                    angles[i] = startAngles[i];
                    flags[i] = 2;
                }
            }
            else if (endSuccess[i])
            {
                success[i] = true;
                pos[i] = endPos[i];
                angles[i] = endAngles[i];
                flags[i] = 3;
            }
            else
            {
                flags[i] = 4;
            }
        }
        return true;
    }

    // ===== t6mp 005f52d0: G_AntiLagRewindClientPos(gameTime, antilagStore) (server 00628030) =====
    internal void G_AntiLagRewindClientPos(int gameTime, AntilagClientStore store)
    {
        store.Clear();
        if (level_time - gameTime > 400)
            gameTime = level_time - 400;
        if (level_time - gameTime <= 0x32)
            return;
        var positions = new Vector3[T6GameMemory.MAX_CLIENTS];
        var angles = new Vector3[T6GameMemory.MAX_CLIENTS];
        var success = new bool[T6GameMemory.MAX_CLIENTS];
        if (!SV_GetClientPositionsAtTime(gameTime, positions, angles, success))
            return;
        for (int i = 0; i < level_maxclients; ++i)
        {
            uint client = T6GameMemory.Client(i);
            // 005f5372..005f5399: the archive has the client, it is connected (sess.connected == CON_CONNECTED) and playing
            // (sess.sessionState == SESS_STATE_PLAYING).
            if (!success[i] || mem.I32(client + GC.sess_connected) != 2 || mem.I32(client + GC.sess_sessionState) != 0)
            {
                store.clientMoved[i] = false;
                continue;
            }
            uint ent = T6GameMemory.Ent(i);
            store.realClientPositions[i] = AntiLagVector(ent + GE.r_currentOrigin);
            store.realClientAngles[i] = AntiLagVector(ent + GE.r_currentAngles);
            AntiLagVector(ent + GE.r_currentOrigin, positions[i]);
            AntiLagVector(ent + GE.r_currentAngles, angles[i]);
            SV_LinkEntity(ent);                                                                     // 005f5403 004090a0
            store.clientMoved[i] = true;
        }
    }

    // ===== G_AntiLag_RestoreClientPos(antilagStore) (server 006281f0) =====
    internal void G_AntiLag_RestoreClientPos(AntilagClientStore store)
    {
        for (int i = 0; i < level_maxclients; ++i)
        {
            if (!store.clientMoved[i])
                continue;
            uint ent = T6GameMemory.Ent(i);
            AntiLagVector(ent + GE.r_currentOrigin, store.realClientPositions[i]);
            AntiLagVector(ent + GE.r_currentAngles, store.realClientAngles[i]);
            SV_LinkEntity(ent);
            store.clientMoved[i] = false;
        }
    }

    // ============================================================================
    // Vehicle lag compensation (server 00628d00..00629380, t6mp 004fa020, t6zm 0059f4e0 / 004f2240):
    // vehicleAntilagFrame_t (0x1a4): position[16] +0x00, angles[16] +0xc0, useCount[16] +0x180, inUse[16] +0x190, time +0x1a0.
    // ============================================================================
    const int VehicleAntilagFrameCount = 20;
    const uint VehicleAntilagFrameSize = 0x1a4;

    /// <summary>antilagVehicleStore_t (0x190 bytes): the real poses of the vehicles a rewind moved.</summary>
    internal sealed class VehicleAntilagStore
    {
        public readonly Vector3[] Positions = new Vector3[MaxVehicles];
        public readonly Vector3[] Angles = new Vector3[MaxVehicles];
        public readonly bool[] VehicleMoved = new bool[MaxVehicles];

        public void Clear()
        {
            Array.Clear(Positions); Array.Clear(Angles); Array.Clear(VehicleMoved);
        }
    }

    uint VehicleAntilagSlot(int index) =>
        LevelU32(GL.level_locals_t.vehicles) is uint pool && pool != 0 ? pool + (uint)(index * GL.vehicle_t.Size) : 0;

    uint VehicleAntilagFrame(int index) =>
        T6GameMemory.Level(GL.level_locals_t.vehicleAntilagFrames) + (uint)(index % VehicleAntilagFrameCount) * VehicleAntilagFrameSize;

    // ===== server 00629380: G_ArchiveVehicleAntilagFrame (called from SV_RunFrame 00693980) =====
    internal void G_ArchiveVehicleAntilagFrame()
    {
        int next = LevelI32(GL.level_locals_t.nextVehicleAntilagFrame);
        uint frame = VehicleAntilagFrame(next);
        LevelI32(GL.level_locals_t.nextVehicleAntilagFrame) = next + 1;
        mem.I32(frame + 0x1a0) = level_time;
        for (int i = 0; i < MaxVehicles; ++i)
        {
            uint veh = VehicleAntilagSlot(i);
            int entNum = veh != 0 ? mem.I32(veh + (uint)GL.vehicle_t.entNum) : VehicleSlotFree;
            bool inUse = entNum != VehicleSlotFree;
            mem.U8(frame + 0x190 + (uint)i) = inUse ? (byte)1 : (byte)0;
            if (!inUse)
                continue;
            uint ent = T6GameMemory.Ent(entNum);
            AntiLagVector(frame + (uint)i * 12, AntiLagVector(ent + GE.r_currentOrigin));
            AntiLagVector(frame + 0xc0 + (uint)i * 12, AntiLagVector(ent + GE.r_currentAngles));
            mem.U8(frame + 0x180 + (uint)i) = mem.U8(ent + 0x78);                               // s.lerp.useCount
        }
    }

    // ===== server 00628d00: G_GetVehicleAntilagFrame(delta) =====
    uint G_GetVehicleAntilagFrame(ref int delta)
    {
        if (delta <= 0)
            return 0;
        int count = LevelI32(GL.level_locals_t.nextVehicleAntilagFrame);
        int index = count - delta / 50 - 1;
        if (index < count - VehicleAntilagFrameCount)
        {
            index = count - VehicleAntilagFrameCount;
            delta = (count - index) * 50;
        }
        if (index < 0)
        {
            index = 0;
            delta = count * 50;
        }
        if (index < count)
            return VehicleAntilagFrame(index);
        delta = 0;
        return 0;
    }

    // ===== server 00628da0: G_GetVehiclePositionsFromCache(frame, success) =====
    void G_GetVehiclePositionsFromCache(uint frame, bool[] success)
    {
        for (int i = 0; i < MaxVehicles; ++i)
        {
            uint veh = VehicleAntilagSlot(i);
            if (veh == 0)
            {
                success[i] = false;
                continue;
            }
            int entNum = mem.I32(veh + (uint)GL.vehicle_t.entNum);
            if (entNum == VehicleSlotFree || mem.U8(frame + 0x190 + (uint)i) == 0)
            {
                success[i] = false;
                continue;
            }
            success[i] = mem.U8(frame + 0x180 + (uint)i) == mem.U16(T6GameMemory.Ent(entNum) + 0x78);
        }
    }

    // ===== server 00628e10: G_GetVehiclePositionsAtTime(gameTime, pos, angles, valid) =====
    bool G_GetVehiclePositionsAtTime(int gameTime, Vector3[] pos, Vector3[] angles, bool[] valid)
    {
        int age = level_time - gameTime;
        int newer = age / 50 * 50;
        int deltaA = newer + 50, deltaB = newer;
        uint a = G_GetVehicleAntilagFrame(ref deltaA);
        uint b = G_GetVehicleAntilagFrame(ref deltaB);
        if (a == b)
            a = 0;
        if (a == 0 && b == 0)
            return false;
        bool[] validA = new bool[MaxVehicles], validB = new bool[MaxVehicles];
        if (a != 0)
            G_GetVehiclePositionsFromCache(a, validA);
        if (b != 0)
            G_GetVehiclePositionsFromCache(b, validB);
        float f = a != 0 && b != 0 ? (float)(deltaA - age) / (float)(deltaA - deltaB) : 0.0f;
        for (int i = 0; i < MaxVehicles; ++i)
        {
            if (!validA[i] && !validB[i])
                continue;
            valid[i] = true;
            uint posOffset = (uint)i * 12, angOffset = 0xc0 + posOffset;
            if (validA[i] && validB[i])
            {
                Vector3 pa = AntiLagVector(a + posOffset), pb = AntiLagVector(b + posOffset);
                Vector3 aa = AntiLagVector(a + angOffset), ab = AntiLagVector(b + angOffset);
                pos[i] = new Vector3((pb.X - pa.X) * f + pa.X, (pb.Y - pa.Y) * f + pa.Y, (pb.Z - pa.Z) * f + pa.Z);
                angles[i] = new Vector3((ab.X - aa.X) * f + aa.X, (ab.Y - aa.Y) * f + aa.Y, (ab.Z - aa.Z) * f + aa.Z);
            }
            else
            {
                uint frame = validA[i] ? a : b;
                pos[i] = AntiLagVector(frame + posOffset);
                angles[i] = AntiLagVector(frame + angOffset);
            }
        }
        return true;
    }

    // ===== t6mp 004fa020 / server 00629150 (t6zm 0059f4e0): G_AntiLag_RewindVehiclePos(gameTime, store) =====
    internal void G_AntiLag_RewindVehiclePos(int gameTime, VehicleAntilagStore store)
    {
        store.Clear();
        if (level_time - gameTime > 1000)
            gameTime = level_time - 1000;
        if (level_time - gameTime <= 0x32)
            return;
        var positions = new Vector3[MaxVehicles];
        var angles = new Vector3[MaxVehicles];
        var valid = new bool[MaxVehicles];
        if (!G_GetVehiclePositionsAtTime(gameTime, positions, angles, valid))
            return;
        for (int i = 0; i < MaxVehicles; ++i)
        {
            if (!valid[i])
            {
                store.VehicleMoved[i] = false;
                continue;
            }
            uint veh = VehicleAntilagSlot(i);
            int entNum = mem.I32(veh + (uint)GL.vehicle_t.entNum);
            uint ent = T6GameMemory.Ent(entNum);
            store.Positions[i] = AntiLagVector(ent + GE.r_currentOrigin);
            store.Angles[i] = AntiLagVector(ent + GE.r_currentAngles);
            AntiLagVector(ent + GE.r_currentOrigin, positions[i]);
            AntiLagVector(ent + GE.r_currentAngles, angles[i]);
            SV_LinkEntity(ent);
            store.VehicleMoved[i] = true;
        }
    }

    // ===== server 006292f0 (t6zm 004f2240): G_AntiLag_RestoreVehiclePos(store) =====
    internal void G_AntiLag_RestoreVehiclePos(VehicleAntilagStore store)
    {
        for (int i = 0; i < MaxVehicles; ++i)
        {
            if (!store.VehicleMoved[i])
                continue;
            uint veh = VehicleAntilagSlot(i);
            int entNum = mem.I32(veh + (uint)GL.vehicle_t.entNum);
            uint ent = T6GameMemory.Ent(entNum);
            AntiLagVector(ent + GE.r_currentOrigin, store.Positions[i]);
            AntiLagVector(ent + GE.r_currentAngles, store.Angles[i]);
            SV_LinkEntity(ent);
            store.VehicleMoved[i] = false;
        }
    }
}
