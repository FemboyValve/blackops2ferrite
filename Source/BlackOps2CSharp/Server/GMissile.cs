using System.Numerics;
using T6.Content.Gsc;
using T6.Content.Loader;

namespace T6.Game;

// ============================================================================
// The server's missile frame, from the t6mp image: G_RunMissileInternal (t6mp 00690e70, reached through the thunk 006a29b0),
// MissileTrajectory (00837710), G_MissileTrace (004ac240) and their small helpers. The recovered source (g_missile.cpp) is the map; every
// constant, branch and float order below was read from the t6mp instructions (addresses on each line). The grenade family
// (handler 0xa) is complete; what the rocket / guided / physics / TV-guided / bomb paths need is a loud trap at its t6mp address.
//
// The entity members are at their t6mp offsets: pos trajectory +0xc, apos +0x30, weapon +0xe4, eType +0xd8, eFlags +4, origin +0x134,
// angles +0x140, ownerNum +0x14c, clipmask +0x198, handler +0x172, nextthink +0x1a4, parent +0x1a0, missile union +0x22c.
// ============================================================================

/// <summary>trace_t as the missile code uses it (t6mp: normal +0, fraction +0x10, sflags +0x14, cflags +0x18, hitType +0x1c, hitId +0x20,
/// partName +0x22, partGroup +0x24, allsolid +0x2a, startsolid +0x2b).</summary>
internal sealed class T6MissileTrace
{
    public Vector3 Normal;
    public float Fraction;
    public uint Sflags;
    public uint Cflags;
    public int HitType;
    public int HitId;
    public ushort ModelIndex;
    public ushort PartName;
    public ushort PartGroup;
    public bool AllSolid;
    public bool StartSolid;

    /// <summary>The surface type of the hit's surface flags (sflags &gt;&gt; 20 &amp; 0x3f).</summary>
    public int SurfaceType => (int)((Sflags >> 20) & 0x3f);

    public static T6MissileTrace From(in T6Trace t) => new()
    {
        Normal = t.Normal, Fraction = t.Fraction, Sflags = t.Sflags, Cflags = t.Cflags ?? 0,
        HitType = t.HitType, HitId = t.HitId, AllSolid = t.AllSolid, StartSolid = t.StartSolid,
    };

    public void CopyFrom(T6MissileTrace o)
    {
        Normal = o.Normal; Fraction = o.Fraction; Sflags = o.Sflags; Cflags = o.Cflags; HitType = o.HitType; HitId = o.HitId;
        ModelIndex = o.ModelIndex; PartName = o.PartName; PartGroup = o.PartGroup; AllSolid = o.AllSolid; StartSolid = o.StartSolid;
    }
}

internal sealed partial class T6ServerGame
{
    // gentity_t / missile members by t6mp offset.
    const uint MissileTravelDistance = 0x238;       // missile union: the distance flown (airburst / activate-distance weapons)
    const uint MissileTimeStamp = 0x22c;            // missile union +0: the last AI event time of a grenade
    const uint MissileSurfaceNormal = 0x23c;        // missile union +0x10: the surface normal a stuck missile rests on (3 floats)
    const uint MissileFlags = 0x24c;                // missile union +0x20: bit 2 / 8 / 0x10 state flags
    const int ViewLockedKind = 0x47c;               // gclient ps: the view-lock kind (2: a turret / vehicle gunner of a controlled missile)

    /// <summary>entityHandlers[handler].methodOfDeath / splash method of death (t6mp table 00d4d300 +0x28 / +0x2c): the grenade handler 0xa
    /// is MOD_GRENADE / MOD_GRENADE_SPLASH (3 / 4), the rocket handler 0xc MOD_PROJECTILE / MOD_PROJECTILE_SPLASH (5 / 6).</summary>
    static int HandlerMethodOfDeath(int handler) => handler switch { 0xa => 3, 0xc => 5, _ => 0 };

    static int HandlerSplashMethodOfDeath(int handler) => handler switch { 0xa => 4, 0xc => 6, _ => 0 };

    bool HostMigrationActive => mem.U8(T6GameMemory.Level(GL.level_locals_t.hostMigrationActive)) != 0;

    Vector3 EntOrigin(uint ent) => new(mem.F32(ent + GE.r_currentOrigin), mem.F32(ent + GE.r_currentOrigin + 4), mem.F32(ent + GE.r_currentOrigin + 8));

    void SetEntOrigin(uint ent, Vector3 v)
    {
        mem.F32(ent + GE.r_currentOrigin) = v.X;
        mem.F32(ent + GE.r_currentOrigin + 4) = v.Y;
        mem.F32(ent + GE.r_currentOrigin + 8) = v.Z;
    }

    /// <summary>The unit vector of (x, y, z) the way the compiled code builds it: the SSE length, 1 for a length that is not positive.</summary>
    static float LengthSse(float x, float y, float z) => MathF.Sqrt(y * y + x * x + z * z);

    // ===== t6mp 00623a60 -> 009403a0: BG_ValidateOrigin(point, center) =====
    // Each axis (x / y +-32768, z +-65536 around the map center) in the truncated range [trunc(c - r), trunc(c + r)].
    bool BG_ValidateOrigin(Vector3 point, ReadOnlySpan<float> center)
    {
        static bool In(float p, float c, float r) => (int)p <= (int)(c + r) && (int)p >= (int)(c - r);
        return In(point.Z, center[2], 65536.0f) && In(point.X, center[0], 32768.0f) && In(point.Y, center[1], 32768.0f);
    }

    // ===== t6mp 005e2020: the client is a gunner of a missile with guidance type 2 =====
    bool ClientControlsGuidedMissile(uint client)
    {
        if ((mem.U32(client + (uint)GL.playerState_s.eFlags2) & 0x10000000) == 0)
            return false;
        short locked = mem.I16(client + (uint)GL.playerState_s.viewlocked_entNum);
        if (locked == 0x3ff)
            return false;
        uint e = T6GameMemory.Ent(locked);
        if (mem.U8(e + GE.r_inuse) == 0 || mem.U16(e + GE.s_eType) != 4)
            return false;
        return WeaponDefs.Def(mem.U32(e + (uint)GL.entityState_s.weapon)).guidedMissileType == 2;
    }

