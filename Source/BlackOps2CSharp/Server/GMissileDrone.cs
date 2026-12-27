using System.Numerics;
using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// The drone arm of GuidedMissileSteering (t6mp 00837090, guidedMissileType 7: missile_drone_projectile_mp, the Hunter
// Killer, and missile_swarm_projectile_mp, the Swarm). Transcribed from t6mp; the recovered dedicated-server source
// (E:/GitHub/BlackOps2 Engine/src/CIL_library/source_part48.cpp, DroneSteering 005af990 and its helpers) is the map. The
// client build differs from it in two places that matter: the climb test is one function (00833820: ceiling, then
// angle, then distance), and DroneRotateDir interpolates through QuatSlerp (0059b740) and UnitQuatToForward (005f3010)
// instead of inline code. Every SSE step is one C# float operation in the retail order; the x87 steps (the climb /
// descend acceleration, the turn deceleration, the yaw difference) are C# double operations under t6mp's 53-bit precision
// control. acosf / atanf are the CRT's own (SseInverseTrig), sinf is SpawnLibm's transcription.
//
// Missile union members (t6mp offsets): +0x268 the target offset (GRocket.cs RocketTargetOffset; its z is the climb
// ceiling's reference), +0x274 the climb stage (0 not ignited, 1 climbing, 2 diving), +0x278 1 for a direct attack
// (G_FireRocket stores it from EntityIsScriptTarget, 0066ff5b).
//
// Suite `missile-drone-oracle` replays GMissileDroneOracle.g.cs, which Tests/WeaponOracle/drone_oracle.py writes by
// running t6mp's 008338d0 whole in unicorn (only G_MissileTrace stubbed: the replay feeds the port the same results).
// ============================================================================

internal sealed partial class T6ServerGame
{
    const uint DroneStage = RocketTargetFlag;           // +0x274
    const uint DroneDirectAttack = RocketTargetNotTop;  // +0x278

    /// <summary>G_MissileTrace's signature, so the oracle replay can supply retail's recorded trace results.</summary>
    internal delegate T6MissileTrace DroneTrace(Vector3 start, Vector3 end, int passEntityNum, uint contentMask, uint weapon);

    void DroneMissileSteering(uint missile, T6WeaponDef def) => DroneMissileSteering(missile, def, G_MissileTrace);

    // ===== t6mp 008338d0: DroneSteering(ent = eax, weapDef = ecx) =====
    internal void DroneMissileSteering(uint missile, T6WeaponDef def, DroneTrace trace)
    {
        uint pos = missile + GE.s_pos;
        if (mem.I32(missile + DroneStage) == 0)
        {
            if (level_time - mem.I32(missile + GrenadeStateLaunchTime) < def.projIgnitionDelay)  // 008338df..008338ed (jl)
                return;
            mem.I32(missile + DroneStage) = 1;                                                  // 008338f3
            mem.U8(pos) = 1;                                                                    // 008338fd: trType
            WriteVector(pos + TrajectoryBase, EntOrigin(missile));                              // 00833901..00833919
        }
        Vector3 target = DroneTargetPosition(missile);                                          // 00833922 00832b30
        if (mem.I32(missile + DroneStage) == 1)
        {
            if (DroneClimbIsComplete(missile, target))                                          // 00833937 00833820
                mem.I32(missile + DroneStage) = 2;
            else
                DroneClimbOffset(missile, ref target);                                          // 00833950 00833000
        }
        Vector3 basePos = ReadVector(pos + TrajectoryBase);
        float dx = target.X - basePos.X, dy = target.Y - basePos.Y, dz = target.Z - basePos.Z;  // 00833955..00833971
        float length = MathF.Sqrt(dy * dy + dx * dx + dz * dz);                                 // 00833976..0083399c
        float inverse = 1.0f / T6GrenadeMath.LengthOrOne(length);                               // 008339a0..008339e1
        float distanceSquared = dy * dy + dx * dx + dz * dz;                                    // 008339c3..008339d4
        Vector3 direction = new(dx * inverse, dy * inverse, dz * inverse);                      // 008339e7..008339ef
        Vector3 velocity = ReadVector(pos + TrajectoryDelta);
        WriteVector(pos + TrajectoryDelta, DroneRotateVelocity(missile, velocity, direction, distanceSquared, trace));   // 00833a07 00833520
    }

