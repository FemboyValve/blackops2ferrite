using System.Numerics;
using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// A player linked to an entity (playerlinkto / playerlinktodelta): the link's initial view angles and view clamp
// (G_InitPlayerLinkAngles), and each frame's fixed-link pose (G_SetFixedLinkPlayer, from ClientEndFrame): the tag's world
// axis, the view turned with the parent (quaternion delta since the last frame, scaled by linkAnglesFrac), the view clamp
// lerped toward its goals, and the origin put on the tag. Transcribed from t6zm (the Zombies authority); t6mp / the
// reconstructed server addresses alongside. Every product and sum is an SSE single-precision step in the retail order.
// ============================================================================

internal sealed partial class T6ServerGame
{
    // gentity_t members of a player's blended link (written by the blending link builtins; read here as retail reads them):
    // the blend's start origin and velocity (extrapolated from the blend start), the start orientation quaternion, the
    // origin / view accel and decel times, the start time and the origin / view total times.
    const uint FixedLinkBlendOrigin = 0x22c, FixedLinkBlendVelocity = 0x238, FixedLinkBlendQuat = 0x244,
        FixedLinkPosAccel = 0x258, FixedLinkPosDecel = 0x25c, FixedLinkViewAccel = 0x260, FixedLinkViewDecel = 0x264,
        FixedLinkStartTime = 0x268, FixedLinkPosTotal = 0x26c, FixedLinkViewTotal = 0x270;

    /// <summary>link_viewClamp members (client + 0x5700 in t6zm): min start / current / goal (+0x00 / +0x08 / +0x10), max start /
    /// current / goal (+0x18 / +0x20 / +0x28), accelTime +0x30, decelTime +0x34, totalTime +0x38, startTime +0x3c.</summary>
    const uint ViewClampMinStart = 0x00, ViewClampMinCurrent = 0x08, ViewClampMaxStart = 0x18, ViewClampMaxCurrent = 0x20,
        ViewClampAccel = 0x30, ViewClampDecel = 0x34, ViewClampTotal = 0x38, ViewClampStartTime = 0x3c;

    /// <summary>ps.linkFlags bit 1 (the tag's own axis applies on top of the parent's: playerlinkedoffsetenable).</summary>
    const uint LinkFlagOffset = 0x2;

    /// <summary>ps.eFlags bit 0x4000: the player rides a vehicle (SetPlayerFixedLinkViewAngles leaves a vehicle seat's view alone).</summary>
    const uint PlayerEFlagInVehicle = 0x4000;

    // ===== t6zm 0053d890: G_InitPlayerLinkAngles(ent) (t6mp 005639d0, server 00632cd0) =====
    // The tag parent's axis (rows 0..2); with link_useTagAnglesForViewAngles its angles become ps.linkAngles and center the view
    // clamp, else ps.linkAngles is zeroed and the clamp centers on the tag's angles.
    void G_InitPlayerLinkAngles(uint ent)
    {
        Span<float> parent = stackalloc float[12], angles = stackalloc float[3];
        G_CalcTagParentAxis(ent, parent);                                                       // 0053d89e 006b1240
        uint client = mem.U32(ent + GE.client);
        if (mem.U8(LinkMember(client, GL.gclient_t.link_useTagAnglesForViewAngles)) != 0)
        {
            GscBuiltinsCommon.AxisToAngles(parent[..9], angles);                                // 0053d92c 005872d0
            WriteVec(client + GL.playerState_s.linkAngles, angles);
            G_UpdateViewAngleClamp(client, angles);                                             // 0053d93f 0086a460
            return;
        }
        WriteVec(client + GL.playerState_s.linkAngles, [0f, 0f, 0f]);                           // 0053d94c..0053d95f
        GscBuiltinsCommon.AxisToAngles(parent[..9], angles);                                    // 0053d96d
        G_UpdateViewAngleClamp(client, angles);                                                 // 0053d97e
    }

