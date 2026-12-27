namespace T6.Game;

// ============================================================================
// The server's mover pose history: one mover_info_t per entity that carries others (s.lerp.eFlags2 0x80000000) or is a
// vehicle, kept in g_sv_mover_info_map (an AVL map keyed by the gentity_t pointer), and the frame's mover list sv_movers
// that AdjustMovers / RestoreMovers rewind for a player command or a shot.
//
// Addresses: t6mp first (the server's frame code is transcribed from t6mp), the t6zm twin where it was read, and the
// dedicated server's ("server", E:/GitHub/BlackOps2 bg_mover.cpp / g_mover.cpp) as the map.
//   sv_get_mover_info            (inlined in t6mp 00531a00)  t6zm 005839b0   server 0087f980
//   sv_create_mover_info         (inlined in t6mp 00531a51)                  server 0087f9b0
//   sv_update_mover_info         t6mp 00531a00                               server 0087fa10
//   mover_info_t::init           t6mp 005b9010                               server 0087fb70
//   mover_info_t::add_record     t6mp 004b5db0                               server 0087fd40
//   mover_info_t::get_position   t6mp 005d0350               t6zm 004fd430   server 0087fe20
//   mover_info_t::get_prev_origin / get_prev_angles  t6mp 005033c0 / 005e8a90  server 005b5290 / 005b52c0
//   mover_info_t::apply_rotation_translation  t6mp 00419f40                 server 00880140
//   mover_info_t::apply_rotation  t6mp 005930c0                              server 0087ffd0
//   LerpAngleVector              (t6mp get_position's callee)  t6zm 0067a050
//   AdjustMovers / RestoreMovers t6mp 0056a600 / 004d2920                    server 00880610 / 00880950
//   sv_movers / sv_moversCount   t6mp 0342b840 / 0342bc40 (64 entries)       t6zm 03400f30 / 03401330
//   g_sv_mover_info_map          t6mp 0342bf6c
// The map holds managed records (retail PMM_ALLOCs 900 bytes per record off the game image); no other code reads them by
// address. Its lookups are by entity pointer, so a managed dictionary keyed by the gentity address answers the same.
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>mover_info_t (900 bytes): 32 records of origin, angles and time (0x1c each), m_last_record at +0x380.</summary>
    internal sealed class MoverInfo
    {
        internal const int RecordCount = 0x20;
        internal readonly float[] Origins = new float[RecordCount * 3];
        internal readonly float[] Angles = new float[RecordCount * 3];
        internal readonly int[] Times = new int[RecordCount];
        internal int LastRecord;

        /// <summary>The record before the last (the ring's 0x1f when the last is 0): get_prev_origin / get_prev_angles.</summary>
        internal int PrevRecord => LastRecord > 0 ? LastRecord - 1 : 0x1f;

        // ===== t6mp 005b9010: mover_info_t::init(origin, angles, time) (server 0087fb70) =====
        // Every record a copy of record 0 (the time an int move), m_last_record 0.
        internal void Init(ReadOnlySpan<float> origin, ReadOnlySpan<float> angles, int time)
        {
            for (int i = 0; i < RecordCount; ++i)
            {
                for (int k = 0; k < 3; ++k)
                {
                    Origins[i * 3 + k] = origin[k];
                    Angles[i * 3 + k] = angles[k];
                }
                Times[i] = time;
            }
            LastRecord = 0;
        }

        // ===== t6mp 004b5db0: mover_info_t::add_record(origin, angles, time) (server 0087fd40) =====
        // A time before the last record's is dropped; the same time overwrites the last record's pose; a later one advances
        // the ring (0x20 wraps to 0) and fills the new record.
        internal void AddRecord(ReadOnlySpan<float> origin, ReadOnlySpan<float> angles, int time)
        {
            int last = LastRecord;
            int lastTime = Times[last];
            if (time < lastTime)
                return;
            if (time != lastTime)
            {
                last = last + 1 == RecordCount ? 0 : last + 1;
                LastRecord = last;
            }
            for (int k = 0; k < 3; ++k)
            {
                Origins[last * 3 + k] = origin[k];
                Angles[last * 3 + k] = angles[k];
            }
            Times[last] = time;
        }

        // ===== t6mp 005d0350 / t6zm 004fd430: mover_info_t::get_position(time, origin, angles) (server 0087fe20) =====
        // The oldest record (the one after the last) for a time at or before its own; the last record for a time at or after
        // the last's; else walking back from the last, the first pair (older, newer) with older.time <= time <= newer.time
        // gives frac = (float)(time - older.time) / (float)(newer.time - older.time) (0 when that is not > 0), the origin
        // (newer - older) * frac + older and the angles LerpAngleVector(older, newer, frac). 31 steps without a pair leave the
        // outputs as they were.
        internal void GetPosition(int time, Span<float> origin, Span<float> angles)
        {
            int last = LastRecord;
            int oldest = last + 1 == RecordCount ? 0 : last + 1;                                // 004fd430..004fd43e
            if (time == Times[oldest] || time < Times[oldest])                                  // 004fd455..004fd487
            {
                Copy(oldest, origin, angles);
                return;
            }
            if (time >= Times[last])                                                            // 004fd492..004fd496
            {
                Copy(last, origin, angles);
                return;
            }
            int newer = last;
            int older = last > 0 ? last - 1 : 0x1f;                                             // 004fd4e9..004fd4f0
            for (int step = 0; step < 0x1f; ++step)                                             // 004fd4f6..004fd532
            {
                if (Times[older] <= time && time <= Times[newer])                               // 004fd509..004fd522
                {
                    float frac = 0f;
                    float span = (float)(Times[newer] - Times[older]);                          // 004fd552..004fd560 cvtsi2ss
                    if (span > 0f)                                                              // 004fd564 comiss / jbe
                        frac = (float)(time - Times[older]) / span;                             // 004fd569..004fd572
                    for (int k = 0; k < 3; ++k)                                                 // 004fd576..004fd5b9
                        origin[k] = (Origins[newer * 3 + k] - Origins[older * 3 + k]) * frac + Origins[older * 3 + k];
                    LerpAngleVector(Angles.AsSpan(older * 3, 3), Angles.AsSpan(newer * 3, 3), frac, angles);   // 004fd5d1 0067a050
                    return;
                }
                newer = older;
                older = older - 1 < 0 ? 0x1f : older - 1;
            }
        }

        void Copy(int record, Span<float> origin, Span<float> angles)
        {
            for (int k = 0; k < 3; ++k)
            {
                origin[k] = Origins[record * 3 + k];
                angles[k] = Angles[record * 3 + k];
            }
        }

        /// <summary>
        /// Client-side forward prediction helper: identical to <see cref="GetPosition"/> for any time at or before the
        /// newest snapshot record, and linearly extrapolates from the last two records (capped to
        /// <paramref name="maxExtrapolateMs"/>) when <paramref name="time"/> is ahead of the newest snapshot so local
        /// Pmove smoothly carries a player riding a moving platform (e.g. the TranZit bus) between 20 Hz snapshots.
        /// </summary>
        internal void GetPositionWithExtrapolation(int time, Span<float> origin, Span<float> angles, int maxExtrapolateMs = 150)
        {
            int last = LastRecord;
            int lastTime = Times[last];
            if (time <= lastTime)
            {
                GetPosition(time, origin, angles);
                return;
            }
            int prev = PrevRecord;
            int dtRecord = unchecked(lastTime - Times[prev]);
            if (dtRecord <= 0 || dtRecord > 500)
            {
                Copy(last, origin, angles);
                return;
            }
            float extra = Math.Min(unchecked(time - lastTime), maxExtrapolateMs) / (float)dtRecord;
            for (int k = 0; k < 3; ++k)
            {
                float oLast = Origins[last * 3 + k];
                float oPrev = Origins[prev * 3 + k];
                origin[k] = oLast + (oLast - oPrev) * extra;

                float aLast = Angles[last * 3 + k];
                float aPrev = Angles[prev * 3 + k];
                float aDelta = (aLast - aPrev) % 360f;
                if (aDelta > 180f) aDelta -= 360f;
                else if (aDelta < -180f) aDelta += 360f;
                angles[k] = aLast + aDelta * extra;
            }
        }

        // ===== t6mp 00419f40: mover_info_t::apply_rotation_translation(v) (server 00880140) =====
        // v carried from the previous record's frame to the last's: l = prevAxis * (v - prev.origin) (each row
        // (r0*d0 + r1*d1) + r2*d2), v = last.origin + ((A0*l0 + A3*l1) + A6*l2, ...) over the last record's axis A.
        internal void ApplyRotationTranslation(Span<float> v)
        {
            int last = LastRecord, prev = PrevRecord;
            Span<float> axis = stackalloc float[9], prevAxis = stackalloc float[9];
            T6.Content.Gsc.GscBuiltinsCommon.AnglesToAxis(Angles.AsSpan(last * 3, 3), axis);   // 00419f78 004d01f0
            T6.Content.Gsc.GscBuiltinsCommon.AnglesToAxis(Angles.AsSpan(prev * 3, 3), prevAxis);   // 00419fbb
            float d0 = v[0] - Origins[prev * 3], d1 = v[1] - Origins[prev * 3 + 1], d2 = v[2] - Origins[prev * 3 + 2];
            RotateBack(axis, prevAxis, d0, d1, d2, out float x, out float y, out float z);
            v[0] = Origins[last * 3] + x;                                                       // 0041a0d7..0041a104
            v[1] = Origins[last * 3 + 1] + y;
            v[2] = Origins[last * 3 + 2] + z;
        }

        // ===== t6mp 005930c0: mover_info_t::apply_rotation(v) (server 0087ffd0) =====
        // The same rotation without the translation.
        internal void ApplyRotation(Span<float> v)
        {
            int last = LastRecord, prev = PrevRecord;
            Span<float> axis = stackalloc float[9], prevAxis = stackalloc float[9];
            T6.Content.Gsc.GscBuiltinsCommon.AnglesToAxis(Angles.AsSpan(last * 3, 3), axis);   // 005930f2
            T6.Content.Gsc.GscBuiltinsCommon.AnglesToAxis(Angles.AsSpan(prev * 3, 3), prevAxis);   // 0059310a
            RotateBack(axis, prevAxis, v[0], v[1], v[2], out float x, out float y, out float z);
            v[0] = x; v[1] = y; v[2] = z;
        }

        static void RotateBack(ReadOnlySpan<float> a, ReadOnlySpan<float> p, float d0, float d1, float d2, out float x, out float y, out float z)
        {
            float l0 = (p[0] * d0 + p[1] * d1) + p[2] * d2;
            float l1 = (p[3] * d0 + p[4] * d1) + p[5] * d2;
            float l2 = (p[6] * d0 + p[7] * d1) + p[8] * d2;
            x = (a[0] * l0 + a[3] * l1) + a[6] * l2;
            y = (a[1] * l0 + a[4] * l1) + a[7] * l2;
            z = (a[2] * l0 + a[5] * l1) + a[8] * l2;
        }
    }

    // ===== t6zm 0067a050: LerpAngleVector(from, to, frac, out) =====
    // Per component: d = (to - from) * (1 / 360); ((d - floor(d + 0.5)) * 360) * frac + from, all SSE single precision (the
    // floor is the 2^23 round-and-correct sequence: the exact floor below 2^23).
    internal static void LerpAngleVector(ReadOnlySpan<float> from, ReadOnlySpan<float> to, float frac, Span<float> result)
    {
        for (int k = 0; k < 3; ++k)
        {
            float d = (to[k] - from[k]) * 0.0027777778f;                                        // bcc8c0
            result[k] = ((d - MathF.Floor(d + 0.5f)) * 360f) * frac + from[k];
        }
    }

    /// <summary>g_sv_mover_info_map (t6mp 0342bf6c), keyed by the gentity_t address.</summary>
    readonly Dictionary<uint, MoverInfo> svMoverInfoMap_ = new();

    /// <summary>sv_get_mover_info(ent) (t6zm 005839b0, server 0087f980): the entity's record, null without one.</summary>
    internal MoverInfo? SvGetMoverInfo(uint ent) => svMoverInfoMap_.TryGetValue(ent, out var info) ? info : null;

    /// <summary>The number of records in the map (g_sv_mover_info_allocator.m_count).</summary>
    internal int SvMoverInfoCount => svMoverInfoMap_.Count;

    // ===== t6mp 00531a00: sv_update_mover_info(ent, origin, angles, time) (server 0087fa10) =====
    // NULL unless the entity carries others (eFlags2 0x80000000) or is a vehicle; a new record is created (sv_create_mover_info)
    // and initialised with the pose; then the pose is added at the time.
    internal MoverInfo? SvUpdateMoverInfo(uint ent, ReadOnlySpan<float> origin, ReadOnlySpan<float> angles, int time)
    {
        if ((mem.U32(ent + GE.s_lerp + GL.LerpEntityState.eFlags2) & EFlags2MoverCarries) == 0 && mem.U32(ent + (uint)GL.gentity_t.vehicle) == 0)
            return null;                                                                        // 00531a05..00531a1a
        if (!svMoverInfoMap_.TryGetValue(ent, out var info))                                    // 00531a1b..00531a4f
        {
            info = new MoverInfo();                                                             // 00531a51 PMM_ALLOC(900)
            svMoverInfoMap_.Add(ent, info);
            info.Init(origin, angles, time);
        }
        info.AddRecord(origin, angles, time);
        return info;
    }

    /// <summary>sv_update_mover_info over the entity's own r.currentOrigin / r.currentAngles (the by-value copies retail pushes).</summary>
    MoverInfo? SvUpdateMoverInfoCurrent(uint ent, int time)
    {
        Span<float> origin = stackalloc float[3], angles = stackalloc float[3];
        for (int k = 0; k < 3; ++k)
        {
            origin[k] = mem.F32(ent + GE.r_currentOrigin + (uint)k * 4);
            angles[k] = mem.F32(ent + GE.r_currentAngles + (uint)k * 4);
        }
        return SvUpdateMoverInfo(ent, origin, angles, time);
    }

    // ===== sv_mover_info_level_init (server 0087f910; G_InitGame t6mp 006a0d20 and SV_MapRestart's tail t6mp 0068c900) =====
    /// <summary>Every record freed and the map emptied.</summary>
    internal void SvMoverInfoLevelInit() => svMoverInfoMap_.Clear();

    /// <summary>G_FreeEntity's generic_avl_map_destroy(&amp;g_sv_mover_info_map, ent) (server 00602d50): the entity's record freed.</summary>
    void SvDestroyMoverInfo(uint ent) => svMoverInfoMap_.Remove(ent);

    // ---- sv_movers: the movers G_RunMover listed this server frame ----
    const int MaxSvMovers = 0x40;
    readonly int[] svMovers_ = new int[MaxSvMovers];
    /// <summary>sv_moversCount (t6mp 0342bc40): zeroed by SV_RunFrame before G_RunFrame (server 00693980).</summary>
    internal int SvMoversCount { get; private set; }
    internal int SvMover(int index) => svMovers_[index];
    readonly float[] svMoversOriginBackup_ = new float[MaxSvMovers * 3];
    readonly float[] svMoversAnglesBackup_ = new float[MaxSvMovers * 3];

    /// <summary>SV_RunFrame's sv_moversCount = 0 (server 00693980; t6mp 0089396b).</summary>
    internal void SvMoversReset() => SvMoversCount = 0;

    /// <summary>G_RunMover's listing (t6mp 004193b5..004193d2): a carrying mover is appended while fewer than 0x40 are listed.</summary>
    void SvMoversAdd(uint ent)
    {
        if ((mem.U32(ent + GE.s_lerp + GL.LerpEntityState.eFlags2) & EFlags2MoverCarries) == 0 || SvMoversCount >= MaxSvMovers)
            return;
        svMovers_[SvMoversCount++] = mem.I32(ent + GE.s_number);
    }

    // ===== t6mp 0056a600: AdjustMovers(handler 1, localClientNum, time, link) (server 00880610) =====
    // Each listed mover in use: its r.currentOrigin / r.currentAngles backed up, then set to its s.lerp pos / apos trBase,
    // replaced by its mover_info pose at the time when it has a record; relinked when asked.
    internal void AdjustMovers(int time, bool link)
    {
        Span<float> origin = stackalloc float[3], angles = stackalloc float[3];
        for (int i = 0; i < SvMoversCount; ++i)
        {
            uint ent = T6GameMemory.Ent(svMovers_[i]);
            if (mem.U8(ent + GE.r_inuse) == 0)                                                  // 0056a653
                continue;
            for (int k = 0; k < 3; ++k)
            {
                origin[k] = mem.F32(ent + GE.s_pos + GL.trajectory_t.trBase + (uint)k * 4);
                angles[k] = mem.F32(ent + GE.s_apos + GL.trajectory_t.trBase + (uint)k * 4);
                svMoversOriginBackup_[i * 3 + k] = mem.F32(ent + GE.r_currentOrigin + (uint)k * 4);
                svMoversAnglesBackup_[i * 3 + k] = mem.F32(ent + GE.r_currentAngles + (uint)k * 4);
            }
            SvGetMoverInfo(ent)?.GetPosition(time, origin, angles);
            for (int k = 0; k < 3; ++k)
            {
                mem.F32(ent + GE.r_currentOrigin + (uint)k * 4) = origin[k];
                mem.F32(ent + GE.r_currentAngles + (uint)k * 4) = angles[k];
            }
            if (link)
                SV_LinkEntity(ent);
        }
    }

    // ===== t6mp 004d2920: RestoreMovers(handler 1, localClientNum, link) (server 00880950) =====
    // Each listed mover in use gets its backed-up r.currentOrigin / r.currentAngles back; relinked when asked.
    internal void RestoreMovers(bool link)
    {
        for (int i = 0; i < SvMoversCount; ++i)
        {
            uint ent = T6GameMemory.Ent(svMovers_[i]);
            if (mem.U8(ent + GE.r_inuse) == 0)
                continue;
            for (int k = 0; k < 3; ++k)
            {
                mem.F32(ent + GE.r_currentOrigin + (uint)k * 4) = svMoversOriginBackup_[i * 3 + k];
                mem.F32(ent + GE.r_currentAngles + (uint)k * 4) = svMoversAnglesBackup_[i * 3 + k];
            }
            if (link)
                SV_LinkEntity(ent);
        }
    }
}
