using T6.Content.Loader;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    /// <summary>
    /// TEST SEAM: one map entity through G_CallSpawn, as G_SpawnEntitiesFromString hands it over: the key / value pairs become
    /// level.spawnVar (valid), then the set is invalidated again as the end of the entity string leaves it. Returns the
    /// entity G_CallSpawn returned (0: none). Every key must be an entity field (see <see cref="TestSpawnFunction"/>).
    /// </summary>
    internal uint TestSpawnMapEntity(params (string Key, string Value)[] vars)
    {
        TestSetSpawnVars(vars);
        try
        {
            return G_CallSpawn();
        }
        finally
        {
            TestClearSpawnVars();
        }
    }

    /// <summary>
    /// TEST SEAM: a class's spawn function on a new entity with the given spawn vars, without G_ParseEntityFields (the hud rig has
    /// no script field table for the keys that are no entity field, such as "pl#" or "accumulate"): the test sets the entity
    /// fields the function reads itself through <paramref name="prepare"/>.
    /// </summary>
    internal uint TestSpawnFunction(string classname, Action<uint>? prepare, params (string Key, string Value)[] vars)
    {
        uint address = G_FindSpawnFunc(classname, s_bspOrDynamicSpawns);
        if (address == 0)
            address = G_FindSpawnFunc(classname, s_bspOnlySpawns);
        TestSetSpawnVars(vars);
        try
        {
            uint ent = G_Spawn();
            sl.Scr_SetString(ref mem.U16(ent + GE.classname), sl.SL_GetString_(Z(classname), 1));
            prepare?.Invoke(ent);
            SpawnFunction(address, classname)(ent);
            return ent;
        }
        finally
        {
            TestClearSpawnVars();
        }
    }

    void TestSetSpawnVars((string Key, string Value)[] vars)
    {
        uint sv = SpawnVarAddress;
        mem.I32(sv + SV_num) = 0;
        mem.I32(sv + SV_numChars) = 0;
        foreach (var (key, value) in vars)
        {
            int n = mem.I32(sv + SV_num);
            mem.U32(sv + SV_vars + (uint)n * 8) = G_AddSpawnVarToken(Z(key)[..^1]);
            mem.U32(sv + SV_vars + (uint)n * 8 + 4) = G_AddSpawnVarToken(Z(value)[..^1]);
            mem.I32(sv + SV_num) = n + 1;
        }
        spawnVarsValid = true;
    }

    void TestClearSpawnVars()
    {
        uint sv = SpawnVarAddress;
        spawnVarsValid = false;
        mem.I32(sv + SV_num) = 0;
        mem.I32(sv + SV_numChars) = 0;
    }

    /// <summary>TEST SEAM: G_RunFrame's per-client block (t6mp 00647234..006472bf) for one client entity.</summary>
    internal void TestRunFrameClient(uint ent) => G_RunFrameClient(ent);

    /// <summary>TEST SEAM: G_SetupWeaponDef (the weapon table; G_Damage names the inflictor's weapon).</summary>
    internal void TestSetupWeaponDef() => G_SetupWeaponDef();
}

internal static class GSpawnMiscTests
{
    static bool InUse(T6ServerGame g, uint ent) => ent != 0 && g.mem.U8(ent + GE.r_inuse) != 0;

