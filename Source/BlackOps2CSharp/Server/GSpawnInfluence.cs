using System.Runtime.InteropServices;
using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// g_spawnsystem_mp: the influence maths and the spawn point selection (SpawnSystem_ComputePointWeight(s), the dangerous
// point checks, UpdateSpawnPointsForPlayer). Transcribed from t6mp (addresses in each banner); where the recovered
// server source and t6mp differ, t6mp decides:
//   * the influence curves return on the x87 stack (53-bit precision in this port's convention, see
//     Docs/T6GscVmContract.md): InfluenceWeight is computed in double and every caller stores it as float (fstp dword);
//   * SetPointsBaseWeight takes the cone threshold from the CRT's SSE2 cosf (SpawnLibm.cosf) and the point's facing from
//     AngleVectors / the yaw's (cos, sin, 0).
// ============================================================================

internal sealed partial class T6ServerGame
{
    // ===== t6mp 00429400: SpawnSystem_InfluenceWeight(curve, radius_sq, distance_sq, score) (server 005f7e90) =====
    // t = sqrtss((1 / radius_sq) * distance_sq), stored as float; then in x87 (double) arithmetic:
    //   LINEAR (1)  (1 - t) * score       STEEP (2)  (1 - t) * (score * (1 - t))
    //   INVERSE_LINEAR (3)  t * score     NEGATIVE_TO_POSITIVE (4)  (t + t - 1) * score
    // any other curve (including CONSTANT 0) the raw score.
    static double SpawnSystem_InfluenceWeight(int curve, float radiusSq, float distanceSq, float score)
    {
        float t = MathF.Sqrt((1.0f / radiusSq) * distanceSq);
        switch (curve)
        {
            case SS.INFLUENCER_SC_LINEAR:
                return (1.0 - t) * score;
            case SS.INFLUENCER_SC_STEEP:
            {
                double u = 1.0 - t;
                return u * ((double)score * u);
            }
            case SS.INFLUENCER_SC_INVERSE_LINEAR:
                return (double)t * score;
            case SS.INFLUENCER_SC_NEGATIVE_TO_POSITIVE:
                return ((double)t + t - 1.0) * score;
            default:
                return score;
        }
    }

    // ===== t6mp 0085cb61..0085cc05: the curves inside ArchiveInfluencers' influence pass =====
    // The recording pass (ArchiveInfluencers, 0085c660) repeats the influence maths inline in SSE single precision: the
    // same curves as InfluenceWeight but every step rounded to float (the x87 version above keeps 53 bits between the
    // steps), so the lastScore it leaves in an influencer can differ from the one ComputePointWeight left by an ulp.
    static float SpawnSystem_InfluenceWeightSse(int curve, float radiusSq, float distanceSq, float score)
    {
        float t = MathF.Sqrt((1.0f / radiusSq) * distanceSq);
        switch (curve)
        {
            case SS.INFLUENCER_SC_LINEAR:
                return (1.0f - t) * score;
            case SS.INFLUENCER_SC_STEEP:
            {
                float u = 1.0f - t;
                return u * score * u;
            }
            case SS.INFLUENCER_SC_INVERSE_LINEAR:
                return t * score;
            case SS.INFLUENCER_SC_NEGATIVE_TO_POSITIVE:
                return (t * 2.0f - 1.0f) * score;
            default:
                return score;
        }
    }

    // ===== t6mp 006611b0: SpawnSystem_ComputeSphereInfluence(influencer, point) (server 005f7f20) =====
    double SpawnSystem_ComputeSphereInfluence(uint influencer, uint point, bool sse = false)
    {
        float dx = mem.F32(point + SS.SP_origin) - mem.F32(influencer + SS.IN_origin);
        float dy = mem.F32(point + SS.SP_origin + 4) - mem.F32(influencer + SS.IN_origin + 4);
        float dz = mem.F32(point + SS.SP_origin + 8) - mem.F32(influencer + SS.IN_origin + 8);
        uint preset = mem.U32(influencer + SS.IN_preset);
        float dist = dy * dy + dx * dx;
        dist += dz * dz;
        float radius = mem.F32(preset + SS.PR_radius);
        float radiusSq = radius * radius;
        if (radiusSq > dist)
            return sse ? SpawnSystem_InfluenceWeightSse(mem.I32(preset + SS.PR_score_curve), radiusSq, dist, mem.F32(preset + SS.PR_score))
                       : SpawnSystem_InfluenceWeight(mem.I32(preset + SS.PR_score_curve), radiusSq, dist, mem.F32(preset + SS.PR_score));
        return 0.0;
    }

