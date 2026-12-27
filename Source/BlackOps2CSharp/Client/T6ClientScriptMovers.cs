using System.Buffers.Binary;
using System.Numerics;
using T6.Content.Gsc;
using T6.Content.LuiCod;

namespace T6.Game;

// The client script mover: the cgScriptMover_s a centity gets from a move / rotate command (cent->cScriptMover, +0x308),
// the nextState.lerp trajectories those commands write, and the per-frame evaluation of a client script entity
// (CG_ProcessFakeEntity's case 6: CG_CalcEntityLerpPositions 0043a3a0 -> CG_InterpolateEntityAngles 00439990 and
// CG_InterpolateEntityPosition 004389c0, their fake-entity halves).
//
// Two retail facts the port keeps (both read off the client, t6mp 004b9020 / the recovered 00485990 and 004389c0):
//  * CScriptMover_Rotate hands CScriptMover_SetupMove the SAME mover members CScriptMover_Move does (decelTime +0,
//    speed +8, midTime +0x10, pos1 / pos2 / pos3 +0x18 / +0x24 / +0x30); only CScriptMover_RotateSpeed uses the angular
//    set (+4, +0xc, +0x14, +0x3c..). A moveto and a rotateto on one entity share those members.
//  * Only the angular trajectory steps through its phases (CScriptMover_UpdateMove): the position's end is just the
//    "movedone" notify once its first trajectory has run out.
//
// The mover routines' clock is cg.bgs.time (cg +0x699d8), not cg.time: CScriptMover_SetupMove (t6mp 007c4260 / t6zm
// 007c37e0), CScriptMover_SetupMoveSpeed (007c4630 / 007c3bb0) and CScriptMover_MoveGravity's start (007c4a70 / 007c3ff0)
// read cgameGlob->bgs.time; CScriptMover_UpdateMove (00458880 / 005efd10) reads the thread's bgs (TLS +0x1a50, which
// CG_DrawActiveFrame points at &cg.bgs, t6mp 0055cb86) ->time (+0x10), the same word. bgs.time is the PREVIOUS frame's
// cg.time (see BgsTime), so every client mover trajectory (and every UpdateMove phase) starts one frame back. The only
// cg.time reader is CScriptMover_MoveGravity's trTime (t6mp 007c4ab5..007c4ace, cgArray[0].time); the per-frame pose
// (CG_InterpolateEntityAngles / Position) evaluates at cg.time (t6mp 006b4143). All six twins instruction-identical.
internal sealed partial class T6ClientScriptWorld
{
    internal sealed class ScriptMover
    {
        internal float DecelTime, ADecelTime, Speed, ASpeed, MidTime, AMidTime;
        internal Vector3 Pos1, Pos2, Pos3, APos1, APos2, APos3;
    }

    internal sealed partial class ClientCent
    {
        internal ScriptMover? Mover;        // cent->cScriptMover
    }

