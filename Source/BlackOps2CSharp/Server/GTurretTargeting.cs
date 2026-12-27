using System.Numerics;
using T6.Content.Gsc;
using TI = T6.Game.GL.TurretInfo;
using VD = T6.Content.Loader.L.VehicleDef;

namespace T6.Game;

// ============================================================================
// Turret targeting (Docs/T6VehiclePort.md, group 2): the automatic non-AI think (the sentry gun and the killstreak / TOW
// turret), target selection, visibility, aiming, the convergence of the gun angles with the turret_on_target /
// turret_not_on_target notifies, scanning, the drop pitch and the script methods about targets. Transcribed from the t6mp
// bodies; the dedicated server's Misc\turret.cpp and CIL_library\source_part128.cpp name them.
//
// t6mp differs from the dedicated server in these bodies: the aim functions carry one more argument (`engage`: 0 only
// drops the turret to its idle state while it keeps the target position); turret_CanTargetPoint / turret_CanTargetSentient
// read the WORLD tag position (G_DObjGetWorldTagPos 0062c2a0) instead of the local tag matrix; turret_CanTargetSentient has
// no zombies ordering (both of its state branches are the same code); turret_findBestGroundKillstreakTarget has no session
// mode test.
//
// Register conventions of the t6mp bodies (usercall): most take the turret in esi or eax; they are plain parameters here.
// ============================================================================

internal sealed partial class T6ServerGame
{
    // TurretInfo.flags bits these bodies test (the names follow their use).
    const int TURRET_FLAG_MISS_OFFSET = 8;              // the miss offset of the current target is chosen
    const int TURRET_FLAG_HAS_TARGET = 0x40;
    const int TURRET_FLAG_PITCH_CAP_ACTIVE = 0x100, TURRET_FLAG_PITCH_CAP = 0x200, TURRET_FLAG_PITCH_CAP_BELOW = 0x400;
    const int TURRET_FLAG_TARGET_IS_TURRET = 0x10000;
    const int TURRET_FLAG_SCANNING = 0x80000, TURRET_FLAG_SCAN_REVERSE = 0x100000, TURRET_FLAG_NO_SCAN = 0x200000;

    // TurretRotateState (TurretInfo +0x10c).
    const int TURRET_ROTATE_STOPPED = 0, TURRET_ROTATE_STOPPING = 1, TURRET_ROTATE_MOVING = 2;

    /// <summary>s.lerp.u.turret.flags bit 0x40: the turret is rotating (the client's rotation sound).</summary>
    const int TURRET_LERP_ROTATING = 0x40;

    /// <summary>The team masks turret_findBestTarget indexes with the turret's team (t6mp 0086f8f8..0086f93c).</summary>
    static readonly int[] s_turretEnemyTeamMasks = [0, 0x1fc, 0x1fa, 0x1f6, 0x1ee, 0x1de, 0x1be, 0x17e, 0xfe, 0];

    /// <summary>The script strings the turret think paths notify and look up, resolved once.</summary>
    sealed class TurretConsts(T6ServerGame g)
    {
        public readonly ushort turretstatechange = g.scr_const["turretstatechange"], turret_scan_start = g.scr_const["turret_scan_start"],
            turret_scan_stop = g.scr_const["turret_scan_stop"], turret_target_aquired = g.scr_const["turret_target_aquired"],
            turret_target_lost = g.scr_const["turret_target_lost"], turret_on_target = g.scr_const["turret_on_target"],
            turret_not_on_target = g.scr_const["turret_not_on_target"], tag_flash = g.scr_const["tag_flash"],
            tag_aim = g.scr_const["tag_aim"], tag_aim_pitch = g.scr_const["tag_aim_pitch"], tag_barrel = g.scr_const["tag_barrel"],
            tag_butt = g.scr_const["tag_butt"];
    }

    /// <summary>Test seam: every notify of the turret think paths (the entity number and the script string), before it is sent.</summary>
    internal Action<int, ushort>? TurretNotifyHook { get; set; }

    /// <summary>Scr_NotifyNum (00415b40) of a turret notify without parameters.</summary>
    void TurretNotify(uint self, ushort name)
    {
        TurretNotifyHook?.Invoke(mem.I32(self + GE.s_number), name);
        GscVm.Scr_NotifyNum(inst, mem.I32(self + GE.s_number), 0, name, 0);
    }

    TurretConsts? turretConsts_;
    TurretConsts turretConst => turretConsts_ ??= new TurretConsts(this);

    // ---- the angle arithmetic these bodies inline ----


    /// <summary>AngleNormalize180 as the SSE bodies inline it: t = a * (1 / 360); (t - floor(t + 0.5)) * 360.</summary>
    static float TurretNormalize180(float angle)
    {
        float t = angle * TurretInv360;
        return (t - T6Angles.SseFloor(t + 0.5f)) * 360.0f;
    }

    // ===== t6mp 0062c920: AngleNormalize360 =====
    // t = a * (1 / 360); r = (t - floor(t)) * 360; r - 360 when that is not negative.
    static float TurretNormalize360(float angle)
    {
        float t = angle * TurretInv360;
        float r = (t - T6Angles.SseFloor(t)) * 360.0f;
        float wrapped = r - 360.0f;
        return wrapped >= 0.0f ? wrapped : r;
    }

    // ===== t6mp 00600430: AngleDelta(a, b) on the x87 stack =====
    // (a - b) * (1 / 360) kept unrounded for floor(p + 0.5), its float copy (fst dword) is what the floor is taken from; the
    // result stays on the stack (53-bit).
    static double TurretAngleDeltaX87(float a, float b)
    {
        double p = ((double)a - (double)b) * (double)TurretInv360;
        float x = (float)p;
        return ((double)x - Math.Floor(p + 0.5)) * 360.0;
    }

    // ===== t6mp 005a6ed0: LinearTrackAngle(target, current, rate, deltaTime) =====
    // The target is brought within 180 degrees of the current angle; a step of rate * deltaTime toward it unless the
    // remaining difference is within 0.001 or smaller than the step (then the target itself); the result is wrapped to
    // [-180, 180) on the x87 stack and stored as a float.
    static float LinearTrackAngle(float target, float current, float rate, float deltaTime)
    {
        if (target - current > 180.0f)
        {
            do
                target -= 360.0f;
            while (target - current > 180.0f);
        }
        if (-180.0f > target - current)
        {
            do
                target += 360.0f;
            while (-180.0f > target - current);
        }
        float step = rate * deltaTime;
        float diff = target - current;
        if (!(diff > 0.0f))
            step = -step;
        diff = MathF.Abs(diff);
        float result = diff > 0.001f && !(MathF.Abs(step) > diff) ? step + current : target;
        double p = (double)result * (double)TurretInv360;
        float x = (float)p;
        return (float)(((double)x - Math.Floor(p + 0.5)) * 360.0);
    }

    // ===== t6mp 006c32d0: vectosignedangles(vec, angles) =====
    // A vertical vector: pitch 90 when -z >= 0, else -90, yaw 0. Else yaw = (float)atan2(y, x) * 180 * (1 / pi) and
    // pitch = (float)atan2(z, sqrt(x*x + y*y)) * -180 * (1 / pi); roll 0. (The CRT's double atan2, 00a749c8.)
    static void VecToSignedAngles(ReadOnlySpan<float> vec, Span<float> angles)
    {
        if (vec[1] == 0.0f && vec[0] == 0.0f)
        {
            angles[0] = -vec[2] >= 0.0f ? 90.0f : -90.0f;
            angles[1] = 0.0f;
            angles[2] = 0.0f;
            return;
        }
        float yaw = (float)T6Sse2Atan2.Atan2((double)vec[1], (double)vec[0]);
        yaw *= 180.0f;
        yaw *= 0.31830987f;
        float forward = MathF.Sqrt(vec[0] * vec[0] + vec[1] * vec[1]);
        float pitch = (float)T6Sse2Atan2.Atan2((double)vec[2], (double)forward);
        pitch *= -180.0f;
        pitch *= 0.31830987f;
        angles[0] = pitch;
        angles[1] = yaw;
        angles[2] = 0.0f;
    }

