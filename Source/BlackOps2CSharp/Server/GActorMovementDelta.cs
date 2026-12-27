using System.Numerics;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // Original ZM006c59e0, species2 domain. Consume the actor's actual reverse
    // path, prediction trace and history owners; no client record is synthesized.
    // The original SSE libm implementations remain a numeric acceptance boundary
    // for arbitrary exceptional inputs; finite whole-original fixtures cover the
    // admitted directions. This owner does not replace animation or AI physics.
    void Path_UpdateMovementDelta(uint actor, float moveDistance)
    {
        // The original large-hull arm reads protected registration globals whose
        // live ZM dvar identity is not authenticated. Do not substitute the MP
        // homolog's names or silently treat missing policy as false.
        if (mem.F32(actor + 0x94c) > 15f)
            throw Trap(0x006c5a39, "Path_UpdateMovementDelta: large-hull lookahead dvar owners are not authenticated");
        Path_UpdateMovementDeltaWithInputs(actor, moveDistance, false, false);
    }

    // Explicit original caller inputs, shared by the runtime's small-hull arm
    // and CPU fixtures with captured large-hull Dvar_GetBool results. These are
    // data inputs; no prediction, path, dodge or history result is substituted.
    void Path_UpdateMovementDeltaWithInputs(uint actor, float moveDistance, bool allowBacktrack, bool allowRestore)
    {
        if (mem.I32(actor + 0xc) != 2)
            throw Trap(0x006c59e0, "Path_UpdateMovementDelta: other species need their momentum/turning owners");
        Actor_PreflightMoveHistory(actor);
        uint path = actor + 0x540, entity = mem.U32(actor + 4);
        Vector3 origin = new(mem.F32(entity + GE.r_currentOrigin),
            mem.F32(entity + GE.r_currentOrigin + 4), mem.F32(entity + GE.r_currentOrigin + 8));
        // Preflight the shared dispatch's unsupported before-record point domain
        // before this caller clears its retained lookahead position.
        if (mem.I32(path + 0x3cc) == 2 && mem.I16(path + 0x380) == 3 && mem.I16(path + 0x386) == 0)
            throw Trap(0x00900730, "Path_CalcLookahead: preceding point ownership for MinNodes2 length3 is not ported");
        if (mem.F32(actor + 0x94c) > 15f)
        {
            mem.F32(actor + 0x8f4) = mem.F32(actor + 0x8f8) = 0f;
            Path_UpdateLookahead(path, origin, 0, 0, allowBacktrack ? 1 : 0, allowRestore ? 1 : 0);
        }
        else Path_UpdateLookahead(path, origin, Actor_IsDodgeEntity(actor, mem.I32(actor + 0x1c84)), 0, 1, 1);
        // Original reads two more Dvar_GetBool results here; species2's
        // optimized ZM body consumes neither result. No policy is inferred.
        float x = mem.F32(actor + 0x8e8), y = mem.F32(actor + 0x8ec), z = mem.F32(actor + 0x8f0);
        float speed = 190f * 0.5f;
        float fraction = (moveDistance * 20f - speed) / speed;
        float historyX, historyY;
        // COMISS zero,fraction / JB requires an ordered positive fraction.
        if (!(fraction > 0f)) { historyX = x; historyY = y; }
        else if (!(fraction < 1f)) { historyX = mem.F32(actor + 0x8e8); historyY = mem.F32(actor + 0x8ec); }
        else
        {
            historyX = x * (1f - fraction) + mem.F32(actor + 0x8e8) * fraction;
            historyY = y * (1f - fraction) + mem.F32(actor + 0x8ec) * fraction;
            float length = MathF.Sqrt(historyY * historyY + historyX * historyX);
            // COMISS -length,zero / JB: unordered uses denominator1.
            float denominator = length > 0f ? length : 1f;
            float reciprocal = 1f / denominator;
            historyX *= reciprocal; historyY *= reciprocal;
        }
        float side = mem.F32(actor + 0x988);
        if (side != 0f && (mem.U32(actor + 0x910) & 1) == 0)
        {
            float distance = mem.F32(actor + 0x900), half = distance * 0.5f;
            float absolute = MathF.Abs(side);
            if (half > absolute) half = absolute;
            if (side < 0f) half = -half;
            float sx = x * distance + y * half;
            float sy = y * distance + -x * half;
            float length = MathF.Sqrt(sy * sy + sx * sx);
            float reciprocal = 1f / (length > 0f ? length : 1f);
            sx *= reciprocal; sy *= reciprocal;
            Vector3 end = new(sx * 60f + origin.X, sy * 60f + origin.Y, z * 60f + origin.Z);
            if (Path_LookaheadPredictionTrace(path, origin, end))
            {
                x = historyX = sx; y = historyY = sy;
            }
        }
        float directionX = mem.F32(actor + 0x8e8), directionY = mem.F32(actor + 0x8ec);
        float squared = directionX * directionX + directionY * directionY;
        if (0.000001f > squared) squared = 0.000001f;
        float scale = MathF.Exp(MathF.Log(squared) * 0.333f);
        if (0.6f > scale) scale = 0.6f;
        float amount = scale * moveDistance;
        if (amount > mem.F32(actor + 0x900)) amount = mem.F32(actor + 0x900);
        mem.F32(actor + 0x1bbc) = x * amount;
        mem.F32(actor + 0x1bc0) = y * amount;
        mem.F32(actor + 0x1bc4) = z * amount;
        uint entry = actor + 0xba4 + (uint)(mem.I32(actor + 0xb9c) * 8);
        mem.F32(entry) = historyX; mem.F32(entry + 4) = historyY;
        Actor_UpdateMoveHistory(actor);
    }
}