    // ===== t6mp 00831180: IsMissileClientControlled(ent) (the owner controls this missile) =====
    bool IsMissileClientControlled(uint ent)
    {
        ushort owner = mem.U16(ent + GE.r_ownerNum);
        if (owner == 0)
            return false;
        uint client = mem.U32(T6GameMemory.Ent(owner - 1) + GE.client);
        if (client == 0 || !ClientControlsGuidedMissile(client))
            return false;
        return mem.I16(client + (uint)GL.playerState_s.viewlocked_entNum) == mem.I32(ent + GE.s_number);
    }

    // ===== t6mp 0046e350 (g_missile.cpp 005a83a0): G_ClearMissileClientControlled(ent) =====
    internal bool G_ClearMissileClientControlled(uint ent)
    {
        if (!IsMissileClientControlled(ent))
            return false;
        uint client = mem.U32(T6GameMemory.Ent(mem.U16(ent + GE.r_ownerNum) - 1) + GE.client);
        mem.U32(client + (uint)GL.playerState_s.eFlags2) &= 0xefffffffu;
        mem.I16(client + (uint)GL.playerState_s.viewlocked_entNum) = 0x3ff;
        return true;
    }

    // ===== g_missile.cpp / source_part58.cpp 005a9e60: G_LinkPlayerToRocket(ent, player) =====
    internal void G_LinkPlayerToRocket(uint ent, uint player)
    {
        uint client = mem.U32(player + GE.client);
        if ((mem.U32(client + (uint)GL.playerState_s.eFlags) & 0x300u) != 0)
        {
            short locked = mem.I16(client + (uint)GL.playerState_s.viewlocked_entNum);
            uint lockedEnt = T6GameMemory.Ent(locked);
            if (mem.U16(lockedEnt + GE.s_eType) == 0xb)
                G_ClientStopUsingTurret(lockedEnt);
        }
        uint weapFlags = mem.U32(client + (uint)GL.playerState_s.weapFlags);
        weapFlags = (weapFlags | 0x200u) & 0xffdfffffu;
        mem.U32(client + (uint)GL.playerState_s.weapFlags) = weapFlags;
        mem.I16(client + (uint)GL.playerState_s.viewlocked_entNum) = (short)mem.I32(ent + GE.s_number);
        for (uint i = 0; i < 3; ++i)
            mem.F32(client + (uint)GL.playerState_s.linkAngles + i * 4) = mem.F32(client + (uint)GL.playerState_s.viewangles + i * 4);
    }

    // ===== t6mp 00831a40 (source_part59.cpp 005a9ef0): G_UnlinkPlayerToRocket(ent) =====
    internal void G_UnlinkPlayerToRocket(uint ent)
    {
        ushort parent = mem.U16(ent + (uint)GL.gentity_t.parent);
        if (parent == 0)
            return;
        uint client = mem.U32(T6GameMemory.Ent(parent - 1) + GE.client);
        if (client == 0)
            return;
        if ((mem.U32(client + (uint)GL.playerState_s.eFlags) & 0x300u) == 0)
            mem.I16(client + (uint)GL.playerState_s.viewlocked_entNum) = 0x3ff;
        mem.U32(client + (uint)GL.playerState_s.weapFlags) &= 0xfffffdffu;
    }

    /// <summary>SV_PointContents(point, passEntityNum, contentmask) (t6mp 005f49f0): the static world's contents at the point (the
    /// position test of the provider geometry) or'ed with those of the entities whose box holds it. An entity with matching contents
    /// there traps (its point test is not ported).</summary>
    int SV_PointContents(Vector3 point, int passEntityNum, uint mask)
    {
        T6CmTrace.Result world = T6CmTrace.PositionTest(LevelCollision.Geometry, point, Vector3.Zero, Vector3.Zero, mask);   // 005f4a06 00678c30
        int contents = world.StartSolid ? (int)(world.Contents & mask) : 0;
        if (!worldSectorsMapped_)
            return contents;
        foreach (int number in SV_AreaEntities([point.X, point.Y, point.Z], [point.X, point.Y, point.Z], (int)mask))
        {
            if (number == passEntityNum)
                continue;
            throw Trap(0x006f30d0, $"SV_PointContents: entity {number} holds the point with contents in the mask (the entity point test is not ported)");
        }
        return contents;
    }

    // ===== t6mp 004ac240: G_MissileTrace(results, start, end, passEntityNum, contentmask, weapon) =====
    // A weapon that is not plantable traces a point through G_LocationalTrace; a plantable one sweeps the capsule of the
    // missilePlantableSize dvar (mins (-s -s 0), maxs (s s 2s)). A start in solid ends the trace at fraction 0 with the normal
    // pointing from the end back to the start.
    T6MissileTrace G_MissileTrace(Vector3 start, Vector3 end, int passEntityNum, uint contentMask, uint weapon)
    {
        T6Trace t;
        if (!WeaponDefs.Def(weapon).plantable)
            t = G_LocationalTrace(start, end, passEntityNum, contentMask);                        // 004ac30e 004a25f0
        else
        {
            float size = DvarFloatOrZero("missilePlantableSize");                               // 004ac260 005be6f0
            var mins = new Vector3(-size, -size, 0.0f);
            var maxs = new Vector3(size, size, size + size);
            t = GTraceWorld.HandlerTrace(start, mins, maxs, end, passEntityNum, contentMask);   // 004ac2e4 0057cc20 (G_TraceCapsule)
        }
        T6MissileTrace r = T6MissileTrace.From(t);
        if (r.StartSolid)
        {
            r.Fraction = 0.0f;                                                                  // 004ac323
            float dx = start.X - end.X, dy = start.Y - end.Y, dz = start.Z - end.Z;
            float len = LengthSse(dx, dy, dz);
            float inv = 1.0f / (-len < 0.0f || float.IsNaN(len) ? len : 1.0f);
            r.Normal = new Vector3(inv * dx, dy * inv, dz * inv);                               // 004ac37f..004ac39b
        }
        return r;
    }

