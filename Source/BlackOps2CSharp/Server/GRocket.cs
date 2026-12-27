using System.Numerics;
using T6.Content.Loader;
using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// The rocket family of the server's weapon firing, from the t6mp image (the recovered server source g_weapon.cpp / g_missile.cpp is the
// map; every constant, branch and float order below is the client's):
//
//   Weapon_RocketLauncher_Fire  t6mp 00652ce0   FireWeapon's projectile case of every weapon class but grenades.
//   gunrandom                   t6mp 0086a070   a random point of the unit disc: (cos, sin) of a random angle times a random radius.
//   G_FireRocket                t6mp 0066f7d0   the rocket entity (handler 0xc, eType 4) of a launch.
//   InitRocketTimer             t6mp 00837cb0   the fuse of a rocket.
//   MissileTrajectory           t6mp 00837710   the rocket flight step (GMissile.cs): thrust and curvature of a rocket off a linear path.
//
// Sidewinder/hellfire target steering and target transforms live in GMissileGuidance.cs.
// Remaining loud traps: Javelin / wire / TV / drone steering (00837090),
// the TV-guided player link (834ff0), controlled missile (836cd0), and a launcher on a mover
// that carries entities (mover_info 005f39a0).
// ============================================================================

/// <summary>The arithmetic of a rocket launch free of the game state (replayed against t6mp.exe by Tests/WeaponOracle/rocket_oracle.py).</summary>
internal static class T6RocketMath
{
    static float Bits(int bits) => BitConverter.Int32BitsToSingle(bits);

    // t6mp 00832ee0: MissileIsReadyForSteering. The client subtracts elapsed
    // seconds from the authored acceleration time before comparing with zero.
    internal static bool ReadyForSteering(float accelerationTime, int levelTime, int trajectoryTime) =>
        0.0f >= accelerationTime - (float)(levelTime - trajectoryTime) * Bits(0x3a83126f);

    // t6mp 008370bc..00837137: these are genuine guidance eligibility gates,
    // including the targetless return for ordinary lock-on missiles. The
    // COMISS/JB gate returns on unordered too; the server decompile's 0 <
    // remaining-time expression loses that client NaN behavior.
    internal static bool ShouldSteer(int guidanceType, bool hasTarget, float accelerationTime,
        int levelTime, int trajectoryTime) => guidanceType != 0 &&
        (guidanceType is 5 or 6 or 8 || hasTarget) &&
        ReadyForSteering(accelerationTime, levelTime, trajectoryTime);

    // t6mp 008328c0..0083297a: G_flrand (00641670) leaves an x87
    // random range value; multiplication by curvature occurs before its float store.
    internal static Vector3 DestabilizationCurvature(bool alreadyStarted, Vector3 oldCurvature,
        float maximum, ref uint holdrand)
    {
        float x = DestabilizationSample(alreadyStarted, maximum, ref holdrand);
        float y = DestabilizationSample(alreadyStarted, maximum, ref holdrand);
        float z = DestabilizationSample(alreadyStarted, maximum, ref holdrand);
        if (alreadyStarted)
        {
            if (oldCurvature.Y < 0) x = -x;
            if (oldCurvature.X > 0) y = -y;
        }
        return new(x, y, z);
    }

    static float DestabilizationSample(bool alreadyStarted, float maximum, ref uint holdrand)
    {
        holdrand = holdrand * 0x343fdu + 0x269ec3u;
        double sample = (double)(int)(holdrand >> 17) * (double)Bits(0x38000000);
        if (!alreadyStarted) sample = sample * 2.0 - 1.0;
        return (float)(sample * (double)maximum);
    }

    /// <summary>G_random() (t6mp 0067e090) as the x87 value it leaves: the high 15 bits of holdrand times 2^-15.</summary>
    internal static double GRandom(ref uint holdrand)
    {
        holdrand = holdrand * 0x343fdu + 0x269ec3u;
        return (double)(int)(holdrand >> 17) * (double)Bits(0x38000000);
    }

