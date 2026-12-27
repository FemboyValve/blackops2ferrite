using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// The client's carrying movers (Z-10c): what handler 0 of BG_AdjustPositionForMover / AdjustMovers / RestoreMovers reads,
// so a player predicted on a moving platform rides it the way the server's Pmove (handler 1, Server/GMoverAdjust.cs) does.
//
//   g_cl_mover_info_map[lcn]   t6zm 03401658 (per local client; the AVL map keyed by the centity_t pointer). A managed
//                              dictionary keyed by the entity number answers the same: one centity per number.
//   cl_get_mover_info          t6zm 00513670 (server 0087f850)      cl_create_mover_info t6zm 00457680 (server 0087f880)
//   cl_mover_info_level_init   t6zm 00700920 (server 0087f7e0): CG_Init 006aa565, CG_MapRestart 006b104c
//   CG_UpdateMoverRecord       t6zm 004eddf0 (server 004396e0): called first by CG_CalcEntityLerpPositions (t6zm 005439a0,
//                              005439c5) for a centity whose nextState.lerp.eFlags2 has 0x80000000; then cg.movers
//                              (cgArray +0x84558, moversCount +0x84658, at most 0x40; CG_AddPacketEntities zeroes the count).
//   AdjustMovers, handler 0    t6zm 0042a812..0042a9be (function 0042a670; server 00880610)
//   RestoreMovers, handler 0   t6zm 004cd7f0..004cd8cb (server 00880950)
//   BG_AdjustPositionForMover, handler 0  t6zm 00655e6d..00655f56, then the shared tail (T6BgMover.AdjustFromPoses).
// The records are the mover_info_t of the server (T6ServerGame.MoverInfo: init / add_record / get_position are bg_mover's).
// The arithmetic is T6ClientMoverRecords' (driven bit for bit against t6zm by the hud suite "client-mover-oracle",
// Tests/ViewOracle/client_mover_oracle.py); T6ClientScriptWorld feeds it the centities.
//
// PORT-DIVERGENCE (processed set): cg.movers is rebuilt from the admitted packet entities in snapshot order (nextSnap->entities;
// not UpdateDelayedPacketEnts' reordering of a child ahead of its link parent) by CG_UpdatePacketEntityMovers, which the listen
// client runs where CG_DrawActiveFrame runs CG_AddPacketEntities (before the frame's prediction) and which also links each
// packet entity into the collision sectors (T6ClientEntCollLink.cs). Retail appends each time
// CG_CalcEntityLerpPositions runs, which is once per processed entity per frame; a duplicate entry would only repeat the
// same record and pose.
// PORT-DIVERGENCE (pose time): a mover linked to a parent (nextState.clientLinkInfo.parentEnt) records cent->pose, which
// retail reads before this frame's CG_CalcEntityLerpPositions moved it (the previous frame's pose); the client reads the
// cgame pose resolver at cg.time (CentPose), as the GJK domain does.
// ============================================================================

/// <summary>pmoveHandlers[0]'s mover services (the client's): what Pmove, the interpolated player state and the aim assist
/// call with handler 0.</summary>
internal interface IT6ClientMoverHandler
{
    /// <summary>BG_AdjustPositionForMover(0, lcn, moverNum, fromTime, toTime, origin, angles); an empty
    /// <paramref name="angles"/> is NULL.</summary>
    void BG_AdjustPositionForMover(int moverNum, int fromTime, int toTime, Span<float> origin, Span<float> angles);
    /// <summary>AdjustMovers(0, lcn, time, link).</summary>
    void AdjustMovers(int time, bool link);
    /// <summary>RestoreMovers(0, lcn, link).</summary>
    void RestoreMovers(bool link);
}

