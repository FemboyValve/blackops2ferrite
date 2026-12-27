using System.Numerics;
using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// G_ExplodeMissile (t6mp 006864a0): the think of the grenade handler (0xa) and the rocket handler (0xc), and what a detonation
// ends a missile with (G_RunMissileInternal's deferred detonation, MissileImpact's explode-on-impact path calls its own copy of the damage).
// Transcribed from the t6mp instructions (the recovered g_missile.cpp is the map; the client differs from it in the zombie "valuable"
// early-out and the smoke-grenade debug print, which the client does not have).
//
// A detonation flagged "death" (missile flags 8), a grenade that waits to land (explode-on-ground, or a turret owner) and one out of the
// map are freed here without an effect. Otherwise the origin is the trajectory at level.time (whole units); water at the origin (the
// water height of CM_GetWaterHeight, or the water contents) raises the explosion at the water surface under it with the surface type
// water; the explode notify goes to the script, an explosion event entity (eType 0, weapon and model of the missile, its contents) carries
// the event by explosion type (grenade / heavy 0x48, rocket 0x49, flashbang 0x4b, fire 0x52, other 0x4c) and the surface normal; a smoke
// grenade or flashbang with an effect becomes a timed effect entity (handler 0xb, 61 s), anything else frees itself after its event;
// the radius damage is dealt (a cone of damageConeAngle degrees along the missile's forward axis), a flashbang blasts, a sensor grenade
// detonates; the missile gets the "death" notify and is freed.
// Not ported (loud traps at their t6mp address): a missile stuck to a vehicle (its direct damage),
// the flashbang blast (4c4a00), the sensor grenade (510d30).
// ============================================================================

internal sealed partial class T6ServerGame
{
    T6PmoveHost? missileWaterHost_;

    // ===== t6mp 00886d50: CM_GetWaterHeight(origin, zUp, zDown) =====
    // The same routine the pmove uses (T6Water): the waterbrush entity's trace and the world's CONTENTS_WATER point trace.
    float CM_GetWaterHeight(Vector3 origin, float zUp, float zDown)
    {
        missileWaterHost_ ??= new T6PmoveHost(GTraceWorld, new T6MovementDvars());
        return T6Water.GetWaterHeight(origin, zUp, zDown, missileWaterHost_);
    }

    // ===== t6mp 00587ba0: the surface type the explode notify names =====
    int ExplosionSurfaceType(uint ent, bool inWater)
    {
        if (inWater)
            return 0x14;
        byte surf = mem.U8(ent + (uint)GL.entityState_s.surfType);                              // 00587bad..00587bb1
        return surf == 0x14 ? 0xe : surf;
    }

    // ===== t6mp 0064e8f0: Com_SurfaceTypeToName(type) =====
    static string SurfaceTypeName(int type) => type >= 1 && type <= 31 ? T6BulletTables.SurfaceTypeNames[type] : "default";

    // ===== t6mp 00831980: GetSplashMethodOfDeath(ent) =====
    // The handler's splash method of death; a heavy-explosion grenade's splash is the explosive one (15).
    int GetSplashMethodOfDeath(uint ent)
    {
        T6WeaponDef def = WeaponDefs.Def(mem.U32(ent + (uint)GL.entityState_s.weapon));
        int splash = HandlerSplashMethodOfDeath(mem.U8(ent + GE.handler));
        return splash == 4 && def.projExplosion == 6 ? 15 : splash;
    }

    /// <summary>The "death" notify and the free that end a missile (t6mp 00686fd0 / 00415b40 + 0069a630).</summary>
    void MissileDeathAndFree(uint ent)
    {
        GscVm.Scr_NotifyNum(inst, mem.I32(ent + GE.s_number), 0, scr_const["death"], 0);
        G_FreeEntity(ent);
    }

