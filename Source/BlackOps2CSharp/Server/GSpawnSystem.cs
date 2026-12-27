using System.Runtime.InteropServices;
using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// g_spawnsystem_mp (Docs/T6SpawnSystem.md): the spawn point / influencer system, transcribed from t6mp; the dedicated
// server's recovered g_spawnsystem_mp.cpp (server 005f4a40..005fb590) names every function and its callees, t6mp's bodies
// decide the instruction order (float rounding, the x87 sections). Every function carries `t6mp XXXXXXXX (server YYYYYYYY)`.
//
// The whole state is the SpawnSystem_t block in the game memory (GSpawnSystemLayout.cs). Pointers inside it are game
// addresses (SpawnInfluencer.preset, sortedInfluencers[]).
//
// Not in this file: the sorts (GSpawnSort.cs), the influence maths (GSpawnInfluence.cs), the entity-bound influencer
// updates (GSpawnInfluencerEnt.cs), the builtins (GSpawnBuiltins.cs). Decisions recorded in Docs/T6SpawnSystem.md:
// the demo spawn-debug stream (SpawnSystem_Demo_*, Demo_WriteToSpawnDebugBuffer) and the blackbox telemetry
// (BB_Print, SpawnSystem_Archive*'s byte records) are PortOmitted: nothing the port runs reads them.
// ============================================================================

internal sealed partial class T6ServerGame
{
    // ---- SpawnSystem_t access ----

    static uint SSA(int offset) => SS.Base + (uint)offset;
    ref int SSI(int offset) => ref mem.I32(SS.Base + (uint)offset);
    ref uint SSU(int offset) => ref mem.U32(SS.Base + (uint)offset);
    ref float SSF(int offset) => ref mem.F32(SS.Base + (uint)offset);
    ref byte SSB(int offset) => ref mem.U8(SS.Base + (uint)offset);

    static uint SpawnPointAddr(int index) => SS.Base + (uint)(SS.SpawnPoints + index * SS.SpawnPointStride);
    static uint SortedArrayAddr(int team) => SS.Base + (uint)(team * SS.SortedStride);
    static uint InfluencerAddr(int index) => SS.Base + (uint)(SS.Influencers + index * SS.InfluencerStride);
    static uint PresetAddr(int index) => SS.Base + (uint)(SS.Presets + index * SS.PresetStride);
    static uint ClientDataAddr(int clientNum) => SS.Base + (uint)(SS.ClientData + clientNum * SS.ClientDataStride);

    ref int SpawnPointCount => ref SSI(SS.spawnPointCount);
    ref int SortedInfluencerCount => ref SSI(SS.sortedInfluencerCount);
    ref int SpawnDebugMode => ref SSI(SS.debugMode);

    // ---- dvars (t6mp keeps the dvar_t pointers at 02431210..02431264 / 02477aa4..02477adc; the port finds them by name) ----

    sealed class SpawnDvars(T6ServerGame g)
    {
        bool B(string n) => g.SpawnTestDvars is { } t ? t[n] != 0 : g.DvarBool(n);
        int I(string n) => g.SpawnTestDvars is { } t ? (int)t[n] : g.DvarInt(n);
        float F(string n) => g.SpawnTestDvars is { } t ? (float)t[n] : g.DvarFloat(n);
        public int MaxClients => I("com_maxclients");
        public int BadspawnDamageDelay => I("spawnsystem_badspawn_damage_delay");
        public int BadspawnAggressionDelay => I("spawnsystem_badspawn_aggression_delay");
        // t6mp global -> dvar (RegisterDvars 0067fca0..0068019d): 02431214 allow_culling, 02431224 enemy_influencer_stacking,
        // 02431220 sight_check_max_distance, 02431230 score_cull_min_points, 02431234 demo_max_written,
        // 02431238 allow_non_team_spawns, 0243123c debug, 0243124c debug_visibility, 02431254 badspawn_force_record,
        // 0243125c score_cull_time_max, 02431260 badspawn_aggression_delay, 02431264 friend_influencer_stacking,
        // 0243121c score_cull_time_min, 0243122c demo_enable_parsing, 02477ab0 score_cull_percent,
        // 02477ab4 weapon_influencer_update_interval, 02477ab8 weapon_influencer_min_length,
        // 02477aa8 weapon_influencer_push_through, 02477ac4 old_vis_mask, 02477ac8 enemy_spawned_influencer_stacking,
        // 02477acc danger_time, 02477ad4 weapon_influencer_sight_check, 02477adc sight_height_offset,
        // 02477ac0 badspawn_damage_delay.
        public bool AllowCulling => B("spawnsystem_allow_culling");
        public bool FriendStacking => B("spawnsystem_friend_influencer_stacking");
        public bool EnemyStacking => B("spawnsystem_enemy_influencer_stacking");
        public bool EnemySpawnedStacking => B("spawnsystem_enemy_spawned_influencer_stacking");
        public bool AllowNonTeamSpawns => B("spawnsystem_allow_non_team_spawns");
        public int DangerTime => I("spawnsystem_danger_time");
        public int ScoreCullTimeMax => I("spawnsystem_score_cull_time_max");
        public int ScoreCullTimeMin => I("spawnsystem_score_cull_time_min");
        public int ScoreCullPercent => I("spawnsystem_score_cull_percent");
        public int ScoreCullMinPoints => I("spawnsystem_score_cull_min_points");
        public bool BadspawnForceRecord => B("spawnsystem_badspawn_force_record");
        public bool OldVisMask => B("spawnsystem_old_vis_mask");
        public float SightCheckMaxDistance => F("spawnsystem_sight_check_max_distance");
        public float SightHeightOffset => F("spawnsystem_sight_height_offset");
        public int DemoMaxWritten => I("spawnsystem_demo_max_written");
        public bool WeaponInfluencerSightCheck => B("spawnsystem_weapon_influencer_sight_check");
        public int WeaponInfluencerUpdateInterval => I("spawnsystem_weapon_influencer_update_interval");
        public float WeaponInfluencerMinLength => F("spawnsystem_weapon_influencer_min_length");
        public float WeaponInfluencerPushThrough => F("spawnsystem_weapon_influencer_push_through");
    }

