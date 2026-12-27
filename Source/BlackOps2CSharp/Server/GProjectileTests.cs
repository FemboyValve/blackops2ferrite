using System.Numerics;

namespace T6.Game;

// ============================================================================
// The grenade projectile family (Server/GProjectile.cs, GMissile*.cs, GServerDObj.cs): `BlackOps2CSharpTests hud <install> mp_raid projectile`.
//   * the arithmetic (T6GrenadeMath) on values worked out from the t6mp routines: the throw-delay clamp, the normalise-or-one rule, the
//     fuse clamps of InitGrenadeTimer, the toss velocity's whole-unit truncation;
//   * the server DObj: the box of a model is the default (-4 -4 0)..(4 4 10) widened by the model's own header (never a guess), and
//     the entity's contents gain the model's;
//   * a frag grenade thrown from above the floor of mp_raid: the entity spawns as a missile (eType 4, grenade handler 10, gravity
//     trajectory 6, the weapon, the thrower as owner), takes its model's bounds, and running it frame by frame bounces it off the floor
//     (the bounce event 0x47) or traps loudly at a named t6mp address; it never ends silently in a wrong state.
// ============================================================================

internal static class GProjectileTests
{
    [HudSuite("rocket-guidance-gates")]
    static void RocketGuidanceGates(T6HudRig rig)
    {
        // Paired client 00837090 / 00832ee0: eligibility is distinct from
        // steering itself. A missing lock is an authored no-steer branch.
        foreach (int kind in Enumerable.Range(0, 9))
        {
            rig.CheckEqual(T6RocketMath.ShouldSteer(kind, false, 0, 2000, 1000),
                kind is 5 or 6 or 8, $"guidance {kind}: actual targetless eligibility");
            rig.CheckEqual(T6RocketMath.ShouldSteer(kind, true, 0, 2000, 1000),
                kind != 0, $"guidance {kind}: target-bearing eligibility");
            rig.Check(!T6RocketMath.ShouldSteer(kind, true, 2, 2000, 1000),
                $"guidance {kind}: acceleration phase defers steering");
        }
        rig.Check(!T6RocketMath.ReadyForSteering(1, 1999, 1000), "one millisecond before authored steering time");
        rig.Check(T6RocketMath.ReadyForSteering(1, 2000, 1000), "exact authored steering time is admitted");
        rig.Check(T6RocketMath.ReadyForSteering(1, 2001, 1000), "after authored steering time is admitted");
        rig.Check(!T6RocketMath.ReadyForSteering(float.NaN, 2000, 1000), "unordered retail readiness comparison refuses steering");
        rig.Check(!T6RocketMath.ShouldSteer(2, true, float.NaN, 2000, 1000),
            "actual client COMISS/JB eligibility also returns on unordered acceleration time");
        rig.Check(!T6RocketMath.ReadyForSteering(1, 1000, 2000), "future trajectory time retains acceleration delay");

        // These bits and final RNG states were recorded from the complete
        // t6mp 00832870 random/timer/angle body (both first and later intervals).
        foreach (var item in new[]
        {
            (Started: false, Seed: 1u, Bits: new uint[] { 3240087040, 1085560064, 3238072960 }, Final: 415139642u),
            (Started: false, Seed: 0x12345678u, Bits: new uint[] { 1082246144, 3224881664, 1086201344 }, Final: 3423460525u),
            (Started: true, Seed: 1u, Bits: new uint[] { 3150446592, 3237620352, 1064791040 }, Final: 415139642u),
            (Started: true, Seed: 0x12345678u, Bits: new uint[] { 3235963392, 3227785984, 1090457344 }, Final: 3423460525u),
        })
        {
            uint seed = item.Seed;
            Vector3 value = T6RocketMath.DestabilizationCurvature(item.Started, new(4, -3, 2), 10, ref seed);
            rig.CheckEqual((uint)BitConverter.SingleToInt32Bits(value.X), item.Bits[0], "retail wobble x curvature bits");
            rig.CheckEqual((uint)BitConverter.SingleToInt32Bits(value.Y), item.Bits[1], "retail wobble y curvature bits");
            rig.CheckEqual((uint)BitConverter.SingleToInt32Bits(value.Z), item.Bits[2], "retail wobble z curvature bits");
            rig.CheckEqual(seed, item.Final, "retail wobble consumes exactly three shared RNG samples");
        }

        var g = rig.Game;
        typeof(T6ServerGame).GetMethod("G_SetupWeaponDef", System.Reflection.BindingFlags.NonPublic |
            System.Reflection.BindingFlags.Instance)!.Invoke(g, null);
        rig.RegisterServerDvars();
        g.RegisterMissileDvars();
        using var isolation = rig.Isolate();
        g.Missile_InitAttractors(); // This headless rig supplies G_InitGame stages explicitly.
        rig.ConnectPlayer(0, 1);
        rig.ConnectPlayer(1, 2);
        uint weapon = g.G_GetWeaponForFullName("smaw_mp");
        var def = g.WeaponDefs.Def(weapon);
        Console.WriteLine($"[rocket-guidance-gates] actual smaw_mp: guidance={def.guidedMissileType}, acceleration={def.timeToAccelerate}");
        rig.CheckEqual(def.guidedMissileType, T6GuidedMissile.MISSILE_GUIDANCE_SIDEWINDER,
            "authored SMAW supplies its genuine sidewinder guidance type");
        uint shooter = T6GameMemory.Ent(0);
        g.mem.U32(shooter + GL.entityState_s.weapon) = weapon;
        Vector3 start = new(1644.5f, 1414.72f, 1800);
        uint rocket = g.G_FireRocket(shooter, weapon, start, Vector3.UnitX, Vector3.Zero, 0, Vector3.Zero);
        rig.CheckEqual(g.mem.U16(rocket + GL.gentity_t.missileTargetEnt), (ushort)0,
            "normal unlocked SMAW launch owns no target handle");
        int flightFrames = (int)MathF.Ceiling(MathF.Max(def.timeToAccelerate,
            (float)def.destabilizeDistance / def.iProjectileSpeed) * 20) + 16;
        for (int frame = 0; frame < flightFrames; ++frame)
        {
            g.LevelI32(GL.level_locals_t.previousTime) = g.level_time;
            g.level_time += 50;
            g.G_RunMissileInternal(rocket);
            rig.Check(g.mem.U8(rocket + GE.r_inuse) != 0, "authored targetless SMAW keeps its real missile entity");
        }
        rig.Check(g.mem.F32(rocket + GE.r_currentOrigin) > start.X,
            "normal missile runner advances targetless SMAW through acceleration and orientation");
        rig.Check((g.mem.I32(rocket + GE.flags) & 0x10000) != 0,
            "normal runner activates actual authored SMAW destabilization after its distance delay");
        rig.CheckEqual(g.mem.F32(rocket + 0x230), def.destabilizationRateTime * 1000,
            "authored wobble interval replaces the launch distance delay in milliseconds");
        g.G_FreeEntity(rocket);

        uint locked = g.G_FireRocket(shooter, weapon, start, Vector3.UnitX, Vector3.Zero,
            T6GameMemory.Ent(1), Vector3.Zero);
        try
        {
            uint target = T6GameMemory.Ent(1);
            g.mem.F32(target + GE.r_currentOrigin) = start.X + 4000;
            g.mem.F32(target + GE.r_currentOrigin + 4) = start.Y + 2000;
            g.mem.F32(target + GE.r_currentOrigin + 8) = start.Z + 500;
            for (int frame = 0; frame < 4; ++frame)
            {
                g.LevelI32(GL.level_locals_t.previousTime) = g.level_time;
                g.level_time += 50;
                g.G_RunMissileInternal(locked);
            }
            rig.Check(g.mem.U8(locked + GE.r_inuse) != 0 &&
                g.mem.F32(locked + GE.r_currentOrigin) > start.X,
                "actual locked SMAW runs its owned target steering and advances");
            rig.CheckEqual(g.mem.U16(locked + GL.gentity_t.missileTargetEnt), (ushort)2,
                "actual locked SMAW retains its registered live target handle");
            g.G_FreeEntity(target);
            rig.CheckEqual(g.mem.U16(locked + GL.gentity_t.missileTargetEnt), (ushort)0,
                "target retirement invalidates the missile handle before entity reuse");
            g.LevelI32(GL.level_locals_t.previousTime) = g.level_time;
            g.level_time += 50;
            g.G_RunMissileInternal(locked);
            rig.Check(g.mem.U8(locked + GE.r_inuse) != 0,
                "formerly locked SMAW continues its actual targetless flight after target retirement");
        }
        finally { if (g.mem.U8(locked + GE.r_inuse) != 0) g.G_FreeEntity(locked); }
    }