    // ===== t6mp 006864a0: G_ExplodeMissile(ent) =====
    internal void G_ExplodeMissile(uint ent)
    {
        uint weapon = mem.U32(ent + (uint)GL.entityState_s.weapon);
        T6WeaponDef def = WeaponDefs.Def(weapon);
        if ((mem.U8(ent + MissileFlags) & 8) != 0)
        {
            MissileDeathAndFree(ent);                                                           // 006864d8 -> 00686fd0
            return;
        }
        if (def.guidedMissileType == 6)
            G_UnlinkPlayerToRocket(ent);                                                        // 006864f6 00831a40
        if ((def.bExplodeOnGround && mem.I16(ent + GE.s_groundEntityNum) == 0x3ff) || mem.U32(ent + GrenadeStateTurretOwner) != 0)
        {
            if (level_time - mem.I32(ent + GrenadeSpawnTime) > 0xea60)
            {
                MissileDeathAndFree(ent);                                                       // 0068652c -> 00686fd0
                return;
            }
            mem.I32(ent + GE.nextthink) = 0x32;                                                 // 00686532 (the literal 50, not a time)
            return;
        }

        // 00686543..0068659f: the origin is the trajectory now, in whole units; one outside the map frees the missile.
        Span<float> at = stackalloc float[3];
        BG_EvaluateTrajectoryBase(ent + GE.s_pos, level_time, at);                              // 00686552 00423eb0
        var origin3 = new Vector3((float)T6GrenadeMath.Cvttss2si(at[0]), (float)T6GrenadeMath.Cvttss2si(at[1]), (float)T6GrenadeMath.Cvttss2si(at[2]));
        if (!BG_ValidateOrigin(origin3, mapCenterBounds))                                       // 0068659a 00623a60
        {
            if (def.guidedMissileType == 6)
                G_UnlinkPlayerToRocket(ent);                                                    // 006865b0
            MissileDeathAndFree(ent);                                                           // 006865b5..006865bf
            return;
        }
        G_SetOrigin(ent, [origin3.X, origin3.Y, origin3.Z]);                                    // 006865ca 006c4420
        Vector3 origin = EntOrigin(ent);

        // 006865cf..00686762: water at the origin.
        bool doEvent = true;                                                                    // 006865f1
        bool inWater;
        Vector3 waterPos = default, waterNormal = default;
        float waterHeight = CM_GetWaterHeight(origin, 1000.0f, -200.0f);                        // 006865f6 00886d50
        float z = origin.Z;
        if (waterHeight >= z && MathF.Abs(waterHeight - z) > 0.001f)
            inWater = true;                                                                     // 00686629
        else
            inWater = SV_PointContents(origin, -1, 0x20) != 0;                                  // 00686635 005f49f0
        if (inWater)
        {
            var from = new Vector3(origin.X, origin.Y, (float)((double)origin.Z + (double)DvarFloatOrZero("missileWaterMaxDepth")));   // 0068664e..00686684
            T6Trace t = GTraceWorld.HandlerTrace(from, Vector3.Zero, Vector3.Zero, origin, mem.I32(ent + GE.s_number), 0x20);   // 006866b2 0057cc20
            if (t.StartSolid || !(1.0f > t.Fraction))
                doEvent = false;                                                                // 0068675d
            else
            {
                waterPos = new Vector3((origin.X - from.X) * t.Fraction + from.X, (origin.Y - from.Y) * t.Fraction + from.Y,
                    (origin.Z - from.Z) * t.Fraction + from.Z);                                 // 006866de..00686755
                waterNormal = t.Normal;
            }
        }
        mem.I32(ent + GE.s_eFlags) |= 0x20;                                                     // 00686766
        AddString(SurfaceTypeName(ExplosionSurfaceType(ent, inWater)));                         // 0068676c 00587ba0 00686772 0068677a
        GscVm.Scr_AddVector(inst, [origin.X, origin.Y, origin.Z]);                              // 00686782 0052c450
        GscVm.Scr_NotifyNum(inst, mem.I32(ent + GE.s_number), 0, scr_const["explode"], 2);      // 00686792 00415b40

        uint evEnt = 0;                                                                         // 0068679a
        uint ignore = ent;                                                                      // local_c0: the entity the radius damage skips
        if (doEvent)
            evEnt = ExplosionEventEntity(ent, def, origin, inWater, waterPos, waterNormal);

        // 00686b99..00686d81 (g_missile.cpp 005ac420): a missile stuck to a vehicle hurts it directly.
        short ground = mem.I16(ent + GE.s_groundEntityNum);
        if (ground != 0x3ff && ground != 0x3fe && (def.stickiness == 1 || def.stickiness == 2)
            && mem.U32(T6GameMemory.Ent(ground) + (uint)GL.gentity_t.vehicle) != 0)
        {
            uint groundEnt = T6GameMemory.Ent(ground);
            Vector3 surfNorm = new(
                mem.F32(ent + MissileSurfaceNormal),
                mem.F32(ent + MissileSurfaceNormal + 4),
                mem.F32(ent + MissileSurfaceNormal + 8));
            Vector3 dir = -surfNorm;
            float probeDist = BitConverter.UInt32BitsToSingle(0x3fd147ae);                      // 1.635f
            Vector3 end = origin - surfNorm * probeDist;
            T6MissileTrace tr = G_MissileTrace(origin, end, mem.I32(ent + GE.s_number), (uint)mem.I32(ent + (uint)GL.gentity_t.clipmask), weapon);
            Vector3 hitPos = new(
                (end.X - origin.X) * tr.Fraction + origin.X,
                (end.Y - origin.Y) * tr.Fraction + origin.Y,
                (end.Z - origin.Z) * tr.Fraction + origin.Z);
            ushort parent = mem.U16(ent + (uint)GL.gentity_t.parent);
            uint attacker = parent == 0 ? 0 : T6GameMemory.Ent(parent - 1);
            G_Damage(groundEnt, ent, attacker, [dir.X, dir.Y, dir.Z], [hitPos.X, hitPos.Y, hitPos.Z],
                def.iExplosionInnerDamage, 0, HandlerMethodOfDeath(mem.U8(ent + GE.handler)), weapon,
                0, tr.ModelIndex, tr.PartName, 0, 0);
            ignore = groundEnt;
        }

        int innerDamage = def.iExplosionInnerDamage;
        if (innerDamage != 0)
        {
            float coneCos = BulletExplosionConeCos(def.damageConeAngle);                        // 00686da1..00686dc4
            T6View.AngleVectors(new Vector3(mem.F32(ent + GE.r_currentAngles), mem.F32(ent + GE.r_currentAngles + 4), mem.F32(ent + GE.r_currentAngles + 8)),
                out Vector3 forward, out _, out _);                                             // 00686ddf 0056bdc0
            int splash = GetSplashMethodOfDeath(ent);                                           // 00686de7 00831980
            ushort parent = mem.U16(ent + (uint)GL.gentity_t.parent);
            uint attacker = parent == 0 ? 0 : T6GameMemory.Ent(parent - 1);
            Vector3 center = origin;
            if (ExplosionTagPos(ent, def, out Vector3 tagPos))                                  // 00686df4..00686e1c 0062c2a0
                center = tagPos;                                                                // 00686e96: the blast is centred on the tag
            G_RadiusDamage([center.X, center.Y, center.Z], ent, attacker, (float)innerDamage, (float)def.iExplosionOuterDamage,
                (float)def.iExplosionRadius, coneCos, [forward.X, forward.Y, forward.Z], ignore, splash, weapon);   // 00686f19 0065c680
        }
        if (def.projExplosion == 2)
        {
            ushort parent = mem.U16(ent + GL.gentity_t.parent);
            G_FlashbangBlast(EntOrigin(ent), def.iExplosionRadius, def.iExplosionRadiusMin,
                parent == 0 ? 0 : T6GameMemory.Ent(parent - 1), mem.I32(ent + GrenadeTeam), weapon);
        }
        if (def.isLaserSensor)
        {
            ushort parent = mem.U16(ent + GL.gentity_t.parent);
            G_SensorGrenadeDetonate(ent, parent == 0 ? 0 : T6GameMemory.Ent(parent - 1));
        }
        if (evEnt != 0)
            SV_LinkEntity(evEnt);                                                               // 00686fc7 004090a0
        MissileDeathAndFree(ent);                                                               // 00686fd0..00686fe1
    }

