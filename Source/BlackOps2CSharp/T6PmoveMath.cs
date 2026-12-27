using System.Numerics;

namespace T6.Game;

/// <summary>
/// The retail numeric primitives the movement code is built from. Most of the retail pmove arithmetic is scalar
/// SSE single precision, which C# float reproduces operation by operation. The exceptions are the x87 paths:
/// sqrtf/fabsf/floorf return on the x87 stack, Dvar_GetFloat returns in ST0, and some compares and products
/// consume those values before they are stored. The dedicated server runs with the MSVC default precision control
/// (53-bit), so those intermediates are modelled as double and rounded to float at the retail store.
/// </summary>
internal static class T6PmoveMath
{
    /// <summary>cvttss2si: truncation toward zero; NaN and out-of-range give the integer indefinite 0x80000000.</summary>
    internal static int Cvttss2si(float value)
    {
        if (float.IsNaN(value) || value >= 2147483648.0f || value < -2147483648.0f)
            return int.MinValue;
        return (int)value;
    }

    /// <summary>__ftol2_sse on an x87 value: truncation toward zero of the (53-bit) value.</summary>
    internal static int Ftol(double value)
    {
        if (double.IsNaN(value) || value >= 2147483648.0 || value <= -2147483649.0)
            return int.MinValue;
        return (int)value;
    }

    /// <summary>The retail "1 / (len &lt;= 0 ? 1 : len)" guard (sqrtf; fchs; fldz; fcompi; jb).</summary>
    internal static float InverseLength(float length) => 1.0f / (0.0f <= -length ? 1.0f : length);

    // Vec3Normalize (server 0x00417940): v * (1 / len), len = sqrtf((x*x + y*y) + z*z).
    internal static Vector3 Normalize(Vector3 v)
    {
        float inverse = InverseLength(MathF.Sqrt(v.X * v.X + v.Y * v.Y + v.Z * v.Z));
        return new(v.X * inverse, inverse * v.Y, inverse * v.Z);
    }

    // AngleSubtract (server 0x006f7510). The result stays on the x87 stack for __ftol2_sse.
    internal static double AngleSubtract(float a1, float a2)
    {
        float turns = (a1 - a2) * 0.0027777778f; // __real@3b360b61
        double floor = Math.Floor((double)(turns + 0.5f));
        return ((double)turns - floor) * 360.0;
    }

    // PM_ProjectVelocity (server 0x00846f70). Unlike a plane clip this preserves BO2's uphill / downhill speed rule and its
    // nonprojecting case; delta_min (0.001, the initialized server data image) guards a near-vertical normal.
    internal static Vector3 ProjectVelocity(Vector3 velocity, Vector3 normal)
    {
        float horizontalSquared = velocity.X * velocity.X + velocity.Y * velocity.Y;
        float normalZ = normal.Z;
        if (MathF.Abs(normalZ) < T6PmoveSingle.DeltaMin || horizontalSquared == 0f)
            return velocity;
        float projectedZ = -((normal.Y * velocity.Y + normal.X * velocity.X) / normalZ);
        float scale = MathF.Sqrt((velocity.Z * velocity.Z + horizontalSquared) /
            (projectedZ * projectedZ + horizontalSquared));
        if (scale < 1f || projectedZ < 0f || velocity.Z > 0f)
            return new Vector3(velocity.X * scale, velocity.Y * scale, projectedZ * scale);
        return velocity;
    }

    // vectoyaw (server 0x006f5d40): the one implementation is T6PmoveShared.VecToYaw (argument order y, x), verified
    // bit for bit against the retail routine (Tests/LaneHOracle).
    internal static float VecToYaw(float x, float y) => T6PmoveShared.VecToYaw(y, x);
}