    // ===== t6zm 00831210: RunMissile_BroadcastActorEvents(ent) (register call, esi = ent) =====
    // The AI danger events of a missile in flight from its current origin to every team, default radius: a grenade
    // handler's (method of death 3) offhand weapon pings grenade danger (9) at most once per 250 ms (+22c), every
    // other missile pings projectile danger (10) each frame.
    void RunMissile_BroadcastActorEvents(uint ent)
    {
        int methodOfDeath = HandlerMethodOfDeath(mem.U8(ent + GE.handler));                     // 00831224 d43208
        T6WeaponDef def = WeaponDefs.Def(mem.U32(ent + (uint)GL.entityState_s.weapon));          // 0083122b 004efcd0
        if (methodOfDeath != 3)
        {
            Actor_BroadcastPointEvent(ent, 10, -1, EntOrigin(ent), 0f);                         // 00831297 00458d60
            return;
        }
        if (def.offhandClass == T6OffhandClass.OFFHAND_CLASS_NONE) return;                     // 00831239 def+60
        if (level_time - mem.I32(ent + 0x22c) < 250) return;
        Actor_BroadcastPointEvent(ent, 9, -1, EntOrigin(ent), 0f);                              // 0083126c 00458d60
        mem.I32(ent + 0x22c) = level_time;
    }

    // ===== t6mp 00836a40: RunMissile_CreateWaterSplash(ent, pos, trace) =====
    // EV_PLAY_FX 0x47 temp entity at the water hit with the trace normal direction, the surface type, the missile's number and weapon.
    void RunMissile_CreateWaterSplash(uint ent, Vector3 pos, T6MissileTrace trace)
    {
        float speed = LengthSse(mem.F32(ent + GE.s_pos + TrajectoryDelta), mem.F32(ent + GE.s_pos + TrajectoryDelta + 4), mem.F32(ent + GE.s_pos + TrajectoryDelta + 8));
        _ = speed;                                                                              // 00836a6b: computed, not used by the event
        uint temp = G_TempEntity([pos.X, pos.Y, pos.Z], 0x47);                                                    // 00836a76 006e8150
        mem.I32(temp + (uint)GL.entityState_s.eventParm) = DirToByte(trace.Normal);              // 00836a83 (the direction byte)
        mem.U8(temp + (uint)GL.entityState_s.un1) = 0;                                          // 00836a8c
        mem.U8(temp + (uint)GL.entityState_s.surfType) = (byte)trace.SurfaceType;               // 00836a9c
        mem.U16(temp + (uint)GL.entityState_s.otherEntityNum) = (ushort)mem.I32(ent + GE.s_number);   // 00836aa5
        mem.U32(temp + (uint)GL.entityState_s.weapon) = mem.U32(ent + (uint)GL.entityState_s.weapon);   // 00836aac
    }

    // ===== t6mp 00837710: MissileTrajectory(ent, out nextPosition) (register call, eax = ent) =====
    // An origin outside the map frees the missile (a controlled one releases its player first) with the "death" notify. Otherwise the
    // missile's next position is its trajectory at level.time: a stationary / linear / interpolated / physics trajectory type
    // answers its base, every other the evaluated trajectory. A rocket (handler 0xc) off a linear trajectory, once its launch time has
    // passed, takes the rocket flight step (GRocket.cs: RocketFlightStep).
    bool MissileTrajectory(uint ent, Span<float> next)
    {
        T6WeaponDef def = WeaponDefs.Def(mem.U32(ent + (uint)GL.entityState_s.weapon));          // 00837732 005846f0
        if (!BG_ValidateOrigin(EntOrigin(ent), mapCenterBounds))                                 // 0083773f..00837746 00623a60
        {
            if (IsMissileClientControlled(ent))                                                 // 00837754
                G_ClearMissileClientControlled(ent);                                            // 0083775e
            GscVm.Scr_NotifyNum(inst, mem.I32(ent + GE.s_number), 0, scr_const["death"], 0);    // 00837771 00415b40
            G_FreeEntity(ent);                                                                  // 00837777 0069a630
            return false;
        }
        if (level_time > mem.I32(ent + GrenadeStateLaunchTime) && mem.U8(ent + GE.s_pos) != 3
            && mem.U8(ent + GE.handler) == 0xc && def.weapType != 5 && def.guidedMissileType != 4)
            return RocketFlightStep(ent, def, next);                                            // 008377c4..00837b30
        byte type = mem.U8(ent + GE.s_pos);
        if (type is 0 or 1 or 0xe or 0xa)
        {
            for (uint i = 0; i < 3; ++i)
                next[(int)i] = mem.F32(ent + GE.s_pos + TrajectoryBase + i * 4);                // 00837b18
            return true;
        }
        BG_EvaluateTrajectory(ent + GE.s_pos, level_time, next);                                // 00837b08 0047f7a0
        return true;
    }

