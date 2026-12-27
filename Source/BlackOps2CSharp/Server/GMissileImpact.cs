using System.Numerics;
using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// MissileImpact (t6mp 008351d0, server 005aa890): what a missile does when its trace hit something, called by G_RunMissileInternal
// after the missile has been moved to the hit point. A bounce-enabled grenade (eFlags 0x1000000) that does not explode on impact is
// bounced (BounceMissile) or stuck (StickMissile) with the bounce event 0x47; anything else deals its impact damage, queues the impact
// event of its explosion type, moves to the hit point and, for an explode-on-impact weapon, deals its radius damage there; the missile
// ends with a "death" notify and frees itself after its event.
//
// Transcribed from the client's instructions; the rebuilt server source (source_part86.cpp) is the map. Sticking to a player / vehicle,
// the bolt impact and retrievable projectiles are in GMissileStick.cs. Loud traps at their t6mp address for what the port does not
// have: the napalm blob, molotov flames. Omitted by name: Actor_BroadcastLineEvent
// (no actors).
// ============================================================================

internal sealed partial class T6ServerGame
{
    // ===== t6mp 008351d0: MissileImpact(ent, trace, dir, endpos) =====
    void MissileImpact(uint ent, T6MissileTrace trace, Vector3 dir, Vector3 endpos)
    {
        int hitType = trace.HitType;
        bool hitClient = false;
        bool impactDamageDealt = false;
        int hitEntId = Trace_GetEntityHitId(trace);                                             // 008351f8 004ac3d0
        uint weapon = mem.U32(ent + (uint)GL.entityState_s.weapon);
        T6WeaponVariantDef variant = WeaponDefs.Variant(weapon);
        T6WeaponDef def = WeaponDefs.Def(weapon);
        uint other = T6GameMemory.Ent(hitEntId);
        bool explodeOnImpact = def.bProjImpactExplode;                                          // 0083523f
        int explosionType = def.projExplosion;
        int damage = def.damage[0];
        if ((mem.U8(ent + MissileFlags) & 8) != 0)
        {
            MissileDeathAndFree(ent);                                                           // 00835255..0083528a
            return;
        }
        if (hitType == 4)
        {
            // 008352a8..008353b2: the glass takes the weapon's damage (MOD_IMPACT 0x10) at the missile origin along its unit
            // velocity (up when its squared length is under 0.001; a zero length reads as 1), and the missile flies on.
            Span<float> velocity = stackalloc float[3];
            BG_EvaluateTrajectoryDelta(ent + GE.s_pos, level_time, velocity);                   // 008352ba 0051c720
            float x = velocity[0], y = velocity[1], z = velocity[2];
            float lengthSquared = y * y + x * x;
            lengthSquared += z * z;
            Vector3 glassDir;
            if (0.00100000005f > lengthSquared)                                                 // 00835302 (c5693c)
                glassDir = new Vector3(0.0f, 0.0f, 1.0f);
            else
            {
                float length = MathF.Sqrt(lengthSquared);
                if (-length >= 0.0f)
                    length = 1.0f;                                                              // 00835336..0083534e
                float inv = 1.0f / length;
                glassDir = new Vector3(x * inv, y * inv, z * inv);
            }
            GlassSv_Damage((ushort)trace.HitId, damage, 0x10, EntOrigin(ent), glassDir);       // 008353a1 00453980
            return;
        }
        mem.U8(ent + (uint)GL.entityState_s.surfType) = (byte)trace.SurfaceType;                // 008353b3..008353be
        uint eventEnt = 0;                                                                      // 008353c6 (NAPALMBLOB only)
        bool dud = IsDud(ent, def);                                                             // 008353d1 008319c0
        int methodOfDeath;
        int hitLocation;
        if (dud)
        {
            explosionType = 4;                                                                  // 008353e9: DUD
            explodeOnImpact = false;
            mem.F32(ent + MissileTravelDistance) = -1.0e10f;                                    // 008353f9 [c26770]
            methodOfDeath = 0x10;                                                               // MOD_IMPACT
            hitLocation = trace.PartGroup;                                                      // 00835414
        }
        else if (!explodeOnImpact)
        {
            methodOfDeath = 0x10;
            hitLocation = trace.PartGroup;
        }
        else
        {
            methodOfDeath = HandlerMethodOfDeath(mem.U8(ent + GE.handler));                     // 00835449
            hitLocation = methodOfDeath == 0x10 || explosionType == 9 ? trace.PartGroup : 0;    // 00835456..00835462
        }
        bool broadcastLineEvent;
        if (def.customBool0 != 0)
        {
            methodOfDeath = 5;                                                                  // 00835428
            broadcastLineEvent = true;
        }
        else
            broadcastLineEvent = methodOfDeath != 7;                                            // 0083546f
        if (broadcastLineEvent && mem.U16(ent + GE.r_ownerNum) != 0)
        {
            // t6zm 00833be4: AI_EV_PROJECTILE_IMPACT (18) along the owner's position to the impact, default teams/radius.
            uint owner = T6GameMemory.Ent(mem.U16(ent + GE.r_ownerNum) - 1);
            Vector3 ownerPosition = new(mem.F32(owner + 0x18), mem.F32(owner + 0x1c), mem.F32(owner + 0x20));   // s.lerp.pos.trBase
            Actor_BroadcastLineEvent(owner, 0x12, 0, ownerPosition, endpos, 0f);                // 006d6d90
        }
        if (mem.U8(other + GE.takedamage) != 0 && damage > 0)
        {
            if (GrenadeCanApplyImpactDamage(ent, other, def))                                   // 008354cb 00832170
            {
                Span<float> velocity = stackalloc float[3];
                BG_EvaluateTrajectoryDelta(ent + GE.s_pos, level_time, velocity);               // 008354ee 0051c720
                float lenSq = velocity[1] * velocity[1] + velocity[0] * velocity[0];
                lenSq += velocity[2] * velocity[2];
                if (0.001f > lenSq)
                {
                    velocity[0] = velocity[1] = 0.0f;                                           // 00835544
                    velocity[2] = 1.0f;
                }
                ushort owner = mem.U16(ent + GE.r_ownerNum);
                uint attacker = owner == 0 ? 0 : T6GameMemory.Ent(owner - 1);
                G_Damage(other, ent, attacker, [velocity[0], velocity[1], velocity[2]], [mem.F32(ent + GE.r_currentOrigin), mem.F32(ent + GE.r_currentOrigin + 4), mem.F32(ent + GE.r_currentOrigin + 8)],
                    damage, 0, methodOfDeath, weapon, hitLocation, trace.ModelIndex, trace.PartName, 0, 0);   // 008355d2 004bb630
            }
            impactDamageDealt = true;                                                           // 008355e1: set even when the check fails
        }
        if (def.guidedMissileType == 6)
            G_UnlinkPlayerToRocket(ent);                                                        // 008355f4 00831a40
        Span<float> flight = stackalloc float[3];
        if (mem.U8(ent + GE.s_pos) == 1)
        {
            // 00835602..00835676: the direction of the trajectory's velocity.
            float vx = mem.F32(ent + GE.s_pos + TrajectoryDelta), vy = mem.F32(ent + GE.s_pos + TrajectoryDelta + 4), vz = mem.F32(ent + GE.s_pos + TrajectoryDelta + 8);
            float inverse = 1.0f / T6GrenadeMath.LengthOrOne(MathF.Sqrt(vx * vx + vy * vy + vz * vz));
            flight[0] = inverse * vx;
            flight[1] = inverse * vy;
            flight[2] = inverse * vz;
        }
        else
            BG_EvaluateTrajectoryDelta(ent + GE.s_pos, level_time, flight);                     // 0083568b 0051c720

        if ((mem.I32(ent + GE.s_eFlags) & 0x1000000) != 0 && !explodeOnImpact)
        {
            if (!CheckCrumpleMissile(ent, trace))                                               // 008356b4 00831740
            {
                if (mem.U32(other + GE.client) != 0 && trace.Sflags == 0)
                    trace.Sflags = (hitLocation != 0x14 ? 0xfe800000u : 0u) + 0x1f00000u;       // 008356cf..008356f6
                uint delta = ent + GE.s_pos + TrajectoryDelta;                                  // 008356f9..0083571c: the velocity before the bounce
                var preBounceVelocity = new Vector3(mem.F32(delta), mem.F32(delta + 4), mem.F32(delta + 8));
                if (BounceMissile(ent, trace) && !trace.StartSolid)                             // 00835725 00834560
                {
                    bool doBounce = GrenadeBounceNotifies(ent, other, def, trace, endpos, hitEntId, hitLocation, preBounceVelocity);
                    if (mem.U32(other + (uint)GL.gentity_t.sentient) != 0 && trace.Sflags == 0)
                        trace.Sflags = 0x700000;                                                // 008359e0..008359e6
                    if (doBounce)
                        G_AddEvent(ent, 0x47, trace.SurfaceType);                               // 008359ed..00835a04 (the bounce event)
                    mem.U8(ent + (uint)GL.entityState_s.surfType) = (byte)trace.SurfaceType;
                }
                if (!dud || mem.U8(ent + GE.s_pos) != 0)
                    return;                                                                     // 00835a1b..00835a29
                G_AddEvent(ent, 0x4f, DirToByte(trace.Normal));                                 // 00835a34..00835a40
                GscVm.Scr_NotifyNum(inst, mem.I32(ent + GE.s_number), 0, scr_const["death"], 0);   // 00835a50
                mem.I32(ent + GE.freeAfterEvent) = 1;                                           // 00835a56 0054e9c0
                return;
            }
        }

        // 00835a68..: the missile is spent here (it explodes, crumples or hit something that stops it).
        Vector3 origin = EntOrigin(ent);
        bool inWater;
        float waterHeight = CM_GetWaterHeight(origin, 1000.0f, -200.0f);                        // 00835a8d 00886d50
        Vector3 waterNormal = default, waterSurface = default;
        if (!(waterHeight < origin.Z))
        {
            waterNormal = new Vector3(0.0f, 0.0f, 1.0f);                                        // 00835aab..00835ac2
            waterSurface = new Vector3(origin.X, origin.Y, waterHeight);
            inWater = true;
        }
        else
            inWater = SV_PointContents(origin, -1, 0x20) != 0;                                  // 00835b69
        if (explosionType == 7 && inWater)
            damage = 0;                                                                         // 00835af1..00835b02
        if (mem.U8(other + GE.takedamage) != 0)
        {
            if (hitLocation == 0x14 && methodOfDeath == 0x10)
            {
                // 00835b39..00835bae: an impact on a riot shield only tells the bearer's script (no G_Damage).
                if (mem.U32(other + GE.client) != 0)
                {
                    ushort shieldOwner = mem.U16(ent + GE.r_ownerNum);
                    G_ShieldNotifyAndDamage(other, ent, shieldOwner == 0 ? 0 : T6GameMemory.Ent(shieldOwner - 1), [flight[0], flight[1], flight[2]],
                        [origin.X, origin.Y, origin.Z], damage, 0, 0x10, weapon, 0);            // 00835ba6 004ca570
                }
            }
            else if (damage != 0)
            {
                if (hitLocation == 0x14)
                {
                    // 00835bd1..00835cbd: the shield stops what comes at its face (the shield tag's forward axis against the flight):
                    // event 0x41 on the bearer and the shield notify with flag 0x20; a hit from behind is an ordinary hit.
                    int shieldFlags = 0;                                                        // 00835bc1
                    Span<float> tagMatrix = stackalloc float[12];
                    if (G_GetShieldTagMatrix(other, tagMatrix))                                 // 00835bde 004755a0
                    {
                        float inverse = T6PmoveShared.InverseLength((flight[0] * flight[0] + flight[1] * flight[1]) + flight[2] * flight[2], out _);   // 00835bf7 006d1f00
                        float nx = flight[0] * inverse, ny = flight[1] * inverse, nz = flight[2] * inverse;
                        float dot = tagMatrix[1] * ny + tagMatrix[0] * nx;                      // 00835bfe..00835c1c
                        dot += tagMatrix[2] * nz;                                               // 00835c20..00835c2f
                        if (0.0f > dot)                                                         // 00835c33 [2422430]: a global the image never writes (0)
                        {
                            shieldFlags = 0x20;                                                 // 00835c48
                            G_AddEvent(other, 0x41, 0);                                         // 00835c4d 005ce0f0
                        }
                        else
                            hitLocation = 0;                                                    // 00835c57
                    }
                    if (mem.U32(other + GE.client) != 0 && hitLocation == 0x14)
                    {
                        ushort shieldOwner = mem.U16(ent + GE.r_ownerNum);
                        G_ShieldNotifyAndDamage(other, ent, shieldOwner == 0 ? 0 : T6GameMemory.Ent(shieldOwner - 1), [flight[0], flight[1], flight[2]],
                            [origin.X, origin.Y, origin.Z], damage, shieldFlags, methodOfDeath, weapon, 0);   // 00835cb8 004ca570
                    }
                }
                ushort owner = mem.U16(ent + GE.r_ownerNum);
                uint attacker = owner == 0 ? T6GameMemory.Ent(0x3ff) : T6GameMemory.Ent(owner - 1);
                if (RadiusHitsEnemyClient(other, attacker))                                     // 00835e5c..00835e67 00419ef0
                    hitClient = true;
                float speed = LengthSse(flight[0], flight[1], flight[2]);                       // 00835ea0..
                if (speed == 0.0f)
                    flight[2] = 1.0f;
                if ((def.weapType != 1 && def.weapType != 6) || explosionType == 7 || DvarFloatOrZero("g_minGrenadeDamageSpeed") < speed)
                {
                    int dflags = def.armorPiercing ? 2 : 0;
                    if (!impactDamageDealt)
                    {
                        ushort o = mem.U16(ent + GE.r_ownerNum);
                        uint att = o == 0 ? 0 : T6GameMemory.Ent(o - 1);
                        G_Damage(other, ent, att, [flight[0], flight[1], flight[2]], [origin.X, origin.Y, origin.Z], damage, dflags, methodOfDeath, weapon,
                            hitLocation, trace.ModelIndex, trace.PartName, 0, 0);
                    }
                }
            }
            if (!explodeOnImpact)
            {
                if ((mem.U32(other + GE.client) != 0 || (SessionModeStateForPmove & 0x10) != 0 && mem.U32(other + GL.gentity_t.actor) != 0) && trace.Sflags == 0)
                    trace.Sflags = (hitLocation != 0x14 ? 0xfe800000u : 0u) + 0x1f00000u;
                if (!CheckCrumpleMissile(ent, trace) && IsBounceProjectile(ent))
                {
                    if (!BounceMissile(ent, trace) || trace.StartSolid)
                        return;
                    G_AddEvent(ent, 0x47, trace.SurfaceType);
                    mem.U8(ent + (uint)GL.entityState_s.surfType) = (byte)trace.SurfaceType;
                    return;
                }
            }
        }
        if (damage != 0)
        {
            ushort owner = mem.U16(ent + GE.r_ownerNum);
            uint attacker = owner == 0 ? T6GameMemory.Ent(0x3fe) : T6GameMemory.Ent(owner - 1);
            G_CheckHitTriggerDamage(attacker, EntOrigin(ent), endpos, damage, methodOfDeath);   // 006e5fc0
        }
        bool noMarks = hitClient || trace.PartName != 0;
        bool waterExplodeAllowed = true;
        Vector3 normal;
        if (!inWater)
            goto outsideWater;
        if (explosionType == 7)
        {
            normal = waterNormal;
            goto afterNormal;
        }
        float depth = waterHeight - endpos.Z;
        if (def.impactType is 9 or 10 or 12)
        {
            normal = waterNormal;
            goto afterNormal;
        }
        if (!(depth > -1.0f) || !(DvarFloatOrZero("missileWaterMaxDepth") > depth))
        {
            waterExplodeAllowed = false;
            goto outsideWater;
        }
        waterNormal = new Vector3(0.0f, 0.0f, 1.0f);
        waterSurface = new Vector3(endpos.X, endpos.Y, waterHeight);
        normal = waterNormal;
        goto afterNormal;
    outsideWater:
        // 00836008..00836053: a javelin / drone rocket (eType 4, guidedMissileType 3 / 7) on a top attack (+0x278 0) that hit its own
        // target explodes facing up (vec3 0,0,1 at 00c74570); anything else takes the forced-up normal or the trace's.
        if (mem.U16(ent + GE.s_eType) == 4 && (def.guidedMissileType == 3 || def.guidedMissileType == 7)
            && mem.I32(ent + RocketTargetNotTop) == 0 && mem.U16(ent + GL.gentity_t.missileTargetEnt) != 0
            && T6GameMemory.Ent(mem.U16(ent + GL.gentity_t.missileTargetEnt) - 1) == other)
            normal = new Vector3(0.0f, 0.0f, 1.0f);                                             // 0083604a..0083604e
        else
            normal = def.projExplosionEffectForceNormalUp ? new Vector3(0.0f, 0.0f, 1.0f) : trace.Normal;   // 0083605c..0083606a
    afterNormal:
        MissileImpactEvent(ent, other, def, explosionType, normal, inWater, ref waterExplodeAllowed, noMarks, trace, hitLocation, hitEntId, dir, endpos,
            ref eventEnt, ref explodeOnImpact);
        if (def.customBool0 != 0 && mem.U32(other + GL.gentity_t.actor) != 0)
        {
            EntHandle_SetEnt(ent + (uint)GL.gentity_t.missileTargetEnt, other);                 // 005ac0e2
            return;
        }
        MissileImpactFinish(ent, other, def, variant, explosionType, explodeOnImpact, inWater, waterExplodeAllowed, waterSurface, trace, hitLocation, dir, endpos, eventEnt);
    }