    // The angles of a direction in the turret's frame: vectosignedangles (006c32d0), AnglesToAxis (004d01f0), MatrixMultiply
    // (005b11f0) by the transposed turret axis (004b9ac0), AxisToAngles (005f4590).
    static void TurretLocalAngles(ReadOnlySpan<float> dir, ReadOnlySpan<float> turretAxisTransposed, Span<float> angles)
    {
        Span<float> signed = stackalloc float[3];
        Span<float> aim = stackalloc float[9];
        Span<float> delta = stackalloc float[9];
        VecToSignedAngles(dir, signed);
        GscBuiltinsCommon.AnglesToAxis(signed, aim);
        for (int i = 0; i < 3; ++i)
            for (int j = 0; j < 3; ++j)                                                         // 005b11f0
                delta[i * 3 + j] = aim[i * 3] * turretAxisTransposed[j] + aim[i * 3 + 1] * turretAxisTransposed[3 + j]
                    + aim[i * 3 + 2] * turretAxisTransposed[6 + j];
        GscBuiltinsCommon.AxisToAngles(delta, angles);
    }

    // AnglesToAxis of the turret's angles, transposed (004d01f0 then 004b9ac0).
    void TurretAxisTransposed(uint self, Span<float> transposed)
    {
        Span<float> axis = stackalloc float[9];
        Span<float> angles = [mem.F32(self + GE.r_currentAngles), mem.F32(self + GE.r_currentAngles + 4), mem.F32(self + GE.r_currentAngles + 8)];
        GscBuiltinsCommon.AnglesToAxis(angles, axis);
        transposed[0] = axis[0]; transposed[1] = axis[3]; transposed[2] = axis[6];
        transposed[3] = axis[1]; transposed[4] = axis[4]; transposed[5] = axis[7];
        transposed[6] = axis[2]; transposed[7] = axis[5]; transposed[8] = axis[8];
    }

    // ===== t6mp 004299a0: Vec3Normalize =====
    static void TurretVec3Normalize(Span<float> v)
    {
        float length = MathF.Sqrt((v[0] * v[0] + v[1] * v[1]) + v[2] * v[2]);
        if (-length >= 0.0f)
            length = 1.0f;
        float inverse = 1.0f / length;
        v[0] *= inverse;
        v[1] *= inverse;
        v[2] *= inverse;
    }

    /// <summary>The rotate-state step of a turret that is not turning (e.g. t6mp 0086f0b3..0086f0ef): moving -> stopping (the
    /// rotating bit stays for a frame), stopping -> stopped (the bit is cleared).</summary>
    void TurretRotateSettle(uint self)
    {
        uint info = TurretInfoOf(self);
        int state = mem.I32(info + TI.turretRotateState);
        if (state == TURRET_ROTATE_MOVING)
        {
            mem.I32(info + TI.turretRotateState) = TURRET_ROTATE_STOPPING;
            mem.I32(self + TurretLerpFlags) |= TURRET_LERP_ROTATING;
        }
        else if (state == TURRET_ROTATE_STOPPING)
        {
            mem.I32(info + TI.turretRotateState) = TURRET_ROTATE_STOPPED;
            mem.I32(self + TurretLerpFlags) &= ~TURRET_LERP_ROTATING;
        }
    }

    // ===== t6mp 006f8f60 / 00498980: Sentient_FirstSentient(teamMask) / Sentient_NextSentient(sentient, teamMask) =====
    // The first sentient in use from the given slot on whose team bit is in the mask or whose team is 0; none: 0.
    uint Sentient_FirstSentient(int teamMask) => SentientFrom(0, teamMask);

    uint Sentient_NextSentient(uint sentient, int teamMask) =>
        SentientFrom((int)((sentient - LevelU32(GL.level_locals_t.sentients)) / SentientSize) + 1, teamMask);

    uint SentientFrom(int index, int teamMask)
    {
        uint sentients = LevelU32(GL.level_locals_t.sentients);
        for (; index < SentientCount; ++index)
        {
            uint s = sentients + (uint)(index * SentientSize);
            if (mem.U8(s + 0x80) == 0)
                continue;
            int team = mem.I32(s + 4);
            if ((teamMask & (1 << (team & 0x1f))) != 0 || team == 0)
                return s;
        }
        return 0;
    }

    // ===== t6mp 006e2860: VEH_IsPlayerDriving(ent) (server 00615810) =====
    // A client in a vehicle (ps.eFlags 0x4000) whose owner entity is a vehicle that is neither on a path nor goal-driven
    // (vehicle_t.flags & 3 == 0) and not artillery (VehicleDef.type 5).
    bool VEH_IsPlayerDriving(uint ent)
    {
        uint client = mem.U32(ent + GE.client);
        if (client == 0 || (mem.U32(client + GL.playerState_s.eFlags) & 0x4000) == 0)
            return false;
        ushort ownerNum = mem.U16(ent + GE.r_ownerNum);
        if (ownerNum == 0)
            return false;
        uint vehicle = mem.U32(T6GameMemory.Ent(ownerNum - 1) + (uint)GL.gentity_t.vehicle);
        if (vehicle == 0 || (mem.U8(vehicle + GL.vehicle_t.flags) & 3) != 0)
            return false;
        return Database.Memory.U16(VehicleDefs.Def(mem.I16(vehicle + GL.vehicle_t.defIndex)) + VD.type) != 5;   // 006e28aa 0044f950
    }

    // ===== t6mp 0086ec90: Turret_PredictPosition(ps in esi, pos in edi) (server 0063d640) =====
    // The position after turret_TargetLeadBias server frames of the player's velocity (a linear trajectory from level.time);
    // 8 lower while the player holds a weapon of offhand slot 3 (equipment).
    void Turret_PredictPosition(uint ps, Span<float> pos)
    {
        Span<float> start = [pos[0], pos[1], pos[2]];
        if (WeaponDefs.Def(mem.U32(ps + GL.playerState_s.weapon)).offhandSlot == 3)             // 0086ecba 005846f0
            start[2] -= 8.0f;
        Span<float> delta = [mem.F32(ps + GL.playerState_s.velocity), mem.F32(ps + GL.playerState_s.velocity + 4), mem.F32(ps + GL.playerState_s.velocity + 8)];
        int atTime = DvarInt("turret_TargetLeadBias") * 50 + level_time;                        // 0086ed16 00441060
        // BG_EvaluateTrajectory (0047f7a0) of {trType 3, trTime level.time, trBase, trDelta}.
        float t = (float)(atTime - level_time) * TrajectoryDeltaMin;
        Linear(start, delta, t, pos);
    }

    // ===== t6mp 004f8890: turret_CanTargetPoint(self, vPoint, vSource, localAngles) (server 0063d260) =====
    // From the world position of tag_flash: the direction to the point in the turret's frame, pitch and yaw wrapped to
    // [-180, 180). Both must be inside the arcs. vSource receives the tag position.
    bool turret_CanTargetPoint(uint self, ReadOnlySpan<float> vPoint, Span<float> vSource, Span<float> localAngles)
    {
        if (!G_DObjGetWorldTagPos(self, turretConst.tag_flash, out Vector3 flash))             // 004f88ac 0062c2a0
            return false;
        uint info = TurretInfoOf(self);
        Span<float> transposed = stackalloc float[9];
        TurretAxisTransposed(self, transposed);
        Span<float> dir = [vPoint[0] - flash.X, vPoint[1] - flash.Y, vPoint[2] - flash.Z];
        Span<float> angles = stackalloc float[3];
        TurretLocalAngles(dir, transposed, angles);
        localAngles[0] = TurretNormalize180(angles[0]);
        localAngles[1] = TurretNormalize180(angles[1]);
        for (uint i = 0; i < 2; ++i)                                                            // 004f8a80..004f8aa3
        {
            float angle = localAngles[(int)i];
            if (angle > mem.F32(info + TI.arcmax + i * 4) || mem.F32(info + TI.arcmin + i * 4) > angle)
                return false;
        }
        vSource[0] = flash.X;
        vSource[1] = flash.Y;
        vSource[2] = flash.Z;
        return true;
    }

