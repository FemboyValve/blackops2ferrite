using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// SRV-PHYS: the orientation math between an entity's angles and a physics body's quaternion (t6mp addresses, t6zm twins in
// brackets; every pair is instruction-identical once 6+ hex digit addresses are masked, build/t6-PHYS-MATH-20261011/).
//
//   AnglesToQuat      00560430 [005cfb50]  AnglesToAxis 004d01f0 [00429360] into a local axis, then AxisToQuat 005de290 [004479f0]
//   QuatToAxis        0058d740 [0053b670]  T6ServerDObjMath.QuatToAxis (GServerDObj.cs), any length (scale 2 / |q|^2)
//   UnitQuatToAngles  006ade50 [004f6ef0]  the unit-quaternion axis, then AxisToAngles 005f4590 [005872d0]
//
// AnglesToAxis / AxisToQuat / AxisToAngles are the transcriptions of GscBuiltinsCommon.Angle.cs (shared with
// combineangles / rotatepoint); AxisToAngles' vectoangles 005cd2a0 [006d9c60] and roll 0051e030 [0060d7a0] use the CRT's
// SSE2 atan2 00a749c8 [00a6e5d8] on doubles (Math.Atan2, rounded to float). All six are replayed bit for bit by the suite
// phys-math-oracle (GPhysMathOracle.g.cs, Tests/WeaponOracle/phys_math_oracle.py: unicorn over the image). Caveat shared
// with every fsincos port here: the oracle's fsincos is unicorn's x87 emulation (double sin / cos of the operand), which
// is also the port's model (GscBuiltinsCommon.X87SinCos).
// ============================================================================

internal static class T6PhysMath
{
    // ===== t6mp 00560430: AnglesToQuat(angles, quat) [t6zm 005cfb50] =====
    internal static void AnglesToQuat(ReadOnlySpan<float> angles, Span<float> quat)
    {
        Span<float> axis = stackalloc float[9];
        GscBuiltinsCommon.AnglesToAxis(angles, axis);                                           // 0056043c 004d01f0
        GscBuiltinsCommon.AxisToQuat(axis, quat);                                               // 0056044b 005de290
    }

    // ===== t6mp 006ade50: UnitQuatToAngles(quat, angles) [t6zm 004f6ef0] =====
    // The axis of a unit quaternion (no length division, unlike QuatToAxis), SSE single precision in the retail order: the
    // doubled components x2 / y2 / z2 (2.0 at d30a00), their products, and each entry 1 - (a + b) or a +- b (1.0 at c6bca8);
    // then AxisToAngles (005f4590).
    internal static void UnitQuatToAngles(ReadOnlySpan<float> q, Span<float> angles)
    {
        float x = q[0], y = q[1], z = q[2], w = q[3];
        float x2 = x * 2.0f;                                                                    // 006ade7c
        float wx2 = w * x2, xx2 = x * x2;                                                       // 006ade80 / 006ade84
        float y2 = y * 2.0f;                                                                    // 006ade97
        float yy2 = y * y2, xy2 = y * x2;                                                       // 006ade9e / 006adea2
        float wy2 = w * y2, xz2 = z * x2, yz2 = z * y2;                                         // 006adeb6 / 006adeb2 / 006adebd
        float z2 = z * 2.0f;                                                                    // 006adec4
        float wz2 = w * z2, zz2 = z * z2;                                                       // 006adec8 / 006aded1
        Span<float> axis = stackalloc float[9];
        axis[0] = 1.0f - (zz2 + yy2);                                                           // 006adee0 / 006adeef
        axis[1] = wz2 + xy2;                                                                    // 006adf05
        axis[2] = xz2 - wy2;                                                                    // 006adf3e
        axis[3] = xy2 - wz2;                                                                    // 006adf09
        axis[4] = 1.0f - (zz2 + xx2);                                                           // 006adee6 / 006adf01
        axis[5] = yz2 + wx2;                                                                    // 006adf1d
        axis[6] = wy2 + xz2;                                                                    // 006adf47
        axis[7] = yz2 - wx2;                                                                    // 006adf17
        axis[8] = 1.0f - (yy2 + xx2);                                                           // 006adf35 / 006adf4b
        GscBuiltinsCommon.AxisToAngles(axis, angles);                                           // 006adf6e 005f4590
    }
}