/// <summary>The client mover arithmetic over one centity's states (the oracle suite drives it directly).</summary>
internal static class T6ClientMoverRecords
{
    // ===== t6zm 004eddf0: CG_UpdateMoverRecord(lcn, moverNum) =====
    // The pose at cg.snap's time: cent->pose when nextState.clientLinkInfo.parentEnt is set (004ede32, cent +0x294), else
    // prevState's pos / apos (trBase for the stationary / interpolated types 0, 1, 0xe, 0xa, else BG_EvaluateTrajectoryInternal
    // 00639bb0 at cg.snap->serverTime). Without a record (<paramref name="info"/> null) one is created and initialised with
    // that pose at cg.nextSnap->serverTime (cl_create_mover_info 00457680, mover_info_t::init 006bed60); the pose is added at
    // cg.snap->serverTime (add_record 0043a210: an earlier time than the last record's is dropped). Then nextState.lerp's
    // pose (or cent->pose) at cg.nextSnap->serverTime is added. Returns the record.
    internal static T6ServerGame.MoverInfo UpdateMoverRecord(T6ServerGame.MoverInfo? info, bool linked, Vector3 poseOrigin,
        Vector3 poseAngles, T6MissilePresentation.Trajectory prevPos, T6MissilePresentation.Trajectory prevApos,
        T6MissilePresentation.Trajectory nextPos, T6MissilePresentation.Trajectory nextApos, int snapTime, int nextTime,
        Func<string, float> gravity)
    {
        Span<float> origin = stackalloc float[3], angles = stackalloc float[3];
        if (linked) { Write(poseOrigin, origin); Write(poseAngles, angles); }                   // 004ede3c..004ede78
        else
        {
            TrajectoryPose(prevPos, snapTime, gravity, origin);                                 // 004ede83..004eded1
            TrajectoryPose(prevApos, snapTime, gravity, angles);                                // 004eded7..004edf25
        }
        if (info is null)                                                                       // 004edf2c 00513670
        {
            info = new T6ServerGame.MoverInfo();                                                // 004edf3b 00457680
            info.Init(origin, angles, nextTime);                                                // 004edf58 006bed60
        }
        info.AddRecord(origin, angles, snapTime);                                               // 004edf70 0043a210
        if (linked) { Write(poseOrigin, origin); Write(poseAngles, angles); }                   // 004edf75..004edfc1
        else
        {
            TrajectoryPose(nextPos, nextTime, gravity, origin);                                 // 004edfc6..004ee01a
            TrajectoryPose(nextApos, nextTime, gravity, angles);                                // 004ee01a..004ee068
        }
        info.AddRecord(origin, angles, nextTime);                                               // 004ee081 0043a210
        return info;
    }

    // trBase for trType 0 / 1 / 0xe / 0xa (004ede95..004edea3), else BG_EvaluateTrajectoryInternal (00639bb0).
    static void TrajectoryPose(T6MissilePresentation.Trajectory tr, int time, Func<string, float> gravity, Span<float> result) =>
        Write(tr.Type is 0 or 1 or 0xe or 0xa ? tr.Base : T6MissilePresentation.Evaluate(tr, time, gravity), result);

    static void Write(Vector3 v, Span<float> result) { result[0] = v.X; result[1] = v.Y; result[2] = v.Z; }

    // ===== t6zm 00655d90, handler 0 (00655e6d..00655f56) =====
    // Both poses start as the centity's prevState.pos.trBase / prevState.apos.trBase (cent +0x174 / +0x198); its client
    // record replaces them with the recorded poses at fromTime / toTime (get_position 004fd430). Then the shared tail.
    internal static void AdjustPositionForMover(T6ServerGame.MoverInfo? info, Vector3 prevPosBase, Vector3 prevAposBase,
        int fromTime, int toTime, Span<float> origin, Span<float> angles)
    {
        Span<float> from = [prevPosBase.X, prevPosBase.Y, prevPosBase.Z], fromAngles = [prevAposBase.X, prevAposBase.Y, prevAposBase.Z];   // 00655e77..00655f1a
        Span<float> to = [prevPosBase.X, prevPosBase.Y, prevPosBase.Z], toAngles = [prevAposBase.X, prevAposBase.Y, prevAposBase.Z];
        if (info is not null)                                                                   // 00655f2a
        {
            info.GetPosition(fromTime, from, fromAngles);                                       // 00655f3e 004fd430
            info.GetPosition(toTime, to, toAngles);                                             // 00655f53
        }
        T6BgMover.AdjustFromPoses(from, fromAngles, to, toAngles, origin, angles);              // 00655f58..
    }

