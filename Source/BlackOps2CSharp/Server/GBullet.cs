using System.Numerics;
using T6.Content.Gsc;
using T6.Content.Loader;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// G5b: the bullet weapon fire, from the t6mp image (the client executable is the gameplay arithmetic authority; the recovered
// server source bullet.cpp is the reading reference and differs in places: the client has no zombies-only perk spread, no
// clientSideBullets / throttle, a different temp entity). The entry is Bullet_Fire (t6mp 00653e00; Bullet_Endpos is inlined in it):
// the shots of the weapon (a shotgun's pellets), each traced from the muzzle through the world and entities with penetration
// (Bullet_FireExtended 0081c890 / Bullet_FirePenetrate 0081c1c0), the hit processed (Bullet_Process 0081bcd0: damage, trigger
// damage, explosive bullets, glass) and shown to the clients (Bullet_ImpactEffect 0081b8d0: a bullet impact temp entity).
//
// The clients are rewound to the shot's time around the traces (the lag compensation, GAntiLag.cs).
// Not ported (loud traps at the t6mp address): the actor / vehicle / mover rewinds (none exist), the riotshield hit path (ProcessShieldHit 0081bc60 and
// G_ShieldNotifyAndDamage 004ca570), dynents, bounce shots (G_WeaponBounceShot
// 00575cf0), trigger_damage entities (G_CheckHitTriggerDamage 006e5fc0), AI notification of a sentient attacker (0081b2f0).
// The trace is G_LocationalTrace (Server/GLocationalTrace.cs): the bullet / rifle surface priority maps (t6mp 00d4cff4 / 00d4d00c) are
// not applied to the surface the trace reports yet; their presence is what routes a bullet at a svFlags-2 DObj entity (a player) to
// the DObj hitbox trace (0046ff70), which traps there until the DObj bone pose is ported.
// ============================================================================

/// <summary>BulletFireParams (t6mp 0x40 bytes: weaponEntIndex +0, ignoreEntIndex +4, damageMultiplier +8, methodOfDeath +0xc, origStart
/// +0x10, start +0x1c, end +0x28, dir +0x34).</summary>
internal sealed class T6BulletFireParams
{
    public int WeaponEntIndex, IgnoreEntIndex;
    public float DamageMultiplier;
    public int MethodOfDeath;
    public Vector3 OrigStart, Start, End, Dir;

    public T6BulletFireParams Clone() => (T6BulletFireParams)MemberwiseClone();
}

/// <summary>BulletTraceResults (t6mp 0x60 bytes): a trace_t (normal +0, fraction +0x10, sflags +0x14, cflags +0x18, hitType +0x1c, hitId +0x20,
/// modelIndex +0x22, partName +0x24, boneIndex +0x26, partGroup +0x28, allsolid +0x2a, startsolid +0x2b), then hitEnt +0x40, hitPos
/// +0x44, ignoreHitEnt +0x50 and depthSurfaceType +0x54.</summary>
internal sealed class T6BulletTraceResults
{
    public T6Trace Trace = T6Trace.Clear with { Fraction = 0.0f };
    public ushort ModelIndex, PartName, PartGroup;
    public byte BoneIndex;
    public uint HitEnt;
    public Vector3 HitPos;
    public bool IgnoreHitEnt;
    public int DepthSurfaceType;

    public uint Cflags => Trace.Cflags ?? 0;

    public void Clear() { Trace = T6Trace.Clear with { Fraction = 0.0f }; ModelIndex = PartName = PartGroup = 0; BoneIndex = 0; HitEnt = 0; HitPos = default; IgnoreHitEnt = false; DepthSurfaceType = 0; }

    public T6BulletTraceResults Clone() => (T6BulletTraceResults)MemberwiseClone();
}

internal sealed partial class T6ServerGame
{
    // ---- dvars read by their retail accessors: an unregistered dvar reads 0 ----
    int DvarIntOrZero(string name) => Dvar(name) is null ? 0 : DvarInt(name);
    internal bool DvarBoolOrFalse(string name) => Dvar(name) is not null && DvarBool(name);

    // ===== t6mp 0043d490: DirToByte(dir) =====
    // The index of the vertex normal with the largest positive dot product (the first on a tie), 0 for none.
    internal static byte DirToByte(Vector3 dir)
    {
        float best = 0.0f;
        byte index = 0;
        float[] dirs = T6BulletTables.ByteDirs;
        for (int i = 0; i < 162; ++i)
        {
            float d = dirs[i * 3] * dir.X + dirs[i * 3 + 1] * dir.Y;
            d += dirs[i * 3 + 2] * dir.Z;
            if (d > best)
            {
                best = d;
                index = (byte)i;
            }
        }
        return index;
    }

    // ===== t6mp 004ac3d0: Trace_GetEntityHitId(trace) =====
    static int TraceEntityHitId(T6Trace trace) => trace.HitType switch
    {
        T6TraceHitType.DynentModel or T6TraceHitType.DynentBrush or T6TraceHitType.Glass => 0x3fe,
        T6TraceHitType.Entity => trace.HitId & 0xffff,
        _ => 0x3ff,
    };

    // ===== t6mp 005bb1f0 / 00572480: the bullet penetration depth table =====
    // info/bullet_penetration_mp ("BULLET_PEN_TABLE"): per penetrate type (small / medium / large) a float for each surface type
    // (1..31), the key "<type>_<surface>". Loaded on first use (retail loads it once, flag 0326aef0); a surface type of 0 has no depth.
    float[]? penetrationDepthTable_;