    /// <summary>gunrandom (t6mp 0086a070): r = cos(angle) * radius, u = radius * sin(angle), the angle G_random * 360 degrees, the radius G_random;
    /// both rounded to float before use, the products at x87 width rounded to float.</summary>
    internal static void GunRandom(ref uint holdrand, out float r, out float u)
    {
        float angle = (float)(GRandom(ref holdrand) * 360.0);                                   // 0086a073..0086a07e
        float radius = (float)GRandom(ref holdrand);                                            // 0086a082..0086a087
        float radians = (float)((double)angle * (double)Bits(0x3c8efa35));                      // 0086a08e..0086a0a4
        T6View.SinCos(radians, out float sin, out float cos);                                   // 0086a0ae fsincos
        r = (float)((double)cos * (double)radius);                                              // 0086a0be..0086a0d1
        u = (float)((double)radius * (double)sin);                                              // 0086a0d3..0086a0d7
    }

    /// <summary>The direction of a launch (t6mp 00652cef..00652e35): forward * 16 plus right / up by a random point of the spread disc
    /// (16 * tan(spread)), normalised by the length (by 1 when it is not positive).</summary>
    internal static Vector3 AimDirection(float spread, ref uint holdrand, Vector3 f, Vector3 rt, Vector3 up)
    {
        float radians = spread * Bits(0x3c8efa35);                                              // 00652cef
        float tan = (float)Math.Tan((double)radians);                                           // 00652cf9 a7476a (__libm_sse2_tanf, as Bullet_Fire)
        float scale = tan * 16.0f;                                                              // 00652cfe
        GunRandom(ref holdrand, out float r, out float u);                                      // 00652d16
        float rs = r * scale, us = u * scale;                                                   // 00652d38..00652d4a
        float dx = up.X * us + (rt.X * rs + f.X * 16.0f);                                       // 00652d54..00652d88
        float dy = up.Y * us + (rt.Y * rs + f.Y * 16.0f);
        float dz = up.Z * us + (rt.Z * rs + f.Z * 16.0f);
        float length = MathF.Sqrt(dx * dx + dy * dy + dz * dz);                                 // 00652da6..00652dc7
        float inverse = 1.0f / T6GrenadeMath.LengthOrOne(length);                               // 00652dce..00652df3
        return new Vector3(dx * inverse, dy * inverse, dz * inverse);                           // 00652dfa..00652e35
    }

    /// <summary>What G_FireRocket reads: the weapon definition members, the shooter's state and the launch vectors.</summary>
    internal struct RocketLaunchInput
    {
        public int Speed, SpeedUp, Guided, DestabilizeDistance, LevelTime, LastServerTime;
        public float TimeToAccelerate, Curvature, ProjLifetime, DestabilizationRate, AirburstAdjust;
        public bool HasClient, AirburstWeapon;
        public uint AirburstMark;
        public int ShooterFlags;
        public Vector3 Dir, Launch, GunVelAdj, ShooterAposBase;
    }

    /// <summary>What G_FireRocket writes into the new rocket entity.</summary>
    internal sealed class RocketLaunch
    {
        public int Lag, LaunchTime, NextThink, PosTime, FlagsOr;
        public byte PosType, AposType;
        public float AirburstTime, AirburstDistance, DestabilizeTime;
        public bool Airburst, Curvature;
        public Vector3 PosBase, PosDelta, Origin, Angles, CurvatureAccel;
        public Vector3 Dir, Launch;
    }

    /// <summary>The direction normalised by its length, or by 1 when the length is not positive (the comiss -length / jb idiom).</summary>
    internal static Vector3 NormalizeOrKeep(Vector3 v)
    {
        float length = MathF.Sqrt(v.Y * v.Y + v.X * v.X + v.Z * v.Z);
        float inverse = 1.0f / T6GrenadeMath.LengthOrOne(length);
        return new Vector3(v.X * inverse, inverse * v.Y, inverse * v.Z);
    }

