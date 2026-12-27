using T6.Content.Gsc;
using VH = T6.Game.GL.vehicle_t;
using VP = T6.Game.GL.vehicle_physic_t;
using VPP = T6.Game.GL.vehicle_pathpos_t;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // ===== t6mp 004929c0: VEH_UpdatePathOffset(veh, def, origin, angles) (server 00610b30; the path lane's) =====
    // Every arm of the function is gated by vehicle_t.pathOffsetFlags (+0x144) bits 1, 2 and 4 (004929ca, 00492a50,
    // 00492d74): without them (no pathmove / pathfixedoffset / pathvariableoffset was called) it changes nothing.
    // `angles` is empty for retail's NULL.
    void VEH_UpdatePathOffset(uint veh, uint def, Span<float> origin, Span<float> angles)
    {
        // ZM 00507a80: all three arms are independent and run in this order.
        int flags = mem.I32(veh + VH.pathOffsetFlags);
        if ((flags & 1) != 0)
        {
            Span<float> transform = stackalloc float[12];
            for (uint i = 0; i < 12; ++i)
                transform[(int)i] = mem.F32(veh + VH.pathOffsetTransform + i * 4);
            float x = origin[0], y = origin[1], z = origin[2];
            // ZM 0055e370 / MP 005f0230: MatrixTransformVector43.
            origin[0] = ((transform[3] * y + x * transform[0]) + transform[6] * z) + transform[9];
            origin[1] = ((transform[1] * x + transform[4] * y) + transform[7] * z) + transform[10];
            origin[2] = ((transform[2] * x + transform[5] * y) + transform[8] * z) + transform[11];
            if (!angles.IsEmpty)
            {
                Span<float> axis = stackalloc float[9], result = stackalloc float[9];
                GscBuiltinsCommon.AnglesToAxis(angles, axis);
                VehMatrixMultiply(axis, transform, result);
                GscBuiltinsCommon.AxisToAngles(result, angles);
            }
        }
        Span<float> basis = stackalloc float[9];
        if ((flags & 2) != 0)
        {
            VehiclePathOffsetBasis(veh, origin, basis, VehDefType(def) == VEH_TYPE_PLANE, true);
            float forward = mem.F32(veh + VH.pathFixedOffset);
            float right = mem.F32(veh + VH.pathFixedOffset + 4);
            float up = mem.F32(veh + VH.pathFixedOffset + 8);
            for (int i = 0; i < 3; ++i)
                origin[i] = (up * basis[6 + i] + (right * basis[3 + i] + (basis[i] * forward + origin[i])));
        }
        if ((flags & 4) == 0)
            return;
        VehiclePathOffsetBasis(veh, origin, basis, true, false);
        float remaining = mem.F32(veh + VH.pathVariableOffsetTime);
        float rate = mem.F32(veh + VH.pathVariableOffsetRate);
        float phase = (remaining / rate) * 3.1415927f - 3.1415927f;
        float blend = ((float)Math.Cos(phase) + 1.0f) * 0.5f;
        Span<float> offset = stackalloc float[3];
        for (uint i = 0; i < 3; ++i)
        {
            float previous = mem.F32(veh + VH.pathVariableOffsetTargetPrev + i * 4);
            offset[(int)i] = (mem.F32(veh + VH.pathVariableOffsetTarget + i * 4) - previous) * blend + previous;
        }
        for (int i = 0; i < 3; ++i)
            origin[i] = ((offset[0] * basis[i] + origin[i]) + offset[1] * basis[3 + i]) + offset[2] * basis[6 + i];
        remaining = mem.F32(veh + VH.pathVariableOffsetTime) + VehFrameTime;
        mem.F32(veh + VH.pathVariableOffsetTime) = remaining;
        // COMISS/JB: both below and unordered return without drawing a new target.
        if (remaining < rate || float.IsNaN(remaining) || float.IsNaN(rate))
            return;
        mem.F32(veh + VH.pathVariableOffsetTime) = 0.0f;
        for (uint i = 0; i < 3; ++i)
            mem.F32(veh + VH.pathVariableOffsetTargetPrev + i * 4) = mem.F32(veh + VH.pathVariableOffsetTarget + i * 4);
        bool boat = VehDefType(def) == VEH_TYPE_BOAT;
        for (uint i = 0; i < 3; ++i)
        {
            float amplitude = mem.F32(veh + VH.pathVariableOffset + i * 4);
            float minimum = -amplitude, maximum = amplitude;
            if (boat)
            {
                // 005081b1 JBE takes zero/unordered current targets to the negative half.
                if (mem.F32(veh + VH.pathVariableOffsetTarget + i * 4) < 0.0f)
                    minimum = amplitude * 0.5f;
                else
                    maximum = amplitude * -0.5f;
            }
            mem.F32(veh + VH.pathVariableOffsetTarget + i * 4) = (float)GscRandom.G_flrand(minimum, maximum);
        }
    }

    // The fixed arm retains vertical up except for planes; variable offsets always use a full orthonormal basis.
    // Preserve the SSE sum order and zero divisor rule, including zero and unordered directions.
    void VehiclePathOffsetBasis(uint veh, ReadOnlySpan<float> origin, Span<float> basis, bool normalize, bool fixedArm)
    {
        uint from = (mem.I32(veh + VH.flags) & 2) != 0 ? veh + VH.pathPos + VPP.origin : veh + VH.phys + VP.origin;
        bool path = (mem.I32(veh + VH.flags) & 2) != 0;
        for (uint i = 0; i < 3; ++i)
            basis[(int)i] = (path ? mem.F32(veh + VH.pathPos + VPP.lookPos + i * 4) : origin[(int)i]) - mem.F32(from + i * 4);
        VehiclePathOffsetNormalize(basis[..3], false);
        float x = basis[0], y = basis[1], z = basis[2];
        basis[3] = y - z * 0.0f;
        basis[4] = z * 0.0f - x;
        basis[5] = x * 0.0f - y * 0.0f;
        basis[6] = 0.0f;
        basis[7] = 0.0f;
        basis[8] = 1.0f;
        if (!normalize)
            return;
        VehiclePathOffsetNormalize(basis.Slice(3, 3), false);
        float rx = basis[3], ry = basis[4], rz = basis[5];
        basis[6] = ry * z - rz * y;
        basis[7] = rz * x - rx * z;
        basis[8] = rx * y - ry * x;
        VehiclePathOffsetNormalize(basis.Slice(6, 3), fixedArm);
    }

    static void VehiclePathOffsetNormalize(Span<float> vector, bool xFirst)
    {
        float x2 = vector[0] * vector[0], y2 = vector[1] * vector[1], z2 = vector[2] * vector[2];
        float length = MathF.Sqrt((xFirst ? x2 + y2 : y2 + x2) + z2);
        float inverse = 1.0f / (-length >= 0.0f ? 1.0f : length);
        for (int i = 0; i < 3; ++i)
            vector[i] *= inverse;
    }
}
