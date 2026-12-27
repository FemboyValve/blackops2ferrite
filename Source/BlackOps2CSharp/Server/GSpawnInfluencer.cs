using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// g_spawnsystem_mp: the influencer pool (add / init / sorted list / per-frame update). Transcribed from t6mp (addresses
// in each banner). An influencer is a 0x88-byte slot of SpawnSystem_t.influencers; the sorted list
// (sortedInfluencers) holds their addresses ascending on bounds.v[0] along g_sortAxis.
//
// Entity handles (EntHandle, t6mp 004b6280): the influencer's handle is registered in the entity's handle list (GEntHandle.cs)
// so a freed entity clears every handle to it; ClearEntityInfluencers also clears its own.
// ============================================================================

internal sealed partial class T6ServerGame
{
    // ===== t6mp 004b6280: EntHandle::setEnt(ent) on an influencer's handle (GEntHandle.cs) =====
    void SpawnHandleSetEnt(uint handle, uint ent) => EntHandle_SetEnt(handle, ent);

    // ===== t6mp 006e36b0: SpawnSystem_InitInfluencer(...) (server 005f76a0) =====
    void SpawnSystem_InitInfluencer(uint influencer, int type, int shape, ReadOnlySpan<float> origin, ReadOnlySpan<float> forward, ReadOnlySpan<float> up,
        float radius, float axisLength, float score, int scoreCurve, int teamMask, int entNum, int timeout, byte[]? description)
    {
        int index = (int)((influencer - InfluencerAddr(0)) / SS.InfluencerStride);
        uint preset = SpawnSystem_SetPresetData(index, type, shape, axisLength, radius, score, scoreCurve, description);
        mem.U32(influencer + SS.IN_preset) = preset;
        mem.U8(influencer + SS.IN_used) = 1;
        mem.U8(influencer + SS.IN_active) = 1;
        mem.I32(influencer + SS.IN_teamMask) = teamMask;
        for (int i = 0; i < 3; ++i)
        {
            mem.F32(influencer + (uint)(SS.IN_origin + i * 4)) = origin[i];
            mem.F32(influencer + (uint)(SS.IN_forward + i * 4)) = forward[i];
            mem.F32(influencer + (uint)(SS.IN_up + i * 4)) = up[i];
            mem.F32(influencer + (uint)(SS.IN_midPoint + i * 4)) = origin[i];
        }
        // axis = { forward, up x forward, up }
        Span<float> axis = stackalloc float[9];
        axis[0] = forward[0]; axis[1] = forward[1]; axis[2] = forward[2];
        axis[3] = up[1] * forward[2] - up[2] * forward[1];
        axis[4] = up[2] * forward[0] - up[0] * forward[2];
        axis[5] = up[0] * forward[1] - up[1] * forward[0];
        axis[6] = up[0]; axis[7] = up[1]; axis[8] = up[2];
        Span<float> quat = stackalloc float[4];
        GscBuiltinsCommon.AxisToQuat(axis, quat);
        float len = MathF.Sqrt(quat[0] * quat[0] + quat[1] * quat[1] + quat[2] * quat[2] + quat[3] * quat[3]);
        if (len != 0.0f)
        {
            float inv = 1.0f / len;
            quat[0] *= inv; quat[1] *= inv; quat[2] *= inv; quat[3] *= inv;
        }
        for (int i = 0; i < 4; ++i)
        {
            mem.F32(influencer + (uint)(SS.IN_quat + i * 4)) = quat[i];
            mem.F32(influencer + (uint)(SS.IN_worldQuat + i * 4)) = quat[i];
        }
        mem.F32(influencer + SS.IN_boundingRadius) = radius * radius;
        mem.F32(influencer + SS.IN_length) = axisLength;
        SpawnHandleSetEnt(influencer + SS.IN_entity, entNum == 0x3ff || entNum == 0x3fe ? 0 : T6GameMemory.Ent(entNum));
        if (mem.I32(influencer + SS.IN_teamMask) == 0)
            mem.I32(influencer + SS.IN_teamMask) = -1;
        mem.I32(influencer + SS.IN_expireTime) = timeout != 0 ? level_time + timeout : 0;
    }

