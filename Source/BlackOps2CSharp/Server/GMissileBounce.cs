using T6.Content.Loader;
using System.Numerics;
using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// How a grenade bounces and comes to rest, from the t6mp instructions (the recovered g_missile.cpp and its server addresses are the map;
// every constant, branch and float order is the client's):
//
//   BounceMissile                     t6mp 00834560   the bounce of a grenade off its impact plane; rest handling
//   GrenadeBounceVelocity             t6mp 005e6fb0   the restitution / friction of the surface
//   CheckCrumpleMissile               t6mp 00831740   a projectile that hits flat on crumples
//   IsDud                             t6mp 008319c0   a missile that has not flown far enough to arm
//   MissileLandAngles                 t6mp 008311e0, MissileLandAnglesFlat 00831550, ...FlatMaintainingDirection 00831640,
//   NearestPitchAndYawOnPlane         t6mp 005ed380   the angles the grenade settles at
//   CheckGrenadeDanger                t6mp 00831850   the "grenadedanger" notify to the clients near the grenade
//   IsBounceProjectile                t6mp 00831fd0, GrenadeCanApplyImpactDamage 00832170
//
// Random numbers are the game's holdrand (00d51934): the same global as the animation scripts' (animHoldrand_).
// Rolling grenades retain the source's per-entity wobble phase and curve seed; mover rest links preserve world pose.
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>Rand() (t6mp 004b2dd0): holdrand = holdrand * 0x343fd + 0x269ec3, the high 15 bits.</summary>
    int GameRand()
    {
        animHoldrand_ = animHoldrand_ * 0x343fdu + 0x269ec3u;
        return (int)(animHoldrand_ >> 17);
    }

    /// <summary>G_random() as the x87 value it leaves (t6mp 0067e090): the high 15 bits of holdrand times 2^-15.</summary>
    double GameRandom()
    {
        animHoldrand_ = animHoldrand_ * 0x343fdu + 0x269ec3u;
        return (double)(int)(animHoldrand_ >> 17) * (double)BitConverter.Int32BitsToSingle(0x38000000);
    }

    // ===== t6mp 008319c0: isDud(ent, weapDef) (ecx = ent, esi = weapDef) =====
    bool IsDud(uint ent, T6WeaponDef def)
    {
        if (mem.U32(ent + GrenadeStateTurretOwner) != 0)
            return true;                                                                        // 008319c4
        float travel = mem.F32(ent + MissileTravelDistance);
        bool notYetArmed = def.iProjectileActivateDist > 0 && (float)def.iProjectileActivateDist > travel;   // 008319c6..008319e2
        if (def.bAirburstWeapon)
        {
            if (mem.F32(ent + 0x64) == 0.0f)
                return true;                                                                    // 008319ed..008319fd
            if (mem.F32(ent + 0x258) > travel)
                return true;                                                                    // 008319ff..00831a0e
        }
        if (notYetArmed)
            return true;                                                                        // 00831a10
        return mem.U16(ent + GE.s_eType) == 4 && def.guidedMissileType == 3 && mem.I32(ent + 0x274) == 0;   // 00831a14..00831a2e
    }

    // ===== t6mp 00831740: CheckCrumpleMissile(ent, trace) (eax = ent, edi = trace) =====
    bool CheckCrumpleMissile(uint ent, T6MissileTrace trace)
    {
        T6WeaponDef def = WeaponDefs.Def(mem.U32(ent + (uint)GL.entityState_s.weapon));
        if (mem.U32(ent + GrenadeStateTurretOwner) != 0 || def.weapType != 2)
            return false;                                                                       // 00831755..00831763
        if (trace.Sflags == 0x700000)
            return true;                                                                        // 00831769
        if (def.bNoCrumpleMissile)
            return false;                                                                       // 0083177c
        Span<float> v = stackalloc float[3];
        BG_EvaluateTrajectoryDelta(ent + GE.s_pos, MissileFractionTime(trace), v);              // 00831789..008317b2 0051c720
        float length = MathF.Sqrt(v[1] * v[1] + v[0] * v[0] + v[2] * v[2]);                     // 008317b7..008317e6
        if (500.0f > length)
            return false;                                                                       // 008317f2: MY_THRESHOLD
        float scale = -1.0f / length;                                                           // 008317fa..00831802
        float x = v[0] * scale, y = v[1] * scale, z = v[2] * scale;
        float dot = trace.Normal.Y * y + trace.Normal.X * x;                                    // 00831812..00831823
        dot += trace.Normal.Z * z;                                                              // 0083182c..00831830
        return dot > 0.70710677f;                                                               // 00831834 [c40d34] = 3f34fdf4
    }

    /// <summary>The time of the hit inside this frame: (int)((level.time - level.previousTime) * fraction) + level.previousTime
    /// (t6mp 00831789..008317ab and the same in BounceMissile / MissileLandAngles).</summary>
    int MissileFractionTime(T6MissileTrace trace)
    {
        int previous = LevelI32(GL.level_locals_t.previousTime);
        return (int)((float)(level_time - previous) * trace.Fraction) + previous;
    }

    // ===== t6mp 00831fd0: isBounceProjectile(ent) (esi = ent) =====
    bool IsBounceProjectile(uint ent)
    {
        T6WeaponDef def = WeaponDefs.Def(mem.U32(ent + (uint)GL.entityState_s.weapon));
        if ((mem.I32(ent + GE.s_eFlags) & 0x1000000) == 0 && (def.stickiness == 1 || def.stickiness == 5))
            return false;
        return true;
    }

    // ===== t6mp 00832170: GrenadeCanApplyImpactDamage(missile, hitEnt, weapDef) (esi = weapDef, edi = hitEnt) =====
    // With tu_limitGrenadeImpacts a grenade-class weapon damages an entity by impact only once: the entity it last hit is remembered in
    // its missileTargetEnt handle.
    bool GrenadeCanApplyImpactDamage(uint missile, uint hitEnt, T6WeaponDef def)
    {
        if (!DvarBoolOrFalse("tu_limitGrenadeImpacts"))
            return true;                                                                        // 00832176..00832180
        bool grenadeClass = def.weapType == 1 || def.weapType == 6 || (def.weapType == 2 && def.weapClass == 5);   // 00832182..00832198
        if (!grenadeClass)
            return true;
        ushort target = mem.U16(missile + (uint)GL.gentity_t.missileTargetEnt);
        if (target != 0 && T6GameMemory.Ent(target - 1) == hitEnt)
            return false;                                                                       // 008321ae..008321c3
        EntHandle_SetEnt(missile + (uint)GL.gentity_t.missileTargetEnt, hitEnt);                // 008321c7 004b6280
        return true;
    }

    // ===== t6mp 005e6fb0: GrenadeBounceVelocity(preVelocity, dot, normal, surfType, def, pos, rollSlideSpeed, rollSlideDir, isDud) =====
    // Reflects the trajectory's velocity off the plane with the surface's parallel / perpendicular restitution. True only for the
    // slide of a rolling grenade, with speed/direction from before surface friction.
    bool GrenadeBounceVelocity(ReadOnlySpan<float> preVelocity, float dot, Vector3 normal, int surfType, T6WeaponDef def, uint pos, bool isDud,
        out float rollSlideSpeed, out Vector3 rollSlideDir)
    {
        rollSlideSpeed = 0;
        rollSlideDir = Vector3.Zero;
        float speed = MathF.Sqrt(preVelocity[0] * preVelocity[0] + preVelocity[1] * preVelocity[1] + preVelocity[2] * preVelocity[2]);   // 005e6fb0..005e6fdd
        if (!(speed > 0.0f) || !(0.0f >= dot))
            return false;                                                                       // 005e6fe5 / 005e6ff0
        XMemory z = Database.Memory;
        uint delta = pos + TrajectoryDelta;
        if (DvarBoolOrFalse("grenadeRollingEnabled") && def.isRollingGrenade != 0 && mem.U8(pos) != 7 && !isDud)
        {
            // 005e7036..005e7110: the rolling grenade: friction on the velocity, a slide when the impact is shallow.
            Span<float> dir = stackalloc float[3];
            Span<float> v = [mem.F32(delta), mem.F32(delta + 4), mem.F32(delta + 8)];
            float slideSpeed = NormalizeTo(v, dir);                                             // 005e703f 006d1f00
            float threshold = DvarFloatOrZero("grenadeFrictionMaxThresh");                         // 005e704f
            float friction = DvarFloatOrZero(slideSpeed <= threshold ? "grenadeFrictionLow" : "grenadeFrictionHigh");   // 005e705b..005e7070
            float keep = 1.0f - friction;                                                       // 005e707d..005e708e
            mem.F32(delta) *= keep;
            mem.F32(delta + 4) *= keep;
            mem.F32(delta + 8) *= keep;
            if (MathF.Abs(dot) < 25.0f)
            {
                rollSlideSpeed = slideSpeed;
                rollSlideDir = new(dir[0], dir[1], dir[2]);
                return true;                                                                    // 005e70c7..005e7110: the slide (the caller handles it)
            }
            float perpendicular = z.F32(def.perpendicularBounce + (uint)surfType * 4);
            float k = 1.0f - (1.0f - perpendicular) * normal.Z;                                 // 005e7111..005e713c
            float restitution = MathF.Max(DvarFloatOrZero("grenadeBounceRestitutionMax"), perpendicular);   // 005e7147..005e714f (56ff70: the larger)
            float limited = MathF.Min(k, restitution);                                          // 005e7163 (45bf40: the smaller)
            // The rest stays on the x87 stack at 53 bits: -(limited * dot), then normal * that + velocity per axis, rounded to float.
            double bounce = -((double)limited * (double)dot);                                   // 005e7168..005e7171
            mem.F32(delta) = (float)((double)normal.X * bounce + (double)mem.F32(delta));       // 005e7173..005e7179
            mem.F32(delta + 4) = (float)((double)normal.Y * bounce + (double)mem.F32(delta + 4));
            mem.F32(delta + 8) = (float)((double)normal.Z * bounce + (double)mem.F32(delta + 8));
            return false;
        }
        float parallel = z.F32(def.parallelBounce + (uint)surfType * 4);                        // 005e7195..005e71b1
        float perp = z.F32(def.perpendicularBounce + (uint)surfType * 4);
        if (def.bKeepRolling && !isDud)
        {
            float length = MathF.Sqrt(mem.F32(delta) * mem.F32(delta) + mem.F32(delta + 4) * mem.F32(delta + 4) + mem.F32(delta + 8) * mem.F32(delta + 8));
            if (30.0f > length)
                parallel *= 0.5f + 1.0f;                                                        // 005e71e3..005e7200
        }
        float vx = mem.F32(delta), vy = mem.F32(delta + 4), vz = mem.F32(delta + 8);
        float normalComponent = (vx * normal.X + vy * normal.Y + vz * normal.Z) * (perp - parallel);   // 005e720d..005e723c
        mem.F32(delta) = vx * parallel + normal.X * normalComponent;                            // 005e7240..005e7248
        mem.F32(delta + 4) = normal.Y * normalComponent + vy * parallel;
        mem.F32(delta + 8) = vz * parallel + normalComponent * normal.Z;
        return false;
    }

    /// <summary>Vec3NormalizeTo (t6mp 006d1f00): out = v / length (1 for a length that is not positive); the length is returned.</summary>
    static float NormalizeTo(ReadOnlySpan<float> v, Span<float> result)
    {
        float length = MathF.Sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2]);
        float inverse = 1.0f / T6GrenadeMath.LengthOrOne(length);
        result[0] = v[0] * inverse;
        result[1] = inverse * v[1];
        result[2] = inverse * v[2];
        return length;
    }

    // ===== t6mp 005ed380: NearestPitchAndYawOnPlane(angles, normal, out) =====
    // The direction nearest to the angles' forward that lies in the plane, as angles.
    static Vector3 NearestPitchAndYawOnPlane(Vector3 angles, Vector3 normal)
    {
        T6View.AngleVectors(angles, out Vector3 forward, out _, out _);                         // 005ed391 0056bdc0
        float d = normal.X * forward.X;
        d += normal.Y * forward.Y;
        d += normal.Z * forward.Z;
        d = -d;                                                                                 // 005ed3af..005ed3cf
        var v = new Vector3(normal.X * d + forward.X, normal.Y * d + forward.Y, normal.Z * d + forward.Z);   // 005ed3d7..005ed3f3
        return T6GrenadeMath.VecToAngles(v);                                                    // 005ed40c 005cd2a0
    }

    /// <summary>The roll the land angles end with: the angle between the plane normal and the angles' right / up (t6mp 00831615..00831734).</summary>
    static float LandRoll(Vector3 angles, Vector3 normal)
    {
        T6View.AngleVectors(angles, out _, out Vector3 right, out Vector3 up);
        float a = normal.X * right.X + normal.Y * right.Y;
        a += normal.Z * right.Z;
        float b = normal.X * up.X + normal.Y * up.Y;
        b += normal.Z * up.Z;
        float roll = (float)T6Sse2Atan2.Atan2((double)a, (double)b);                            // 00831618 00a749c8
        roll *= 180.0f;
        roll *= BitConverter.Int32BitsToSingle(0x3ea2f983);
        return roll;
    }

    /// <summary>The ent's angle trajectory at the hit time (or its base for the stationary types): the start of every land-angles routine.</summary>
    Vector3 LandAnglesStart(uint ent, T6MissileTrace trace)
    {
        byte type = mem.U8(ent + GE.s_apos);
        Span<float> v = stackalloc float[3];
        if (type is 0 or 1 or 0xe or 0xa)
        {
            for (uint i = 0; i < 3; ++i)
                v[(int)i] = mem.F32(ent + GE.s_apos + TrajectoryBase + i * 4);
        }
        else
            BG_EvaluateTrajectory(ent + GE.s_apos, MissileFractionTime(trace), v);              // 0047f7a0
        return new Vector3(v[0], v[1], v[2]);
    }

    // ===== t6mp 00831550: MissileLandAnglesFlat(ent, trace, out) =====
    Vector3 MissileLandAnglesFlat(uint ent, T6MissileTrace trace)
    {
        Vector3 angles = NearestPitchAndYawOnPlane(LandAnglesStart(ent, trace), trace.Normal);
        angles.Z = LandRoll(angles, trace.Normal);
        return angles;
    }

    // ===== t6mp 00831640: MissileLandAnglesFlatMaintainingDirection(ent, trace, out) =====
    Vector3 MissileLandAnglesFlatMaintainingDirection(uint ent, T6MissileTrace trace)
    {
        Vector3 start = LandAnglesStart(ent, trace);
        var angles = new Vector3(T6Angles.PitchForYawOnNormal(start.Y, trace.Normal), start.Y, 0.0f);   // 008316a9 004cdb10
        angles.Z = LandRoll(angles, trace.Normal);
        return angles;
    }

    // ===== t6mp 008311e0: MissileLandAngles(ent, trace, out, bForceAlign, bKeepSpeed) =====
    Vector3 MissileLandAngles(uint ent, T6MissileTrace trace, bool forceAlign, bool keepSpeed)
    {
        T6WeaponDef def = WeaponDefs.Def(mem.U32(ent + (uint)GL.entityState_s.weapon));
        Vector3 angles = LandAnglesStart(ent, trace);
        uint apos = ent + GE.s_apos;
        if (DvarBoolOrFalse("grenadeRollingEnabled") && def.bKeepRolling && mem.U32(ent + GrenadeStateTurretOwner) == 0)
            return angles;                                                                      // 00831257..00831277
        if (!(trace.Normal.Z > 0.1f))
        {
            if (!forceAlign)
            {
                if (keepSpeed)
                    return angles;                                                              // 008314d6
                float spin = (float)((GameRand() & 0x7f) - 0x3f) + mem.F32(apos + TrajectoryDelta);   // 008314d8..008314ea
                mem.F32(apos + TrajectoryDelta) = T6GrenadeMath.AngleNormalize360(spin);        // 008314f5 0062c920
                return angles;
            }
            RollOfLandAngles(def, ref angles, forceAlign, keepSpeed);                           // 0083150b
            return angles;
        }
        float surfacePitch = T6Angles.PitchForYawOnNormal(angles.Y, trace.Normal);              // 0083129f 004cdb10
        float d1 = (surfacePitch - angles.X) * BitConverter.Int32BitsToSingle(0x3b360b61);      // 008312d2..008312d6
        float delta = (d1 - MathF.Floor(d1 + 0.5f)) * 360.0f;                                   // 008312e1..0083132a
        float absDelta = MathF.Abs(delta);
        if (!forceAlign || keepSpeed)
        {
            // 0083134f..008313c5: the spin is kept (mirrored) or re-rolled.
            mem.F32(apos + TrajectoryBase) = angles.X;
            mem.F32(apos + TrajectoryBase + 4) = angles.Y;
            mem.F32(apos + TrajectoryBase + 8) = angles.Z;
            mem.I32(apos + TrajectoryTime) = MissileFractionTime(trace);                        // 0083136b
            if (80.0f > absDelta)
            {
                if (keepSpeed)
                    mem.F32(apos + TrajectoryDelta) = mem.F32(apos + TrajectoryDelta) * -1.0f;   // 00831390
                else
                    mem.F32(apos + TrajectoryDelta) = (float)(((GameRandom() * (double)BitConverter.Int32BitsToSingle(0x3e99999a)
                        + (double)BitConverter.Int32BitsToSingle(0x3f59999a)) * (double)mem.F32(apos + TrajectoryDelta)) * -1.0);   // 00831374..0083138e
            }
            else if (!keepSpeed)
            {
                mem.F32(apos + TrajectoryDelta) = (float)((GameRandom() * (double)BitConverter.Int32BitsToSingle(0x3e99999a)
                    + (double)BitConverter.Int32BitsToSingle(0x3f59999a)) * (double)mem.F32(apos + TrajectoryDelta));   // 008313a8..008313c2
            }
        }
        float turns = angles.X * BitConverter.Int32BitsToSingle(0x3b360b61);                    // 008313cb..008313cf
        float wrapped = (turns - MathF.Floor(turns + 0.5f)) * 360.0f;                           // 008313f2..00831433
        angles.X = wrapped;
        if (!forceAlign && !(45.0f > absDelta))
        {
            angles.X = 80.0f > absDelta
                ? T6GrenadeMath.AngleNormalize360(delta * 0.25f + wrapped)                      // 0083145e..0083146f
                : T6GrenadeMath.AngleNormalize360(wrapped);                                     // 00831480..00831485
            return angles;
        }
        float pitch = MathF.Abs(wrapped) > 90.0f ? surfacePitch + 180.0f : surfacePitch;        // 00831496..008314b5
        angles.X = T6GrenadeMath.AngleNormalize360(pitch);                                      // 008314ba
        if (!forceAlign)
            return angles;                                                                      // 008314c4
        RollOfLandAngles(def, ref angles, forceAlign, keepSpeed);
        return angles;
    }

    /// <summary>00831507..00831546: a cylinder-rotating weapon lies at roll 90; so does a force-aligned blade (without keep speed).</summary>
    static void RollOfLandAngles(T6WeaponDef def, ref Vector3 angles, bool forceAlign, bool keepSpeed)
    {
        if (def.rotateType == 2)
            angles.Z = 90.0f;                                                                   // 00831518
        if (forceAlign && !keepSpeed && def.rotateType == 1)
            angles.Z = 90.0f;                                                                   // 00831539
    }

    // ===== t6mp 00831850: CheckGrenadeDanger(ent) (edi = ent) =====
    // Every client entity in use within the explosion radius of the grenade is told: grenadedanger (weapon name, owner, grenade).
    void CheckGrenadeDanger(uint ent)
    {
        T6WeaponDef def = WeaponDefs.Def(mem.U32(ent + (uint)GL.entityState_s.weapon));
        float radiusSq = (float)def.iExplosionRadius * (float)def.iExplosionRadius;
        Span<float> origin = [mem.F32(ent + GE.r_currentOrigin), mem.F32(ent + GE.r_currentOrigin + 4), mem.F32(ent + GE.r_currentOrigin + 8)];
        for (int i = 0; i < level_maxclients; ++i)
        {
            uint client = T6GameMemory.Ent(i);
            if (mem.U8(client + GE.r_inuse) == 0)
                continue;                                                                       // 008318a6
            if (!(radiusSq > G_GetRadiusDamageDistanceSquared(origin, client)))
                continue;                                                                       // 008318c1 0042e890
            AddString(T6BgWeaponsAttach.GetWeaponName(WeaponDefs, mem.U32(ent + (uint)GL.entityState_s.weapon)));   // 008318de..008318e6
            ushort parent = mem.U16(ent + (uint)GL.gentity_t.parent);
            if (parent == 0)
                GscVm.Scr_AddUndefined(inst);                                                   // 00831915
            else
                Scr_AddEntity(T6GameMemory.Ent(parent - 1));                                    // 00831908
            Scr_AddEntity(ent);                                                                 // 00831922
            GscVm.Scr_NotifyNum(inst, mem.I32(client + GE.s_number), 0, scr_const["grenadedanger"], 3);   // 00831932
        }
    }

    // ===== t6mp 00834560: BounceMissile(ent, trace) =====
    // 1 when the missile came to rest or was consumed (the caller does not bounce it again), 0 otherwise.
    internal bool BounceMissile(uint ent, T6MissileTrace trace)
    {
        T6WeaponDef def = WeaponDefs.Def(mem.U32(ent + (uint)GL.entityState_s.weapon));
        Vector3 origin = EntOrigin(ent);
        uint originAddr = ent + GE.r_currentOrigin;
        bool inWater = SV_PointContents(origin, -1, 0x20) != 0;                                 // 008345a0 005f49f0
        int surfType = trace.SurfaceType;                                                       // 008345ac..008345b2
        Span<float> pre = stackalloc float[3];
        BG_EvaluateTrajectoryDelta(ent + GE.s_pos, MissileFractionTime(trace), pre);            // 008345e2 0051c720
        float dot = pre[0] * trace.Normal.X;
        dot += trace.Normal.Y * pre[1];
        dot += trace.Normal.Z * pre[2];                                                         // 008345e7..00834610
        float reflect = DvarBoolOrFalse("grenadeRollingEnabled") && def.isRollingGrenade != 0 ? -dot : dot * -2.0f;   // 0083461b..00834649
        uint delta = ent + GE.s_pos + TrajectoryDelta;
        mem.F32(delta) = reflect * trace.Normal.X + pre[0];                                     // 00834651..00834665
        mem.F32(delta + 4) = trace.Normal.Y * reflect + pre[1];
        mem.F32(delta + 8) = trace.Normal.Z * reflect + pre[2];

        int stickiness = def.stickiness;
        int hitId = Trace_GetEntityHitId(trace);
        bool stickable = stickiness == 1 || stickiness == 0 || hitId >= 0x12;                  // 00834695..008346b8
        if (stickiness != 4)
        {
            int hitType = mem.I16(T6GameMemory.Ent(hitId) + GE.s_eType);                        // 008346cc..008346dd
            if (hitType == 4)
                stickable = false;                                                              // 008346e7
            if (stickiness == 3 && hitType == 0xe)
                stickable = false;                                                              // 008346fc
            if (hitId < 0x3fe && trace.Sflags == 0x700000)
            {
                stickable = false;                                                              // 0083470c..00834722
                goto afterGround;
            }
        }
        if (stickable && (stickiness == 1 || stickiness == 2 || trace.Normal.Z > 0.7f))
        {
            int hit = Trace_GetEntityHitId(trace);                                              // 00834744
            mem.U16(ent + GE.s_groundEntityNum) = (ushort)hit;                                  // 00834749
            mem.I32(T6GameMemory.Ent((short)hit) + GE.flags) |= 0x100000;                       // 0083475d..00834760
        }
    afterGround:
        bool rolled = false;
        if ((mem.I32(ent + GE.s_eFlags) & 0x1000000) != 0)
        {
            bool isDud = mem.U32(ent + GrenadeStateTurretOwner) != 0;                           // 00834778..00834782
            rolled = GrenadeBounceVelocity(pre, dot, trace.Normal, surfType, def, ent + GE.s_pos, isDud,
                out float rollSlideSpeed, out Vector3 rollSlideDir);                              // 008347b2 005e6fb0
            if (rolled)
                BounceMissileRolling(ent, trace, rollSlideSpeed, rollSlideDir);
            // Rolling side traces can change currentOrigin before the common rest branch.
            origin = EntOrigin(ent);
            float speed = MathF.Sqrt(mem.F32(delta) * mem.F32(delta) + mem.F32(delta + 4) * mem.F32(delta + 4) + mem.F32(delta + 8) * mem.F32(delta + 8));   // 00834c19..00834c45
            bool belowRest = DvarFloatOrZero("grenadeRestThreshold") > speed;                   // 00834c50..00834c64
            if (stickable)
            {
                bool rest;
                if (stickiness == 1 || stickiness == 2)
                    rest = true;                                                                // 00834c7f..00834c87
                else if (1.0f > speed || trace.Normal.Z > 0.7f)
                    rest = stickiness == 3 || stickiness == 4 || belowRest;                     // 00834c89..00834cb6
                else
                    rest = false;
                if (rest)
                {
                    BounceMissileRest(ent, def, trace, origin);
                    return true;                                                                // 00834ddc
                }
            }
        }

        // 00834de8: not at rest: step off the surface (0.1 along the normal, never up) and re-trace; the trajectory restarts there.
        float nz = trace.Normal.Z * 0.1f;
        if (nz > 0.0f)
            nz = 0.0f;
        var target = new Vector3(origin.X + trace.Normal.X * 0.1f, origin.Y + trace.Normal.Y * 0.1f, origin.Z + nz);   // 00834df0..00834e42
        ushort owner = mem.U16(ent + GE.r_ownerNum);
        int pass = owner == 0 ? 0x3ff : owner - 1;                                              // 00834e48..00834e55
        T6MissileTrace step = G_MissileTrace(origin, target, pass, (uint)mem.I32(ent + GE.clipmask), mem.U32(ent + (uint)GL.entityState_s.weapon));   // 00834e72 004ac240
        float f = step.Fraction;
        Vector3 moved = new((target.X - origin.X) * f + origin.X, (target.Y - origin.Y) * f + origin.Y, (target.Z - origin.Z) * f + origin.Z);   // 00834e77..00834ec7
        SetEntOrigin(ent, moved);
        mem.F32(ent + GE.s_pos + TrajectoryBase) = moved.X;                                     // 00834ecc..00834ee2
        mem.F32(ent + GE.s_pos + TrajectoryBase + 4) = moved.Y;
        mem.F32(ent + GE.s_pos + TrajectoryBase + 8) = moved.Z;
        mem.I32(ent + GE.s_pos + TrajectoryTime) = level_time;                                  // 00834eeb
        if (!rolled)
        {
            float into = mem.F32(delta) * trace.Normal.X + trace.Normal.Y * mem.F32(delta + 4);   // 00834ef4..00834f14
            into += trace.Normal.Z * mem.F32(delta + 8);
            if (into > 25.0f)
            {
                // 00834f18..00834f8d: leaving the surface: the spin is re-derived for the new velocity.
                bool force = def.rotateType == 2, keep = def.rotateType == 1;
                Vector3 landed = MissileLandAngles(ent, trace, force, keep);                    // 00834f5a 008311e0
                mem.F32(ent + GE.s_apos + TrajectoryBase) = landed.X;
                mem.F32(ent + GE.s_apos + TrajectoryBase + 4) = landed.Y;
                mem.F32(ent + GE.s_apos + TrajectoryBase + 8) = landed.Z;
                mem.I32(ent + GE.s_apos + TrajectoryTime) = level_time;                         // 00834f84..00834f8d
            }
        }
        if (!inWater)
        {
            float tx = mem.F32(delta) - pre[0], ty = mem.F32(delta + 4) - pre[1], tz = mem.F32(delta + 8) - pre[2];
            if (MathF.Sqrt(tx * tx + ty * ty + tz * tz) > 100.0f)
                return true;                                                                    // 00834f97..00834fd6: a hard hit (the speed changed by more than 100)
        }
        return false;
    }

    // ===== t6mp 008347c6..00834c14: rolling-grenade bump, wobble, curve and visual spin =====
    void BounceMissileRolling(uint ent, T6MissileTrace trace, float slideSpeed, Vector3 slideDir)
    {
        uint delta = ent + GE.s_pos + TrajectoryDelta;
        float dt = BitConverter.Int32BitsToSingle(0x3d4ccccd);
        // G_random is stored to a float here, unlike the later curve initialization.
        float random = (float)GameRandom();
        if (DvarFloatOrZero("grenadeBumpFreq") > random)
        {
            float max = DvarFloatOrZero("grenadeBumpMax");
            float bump = (float)((double)DvarFloatOrZero("grenadeBumpMag") * slideSpeed);
            if (0.0 <= (double)bump - max) bump = max;
            if ((double)bump > (double)DvarFloatOrZero("bg_gravity") * dt)
            {
                mem.F32(delta) = trace.Normal.X * bump + mem.F32(delta);
                mem.F32(delta + 4) = trace.Normal.Y * bump + mem.F32(delta + 4);
                mem.F32(delta + 8) = trace.Normal.Z * bump + mem.F32(delta + 8);
            }
        }
        if (25f > slideDir.Z && trace.Normal.Z > 0.7f)
        {
            float oldPhase = mem.F32(ent + 0x280);
            float increment = (float)((double)DvarFloatOrZero("grenadeWobbleFreq") * slideSpeed);
            increment *= dt;
            increment *= 2f;
            increment *= BitConverter.Int32BitsToSingle(0x40490fd0);
            float phase = increment + oldPhase;
            float twoPi = BitConverter.Int32BitsToSingle(0x40c90fd0);
            while (phase > twoPi) phase -= twoPi;
            mem.F32(ent + 0x280) = phase;
            float sineDelta = MathF.Sin(phase) - MathF.Sin(oldPhase);
            if (slideSpeed > 0.01f)
            {
                double scale = ((double)DvarFloatOrZero("grenadeWobbleFwdMag") * sineDelta + slideSpeed) / slideSpeed;
                mem.F32(delta) = (float)((double)mem.F32(delta) * scale);
                mem.F32(delta + 4) = (float)((double)mem.F32(delta + 4) * scale);
                mem.F32(delta + 8) = (float)((double)mem.F32(delta + 8) * scale);
            }
            Vector3 side = new(trace.Normal.Z * slideDir.Y - trace.Normal.Y * slideDir.Z,
                trace.Normal.X * slideDir.Z - trace.Normal.Z * slideDir.X,
                trace.Normal.Y * slideDir.X - trace.Normal.X * slideDir.Y);
            float sideScale = (float)(1.0 - (double)DvarFloatOrZero("grenadeWobbleSideDamp") * slideSpeed);
            if (-sideScale < 0.0 && sideScale > 0f)
            {
                double magnitude = (double)DvarFloatOrZero("grenadeWobbleSideMag") * sineDelta * sideScale;
                Vector3 start = EntOrigin(ent);
                Vector3 target = new((float)((double)side.X * magnitude + start.X),
                    (float)((double)side.Y * magnitude + start.Y), (float)((double)side.Z * magnitude + start.Z));
                ushort owner = mem.U16(ent + GE.r_ownerNum);
                T6MissileTrace sideTrace = G_MissileTrace(start, target, owner == 0 ? 0x3ff : owner - 1,
                    (uint)mem.I32(ent + GE.clipmask), mem.U32(ent + (uint)GL.entityState_s.weapon));
                SetEntOrigin(ent, new((target.X - start.X) * sideTrace.Fraction + start.X,
                    (target.Y - start.Y) * sideTrace.Fraction + start.Y,
                    (target.Z - start.Z) * sideTrace.Fraction + start.Z));
            }
            if (mem.F32(ent + 0x284) == 0f)
                mem.F32(ent + 0x284) = (float)(GameRandom() * 2.0 - 1.0);
            double curve = (double)DvarFloatOrZero("grenadeCurveMax") * mem.F32(ent + 0x284);
            mem.F32(delta) = (float)((double)side.X * curve + mem.F32(delta));
            mem.F32(delta + 4) = (float)((double)side.Y * curve + mem.F32(delta + 4));
            mem.F32(delta + 8) = (float)((double)side.Z * curve + mem.F32(delta + 8));
        }
        Vector3 velocity = new(mem.F32(delta), mem.F32(delta + 4), mem.F32(delta + 8));
        float speed = MathF.Sqrt(velocity.X * velocity.X + velocity.Y * velocity.Y + velocity.Z * velocity.Z);
        float circumference = 5f * BitConverter.Int32BitsToSingle(0x40490fd0);
        circumference *= 2f;
        float turns = speed / circumference;
        uint apos = ent + GE.s_apos;
        mem.F32(apos + TrajectoryBase + 4) = T6GrenadeMath.VecToAngles(velocity).Y;
        mem.F32(apos + TrajectoryBase + 8) = 90f;
        mem.F32(apos + TrajectoryDelta) = turns * 360f;
        mem.F32(apos + TrajectoryDelta + 4) = 0;
        mem.F32(apos + TrajectoryDelta + 8) = 0;
    }

    // ===== t6mp 00834cbc..00834ddc: the grenade comes to rest =====
    void BounceMissileRest(uint ent, T6WeaponDef def, T6MissileTrace trace, Vector3 origin)
    {
        G_SetOrigin(ent, [origin.X, origin.Y, origin.Z]);                                       // 00834cbe 006c4420: the trajectory stops here
        Vector3 angles = def.stickiness switch
        {
            4 or 2 => MissileLandAnglesFlatMaintainingDirection(ent, trace),                    // 00834d0c
            3 => MissileLandAnglesFlat(ent, trace),                                             // 00834ce7
            _ => MissileLandAngles(ent, trace, true, false),                                    // 00834cfa
        };
        G_SetAngle(ent, [angles.X, angles.Y, angles.Z]);                                        // 00834d1c 00429a30
        mem.F32(ent + MissileSurfaceNormal) = trace.Normal.X;                                   // 00834d21..00834d3c
        mem.F32(ent + MissileSurfaceNormal + 4) = trace.Normal.Y;
        mem.F32(ent + MissileSurfaceNormal + 8) = trace.Normal.Z;
        if (!def.timedDetonation)
            mem.I32(ent + GE.nextthink) = 0;                                                    // 00834d4b
        CheckGrenadeDanger(ent);                                                                // 00834d57 00831850
        short ground = mem.I16(ent + GE.s_groundEntityNum);
        if (ground != 0x3ff && ground != 0x3fe && ground < 0x400 && mem.U16(T6GameMemory.Ent(ground) + GE.s_eType) == 6)
        {
            mem.I32(ent + GE.flags) |= 0x1000;                                                  // 00834d99
            // Client00602460 wraps the same link core, then computes the relative axis/translation.
            if (G_EntLinkTo(ent, T6GameMemory.Ent(ground), 0)) G_CalcTagAxis(ent, false);
        }
        GscVm.Scr_NotifyNum(inst, mem.I32(ent + GE.s_number), 0, scr_const["stationary"], 0);   // 00834dba 00415b40
        if (def.bProjExplodeWhenStationary)
            mem.I32(ent + GE.nextthink) = level_time + 1;                                       // 00834dcf..00834dd6
    }
}
