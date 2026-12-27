using T6.Content.Gsc;
using T6.Content.Loader;

namespace T6.Game;

// ============================================================================
// Movers: the script movers (script_model / script_brushmodel / script_origin / light) that move along a trajectory the
// script set up (moveto / movex/y/z / rotateto / rotatepitch/yaw/roll), and the frame code that runs them -- G_RunMover
// (t6mp 004193b0), G_MoverTeam_New (005b2c10), G_MoverTeam (004925c0), Reached_ScriptMover (005cb9d0), ScriptMover_SetupMove
// (0085b660) / ScriptMover_UpdateMove (0085b480) and the script methods (GScrMover.cs). All arithmetic is t6mp's SSE float
// (C# float).
//
// A mover that CARRIES things -- eFlags2 0x80000000, set by setmovingplatformenabled / setscriptmoverflag and by vehicles -- is
// listed in sv_movers for the frame, keeps a mover_info pose history (sv_update_mover_info 00531a00, GMoverInfo.cs) and pushes
// the entities standing on it (G_MoverPush 00837fa0, G_PushEntity 005e30a0, GMoverPush.cs). The slide movers (flags
// 0x80000000) are a loud trap below; the physics trajectory (trType 10, physicslaunch) runs G_MoverTeam's physics arm
// (GPhysEntity.cs). A plain script mover has no record:
// sv_update_mover_info answers NULL and G_MoverTeam only runs the reached handler.
// ============================================================================

internal sealed partial class T6ServerGame
{
    // trajectory_t (t6mp): trType +0 (byte), trTime +4, trDuration +8, trBase +0xc, trDelta +0x18. In the entity: pos at +0xc,
    // apos at +0x30.
    const uint TrajectoryTime = 4, TrajectoryDuration = 8, TrajectoryBase = 0xc, TrajectoryDelta = 0x18;
    // trType values of the movers (BG_EvaluateTrajectory): 0 stationary, 1 linear, 2 interpolate, 4 linear stop, 8 accelerate,
    // 9 decelerate, 6 / 0xd gravity, 0xa physics, 0xe.
    const byte TrStationary = 0, TrLinear = 1, TrInterpolate = 2, TrLinearStop = 4, TrAccelerate = 8, TrDecelerate = 9,
        TrPhysics = 0xa, TrLinearUnused = 0xe;
    /// <summary>The trajectory offsets inside the entity and the position controllers (mover_positions_t, 0x30 bytes).</summary>
    const uint EntityPos = 0xc, EntityApos = 0x30, MoverPositionsPos = 0x22c, MoverPositionsAngles = 0x25c;
    // mover_positions_t: decelTime +0, speed +4, midTime +8, pos1 +0xc, pos2 +0x18, pos3 +0x24.
    const uint MpDecelTime = 0, MpSpeed = 4, MpMidTime = 8, MpPos1 = 0xc, MpPos2 = 0x18, MpPos3 = 0x24;
    /// <summary>The 0.002 below which an acceleration or deceleration time is none (t6mp c13208), milliseconds per second.</summary>
    const float MoverTimeEpsilon = 0.002f, MillisecondsPerSecond = 1000f;
    /// <summary>gentity_t.s.lerp.eFlags2 bit of a mover that carries entities (G_RunMover 004193b5).</summary>
    const uint EFlags2MoverCarries = 0x80000000;
    /// <summary>gentity_t.flags bit of a sliding mover (G_MoverTeam_New 005b2c57: flags + 0x188 is the sign bit).</summary>
    const uint FlagMoverSlide = 0x80000000;

    static bool TrajectoryUsesBase(byte type) => type is TrStationary or TrLinear or TrLinearUnused or TrPhysics;

