using static T6.Content.Gsc.GscVm;

namespace T6.Content.Gsc;

// ============================================================================
// Lane E: the vector and angle builtins of common_functions, transcribed from t6mp. Scr_GetVector reads into a float[3];
// the arithmetic is SSE single precision in the retail order (each step a C# float operation), except vectorlerp, which
// runs on the x87 stack (extended precision: computed in double, stored as float) — see the note there.
// Constants (t6mp .rdata): 1/360 0.00277777785f (00c673e8), 360 (00c364cc), 180 (00bf0820), 0.5 (00bd2234), 1.0
// (00c6bca8), the sign mask (00c2efc8 / 00c15110), 2^23 (00bcc858).
// ============================================================================

internal static partial class GscBuiltinsCommon
{
    const float INV_360 = 0.00277777785f;   // 0x3b360b61

    static void RegisterVector()
    {
        GscNatives.Register(0x0083e350, GScr_LerpVector);
        GscNatives.Register(0x0083e580, GScr_VectorFromLineToPoint);
        GscNatives.Register(0x0083e6d0, GScr_PointOnSegmentNearestToPoint);
        GscNatives.Register(0x008405e0, GScr_Distance);
        GscNatives.Register(0x00840650, GScr_Distance2D);
        GscNatives.Register(0x008406b0, GScr_Distance2DSquared);
        GscNatives.Register(0x00840710, GScr_DistanceSquared);
        GscNatives.Register(0x00840780, GScr_Length);
        GscNatives.Register(0x008407e0, GScr_LengthSquared);
        GscNatives.Register(0x00840840, GScr_Closer);
        GscNatives.Register(0x00840900, GScr_VectorDot);
        GscNatives.Register(0x00840960, GScr_VectorCross);
        GscNatives.Register(0x008409f0, GScr_VectorNormalize);
        GscNatives.Register(0x00840a90, GScr_VectorLerp);
        GscNatives.Register(0x00840b90, GScr_AbsAngleClamp180);
        GscNatives.Register(0x00840c40, GScr_AbsAngleClamp360);
        GscNatives.Register(0x00840c70, GScr_AngleLerp);
    }

    // ---- q_math helpers the handlers inline ----

    /// <summary>The SSE floor sequence t6mp inlines (e.g. 0083e1b0, 0062c920): t = |x| &lt; 2^23 ? copysign(2^23, x) :
    /// sign(x); r = (x + t) - t; r - 1 when !(r - x &lt;= signed zero).</summary>
    static float SseFloor(float x)
    {
        uint bits = BitConverter.SingleToUInt32Bits(x);
        float sign = BitConverter.UInt32BitsToSingle(bits & 0x80000000u);
        float magnitude = BitConverter.UInt32BitsToSingle(bits & 0x7fffffffu);
        float t = magnitude < 8388608.0f
            ? BitConverter.UInt32BitsToSingle(BitConverter.SingleToUInt32Bits(8388608.0f) | (bits & 0x80000000u))
            : sign;
        float r = x + t - t;
        float diff = r - x;
        if (!(diff <= sign))
            r -= 1.0f;
        return r;
    }

    // ===== t6mp 0062c920: AngleNormalize360 =====
    // x = angle / 360 (mulss); r = (x - floor(x)) * 360; r - 360 when that is >= 0 (comiss, NaN keeps r), else r.
    // Returned on the x87 stack (a float value).
    static float AngleNormalize360(float angle)
    {
        float x = angle * INV_360;
        float r = (x - SseFloor(x)) * 360.0f;
        float wrapped = r - 360.0f;
        return wrapped >= 0.0f ? wrapped : r;
    }

    static float[] GetVector(GscInstance inst, uint index)
    {
        var v = new float[3];
        Scr_GetVector(inst, index, v);
        return v;
    }

    // The float t of the lerp builtins clamped to [0, 1] the way t6mp compares it: t - 1 (80 bits) < 0 or unordered
    // keeps t, else 1; then -t < 0 or unordered keeps that, else 0.
    static float ClampLerpFraction(double tValue)
    {
        float t = (float)tValue;
        double over = tValue - 1.0;
        float clamped = over < 0.0 || double.IsNaN(over) ? t : 1.0f;
        float neg = -t;
        return neg < 0.0f || float.IsNaN(neg) ? clamped : 0.0f;
    }

    // ===== t6mp 0083e350: GScr_LerpVector =====
    // (from, to, t): from + (to - from) * clamp(t) per component (single precision).
    static void GScr_LerpVector(GscInstance inst)
    {
        float[] from = GetVector(inst, 0);
        float[] to = GetVector(inst, 1);
        float f = ClampLerpFraction(Scr_GetFloat(inst, 2));
        Scr_AddVector(inst, [(to[0] - from[0]) * f + from[0], (to[1] - from[1]) * f + from[1], (to[2] - from[2]) * f + from[2]]);
    }