    /// <summary>G_FireRocket (t6mp 0066f7d0) minus its entity plumbing: every number the rocket gets, in the order the instructions compute them.
    /// The caller has already refused the guided types this does not port (a TV-guided rocket).</summary>
    internal static RocketLaunch Launch(in RocketLaunchInput i, ref uint holdrand)
    {
        var o = new RocketLaunch();
        Vector3 dir = NormalizeOrKeep(i.Dir);                                                   // 0066f7eb..0066f864
        Vector3 launch = i.Launch;
        if (i.Guided == 3)
        {
            // 0066f876..0066f943: a javelin tilts up (0.3 on z), and starts 2.5 along the right axis of the shooter's angles.
            dir.Z += Bits(0x3e99999a);
            dir = NormalizeOrKeep(dir);
            T6View.AngleVectors(i.ShooterAposBase, out _, out Vector3 javelinRight, out _);     // 0066f8fa 0056bdc0
            launch = new Vector3(javelinRight.X * 2.5f + launch.X, javelinRight.Y * 2.5f + launch.Y, javelinRight.Z * 2.5f + launch.Z);
        }
        if (i.Guided == 6)
            launch = new Vector3(dir.X * 13.0f + launch.X, dir.Y * 13.0f + launch.Y, dir.Z * 13.0f + launch.Z);   // 0066f964..0066f99e
        o.Dir = dir;
        o.Launch = launch;

        o.Lag = i.HasClient ? i.LastServerTime - i.LevelTime : 0;                               // 0066f9ef..0066fa0d
        o.LaunchTime = o.Lag + i.LevelTime;                                                     // 0066fa17..0066fa23
        if (i.HasClient && i.AirburstMark != 0 && (float)i.Speed > 0.0f && i.AirburstWeapon && i.Guided == 0)
        {
            // 0066fa26..0066faca: the shot's mark distance plus the airburst adjustment is its fuse (over the speed) and activation distance.
            double mark = (double)i.AirburstMark;
            double adjust = i.AirburstAdjust;
            o.AirburstTime = (float)((mark + adjust) / (double)i.Speed);                        // 0066fa8e..0066faa9
            o.AirburstDistance = (float)(mark + adjust);                                        // 0066fab2..0066faca
            o.Airburst = true;
        }
        if (i.HasClient)
            o.LaunchTime += T6GrenadeMath.LaunchDelayForSpeed((float)i.Speed);                  // 0066fad0..0066fb16

        // 00837cb0 InitRocketTimer: the airburst fuse when set, else projLifetime, to ms by truncation; never more than a minute out.
        float seconds = o.AirburstTime;                                                         // 00837cba
        if (!(seconds > 0.0f))
            seconds = i.ProjLifetime;                                                           // 00837cc8
        o.NextThink = i.LevelTime - T6GrenadeMath.Cvttss2si(seconds * -1000.0f);                                  // 00837cd0..00837ce4
        if (o.NextThink > i.LevelTime + 0xea60)
            o.NextThink = i.LevelTime + 0xea60;                                                 // 00837d21..00837d33

        // 0066fcaa..0066fd37: linear along the aim at the projectile speed (and its up speed); a weapon that accelerates starts at rest
        // (a heat seeker at 15 % of its speed).
        o.PosType = 3;
        Vector3 delta = default;
        bool haveDelta = true;
        float speed = (float)i.Speed;
        if (i.TimeToAccelerate > 0.0f)
        {
            o.PosType = 1;                                                                      // 0066fcc1
            if (i.Guided != 8)
                haveDelta = false;                                                              // 0066fce3: the delta stays 0
            else
                speed *= Bits(0x3e19999a);                                                      // 0066fcce..0066fcd9
        }
        if (haveDelta)
        {
            delta = new Vector3(dir.X * speed, speed * dir.Y, speed * dir.Z);                   // 0066fcfe..0066fd1d
            delta.Z = (float)i.SpeedUp + delta.Z;                                               // 0066fd22..0066fd32
        }
        o.PosTime = o.Lag + i.LevelTime;                                                        // 0066fd37..0066fd4a
        o.PosBase = launch;                                                                     // 0066fd4d..0066fd62
        delta = new Vector3(delta.X + i.GunVelAdj.X, i.GunVelAdj.Y + delta.Y, i.GunVelAdj.Z + delta.Z);   // 0066fd65..0066fd8a
        delta = new Vector3((float)T6GrenadeMath.Cvttss2si(delta.X), (float)T6GrenadeMath.Cvttss2si(delta.Y), (float)T6GrenadeMath.Cvttss2si(delta.Z));     // 0066fd8f..0066fdbb: whole units
        o.PosDelta = delta;
        o.Origin = launch;                                                                      // 0066fdc0..0066fddb
        o.Angles = T6GrenadeMath.VecToAngles(delta);                                            // 0066fdef 005cd2a0 (the direction's angles of 0066fde2 are overwritten)
        o.AposType = 0;                                                                         // 0066fdf6 00429a30 G_SetAngle

        if (i.Curvature > 0.0f)
        {
            // 0066fe0f..0066ff1b: a random sideways acceleration: a random angle and a random strength up to the curvature, along the
            // rocket's right and up axes.
            o.PosType = 1;                                                                      // 0066fe21
            T6View.AngleVectors(o.Angles, out _, out Vector3 right, out Vector3 up);            // 0066fe25 0056bdc0
            float angle = (float)(GRandom(ref holdrand) * 360.0);                               // 0066fe2d..0066fe38
            float strength = (float)(GRandom(ref holdrand) * (double)i.Curvature);              // 0066fe3c..0066fe53
            float radians = (float)((double)angle * (double)Bits(0x3c8efa35));                  // 0066fe5b..0066fe65
            T6View.SinCos(radians, out float sin, out float cos);                               // 0066fe6f fsincos
            float cb = cos * strength;                                                          // 0066fe7f..0066fe85
            float sb = sin * strength;                                                          // 0066febf..0066fec5
            o.CurvatureAccel = new Vector3(up.X * sb + right.X * cb, up.Y * sb + right.Y * cb, up.Z * sb + right.Z * cb);   // 0066fe97..0066ff13
            o.Curvature = true;
        }
        if (i.Guided != 0)
        {
            o.PosType = 1;                                                                      // 0066ff23
            o.AposType = 1;                                                                     // 0066ff27
            if (i.Guided is 3 or 7 or 4)
                o.PosType = 6;                                                                  // 0066ff51 / 0066ff43
        }
        o.DestabilizeTime = (float)i.DestabilizeDistance / (float)i.Speed * 1000.0f;            // 0066ff8a..0066ffb6
        o.FlagsOr = i.DestabilizationRate == 0.0f ? 0x20000 : i.ShooterFlags & 0x20000;         // 0066ffbe..0066ffeb
        return o;
    }