    /// <summary>The position (or angles) the trajectory at <paramref name="tr"/> gives at the current time: its base for a type that does not move.</summary>
    void EvaluateTrajectoryNow(uint tr, Span<float> result)
    {
        if (TrajectoryUsesBase(mem.U8(tr)))
        {
            result[0] = mem.F32(tr + TrajectoryBase);
            result[1] = mem.F32(tr + TrajectoryBase + 4);
            result[2] = mem.F32(tr + TrajectoryBase + 8);
        }
        else
            BG_EvaluateTrajectory(tr, level_time, result);
    }

    // ===== t6mp 004193b0: G_RunMover(ent) (server 005b6a70) =====
    // A mover that carries entities is listed in sv_movers (at most 0x40). A tag-linked mover follows its parent first
    // (G_GeneralLink), then G_MoverTeam_New runs the trajectories and the think fires.
    void G_RunMover(uint ent)
    {
        SvMoversAdd(ent);                                                                       // 004193b5..004193d2 (GMoverInfo.cs)
        if (mem.U32(ent + GL.gentity_t.tagInfo) != 0)
            G_GeneralLink(ent);
        G_MoverTeam_New(ent);                                                                   // 004193ea 005b2c10
        G_RunThink(ent);                                                                        // 004193f0 005d58b0
    }