    // ===== t6mp 005062b0: SpawnSystem_ComputeCylinderInfluence(influencer, point) (server 005f7ff0) =====
    double SpawnSystem_ComputeCylinderInfluence(uint influencer, uint point, bool sse = false)
    {
        float ux = mem.F32(influencer + SS.IN_up), uy = mem.F32(influencer + SS.IN_up + 4), uz = mem.F32(influencer + SS.IN_up + 8);
        float dx = mem.F32(point + SS.SP_origin) - mem.F32(influencer + SS.IN_midPoint);
        float dy = mem.F32(point + SS.SP_origin + 4) - mem.F32(influencer + SS.IN_midPoint + 4);
        float dz = mem.F32(point + SS.SP_origin + 8) - mem.F32(influencer + SS.IN_midPoint + 8);
        float len = MathF.Sqrt(ux * ux + uy * uy + uz * uz);
        if (-len >= 0.0f)
            len = 1.0f;
        float inv = 1.0f / len;
        float proj = uy * inv * dy;
        proj += ux * inv * dx;
        proj += uz * inv * dz;
        proj = MathF.Abs(proj);
        float halfLength = mem.F32(influencer + SS.IN_length) * 0.5f;
        if (halfLength > proj)
        {
            uint preset = mem.U32(influencer + SS.IN_preset);
            float dist = dy * dy + dx * dx;
            dist += dz * dz;
            dist -= proj * proj;
            float radius = mem.F32(preset + SS.PR_radius);
            float radiusSq = radius * radius;
            if (radiusSq > dist)
                return sse ? SpawnSystem_InfluenceWeightSse(mem.I32(preset + SS.PR_score_curve), radiusSq, dist, mem.F32(preset + SS.PR_score))
                           : SpawnSystem_InfluenceWeight(mem.I32(preset + SS.PR_score_curve), radiusSq, dist, mem.F32(preset + SS.PR_score));
        }
        return 0.0;
    }

    /// <summary>The per-point accumulators of ComputePointWeight's influencer loop (retail's local_24[9], local_40, local_3c,
    /// local_38).</summary>
    struct SpawnInfluenceSums
    {
        public InlineSums9 byType;
        public float friendMax, enemyMin, spawnedMin;
    }

    [System.Runtime.CompilerServices.InlineArray(9)]
    struct InlineSums9
    {
        float e0;
    }

    // ===== t6mp 0063c940: SpawnSystem_ComputePointWeight(ent, point_team, influencer_team, point, param_5, param_6, record) =====
    // (server 005f8150) With spawnsystem_allow_culling: a point found dangerous within spawnsystem_danger_time (unless
    // param_6) is marked dangerous and weighted -99999; a point inside its low-score cull window (unless param_5) is
    // weighted -88888; both return false. Then the sorted influencers (ascending bounds.v[0] on the sort axis) that are
    // active, aimed at influencer_team and not disabled add their influence: the point's weight = baseWeight + the
    // per-type sums + the stacked-player extremes. `record` (param_7) only refreshes each influencer's lastScore.
    bool SpawnSystem_ComputePointWeight(uint player, int pointTeam, int influencerTeam, uint point, bool param5, bool param6, bool record)
    {
        int time = level_time;
        if (sdv.AllowCulling)
        {
            if (!param6)
            {
                int dangerTs = mem.I32(point + (uint)(SS.SP_dangerTimestamp + pointTeam * 4));
                if (dangerTs <= time && time - sdv.DangerTime <= dangerTs)
                {
                    mem.I32(point + SS.SP_dangerous) = 1;
                    mem.F32(point + (uint)(SS.SP_weight + pointTeam * 4)) = -99999.0f;     // 00c3e3b0
                    return false;
                }
            }
            if (!param5)
            {
                int cullTime = mem.I32(point + (uint)(SS.SP_scoreCullTime + pointTeam * 4));
                if (cullTime <= sdv.ScoreCullTimeMax + time && time < cullTime)
                {
                    mem.F32(point + (uint)(SS.SP_weight + pointTeam * 4)) = -88888.0f;     // 00c60778
                    return false;
                }
            }
        }

        SpawnInfluenceSums sums = default;
        SpawnInfluencePass(player, pointTeam, influencerTeam, point, record, ref sums);
        if (!record)
        {
            uint wp = point + (uint)(SS.SP_weight + pointTeam * 4);
            mem.F32(wp) = mem.F32(point + (uint)(SS.SP_baseWeight + pointTeam * 4));
            float w = mem.F32(wp);
            w += sums.byType[0];
            w += sums.byType[1];
            w += sums.byType[2];
            w += sums.byType[3];
            w += sums.byType[4];
            w += sums.byType[5];
            w += sums.byType[6];
            w += sums.byType[7];
            w += sums.byType[8];
            mem.F32(wp) = w;
            w += sums.friendMax;
            w += sums.enemyMin;
            w += sums.spawnedMin;
            mem.F32(wp) = w;
        }
        return true;
    }