    /// <summary>The first free slot of the influencer pool (t6mp 004509 / 0060cd7x loop), or the Com_Error.</summary>
    int SpawnSystem_FindFreeInfluencer()
    {
        for (int i = 0; i < SS.MAX_INFLUENCERS; ++i)
            if (mem.U8(InfluencerAddr(i) + SS.IN_used) == 0)
                return i;
        throw Com_Error(1, "No more free spawn influencers");
    }

    // ===== t6mp 00450960: SpawnSystem_AddSphereInfluencer (server 005f7960) =====
    internal int SpawnSystem_AddSphereInfluencer(int type, ReadOnlySpan<float> origin, float radius, float score, int scoreCurve, int teamMask, int entNum, int timeout, byte[]? description)
    {
        int index = SpawnSystem_FindFreeInfluencer();
        uint infl = InfluencerAddr(index);
        SpawnSystem_InitInfluencer(infl, type, SS.INFLUENCER_SHAPE_SPHERE, origin, [1.0f, 0.0f, 0.0f], [0.0f, 0.0f, 1.0f], radius, 0.0f, score, scoreCurve, teamMask, entNum, timeout, description);
        mem.F32(infl + SS.IN_boundingRadius) = radius;
        float c = mem.F32(infl + (uint)(SS.IN_origin + SS.g_sortAxis * 4));
        mem.F32(infl + SS.IN_bounds) = c - radius;
        mem.F32(infl + SS.IN_bounds + 4) = c + mem.F32(infl + SS.IN_boundingRadius);
        if (SpawnDebugMode <= 1)
            SpawnSystem_InsertSortedInfluencer(infl);
        return index;
    }

    // ===== t6mp 0060cd70: SpawnSystem_AddCylinderInfluencer (server 005f7a80) =====
    internal int SpawnSystem_AddCylinderInfluencer(int type, ReadOnlySpan<float> origin, ReadOnlySpan<float> forward, ReadOnlySpan<float> up, float radius, float axisLength,
        float score, int scoreCurve, int teamMask, int entNum, int timeout, byte[]? description)
    {
        int index = SpawnSystem_FindFreeInfluencer();
        uint infl = InfluencerAddr(index);
        SpawnSystem_InitInfluencer(infl, type, SS.INFLUENCER_SHAPE_CYLINDER, origin, forward, up, radius, axisLength, score, scoreCurve, teamMask, entNum, timeout, description);
        float bounding = axisLength * 0.5f + radius;
        mem.F32(infl + SS.IN_boundingRadius) = bounding;
        float c = mem.F32(infl + (uint)(SS.IN_origin + SS.g_sortAxis * 4));
        mem.F32(infl + SS.IN_bounds) = c - bounding;
        mem.F32(infl + SS.IN_bounds + 4) = c + mem.F32(infl + SS.IN_boundingRadius);
        if (mem.U16(infl + SS.IN_entity) != 0)
        {
            SpawnSystem_CalculateCylinderAxis(infl);
            SpawnSystem_CalculateCylinderLength(infl);
        }
        SpawnSystem_SetCylinderMidPoint(infl);
        if (SpawnDebugMode <= 1)
            SpawnSystem_InsertSortedInfluencer(infl);
        return index;
    }

    /// <summary>midPoint = up * (length * 0.5) + origin (the tail shared by AddCylinderInfluencer and the per-frame updates).</summary>
    void SpawnSystem_SetCylinderMidPoint(uint infl)
    {
        float half = mem.F32(infl + SS.IN_length) * 0.5f;
        for (int i = 0; i < 3; ++i)
            mem.F32(infl + (uint)(SS.IN_midPoint + i * 4)) = mem.F32(infl + (uint)(SS.IN_up + i * 4)) * half + mem.F32(infl + (uint)(SS.IN_origin + i * 4));
    }