    // ===== t6mp 005b2c10: G_MoverTeam_New(ent) (server 005b65e0) =====
    // Nothing for an entity whose position and angles are both stationary. A sliding mover (flags sign bit) slides. Both
    // trajectories linear: the mover_info path, run with both types temporarily 2 (interpolate). Otherwise the position and
    // angles of the trajectories at level.time go through sv_update_mover_info (NULL for a plain mover) and G_MoverTeam; with no
    // mover_info (and unless tu8_script_mover_workaround holds the entity back, its origin having moved during the reached
    // handlers) currentOrigin / currentAngles are then set to those values.
    void G_MoverTeam_New(uint ent)
    {
        uint pos = ent + EntityPos, apos = ent + EntityApos;
        if (mem.U8(pos) == 0 && mem.U8(apos) == 0)
            return;
        // server005b65e0: a linked DObj without a collision-map brush follows only
        // its tag; a colliding brush still runs the mover trajectories/reached handlers.
        if (mem.U32(ent + GL.gentity_t.tagInfo) != 0 && Com_GetServerDObj(mem.I32(ent + GE.s_number)) is { } dobj)
        {
            if (dobj.Models.Length == 0) return;
            uint model = dobj.Models[0];
            uint collmaps = Database.Memory.U32(model + L.XModel.collmaps);
            if (Database.Memory.U8(model + L.XModel.numCollmaps) == 0 || Database.Memory.U32(collmaps) == 0)
                return;
        }
        if ((mem.U32(ent + GE.flags) & FlagMoverSlide) != 0)
        {
            G_MoverSlide(ent);                                                                  // 005b2c64
            return;
        }
        if (mem.U8(pos) == TrLinear && mem.U8(apos) == TrLinear)
        {
            // 005b2c88: sv_update_mover_info(ent, currentOrigin, currentAngles, level.time)
            MoverInfo? mi = SvUpdateMoverInfoCurrent(ent, level_time);
            byte aposType = mem.U8(apos), posType = mem.U8(pos);
            mem.U8(pos) = TrInterpolate;
            mem.U8(apos) = TrInterpolate;
            Span<float> posDelta = stackalloc float[3], aposDelta = stackalloc float[3];
            if (mi != null)
            {
                // 005b2ce8..005b2df2: the deltas saved and replaced by the last two records' difference (last - previous); the
                // current pose put back to the previous record's (G_MoverPush moves it to the pose at level.time).
                int last = mi.LastRecord, prev = mi.PrevRecord;
                for (int k = 0; k < 3; ++k)
                {
                    posDelta[k] = mem.F32(pos + TrajectoryDelta + (uint)k * 4);
                    aposDelta[k] = mem.F32(apos + TrajectoryDelta + (uint)k * 4);
                }
                for (int k = 0; k < 3; ++k)
                    mem.F32(pos + TrajectoryDelta + (uint)k * 4) = mi.Origins[last * 3 + k] - mi.Origins[prev * 3 + k];
                for (int k = 0; k < 3; ++k)
                    mem.F32(apos + TrajectoryDelta + (uint)k * 4) = mi.Angles[last * 3 + k] - mi.Angles[prev * 3 + k];
                for (int k = 0; k < 3; ++k)
                    mem.F32(ent + GE.r_currentOrigin + (uint)k * 4) = mi.Origins[prev * 3 + k];
                for (int k = 0; k < 3; ++k)
                    mem.F32(ent + GE.r_currentAngles + (uint)k * 4) = mi.Angles[prev * 3 + k];
            }
            G_MoverTeam(ent, mi);                                                               // 005b2dfa 004925c0
            mem.U8(pos) = posType;
            mem.U8(apos) = aposType;
            if (mi != null)
            {
                // 005b2e14..005b2eac: the deltas back; the current pose the last record's.
                int last = mi.LastRecord;
                for (int k = 0; k < 3; ++k)
                {
                    mem.F32(pos + TrajectoryDelta + (uint)k * 4) = posDelta[k];
                    mem.F32(apos + TrajectoryDelta + (uint)k * 4) = aposDelta[k];
                }
                for (int k = 0; k < 3; ++k)
                    mem.F32(ent + GE.r_currentOrigin + (uint)k * 4) = mi.Origins[last * 3 + k];
                for (int k = 0; k < 3; ++k)
                    mem.F32(ent + GE.r_currentAngles + (uint)k * 4) = mi.Angles[last * 3 + k];
            }
            return;
        }
        Span<float> origin = stackalloc float[3], angles = stackalloc float[3];
        EvaluateTrajectoryNow(pos, origin);                                                     // 005b2eba..005b2f05
        EvaluateTrajectoryNow(apos, angles);                                                    // 005b2f05..005b2f52
        float[] saved = [mem.F32(ent + GE.r_currentOrigin), mem.F32(ent + GE.r_currentOrigin + 4), mem.F32(ent + GE.r_currentOrigin + 8)];
        MoverInfo? info = SvUpdateMoverInfo(ent, origin, angles, level_time);                    // 005b2fb0 00531a00
        G_MoverTeam(ent, info);                                                                 // 005b2fb9 004925c0
        if (info != null)
            return;                                                                             // the pose is G_MoverPush's
        if (DvarBool("tu8_script_mover_workaround")                                             // 005b2fc5..005b2fd4 00478710
            && (mem.F32(ent + GE.r_currentOrigin) != saved[0] || mem.F32(ent + GE.r_currentOrigin + 4) != saved[1]
                || mem.F32(ent + GE.r_currentOrigin + 8) != saved[2]))                          // 005b2fde 004bc0b0
            return;
        for (int i = 0; i < 3; ++i)
        {
            mem.F32(ent + GE.r_currentOrigin + (uint)i * 4) = origin[i];                        // 005b2fea..005b302c
            mem.F32(ent + GE.r_currentAngles + (uint)i * 4) = angles[i];
        }
    }

    // ===== t6mp 006aec40: G_MoverSlide(ent) =====
    void G_MoverSlide(uint ent) =>
        throw Trap(0x006aec40, "G_MoverSlide: sliding movers (G_StepSlideMove over the mover's slide data) are not ported");

    /// <summary>The reached handler of an entity handler: only the script mover handlers (8, 9) have one (the t6mp entityHandlers table 00d4d300, +4).</summary>
    static bool HandlerHasReached(int handler) => handler is 8 or 9;