    // GetTargetPosition (00832b30), the call DroneSteering makes. Retail reads g_entities[number - 1] without a check;
    // ShouldSteer admits a drone only with a target, so the trapping accessor never fires here.
    Vector3 DroneTargetPosition(uint missile) => GetMissileTargetPosition(missile);

    // ===== t6mp 00833820: the climb exit (ent = ecx, targetPos = eax) =====
    // Above the ceiling (the missile's height over the target, less the target offset's z, exceeds
    // missileDroneClimbCeiling{Direct,Top}) and then either within the climb angle (00832f30) or beyond
    // missileDroneClimbMaxDist horizontally.
    bool DroneClimbIsComplete(uint missile, Vector3 target)
    {
        float height = mem.F32(missile + GE.s_pos + TrajectoryBase + 8) - target.Z
            - mem.F32(missile + RocketTargetOffset + 8);                                        // 0083382d..0083383a
        float ceiling = DvarFloatOrZero(mem.I32(missile + DroneDirectAttack) == 1
            ? "missileDroneClimbCeilingDirect" : "missileDroneClimbCeilingTop");               // 00833848..00833859
        if (!(height > ceiling))                                                                // 0083386b comiss / jbe
            return false;
        if (DroneClimbWithinAngle(missile, target))                                             // 00833872 00832f30
            return true;
        float maxDistance = DvarFloatOrZero("missileDroneClimbMaxDist");                        // 00833883..0083388f
        uint basePos = missile + GE.s_pos + TrajectoryBase;
        float hx = target.X - mem.F32(basePos), hy = target.Y - mem.F32(basePos + 4);
        return MathF.Sqrt(hy * hy + hx * hx) > maxDistance;                                     // 00833893..008338be (ja)
    }

    // ===== t6mp 00832f30: DroneClimbExceededAngle (ent = esi, targetPos = edi) =====
    // The angle between the target's height and its distance along the horizontal heading, compared with
    // missileDroneClimbAngle{Direct,Top}: true while |atan(along / height)| in degrees is below the limit.
    bool DroneClimbWithinAngle(uint missile, Vector3 target)
    {
        float limit = DvarFloatOrZero(mem.I32(missile + DroneDirectAttack) != 0
            ? "missileDroneClimbAngleDirect" : "missileDroneClimbAngleTop");                   // 00832f31..00832f4e
        uint pos = missile + GE.s_pos;
        float vx = mem.F32(pos + TrajectoryDelta), vy = mem.F32(pos + TrajectoryDelta + 4);
        float horizontal = MathF.Sqrt(vx * vx + vy * vy);                                       // 00832f52..00832f68
        float inverse = 1.0f / T6GrenadeMath.LengthOrOne(horizontal);                           // 00832f6c..00832fa1
        float along = (target.Y - mem.F32(pos + TrajectoryBase + 4)) * (vy * inverse)
            + (target.X - mem.F32(pos + TrajectoryBase)) * (vx * inverse);                     // 00832fa5..00832fc8
        float ratio = along / (target.Z - mem.F32(pos + TrajectoryBase + 8));                    // 00832f97..00832fcc
        float degrees = MathF.Abs(SseInverseTrig.atanf(ratio) * BitConverter.UInt32BitsToSingle(0x42652ee0));                   // 00832fd0 a77c8f, 00832fd5 (00c21dfc), andps
        return limit > degrees;                                                                 // 00832fe9 comiss / jbe
    }