    /// <summary>The kick a non-full-auto launcher gives its holder (t6mp 00653024..00653081): -forward * 64 added to the velocity, never upward.</summary>
    internal static Vector3 Knockback(Vector3 forward, Vector3 velocity)
    {
        float kx = -forward.X, ky = -forward.Y, kz = -forward.Z;                                // 00653024..00653040
        if (kz > 0.0f)
            kz = 0.0f;                                                                          // 00653046..0065304e
        return new Vector3(kx * 64.0f + velocity.X, ky * 64.0f + velocity.Y, kz * 64.0f + velocity.Z);   // 0065305c..00653081
    }
}

internal sealed partial class T6ServerGame
{
    // missile union members of a rocket (t6mp offsets into the gentity_t; the grenade members are in GProjectile.cs / GMissile.cs).
    const uint RocketAirburstTime = 0x64;           // s.lerp.u + 0x10: the airburst fuse in seconds (a float)
    const uint RocketDestabilizeTime = 0x230;       // missile union +4: destabilizeDistance / speed in ms (a float)
    const uint RocketAirburstDistance = 0x258;      // missile union: the airburst activation distance (a float)
    const uint RocketCurvatureAccel = 0x25c;        // missile union: the curvature acceleration (3 floats, shared with the grenade smoke colour)
    const uint RocketTargetOffset = 0x268;          // missile union: the lock-on target's offset (3 floats)
    const uint RocketTargetFlag = 0x274, RocketTargetNotTop = 0x278;