    // ===== t6zm 0042a812..0042a989: AdjustMovers(0, ...), one listed mover's cent->pose =====
    // prevState.pos.trBase for the origin AND the angles (0042a88b..0042a8e5: both start from the same three words),
    // replaced by the record's pose at the time (get_position 004fd430).
    internal static (Vector3 Origin, Vector3 Angles) AdjustedMoverPose(T6ServerGame.MoverInfo? info, Vector3 prevPosBase, int time)
    {
        Span<float> origin = [prevPosBase.X, prevPosBase.Y, prevPosBase.Z], angles = [prevPosBase.X, prevPosBase.Y, prevPosBase.Z];
        info?.GetPosition(time, origin, angles);                                                // 0042a8fd..0042a942
        return (new(origin[0], origin[1], origin[2]), new(angles[0], angles[1], angles[2]));     // 0042a94c..0042a989
    }

    // Live client forward-prediction variant: uses exact GetPosition for times <= newest snapshot and bounded linear
    // extrapolation for commands ahead of the newest snapshot so riding movers (e.g. TranZit bus) simulate smoothly locally.
    internal static void AdjustPositionForMoverExtrapolated(T6ServerGame.MoverInfo? info, Vector3 prevPosBase, Vector3 prevAposBase,
        int fromTime, int toTime, Span<float> origin, Span<float> angles)
    {
        Span<float> from = [prevPosBase.X, prevPosBase.Y, prevPosBase.Z], fromAngles = [prevAposBase.X, prevAposBase.Y, prevAposBase.Z];
        Span<float> to = [prevPosBase.X, prevPosBase.Y, prevPosBase.Z], toAngles = [prevAposBase.X, prevAposBase.Y, prevAposBase.Z];
        if (info is not null)
        {
            info.GetPositionWithExtrapolation(fromTime, from, fromAngles);
            info.GetPositionWithExtrapolation(toTime, to, toAngles);
        }
        T6BgMover.AdjustFromPoses(from, fromAngles, to, toAngles, origin, angles);
    }

    internal static (Vector3 Origin, Vector3 Angles) AdjustedMoverPoseExtrapolated(T6ServerGame.MoverInfo? info, Vector3 prevPosBase, int time)
    {
        Span<float> origin = [prevPosBase.X, prevPosBase.Y, prevPosBase.Z], angles = [prevPosBase.X, prevPosBase.Y, prevPosBase.Z];
        info?.GetPositionWithExtrapolation(time, origin, angles);
        return (new(origin[0], origin[1], origin[2]), new(angles[0], angles[1], angles[2]));
    }
}

internal sealed partial class T6ClientScriptWorld : IT6ClientMoverHandler
{
    /// <summary>s.lerp.eFlags2 bit 31: the entity carries what stands on it (setmovingplatformenabled).</summary>
    const uint EFlags2CarryingMover = 0x80000000;
    const int MaxCgMovers = 0x40;

    readonly Dictionary<int, T6ServerGame.MoverInfo> clMoverInfo_ = [];
    readonly List<int> cgMovers_ = [];
    // cent->pose of the listed movers while AdjustMovers holds them (RestoreMovers puts the backed-up pose back: the
    // resolver's own pose, which nothing changed in between).
    readonly Dictionary<int, (Vector3 Origin, Vector3 Angles)> adjustedMoverPoses_ = [];

    /// <summary>cg.movers[0 .. moversCount): the carrying movers the last CG_AddPacketEntities processed.</summary>
    internal IReadOnlyList<int> CgMovers => cgMovers_;