    // ===== t6mp 00690e70, 0069150a..00691a7c: a bounce-enabled missile (eFlags 0x1000000) settles on what it hit =====
    // A sticky / floor-sticking weapon whose hit surface is level re-traces 0.135 above the surface to 1.5 below it and moves onto the
    // new hit; a hit on a player holding a riot shield pushes the missile out of the shield; any other missile that hit nothing, or hit a
    // floor, probes for the ground just below (1.5 units; none for the stick-to-all weapons).
    void MissileBounceFlagAdjust(uint ent, T6WeaponDef def, T6MissileTrace tr, int passEnt, uint weapon, ref Vector3 hit, ref Vector3 end)
    {
        float f = tr.Fraction;
        float normalZ = tr.Normal.Z;
        int stickiness = def.stickiness;
        Vector3 o = EntOrigin(ent);
        uint clipmask = (uint)mem.I32(ent + GE.clipmask);
        uint posBase = ent + GE.s_pos + TrajectoryBase;
        if (stickiness == 1 || ((stickiness == 3 || stickiness == 4) && normalZ > 0.7f))
        {
            if (!(1.0f > f))
                return;                                                                         // 006918b7
            var start = new Vector3(tr.Normal.X * 0.135f + o.X, tr.Normal.Y * 0.135f + o.Y, tr.Normal.Z * 0.135f + o.Z);   // 006918e2..0069191b
            end = new Vector3(o.X - tr.Normal.X * 1.5f, o.Y - tr.Normal.Y * 1.5f, o.Z - tr.Normal.Z * 1.5f);              // 0069193d..00691951
            T6MissileTrace probe = G_MissileTrace(start, end, passEnt, clipmask, weapon);       // 00691968 004ac240
            if (probe.Fraction == 1.0f)
                return;                                                                         // 00691984
            tr.CopyFrom(probe);
            float f2 = probe.Fraction;
            var e0 = new Vector3((end.X - start.X) * f2 + start.X, (end.Y - start.Y) * f2 + start.Y, (end.Z - start.Z) * f2 + start.Z);   // 006919e4..00691a08
            float dx = e0.X - end.X, dy = e0.Y - end.Y, dz = e0.Z - end.Z;                      // 00691a0e..00691a3d
            mem.F32(posBase) = dx + mem.F32(posBase);                                           // 00691a1a
            mem.F32(posBase + 4) = dy + mem.F32(posBase + 4);
            mem.F32(posBase + 8) = dz + mem.F32(posBase + 8);
            hit = e0;                                                                           // 00691a5c
            SetEntOrigin(ent, new Vector3(dx + e0.X, dy + e0.Y, dz + e0.Z));                    // 00691a50..00691a77
            return;
        }
        if (1.0f > f)                                                                           // 00691548
        {
            int hitId = Trace_GetEntityHitId(tr);                                               // 00691556 004ac3d0
            if (hitId < 0x12)
            {
                // 00691568..006916f2: a player was hit: only one holding a riot shield (weapon type 8) matters.
                uint hitClient = mem.U32(T6GameMemory.Ent(hitId) + GE.client);
                if (WeaponDefs.Def(mem.U32(hitClient + (uint)GL.playerState_s.weapon)).weapType != 8)
                    return;                                                                     // 0069159a
                // 006915a0..006916f2: a missile flying against the way the shield bearer moves is pushed along with him, a fifth of
                // his velocity (units per second) at once.
                uint velocity = hitClient + (uint)GL.playerState_s.velocity;
                float vx = mem.F32(velocity), vy = mem.F32(velocity + 4), vz = mem.F32(velocity + 8);
                float bearerInverse = T6PmoveShared.InverseLength((vx * vx + vy * vy) + vz * vz, out _);   // 006915af 006d1f00
                float bx = vx * bearerInverse, by = vy * bearerInverse, bz = vz * bearerInverse;
                Span<float> flight = stackalloc float[3];
                uint pos = ent + GE.s_pos;
                if (mem.U8(pos) == 1)
                {
                    float tx = mem.F32(pos + TrajectoryDelta), ty = mem.F32(pos + TrajectoryDelta + 4), tz = mem.F32(pos + TrajectoryDelta + 8);
                    float trInverse = T6PmoveShared.InverseLength((tx * tx + ty * ty) + tz * tz, out _);   // 006915ed 006d1f00
                    flight[0] = tx * trInverse;
                    flight[1] = ty * trInverse;
                    flight[2] = tz * trInverse;
                }
                else
                    BG_EvaluateTrajectoryDelta(pos, level_time, flight);                        // 00691609 0051c720
                float flightInverse = T6PmoveShared.InverseLength((flight[0] * flight[0] + flight[1] * flight[1]) + flight[2] * flight[2], out _);   // 0069161e 006d1f00
                float fx = flight[0] * flightInverse, fy = flight[1] * flightInverse, fz = flight[2] * flightInverse;
                float against = fy * by + fx * bx;                                              // 00691625..0069163d
                against += fz * bz;                                                             // 00691641..0069164d
                if (!(0.0f > against))
                    return;                                                                     // 00691657
                float px = vx * 0.2f, py = vy * 0.2f, pz = vz * 0.2f;                           // 00691660..00691682 [c5d35c]
                mem.F32(posBase) = px + mem.F32(posBase);                                       // 006916af..006916d1
                mem.F32(posBase + 4) = py + mem.F32(posBase + 4);
                mem.F32(posBase + 8) = pz + mem.F32(posBase + 8);
                SetEntOrigin(ent, new Vector3(px + o.X, py + o.Y, pz + o.Z));                   // 006916d6..006916ed
                return;
            }
        }
        if (!(f == 1.0f || (f < 1.0f && normalZ > 0.7f)))
            return;                                                                             // 0069170b..00691724
        float zOffset = stickiness == 2 ? 0.0f : 1.5f;                                          // 0069172e..00691748
        var from = new Vector3(o.X, o.Y, o.Z + 0.135f);                                         // 00691777
        end = new Vector3(o.X, o.Y, o.Z - zOffset);                                             // 00691787..006917aa
        T6MissileTrace ground = G_MissileTrace(from, end, passEnt, clipmask, weapon);           // 006917b0 004ac240
        if (ground.Fraction == 1.0f)
            return;                                                                             // 006917cc
        tr.CopyFrom(ground);
        float g = ground.Fraction;
        float hitZ = (end.Z - from.Z) * g + from.Z;                                             // 0069182c..0069183c
        float hitX = (end.X - from.X) * g + from.X;                                             // 0069185d..00691861
        float hitY = (end.Y - from.Y) * g + from.Y;                                             // 00691867..0069186b
        mem.F32(posBase + 8) = hitZ + zOffset - mem.F32(ent + GE.r_currentOrigin + 8) + mem.F32(posBase + 8);   // 00691842..00691858
        mem.F32(ent + GE.r_currentOrigin + 8) = hitZ;                                           // 00691871
        mem.F32(ent + GE.r_currentOrigin) = hitX;                                               // 0069187c
        mem.F32(ent + GE.r_currentOrigin + 4) = hitY;
        hit = new Vector3(hitX, hitY, hitZ);                                                    // 00691876..0069189f
        mem.F32(ent + GE.r_currentOrigin + 8) = mem.F32(ent + GE.r_currentOrigin + 8) + zOffset;   // 00691885..0069189f
    }

