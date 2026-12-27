using System.Runtime.InteropServices;
using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// g_spawnsystem_mp: spawn point selection for a player (UpdateSpawnPointsForPlayer and what it calls), the base weights
// and the visibility / telefrag probes. Transcribed from t6mp (addresses in each banner).
//
// PortOmitted by decision (Docs/T6SpawnSystem.md): the blackbox telemetry (BB_Print) and the demo spawn-debug stream
// (SpawnSystem_Demo_*, Demo_WriteToSpawnDebugBuffer) -- nothing the port runs reads them -- and the debug rendering
// (SpawnSystem_DebugRenderVisibilityCheck). The game-state the telemetry code also writes (clientData, the archived
// flags, influencer ids) is kept.
// ============================================================================

internal sealed partial class T6ServerGame
{
    // Demo_IsPlaying (t6mp 00510790): the port never plays demos.
    static bool SpawnDemoPlaying => false;

    // ===== t6mp 00552810: SpawnSystem_ComputePointWeights(player, point_team, influencer_team, allSpawns, noDangerCull) =====
    // (server 005f85f0) Fills sorted[point_team] with the indices of the team's points (all points when allSpawns) whose
    // weight could be computed, and returns how many of the lowest-scoring points the score culling may disable.
    int SpawnSystem_ComputePointWeights(uint player, int pointTeam, int influencerTeam, bool allSpawns, bool noDangerCull)
    {
        uint sorted = SortedArrayAddr(pointTeam);
        ref int sortedCount = ref mem.I32(sorted + SS.Sorted_count);
        sortedCount = 0;
        int pointCount = SpawnPointCount;
        bool cullingOff = false;                                       // retail's local_11 (set when culling is disabled)
        int eligible = 0, rejected = 0;
        if (!sdv.AllowCulling)
        {
            noDangerCull = true;
            cullingOff = true;
        }
        int mask = 1 << (pointTeam & 0x1f);
        bool demoPlaying = SpawnDemoPlaying;
        for (int i = 0; i < pointCount; ++i)
        {
            uint sp = SpawnPointAddr(i);
            if (!allSpawns && (mem.I32(sp + SS.SP_teamMask) & mask) == 0)
                continue;
            eligible++;
            if (demoPlaying || SpawnDebugMode == SS.SS_DEBUG_ARCHIVE_VIEW
                || SpawnSystem_ComputePointWeight(player, pointTeam, influencerTeam, sp, cullingOff | allSpawns, noDangerCull, false))
            {
                mem.I32(sorted + (uint)(sortedCount * 4)) = i;
                sortedCount++;
            }
            else
            {
                rejected++;
            }
        }
        if (sdv.AllowCulling && !allSpawns && !demoPlaying && SpawnDebugMode != SS.SS_DEBUG_ARCHIVE_VIEW)
        {
            int a = sdv.ScoreCullPercent * eligible / 100 - rejected;
            int b = eligible - rejected - sdv.ScoreCullMinPoints;
            if (b < a)
                a = b;
            return a < 1 ? 0 : a;
        }
        return 0;
    }

    // ===== t6mp 00666ac0: SpawnSystem_DisableLowestScorePoints(team, shouldDisable) (server 005f8790) =====
    // The last `shouldDisable` points of the team's sorted list (the lowest scores) are disabled until a random time in
    // [spawnsystem_score_cull_time_min, spawnsystem_score_cull_time_max) from now: G_irand(min, max) + level.time.
    void SpawnSystem_DisableLowestScorePoints(int team, int shouldDisable)
    {
        if (shouldDisable == 0)
            return;
        uint sorted = SortedArrayAddr(team);
        int count = mem.I32(sorted + SS.Sorted_count);
        for (int i = count - shouldDisable; i < count; ++i)
        {
            int index = mem.I32(sorted + (uint)(i * 4));
            int max = sdv.ScoreCullTimeMax;
            int min = sdv.ScoreCullTimeMin;
            mem.I32(SpawnPointAddr(index) + (uint)(SS.SP_scoreCullTime + team * 4)) = GscRandom.G_irand(min, max) + level_time;
        }
    }

