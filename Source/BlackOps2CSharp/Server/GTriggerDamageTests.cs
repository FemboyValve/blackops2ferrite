using System.Numerics;

namespace T6.Game;

internal static class GTriggerDamageTests
{
    const uint Threshold = 0x22c, Accumulate = 0x230;

    // The server image's Respond_trigger_damage (005fef10) as its one boolean expression: the oracle of the client body's
    // branch chain (t6mp 0043ea10).
    static bool ServerRespond(uint f, int m) =>
        ((f & 1) == 0 || m != 1) && ((f & 2) == 0 || m != 2) && ((f & 4) == 0 || m < 3 || 6 < m) &&
        ((f & 8) == 0 || m < 3 || (6 < m && m != 0xf)) && ((f & 0x10) == 0 || (m != 4 && m != 6)) &&
        ((f & 0x20) == 0 || m != 7) && ((f & 0x100) == 0 || (m != 0 && (m < 10 || 0xe < m)));

    static int Pending(T6ServerGame g) => g.LevelI32(GL.level_locals_t.pendingTriggerListSize);

    static (int Ent, int Other) LastPending(T6ServerGame g)
    {
        uint entry = T6GameMemory.Level(GL.level_locals_t.pendingTriggerList) + (uint)((Pending(g) - 1) * 12);
        return (g.mem.U16(entry), g.mem.U16(entry + 2));
    }