    // ===== t6mp 004925c0: G_MoverTeam(ent, mi) (server 005b6510) =====
    // A physics-trajectory entity (trType 0xa) runs the physics arm (GPhysEntity.cs). Types 0xb..0xe do nothing. A sliding mover
    // slides. With a mover_info the entities standing on it are pushed (G_MoverPush). Then, when the position trajectory is neither
    // stationary, physics nor interpolate and its time has run out, and when the angle trajectory is neither stationary nor
    // interpolate (and the position one not physics) and its has, the handler's reached function runs (once per trajectory).
    void G_MoverTeam(uint ent, MoverInfo? mi)
    {
        byte posType = mem.U8(ent + EntityPos);
        if (posType == TrPhysics)
        {
            G_MoverTeamPhysics(ent);                                                            // 004925cc..004925e2
            return;
        }
        if (posType is >= 0xc and <= 0xe || posType == 0xb)
            return;
        if ((mem.U32(ent + GE.flags) & FlagMoverSlide) != 0)
        {
            G_MoverSlide(ent);
            return;
        }
        if (mi != null)
            G_MoverPush(ent, mi);                                                               // 00492617 00837fa0 (GMoverPush.cs)
        int handler = mem.U8(ent + GE.handler);
        byte type = mem.U8(ent + EntityPos);
        if (type != TrStationary && type != TrPhysics && type != TrInterpolate
            && mem.I32(ent + EntityPos + TrajectoryDuration) + mem.I32(ent + EntityPos + TrajectoryTime) <= level_time
            && HandlerHasReached(handler))
            Reached_ScriptMover(ent);                                                           // 00492654 005cb9d0
        byte aposType = mem.U8(ent + EntityApos);
        if (aposType != TrStationary && mem.U8(ent + EntityPos) != TrPhysics && aposType != TrInterpolate
            && mem.I32(ent + EntityApos + TrajectoryDuration) + mem.I32(ent + EntityApos + TrajectoryTime) <= level_time
            && HandlerHasReached(handler))
            Reached_ScriptMover(ent);                                                           // 00492690
    }

    // ===== t6mp 005cb9d0: Reached_ScriptMover(ent) (server 005f07c0) =====
    // A position trajectory that has run out advances (ScriptMover_UpdateMove), currentOrigin follows it, the entity is relinked and a
    // finished move notifies "movedone". The same for the angles; a finished rotation first normalizes the angles (pitch and roll to
    // (-180, 180], yaw to [0, 360)) and notifies "rotatedone".
    void Reached_ScriptMover(uint ent)
    {
        uint pos = ent + EntityPos;
        if (mem.U8(pos) != 0 && mem.I32(pos + TrajectoryDuration) + mem.I32(pos + TrajectoryTime) <= level_time)
        {
            bool done = ScriptMover_UpdateMove(pos, ent + MoverPositionsPos);                  // 005cb9f4 0085b480
            Span<float> current = stackalloc float[3];
            EvaluateTrajectoryNow(pos, current);
            for (int i = 0; i < 3; ++i)
                mem.F32(ent + GE.r_currentOrigin + (uint)i * 4) = current[i];
            SV_LinkEntity(ent);                                                                 // 005cba38 004090a0
            if (done)
                GscVm.Scr_NotifyNum(inst, mem.I32(ent + GE.s_number), 0, scr_const["movedone"], 0);
        }
        uint apos = ent + EntityApos;
        if (mem.U8(apos) != 0 && mem.I32(apos + TrajectoryDuration) + mem.I32(apos + TrajectoryTime) <= level_time)
        {
            bool done = ScriptMover_UpdateMove(apos, ent + MoverPositionsAngles);              // 005cba7d 0085b480
            Span<float> current = stackalloc float[3];
            EvaluateTrajectoryNow(apos, current);
            for (int i = 0; i < 3; ++i)
                mem.F32(ent + GE.r_currentAngles + (uint)i * 4) = current[i];
            SV_LinkEntity(ent);                                                                 // 005cbac1
            if (done)
            {
                uint angles = ent + GE.r_currentAngles;
                mem.F32(angles) = NormalizeAngleSigned(mem.F32(angles));                       // 005cbad2..005cbb42
                mem.F32(angles + 4) = T6Angles.Normalize360(mem.F32(angles + 4));               // 005cbb54 0062c920
                mem.F32(angles + 8) = NormalizeAngleSigned(mem.F32(angles + 8));                // 005cbb5f..005cbbd3
                GscVm.Scr_NotifyNum(inst, mem.I32(ent + GE.s_number), 0, scr_const["rotatedone"], 0);
            }
        }
    }