    // SP_info_volume (t6mp 0055b1e0): the brush model's bounds, eFlags bit 0, no contents, svFlags 1, linked.
    [HudSuite("spawn-info-volume")]
    static void InfoVolume(T6HudRig rig)
    {
        var g = rig.Game;
        using var isolate = rig.Isolate();
        XMemory z = g.Database.Memory;
        LoadedZone zone = g.Database.LevelZone!;
        uint clipMap = ((XAssetEntry[])[.. zone.OfType(XAssetType.ClipMapPvs), .. zone.OfType(XAssetType.ClipMap)])[0].Header;
        rig.Check(z.U32(clipMap + L.clipMap_t.numSubModels) > 1, "the level has a brush submodel to give the volume");
        uint cm = z.U32(clipMap + L.clipMap_t.cmodels) + (uint)L.cmodel_t.Size;
        uint ent = g.TestSpawnMapEntity(("classname", "info_volume"), ("model", "*1"), ("origin", "10 20 30"), ("targetname", "sweep_volume"));
        rig.Check(InUse(g, ent), "info_volume: an entity stays");
        if (!InUse(g, ent))
            return;
        for (uint i = 0; i < 12; i += 4)
        {
            rig.CheckEqual(g.mem.U32(ent + GE.r_mins + i), z.U32(cm + L.cmodel_t.mins + i), $"info_volume: mins[{i / 4}] is the brush model's");
            rig.CheckEqual(g.mem.U32(ent + GE.r_maxs + i), z.U32(cm + L.cmodel_t.maxs + i), $"info_volume: maxs[{i / 4}] is the brush model's");
        }
        rig.CheckEqual(g.mem.I32(ent + GE.s_eFlags) & 1, 1, "info_volume: eFlags bit 0");
        rig.CheckEqual(g.mem.I32(ent + GE.r_contents), 0, "info_volume: no contents");
        rig.CheckEqual((int)g.mem.U8(ent + GE.r_svFlags), 1, "info_volume: svFlags 1");
        rig.CheckEqual((int)g.mem.U8(ent + GE.r_linked), 1, "info_volume: linked");
        rig.CheckEqual((int)g.mem.U8(ent + GE.handler), 0, "info_volume: no handler");
        rig.CheckEqual(g.mem.F32(ent + GE.r_currentOrigin + 4), 20f, "info_volume: the origin field");
    }