    // ===== t6zm 0086a330: CalcLerpFraction(startTime, accelTime, decelTime, totalTime) (register arguments) =====
    // The fraction of an accelerate / cruise / decelerate move at level.time: 1 for a total time of 0.001 or less; the
    // cruise rate 2 / (2 total - accel - decel); the time since the start split into the accel, cruise and decel parts;
    // clamped to 0..1 (the clamps as compiled: result - 1 >= 0 gives 1, -result >= 0 gives 0, NaN passes).
    float CalcLerpFraction(float startTime, float accelTime, float decelTime, float totalTime)
    {
        if (0.001f >= totalTime)                                                                // 0086a339 (0.001 at c5afc4)
            return 1.0f;
        float rate = 2.0f / (totalTime * 2.0f - accelTime - decelTime);                         // 0086a348..0086a35f
        float t = (float)level_time * 0.001f - startTime;                                       // 0086a366..0086a375
        float accelPart, cruise, decelPart;
        if (accelTime > t)                                                                      // 0086a37b
        {
            accelPart = t; cruise = 0.0f; decelPart = 0.0f;
        }
        else
        {
            accelPart = accelTime;
            float cruiseEnd = totalTime - decelTime;                                            // 0086a393
            if (cruiseEnd > t)
            {
                cruise = t - accelTime; decelPart = 0.0f;
            }
            else
            {
                cruise = cruiseEnd - accelTime;                                                 // 0086a3ab
                float past = (t - accelTime) - cruise;
                decelPart = decelTime - past >= 0.0f ? past : decelTime;                        // 0086a3b3..0086a3c4
            }
        }
        float accelDistance = accelTime == 0.0f ? 0.0f : rate / accelTime * 0.5f * accelPart * accelPart;   // 0086a3c7..0086a3e6
        float decelDistance = decelTime == 0.0f ? 0.0f
            : ((-1.0f / decelTime) * rate * 0.5f * decelPart + rate) * decelPart;               // 0086a3ee..0086a421
        float result = cruise * rate + accelDistance + decelDistance;                           // 0086a3f2, 0086a424, 0086a428
        float clamped = result - 1.0f >= 0.0f ? 1.0f : result;                                  // 0086a42c..0086a440
        return -result >= 0.0f ? 0.0f : clamped;                                                // 0086a443..0086a44f
    }

    // ===== t6zm 0086a460: G_UpdateViewAngleClamp(client, worldAnglesCenter) (server 00632af0) =====
    // The clamp's current min / max lerp from start to goal by its accel / decel fraction; ps.viewAngleClampRange is half the
    // span and ps.viewAngleClampBase the max edge plus the center less the range, normalized to 0..360 (00580250).
    void G_UpdateViewAngleClamp(uint client, ReadOnlySpan<float> center)
    {
        uint clamp = LinkMember(client, GL.gclient_t.link_viewClamp);
        float f = CalcLerpFraction(mem.F32(clamp + ViewClampStartTime), mem.F32(clamp + ViewClampAccel),
            mem.F32(clamp + ViewClampDecel), mem.F32(clamp + ViewClampTotal));                  // 0086a465..0086a48c
        for (uint i = 0; i < 2; ++i)
        {
            float minStart = mem.F32(clamp + ViewClampMinStart + i * 4);
            mem.F32(clamp + ViewClampMinCurrent + i * 4) = (mem.F32(clamp + ViewClampMinGoal0 + i * 4) - minStart) * f + minStart;
        }
        for (uint i = 0; i < 2; ++i)
        {
            float maxStart = mem.F32(clamp + ViewClampMaxStart + i * 4);
            mem.F32(clamp + ViewClampMaxCurrent + i * 4) = (mem.F32(clamp + ViewClampMaxGoal0 + i * 4) - maxStart) * f + maxStart;
        }
        uint range = client + GL.playerState_s.viewAngleClampRange, clampBase = client + GL.playerState_s.viewAngleClampBase;
        mem.F32(range) = (mem.F32(clamp + ViewClampMaxCurrent) - mem.F32(clamp + ViewClampMinCurrent)) * 0.5f;          // 0086a525..0086a53d
        mem.F32(clampBase) = mem.F32(clamp + ViewClampMaxCurrent) + center[0];                                          // 0086a545..0086a551
        mem.F32(clampBase) = T6GrenadeMath.AngleNormalize360(mem.F32(clampBase) - mem.F32(range));                      // 0086a559..0086a56b
        mem.F32(range + 4) = (mem.F32(clamp + ViewClampMaxCurrent + 4) - mem.F32(clamp + ViewClampMinCurrent + 4)) * 0.5f;
        mem.F32(clampBase + 4) = center[1] + mem.F32(clamp + ViewClampMaxCurrent + 4);                                  // 0086a591..0086a59e
        mem.F32(clampBase + 4) = T6GrenadeMath.AngleNormalize360(mem.F32(clampBase + 4) - mem.F32(range + 4));          // 0086a5a6..0086a5b8
    }

