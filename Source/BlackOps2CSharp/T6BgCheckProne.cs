using System.Numerics;

namespace T6.Game;

/// <summary>proneCheckType_t: PCT_CLIENT (0) traces with the client contents mask; any other type adds 0x10000.</summary>
internal enum T6ProneCheckType
{
    Client = 0,
    Server = 1,
}

/// <summary>
/// The arguments of BG_CheckProne (server 0x00842ec0) that vary per caller. The playerState (null in a few retail callers,
/// never here) and the pmove/trace context come separately.
/// </summary>
/// <param name="Origin">The point to stand on (ps.origin, or a trial origin).</param>
/// <param name="Radius">The hull half-width (15).</param>
/// <param name="Height">The prone hull height (30).</param>
/// <param name="Yaw">The body direction; the traces run along yaw - 180.</param>
/// <param name="AlreadyProne">param 9: skip the clearance trace (the player is already prone).</param>
/// <param name="OnGround">param 10: ground contact. With it a blocked body or an unwalkable ground fails; without it the
/// slope checks degrade to "allowed, pitches zero".</param>
/// <param name="GroundWalkable">param 11: the ground under the origin is walkable.</param>
/// <param name="Type">param 13.</param>
/// <param name="BodyLength">param 14: the body trace length (50 crouch-to-prone, 55 turning).</param>
internal readonly record struct T6ProneCheckArgs(Vector3 Origin, float Radius, float Height, float Yaw,
    bool AlreadyProne, bool OnGround, bool GroundWalkable, T6ProneCheckType Type, float BodyLength);

/// <summary>
/// BG_CheckProne (bg_misc, server 0x00842ec0): can a prone player lie here, facing this way, on this ground. It runs a
/// clearance trace, a body trace along the facing, a waist trace and a torso trace to measure the ground under the body,
/// then three zero-size sight lines, and reports the torso and waist pitches the body takes. Transcribed from the retail
/// instruction sequence with its float operation order (the recovered decompile lost the x87 length of the raised body
/// vector, the last-stand scale and the dvar sense of the pitch gate). Every trace is the pmove handler's capsule trace
/// (<see cref="IT6MoveEnvironment.HandlerTrace"/>), never a Ferrite query.
/// </summary>
internal static class T6BgCheckProne
{
    // Constants from the server data image (the value at each address).
    const float PronePad = 6f;                          // con_outputTextPad 0x00ad1920 and -6 (handOfs 0x00ea2954)
    const float WaistDist = 12f;                        // PRONE_WAIST_DIST 0x00ab6ed0
    const float ClearanceLift = 10f;                    // con_outputBarSize 0x00ad1924
    const float RetryRise = 22f;                        // 0x00b86590
    const float WaistReachScale = 2.5f;                 // MYJAVELINOFFSET_RIGHT 0x00ea296c
    const float WaistDepthScale = 0.7f;                 // DCONSTr_portalBevels 0x00ab65c8 (0.699999988)
    const float TurnDrop = 18f;                         // 0x00ad3e5c
    const float SightLift = 5f;                         // originCorrection 0x00ad3ca8
    const float SlopeMax = 70f;                         // playerMaxs.z 0x00ab6c64
    const float SlopeMinDefault = -50f;                 // 0x00b86558
    const float SlopeMinLastStand = -65f;               // 0x00b86588
    const float WaistPitchGate = -20f;                  // 0x00b864a8
    const float TruncatedLimit = -0.75f;                // 0x00b8658c
    const int ContentsBase = 0x810011;
    const int ContentsServerBit = 0x10000;

