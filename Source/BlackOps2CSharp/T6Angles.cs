using System.Numerics;

namespace T6.Game;

/// <summary>
/// The com_math angle primitives the view and stance code is built from, each transcribed from the retail server
/// (CoDMPServer_s_PC.exe) instruction sequence. Every routine rounds where the retail one does: SSE single precision
/// for the float arithmetic, the x87 stack (53-bit precision control) for sqrtf / floorf / atan2f / fsincos results,
/// which are stored to float only where the retail code stores them.
/// </summary>
internal static class T6Angles
{
    /// <summary>__real@3b360b61: 1 / 360.</summary>
    internal const float Inv360 = T6PmoveShared.Inv360;
    /// <summary>__real@3bb40000: 360 / 65536, SHORT2ANGLE (usercmd angles and delta_angles).</summary>
    internal const float ShortToAngle = 0.0054931640625f;
    /// <summary>__real@3c8efa35: pi / 180.</summary>
    internal const float DegreesToRadians = 0.017453292f;

    /// <summary>__real@43360b61: 65536 / 360 (182.04445), the usercmd angle encoding scale.</summary>
    internal static readonly float AngleToUserCmdScale = BitConverter.Int32BitsToSingle(0x43360b61);

    /// <summary>
    /// The usercmd angle CL_FinishMove (server 0x004d7b80) writes: cvttss2si(angle * 0x43360b61) &amp; 0xffff. The retail
    /// usercmd keeps it in an int (the unsigned 16-bit value), so a negative angle wraps to 65536 + the value.
    /// </summary>
    internal static int AngleToUserCmd(float angle) => T6PmoveMath.Cvttss2si(angle * AngleToUserCmdScale) & 0xffff;

    /// <summary>
    /// The shared "(t - floorf(t + 0.5)) * 360" wrap into [-180, 180) that PM_UpdateViewAngles_Clamp, the prone clamps
    /// and BG_CheckProne apply to an angle already multiplied by <see cref="Inv360"/>. The difference of a float and
    /// its floor is exact, and the product with 360 (six significant bits) is exact in the 53-bit x87 stack, so a
    /// single float rounding gives the same result as the retail <c>fsubr; fmul; fstp dword</c>.
    /// </summary>
    internal static float WrapSignedTurns(float turns) => (float)SignedWrapDegrees(turns);

    /// <summary>
    /// The x87 value of <c>(turns - floorf(turns + 0.5f)) * 360</c> before any store: <c>turns</c> is a stored float, the
    /// floor an exact integer, and the 53-bit stack keeps the difference exact (a float subtraction would lose a bit for a
    /// negative <c>turns</c>), so the single rounding happens where the retail code stores (or never, when it compares).
    /// </summary>
    /// <summary>
    /// t6mp's inlined floorf (e.g. 0x0062c920): the 2^23 rounding trick, which differs from <see cref="MathF.Floor"/> only in
    /// the sign of a zero result (floor(-0) = +0 here), visible through <c>(x - floor) * 360</c>.
    /// </summary>
    internal static float SseFloor(float x)
    {
        uint bits = BitConverter.SingleToUInt32Bits(x);
        uint signBits = bits & 0x80000000u;
        float sign = BitConverter.UInt32BitsToSingle(signBits);
        float abs = BitConverter.UInt32BitsToSingle(bits ^ signBits);
        float two23 = abs < 8388608f ? BitConverter.UInt32BitsToSingle(0x4b000000u | signBits) : sign;
        float r = x + two23 - two23;
        return (r - x) > sign || float.IsNaN(r - x) ? r - 1f : r;
    }

    internal static double SignedWrapDegrees(float turns) => T6Arithmetic.IsClient
        ? (turns - SseFloor(turns + 0.5f)) * 360f   // t6mp: SSE floor trick and float subss / mulss
        : ((double)turns - (double)MathF.Floor(turns + 0.5f)) * 360.0;

    /// <summary>The x87 value of <c>(turns - floorf(turns)) * 360</c> (see <see cref="SignedWrapDegrees"/>).</summary>
    internal static double UnsignedWrapDegrees(float turns) => T6Arithmetic.IsClient
        ? (turns - SseFloor(turns)) * 360f
        : ((double)turns - (double)MathF.Floor(turns)) * 360.0;

    /// <summary>
    /// The unsigned form without the +0.5 (floorf(t) only), used by the retail wrap into [0, 360): the caller
    /// then subtracts 360 and keeps the result when it is not negative (AngleNormalize360).
    /// </summary>
    internal static float WrapUnsignedTurns(float turns) => (float)UnsignedWrapDegrees(turns);

    /// <summary>AngleNormalize360 (server 0x006f74c0).</summary>
    internal static float Normalize360(float angle)
    {
        float value = WrapUnsignedTurns(angle * Inv360);
        float wrapped = value - 360f;
        return wrapped >= 0f ? wrapped : value;
    }

    /// <summary>
    /// The inline "(angle * inv360) floor wrap, then subtract 360 and keep it when not negative" pair BG_CheckProneTurned
    /// and PM_UpdateViewAngles_Prone repeat after adding an angle step (retail 0x0084df41..0x0084df87).
    /// </summary>
    internal static float Wrap360OfTurns(float turns)
    {
        float value = WrapUnsignedTurns(turns);
        float wrapped = value - 360f;
        return wrapped >= 0f ? wrapped : value;
    }