    // ===== t6mp 0064d430: SpawnSystem_CheckDangerousPoints(ent, team, vis_teams_mask, limit, param_5) (server 005f8a10) =====
    // Walks the team's best `limit` points: a point a body would telefrag is marked dangerous (and skipped); the first
    // point that is neither dangerous nor visible to a living enemy ends the walk. Returns how many leading points were
    // dangerous (or, with param_5 and all `limit` of them dangerous, the first position a clear point was seen at).
    int SpawnSystem_CheckDangerousPoints(uint ent, int team, int visMask, int limit, bool param5)
    {
        uint sorted = SortedArrayAddr(team);
        int firstClear = mem.I32(sorted + SS.Sorted_count);
        int i = 0;
        Span<float> telefragPos = stackalloc float[3];
        Span<float> sightPos = stackalloc float[3];
        for (; ; )
        {
            int count = mem.I32(sorted + SS.Sorted_count);
            int n = limit < count ? limit : count;
            if (i >= n)
                break;
            uint sp = SpawnPointAddr(mem.I32(sorted + (uint)(i * 4)));
            if (SpawnSystem_SpotWouldTelefrag(sp, telefragPos))
            {
                mem.I32(sp + SS.SP_dangerous) = 1;
                mem.I32(sp + (uint)(SS.SP_dangerTimestamp + team * 4)) = level_time;
                i++;
                continue;
            }
            if (firstClear > i)
                firstClear = i;
            if (mem.I32(sp + SS.SP_dangerous) == 0)
            {
                Span<float> angles = [0.0f, mem.F32(sp + SS.SP_yaw), 0.0f];
                Span<float> origin = [mem.F32(sp + SS.SP_origin), mem.F32(sp + SS.SP_origin + 4), mem.F32(sp + SS.SP_origin + 8)];
                bool visible = SpawnSystem_IsSpawnPointVisible(origin, angles, visMask, ent, false, telefragPos, sightPos);
                if (!visible)
                {
                    float lx = mem.F32(sp + SS.SP_losCheckPos), ly = mem.F32(sp + SS.SP_losCheckPos + 4), lz = mem.F32(sp + SS.SP_losCheckPos + 8);
                    if (lx == 0.0f && ly == 0.0f && lz == 0.0f)
                        break;
                    Span<float> los = [lx, ly, lz];
                    if (!SpawnSystem_IsSpawnPointVisible(los, angles, visMask, ent, false, telefragPos, sightPos))
                        break;
                }
                mem.I32(sp + (uint)(SS.SP_dangerTimestamp + team * 4)) = level_time;
                mem.I32(sp + SS.SP_dangerous) = 1;
            }
            i++;
        }
        if (param5)
        {
            int count = mem.I32(sorted + SS.Sorted_count);
            int n = limit < count ? limit : count;
            if (n <= i)
                return firstClear;
        }
        return i;
    }

    // ===== t6mp 004934f0: SpawnSystem_SpotWouldTelefrag(vPos, otherPos) (server 005f88e0) =====
    // The box x +- 15, y +- 15, z .. z + 70 (ACTOR_NEAR_NODE_DIST 15, playerMaxs.z 70) over the entities whose contents
    // match 0x2800000: true when one is a player that is not dead / spectating (client.ps.pm_type < 10) or an entity of
    // eType 0xe; otherPos is that entity's origin.
    bool SpawnSystem_SpotWouldTelefrag(uint vPos, Span<float> otherPos)
    {
        float x = mem.F32(vPos), y = mem.F32(vPos + 4), z = mem.F32(vPos + 8);
        Span<float> mins = [x + -15.0f, y + -15.0f, z + 0.0f];
        Span<float> maxs = [x + 15.0f, y + 15.0f, z + 70.0f];
        foreach (int index in SV_AreaEntities(mins, maxs, 0x2800000))
        {
            uint ent = T6GameMemory.Ent(index);
            uint client = mem.U32(ent + GE.client);
            if ((client != 0 && mem.I32(client + GL.gclient_t.ps + GL.playerState_s.pm_type) < 10) || mem.I16(ent + GE.s_eType) == 0xe)
            {
                otherPos[0] = mem.F32(ent + GE.r_currentOrigin);
                otherPos[1] = mem.F32(ent + GE.r_currentOrigin + 4);
                otherPos[2] = mem.F32(ent + GE.r_currentOrigin + 8);
                return true;
            }
        }
        return false;
    }

