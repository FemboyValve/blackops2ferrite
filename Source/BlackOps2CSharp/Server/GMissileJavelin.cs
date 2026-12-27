using System.Numerics;
using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// The javelin arm of GuidedMissileSteering (t6mp 00837090, guidedMissileType 3: heli_gunner_rockets_mp,
// remote_mortar_missile_mp). Transcribed from t6mp: JavelinSteering 00834000 and its helpers, the climb exit 00833f60
// (ceiling, then the climb angle 00833a20, then a fixed 400-unit horizontal radius), JavelinClimbOffset 00833af0,
// JavelinRotateVelocity 00833df0 and JavelinRotateDir 00833c10. The shape is the drone's (GMissileDrone.cs) without its
// avoidance trace, roll and small-adjustment snap: the heading turns at most missileJavTurnRate{Direct,Top} degrees per
// second by a quaternion slerp (QuatSlerp 0059b740), a turn under 30 degrees accelerates toward the climb / descend limit,
// and every turn costs speed (missileJavTurnDecel per 180 degrees, no minimum speed). The final scale stays on the x87
// stack (53-bit) and is rounded once per component.
//
// Missile union members as for the drone: +0x268 the target offset, +0x274 the climb stage (0 not ignited, 1 climbing,
// 2 diving), +0x278 1 for a direct attack. Dvar pointers mapped to names from their registration (0059621f..0059657b: each
// store follows the next registration's name push).
//
// Suite `missile-javelin-oracle` replays GMissileJavelinOracle.g.cs, written by Tests/WeaponOracle/javelin_oracle.py
// (t6mp's 00834000 run whole in unicorn; it makes no trace).
// ============================================================================

internal sealed partial class T6ServerGame
{
    // ===== t6mp 00834000: JavelinSteering(ent = eax, weapDef = ecx) =====
    internal void JavelinMissileSteering(uint missile, T6WeaponDef def)
    {
        uint pos = missile + GE.s_pos;
        if (mem.I32(missile + DroneStage) == 0)
        {
            if (level_time - mem.I32(missile + GrenadeStateLaunchTime) < def.projIgnitionDelay)  // 0083400f..0083401d (jl)
                return;
            mem.I32(missile + DroneStage) = 1;                                                  // 00834023
            mem.U8(pos) = 1;                                                                    // 0083402d: trType
            WriteVector(pos + TrajectoryBase, EntOrigin(missile));                              // 00834031..00834049 (fld / fstp)
        }
        Vector3 target = GetMissileTargetPosition(missile);                                     // 00834052 00832b30
        if (mem.I32(missile + DroneStage) == 1)
        {
            if (JavelinClimbIsComplete(missile, target))                                        // 00834067 00833f60
                mem.I32(missile + DroneStage) = 2;
            else
                JavelinClimbOffset(missile, ref target);                                        // 00834080 00833af0
        }
        Vector3 basePos = ReadVector(pos + TrajectoryBase);
        float dx = target.X - basePos.X, dy = target.Y - basePos.Y, dz = target.Z - basePos.Z;  // 00834085..008340a1
        float length = MathF.Sqrt(dy * dy + dx * dx + dz * dz);                                 // 008340a6..008340c3
        float inverse = 1.0f / T6GrenadeMath.LengthOrOne(length);                               // 008340c7..008340e9
        Vector3 direction = new(dx * inverse, dy * inverse, dz * inverse);                      // 008340ee..008340f6
        Vector3 velocity = ReadVector(pos + TrajectoryDelta);
        WriteVector(pos + TrajectoryDelta, JavelinRotateVelocity(missile, velocity, direction)); // 00834111 00833df0
    }

    // ===== t6mp 00833f60: the javelin climb exit (ent = ecx, targetPos = eax) =====
    // Above the ceiling (the height over the target, less the target offset's z, exceeds missileJavClimbCeiling{Direct,Top})
    // and then either within the climb angle (00833a20) or within 400 units horizontally (00c67c3c).
    bool JavelinClimbIsComplete(uint missile, Vector3 target)
    {
        float height = mem.F32(missile + GE.s_pos + TrajectoryBase + 8) - target.Z
            - mem.F32(missile + RocketTargetOffset + 8);                                        // 00833f6d..00833f7a
        float ceiling = DvarFloatOrZero(mem.I32(missile + DroneDirectAttack) == 1
            ? "missileJavClimbCeilingDirect" : "missileJavClimbCeilingTop");                   // 00833f66..00833f9e
        if (!(height > ceiling))                                                                // 00833fab comiss / jbe
            return false;
        if (JavelinClimbWithinAngle(missile, target))                                           // 00833fb2 00833a20
            return true;
        uint basePos = missile + GE.s_pos + TrajectoryBase;
        float hx = target.X - mem.F32(basePos), hy = target.Y - mem.F32(basePos + 4);
        return 400.0f > MathF.Sqrt(hy * hy + hx * hx);                                          // 00833fc3..00833ff1 (ja)
    }