    // ===== t6mp 00573490: turret_CanTargetSentient(self, sentient, targetPos, vSource, localAngles) (server 0063d720) =====
    // targetPos: a player's body view origin, lowered by 10 (standing) or 5 (crouched) and led by Turret_PredictPosition;
    // anything else: its eye. From the world position of tag_aim_pitch: the yaw to it must be inside the yaw arc; the pitch
    // to it, or else the pitch to the (led) origin + 2, must be inside the pitch arc. When only the origin's pitch fits the
    // target position becomes the entity's origin + 2; when the two pitches are on opposite sides of the arc the turret
    // aims level at the target's eye height... (the 005738d4 tail: pitch 0, targetPos.z = the tag's z).
    bool turret_CanTargetSentient(uint self, uint sentient, Span<float> targetPos, Span<float> vSource, Span<float> localAngles)
    {
        uint ent = mem.U32(sentient);
        Span<float> entOrigin = [mem.F32(ent + GE.r_currentOrigin), mem.F32(ent + GE.r_currentOrigin + 4), mem.F32(ent + GE.r_currentOrigin + 8)];
        uint client = mem.U32(ent + GE.client);
        if (client != 0)
        {
            Turret_PredictPosition(client, entOrigin);                                          // 005734de 0086ec90
            float[] body = G_GetPlayerBodyViewOrigin(client);                                   // 005734f5 004c7dd0
            int viewHeight = mem.I32(client + GL.playerState_s.viewHeightTarget);
            float lower = viewHeight == 0x3c ? 10.0f : viewHeight == 0x28 ? 5.0f : 0.0f;
            targetPos[0] = body[0];
            targetPos[1] = body[1];
            targetPos[2] = body[2] - lower;
            Turret_PredictPosition(client, targetPos);
        }
        else
        {
            float[] eye = Sentient_GetEye(sentient);                                            // 00573544 006180a0
            targetPos[0] = eye[0];
            targetPos[1] = eye[1];
            targetPos[2] = eye[2];
        }
        if (!G_DObjGetWorldTagPos(self, turretConst.tag_aim_pitch, out Vector3 pivot))          // 0057355e 0062c2a0
            return false;
        uint info = TurretInfoOf(self);
        Span<float> transposed = stackalloc float[9];
        TurretAxisTransposed(self, transposed);
        Span<float> dir = [targetPos[0] - pivot.X, targetPos[1] - pivot.Y, targetPos[2] - pivot.Z];
        Span<float> eyeAngles = stackalloc float[3];
        TurretLocalAngles(dir, transposed, eyeAngles);
        dir[0] = entOrigin[0] - pivot.X;
        dir[1] = entOrigin[1] - pivot.Y;
        dir[2] = entOrigin[2] - pivot.Z + 2.0f;
        Span<float> originAngles = stackalloc float[3];
        TurretLocalAngles(dir, transposed, originAngles);

        localAngles[1] = TurretNormalize180(eyeAngles[1]);
        vSource[0] = pivot.X;
        vSource[1] = pivot.Y;
        vSource[2] = pivot.Z;
        float yaw = localAngles[1];
        if (yaw > mem.F32(info + TI.arcmax + 4) || mem.F32(info + TI.arcmin + 4) > yaw)
            return false;                                                                       // 0057375d..00573774
        float eyePitch = TurretNormalize180(eyeAngles[0]);
        float originPitch = TurretNormalize180(originAngles[0]);
        float arcMin = mem.F32(info + TI.arcmin), arcMax = mem.F32(info + TI.arcmax);
        localAngles[0] = eyePitch;
        bool above;                                                                             // the eye is beyond arcmax[0]
        if (eyePitch > arcMax)
            above = true;
        else if (arcMin > eyePitch)
            above = false;
        else
            return true;                                                                        // 005738e0
        localAngles[0] = originPitch;
        if (originPitch > arcMax)
        {
            if (above)
                return false;                                                                   // 005738d0
        }
        else if (arcMin > originPitch)
        {
            if (!above)
                return false;                                                                   // 005738fa
        }
        else
        {
            targetPos[0] = mem.F32(ent + GE.r_currentOrigin);                                   // 0057390b
            targetPos[1] = mem.F32(ent + GE.r_currentOrigin + 4);
            targetPos[2] = mem.F32(ent + GE.r_currentOrigin + 8) + 2.0f;
            return true;
        }
        localAngles[0] = 0.0f;                                                                  // 005738d4
        targetPos[2] = pivot.Z;
        return true;
    }

    // ===== t6mp 00516530: turret_SightTrace(start, end, passEnt1, passEnt2, turret) (server 0063e5c0) =====
    // Whether something blocks the line: smoke (SV_FX_GetVisibility 00466730 below 0.2) or the sight trace
    // (SV_SightTracePoint 00441c10) with the mask of the turret kind, less bit 0x10.
    bool turret_SightTrace(ReadOnlySpan<float> start, ReadOnlySpan<float> end, int passEnt1, int passEnt2, uint turret)
    {
        if (0.2f > SV_FX_GetVisibility(new Vector3(start[0], start[1], start[2]), new Vector3(end[0], end[1], end[2])))
            return true;
        uint mask = turret == 0 ? 0x801803u : (mem.I32(TurretInfoOf(turret) + TI.flags) & TURRET_FLAG_TOW) != 0 ? 0x280e893u : 0x801c03u;
        int hit = 0;
        SV_SightTracePoint(ref hit, start, end, new SightContext(mask & 0xffffffef, passEnt1, passEnt2, StaticModels: false, Locational: false));
        return hit != 0;
    }

    // ===== t6mp 0086f3e0: turret_isTargetVisible(self in esi, target, distSqr) (server 0063e6d0) =====
    // Not a player driving a vehicle; within the range (a tow turret has none); aimable (turret_CanTargetSentient for a
    // sentient, whose eye is then the trace end; turret_CanTargetPoint of the origin otherwise); nothing blocks the line.
    bool turret_isTargetVisible(uint self, uint target, out float distSqr)
    {
        distSqr = 0.0f;
        uint info = TurretInfoOf(self);
        if (mem.U32(target + GE.client) != 0 && VEH_IsPlayerDriving(target))
            return false;
        float dy = mem.F32(target + GE.r_currentOrigin + 4) - mem.F32(self + GE.r_currentOrigin + 4);
        float dx = mem.F32(target + GE.r_currentOrigin) - mem.F32(self + GE.r_currentOrigin);
        float dz = mem.F32(target + GE.r_currentOrigin + 8) - mem.F32(self + GE.r_currentOrigin + 8);
        float dist = (dy * dy + dx * dx) + dz * dz;
        if ((mem.I32(info + TI.flags) & TURRET_FLAG_TOW) == 0 && dist >= mem.F32(info + TI.maxRangeSquared))
            return false;
        Span<float> end = stackalloc float[3];
        Span<float> source = stackalloc float[3];
        Span<float> angles = stackalloc float[2];
        uint sentient = mem.U32(target + (uint)GL.gentity_t.sentient);
        if (sentient != 0)
        {
            if (!turret_CanTargetSentient(self, sentient, end, source, angles))
                return false;
            float[] eye = Sentient_GetEye(mem.U32(target + (uint)GL.gentity_t.sentient));       // 0086f4a2 006180a0
            end[0] = eye[0];
            end[1] = eye[1];
            end[2] = eye[2];
        }
        else
        {
            Span<float> origin = [mem.F32(target + GE.r_currentOrigin), mem.F32(target + GE.r_currentOrigin + 4), mem.F32(target + GE.r_currentOrigin + 8)];
            if (!turret_CanTargetPoint(self, origin, source, angles))
                return false;
            origin.CopyTo(end);
        }
        if (turret_SightTrace(source, end, mem.I32(self + GE.s_number), mem.I32(target + GE.s_number), self))
            return false;
        distSqr = dist;
        return true;
    }

    /// <summary>The entity of an EntHandle (0: none).</summary>
    uint TurretHandleEnt(uint handle)
    {
        ushort number = mem.U16(handle);
        return number == 0 ? 0 : T6GameMemory.Ent(number - 1);
    }

    // ===== t6mp 0086f010: turret_SetTargetEnt(self in edi, ent in edx) (server 0063e150) =====
    // A new target: the handle, the miss-offset flag cleared, targetTime = level.time, "turret_target_aquired". The same
    // target: targetTime moves on once turret_KillstreakTargetTime has passed.
    void turret_SetTargetEnt(uint self, uint ent)
    {
        uint info = TurretInfoOf(self);
        if (TurretHandleEnt(info + TI.target) != ent)
        {
            EntHandle_SetEnt(info + TI.target, ent);                                            // 0086f038 004b6280
            mem.I32(info + TI.flags) &= ~TURRET_FLAG_MISS_OFFSET;
            mem.I32(info + TI.targetTime) = level_time;
            TurretNotify(self, turretConst.turret_target_aquired);
            return;
        }
        if (level_time > DvarInt("turret_KillstreakTargetTime") + mem.I32(info + TI.targetTime))
            mem.I32(info + TI.targetTime) = level_time;
    }