    // ===== t6mp 00423fd0: SpawnSystem_IsSpawnPointVisible(origin, angles, vis_teams_mask, ignore_entity, render_mode_success, enemyPos, sightPos) =====
    // (server 005f90f0) Whether a living player of the teams in vis_teams_mask (not ignore_entity) within
    // spawnsystem_sight_check_max_distance (xy) has a line of sight to origin + (0, 0, spawnsystem_sight_height_offset):
    // the trace is SV_SightTracePoint (GCmSight.cs). The AngleVectors of `angles` retail computes first
    // feeds only the debug rendering and is not evaluated. render_mode_success: no trace (the debug render path).
    bool SpawnSystem_IsSpawnPointVisible(ReadOnlySpan<float> origin, ReadOnlySpan<float> angles, int visTeamsMask, uint ignoreEntity,
        bool renderModeSuccess, Span<float> enemyPos, Span<float> sightPos)
    {
        int sightHit = -1;                                                  // the cached blocking brush (+ 1) of the last trace
        float maxDist = sdv.SightCheckMaxDistance;
        float maxDistSq = (float)((double)maxDist * maxDist);            // fmul st(0), st(0); fstp dword
        float height = sdv.SightHeightOffset;
        Span<float> sight = [origin[0], origin[1], (float)((double)height + origin[2])];
        int clients = sdv.MaxClients;
        for (int i = 0; i < clients; ++i)
        {
            uint ent = T6GameMemory.Ent(i);
            uint client = mem.U32(ent + GE.client);
            if (client == 0 || ignoreEntity == ent
                || mem.I32(client + GC.sess_connected) != 2
                || mem.I32(client + GC.sess_sessionState) != 0
                || (visTeamsMask & (1 << (mem.I32(client + GC.sess_cs + GL.clientState_s.team) & 0x1f))) == 0)
                continue;
            float cx = mem.F32(client + GL.gclient_t.ps + GL.playerState_s.origin);
            float cy = mem.F32(client + GL.gclient_t.ps + GL.playerState_s.origin + 4);
            float cz = mem.F32(client + GL.gclient_t.ps + GL.playerState_s.origin + 8);
            float dy = cy - origin[1];
            float dx = cx - origin[0];
            if (dy * dy + dx * dx > maxDistSq)
                continue;
            Span<float> enemy = [cx, cy, cz + height];
            if (renderModeSuccess)
                continue;   // the debug render path (SpawnSystem_DebugRenderVisibilityCheck is PortOmitted)
            if (SV_SightTracePoint(ref sightHit, enemy, sight, new SightContext(sdv.OldVisMask ? 0x806821u : 0x807821u)))
            {
                if (!enemyPos.IsEmpty) enemy.CopyTo(enemyPos);
                if (!sightPos.IsEmpty) sight.CopyTo(sightPos);
                return true;
            }
        }
        return false;
    }

