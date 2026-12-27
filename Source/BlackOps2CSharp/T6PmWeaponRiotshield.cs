using System.Numerics;
using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// BG_CanPlaceRiotshield_Box, the riotshield placement test, transcribed from the retail client (t6mp 0063a700; the server
// copy is 0087e7a0, a different instruction schedule of the same source). The client is the arithmetic authority: float
// operations are SSE single (the C# float operators), the angle normalisation and the final limit tests are the x87 chains
// of 004def60 / 0063ab80..0063abff (53-bit doubles, rounded to float where the client stores). Differential check:
// Tests/WeaponOracle/riot_oracle.py (unicorn over t6mp.exe) against `BlackOps2CSharpTests weapons <install> --riot-oracle`.
// ============================================================================

internal sealed partial class T6PmWeapon
{
    const uint RiotshieldTraceMask = 0x2818091;

    // t6mp 004ac3d0: Trace_GetEntityHitId: a dynent / glass hit is 0x3fe, an entity hit its number, nothing 0x3ff.
    static int TraceEntityHitId(T6Trace trace) => trace.HitType switch
    {
        T6TraceHitType.DynentModel or T6TraceHitType.DynentBrush or T6TraceHitType.Glass => 0x3fe,
        T6TraceHitType.Entity => trace.HitId & 0xffff,
        _ => 0x3ff,
    };

    // t6mp 004def60: AngleNormalize180 on the x87: ((float)(x * (1/360)) - floor(x * (1/360) + 0.5)) * 360, the product kept at 53
    // bits for the floor but rounded to float (fst) for the subtraction.
    static double AngleNormalize180X87(float angle)
    {
        double scaled = (double)angle * (double)0.0027777778450399637f;
        float scaledFloat = (float)scaled;
        double floored = Math.Floor(scaled + 0.5);
        return ((double)scaledFloat - floored) * 360.0;
    }

    /// <summary>
    /// BG_CanPlaceRiotshield_Box(ps, &amp;origin, &amp;angles, handler) (t6mp 0063a700): a vertical trace down from in front of the
    /// player's eye, then a 100-unit box trace; the shield may be deployed there when the box is free, the ground is a world or
    /// dynent surface, level enough (the riotshield_deploy_* limits) and not too far from the player's feet. The origin and angles
    /// are written as far as the test got, like the retail out-parameters.
    /// </summary>
    bool CanPlaceRiotshieldBox(T6Pmove pm, out Vector3 outOrigin, out Vector3 outAngles)
    {
        var ps = pm.Ps;
        outOrigin = default;
        outAngles = default;

        var eye = new Vector3(ps.Origin.X, ps.Origin.Y, ps.ViewHeightCurrent + ps.Origin.Z);
        if ((ps.EFlags & 0x4000) == 0)
            T6View.AddLeanToPosition(ref eye, ps.ViewanglesYaw, ps.Leanf, 16.0f, 20.0f);
        float height = (float)host.PlayerStandingViewHeight - ps.ViewHeightCurrent + eye.Z;

        outAngles = new Vector3(0.0f, ps.ViewanglesYaw, 0.0f);
        T6View.AngleVectors(new Vector3(20.0f, ps.ViewanglesYaw, 0.0f), out Vector3 forward, out _, out _);

        float x = forward.X * 20.0f + eye.X;
        float y = forward.Y * 20.0f + eye.Y;
        float startZ = forward.Z * 20.0f + height;
        float endZ = startZ - (height - ps.Origin.Z);
        var start = new Vector3(x, y, startZ);
        var end = new Vector3(x, y, endZ);

        T6Trace line = host.HandlerTrace(start, Vector3.Zero, Vector3.Zero, end, ps.ClientNum, RiotshieldTraceMask);
        outOrigin = new Vector3((end.X - start.X) * line.Fraction + start.X, (end.Y - start.Y) * line.Fraction + start.Y,
            (end.Z - start.Z) * line.Fraction + start.Z);
        if (!(1.0f > line.Fraction))
            return false;

        var mins = new Vector3(-50.0f);
        var maxs = new Vector3(50.0f);
        T6Trace box = host.HandlerTrace(start, mins, maxs, end, ps.ClientNum, RiotshieldTraceMask);
        float fraction = box.Fraction;
        outOrigin = new Vector3((end.X - start.X) * fraction + start.X, (end.Y - start.Y) * fraction + start.Y,
            (end.Z - start.Z) * fraction + start.Z);
        if (box.AllSolid || box.StartSolid || 0.0001f > fraction || 0.7 > (double)box.Normal.Z)
            return false;
        outOrigin.Z -= maxs.Z;
        if (TraceEntityHitId(box) != 0x3fe)
            return false;

        // The axis: [0] = [1] x n, [1] = n x forward, [2] = n (t6mp 0063aa82..0063ab6a).
        Vector3 n = box.Normal;
        float a1x = n.Y * forward.Z - n.Z * forward.Y;
        float a1y = n.Z * forward.X - n.X * forward.Z;
        float a1z = n.X * forward.Y - n.Y * forward.X;
        float a0x = a1y * n.Z - a1z * n.Y;
        float a0y = a1z * n.X - a1x * n.Z;
        float a0z = a1x * n.Y - a1y * n.X;
        Span<float> axis = [a0x, a0y, a0z, a1x, a1y, a1z, n.X, n.Y, n.Z];
        Span<float> angles = stackalloc float[3];
        GscBuiltinsCommon.AxisToAngles(axis, angles);
        float pitch = (float)AngleNormalize180X87(angles[0]);
        float roll = (float)AngleNormalize180X87(angles[2]);
        outAngles = new Vector3(pitch, angles[1], roll);

        // The limits: fail when the magnitude is above the dvar (x87 compares: an unordered value passes).
        if (MathF.Abs(pitch) > dvars.RiotshieldDeployPitchMax)
            return false;
        if (MathF.Abs(roll) > dvars.RiotshieldDeployRollMax)
            return false;
        float zdiff = (float)Math.Abs((double)ps.Origin.Z - (double)outOrigin.Z);
        return !(zdiff > dvars.RiotshieldDeployZdiffMax);
    }
}