    // ===== t6mp 004755a0: G_GetShieldTagMatrix(ent, matrix) =====
    // The world matrix of the tag a riot shield hangs on: tag_weapon of a planted shield entity, else the bearer's attached shield tag
    // (gclient attachShieldTagName, client +0x57ec); false without the bone.
    bool G_GetShieldTagMatrix(uint ent, Span<float> matrix)
    {
        ushort tag;
        if (IsShieldEntity(ent))
            tag = scr_const["tag_weapon"];                                                      // 004755a6 00683790, 004755b2 [24e569c]
        else
        {
            uint client = mem.U32(ent + GE.client);
            if (client == 0)
                return false;                                                                   // 004755bb: non-player, non-shield entity has no shield tag
            tag = mem.U16(client + (uint)GC.AfterSess(GL.gclient_t.attachShieldTagName));       // 004755c1
        }
        return G_DObjGetWorldTagMatrix(ent, tag, matrix);                                       // 004755cf 00527810
    }

    /// <summary>The bounce / stick decision and notifies of a grenade that bounced (t6mp 0083573f..008359d7); true when the bounce event is
    /// queued. A sticky weapon that stuck notifies "grenade_stuck" on the entity and "stationary" on itself; one that did not (or a plain
    /// bouncer) notifies "grenade_bounce" (surface name, the entity hit or undefined, the surface normal, the hit point). A destructible
    /// is told "grenade_stuck" for each of the first five bounces off it; later ones are silent (no notify, no bounce event).</summary>
    bool GrenadeBounceNotifies(uint ent, uint other, T6WeaponDef def, T6MissileTrace trace, Vector3 endpos, int hitEntId, int hitLocation,
        Vector3 preBounceVelocity)
    {
        int stickiness = def.stickiness;
        bool sticks = stickiness == 1 || stickiness == 5
            || (stickiness == 2 && (ActorIsBigDog(other) || IsShieldEntity(other) || mem.U32(other + (uint)GL.gentity_t.vehicle) != 0));   // 00835754..00835793
        bool destructible = mem.U32(other + (uint)GL.gentity_t.destructible) != 0;
        if (sticks && StickMissile(ent, other, def, trace, hitLocation, preBounceVelocity) != 0)   // 00835870 00831c30
        {
            Scr_AddEntity(ent);                                                                 // 0083587d 00441310
            GscVm.Scr_NotifyNum(inst, mem.I32(other + GE.s_number), 0, scr_const["grenade_stuck"], 1);   // 0083588d
            AddString(SurfaceTypeName(trace.SurfaceType));                                      // 0083589c..008358a4
            GscVm.Scr_AddVector(inst, [trace.Normal.X, trace.Normal.Y, trace.Normal.Z]);        // 008358ac
            GscVm.Scr_AddVector(inst, [endpos.X, endpos.Y, endpos.Z]);                          // 008358bb
            GscVm.Scr_NotifyNum(inst, mem.I32(ent + GE.s_number), 0, scr_const["stationary"], 3);   // 008358cb
            return true;
        }
        if (destructible && mem.I32(ent + MissileDestructibleBounceCount) > 4)
            return false;                                                                       // 00835799..008357ab / 008358d8..008358ea
        // 008357b8..00835826 (and 008358f7..00835965): the bounce notify.
        AddString(SurfaceTypeName(trace.SurfaceType));
        if (hitEntId == 0x3ff || hitEntId == 0x3fe)
            GscVm.Scr_AddUndefined(inst);
        else
            Scr_AddEntity(other);
        GscVm.Scr_AddVector(inst, [trace.Normal.X, trace.Normal.Y, trace.Normal.Z]);
        GscVm.Scr_AddVector(inst, [endpos.X, endpos.Y, endpos.Z]);
        GscVm.Scr_NotifyNum(inst, mem.I32(ent + GE.s_number), 0, scr_const["grenade_bounce"], 4);   // 00835826 / 00835965
        if (sticks && IsShieldEntity(other))
        {
            // 0083596b..008359a5: a stick that failed against a deployed riot shield: stuck_to_shield (owner, shield).
            ushort owner = mem.U16(ent + GE.r_ownerNum);
            if (owner != 0)
                Scr_AddEntity(T6GameMemory.Ent(owner - 1));
            else
                GscVm.Scr_AddUndefined(inst);
            Scr_AddEntity(other);
            GscVm.Scr_NotifyNum(inst, mem.I32(ent + GE.s_number), 0, scr_const["stuck_to_shield"], 2);
        }
        else if (destructible)
        {
            mem.I32(ent + MissileDestructibleBounceCount)++;                                    // 0083583b / 008359b8
            Scr_AddEntity(ent);                                                                 // 00835842 / 008359bf
            GscVm.Scr_NotifyNum(inst, mem.I32(other + GE.s_number), 0, scr_const["grenade_stuck"], 1);   // 008359cf
        }
        return true;
    }

