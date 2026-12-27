using System.Numerics;
using T6.Content.Gsc;
using T6.Content.Loader;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// The server glass (glass_server.cpp; t6zm addresses, t6mp in brackets where the surrounding port cites t6mp).
//
// svGlasses (t6zm 030bc2e8, GlassesServer): nextShatterTime +0, shatterIntervalsMS +4, inited +8, numGlasses +0xc, the
// 1000 GlassServer records +0x10 (0x2c each: state +0 (low nibble: 0 intact, 1 cracked, 2 shattered; bits 4..15 the
// record index), glass +4, stateChangeTime +8, health +0xc, crackedDamageRate +0x10, hitPos +0x14, hitDir +0x20), the
// glassDamageMultiplier dvar +0xabf0.
//
//   GlassesServer::Init        0062e3d0 [0062cbd0]  G_InitGame: one record per glass of the level's Glasses asset
//   GlassesServer shutdown     0054ce00 [005e7870]  G_ShutdownGame: numGlasses = 0
//   GlassSv_AreaGlasses        0063b380 [00473840]  the intact / cracked glasses in a box
//   GlassSv_PointTrace         0056bf20 [0047fc10]  G_LocationalTrace's glass pass (hitType 4, hitId the record)
//   GlassSv_Damage             00414560 [00453980]  bullet / melee / missile / radius damage: crack or shatter
//   GlassSv_RadiusDamage       00427360 [006cdc30]  G_RadiusDamage's glass pass
//   GlassSv_Touch              00629f70 [005853e0]  glass touches (dive-to-prone, bots, dogs, vehicles, physics objects)
//   GlassSv_PredictTouch       0061b1c0 [004a8520]  the glass a moving physics body / vehicle / dog is about to break
//     ExpandBoundsToWidth      00547f00 [00466c90]  its glass bounds grown in z to their width
//     MatrixInverseOrthogonal43 005333d0 [004a93d0] the glass outline's frame
//   GlassesServer::Update      006936b0 [006551d0]  G_RunFrame's tail: cracked glass decays; the timed shatter
//   WriteSnapshotToClient      0061e260 [00697570]  the glass section of every snapshot (the "t6.glass" extension)
//   Scr_GlassSmash             00422970             CodeCallback_GlassSmash(origin, dir)
//
// Not ported (PORT-OMITTED, logged): the shatterAllGlass / resetGlass console commands (Cmd_AddCommandInternal at
// 0062e3e8 / 0062e3fc; the port has no server console command table), GlassSv_ClipMoveTrace 006a0f00 (the capsule traces'
// glass clip) and GlassesServer::Load (save games). A physics body's velocity (Phys_ObjGetVelocities 00685130 [00565190],
// GlassSv_PredictTouch / GlassSv_Touch) is the physics system's (GPhysEntity.cs: a trap until PHYS-BODY).
// ============================================================================

/// <summary>GlassServer (0x2c bytes): one server record per glass of the level.</summary>
internal struct T6GlassServer
{
    public uint State;                  // +0x00 low nibble: 0 intact, 1 cracked, 2 shattered; bits 4..15 the record index
    public uint Glass;                  // +0x04 the Glass of the level's Glasses asset (database memory)
    public int StateChangeTime;         // +0x08 level.time of the last state change
    public float Health;                // +0x0c
    public float CrackedDamageRate;     // +0x10 health lost per second (times the multiplier) once cracked
    public Vector3 HitPos;              // +0x14
    public Vector3 HitDir;              // +0x20
}

internal sealed partial class T6ServerGame
{
    /// <summary>The snapshot extension carrying GlassesServer::WriteSnapshotToClient's bitstream (absent when the level has no glass).</summary>
    internal const string GlassStateExtension = "t6.glass";

    /// <summary>svGlasses.glasses: 1000 records (0x30bc2f8 .. 0x30c6ed8, 0x2c each).</summary>
    internal const int MaxGlasses = 1000;

    // svGlasses (t6zm 030bc2e8).
    internal int svGlassNextShatterTime;                                                        // +0x0
    internal int svGlassShatterIntervalsMS;                                                     // +0x4
    bool svGlassInited_;                                                                        // +0x8
    internal uint svGlassCount;                                                                 // +0xc numGlasses
    internal readonly T6GlassServer[] svGlasses = new T6GlassServer[MaxGlasses];                // +0x10
    Dvar? svGlassDamageMultiplier_;                                                             // +0xabf0