    static T6MissilePresentation.Trajectory ReadTrajectory(byte[] image, int offset)
    {
        int Int(int o) => BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(offset + o));
        float Float(int o) => BitConverter.Int32BitsToSingle(Int(o));
        return new(image[offset], Int(GL.trajectory_t.trTime), Int(GL.trajectory_t.trDuration),
            new(Float(GL.trajectory_t.trBase), Float(GL.trajectory_t.trBase + 4), Float(GL.trajectory_t.trBase + 8)),
            new(Float(GL.trajectory_t.trDelta), Float(GL.trajectory_t.trDelta + 4), Float(GL.trajectory_t.trDelta + 8)));
    }

    static void WriteTrajectory(byte[] image, int offset, T6MissilePresentation.Trajectory tr)
    {
        image[offset] = tr.Type;
        BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(offset + GL.trajectory_t.trTime), tr.Time);
        BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(offset + GL.trajectory_t.trDuration), tr.Duration);
        WriteVector(image, offset + GL.trajectory_t.trBase, tr.Base);
        WriteVector(image, offset + GL.trajectory_t.trDelta, tr.Delta);
    }

    const int PosTrajectory = GL.entityState_s.lerp + GL.LerpEntityState.pos;
    const int AposTrajectory = GL.entityState_s.lerp + GL.LerpEntityState.apos;

    // BG_EvaluateTrajectory with the stationary types (0, 1, 10, 14) answering their base, as every caller here guards.
    Vector3 EvaluateTrajectory(T6MissilePresentation.Trajectory tr, int time)
    {
        var dvars = engine.Dvars ?? throw new InvalidOperationException("Client trajectories require the client dvar owner.");
        return T6MissilePresentation.Evaluate(tr, time, name => dvars.GetFloat(dvars.FindVar(System.Text.Encoding.Latin1.GetBytes(name))));
    }

    // ===== cg.bgs.time (cg +0x699d8) =====
    // CG_DrawActiveFrame's clock (t6mp 0055ca91..0055caa3, t6zm 00541abf..00541ad1): oldTime = bgs.time = cg.time (the
    // time the previous frame left), then cg.time = the new frame's server time; a negative frametime resets oldTime
    // only, bgs.time keeps the old cg.time. CG_SetInitialSnapshot (t6mp 0068d7ee..0068d803, t6zm 00703ebe..00703ed3):
    // cg.time = bgs.time = oldTime = the snapshot's serverTime. CG_Init's memset leaves it 0 (a mover started from the
    // CSC main runs from time 0). The port's frame installs cg.time in several owners (admission, prediction), so the
    // world keeps the cg.time its client frame ran with (frameClientTime, at the end of T6ClientScriptRuntime.Frame) and
    // steps bgs.time from it at the client frame's start (CG_DrawActiveFrameClock): the host before the snapshot
    // admission (CG_ProcessSnapshots runs after the clock), else the client script frame.
    // PORT-OMITTED: CG_ProcessSnapshots' catch-up (t6mp 006455c2..006455ed: cg.time < snap->serverTime sets cg.time =
    // oldTime = bgs.time = serverTime) has no counterpart: the port's admission never installs a cg.time behind the
    // admitted snapshot (T6ClientConnection.BeginClientAdmission). The unrendered-client clock (t6mp 00704850, bgs.time =
    // the NEW time) runs only for a second local client (SCR_UpdateScreen 007eee80, lcn >= 1), which the port has none of.
    internal int BgsTime { get; private set; }
    int frameClientTime;
    bool frameClockRun;

    /// <summary>CG_DrawActiveFrame's bgs half (t6mp 0055ca9d): bgs.time = the cg.time the previous client frame left. A host
    /// calls it at the top of its client frame, before the snapshot admission; the client script frame runs it when the
    /// host did not (once per frame).</summary>
    internal void CG_DrawActiveFrameClock()
    {
        frameClockRun = true;
        BgsTime = frameClientTime;
    }

    public void CG_DrawActiveFrameClockOnce()
    {
        if (!frameClockRun) CG_DrawActiveFrameClock();
    }

    /// <summary>The end of the client frame: its cg.time is what the next frame's bgs.time takes.</summary>
    public void CG_EndActiveFrameClock()
    {
        frameClientTime = ClientTime;
        frameClockRun = false;
    }

    /// <summary>CG_SetInitialSnapshot (t6mp 0068d7f4, t6zm 00703ec4): bgs.time = cg.time = the snapshot's serverTime.</summary>
    internal void CG_SetInitialSnapshotClock(int serverTime)
    {
        BgsTime = serverTime;
        frameClientTime = serverTime;
    }

    // ===== CScriptMover_SetupMove (recovered 00484c60; t6mp 007c4260, t6zm 007c37e0) =====
    // vCurrPos is in / out: the command's start, re-read from a moving trajectory, and the position at bgs.time
    // under the new one on return.
    void SetupMove(byte[] image, int trajectory, Vector3 target, float totalTime, float accelTime, float decelTime,
        ref Vector3 current, ref float speed, ref float midTime, ref float decel, ref Vector3 pos1, ref Vector3 pos2, ref Vector3 pos3)
    {
        int time = BgsTime;
        var tr = ReadTrajectory(image, trajectory);
        float dx = target.X - current.X, dy = target.Y - current.Y, dz = target.Z - current.Z;
        if (tr.Type != 0) current = EvaluateTrajectory(tr, time);
        if (accelTime == 0f && decelTime == 0f)
        {
            int duration = (int)(totalTime * 1000f);
            midTime = totalTime;
            decel = 0f;
            pos3 = target;
            float scale = 1000f / duration;
            tr = new(4, time, duration, current, new(dx * scale, dy * scale, dz * scale));
            WriteTrajectory(image, trajectory, tr);
            current = EvaluateTrajectory(tr, time);
            return;
        }
        midTime = (totalTime - accelTime) - decelTime;
        decel = decelTime;
        float length = MathF.Sqrt(dy * dy + dx * dx + dz * dz);
        speed = (length * 2f) / ((totalTime * 2f - accelTime) - decelTime);
        if (0f <= -length) length = 1f;
        float inverse = 1f / length;
        Vector3 velocity = new(dx * inverse * speed, dy * inverse * speed, inverse * dz * speed);
        if (accelTime == 0f)
        {
            pos1 = current;
            if (midTime == 0f)
                tr = new(9, time, (int)(decel * 1000f), current, velocity);
            else
            {
                int duration = (int)(midTime * 1000f);
                float scale = 1000f / duration;
                tr = new(4, time, duration, current, new(velocity.X * midTime * scale, velocity.Y * midTime * scale, velocity.Z * midTime * scale));
            }
        }
        else
        {
            tr = new(8, time, (int)(accelTime * 1000f), current, velocity);
            pos1 = EvaluateTrajectory(tr, time + tr.Duration);
        }
        pos2 = new(velocity.X * midTime + pos1.X, velocity.Y * midTime + pos1.Y, velocity.Z * midTime + pos1.Z);
        pos3 = target;
        WriteTrajectory(image, trajectory, tr);
        current = EvaluateTrajectory(tr, time);
    }

    // ===== CScriptMover_SetupMoveSpeed (recovered 00485060; t6mp 007c4630, t6zm 007c3bb0) =====
    void SetupMoveSpeed(byte[] image, int trajectory, Vector3 velocity, float totalTime, float accelTime, float decelTime,
        ref Vector3 current, ref float speed, ref float midTime, ref float decel, ref Vector3 pos1, ref Vector3 pos2, ref Vector3 pos3)
    {
        int time = BgsTime;
        var tr = ReadTrajectory(image, trajectory);
        if (tr.Type != 0) current = EvaluateTrajectory(tr, time);
        if (accelTime == 0f && decelTime == 0f)
        {
            midTime = totalTime;
            decel = 0f;
            tr = new(4, time, (int)(totalTime * 1000f), current, velocity);
            WriteTrajectory(image, trajectory, tr);
            current = EvaluateTrajectory(tr, time);
            pos3 = EvaluateTrajectory(tr, time + tr.Duration);
            return;
        }
        midTime = (totalTime - accelTime) - decelTime;
        decel = decelTime;
        speed = MathF.Sqrt(velocity.X * velocity.X + velocity.Y * velocity.Y + velocity.Z * velocity.Z);
        if (accelTime == 0f)
        {
            pos1 = current;
            tr = midTime == 0f ? new(9, time, (int)(decel * 1000f), current, velocity)
                : new(4, time, (int)(midTime * 1000f), current, velocity);
        }
        else
        {
            tr = new(8, time, (int)(accelTime * 1000f), current, velocity);
            pos1 = EvaluateTrajectory(tr, time + tr.Duration);
        }
        pos2 = new(velocity.X * midTime + pos1.X, midTime * velocity.Y + pos1.Y, velocity.Z * midTime + pos1.Z);
        if (decel == 0f) pos3 = pos2;
        else
        {
            var last = new T6MissilePresentation.Trajectory(9, time, (int)(decel * 1000f), pos2, velocity);
            pos3 = EvaluateTrajectory(last, last.Time + last.Duration);
        }
        WriteTrajectory(image, trajectory, tr);
        current = EvaluateTrajectory(tr, time);
    }

    // ===== CScriptMover_UpdateMove (recovered 00448750; t6mp 00458880, t6zm 005efd10): the next phase of a trajectory
    // that ran out; true when done. Every trTime it writes, and the evaluation of a gravity / type 13 rest, is bgs.time. =====
    bool UpdateMove(byte[] image, int trajectory, float speed, float midTime, float decelTime, Vector3 pos1, Vector3 pos2, Vector3 pos3)
    {
        int time = BgsTime;
        var tr = ReadTrajectory(image, trajectory);
        byte type = tr.Type;
        int mid = (int)(midTime * 1000f);
        bool decelerate = type == 4;
        if (type == 8)
        {
            if (0 < mid)
            {
                float scale = 1000f / mid;
                WriteTrajectory(image, trajectory, new(4, time, mid, pos1,
                    new((pos2.X - pos1.X) * scale, (pos2.Y - pos1.Y) * scale, (pos2.Z - pos1.Z) * scale)));
                return false;
            }
            decelerate = true;
        }
        if (decelerate && 0f < decelTime)
        {
            float dx = pos3.X - pos2.X, dy = pos3.Y - pos2.Y, dz = pos3.Z - pos2.Z;
            float length = MathF.Sqrt(dy * dy + dx * dx + dz * dz);
            if (0f <= -length) length = 1f;
            float inverse = 1f / length;
            WriteTrajectory(image, trajectory, new(9, time, (int)(decelTime * 1000f), pos2,
                new(dx * inverse * speed, dy * inverse * speed, inverse * dz * speed)));
            return false;
        }
        Vector3 rest = type is 6 or 13 ? EvaluateTrajectory(tr, time) : pos3;
        WriteTrajectory(image, trajectory, new(0, time, tr.Duration, rest, tr.Delta));
        return true;
    }

    // The entity a mover command addresses: the shared prologue (a class number is "not an entity"), with the centity
    // members of a client script entity when it is one. A packet entity has its nextState image only: the mover flags
    // and the cgScriptMover_s have no reader below entity 0x400.
    (Entity Entity, ClientCent? Cent)? MoverTarget(GscInstance instance, scr_entref_t reference, uint address)
    {
        if (reference.classnum != 0) { GscVm.Scr_Error(instance, "not an entity", false); return null; }
        if (reference.client != 0) throw new GscTrapException(address, "Client mover command has no local-client owner.");
        if (reference.entnum == ClientNum && FakeEntities.FindEntity(reference.entnum) == null)
            throw new GscTrapException(address, "A mover command on the predicted player entity needs the predicted centity pose owner.");
        var entity = RequireEntity(reference.entnum);
        return (entity, FindClientCent(reference.entnum));
    }

    // CScrCmdGetCommandTimes (recovered 00484ae0): (total, accel, decel) from parameters 1..3.
    static bool CommandTimes(GscInstance instance, out float total, out float accel, out float decel)
    {
        accel = decel = 0f;
        total = (float)GscVm.Scr_GetFloat(instance, 1);
        if (total <= 0f) { GscVm.Scr_ParamError(instance, 1, "total time must be positive"); return false; }
        if (total < 0.001f) total = 0.001f;
        uint count = instance.gScrVmPub.outparamcount;
        if (count >= 3)
        {
            accel = (float)GscVm.Scr_GetFloat(instance, 2);
            if (accel < 0f) { GscVm.Scr_ParamError(instance, 2, "accel time must be nonnegative"); return false; }
            if (count >= 4)
            {
                decel = (float)GscVm.Scr_GetFloat(instance, 3);
                if (decel < 0f) { GscVm.Scr_ParamError(instance, 3, "decel time must be nonnegative"); return false; }
            }
        }
        if (total < accel + decel)
        {
            float widened = total * BitConverter.Int32BitsToSingle(0x3f800004);
            if (widened < accel + decel)
            {
                GscVm.Scr_Error(instance, "accel time plus decel time is greater than total time", false);
                return false;
            }
            total = widened;
        }
        return true;
    }

    static Vector3 GetVector(GscInstance instance, uint index)
    {
        Span<float> value = stackalloc float[3];
        GscVm.Scr_GetVector(instance, index, value);
        return new(value[0], value[1], value[2]);
    }

    // ===== CScriptMover_Move (recovered 00485410) =====
    void MoverMove(Entity entity, ClientCent? cent, Vector3 target, float total, float accel, float decel)
    {
        var mover = cent == null ? new ScriptMover() : cent.Mover ??= new();
        Vector3 current = entity.Origin;
        SetupMove(entity.Image, PosTrajectory, target, total, accel, decel, ref current,
            ref mover.Speed, ref mover.MidTime, ref mover.DecelTime, ref mover.Pos1, ref mover.Pos2, ref mover.Pos3);
        entity.Touch();
    }

    // ===== CScriptMover_Rotate (recovered 00485990): the linear members, see the header =====
    void MoverRotate(Entity entity, ClientCent? cent, Vector3 target, float total, float accel, float decel)
    {
        var mover = cent == null ? new ScriptMover() : cent.Mover ??= new();
        Vector3 current = entity.Angles;
        SetupMove(entity.Image, AposTrajectory, target, total, accel, decel, ref current,
            ref mover.Speed, ref mover.MidTime, ref mover.DecelTime, ref mover.Pos1, ref mover.Pos2, ref mover.Pos3);
        entity.Touch();
    }

    // ===== CScrCmd_MoveTo (t6mp 0068c430, body 00485700): (position, time [, accel [, decel]]) =====
    internal void MoveTo(GscInstance instance, scr_entref_t reference)
    {
        if (MoverTarget(instance, reference, 0x0068c430) is not var (entity, cent)) return;
        if (cent != null) cent.Flags |= 0x40000000;
        Vector3 target = GetVector(instance, 0);
        if (!CommandTimes(instance, out float total, out float accel, out float decel)) return;
        MoverMove(entity, cent, target, total, accel, decel);
    }

    // ===== CScrEnt_MoveAxis (recovered 00485800): movex 00684a60 / movey 004033c0 / movez 004433f0 =====
    internal void MoveAxis(GscInstance instance, scr_entref_t reference, int axis, uint address)
    {
        if (MoverTarget(instance, reference, address) is not var (entity, cent)) return;
        if (cent != null) cent.Flags |= 0x40000000;
        float amount = (float)GscVm.Scr_GetFloat(instance, 0);
        if (!CommandTimes(instance, out float total, out float accel, out float decel)) return;
        Vector3 target = entity.Origin;
        target[axis] = amount + target[axis];
        MoverMove(entity, cent, target, total, accel, decel);
    }

    // ===== CScrCmd_RotateTo (t6mp 004b9020, body 00485c70): each angle taken to the nearest turn of the current one =====
    internal void RotateTo(GscInstance instance, scr_entref_t reference)
    {
        if (MoverTarget(instance, reference, 0x004b9020) is not var (entity, cent)) return;
        if (cent != null) cent.Flags |= 0x80000000;
        Vector3 requested = GetVector(instance, 0);
        if (!CommandTimes(instance, out float total, out float accel, out float decel)) return;
        Vector3 target = default;
        for (int axis = 0; axis < 3; ++axis)
        {
            float current = entity.Angles[axis];
            float turn = (requested[axis] - current) * BitConverter.Int32BitsToSingle(0x3b360b61);
            target[axis] = (turn - MathF.Floor(turn + 0.5f)) * 360f + current;
        }
        MoverRotate(entity, cent, target, total, accel, decel);
    }

    // ===== CScriptEnt_RotateAxis (recovered 00485ae0): rotatepitch 00518ca0 / rotateyaw 00521170 / rotateroll 00507600 =====
    internal void RotateAxis(GscInstance instance, scr_entref_t reference, int axis, uint address)
    {
        if (MoverTarget(instance, reference, address) is not var (entity, cent)) return;
        if (cent != null) cent.Flags |= 0x80000000;
        float amount = (float)GscVm.Scr_GetFloat(instance, 0);
        if (!CommandTimes(instance, out float total, out float accel, out float decel)) return;
        Vector3 target = entity.Angles;
        target[axis] = amount + target[axis];
        MoverRotate(entity, cent, target, total, accel, decel);
    }

    // ===== CScrCmd_RotateVelocity (t6mp 006f2620, body 00485dd0) -> CScriptMover_RotateSpeed (00485a50) =====
    // The angular members; the pose angles themselves are the in / out current value.
    internal void RotateVelocity(GscInstance instance, scr_entref_t reference)
    {
        if (MoverTarget(instance, reference, 0x006f2620) is not var (entity, cent)) return;
        if (cent != null) cent.Flags |= 0x80000000;
        Vector3 velocity = GetVector(instance, 0);
        if (!CommandTimes(instance, out float total, out float accel, out float decel)) return;
        var mover = cent == null ? new ScriptMover() : cent.Mover ??= new();
        Vector3 angles = entity.Angles;
        SetupMoveSpeed(entity.Image, AposTrajectory, velocity, total, accel, decel, ref angles,
            ref mover.ASpeed, ref mover.AMidTime, ref mover.ADecelTime, ref mover.APos1, ref mover.APos2, ref mover.APos3);
        entity.Angles = angles;
        entity.Touch();
    }

    // ===== CScrCmd_MoveGravity (t6mp 007c4b20, body 00485570) -> CScriptMover_MoveGravity (t6mp 007c4a70) =====
    // (velocity, time): a gravity trajectory from the current position; the duration is time * 10000 (t6mp 00bf6424).
    // No mover flag is set, so no "movedone" follows. The current position is evaluated at bgs.time (007c4a80), the
    // trajectory starts at cg.time (007c4ab5..007c4ace: cgArray[0].time); the closing evaluation at bgs.time (007c4afd,
    // tail call) writes the caller's local copy of the pose origin (007c4c46..007c4c8e), which is discarded.
    internal void MoveGravity(GscInstance instance, scr_entref_t reference)
    {
        if (MoverTarget(instance, reference, 0x007c4b20) is not var (entity, _)) return;
        Vector3 velocity = GetVector(instance, 0);
        static bool Bad(float value) => (BitConverter.SingleToUInt32Bits(value) & 0x7f800000) == 0x7f800000;
        if (Bad(velocity.X) || Bad(velocity.Y) || Bad(velocity.Z))
        {
            GscVm.Scr_Error(instance, string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"invalid velocity parameter in client movegravity command: {velocity.X:F6} {velocity.Y:F6} {velocity.Z:F6}"), false);
            return;
        }
        float total = (float)GscVm.Scr_GetFloat(instance, 1);
        var tr = ReadTrajectory(entity.Image, PosTrajectory);
        Vector3 current = entity.Origin;
        if (tr.Type != 0) current = EvaluateTrajectory(tr, BgsTime);
        WriteTrajectory(entity.Image, PosTrajectory, new(6, ClientTime, (int)(total * 10000f), current, velocity));
        entity.Touch();
    }

    // ===== CG_ProcessFakeEntity (00437410), case 6: the pose of a client script mover this frame =====
    partial void ProcessClientScriptMover(T6ClientScriptRuntime runtime, int number, Entity entity, ClientCent cent)
    {
        var instance = runtime.Instance;
        uint flags2 = BinaryPrimitives.ReadUInt32LittleEndian(entity.Image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.eFlags2));
        if ((flags2 & 0x80000000) != 0)
            throw new GscTrapException(0x0043a3a0, "A client script mover with eFlags2 0x80000000 needs CG_UpdateMoverRecord (the mover record owner).");
        // CG_ScriptedAnimUpdate (00416db0): a scripted mover is posed by its animation, not by its trajectories.
        ScriptedAnimUpdate(number, entity, cent);
        if (cent.Scripted != null)
        {
            ScriptedAnimTransformForEntity(number, entity, cent);
            LerpOriginAnglesError(entity, cent);
            return;
        }
        ApplyClientEntityLink(number, entity, cent);
        int time = ClientTime;
        // CG_InterpolateEntityAngles (00439990), entities 0x400 and up.
        InterpolateAngles();
        // CG_InterpolateEntityPosition (004389c0), entities 0x400 and up.
        entity.Origin = EvaluateTrajectory(ReadTrajectory(entity.Image, PosTrajectory), time);
        var pos = ReadTrajectory(entity.Image, PosTrajectory);
        if ((cent.Flags & 0x40000000) != 0 && pos.Duration + pos.Time < time)
        {
            cent.Flags &= ~0x40000000u;
            GscVm.CScr_NotifyNum(instance, 0, number, 0, instance.scr_const!["movedone"], 0);
            if (FakeEntities.FindEntity(number) != entity) return;
        }
        InterpolateAngles();

        void InterpolateAngles()
        {
            var apos = ReadTrajectory(entity.Image, AposTrajectory);
            entity.Angles = EvaluateTrajectory(apos, time);
            if ((cent.Flags & 0x80000000) == 0 || apos.Duration + apos.Time >= time) return;
            var mover = cent.Mover ?? throw new GscTrapException(0x00439990,
                "A rotating client entity without a cgScriptMover_s (retail dereferences NULL).");
            bool done = UpdateMove(entity.Image, AposTrajectory, mover.Speed, mover.MidTime, mover.DecelTime, mover.Pos1, mover.Pos2, mover.Pos3);
            entity.Touch();
            if (!done) return;
            cent.Flags &= 0x7fffffff;
            GscVm.CScr_NotifyNum(instance, 0, number, 0, instance.scr_const!["rotatedone"], 0);
        }
    }

    // CG_EntGetLinkToParent / CG_LinkTransformForEntity for a client script mover (T6ClientScriptLinks.cs).
    partial void ApplyClientEntityLink(int number, Entity entity, ClientCent cent);
}