    /// <summary>(x/360 - floor(x/360 + 0.5)) * 360 on SSE floats (t6mp's inline floor: the exact floor of a float below 2^23).</summary>
    static float NormalizeAngleSigned(float angle)
    {
        float scaled = angle * (1f / 360f);
        float rounded = MathF.Floor(scaled + 0.5f);
        return (scaled - rounded) * 360f;
    }

    // ===== t6mp 0085b480: ScriptMover_UpdateMove(tr, positions) (server 005f05a0) =====
    // Called when a trajectory has run out; moves a move along its phases (accelerate -> constant -> decelerate); returns whether the
    // whole move is finished (then the trajectory is stationary at pos3).
    bool ScriptMover_UpdateMove(uint tr, uint pc)
    {
        byte type = mem.U8(tr);
        int midMs = (int)(mem.F32(pc + MpMidTime) * MillisecondsPerSecond);                     // 0085b482..0085b493
        if (type == TrAccelerate)
        {
            if (midMs > 0)
            {
                mem.I32(tr + TrajectoryTime) = level_time;
                mem.I32(tr + TrajectoryDuration) = midMs;
                CopyVec(tr + TrajectoryBase, pc + MpPos1);
                float inv = MillisecondsPerSecond / (float)midMs;
                for (uint i = 0; i < 3; ++i)
                    mem.F32(tr + TrajectoryDelta + i * 4) = (mem.F32(pc + MpPos2 + i * 4) - mem.F32(pc + MpPos1 + i * 4)) * inv;
                mem.U8(tr) = TrLinearStop;
                return false;
            }
        }
        else if (type != TrLinearStop)
            return MoveFinished(tr, pc, type);
        if (mem.F32(pc + MpDecelTime) > 0f)                                                     // 0085b511
        {
            mem.I32(tr + TrajectoryTime) = level_time;
            mem.I32(tr + TrajectoryDuration) = (int)(mem.F32(pc + MpDecelTime) * MillisecondsPerSecond);
            CopyVec(tr + TrajectoryBase, pc + MpPos2);
            float dx = mem.F32(pc + MpPos3) - mem.F32(pc + MpPos2);
            float dy = mem.F32(pc + MpPos3 + 4) - mem.F32(pc + MpPos2 + 4);
            float dz = mem.F32(pc + MpPos3 + 8) - mem.F32(pc + MpPos2 + 8);
            float len = MathF.Sqrt(dy * dy + dx * dx + dz * dz);
            if (!(-len < 0f))
                len = 1f;
            float inv = 1f / len;
            float speed = mem.F32(pc + MpSpeed);
            mem.F32(tr + TrajectoryDelta) = dx * inv * speed;
            mem.F32(tr + TrajectoryDelta + 4) = dy * inv * speed;
            mem.F32(tr + TrajectoryDelta + 8) = dz * inv * speed;
            mem.U8(tr) = TrDecelerate;
            return false;
        }
        return MoveFinished(tr, pc, type);
    }

    // 0085b5da: any other trajectory ends at pos3 (a gravity one (6 / 0xd) where it is now).
    bool MoveFinished(uint tr, uint pc, byte type)
    {
        if (type != 6 && type != 0xd)
        {
            CopyVec(tr + TrajectoryBase, pc + MpPos3);
        }
        else
        {
            Span<float> now = stackalloc float[3];
            BG_EvaluateTrajectory(tr, level_time, now);                                         // 0085b626 (the type is neither base-valued type)
            for (int i = 0; i < 3; ++i)
                mem.F32(tr + TrajectoryBase + (uint)i * 4) = now[i];
        }
        mem.I32(tr + TrajectoryTime) = level_time;
        mem.U8(tr) = TrStationary;
        return true;
    }