    // t6mp 00832870: authentic per-rocket destabilization timing and RNG. The
    // trajectory clock changes only when a new curvature interval is selected.
    void RunMissile_Destabilize(uint ent, T6WeaponDef def)
    {
        uint pos = ent + GE.s_pos;
        bool started = (mem.I32(ent + GE.flags) & 0x10000) != 0;
        if (unchecked(T6GrenadeMath.Cvttss2si(mem.F32(ent + RocketDestabilizeTime)) +
            mem.I32(pos + TrajectoryTime)) < level_time)
        {
            Vector3 curvature = T6RocketMath.DestabilizationCurvature(started,
                new(mem.F32(ent + RocketCurvatureAccel), mem.F32(ent + RocketCurvatureAccel + 4),
                    mem.F32(ent + RocketCurvatureAccel + 8)), def.destabilizationCurvatureMax, ref animHoldrand_);
            WriteVector(ent + RocketCurvatureAccel, curvature);
            mem.I32(pos + TrajectoryTime) = level_time;
            mem.F32(ent + RocketDestabilizeTime) = def.destabilizationRateTime * 1000.0f;
            mem.I32(ent + GE.flags) |= 0x10000;
        }
        else if (!started) return;
        uint angles = ent + GE.s_apos + TrajectoryBase;
        Vector3 nextAngles = new(
            mem.F32(ent + RocketCurvatureAccel) * 0.05f + mem.F32(angles),
            mem.F32(ent + RocketCurvatureAccel + 4) * 0.05f + mem.F32(angles + 4),
            mem.F32(ent + RocketCurvatureAccel + 8) * 0.05f + mem.F32(angles + 8));
        G_SetAngle(ent, [nextAngles.X, nextAngles.Y, nextAngles.Z]);
        T6View.AngleVectors(nextAngles, out Vector3 forward, out _, out _);
        WriteVector(pos + TrajectoryDelta, forward * (float)def.iProjectileSpeed);
        WriteVector(pos + TrajectoryBase, EntOrigin(ent));
        mem.U8(pos) = 1;
        mem.U8(ent + GE.s_apos) = 1;
        Missile_ApplyAttractorsRepulsors(ent);
    }

    // ===== t6mp 00652ce0: Weapon_RocketLauncher_Fire(ent, weapon, spread, wp, gunVel, target, targetOffset, pumpScripts) =====
    // The aim direction is the forward axis (times 16) plus right / up by a random point of the spread disc (16 * tan(spread)), normalised;
    // fired from the muzzle. A launch by a player standing on a mover that carries entities adds the mover's push velocity.
    // A non-full-auto launcher kicks its holder back by 64 along the shot (never upward).
    internal uint Weapon_RocketLauncher_Fire(uint ent, uint weapon, float spread, T6WeaponParms wp, Vector3 gunVel, uint target, Vector3 targetOffset, bool pumpScripts)
    {
        Vector3 f = wp.Forward;
        Vector3 dir = T6RocketMath.AimDirection(spread, ref animHoldrand_, f, wp.Right, wp.Up);   // 00652cef..00652e35
        Vector3 launch = wp.MuzzleTrace;
        Vector3 gunVelAdj = gunVel;

        uint client = mem.U32(ent + GE.client);
        T6WeaponDef def = WeaponDefs.Def(weapon);                                               // 00652e3b 005846f0
        if (client != 0 && def.guidedMissileType != 6)
            gunVelAdj = MoverPushVelocity(client, gunVelAdj);                                   // 00652e7f..00652fa8 (G_CheckPlayerGroundMover, get_position 005d0350)

        uint rocket = G_FireRocket(ent, weapon, launch, dir, gunVelAdj, target, targetOffset);  // 00652fd6 0066f7d0 (dir and launch are modified in place by retail)
        if (client != 0 && T6BgWeapons.GetFireType(WeaponDefs, wp.Weapon) != 0)                 // 00652fde..00652ffb 00573df0
        {
            if (!DvarBoolOrFalse("tu11_useMissileKnockbackHeldWeaponsOnly")
                || wp.Weapon == mem.U32(client + (uint)GL.playerState_s.weapon))                // 00653007..00653022
            {
                uint v = client + (uint)GL.playerState_s.velocity;
                WriteVector(v, T6RocketMath.Knockback(f, new Vector3(mem.F32(v), mem.F32(v + 4), mem.F32(v + 8))));   // 00653024..00653081
            }
        }
        RunMissileForLagCompensation(rocket, pumpScripts);                                      // 00653086..006530ec
        return rocket;
    }