    internal float PenetrationDepth(int penetrateType, int surfaceType)
    {
        if (surfaceType == 0)
            return 0.0f;
        if (penetrationDepthTable_ is null)
        {
            var table = new float[4 * 32];
            byte[] file = Com_LoadInfoString_FastFile("info/bullet_penetration_mp", "bullet penetration table", "BULLET_PEN_TABLE", out int start);   // 005bb218 0066c990
            string[] sizes = ["small", "medium", "large"];
            for (int size = 0; size < 3; ++size)
            {
                for (int surface = 0; surface < 32; ++surface)
                {
                    string surfaceName = surface >= 1 && surface <= 31 ? T6BulletTables.SurfaceTypeNames[surface] : "default";   // 0064e8f0
                    string key = $"{sizes[size]}_{surfaceName}";
                    if (key.Length >= 0x100)
                        throw Com_Error(1, $"\u0015Bullet penetration table param name [{sizes[size]}_{surfaceName}] is to long.\n");   // 0094d69f
                    ReadOnlySpan<byte> value = LuiCodParty.Info_ValueForKey(file.AsSpan(start), Z(key));   // 005cb8e0 -> 00508710
                    if (value.Length == 0 || value[0] == 0)
                        continue;
                    table[(size + 1) * 32 + surface] = (float)GscCrt.atof(value);                       // 008cb050 type 8 (float)
                }
            }
            penetrationDepthTable_ = table;
        }
        return penetrationDepthTable_[penetrateType * 32 + surfaceType];
    }

    // ===== t6mp 0062e290: BG_GetPenetrateType(weapon) =====
    int GetPenetrateType(uint weapon)
    {
        foreach (var attachment in T6BgWeapons.Attachments(WeaponDefs, weapon))
        {
            if (attachment is null)
                break;
            if (attachment.penetrateType != 0)
                return attachment.penetrateType;
        }
        return WeaponDefs.Def(weapon).penetrateType;
    }

    // ===== t6mp 00517840: the squared distance between two points on the x87 stack (53-bit doubles) =====
    static double DistanceSquaredX87(Vector3 a, Vector3 b)
    {
        double dx = (double)b.X - (double)a.X;
        double dy = (double)b.Y - (double)a.Y;
        double dz = (double)b.Z - (double)a.Z;
        return dx * dx + dy * dy + dz * dz;
    }

    // ===== t6mp 00653e00: Bullet_Fire(ent, spread, wp, weaponEnt, gametime) (server 005682a0; t6zm 006b1ce0) =====
    internal void Bullet_Fire(uint ent, float spread, T6WeaponParms wp, uint weaponEnt, int gametime)
    {
        uint client = mem.U32(ent + GE.client);
        var actorRewind = new ActorRewindContext();
        // A client's shot: actors_rewind_context_t::rewind (t6zm 006b1d1b 005fbf70) and AdjustMovers(1, 0, gametime, true)
        // (server 005682a0; RestoreMovers(1, 0, true) before the actors' restore).
        if (client != 0)
        {
            Actor_RewindContextRewind(actorRewind, level_time, gametime);
            AdjustMovers(gametime, link: true);                                                 // 0056a600 (GMoverInfo.cs)
        }
        try
        {
            var antilagClients = new AntilagClientStore();
            G_AntiLagRewindClientPos(gametime, antilagClients);                                 // 00653e59
            // (finally: a trap that unwinds the shot must not leave the clients at their rewound poses.)
            try { Bullet_FireRewound(ent, client, spread, wp, weaponEnt, gametime); }
            finally { G_AntiLag_RestoreClientPos(antilagClients); }
        }
        finally
        {
            if (client != 0)
                RestoreMovers(link: true);                                                      // 004d2920
            // t6zm 006b202a / 006b2036 0049f7b0: the context restores (the second, its destructor, finds it inactive).
            Actor_RewindContextRestore(actorRewind);
        }
    }

    // Bullet_Fire between the rewinds and the restores (t6mp 00653e5f..00654219).
    void Bullet_FireRewound(uint ent, uint client, float spread, T6WeaponParms wp, uint weaponEnt, int gametime)
    {
        uint tagInfo = mem.U32(ent + (uint)GL.gentity_t.tagInfo);
        bool tagParent = tagInfo != 0 && mem.U32(tagInfo) != 0;                                 // 00500210
        bool actorVehicleAntilag = DvarBoolOrFalse("g_actorAndVehicleAntilag") && !tagParent;   // 00653e71
        var actorStore = new ActorAntilagStore();
        var vehicleStore = new VehicleAntilagStore();
        if (actorVehicleAntilag)
        {
            G_AntiLag_RewindActorPos(gametime, actorStore);                                     // t6zm 006b1d6d 005bd9f0
            G_AntiLag_RewindVehiclePos(gametime, vehicleStore);                                 // t6zm 006b1d78 0059f4e0
        }
        // t6zm 006b1fee 00568f20 / 006b1ff8 004f2240: both stores are restored after the shots.
        try { Bullet_FireShots(ent, client, spread, wp, weaponEnt, gametime); }
        finally
        {
            if (actorVehicleAntilag)
            {
                G_AntiLag_RestoreActorPos(actorStore);
                G_AntiLag_RestoreVehiclePos(vehicleStore);
            }
        }
    }