    // ===== t6mp 00833a20: the javelin climb angle (ent = esi, targetPos = edi) =====
    // DroneClimbExceededAngle's body with missileJavClimbAngle{Direct,Top}: true while |atan(along / height)| in degrees is
    // below the limit.
    bool JavelinClimbWithinAngle(uint missile, Vector3 target)
    {
        float limit = DvarFloatOrZero(mem.I32(missile + DroneDirectAttack) != 0
            ? "missileJavClimbAngleDirect" : "missileJavClimbAngleTop");                       // 00833a21..00833a3e
        uint pos = missile + GE.s_pos;
        float vx = mem.F32(pos + TrajectoryDelta), vy = mem.F32(pos + TrajectoryDelta + 4);
        float horizontal = MathF.Sqrt(vx * vx + vy * vy);                                       // 00833a42..00833a58
        float inverse = 1.0f / T6GrenadeMath.LengthOrOne(horizontal);                           // 00833a5c..00833a91
        float along = (target.Y - mem.F32(pos + TrajectoryBase + 4)) * (vy * inverse)
            + (target.X - mem.F32(pos + TrajectoryBase)) * (vx * inverse);                     // 00833a95..00833ab8
        float ratio = along / (target.Z - mem.F32(pos + TrajectoryBase + 8));                    // 00833a87..00833abc
        float degrees = MathF.Abs(SseInverseTrig.atanf(ratio) * BitConverter.UInt32BitsToSingle(0x42652ee0));   // 00833ac0 a77c8f, 00833ac5 (00c21dfc), andps
        return limit > degrees;                                                                 // 00833ad9 comiss / jbe
    }

    // ===== t6mp 00833af0: JavelinClimbOffset (ent = edi, targetPos = esi) =====
    // A top attack climbs missileJavClimbHeightTop above the target; a direct attack climbs missileJavClimbHeightDirect above
    // it and leans missileJavClimbToOwner units toward the owner (no owner: g_entities[ENTITYNUM_NONE], 0x22b64a4),
    // horizontally, from the target entity's trajectory base.
    void JavelinClimbOffset(uint missile, ref Vector3 target)
    {
        if (mem.I32(missile + DroneDirectAttack) == 0)
        {
            target.Z = DvarFloatOrZero("missileJavClimbHeightTop") + target.Z;                  // 00833afc..00833b0d (fadd, one rounding)
            return;
        }
        target.Z = DvarFloatOrZero("missileJavClimbHeightDirect") + target.Z;                   // 00833b14..00833b26
        ushort ownerNumber = mem.U16(missile + GE.r_ownerNum);                                  // 00833b29
        uint owner = ownerNumber != 0 ? T6GameMemory.Ent(ownerNumber - 1) : T6GameMemory.Ent(T6GameMemory.ENTITYNUM_NONE);
        uint targetEnt = T6GameMemory.Ent(mem.U16(missile + GL.gentity_t.missileTargetEnt) - 1);   // 00833b4a..00833b56
        uint ownerBase = owner + GE.s_pos + TrajectoryBase, targetBase = targetEnt + GE.s_pos + TrajectoryBase;
        float ox = mem.F32(ownerBase) - mem.F32(targetBase);                                    // 00833b51..00833b5c
        float oy = mem.F32(ownerBase + 4) - mem.F32(targetBase + 4);                            // 00833b64..00833b69
        float length = MathF.Sqrt(oy * oy + ox * ox);                                           // 00833b77..00833b89
        float inverse = 1.0f / T6GrenadeMath.LengthOrOne(length);                               // 00833b8d..00833bb1
        float nx = inverse * ox, ny = oy * inverse;                                             // 00833bb5..00833bbc
        float toOwner = DvarFloatOrZero("missileJavClimbToOwner");                              // 00833bab..00833bd2
        target.X = target.X + toOwner * nx;                                                     // 00833bd6..00833bf3
        target.Y = target.Y + toOwner * ny;                                                     // 00833bf7..00833c00
    }