    // ===== t6zm 0062e3d0: GlassesServer::Init (t6mp 004d48c0 -> 0062cbd0) =====
    // Once per process: the console commands and glassDamageMultiplier (1, 0.1 .. 10). A level whose records are already
    // set up only clears the shatter timer; otherwise every glass of the level's Glasses asset gets a record: its index in
    // bits 4..15 of the state, a state that was not intact goes back to intact (its change time level.time), the health
    // the glass definition's maxHealth, the change time 0.
    internal void GlassesServer_Init()
    {
        if (!svGlassInited_)
        {
            PortOmitted(0x0062e3e8, "Cmd_AddCommandInternal(shatterAllGlass / resetGlass)", "the port has no server console command table");
            svGlassInited_ = true;                                                              // 0062e40e
            svGlassDamageMultiplier_ = Dvars.Dvar_RegisterFloat("glassDamageMultiplier"u8, 1.0f, 0.1f, 10.0f, 0, "");   // 0062e440 00417ac0
        }
        if (svGlassCount != 0)
        {
            svGlassNextShatterTime = 0;                                                         // 0062e4ea
            return;
        }
        // 0062e458 0099e3d0 (its result is unused), then GetGlasses_FastFile 0056def0: the first Glasses asset.
        uint asset = 0;
        foreach (var entry in Database.AssetsOfType(XAssetType.Glasses))
        {
            asset = entry.Header;
            break;
        }
        if (asset == 0)
        {
            svGlassCount = 0;                                                                   // 0062e4e3
            svGlassNextShatterTime = 0;
            return;
        }
        XMemory m = Database.Memory;
        svGlassCount = m.U32(asset + L.Glasses.numGlasses);                                     // 0062e466
        if (svGlassCount > MaxGlasses)
            throw Trap(0x0062e480, $"GlassesServer::Init: {svGlassCount} glasses overrun the 1000 server records");
        uint glasses = m.U32(asset + L.Glasses.glasses);
        for (uint i = 0; i < svGlassCount; ++i)
        {
            ref T6GlassServer rec = ref svGlasses[i];
            rec.Glass = glasses + i * L.Glass.Size;                                             // 0062e485
            rec.State ^= ((i << 4) ^ rec.State) & 0xfff0;                                       // 0062e488..0062e495
            if ((rec.State & 0xf) != 0)
            {
                rec.StateChangeTime = level_time;                                               // 0062e4a1..0062e4ad
                rec.State &= 0xfffffff0;
            }
            rec.Health = (float)m.I32(m.U32(rec.Glass + L.Glass.glassDef) + L.GlassDef.maxHealth);   // 0062e4af..0062e4bd
            rec.StateChangeTime = 0;                                                            // 0062e4c2
        }
        svGlassNextShatterTime = 0;                                                             // 0062e4db
    }

    // ===== t6zm 0054ce00: the glass part of G_ShutdownGame (t6mp 005e7870): numGlasses = 0 =====
    internal void GlassesServer_Shutdown() => svGlassCount = 0;

    float GlassDamageMultiplier() => Dvars.Dvar_GetFloat(svGlassDamageMultiplier_);           // 005ff860: NULL reads 0

    // ===== t6zm 0063b380: GlassSv_AreaGlasses(mins, maxs, list, maxCount) =====
    // The server records in index order; one whose state (low nibble) is 2 (shattered) is skipped; a glass is listed when
    // maxs >= absmin and absmax >= mins on every axis (comiss / jb: an unordered lane skips it), up to maxCount.
    internal List<uint> GlassSv_AreaGlasses(Vector3 mins, Vector3 maxs, int maxCount)
    {
        var list = new List<uint>();
        XMemory m = Database.Memory;
        uint count = svGlassCount;                                                              // 0063b381
        for (uint i = 0; i < count; ++i)
        {
            if (list.Count >= maxCount)
                break;                                                                          // 0063b3a0
            if ((svGlasses[i].State & 0xf) == 2)
                continue;                                                                       // 0063b3aa
            uint glass = svGlasses[i].Glass;
            uint absmin = glass + L.Glass.absmin, absmax = glass + L.Glass.absmax;
            if (!(maxs.X >= m.F32(absmin) && maxs.Y >= m.F32(absmin + 4) && maxs.Z >= m.F32(absmin + 8) &&
                  m.F32(absmax) >= mins.X && m.F32(absmax + 4) >= mins.Y && m.F32(absmax + 8) >= mins.Z))
                continue;                                                                       // 0063b3ba..0063b3f9
            list.Add(glass);
        }
        return list;
    }

    // ===== t6zm 006d30a0: the GJK server-domain glass visit (after the gents, 0046891d) =====
    // Only for a query whose contents include glass (0x10); the server thread lists them with GlassSv_AreaGlasses over the
    // query box (a client thread lists its own records: GlassesClient::AreaGlasses 004743e0, T6ClientGjkEntities.cs), then each
    // is added.
    internal void Gjk_QueryGlasses(T6GjkQueryInput input, T6GjkQueryOutput output)
    {
        if ((input.Contents & 0x10) == 0)                                                       // 006d30b2
            return;
        foreach (uint glass in GlassSv_AreaGlasses(output.QueryAabbMin, output.QueryAabbMax, 0x400))   // 006d3121 0063b380
            Gjk_AddGlass(input, glass, output);                                                 // 006d3148 00404b10
    }

    // ===== t6zm 00404b10: gjk_query_output::add(input, Glass*) (server 00742060) =====
    // The ET_GLASS entity info: AnglesToAxis(glass angles) as the rows, the glass origin; once per gent query its brush model
    // (Glass +0x18) through create_brush_model_gjk_geom with the query's contents (006b54b0 -> 0063b4e0).
    internal void Gjk_AddGlass(T6GjkQueryInput input, uint glass, T6GjkQueryOutput output)
    {
        XMemory m = Database.Memory;
        Span<float> axis = stackalloc float[9];
        GscBuiltinsCommon.AnglesToAxis([m.F32(glass + L.Glass.angles), m.F32(glass + L.Glass.angles + 4),
            m.F32(glass + L.Glass.angles + 8)], axis);                                          // 00404bbe 00429360
        var mat = new T6PhysMat44
        {
            X = new(axis[0], axis[1], axis[2]),
            Y = new(axis[3], axis[4], axis[5]),
            Z = new(axis[6], axis[7], axis[8]),
            W = new(m.F32(glass + L.Glass.origin), m.F32(glass + L.Glass.origin + 4), m.F32(glass + L.Glass.origin + 8)),
        };
        if (!output.BeginGlass(glass, m.U16(glass + L.Glass.index), mat))                        // 00404c40..00404c64
            return;
        Gjk_CreateBrushModelGeom(m.U16(glass + L.Glass.brushModel), input.Contents, output);    // 00404c78 006b54b0
    }

    Vector3 GlassVec(uint address)
    {
        XMemory m = Database.Memory;
        return new(m.F32(address), m.F32(address + 4), m.F32(address + 8));
    }