    // ===== t6zm 00428b10: G_SetFixedLinkPlayer(ent) (server 006339a0) =====
    // The world axis of the link: the tag parent's axis, times the tag's own axis with playerlinkedoffsetenable (linkFlags 2).
    // A blending link lerps the origin and the view by their accel / decel fractions (1 otherwise). The view angles follow
    // the axis; without the weapon-view delta link (linkFlags 4) the entity's angles become stationary, the origin goes
    // on the tag and the entity is relinked.
    void G_SetFixedLinkPlayer(uint ent)
    {
        uint client = mem.U32(ent + GE.client), info = mem.U32(ent + GL.gentity_t.tagInfo);
        Span<float> world = stackalloc float[12];
        if ((mem.U32(client + GL.playerState_s.linkFlags) & LinkFlagOffset) != 0)
        {
            Span<float> parent = stackalloc float[12], local = stackalloc float[12];
            G_CalcTagParentAxis(ent, parent);                                                   // 00428b35 006b1240
            for (int i = 0; i < 12; ++i)
                local[i] = mem.F32(info + TagAxis + (uint)i * 4);
            LinkMultiply43(local, parent, world);                                               // 00428b48 004a4df0
        }
        else
            G_CalcTagParentAxis(ent, world);                                                    // 00428b58
        float posFraction = 1.0f, viewFraction = 1.0f;
        if (mem.U8(info + TagBlend) != 0)                                                       // 00428b60
        {
            float start = mem.F32(ent + FixedLinkStartTime);
            posFraction = CalcLerpFraction(start, mem.F32(ent + FixedLinkPosAccel), mem.F32(ent + FixedLinkPosDecel),
                mem.F32(ent + FixedLinkPosTotal));                                              // 00428b92
            viewFraction = CalcLerpFraction(start, mem.F32(ent + FixedLinkViewAccel), mem.F32(ent + FixedLinkViewDecel),
                mem.F32(ent + FixedLinkViewTotal));                                             // 00428bc0
        }
        SetPlayerFixedLinkViewAngles(ent, world, viewFraction);                                 // 00428be3 0086a5d0
        if ((mem.U32(client + GL.playerState_s.linkFlags) & LinkFlags.Fixed) != 0)
            return;
        G_SetAngle(ent, ReadVec(ent + GE.r_currentAngles));                                     // 00428bfc 005ecfc0
        SetPlayerFixedLinkOrigin(ent, world, posFraction);                                      // 00428c13 0086ad80
        SV_LinkEntity(ent);                                                                     // 00428c19 005b8300
    }