internal static class T6ClientScriptMoverBuiltins
{
    internal static void Register()
    {
        Method(0x0068c430, (world, instance, reference) => world.MoveTo(instance, reference));
        Method(0x00684a60, (world, instance, reference) => world.MoveAxis(instance, reference, 0, 0x00684a60));
        Method(0x004033c0, (world, instance, reference) => world.MoveAxis(instance, reference, 1, 0x004033c0));
        Method(0x004433f0, (world, instance, reference) => world.MoveAxis(instance, reference, 2, 0x004433f0));
        Method(0x007c4b20, (world, instance, reference) => world.MoveGravity(instance, reference));
        Method(0x004b9020, (world, instance, reference) => world.RotateTo(instance, reference));
        Method(0x00518ca0, (world, instance, reference) => world.RotateAxis(instance, reference, 0, 0x00518ca0));
        Method(0x00521170, (world, instance, reference) => world.RotateAxis(instance, reference, 1, 0x00521170));
        Method(0x00507600, (world, instance, reference) => world.RotateAxis(instance, reference, 2, 0x00507600));
        Method(0x006f2620, (world, instance, reference) => world.RotateVelocity(instance, reference));
    }

    static void Method(uint address, Action<T6ClientScriptWorld, GscInstance, scr_entref_t> body) =>
        GscNatives.Register(address, (GscBuiltinMethod)((instance, reference) =>
            body(T6ClientEntityQueryBuiltins.World(instance, address), instance, reference)));
}