    void Bullet_FireShots(uint ent, uint client, float spread, T6WeaponParms wp, uint weaponEnt, int gametime)
    {
        T6WeaponDef def = wp.Def;
        int shotCount;
        float range;
        if (def.weapClass == 3 || def.weapClass == 0xd)                                         // 00653eb1: WEAPCLASS_SPREAD / PISTOL_SPREAD
        {
            shotCount = def.shotCount;                                                          // 00653ece +0x3d0
            range = T6BgWeapons.GetDamageRangeScale(WeaponDefs, wp.Weapon) * def.damageRange[5];
        }
        else
        {
            shotCount = 1;
            range = DvarFloatOrZero("bulletrange");                                         // 00653ec1
        }

        uint seed = (uint)gametime;                                                             // 00653ef2
        seed = BulletSeed(seed);                                                                // 00653ef6 00543ce0
        bool selfCollision = DvarBoolOrFalse("vehicle_selfCollision");                          // 00653f01
        DvarIntOrZero("g_debugBullets");                                                        // 00653f11: read and ignored
        if (shotCount > 0)
        {
            float tanRange = TanfTimesRange(spread, range);                                     // 00653f21..00653f45
            for (int shot = shotCount; shot > 0; --shot)
            {
                var bp = new T6BulletFireParams();
                bp.WeaponEntIndex = weaponEnt != 0 ? mem.I32(weaponEnt + GE.s_number) : 0x3fe;   // 00653f57..00653f6e
                bp.IgnoreEntIndex = bp.WeaponEntIndex;
                if (selfCollision && weaponEnt != 0 && mem.U32(weaponEnt + (uint)GL.gentity_t.vehicle) != 0)
                    bp.IgnoreEntIndex = 0x3fe;                                                  // 00653f85
                bp.DamageMultiplier = 1.0f;                                                     // 00653f90
                if (T6BgWeapons.GetFireType(WeaponDefs, wp.Weapon) == 8 && client != 0 && mem.U32(client + (uint)GL.playerState_s.chargeShotLevel) > 1)
                {
                    // 00653fb6..00653ff3: ((chargeShotLevel - 1) as unsigned) * dvar + 1.0 on the x87 stack.
                    float perBullet = DvarFloatOrZero("bg_chargeShotDamageIncreasePerBullet");
                    uint level = mem.U32(client + (uint)GL.playerState_s.chargeShotLevel) - 1;
                    bp.DamageMultiplier = (float)((double)level * (double)perBullet + 1.0);
                }
                bp.OrigStart = wp.MuzzleTrace;                                                  // 00653ff7..0065402b
                bp.Start = wp.MuzzleTrace;
                bp.MethodOfDeath = (def.bRifleBullet ? 1 : 0) + 1;                              // 00654009..00654038
                BulletEndpos(ref seed, bp, wp, tanRange, range);                                // 00654042..00654197
                int penetrate = GetPenetrateType(wp.Weapon);                                    // 006541c2 0062e290
                if (penetrate != 0 && !WeaponDefs.Def(wp.Weapon).bBulletImpactExplode)         // 006541ce 005bf870
                    Bullet_FirePenetrate(ref seed, bp, wp.Weapon, ent, gametime);              // 006541f0 0081c1c0
                else
                    Bullet_FireExtended(ref seed, bp, wp.Weapon, ent, gametime);               // 00654207 0081c890
            }
        }
    }

    // ===== t6mp 00543ce0: the seed hash of Bullet_Fire =====
    internal static uint BulletSeed(uint seed)
    {
        uint a = (seed & 0xff) << 8;
        seed ^= a;
        uint b = a << 8;
        uint c = b << 8;
        return (c ^ seed) ^ b;
    }

    // The tan of the spread angle times the range (t6mp 00653f21..00653f45: spread * (pi / 180) in SSE single, a7476a tanf, * range).
    // __libm_sse2_tanf evaluates in double and rounds to float.
    static float TanfTimesRange(float spread, float range)
    {
        float radians = spread * 0.01745329238474369f;
        float tan = (float)Math.Tan((double)radians);
        return tan * range;
    }

    // ===== t6mp 006a3490 / 004f38a0: the bullet's random number generator =====
    // 006a3490: seed = seed * 0x343fd + 0x269ec3; (float)(seed >> 17) * (1 / 32768) on the x87 stack (exact). 004f38a0: four steps.
    static float BulletRandom(ref uint seed)
    {
        seed = seed * 0x343fd + 0x269ec3;
        return (float)(seed >> 17) * 3.0517578125e-05f;
    }

    // ===== Bullet_Endpos, inlined in Bullet_Fire at t6mp 00654042..006541c2 =====
    // A random point in the spread disc (angle 360 * r1, radius r2, the draws separated by four skipped ones): the end of the trace
    // is the muzzle plus forward * range plus right * x plus up * y with x, y = cos / sin of the angle * radius * tan(spread) * range.
    void BulletEndpos(ref uint seed, T6BulletFireParams bp, T6WeaponParms wp, float tanRange, float range)
    {
        float angleDegrees = (float)((double)BulletRandom(ref seed) * 360.0);                  // 00654042 fmul 360 fstp
        seed = seed * 0x343fd + 0x269ec3;                                                       // 00654056 004f38a0 (four steps)
        seed = seed * 0x343fd + 0x269ec3;
        seed = seed * 0x343fd + 0x269ec3;
        seed = seed * 0x343fd + 0x269ec3;
        float radius = BulletRandom(ref seed);                                                  // 00654060 006a3490
        float radians = (float)((double)angleDegrees * (double)0.01745329238474369f);           // 00654069..00654076
        T6View.SinCos(radians, out float sin, out float cos);                                   // 00654080 fsincos
        float sinRadius = (float)((double)sin * (double)radius);                                // 00654090 fmul fstp
        float x = cos * radius * tanRange;                                                      // 0065409a..006540aa
        float y = sinRadius * tanRange;                                                         // 006540f4
        Vector3 muzzle = wp.MuzzleTrace;
        float ex = wp.Forward.X * range + muzzle.X;
        float ey = wp.Forward.Y * range + muzzle.Y;
        float ez = wp.Forward.Z * range + muzzle.Z;
        float rx = x * wp.Right.X + ex, ry = x * wp.Right.Y + ey, rz = wp.Right.Z * x + ez;
        float ux = wp.Up.X * y + rx, uy = y * wp.Up.Y + ry, uz = wp.Up.Z * y + rz;
        bp.End = new Vector3(ux, uy, uz);
        float dx = ux - muzzle.X, dy = uy - muzzle.Y, dz = uz - muzzle.Z;
        float length = MathF.Sqrt(dy * dy + dx * dx + dz * dz);
        if (-length >= 0.0f)
            length = 1.0f;                                                                      // 00654180 (comiss: NaN keeps the length)
        float inverse = 1.0f / length;
        bp.Dir = new Vector3(dx * inverse, dy * inverse, dz * inverse);
    }