    // SP_light (t6mp 005690d0): only a light with "pl#" and spawnflags bit 0x10 stays; it mirrors its compiled primary light.
    [HudSuite("spawn-light")]
    static void Light(T6HudRig rig)
    {
        var g = rig.Game;
        using var isolate = rig.Isolate();
        XMemory z = g.Database.Memory;
        uint world = g.Database.LevelZone!.OfType(XAssetType.ComWorld).First().Header;
        int count = (int)z.U32(world + L.ComWorld.primaryLightCount);
        rig.Check(count > 2, $"the level has compiled primary lights ({count})");
        if (count <= 2)
            return;

        uint none = g.TestSpawnFunction("light", null, ("classname", "light"), ("origin", "1 2 3"));
        rig.Check(!InUse(g, none), "light without pl#: freed");
        uint plain = g.TestSpawnFunction("light", null, ("classname", "light"), ("pl#", "2"), ("spawnflags", "0"));
        rig.Check(!InUse(g, plain), "light with spawnflags 0: freed");
        uint other = g.TestSpawnFunction("light", null, ("classname", "light"), ("pl#", "2"), ("spawnflags", "1"));
        rig.Check(!InUse(g, other), "light without spawnflags bit 0x10: freed");

        for (int index = 2; index < Math.Min(count, 6); ++index)
        {
            uint light = z.U32(world + L.ComWorld.primaryLights) + (uint)index * L.ComPrimaryLight.Size;
            uint ent = g.TestSpawnFunction("light", null, ("classname", "light"), ("pl#", index.ToString()), ("spawnflags", "17"));
            rig.Check(InUse(g, ent), $"light {index}: an entity stays");
            if (!InUse(g, ent))
                continue;
            float r = z.F32(light + L.ComPrimaryLight.color), gr = z.F32(light + L.ComPrimaryLight.color + 4), b = z.F32(light + L.ComPrimaryLight.color + 8);
            float max = MathF.Max(r, MathF.Max(gr, b));
            uint u = ent + (uint)(GL.gentity_t.s + GL.entityState_s.lerp + GL.LerpEntityState.u);
            rig.CheckEqual((int)g.mem.I16(ent + (uint)(GL.gentity_t.s + GL.entityState_s.index)), index, $"light {index}: s.index");
            rig.CheckEqual((int)g.mem.U16(ent + GE.s_eType), 10, $"light {index}: eType ET_PRIMARY_LIGHT");
            rig.CheckEqual((int)g.mem.U8(ent + GE.handler), 0x17, $"light {index}: handler 0x17");
            rig.CheckEqual(g.mem.I32(ent + GE.flags) & 0x1000, 0x1000, $"light {index}: flags 0x1000");
            rig.CheckEqual(g.mem.F32(u + 4), max, $"light {index}: the intensity is the largest colour channel");
            if (max != 0f)
            {
                rig.Check(Math.Abs(g.mem.U8(u) - r / max * 255f) <= 0.5f && Math.Abs(g.mem.U8(u + 1) - gr / max * 255f) <= 0.5f &&
                    Math.Abs(g.mem.U8(u + 2) - b / max * 255f) <= 0.5f, $"light {index}: the packed colour is the normalised colour");
                rig.Check(g.mem.U8(u) == 255 || g.mem.U8(u + 1) == 255 || g.mem.U8(u + 2) == 255, $"light {index}: one packed channel is full");
            }
            else
                rig.Check(g.mem.U8(u) == 255 && g.mem.U8(u + 1) == 255 && g.mem.U8(u + 2) == 255, $"light {index}: a black light packs white");
            rig.CheckEqual(g.mem.U8(u + 3), z.U8(light + L.ComPrimaryLight.exponent), $"light {index}: exponent");
            rig.CheckEqual(g.mem.U32(u + 8), z.U32(light + L.ComPrimaryLight.radius), $"light {index}: radius");
            rig.CheckEqual(g.mem.U32(u + 0xc), z.U32(light + L.ComPrimaryLight.cosHalfFovOuter), $"light {index}: cosHalfFovOuter");
            rig.CheckEqual(g.mem.U32(u + 0x10), z.U32(light + L.ComPrimaryLight.cosHalfFovInner), $"light {index}: cosHalfFovInner");
            float radius = z.F32(light + L.ComPrimaryLight.radius);
            for (uint i = 0; i < 12; i += 4)
            {
                rig.CheckEqual(g.mem.U32(ent + GE.r_currentOrigin + i), z.U32(light + L.ComPrimaryLight.origin + i), $"light {index}: origin[{i / 4}]");
                rig.CheckEqual(g.mem.F32(ent + GE.r_mins + i), -radius, $"light {index}: mins[{i / 4}]");
                rig.CheckEqual(g.mem.F32(ent + GE.r_maxs + i), radius, $"light {index}: maxs[{i / 4}]");
            }
            // The angles are vectoangles(-dir): forward of the angles points against the compiled direction.
            T6View.AngleVectors(new System.Numerics.Vector3(g.mem.F32(ent + GE.r_currentAngles), g.mem.F32(ent + GE.r_currentAngles + 4), g.mem.F32(ent + GE.r_currentAngles + 8)),
                out var forward, out _, out _);
            var dir = new System.Numerics.Vector3(z.F32(light + L.ComPrimaryLight.dir), z.F32(light + L.ComPrimaryLight.dir + 4), z.F32(light + L.ComPrimaryLight.dir + 8));
            if (dir.LengthSquared() > 0.5f)
                rig.Check(System.Numerics.Vector3.Dot(forward, -dir) > 0.999f, $"light {index}: the angles face against the light's direction ({forward} vs {-dir})");
            rig.CheckEqual((int)g.mem.U8(ent + GE.r_linked), 1, $"light {index}: linked");
        }
    }

