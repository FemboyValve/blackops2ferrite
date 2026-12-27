using T6.Content.Loader;
using T6.Content.Gsc;
using T6.Content;
using System.Numerics;

namespace T6.Game;

// ============================================================================
// Combat (Docs/T6Combat.md): `BlackOps2CSharpTests hud <install> mp_raid combat`.
//   * the hit-location damage table parsed from info/mp_lochit_dmgtable (the rawfile starts with its LOCDMGTABLE identifier;
//     the shield's key is "shield" while the location is named "riotshield", so it keeps the default 1.0);
//   * G_DamageClient: the player damage callback gets its eleven arguments in order, the hit-location multiplier scales the
//     damage (not melee), and the checks that return early (no damage taken, damage below 1, shield, not connected, dead
//     movement type, otherFlags bit 0, last stand);
//   * G_Damage on a plain entity: the world stands in for a missing inflictor / attacker, the health drops by the damage (at
//     least 1), a trigger_damage keeps its health, a shield hit is ignored, health <= 0 runs the die handler (health clamped to
//     -999), otherwise the pain handler.
// The weapon in the callbacks is the unset weapon "none" (no weapon is in hand).
// ============================================================================

internal static class GCombatTests
{
    [HudSuite("point-sight")]
    static void PointSight(T6HudRig rig)
    {
        // The HUD-only rig omits the server world's normal sector initialization.
        // Use its actual owner mapping before capturing the isolation snapshot.
        rig.Game.EnsureWorldSectorsMapped();
        using var isolation = rig.Isolate();
        uint[] savedModels = (uint[])rig.Game.cached_models.Clone();
        try
        {
            rig.Game.PrecachePointSightFixtureModels();
            rig.Check(rig.Game.PointSightAdmissionGuardHolds(), "native point sight entity admission");
            rig.Check(rig.Game.PhysCollmapDispatchGuardHolds(0), "real authored physics point sight and filters");
            rig.Check(rig.Game.PointSightLocationalGuardHolds(), "real authored hitbox and geometry point sight");
        }
        finally { savedModels.CopyTo(rig.Game.cached_models, 0); }
    }

    [HudSuite("capsule-sight")]
    static void CapsuleSight(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        SightTraceSyntheticTerrain(rig);
        // Unchanged t6mp.exe 00882310, indices in eax, trace in ecx,
        // stack traceWork/triIndex. Native captures supplied independently.
        var triangle = new T6CollisionTriangle(new(0, 0, 0), new(0, 10, 0), new(10, 0, 0), 1);
        (Vector3 Start, Vector3 End, float Limit, uint Fraction, bool Hit)[] fixtures =
        [
            (new(2,2,10), new(2,2,-10), 1, 0x3eb00000, true),
            (new(2,2,-10), new(2,2,10), 1, 0x3f800000, false),
            (new(2,2,2.5f), new(2,2,-10), 1, 0, true),
            (new(20,20,10), new(20,20,-10), 1, 0x3f800000, false),
            (new(5,-.5f,10), new(5,-.5f,-10), 1, 0x3eb30032, true),
            (new(-.5f,-.5f,10), new(-.5f,-.5f,-10), 1, 0x3eb66666, true),
            (new(2,2,10), new(2,2,-10), .1f, 0x3dcccccd, false),
        ];
        for (int i = 0; i < fixtures.Length; ++i)
        {
            var f = fixtures[i];
            var hit = T6CmSphereTriangleTrace.Clip(f.Start, f.End, 1, 2, triangle, f.Limit);
            rig.Check(hit.HasValue == f.Hit, $"native capsule triangle fixture {i} hit");
            rig.CheckEqual(BitConverter.SingleToUInt32Bits(hit?.Fraction ?? f.Limit), f.Fraction,
                $"native capsule triangle fixture {i} fraction bits");
        }
    }