    // ===== t6zm 0086a5d0: SetPlayerFixedLinkViewAngles(ent, worldAxis, lerpFraction) (server 00632f00) =====
    // Nothing for a vehicle seat (in-vehicle eFlag, a vehicle parent, a vehicle position). Else the axis's angles center the
    // view clamp. A linkFlags-1 link sets the view outright: the blend's start quaternion lerped to the axis's (00549be0)
    // becomes ps.linkAngles and the view. Otherwise the view turns with the parent: the rotation since the last frame
    // (prevLinkedInvQuat times the axis's quaternion; identity the first frame), scaled by linkAnglesFrac (a lerp from
    // identity), is applied to the view (and, past looking straight up with player_view_pitch_up over 85, flipped); the view's
    // roll is the axis's; ps.linkAngles takes the axis's angles (link_useTagAnglesForViewAngles) or turns by the same rotation.
    void SetPlayerFixedLinkViewAngles(uint ent, ReadOnlySpan<float> worldAxis, float lerpFraction)
    {
        uint client = mem.U32(ent + GE.client);
        if ((mem.U32(client + GL.playerState_s.eFlags) & PlayerEFlagInVehicle) != 0
            && mem.U32(mem.U32(mem.U32(ent + GL.gentity_t.tagInfo) + TagParent) + GL.gentity_t.vehicle) != 0
            && mem.I32(client + GL.playerState_s.vehiclePos) != 0)                              // 0086a5e5..0086a60c
            return;
        Span<float> worldAngles = stackalloc float[3], quat = stackalloc float[4], delta = stackalloc float[4];
        Span<float> axis = stackalloc float[9], angles = stackalloc float[3], turned = stackalloc float[4];
        GscBuiltinsCommon.AxisToAngles(worldAxis[..9], worldAngles);                            // 0086a618 005872d0
        G_UpdateViewAngleClamp(client, worldAngles);                                            // 0086a623 0086a460
        GscBuiltinsCommon.AxisToQuat(worldAxis[..9], quat);                                     // 0086a62e 004479f0
        if ((mem.U32(client + GL.playerState_s.linkFlags) & LinkFlagLinkedViewActive) != 0)    // 0086a636
        {
            Span<float> start = stackalloc float[4];
            for (int i = 0; i < 4; ++i)
                start[i] = mem.F32(ent + FixedLinkBlendQuat + (uint)i * 4);
            QuatLerp(start, quat, lerpFraction, turned);                                        // 0086a663 00549be0
            T6ServerDObjMath.QuatToAxis(new Quaternion(turned[0], turned[1], turned[2], turned[3]), axis);   // 0086a675 0053b670
            GscBuiltinsCommon.AxisToAngles(axis, angles);                                       // 0086a687
            WriteVec(client + GL.playerState_s.linkAngles, angles);                   // 0086a68c..0086a6c1
            ApplyFixedLinkViewDelta(client, angles);                                            // 0086a6c9..0086a766
            return;
        }
        uint prev = LinkMember(client, GL.gclient_t.prevLinkedInvQuat);
        uint prevSet = LinkMember(client, GL.gclient_t.prevLinkAnglesSet);
        if (mem.U8(prevSet) != 0)                                                               // 0086a776
        {
            float px = mem.F32(prev), py = mem.F32(prev + 4), pz = mem.F32(prev + 8), pw = mem.F32(prev + 12);
            float qx = quat[0], qy = quat[1], qz = quat[2], qw = quat[3];
            delta[0] = ((qw * px + pw * qx) + pz * qy) - qz * py;                               // 0086a783..0086a7d5
            delta[1] = ((qw * py - pz * qx) + pw * qy) + qz * px;                               // 0086a7db..0086a815
            delta[2] = ((qx * py + pz * qw) - qy * px) + pw * qz;                               // 0086a81b..0086a855
            delta[3] = ((pw * qw - qx * px) - qy * py) - pz * qz;                               // 0086a85b..0086a89d
            mem.F32(prev) = -qx; mem.F32(prev + 4) = -qy; mem.F32(prev + 8) = -qz; mem.F32(prev + 12) = qw;   // 0086a8a3..0086a8d3
            ReadOnlySpan<float> identity = [0f, 0f, 0f, 1f];                                    // 0086a8db..0086a8fe
            QuatLerp(identity, delta, mem.F32(LinkMember(client, GL.gclient_t.linkAnglesFrac)), delta);   // 0086a919 00549be0
        }
        else
        {
            mem.U8(prevSet) = 1;                                                                // 0086a923
            mem.F32(prev) = -quat[0]; mem.F32(prev + 4) = -quat[1]; mem.F32(prev + 8) = -quat[2]; mem.F32(prev + 12) = quat[3];
            delta[0] = 0f; delta[1] = 0f; delta[2] = 0f; delta[3] = 1f;                         // 0086a973..0086a990
        }
        uint view = client + GL.playerState_s.viewangles;
        Span<float> viewQuat = stackalloc float[4];
        GscBuiltinsCommon.AnglesToAxis(ReadVec(view), axis);                                    // 0086a9a5 00429360
        GscBuiltinsCommon.AxisToQuat(axis, viewQuat);                                           // 0086a9b7 004479f0
        FixedLinkQuatMultiply(viewQuat, delta, turned);                                         // 0086a9bc..0086aab1
        T6ServerDObjMath.QuatToAxis(new Quaternion(turned[0], turned[1], turned[2], turned[3]), axis);   // 0086aaba 0053b670
        GscBuiltinsCommon.AxisToAngles(axis, angles);                                           // 0086aacc 005872d0
        float pitchUp = DvarFloat("player_view_pitch_up");                                      // 0086aad7 005ff860
        if (-90.0f > mem.F32(view) && pitchUp > 85.0f)                                          // 0086aaeb..0086aafd
        {
            angles[1] = angles[1] + 180.0f;                                                     // 0086aaff..0086ab0d
            angles[0] = (angles[0] - 180.0f) * -1.0f;                                           // 0086ab13..0086ab29
        }
        ApplyFixedLinkViewDelta(client, angles);                                                // 0086ab3f..0086abd4
        mem.F32(view + 8) = worldAngles[2];                                                     // 0086abda..0086abe0
        if (mem.U8(LinkMember(mem.U32(ent + GE.client), GL.gclient_t.link_useTagAnglesForViewAngles)) != 0)   // 0086abe8..0086abf5
        {
            WriteVec(client + GL.playerState_s.linkAngles, worldAngles);              // 0086abf7..0086ac1a
            return;
        }
        uint linkAngles = client + GL.playerState_s.linkAngles;
        Span<float> linkQuat = stackalloc float[4];
        GscBuiltinsCommon.AnglesToAxis(ReadVec(linkAngles), axis);                              // 0086ac3a 00429360
        GscBuiltinsCommon.AxisToQuat(axis, linkQuat);                                           // 0086ac4f 004479f0
        FixedLinkQuatMultiply(linkQuat, delta, turned);                                         // 0086ac54..0086ad4c
        T6ServerDObjMath.QuatToAxis(new Quaternion(turned[0], turned[1], turned[2], turned[3]), axis);   // 0086ad55 0053b670
        GscBuiltinsCommon.AxisToAngles(axis, angles);                                           // 0086ad63 005872d0
        WriteVec(linkAngles, angles);
    }