    // ===== t6mp 006bad30: turret_ClearTargetEnt(self) (server 0063d100) =====
    // "turret_target_lost" when there was a target; the handle and the has-target / miss-offset flags cleared; idle.
    void turret_ClearTargetEnt(uint self)
    {
        uint info = TurretInfoOf(self);
        if (mem.U16(info + TI.target) != 0)
            TurretNotify(self, turretConst.turret_target_lost);
        EntHandle_SetEnt(info + TI.target, 0);
        mem.I32(info + TI.flags) &= ~(TURRET_FLAG_HAS_TARGET | TURRET_FLAG_MISS_OFFSET);        // 006bad61: 0xffffffb7
        turret_SetState(self, 0);
    }

    // ===== t6mp 0086ed80: turret_aimat_vector_internal(self in esi, origin, engage, desiredAngles) (server 0063df60) =====
    // The target position and the has-target flag; the state machine idle (0) -> acquiring (2) -> locked (1): an idle
    // turret starts acquiring once its target is older than 250 ms (a tow turret: never by age) or its gun is within 5
    // degrees of the desired angles in pitch and yaw; an acquiring turret is locked once the yaw convergence time has
    // passed. engage 0: idle.
    void turret_aimat_vector_internal(uint self, ReadOnlySpan<float> origin, int engage, ReadOnlySpan<float> desiredAngles)
    {
        uint info = TurretInfoOf(self);
        bool tow = (mem.I32(info + TI.flags) & TURRET_FLAG_TOW) != 0;
        if (engage == 0)
            turret_SetState(self, 0);                                                           // 0086ef20..0086ef52
        else
        {
            int convergence = mem.I32(info + TI.convergenceTime + 4) - level_time + mem.I32(info + TI.targetTime);
            int state = mem.I32(info + TI.state);
            bool acquiring = state == 2;
            if (state == 0)
            {
                bool start = true;
                if (level_time < mem.I32(info + TI.targetTime) + 250 || tow)
                {
                    if (MathF.Abs(TurretNormalize180(mem.F32(self + TurretGunAngles) - desiredAngles[0])) >= 5.0f)
                        start = false;                                                          // 0086ee64
                    else if (Math.Abs(TurretAngleDeltaX87(mem.F32(self + TurretGunAngles + 4), desiredAngles[1])) >= 5.0)
                        start = false;                                                          // 0086ee89 00600430
                }
                if (start)
                {
                    turret_SetState(self, 2);                                                   // 0086eea5..0086eed7
                    acquiring = true;
                }
            }
            if (acquiring && convergence < 0)
                turret_SetState(self, 1);                                                       // 0086eeee..0086ef52
        }
        mem.I32(info + TI.flags) |= TURRET_FLAG_HAS_TARGET;
        mem.F32(info + TI.targetPos) = origin[0];
        mem.F32(info + TI.targetPos + 4) = origin[1];
        mem.F32(info + TI.targetPos + 8) = origin[2];
    }

    // ===== t6mp 0086ef80: turret_aimat_vector(self in eax, origin, engage, desiredAngles in edi) (server 0063e0d0) =====
    // A point the turret cannot reach clears the has-target flag and lets the rotation settle.
    bool turret_aimat_vector(uint self, ReadOnlySpan<float> origin, int engage, Span<float> desiredAngles)
    {
        Span<float> source = stackalloc float[3];
        if (turret_CanTargetPoint(self, origin, source, desiredAngles))                         // 0086ef93 004f8890
        {
            turret_aimat_vector_internal(self, origin, engage, desiredAngles);
            return true;
        }
        mem.I32(TurretInfoOf(self) + TI.flags) &= ~TURRET_FLAG_HAS_TARGET;
        TurretRotateSettle(self);
        return false;
    }

    // ===== t6mp 0086f080: turret_aimat_Sentient_Internal(self in eax, enemy, engage, missTime, desiredAngles) (server 0063e200) =====
    // The sentient becomes the target. While the yaw convergence time runs the turret aims beside it: first at a point 63
    // units to the side of it the gun's forward axis leans to (at the target's origin height, else at the aim height; the
    // normalised offset is kept), then at 33 + 30 * (the remaining fraction of missTime) units along that offset; a miss
    // point out of reach, and the time after the convergence, aim at the target position itself.
    bool turret_aimat_Sentient_Internal(uint self, uint enemy, int engage, int missTime, Span<float> desiredAngles)
    {
        Span<float> targetPos = stackalloc float[3];
        Span<float> source = stackalloc float[3];
        Span<float> aim = stackalloc float[3];
        turret_SetTargetEnt(self, mem.U32(enemy));
        if (!turret_CanTargetSentient(self, enemy, targetPos, source, desiredAngles))           // 0086f0a7 00573490
        {
            TurretRotateSettle(self);
            return false;
        }
        uint info = TurretInfoOf(self);
        if (mem.I32(info + TI.convergenceTime + 4) - level_time + mem.I32(info + TI.targetTime) > 0)
        {
            if ((mem.I32(info + TI.flags) & TURRET_FLAG_MISS_OFFSET) == 0)
            {
                mem.I32(info + TI.flags) |= TURRET_FLAG_MISS_OFFSET;
                Span<float> tagMat = stackalloc float[12];
                if (!G_DObjGetWorldTagMatrix(self, turretConst.tag_aim, tagMat)                 // 0086f136 00527810
                    && !G_DObjGetWorldTagMatrix(self, turretConst.tag_barrel, tagMat))
                    return false;                                                               // 0086f15a -> 0086f0ef
                float sideX = targetPos[1] - tagMat[10];
                float sideY = tagMat[9] - targetPos[0];
                float length = MathF.Sqrt(sideY * sideY + sideX * sideX);
                if (-length >= 0.0f)
                    length = 1.0f;
                float inverse = 1.0f / length;
                sideY = sideY * inverse * 63.0f;
                sideX = sideX * inverse * 63.0f;
                if (tagMat[1] * sideY + tagMat[0] * sideX >= 0.0f)
                {
                    aim[1] = sideY + targetPos[1];
                    aim[0] = targetPos[0] + sideX;
                }
                else
                {
                    aim[1] = targetPos[1] - sideY;
                    aim[0] = targetPos[0] - sideX;
                }
                aim[2] = mem.F32(mem.U32(enemy) + GE.r_currentOrigin + 8);
                bool reached = turret_aimat_vector(self, aim, engage, desiredAngles);           // 0086f233
                if (!reached)
                {
                    aim[2] = targetPos[2];
                    reached = turret_aimat_vector(self, aim, engage, desiredAngles);            // 0086f2a4
                }
                if (reached)
                {
                    Span<float> miss = [aim[0] - targetPos[0], aim[1] - targetPos[1], aim[2] - targetPos[2]];
                    TurretVec3Normalize(miss);                                                  // 0086f275 004299a0
                    mem.F32(info + TI.missOffsetNormalized) = miss[0];
                    mem.F32(info + TI.missOffsetNormalized + 4) = miss[1];
                    mem.F32(info + TI.missOffsetNormalized + 8) = miss[2];
                    return true;
                }
                mem.F32(info + TI.missOffsetNormalized) = 0.0f;
                mem.F32(info + TI.missOffsetNormalized + 4) = 0.0f;
                mem.F32(info + TI.missOffsetNormalized + 8) = 0.0f;
            }
            else
            {
                float fraction = missTime > 0 ? (float)(mem.I32(info + TI.targetTime) - level_time + missTime) / (float)missTime : 0.0f;
                fraction *= 30.0f;
                for (uint i = 0; i < 3; ++i)
                {
                    float miss = mem.F32(info + TI.missOffsetNormalized + i * 4);
                    aim[(int)i] = (miss * 33.0f + miss * fraction) + targetPos[(int)i];
                }
                if (turret_aimat_vector(self, aim, engage, desiredAngles))                      // 0086f368
                    return true;
            }
        }
        turret_aimat_vector_internal(self, targetPos, engage, desiredAngles);                   // 0086f37f 0086ed80
        return true;
    }