    /// <summary>Test seam (GSpawnTests.cs): dvar values the spawn system reads instead of the dvar system.</summary>
    internal Dictionary<string, double>? SpawnTestDvars;

    SpawnDvars? spawnDvars_;
    SpawnDvars sdv => spawnDvars_ ??= new SpawnDvars(this);

    // ---- SpawnSystem_Init (the one hook G2's G_InitGame calls) ----

    static readonly object s_spawnGate = new();
    static bool s_spawnBuiltinsRegistered;
    bool spawnMapped_;

    // ===== t6mp 0067ef70: SpawnSystem_Init(bool restart) (server 005f65a0) =====
    // restart is G_InitGame's third argument == 1: the spawn points and influencers are cleared and spawnPointIdShift
    // moves on by 1000, the presets, counters and per-client data survive.
    public void SpawnSystem_Init(bool restart)
    {
        if (!spawnMapped_)
        {
            mem.MapGlobal(SS.Base, SS.Size, "spawnSystem (SpawnSystem_t)");
            spawnMapped_ = true;
        }
        lock (s_spawnGate)
        {
            if (!s_spawnBuiltinsRegistered)
            {
                s_spawnBuiltinsRegistered = true;
                RegisterSpawnSystemBuiltins();
            }
        }

        SpawnPointCount = 0;                                                               // 0067ef7e 0243c4d0
        SortedInfluencerCount = 0;                                                         // 0067ef84 0244999c
        SSI(SS.lastInfluencerSortTime) = 0;                                                // 0067ef8a 024499a0
        SSB(SS.spawnPointsArchived) = 0;                                                   // 0067ef90 0243c4d4
        SpawnDebugMode = SS.SS_DEBUG_OFF;                                                  // 0067ef96 024499a4
        mem.Clear(SpawnPointAddr(0), 0x9600);                                              // 0067ef9c memset(02432ed0, 0, 0x9600)
        mem.Clear(InfluencerAddr(0), 0x9080);                                              // 0067efac memset(024404dc, 0, 0x9080)
        mem.Clear(SSA(SS.sortedInfluencers), 0x440);                                       // 0067efbc
        mem.Clear(SSA(SS.demoClientBuffer), 180000);                                       // 0067efcc
        mem.Clear(SSA(SS.demoClientBufferPos), 0x48);                                      // 0067efd9
        SSB(SS.demoRecordingEnabled) = (byte)(sdv.DemoMaxWritten > 0 ? 1 : 0);             // 0067efe4..0067eff1
        SSI(SS.demoBytesWritten) = 0;                                                      // 0067eff7
        if (!restart)
        {
            SSI(SS.lastSpawnPointId) = 0;                                                  // 0067f014..0067f026
            SSI(SS.spawnPointIdShift) = 0;
            SSI(SS.spawnInstanceCount) = 0;
            SSI(SS.influencerInstanceCount) = 0;
            SSI(SS.influencerPresetCount) = 0;
            mem.Clear(PresetAddr(0), 0x4000);                                              // 0067f02c
            for (int i = 0; i < SS.MAX_PRESETS; ++i)                                       // 0067f034..0067f04e
                mem.I32(PresetAddr(i) + SS.PR_type) = SS.INFLUENCER_TYPE_UNUSED;
            mem.Clear(ClientDataAddr(0), 0x318);                                           // 0067f05b
            return;
        }
        SSI(SS.spawnPointIdShift) += 0x3e8;                                                // 0067f065
    }