    // ===== t6mp 0081b5f0: Bullet_Trace(bp, weapVariantDef, attacker, br, lastSurfaceType) =====
    // The trace of one bullet segment (the locational trace through the world and entities with the surface priority map of its
    // weapon), the entity hit, the hit position and the surface type the penetration depth reads. False when nothing was hit.
    internal bool Bullet_Trace(T6BulletFireParams bp, T6WeaponVariantDef variant, uint attacker, T6BulletTraceResults br, int lastSurfaceType)
    {
        br.Clear();                                                                             // 0081b5ff memset 0x60
        T6Trace trace = G_LocationalTrace(bp.Start, bp.End, bp.IgnoreEntIndex, 0x280e833, priorityMap: true, riflePriority: variant.WeapDef!.bRifleBullet);      // 0081b62d 0058fc10 (the weapon's surface priority map)
        BulletTraceDiagnostic?.Invoke(mem.I32(attacker + GE.s_number), bp.Start, bp.End, trace);
        br.Trace = trace;
        br.ModelIndex = trace.ModelIndex;
        br.PartName = trace.PartName;
        br.PartGroup = trace.PartGroup;
        br.BoneIndex = trace.BoneIndex;
        if (trace.HitType == T6TraceHitType.None && (trace.Sflags & 4) == 0)
            return false;                                                                       // 0081b635..0081b646
        int hitId = TraceEntityHitId(trace);                                                    // 0081b649 004ac3d0
        br.HitEnt = hitId != 0x3fe ? T6GameMemory.Ent(hitId) : 0;                               // 0081b659..0081b66f
        if ((trace.Sflags & 4) != 0)
            br.HitEnt = T6GameMemory.Ent(hitId);                                                // 0081b672..0081b684
        float f = trace.Fraction;
        br.HitPos = new Vector3((bp.End.X - bp.Start.X) * f + bp.Start.X, (bp.End.Y - bp.Start.Y) * f + bp.Start.Y,
            (bp.End.Z - bp.Start.Z) * f + bp.Start.Z);                                          // 0081b687..0081b6ce
        if (br.HitEnt != 0)
        {
            uint sflags = br.Trace.Sflags;
            if (br.PartGroup == 0x14)
                sflags = 0x1f00000;                                                             // 0081b6e1
            else
            {
                int eType = mem.U16(br.HitEnt + (uint)GL.entityState_s.eType);
                if ((eType == 1 || eType == 2 || eType == 0x10 || eType == 0x12) && sflags == 0)
                    sflags = 0x700000;                                                          // 0081b70f
            }
            br.Trace = br.Trace with { Sflags = sflags };
            uint attackerClient = mem.U32(attacker + GE.client);
            br.IgnoreHitEnt = attackerClient != 0 && (mem.U32(attackerClient + (uint)GL.playerState_s.linkFlags) & 4) == 0 &&
                mem.I32(attackerClient + 0x14c) == 0x3ff && br.HitEnt == attacker;   // 0081b716..0081b742
        }
        uint flags = br.Trace.Sflags;
        int surface = (int)(flags >> 0x14) & 0x3f;
        br.DepthSurfaceType = surface;                                                          // 0081b745..0081b750
        if ((flags & 0x100) != 0)
        {
            br.DepthSurfaceType = 0;
            return true;
        }
        if (surface == 0 && lastSurfaceType != 0)
            br.DepthSurfaceType = lastSurfaceType;
        return true;
    }

    // ===== t6mp 005b0f60: BG_AdvanceTrace(bp, br, dist) (server 00862b40) =====
    // The next segment starts at the hit; through a dynent / glass (0x3fe) with a distance it starts that far past the surface along
    // the bullet's direction (false when the bullet runs almost parallel to the surface).
    bool BG_AdvanceTrace(T6BulletFireParams bp, T6BulletTraceResults br, float dist)
    {
        int hitId = TraceEntityHitId(br.Trace);
        bp.IgnoreEntIndex = hitId;
        if (hitId == 0x3fe && dist > 0.0f)
        {
            Vector3 n = br.Trace.Normal;
            float dot = n.Y * bp.Dir.Y + bp.Dir.X * n.X;
            dot += n.Z * bp.Dir.Z;
            float negDot = -dot;
            if (0.125f > negDot)
            {
                float scale = dist * 8.0f;
                bp.Start = new Vector3(bp.Dir.X * scale + br.HitPos.X, bp.Dir.Y * scale + br.HitPos.Y, bp.Dir.Z * scale + br.HitPos.Z);
                return false;
            }
            float t = dist / negDot;
            bp.Start = new Vector3(bp.Dir.X * t + br.HitPos.X, bp.Dir.Y * t + br.HitPos.Y, bp.Dir.Z * t + br.HitPos.Z);
            return true;
        }
        bp.Start = br.HitPos;
        return true;
    }