    // ===== t6mp 00085c040: SpawnSystem_InsertSortedInfluencer(influencer) (server 005f6cf0) =====
    // Before the first sorted influencer whose bounds.v[0] is greater than this one's (a stable insert), else at the end.
    void SpawnSystem_InsertSortedInfluencer(uint infl)
    {
        int count = SortedInfluencerCount;
        float key = mem.F32(infl + SS.IN_bounds);
        uint list = SSA(SS.sortedInfluencers);
        int i = 0;
        for (; i < count; ++i)
        {
            if (key < mem.F32(mem.U32(list + (uint)(i * 4)) + SS.IN_bounds))
                break;
        }
        if (i < count)
        {
            // memmove(&list[i + 1], &list[i], (count - i) * 4)
            mem.Bytes(list + (uint)(i * 4), (count - i) * 4).CopyTo(mem.Bytes(list + (uint)((i + 1) * 4), (count - i) * 4));
        }
        mem.U32(list + (uint)(i * 4)) = infl;
        SortedInfluencerCount = count + 1;
    }

    // ===== t6mp 0085c0a0: SpawnSystem_RemoveSortedInfluencer(influencer) (server 005f6d50) =====
    // Only with the debug mode off. The entry is removed (the tail shifts down) and the vacated last slot cleared.
    internal void SpawnSystem_RemoveSortedInfluencer(uint infl)
    {
        if (SpawnDebugMode != SS.SS_DEBUG_OFF)
            return;
        int count = SortedInfluencerCount;
        uint list = SSA(SS.sortedInfluencers);
        int i = 0;
        for (; i < count; ++i)
            if (mem.U32(list + (uint)(i * 4)) == infl)
                break;
        if (i >= count)
            return;
        if (i + 1 != count)
        {
            // memmove(&list[i], &list[i + 1], (count - i) * 4): one dword past the list's end moves too
            int bytes = (count - i) * 4;
            Span<byte> tmp = stackalloc byte[bytes];
            mem.Bytes(list + (uint)((i + 1) * 4), bytes).CopyTo(tmp);
            tmp.CopyTo(mem.Bytes(list + (uint)(i * 4), bytes));
            count = SortedInfluencerCount;
        }
        count--;
        SortedInfluencerCount = count;
        mem.U32(list + (uint)(count * 4)) = 0;
    }

    // ===== t6mp 0045c800: the spawn system's part of G_RunFrame (server 005a5a4x: g_main_mp) =====
    // With the debug mode off: expired influencers are released (and removed from the sorted list), the entity-bound
    // influencers follow their entities (origin, bounds, cylinder axis / length), and the sorted list is re-sorted at
    // most once per level.time.
    public void SpawnSystem_RunFrame()
    {
        if (SpawnDebugMode != SS.SS_DEBUG_OFF)
            return;
        SpawnSystem_ExpireInfluencers();
        SpawnSystem_UpdateInfluencerOriginAngles();
        SpawnSystem_UpdateInfluencerBounds();
        if (SSI(SS.lastInfluencerSortTime) < level_time)
        {
            SSI(SS.lastInfluencerSortTime) = level_time;
            int count = SortedInfluencerCount;
            Span<uint> list = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(mem.Bytes(SSA(SS.sortedInfluencers), SS.MAX_INFLUENCERS * 4));
            MsvcSort.Sort(list, 0, count, count, new SpawnInfluencerLess(mem));       // 00433580
        }
    }

    // ===== t6mp 00484070: expire timed influencers =====
    void SpawnSystem_ExpireInfluencers()
    {
        for (int i = 0; i < SS.MAX_INFLUENCERS; ++i)
        {
            uint infl = InfluencerAddr(i);
            int expire = mem.I32(infl + SS.IN_expireTime);
            if (mem.U8(infl + SS.IN_used) != 0 && expire != 0 && expire < level_time)
            {
                mem.U8(infl + SS.IN_used) = 0;
                SpawnSystem_RemoveSortedInfluencer(infl);
            }
        }
    }

