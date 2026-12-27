using static T6.Content.Gsc.GscVm;

namespace T6.Content.Gsc;

// ============================================================================
// Lane E: the axis / quaternion builtins of common_functions (combineangles, rotatepoint) and the q_math routines they
// call, transcribed from t6mp. Every product and sum is an SSE single-precision step in the retail order (a C# float
// operation each); the only x87 steps are the fsincos of AnglesToAxis / AxisToAngles (on the float argument, both
// results stored as float: Math.Sin / Math.Cos of the same value, see X87SinCos) and the CRT atan2 of vectoangles /
// 0051e030 (on doubles, rounded to float: Math.Atan2). Constants: DEG2RAD 0.0174532924f (00c2a258), 1.0 (00c6bca8),
// 2.0 (00d30a00), 90 (00c210e0), -90 (00be63c4), 180 (00bf0820), -180 (00c37e20), 1/pi 0.318309873f (00bf75e4), the
// sign mask (00c15110). Axes are float[9]: forward (0..2), left (3..5), up (6..8), the retail vec3_t[3] layout.
// ============================================================================

internal static partial class GscBuiltinsCommon
{
    const float NEG_180 = -180.0f;          // 00c37e20
    const float ONE_OVER_PI = 0.318309873f; // 00bf75e4

    static void RegisterAngle()
    {
        GscNatives.Register(0x00840b10, GScr_CombineAngles);
        GscNatives.Register(0x00840d40, GScr_RotatePoint);
    }

    /// <summary>fsincos of a float argument, both results stored as float. |x| &gt;= 2^63: out of fsincos's range
    /// nothing is pushed, so the first fstp (the cos slot in every caller here) stores the operand and the second pops
    /// the empty register below it (stack underflow, masked) — the real indefinite NaN — into the sin slot.</summary>
    internal static void X87SinCos(float x, out float sin, out float cos)
    {
        if (Math.Abs(x) >= X87_TRIG_LIMIT)
        {
            cos = x;
            sin = BitConverter.UInt32BitsToSingle(0xffc00000u);
            return;
        }
        sin = (float)Math.Sin(x);
        cos = (float)Math.Cos(x);
    }

    // ===== t6mp 004d01f0: AnglesToAxis(angles, axis) =====
    // yaw, pitch, roll each * DEG2RAD (mulss) and fsincos'd in that order; axis[0] = (cp*cy, cp*sy, -sp);
    // axis[1] = ((sr*sp)*cy - cr*sy, (sr*sp)*sy + cr*cy, sr*cp); axis[2] = ((cr*sp)*cy + sr*sy, (cr*sp)*sy - sr*cy, cr*cp).
    internal static void AnglesToAxis(ReadOnlySpan<float> angles, Span<float> axis)
    {
        X87SinCos(angles[1] * DEG2RAD, out float sy, out float cy);
        X87SinCos(angles[0] * DEG2RAD, out float sp, out float cp);
        axis[1] = cp * sy;
        axis[0] = cp * cy;
        axis[2] = -sp;
        X87SinCos(angles[2] * DEG2RAD, out float sr, out float cr);
        float srsp = sr * sp;
        axis[3] = srsp * cy - cr * sy;
        axis[4] = srsp * sy + cr * cy;
        axis[5] = sr * cp;
        float crsp = cr * sp;
        axis[6] = crsp * cy + sr * sy;
        axis[7] = crsp * sy - sr * cy;
        axis[8] = cr * cp;
    }

    // ===== t6mp 005b11f0: MatrixMultiply(in1, in2, out) =====
    // out[i][j] = (in1[i][0]*in2[0][j] + in1[i][1]*in2[1][j]) + in1[i][2]*in2[2][j].
    static void MatrixMultiply(ReadOnlySpan<float> in1, ReadOnlySpan<float> in2, Span<float> result)
    {
        for (int i = 0; i < 3; i++)
            for (int j = 0; j < 3; j++)
                result[i * 3 + j] = in1[i * 3] * in2[j] + in1[i * 3 + 1] * in2[3 + j] + in1[i * 3 + 2] * in2[6 + j];
    }

    // ===== t6mp 0051e030: the pitch of a vector (vectoangles' pitch, unwrapped) =====
    // y == 0 and x == 0 (ucomiss, NaN fails): -z >= 0 (comiss: NaN takes -90) ? 90 : -90. Else
    // (float)atan2(z, sqrtss(x*x + y*y)) * -180 * (1 / pi).
    static float VecToPitch(ReadOnlySpan<float> vec)
    {
        if (vec[1] == 0.0f && vec[0] == 0.0f)
            return -vec[2] >= 0.0f ? 90.0f : -90.0f;
        float forward = MathF.Sqrt(vec[0] * vec[0] + vec[1] * vec[1]);
        float pitch = (float)Math.Atan2(vec[2], forward);
        pitch = pitch * NEG_180;
        return pitch * ONE_OVER_PI;
    }

    // ===== t6mp 005f4590: AxisToAngles(axis, angles) =====
    // vectoangles(axis[0]) gives pitch and yaw; axis[1] is rotated by -yaw about z, then by -pitch about y (each
    // fsincos of -angle * DEG2RAD), and the roll is 0051e030 of (a5*s2 + tx*c2, ty, a5*c2 - tx*s2): ty < 0 (comiss:
    // NaN goes to the else) ? (r < 0 ? 180 + r : -180 + r) : -r.
    internal static void AxisToAngles(ReadOnlySpan<float> axis, Span<float> angles)
    {
        GscVmMath.vectoangles(axis[..3], angles);
        float a3 = axis[3], a4 = axis[4], a5 = axis[5];
        X87SinCos(-angles[1] * DEG2RAD, out float s1, out float c1);
        float ty = a3 * s1 + a4 * c1;
        float tx = a3 * c1 - a4 * s1;
        X87SinCos(-angles[0] * DEG2RAD, out float s2, out float c2);
        Span<float> rotated = [a5 * s2 + tx * c2, ty, a5 * c2 - tx * s2];
        float roll = VecToPitch(rotated);
        if (0.0f > ty)
            angles[2] = 0.0f > roll ? 180.0f + roll : NEG_180 + roll;
        else
            angles[2] = -roll;
    }