    // ===== t6mp 0066f7d0: G_FireRocket(ent, weapon, launch, dir, gunVelAdj, target, targetOffset) =====
    // The numbers are T6RocketMath.Launch; this spawns the entity and writes them (and the handles, the team, the flags, the script notify).
    internal uint G_FireRocket(uint ent, uint weapon, Vector3 launch, Vector3 dir, Vector3 gunVelAdj, uint target, Vector3 targetOffset)
    {
        T6WeaponDef def = WeaponDefs.Def(weapon);                                               // 0066f7df 005846f0
        uint client = mem.U32(ent + GE.client);
        var input = new T6RocketMath.RocketLaunchInput
        {
            Speed = def.iProjectileSpeed, SpeedUp = def.iProjectileSpeedUp, Guided = def.guidedMissileType,
            DestabilizeDistance = def.destabilizeDistance, LevelTime = level_time,
            LastServerTime = client != 0 ? mem.I32(client + (uint)GC.AfterSess(GL.gclient_t.lastServerTime)) : 0,
            TimeToAccelerate = def.timeToAccelerate, Curvature = def.projectileCurvature, ProjLifetime = def.projLifetime,
            DestabilizationRate = def.destabilizationRateTime,
            AirburstAdjust = client != 0 && mem.U32(client + (uint)GL.playerState_s.airburstMarkDistance) != 0 ? DvarFloatOrZero("airburstAdjustDistance") : 0.0f,   // 0066fa7d 005be6f0
            HasClient = client != 0,
            AirburstWeapon = WeaponDefs.Def(mem.U32(ent + (uint)GL.entityState_s.weapon)).bAirburstWeapon,
            AirburstMark = client != 0 ? mem.U32(client + (uint)GL.playerState_s.airburstMarkDistance) : 0,
            ShooterFlags = mem.I32(ent + GE.flags),
            Dir = dir, Launch = launch, GunVelAdj = gunVelAdj,
            ShooterAposBase = new Vector3(mem.F32(ent + GE.s_apos + TrajectoryBase), mem.F32(ent + GE.s_apos + TrajectoryBase + 4), mem.F32(ent + GE.s_apos + TrajectoryBase + 8)),
        };
        if (def.guidedMissileType == 6)
            throw Trap(0x00834ff0, "G_FireRocket: a TV-guided rocket (its launch offset, owner link G_LinkPlayerToRocket and fuel clock) is not ported");
        T6RocketMath.RocketLaunch launchData = T6RocketMath.Launch(input, ref animHoldrand_);

        uint rocket = G_Spawn();                                                                // 0066f9a3 00593230
        sl.Scr_SetString(ref mem.U16(rocket + GE.classname), scr_const["rocket"]);              // 0066f9b9 0045c740
        mem.U16(rocket + GE.s_eType) = 4;                                                       // 0066f9c3
        mem.U32(rocket + (uint)GL.entityState_s.weapon) = weapon;                               // 0066f9d4
        mem.U8(rocket + (uint)GL.entityState_s.weaponModel) = 0;                                // 0066f9da
        if (client != 0)
        {
            mem.I32(rocket + GrenadeLagTime) = launchData.Lag;                                  // 0066f9ef..0066f9fb
            mem.U32(rocket + GrenadeStateOwnerClient) = mem.U8(ent + GE.s_clientNum);           // 0066fa01..0066fa08
        }
        else
            mem.I32(rocket + GrenadeLagTime) = 0;                                               // 0066fa0d
        mem.I32(rocket + GrenadeStateLaunchTime) = launchData.LaunchTime;                       // 0066fa17..0066fb16
        if (launchData.Airburst)
        {
            mem.F32(rocket + RocketAirburstTime) = launchData.AirburstTime;                     // 0066faa9
            mem.F32(rocket + RocketAirburstDistance) = launchData.AirburstDistance;             // 0066faca
        }

        uint turret = mem.U32(ent + (uint)GL.gentity_t.pTurretInfo);
        uint owner = ent;
        if (turret != 0 && (mem.U32(turret + 8) & 0x40000) != 0)
            owner = T6GameMemory.Ent(mem.I16(ent + (uint)GL.entityState_s.otherEntityNum));     // 0066fb2c..0066fb39
        EntHandle_SetEnt(rocket + GE.r_ownerNum, owner);                                        // 0066fb45 / 0066fb67 004b6280
        EntHandle_SetEnt(rocket + (uint)GL.gentity_t.parent, owner);                            // 0066fb73
        mem.I32(rocket + GE.clipmask) = 0x280e893;                                              // 0066fb78
        mem.U8(rocket + GE.handler) = 0xc;                                                      // 0066fb82
        if (def.impactType is 9 or 10 or 12)
            mem.I32(rocket + GE.clipmask) = 0x280e8b3;                                          // 0066fb9b
        mem.I32(rocket + GE.nextthink) = launchData.NextThink;                                  // 0066fba9 00837cb0 InitRocketTimer
        mem.F32(rocket + MissileTravelDistance) = 0.0f;                                         // 0066fbbf
        EntHandle_SetEnt(rocket + (uint)GL.gentity_t.missileTargetEnt, target);                 // 0066fbc7
        WriteVector(rocket + RocketTargetOffset, targetOffset);                                 // 0066fbd7..0066fc0e
        mem.I32(rocket + GrenadeTeam) = client != 0 ? mem.I32(client + GCH.ClientStateTeam) : mem.U8(ent + (uint)GL.gentity_t.team);   // 0066fc0e..0066fc2d
        if (def.bForceBounce)
            mem.I32(rocket + GE.s_eFlags) = 0x1000000;                                          // 0066fc3c
        int clientIndex = client != 0 ? (int)((client - T6GameMemory.Client(0)) / 0x5808) : 0;  // 0066fc43..0066fc68
        mem.U16(rocket + GE.s_lerp + GL.LerpEntityState.faction) = (ushort)((clientIndex << 4) | mem.U16(rocket + GrenadeTeam));   // 0066fc6b..0066fc73
        mem.U8(rocket + GE.r_svFlags) = 8;                                                      // 0066fc77 0059cfb0

        uint pos = rocket + GE.s_pos;
        mem.U8(pos) = launchData.PosType;                                                       // 0066fcad..0066ff51
        mem.I32(pos + TrajectoryTime) = launchData.PosTime;                                     // 0066fd4a
        WriteVector(pos + TrajectoryBase, launchData.PosBase);                                  // 0066fd4d..0066fd62
        WriteVector(pos + TrajectoryDelta, launchData.PosDelta);                                // 0066fd65..0066fdbb
        SetEntOrigin(rocket, launchData.Origin);                                                // 0066fdc0..0066fddb
        G_SetAngle(rocket, [launchData.Angles.X, launchData.Angles.Y, launchData.Angles.Z]);    // 0066fdf6 00429a30
        if (launchData.Curvature)
            WriteVector(rocket + RocketCurvatureAccel, launchData.CurvatureAccel);              // 0066fe97..0066ff13
        if (def.guidedMissileType != 0)
        {
            mem.U8(rocket + GE.s_apos) = launchData.AposType;                                   // 0066ff27
            mem.I32(pos + TrajectoryDuration) = 0;                                              // 0066ff2b
            if (def.guidedMissileType is 3 or 7)
            {
                mem.I32(rocket + RocketTargetFlag) = 0;                                         // 0066ff55
                mem.I32(rocket + RocketTargetNotTop) = EntityIsScriptTarget(target) ? 0 : 1;    // 0066ff5b..0066ff6a 004153f0
            }
        }
        if (def.projectileModel != 0)
            G_SetModel(rocket, ZoneString(Database.Memory.U32(def.projectileModel)));           // 0066ff7b 00ae68d0 004a8b40
        mem.F32(rocket + RocketDestabilizeTime) = launchData.DestabilizeTime;                   // 0066ffb6
        mem.U32(rocket + GrenadeStateTurretOwner) = 0;                                          // 0066ffac
        mem.I32(rocket + GE.flags) |= launchData.FlagsOr;                                       // 0066ffd3 / 0066ffeb
        G_DObjUpdate(rocket);                                                                   // 0066fff2 004bd5e0
        G_AddDObjContentsAndBounds(rocket);                                                     // 00670000..0067002b
        SV_LinkEntity(rocket);                                                                  // 0067002c 004090a0
        if (target != 0)
            Scr_AddEntity(target);                                                              // 00670053 006a4790
        else
            GscVm.Scr_AddUndefined(inst);                                                       // 00670060 004099d0
        AddString(T6BgWeaponsAttach.GetWeaponName(WeaponDefs, weapon));                         // 0067007c 00458190 00670084 0048f350
        Scr_AddEntity(rocket);                                                                  // 0067008c
        GscVm.Scr_NotifyNum(inst, mem.I32(ent + GE.s_number), 0, scr_const["missile_fire"], 3);   // 0067009c 00415b40
        return rocket;
    }