    // ===== t6mp 0085d020: SpawnSystem_UpdateInfluencerOriginAngles (server 005f7d80) =====
    void SpawnSystem_UpdateInfluencerOriginAngles()
    {
        for (int i = 0; i < SortedInfluencerCount; ++i)
        {
            uint infl = mem.U32(SSA(SS.sortedInfluencers) + (uint)(i * 4));
            ushort number = mem.U16(infl + SS.IN_entity);
            if (mem.U8(infl + SS.IN_active) == 0 || number == 0)
                continue;
            uint ent = T6GameMemory.Ent(number - 1);
            for (int k = 0; k < 3; ++k)
                mem.F32(infl + (uint)(SS.IN_origin + k * 4)) = mem.F32(ent + GE.r_currentOrigin + (uint)(k * 4));
            uint preset = mem.U32(infl + SS.IN_preset);
            if (mem.I32(preset + SS.PR_type) == SS.INFLUENCER_TYPE_WEAPON)
            {
                uint client = mem.U32(ent + GE.client);
                mem.F32(infl + SS.IN_origin + 8) = mem.F32(client + GL.gclient_t.ps + GL.playerState_s.viewHeightCurrent) + mem.F32(infl + SS.IN_origin + 8);
            }
            if (mem.I32(preset + SS.PR_shape) == SS.INFLUENCER_SHAPE_CYLINDER)
            {
                if (mem.U16(infl + SS.IN_entity) != 0)
                {
                    SpawnSystem_CalculateCylinderAxis(infl);
                    SpawnSystem_CalculateCylinderLength(infl);
                }
                SpawnSystem_SetCylinderMidPoint(infl);
            }
        }
    }

    // ===== t6mp 0085cf50: SpawnSystem_UpdateInfluencerBounds (server 005f7ca0) =====
    void SpawnSystem_UpdateInfluencerBounds()
    {
        for (int i = 0; i < SortedInfluencerCount; ++i)
        {
            uint infl = mem.U32(SSA(SS.sortedInfluencers) + (uint)(i * 4));
            if (mem.U8(infl + SS.IN_active) == 0 || mem.U16(infl + SS.IN_entity) == 0)
                continue;
            float c = mem.F32(infl + (uint)(SS.IN_origin + SS.g_sortAxis * 4));
            mem.F32(infl + SS.IN_bounds) = c - mem.F32(infl + SS.IN_boundingRadius);
            mem.F32(infl + SS.IN_bounds + 4) = mem.F32(infl + (uint)(SS.IN_origin + SS.g_sortAxis * 4)) + mem.F32(infl + SS.IN_boundingRadius);
            uint preset = mem.U32(infl + SS.IN_preset);
            if (mem.I32(preset + SS.PR_shape) == SS.INFLUENCER_SHAPE_CYLINDER)
            {
                if (mem.U16(infl + SS.IN_entity) != 0)
                {
                    SpawnSystem_CalculateCylinderAxis(infl);
                    SpawnSystem_CalculateCylinderLength(infl);
                }
                SpawnSystem_SetCylinderMidPoint(infl);
            }
        }
    }

    // ===== t6mp 0042e950: SpawnSystem_ClearEntityInfluencers(ent) (server 005f7bd0) =====
    // G_FreeEntity of a player / actor / vehicle / ... (eType 1, 0x10, 0xe, 6, 4, 0xc) releases the influencers attached to
    // it: one that has not expired yet only loses its entity (the handle is cleared); an influencer without a timeout or
    // an expired one is freed and leaves the sorted list.
    internal void SpawnSystem_ClearEntityInfluencers(uint ent)
    {
        if (!spawnMapped_)
            return;   // freed before SpawnSystem_Init (G_InitGame's own order): nothing to release
        if (mem.I16(ent + GE.s_eType) is not (1 or 0x10 or 0xe or 6 or 4 or 0xc))
            return;
        for (int i = 0; i < SS.MAX_INFLUENCERS; ++i)
        {
            uint infl = InfluencerAddr(i);
            ushort number = mem.U16(infl + SS.IN_entity);
            if (mem.U8(infl + SS.IN_used) == 0 || number == 0 || T6GameMemory.Ent(number - 1) != ent)
                continue;
            if (mem.I32(infl + SS.IN_expireTime) > level_time)
            {
                SpawnHandleSetEnt(infl + SS.IN_entity, 0);
            }
            else
            {
                mem.U8(infl + SS.IN_used) = 0;
                SpawnSystem_RemoveSortedInfluencer(infl);
            }
        }
    }
}