    /// <summary>
    /// AngleSubtract (server 0x006f7510): the signed difference a1 - a2 wrapped to [-180, 180). The result stays on the
    /// x87 stack in retail, so callers that store it (fstp dword) round it to float and callers that compare it keep
    /// the 53-bit value; this returns the 53-bit value.
    /// </summary>
    internal static double AngleSubtract(float a1, float a2)
    {
        if (!T6Arithmetic.IsClient)
            return T6PmoveShared.AngleSubtractX87(a1, a2);
        // t6mp 0x006801b0: the whole chain on the x87 stack. (a1 - a2) * (1/360) is kept unrounded for the floor argument,
        // the float copy (fst dword) is what the difference is taken from.
        double p = ((double)a1 - (double)a2) * (double)Inv360;
        float x = (float)p;
        double floor = Math.Floor(p + 0.5);
        return ((double)x - floor) * 360.0;
    }

    /// <summary>AngleSubtract stored to a float (fstp dword), as the callers that keep it in a local do.</summary>
    internal static float AngleSubtractFloat(float a1, float a2) => (float)AngleSubtract(a1, a2);

    /// <summary>
    /// vectopitch (server 0x006f5e00). A vertical vector gives 270 (up) or 90 (down or zero); otherwise
    /// atan2f(z, sqrtf(x*x + y*y)) * -180 * (1/pi) on the x87 stack, tested for the 360 wrap on the unrounded product
    /// and stored to float. <see cref="Math.Atan2(double, double)"/> stands in for the CRT's fpatan.
    /// </summary>
    internal static float VecToPitch(Vector3 v)
    {
        if (v.Y == 0f && v.X == 0f)
        {
            float negZ = -v.Z;
            return negZ < 0f || float.IsNaN(negZ) ? 270f : 90f;
        }
        float horizontal = MathF.Sqrt(v.X * v.X + v.Y * v.Y);
        if (T6Arithmetic.IsClient)
        {
            // t6mp 0x005cd2a0: sqrtss, the CRT double atan2 rounded to float, then SSE mulss by -180 and 1/pi.
            float pitch = (float)T6Sse2Atan2.Atan2((double)v.Z, (double)horizontal);
            pitch = pitch * -180f;
            pitch = pitch * T6PmoveShared.InvPi;
            return (pitch >= 0f ? 0f : 360f) + pitch;
        }
        double product = Math.Atan2(v.Z, horizontal) * -180.0 * (double)T6PmoveShared.InvPi;
        float stored = (float)product;
        return !(product >= 0.0) ? 360f + stored : 0f + stored;
    }

    /// <summary>
    /// vectoangles (server 0x006f5eb0): (pitch, yaw, 0) of a direction. A vertical vector has yaw 0 and the
    /// <see cref="VecToPitch"/> up / down pitch; otherwise the yaw is atan2f(y, x) in degrees wrapped to [0, 360).
    /// </summary>
    internal static Vector3 VecToAngles(Vector3 v)
    {
        if (v.Y == 0f && v.X == 0f)
            return new(VecToPitch(v), 0f, 0f);
        return new(VecToPitch(v), T6PmoveShared.VecToYaw(v.Y, v.X), 0f);
    }

    /// <summary>
    /// sincosf as retail inlines it: fsincos of the float angle on the x87 stack, both results stored to float.
    /// </summary>
    internal static void SinCos(float angle, out float sin, out float cos)
    {
        sin = (float)Math.Sin((double)angle);
        cos = (float)Math.Cos((double)angle);
    }

    /// <summary>
    /// PitchForYawOnNormal (server 0x006f7f10): the pitch of the plane with the given normal along a yaw.
    /// A zero normal.z gives 270. atanf is the CRT's ___libm_sse2_atanf, evaluated here through the double atan.
    /// </summary>
    internal static float PitchForYawOnNormal(float yaw, Vector3 normal)
    {
        if (T6Arithmetic.IsClient)
        {
            // t6mp 0x004cdb10: the products, the sum, the division, fpatan(q, 1) and both scalings stay on the x87 stack.
            SinCos(yaw * DegreesToRadians, out float s, out float c);
            if (normal.Z == 0f || float.IsNaN(normal.Z))
                return 270f;
            double q = ((double)normal.Y * s + (double)normal.X * c) / (double)normal.Z;
            return (float)(Math.Atan2(q, 1.0) * 180.0 * (double)T6PmoveShared.InvPi);
        }
        SinCos(yaw * DegreesToRadians, out float sin, out float cos);
        if (normal.Z == 0f)
            return 270f;
        float along = normal.Y * sin + normal.X * cos;
        float atan = (float)Math.Atan((double)(along / normal.Z));
        return atan * 180f * T6PmoveShared.InvPi;
    }

    /// <summary>
    /// AddLeanToPosition (server 0x00708050): moves a position along the right vector of the view yaw rolled by the lean,
    /// 20 units for a full lean. f = (2 - |lean|) * lean (x87 product stored to float), roll = f * 16 degrees, offset =
    /// f * 20; the right vector is AngleVectors(0, yaw, roll) assembled from fsincos results stored as floats.
    /// </summary>
    internal static void AddLeanToPosition(ref Vector3 position, float yaw, float leanFrac)
    {
        if (T6Arithmetic.IsClient)
        {
            T6View.AddLeanToPosition(ref position, yaw, leanFrac, 16f, 20f);   // t6mp 0x0062d670
            return;
        }
        if (leanFrac == 0f)
            return;
        float f = (float)((2.0 - (double)MathF.Abs(leanFrac)) * (double)leanFrac);
        SinCos(yaw * DegreesToRadians, out float sy, out float cy);
        SinCos(0f, out float sp, out float cp);
        SinCos(f * 16f * DegreesToRadians, out float sr, out float cr);
        float dist = f * 20f;
        float srsp = sr * sp;
        float x = (cr * sy - srsp * cy) * dist + position.X;
        float y = (cr * -1f * cy - srsp * sy) * dist + position.Y;
        float z = sr * -1f * cp * dist + position.Z;
        position = new(x, y, z);
    }
}