    // ===== t6mp 004ac3d0: Trace_GetEntityHitId(trace) =====
    static int Trace_GetEntityHitId(T6MissileTrace tr) => tr.HitType switch
    {
        2 or 3 or 4 => 0x3fe,
        1 => (ushort)tr.HitId,
        _ => 0x3ff,
    };

    // ===== t6mp 00691b42..00691caa: a bomb (weapon type 5) that hit something =====
    // Re-traces the span just before the hit; one that ended in the sky pulls the missile back to the hit, else the impact is run.
    void MissileBombImpact(uint ent, T6MissileTrace tr, Vector3 dir, Vector3 hit, Vector3 end, int passEnt, uint weapon)
    {
        Vector3 o = EntOrigin(ent);
        uint clipmask = (uint)mem.I32(ent + GE.clipmask);
        var back = new Vector3((end.X - o.X) + o.X, (end.Y - o.Y) + o.Y, (end.Z - o.Z) + o.Z);   // 00691b48..00691b8a
        T6MissileTrace probe = G_MissileTrace(back, o, passEnt, clipmask, weapon);              // 00691ba0 004ac240
        if ((probe.Sflags & 4) == 0)
        {
            var far = new Vector3((end.X - o.X) * 2.0f + o.X, (end.Y - o.Y) * 2.0f + o.Y, (end.Z - o.Z) * 2.0f + o.Z);   // 00691c08..00691c6a
            probe = G_MissileTrace(far, o, passEnt, clipmask, weapon);                          // 00691c76 004ac240
            if ((probe.Sflags & 4) == 0)
            {
                MissileImpact(ent, probe, dir, hit);                                            // 00691c9c 008351d0
                return;
            }
        }
        float f = probe.Fraction;
        SetEntOrigin(ent, new Vector3((o.X - end.X) * f + end.X, (o.Y - end.Y) * f + end.Y, (o.Z - end.Z) * f + end.Z));   // 00691baf..00691bfc
    }

    // ===== t6mp 008321d0: Missile_PenetrateGlass(trace, ent, start, end, damage, bool) =====
    void Missile_PenetrateGlass(T6MissileTrace tr, uint ent, Vector3 start, Vector3 end, int damage, bool flag)
    {
        // Static glass and dynamic-world hits resolve to ENTITYNUM_WORLD, so this
        // helper only penetrates damageable entity glass (004ac3d0 / 008321ee).
        int hit = Trace_GetEntityHitId(tr);
        if (hit >= 0x3fe) return;
        uint target = T6GameMemory.Ent(hit);
        if (mem.U8(target + GE.takedamage) == 0 || damage == 0) return;
        Span<float> velocity = stackalloc float[3];
        BG_EvaluateTrajectoryDelta(ent + GE.s_pos, level_time, velocity);
        float speedSquared = velocity[1] * velocity[1] + velocity[0] * velocity[0] + velocity[2] * velocity[2];
        if (1.0f > speedSquared) return; // COMISS also permits unordered (NaN).
        if (!flag)
        {
            ushort owner = mem.U16(ent + GE.r_ownerNum);
            uint attacker = owner == 0 ? 0 : T6GameMemory.Ent(owner - 1);
            if (mem.U32(target + (uint)GL.gentity_t.destructible) != 0 && damage < 1000)
                damage = 1000;
            Vector3 origin = EntOrigin(ent);
            G_Damage(target, ent, attacker, [velocity[0], velocity[1], velocity[2]],
                [origin.X, origin.Y, origin.Z], damage, 0, 0x10,
                mem.U32(ent + (uint)GL.entityState_s.weapon), tr.PartGroup, tr.ModelIndex, tr.PartName, 0, 0);
        }
        // Damage may alter the contents or owner. Read both after the callback,
        // retrace the original span, and mutate the caller's complete trace.
        int contents = mem.I32(target + GE.r_contents);
        mem.I32(target + GE.r_contents) = 0;
        try
        {
            ushort owner = mem.U16(ent + GE.r_ownerNum);
            tr.CopyFrom(G_MissileTrace(start, end, owner == 0 ? 0x3ff : owner - 1,
                mem.U32(ent + GE.clipmask), mem.U32(ent + (uint)GL.entityState_s.weapon)));
        }
        finally
        {
            mem.I32(target + GE.r_contents) = contents;
        }
    }

    // ===== t6mp 006a0420: G_GrenadeTouchTriggerDamage(ent, from, to, damage, mod) =====
    // The trigger_damage entities carrying the grenade-touch flag (flags 0x4000) that the grenade's segment of this frame crosses are
    // notified and activated by it (GTriggerDamage.cs).
    void G_GrenadeTouchTriggerDamage(uint ent, Vector3 from, Vector3 to, int damage, int mod) =>
        TriggerDamageSegment(ent, from, to, damage, mod, requiredFlags: 0x4000);