    /// <summary>The number of records in g_cl_mover_info_map (g_cl_mover_info_allocator.m_count).</summary>
    internal int ClMoverInfoCount => clMoverInfo_.Count;

    /// <summary>cl_get_mover_info(&amp;cg_entities[number]) (t6zm 00513670): the centity's record, null without one.</summary>
    internal T6ServerGame.MoverInfo? ClGetMoverInfo(int number) => clMoverInfo_.TryGetValue(number, out var info) ? info : null;

    /// <summary>cl_mover_info_level_init(lcn) (t6zm 00700920): every record freed (CG_Init, CG_MapRestart 006b104c).</summary>
    internal void ClMoverInfoLevelInit()
    {
        clMoverInfo_.Clear();
        cgMovers_.Clear();
        adjustedMoverPoses_.Clear();
    }

    /// <summary>cent->pose as a query inside Pmove reads it: the pose AdjustMovers set on a listed mover, else
    /// <see cref="CentPose"/>. The link box (absmin / absmax) is not moved by AdjustMovers(link 0) and stays CentPose's.</summary>
    internal (Vector3 Origin, Vector3 Angles) CentPoseInPmove(int number) =>
        adjustedMoverPoses_.TryGetValue(number, out var adjusted) ? adjusted : CentPose(number);