    // ===== t6mp 006867a7..00686b96: the explosion event entity =====
    // A fresh entity of eType 0 with the missile's weapon, weapon model and contents (svFlags 8), at the water surface under the missile
    // (surface type water) or at the missile with the surface normal a trace through the missile's origin finds (straight up when the
    // weapon forces it); the event of the explosion type is queued on it; a smoke grenade / flashbang with an effect turns it into the
    // timed effect entity (handler 0xb: nextthink next frame, time2 = now + 61 s), anything else is freed after its event.
    uint ExplosionEventEntity(uint ent, T6WeaponDef def, Vector3 origin, bool inWater, Vector3 waterPos, Vector3 waterNormal)
    {
        uint ev = G_Spawn();                                                                    // 006867a7 00593230
        mem.I32(ev + GE.s_eFlags) |= 0x20;                                                      // 006867ae
        mem.U16(ev + GE.s_eType) = 0;                                                           // 006867b4
        mem.U32(ev + (uint)GL.entityState_s.weapon) = mem.U32(ent + (uint)GL.entityState_s.weapon);   // 006867bb
        mem.U8(ev + (uint)GL.entityState_s.weaponModel) = mem.U8(ent + (uint)GL.entityState_s.weaponModel);   // 006867c7
        mem.U32(ev + GE.r_contents) = mem.U32(ent + GE.r_contents);                             // 006867d3
        ushort parent = mem.U16(ent + (uint)GL.gentity_t.parent);
        if (parent != 0 && mem.U32(T6GameMemory.Ent(parent - 1) + GE.client) != 0)
        {
            // 006867df..0068680c: the parent client's number in the high bits, the missile's team in the low.
            uint parentEnt = T6GameMemory.Ent(parent - 1);
            ushort faction = (ushort)(((ushort)mem.U8(parentEnt + GE.s_clientNum) << 4) | mem.U16(ent + GrenadeTeam));
            mem.U16(ev + GE.s_lerp + GL.LerpEntityState.faction) = faction;
        }
        mem.U8(ev + GE.r_svFlags) = 8;                                                          // 00686811 0059cfb0
        Vector3 normal;
        if (inWater)
        {
            G_SetOrigin(ev, [waterPos.X, waterPos.Y, waterPos.Z]);                              // 00686826
            mem.U8(ev + (uint)GL.entityState_s.surfType) = 0x14;                                // 00686832
            normal = waterNormal;
        }
        else
        {
            G_SetOrigin(ev, [origin.X, origin.Y, origin.Z]);                                    // 00686844
            Vector3 from, to;
            if (def.stickiness is 1 or 2 && mem.I16(ent + GE.s_groundEntityNum) != 0x3ff)
            {
                // 006868a7..00686928: stuck to something: probe along the surface normal the missile rests on, 4 units out to 16 in.
                float nx = mem.F32(ent + MissileSurfaceNormal), ny = mem.F32(ent + MissileSurfaceNormal + 4), nz = mem.F32(ent + MissileSurfaceNormal + 8);
                from = new Vector3(nx * 4.0f + origin.X, ny * 4.0f + origin.Y, nz * 4.0f + origin.Z);
                to = new Vector3(origin.X - nx * 16.0f, origin.Y - ny * 16.0f, origin.Z - nz * 16.0f);
            }
            else
            {
                from = origin;                                                                  // 0068686e..0068689c
                to = new Vector3(origin.X, origin.Y, origin.Z - 16.0f);
            }
            T6Trace t = GTraceWorld.HandlerTrace(from, Vector3.Zero, Vector3.Zero, to, mem.I32(ent + GE.s_number), (uint)mem.I32(ent + GE.clipmask));   // 00686974 0057cc20
            if (def.projExplosionEffectForceNormalUp)
                normal = new Vector3(0.0f, 0.0f, 1.0f);                                         // 00686989 (MY_STRAIGHTUPNORMAL)
            else if (1.0f > t.Fraction)
                normal = t.Normal;                                                              // 006869a5
            else
                normal = new Vector3(mem.F32(ent + MissileSurfaceNormal), mem.F32(ent + MissileSurfaceNormal + 4), mem.F32(ent + MissileSurfaceNormal + 8));   // 006869b2
            mem.U8(ev + (uint)GL.entityState_s.surfType) = (byte)((t.Sflags >> 20) & 0x3f);     // 006869bc..006869c8
        }

        switch (def.projExplosion)
        {
            case 0 or 6:                                                                        // 00686a9d: grenade / heavy
                if (ExplosionTagPos(ent, def, out Vector3 tagPos))                              // 00686a9d..00686aba 0062c2a0
                    G_SetOrigin(ev, [tagPos.X, tagPos.Y, tagPos.Z]);                            // 00686ac2 006c4420: the effect plays at the tag
                G_AddEvent(ev, 0x48, DirToByte(normal));                                        // 00686aca..00686adb
                break;
            case 1:                                                                             // rocket
                G_AddEvent(ev, 0x49, DirToByte(normal));                                        // 006869ee..00686ada
                break;
            case 2:                                                                             // flashbang
                G_AddEvent(ev, 0x4b, DirToByte(normal));                                        // 00686a08..00686a19
                mem.I32(ev + GrenadeStateLaunchTime) = level_time;                              // 00686a24
                break;
            case 7:                                                                             // fire
                G_AddEvent(ev, 0x52, DirToByte(normal));                                        // 00686a31..00686a41
                break;
            default:
                G_AddEvent(ev, 0x4c, DirToByte(normal));                                        // 00686a46..00686a8d
                if (def.isLaserSensor)
                    mem.U8(ev + (uint)GL.entityState_s.un1) = mem.U8(ent + GrenadeTeam);        // 00686a65..00686a6b
                mem.I32(ev + GrenadeStateLaunchTime) = level_time;                              // 00686a77 / 00686a98
                break;
        }

        if ((def.projExplosion == 5 || def.projExplosion == 2) && def.projExplosionEffect != 0)
        {
            // 00686afb..00686b8e: the smoke effect entity.
            uint basePos = ev + GE.s_pos + TrajectoryBase;
            for (uint i = 0; i < 3; ++i)
                mem.F32(basePos + i * 4) = (float)T6GrenadeMath.Cvttss2si(mem.F32(basePos + i * 4));
            G_SetOrigin(ev, [mem.F32(basePos), mem.F32(basePos + 4), mem.F32(basePos + 8)]);    // 00686b3f
            mem.I32(ev + GE.s_eFlags) |= 0x4000;                                                // 00686b44
            mem.I32(ev + GrenadeStateLaunchTime) = level_time;                                  // 00686b54
            mem.I32(ev + GrenadeStateOwnerClient) = mem.I32(ent + GrenadeSmokeColor);           // 00686b57
            mem.I32(ev + GE.s_eFlags) |= 0x10;                                                  // 00686b66
            mem.I32(ev + GL.gentity_t.s + (uint)GL.entityState_s.time2) = level_time + 0xee48;  // 00686b72
            mem.U8(ev + GE.handler) = 0xb;                                                      // 00686b78
            mem.I32(ev + GE.nextthink) = level_time + 1;                                        // 00686b88
        }
        else
            mem.I32(ev + GE.freeAfterEvent) = 1;                                                // 00686b91 0054e9c0
        return ev;
    }

