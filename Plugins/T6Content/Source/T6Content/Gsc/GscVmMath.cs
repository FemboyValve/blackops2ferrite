namespace T6.Content.Gsc;

// ============================================================================
// The q_math routines the VM's angle opcodes call (OP_AnglesToUp / Right / Forward, OP_VectorToAngles) and the inline
// arithmetic of OP_AngleClamp180. Single-precision SSE steps are C# float operations in the retail order. Two steps
// run outside SSE in retail and are the known precision risk: AngleVectors' fsincos (x87, on the float argument,
// stored as float) is Math.Sin / Math.Cos of the same value rounded to float, and vectoangles' CRT atan2 (00a749c8,
// on doubles, the result rounded to float) is Math.Atan2; both differ from retail only when the two double results
// straddle a float rounding boundary.
// ============================================================================

internal static class GscVmMath
{
    /// <summary>DEG2RAD as the float t6mp multiplies by (0.017453292f, 00c2a258).</summary>
    const float DEG2RAD = 0.017453292f;
    /// <summary>1 / pi as a float (0.31830987f, 00bf75e4).</summary>
    const float INV_PI = 0.31830987f;

    static (float sin, float cos) SinCos(float radians) => ((float)Math.Sin(radians), (float)Math.Cos(radians));

    // ===== t6mp 0056bdc0: AngleVectors (server 006f9470) =====
    // (angles, forward, right, up), each output optional (an empty span). yaw, pitch and roll are the angles scaled by
    // DEG2RAD (mulss), fsincos'd; the products in retail order (right and up negate through * -1.0f).
    public static void AngleVectors(ReadOnlySpan<float> angles, Span<float> forward, Span<float> right, Span<float> up)
    {
        (float sy, float cy) = SinCos(angles[1] * DEG2RAD);
        (float sp, float cp) = SinCos(angles[0] * DEG2RAD);
        if (!forward.IsEmpty)
        {
            forward[0] = cp * cy;
            forward[1] = cp * sy;
            forward[2] = -sp;
        }
        if (right.IsEmpty && up.IsEmpty)
            return;
        (float sr, float cr) = SinCos(angles[2] * DEG2RAD);
        if (!right.IsEmpty)
        {
            float srsp = sr * sp;
            right[0] = cr * sy - srsp * cy;
            right[1] = cr * -1.0f * cy - srsp * sy;
            right[2] = sr * -1.0f * cp;
        }
        if (!up.IsEmpty)
        {
            float crsp = cr * sp;
            up[0] = crsp * cy + sr * sy;
            up[1] = crsp * sy - sr * cy;
            up[2] = cr * cp;
        }
    }

    // ===== t6mp 005cd2a0: vectoangles (server 006f5eb0) =====
    // x and y both exactly 0 (ordered compares): yaw 0, pitch 270 when z > 0 (or NaN), else 90. Else yaw =
    // atan2(y, x) * 180 * (1 / pi), + 360 unless >= 0; forward = sqrtss(x*x + y*y); pitch = atan2(z, forward) *
    // -180 * (1 / pi), + 360 unless >= 0. Roll 0.
    public static void vectoangles(ReadOnlySpan<float> vec, Span<float> angles)
    {
        if (vec[1] == 0.0f && vec[0] == 0.0f)
        {
            angles[0] = -vec[2] < 0.0f || float.IsNaN(vec[2]) ? 270.0f : 90.0f;
            angles[1] = 0.0f;
            angles[2] = 0.0f;
            return;
        }
        float yaw = (float)Math.Atan2(vec[1], vec[0]);
        yaw = yaw * 180.0f;
        yaw = yaw * INV_PI;
        yaw = (yaw >= 0.0f ? 0.0f : 360.0f) + yaw;
        float forward = MathF.Sqrt(vec[0] * vec[0] + vec[1] * vec[1]);
        float pitch = (float)Math.Atan2(vec[2], forward);
        pitch = pitch * -180.0f;
        pitch = pitch * INV_PI;
        pitch = (pitch >= 0.0f ? 0.0f : 360.0f) + pitch;
        angles[0] = pitch;
        angles[1] = yaw;
        angles[2] = 0.0f;
    }

    // ===== t6mp 008f832d: OP_AngleClamp180's arithmetic (inline in VM_Execute; server AngleNormalize180 inlined) =====
    // x = angle * (1 / 360.0f) (3b360b61); floor(x) by the SSE 2^23 trick (x + ±2^23 - ±2^23 for |x| < 2^23, minus 1
    // when that rounded up); (x - floor(x)) * 360. Returns that value, before the -360 the opcode applies above 180
    // (the VM keeps the pre-subtraction value in its angle local).
    public static float AngleClamp180Scaled(float angle)
    {
        float x = angle * BitConverter.UInt32BitsToSingle(0x3b360b61);
        uint signBits = BitConverter.SingleToUInt32Bits(x) & 0x80000000u;
        float sign = BitConverter.UInt32BitsToSingle(signBits);
        float abs = BitConverter.UInt32BitsToSingle(BitConverter.SingleToUInt32Bits(x) ^ signBits);
        float two23 = abs < 8388608.0f ? BitConverter.UInt32BitsToSingle(0x4b000000u | signBits) : sign;
        float r = x + two23 - two23;
        if (!(r - x <= sign))
            r -= 1.0f;
        return (x - r) * 360.0f;
    }
}