    // ===== t6mp 005c13e0: GScr_ClearSpawnPoints (server 005e7f70) =====
    void GScr_ClearSpawnPoints()
    {
        SpawnPointCount = 0;
        mem.Clear(SpawnPointAddr(0), 0x9600);
        SSI(SS.spawnPointIdShift) += 0x3e8;
        SSB(SS.spawnPointsArchived) = 0;
    }

    // ===== t6mp 00641d00: SpawnSystem_AddPoint(team, ent) (server 005f6850) =====
    // An entity already in the list only gains the team bit; a new one needs room (199 points at most: the check is
    // `count + 1 < 200`), takes the entity's origin (+ g_legacySpawnPointRaiseHeight on z) and yaw, zero weights, and the
    // losCheckPos of the first entity (by number) whose targetname is the spawn point's target.
    internal bool SpawnSystem_AddPoint(int team, uint ent)
    {
        int count = SpawnPointCount;
        int entNum = mem.I32(ent + GE.s_number);
        int index = -1;
        for (int i = 0; i < count; ++i)
        {
            if (mem.I32(SpawnPointAddr(i) + SS.SP_entNum) == entNum)
            {
                index = i;
                break;
            }
        }
        if (index == -1)
        {
            if (count + 1 >= SS.MAX_SPAWN_POINTS)
                return false;
            uint sp = SpawnPointAddr(count);
            mem.F32(sp + SS.SP_origin) = mem.F32(ent + GE.r_currentOrigin);
            mem.F32(sp + SS.SP_origin + 4) = mem.F32(ent + GE.r_currentOrigin + 4);
            mem.F32(sp + SS.SP_origin + 8) = mem.F32(ent + GE.r_currentOrigin + 8);
            mem.F32(sp + SS.SP_yaw) = mem.F32(ent + GE.r_currentAngles + 4);
            mem.F32(sp + SS.SP_origin + 8) += SS.g_legacySpawnPointRaiseHeight;             // 00641d93
            mem.I32(sp + SS.SP_entNum) = entNum;
            mem.Clear(sp + SS.SP_weight, 9 * 4);
            mem.Clear(sp + SS.SP_baseWeight, 9 * 4);
            mem.I32(sp + SS.SP_teamMask) = 0;
            // 00641e11..00641e5d: losCheckPos = (c82934, c82938, c8293c) = vec3_origin
            mem.F32(sp + SS.SP_losCheckPos) = 0.0f;
            mem.F32(sp + SS.SP_losCheckPos + 4) = 0.0f;
            mem.F32(sp + SS.SP_losCheckPos + 8) = 0.0f;
            if (mem.U16(ent + GE.target) != 0)
            {
                // 006597f0: the first entity below level.num_entities whose targetname equals the target
                uint other = G_FindEntityByTargetname(mem.U16(ent + GE.target));
                if (other != 0)
                {
                    mem.F32(sp + SS.SP_losCheckPos) = mem.F32(other + GE.r_currentOrigin);
                    mem.F32(sp + SS.SP_losCheckPos + 4) = mem.F32(other + GE.r_currentOrigin + 4);
                    mem.F32(sp + SS.SP_losCheckPos + 8) = mem.F32(other + GE.r_currentOrigin + 8);
                }
            }
            index = count;
            SpawnPointCount = count + 1;
        }
        mem.I32(SpawnPointAddr(index) + SS.SP_teamMask) |= 1 << (team & 0x1f);
        return true;
    }

    // ===== t6mp 006597f0: the entity whose targetname is `name` (first by number below level.num_entities), or 0 =====
    uint G_FindEntityByTargetname(ushort name)
    {
        for (int i = 0; i < level_num_entities; ++i)
        {
            uint ent = T6GameMemory.Ent(i);
            if (mem.U16(ent + GE.targetname) == name)
                return ent;
        }
        return 0;
    }

    // ===== t6mp 00647b90: SpawnSystem_SortPoints (server 005f4a40) =====
    // std::_Sort over the spawn points on origin[g_sortAxis] (compare_spawnpoint_sort), then the ids 0..count-1 and
    // lastSpawnPointId advanced by the count.
    internal void SpawnSystem_SortPoints()
    {
        int count = SpawnPointCount;
        Span<SpawnPointRec> points = MemoryMarshal.Cast<byte, SpawnPointRec>(mem.Bytes(SpawnPointAddr(0), SS.MAX_SPAWN_POINTS * SS.SpawnPointStride));
        MsvcSort.Sort(points, 0, count, count, new SpawnPointLess());
        for (int i = 0; i < count; ++i)
        {
            mem.I32(SpawnPointAddr(i) + SS.SP_id) = i;
            SSI(SS.lastSpawnPointId) += 1;
        }
    }