    // ===== t6zm 0056bf20: GlassSv_PointTrace(clip, results) (t6mp 0047fc10) =====
    // For a point trace whose contents include glass: every record that is not shattered, whose bounds the segment enters
    // before the live fraction (intersect_extents_aabb 0046a440), is traced as its brush model at the glass origin and
    // angles (CM_TransformedBoxTrace 00481bb0, zero box); a nearer hit becomes the glass: hit type 4, the record's index,
    // contents 0x10, no model / part / bone / part group.
    internal void GlassSv_PointTrace(Vector3 start, Vector3 end, uint contentmask, ref T6Trace results)
    {
        if ((contentmask & 0x10) == 0 || svGlassCount == 0)
            return;                                                                             // 0047fc15..0047fc26
        XMemory m = Database.Memory;
        // The pointtrace_t extents (005772f0): start, end and 1 / (start - end) per axis (0 for no extent).
        Span<float> a = [start.X, start.Y, start.Z], b = [end.X, end.Y, end.Z], inv = stackalloc float[3];
        for (int i = 0; i < 3; ++i)
        {
            float d = a[i] - b[i];
            inv[i] = d != 0f ? 1.0f / d : 0f;
        }
        Span<float> lo = stackalloc float[3], hi = stackalloc float[3];
        for (uint i = 0; i < svGlassCount; ++i)                                                 // 0047fcce: the count is re-read
        {
            if ((svGlasses[i].State & 0xf) == 2)
                continue;                                                                       // 0047fc42..0047fc49
            uint glass = svGlasses[i].Glass;
            float fraction = results.Fraction;
            for (int k = 0; k < 3; ++k)
            {
                lo[k] = m.F32(glass + L.Glass.absmin + (uint)(k * 4));
                hi[k] = m.F32(glass + L.Glass.absmax + (uint)(k * 4));
            }
            if (!CM_IntersectExtentsAabb(a, b, inv, lo, hi, fraction))
                continue;                                                                       // 0047fc61 0046a440
            CM_TransformedSubmodelTrace(start, end, Vector3.Zero, Vector3.Zero, m.U32(glass + L.Glass.brushModel), contentmask,
                GlassVec(glass + L.Glass.origin), GlassVec(glass + L.Glass.angles), ref results);   // 0047fc9a 00481bb0
            if (results.Fraction < fraction)
                results = results with
                {
                    ModelIndex = 0, PartName = 0, BoneIndex = 0, PartGroup = 0,                 // 0047fcb2 / 0047fcb5
                    HitType = T6TraceHitType.Glass, HitId = (ushort)i, Cflags = 0x10,           // 0047fcb8..0047fcc3
                };
        }
    }

    // ===== t6zm 00422970: Scr_GlassSmash(origin, dir) =====
    // CodeCallback_GlassSmash (when the gametype has one) runs with the direction and the glass origin (the sanitized
    // Scr_AddVector 005b0980: a component with an all-ones exponent becomes 0).
    void Scr_GlassSmash(Vector3 origin, Vector3 dir)
    {
        if (g_scr_data.glassSmash == 0)
            return;                                                                             // 00422977
        Actor_AddEventVector(dir);                                                              // 00422980 005b0980
        Actor_AddEventVector(origin);                                                           // 0042298c
        Scripts.ExecThreadAndFree(this, g_scr_data.glassSmash, 2);                              // 0042299c 005b1190 / 005fad00
    }

    // The shatter tail GlassSv_Damage / GlassSv_Touch / GlassesServer::Update share: the change time, the script smash,
    // the hit, the state 2 (state & ~0xd | 2).
    void GlassSv_Shatter(ref T6GlassServer rec, Vector3 pos, Vector3 dir)
    {
        rec.StateChangeTime = level_time;
        Scr_GlassSmash(GlassVec(rec.Glass + L.Glass.origin), dir);
        rec.HitPos = pos;
        rec.HitDir = dir;
        rec.State = (rec.State & 0xfffffff2) | 2;
    }

    // ===== t6zm 00414560: GlassSv_Damage(glassId, damage, mod, pos, dir) (t6mp 00453980) =====
    // Nothing for a glass whose health is gone. A hit of less than 5 * glassDamageMultiplier only counts for the means of
    // death 3 (grenade splash) or 5, 7, 8, 0x11, 0x10 (projectile, melee, bayonet, impact): those six shatter the glass outright
    // (health 0); any other means takes (int)(damage * multiplier) off the health. Health left: the glass cracks (once:
    // its change time, a cracked damage rate flrand(1, 10), state 1). None left: it shatters (once: the change time, the
    // script smash at the glass origin, the hit position and direction, state 2).
    internal void GlassSv_Damage(uint glassId, int damage, int mod, Vector3 pos, Vector3 dir)
    {
        ref T6GlassServer rec = ref svGlasses[glassId];                                         // 0041456a imul 0x2c
        float mult = GlassDamageMultiplier();                                                   // 00414574 005ff860
        float health = rec.Health;
        if (0.0f >= health)
            return;                                                                             // 00414588 jae
        float damageF = (float)damage;                                                          // 004145ac cvtdq2ps
        static bool Shattering(int m) => m is 3 or 5 or 7 or 8 or 0x11 or 0x10;
        if (mult * 5.0f > damageF && !Shattering(mod))
            return;                                                                             // 004145a4..004145d0 (c56810 = 5)
        if (Shattering(mod))
            rec.Health = 0.0f;                                                                  // 004145f4
        else
            rec.Health = health - (float)T6PmoveMath.Cvttss2si(damageF * mult);                 // 004145fb..0041460e
        uint state = rec.State & 0xf;
        if (rec.Health > 0.0f)
        {
            if (state == 1)
                return;                                                                         // 00414622
            rec.StateChangeTime = level_time;                                                   // 00414649
            rec.CrackedDamageRate = (float)T6GrenadeMath.FlrandX87(ref SharedHoldrand, 1.0f, 10.0f);   // 00414651 005d7090 (c62600 / c81584)
            rec.State = (rec.State & 0xfffffff1) | 1;                                           // 0041465e..00414664
            return;
        }
        if (state == 2)
            return;                                                                             // 00414668
        GlassSv_Shatter(ref rec, pos, dir);                                                     // 0041466d..004146b9 (00422970)
    }