    // ===== t6mp 005c06b0: turret_aimat_Ent(self, ent, engage) (server 0063e520) =====
    // The entity becomes the target; the turret aims at its origin + the target offset and converges.
    bool turret_aimat_Ent(uint self, uint ent, int engage)
    {
        turret_SetTargetEnt(self, ent);
        uint info = TurretInfoOf(self);
        Span<float> point =
        [
            mem.F32(ent + GE.r_currentOrigin) + mem.F32(info + TI.targetOffset),
            mem.F32(ent + GE.r_currentOrigin + 4) + mem.F32(info + TI.targetOffset + 4),
            mem.F32(ent + GE.r_currentOrigin + 8) + mem.F32(info + TI.targetOffset + 8),
        ];
        Span<float> angles = stackalloc float[2];
        if (!turret_aimat_vector(self, point, engage, angles))
            return false;
        turret_UpdateTargetAngles(self, angles, true);
        return true;
    }

    // ===== t6mp 0086e390: turret_CalculateConvergenceAngularVelocity(self in esi, desiredAngles, speed) (server 0063c6a0) =====
    // Degrees per second that reach the desired angles by the next think, slowed while the pitch / yaw convergence time of
    // the target is still longer than a think.
    void turret_CalculateConvergenceAngularVelocity(uint self, ReadOnlySpan<float> desiredAngles, Span<float> speed)
    {
        uint info = TurretInfoOf(self);
        int targetTime = mem.I32(info + TI.targetTime);
        int yawTime = mem.I32(info + TI.convergenceTime + 4) - level_time + targetTime;
        int pitchTime = mem.I32(info + TI.convergenceTime) - level_time + targetTime;
        int thinkTime = mem.I32(self + GE.nextthink) - level_time;
        float pitch = MathF.Abs(TurretNormalize180(mem.F32(self + TurretGunAngles) - desiredAngles[0])) * 1000.0f;
        float yaw = MathF.Abs(TurretNormalize180(mem.F32(self + TurretGunAngles + 4) - desiredAngles[1])) * 1000.0f;
        float think = (float)thinkTime;
        speed[0] = pitch / think;
        speed[1] = yaw / think;
        if (yawTime > 0 && thinkTime < yawTime)
            speed[1] = think / (float)yawTime * speed[1];
        if (pitchTime > 0 && thinkTime < pitchTime)
            speed[0] = think / (float)pitchTime * speed[0];
    }

    // ===== t6mp 0086e890: turret_UpdateTargetAngles(self in eax, desiredAngles, manned) (server 0063cc30) =====
    // The scan ends; the gun angles move toward the desired angles by at most the convergence speed (a manned turret: clamped
    // to the WeaponDef's turn speeds; else 200 degrees per second) for a 50 ms frame; the pitch cap; the rotate state from
    // how far the desired angles are from the angles before the move (0.5 degrees); "turret_on_target" when the turret has
    // no origin error and both are within onTargetAngle, else "turret_not_on_target". True when neither angle was limited.
    bool turret_UpdateTargetAngles(uint self, ReadOnlySpan<float> desiredAngles, bool manned)
    {
        uint info = TurretInfoOf(self);
        Turret_ScanStop(self);                                                                  // inlined 0086e8a3..0086e8eb
        float oldPitch = mem.F32(self + TurretGunAngles), oldYaw = mem.F32(self + TurretGunAngles + 4);
        bool reached = true;
        Span<float> speed = stackalloc float[2];
        turret_CalculateConvergenceAngularVelocity(self, desiredAngles, speed);                 // 0086e91d 0086e390
        if (manned)
        {
            T6WeaponDef weapDef = WeaponDefs.Def(mem.U32(self + GL.gentity_t.s + GL.entityState_s.weapon));   // 0086e937 005846f0
            for (int i = 0; i < 2; ++i)
            {
                if (!(weapDef.maxTurnSpeed[i] - speed[i] >= 0.0f))
                    speed[i] = weapDef.maxTurnSpeed[i];
                if (!(speed[i] - weapDef.minTurnSpeed[i] >= 0.0f))
                    speed[i] = weapDef.minTurnSpeed[i];
            }
        }
        else
        {
            speed[0] = 200.0f;
            speed[1] = 200.0f;
        }
        int flags = mem.I32(info + TI.flags);
        if ((flags & TURRET_FLAG_PITCH_CAP) != 0 && (flags & TURRET_FLAG_PITCH_CAP_ACTIVE) != 0)
            speed[0] = 360.0f;
        for (uint i = 0; i < 2; ++i)                                                            // 0086ea10..0086eace
        {
            float limit = speed[(int)i] * 0.05f;
            uint gun = self + TurretGunAngles + i * 4;
            float delta = TurretNormalize180(desiredAngles[(int)i] - mem.F32(gun));
            if (delta > limit)
            {
                delta = limit;
                reached = false;
            }
            else if (-limit > delta)
            {
                delta = -limit;
                reached = false;
            }
            mem.F32(gun) = mem.F32(gun) + delta;
        }
        flags = mem.I32(info + TI.flags);
        if ((flags & TURRET_FLAG_PITCH_CAP) != 0)                                               // 0086ead7..0086eb0c
        {
            float pitch = mem.F32(self + TurretGunAngles), cap = mem.F32(info + TI.pitchCap);
            bool beyond = (flags & TURRET_FLAG_PITCH_CAP_BELOW) == 0 ? pitch > cap : cap > pitch;
            if (beyond)
                mem.F32(self + TurretGunAngles + 8) = pitch - cap;
            else
                mem.I32(info + TI.flags) = flags & ~TURRET_FLAG_PITCH_CAP_ACTIVE;
        }
        // AnglesSubtract (0050b040) of the desired angles and the angles before the move.
        float pitchLeft = MathF.Abs(TurretNormalize180(desiredAngles[0] - oldPitch));
        float yawLeft = MathF.Abs(TurretNormalize180(desiredAngles[1] - oldYaw));
        if (0.5f > yawLeft && 0.5f > pitchLeft)
            TurretRotateSettle(self);                                                           // 0086eb64..0086eb8e
        else
        {
            mem.I32(info + TI.turretRotateState) = TURRET_ROTATE_MOVING;
            mem.I32(self + TurretLerpFlags) |= TURRET_LERP_ROTATING;
        }
        // 0086eb9e..0086ebe1: AngleNormalize360 (0062c920) of each (they are not negative: the sign factor is 1).
        pitchLeft = TurretNormalize360(pitchLeft);
        yawLeft = TurretNormalize360(yawLeft);
        float onTarget = mem.F32(info + TI.onTargetAngle);
        bool on = mem.F32(info + TI.originError) == 0.0f && mem.F32(info + TI.originError + 4) == 0.0f && mem.F32(info + TI.originError + 8) == 0.0f
            && onTarget != 0.0f && onTarget > MathF.Abs(yawLeft) && onTarget > MathF.Abs(pitchLeft);
        TurretNotify(self, on ? turretConst.turret_on_target : turretConst.turret_not_on_target);
        return reached;
    }

    // turret_ReturnToDefaultPos (server 0063d1c0) with a manned turret, as t6mp inlines it (e.g. 0086fbcb..0086fc24): the
    // desired angles (0, 0), idle, converge.
    void TurretReturnToDefaultManned(uint self)
    {
        Span<float> desired = [0.0f, 0.0f];
        turret_SetState(self, 0);
        turret_UpdateTargetAngles(self, desired, true);
    }

    // ===== t6mp 0086e530: Turret_ScanStop(self in eax) (server 0063c900) =====
    // "turret_scan_stop" when a scan was running; the scan direction flips; the scan state is cleared.
    void Turret_ScanStop(uint self)
    {
        uint info = TurretInfoOf(self);
        if ((mem.I32(info + TI.flags) & TURRET_FLAG_SCANNING) != 0)
            TurretNotify(self, turretConst.turret_scan_stop);
        mem.I32(info + TI.flags) = (mem.I32(info + TI.flags) & ~TURRET_FLAG_SCANNING) ^ TURRET_FLAG_SCAN_REVERSE;
        mem.F32(info + TI.scanSpeed) = 0.0f;
        mem.F32(info + TI.scanDecelYaw) = 0.0f;
        mem.I32(info + TI.scanPauseTime) = 0;
    }