    // ===== t6mp 005de290: AxisToQuat(axis, quat) =====
    // Four candidate quaternions (unnormalized); the first whose squared length (summed in the order below) is >= 1
    // (comiss: NaN falls through) wins, the fourth unconditionally; the result is the candidate * (1 / sqrtss(len2)).
    internal static void AxisToQuat(ReadOnlySpan<float> m, Span<float> quat)
    {
        float a00 = m[0], a01 = m[1], a02 = m[2], a10 = m[3], a11 = m[4], a12 = m[5], a20 = m[6], a21 = m[7], a22 = m[8];
        Span<float> candidate = stackalloc float[4];

        float d12 = a12 - a21, d20 = a20 - a02, d01 = a01 - a10;
        float d20Sq = d20 * d20, d12Sq = d12 * d12, d01Sq = d01 * d01;
        float w = a00 + a11 + a22 + 1.0f;
        float len2 = d12Sq + d20Sq + d01Sq + w * w;
        if (len2 >= 1.0f)
        {
            candidate[0] = d12; candidate[1] = d20; candidate[2] = d01; candidate[3] = w;
        }
        else
        {
            float s02 = a02 + a20, s21 = a21 + a12;
            float z = a22 - a11 - a00 + 1.0f;
            float s21Sq = s21 * s21, s02Sq = s02 * s02;
            len2 = z * z + (s02Sq + s21Sq) + d01Sq;
            if (len2 >= 1.0f)
            {
                candidate[0] = s02; candidate[1] = s21; candidate[2] = z; candidate[3] = d01;
            }
            else
            {
                float s10 = a10 + a01;
                float x = a00 - a11 - a22 + 1.0f;
                float s10Sq = s10 * s10;
                len2 = x * x + s10Sq + s02Sq + d12Sq;
                if (len2 >= 1.0f)
                {
                    candidate[0] = x; candidate[1] = s10; candidate[2] = s02; candidate[3] = d12;
                }
                else
                {
                    float y = a11 - a00 - a22 + 1.0f;
                    len2 = y * y + s10Sq + s21Sq + d20Sq;
                    candidate[0] = s10; candidate[1] = y; candidate[2] = s21; candidate[3] = d20;
                }
            }
        }
        float scale = 1.0f / MathF.Sqrt(len2);
        for (int i = 0; i < 4; i++)
            quat[i] = candidate[i] * scale;
    }

    // ===== t6mp 00560430: AnglesToQuat(angles, quat) = AnglesToAxis into a local axis, then AxisToQuat =====
    static void AnglesToQuat(ReadOnlySpan<float> angles, Span<float> quat)
    {
        Span<float> axis = stackalloc float[9];
        AnglesToAxis(angles, axis);
        AxisToQuat(axis, quat);
    }

    // ===== t6mp 00840b10: GScr_CombineAngles =====
    // AnglesToAxis of both, MatrixMultiply(axis2, axis1), AxisToAngles of the product.
    static void GScr_CombineAngles(GscInstance inst)
    {
        float[] angles1 = GetVector(inst, 0);
        float[] angles2 = GetVector(inst, 1);
        Span<float> axis1 = stackalloc float[9];
        Span<float> axis2 = stackalloc float[9];
        Span<float> axis = stackalloc float[9];
        AnglesToAxis(angles1, axis1);
        AnglesToAxis(angles2, axis2);
        MatrixMultiply(axis2, axis1, axis);
        float[] result = new float[3];
        AxisToAngles(axis, result);
        Scr_AddVector(inst, result);
    }

    // ===== t6mp 00840d40: GScr_RotatePoint =====
    // q = AnglesToQuat(angles); the point rotated by the quaternion as p + 2 * (...) with the products and negated
    // squares formed first (A = q0*q3, B = q1*q3, C = q2*q3, D = -(q0*q0), E = q2*q0, F = q1*q0, G = q2*q1,
    // H = -(q2*q2), I = -(q1*q1)) and each component summed in the retail order.
    static void GScr_RotatePoint(GscInstance inst)
    {
        float[] p = GetVector(inst, 0);
        float[] angles = GetVector(inst, 1);
        Span<float> q = stackalloc float[4];
        AnglesToQuat(angles, q);
        float q0 = q[0], q1 = q[1], q2 = q[2], q3 = q[3];
        float a = q0 * q3;
        float b = q1 * q3;
        float c = q2 * q3;
        float d = -(q0 * q0);
        float e = q2 * q0;
        float f = q1 * q0;
        float g = q2 * q1;
        float h = -(q2 * q2);
        float i = -(q1 * q1);
        float p0 = p[0], p1 = p[1], p2 = p[2];
        float x = (((h + i) * p0 + (f - c) * p1) + (e + b) * p2) * 2.0f + p0;
        float y = (((h + d) * p1 + (f + c) * p0) + (g - a) * p2) * 2.0f + p1;
        float z = (((g + a) * p1 + (e - b) * p0) + (i + d) * p2) * 2.0f + p2;
        Scr_AddVector(inst, [x, y, z]);
    }
}