    // ===== t6zm 00427360: GlassSv_RadiusDamage(origin, radius, coneAngleCos, coneDirection, innerDamage, outerDamage, mod) (t6mp 006cdc30) =====
    // The glasses in the blast's box (radius * sqrt 2, at most 100) whose origin is inside the radius: the damage falls off
    // linearly from inner to outer, the direction is from the blast (up when nearer than 0.01) and, for a cone, must be
    // within it; the direction is scaled by 1 + damage / maxHealth.
    internal void GlassSv_RadiusDamage(ReadOnlySpan<float> origin, float radius, float coneAngleCos, float[]? coneDirection,
        float innerDamage, float outerDamage, int mod)
    {
        if (svGlassCount == 0)
            return;                                                                             // 00427366
        float radiusSquared = radius * radius;                                                  // 00427388
        float box = radius * BitConverter.Int32BitsToSingle(0x3fb504f3);                        // 0042738c c37e9c
        float neg = -box;                                                                       // 00427397 xorps
        var mins = new Vector3(origin[0] + neg, origin[1] + neg, origin[2] + neg);
        var maxs = new Vector3(origin[0] + box, origin[1] + box, origin[2] + box);
        List<uint> list = GlassSv_AreaGlasses(mins, maxs, 100);                                 // 0042740c 0063b380
        XMemory m = Database.Memory;
        const float Near = 0.00999999977648258f;                                                // bea4a4
        foreach (uint glass in list)
        {
            float dx = m.F32(glass + L.Glass.origin) - origin[0];
            float dy = m.F32(glass + L.Glass.origin + 4) - origin[1];
            float dz = m.F32(glass + L.Glass.origin + 8) - origin[2];
            float distSquared = dy * dy + dx * dx;
            distSquared += dz * dz;                                                             // 00427473..0042748c
            if (distSquared >= radiusSquared)
                continue;                                                                       // 00427499 jae
            float dist = MathF.Sqrt(distSquared);
            float x, y, z;
            if (Near > dist)
            {
                x = 0.0f; y = 0.0f; z = 1.0f;                                                   // 004274b0..004274b6
            }
            else
            {
                float inv = 1.0f / dist;
                x = dx * inv; y = dy * inv; z = dz * inv;                                       // 004274bb..004274cd
            }
            if (coneDirection != null && dist > Near)
            {
                float dot = coneDirection[1] * y + coneDirection[0] * x;
                dot += coneDirection[2] * z;                                                    // 004274f0..0042750f
                if (coneAngleCos > dot)
                    continue;                                                                   // 0042751f ja
            }
            float damage = (1.0f - dist / radius) * (innerDamage - outerDamage) + outerDamage;  // 00427528..0042755a
            float maxHealth = (float)m.I32(m.U32(glass + L.Glass.glassDef) + L.GlassDef.maxHealth);
            float scale = damage / maxHealth + 1.0f;                                            // 00427565..00427569
            GlassSv_Damage(m.U32(glass + L.Glass.index), T6PmoveMath.Cvttss2si(damage), mod,
                new Vector3(origin[0], origin[1], origin[2]), new Vector3(x * scale, y * scale, z * scale));   // 00427595 00414560
        }
    }

    // ===== t6zm 005307a0: the glass record of an id (the "Load: Glass out of range" drop past the count) =====
    uint GlassSv_GetGlass(uint glassId)
    {
        if (glassId > svGlassCount)
            throw Com_Error(1, $"\u0015Load: Glass out of range ({glassId})");                   // 005307b5 006df0b0
        return svGlasses[glassId].Glass;
    }