    // ===== t6mp 0083e580: GScr_VectorFromLineToPoint =====
    // (a, b, p): d = b - a, len2 = (dy*dy + dx*dx) + dz*dz; len2 == 0 (ordered): Scr_ParamError(0, "The two points on the
    // line must be different from each other"). w = p - a; t = -(((wy*dy + wx*dx) + wz*dz) / len2); w + t * d.
    static void GScr_VectorFromLineToPoint(GscInstance inst)
    {
        float[] a = GetVector(inst, 0);
        float[] b = GetVector(inst, 1);
        float[] p = GetVector(inst, 2);
        float dx = b[0] - a[0], dy = b[1] - a[1], dz = b[2] - a[2];
        float len2 = dy * dy + dx * dx + dz * dz;
        if (len2 == 0.0f)
            Scr_ParamError(inst, 0, "The two points on the line must be different from each other");
        float wx = p[0] - a[0], wy = p[1] - a[1], wz = p[2] - a[2];
        float t = -((wy * dy + wx * dx + wz * dz) / len2);
        Scr_AddVector(inst, [t * dx + wx, dy * t + wy, dz * t + wz]);
    }

    // ===== t6mp 0083e6d0: GScr_PointOnSegmentNearestToPoint =====
    // (a, b, p): d = b - a, len2 as above; zero: Scr_ParamError(0, "Line segment must not have zero length").
    // t = ((wy*dy + wx*dx) + wz*dz) / len2; 0 > t: a; t > 1: b; else a + d * t.
    static void GScr_PointOnSegmentNearestToPoint(GscInstance inst)
    {
        float[] a = GetVector(inst, 0);
        float[] b = GetVector(inst, 1);
        float[] p = GetVector(inst, 2);
        float dx = b[0] - a[0], dy = b[1] - a[1], dz = b[2] - a[2];
        float len2 = dy * dy + dx * dx + dz * dz;
        if (len2 == 0.0f)
            Scr_ParamError(inst, 0, "Line segment must not have zero length");
        float wx = p[0] - a[0], wy = p[1] - a[1], wz = p[2] - a[2];
        float t = (wy * dy + wx * dx + wz * dz) / len2;
        if (0.0f > t)
        {
            Scr_AddVector(inst, a);
            return;
        }
        if (t > 1.0f)
        {
            Scr_AddVector(inst, b);
            return;
        }
        Scr_AddVector(inst, [dx * t + a[0], dy * t + a[1], dz * t + a[2]]);
    }

    // ===== t6mp 008405e0: GScr_Distance =====  sqrtss((dy*dy + dx*dx) + dz*dz), d = b - a.
    static void GScr_Distance(GscInstance inst)
    {
        float[] a = GetVector(inst, 0);
        float[] b = GetVector(inst, 1);
        float dx = b[0] - a[0], dy = b[1] - a[1], dz = b[2] - a[2];
        Scr_AddFloat(inst, MathF.Sqrt(dy * dy + dx * dx + dz * dz));
    }

    // ===== t6mp 00840650: GScr_Distance2D =====  sqrtss(dy*dy + dx*dx).
    static void GScr_Distance2D(GscInstance inst)
    {
        float[] a = GetVector(inst, 0);
        float[] b = GetVector(inst, 1);
        float dx = b[0] - a[0], dy = b[1] - a[1];
        Scr_AddFloat(inst, MathF.Sqrt(dy * dy + dx * dx));
    }

    // ===== t6mp 008406b0: GScr_Distance2DSquared =====  dy*dy + dx*dx.
    static void GScr_Distance2DSquared(GscInstance inst)
    {
        float[] a = GetVector(inst, 0);
        float[] b = GetVector(inst, 1);
        float dx = b[0] - a[0], dy = b[1] - a[1];
        Scr_AddFloat(inst, dy * dy + dx * dx);
    }

    // ===== t6mp 00840710: GScr_DistanceSquared =====  (dy*dy + dx*dx) + dz*dz.
    static void GScr_DistanceSquared(GscInstance inst)
    {
        float[] a = GetVector(inst, 0);
        float[] b = GetVector(inst, 1);
        float dx = b[0] - a[0], dy = b[1] - a[1], dz = b[2] - a[2];
        Scr_AddFloat(inst, dy * dy + dx * dx + dz * dz);
    }

    // ===== t6mp 00840780: GScr_Length =====  sqrtss((y*y + x*x) + z*z).
    static void GScr_Length(GscInstance inst)
    {
        float[] v = GetVector(inst, 0);
        Scr_AddFloat(inst, MathF.Sqrt(v[1] * v[1] + v[0] * v[0] + v[2] * v[2]));
    }