    /// <summary>The impact event of the explosion type: grenade / heavy 0x48, rocket 0x49 (0x4a when a player or a part was hit), flashbang
    /// 0x4b, none 0x4c (0x4d), dud 0x51, fire 0x52 (0x54 in water), napalm blob (spawns timed flame entity with event 0x52), water 0x50;
    /// each with the direction byte of the surface normal. A bolt (0xde) is MissileBoltImpact (GMissileStick.cs).</summary>
    void MissileImpactEvent(uint ent, uint other, T6WeaponDef def, int explosionType, Vector3 normal, bool inWater, ref bool waterExplodeAllowed,
        bool noMarks, T6MissileTrace trace, int hitLocation, int hitEntId, Vector3 dir, Vector3 endpos, ref uint eventEnt, ref bool explodeOnImpact)
    {
        if (def.customBool0 != 0 && mem.U32(other + GL.gentity_t.actor) != 0)
        {
            // t6zm 008347f0..00834928: an actor hit queues event 0xef once (none already among s.events, +0xc0 / count +0xf0):
            // the direction from the missile's trajectory base back from the impact (the surface normal when shorter than
            // 0.001), the hit location in s.index when any, the impact point in +0x68 and the hit id in otherEntityNum.
            int queued = mem.I16(ent + 0xf0);
            for (int i = 0; i < queued; ++i)
                if (mem.U8(ent + 0xc0 + (uint)i) == 0xef)
                    return;
            float dx = mem.F32(ent + 0x18) - endpos.X, dy = mem.F32(ent + 0x1c) - endpos.Y, dz = mem.F32(ent + 0x20) - endpos.Z;
            float length = MathF.Sqrt(dy * dy + dx * dx + dz * dz);
            float inverse = 1.0f / (-length < 0f ? length : 1.0f);
            Vector3 eventDir = length > 0.001f ? new Vector3(dx * inverse, dy * inverse, dz * inverse) : normal;   // c5afc4
            if (hitLocation != 0)
                mem.U16(ent + (uint)GL.entityState_s.index) = (ushort)hitLocation;
            mem.F32(ent + 0x68) = endpos.X;
            mem.F32(ent + 0x6c) = endpos.Y;
            mem.F32(ent + 0x70) = endpos.Z;
            mem.U16(ent + (uint)GL.entityState_s.otherEntityNum) = (ushort)hitEntId;
            G_AddEvent(ent, 0xef, DirToByte(eventDir));                                         // 00834e4a 005970c0
            return;
        }
        if (inWater && !waterExplodeAllowed && explosionType != 7)
        {
            G_AddEvent(ent, 0x50, DirToByte(normal));                                           // 0083593c
            return;
        }
        switch (explosionType)
        {
            case 0 or 6:
                G_AddEvent(ent, 0x48, DirToByte(normal));                                       // 00836045
                break;
            case 1:
                G_AddEvent(ent, noMarks ? 0x4a : 0x49, DirToByte(normal));                      // 008361c8..008361dc
                break;
            case 3:
                G_AddEvent(ent, noMarks ? 0x4d : 0x4c, DirToByte(normal));                      // 00836207..0083620e
                break;
            case 2:
                G_AddEvent(ent, 0x4b, DirToByte(normal));                                       // 0083622b..00836235
                break;
            case 4:
                if (mem.U16(ent + GE.s_eType) == 4 && def.guidedMissileType == 3)               // 0083626a 00831960
                {
                    // 00836273..008362e1: a javelin dud's event faces back along its flight: -Vec3NormalizeTo(s.pos.trDelta).
                    uint delta = ent + GE.s_pos + TrajectoryDelta;
                    float[] flightDir = Vec3NormalizeTo([mem.F32(delta), mem.F32(delta + 4), mem.F32(delta + 8)]);   // 0083627f 006d1f00
                    G_AddEvent(ent, 0x51, DirToByte(new Vector3(-flightDir[0], -flightDir[1], -flightDir[2])));   // 00836286..008362e1 (xorps -0)
                    break;
                }
                G_AddEvent(ent, 0x51, DirToByte(normal));                                       // 008362ee..008362fa
                break;
            case 7:
                if (inWater)
                {
                    explodeOnImpact = false;                                                    // 005abc02: the fire went out in the water
                    waterExplodeAllowed = false;
                    G_AddEvent(ent, 0x54, DirToByte(normal));
                }
                else
                {
                    // source_part86.cpp 005abb10 (t6mp 00836330): spawn molotov flame blobs unless hitting a vehicle or vehicle-parented entity.
                    ushort otherParent = mem.U16(other + (uint)GL.gentity_t.parent);
                    if (mem.U32(other + (uint)GL.gentity_t.vehicle) == 0
                        && (otherParent == 0 || mem.U32(T6GameMemory.Ent(otherParent - 1) + (uint)GL.gentity_t.vehicle) == 0))
                        Weapon_Napalm_Flame(ent, DvarIntOrZero("missileMolotovBlobNum"));
                    if (mem.U16(ent + GE.r_ownerNum) == 0)
                        mem.I16(ent + (uint)GL.entityState_s.attackerEntityNum) = -1;           // 005abb5e
                    else
                    {
                        ushort parent = mem.U16(ent + (uint)GL.gentity_t.parent);
                        mem.I16(ent + (uint)GL.entityState_s.attackerEntityNum) = parent != 0
                            ? (short)mem.I32(T6GameMemory.Ent(parent - 1) + GE.s_number)
                            : (short)-1;
                    }
                    G_AddEvent(ent, 0x52, DirToByte(normal));
                }
                break;
            case 8:
            {
                // source_part86.cpp 005abc5b (t6mp 008363d2): WEAPPROJEXP_NAPALMBLOB spawns a timed flame entity with event 0x52.
                eventEnt = G_Spawn();
                mem.U32(eventEnt + GE.s_eFlags) |= 0x20u;
                mem.U16(eventEnt + GE.s_eType) = 0;
                mem.U32(eventEnt + (uint)GL.entityState_s.weapon) = mem.U32(ent + (uint)GL.entityState_s.weapon);
                mem.U8(eventEnt + (uint)GL.entityState_s.weaponModel) = mem.U8(ent + (uint)GL.entityState_s.weaponModel);
                mem.I32(eventEnt + GE.r_contents) = mem.I32(ent + GE.r_contents);
                G_SetOrigin(eventEnt, [endpos.X, endpos.Y, endpos.Z]);
                mem.U8(eventEnt + GE.r_svFlags) = 8;
                G_AddEvent(eventEnt, 0x52, DirToByte(normal));
                // 005abd3d: snap the blob origin to whole units.
                float bx = (float)(int)mem.F32(eventEnt + GE.s_pos + TrajectoryBase);
                float by = (float)(int)mem.F32(eventEnt + GE.s_pos + TrajectoryBase + 4);
                float bz = (float)(int)mem.F32(eventEnt + GE.s_pos + TrajectoryBase + 8);
                mem.F32(eventEnt + GE.s_pos + TrajectoryBase) = bx;
                mem.F32(eventEnt + GE.s_pos + TrajectoryBase + 4) = by;
                mem.F32(eventEnt + GE.s_pos + TrajectoryBase + 8) = bz;
                G_SetOrigin(eventEnt, [bx, by, bz]);
                mem.U32(eventEnt + GE.s_eFlags) |= 0x4000u;
                mem.I32(eventEnt + GrenadeStateLaunchTime) = level_time;
                mem.U32(eventEnt + GE.s_eFlags) |= 0x10u;
                // 005abd8e: Dvar_GetFloat(missileMolotovBlobTime) * -1000.0f, truncated.
                mem.I32(eventEnt + (uint)GL.entityState_s.time2) = level_time - (int)(DvarFloatOrZero("missileMolotovBlobTime") * -1000.0f);
                mem.U8(eventEnt + GE.handler) = 0xb;
                mem.I32(eventEnt + GE.nextthink) = level_time + 1;
                mem.I16(eventEnt + (uint)GL.entityState_s.attackerEntityNum) = mem.I16(ent + (uint)GL.entityState_s.attackerEntityNum);
                break;
            }
            case 9:
                MissileBoltImpact(ent, other, def, normal, trace, hitLocation, hitEntId, dir, endpos, ref eventEnt);   // 008364d4..008366c8
                break;
            default:
                break;                                                                          // smoke: no impact event
        }
    }