    // ===== t6mp 0086e590: Turret_ScanForEnemies(self in esi) (server 0063c960) =====
    // The pitch tracks the scanning pitch at the WeaponDef's scan speed; once there the yaw sweeps between the yaw arc's
    // ends (4 degrees inside, at most 90 either way): a pause (scanPauseTime), acceleration (scanAccel) up to scanSpeed,
    // deceleration over the last scanDecelYaw degrees, then Turret_ScanStop (which reverses the direction). An unowned
    // turret also keeps its rotate state from the angles it moved since the last think (0.05 degrees).
    void Turret_ScanForEnemies(uint self)
    {
        uint info = TurretInfoOf(self);
        T6WeaponDef weapDef = WeaponDefs.Def(mem.U32(self + GL.gentity_t.s + GL.entityState_s.weapon));   // 0086e5a3 005846f0
        float pitch = LinearTrackAngle(mem.F32(info + TI.scanningPitch), mem.F32(self + TurretGunAngles), weapDef.scanSpeed, 0.05f);   // 0086e5e0 005a6ed0
        mem.F32(self + TurretGunAngles) = pitch;
        if (mem.F32(info + TI.scanningPitch) != pitch)
            return;
        mem.I32(self + TurretLerpFlags) &= ~0x20;
        float low = mem.F32(info + TI.arcmin + 4) + 4.0f;
        if (!(low - -90.0f >= 0.0f))
            low = -90.0f;
        float high = mem.F32(info + TI.arcmax + 4) - 4.0f;
        if (!(90.0f - high >= 0.0f))
            high = 90.0f;
        int flags = mem.I32(info + TI.flags);
        float remaining, direction;
        if ((flags & TURRET_FLAG_SCAN_REVERSE) != 0)
        {
            remaining = mem.F32(self + TurretGunAngles + 4) - low;
            direction = -1.0f;
        }
        else
        {
            remaining = high - mem.F32(self + TurretGunAngles + 4);
            direction = 1.0f;
        }
        if ((flags & TURRET_FLAG_SCANNING) == 0)
        {
            // Turret_ScanStart (server 0063c870), inlined at 0086e697..0086e706.
            uint started = TurretInfoOf(self);
            mem.I32(started + TI.flags) |= TURRET_FLAG_SCANNING;
            float half = remaining * 0.5f;
            mem.F32(started + TI.scanSpeed) = 0.0f;
            mem.I32(started + TI.scanPauseTime) = weapDef.scanPauseTime + level_time;
            float decel = weapDef.scanSpeed * weapDef.scanSpeed / (weapDef.scanAccel * 2.0f);
            mem.F32(started + TI.scanDecelYaw) = decel > half ? half : decel;
            TurretNotify(self, turretConst.turret_scan_start);
        }
        if (level_time < mem.I32(info + TI.scanPauseTime))
            return;
        bool moved = true;
        float speed;
        if (mem.F32(info + TI.scanDecelYaw) > remaining)
        {
            speed = mem.F32(info + TI.scanSpeed) - weapDef.scanAccel * 0.05f;
            mem.F32(info + TI.scanSpeed) = speed;
            if (0.0f >= speed)
            {
                Turret_ScanStop(self);                                                          // 0086e76a 0086e530
                moved = false;
            }
        }
        else
        {
            speed = weapDef.scanAccel * 0.05f + mem.F32(info + TI.scanSpeed);
            mem.F32(info + TI.scanSpeed) = speed;
            if (speed >= weapDef.scanSpeed)
                mem.F32(info + TI.scanSpeed) = weapDef.scanSpeed;
            speed = mem.F32(info + TI.scanSpeed);
        }
        if (moved)
            mem.F32(self + TurretGunAngles + 4) = speed * 0.05f * direction + mem.F32(self + TurretGunAngles + 4);
        info = TurretInfoOf(self);
        if (mem.U16(self + GE.r_ownerNum) != 0)
            return;
        // AnglesSubtract (00403b30) of the gun angles and the angles of the last think.
        float yawMoved = MathF.Abs(TurretNormalize180(mem.F32(self + TurretGunAngles + 4) - mem.F32(info + TI.previousAngles + 4)));
        float pitchMoved = MathF.Abs(TurretNormalize180(mem.F32(self + TurretGunAngles) - mem.F32(info + TI.previousAngles)));
        if (0.05f > yawMoved && 0.05f > pitchMoved)
        {
            int rotate = mem.I32(info + TI.turretRotateState);
            if (rotate == TURRET_ROTATE_STOPPED)
                mem.I32(self + TurretLerpFlags) &= ~TURRET_LERP_ROTATING;                       // 0086e85f..0086e86e
            else
                TurretRotateSettle(self);
            return;
        }
        mem.I32(info + TI.turretRotateState) = TURRET_ROTATE_MOVING;
        mem.I32(self + TurretLerpFlags) |= TURRET_LERP_ROTATING;
    }

    // ===== t6mp 0086f860: turret_findBestTarget(self in eax) (server 0063eb20) =====
    // The sentient the sentry shoots at. The current target (a sentient; a client only while pm_type < 10) is kept for
    // turret_SentryTargetTime after it was acquired while it is an enemy (or of team 0); after that it stays the candidate
    // while it is visible and not ignored. Each think examines ONE more sentient of the enemy teams (the cursor
    // prevSentTarget): not ignored, not the turret's owner (s.otherEntityNum) nor owned by it, a client neither dead-view
    // (pm_type 5), spectating nor pm_type >= 10, visible, without perk 0x2d and eFlags2 0x200. It replaces the candidate
    // unless the candidate is at least as near.
    uint turret_findBestTarget(uint self)
    {
        uint info = TurretInfoOf(self);
        uint best = 0;
        float distSqr = 0.0f;
        ushort targetNum = mem.U16(info + TI.target);
        if ((mem.I32(info + TI.flags) & TURRET_FLAG_HAS_TARGET) != 0 && targetNum != 0)
        {
            uint target = T6GameMemory.Ent(targetNum - 1);
            uint targetSentient = mem.U32(target + (uint)GL.gentity_t.sentient);
            uint targetClient = mem.U32(target + GE.client);
            if (targetSentient != 0 && (targetClient == 0 || mem.I32(targetClient + GL.playerState_s.pm_type) < 10))
            {
                if (level_time <= DvarInt("turret_SentryTargetTime") + mem.I32(info + TI.targetTime))   // 0086f8a3 00441060
                {
                    int team = mem.I32(targetSentient + 4);
                    if (mem.I32(info + TI.eTeam) != team || team == 0)
                        return targetSentient;                                                  // 0086f976 / 0086f984
                }
                else if (mem.U8(targetSentient + 0x14) == 0 && turret_isTargetVisible(self, mem.U32(targetSentient), out distSqr))
                    best = targetSentient;                                                      // 0086f8ce..0086f8e6
            }
        }
        int mask = s_turretEnemyTeamMasks[mem.I32(info + TI.eTeam)];
        int previous = mem.I32(info + TI.prevSentTarget);
        uint sentients = LevelU32(GL.level_locals_t.sentients);
        uint candidate = previous > -1
            ? Sentient_NextSentient(sentients + (uint)(previous * SentientSize), mask)          // 0086f956 00498980
            : Sentient_FirstSentient(mask);                                                     // 0086f98d 006f8f60
        if (candidate == 0)
        {
            mem.I32(info + TI.prevSentTarget) = -1;
            return best;
        }
        mem.I32(info + TI.prevSentTarget) = (int)((candidate - sentients) / SentientSize);
        if (mem.U8(candidate + 0x14) != 0)
            return best;                                                                        // bIgnoreMe
        int owner = mem.I16(self + GL.gentity_t.s + GL.entityState_s.otherEntityNum);
        uint ent = mem.U32(candidate);
        if (mem.I32(ent + GE.s_number) == owner)
            return best;
        uint client = mem.U32(ent + GE.client);
        if (client != 0 && (mem.I32(client + GL.playerState_s.pm_type) == 5 || mem.I32(client + (uint)GC.sess_sessionState) == 2
            || mem.I32(client + GL.playerState_s.pm_type) >= 10))
            return best;
        ushort scriptOwner = mem.U16(mem.U32(ent + (uint)GL.gentity_t.sentient) + 8);
        if (scriptOwner != 0 && scriptOwner - 1 == owner)
            return best;
        if (!turret_isTargetVisible(self, ent, out float candidateDistSqr))                     // 0086fa26 0086f3e0
            return best;
        distSqr = candidateDistSqr;
        client = mem.U32(mem.U32(candidate) + GE.client);
        if (client != 0 && (PlayerHasPerk(client, 0x2d) || (mem.U32(client + GL.playerState_s.eFlags2) & 0x200) != 0))   // 0086fa42 00603d00
            return best;
        if (best != 0)
        {
            // 0086fa7b 00517840 (x87): the kept target wins unless it is farther than the candidate.
            Vector3 a = new(mem.F32(self + GE.r_currentOrigin), mem.F32(self + GE.r_currentOrigin + 4), mem.F32(self + GE.r_currentOrigin + 8));
            uint bestEnt = mem.U32(best);
            Vector3 b = new(mem.F32(bestEnt + GE.r_currentOrigin), mem.F32(bestEnt + GE.r_currentOrigin + 4), mem.F32(bestEnt + GE.r_currentOrigin + 8));
            if (DistanceSquaredX87(a, b) <= (double)distSqr)
                return best;
        }
        return candidate;
    }