    // ===== t6mp 00833000: DroneClimbOffset (ent = edi, targetPos = esi) =====
    // A top attack climbs missileDroneClimbHeightTop above the target. A direct attack climbs
    // missileDroneClimbHeightDirect above it and leans missileDroneClimbToOwner units toward the owner (no owner: the
    // slot g_entities[ENTITYNUM_NONE], 0x22b64a4), horizontally, from the target entity's trajectory base.
    void DroneClimbOffset(uint missile, ref Vector3 target)
    {
        if (mem.I32(missile + DroneDirectAttack) == 0)
        {
            target.Z = DvarFloatOrZero("missileDroneClimbHeightTop") + target.Z;                // 0083300c..0083301d (fadd, one rounding)
            return;
        }
        target.Z = DvarFloatOrZero("missileDroneClimbHeightDirect") + target.Z;                 // 00833024..00833036
        ushort ownerNumber = mem.U16(missile + GE.r_ownerNum);                                  // 00833039
        uint owner = ownerNumber != 0 ? T6GameMemory.Ent(ownerNumber - 1) : T6GameMemory.Ent(T6GameMemory.ENTITYNUM_NONE);
        uint targetEnt = T6GameMemory.Ent(mem.U16(missile + GL.gentity_t.missileTargetEnt) - 1);   // 0083305a..00833066
        uint ownerBase = owner + GE.s_pos + TrajectoryBase, targetBase = targetEnt + GE.s_pos + TrajectoryBase;
        float ox = mem.F32(ownerBase) - mem.F32(targetBase);                                    // 00833061..0083306c
        float oy = mem.F32(ownerBase + 4) - mem.F32(targetBase + 4);                            // 00833074..00833079
        float length = MathF.Sqrt(oy * oy + ox * ox);                                           // 00833087..00833099
        float inverse = 1.0f / T6GrenadeMath.LengthOrOne(length);                               // 0083309d..008330c1
        float nx = inverse * ox, ny = oy * inverse;                                             // 008330c5..008330cc
        float toOwner = DvarFloatOrZero("missileDroneClimbToOwner");                            // 008330bb..008330e2
        target.X = target.X + toOwner * nx;                                                     // 008330ec..00833103
        target.Y = target.Y + toOwner * ny;                                                     // 00833107..00833110
    }

    // ===== t6mp 00833520: DroneRotateVelocity(ent = eax, velocity, targetDir, distSq, out) =====
    // Turns the heading toward the target (DroneRotateDir), unless the target is beyond
    // missileDroneDistSqTargetAvoidanceDisabled: then a G_MissileTrace along the new heading, as long as
    // min(missileDroneDistanceAvoidance, speed * missileDroneDistanceAvoidanceSec), turns it toward the hit normal
    // instead. A small turn (under 30 degrees, 00be4204) accelerates (climbing, or heading up) or decelerates toward the
    // climb / descend speed limit; above missileDroneSpeedMin a turn costs speed (missileDroneTurnDecel per 180 degrees).
    Vector3 DroneRotateVelocity(uint missile, Vector3 velocity, Vector3 targetDir, float distanceSquared, DroneTrace trace)
    {
        uint clipMask = mem.U32(missile + GE.clipmask) & 0xfd7fffffu;                           // 00833535 / 00833545
        float avoidance = DvarFloatOrZero("missileDroneDistanceAvoidance");                     // 0083354b
        float avoidanceSeconds = DvarFloatOrZero("missileDroneDistanceAvoidanceSec");           // 0083355b
        float avoidanceDisabled = DvarFloatOrZero("missileDroneDistSqTargetAvoidanceDisabled"); // 0083356b
        float speed = MathF.Sqrt(velocity.X * velocity.X + velocity.Y * velocity.Y + velocity.Z * velocity.Z);   // 00833577..0083359e
        float roll = mem.F32(missile + GE.s_apos + TrajectoryBase + 8);                         // 00833585
        float inverse = 1.0f / T6GrenadeMath.LengthOrOne(speed);                                // 008335a2..008335d4
        Vector3 current = new(velocity.X * inverse, inverse * velocity.Y, inverse * velocity.Z); // 008335d8..008335f3
        float lookAhead = speed * avoidanceSeconds;                                             // 00833605
        if (avoidance > lookAhead)                                                              // 0083360b comiss / jbe
            avoidance = lookAhead;
        float turn = DroneRotateDir(missile, current, targetDir, roll, false, out Vector3 heading);   // 00833631 00833120
        if (distanceSquared > avoidanceDisabled)                                                // 00833644 comiss / jbe
        {
            Vector3 start = EntOrigin(missile);
            Vector3 end = new(heading.X * avoidance + start.X, heading.Y * avoidance + start.Y,
                heading.Z * avoidance + start.Z);                                               // 00833655..008336a6
            int number = mem.I32(missile + GE.s_number);
            uint weapon = mem.U32(missile + (uint)GL.entityState_s.weapon);
            T6MissileTrace hit = trace(start, end, number, clipMask, weapon);                   // 008336b3 004ac240
            if (hit.HitType == 4)                                                               // 008336bb
                hit = trace(start, end, number, clipMask & 0xffffffefu, weapon);                // 008336db 004ac240
            if (!hit.StartSolid && 1.0f > hit.Fraction)                                         // 008336e3..008336f7
                turn = DroneRotateDir(missile, current, hit.Normal, roll, true, out heading);   // 00833715 00833120
        }
        float newSpeed = speed;
        if (30.0f > turn)                                                                       // 00833723 comiss / jbe
        {
            bool climb = mem.I32(missile + DroneStage) == 1 || velocity.Z > 0.0f;               // 00833732..0083374a
            float acceleration = DvarFloatOrZero(climb ? "missileDroneAccelClimb" : "missileDroneAccelDescend");
            float accelerated = (float)((double)acceleration * (double)0.05f + (double)speed);   // 00833773..0083377d (x87)
            float limit = DvarFloatOrZero(climb ? "missileDroneSpeedLimitClimb" : "missileDroneSpeedLimitDescend");
            newSpeed = accelerated > limit ? limit : accelerated;                               // 0083378d..0083379d (fcompi / jbe)
        }
        if (newSpeed > DvarFloatOrZero("missileDroneSpeedMin"))                                 // 008337a3..008337ba
        {
            double decel = DvarFloatOrZero("missileDroneTurnDecel");                            // 008337bc..008337c2
            newSpeed = (float)((1.0 - (double)turn * (double)BitConverter.UInt32BitsToSingle(0x3bb60b61) * decel) * (double)newSpeed);   // 008337c7..008337de (x87, 00c25db8)
        }
        return new Vector3(heading.X * newSpeed, heading.Y * newSpeed, heading.Z * newSpeed);   // 008337e2..00833814
    }