    /// <summary>
    /// BG_CheckProne. With <paramref name="writeOutputs"/> the torso and waist pitches go to ps.fTorsoPitch / ps.fWaistPitch
    /// (the retail callers pass those addresses or null, never anything else).
    /// </summary>
    internal static bool Check(T6Pmove pm, IT6MoveEnvironment env, in T6ProneCheckArgs a, bool writeOutputs)
    {
        T6PlayerState ps = pm.Ps;
        int clientNum = ps.ClientNum;
        Vector3 org = a.Origin;
        float radius = a.Radius, height = a.Height;
        float bodyLength = a.BodyLength;

        // Dtp_IsSliding gates the dive: a diving, non-sliding player reports zero pitches.
        bool dive = false;
        if ((ps.PmFlags & T6PmFlags.Dive) != 0)
            dive = !env.DtpIsSliding(ps);

        float waistDist = WaistDist;
        bool lastStand = false;
        if (ps.PmType == (int)T6PmType.LastStand)
        {
            float scale;
            if ((pm.SessionModeState & 0x10) != 0)
            {
                scale = pm.Dvars.LastStandDistScale = -0.5f;
                lastStand = true;
            }
            else
                scale = pm.Dvars.LastStandDistScale;
            waistDist = scale * WaistDist;
            bodyLength = scale * bodyLength;
        }

        uint mask = (uint)((a.Type != T6ProneCheckType.Client ? ContentsServerBit : 0) + ContentsBase);
        T6Trace Trace(Vector3 s, Vector3 mn, Vector3 mx, Vector3 e) =>
            env.HandlerTrace(s, mn, mx, e, clientNum, mask);

        if (!a.AlreadyProne)
        {
            T6Trace clearance = Trace(org, new(-radius, -radius, 0f), new(radius, radius, height),
                new(org.X, org.Y, org.Z + ClearanceLift));
            if (clearance.AllSolid)
                return false;
        }
        if (a.OnGround && !a.GroundWalkable)
            return false;

        Vector3 boxMins = new(-PronePad), boxMaxs = new(PronePad);
        float bl6 = bodyLength - PronePad;
        float hz = height - PronePad;

        // The body direction: yaw - 180 on the ground plane (pitch 0: cos 1, sin 0, forward.z = -sin = -0).
        T6Angles.SinCos((a.Yaw - 180f) * T6Angles.DegreesToRadians, out float sy, out float cy);
        T6Angles.SinCos(0f * T6Angles.DegreesToRadians, out float sp, out float cp);
        Vector3 fwd = new(cp * cy, cp * sy, -sp);

        // Trace 1: the body, from the waist-height point along the facing.
        Vector3 start = new(org.X, org.Y, hz + org.Z);
        Vector3 end = new(bl6 * fwd.X + org.X, bl6 * fwd.Y + org.Y, bl6 * fwd.Z + start.Z);
        float f = Trace(start, boxMins, boxMaxs, end).Fraction;
        bool truncated = false;
        float dist;
        float thr = 0f;
        if (!(1f > f))
            dist = bodyLength;
        else
        {
            if (!a.OnGround)
                return false;
            dist = bl6 * f + PronePad;
            truncated = true;
            if (radius + 2f > dist)
                return false;
            thr = hz * WaistDepthScale + waistDist;
            if (thr > dist)
            {
                // Retry with the end raised 22 units; the distance then scales the length of the raised vector.
                end.Z += RetryRise;
                Vector3 raised = new(end.X - start.X, end.Y - start.Y, end.Z - start.Z);
                truncated = false;
                fwd = NormalizeTo(raised, out float len);
                f = Trace(start, boxMins, boxMaxs, end).Fraction;
                if (1f > f)
                {
                    dist = len * f + PronePad;
                    truncated = true;
                    if (thr > dist)
                        return false;
                }
                else
                    dist = bodyLength;
            }
        }
        Vector3 bodyHit = new((end.X - start.X) * f + start.X, (end.Y - start.Y) * f + start.Y,
            (end.Z - start.Z) * f + start.Z);

        // Trace 2: the waist, dropped from the waist distance along the facing.
        Vector3 ws = new(fwd.X * waistDist + org.X, fwd.Y * waistDist + org.Y, (fwd.Z * waistDist + org.Z) + hz);
        float depth = (radius * WaistReachScale + hz) - PronePad;
        start = ws;
        end = new(ws.X, ws.Y, ws.Z - depth);
        T6Trace waist = Trace(start, boxMins, boxMaxs, end);
        float f3 = waist.Fraction;
        if (f3 == 1f)
            return Degraded(ps, a.OnGround, writeOutputs);
        if (!waist.Walkable)
            return false;
        float reach = depth * f3 + PronePad;
        Vector3 wc = new((end.X - start.X) * f3 + start.X, (end.Y - start.Y) * f3 + start.Y,
            ((end.Z - start.Z) * f3 + start.Z) - PronePad);

        Vector3 p;
        if (truncated)
        {
            if (reach * TruncatedLimit > dist - reach)
                return Degraded(ps, a.OnGround, writeOutputs);
            Vector3 v = new(bodyHit.X - wc.X, bodyHit.Y - wc.Y, bodyHit.Z - wc.Z);
            Vector3 turn = new(fwd.X * PronePad + v.X, fwd.Y * PronePad + v.Y, (fwd.Z * PronePad + v.Z) + PronePad);
            turn = T6PmoveMath.Normalize(turn);
            float rem = bl6 - waistDist;
            Vector3 te = new(
                ((bl6 * fwd.X + org.X) + (turn.X * rem + ws.X)) * 0.5f,
                ((bl6 * fwd.Y + org.Y) + (turn.Y * rem + ws.Y)) * 0.5f,
                turn.Z * rem + ws.Z);
            float f4 = Trace(ws, boxMins, boxMaxs, te).Fraction;
            if (1f > f4)
            {
                // Lift 18 above the hit and look again.
                Vector3 s2 = new((te.X - ws.X) * f4 + ws.X, (te.Y - ws.Y) * f4 + ws.Y,
                    ((te.Z - ws.Z) * f4 + ws.Z) + TurnDrop);
                Vector3 e2 = new(te.X, te.Y, te.Z + TurnDrop);
                float f5 = Trace(s2, boxMins, boxMaxs, e2).Fraction;
                if (1f > f5)
                    return Degraded(ps, a.OnGround, writeOutputs);
                p = new((e2.X - s2.X) * f5 + s2.X, (e2.Y - s2.Y) * f5 + s2.Y, (e2.Z - s2.Z) * f5 + s2.Z);
            }
            else
                p = new((te.X - ws.X) * f4 + ws.X, (te.Y - ws.Y) * f4 + ws.Y, (te.Z - ws.Z) * f4 + ws.Z);
        }
        else
            p = bodyHit;

        // Trace 3: the torso, straight down from the contact point.
        float drop = (p.Z - wc.Z) * 2f + radius;
        start = p;
        end = new(p.X, p.Y, p.Z - drop);
        T6Trace torso = Trace(start, boxMins, boxMaxs, end);
        float f6 = torso.Fraction;
        if (f6 == 1f)
            return Degraded(ps, a.OnGround, writeOutputs);
        if (!torso.Walkable)
            return false;
        Vector3 tc = new((end.X - start.X) * f6 + start.X, (end.Y - start.Y) * f6 + start.Y,
            ((end.Z - start.Z) * f6 + start.Z) - PronePad);

        // The pitches of the two body segments and their difference.
        float torsoPitch = T6Angles.WrapSignedTurns(T6Angles.VecToPitch(org - wc) * T6Angles.Inv360);
        float waistPitch = T6Angles.WrapSignedTurns(T6Angles.VecToPitch(wc - tc) * T6Angles.Inv360);
        float delta = T6Angles.AngleSubtractFloat(torsoPitch, waistPitch);
        bool ok = true;
        float limit = lastStand ? SlopeMinLastStand : SlopeMinDefault;
        if (limit > delta || delta > SlopeMax)
            ok = false;

        // Two zero-size sight lines: origin to waist, waist to torso (both 5 above the points).
        Vector3 zeroMins = new(-0f), zeroMaxs = Vector3.Zero;
        float fa = Trace(new(org.X, org.Y, org.Z + SightLift), zeroMins, zeroMaxs,
            new(wc.X, wc.Y, wc.Z + SightLift)).Fraction;
        if (1f > fa)
            ok = false;
        float fb = Trace(new(wc.X, wc.Y, wc.Z + SightLift), zeroMins, zeroMaxs,
            new(tc.X, tc.Y, tc.Z + SightLift)).Fraction;
        if (pm.Dvars.EnableNewProneCheck == 0 && 1f > fb)
        {
            if (0f <= waistPitch || waistPitch <= WaistPitchGate)
                ok = false;
            waistPitch = 0f;
        }

        float torsoOut = torsoPitch, waistOut = waistPitch;
        if (ps.PmType == (int)T6PmType.LastStand)
        {
            torsoOut = -torsoOut;
            waistOut = -waistOut;
        }
        if (writeOutputs)
        {
            ps.FTorsoPitch = dive ? 0f : torsoOut;
            ps.FWaistPitch = dive ? 0f : waistOut;
        }
        if (ok)
            return true;
        return Degraded(ps, a.OnGround, writeOutputs);
    }

