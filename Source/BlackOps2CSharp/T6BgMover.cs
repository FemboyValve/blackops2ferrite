using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// bg_mover: the pose arithmetic BG_AdjustPositionForMover (t6zm 00655d90 / t6mp 004713c0, server 0087f1f0) shares between
// its two handlers once the mover's from / to poses are known (t6zm 00655f58..00656370). Handler 1 (the server) takes the
// poses from the gentity and sv_get_mover_info (Server/GMoverAdjust.cs); handler 0 (the client: CG_PredictPlayerState's
// Pmove, the interpolated player state, AimAssist_CalcAimPos) from the centity's prevState and cl_get_mover_info
// (Client/T6ClientMovers.cs). Every product and sum is an SSE single-precision step in the retail order.
// ============================================================================
internal static class T6BgMover
{
    // ===== t6zm 00655f58..00656370: BG_AdjustPositionForMover's tail =====
    // Without angles (empty span = NULL) the origin goes into the from-pose's frame (the from axis rows dotted with
    // origin - from) and back out of the to-pose's. With angles the full matrices: current = Phys_AnglesToMat44(angles,
    // origin) (0063b8a0), local = from^-1 * current (phys_full_inv_multiply_mat 0048b5e0), adjusted = to * local
    // (phys_full_multiply_mat 005be570); origin = adjusted.w and angles = AxisToAngles(adjusted rows) (005872d0).
    internal static void AdjustFromPoses(ReadOnlySpan<float> from, ReadOnlySpan<float> fromAngles, ReadOnlySpan<float> to,
        ReadOnlySpan<float> toAngles, Span<float> origin, Span<float> angles)
    {
        Span<float> a = stackalloc float[9], b = stackalloc float[9];
        GscBuiltinsCommon.AnglesToAxis(fromAngles, a);                                          // 00655f62 00429360
        GscBuiltinsCommon.AnglesToAxis(toAngles, b);                                            // 0065603a
        if (angles.IsEmpty)
        {
            float dx = origin[0] - from[0], dy = origin[1] - from[1], dz = origin[2] - from[2];   // 00656217..00656231
            float lx = (a[1] * dy + a[0] * dx) + a[2] * dz;                                     // 00656252..0065626c
            float ly = (a[4] * dy + a[3] * dx) + a[5] * dz;                                     // 00656270..0065628e
            float lz = (a[7] * dy + a[6] * dx) + a[8] * dz;                                     // 00656292..006562bd
            float x = to[0] + ((b[0] * lx + b[3] * ly) + b[6] * lz);                            // 00656315..00656346
            float y = ((b[1] * lx + b[4] * ly) + b[7] * lz) + to[1];                            // 00656319..0065635d
            float z = to[2] + ((lx * b[2] + b[5] * ly) + b[8] * lz);                            // 0065631d..00656363
            origin[0] = x; origin[1] = y; origin[2] = z;                                        // 00656367..00656370
            return;
        }
        Span<float> matFrom = stackalloc float[16], matTo = stackalloc float[16];
        Mat44FromAxis(a, from, matFrom);                                                        // 00655f67..00656031
        Mat44FromAxis(b, to, matTo);                                                            // 0065603f..006560f0
        Span<float> current = stackalloc float[16], local = stackalloc float[16], adjusted = stackalloc float[16];
        Phys_AnglesToMat44(angles, origin, current);                                            // 0065610e 0063b8a0
        Phys_FullInvMultiplyMat(local, matFrom, current);                                       // 0065612b 0048b5e0
        Phys_FullMultiplyMat(adjusted, matTo, local);                                           // 00656148 005be570
        origin[0] = adjusted[12]; origin[1] = adjusted[13]; origin[2] = adjusted[14];           // 0065614d..00656171
        Span<float> axis = stackalloc float[9];
        for (int r = 0; r < 3; ++r)                                                             // 00656176..006561fd
            for (int c = 0; c < 3; ++c)
                axis[r * 3 + c] = adjusted[r * 4 + c];
        GscBuiltinsCommon.AxisToAngles(axis, angles);                                           // 00656206 005872d0
    }

    /// <summary>A phys_mat44 (four rows of four floats; the fourth column unused) of an axis and a translation.</summary>
    static void Mat44FromAxis(ReadOnlySpan<float> axis, ReadOnlySpan<float> origin, Span<float> mat)
    {
        for (int r = 0; r < 3; ++r)
            for (int c = 0; c < 3; ++c)
                mat[r * 4 + c] = axis[r * 3 + c];
        mat[12] = origin[0]; mat[13] = origin[1]; mat[14] = origin[2];
    }

    // ===== t6zm 0063b8a0: Phys_AnglesToMat44(angles, origin, out) =====
    // AnglesToAxis (00429360) into the three rows, the origin into w (x87 load / store: exact).
    static void Phys_AnglesToMat44(ReadOnlySpan<float> angles, ReadOnlySpan<float> origin, Span<float> mat)
    {
        Span<float> axis = stackalloc float[9];
        GscBuiltinsCommon.AnglesToAxis(angles, axis);
        Mat44FromAxis(axis, origin, mat);
    }

    // ===== t6zm 0048b5e0: phys_full_inv_multiply_mat(out, m, n) =====
    // out = m^-1 * n for a rigid m: each row r of n, out[r][c] = (n.x * m[c].x + n.y * m[c].y) + n.z * m[c].z; and
    // d = n.w - m.w, out.w[c] = (m[c].x * d.x + m[c].y * d.y) + m[c].z * d.z.
    static void Phys_FullInvMultiplyMat(Span<float> result, ReadOnlySpan<float> m, ReadOnlySpan<float> n)
    {
        for (int r = 0; r < 3; ++r)
        {
            float n0 = n[r * 4], n1 = n[r * 4 + 1], n2 = n[r * 4 + 2];
            for (int c = 0; c < 3; ++c)
                result[r * 4 + c] = (n0 * m[c * 4] + n1 * m[c * 4 + 1]) + n2 * m[c * 4 + 2];
        }
        float d0 = n[12] - m[12], d1 = n[13] - m[13], d2 = n[14] - m[14];                       // 0048b774..0048b796
        for (int c = 0; c < 3; ++c)
            result[12 + c] = (m[c * 4] * d0 + m[c * 4 + 1] * d1) + m[c * 4 + 2] * d2;
    }

    // ===== t6zm 005be570: phys_full_multiply_mat(out, a, b) =====
    // out = a * b: each row r of b, out[r][c] = (b.x * a.x[c] + b.y * a.y[c]) + b.z * a.z[c]; out.w[c] = a.w[c] + that of b.w.
    static void Phys_FullMultiplyMat(Span<float> result, ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        for (int r = 0; r < 4; ++r)
        {
            float b0 = b[r * 4], b1 = b[r * 4 + 1], b2 = b[r * 4 + 2];
            for (int c = 0; c < 3; ++c)
            {
                float v = (b0 * a[c] + b1 * a[4 + c]) + b2 * a[8 + c];
                result[r * 4 + c] = r == 3 ? a[12 + c] + v : v;
            }
        }
    }
}