    void CopyVec(uint to, uint from)
    {
        mem.F32(to) = mem.F32(from);
        mem.F32(to + 4) = mem.F32(from + 4);
        mem.F32(to + 8) = mem.F32(from + 8);
    }

    // ===== t6mp 0085b660: ScriptMover_SetupMove(tr, vPos, total, accel, decel, vCurr, positions) (server 005f0980) =====
    // Sets the trajectory up for a move from vCurr to vPos in `total` seconds with an acceleration and a deceleration time:
    // no accel / decel (both below 2 ms): one linear-stop trajectory; else the phases (accelerate, constant, decelerate) are
    // recorded in the position controller (midTime, decelTime, speed, pos1 / pos2 / pos3) and the first phase starts. vCurr is
    // updated to the position now and to where the new trajectory puts the entity.
    void ScriptMover_SetupMove(uint tr, float[] vPos, float total, float accel, float decel, float[] curr, uint pc)
    {
        byte type = mem.U8(tr);
        float dx = vPos[0] - curr[0], dy = vPos[1] - curr[1], dz = vPos[2] - curr[2];
        if (type != 0)
            TrajectoryNow(tr, curr);                                                            // 0085b69d..0085b6df
        if (!(MoverTimeEpsilon <= accel) && !(MoverTimeEpsilon <= decel))
        {
            mem.I32(tr + TrajectoryTime) = level_time;
            int duration = (int)(total * MillisecondsPerSecond);
            mem.I32(tr + TrajectoryDuration) = duration;
            mem.F32(pc + MpMidTime) = total;
            mem.F32(pc + MpDecelTime) = 0f;
            WriteVec(pc + MpPos3, vPos);
            WriteVec(tr + TrajectoryBase, curr);
            float inv = MillisecondsPerSecond / (float)duration;
            mem.F32(tr + TrajectoryDelta) = dx * inv;
            mem.F32(tr + TrajectoryDelta + 4) = dy * inv;
            mem.F32(tr + TrajectoryDelta + 8) = dz * inv;
            mem.U8(tr) = TrLinearStop;
            BG_EvaluateTrajectory(tr, level_time, curr);                                        // 0085b793
            if (mem.I32(tr + TrajectoryTime) == 0)
            {
                mem.I32(tr + TrajectoryTime) = 1;
                if (duration > 1)
                    mem.I32(tr + TrajectoryDuration) = duration - 1;
            }
            return;
        }
        float mid = (total - accel) - decel;
        mem.F32(pc + MpMidTime) = mid;
        float length = MathF.Sqrt(dy * dy + dx * dx + dz * dz);
        float speed = length * 2f / ((total * 2f - accel) - decel);
        mem.F32(pc + MpDecelTime) = decel;
        mem.F32(pc + MpSpeed) = speed;
        float lengthOrOne = !(-length < 0f) ? 1f : length;
        float unit = 1f / lengthOrOne;
        float nx = dx * unit * speed, ny = dy * unit * speed, nz = dz * unit * speed;
        Span<float> pos1 = stackalloc float[3];
        if (accel > MoverTimeEpsilon)
        {
            mem.I32(tr + TrajectoryTime) = level_time;
            int duration = (int)(accel * MillisecondsPerSecond);
            mem.I32(tr + TrajectoryDuration) = duration;
            WriteVec(tr + TrajectoryBase, curr);
            SetDelta(tr, nx, ny, nz);
            mem.U8(tr) = TrAccelerate;
            BG_EvaluateTrajectory(tr, mem.I32(tr + TrajectoryDuration) + level_time, pos1);     // 0085b8d0
            for (int i = 0; i < 3; ++i)
                mem.F32(pc + MpPos1 + (uint)i * 4) = pos1[i];
        }
        else
        {
            WriteVec(pc + MpPos1, curr);
            pos1[0] = curr[0]; pos1[1] = curr[1]; pos1[2] = curr[2];
            if (mid > MoverTimeEpsilon)
            {
                mem.I32(tr + TrajectoryTime) = level_time;
                int duration = (int)(mem.F32(pc + MpMidTime) * MillisecondsPerSecond);
                mem.I32(tr + TrajectoryDuration) = duration;
                WriteVec(tr + TrajectoryBase, curr);
                float inv = MillisecondsPerSecond / (float)mem.I32(tr + TrajectoryDuration);
                float midTime = mem.F32(pc + MpMidTime);
                SetDelta(tr, nx * midTime * inv, ny * midTime * inv, nz * midTime * inv);
                mem.U8(tr) = TrLinearStop;
            }
            else
            {
                mem.I32(tr + TrajectoryTime) = level_time;
                mem.I32(tr + TrajectoryDuration) = (int)(mem.F32(pc + MpDecelTime) * MillisecondsPerSecond);
                WriteVec(tr + TrajectoryBase, curr);
                SetDelta(tr, nx, ny, nz);
                mem.U8(tr) = TrDecelerate;
            }
        }
        float midNow = mem.F32(pc + MpMidTime);
        mem.F32(pc + MpPos2) = nx * midNow + mem.F32(pc + MpPos1);
        mem.F32(pc + MpPos2 + 4) = ny * midNow + mem.F32(pc + MpPos1 + 4);
        mem.F32(pc + MpPos2 + 8) = nz * midNow + mem.F32(pc + MpPos1 + 8);
        WriteVec(pc + MpPos3, vPos);
        if (mem.I32(tr + TrajectoryTime) == 0)
        {
            int duration = mem.I32(tr + TrajectoryDuration);
            mem.I32(tr + TrajectoryTime) = 1;
            if (duration > 1)
                mem.I32(tr + TrajectoryDuration) = duration - 1;
        }
        TrajectoryNow(tr, curr);                                                                // 0085ba1a..0085ba51
    }