    // ===== t6mp 00596bd8..005972xx: the missile / grenade dvars the registration function of the client image creates =====
    // Name, default, minimum and maximum are the instructions' (defaults read from the pushed float constants; a maximum the instructions push as
    // FLT_MAX (airburstAdjustDistance instead uses 120)). The flags are the 0x80 / 0x1080 / 0x2080 / 0x20000 the calls push. Not in the image's static registrations (and so not registered here):
    // tu_deferScriptMissileDetonation and g_minGrenadeDamageSpeed (their variables are only ever read statically; the defaults are unknown: left
    // unregistered, which reads as false / 0). tu_limitGrenadeImpacts is in the generated boot catalog (default true, 0x20000).
    internal void RegisterMissileDvars()
    {
        void Float(ReadOnlySpan<byte> name, string text, float value, float min, float max, uint flags)
        {
            if (Dvars.Dvar_FindVar(text) is null)
                Dvars.Dvar_RegisterFloat(name, value, min, max, flags, "");
        }
        void Bool(ReadOnlySpan<byte> name, string text, bool value, uint flags)
        {
            if (Dvars.Dvar_FindVar(text) is null)
                Dvars.Dvar_RegisterBool(name, value, flags, "");
        }
        void Int(ReadOnlySpan<byte> name, string text, int value, int min, int max, uint flags)
        {
            if (Dvars.Dvar_FindVar(text) is null)
                Dvars.Dvar_RegisterInt(name, value, min, max, flags, "");
        }
        float m = float.MaxValue;
        Float("missileWaterMaxDepth"u8, "missileWaterMaxDepth", 60.0f, 0.0f, m, 0x80);                  // 00596bf4
        Float("missilePlantableSize"u8, "missilePlantableSize", 5.0f, 0.0f, m, 0x80);                   // 00596c9e
        Int("missileMolotovBlobNum"u8, "missileMolotovBlobNum", 5, 1, 10, 0x80);                        // g_missile.cpp 2428
        Float("missileMolotovBlobTime"u8, "missileMolotovBlobTime", 2.0f, 0.1f, 10.0f, 0x80);           // g_missile.cpp 2439
        Float("grenadeRestThreshold"u8, "grenadeRestThreshold", 20.0f, 0.0f, m, 0x80);                  // 00596eb9
        Bool("grenadeRollingEnabled"u8, "grenadeRollingEnabled", true, 0x1080);                         // 00596ed4
        Float("grenadeFrictionLow"u8, "grenadeFrictionLow", 0.01f, 0.0f, 1.0f, 0x80);                   // 00596f17
        Float("grenadeFrictionHigh"u8, "grenadeFrictionHigh", 0.4f, 0.0f, 1.0f, 0x80);                  // 00596f5a
        Float("grenadeFrictionMaxThresh"u8, "grenadeFrictionMaxThresh", 100.0f, 0.0f, m, 0x80);         // 00596f9d
        Float("grenadeBumpFreq"u8, "grenadeBumpFreq", 0.3f, 0.0f, m, 0x80);                         // 00596fea
        Float("grenadeBumpMag"u8, "grenadeBumpMag", 0.4f, 0.0f, m, 0x80);                           // 0059702d
        Float("grenadeBumpMax"u8, "grenadeBumpMax", 100.0f, 0.0f, m, 0x80);                         // 00597070
        Float("grenadeWobbleFreq"u8, "grenadeWobbleFreq", 0.08f, 0.0f, m, 0x80);                   // 005970b3
        Float("grenadeWobbleFwdMag"u8, "grenadeWobbleFwdMag", 10.0f, 0.0f, m, 0x80);               // 005970f6
        Float("grenadeWobbleSideMag"u8, "grenadeWobbleSideMag", 1.0f, 0.0f, m, 0x80);               // 00597139
        Float("grenadeWobbleSideDamp"u8, "grenadeWobbleSideDamp", 0.01f, 0.0f, m, 0x80);            // 0059717c
        Float("grenadeCurveMax"u8, "grenadeCurveMax", 4.0f, 0.0f, m, 0x80);                         // 005971bf
        Float("grenadeBounceRestitutionMax"u8, "grenadeBounceRestitutionMax", 0.3f, 0.0f, m, 0x80);     // 005971f8
        Float("airburstAdjustDistance"u8, "airburstAdjustDistance", 40.0f, 0.0f, 120.0f, 0x2080);           // 0059723b
        Bool("tu11_useMissileKnockbackHeldWeaponsOnly"u8, "tu11_useMissileKnockbackHeldWeaponsOnly", true, 0x20000);   // 00597256
        Bool("tu_limitGrenadeImpacts"u8, "tu_limitGrenadeImpacts", true, 0x20000);                      // boot catalog
    }