    // ===== t6mp 0081b8d0: Bullet_ImpactEffect(bp, br, normal, weapon, impactEffectFlags, out tempEnt) (server 005668e0) =====
    // The impact shown to the clients: a bullet impact temp entity (event 0x3e) at the hit position relative to the hit entity, with
    // the weapon, the surface type, the bone and the shooter's start. Nothing for a hit the shooter ignores, a hit past the segment
    // (a trace that reached its end), a sentient (the blood is the damage's) or a penetration exit (flag 4) / client side bullets.
    void Bullet_ImpactEffect(T6BulletFireParams bp, T6BulletTraceResults br, Vector3 normal, uint weapon, int impactEffectFlags, out uint tempEnt)
    {
        if (br.IgnoreHitEnt)
        {
            tempEnt = 0;
            return;
        }
        uint sflags = br.Trace.Sflags;
        bool effect = (sflags & 4) == 0 && 1.0f > br.Trace.Fraction;
        uint hitEnt = br.HitEnt;
        if (hitEnt != 0)
            effect &= mem.U32(hitEnt + (uint)GL.gentity_t.sentient) == 0;
        if (!effect)
        {
            if (br.PartGroup == 0x14)
            {
                int victim = mem.I32(hitEnt + GE.s_number);
                BroadcastShieldHitEvent(br.HitPos, normal, sflags, weapon, bp.WeaponEntIndex, victim);
                BroadcastShieldHitEventToVictim(br.HitPos, bp.Start, weapon, bp.WeaponEntIndex, victim);
            }
            tempEnt = 0;
            return;
        }
        if (DvarBoolOrFalse("sv_clientSideBullets") || (impactEffectFlags & 4) != 0)
        {
            tempEnt = 0;
            return;
        }
        if (hitEnt != 0 && mem.U16(hitEnt + (uint)GL.entityState_s.eType) == 0x14)
        {
            // Retail 005668e0 / 0081ba0f: ET_ZBARRIER (0x14) fills a stack-local scratch entity instead of spawning a temp entity.
            tempEnt = 0;
            return;
        }
        Vector3 hitOrigin = hitEnt != 0
            ? new(mem.F32(hitEnt + GE.r_currentOrigin), mem.F32(hitEnt + GE.r_currentOrigin + 4), mem.F32(hitEnt + GE.r_currentOrigin + 8))
            : Vector3.Zero;                                                                     // 0081b9c8: hit without entity (dynent / glass)
        float[] origin = [br.HitPos.X - hitOrigin.X, br.HitPos.Y - hitOrigin.Y, br.HitPos.Z - hitOrigin.Z];
        uint temp = G_TempEntity(origin, 0x3e);                                                 // 0081ba1c 006e8150
        mem.U32(temp + (uint)GL.entityState_s.weapon) = weapon;                                 // 0081ba35
        mem.U8(temp + 0xf6) = (byte)impactEffectFlags;                                          // 0081ba40
        mem.I32(temp + (uint)GL.entityState_s.eventParm) = DirToByte(normal);                   // 0081ba3b 0043d490
        mem.U8(temp + (uint)GL.entityState_s.surfType) = (byte)((int)(sflags >> 0x14) & 0x3f);  // 0081ba4f
        mem.U16(temp + (uint)GL.entityState_s.index) = br.BoneIndex;                            // 0081ba5e
        mem.F32(temp + 0x54) = bp.Start.X;                                                      // 0081ba6c lerp.u (loopFx cullDist / period / team)
        mem.F32(temp + 0x58) = bp.Start.Y;
        mem.F32(temp + 0x5c) = bp.Start.Z;
        mem.U16(temp + (uint)GL.entityState_s.otherEntityNum) = (ushort)bp.WeaponEntIndex;      // 0081ba7e
        mem.U16(temp + (uint)GL.entityState_s.groundEntityNum) = hitEnt != 0 ? (ushort)mem.I32(hitEnt + GE.s_number) : (ushort)0x3ff;   // 0081ba89
        tempEnt = temp;
    }

    // ===== t6mp 0081bcd0: Bullet_Process(seed, bp, weapon, attacker, dflags, gameTime, out impactFlags, processFx) (server 005671f0) =====
    // One hit of a bullet: the damage of the weapon at the hit distance times the bullet's remaining power; trigger_damage entities;
    // the impact effect; the damage to the entity hit (a hit on a riotshield goes to its own handling); an explosive bullet's radius
    // damage; glass. True when the bullet goes on (it did not hit a shield).
    bool Bullet_Process(ref uint seed, T6BulletFireParams bp, T6BulletTraceResults br, uint weapon, uint attacker, int dflags, int gameTime,
        out int impactFlags, bool processFx)
    {
        T6WeaponDef weapDef = WeaponDefs.Def(weapon);
        impactFlags = 0;
        bool result = true;
        if (mem.U32(attacker + (uint)GL.gentity_t.sentient) != 0)
            Bullet_NofifyActor(bp, attacker, bp.Start, br.HitPos, weapon);
        int damage = T6BgWeapons.GetWeaponDamageForRange(WeaponDefs, weapon, bp.OrigStart, br.HitPos);   // 00bcd34 006d85b0
        damage = T6PmoveMath.Cvttss2si((float)damage * bp.DamageMultiplier);                    // 0081bd40..0081bd49
        G_CheckHitTriggerDamage(attacker, bp.Start, br.HitPos, damage, bp.MethodOfDeath);       // 0081bd58 006e5fc0
        uint tempEnt = 0;
        if (processFx)
            Bullet_ImpactEffect(bp, br, br.Trace.Normal, weapon, 0, out tempEnt);               // 0081bd7f 0081b8d0
        if (br.Trace.HitType == T6TraceHitType.DynentModel || br.Trace.HitType == T6TraceHitType.DynentBrush)
            DynEntSv_Damage(br.Trace.HitType, (ushort)br.Trace.HitId, damage);                  // 0081bd8d / server 005671f0 (0064e5f0)
        uint hitEnt = br.HitEnt;
        if (hitEnt != 0 && !br.IgnoreHitEnt)
        {
            bool shield = br.PartGroup == 0x14 || IsShieldEntity(hitEnt);                        // 0081bdd1 00683790
            if (shield)
            {
                result = Bullet_ProcessShieldHit(ref seed, bp, br, weapon, attacker, gameTime);
                if (mem.U32(hitEnt + GE.client) != 0)
                    G_ShieldNotifyAndDamage(hitEnt, attacker, attacker, [bp.Dir.X,bp.Dir.Y,bp.Dir.Z], [br.HitPos.X,br.HitPos.Y,br.HitPos.Z],
                        damage, dflags, bp.MethodOfDeath, 0, level_time - gameTime);
                else if (IsShieldEntity(hitEnt))
                    G_Damage(hitEnt, attacker, attacker, [bp.Dir.X,bp.Dir.Y,bp.Dir.Z], [br.HitPos.X,br.HitPos.Y,br.HitPos.Z],
                        damage, dflags, bp.MethodOfDeath, weapon, 0, br.ModelIndex, br.PartName, level_time - gameTime, 0);
            }
            else if (mem.U8(hitEnt + GE.takedamage) != 0)
            {
                if (weapDef.armorPiercing)
                    dflags |= 2;                                                                // 0081be08
                int hitLoc = br.PartGroup;
                if (hitLoc == 1 || hitLoc == 2)
                    impactFlags |= 1;                                                           // 0081be21
                // 0081be28..0081bf02: g_debugLocDamage / g_debugLocHit debug output: no effect on the game.
                uint inflictor = attacker;
                uint attackerClient = mem.U32(attacker + GE.client);
                if ((mem.U32(attacker + GE.s_eFlags) & 0x4300) != 0 && attackerClient != 0)
                {
                    short viewlocked = mem.I16(attackerClient + GL.playerState_s.viewlocked_entNum);
                    if (viewlocked != 0x3ff)
                        inflictor = T6GameMemory.Ent(viewlocked);                                // 0081bf0e..0081bf42
                }
                G_Damage(hitEnt, inflictor, attacker, [bp.Dir.X, bp.Dir.Y, bp.Dir.Z], [br.HitPos.X, br.HitPos.Y, br.HitPos.Z], damage, dflags,
                    bp.MethodOfDeath, weapon, hitLoc, br.ModelIndex, br.PartName, level_time - gameTime, br.BoneIndex);   // 0081bf7f 004bb630
            }
        }
        if (weapDef.bBulletImpactExplode && weapDef.iExplosionInnerDamage != 0)
        {
            // 0081c091..0081c122: a cone >= 180 degrees is omnidirectional;
            // otherwise the client's cosf consumes the float radians product.
            float cone = BulletExplosionConeCos(weapDef.damageConeAngle);
            uint inflictor = T6GameMemory.Ent(bp.WeaponEntIndex);
            G_RadiusDamage([br.HitPos.X, br.HitPos.Y, br.HitPos.Z], inflictor, attacker,
                weapDef.iExplosionInnerDamage, weapDef.iExplosionOuterDamage, weapDef.iExplosionRadius,
                cone, [bp.Dir.X, bp.Dir.Y, bp.Dir.Z], 0, 6, weapon);
        }
        if (br.Trace.HitType == T6TraceHitType.Glass)                                           // 0081c12a
            GlassSv_Damage((ushort)br.Trace.HitId, damage, bp.MethodOfDeath, br.HitPos, bp.Dir);  // 0081c146 00453980 (t6zm 0081aa06 00414560)
        if (tempEnt != 0)
            mem.U8(tempEnt + 0xf6) |= (byte)impactFlags;                                        // 0081c14e
        return result;
    }

