namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // Actual ZM0090a0d0. Cache the current posed tag, including its absent-tag
    // fallback. This owns no sight trace and cannot substitute for UpdateSight.
    void Actor_UpdateEyeInformation(uint actor)
    {
        if (mem.I32(actor + 0x240) == level_time) return;
        mem.I32(actor + 0x240) = level_time;
        uint entity = mem.U32(actor + 4);
        Span<float> matrix = stackalloc float[12];
        if (G_DObjGetWorldTagMatrix(entity, scr_const["tag_eye"], matrix))
        {
            Actor_StoreEyeTagInformation(actor, matrix);
            return;
        }
        _ = Com_GetServerDObj(mem.I32(entity + GE.s_number));
        for (uint k = 0; k < 3; ++k)
        {
            mem.U32(actor + 0x244 + k * 4) = mem.U32(entity + GE.r_currentOrigin + k * 4);
            mem.U32(actor + 0x250 + k * 4) = mem.U32(actor + 0x170 + k * 4);
        }
        mem.F32(actor + 0x24c) += 64f;
    }

    void Actor_StoreEyeTagInformation(uint actor, ReadOnlySpan<float> matrix)
    {
        for (uint k = 0; k < 3; ++k) mem.F32(actor + 0x244 + k * 4) = matrix[9 + (int)k];
        float x = matrix[0], y = matrix[1];
        float length = MathF.Sqrt(x * x + y * y);
        // Native COMISS(-length, 0)/JB retains positive and unordered lengths.
        // Zero uses one. Infinities and NaNs deliberately retain SSE arithmetic.
        float denominator = length > 0f || float.IsNaN(length) ? length : 1f;
        float reciprocal = 1f / denominator;
        mem.F32(actor + 0x250) = x * reciprocal;
        mem.F32(actor + 0x254) = y * reciprocal;
        mem.F32(actor + 0x258) = 0f;
    }

    // Complete ZM004ced90, resolving the real entity handle and sentient owner.
    uint Actor_GetTargetSentient(uint actor)
    {
        uint sentient = mem.U32(actor + 8);
        ushort target = mem.U16(sentient + 0x3c);
        return target == 0 ? 0 : mem.U32(T6GameMemory.Ent(target - 1) + GL.gentity_t.sentient);
    }

    // Complete ZM004b0980 record writer, distinct from UpdateVisCache006724c0
    // which additionally notifies and publishes reaction/perfect information.
    void Actor_StoreVisibilityRecord(uint actor, uint candidate, bool visible)
    {
        uint info = Actor_SentientInfo(actor, candidate);
        mem.U8(info) = visible ? (byte)1 : (byte)0;
        mem.I32(info + 4) = level_time;
        if (visible) mem.I32(info + 8) = level_time;
    }

    // Complete ZM0090a080. Recent targets/favorites at alert level three bypass
    // FOV, using a wrapping signed age, independent of visibility tracing.
    bool Actor_RequiresFovCheck(uint actor, uint candidate)
    {
        if (Actor_GetTargetSentient(actor) != candidate)
        {
            ushort favorite = mem.U16(actor + 0xa6c);
            if (favorite == 0 || LevelU32(GL.level_locals_t.sentients) + (uint)(favorite - 1) * SentientSize != candidate)
                return true;
        }
        uint info = Actor_SentientInfo(actor, candidate);
        return mem.I32(actor + 0xa00) < 3 || unchecked(level_time - mem.I32(info + 0x10)) >= 1000;
    }

    // Complete ZM0090c1b0. The UpdateThreat interval gate excludes zero before
    // entering this owner. Keep native partial writes if direct misuse divides
    // by zero or overflows IDIV; no default cadence is invented.
    int Actor_ScheduleThreatUpdate(uint actor)
    {
        int interval = DvarInt("ai_threatUpdateInterval");
        mem.I32(actor + 0xa68) = unchecked(mem.I32(actor + 0xa68) + interval);
        int timestamp = mem.I32(actor + 0xa68);
        if (timestamp > level_time) return timestamp;
        mem.I32(actor + 0xa68) = timestamp % interval;
        mem.I32(actor + 0xa68) = unchecked(mem.I32(actor + 0xa68) + interval * (level_time / interval + 1));
        return mem.I32(actor + 0xa68);
    }
}