    // ===== t6zm 00629f70: GlassSv_Touch(glassId, other) =====
    // What touching a glass does, by the toucher:
    //   a vehicle (eType 0xc..0xf): its health goes to 0 and an unbroken glass shatters along the vehicle's velocity (unit;
    //     a zero speed reads as 1), at the vehicle's physics origin;
    //   a player diving to prone through it (pm_flags 0x200000): the same along the player's velocity, at the player's
    //     origin; then "dtp_through_glass" is notified (whether or not it broke);
    //   any other bot (a test client): "glass" with the glass origin is notified, nothing breaks;
    //   a dog actor: the same as the vehicle along the actor's physics velocity, at its physics origin;
    //   a physics object (eType 6 with a physics id): the same along its translational velocity, at its r.currentOrigin.
    // Every arm reads glassDamageMultiplier first (005ff860) and drops the value.
    internal void GlassSv_Touch(uint glassId, uint other)
    {
        ushort eType = mem.U16(other + GE.s_eType);
        if (eType is 0xe or 0xc or 0xd or 0xf)
        {
            uint veh = mem.U32(other + (uint)GL.gentity_t.vehicle);                            // 0062a296
            Vector3 vel = new(mem.F32(veh + VehPhysVel), mem.F32(veh + VehPhysVel + 4), mem.F32(veh + VehPhysVel + 8));
            float len = vel.X * vel.X + vel.Y * vel.Y;
            len = MathF.Sqrt(len + vel.Z * vel.Z);                                              // 0062a29c..0062a2c8
            float one = 1.0f;
            if (-len >= 0.0f)
                len = one;                                                                      // 0062a2cf..0062a2e7
            float inv = one / len;
            Vector3 dir = new(vel.X * inv, vel.Y * inv, vel.Z * inv);                           // 0062a2f7..0062a327
            Vector3 origin = new(mem.F32(veh + VehPhysOrigin), mem.F32(veh + VehPhysOrigin + 4), mem.F32(veh + VehPhysOrigin + 8));
            GlassSv_TouchBreak(glassId, origin, dir);                                           // 0062a338..0062a3c3
            return;
        }
        if (eType == 1)
        {
            uint client = mem.U32(other + GE.client);
            if ((mem.U32(client + GL.playerState_s.pm_flags) & 0x200000) != 0)
            {
                float[] dir = Vec3NormalizeTo([mem.F32(client + GL.playerState_s.velocity), mem.F32(client + GL.playerState_s.velocity + 4), mem.F32(client + GL.playerState_s.velocity + 8)]);   // 00629fcf 004cf7e0
                Vector3 origin = new(mem.F32(client + GL.playerState_s.origin), mem.F32(client + GL.playerState_s.origin + 4),
                    mem.F32(client + GL.playerState_s.origin + 8));
                GlassSv_TouchBreak(glassId, origin, new Vector3(dir[0], dir[1], dir[2]));       // 00629fea..0062a063
                GscVm.Scr_NotifyNum(inst, mem.I32(other + GE.s_number), 0, scr_const["dtp_through_glass"], 0);   // 0062a070 0069f070
                return;
            }
            if (svs_clients[mem.I32(client + GL.playerState_s.clientNum)].bIsTestClient)        // 0062a092 0050be20
            {
                uint glass = GlassSv_GetGlass(glassId);                                         // 0062a0a3 005307a0
                Actor_AddEventVector(GlassVec(glass + L.Glass.origin));                         // 0062a0b1 005b0980
                GscVm.Scr_NotifyNum(inst, mem.I32(other + GE.s_number), 0, scr_const["glass"], 1);   // 0062a0c1 0069f070
                return;
            }
        }
        uint actor = mem.U32(other + (uint)GL.gentity_t.actor);                                 // 0062a0d0
        if (actor != 0 && mem.I32(actor + 0xc) is 0 or 3)                                       // 0062a0e2 004d52a0 G_IsSpeciesDog
        {
            float[] dir = Vec3NormalizeTo([mem.F32(actor + 0x1b9c), mem.F32(actor + 0x1ba0), mem.F32(actor + 0x1ba4)]);                       // 0062a104 Physics.vVelocity
            Vector3 origin = new(mem.F32(actor + 0x1b90), mem.F32(actor + 0x1b94), mem.F32(actor + 0x1b98));   // Physics.vOrigin
            GlassSv_TouchBreak(glassId, origin, new Vector3(dir[0], dir[1], dir[2]));
            return;
        }
        int physObjId = mem.I32(other + (uint)GL.gentity_t.physObjId);
        if (eType != 6 || physObjId == 0)
            return;                                                                             // 0062a1b2..0062a1c8 [00585622..00585638]
        // A physics object: along its unit translational velocity, at its r.currentOrigin.
        Span<float> velocity = stackalloc float[3], angular = stackalloc float[3];
        Phys_ObjGetVelocities(physObjId, velocity, angular);                                    // 0062a1d9 00565190 [00585649 00685130] (GPhysEntity.cs)
        float[] unit = Vec3NormalizeTo(velocity);                                               // 0062a1e8 004cf7e0 [006d1f00]
        Vector3 at = new(mem.F32(other + GE.r_currentOrigin), mem.F32(other + GE.r_currentOrigin + 4),
            mem.F32(other + GE.r_currentOrigin + 8));                                           // 0062a246..0062a269
        GlassSv_TouchBreak(glassId, at, new Vector3(unit[0], unit[1], unit[2]));                // 0062a1f3..0062a28f
    }