    // The team / owner test of a killstreak target's s.lerp.faction.teamAndOwnerIndex (e.g. t6mp 0086f5b7..0086f5d9): not
    // of the turret's team (team 0 never matches) and not owned by the turret's owner.
    bool TurretIsEnemyFaction(uint self, uint info, uint ent)
    {
        ushort faction = mem.U16(ent + GE.s_lerp + GL.LerpEntityState.faction);
        int team = mem.I32(info + TI.eTeam);
        if (team == (faction & 0xf) && team != 0)
            return false;
        return mem.I16(self + GL.gentity_t.s + GL.entityState_s.otherEntityNum) != (short)((short)faction >> 4);
    }

    // The kept target of the two killstreak finders (0086f543..0086f589 / 0086f612..0086f65a): a target still in the target
    // table is returned outright while turret_KillstreakTargetTime runs (keep = true), afterwards it is the candidate.
    uint TurretKeptKillstreakTarget(uint info, out bool keep)
    {
        keep = false;
        ushort targetNum = mem.U16(info + TI.target);
        if ((mem.I32(info + TI.flags) & TURRET_FLAG_HAS_TARGET) == 0 || targetNum == 0)
            return 0;
        uint target = T6GameMemory.Ent(targetNum - 1);
        if (Target_GetTargetIndex(target) == 0x20)                                              // 006ac1c0
            return 0;
        keep = level_time <= DvarInt("turret_KillstreakTargetTime") + mem.I32(info + TI.targetTime);
        return target;
    }

    // The target-table pass both finders share (0086f58b..0086f606): the kept target is dropped once it is no longer
    // visible (tested at every used slot); the first slot whose entity is an enemy, may be acquired by turrets (target flag
    // 4 clear) and is visible becomes the target.
    uint TurretTargetTablePass(uint self, uint info, ref uint kept)
    {
        foreach (TargetRecord record in targetRegistry)
        {
            if (record.Entity == 0)
                continue;
            if (kept != 0 && !turret_isTargetVisible(self, kept, out _))
                kept = 0;
            uint ent = record.Entity;
            if (!TurretIsEnemyFaction(self, info, ent) || (record.Flags & 4) != 0)
                continue;
            if (turret_isTargetVisible(self, ent, out _))
                return ent;
        }
        return 0;
    }

    // ===== t6mp 0086f530: turret_findBestKillstreakTarget(self in eax) (server 0063e820) =====
    uint turret_findBestKillstreakTarget(uint self)
    {
        uint info = TurretInfoOf(self);
        uint kept = TurretKeptKillstreakTarget(info, out bool keep);
        if (keep)
            return kept;
        uint found = TurretTargetTablePass(self, info, ref kept);
        if (found == 0)
            return kept;
        turret_SetTargetEnt(self, found);                                                       // 0086f65f 0086f010
        return found;
    }

    // ===== t6mp 0086f670: turret_findBestGroundKillstreakTarget(self) (server 0063e950) =====
    // As the killstreak finder, then the ground vehicles (the static vehicle entities 0x3e..0x4d whose def is a four-wheel
    // or a tank) that are enemies and visible.
    uint turret_findBestGroundKillstreakTarget(uint self)
    {
        uint info = TurretInfoOf(self);
        uint kept = TurretKeptKillstreakTarget(info, out bool keep);
        if (keep)
            return kept;
        uint found = TurretTargetTablePass(self, info, ref kept);
        if (found == 0)
        {
            for (int i = 0x3e; i < 0x4e && found == 0; ++i)                                     // 0086f755..0086f7e0
            {
                uint ent = T6GameMemory.Ent(i);
                uint vehicle = mem.U32(ent + (uint)GL.gentity_t.vehicle);
                if (mem.U8(ent + GE.r_inuse) == 0 || vehicle == 0)
                    continue;
                ushort type = Database.Memory.U16(VehicleDefs.Def(mem.I16(vehicle + GL.vehicle_t.defIndex)) + VD.type);   // 0086f77a 0044f950
                if (type != 0 && type != 2)
                    continue;
                if (TurretIsEnemyFaction(self, info, ent) && turret_isTargetVisible(self, ent, out _))
                    found = ent;
            }
            if (found == 0)
                return kept;
        }
        turret_SetTargetEnt(self, found);
        return found;
    }

    // ===== t6mp 0086fab0: turret_target_sentry(self in eax, turretInfo) (server 0063edd0) =====
    // The best sentient, else a ground killstreak target or the script's manual target (a sentient among them is aimed at as
    // one; a turret is aimed at 50 above its origin); nothing to aim at: the target is cleared and the turret scans (a
    // sentry or tow turret that may scan) or returns to its default position.
    void turret_target_sentry(uint self, uint info)
    {
        Span<float> angles = stackalloc float[2];
        uint enemy = turret_findBestTarget(self);
        if (enemy != 0 && turret_aimat_Sentient_Internal(self, enemy, 1, mem.I32(info + TI.convergenceTime + 4), angles))
        {
            turret_UpdateTargetAngles(self, angles, true);
            return;
        }
        uint ent = turret_findBestGroundKillstreakTarget(self);                                 // 0086fafb 0086f670
        if (mem.U16(info + TI.manualTarget) != 0)
            ent = T6GameMemory.Ent(mem.U16(info + TI.manualTarget) - 1);
        if ((enemy == 0 || ent != mem.U32(enemy)) && ent != 0)
        {
            uint sentient = mem.U32(ent + (uint)GL.gentity_t.sentient);
            if (sentient != 0)
            {
                // 0086fb36..0086fb54: visible, then 0086f3a0 (aim at the sentient and converge).
                if (turret_isTargetVisible(self, ent, out _)
                    && turret_aimat_Sentient_Internal(self, mem.U32(ent + (uint)GL.gentity_t.sentient), 1, mem.I32(info + TI.convergenceTime + 4), angles))
                {
                    turret_UpdateTargetAngles(self, angles, true);
                    return;
                }
            }
            else
            {
                if (mem.U32(ent + (uint)GL.gentity_t.pTurretInfo) != 0)
                {
                    mem.I32(info + TI.flags) |= TURRET_FLAG_TARGET_IS_TURRET;
                    mem.F32(info + TI.targetOffset) = 0.0f;
                    mem.F32(info + TI.targetOffset + 4) = 0.0f;
                    mem.F32(info + TI.targetOffset + 8) = 50.0f;
                }
                if (turret_aimat_Ent(self, ent, 1))                                             // 0086fb92 005c06b0
                    return;
            }
        }
        turret_ClearTargetEnt(self);                                                            // 0086fba3 006bad30
        int flags = mem.I32(info + TI.flags);
        if ((flags & (TURRET_FLAG_SENTRY | TURRET_FLAG_TOW)) != 0 && (flags & TURRET_FLAG_NO_SCAN) == 0)
            Turret_ScanForEnemies(self);                                                        // 0086fbbe 0086e590
        else
            TurretReturnToDefaultManned(self);
    }

    // ===== t6mp 0086fc30: turret_target_killstreak(self in ecx, turretInfo in eax) (server 0063ef30) =====
    // The best killstreak target or the manual target; none (or out of reach): cleared, scanning or the default position,
    // and "turretstatechange".
    void turret_target_killstreak(uint self, uint info)
    {
        uint ent = turret_findBestKillstreakTarget(self);
        if (mem.U16(info + TI.manualTarget) != 0)
            ent = T6GameMemory.Ent(mem.U16(info + TI.manualTarget) - 1);
        if (ent != 0 && turret_aimat_Ent(self, ent, 1))
            return;
        turret_ClearTargetEnt(self);
        int flags = mem.I32(info + TI.flags);
        if ((flags & 0x60000) != 0 && (flags & TURRET_FLAG_NO_SCAN) == 0)
            Turret_ScanForEnemies(self);
        else
            TurretReturnToDefaultManned(self);
        TurretNotify(self, turretConst.turretstatechange);
    }