    // ===== t6mp 005e0390: SpawnSystem_UpdateSpawnPointsForPlayer(ent, point_team, influencer_team, vis_teams_mask, param_5) =====
    // (server 005f8b90) Scores the team's points for the influencers aimed at influencer_team, sorts the indices by that
    // score (descending, introsort), applies the score culling, takes the best 20 and checks them for danger; when no
    // clear point exists the rules relax (non-team spawns, then no danger culling). Returns the position in the sorted
    // list of the chosen point (0 when none is acceptable). param_5: no archiving (ent is also then not recorded).
    internal int SpawnSystem_UpdateSpawnPointsForPlayer(uint ent, int pointTeam, int influencerTeam, int visTeamsMask, bool param5)
    {
        bool noDangerCull = false;
        if (ent != 0 && !param5)
        {
            int entNum = mem.I32(ent + GE.s_number);
            if (SSB(SS.demoRecordingEnabled) != 0)
                SSI(SS.demoClientBufferPos + entNum * 4) = 0;
            SpawnSystem_ArchiveInfluencersPrepData(ent, false);   // t6mp inlines it at 005e03ac..005e0407
        }
        bool allSpawns = false;
        uint sorted = SortedArrayAddr(pointTeam);
        int limit, found;
        for (; ; )
        {
            int weightsCulled = SpawnSystem_ComputePointWeights(ent, pointTeam, influencerTeam, allSpawns, noDangerCull);
            int count = mem.I32(sorted + SS.Sorted_count);
            Span<int> indices = MemoryMarshal.Cast<byte, int>(mem.Bytes(sorted, SS.Sorted_count));
            MsvcSort.Sort(indices, 0, count, count, new SpawnPointScoreLess(mem, pointTeam));   // 0048fec0(first, last, ideal, team)
            if (sdv.AllowCulling)
                SpawnSystem_DisableLowestScorePoints(pointTeam, weightsCulled);
            limit = mem.I32(sorted + SS.Sorted_count);
            if (limit > 0x14)
                limit = 0x14;
            found = 0;
            bool done;
            if (!noDangerCull && limit <= 0)
            {
                done = false;                                               // 005e04a6 jle 005e04e2
            }
            else
            {
                if (!noDangerCull)
                {
                    bool dangerParam5 = !(sdv.AllowNonTeamSpawns && !allSpawns);
                    found = SpawnSystem_CheckDangerousPoints(ent, pointTeam, visTeamsMask, limit, dangerParam5);
                }
                done = found < limit;                                       // 005e04de cmp edi, ebx / jl
            }
            if (done)
                break;
            if (sdv.AllowNonTeamSpawns && !allSpawns)                       // 005e04e2
            {
                allSpawns = true;
                continue;
            }
            if (noDangerCull)                                               // 005e0509
                break;
            noDangerCull = true;
        }

        if (ent != 0 && !param5)
        {
            SpawnSystem_ArchiveInfluencers(ent, pointTeam, influencerTeam);
            if (sdv.BadspawnForceRecord)
            {
                int entNum = mem.I32(ent + GE.s_number);
                uint cd = ClientDataAddr(entNum);
                int pick = found >= limit ? 0 : found;                         // ((limit <= found) - 1) & found
                mem.I32(cd + SS.CD_lastSpawnId) = mem.I32(sorted + (uint)(pick * 4));
                // BB_Print "mpspawnbadspawns", the demo bookmark and SpawnSystem_DemoBadSpawn: telemetry (PortOmitted)
                mem.U8(cd + SS.CD_clientPosDataArchived) = 1;                   // SpawnSystem_ArchiveClientPosData's flag
            }
        }
        return found >= limit ? 0 : found;
    }

    // ===== t6mp 005e03ac..005e0407: SpawnSystem_ArchiveInfluencersPrepData(ent, bManualSpawn) (server 005f5ac0) =====
    // A connected client: the spawn points are archived once; a new spawn instance (id, time, flags 0 or 8 for a manual
    // spawn, positions not yet archived) is opened in the client's SpawnClientData. The BB_Print records are telemetry.
    void SpawnSystem_ArchiveInfluencersPrepData(uint ent, bool manualSpawn)
    {
        uint client = mem.U32(ent + GE.client);
        if (mem.I32(client + GC.sess_connected) != 2)
            return;
        int entNum = mem.I32(ent + GE.s_number);
        if (SSB(SS.spawnPointsArchived) == 0)
            SSB(SS.spawnPointsArchived) = 1;
        SSI(SS.spawnInstanceCount) += 1;
        uint cd = ClientDataAddr(entNum);
        mem.I32(cd + SS.CD_lastSpawnInstanceId) = SSI(SS.spawnInstanceCount);
        mem.I32(cd + SS.CD_lastSpawnTime) = level_time;
        mem.I32(cd + SS.CD_flags) = 0;
        mem.U8(cd + SS.CD_clientPosDataArchived) = 0;
        if (manualSpawn)
            mem.I32(cd + SS.CD_flags) = 8;
    }