    // ===== CG_AddPacketEntities (t6zm 00437ad0): cg.moversCount = 0, then CG_CalcEntityLerpPositions' head (005439b1..005439e5) =====
    /// <summary>Each admitted packet entity whose nextState.lerp.eFlags2 has bit 31: CG_UpdateMoverRecord, then appended
    /// to cg.movers while fewer than 0x40 are listed.</summary>
    internal void CG_UpdatePacketEntityMovers()
    {
        RequireGameplayPhase();
        cgMovers_.Clear();                                                                      // cg.moversCount = 0
        if (snapshot == null) return;
        EnsureEntColl();                                                                        // CG_ClearEntityCollWorld
        foreach (int number in entityOrder_)
        {
            if (number >= T6ClientFakeEntities.FirstEntity || !entities.TryGetValue(number, out var entity)) continue;
            if (ProjectedLocal(number)) TrackProjectedLocal(number);
            else if (projectedLocal_ is { Number: var projected } && projected == number)
                projectedLocal_ = null;                                                         // a packet centity again
            if ((BinaryPrimitives.ReadUInt32LittleEndian(entity.Image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.eFlags2)) &
                EFlags2CarryingMover) != 0)                                                     // 005439b1
            {
                CG_UpdateMoverRecord(number, entity.Image);                                     // 005439c5 004eddf0
                if (cgMovers_.Count < MaxCgMovers)                                              // 005439d3
                    cgMovers_.Add(number);
            }
            CG_LinkPacketEntity(number, entity);                                                // CG_AddPacketEntity's link tail
        }
    }

    // ===== t6zm 004eddf0: CG_UpdateMoverRecord(lcn, moverNum) over cg_entities[moverNum] (T6ClientMoverRecords) =====
    void CG_UpdateMoverRecord(int number, byte[] nextState)
    {
        var cg = engine.cgArray ?? throw new GscTrapException(0x004eddf0, "CG_UpdateMoverRecord has no cgame");
        int snapTime = cg.snap?.serverTime ?? throw new GscTrapException(0x004ede89, "CG_UpdateMoverRecord has no cg.snap");
        int nextTime = cg.nextSnap?.serverTime ?? throw new GscTrapException(0x004edf40, "CG_UpdateMoverRecord has no cg.nextSnap");
        bool linked = BinaryPrimitives.ReadUInt16LittleEndian(nextState.AsSpan(GL.entityState_s.clientLinkInfo)) != 0;   // 004ede32 (cent +0x294)
        var pose = linked ? CentPose(number) : default;                                         // cent +0x2c / +0x38
        clMoverInfo_[number] = T6ClientMoverRecords.UpdateMoverRecord(ClGetMoverInfo(number), linked, pose.Origin, pose.Angles,
            PreviousTrajectory(number, GL.LerpEntityState.pos), PreviousTrajectory(number, GL.LerpEntityState.apos),
            NextTrajectory(nextState, GL.LerpEntityState.pos), NextTrajectory(nextState, GL.LerpEntityState.apos),
            snapTime, nextTime, MoverTrajectoryDvar);
    }

    float MoverTrajectoryDvar(string name)
    {
        var dvars = engine.Dvars ?? throw new InvalidOperationException("Mover trajectories require the client dvar owner.");
        return dvars.GetFloat(dvars.FindVar(Encoding.Latin1.GetBytes(name)));
    }

    // centity.prevState.pos / apos (cent +0x168 / +0x18c): the LerpEntityState the entity had before the last transition.
    T6MissilePresentation.Trajectory PreviousTrajectory(int number, int lerpOffset) => new(
        (byte)Motion.PreviousLerpWord(number, lerpOffset + GL.trajectory_t.trType),
        unchecked((int)Motion.PreviousLerpWord(number, lerpOffset + GL.trajectory_t.trTime)),
        unchecked((int)Motion.PreviousLerpWord(number, lerpOffset + GL.trajectory_t.trDuration)),
        PreviousLerpVector(number, lerpOffset + GL.trajectory_t.trBase),
        PreviousLerpVector(number, lerpOffset + GL.trajectory_t.trDelta));

    Vector3 PreviousLerpVector(int number, int offset) => new(
        BitConverter.UInt32BitsToSingle(Motion.PreviousLerpWord(number, offset)),
        BitConverter.UInt32BitsToSingle(Motion.PreviousLerpWord(number, offset + 4)),
        BitConverter.UInt32BitsToSingle(Motion.PreviousLerpWord(number, offset + 8)));

    // cg_entities[number].prevState (a trBase vector) for any entity number Pmove may name; CG_GetEntity (t6zm 00498600 at
    // 00655e72; inlined at 0042a87e) is a bare array index, so every slot answers. ps.moverEntityNum starts 0 (nothing initialises it
    // before the first Pmove that stands on something), so the first commands after a connect adjust by cg_entities[0]:
    // a centity no snapshot has filled in since CG_Init zeroed cg_entities (the local player's own slot in ordinary play),
    // whose prevState is all zero. While the snapshot's player state has otherFlags & 6, CG_SetNextSnap (server 0049a8d0)
    // writes the local player's slot from nextSnap.ps (BG_PlayerStateToEntityState: the projected image the client world
    // admits); its prevState is the projection of the snapshot before (ResetEntity_Internal's copy on its first one). A
    // packet entity's is the admitted one (T6ClientMotion). A slot whose entity left the snapshot keeps the prevState the
    // last transition wrote (F-Z10C: T6ClientMotion.TryCentPreviousVector for a packet entity; the last projected image,
    // which CG_TransitionSnapshot copied, for the projected slot after the projection stopped, until the number is a
    // packet centity again).
    Vector3 CentPrevStateVector(int number, int offset)
    {
        if (entities.ContainsKey(number))
        {
            if (ProjectedLocal(number))
            {
                byte[] previous = TrackProjectedLocal(number);
                return Vector(previous, GL.entityState_s.lerp + offset);
            }
            return PreviousLerpVector(number, offset);
        }
        if (projectedLocal_ is { } projected && projected.Number == number)
            return Vector(projected.Next, GL.entityState_s.lerp + offset);                     // kept since the projection stopped
        return Motion.TryCentPreviousVector(number, offset, out var kept) ? kept : Vector3.Zero;   // kept, else zeroed by CG_Init
    }

    // The local player's slot projected from nextSnap.ps (T6ClientScriptWorld.AdmitSnapshot's localProjected).
    bool ProjectedLocal(int number) => snapshot is { } next &&
        BinaryPrimitives.ReadInt32LittleEndian(next.PlayerState.AsSpan(GL.playerState_s.clientNum)) == number &&
        (BinaryPrimitives.ReadUInt32LittleEndian(next.PlayerState.AsSpan(GL.playerState_s.otherFlags)) & 6) != 0;

    // The projected slot's (snapshot, nextState, prevState): on each new snapshot prevState takes the last nextState
    // (CG_TransitionSnapshot), a first projection both (ResetEntity_Internal).
    (int Number, object Snapshot, byte[] Next, byte[] Previous)? projectedLocal_;
    byte[] TrackProjectedLocal(int number)
    {
        byte[] image = entities[number].Image;
        if (projectedLocal_ is not { } kept || kept.Number != number)
            projectedLocal_ = kept = (number, snapshot!, image, image);
        else if (!ReferenceEquals(kept.Snapshot, snapshot))
            projectedLocal_ = kept = (number, snapshot!, image, kept.Next);
        return kept.Previous;
    }

    // centity.nextState.lerp.pos / apos (cent +0x1e8 / +0x20c).
    static T6MissilePresentation.Trajectory NextTrajectory(byte[] image, int lerpOffset)
    {
        int at = GL.entityState_s.lerp + lerpOffset;
        return new(image[at + GL.trajectory_t.trType],
            BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(at + GL.trajectory_t.trTime)),
            BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(at + GL.trajectory_t.trDuration)),
            Vector(image, at + GL.trajectory_t.trBase), Vector(image, at + GL.trajectory_t.trDelta));
    }

    // ===== t6zm 00655d90, handler 0: BG_AdjustPositionForMover(0, lcn, moverNum, fromTime, toTime, origin, angles) =====
    // Nothing for no entity (0x3ff) or the world (0x3fe); else cg_entities[moverNum] (CG_GetEntity 00498600) and its client
    // record (cl_get_mover_info 00513670), T6ClientMoverRecords.AdjustPositionForMover.
    public void BG_AdjustPositionForMover(int moverNum, int fromTime, int toTime, Span<float> origin, Span<float> angles)
    {
        if (moverNum is 0x3ff or 0x3fe) return;                                                 // 00655da1..00655db1
        T6ClientMoverRecords.AdjustPositionForMoverExtrapolated(ClGetMoverInfo(moverNum),
            CentPrevStateVector(moverNum, GL.LerpEntityState.pos + GL.trajectory_t.trBase),
            CentPrevStateVector(moverNum, GL.LerpEntityState.apos + GL.trajectory_t.trBase), fromTime, toTime, origin, angles);
    }

    // ===== t6zm 0042a812..0042a9be: AdjustMovers(0, lcn, time, link) =====
    // Each listed mover (no in-use test on the client): cent->pose backed up (cl_movers_origin_backup 03401338 /
    // cl_movers_angles_backup 03400930), then set to T6ClientMoverRecords.AdjustedMoverPose; CG_LinkEntity when asked.
    // cg.movers is the last CG_AddPacketEntities' list, so a listed centity may have left the snapshot admitted since:
    // its kept prevState answers (CentPrevStateVector).
    public void AdjustMovers(int time, bool link)
    {
        if (link)
            throw new GscTrapException(0x0042a996, "AdjustMovers (client) with link: CG_LinkEntity of an adjusted mover is not ported " +
                "(the cgame link sectors have no owner)");
        foreach (int number in cgMovers_)
            adjustedMoverPoses_[number] = T6ClientMoverRecords.AdjustedMoverPoseExtrapolated(ClGetMoverInfo(number),
                CentPrevStateVector(number, GL.LerpEntityState.pos + GL.trajectory_t.trBase), time);   // 0042a88b
    }

    // ===== t6zm 004cd7f0..004cd8cb: RestoreMovers(0, lcn, link) =====
    // Each listed mover gets its backed-up cent->pose back; CG_LinkEntity when asked.
    public void RestoreMovers(bool link)
    {
        if (link)
            throw new GscTrapException(0x004cd8aa, "RestoreMovers (client) with link: CG_LinkEntity is not ported (the cgame link sectors have no owner)");
        adjustedMoverPoses_.Clear();
    }
}
