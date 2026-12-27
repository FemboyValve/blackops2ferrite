namespace T6.Game;

// ============================================================================
// bg_misc BG_EvaluateTrajectory (t6mp 0047f7a0, server BG_EvaluateTrajectoryInternal): the position (or angles) a
// trajectory_t gives at a time. The linear / linear-stop / sine / gravity / accelerate / decelerate types.
// Types 0, 1, 0xa and 0xe (stationary and the interpolated ones) are not evaluated here: every caller
// tests for them first, and the function itself is the Com_Error "unknown trType".
// ============================================================================

internal sealed partial class T6ServerGame
{
    const float TrajectoryDeltaMin = 0.0010000000474974513f;                // 00c5693c: 0.001f

    float TrajectoryGravity(string dvar) => SpawnTestDvars is { } t ? (float)t[dvar] : DvarFloat(dvar);

    // ===== t6mp 0047f7a0: BG_EvaluateTrajectory(tr, atTime, result) =====
    internal void BG_EvaluateTrajectory(uint tr, int atTime, Span<float> result)
    {
        byte type = mem.U8(tr);
        int trTime = mem.I32(tr + 4), trDuration = mem.I32(tr + 8);
        Span<float> b = [mem.F32(tr + 0xc), mem.F32(tr + 0x10), mem.F32(tr + 0x14)];
        Span<float> d = [mem.F32(tr + 0x18), mem.F32(tr + 0x1c), mem.F32(tr + 0x20)];
        float t;
        switch (type)
        {
            case 3 or 0xb or 0xc:                                                               // 0047f7be
                t = (float)(atTime - trTime) * TrajectoryDeltaMin;
                Linear(b, d, t, result);
                return;
            case 4:                                                                             // 0047f869 linear stop
            {
                int end = trDuration + trTime;
                int clamped = atTime > end ? end : atTime;
                t = (float)(clamped - trTime) * TrajectoryDeltaMin;
                if (0.0f > t)
                    t = 0.0f;
                Linear(b, d, t, result);
                return;
            }
            case 5:
                // Paired ZM00639c25..00639c74: zero-period base arm precedes division.
                if (trDuration == 0) { b.CopyTo(result); return; }
                t = MathF.Sin(SineTrajectoryPhase(atTime, trTime, trDuration));
                Linear(b, d, t, result);
                return;
            case 6 or 0xd or 7 or 0xf:                                                          // 0047f89f / 0047f91f / 0047f97d
            {
                t = (float)(atTime - trTime) * TrajectoryDeltaMin;
                Linear(b, d, t, result);
                string dvar = type is 6 or 0xd ? "bg_gravity" : type == 7 ? "bg_lowGravity" : "bg_moonGravity";
                float g = TrajectoryGravity(dvar);
                // 0047f8fe..0047f917 x87 (53-bit): z = z - ((g * 0.5) * t) * t
                double drop = (double)g * 0.5;
                drop *= t;
                drop *= t;
                result[2] = (float)((double)result[2] - drop);
                return;
            }
            case 8 or 9:                                                                        // 0047f9da / 0047fa8d
            {
                int end = trDuration + trTime;
                int clamped = atTime > end ? end : atTime;
                t = (float)(clamped - trTime) * TrajectoryDeltaMin;
                if (trDuration == 0)
                {
                    b.CopyTo(result);                                                           // 0047f81c
                    return;
                }
                // Vec3Length (x87, 53-bit), divided by the duration in seconds, rounded to float
                double len = Math.Sqrt(((double)d[1] * d[1] + (double)d[0] * d[0]) + (double)d[2] * d[2]);
                float speed = (float)(len / ((double)trDuration * (double)TrajectoryDeltaMin));
                // Vec3NormalizeTo (006d1f00, SSE): the direction, 1 / length (length 0 reads as 1)
                float flen = MathF.Sqrt(d[0] * d[0] + d[1] * d[1] + d[2] * d[2]);
                if (!(-flen < 0.0f))
                    flen = 1.0f;
                float inv = 1.0f / flen;
                Span<float> n = [d[0] * inv, d[1] * inv, d[2] * inv];
                if (type == 8)
                {
                    float k = speed * 0.5f * t * t;
                    for (int i = 0; i < 3; ++i)
                        result[i] = n[i] * k + b[i];
                }
                else
                {
                    float k = speed * -0.5f * t * t;
                    for (int i = 0; i < 3; ++i)
                        result[i] = n[i] * k + (d[i] * t + b[i]);
                }
                return;
            }
            default:
                throw Com_Error(1, $"BG_EvaluateTrajectory: unknown trType: {type}");
        }
    }