    // ===== t6mp 0085c660: SpawnSystem_ArchiveInfluencers(ent, point_team, influencer_team) (server 005f51d0) =====
    // The game-state half of the spawn archive: the other clients' positions into clientsPosArchive[ent], the client's
    // SpawnClientData counters, each live influencer's instance id (+ archived flag), and -- for the points in the sorted
    // list -- the influence pass that refreshes every influencer's lastScore and clears point.dangerous (a point inside its
    // low-score cull window is weighted -88888 instead). The BB_Print and demo records are telemetry (PortOmitted).
    void SpawnSystem_ArchiveInfluencers(uint ent, int pointTeam, int influencerTeam)
    {
        uint client = mem.U32(ent + GE.client);
        if (mem.I32(client + GC.sess_connected) != 2)
            return;
        int entNum = mem.I32(ent + GE.s_number);
        int clientCount = 0;
        int maxclients = level_maxclients;
        for (int i = 0; i < maxclients; ++i)
        {
            uint other = T6GameMemory.Client(i);
            uint pd = SSA(SS.ClientsPosArchive + entNum * 18 * SS.PosDataStride + i * SS.PosDataStride);
            if (mem.I32(other + GC.sess_connected) == 2
                && mem.I32(other + GC.sess_cs + GL.clientState_s.team) != 9
                && mem.I32(other + GC.sess_sessionState) == 0 && i != entNum)
            {
                mem.U8(pd + SS.PD_active) = 1;
                mem.F32(pd + SS.PD_origin) = mem.F32(other + GL.gclient_t.ps + GL.playerState_s.origin);
                mem.F32(pd + SS.PD_origin + 4) = mem.F32(other + GL.gclient_t.ps + GL.playerState_s.origin + 4);
                mem.F32(pd + SS.PD_origin + 8) = mem.F32(other + GL.gclient_t.ps + GL.playerState_s.origin + 8);
                mem.F32(pd + SS.PD_yaw) = mem.F32(other + GL.gclient_t.ps + GL.playerState_s.viewangles + 4);
                mem.I32(pd + SS.PD_team) = mem.I32(other + GC.sess_cs + GL.clientState_s.team);
                clientCount++;
            }
            else
            {
                mem.U8(pd + SS.PD_active) = 0;
            }
        }
        uint cd = ClientDataAddr(entNum);
        mem.I32(cd + SS.CD_pointTeam) = pointTeam;
        mem.I32(cd + SS.CD_influencerTeam) = influencerTeam;
        mem.I32(cd + SS.CD_numInfluencers) = SortedInfluencerCount;
        mem.I32(cd + SS.CD_numPresets) = SSI(SS.influencerPresetCount);
        mem.I32(cd + SS.CD_numSpawnPoints) = mem.I32(SortedArrayAddr(pointTeam) + SS.Sorted_count);
        mem.I32(cd + SS.CD_numClients) = clientCount;

        int mask = 1 << (influencerTeam & 0x1f);
        int time = level_time;
        for (int i = 0; i < SortedInfluencerCount; ++i)
        {
            uint infl = mem.U32(SSA(SS.sortedInfluencers) + (uint)(i * 4));
            if (mem.U8(infl + SS.IN_active) != 0 && (mem.I32(infl + SS.IN_teamMask) & mask) != 0 && mem.I32(infl + SS.IN_disableTime) < time)
            {
                SSI(SS.influencerInstanceCount) += 1;
                mem.I32(infl + SS.IN_influencerInstanceId) = SSI(SS.influencerInstanceCount);
                mem.U8(infl + SS.IN_archived) = 1;
            }
        }

        uint sorted = SortedArrayAddr(pointTeam);
        for (int i = 0; i < mem.I32(sorted + SS.Sorted_count); ++i)
        {
            uint sp = SpawnPointAddr(mem.I32(sorted + (uint)(i * 4)));
            if (sdv.AllowCulling)
            {
                int cullTime = mem.I32(sp + (uint)(SS.SP_scoreCullTime + pointTeam * 4));
                if (cullTime <= sdv.ScoreCullTimeMax + time && cullTime > time)
                {
                    mem.F32(sp + (uint)(SS.SP_weight + pointTeam * 4)) = -88888.0f;
                    continue;
                }
            }
            SpawnInfluenceSums sums = default;
            SpawnInfluencePass(ent, pointTeam, influencerTeam, sp, true, ref sums);
        }
        PortOmitted(0x0085c660, "SpawnSystem_ArchiveInfluencers BB_Print / demo records", "blackbox telemetry and the demo spawn-debug stream are not ported");
    }