    // t6mp 0081c091..0081c0ca. NaN follows the unordered comiss branch
    // through cosf, while positive infinity takes the omnidirectional branch.
    internal static float BulletExplosionConeCos(float degrees) => degrees - 180.0f >= 0.0f
        ? -1.0f : (float)Math.Cos((double)(degrees * 0.01745329238474369f));

    // ===== server 005671f0 (t6mp 0064e5f0): inline server dynent damage in Bullet_Process =====
    // Subtracts bullet damage from cm.dynEntServerList[basis][id].health unless def.flags & 4 is set,
    // and clears active flag bit 0 when the dynent is non-destructible (type != DYNENT_TYPE_DESTRUCT) or health < 1.
    void DynEntSv_Damage(int hitType, ushort dynEntId, int damage)
    {
        if (dynEntId == 0xffff || (TestClipMapHeader is null && Database.LevelZone is null))
            return;
        int basis = hitType == T6TraceHitType.DynentBrush ? 1 : 0;
        uint cm = LevelClipMapHeader();
        XMemory m = Database.Memory;
        ushort count = m.U16(cm + (uint)L.clipMap_t.dynEntCount + (uint)basis * 2);
        uint defList = m.U32(cm + (uint)L.clipMap_t.dynEntDefList + (uint)basis * 4);
        uint serverList = m.U32(cm + (uint)L.clipMap_t.dynEntServerList + (uint)basis * 4);
        if (defList == 0 || serverList == 0 || dynEntId >= count)
            return;
        uint def = defList + (uint)dynEntId * L.DynEntityDef.Size;
        uint srv = serverList + (uint)dynEntId * L.DynEntityServer.Size;
        if ((m.U32(def + L.DynEntityDef.flags) & 4) != 0)
            return;
        int health = m.I32(srv + L.DynEntityServer.health) - damage;
        m.W32(srv + L.DynEntityServer.health, unchecked((uint)health));
        if (m.I32(def + L.DynEntityDef.type) != 2 || health < 1)                                // DYNENT_TYPE_DESTRUCT = 2
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(
                m.Span(srv + L.DynEntityServer.flags, 2), (ushort)(m.U16(srv + L.DynEntityServer.flags) & 0xfffe));
    }

    // ===== t6mp 00683790: a riotshield entity (a script mover of eType 6 whose model flag byte +0x70 has bit 0) =====
    bool IsShieldEntity(uint ent) => mem.U16(ent + (uint)GL.entityState_s.eType) == 6 && (mem.U8(ent + 0x70) & 1) != 0;

    // ===== t6mp 006e5fc0: G_CheckHitTriggerDamage(activator, start, end, damage, mod) (server 005ff2c0) =====
    // The trigger_damage entities the bullet's segment crosses are notified and activated (GTriggerDamage.cs).
    void G_CheckHitTriggerDamage(uint activator, Vector3 start, Vector3 end, int damage, int mod) =>
        TriggerDamageSegment(activator, start, end, damage, mod, requiredFlags: 0);

    // ===== t6mp 0081c890: Bullet_FireExtended(seed, bp, weapon, attacker, gameTime) (server 00567890) =====
    // A bullet that does not penetrate: it ends at the first hit, or passes through (up to 12 segments) a hit on an entity that takes
    // damage and is ignored, a hit with the cflags bit 0x10 (it advances 0.135 units) or an enemy rifle bullet target.
    void Bullet_FireExtended(ref uint seed, T6BulletFireParams bp, uint weapon, uint attacker, int gameTime)
    {
        T6WeaponVariantDef variant = WeaponDefs.Variant(weapon);
        T6WeaponDef weapDef = variant.WeapDef!;
        var br = new T6BulletTraceResults();
        for (int extIndex = 0; extIndex < 12; ++extIndex)
        {
            if (!Bullet_Trace(bp, variant, attacker, br, 0))
            {
                Bullet_ImpactEffect(bp, br, br.Trace.Normal, weapon, 0, out _);                 // 0081c9fb 0081b8d0
                if (mem.U32(attacker + (uint)GL.gentity_t.sentient) != 0)
                    Bullet_NofifyActor(bp, attacker, bp.Start, br.HitPos, weapon);
                return;
            }
            if (!Bullet_Process(ref seed, bp, br, weapon, attacker, 0, gameTime, out _, true))
                return;                                                                         // 0081c8fc
            if ((br.Cflags & 0x10) != 0)
            {
                if (!BG_AdvanceTrace(bp, br, 0.13500000536441803f))
                    return;                                                                     // 0081c913..0081c92f
                continue;
            }
            uint hitEnt = br.HitEnt;
            if (hitEnt != 0 && mem.U8(hitEnt + GE.takedamage) != 0)
            {
                if (br.IgnoreHitEnt)
                {
                    BG_AdvanceTrace(bp, br, 0.0f);                                              // 0081c953..0081c9d5
                    continue;
                }
                // 0081c96a..0081c9d5: friendly-fire permission or an enemy sentient permits rifle passage at half power.
                if (weapDef.bRifleBullet && mem.U32(hitEnt + (uint)GL.gentity_t.sentient) != 0 &&
                    (DvarIntOrZero("bg_friendlyFire") != 0 || !OnSameTeam(hitEnt, attacker)))
                {
                    bp.DamageMultiplier *= .5f;
                    BG_AdvanceTrace(bp, br, 0f);
                    continue;
                }
            }
            if (DvarBoolOrFalse("tu13_bg_enableBulletWeaponBounce") && weapDef.bForceBounce)    // 0081ca41 006d0f20
            {
                G_WeaponBounceShot(weapon, bp, br, attacker, ref seed, gameTime);
                return;
            }
            return;
        }
    }