    /// <summary>The end of a spent missile: the surface type, the "death" notify, the flags, the origin at the hit, the radius damage of an
    /// explode-on-impact weapon and its "projectile_impact" notify, the free after the event.</summary>
    void MissileImpactFinish(uint ent, uint other, T6WeaponDef def, T6WeaponVariantDef variant, int explosionType, bool explodeOnImpact, bool inWater,
        bool waterExplodeAllowed, Vector3 waterSurface, T6MissileTrace trace, int hitLocation, Vector3 dir, Vector3 endpos, uint eventEnt)
    {
        mem.U8(ent + (uint)GL.entityState_s.surfType) = inWater ? (byte)0x14 : (byte)trace.SurfaceType;   // 005ac10d / 005ac11b
        ushort owner = mem.U16(ent + GE.r_ownerNum);
        uint attacker = owner == 0 ? 0 : T6GameMemory.Ent(owner - 1);
        if (def.bDieOnRespawn || def.bRetrievable)
            CreateRetrieveableProjectile(ent, other, def, trace, hitLocation, dir, endpos);     // 0083675e..008367d3 00832000
        else if (attacker == 0)
            GscVm.Scr_NotifyNum(inst, mem.I32(ent + GE.s_number), 0, scr_const["death"], 0);    // 0083677e
        else
        {
            Scr_AddEntity(attacker);                                                            // 0083678b
            GscVm.Scr_NotifyNum(inst, mem.I32(ent + GE.s_number), 0, scr_const["death"], 1);    // 0083679b
        }
        mem.I32(ent + GE.s_eFlags) = (mem.I32(ent + GE.s_eFlags) ^ 2) | 0x20;                   // 005ac1ac
        if (inWater && waterExplodeAllowed)
            G_SetOrigin(ent, [waterSurface.X, waterSurface.Y, waterSurface.Z]);                 // 005ac1c4
        else
        {
            uint pos = ent + GE.s_pos;
            mem.F32(pos + TrajectoryBase) = endpos.X;                                           // 005ac1d4
            mem.F32(pos + TrajectoryBase + 4) = endpos.Y;
            mem.F32(pos + TrajectoryBase + 8) = endpos.Z;
            mem.U8(pos) = 0;
            mem.I32(pos + TrajectoryTime) = 0;
            mem.I32(pos + TrajectoryDuration) = 0;
            mem.F32(pos + TrajectoryDelta) = 0.0f;
            mem.F32(pos + TrajectoryDelta + 4) = 0.0f;
            mem.F32(pos + TrajectoryDelta + 8) = 0.0f;
            SetEntOrigin(ent, endpos);
        }
        if (explodeOnImpact)
        {
            int inner = def.iExplosionInnerDamage;
            if (inner != 0)
            {
                int splash = GetSplashMethodOfDeath(ent);                                       // 005ac22e
                ushort parent = mem.U16(ent + (uint)GL.gentity_t.parent);
                if (parent != 0)
                {
                    float coneCos = BulletExplosionConeCos(def.damageConeAngle);                // 005ac26e..005ac285
                    uint ignore = mem.U32(other + (uint)GL.gentity_t.destructible) != 0 ? 0 : other;   // 005ac297
                    uint parentEnt = T6GameMemory.Ent(parent - 1);
                    G_RadiusDamage([endpos.X, endpos.Y, endpos.Z], ent, parentEnt, (float)inner, (float)def.iExplosionOuterDamage, (float)def.iExplosionRadius,
                        coneCos, [dir.X, dir.Y, dir.Z], ignore, splash, mem.U32(ent + (uint)GL.entityState_s.weapon));   // 005ac2ba 0065c680
                    Scr_AddEntity(ent);
                    GscVm.Scr_AddInt(inst, def.iExplosionRadius);                               // 005ac31b
                    GscVm.Scr_AddVector(inst, [endpos.X, endpos.Y, endpos.Z]);
                    AddString(variant.szInternalName);
                    GscVm.Scr_NotifyNum(inst, mem.I32(parentEnt + GE.s_number), 0, scr_const["projectile_impact"], 4);
                }
            }
        }
        if (explosionType == 2)
        {
            ushort flashOwner = mem.U16(ent + GL.gentity_t.parent);
            G_FlashbangBlast(endpos, def.iExplosionRadius, def.iExplosionRadiusMin,
                flashOwner == 0 ? 0 : T6GameMemory.Ent(flashOwner - 1), mem.I32(ent + GrenadeTeam), mem.U32(ent + GL.entityState_s.weapon));
        }
        if (explosionType == 8)
        {
            G_FreeEntity(ent);
            if (eventEnt != 0)
                SV_LinkEntity(eventEnt);
            return;
        }
        mem.I32(ent + GE.freeAfterEvent) = 1;                                                   // freeAfterEvent (0054e9c0)
        SV_LinkEntity(ent);                                                                     // 004090a0
    }