    // ===== t6mp 005777b0: SpawnSystem_ClearPointsBaseWeight(teammask) (server 005f6a20) =====
    internal void SpawnSystem_ClearPointsBaseWeight(int teammask)
    {
        if (teammask == 0)
            teammask = -1;
        for (int i = 0; i < SpawnPointCount; ++i)
        {
            uint bit = 1;
            for (int t = 0; t < 9; ++t)
            {
                if (((uint)teammask & bit) != 0)
                    mem.F32(SpawnPointAddr(i) + (uint)(SS.SP_baseWeight + t * 4)) = 0.0f;
                bit = (bit << 1) | (bit >> 31);   // rol 1
            }
        }
    }

    // ===== t6mp 006d00e0: SpawnSystem_SetPointsBaseWeight(teammask, objective_position, angle, score) (server 005f6a70) =====
    // Implemented in GSpawnInfluence.cs (x87 sin / cos sections).

    // ===== presets =====

    // ===== t6mp 004bc350: SpawnSystem_FindPreset (server 005f7410) =====
    // The first preset equal in type, shape, originalLength, radius, score, score_curve and description (float equality:
    // a NaN never matches); 0 when none.
    uint SpawnSystem_FindPreset(int type, int shape, float length, float radius, float score, int scoreCurve, ReadOnlySpan<byte> description)
    {
        int n = SSI(SS.influencerPresetCount);
        for (int i = 0; i < n; ++i)
        {
            uint p = PresetAddr(i);
            if (mem.I32(p + SS.PR_type) == type && mem.I32(p + SS.PR_shape) == shape
                && mem.F32(p + SS.PR_originalLength) == length && mem.F32(p + SS.PR_radius) == radius
                && mem.F32(p + SS.PR_score) == score && mem.I32(p + SS.PR_score_curve) == scoreCurve
                && I_strcmp(description, mem.Bytes(p + SS.PR_description, 32)) == 0)
                return p;
        }
        return 0;
    }

    /// <summary>I_strcmp (t6mp 00555a80): the bytes up to the NUL, case sensitive; null reads as the empty string only where
    /// retail would not fault (a null description is stored as 32 zero bytes by SetPresetData).</summary>
    static int I_strcmp(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        for (int i = 0; ; ++i)
        {
            int x = i < a.Length ? a[i] : 0, y = i < b.Length ? b[i] : 0;
            if (x != y)
                return x < y ? -1 : 1;
            if (x == 0)
                return 0;
        }
    }

    // ===== t6mp 00457dc0: SpawnSystem_SetPresetData(influencerIndex, type, shape, length, radius, score, curve, description) =====
    // (server 005f74a0) The matching preset, else a new one (index = influencerPresetCount++): the description copied with
    // I_strncpyz(32) (a null description is 32 zero bytes); a score below -10000 is scaled by 0.001 and marks the preset
    // dangerous. BB_Print and the demo stream record the new preset (PortOmitted).
    uint SpawnSystem_SetPresetData(int influencerIndex, int type, int shape, float length, float radius, float score, int scoreCurve, byte[]? description)
    {
        uint found = SpawnSystem_FindPreset(type, shape, length, radius, score, scoreCurve, description ?? default);
        if (found != 0)
            return found;
        int index = SSI(SS.influencerPresetCount);
        SSI(SS.influencerPresetCount) = index + 1;
        uint p = PresetAddr(index);
        mem.F32(p + SS.PR_score) = score;           // 00457e35
        mem.F32(p + SS.PR_radius) = radius;         // 00457e40
        mem.I32(p + SS.PR_index) = index;           // 00457e4b
        mem.I32(p + SS.PR_type) = type;
        mem.I32(p + SS.PR_shape) = shape;
        mem.F32(p + SS.PR_originalLength) = length; // 00457e54 (xmm0 = [esp+0x54])
        mem.I32(p + SS.PR_score_curve) = scoreCurve;
        if (description != null)
            GscQShared.I_strncpyz(mem.Bytes(p + SS.PR_description, 32), description, 32);
        else
            mem.Clear(p + SS.PR_description, 32);
        float s = mem.F32(p + SS.PR_score);
        if (-10000.0f > s)                                                               // 00457e92 comiss c454f0, 0457e8a
        {
            mem.F32(p + SS.PR_score) = s * 0.001f;                                       // c5693c
            mem.I32(p + SS.PR_markDangerous) = 1;
        }
        PortOmitted(0x00457eab, "SpawnSystem_SetPresetData BB_Print / demo preset record", "blackbox telemetry and the demo spawn-debug stream are not ported");
        return p;
    }
}