    // ===== bullet.cpp 00567670 (t6mp 00575cf0): G_WeaponBounceShot(weapon, bp, br, attacker, seed, gameTime) =====
    // Reflects the bullet off the hit surface normal and traces the remaining range from the hit point.
    internal bool G_WeaponBounceShot(uint weapon, T6BulletFireParams bp, T6BulletTraceResults br, uint attacker, ref uint seed, int gameTime)
    {
        T6WeaponVariantDef variant = WeaponDefs.Variant(weapon);
        T6WeaponDef weapDef = variant.WeapDef!;
        float dot = bp.Dir.X * br.Trace.Normal.X + br.Trace.Normal.Y * bp.Dir.Y + br.Trace.Normal.Z * bp.Dir.Z;
        if (dot > 1.0f)
            return false;

        float reflectScale = dot * -2.0f;
        var bounce = new T6BulletFireParams
        {
            WeaponEntIndex = bp.WeaponEntIndex,
            IgnoreEntIndex = bp.IgnoreEntIndex,
            DamageMultiplier = bp.DamageMultiplier,
            MethodOfDeath = bp.MethodOfDeath,
            OrigStart = bp.OrigStart,
            Start = br.HitPos,
            Dir = new Vector3(
                br.Trace.Normal.X * reflectScale + bp.Dir.X,
                br.Trace.Normal.Y * reflectScale + bp.Dir.Y,
                br.Trace.Normal.Z * reflectScale + bp.Dir.Z),
        };

        float totalRange = weapDef.weapClass == 3 || weapDef.weapClass == 0xd
            ? T6BgWeapons.GetDamageRangeScale(WeaponDefs, weapon) * weapDef.damageRange[5]
            : DvarFloatOrZero("bulletrange");
        float traveled = Vector3.Distance(bp.Start, br.HitPos);
        float remaining = totalRange - traveled;
        bounce.End = new Vector3(
            bounce.Dir.X * remaining + bounce.Start.X,
            bounce.Dir.Y * remaining + bounce.Start.Y,
            remaining * bounce.Dir.Z + bounce.Start.Z);

        if (!Bullet_Trace(bounce, variant, attacker, br, 0))
        {
            Bullet_ImpactEffect(bounce, br, br.Trace.Normal, weapon, 0, out _);
            if (mem.U32(attacker + (uint)GL.gentity_t.sentient) != 0)
                Bullet_NofifyActor(bounce, attacker, bounce.Start, br.HitPos, weapon);
            return true;
        }
        return Bullet_Process(ref seed, bounce, br, weapon, attacker, 0, gameTime, out _, true);
    }