    /// <summary>The world position of the weapon's explosion tag on the missile's model (weapDef +0x42c, G_DObjGetWorldTagPos 0062c2a0);
    /// false without a tag or when the model has no such bone (the explosion then stays at the missile's origin). The tag is a script
    /// string of the zone loader's table (Load_ScriptString), named here through the VM's handle for bone names.</summary>
    bool ExplosionTagPos(uint ent, T6WeaponDef def, out Vector3 pos)
    {
        pos = default;
        if (def.explosionTag == 0)
            return false;                                                                       // 00686aa4 / 00686dfb
        return G_DObjGetWorldTagPos(ent, HitPartString(Database.ScriptString(def.explosionTag)), out pos);
    }

    /// <summary>BG_EvaluateTrajectory with the stationary / interpolated types answering their base (t6mp 00423eb0 in front of 0047f7a0).</summary>
    void BG_EvaluateTrajectoryBase(uint tr, int atTime, Span<float> result)
    {
        byte type = mem.U8(tr);
        if (type is 0 or 1 or 0xe or 0xa)
        {
            for (uint i = 0; i < 3; ++i)
                result[(int)i] = mem.F32(tr + TrajectoryBase + i * 4);                          // 00423ed2
            return;
        }
        BG_EvaluateTrajectory(tr, atTime, result);                                              // 00423ecd 0047f7a0
    }
}