    // ===== t6mp 004a8520: GlassSv_PredictTouch(ent) [t6zm 0061b1c0, instruction-identical] =====
    // The glass a moving entity is about to break. Nothing without glasses (numGlasses, t6mp 030e6c34 / t6zm 030bc2f4).
    // The velocity: a physics body's translational velocity (Phys_ObjGetVelocities 00685130 [00565190] for a non-zero
    // physObjId), else a vehicle's physics velocity (vehicle_t.phys.vel +0x20c), else a dog actor's physics velocity
    // (Physics.vVelocity +0x1b9c, G_IsSpeciesDog 00426cf0 [004d52a0]); any other entity: nothing.
    // Then the entity's absolute box moved by 0.15 s of that velocity (01046b98) lists the unbroken glasses it overlaps
    // (GlassSv_AreaGlasses 00473840 [0063b380], at most 0x400). For each one: its bounds, grown in z to their horizontal
    // width (ExpandBoundsToWidth 00466c90 [00547f00]) and moved back by the same offset, must touch the entity where it is
    // now (SV_EntityContact 004d8fc0 [005f31f0]); then in the glass outline's frame (MatrixInverseOrthogonal43 of
    // outlineAxis / outlineOrigin, 004a93d0 [005333d0]) the entity origin's height above the glass plane and the velocity
    // along its normal must have opposite signs (approaching) with more than 100 units/s (00c1112c) along it: the glass is
    // touched (GlassSv_Touch 005853e0 [00629f70] with glass->index; its third argument, 1, is unused).
    internal void GlassSv_PredictTouch(uint ent)
    {
        if (svGlassCount == 0)
            return;                                                                             // 004a852a
        Span<float> velocity = stackalloc float[3], angular = stackalloc float[3];
        int physObjId = mem.I32(ent + (uint)GL.gentity_t.physObjId);                            // 004a853f
        if (physObjId != 0)
            Phys_ObjGetVelocities(physObjId, velocity, angular);                                // 004a8554 00685130 (GPhysEntity.cs)
        else
        {
            uint veh = mem.U32(ent + (uint)GL.gentity_t.vehicle);                               // 004a8573
            uint source;
            if (veh != 0)
                source = veh + VehPhysVel;                                                      // 004a857d
            else
            {
                uint actor = mem.U32(ent + (uint)GL.gentity_t.actor);                           // 004a85a3
                if (actor == 0 || mem.I32(actor + 0xc) is not (0 or 3))                         // 004a85b5 00426cf0 G_IsSpeciesDog
                    return;
                source = actor + 0x1b9c;                                                        // 004a85cb Physics.vVelocity
            }
            velocity[0] = mem.F32(source);
            velocity[1] = mem.F32(source + 4);
            velocity[2] = mem.F32(source + 8);
        }
        const float Lookahead = 0.150000006f;                                                   // 01046b98
        float dx = velocity[0] * Lookahead, dy = velocity[1] * Lookahead, dz = velocity[2] * Lookahead;   // 004a85ff..004a8610
        uint absmin = ent + (uint)(GL.gentity_t.r + GL.entityShared_t.absmin);                  // 0x11c
        uint absmax = ent + (uint)(GL.gentity_t.r + GL.entityShared_t.absmax);                  // 0x128
        var mins = new Vector3(dx + mem.F32(absmin), dy + mem.F32(absmin + 4), dz + mem.F32(absmin + 8));
        var maxs = new Vector3(dx + mem.F32(absmax), dy + mem.F32(absmax + 4), dz + mem.F32(absmax + 8));
        List<uint> glasses = GlassSv_AreaGlasses(mins, maxs, 0x400);                            // 004a868e 00473840
        XMemory m = Database.Memory;
        Span<float> gmin = stackalloc float[3], gmax = stackalloc float[3];
        Span<float> outline = stackalloc float[12], inverse = stackalloc float[12];
        foreach (uint glass in glasses)
        {
            for (int k = 0; k < 3; ++k)
            {
                gmin[k] = m.F32(glass + L.Glass.absmin + (uint)(k * 4));                        // 004a86b4..004a86f4
                gmax[k] = m.F32(glass + L.Glass.absmax + (uint)(k * 4));
            }
            ExpandBoundsToWidth(gmin, gmax);                                                    // 004a8700 00466c90
            gmin[0] -= dx; gmin[1] -= dy; gmin[2] -= dz;                                        // 004a8705..004a8776
            gmax[0] -= dx; gmax[1] -= dy; gmax[2] -= dz;
            if (!SV_EntityContact(gmin, gmax, ent))                                             // 004a877c 004d8fc0
                continue;
            for (int k = 0; k < 12; ++k)
                outline[k] = m.F32(glass + L.Glass.outlineAxis + (uint)(k * 4));                // outlineAxis +0x54, outlineOrigin +0x78
            MatrixInverseOrthogonal43(outline, inverse);                                        // 004a8795 004a93d0
            // The normal row (column 2 of the outline axes): the velocity along it (plus vec3_origin.z, 00c8293c) and the
            // entity origin's signed height.
            float along = inverse[2] * velocity[0] + 0.0f;                                      // 004a87a6..004a87af
            along += inverse[5] * velocity[1];                                                  // 004a87d6
            along += inverse[8] * velocity[2];                                                  // 004a87f8
            float height = inverse[2] * mem.F32(ent + GE.r_currentOrigin) + inverse[11];        // 004a87b7..004a87bf
            height += inverse[5] * mem.F32(ent + GE.r_currentOrigin + 4);                       // 004a87f1
            height += inverse[8] * mem.F32(ent + GE.r_currentOrigin + 8);                       // 004a87fc
            if (!(0.0f > height * along))
                continue;                                                                       // 004a8803..004a880a (jbe)
            if (!(MathF.Abs(along) > 100.0f))
                continue;                                                                       // 004a880c..004a881a (andps 00bf0100, jbe)
            GlassSv_Touch(m.U32(glass + L.Glass.index), ent);                                   // 004a881c..004a8823 005853e0
        }
    }

    // ===== t6mp 00466c90: ExpandBoundsToWidth(mins, maxs) [t6zm 00547f00] =====
    // The wider horizontal extent (x unless x - y < 0; a NaN difference picks y), when it exceeds the height, grows the box
    // in z: half below, half above.
    internal static void ExpandBoundsToWidth(Span<float> mins, Span<float> maxs)
    {
        float x = maxs[0] - mins[0], y = maxs[1] - mins[1], z = maxs[2] - mins[2];              // 00466c98..00466caf
        float width = x - y >= 0.0f ? x : y;                                                    // 00466cb4..00466cc4 (comiss 00d2bf28, jae)
        if (!(width > z))
            return;                                                                             // 00466cc7 (jbe)
        float half = (width - z) * 0.5f;                                                        // 00466cd1 (00bd2234)
        mins[2] -= half;                                                                        // 00466cdd
        maxs[2] = half + maxs[2];                                                               // 00466ce6
    }

    // ===== t6mp 004a93d0: MatrixInverseOrthogonal43(source, destination) [t6zm 005333d0] =====
    // The transposed rotation (each element an x87 fld / fstp copy) and the translation (vec3_origin - origin) through it.
    internal static void MatrixInverseOrthogonal43(ReadOnlySpan<float> source, Span<float> destination)
    {
        destination[0] = X87CopyFloat(source[0]); destination[1] = X87CopyFloat(source[3]); destination[2] = X87CopyFloat(source[6]);
        destination[3] = X87CopyFloat(source[1]); destination[4] = X87CopyFloat(source[4]); destination[5] = X87CopyFloat(source[7]);
        destination[6] = X87CopyFloat(source[2]); destination[7] = X87CopyFloat(source[5]); destination[8] = X87CopyFloat(source[8]);   // 004a93d8..004a9412
        float x = 0.0f - source[9], y = 0.0f - source[10], z = 0.0f - source[11];               // 004a9415..004a9437 (00c82934)
        destination[9] = (destination[3] * y + destination[0] * x) + destination[6] * z;        // 004a943c..004a9455
        destination[10] = (destination[4] * y + x * destination[1]) + destination[7] * z;       // 004a945a..004a947c
        destination[11] = (destination[2] * x + y * destination[5]) + destination[8] * z;       // 004a9481..004a94a0
    }