    // ===== t6mp 0081c1c0: Bullet_FirePenetrate(seed, bp, weapon, attacker, gameTime) (server 00567a90) =====
    // A penetrating bullet: the first hit is processed like an extended bullet's; then, up to the penetration count, the bullet
    // is advanced past the surface it hit and traced on; a reverse trace from the far side measures the thickness it crossed, which the
    // surface's penetration depth for the weapon's penetrate type (and the perk / charge shot multipliers) turns into a loss of damage.
    void Bullet_FirePenetrate(ref uint seed, T6BulletFireParams bp, uint weapon, uint attacker, int gameTime)
    {
        T6WeaponVariantDef variant = WeaponDefs.Variant(weapon);
        var br = new T6BulletTraceResults();
        T6BulletTraceResults revBr;
        if (!Bullet_Trace(bp, variant, attacker, br, 0))
        {
            Bullet_ImpactEffect(bp, br, br.Trace.Normal, weapon, 0, out _);                     // 0081c224
            if (mem.U32(attacker + (uint)GL.gentity_t.sentient) != 0)
                Bullet_NofifyActor(bp, attacker, bp.Start, br.HitPos, weapon);
            return;
        }
        bool stillActive = Bullet_Process(ref seed, bp, br, weapon, attacker, 0, gameTime, out int impactFlags, true);   // 0081c282
        if (!stillActive || variant.WeapDef!.bBulletImpactExplode)
            return;                                                                             // 0081c28a..0081c2a1

        int maxPenetrations = T6BgWeapons.GetFireType(WeaponDefs, weapon) == 8 ? 5 : DvarIntOrZero("penetrationCount");   // 0081c2ab..0081c2d0
        uint attackerClient = mem.U32(attacker + GE.client);
        float penetrationMultiplier = 0.0f;
        if (attackerClient != 0)
        {
            T6PlayerState attackerPs = LoadPlayerState(attacker);
            if (PlayerHasPerk(attackerPs, 6))
                penetrationMultiplier = DvarFloatOrZero("perk_bulletPenetrationMultiplier");    // 0081c2ea..0081c305
        }
        if (T6BgWeapons.GetFireType(WeaponDefs, weapon) == 8 && attackerClient != 0 &&
            mem.U32(attackerClient + (uint)GL.playerState_s.chargeShotLevel) > 1)
        {
            float chargeMultiplier = DvarFloatOrZero("bg_chargeShotPenetrationMultiplier");     // 0081c330
            uint chargeLevel = mem.U32(attackerClient + (uint)GL.playerState_s.chargeShotLevel);
            penetrationMultiplier = (float)((double)chargeLevel * (double)chargeMultiplier + (double)penetrationMultiplier);   // 0081c347..0081c360
        }
        float minFxDist = DvarFloatOrZero("bullet_penetrationMinFxDist");                       // 0081c364
        double minFxDistSquared = (double)minFxDist * (double)minFxDist;
        int penetrateType = GetPenetrateType(weapon);                                           // 0081c377
        for (int penetrateIndex = 0; penetrateIndex < maxPenetrations; ++penetrateIndex)
        {
            float maxDepth = PenetrationDepth(penetrateType, br.DepthSurfaceType);              // 0081c3b0 00572480
            if ((br.Trace.Sflags & 4) != 0)
                maxDepth = 100.0f;                                                              // 0081c3c6
            if (penetrationMultiplier > 0.0f)
                maxDepth *= penetrationMultiplier;                                              // 0081c3ea
            if (0.0f >= maxDepth)
                return;                                                                         // 0081c3f4
            Vector3 lastHitPos = br.HitPos;                                                     // 0081c3fd..0081c425
            if (!BG_AdvanceTrace(bp, br, 0.13500000536441803f))
                return;                                                                         // 0081c441
            bool traceHit = Bullet_Trace(bp, variant, attacker, br, br.DepthSurfaceType);       // 0081c466

            var revBp = bp.Clone();                                                             // 0081c477 memcpy 0x40
            revBp.Dir = new Vector3(-bp.Dir.X, -bp.Dir.Y, -bp.Dir.Z);                           // 0081c493..0081c4d6
            revBp.Start = bp.End;
            revBp.End = new Vector3(revBp.Dir.X * 0.009999999776482582f + lastHitPos.X, revBp.Dir.Y * 0.009999999776482582f + lastHitPos.Y,
                revBp.Dir.Z * 0.009999999776482582f + lastHitPos.Z);                            // 0081c4e8..0081c529
            revBr = br.Clone();                                                                 // 0081c532 memcpy 0x60
            revBr.Trace = revBr.Trace with { Normal = new Vector3(-revBr.Trace.Normal.X, -revBr.Trace.Normal.Y, -revBr.Trace.Normal.Z) };   // 0081c548..0081c57d
            if (traceHit)
                BG_AdvanceTrace(revBp, revBr, 0.009999999776482582f);                           // 0081c5a3
            bool revTraceHit = Bullet_Trace(revBp, variant, attacker, revBr, revBr.DepthSurfaceType);   // 0081c5c7
            bool allSolid = (revTraceHit && revBr.Trace.AllSolid) || (br.Trace.StartSolid && revBr.Trace.StartSolid);   // 0081c5cf..0081c5f8
            if ((revBr.Trace.Sflags & 4) != 0)
                revBr.HitEnt = T6GameMemory.Ent(revBr.Trace.HitId & 0xffff);                    // 0081c5fd..0081c61b

            bool processFx;
            if (revTraceHit || allSolid)
            {
                float depth;
                if (allSolid)
                    depth = SqrtLengthSquared(revBp.End - revBp.Start);                          // 0081c68c
                else
                    depth = SqrtLengthSquared(lastHitPos - revBr.HitPos);                        // 0081c6b5
                if (1.0f > depth)
                    depth = 1.0f;                                                               // 0081c702
                if (revTraceHit)
                {
                    float reverseDepth = PenetrationDepth(penetrateType, revBr.DepthSurfaceType);   // 0081c72b
                    if (penetrationMultiplier > 0.0f)
                        reverseDepth *= penetrationMultiplier;                                  // 0081c74b
                    if (!(reverseDepth - maxDepth >= 0.0f))
                        maxDepth = reverseDepth;                                                // 0081c75c
                    if ((revBr.Trace.Sflags & 4) != 0)
                        maxDepth = 100.0f;                                                      // 0081c772
                    else if (0.0f >= maxDepth)
                        return;                                                                 // 0081c86b
                }
                bp.DamageMultiplier -= depth / maxDepth;                                        // 0081c77a..0081c790
                if (0.0f >= bp.DamageMultiplier)
                    return;
                if (allSolid)
                {
                    if (!traceHit || !stillActive)
                        return;                                                                 // 0081c843..0081c84f
                    continue;
                }
                processFx = DistanceSquaredX87(revBr.HitPos, br.HitPos) > minFxDistSquared;     // 0081c7bb..0081c7ca
                if (processFx && (!traceHit || (br.Trace.Sflags & 4) == 0))
                    Bullet_ImpactEffect(revBp, revBr, bp.Dir, weapon, impactFlags | 4, out _);  // 0081c804
                if (!traceHit)
                    return;                                                                     // 0081c80c
            }
            else
            {
                if (!traceHit)
                    return;                                                                     // 0081c62c
                processFx = DistanceSquaredX87(lastHitPos, br.HitPos) > minFxDistSquared;       // 0081c643..0081c65e
            }
            stillActive = Bullet_Process(ref seed, bp, br, weapon, attacker, 8, gameTime, out impactFlags, processFx);   // 0081c837
            if (!stillActive)
                return;
        }
    }

    // ===== t6mp 00603d00: BG_HasPerk(ps, perk) =====
    // The playerState's perk bit, else the viewmodel weapon's.
    bool PlayerHasPerk(T6PlayerState ps, uint perk)
    {
        uint bits = (perk >> 5) switch { 0 => ps.Perks0, 1 => ps.Perks1, 2 => ps.Perks2, _ => ps.Perks3 };
        if ((bits & (1u << (int)(perk & 0x1f))) != 0)
            return true;
        return T6BgWeaponsSpread.WeaponHasPerk(WeaponDefs, T6BgWeaponsPs.GetViewmodelWeapon(WeaponDefs, ps), perk);
    }

    static float SqrtLengthSquared(Vector3 v)
    {
        float yy = v.Y * v.Y;
        yy += v.X * v.X;
        yy += v.Z * v.Z;
        return MathF.Sqrt(yy);
    }
}