    // ===== t6mp 0051c720: BG_EvaluateTrajectoryDelta(tr, atTime, result) =====
    // The velocity of a trajectory at a time (jump table 0051c958 over trType 0..0xf): stationary / interpolated types are zero, linear
    // copies the delta (linear stop: zero once past its duration), gravity types subtract g * t from z in x87 (t = the whole
    // milliseconds * 0.001f rounded to float), accelerate (t^2) / decelerate (t) scale the delta by the time in seconds.
    // Sine delta is the retail cos(phase)*0.5 convention; it is not an analytic seconds derivative.
    internal void BG_EvaluateTrajectoryDelta(uint tr, int atTime, Span<float> result)
    {
        byte type = mem.U8(tr);
        int trTime = mem.I32(tr + 4), trDuration = mem.I32(tr + 8);
        Span<float> d = [mem.F32(tr + 0x18), mem.F32(tr + 0x1c), mem.F32(tr + 0x20)];
        switch (type)
        {
            case 0 or 1:                                                                        // 0051c739
                result[0] = result[1] = result[2] = 0.0f;
                return;
            case 3:                                                                             // 0051c751
                d.CopyTo(result);
                return;
            case 4:                                                                             // 0051c7d0
                if (atTime > trDuration + trTime)
                    result[0] = result[1] = result[2] = 0.0f;
                else
                    d.CopyTo(result);
                return;
            case 5:
                // Paired ZM0048b889..0048b8ef has no zero-period guard.
                float wave = MathF.Cos(SineTrajectoryPhase(atTime, trTime, trDuration)) * 0.5f;
                for (int axis = 0; axis < 3; ++axis) result[axis] = d[axis] * wave;
                return;
            case 6 or 7 or 0xf:                                                                 // 0051c851 / 0051c89b / 0051c808
            {
                float t = (float)((double)(atTime - trTime) * (double)TrajectoryDeltaMin);       // fild, fmul 0.001f, fstp dword
                d.CopyTo(result);
                string dvar = type == 6 ? "bg_gravity" : type == 7 ? "bg_lowGravity" : "bg_moonGravity";
                result[2] = (float)((double)result[2] - (double)TrajectoryGravity(dvar) * (double)t);
                return;
            }
            case 8 or 9:                                                                        // 0051c8e5 / 0051c913
            {
                if (atTime > trDuration + trTime)
                {
                    result[0] = result[1] = result[2] = 0.0f;
                    return;
                }
                float t = (float)(atTime - trTime) * TrajectoryDeltaMin;
                if (type == 8)
                    t *= t;                                                                     // 0051c90a
                result[0] = d[0] * t;                                                           // 0051c7a0 (the sine's * 0.5 at 0051c798 is skipped)
                result[1] = d[1] * t;
                result[2] = d[2] * t;
                return;
            }
            default:
                throw Com_Error(1, $"BG_EvaluateTrajectoryDelta: unknown trType: {type}");
        }
    }

    static void Linear(ReadOnlySpan<float> b, ReadOnlySpan<float> d, float t, Span<float> result)
    {
        result[0] = d[0] * t + b[0];
        result[1] = d[1] * t + b[1];
        result[2] = d[2] * t + b[2];
    }

    // Paired ZM C47884/C4DC88: each SSE operation rounds to float: fraction * pi, then * 2.
    static float SineTrajectoryPhase(int atTime, int start, int duration)
    {
        float fraction = unchecked(atTime - start) / (float)duration;
        float phase = fraction * BitConverter.Int32BitsToSingle(0x40490fdb);
        return phase * 2f;
    }
}