    // ===== t6mp 00690e70: G_RunMissileInternal(ent) =====
    internal void G_RunMissileInternal(uint ent)
    {
        uint weapon = mem.U32(ent + (uint)GL.entityState_s.weapon);
        T6WeaponDef def = WeaponDefs.Def(weapon);                                               // 00690e99 005846f0
        if (HostMigrationActive && def.guidedMissileType == 6)
            return;                                                                             // 00690ea1..00690eb5

        // 00690ebb..00690f5e: the entity the missile's traces ignore: its owner (the tag parent of an owner on a vehicle / turret),
        // none for a gunner of a controlled missile, the missile's target for a weapon with customBool0.
        int passEnt = 0x3ff;
        ushort owner = mem.U16(ent + GE.r_ownerNum);
        if (owner != 0)
        {
            uint ownerEnt = T6GameMemory.Ent(owner - 1);
            uint ownerClient = mem.U32(ownerEnt + GE.client);
            uint ownerTagInfo = mem.U32(ownerEnt + (uint)GL.gentity_t.tagInfo);
            if (ownerTagInfo != 0 && ownerClient != 0 && (mem.U32(ownerClient + (uint)GL.playerState_s.eFlags) & 0x4000) != 0)
                passEnt = mem.I32(mem.U32(ownerTagInfo + TagParent) + GE.s_number);             // 00690f04..00690f06: the tag parent's number
            else
                passEnt = owner - 1;                                                            // 00690f0a
            if (ownerClient != 0 && (mem.U32(ownerClient + (uint)GL.playerState_s.eFlags) & 0x4000) != 0 && mem.I32(ownerClient + (uint)ViewLockedKind) == 2)
                passEnt = 0x3ff;
            if (def.customBool0 != 0)
            {
                ushort target = mem.U16(ent + (uint)GL.gentity_t.missileTargetEnt);
                if (target != 0)
                    passEnt = target - 1;
            }
        }

        if (mem.U8(ent + GE.s_pos) == 0xa)
        {
            // g_missile.cpp 005b1cf0 (t6mp 00690f67..00691068): physics missile path (G_CalcEntityPhysicsPositions 004be6c0).
            G_CalcEntityPhysicsPositions(ent);
            SV_LinkEntity(ent);
            G_RunThink(ent);
            int physObjId = mem.I32(ent + (uint)GL.gentity_t.physObjId);
            if (physObjId != 0 && physObjId != PhysObjFailed)
            {
                uint ud = (uint)physObjId;
                if (PhysWorld.Memory.I32(ud + 0x118) != 0)                                      // hitinfo.hittime
                {
                    int hitEntNum = PhysWorld.Memory.I32(ud + 0x138);                           // hitinfo.entnum
                    int damage = def.damage[0];
                    if ((uint)hitEntNum < 0x400 && mem.U8(T6GameMemory.Ent(hitEntNum) + GE.takedamage) != 0 && damage != 0)
                    {
                        ushort physOwner = mem.U16(ent + GE.r_ownerNum);
                        uint attacker = physOwner == 0 ? 0 : T6GameMemory.Ent(physOwner - 1);
                        float hx = -PhysWorld.Memory.F32(ud + 0x128);                           // -hitinfo.hitn
                        float hy = -PhysWorld.Memory.F32(ud + 0x12c);
                        float hz = -PhysWorld.Memory.F32(ud + 0x130);
                        Vector3 origin = EntOrigin(ent);
                        G_Damage(T6GameMemory.Ent(hitEntNum), ent, attacker, [hx, hy, hz], [origin.X, origin.Y, origin.Z],
                            damage, 0, 0x10, weapon, 0, 0, 0, 0, 0);
                    }
                    PhysWorld.Memory.W32(ud + 0x118, 0);
                }
            }
            return;
        }

        RunMissile_BroadcastActorEvents(ent);                                                   // 0069106d 00832aa0
        int stickiness = def.stickiness;
        if (stickiness == 2 && mem.U8(ent + GE.s_pos) == 0 && mem.I16(ent + GE.s_groundEntityNum) != 0x3fe)
        {
            // 006910aa..00691181: a resting missile that sticks to everything but sentients re-checks that its surface is still
            // there (1.635 times the stored surface normal below it); when nothing is, it falls again.
            Vector3 origin = EntOrigin(ent);
            var below = new Vector3(origin.X - mem.F32(ent + MissileSurfaceNormal) * 1.635f,
                origin.Y - mem.F32(ent + MissileSurfaceNormal + 4) * 1.635f,
                origin.Z - mem.F32(ent + MissileSurfaceNormal + 8) * 1.635f);
            T6MissileTrace probe = G_MissileTrace(origin, below, passEnt, (uint)mem.I32(ent + GE.clipmask), weapon);   // 0069112c 004ac240
            if (probe.Fraction == 1.0f)
            {
                mem.U8(ent + GE.s_pos) = 6;                                                     // 0069114d
                mem.I32(ent + GE.s_pos + TrajectoryTime) = level_time;
                mem.I32(ent + GE.s_pos + TrajectoryDuration) = 0;
                for (uint i = 0; i < 3; ++i)
                {
                    mem.F32(ent + GE.s_pos + TrajectoryBase + i * 4) = mem.F32(ent + GE.r_currentOrigin + i * 4);
                    mem.F32(ent + GE.s_pos + TrajectoryDelta + i * 4) = 0.0f;
                }
            }
        }
        else if (def.isRollingGrenade != 0 && mem.U8(ent + GE.s_pos) == 1)
        {
            mem.U8(ent + GE.s_pos) = 6;                                                         // 00691194
            for (uint i = 0; i < 3; ++i)
                mem.F32(ent + GE.s_pos + TrajectoryBase + i * 4) = mem.F32(ent + GE.r_currentOrigin + i * 4);
        }

        Vector3 before = EntOrigin(ent);                                                        // 006911b3: the origin the frame started at
        Span<float> nextPos = stackalloc float[3];
        if (!MissileTrajectory(ent, nextPos))                                                   // 006911ed 00837710
            return;                                                                             // (the missile was freed; retail goes on with a freed entity: its eType is 0 and it returns at 00691216)
        if (def.guidedMissileType == 6)
            throw Trap(0x00837b40, "G_RunMissileInternal: a TV-guided missile (client-controlled detonation) is not ported");   // 006911f9..00691213
        if (mem.U16(ent + GE.s_eType) != 4)
            return;                                                                             // 00691216

        float dx = nextPos[0] - before.X, dy = nextPos[1] - before.Y, dz = nextPos[2] - before.Z;   // 00691224..0069123f
        float dist = LengthSse(dx, dy, dz);                                                     // 00691261
        float lengthDiv = (-dist < 0.0f || float.IsNaN(dist)) ? dist : 1.0f;                    // 0069126f..00691288
        float inv = 1.0f / lengthDiv;
        var dir = new Vector3(dx * inv, dy * inv, dz * inv);                                    // 00691297..006912c0
        if (0.001f > dist)                                                                      // 006912a4 comiss: delta_min
        {
            if (DvarBoolOrFalse("tu_deferScriptMissileDetonation") && (mem.U8(ent + MissileFlags) & 0x10) != 0)
            {
                G_ExplodeMissile(ent);                                                          // 00691dbc 006864a0
                return;
            }
            G_RunThink(ent);                                                                    // 006912eb 005d58b0
            return;
        }
        if (def.guidedMissileType == 6)
            throw Trap(0x00837bb0, "G_RunMissileInternal: UpdateGuidedMissileFuelTime of a TV-guided missile is not ported");
        if (def.weapType == 2 && def.projExplosion == 9)
        {
            // 0069131f..00691361: a bolt faces along its velocity.
            Span<float> velocity = stackalloc float[3];
            BG_EvaluateTrajectoryDelta(ent + GE.s_pos, level_time, velocity);                   // 00691341 0051c720
            Span<float> angles = stackalloc float[3];
            GscVmMath.vectoangles(velocity, angles);                                            // 00691355 005cd2a0
            for (uint i = 0; i < 3; ++i)
                mem.F32(ent + GE.r_currentAngles + i * 4) = angles[(int)i];
            G_SetAngle(ent, [angles[0], angles[1], angles[2]]);                                 // 0069135b 00429a30
        }

        var end = new Vector3(nextPos[0], nextPos[1], nextPos[2]);                              // E+0xc: the next position (the bounce adjustments move it)
        uint clipmask = (uint)mem.I32(ent + GE.clipmask);
        T6MissileTrace tr;
        if (dist > 20.0f && SV_PointContents(EntOrigin(ent), -1, 0x20) == 0)                    // 0069136a..00691380 005f49f0
            tr = G_MissileTrace(EntOrigin(ent), end, passEnt, clipmask | 0x20, weapon);          // 00691384..006913c5 004ac240
        else
            tr = G_MissileTrace(EntOrigin(ent), end, passEnt, clipmask, weapon);                // 006913a7..006913c5
        if (tr.SurfaceType == 0x14)
        {
            // 006913e8..0069146a: the missile entered water: a splash where its path crossed the surface, then the trace again without it.
            Vector3 o = EntOrigin(ent);
            var splash = new Vector3((end.X - o.X) * tr.Fraction + o.X, (end.Y - o.Y) * tr.Fraction + o.Y, (end.Z - o.Z) * tr.Fraction + o.Z);
            RunMissile_CreateWaterSplash(ent, splash, tr);                                       // 00691446 00836a40
            tr = G_MissileTrace(EntOrigin(ent), end, passEnt, clipmask, weapon);                // 00691465 004ac240
        }
        if (tr.SurfaceType == 9)
            Missile_PenetrateGlass(tr, ent, EntOrigin(ent), end, def.damage[0], false);         // 00691498 008321d0
        Vector3 hit;
        {
            // 006914a0..006914ec: the origin moves to the hit point (the next position when nothing was hit).
            Vector3 o = EntOrigin(ent);
            float f = tr.Fraction;
            hit = new Vector3((end.X - o.X) * f + o.X, (end.Y - o.Y) * f + o.Y, (end.Z - o.Z) * f + o.Z);
            SetEntOrigin(ent, hit);
        }
        if ((mem.I32(ent + GE.s_eFlags) & 0x1000000) != 0)
            MissileBounceFlagAdjust(ent, def, tr, passEnt, weapon, ref hit, ref end);          // 0069150a..00691a7c
        SV_LinkEntity(ent);                                                                     // 00691a7d 004090a0
        if (def.iProjectileActivateDist > 0 || def.bAirburstWeapon)
        {
            // 00691a9b..00691ae8: the distance flown this frame is added for weapons that arm over a distance.
            float ex = hit.X - before.X, ey = hit.Y - before.Y, ez = hit.Z - before.Z;
            mem.F32(ent + MissileTravelDistance) = MathF.Sqrt(ex * ex + ey * ey + ez * ez) + mem.F32(ent + MissileTravelDistance);
        }
        if (HandlerMethodOfDeath(mem.U8(ent + GE.handler)) == 3)                                // 00691af0..00691afd
            G_GrenadeTouchTriggerDamage(ent, before, EntOrigin(ent), def.iExplosionInnerDamage, 3);   // 00691b19 006a0420

        if (tr.Fraction != 1.0f)
        {
            // 00691b38..00691d45: something was hit.
            if (def.weapType == 5)
            {
                MissileBombImpact(ent, tr, dir, hit, end, passEnt, weapon);                    // 00691b3c..00691caa
                return;
            }
            if ((tr.Sflags & 4) != 0 || (tr.Cflags & 0x800) != 0)
            {
                SetEntOrigin(ent, end);                                                         // 00691cb2: sky and no-impact surfaces are passed through
                return;
            }
            MissileImpact(ent, tr, dir, hit);                                                   // 00691cf6 008351d0
            if (mem.U16(ent + GE.s_eType) != 4)
                return;                                                                         // 00691cfe
            if (def.isRollingGrenade != 0 && tr.Normal.Z > 0.7f && mem.U8(ent + GE.s_pos) != 0)
            {
                mem.U8(ent + GE.s_pos) = 1;                                                     // 00691d2e
                for (uint i = 0; i < 3; ++i)
                    mem.F32(ent + GE.s_pos + TrajectoryBase + i * 4) = mem.F32(ent + GE.r_currentOrigin + i * 4);
            }
        }
        else
        {
            // 00691d45..00691da0: nothing was hit. A missile that is moving no longer rests on anything.
            double length = Math.Sqrt(((double)mem.F32(ent + GE.s_pos + TrajectoryDelta + 4) * mem.F32(ent + GE.s_pos + TrajectoryDelta + 4)
                + (double)mem.F32(ent + GE.s_pos + TrajectoryDelta) * mem.F32(ent + GE.s_pos + TrajectoryDelta))
                + (double)mem.F32(ent + GE.s_pos + TrajectoryDelta + 8) * mem.F32(ent + GE.s_pos + TrajectoryDelta + 8));   // 00497e70 (x87, 53-bit)
            if (length != 0.0)
            {
                mem.U16(ent + GE.s_groundEntityNum) = 0x3ff;                                    // 00691d64
                if (def.weapType == 2 && (mem.I32(ent + GE.flags) & 0x20000) == 0
                    && (def.guidedMissileType == 0 || (def.guidedMissileType == 1 && def.destabilizeDistance > 0)))
                    RunMissile_Destabilize(ent, def);                                           // 00691d97 00832870
            }
        }
        if (DvarBoolOrFalse("tu_deferScriptMissileDetonation") && (mem.U8(ent + MissileFlags) & 0x10) != 0)
        {
            G_ExplodeMissile(ent);                                                              // 00691dbd 006864a0
            return;
        }
        G_RunThink(ent);                                                                        // 00691dcd 005d58b0
        if (mem.U8(ent + GE.r_inuse) == 0)
            return;                                                                             // 00691dd5
        if (BG_ValidateOrigin(EntOrigin(ent), mapCenterBounds))
            return;                                                                             // 00691de8 00623a60
        if (def.guidedMissileType == 6)
            G_UnlinkPlayerToRocket(ent);                                                        // 00691dff 00831a40
        if (IsMissileClientControlled(ent))
            G_ClearMissileClientControlled(ent);                                                // 00691e0e 0046e350
        GscVm.Scr_NotifyNum(inst, mem.I32(ent + GE.s_number), 0, scr_const["death"], 0);        // 00691e21 00415b40
        G_FreeEntity(ent);                                                                      // 00691e27 0069a630
    }
}