    // ===== t6mp 008377c4..00837b30: the rocket flight step of MissileTrajectory =====
    // Once its launch time has passed, a rocket off a linear trajectory (an accelerating or curving one, or a guided one) is moved by hand
    // every 50 ms: a weapon that accelerates adds its aim axis times the missing speed (or speed / time to accelerate, per tick) to its
    // velocity, a curving one adds its sideways acceleration; its trajectory base then advances by the velocity times 0.05 and is the next
    // position. Lock-on steering is owned by GMissileGuidance; controlled missiles (836cd0)
    // and the remaining guidance kinds still fail explicitly until their bodies are ported.
    bool RocketFlightStep(uint ent, T6WeaponDef def, Span<float> next)
    {
        if (IsMissileClientControlled(ent))
        {
            MissileTrajectoryClientControlled(ent, next, T6GameMemory.Ent(mem.U16(ent + GE.r_ownerNum) - 1));
            return true;
        }
        float tick = BitConverter.Int32BitsToSingle(0x3d4ccccd);                                // 0.05: one 50 ms frame
        uint delta = ent + GE.s_pos + TrajectoryDelta;
        if (def.timeToAccelerate > 0.0f)
        {
            T6View.AngleVectors(new Vector3(mem.F32(ent + GE.r_currentAngles), mem.F32(ent + GE.r_currentAngles + 4), mem.F32(ent + GE.r_currentAngles + 8)),
                out Vector3 aim, out _, out _);                                                 // 00837821 0056bdc0
            float dx = mem.F32(delta);
            float along = aim.X * dx + aim.Y * mem.F32(delta + 4);                              // 00837826..00837858
            along += aim.Z * mem.F32(delta + 8);
            float speed = (float)def.iProjectileSpeed;                                          // 0083785c..00837867
            float step = along >= speed ? speed - along : speed / def.timeToAccelerate * tick;  // 0083786a..0083788d
            mem.F32(delta) = aim.X * step + dx;                                                 // 00837891..008378b5
            mem.F32(delta + 4) = aim.Y * step + mem.F32(delta + 4);
            mem.F32(delta + 8) = aim.Z * step + mem.F32(delta + 8);
        }
        if (def.projectileCurvature > 0.0f)
        {
            mem.F32(delta) = mem.F32(ent + RocketCurvatureAccel) * tick + mem.F32(delta);       // 008378cb..00837908
            mem.F32(delta + 4) = mem.F32(ent + RocketCurvatureAccel + 4) * tick + mem.F32(delta + 4);
            mem.F32(delta + 8) = mem.F32(ent + RocketCurvatureAccel + 8) * tick + mem.F32(delta + 8);
        }
        GuidedMissileSteering(ent, def);                                                       // 0083790f 00837090
        uint posBase = ent + GE.s_pos + TrajectoryBase;
        mem.F32(posBase) = mem.F32(delta) * tick + mem.F32(posBase);                            // 00837a49..00837a85
        mem.F32(posBase + 4) = mem.F32(delta + 4) * tick + mem.F32(posBase + 4);
        mem.F32(posBase + 8) = mem.F32(delta + 8) * tick + mem.F32(posBase + 8);
        next[0] = mem.F32(posBase);                                                             // 00837a8a..00837a98
        next[1] = mem.F32(posBase + 4);
        next[2] = mem.F32(posBase + 8);
        if (mem.U8(ent + GE.s_apos) == 1 && T6RocketMath.ReadyForSteering(def.timeToAccelerate,
            level_time, mem.I32(ent + GE.s_pos + TrajectoryTime)))
        {
            Vector3 angles = T6GrenadeMath.VecToAngles(new Vector3(
                mem.F32(delta), mem.F32(delta + 4), mem.F32(delta + 8)));
            G_SetAngle(ent, [angles.X, angles.Y, angles.Z]);
            mem.U8(ent + GE.s_apos) = 1;
        }
        return true;
    }
}