    // LAB_00843cc4 / LAB_00843ccd: a slope or sight failure with no ground contact is allowed with flat pitches; with
    // ground contact it fails.
    static bool Degraded(T6PlayerState ps, bool onGround, bool writeOutputs)
    {
        if (onGround)
            return false;
        if (writeOutputs)
        {
            ps.FTorsoPitch = 0f;
            ps.FWaistPitch = 0f;
        }
        return true;
    }

    // Vec3NormalizeTo (server 0x00448030): the normalized vector and the length (the unrounded sqrtf of the float sum).
    static Vector3 NormalizeTo(Vector3 v, out float length)
    {
        length = MathF.Sqrt(v.X * v.X + v.Y * v.Y + v.Z * v.Z);
        float inverse = T6PmoveMath.InverseLength(length);
        return new(v.X * inverse, inverse * v.Y, inverse * v.Z);
    }

    // ---- The retail callers' fixed arguments (radius 15, height 30), in one place. ----

    /// <summary>The prone hull's body-check arguments: radius 15 (0x00abcc88) and height 30 (0x00ea2960).</summary>
    internal static T6ProneCheckArgs Args(Vector3 origin, float yaw, bool alreadyProne, bool onGround, bool groundWalkable,
        float bodyLength) =>
        new(origin, T6PlayerHull.Radius, T6PlayerHull.ProneMaxsZ, yaw, alreadyProne, onGround, groundWalkable,
            T6ProneCheckType.Client, bodyLength);