    // ===== t6mp 0086fd10: turret_think_auto_nonai(self in esi) (server 0063efc0) =====
    // s.lerp.u.turret.flags bit 0x80: back to the default position. Else the sentry and / or the killstreak targeting of
    // the turret's type.
    void turret_think_auto_nonai(uint self)
    {
        uint info = TurretInfoOf(self);
        if ((mem.U8(self + TurretLerpFlags) & 0x80) != 0)
        {
            TurretReturnToDefaultManned(self);
            return;
        }
        if ((mem.I32(info + TI.flags) & TURRET_FLAG_SENTRY) != 0)
            turret_target_sentry(self, info);
        if ((mem.I32(info + TI.flags) & TURRET_FLAG_TOW) != 0)
            turret_target_killstreak(self, info);
    }

    // ===== t6mp 0059c960: turret_RestoreDefaultDropPitch(self) (server 0063f070) =====
    // The pitch at which the gun's butt comes to rest: from the aim tag (tag_aim_pitch when the model has it, else tag_aim;
    // none: tag_barrel) the butt (tag_butt) is swung down in steps of 3 degrees (0 .. -90) until the line from the aim tag
    // to it hits something (G_LocationalTrace 004a25f0, mask 0x800811, the bullet priority map); the drop pitch is the gun
    // pitch plus that angle. Without the tags, or when nothing is hit, it stays.
    void turret_RestoreDefaultDropPitch(uint self)
    {
        uint info = TurretInfoOf(self);
        if (Com_GetServerDObj(mem.I32(self + GE.s_number)) is null)                             // 0059c98a 00459e30
            return;
        ushort aimTag = SV_DObjGetBoneIndex(self, turretConst.tag_aim_pitch) >= 0 ? turretConst.tag_aim_pitch : turretConst.tag_aim;   // 0059c9af 0050bd80
        int aimBone = SV_DObjGetBoneIndex(self, aimTag);                                        // G_DObjGetLocalTagMatrix 0052b4c0
        if (aimBone < 0)
        {
            aimBone = SV_DObjGetBoneIndex(self, turretConst.tag_barrel);
            if (aimBone < 0)
                return;
        }
        int buttBone = SV_DObjGetBoneIndex(self, turretConst.tag_butt);
        if (buttBone < 0)
            return;
        Vector3 aim = ServerDObjBoneSample(self, aimBone).Translation;
        Vector3 butt = ServerDObjBoneSample(self, buttBone).Translation;
        Span<float> baseMtx = stackalloc float[12];
        Span<float> angles = [mem.F32(self + GE.r_currentAngles), mem.F32(self + GE.r_currentAngles + 4), mem.F32(self + GE.r_currentAngles + 8)];
        GscBuiltinsCommon.AnglesToAxis(angles, baseMtx);
        baseMtx[9] = mem.F32(self + GE.r_currentOrigin);
        baseMtx[10] = mem.F32(self + GE.r_currentOrigin + 4);
        baseMtx[11] = mem.F32(self + GE.r_currentOrigin + 8);
        float dx = butt.X - aim.X, dy = butt.Y - aim.Y, dz = butt.Z - aim.Z;
        Vector3 start = TurretTransformVector43(aim.X, aim.Y, aim.Z, baseMtx);                 // 0059ca9a 005f0230
        Span<float> swing = stackalloc float[3];
        Span<float> mtx = stackalloc float[9];
        for (int i = 0; i <= 30; ++i)
        {
            swing[0] = (float)i * -3.0f;
            swing[1] = 0.0f;
            swing[2] = 0.0f;
            GscBuiltinsCommon.AnglesToAxis(swing, mtx);
            float x = (mtx[3] * dy + mtx[0] * dx) + mtx[6] * dz;                                // 0059cad7..0059cb67
            float y = (mtx[4] * dy + mtx[1] * dx) + mtx[7] * dz;
            float z = (mtx[5] * dy + mtx[2] * dx) + mtx[8] * dz;
            Vector3 end = TurretTransformVector43(aim.X + x, aim.Y + y, aim.Z + z, baseMtx);
            T6Trace trace = G_LocationalTrace(start, end, mem.I32(self + GE.s_number), 0x800811, priorityMap: true);   // 0059cbd7 004a25f0
            if (1.0f > trace.Fraction)
            {
                mem.F32(info + TI.dropPitch) = mem.F32(self + TurretGunAngles) + swing[0];      // 0059cc02
                return;
            }
        }
    }

    // ===== t6mp 005f0230: MatrixTransformVector43(in, mat, out): (x * m0 + y * m3) + z * m6, + m9 =====
    static Vector3 TurretTransformVector43(float x, float y, float z, ReadOnlySpan<float> m) => new(
        (x * m[0] + y * m[3]) + z * m[6] + m[9],
        (x * m[1] + y * m[4]) + z * m[7] + m[10],
        (x * m[2] + y * m[5]) + z * m[8] + m[11]);

    // ---- the script methods about targets ----

    /// <summary>The turret of a method call: the entity (0057df30), and the script error of a non-turret
    /// "entity type '%s' is not a turret" with its classname (e.g. t6mp 0084b0f5..0084b11e).</summary>
    // TurretOfEntref is in GTurretMethods.cs.

    /// <summary>The same with the short error "entity is not a turret" (e.g. t6mp 0084ddc6..0084ddd8); 0 when it is none.</summary>
    uint TurretOfEntrefShort(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        if (TurretInfoOf(ent) != 0)
            return ent;
        GscVm.Scr_Error(inst, "entity is not a turret", false);
        return 0;
    }

    void RegisterTurretTargetMethods()
    {
        // 0084b0e0 settargetentity(ent): the manual target handle (TurretInfo +0x10).
        Method(0x0084b0e0, (g, e) =>
        {
            uint self = g.TurretOfEntref(e);
            g.EntHandle_SetEnt(g.TurretInfoOf(self) + TI.manualTarget, g.SpawnScrGetEntity(0));  // 0084b128 00443170
        });
        // 0084b490 cleartargetentity().
        Method(0x0084b490, (g, e) => g.EntHandle_SetEnt(g.TurretInfoOf(g.TurretOfEntref(e)) + TI.manualTarget, 0));
        // 0084b620 getturrettarget(): the target entity while the turret has one (flag 0x40); else nothing is pushed.
        Method(0x0084b620, (g, e) =>
        {
            uint info = g.TurretInfoOf(g.TurretOfEntref(e));
            ushort number = g.mem.U16(info + TI.target);
            if (number != 0 && (g.mem.I32(info + TI.flags) & TURRET_FLAG_HAS_TARGET) != 0)
                g.Scr_AddEntity(T6GameMemory.Ent(number - 1));
        });
        // 0084f290 isturretlockedon(): the state is 1 (locked).
        Method(0x0084f290, (g, e) => GscVm.Scr_AddInt(g.inst, g.mem.I32(g.TurretInfoOf(g.TurretOfEntref(e)) + TI.state) == 1 ? 1 : 0));
        // 0084ddb0 setdefaultdroppitch(pitch) (005ff690) / 0084de10 setscanningpitch(pitch) (0055f750).
        Method(0x0084ddb0, (g, e) =>
        {
            uint self = g.TurretOfEntrefShort(e);
            if (self != 0)
                g.mem.F32(g.TurretInfoOf(self) + TI.dropPitch) = (float)GscVm.Scr_GetFloat(g.inst, 0);
        });
        Method(0x0084de10, (g, e) =>
        {
            uint self = g.TurretOfEntrefShort(e);
            if (self != 0)
                g.mem.F32(g.TurretInfoOf(self) + TI.scanningPitch) = (float)GscVm.Scr_GetFloat(g.inst, 0);
        });
        // 0084f1f0 restoredefaultdroppitch().
        Method(0x0084f1f0, (g, e) =>
        {
            uint self = g.TurretOfEntrefShort(e);
            if (self != 0)
                g.turret_RestoreDefaultDropPitch(self);
        });
    }
}
