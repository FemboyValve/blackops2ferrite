namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // Actual ZM00909b70. The optional sight visitor is separate from actor GJK.
    // Null means that sight global is absent and the ordinary world trace runs.
    bool Actor_SightTrace(uint actor, ReadOnlySpan<float> start, ReadOnlySpan<float> end,
        int targetEntityNumber, IReadOnlyList<T6ColPrim>? activePrimitives)
    {
        var context = new SightContext(0, mem.I32(mem.U32(actor + 4) + GE.s_number),
            targetEntityNumber, StaticModels: false, Locational: false, Primitives: activePrimitives);
        ValidateSightPrimitives(context); // reject foreign geometry before changing trace count
        mem.I32(actor + 0x430) = unchecked(mem.I32(actor + 0x430) + 1);
        float distance = DvarFloat("ai_foliageSeeThroughDist");
        int hit = 0;
        if (mem.I32(actor + 0x404) != 0)
        {
            Span<float> split = stackalloc float[3];
            Actor_SightFoliageSplit(start, end, distance, split);
            SV_SightTracePoint(ref hit, split, end, context with { Mask = 0x2809803u });
            if (hit == 0)
                SV_SightTracePoint(ref hit, start, split, context with { Mask = 0x2809801u });
        }
        else
        {
            float x = end[0] - start[0], y = end[1] - start[1], z = end[2] - start[2];
            float squared = y * y + x * x;
            squared += z * z;
            uint mask = distance * distance > squared ? 0x2809801u : 0x2809803u;
            SV_SightTracePoint(ref hit, start, end, context with { Mask = mask });
        }
        return hit == 0; // actual caller ignores the generic trace boolean
    }

    static void Actor_SightFoliageSplit(ReadOnlySpan<float> start, ReadOnlySpan<float> end,
        float distance, Span<float> split)
    {
        float x = end[0] - start[0], y = end[1] - start[1], z = end[2] - start[2];
        float squared = y * y + x * x;
        squared += z * z;
        float length = MathF.Sqrt(squared);
        float denominator = length > 0f || float.IsNaN(length) ? length : 1f;
        float reciprocal = 1f / denominator;
        split[0] = x * reciprocal * distance + start[0];
        split[1] = y * reciprocal * distance + start[1];
        split[2] = z * reciprocal * distance + start[2];
    }
}