    [HudSuite("trigger-damage")]
    static void TriggerDamage(T6HudRig rig)
    {
        var g = rig.Game;
        g.EnsureWorldSectorsMapped();
        using var isolate = rig.Isolate();
        g.CM_ClearWorldSectors([-4096, -4096, -4096], [4096, 4096, 4096]);

        for (uint flags = 0; flags < 0x200; ++flags)
        {
            for (int mod = -1; mod <= 20; ++mod)
            {
                if (T6ServerGame.Respond_trigger_damage((int)flags, mod) != ServerRespond(flags, mod))
                {
                    rig.Check(false, $"Respond_trigger_damage(spawnflags 0x{flags:x}, mod {mod})");
                    return;
                }
            }
        }
        rig.Check(true, "Respond_trigger_damage agrees with the server image's expression for every spawnflags / means of death");

        // ---- script spawn: spawn("trigger_damage", origin, spawnflags, radius, height) ----
        var usage = rig.CallFn(0x00848190, "trigger_damage", new T6HudRig.VectorArg(0, 0, 0), 0);
        rig.Check(usage.Failed && usage.Error!.Contains("USAGE: spawn( \"trigger_damage\"", StringComparison.Ordinal), $"too few parameters is the usage error ({usage})");

        int number = g.level_num_entities;
        var spawned = rig.CallFn(0x00848190, "trigger_damage", new T6HudRig.VectorArg(100, 200, 300), 0, 32f, 64f);
        rig.Check(!spawned.Failed && spawned.Pushed == 1, $"script spawn ({spawned})");
        uint trig = T6GameMemory.Ent(number);
        rig.Check(g.mem.F32(trig + GE.r_mins) == -32 && g.mem.F32(trig + GE.r_mins + 4) == -32 && g.mem.F32(trig + GE.r_mins + 8) == 0 &&
            g.mem.F32(trig + GE.r_maxs) == 32 && g.mem.F32(trig + GE.r_maxs + 4) == 32 && g.mem.F32(trig + GE.r_maxs + 8) == 64, "script spawn: the cylinder's bounds");
        rig.CheckEqual(g.mem.I32(trig + GE.health), 32000, "script spawn: health 32000");
        rig.CheckEqual((int)g.mem.U8(trig + GE.takedamage), 1, "script spawn: takes damage");
        rig.CheckEqual((int)g.mem.U8(trig + GE.handler), 7, "script spawn: handler 7");
        rig.CheckEqual((int)g.mem.U8(trig + GE.r_svFlags), 0x21, "script spawn: svFlags 0x21");
        rig.CheckEqual(g.mem.U32(trig + GE.r_contents), 0x405c0008u, "script spawn: contents");
        rig.CheckEqual(g.mem.I32(trig + GE.s_eFlags) & 0x21, 0x21, "script spawn: eFlags 1 | 0x20 (no model)");
        rig.CheckEqual(g.mem.I32(trig + Threshold), 0, "script spawn: no threshold");
        rig.CheckEqual(g.mem.I32(trig + Accumulate), 0, "script spawn: no accumulate");
        rig.Check(g.mem.U8(trig + GE.r_linked) == 1 && g.SV_AreaEntities([99, 199, 299], [101, 201, 301], 0x400000).Contains(number), "script spawn: linked into the world sectors");

        int activatorNumber = g.level_num_entities;
        rig.CallFn(0x00848190, "script_origin", new T6HudRig.VectorArg(0, 0, 0));
        uint activator = T6GameMemory.Ent(activatorNumber);

        // ---- the segment test (G_CheckHitTriggerDamage 006e5fc0) ----
        Vector3 through0 = new(0, 200, 330), through1 = new(200, 200, 330), beside0 = new(0, 300, 330), beside1 = new(200, 300, 330);
        int before = Pending(g);
        g.TriggerDamageSegment(activator, beside0, beside1, 40, T6ServerGame.Mod.RifleBullet, 0);
        rig.CheckEqual(Pending(g), before, "a segment beside the trigger queues nothing");
        g.TriggerDamageSegment(activator, new(0, 200, 400), new(200, 200, 400), 40, T6ServerGame.Mod.RifleBullet, 0);
        rig.CheckEqual(Pending(g), before, "a segment above the trigger queues nothing");
        g.TriggerDamageSegment(activator, through0, through1, 40, T6ServerGame.Mod.RifleBullet, 0);
        rig.CheckEqual(Pending(g), before + 1, "a segment through the trigger queues its trigger notify");
        if (Pending(g) == before + 1)
            rig.CheckEqual(LastPending(g), (number, activatorNumber), "the queued notify names the trigger and the activator");
        rig.CheckEqual(g.mem.I32(trig + GE.health), 32000, "an activation restores the health");

        // the grenade variant (G_GrenadeTouchTriggerDamage 006a0420) only takes triggers with flags 0x4000
        before = Pending(g);
        g.TriggerDamageSegment(activator, through0, through1, 40, T6ServerGame.Mod.Grenade, 0x4000);
        rig.CheckEqual(Pending(g), before, "grenade touch: a trigger without flags 0x4000 is skipped");
        g.mem.I32(trig + GE.flags) |= 0x4000;
        g.TriggerDamageSegment(activator, through0, through1, 40, T6ServerGame.Mod.Grenade, 0x4000);
        rig.CheckEqual(Pending(g), before + 1, "grenade touch: a trigger with flags 0x4000 is activated");

        // the means-of-death filter
        before = Pending(g);
        g.mem.I32(trig + GE.spawnflags) = 2;
        g.TriggerDamageSegment(activator, through0, through1, 40, T6ServerGame.Mod.RifleBullet, 0);
        rig.CheckEqual(Pending(g), before, "spawnflags 2 ignores rifle bullets");
        g.TriggerDamageSegment(activator, through0, through1, 40, T6ServerGame.Mod.PistolBullet, 0);
        rig.CheckEqual(Pending(g), before + 1, "spawnflags 2 takes pistol bullets");
        g.mem.I32(trig + GE.spawnflags) = 0;

        // threshold: one hit's damage
        before = Pending(g);
        g.mem.I32(trig + Threshold) = 50;
        g.TriggerDamageSegment(activator, through0, through1, 49, T6ServerGame.Mod.RifleBullet, 0);
        rig.CheckEqual(Pending(g), before, "a hit below the threshold does nothing");
        rig.CheckEqual(g.mem.I32(trig + GE.health), 32000, "a hit below the threshold leaves the health");
        g.TriggerDamageSegment(activator, through0, through1, 50, T6ServerGame.Mod.RifleBullet, 0);
        rig.CheckEqual(Pending(g), before + 1, "a hit at the threshold activates");
        g.mem.I32(trig + Threshold) = 0;

        // accumulate: damage summed until it reaches the amount
        before = Pending(g);
        g.mem.I32(trig + Accumulate) = 100;
        g.TriggerDamageSegment(activator, through0, through1, 40, T6ServerGame.Mod.RifleBullet, 0);
        rig.CheckEqual((Pending(g), g.mem.I32(trig + GE.health)), (before, 31960), "accumulate: 40 of 100");
        g.TriggerDamageSegment(activator, through0, through1, 40, T6ServerGame.Mod.RifleBullet, 0);
        rig.CheckEqual((Pending(g), g.mem.I32(trig + GE.health)), (before, 31920), "accumulate: 80 of 100");
        g.TriggerDamageSegment(activator, through0, through1, 40, T6ServerGame.Mod.RifleBullet, 0);
        rig.CheckEqual((Pending(g), g.mem.I32(trig + GE.health)), (before + 1, 32000), "accumulate: 120 of 100 activates and resets");
        g.mem.I32(trig + Accumulate) = 0;

        g.TestSetupWeaponDef();
        // ---- G_Damage: the health is left alone, the pain handler (entityHandlers[7].pain 005554d0) activates ----
        before = Pending(g);
        g.G_Damage(trig, 0, activator, [1f, 0f, 0f], null, 30, 0, T6ServerGame.Mod.RifleBullet, 0xff, 2, 0, 0, 0, 0);
        rig.CheckEqual((Pending(g), g.mem.I32(trig + GE.health)), (before + 1, 32000), "G_Damage: the pain handler activates the trigger");
        g.mem.I32(trig + GE.spawnflags) = 2;
        g.G_Damage(trig, 0, activator, [1f, 0f, 0f], null, 30, 0, T6ServerGame.Mod.RifleBullet, 0xff, 2, 0, 0, 0, 0);
        rig.CheckEqual(Pending(g), before + 1, "G_Damage: the pain handler honours the means-of-death filter");
        g.mem.I32(trig + GE.spawnflags) = 0;

        // ---- useby: entityHandlers[7].use (00575740), accumulate + 1 with the means of death -1: no trigger notify queued by it ----
        before = Pending(g);
        g.mem.I32(trig + Accumulate) = 100;
        g.mem.I32(trig + GE.health) = 31990;
        var used = rig.CallMethod(0x008497e0, new T6HudRig.EntityArg(number), new T6HudRig.EntityArg(activatorNumber));
        rig.Check(!used.Failed, $"useby ({used})");
        rig.CheckEqual((Pending(g), g.mem.I32(trig + GE.health)), (before, 32000), "useby: accumulate + 1 always completes the accumulation, without a queued notify");
        g.mem.I32(trig + Accumulate) = 0;

        // ---- "wait" <= 0 (spawnflags 0x200): codescripts/delete runs on the trigger at its activation ----
        // (the hud rig loads no codescripts: the runner records the thread the game starts)
        var runner = new DeleteRecorder();
        IServerScriptRunner saved = g.Scripts;
        g.Scripts = runner;
        try
        {
            g.mem.I32(trig + GE.spawnflags) = 0x200;
            g.TriggerDamageSegment(activator, beside0, beside1, 40, T6ServerGame.Mod.RifleBullet, 0);
            rig.CheckEqual(runner.Calls.Count, 0, "spawnflags 0x200: no delete without an activation");
            g.TriggerDamageSegment(activator, through0, through1, 40, T6ServerGame.Mod.RifleBullet, 0);
            rig.CheckEqual(string.Join(",", runner.Calls), $"{number}:{g.g_scr_data.delete_}", "spawnflags 0x200: the activation runs codescripts/delete on the trigger");
            runner.Calls.Clear();
            var usedDelete = rig.CallMethod(0x008497e0, new T6HudRig.EntityArg(number), new T6HudRig.EntityArg(activatorNumber));
            rig.Check(!usedDelete.Failed && string.Join(",", runner.Calls) == $"{number}:{g.g_scr_data.delete_}", "spawnflags 0x200: useby runs codescripts/delete on the trigger");
        }
        finally { g.Scripts = saved; }

        // ---- map spawn (SP_trigger_damage with spawn vars): the brush trigger with its keys ----
        // (G_ParseEntityFields' part, the brush model index and the spawnflags, is set by hand: see TestSpawnFunction)
        uint map = g.TestSpawnFunction("trigger_damage", e => { g.mem.I16(e + (uint)(GL.gentity_t.s + GL.entityState_s.index)) = 1; g.mem.I32(e + GE.spawnflags) = 4; },
            ("classname", "trigger_damage"), ("model", "*1"), ("accumulate", "250"), ("threshold", "20"), ("wait", "-1"), ("spawnflags", "4"));
        rig.Check(map != 0 && g.mem.U8(map + GE.r_inuse) != 0, "map spawn: an entity stays");
        if (map != 0 && g.mem.U8(map + GE.r_inuse) != 0)
        {
            rig.CheckEqual((g.mem.I32(map + Accumulate), g.mem.I32(map + Threshold)), (250, 20), "map spawn: accumulate and threshold keys");
            rig.CheckEqual(g.mem.I32(map + GE.spawnflags), 0x204, "map spawn: wait <= 0 sets spawnflags 0x200");
            rig.CheckEqual((g.mem.I32(map + GE.health), (int)g.mem.U8(map + GE.takedamage), (int)g.mem.U8(map + GE.handler)), (32000, 1, 7), "map spawn: health, takedamage, handler");
            rig.CheckEqual((g.mem.U32(map + GE.r_contents), (int)g.mem.U8(map + GE.r_svFlags), (int)g.mem.U8(map + GE.r_linked)), (0x405c0008u, 1, 1), "map spawn: InitTrigger's contents and svFlags, linked");
            rig.CheckEqual((int)g.mem.U8(map + (uint)(GL.gentity_t.r + GL.entityShared_t.bmodel)), 1, "map spawn: a brush model");
        }
        uint nowait = g.TestSpawnFunction("trigger_damage", e => g.mem.I16(e + (uint)(GL.gentity_t.s + GL.entityState_s.index)) = 1,
            ("classname", "trigger_damage"), ("model", "*1"), ("wait", "2"));
        rig.Check(nowait != 0 && (g.mem.I32(nowait + GE.spawnflags) & 0x200) == 0, "map spawn: a positive wait leaves spawnflags");
    }

    /// <summary>TEST DOUBLE: records the entity threads the game starts (entity number : script handle) and runs nothing.</summary>
    sealed class DeleteRecorder : IServerScriptRunner
    {
        public readonly List<string> Calls = [];
        public void ExecThreadAndFree(T6ServerGame game, uint handle) { }
        public void ExecEntThreadAndFree(T6ServerGame game, int entnum, uint handle) => Calls.Add($"{entnum}:{handle}");
        public void ExecEntThreadAndFree(T6ServerGame game, int entnum, uint handle, uint paramcount) { }
    }
}