    // The view moves to the target angles by the wrapped difference (to -180..180, floorf(x + 0.5) as the SSE sequence at
    // 0086a6d1..0086a737 computes it), added to ps.delta_angles and ps.viewangles alike (t6zm 0086a6d1..0086a766).
    void ApplyFixedLinkViewDelta(uint client, ReadOnlySpan<float> target)
    {
        uint view = client + GL.playerState_s.viewangles, deltaAngles = client + GL.playerState_s.delta_angles;
        for (uint i = 0; i < 3; ++i)
        {
            float turns = (target[(int)i] - mem.F32(view + i * 4)) * 0.0027777778f;            // 0086a6d1..0086a6f3 (3b360b61)
            float wrapped = (turns - MathF.Floor(turns + 0.5f)) * 360.0f;                       // 0086a6f7..0086a73f
            mem.F32(deltaAngles + i * 4) = mem.F32(deltaAngles + i * 4) + wrapped;              // 0086a747
            mem.F32(view + i * 4) = mem.F32(view + i * 4) + wrapped;                            // 0086a757
        }
    }

    // The quaternion product q * d as SetPlayerFixedLinkViewAngles inlines it (t6zm 0086a9bc..0086aaa3, 0086ac54..0086ad3e).
    static void FixedLinkQuatMultiply(ReadOnlySpan<float> q, ReadOnlySpan<float> d, Span<float> result)
    {
        float x = ((q[0] * d[3] + q[3] * d[0]) + q[2] * d[1]) - q[1] * d[2];
        float y = ((q[1] * d[3] - q[2] * d[0]) + q[3] * d[1]) + q[0] * d[2];
        float z = ((q[2] * d[3] + q[1] * d[0]) - q[0] * d[1]) + q[3] * d[2];
        float w = ((q[3] * d[3] - q[0] * d[0]) - q[1] * d[1]) - q[2] * d[2];
        result[0] = x; result[1] = y; result[2] = z; result[3] = w;
    }

    // ===== t6zm 00549be0: QuatLerp(from, to, fraction, out) =====
    // The shorter way round: a negative (or NaN) dot product lerps toward -to. Componentwise (to - from) * fraction + from;
    // out may be to (each component of to is read before its own write).
    static void QuatLerp(ReadOnlySpan<float> from, ReadOnlySpan<float> to, float fraction, Span<float> result)
    {
        float dot = ((to[1] * from[1] + from[0] * to[0]) + from[2] * to[2]) + from[3] * to[3];  // 00549be8..00549c1e
        float sign = dot >= 0.0f ? 1.0f : -1.0f;                                                // 00549c22 (comiss 0, jb)
        for (int i = 0; i < 4; ++i)
        {
            float target = sign > 0.0f ? to[i] : -to[i];                                        // 00549c8a.. xorps sign
            result[i] = (target - from[i]) * fraction + from[i];
        }
    }