    // G_RunFrame's per-client block starts with G_DoTouchTriggers (t6mp 00647245): a player standing in a trigger touches it
    // every frame. And SV_SetBrushModel (0068ca10) links the entity (0068cb97), which is the only link a trigger_hurt gets.
    // Without the two a trigger_hurt never hurt anyone (mp_bridge: a bot fell through the kill triggers for a minute).
    [HudSuite("client-touch-triggers")]
    static void ClientTouchTriggers(T6HudRig rig)
    {
        var g = rig.Game;
        g.EnsureWorldSectorsMapped();
        using var isolate = rig.Isolate();
        g.CM_ClearWorldSectors([-65536, -65536, -65536], [65536, 65536, 65536]);

        uint hurt = g.TestSpawnFunction("trigger_hurt", e => g.mem.I16(e + (uint)(GL.gentity_t.s + GL.entityState_s.index)) = 1, ("classname", "trigger_hurt"), ("model", "*1"));
        rig.Check(InUse(g, hurt), "trigger_hurt: an entity stays");
        rig.CheckEqual(((int)g.mem.U8(hurt + GE.r_linked), (int)g.mem.U8(hurt + GE.handler), g.mem.I32(hurt + (uint)GL.gentity_t.damage), g.mem.U32(hurt + GE.r_contents)),
            (1, 6, 5, 0x405c0008u), "trigger_hurt: linked by SV_SetBrushModel, handler 6, damage 5, contents");
        uint absmin = hurt + (uint)(GL.gentity_t.r + GL.entityShared_t.absmin), absmax = hurt + (uint)(GL.gentity_t.r + GL.entityShared_t.absmax);
        rig.Check(g.mem.F32(absmax) > g.mem.F32(absmin) && g.mem.F32(absmax + 8) > g.mem.F32(absmin + 8), "trigger_hurt: its absolute bounds are set");
        g.G_FreeEntity(hurt);

        // A script trigger_radius around a connected player: the per-client block touches it.
        int number = g.level_num_entities;
        rig.Check(!rig.CallFn(0x00848190, "trigger_radius", new T6HudRig.VectorArg(1000, 2000, 3000), 0, 64f, 96f).Failed, "the script spawns a trigger_radius");
        uint trigger = T6GameMemory.Ent(number);
        rig.ConnectPlayer(0, 1);
        uint player = T6GameMemory.Ent(0), client = T6GameMemory.Client(0);
        float[] origin = [1000, 2000, 3010], mins = [-15, -15, 0], maxs = [15, 15, 70];
        for (int i = 0; i < 3; ++i)
        {
            g.mem.F32(client + GL.playerState_s.origin + (uint)i * 4) = origin[i];
            g.mem.F32(player + GE.r_currentOrigin + (uint)i * 4) = origin[i];
            g.mem.F32(player + GE.r_mins + (uint)i * 4) = mins[i];
            g.mem.F32(player + GE.r_maxs + (uint)i * 4) = maxs[i];
        }
        g.mem.I32(player + GE.r_contents) = 0x2000000;
        g.mem.U32(player + GL.gentity_t.sentient) = T6GameMemory.SentientsAddress;              // a player has a sentient: the touch mask 0x40000000 family (005a152b)
        g.TestLinkEntity(player);
        g.TestSetupWeaponDef();                                                                 // the block also runs G_UpdateWeapons
        var touches = new List<(uint Touch, int Self, int Other)>();
        g.TouchTestHook = (touch, self, other) => touches.Add((touch, T6GameMemory.EntNum(self), T6GameMemory.EntNum(other)));
        try
        {
            g.TestRunFrameClient(player);
            rig.Check(touches.SequenceEqual([(0x006b07c0u, number, 0)]), $"the per-client block touches the trigger (Touch_Multi): {string.Join(", ", touches)}");
            touches.Clear();
            g.mem.I32(client + GL.playerState_s.pm_type) = 4;                                   // a spectator touches nothing (005a1479)
            g.TestRunFrameClient(player);
            rig.CheckEqual(touches.Count, 0, "pm_type 4 touches nothing");
            g.mem.I32(client + GL.playerState_s.pm_type) = 0;
            g.mem.F32(client + GL.playerState_s.origin) = 1500;                                  // out of the cylinder
            g.mem.F32(player + GE.r_currentOrigin) = 1500;
            g.TestLinkEntity(player);
            g.TestRunFrameClient(player);
            rig.CheckEqual(touches.Count, 0, "a player outside the trigger touches nothing");
        }
        finally { g.TouchTestHook = null; }
        _ = trigger;
    }
}