    // ===== t6mp 008407e0: GScr_LengthSquared =====  (y*y + x*x) + z*z.
    static void GScr_LengthSquared(GscInstance inst)
    {
        float[] v = GetVector(inst, 0);
        Scr_AddFloat(inst, v[1] * v[1] + v[0] * v[0] + v[2] * v[2]);
    }

    // ===== t6mp 00840840: GScr_Closer =====
    // (ref, a, b): 1 when the squared distance ref -> b ((dy*dy + dx*dx) + dz*dz) is greater than ref -> a (comiss:
    // NaN gives 0), else 0.
    static void GScr_Closer(GscInstance inst)
    {
        float[] r = GetVector(inst, 0);
        float[] a = GetVector(inst, 1);
        float[] b = GetVector(inst, 2);
        float ay = r[1] - a[1], by = r[1] - b[1], ax = r[0] - a[0], bx = r[0] - b[0], az = r[2] - a[2], bz = r[2] - b[2];
        float da = ay * ay + ax * ax + az * az;
        float db = by * by + bx * bx + bz * bz;
        Scr_AddInt(inst, db > da ? 1 : 0);
    }

    // ===== t6mp 00840900: GScr_VectorDot =====  (by*ay + bx*ax) + bz*az.
    static void GScr_VectorDot(GscInstance inst)
    {
        float[] a = GetVector(inst, 0);
        float[] b = GetVector(inst, 1);
        Scr_AddFloat(inst, b[1] * a[1] + b[0] * a[0] + b[2] * a[2]);
    }

    // ===== t6mp 00840960: GScr_VectorCross =====  a x b.
    static void GScr_VectorCross(GscInstance inst)
    {
        float[] a = GetVector(inst, 0);
        float[] b = GetVector(inst, 1);
        Scr_AddVector(inst, [b[2] * a[1] - b[1] * a[2], b[0] * a[2] - a[0] * b[2], a[0] * b[1] - b[0] * a[1]]);
    }

    // ===== t6mp 008409f0: GScr_VectorNormalize =====
    // len = sqrtss((y*y + x*x) + z*z); -len >= 0 (a zero length): len = 1; v * (1 / len).
    static void GScr_VectorNormalize(GscInstance inst)
    {
        float[] v = GetVector(inst, 0);
        float len = MathF.Sqrt(v[1] * v[1] + v[0] * v[0] + v[2] * v[2]);
        float neg = -len;
        if (!(neg < 0.0f || float.IsNaN(neg)))
            len = 1.0f;
        float inv = 1.0f / len;
        Scr_AddVector(inst, [v[0] * inv, v[1] * inv, v[2] * inv]);
    }

    // ===== t6mp 00840a90: GScr_VectorLerp =====
    // (from, to, t) on the x87 stack: from + (to - from) * t per component, t unclamped, stored as float. The port
    // computes in double (the float differences and the double t are exact there; the product and the sum round at 53
    // bits instead of 64 before the final float rounding).
    static void GScr_VectorLerp(GscInstance inst)
    {
        float[] from = GetVector(inst, 0);
        float[] to = GetVector(inst, 1);
        double t = Scr_GetFloat(inst, 2);
        Scr_AddVector(inst, [(float)(from[0] + ((double)to[0] - from[0]) * t), (float)(from[1] + ((double)to[1] - from[1]) * t),
            (float)(from[2] + ((double)to[2] - from[2]) * t)]);
    }

    // ===== t6mp 00840b90: GScr_AbsAngleClamp180 =====
    // s = (float)(angle * 1/360) (x87, stored); r = (s - floor(s)) * 360; r > 180: 360 - r, else r.
    static void GScr_AbsAngleClamp180(GscInstance inst)
    {
        float s = (float)(Scr_GetFloat(inst, 0) * INV_360);
        float r = (s - SseFloor(s)) * 360.0f;
        Scr_AddFloat(inst, r > 180.0f ? 360.0f - r : r);
    }

    // ===== t6mp 00840c40: GScr_AbsAngleClamp360 =====  AngleNormalize360((float)angle).
    static void GScr_AbsAngleClamp360(GscInstance inst) =>
        Scr_AddFloat(inst, AngleNormalize360((float)Scr_GetFloat(inst, 0)));

    // ===== t6mp 00840c70: GScr_AngleLerp =====
    // (from, to, t) as floats: x = (to - from) / 360; d = (x - floor(x + 0.5)) * 360; from + d * t.
    static void GScr_AngleLerp(GscInstance inst)
    {
        float from = (float)Scr_GetFloat(inst, 0);
        float to = (float)Scr_GetFloat(inst, 1);
        float t = (float)Scr_GetFloat(inst, 2);
        float x = (to - from) * INV_360;
        float d = (x - SseFloor(x + 0.5f)) * 360.0f;
        Scr_AddFloat(inst, d * t + from);
    }
}