    // ===== t6zm 0086ad80: SetPlayerFixedLinkOrigin(ent, worldAxis, lerpFraction) (server 00633670) =====
    // From the blend's start origin extrapolated 50 ms ahead: a delta link (linkFlags 8) puts the eye at the tag (the tag
    // point raised by the current view height, less the view height); a colliding link slides the cubed hull to the tag
    // via G_StepSlideMove (005fbfa0); else the origin is the tag's. Lerped by the fraction, set as the origin with an
    // interpolated trajectory (trType 1).
    void SetPlayerFixedLinkOrigin(uint ent, ReadOnlySpan<float> worldAxis, float lerpFraction)
    {
        float t = (float)(level_time + 0x32) * 0.001f - mem.F32(ent + FixedLinkStartTime);     // 0086ad86..0086adb6
        float baseX = mem.F32(ent + FixedLinkBlendVelocity) * t + mem.F32(ent + FixedLinkBlendOrigin);           // 0086adcc..0086add0
        float baseY = mem.F32(ent + FixedLinkBlendVelocity + 4) * t + mem.F32(ent + FixedLinkBlendOrigin + 4);
        float baseZ = mem.F32(ent + FixedLinkBlendVelocity + 8) * t + mem.F32(ent + FixedLinkBlendOrigin + 8);
        uint client = mem.U32(ent + GE.client);
        float x, y, z;
        if ((mem.U32(client + GL.playerState_s.linkFlags) & LinkFlagDelta) != 0)               // 0086adc5
        {
            float viewHeight = mem.F32(client + GL.playerState_s.viewHeightCurrent);
            // MatrixTransformVector43((0, 0, viewHeight), worldAxis) (008c54b0)
            float eyeX = ((worldAxis[3] * 0f + 0f * worldAxis[0]) + worldAxis[6] * viewHeight) + worldAxis[9];
            float eyeY = ((worldAxis[1] * 0f + worldAxis[4] * 0f) + worldAxis[7] * viewHeight) + worldAxis[10];
            float eyeZ = ((worldAxis[2] * 0f + worldAxis[5] * 0f) + worldAxis[8] * viewHeight) + worldAxis[11];
            x = (eyeX - baseX) * lerpFraction + baseX;                                          // 0086ae3e..0086ae5c
            y = (eyeY - baseY) * lerpFraction + baseY;                                          // 0086ae68..0086ae84
            z = (eyeZ - viewHeight - baseZ) * lerpFraction + baseZ;                             // 0086ae4a..0086ae8e
        }
        else if (mem.U8(LinkMember(client, GL.gclient_t.link_doCollision)) != 0)               // 0086aeab / server 00633670
        {
            var origin = new Vector3(
                mem.F32(ent + GE.r_currentOrigin),
                mem.F32(ent + GE.r_currentOrigin + 4),
                mem.F32(ent + GE.r_currentOrigin + 8));
            var velocity = new Vector3(
                worldAxis[9] - origin.X,
                worldAxis[10] - origin.Y,
                worldAxis[11] - origin.Z);
            var mins = new Vector3(mem.F32(ent + GE.r_mins), mem.F32(ent + GE.r_mins + 4), mem.F32(ent + GE.r_mins + 8));
            var maxs = new Vector3(mem.F32(ent + GE.r_maxs), mem.F32(ent + GE.r_maxs + 4), mem.F32(ent + GE.r_maxs + 8));
            float xy = maxs.X - mins.X;
            if ((maxs.X - mins.X) - (maxs.Y - mins.Y) < 0.0f)
                xy = maxs.Y - mins.Y;
            if (maxs.Z - mins.Z < xy)
            {
                float halfPad = (xy - (maxs.Z - mins.Z)) * 0.5f;
                mins.Z -= halfPad;
                maxs.Z += halfPad;
            }
            int passEntityNum = mem.I32(ent + GE.s_number);
            uint clipMask = mem.U32(ent + GE.clipmask) & 0xffff7fffu;
            FixedLinkStepSlideMove(ref origin, ref velocity, mins, maxs, passEntityNum, clipMask);
            mem.F32(ent + GE.r_currentOrigin) = origin.X;
            mem.F32(ent + GE.r_currentOrigin + 4) = origin.Y;
            mem.F32(ent + GE.r_currentOrigin + 8) = origin.Z;
            x = (origin.X - baseX) * lerpFraction + baseX;
            y = (origin.Y - baseY) * lerpFraction + baseY;
            z = (origin.Z - baseZ) * lerpFraction + baseZ;
        }
        else
        {
            x = (worldAxis[9] - baseX) * lerpFraction + baseX;                                  // 0086b026..0086b03c
            y = (worldAxis[10] - baseY) * lerpFraction + baseY;
            z = (worldAxis[11] - baseZ) * lerpFraction + baseZ;
        }
        G_SetOrigin(ent, [x, y, z]);                                                            // 0086b07b 005bb170
        mem.U8(ent + GE.s_pos + GL.trajectory_t.trType) = 1;                                    // 0086b083
    }