    [HudSuite("combat")]
    static void Combat(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        using var isolation = rig.Isolate();                                                // the suite connects players and mutates entities
        g.G_ParseHitLocDmgTable();
        // the weapon definitions the callbacks name weapons from (G_SetupWeaponDef, as G_InitGame runs it)
        typeof(T6ServerGame).GetMethod("G_SetupWeaponDef", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(g, null);

        // ---- the hit-location table ----
        float[] expected =
        [
            1.0f, 1.5f, 1.5f, 1.5f, 0.9f, 0.9f, 0.8f, 0.9f, 0.9f, 0.4f, 0.4f, 0.4f, 0.4f, 0.6f, 0.6f, 0.5f, 0.5f, 0.4f, 0.4f, 0.0f, 1.0f,
        ];
        for (int i = 0; i < T6ServerGame.HitLocCount; ++i)
            rig.CheckEqual(g.HitLocDamageMult[i], expected[i], $"hit location {i} multiplier");
        rig.CheckEqual(g.G_GetWeaponHitLocationMultiplier(2, 0), 1.5f, "no weapon: the base table (head)");

        var runner = new RecordingRunner(rig);
        IServerScriptRunner saved = g.Scripts;
        g.Scripts = runner;
        try
        {
            g.SpawnTestDvars = new Dictionary<string, double>
            {
                ["com_maxclients"] = 4, ["spawnsystem_allow_culling"] = 0, ["spawnsystem_friend_influencer_stacking"] = 0,
                ["spawnsystem_enemy_influencer_stacking"] = 1, ["spawnsystem_enemy_spawned_influencer_stacking"] = 0,
                ["spawnsystem_allow_non_team_spawns"] = 0, ["spawnsystem_badspawn_force_record"] = 0, ["spawnsystem_danger_time"] = 1000,
                ["spawnsystem_score_cull_time_max"] = 1000, ["spawnsystem_score_cull_time_min"] = 200, ["spawnsystem_score_cull_percent"] = 50,
                ["spawnsystem_score_cull_min_points"] = 12, ["spawnsystem_demo_max_written"] = 0, ["spawnsystem_old_vis_mask"] = 0,
                ["spawnsystem_sight_check_max_distance"] = 2600, ["spawnsystem_sight_height_offset"] = 65,
                ["spawnsystem_badspawn_damage_delay"] = 2000, ["spawnsystem_badspawn_aggression_delay"] = 2000,
            };
            g.SpawnSystem_Init(false);
            g.level_time = 5000;
            rig.ConnectPlayer(0, 1);
            rig.ConnectPlayer(1, 2);
            ClientDamage(rig, runner);
            PlainEntityDamage(rig);
            FinishPlayerDamage(rig);
            RadiusDamage(rig, runner);
            SightTraceAgainstWorldTrace(rig);
            SightTraceSyntheticTerrain(rig);
        }
        finally
        {
            g.Scripts = saved;
            g.SpawnTestDvars = null;
        }
    }

    // ---- G_DamageClient ----
    static void ClientDamage(T6HudRig rig, RecordingRunner runner)
    {
        T6ServerGame g = rig.Game;
        uint victim = T6GameMemory.Ent(0), attacker = T6GameMemory.Ent(1), client = T6GameMemory.Client(0);
        void Reset()
        {
            g.mem.U8(victim + GE.takedamage) = 1;
            g.mem.I32(client + GL.playerState_s.pm_type) = 0;
            g.mem.U32(client + GL.playerState_s.otherFlags) = 0;
            g.mem.I32(client + GC.sess_connected) = 2;
            g.mem.I32(client + (uint)GC.AfterSess(GL.gclient_t.lastStand)) = 0;
            runner.Calls.Clear();
        }
        string Expect(int damage, string mod, string hitLoc)
        {
            const string attackerObject = "object";   // the entity object id is allocated per push (the recorder strips it)
            return $"handle 0 ent 0 args {attackerObject} | {attackerObject} | int:{damage} | int:0 | string:{mod} | string:none | vector:(1, 2, 3) | vector:(0, 0, 1) | string:{hitLoc} | int:7 | int:5";
        }
        string First() => runner.Calls.Count > 0 ? runner.Calls[0] : "";

        // a head shot of 40: 40 * 1.5 = 60; the arguments, top of the stack first: inflictor, attacker, damage, flags, mod, weapon,
        // point, direction, hit location, time offset, bone index
        Reset();
        g.G_DamageClient(victim, attacker, attacker, [0f, 0f, 1f], [1f, 2f, 3f], 40, 0, T6ServerGame.Mod.RifleBullet, 0, 2, 7, 5);
        rig.CheckEqual(runner.Calls.Count, 1, "one player damage callback");
        rig.CheckEqual(First(), Expect(60, "MOD_RIFLE_BULLET", "head"), "head shot callback");

        // a lower leg hit of 40: 40 * 0.5 = 20 (right_leg_lower, index 15)
        Reset();
        g.G_DamageClient(victim, attacker, attacker, [0f, 0f, 1f], [1f, 2f, 3f], 40, 0, T6ServerGame.Mod.RifleBullet, 0, 15, 7, 5);
        rig.CheckEqual(First(), Expect(20, "MOD_RIFLE_BULLET", "right_leg_lower"), "lower leg callback");

        // damage 1 on the lower arm (0.4): at least 1
        Reset();
        g.G_DamageClient(victim, attacker, attacker, [0f, 0f, 1f], [1f, 2f, 3f], 1, 0, T6ServerGame.Mod.RifleBullet, 0, 9, 7, 5);
        rig.CheckEqual(First(), Expect(1, "MOD_RIFLE_BULLET", "right_arm_lower"), "damage is at least 1");

        // melee skips the multiplier
        Reset();
        g.G_DamageClient(victim, attacker, attacker, [0f, 0f, 1f], [1f, 2f, 3f], 40, 0, T6ServerGame.Mod.Melee, 0, 2, 7, 5);
        rig.CheckEqual(First(), Expect(40, "MOD_MELEE", "head"), "melee is not scaled");

        // an unset weapon (0xff) is the inflictor's: the attacker holds none
        Reset();
        g.G_DamageClient(victim, attacker, attacker, [0f, 0f, 1f], [1f, 2f, 3f], 40, 0, T6ServerGame.Mod.RifleBullet, 0xff, 2, 7, 5);
        rig.CheckEqual(First(), Expect(60, "MOD_RIFLE_BULLET", "head"), "unset weapon: the inflictor's");

        // nothing happens ...
        Reset();
        g.mem.U8(victim + GE.takedamage) = 0;
        g.G_DamageClient(victim, attacker, attacker, null, null, 40, 0, 2, 0, 2, 0, 0);
        rig.CheckEqual(runner.Calls.Count, 0, "no callback without takedamage");
        Reset();
        g.G_DamageClient(victim, attacker, attacker, null, null, 0, 0, 2, 0, 2, 0, 0);
        rig.CheckEqual(runner.Calls.Count, 0, "no callback for 0 damage");
        Reset();
        g.G_DamageClient(victim, attacker, attacker, null, null, 40, 0, 2, 0, T6ServerGame.HitLocShield, 0, 0);
        rig.CheckEqual(runner.Calls.Count, 0, "no callback for a shield hit");
        Reset();
        g.mem.I32(client + GC.sess_connected) = 1;
        g.G_DamageClient(victim, attacker, attacker, null, null, 40, 0, 2, 0, 2, 0, 0);
        rig.CheckEqual(runner.Calls.Count, 0, "no callback for a client that is not connected");
        Reset();
        g.mem.I32(client + GL.playerState_s.pm_type) = 10;
        g.G_DamageClient(victim, attacker, attacker, null, null, 40, 0, 2, 0, 2, 0, 0);
        rig.CheckEqual(runner.Calls.Count, 0, "no callback for PM_DEAD");
        Reset();
        g.mem.U32(client + GL.playerState_s.otherFlags) = 1;
        g.G_DamageClient(victim, attacker, attacker, null, null, 40, 0, 2, 0, 2, 0, 0);
        rig.CheckEqual(runner.Calls.Count, 0, "no callback with otherFlags bit 0");

        // last stand: ignored until lastStandStartTime passes, except melee
        Reset();
        g.mem.I32(client + (uint)GC.AfterSess(GL.gclient_t.lastStand)) = 1;
        g.mem.I32(client + GC.sess_cs + GL.clientState_s.lastStandStartTime) = g.level_time + 1000;
        g.G_DamageClient(victim, attacker, attacker, [0f, 0f, 1f], [1f, 2f, 3f], 40, 0, T6ServerGame.Mod.RifleBullet, 0, 2, 7, 5);
        rig.CheckEqual(runner.Calls.Count, 0, "last stand: damage before the start time is ignored");
        g.G_DamageClient(victim, attacker, attacker, [0f, 0f, 1f], [1f, 2f, 3f], 40, 0, T6ServerGame.Mod.Melee, 0, 2, 7, 5);
        rig.CheckEqual(runner.Calls.Count, 1, "last stand: melee gets through");
        runner.Calls.Clear();
        g.mem.I32(client + GC.sess_cs + GL.clientState_s.lastStandStartTime) = g.level_time - 1;
        g.G_DamageClient(victim, attacker, attacker, [0f, 0f, 1f], [1f, 2f, 3f], 40, 0, T6ServerGame.Mod.RifleBullet, 0, 2, 7, 5);
        rig.CheckEqual(First(), Expect(60, "MOD_RIFLE_BULLET", "head"), "last stand over: damage applies");
        Reset();
    }

    // ---- G_Damage on a plain entity ----
    static void PlainEntityDamage(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        uint ent = g.G_Spawn();
        g.mem.U8(ent + GE.takedamage) = 1;
        g.mem.I32(ent + GE.health) = 100;
        g.mem.U16(ent + GE.classname) = g.scr_const["script_model"];
        var calls = new List<string>();
        g.DamageHandlerHook = (kind, address, targ) => calls.Add($"{kind} {address:x8} {g.mem.I32(targ + GE.health)}");

        // handler 1 (an actor-class handler): pain 00620b90, die 004c5870
        g.mem.U8(ent + GE.handler) = 1;
        g.G_Damage(ent, 0, 0, [1f, 0f, 0f], [0f, 0f, 0f], 30, 0, T6ServerGame.Mod.RifleBullet, 0xff, 2, 0, 0, 0, 0);
        rig.CheckEqual(g.mem.I32(ent + GE.health), 70, "plain entity: the health drops by the damage");
        rig.CheckEqual(string.Join(",", calls), "pain 00620b90 70", "plain entity: the pain handler runs");
        calls.Clear();
        g.G_Damage(ent, 0, 0, [1f, 0f, 0f], null, 0, 0, T6ServerGame.Mod.RifleBullet, 0xff, 2, 0, 0, 0, 0);
        rig.CheckEqual(g.mem.I32(ent + GE.health), 69, "plain entity: the damage is at least 1");
        calls.Clear();
        g.G_Damage(ent, 0, 0, [1f, 0f, 0f], null, 5000, 0, T6ServerGame.Mod.RifleBullet, 0xff, 2, 0, 0, 0, 0);
        rig.CheckEqual(g.mem.I32(ent + GE.health), -999, "plain entity: the health is clamped to -999");
        rig.CheckEqual(string.Join(",", calls), "die 004c5870 -999", "plain entity: the die handler runs");

        // a shield hit does nothing
        g.mem.I32(ent + GE.health) = 100;
        calls.Clear();
        g.G_Damage(ent, 0, 0, [1f, 0f, 0f], null, 30, 0, T6ServerGame.Mod.RifleBullet, 0xff, T6ServerGame.HitLocShield, 0, 0, 0, 0);
        rig.CheckEqual(g.mem.I32(ent + GE.health), 100, "plain entity: a shield hit does nothing");
        rig.CheckEqual(calls.Count, 0, "plain entity: no handler for a shield hit");

        // a trigger_damage keeps its health but is notified and its pain handler runs
        g.mem.U16(ent + GE.classname) = g.scr_const["trigger_damage"];
        g.G_Damage(ent, 0, 0, [1f, 0f, 0f], null, 30, 0, T6ServerGame.Mod.RifleBullet, 0xff, 2, 0, 0, 0, 0);
        rig.CheckEqual(g.mem.I32(ent + GE.health), 100, "trigger_damage: the health is unchanged");
        rig.CheckEqual(string.Join(",", calls), "pain 00620b90 100", "trigger_damage: the pain handler runs");

        // no takedamage: nothing
        g.mem.U8(ent + GE.takedamage) = 0;
        calls.Clear();
        g.G_Damage(ent, 0, 0, [1f, 0f, 0f], null, 30, 0, T6ServerGame.Mod.RifleBullet, 0xff, 2, 0, 0, 0, 0);
        rig.CheckEqual(calls.Count, 0, "no takedamage: nothing");

        g.DamageHandlerHook = null;
        g.G_FreeEntity(ent);
    }

    // ---- finishPlayerDamage / ApplyKnockBack / player_die ----
    static T6HudRig.EntityArg Ent(int n) => new(n);

    static void FinishPlayerDamage(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        uint victim = T6GameMemory.Ent(0), client = T6GameMemory.Client(0);
        // A connected client always owns a sentient (ClientConnect -> Sentient_Alloc 0057ae20), and player_die hands it to
        // Sentient_Dissociate (00522c5d 0062ac90) without a null test: the rig's bare ConnectPlayer has to supply it.
        if (g.mem.U32(victim + (uint)GL.gentity_t.sentient) == 0)
        {
            if (g.LevelU32(GL.level_locals_t.sentients) == 0)
                g.TestInitializeSentientPool();                                                 // G_InitGame 006a2653 + G_InitSentients 006162f0
            rig.Check(g.TestSentientAllocate(victim) != 0, "the victim gets the sentient a connected client owns");
        }
        T6Pmove[] pmoves = (T6Pmove[])typeof(T6ServerGame).GetField("g_pmove", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(g)!;
        float Dvar(string name) => T6.Content.LuiCod.Dvars.Dvar_GetFloat(g.Dvars.Dvar_FindVar(name));
        void Reset(int health)
        {
            g.mem.I32(victim + GE.health) = health;
            g.mem.U8(victim + GE.takedamage) = 1;
            g.mem.U8(victim + GE.handler) = EntityHandler.PlayerAnimating;
            g.mem.U16(victim + GE.s_groundEntityNum) = 0x3fe;
            g.mem.I32(client + GL.playerState_s.pm_type) = 0;
            g.mem.U32(client + GL.playerState_s.otherFlags) = 0;
            g.mem.U32(client + GL.playerState_s.pm_flags) = 0;
            g.mem.U32(client + GL.playerState_s.eFlags) = 0;
            g.mem.I32(client + GL.playerState_s.pm_time) = 0;
            g.mem.I32(client + GL.playerState_s.damageTimer) = 0;
            g.mem.F32(client + GL.playerState_s.viewangles + 4) = 0f;
            for (int i = 0; i < 3; ++i)
                g.mem.F32(client + GL.playerState_s.velocity + (uint)i * 4) = 0f;
            g.mem.I32(client + (uint)GC.AfterSess(GL.gclient_t.damage_blood)) = 0;
            g.mem.I32(client + (uint)GC.AfterSess(GL.gclient_t.lastStand)) = 0;
        }
        T6HudRig.Result Hit(int damage, string mod, object point, object dir, string hitLoc = "torso_upper") =>
            rig.CallMethod(0x0082a240, Ent(0), Ent(1), Ent(1), damage, 0, mod, "defaultweapon_mp", point, dir, hitLoc, 0, 7);
        var up = new T6HudRig.VectorArg(1f, 2f, 3f);
        var east = new T6HudRig.VectorArg(1f, 0f, 0f);

        // not before the client has run Pmove (g_pmove[n].ps)
        Reset(100);
        rig.CheckResult(Hit(30, "MOD_RIFLE_BULLET", up, east), "none", "finishPlayerDamage before the first Pmove");
        rig.CheckEqual(g.mem.I32(victim + GE.health), 100, "no damage before the first Pmove");
        pmoves[0].Gjk = (T6GjkContext)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(T6GjkContext));

        // a rifle bullet of 30 from the east: health, stats, blood, direction, damage type, knock-back, the two hit events
        Reset(100);
        int before = g.level_num_entities;
        rig.CheckResult(Hit(30, "MOD_RIFLE_BULLET", up, east), "none", "finishPlayerDamage");
        rig.CheckEqual(g.mem.I32(victim + GE.health), 70, "health drops by the damage");
        rig.CheckEqual(g.mem.I32(client + GL.playerState_s.stats), 70, "ps.stats[0] follows the health");
        rig.CheckEqual(g.mem.I32(client + (uint)GC.AfterSess(GL.gclient_t.damage_blood)), 30, "damage_blood");
        rig.CheckEqual(g.mem.F32(client + (uint)GC.AfterSess(GL.gclient_t.damage_from)), 1f, "damage_from is the normalised direction");
        rig.CheckEqual(g.mem.I32(client + (uint)GC.AfterSess(GL.gclient_t.damage_fromWorld)), 0, "not from the world");
        rig.CheckEqual(g.mem.I32(client + GL.playerState_s.dmgDirection), 2, "a hit from the yaw-0 direction at yaw 0 is dmgDirection 2");
        rig.CheckEqual(g.mem.I32(client + GL.playerState_s.dmgType), 0, "dmgType of a rifle bullet");
        int expectedTimer = Math.Min((int)(30 * Dvar("player_dmgtimer_timePerPoint")), (int)Dvar("player_dmgtimer_maxTime"));
        rig.CheckEqual(g.mem.I32(client + GL.playerState_s.damageTimer), expectedTimer, "damageTimer");
        rig.CheckEqual(g.mem.I32(client + GL.playerState_s.damageDuration), expectedTimer, "damageDuration");
        float kb = (float)(((double)Dvar("g_knockback") * 9) * (double)0.004f);
        rig.CheckEqual(g.mem.F32(client + GL.playerState_s.velocity), kb, "knock-back along the direction (damage * 0.3 = 9)");
        rig.CheckEqual(g.mem.I32(client + GL.playerState_s.pm_time), 50, "pm_time of a small knock-back is 50");
        rig.CheckEqual(g.mem.U32(client + GL.playerState_s.pm_flags) & 0x100, 0x100u, "pm_flags 0x100");
        rig.CheckEqual(g.level_num_entities, before + 2, "a bullet hit spawns the two hit events");
        uint e1 = T6GameMemory.Ent(before), e2 = T6GameMemory.Ent(before + 1);
        rig.CheckEqual(g.mem.U16(e1 + GE.s_eType), (ushort)(0x15 + 0x3e), "first event EV 0x3e");
        rig.CheckEqual((byte)g.mem.U32(e1 + 0xd4), T6ServerGame.DirToByte([1f, 0f, 0f]), "eventParm is the direction byte");
        rig.CheckEqual(g.mem.U32(e1 + 0xbc), 1u, "event 1 is hidden from the victim (client 0)");
        rig.CheckEqual(g.mem.U8(e1 + 0xf6) & 4, 4, "event 1 un1 has bit 4");
        ushort e2Type = g.mem.U16(e2 + GE.s_eType);
        rig.CheckEqual(e2Type == 0x15 + 0x43 || e2Type == 0x15 + 0x44, true, "second event 0x43 / 0x44");
        rig.CheckEqual(g.mem.U32(e2 + 0xbc), 0xfffffffeu, "event 2 is visible to the victim only");
        rig.CheckEqual(g.mem.U8(e2 + 0xf2), (byte)7, "surface type 7");

        // damage of 0: nothing; a dead player: nothing
        Reset(100);
        rig.CheckResult(Hit(0, "MOD_RIFLE_BULLET", up, east), "none", "finishPlayerDamage 0");
        rig.CheckEqual(g.mem.I32(victim + GE.health), 100, "0 damage changes nothing");
        g.mem.I32(client + GL.playerState_s.pm_type) = 10;
        Hit(30, "MOD_RIFLE_BULLET", up, east);
        rig.CheckEqual(g.mem.I32(victim + GE.health), 100, "a dead player takes no damage");
        // a shield hit: nothing
        Reset(100);
        Hit(30, "MOD_RIFLE_BULLET", up, east, "riotshield");
        rig.CheckEqual(g.mem.I32(victim + GE.health), 100, "a riotshield hit is ignored");

        // no direction: the damage comes from the world
        Reset(100);
        Hit(10, "MOD_FALLING", new T6HudRig.Undefined(), new T6HudRig.Undefined());
        rig.CheckEqual(g.mem.I32(client + (uint)GC.AfterSess(GL.gclient_t.damage_fromWorld)), 1, "no direction: damage_fromWorld");
        rig.CheckEqual(g.mem.I32(client + GL.playerState_s.dmgDirection), 2, "no direction: dmgDirection 2");
        rig.CheckEqual(g.mem.I32(client + GL.playerState_s.dmgType), 8, "falling damage type 8");

        // the direction bands of dmgDirection: the hit direction's yaw against the view yaw
        void Direction(float x, float y, int expectedDirection, string what)
        {
            Reset(100);
            Hit(10, "MOD_FALLING", new T6HudRig.Undefined(), new T6HudRig.VectorArg(x, y, 0f));
            rig.CheckEqual(g.mem.I32(client + GL.playerState_s.dmgDirection), expectedDirection, what);
        }
        Direction(1f, 0f, 2, "yaw 0: front");
        Direction(0f, 1f, 4, "yaw 90: 45..135");
        Direction(-1f, 0f, 1, "yaw 180: 135..225");
        Direction(0f, -1f, 3, "yaw 270: 225..315");

        // lethal: the die handler (player_die) runs; the player is PM_DEAD, health 0, handler 0x0f
        Reset(20);
        Hit(30, "MOD_RIFLE_BULLET", up, east);
        rig.CheckEqual(g.mem.I32(client + GL.playerState_s.pm_type), 10, "player_die: PM_DEAD");
        rig.CheckEqual(g.mem.I32(victim + GE.health), 0, "player_die: health 0");
        rig.CheckEqual(g.mem.U8(victim + GE.handler), (byte)0xf, "player_die: handler 0x0f");
        rig.CheckEqual(g.mem.U32(victim + GE.r_contents), 0x4000000u, "player_die: contents");
        rig.CheckEqual(g.mem.I32(client + GL.playerState_s.stats), 0, "player_die: ps.stats[0] 0 (the final health)");
        Reset(100);
    }

    // ---- G_RadiusDamage ----
    static void RadiusDamage(T6HudRig rig, RecordingRunner runner)
    {
        T6ServerGame g = rig.Game;
        g.CM_ClearWorldSectors([-4000f, -4000f, -1000f], [4000f, 4000f, 4000f]);
        uint victim = T6GameMemory.Ent(0), attacker = T6GameMemory.Ent(1), client = T6GameMemory.Client(0);
        // the victim stands at a spawn point of the map (open space), the attacker is another player
        float[] feet = [-202.4f, 3058.3f, 112.125f];
        void Place(uint ent, float[] at)
        {
            for (int i = 0; i < 3; ++i)
                g.mem.F32(ent + GE.r_currentOrigin + (uint)i * 4) = at[i];
            g.mem.F32(ent + GE.r_mins) = -15f; g.mem.F32(ent + GE.r_mins + 4) = -15f; g.mem.F32(ent + GE.r_mins + 8) = 0f;
            g.mem.F32(ent + GE.r_maxs) = 15f; g.mem.F32(ent + GE.r_maxs + 4) = 15f; g.mem.F32(ent + GE.r_maxs + 8) = 70f;
            g.mem.U32(ent + GE.r_contents) = 0x2000000;
            g.mem.U8(ent + GE.takedamage) = 1;
            typeof(T6ServerGame).GetMethod("SV_LinkEntity", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(g, [ent]);
        }
        Place(victim, feet);
        Place(attacker, [feet[0] + 1000f, feet[1], feet[2]]);
        for (int i = 0; i < 3; ++i)
            g.mem.F32(client + GL.playerState_s.origin + (uint)i * 4) = feet[i];
        g.mem.F32(client + GL.playerState_s.origin + 8) = feet[2] + 60f;                 // the eye: ps.origin is the eye-level origin
        g.mem.I32(client + GL.playerState_s.vehicleState + GL.PlayerVehicleState.entity) = 0x7ff;   // not 0x3ff: the eye is ps.origin
        g.mem.I32(client + GL.playerState_s.pm_type) = 0;
        g.mem.U32(client + GL.playerState_s.otherFlags) = 0;
        g.mem.I32(client + GC.sess_connected) = 2;
        runner.Calls.Clear();

        // a blast 50 units to the east at the player's chest height: radius 100, inner 100, outer 20, scaled by CanDamage
        float[] blast = [feet[0] + 50f, feet[1], feet[2] + 40f];
        float canDamage = g.CanDamage(victim, 0, blast, 1.0f, null, 0x802013);
        float distSquared = 50f * 50f + 0f + 40f * 40f;
        float expectedPoints = (1.0f - MathF.Sqrt(distSquared) / 100f) * (100f - 20f) + 20f;
        int hit = g.G_RadiusDamage(blast, 0, attacker, 100f, 20f, 100f, 1.0f, null, 0, T6ServerGame.Mod.Explosive, 0);
        rig.Check(canDamage >= 0f && canDamage <= 1f, $"CanDamage is a fraction ({canDamage})");
        // the victim's origin is at its feet; the blast origin is measured from the entity origin: (50, 0, 40)
        int expectedDamage = (int)(canDamage * expectedPoints);
        if (expectedDamage > 0)
        {
            rig.CheckEqual(runner.Calls.Count, 1, "the radius damage reaches the victim");
            rig.CheckEqual(hit, 1, "an enemy client was hit");
        }
        Console.WriteLine($"radius damage: canDamage {canDamage}, expected damage {expectedDamage}, calls {runner.Calls.Count}: {(runner.Calls.Count > 0 ? runner.Calls[0] : "")}");

        // outside the radius: nothing
        runner.Calls.Clear();
        hit = g.G_RadiusDamage([feet[0] + 500f, feet[1], feet[2] + 40f], 0, attacker, 100f, 20f, 100f, 1.0f, null, 0, T6ServerGame.Mod.Explosive, 0);
        rig.CheckEqual(runner.Calls.Count, 0, "outside the radius: no damage");
        rig.CheckEqual(hit, 0, "outside the radius: no client hit");
        // the ignored entity takes none
        runner.Calls.Clear();
        g.G_RadiusDamage(blast, 0, attacker, 100f, 20f, 100f, 1.0f, null, victim, T6ServerGame.Mod.Explosive, 0);
        rig.CheckEqual(runner.Calls.Count, 0, "the ignored entity takes no damage");
        // while level.bPlayerIgnoreRadiusDamage is set players take none
        g.mem.I32(0x2367dc0) = 1;
        g.G_RadiusDamage(blast, 0, attacker, 100f, 20f, 100f, 1.0f, null, 0, T6ServerGame.Mod.Explosive, 0);
        g.mem.I32(0x2367dc0) = 0;
        rig.CheckEqual(runner.Calls.Count, 0, "players take no radius damage while the ignore flag is set");
        // no attacker: nothing
        rig.CheckEqual(g.G_RadiusDamage(blast, 0, 0, 100f, 20f, 100f, 1.0f, null, 0, T6ServerGame.Mod.Explosive, 0), 0, "no attacker");
        runner.Calls.Clear();
    }

    // ---- the sight trace against the world trace ----
    // Random segments around the spawn area, mask 0x10001 for both. The point world trace reports a segment that starts inside a
    // solid brush as startsolid (fraction stays 1: the trace never leaves the brush), while the sight trace reports the brush
    // (its slab test accepts entry fraction 0): "sight blocked, world clear" is therefore legitimate exactly when the world trace
    // says startsolid. The reverse (world blocks, sight clear) is the world trace's surface epsilon: a hit within half a unit of
    // the segment's end, where the sight trace's exact slab test finds the segment still outside the brush.
    static void SightTraceAgainstWorldTrace(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        var rng = new Random(7);
        int blockedBoth = 0, clearBoth = 0, sightOnlyStartSolid = 0, sightOnlyOther = 0, worldOnly = 0, worldOnlyAtEnd = 0;
        for (int n = 0; n < 4000; ++n)
        {
            float[] a = [-200f + rng.Next(-1500, 1500), 3000f + rng.Next(-1500, 1500), 100f + rng.Next(-300, 300)];
            float[] b = [a[0] + rng.Next(-400, 400), a[1] + rng.Next(-400, 400), a[2] + rng.Next(-300, 300)];
            int sightHit = g.CM_SightTracePoint(0, a, b, new T6ServerGame.SightContext(0x10001, StaticModels: false));
            T6Trace world = T6CmTrace.StaticHandlerTrace(g.LevelCollision.Geometry, new(a[0], a[1], a[2]), System.Numerics.Vector3.Zero,
                System.Numerics.Vector3.Zero, new(b[0], b[1], b[2]), 0x10001);
            bool sight = sightHit != 0, blocked = world.Fraction < 1.0f;
            if (sight && blocked) ++blockedBoth;
            else if (!sight && !blocked) ++clearBoth;
            else if (sight && world.StartSolid) ++sightOnlyStartSolid;
            else if (sight) { if (++sightOnlyOther <= 5) Console.WriteLine($"  sight only: hit {sightHit} ({a[0]},{a[1]},{a[2]}) -> ({b[0]},{b[1]},{b[2]})"); }
            else
            {
                float length = MathF.Sqrt((b[0] - a[0]) * (b[0] - a[0]) + (b[1] - a[1]) * (b[1] - a[1]) + (b[2] - a[2]) * (b[2] - a[2]));
                if ((1.0f - world.Fraction) * length < 0.5f) ++worldOnlyAtEnd;
                else ++worldOnly;
            }
        }
        Console.WriteLine($"sight vs world trace: blocked both {blockedBoth}, clear both {clearBoth}, sight only (start solid) {sightOnlyStartSolid}, sight only (other) {sightOnlyOther}, world only {worldOnly} (+{worldOnlyAtEnd} within 0.5 units of the segment end)");
        rig.Check(blockedBoth > 100 && clearBoth > 100, "the random segments include blocked and clear ones");
        rig.CheckEqual(sightOnlyOther, 0, "every sight-only block starts inside solid");
        rig.CheckEqual(worldOnly, 0, "the world trace blocks where the sight trace does not only at the very end of the segment");
    }

    // ---- the sight trace's terrain pass over a synthetic fixture ----
    // mp_raid has no terrain hit, so a flat two-triangle floor (z = 0, x and y within +-100) is mapped into zone memory and the
    // level's clip map is pointed at it (materials, verts, triIndices, partitions, aabbTrees) for the duration of the test.
    static void SightTraceSyntheticTerrain(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        XMemory m = g.Database.Memory;
        uint clip = (uint)typeof(T6ServerGame).GetMethod("LevelClipMapHeader", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(g, null)!;
        const uint Base = 0x7a000000;
        m.Map(Base, 0x1000, "combat test terrain fixture");
        void W32(uint a, uint v) => m.W32(a, v);
        void W16(uint a, int v) => System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(m.Span(a, 2), (ushort)v);
        void W8(uint a, int v) => m.Span(a, 1)[0] = (byte)v;
        void WF(uint a, float v) => System.Buffers.Binary.BinaryPrimitives.WriteSingleLittleEndian(m.Span(a, 4), v);
        uint materials = Base, verts = Base + 0x100, tris = Base + 0x200, partitions = Base + 0x300, trees = Base + 0x400, leaf = Base + 0x500;
        uint[] savedAt = [clip + L.clipMap_t.info + L.ClipInfo.materials, clip + L.clipMap_t.verts, clip + L.clipMap_t.triIndices,
            clip + L.clipMap_t.partitions, clip + L.clipMap_t.aabbTrees, clip + L.clipMap_t.triEdgeIsWalkable];
        uint[] saved = savedAt.Select(a => m.U32(a)).ToArray();
        try
        {
            W32(materials + L.ClipMaterial.surfaceFlags, 0x1234);                             // one material: contents 1
            W32(materials + L.ClipMaterial.contentFlags, 1);
            float[][] v = [[-100, -100, 0], [100, -100, 0], [100, 100, 0], [-100, 100, 0]];
            for (int i = 0; i < 4; ++i)
                for (int k = 0; k < 3; ++k)
                    WF(verts + (uint)(i * 12 + k * 4), v[i][k]);
            ushort[] indices = [0, 2, 1, 0, 3, 2];                                               // both triangles face up
            for (int i = 0; i < 6; ++i)
                W16(tris + (uint)(i * 2), indices[i]);
            W8(partitions + L.CollisionPartition.triCount, 2);
            W32(partitions + L.CollisionPartition.firstTri, 0);
            // tree 0: the root (one child, tree 1); tree 1: the partition leaf (partition 0)
            float[] half = [100, 100, 1];
            for (int k = 0; k < 3; ++k)
            {
                WF(trees + L.CollisionAabbTree.halfSize + (uint)(k * 4), half[k]);
                WF(trees + 32 + L.CollisionAabbTree.halfSize + (uint)(k * 4), half[k]);
            }
            W16(trees + L.CollisionAabbTree.childCount, 1);
            W32(trees + L.CollisionAabbTree.u, 1);
            W32(trees + 32 + L.CollisionAabbTree.u, 0);
            W16(leaf + L.cLeaf_s.firstCollAabbIndex, 0);
            W16(leaf + L.cLeaf_s.collAabbCount, 1);
            W32(leaf + L.cLeaf_s.terrainContents, 3);
            W32(savedAt[0], materials); W32(savedAt[1], verts); W32(savedAt[2], tris); W32(savedAt[3], partitions); W32(savedAt[4], trees);
            W32(savedAt[5], Base + 0x600);
            W8(Base + 0x600, 0x3f);
            int numBrushes = m.U16(clip + L.clipMap_t.info + L.ClipInfo.numBrushes);

            int Trace(float[] a, float[] b, uint mask, out float fraction, out uint contents) => g.CM_SightTraceLeafForTest(leaf, a, b, mask, out fraction, out contents);
            // straight down onto either triangle: the hit is numBrushes + aabb index + 1, the fraction 0.5, the material's contents
            foreach (float[] xy in new[] { new float[] { 0, 0 }, new float[] { 50, -50 }, new float[] { -50, 50 } })
            {
                int hit = Trace([xy[0], xy[1], 50f], [xy[0], xy[1], -50f], 1, out float fraction, out uint contents);
                rig.CheckEqual(hit, numBrushes + 1, $"terrain hit through ({xy[0]}, {xy[1]})");
                rig.Check(fraction == 0.5f, $"terrain hit fraction at ({xy[0]}, {xy[1]}) is {fraction}");
                rig.CheckEqual((int)contents, 1, "the hit carries the material's contents");
            }
            rig.CheckEqual(Trace([0, 0, -50], [0, 0, 50], 1, out _, out _), 0, "from below: the back face is not hit");
            rig.CheckEqual(Trace([500, 0, 50], [500, 0, -50], 1, out _, out _), 0, "beside the terrain: no hit");
            rig.CheckEqual(Trace([0, 0, 50], [0, 0, 10], 1, out _, out _), 0, "above, not reaching it: no hit");
            rig.CheckEqual(Trace([0, 0, 50], [0, 0, -50], 2, out _, out _), 0, "a mask without the material's contents: no hit");
            rig.CheckEqual(Trace([0, 0, 50], [0, 0, -50], 4, out _, out _), 0, "a mask without the leaf's terrain contents: no hit");
            int Capsule(float[] a, float[] b, float radius, float offset, uint mask, out float fraction, out uint contents) =>
                g.CM_SightTraceCapsuleLeafForTest(leaf, a, b, radius, offset, mask, out fraction, out contents);
            foreach (float[] xy in new[] { new float[] { 50, -50 }, new float[] { -50, 50 } })
            {
                rig.CheckEqual(Capsule([xy[0], xy[1], 50], [xy[0], xy[1], -50], 15, 21, 1,
                    out float fraction, out uint contents), numBrushes + 1, "capsule terrain face hit");
                rig.Check(fraction == 0.13875f, $"capsule face includes radius, vertical offset and source epsilon: {fraction}");
                rig.CheckEqual((int)contents, 1, "capsule terrain material contents");
            }
            rig.CheckEqual(Capsule([50, -50, -50], [50, -50, 50], 15, 21, 1, out _, out _), 0,
                "capsule does not hit terrain back face");
            rig.CheckEqual(Capsule([500, 0, 50], [500, 0, -50], 15, 21, 1, out _, out _), 0,
                "capsule outside terrain bounds");
            rig.CheckEqual(Capsule([50, -50, 50], [50, -50, -50], 15, 21, 2, out _, out _), 0,
                "capsule respects terrain material mask");
            rig.CheckEqual(Capsule([50, -50, 30], [50, -50, -50], 15, 21, 1, out float overlap, out _),
                numBrushes + 1, "capsule starts overlapping terrain face");
            rig.Check(overlap == 0f, "capsule initial overlap fraction is zero");
        }
        finally
        {
            for (int i = 0; i < savedAt.Length; ++i)
                W32(savedAt[i], saved[i]);
            m.Unmap(Base);
        }
    }

    /// <summary>TEST DOUBLE: records the arguments the damage / killed callbacks are started with and drops them.</summary>
    sealed class RecordingRunner(T6HudRig rig) : IServerScriptRunner
    {
        public readonly List<string> Calls = [];

        public void ExecThreadAndFree(T6ServerGame game, uint handle) { }
        public void ExecEntThreadAndFree(T6ServerGame game, int entnum, uint handle) { }

        public void ExecEntThreadAndFree(T6ServerGame game, int entnum, uint handle, uint paramcount)
        {
            scrVmPub_t vm = game.inst.gScrVmPub;
            var values = new List<string>();
            for (uint i = 0; i < paramcount; ++i)
                values.Add(System.Text.RegularExpressions.Regex.Replace(rig.Format(game.inst.vmValues[vm.top - i]), @"^object\d+$", "object"));
            Calls.Add($"handle {handle} ent {entnum} args {string.Join(" | ", values)}");
            new NoServerScriptRunner().ExecEntThreadAndFree(game, entnum, handle, paramcount);
        }
    }
}