    // fld m32 / fstp m32: exact for every value but a signalling NaN, which the load quiets (invalid masked).
    static float X87CopyFloat(float value)
    {
        uint bits = BitConverter.SingleToUInt32Bits(value);
        if ((bits & 0x7f800000) == 0x7f800000 && (bits & 0x007fffff) != 0)
            bits |= 0x00400000;
        return BitConverter.UInt32BitsToSingle(bits);
    }

    // The break every GlassSv_Touch arm shares: a glass with health left loses it all and, unless already shattered, shatters.
    void GlassSv_TouchBreak(uint glassId, Vector3 pos, Vector3 dir)
    {
        ref T6GlassServer rec = ref svGlasses[glassId];
        if (0.0f >= rec.Health)
            return;                                                                             // 00629ff7 jae
        uint state = rec.State & 0xf;
        rec.Health = 0.0f;                                                                      // 0062a002
        if (state == 2)
            return;
        GlassSv_Shatter(ref rec, pos, dir);
    }

    // ===== t6zm 006936b0: GlassesServer::Update (t6mp 006551d0, G_RunFrame's tail) =====
    // A cracked glass loses crackedDamageRate * glassDamageMultiplier * frametime / 1000 health a frame and shatters (no
    // direction, no position) below 0. Then the timed shatter (shatterAllGlass with an interval): while the server time is
    // past nextShatterTime, a random unbroken glass takes 1 damage of means 3 or 2 along a random direction.
    internal void GlassesServer_Update()
    {
        if (svGlassCount == 0)
            return;                                                                             // 006936b6
        float mult = GlassDamageMultiplier();                                                   // 006936c9 005ff860
        for (uint i = 0; i < svGlassCount; ++i)
        {
            ref T6GlassServer rec = ref svGlasses[i];
            if ((rec.State & 0xf) != 1)
                continue;                                                                       // 006936e3..006936ec
            float loss = rec.CrackedDamageRate * mult;
            loss *= (float)LevelI32(GL.level_locals_t.frametime);
            loss *= 0.00100000005f;                                                             // 006936fa..0069370c (c5afc4)
            float health = rec.Health - loss;
            rec.Health = health;                                                                // 00693723
            if (!(0.0f > health) || (rec.State & 0xf) == 2)
                continue;                                                                       // 00693728..00693737
            GlassSv_Shatter(ref rec, Vector3.Zero, Vector3.Zero);                               // 00693739..006937ab (vec3_origin c78ba4)
        }
        if (!(svGlassNextShatterTime > 0))
            return;                                                                             // 006937bb
        do
        {
            if (!(svs_time > svGlassNextShatterTime))
                return;                                                                         // 006937d0..006937d7
            int intact = 0;
            for (uint i = 0; i < svGlassCount; ++i)
                if ((svGlasses[i].State & 0xf) != 2)
                    ++intact;
            if (intact <= 0)
            {
                svGlassNextShatterTime = 0;                                                     // 00693909
                continue;
            }
            int pick = T6GrenadeMath.Irand(ref SharedHoldrand, 0, intact);                      // 0069380b 00427aa0
            for (uint i = 0; i < svGlassCount; ++i)
            {
                if ((svGlasses[i].State & 0xf) == 2)
                    continue;
                if (pick-- != 0)
                    continue;                                                                   // 0069382b..00693830
                float pitch = (float)T6GrenadeMath.FlrandX87(ref SharedHoldrand, 0.0f, 360.0f);     // 0069385e (bdca64)
                float yaw = (float)T6GrenadeMath.FlrandX87(ref SharedHoldrand, -90.0f, 90.0f);      // 00693882 (c1dc94 / c1bf88)
                Span<float> axis = stackalloc float[9];
                GscBuiltinsCommon.AnglesToAxis([pitch, yaw, 0.0f], axis);                       // 006938a6 00429360
                int mod = T6GrenadeMath.FlrandX87(ref SharedHoldrand, 0.0f, 1.0f) > 0.5 ? 3 : 2;   // 006938c4..006938df (be308c)
                GlassSv_Damage(i, 1, mod, GlassVec(svGlasses[i].Glass + L.Glass.origin), new Vector3(axis[0], axis[1], axis[2]));   // 006938fa
                break;
            }
            svGlassNextShatterTime += svGlassShatterIntervalsMS;                                // 00693902
        }
        while (svGlassNextShatterTime > 0);                                                     // 0069390f
    }