    // ===== g_weapon.cpp 0062b950: Weapon_Napalm_Flame(ent, count) =====
    // Spawns `count` napalmblob_mp grenades scattered within [-36, +36) around ent's origin, launched at a random speed
    // in [0.125, 0.25) of iProjectileSpeed along the negated entity pitch/yaw with iProjectileSpeedUp added to Z.
    void Weapon_Napalm_Flame(uint ent, int count)
    {
        uint blobWeapon = G_GetWeaponForFullName("napalmblob_mp");
        if (blobWeapon == 0 || count <= 0)
            return;
        T6WeaponDef blobDef = WeaponDefs.Def(blobWeapon);
        const float Inv32768 = 1.0f / 32768.0f;                                                 // __real_38000000
        const float DegToRad = 0.017453292f;                                                    // __real_3c8efa35
        Vector3 origin = EntOrigin(ent);
        float pitch = mem.F32(ent + GE.r_currentAngles);
        float yaw = mem.F32(ent + GE.r_currentAngles + 4);
        float baseSpeed = (float)blobDef.iProjectileSpeed;
        float minSpeed = baseSpeed * 0.125f;                                                    // PT_AC_EPS
        float speedSpan = baseSpeed * 0.25f - minSpeed;                                         // DCONSTsnd_pitch_timescale
        for (int i = 0; i < count; ++i)
        {
            animHoldrand_ = unchecked(animHoldrand_ * 0x343fdu + 0x269ec3u);
            float ox = (float)(animHoldrand_ >> 17) * 72.0f * Inv32768 - 36.0f + origin.X;
            animHoldrand_ = unchecked(animHoldrand_ * 0x343fdu + 0x269ec3u);
            float oy = (float)(animHoldrand_ >> 17) * 72.0f * Inv32768 - 36.0f + origin.Y;
            animHoldrand_ = unchecked(animHoldrand_ * 0x343fdu + 0x269ec3u);
            float oz = (float)(animHoldrand_ >> 17) * 72.0f * Inv32768 - 36.0f + origin.Z;
            float yawRad = yaw * DegToRad;
            float cosYaw = MathF.Cos(yawRad);
            float sinYaw = MathF.Sin(yawRad);
            float pitchRad = pitch * DegToRad;
            float cosPitch = MathF.Cos(pitchRad);
            float sinPitch = MathF.Sin(pitchRad);
            animHoldrand_ = unchecked(animHoldrand_ * 0x343fdu + 0x269ec3u);
            float speed = speedSpan * (float)(animHoldrand_ >> 17) * Inv32768 + minSpeed;
            float vx = speed * -(cosPitch * cosYaw);
            float vy = -(cosPitch * sinYaw) * speed;
            float vz = (float)blobDef.iProjectileSpeedUp + sinPitch * speed;
            ushort parent = mem.U16(ent + (uint)GL.gentity_t.parent);
            if (parent == 0)
            {
                uint blob = G_FireGrenade(ent, [ox, oy, oz], [vx, vy, vz], blobWeapon, 0, false, 0);
                if (blob != 0)
                {
                    EntHandle_SetEnt(blob + GE.r_ownerNum, 0);
                    EntHandle_SetEnt(blob + (uint)GL.gentity_t.parent, 0);
                }
            }
            else
                G_FireGrenade(T6GameMemory.Ent(parent - 1), [ox, oy, oz], [vx, vy, vz], blobWeapon, 0, false, 0);
        }
    }
}