    /// <summary>The influencer loop of ComputePointWeight (t6mp 0063ca05..0063cc52); with <paramref name="record"/> only
    /// influencer.lastScore is refreshed. Resets point.dangerous (0063ca86).</summary>
    void SpawnInfluencePass(uint player, int pointTeam, int influencerTeam, uint point, bool record, ref SpawnInfluenceSums sums)
    {
        int time = level_time;
        int count = SortedInfluencerCount;
        bool friendStacking = sdv.FriendStacking, enemyStacking = sdv.EnemyStacking, spawnedStacking = sdv.EnemySpawnedStacking;
        int mask = 1 << (influencerTeam & 0x1f);
        mem.I32(point + SS.SP_dangerous) = 0;
        for (int i = 0; i < count; ++i)
        {
            uint infl = mem.U32(SSA(SS.sortedInfluencers) + (uint)(i * 4));
            mem.F32(infl + SS.IN_lastScore) = 0.0f;
            if (mem.U8(infl + SS.IN_active) == 0 || (mem.I32(infl + SS.IN_teamMask) & mask) == 0 || !(mem.I32(infl + SS.IN_disableTime) < time))
                continue;
            float coord = mem.F32(point + (uint)(SS.SP_origin + SS.g_sortAxis * 4));
            if (mem.F32(infl + SS.IN_bounds) > coord)
                break;
            if (coord > mem.F32(infl + SS.IN_bounds + 4))
                continue;
            uint preset = mem.U32(infl + SS.IN_preset);
            if (player != 0 && mem.I32(preset + SS.PR_type) == SS.INFLUENCER_TYPE_PLAYER)
            {
                ushort number = mem.U16(infl + SS.IN_entity);
                if (number != 0 && T6GameMemory.Ent(number - 1) == player)
                    continue;
            }

            float score = 0.0f;
            int shape = mem.I32(preset + SS.PR_shape);
            if (shape == SS.INFLUENCER_SHAPE_SPHERE)
                score = (float)SpawnSystem_ComputeSphereInfluence(infl, point, record);   // fstp dword [esp+0x1c]; the record pass is SSE
            else if (shape == SS.INFLUENCER_SHAPE_CYLINDER)
                score = (float)SpawnSystem_ComputeCylinderInfluence(infl, point, record);
            mem.F32(infl + SS.IN_lastScore) = score;
            if (!(score != 0.0f) || record)
                continue;

            if (mem.I32(preset + SS.PR_markDangerous) != 0)
            {
                mem.I32(point + SS.SP_dangerous) = 1;
                mem.I32(point + (uint)(SS.SP_dangerTimestamp + pointTeam * 4)) = time;
            }
            int type = mem.I32(preset + SS.PR_type);
            switch (type)
            {
                case SS.INFLUENCER_TYPE_PLAYER:
                    if (score > 0.0f)
                    {
                        if (friendStacking)
                            sums.byType[type] += score;
                        else if (score > sums.friendMax)
                            sums.friendMax = score;
                    }
                    else if (enemyStacking)
                        sums.byType[type] += score;
                    else if (sums.enemyMin > score)
                        sums.enemyMin = score;
                    break;
                case SS.INFLUENCER_TYPE_GAME_MODE:
                    if (MathF.Abs(score) > MathF.Abs(sums.byType[6]))
                        sums.byType[6] = score;
                    break;
                case SS.INFLUENCER_TYPE_ENEMY_SPAWNED:
                    if (spawnedStacking)
                        sums.byType[type] += score;
                    else if (sums.spawnedMin > score)
                        sums.spawnedMin = score;
                    break;
                default:
                    sums.byType[type] += score;
                    break;
            }
        }
    }
}