    void SetDelta(uint tr, float x, float y, float z)
    {
        mem.F32(tr + TrajectoryDelta) = x;
        mem.F32(tr + TrajectoryDelta + 4) = y;
        mem.F32(tr + TrajectoryDelta + 8) = z;
    }

    void WriteVec(uint to, ReadOnlySpan<float> v)
    {
        mem.F32(to) = v[0];
        mem.F32(to + 4) = v[1];
        mem.F32(to + 8) = v[2];
    }

    /// <summary>curr = the trajectory at level.time (its base for a non-moving type).</summary>
    void TrajectoryNow(uint tr, float[] curr)
    {
        Span<float> now = stackalloc float[3];
        EvaluateTrajectoryNow(tr, now);
        curr[0] = now[0]; curr[1] = now[1]; curr[2] = now[2];
    }
    // ===== t6mp 0085ba60: ScriptMover_SetupMoveSpeed(tr, vSpeed, total, accel, decel, vCurr, positions) (server 005f0ec0) =====
    // Like SetupMove but the velocity is given rather than the destination: a constant-velocity linear-stop trajectory (no accel / decel),
    // else the accelerate / constant / decelerate phases with the velocity as the cruise velocity; pos1 / pos2 / pos3 are the phase ends.
    void ScriptMover_SetupMoveSpeed(uint tr, float[] speed, float total, float accel, float decel, float[] curr, uint pc)
    {
        if (mem.U8(tr) != 0)
            TrajectoryNow(tr, curr);                                                            // 0085ba6f..0085baa0
        if (accel == 0f && decel == 0f)
        {
            mem.I32(tr + TrajectoryTime) = level_time;
            mem.I32(tr + TrajectoryDuration) = (int)(total * MillisecondsPerSecond);
            mem.F32(pc + MpMidTime) = total;
            mem.F32(pc + MpDecelTime) = 0f;
            WriteVec(tr + TrajectoryBase, curr);
            WriteVec(tr + TrajectoryDelta, speed);
            mem.U8(tr) = TrLinearStop;
            BG_EvaluateTrajectory(tr, level_time, curr);                                        // 0085bb24
            Span<float> end = stackalloc float[3];
            if (TrajectoryUsesBase(mem.U8(tr)))
            {
                end[0] = mem.F32(tr + TrajectoryBase); end[1] = mem.F32(tr + TrajectoryBase + 4); end[2] = mem.F32(tr + TrajectoryBase + 8);
            }
            else
                BG_EvaluateTrajectory(tr, mem.I32(tr + TrajectoryDuration) + level_time, end);   // 0085bb50
            WriteVec(pc + MpPos3, end);
            return;
        }
        float mid = (total - accel) - decel;
        mem.F32(pc + MpMidTime) = mid;
        mem.F32(pc + MpDecelTime) = decel;
        mem.F32(pc + MpSpeed) = MathF.Sqrt(speed[0] * speed[0] + speed[1] * speed[1] + speed[2] * speed[2]);
        if (accel != 0f)
        {
            mem.I32(tr + TrajectoryTime) = level_time;
            mem.I32(tr + TrajectoryDuration) = (int)(accel * MillisecondsPerSecond);
            WriteVec(tr + TrajectoryBase, curr);
            WriteVec(tr + TrajectoryDelta, speed);
            mem.U8(tr) = TrAccelerate;
            Span<float> p1 = stackalloc float[3];
            BG_EvaluateTrajectory(tr, mem.I32(tr + TrajectoryDuration) + level_time, p1);       // 0085bc0d
            WriteVec(pc + MpPos1, p1);
        }
        else
        {
            WriteVec(pc + MpPos1, curr);
            mem.I32(tr + TrajectoryTime) = level_time;
            if (mid != 0f)
            {
                mem.I32(tr + TrajectoryDuration) = (int)(mid * MillisecondsPerSecond);
                mem.U8(tr) = TrLinearStop;
            }
            else
            {
                mem.I32(tr + TrajectoryDuration) = (int)(decel * MillisecondsPerSecond);
                mem.U8(tr) = TrDecelerate;
            }
            WriteVec(tr + TrajectoryBase, curr);
            WriteVec(tr + TrajectoryDelta, speed);
        }
        float midNow = mem.F32(pc + MpMidTime);
        float[] p2 = [speed[0] * midNow + mem.F32(pc + MpPos1), midNow * speed[1] + mem.F32(pc + MpPos1 + 4), speed[2] * midNow + mem.F32(pc + MpPos1 + 8)];
        WriteVec(pc + MpPos2, p2);
        if (mem.F32(pc + MpDecelTime) != 0f)
        {
            // 0085bd0c..0085bd75: a decelerating trajectory from pos2 with the velocity, evaluated at its end
            uint local = T6GameMemory.SpectatorScratchAddress + MoverScratchOffset;
            int dur = (int)(mem.F32(pc + MpDecelTime) * MillisecondsPerSecond);
            mem.U8(local) = TrDecelerate;
            mem.I32(local + TrajectoryTime) = level_time;
            mem.I32(local + TrajectoryDuration) = dur;
            WriteVec(local + TrajectoryBase, p2);
            WriteVec(local + TrajectoryDelta, speed);
            Span<float> p3 = stackalloc float[3];
            BG_EvaluateTrajectory(local, level_time + dur, p3);
            WriteVec(pc + MpPos3, p3);
        }
        else
            WriteVec(pc + MpPos3, p2);
        TrajectoryNow(tr, curr);                                                                // 0085bd91..0085bdb9
    }

    /// <summary>A trajectory_t of scratch inside the reserved scratch range (past the spectator frame's playerState / clientState).</summary>
    const uint MoverScratchOffset = 0x2c00;
}