    // ===== t6mp 006d00e0: SpawnSystem_SetPointsBaseWeight(teammask, objective_position, angle, score) (server 005f6a70) =====
    // Every spawn point whose facing is within `angle` degrees of the direction to the objective gets `score` as its
    // base weight for the masked teams, the others 0. The threshold is cosf(angle * DEG2RAD) (the CRT's SSE2 cosf); the
    // facing is the entity's AngleVectors forward (a spawn point backed by an entity) or (cos yaw, sin yaw, 0).
    internal void SpawnSystem_SetPointsBaseWeight(int teammask, ReadOnlySpan<float> objective, float angle, float score)
    {
        if (teammask == 0)
            teammask = -1;
        float threshold = SpawnLibm.cosf(angle * 0.017453292f);          // 006d00f0..006d00fe
        Span<float> forward = stackalloc float[3];
        for (int i = 0; i < SpawnPointCount; ++i)
        {
            uint sp = SpawnPointAddr(i);
            int entNum = mem.I32(sp + SS.SP_entNum);
            if (entNum >= 0)
            {
                uint ent = T6GameMemory.Ent(entNum);
                ReadOnlySpan<float> a = [mem.F32(ent + GE.r_currentAngles), mem.F32(ent + GE.r_currentAngles + 4), mem.F32(ent + GE.r_currentAngles + 8)];
                GscVmMath.AngleVectors(a, forward, default, default);
            }
            else
            {
                // 0051b5c0: (cos, sin) of yaw * DEG2RAD (fsincos of the float), z 0
                float rad = mem.F32(sp + SS.SP_yaw) * 0.017453292f;
                (float s, float c) = ((float)Math.Sin(rad), (float)Math.Cos(rad));   // fsincos of the float
                forward[0] = c;
                forward[1] = s;
                forward[2] = 0.0f;
            }
            float dx = objective[0] - mem.F32(sp + SS.SP_origin);
            float dy = objective[1] - mem.F32(sp + SS.SP_origin + 4);
            float dz = objective[2] - mem.F32(sp + SS.SP_origin + 8);
            float len = MathF.Sqrt(dy * dy + dx * dx + dz * dz);
            if (-len >= 0.0f)
                len = 1.0f;
            float inv = 1.0f / len;
            float dot = dy * inv * forward[1];
            dot += dx * inv * forward[0];
            dot += dz * inv * forward[2];
            float value = dot < threshold || float.IsNaN(dot) || float.IsNaN(threshold) ? 0.0f : score;
            uint bit = 1;
            for (int t = 0; t < 9; ++t)
            {
                if (((uint)teammask & bit) != 0)
                    mem.F32(sp + (uint)(SS.SP_baseWeight + t * 4)) = value;
                bit = (bit << 1) | (bit >> 31);
            }
        }
    }
}