    [HudSuite("grenade-pickup")]
    static void GrenadePickup(T6HudRig rig)
    {
        var g=rig.Game;
        typeof(T6ServerGame).GetMethod("G_SetupWeaponDef",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.Invoke(g,null);
        rig.RegisterServerDvars();
        uint frag=g.G_GetWeaponForFullName("frag_grenade_mp");
        using var isolation=rig.Isolate();
        rig.ConnectPlayer(0,1);
        // Player_GetUseList (t6zm 0086ba50) finds the usable entities with CM_AreaEntities: the sector tree CM_ClearWorld builds.
        g.CM_ClearWorldSectors([-4000f, -4000f, -1000f], [4000f, 4000f, 4000f]);
        uint player=T6GameMemory.Ent(0),client=T6GameMemory.Client(0);
        g.mem.U32(client+GL.playerState_s.weapon)=frag;
        g.mem.U32(client+GL.playerState_s.offHandWeapon)=frag;
        g.mem.I32(client+GL.playerState_s.cursorHintEntIndex)=0x3ff;
        g.mem.I32(client+GL.playerState_s.grenadeTimeLeft)=777;
        g.AttemptLiveGrenadePickup(player);
        rig.CheckEqual(g.mem.I32(client+GL.playerState_s.grenadeTimeLeft),777,"ordinary frag pull: no hinted missile leaves fuse unchanged");
        rig.CheckEqual(g.mem.U32(client+GL.playerState_s.offHandWeapon),frag,"ordinary frag pull keeps selected offhand");
        rig.Check(g.WeaponDefs.Def(frag).bThrowBack,"authored frag permits throwback");

        Vector3 standing=new(-30.5f,2969.9f,114.5966f);
        g.mem.F32(player+GE.r_currentOrigin)=standing.X;
        g.mem.F32(player+GE.r_currentOrigin+4)=standing.Y;
        g.mem.F32(player+GE.r_currentOrigin+8)=standing.Z;
        g.mem.F32(client+GL.playerState_s.origin)=standing.X;
        g.mem.F32(client+GL.playerState_s.origin+4)=standing.Y;
        g.mem.F32(client+GL.playerState_s.origin+8)=standing.Z;
        g.mem.F32(client+GL.playerState_s.viewHeightCurrent)=60;
        uint nearby=g.G_FireGrenade(player,[standing.X+30,standing.Y,standing.Z+5],[0,0,0],frag,0,false,3000);
        // G_RunMissile links the grenade every frame; the use list only sees linked entities.
        g.TestLinkEntity(nearby);
        g.Player_UpdateCursorHints(player);
        rig.CheckEqual(g.mem.I32(client+GL.playerState_s.cursorHintEntIndex),g.mem.I32(nearby+GE.s_number),"a nearby slow authored frag becomes a throwback hint");
        rig.CheckEqual(g.mem.I32(client+GL.playerState_s.throwBackGrenadeTimeLeft),g.mem.I32(nearby+GE.nextthink)-g.level_time,"the hint publishes the remaining fuse");
        g.mem.F32(nearby+GE.s_pos+0x18)=101;
        g.TestLinkEntity(nearby);
        g.Player_UpdateCursorHints(player);
        // Player_UpdateCursorHints (t6zm 005f9020) clears only the hint when nothing is usable; the hinted entity stays.
        rig.CheckEqual(g.mem.I32(client+GL.playerState_s.cursorHint),0,"fast flying grenade is not a pickup hint");
        g.G_FreeEntity(nearby);

        foreach(bool perk in new[]{false,true})
        foreach(bool predicted in new[]{false,true})
        {
            uint grenade=g.G_FireGrenade(player,[1644.5f,1414.72f,300],[0,0,0],frag,0,false,3000);
            int number=g.mem.I32(grenade+GE.s_number);
            g.mem.I32(client+GL.playerState_s.cursorHintEntIndex)=number;
            g.mem.I32(client+GL.playerState_s.throwBackGrenadeTimeLeft)=900;
            g.mem.U32(client+GL.playerState_s.offHandWeapon)=0;
            g.mem.U32(client+GL.playerState_s.perks+4)=perk?1u<<(0x2e-32):0;
            g.mem.I32(client+GC.sess+(uint)GL.clientSession_t.predictItemPickup)=predicted?1:0;
            int seq=g.mem.I16(client+GL.playerState_s.predictableEventSequence);
            int unpred=g.mem.I16(client+GL.playerState_s.unpredictableEventSequence);
            g.AttemptLiveGrenadePickup(player);
            rig.CheckEqual(g.mem.U8(grenade+GE.r_inuse),(byte)0,"picked-up live missile is freed");
            rig.CheckEqual(g.mem.I32(client+GL.playerState_s.throwBackGrenadeOwner),0,"throwback retains the original owner");
            rig.CheckEqual(g.mem.I32(client+GL.playerState_s.grenadeTimeLeft),perk?2500:900,"tossback perk raises only the short fuse");
            uint selected=g.mem.U32(client+GL.playerState_s.offHandWeapon);
            rig.Check((selected&0xff)!=0,"pickup selects authored offhand weapon");
            int after=g.mem.I16(client+GL.playerState_s.predictableEventSequence);
            rig.CheckEqual(after,(seq+(predicted?2:1))&0xff,"pickup and offhand selection publish in the correct predictable lane");
            rig.CheckEqual(g.mem.I32(client+GL.playerState_s.predictableEvents+(uint)((after-1)&3)*4),0x31,"offhand switch is last predictable event");
            rig.CheckEqual(g.mem.U32(client+GL.playerState_s.predictableEventParms+(uint)((after-1)&3)*4),selected,"offhand event carries selected weapon");
            if(!predicted)
            {
                rig.CheckEqual((int)g.mem.I16(client+GL.playerState_s.unpredictableEventSequence),(unpred+1)&0xff,"nonpredicting pickup advances unpredictable lane");
                rig.CheckEqual(g.mem.I32(client+GL.playerState_s.unpredictableEvents+(uint)(unpred&3)*4),0xc,"nonpredicting pickup event");
            }
        }
    }

    [HudSuite("projectile")]
    static void Projectile(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        typeof(T6ServerGame).GetMethod("G_SetupWeaponDef", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(g, null);

        // ---- the arithmetic ----
        rig.CheckEqual(T6GrenadeMath.LaunchDelay(new Vector3(0, 0, 0)), 50, "no toss speed: the launch delay is clamped to 50");
        rig.CheckEqual(T6GrenadeMath.LaunchDelay(new Vector3(0, 0, 100000)), 20, "a huge toss speed: clamped to 20");
        rig.CheckEqual(T6GrenadeMath.LengthOrOne(0.0f), 1.0f, "a zero length normalises by 1");
        rig.CheckEqual(T6GrenadeMath.LengthOrOne(5.0f), 5.0f, "a positive length is itself");
        int next = 0;
        int cooked = 0;
        T6GrenadeMath.InitTimer(0, 3000, false, false, ref cooked, 1000, 0, ref next, out int spawn);
        rig.CheckEqual(next, 4000, "a plain grenade's next think is level time + the fuse");
        rig.CheckEqual(spawn, 1000, "the spawn time is level time + lag");
        next = 0;
        T6GrenadeMath.InitTimer(0, 90000, false, false, ref cooked, 1000, 0, ref next, out _);
        rig.CheckEqual(next, 61000, "the fuse is clamped to a minute past the spawn");
        uint holdrand = 1234;
        var m = T6GrenadeMath.InitMovement(0, 5000, new Vector3(1, 2, 3), new Vector3(10.7f, -20.7f, 30.7f), false, 0, ref holdrand);
        rig.CheckEqual(m.PosDelta, new Vector3(10, -20, 30), "the toss velocity is truncated to whole units");

        // ---- the server DObj bounds ----
        var tiny = new T6XModelShape(3.0f, new Vector3(-1, -1, -1), new Vector3(1, 1, 1), 0, 0);
        T6ServerDObjMath.CalcBounds([tiny], [(byte)0xff], out Vector3 mins, out Vector3 maxs);
        rig.CheckEqual(mins, new Vector3(-4, -4, -1), "a small model keeps the default box, widened down by its own mins.z");
        rig.CheckEqual(maxs, new Vector3(4, 4, 10), "a small model keeps the default box above");
        var big = new T6XModelShape(30.0f, new Vector3(-20, -10, 0), new Vector3(20, 10, 40), 0x20, 0);
        T6ServerDObjMath.CalcBounds([big], [(byte)0xff], out mins, out maxs);
        rig.CheckEqual(mins, new Vector3(-20, -10, 0), "a large model's mins widen the box");
        rig.CheckEqual(maxs, new Vector3(20, 10, 40), "a large model's maxs widen the box");
        rig.CheckEqual(T6ServerDObjMath.Contents([tiny, big]), 0x20u, "the DObj contents are the OR of the models'");
        rig.CheckEqual(T6ServerDObjMath.Radius([tiny, big], [(byte)0xff, (byte)0xff]), 30.0f, "the DObj radius is the largest model radius");

        // ---- a frag grenade thrown at the floor ----
        uint frag = g.G_GetWeaponForFullName("frag_grenade_mp");
        rig.Check((frag & 0xff) != 0, "frag_grenade_mp is registered");
        T6WeaponDef def = g.WeaponDefs.Def(frag);
        rig.CheckEqual(def.projExplosion, 0, "frag_grenade_mp is a GRENADE explosion");
        rig.Check(def.iExplosionRadius > 0, "the frag has a blast radius");

        rig.ConnectPlayer(0, 1);
        uint thrower = T6GameMemory.Ent(0);
        using var isolate = rig.Isolate();
        Vector3 start = new(1644.5f, 1414.72f, 300.0f);
        uint grenade = g.G_FireGrenade(thrower, [start.X, start.Y, start.Z], [0.0f, 0.0f, -100.0f], frag, 0, false, 3000);
        rig.CheckEqual((int)g.mem.U16(grenade + GE.s_eType), 4, "the grenade is a missile entity (eType 4)");
        rig.CheckEqual((int)g.mem.U8(grenade + GE.handler), 10, "the grenade handler is 10");
        rig.CheckEqual((int)g.mem.U8(grenade + GE.s_pos), 6, "the grenade flies on a gravity trajectory");
        rig.CheckEqual(g.mem.U32(grenade + (uint)GL.entityState_s.weapon), frag, "the grenade carries its weapon");
        rig.CheckEqual((int)g.mem.U16(grenade + GE.r_ownerNum), 1, "the thrower owns the grenade (ent number + 1)");
        rig.CheckEqual(g.mem.F32(grenade + GE.s_pos + 0x18 + 8), -100.0f, "the toss velocity is the trajectory delta");
        if (def.projectileModel != 0)
            rig.Check(g.Com_GetServerDObj(g.mem.I32(grenade + GE.s_number)) != null, "the grenade has a server DObj from its projectile model");

        // Run it the way G_RunFrame does: level.previousTime is the frame's start, level.time advances 50 ms, then the missile runs.
        // The fixture needs the retail dvar defaults (grenadeRestThreshold & co: the rig does not run the server's registration stage).
        g.RegisterMissileDvars();
        var airburst = g.Dvars.Dvar_FindVar("airburstAdjustDistance")!;
        rig.CheckEqual(airburst.Reset.Value, 40.0f, "retail airburst default");
        rig.CheckEqual(airburst.Domain.ValueMax, 120.0f, "retail airburst maximum");
        rig.CheckEqual(airburst.Flags, 0x2080u, "retail airburst flags");
        Console.WriteLine($"[projectile] frag def: stickiness {def.stickiness} isRollingGrenade {def.isRollingGrenade} bKeepRolling {def.bKeepRolling} " +
            $"timedDetonation {def.timedDetonation} fuse {def.fuseTime} explodeOnImpact {def.bProjImpactExplode} explosionTag {def.explosionTag} " +
            $"grenadeRollingEnabled {g.DvarBoolOrFalse("grenadeRollingEnabled")} restThreshold {g.DvarFloatOrZero("grenadeRestThreshold")}");
        int spawnTime = g.level_time;
        int fuseAt = g.mem.I32(grenade + GE.nextthink);
        Console.WriteLine($"[projectile] spawn time {spawnTime} nextthink {fuseAt} origin {EntOrigin(g, grenade)}");
        int bounces = 0, frames = 0, restFrame = -1, endFrame = -1;
        string outcome = "no frame ran";
        int lastSequence = g.mem.I16(grenade + (uint)(GL.gentity_t.s + GL.entityState_s.eventSequence));
        const int MaxFrames = 80;                                   // 4 s: past the 3 s fuse
        try
        {
            for (; frames < MaxFrames; ++frames)
            {
                if (g.mem.U8(grenade + GE.r_inuse) == 0 || g.mem.U16(grenade + GE.s_eType) != 4)
                {
                    endFrame = frames;
                    outcome = $"left the missile state after {frames} frames (inuse {g.mem.U8(grenade + GE.r_inuse)}, eType {g.mem.U16(grenade + GE.s_eType)})";
                    break;
                }
                g.LevelI32(GL.level_locals_t.previousTime) = g.level_time;
                g.level_time += 50;
                g.G_RunMissileInternal(grenade);
                int sequence = g.mem.I16(grenade + (uint)(GL.gentity_t.s + GL.entityState_s.eventSequence));
                string events = "";
                for (int q = lastSequence; q != sequence; q = (q + 1) & 0xff)
                {
                    int ev = g.mem.U8(grenade + (uint)(GL.gentity_t.s + GL.entityState_s.events) + (uint)(q & 3));
                    events += $" event {ev:x}";
                    if (ev == 0x47)
                        ++bounces;
                }
                lastSequence = sequence;
                byte type = g.mem.U8(grenade + GE.s_pos);
                if (type == 0 && restFrame < 0 && g.mem.U8(grenade + GE.r_inuse) != 0)
                    restFrame = frames;
                Console.WriteLine($"[projectile] frame {frames} t+{g.level_time - spawnTime} inuse {g.mem.U8(grenade + GE.r_inuse)} eType {g.mem.U16(grenade + GE.s_eType)} " +
                    $"pos type {type} origin {EntOrigin(g, grenade)} delta ({g.mem.F32(grenade + GE.s_pos + 0x24):F1} {g.mem.F32(grenade + GE.s_pos + 0x28):F1} {g.mem.F32(grenade + GE.s_pos + 0x2c):F1}) " +
                    $"eFlags {g.mem.U32(grenade + GE.s_eFlags):x} nextthink {g.mem.I32(grenade + GE.nextthink)}{events}");
            }
            if (endFrame < 0 && frames == MaxFrames)
                outcome = $"still a live missile after {frames} frames";
        }
        catch (T6GameTrap trap)
        {
            outcome = $"trap after {frames} frames: " + trap.Message;
        }
        Console.WriteLine($"[projectile] frag run: {outcome}; bounce events {bounces}; first stationary frame {restFrame}; frames run {frames}");
        rig.Check(!outcome.StartsWith("trap ", StringComparison.Ordinal), "the frag grenade frame path must run without a trap: " + outcome);
        rig.Check(bounces > 0, "the falling frag grenade must bounce off the floor (a bounce event 0x47 is queued)");
        rig.Check(restFrame >= 0, "the frag grenade must come to rest (a stationary trajectory) before its fuse");
        rig.Check(endFrame >= 0 && (endFrame * 50) >= fuseAt - spawnTime - 50 && (endFrame * 50) <= fuseAt - spawnTime + 100,
            $"the fuse ends the grenade at nextthink ({fuseAt - spawnTime} ms after the throw): ended at frame {endFrame}");
    }

    static Vector3 EntOrigin(T6ServerGame g, uint ent) =>
        new(g.mem.F32(ent + GE.r_currentOrigin), g.mem.F32(ent + GE.r_currentOrigin + 4), g.mem.F32(ent + GE.r_currentOrigin + 8));
}

internal sealed partial class T6ServerGame
{
    [HudSuite("rocket-destabilization")]
    static void RocketDestabilizationState(T6HudRig rig)
    {
        var g = rig.Game;
        g.G_SetupWeaponDef();
        rig.RegisterServerDvars();
        using var isolation = rig.Isolate();
        g.Missile_InitAttractors();
        uint weapon = g.G_GetWeaponForFullName("smaw_mp");
        uint savedSeed = g.animHoldrand_;
        int savedTime = g.level_time;
        // Independent valid weapon-domain parameters used by the retail oracle.
        // Authored definitions remain immutable; the other suite runs real SMAW.
        var def = new T6WeaponDef { iProjectileSpeed = 900,
            destabilizationCurvatureMax = 10, destabilizationRateTime = 0.4f };
        try
        {
            foreach (var item in new[]
            {
                (Started: false, Seed: 1u, Final: 415139642u,
                    Angles: new uint[] {1097335424,1108156552,1083381696}, Velocity: new uint[] {1144115785,1140564907,3277937132}),
                (Started: false, Seed: 0x12345678u, Final: 3423460525u,
                    Angles: new uint[] {1098071680,1108045048,1084850560}, Velocity: new uint[] {1144138670,1140338481,3278635800}),
                (Started: true, Seed: 1u, Final: 415139642u,
                    Angles: new uint[] {1097858752,1107980220,1084328928}, Velocity: new uint[] {1144184869,1140252999,3278433976}),
                (Started: true, Seed: 0x12345678u, Final: 3423460525u,
                    Angles: new uint[] {1097490624,1108035972,1085063360}, Velocity: new uint[] {1144173738,1140366316,3278084599}),
            })
            {
                uint ent = g.G_Spawn();
                try
                {
                    g.mem.U32(ent + GL.entityState_s.weapon) = weapon;
                    g.mem.I32(ent + GE.flags) = item.Started ? 0x10000 : 0;
                    g.WriteVector(ent + RocketCurvatureAccel, new(4, -3, 2));
                    g.mem.F32(ent + RocketDestabilizeTime) = 100;
                    g.mem.I32(ent + GE.s_pos + TrajectoryTime) = 0;
                    g.WriteVector(ent + GE.s_apos + TrajectoryBase, new(15, 35, 5));
                    g.SetEntOrigin(ent, new(100, 200, 300));
                    g.animHoldrand_ = item.Seed;
                    if (!item.Started)
                    {
                        g.level_time = 100;
                        g.RunMissile_Destabilize(ent, def);
                        rig.CheckEqual(g.animHoldrand_, item.Seed, "exact initial wobble deadline consumes no RNG");
                        rig.CheckEqual(g.mem.I32(ent + GE.s_pos + TrajectoryTime), 0, "exact initial deadline preserves trajectory clock");
                        rig.CheckEqual(g.mem.F32(ent + GE.s_apos + TrajectoryBase), 15f, "exact initial deadline preserves angle");
                    }
                    g.level_time = 1000;
                    g.RunMissile_Destabilize(ent, def);
                    for (uint axis = 0; axis < 3; ++axis)
                    {
                        rig.CheckEqual(g.mem.U32(ent + GE.s_apos + TrajectoryBase + axis * 4), item.Angles[axis], "retail full wobble angle bits");
                        rig.CheckEqual(g.mem.U32(ent + GE.r_currentAngles + axis * 4), item.Angles[axis], "retail published current angle bits");
                        rig.CheckEqual(g.mem.U32(ent + GE.s_pos + TrajectoryDelta + axis * 4), item.Velocity[axis], "retail full wobble velocity bits");
                        rig.CheckEqual(g.mem.F32(ent + GE.s_pos + TrajectoryBase + axis * 4), 100f * (axis + 1), "retail wobble reanchors trajectory to actual origin");
                        rig.CheckEqual(g.mem.F32(ent + GE.s_apos + TrajectoryDelta + axis * 4), 0f, "retail angle delta clears");
                    }
                    rig.CheckEqual(g.animHoldrand_, item.Final, "actual game RNG owner consumes retail draw count");
                    rig.CheckEqual(g.mem.I32(ent + GE.s_pos + TrajectoryTime), 1000, "retail wobble resets position clock");
                    rig.CheckEqual(g.mem.F32(ent + RocketDestabilizeTime), 400f, "retail wobble interval milliseconds");
                    rig.CheckEqual(g.mem.I32(ent + GE.s_apos + TrajectoryTime), 0, "retail wobble clears angle clock");
                    rig.CheckEqual(g.mem.I32(ent + GE.s_apos + TrajectoryDuration), 0, "retail wobble clears angle duration");
                    rig.CheckEqual(g.mem.U8(ent + GE.s_pos), (byte)1, "retail wobble position interpolates");
                    rig.CheckEqual(g.mem.U8(ent + GE.s_apos), (byte)1, "retail wobble angles interpolate");
                }
                finally { g.G_FreeEntity(ent); }
            }
        }
        finally { g.animHoldrand_ = savedSeed; g.level_time = savedTime; }
    }
}