    /// <summary>The 50-unit body length of a stationary prone body (0x00ab6ae4).</summary>
    internal const float BodyLengthStationary = 50f;
    /// <summary>The 55-unit body length of a turning one (0x00ab7460).</summary>
    internal const float BodyLengthTurning = 55f;

    /// <summary>
    /// PlayerProneAllowed (bg_pmove, server 0x0084b390): the weapon permits prone, and either the player is already prone
    /// or it stands on the ground, out of the water, with room: BG_CheckProne(origin, yaw = viewangles.y, clearance on,
    /// on ground, walkable, length 50) writing ps.fTorsoPitch / fWaistPitch.
    /// </summary>
    internal static bool PlayerProneAllowed(T6Pmove pm, IT6PmoveHooks hooks, IT6MoveEnvironment env)
    {
        T6PlayerState ps = pm.Ps;
        return T6Prone.CanEnterProne(hooks.WeaponDef(ps.WeaponData).BlocksProne, (ps.PmFlags & T6PmFlags.Prone) != 0,
            ps.GroundEntityNum != 0x3ff, ps.Waterlevel,
            () => Check(pm, env, Args(ps.Origin, ps.ViewanglesYaw, false, true, true, BodyLengthStationary), true));
    }

    /// <summary>
    /// BG_CheckProneTurned (server 0x0084dec0): whether the body can turn to <paramref name="newProneYaw"/>. The body
    /// swings through a blend of the stationary (50) and turning (55) lengths by how far the turn is from the view yaw.
    /// </summary>
    internal static bool CheckProneTurned(T6Pmove pm, IT6MoveEnvironment env, float newProneYaw)
    {
        T6PlayerState ps = pm.Ps;
        float diff = T6Angles.AngleSubtractFloat(newProneYaw, ps.ViewanglesYaw);
        // fabsf * (1/240) on the x87 stack, stored to float.
        float turnBlend = (float)((double)MathF.Abs(diff) * (double)BitConverter.Int32BitsToSingle(0x3b888889));
        float straight = 1f - turnBlend;
        float yaw = T6Angles.Wrap360OfTurns((newProneYaw - straight * diff) * T6Angles.Inv360);
        return Check(pm, env, Args(ps.Origin, yaw, true, ps.GroundEntityNum != 0x3ff, true,
            straight * BodyLengthStationary + turnBlend * BodyLengthTurning), true);
    }
}