    // ===== server 00846ed0: PM_ClipVelocity(in, normal, out) =====
    static Vector3 FixedLinkClipVelocity(Vector3 vel, Vector3 normal)
    {
        float backoff = normal.X * vel.X + normal.Y * vel.Y + normal.Z * vel.Z;
        float change = -(backoff - MathF.Abs(backoff) * 0.001f);                                // delta_min = 0.001f
        return new Vector3(
            normal.X * change + vel.X,
            normal.Y * change + vel.Y,
            change * normal.Z + vel.Z);
    }

    // ===== server 005fb610: G_SlideMove (non-GJK, gravity=false, hasGround=false, zerog=false, deltaTime=1.0f) =====
    bool FixedLinkSlideMove(ref Vector3 origin, ref Vector3 velocity, Vector3 mins, Vector3 maxs, int passEntityNum, uint clipMask)
    {
        float timeLeft = 1.0f;
        Vector3 endVelocity = velocity;
        Span<Vector3> planes = stackalloc Vector3[5];
        float speed = MathF.Sqrt(velocity.X * velocity.X + velocity.Y * velocity.Y + velocity.Z * velocity.Z);
        float invSpeed = 1.0f / (0.0f <= -speed ? 1.0f : speed);
        planes[0] = new Vector3(velocity.X * invSpeed, velocity.Y * invSpeed, velocity.Z * invSpeed);
        int numPlanes = 1;
        int bumpCount = 0;
        for (; bumpCount < 4; ++bumpCount)
        {
            Vector3 end = new(
                velocity.X * timeLeft + origin.X,
                velocity.Y * timeLeft + origin.Y,
                velocity.Z * timeLeft + origin.Z);
            T6Trace trace = GTraceWorld.HandlerTrace(origin, mins, maxs, end, passEntityNum, clipMask);
            if (trace.AllSolid)
            {
                velocity.Z = 0.0f;
                return true;
            }
            if (trace.Fraction > 0.0f)
            {
                origin = new Vector3(
                    (end.X - origin.X) * trace.Fraction + origin.X,
                    (end.Y - origin.Y) * trace.Fraction + origin.Y,
                    (end.Z - origin.Z) * trace.Fraction + origin.Z);
            }
            if (trace.Fraction == 1.0f)
                break;
            timeLeft -= trace.Fraction * timeLeft;
            if (numPlanes > 4)
            {
                velocity = Vector3.Zero;
                return true;
            }
            int i = 0;
            for (; i < numPlanes; ++i)
            {
                if (Vector3.Dot(planes[i], trace.Normal) > 0.99f)                               // __real_3f7d70a4
                {
                    velocity = FixedLinkClipVelocity(velocity, trace.Normal);
                    velocity = new Vector3(trace.Normal.X + velocity.X, velocity.Y + trace.Normal.Y, velocity.Z + trace.Normal.Z);
                    break;
                }
            }
            if (i < numPlanes)
                continue;
            planes[numPlanes++] = trace.Normal;
            for (int p = 0; p < numPlanes; ++p)
            {
                if (Vector3.Dot(planes[p], velocity) >= 0.1f)                                   // MINIMUM_Z_NEAR_DEPTHHACK
                    continue;
                Vector3 clipVel = FixedLinkClipVelocity(velocity, planes[p]);
                Vector3 endClipVel = FixedLinkClipVelocity(endVelocity, planes[p]);
                for (int j = 0; j < numPlanes; ++j)
                {
                    if (j == p)
                        continue;
                    if (Vector3.Dot(clipVel, planes[j]) >= 0.1f)
                        continue;
                    clipVel = FixedLinkClipVelocity(clipVel, planes[j]);
                    endClipVel = FixedLinkClipVelocity(endClipVel, planes[j]);
                    if (Vector3.Dot(planes[p], clipVel) >= 0.0f)
                        continue;
                    Vector3 dir = Vector3.Cross(planes[p], planes[j]);
                    float len = MathF.Sqrt(dir.Y * dir.Y + dir.X * dir.X + dir.Z * dir.Z);
                    float inv = 1.0f / (0.0f <= -len ? 1.0f : len);
                    dir = new Vector3(dir.X * inv, dir.Y * inv, dir.Z * inv);
                    float d = velocity.Y * dir.Y + dir.X * velocity.X + velocity.Z * dir.Z;
                    clipVel = new Vector3(dir.X * d, dir.Y * d, dir.Z * d);
                    float d2 = dir.Y * endVelocity.Y + dir.X * endVelocity.X + dir.Z * endVelocity.Z;
                    endClipVel = new Vector3(dir.X * d2, dir.Y * d2, dir.Z * d2);
                    for (int k = 0; k < numPlanes; ++k)
                    {
                        if (k == p || k == j)
                            continue;
                        if (Vector3.Dot(planes[k], clipVel) < 0.1f)
                        {
                            velocity = Vector3.Zero;
                            return true;
                        }
                    }
                }
                velocity = clipVel;
                endVelocity = endClipVel;
                break;
            }
        }
        return bumpCount != 0;
    }