    // ===== t6mp 00833df0: JavelinRotateVelocity(ent, velocity, out; targetDir = esi) =====
    Vector3 JavelinRotateVelocity(uint missile, Vector3 velocity, Vector3 targetDir)
    {
        float speed = MathF.Sqrt(velocity.X * velocity.X + velocity.Y * velocity.Y + velocity.Z * velocity.Z);   // 00833df8..00833e1a
        float inverse = 1.0f / T6GrenadeMath.LengthOrOne(speed);                                // 00833e1e..00833e4c
        Vector3 current = new(velocity.X * inverse, inverse * velocity.Y, inverse * velocity.Z); // 00833e50..00833e6b
        float turn = JavelinRotateDir(missile, current, targetDir, out Vector3 heading);        // 00833e89 00833c10
        float newSpeed = speed;
        if (30.0f > turn)                                                                       // 00833e8e..00833ea3 comiss / jbe (00be4204)
        {
            bool climb = mem.I32(missile + DroneStage) == 1 || velocity.Z > 0.0f;               // 00833ea5..00833eba
            float acceleration = DvarFloatOrZero(climb ? "missileJavAccelClimb" : "missileJavAccelDescend");
            newSpeed = (float)((double)acceleration * (double)0.05f + (double)speed);           // 00833ee3..00833eed (x87, 00c15a78)
            float limit = DvarFloatOrZero(climb ? "missileJavSpeedLimitClimb" : "missileJavSpeedLimitDescend");
            if (newSpeed > limit)                                                               // 00833efd..00833f05 (fcompi / jbe)
                newSpeed = limit;
        }
        double decel = DvarFloatOrZero("missileJavTurnDecel");                                   // 00833f13..00833f1a
        double scale = (1.0 - (double)turn * (double)BitConverter.UInt32BitsToSingle(0x3bb60b61) * decel) * (double)newSpeed;   // 00833f1f..00833f38 (x87, 00c25db8)
        return new Vector3((float)(heading.X * scale), (float)(heading.Y * scale), (float)(heading.Z * scale));   // 00833f3c..00833f51
    }

    // ===== t6mp 00833c10: JavelinRotateDir(ent = eax, targetDir = esi, resultDir = edi, currentDir) =====
    // The angle between the headings in degrees ((1 - (dot + 1) / 2) * 180). At most 0.1 degrees, or a turn the rate
    // missileJavTurnRate{Direct,Top} covers within one 50 ms frame: the target heading, and 0. Otherwise a quaternion slerp
    // of the two headings' orientations by rate / (angle * 20), normalised, to a forward vector; returns the angle.
    float JavelinRotateDir(uint missile, Vector3 current, Vector3 target, out Vector3 result)
    {
        float maxDegreesPerSecond = DvarFloatOrZero(mem.I32(missile + DroneDirectAttack) == 0
            ? "missileJavTurnRateTop" : "missileJavTurnRateDirect");                           // 00833c13..00833c36
        float dot = current.Y * target.Y + target.X * current.X + current.Z * target.Z;        // 00833c3a..00833c5d
        float angle = (1.0f - (dot + 1.0f) * 0.5f) * 180.0f;                                    // 00833c61..00833c79
        if (0.1f >= angle)                                                                      // 00833c8c comiss / jb (NaN turns)
        {
            result = target;                                                                    // 00833c97..00833ca8
            return 0.0f;
        }
        float degreesPerSecond = angle * 20.0f;                                                 // 00833caf
        if (maxDegreesPerSecond > degreesPerSecond)                                             // 00833cbd comiss / ja
        {
            result = target;
            return 0.0f;
        }
        Span<float> angles = stackalloc float[3];
        Span<float> axis = stackalloc float[9];
        Span<float> from = stackalloc float[4];
        Span<float> to = stackalloc float[4];
        Span<float> quat = stackalloc float[4];
        WriteAngles(angles, T6GrenadeMath.VecToAngles(current));                                // 00833cce 005cd2a0
        GscBuiltinsCommon.AnglesToAxis(angles, axis);                                           // 00833cdd 004d01f0
        GscBuiltinsCommon.AxisToQuat(axis, from);                                               // 00833cec 005de290
        WriteAngles(angles, T6GrenadeMath.VecToAngles(target));                                 // 00833cf7 005cd2a0
        GscBuiltinsCommon.AnglesToAxis(angles, axis);                                           // 00833d06 004d01f0
        GscBuiltinsCommon.AxisToQuat(axis, to);                                                 // 00833d15 005de290
        float fraction = maxDegreesPerSecond / degreesPerSecond;                                // 00833d1a..00833d23 (divss)
        QuatSlerp(from, to, fraction, quat);                                                    // 00833d41 0059b740
        float length = MathF.Sqrt(quat[0] * quat[0] + quat[1] * quat[1] + quat[2] * quat[2] + quat[3] * quat[3]);   // 00833d46..00833d89
        if (!(length == 0.0f))                                                                  // 00833d8d ucomiss / lahf / jnp
        {
            float scale = 1.0f / length;
            for (int i = 0; i < 4; ++i)
                quat[i] *= scale;                                                               // 00833d9a..00833dc8
        }
        result = UnitQuatToForward(quat);                                                       // 00833dd4 005f3010
        return angle;
    }
}