    // ===== t6mp 00833120: DroneRotateDir(ent = esi, currentDir, targetDir, currentRoll, avoidImpact, resultDir = edi) =====
    // The angle between the headings in degrees ((1 - (dot + 1) / 2) * 180). At most 0.1 degrees: the target heading
    // is taken and the roll flattens (missileDroneflattenRollRatio). Otherwise the heading turns at most
    // missileDroneTurnRate{Avoidance,Ascent,Decent} degrees per second (one 50 ms frame of it; a turn within
    // missileDroneTurnRateSmallAdjustments of a whole frame snaps to the target instead, never for avoidance, and leaves
    // the position and angles alone), by a quaternion slerp of the two headings' orientations, and the roll leans into
    // the turn (missileDroneTurnMaxRoll at missileDroneTurnMaxRate, at most missileDroneTurnMaxRollChange per frame).
    // Each turn that is taken also advances the trajectory base one frame along the current velocity and sets the
    // angles from it. Returns the angle (0 when the target heading was taken without a turn).
    float DroneRotateDir(uint missile, Vector3 current, Vector3 target, float currentRoll, bool avoidImpact, out Vector3 result)
    {
        float maxRoll = DvarFloatOrZero("missileDroneTurnMaxRoll");                             // 00833139
        float maxRollChange = DvarFloatOrZero("missileDroneTurnMaxRollChange");                 // 00833149
        float maxRate = DvarFloatOrZero("missileDroneTurnMaxRate");                             // 00833159
        float smallAdjustments = DvarFloatOrZero("missileDroneTurnRateSmallAdjustments");       // 00833168
        float flattenRatio = DvarFloatOrZero("missileDroneflattenRollRatio");                   // 00833178
        float maxDegreesPerSecond = DvarFloatOrZero(avoidImpact ? "missileDroneTurnRateAvoidance"
            : mem.I32(missile + DroneStage) == 1 ? "missileDroneTurnRateAscent" : "missileDroneTurnRateDecent");   // 00833184..008331af
        float dot = current.Y * target.Y + current.X * target.X + current.Z * target.Z;        // 008331b8..008331e5
        float angle = (1.0f - (dot + 1.0f) * 0.5f) * 180.0f;                                    // 008331e9..008331fc
        uint pos = missile + GE.s_pos, apos = missile + GE.s_apos;
        if (0.1f >= angle)                                                                      // 0083320f comiss / jb (NaN turns)
        {
            result = target;                                                                    // 00833222..00833235
            DroneAdvanceOneFrame(missile);                                                      // 0083321a..00833272
            mem.F32(apos + TrajectoryBase + 8) = flattenRatio * currentRoll;                    // 00833277..0083328a
            return 0.0f;
        }
        float degreesPerSecond = angle * 20.0f;                                                 // 00833297
        float reciprocal = 1.0f / degreesPerSecond;                                             // 008332a8
        float fraction = reciprocal * maxDegreesPerSecond;                                      // 008332ac..008332b3
        if (maxDegreesPerSecond > degreesPerSecond)                                             // 008332a5 comiss / jbe
        {
            float small = degreesPerSecond * smallAdjustments;                                  // 008332c3..008332c6
            fraction = reciprocal * small;                                                      // 008332cc
            if (avoidImpact || small > degreesPerSecond)                                        // 008332bb..008332db
            {
                result = target;                                                                // 008332dd..008332ee
                return 0.0f;
            }
        }
        Span<float> angles = stackalloc float[3];
        Span<float> axis = stackalloc float[9];
        Span<float> from = stackalloc float[4];
        Span<float> to = stackalloc float[4];
        Span<float> quat = stackalloc float[4];
        WriteAngles(angles, T6GrenadeMath.VecToAngles(current));                                // 008332fc 005cd2a0
        GscBuiltinsCommon.AnglesToAxis(angles, axis);                                           // 0083330b 004d01f0
        GscBuiltinsCommon.AxisToQuat(axis, from);                                               // 0083331a 005de290
        WriteAngles(angles, T6GrenadeMath.VecToAngles(target));                                 // 00833325 005cd2a0
        GscBuiltinsCommon.AnglesToAxis(angles, axis);                                           // 00833337 004d01f0
        GscBuiltinsCommon.AxisToQuat(axis, to);                                                 // 00833349 005de290
        QuatSlerp(from, to, fraction, quat);                                                    // 0083336c 0059b740
        float length = MathF.Sqrt(quat[1] * quat[1] + quat[0] * quat[0] + quat[2] * quat[2] + quat[3] * quat[3]);   // 00833371..008333b4
        if (!(length == 0.0f))                                                                  // 008333b8 ucomiss / lahf / jnp
        {
            float scale = 1.0f / length;
            for (int i = 0; i < 4; ++i)
                quat[i] *= scale;                                                               // 008333c5..008333f3
        }
        result = UnitQuatToForward(quat);                                                       // 008333ff 005f3010
        float resultYaw = DroneVecToYaw(result);                                                // 00833405 005d9310
        double yawDifference = (double)DroneVecToYaw(current) - (double)resultYaw;              // 0083340f..00833414 (x87 fsub)
        float wrapped = (float)yawDifference;                                                   // 0083341b fst
        if (yawDifference > 180.0)                                                              // 0083341f..00833431 (fcompi on the unrounded difference)
            wrapped -= 360.0f;
        else if (-180.0f > wrapped)                                                             // 0083343d..00833448
            wrapped += 360.0f;
        if (0.0f > wrapped)                                                                     // 00833452..00833468
            maxRoll *= -1.0f;
        DroneAdvanceOneFrame(missile);                                                          // 0083346e..008334b7
        float targetRoll = angle / maxRate * maxRoll;                                           // 008334bc..008334d7
        float rollStep = targetRoll - currentRoll;                                              // 008334e3
        if (0.0f > rollStep)
            rollStep *= -1.0f;                                                                  // 008334e7..008334ec
        if (rollStep > maxRollChange)                                                           // 008334fa comiss / jbe
        {
            float change = maxRollChange;
            if (0.0f > targetRoll)
                change *= -1.0f;                                                                // 008334ff..00833504
            targetRoll = change + currentRoll;                                                  // 0083350c
        }
        mem.F32(apos + TrajectoryBase + 8) = targetRoll;                                        // 00833514
        return angle;
    }