    // ===== server 005fbfa0: G_StepSlideMove (t6zm 0058b350) =====
    void FixedLinkStepSlideMove(ref Vector3 origin, ref Vector3 velocity, Vector3 mins, Vector3 maxs, int passEntityNum, uint clipMask)
    {
        const float StepSize = 18.0f;                                                           // DCONSTcompassObjectiveIconWidth
        const float MinWalkNormal = 0.7f;                                                       // DCONSTr_portalBevels
        Vector3 startOrigin = origin;
        Vector3 startVelocity = velocity;
        if (!FixedLinkSlideMove(ref origin, ref velocity, mins, maxs, passEntityNum, clipMask))
            return;
        Vector3 downEnd = new(startOrigin.X, startOrigin.Y, startOrigin.Z - StepSize);
        T6Trace downTrace = GTraceWorld.HandlerTrace(startOrigin, mins, maxs, downEnd, passEntityNum, clipMask);
        if (startVelocity.Z <= 0.0f || (downTrace.Fraction != 1.0f && downTrace.Normal.Z >= MinWalkNormal))
        {
            Vector3 upEnd = new(startOrigin.X, startOrigin.Y, startOrigin.Z + StepSize);
            T6Trace upTrace = GTraceWorld.HandlerTrace(startOrigin, mins, maxs, upEnd, passEntityNum, clipMask);
            if (!upTrace.StartSolid)
            {
                float steppedZ = (upEnd.Z - startOrigin.Z) * upTrace.Fraction + startOrigin.Z;
                origin = new Vector3(startOrigin.X, startOrigin.Y, steppedZ);
                velocity = startVelocity;
                FixedLinkSlideMove(ref origin, ref velocity, mins, maxs, passEntityNum, clipMask);
                Vector3 stepDownEnd = new(origin.X, origin.Y, (startOrigin.Z - steppedZ) + origin.Z);
                T6Trace stepDownTrace = GTraceWorld.HandlerTrace(origin, mins, maxs, stepDownEnd, passEntityNum, clipMask);
                if (!stepDownTrace.StartSolid)
                {
                    origin = new Vector3(
                        (stepDownEnd.X - origin.X) * stepDownTrace.Fraction + origin.X,
                        (stepDownEnd.Y - origin.Y) * stepDownTrace.Fraction + origin.Y,
                        (stepDownEnd.Z - origin.Z) * stepDownTrace.Fraction + origin.Z);
                }
                if (stepDownTrace.Fraction < 1.0f)
                    velocity = FixedLinkClipVelocity(velocity, stepDownTrace.Normal);
            }
        }
    }
}