    // ===== t6zm 0061e260: GlassesServer::WriteSnapshotToClient(msg, sinceTime) (t6mp 00697570) =====
    // Nothing for a level without glass. With a delta base (sinceTime >= 1) and no record changed since it: bit 0. Otherwise
    // bit 1, then the full table (bit 1, the count, per record its state in 2 bits and, shattered, the hit position and
    // direction as 6 raw floats) or, when that is larger than the changes, the changes (bit 0, the change count, per changed
    // record its index in 10 bits, its state and the floats of a shattered one); always the 0x75ca end marker.
    // The port sends every snapshot whole (no delta base: SV_WriteSnapshotToClient's `sinceTime 0` arm), so the extension is
    // the full table. The blob is its own msg_t (bit 0 at byte 0), sized so it never overflows.
    internal byte[]? GlassSv_BuildSnapshot(int sinceTime = 0)
    {
        uint count = svGlassCount;
        if (count == 0)
            return null;                                                                        // 0061e26d
        var msg = new T6GlassMsg(8 + (int)count * 26);
        bool full = true;
        if (sinceTime >= 1)
        {
            uint changed = 0, changedShattered = 0, shattered = 0;
            for (uint i = 0; i < count; ++i)
            {
                uint state = svGlasses[i].State & 0xf;
                if (state == 2) ++shattered;
                if (svGlasses[i].StateChangeTime >= sinceTime)
                {
                    ++changed;
                    if (state == 2) ++changedShattered;
                }
            }
            if (changed == 0)
            {
                msg.WriteBit0();                                                                // 0061e2c0 00701c90
                msg.WriteShort(0x75ca);
                return msg.ToArray();
            }
            full = !((shattered * 96 + count) * 2 > (changed + changedShattered * 16) * 12);    // 0061e2dd..0061e2f5
        }
        msg.WriteBit1();                                                                        // 0061e304 0046f320
        if (full)
        {
            msg.WriteBit1();
            msg.WriteShort((short)count);                                                       // 0061e31c 0067b730
            for (uint i = 0; i < count; ++i)
                WriteGlassRecord(msg, i);
        }
        else
        {
            msg.WriteBit0();                                                                    // 0061e3cf
            uint changed = 0;
            for (uint i = 0; i < count; ++i)
                if (svGlasses[i].StateChangeTime >= sinceTime) ++changed;
            msg.WriteShort((short)changed);
            for (uint i = 0; i < count; ++i)
            {
                if (svGlasses[i].StateChangeTime < sinceTime)
                    continue;                                                                   // 0061e3f4
                msg.WriteBits(i, 10);                                                           // 0061e401 00481e70
                WriteGlassRecord(msg, i);
            }
        }
        msg.WriteShort(0x75ca);                                                                 // 0061e49f
        return msg.ToArray();
    }

    void WriteGlassRecord(T6GlassMsg msg, uint i)
    {
        ref T6GlassServer rec = ref svGlasses[i];
        uint state = rec.State & 0xf;
        msg.WriteBits(state, 2);                                                                // 0061e33d 00481e70
        if (state != 2)
            return;
        msg.WriteFloat(rec.HitPos.X); msg.WriteFloat(rec.HitPos.Y); msg.WriteFloat(rec.HitPos.Z);   // 0061e35a.. 00662fd0
        msg.WriteFloat(rec.HitDir.X); msg.WriteFloat(rec.HitDir.Y); msg.WriteFloat(rec.HitDir.Z);
    }

    /// <summary>The extensions of a snapshot with the current glass section (retail writes svGlasses as it is now, an
    /// archived frame included).</summary>
    IReadOnlyDictionary<string, byte[]> WithGlassSnapshot(IReadOnlyDictionary<string, byte[]> extensions)
    {
        byte[]? glass = GlassSv_BuildSnapshot();
        if (glass is null && !extensions.ContainsKey(GlassStateExtension))
            return extensions;
        var result = new Dictionary<string, byte[]>(extensions, StringComparer.Ordinal);
        if (glass is null) result.Remove(GlassStateExtension);
        else result[GlassStateExtension] = glass;
        return result;
    }
}

/// <summary>
/// The msg_t writes the glass section uses (t6zm): bits go into bytes allocated on demand at cursize (bit 0 first), the
/// whole-byte writes go at cursize, little-endian (Swap_Init 006929a0 installs the no-swap BigShort / BigLong on x86).
/// </summary>
internal sealed class T6GlassMsg(int maxsize)
{
    readonly byte[] data_ = new byte[maxsize];
    int cursize_, bit_;
    public bool Overflowed { get; private set; }

    public byte[] ToArray() => data_.AsSpan(0, cursize_).ToArray();

    void PutBit(bool one)
    {
        if ((bit_ & 7) == 0)
        {
            data_[cursize_] = 0;
            bit_ = cursize_ * 8;
            ++cursize_;
        }
        if (one) data_[bit_ >> 3] |= (byte)(1 << (bit_ & 7));
        ++bit_;
    }

    // 0046f320 MSG_WriteBit1 / 00701c90 MSG_WriteBit0: overflow when no byte is left.
    public void WriteBit1() { if (cursize_ >= data_.Length) Overflowed = true; else PutBit(true); }
    public void WriteBit0() { if (cursize_ >= data_.Length) Overflowed = true; else PutBit(false); }

    // 00481e70 MSG_WriteBits(value, bits): overflow when fewer than 4 bytes are left; then bit by bit from bit 0.
    public void WriteBits(uint value, int bits)
    {
        if (data_.Length - cursize_ < 4) { Overflowed = true; return; }
        int v = (int)value;
        for (int i = 0; i < bits; ++i)
        {
            PutBit((v & 1) != 0);
            v >>= 1;
        }
    }

    // 0067b730 MSG_WriteShort.
    public void WriteShort(short value)
    {
        if (cursize_ + 2 > data_.Length) { Overflowed = true; return; }
        BitConverter.TryWriteBytes(data_.AsSpan(cursize_), value);
        cursize_ += 2;
    }

    // 00662fd0 MSG_WriteFloat -> 0057d8e0 MSG_WriteLong of the float's bits.
    public void WriteFloat(float value)
    {
        if (cursize_ + 4 > data_.Length) { Overflowed = true; return; }
        BitConverter.TryWriteBytes(data_.AsSpan(cursize_), BitConverter.SingleToInt32Bits(value));
        cursize_ += 4;
    }
}