    // 0083321a..00833272 / 0083346e..008334b7: pos.trBase += pos.trDelta * 0.05 (one frame), then
    // vectoangles(pos.trDelta) into apos.trBase.
    void DroneAdvanceOneFrame(uint missile)
    {
        uint pos = missile + GE.s_pos;
        for (uint i = 0; i < 12; i += 4)
            mem.F32(pos + TrajectoryBase + i) = mem.F32(pos + TrajectoryDelta + i) * 0.05f + mem.F32(pos + TrajectoryBase + i);
        WriteVector(missile + GE.s_apos + TrajectoryBase, T6GrenadeMath.VecToAngles(ReadVector(pos + TrajectoryDelta)));   // 005cd2a0
    }

    static void WriteAngles(Span<float> angles, Vector3 value)
    {
        angles[0] = value.X;
        angles[1] = value.Y;
        angles[2] = value.Z;
    }

    // ===== t6mp 0059b740: QuatSlerp(from, to, frac, out) =====
    // The shorter way round (a negative dot flips the destination's terms); nearly parallel (dot above 0.95, 00be7834)
    // interpolates linearly, otherwise by acosf / sinf weights. The result is not normalised.
    static void QuatSlerp(ReadOnlySpan<float> from, ReadOnlySpan<float> to, float frac, Span<float> result)
    {
        float dot = to[0] * from[0] + to[1] * from[1] + to[2] * from[2] + to[3] * from[3];     // 0059b75a..0059b78b
        bool flip = 0.0f > dot;                                                                 // 0059b792 comiss / jbe
        if (flip)
            dot *= -1.0f;
        float fromWeight, toWeight;
        if (dot > 0.95f)                                                                        // 0059b7ad comiss / jbe
        {
            fromWeight = 1.0f - frac;                                                           // 0059b7b6..0059b7c4
            toWeight = frac;
        }
        else
        {
            float theta = SseInverseTrig.acosf(dot);                                            // 0059b7ca a75a0c
            float inverseSine = 1.0f / SpawnLibm.sinf(theta);                                   // 0059b7d5 a742b4
            fromWeight = SpawnLibm.sinf((1.0f - frac) * theta) * inverseSine;                   // 0059b7e6..0059b805
            toWeight = SpawnLibm.sinf(theta * frac) * inverseSine;                              // 0059b811..0059b822
        }
        for (int i = 0; i < 4; ++i)
        {
            float toTerm = to[i] * toWeight;                                                    // 0059b846 / 0059b863 / ...
            if (flip)
                toTerm *= -1.0f;                                                                // 0059b852 / 0059b867 / ...
            result[i] = toTerm + from[i] * fromWeight;                                          // 0059b856 / 0059b873 / ...
        }
    }

    // ===== t6mp 005f3010: UnitQuatToForward(quat, forward) =====
    static Vector3 UnitQuatToForward(ReadOnlySpan<float> q) => new(
        1.0f - (q[1] * q[1] + q[2] * q[2]) * 2.0f,                                             // 005f3014..005f3046
        (q[0] * q[1] + q[3] * q[2]) * 2.0f,                                                    // 005f304a..005f3065
        (q[0] * q[2] - q[3] * q[1]) * 2.0f);                                                   // 005f306a..005f3085

    // ===== t6mp 005d9310: vectoyaw =====
    // 0 for a vertical vector (ucomiss: a NaN component computes); the CRT atan2 (00a749c8) in doubles, to degrees in
    // singles, +360 when negative. The value is returned on the x87 stack as the stored float.
    static float DroneVecToYaw(Vector3 v)
    {
        if (v.Y == 0.0f && v.X == 0.0f)
            return 0.0f;
        float yaw = (float)T6Sse2Atan2.Atan2((double)v.Y, (double)v.X);
        yaw *= 180.0f;
        yaw *= T6PmoveShared.InvPi;
        return (yaw >= 0.0f ? 0.0f : 360.0f) + yaw;
    }
}
