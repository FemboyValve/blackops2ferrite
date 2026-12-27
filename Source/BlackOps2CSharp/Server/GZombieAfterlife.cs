using T6.Content.Gsc;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // The Zombies server's player afterlife and gravity methods. t6mp's tables point all four names at the shared empty stub
    // 00909e90. The Zombies server gives each its own handler. GscBuiltins.SelectProductMethod hands the linker these keys
    // (the CoDMPServer addresses of the retail handlers) in a Zombies session, so the MP stub stays shared and empty.
    internal const uint EnableAfterlifeHandler = 0x0058a7e0;
    internal const uint DisableAfterlifeHandler = 0x0058a890;
    internal const uint SetPlayerGravityHandler = 0x005ec490;
    internal const uint ClearPlayerGravityHandler = 0x005ec540;

    void RegisterZombieAfterlifeMethods()
    {
        // ===== server 0058a7e0: PlayerCmd_EnableAfterlife / 0058a890: PlayerCmd_DisableAfterlife =====
        // Zombies only: ps.otherFlags bit 0x20. PM_AirMove then takes bg_gravity * 0.3 and PmoveSingle keeps the unsnapped
        // velocity (T6PmoveAir / T6PmoveSingle); the client shows the afterlife HUD from the same bit.
        Method(EnableAfterlifeHandler, (g, e) => g.SetAfterlife(e, true));
        Method(DisableAfterlifeHandler, (g, e) => g.SetAfterlife(e, false));
        // ===== server 005ec490: Scr_SetPlayerGravity / 005ec540: Scr_ClearPlayerGravity =====
        // Zombies only: the integer override ClientThink copies into ps.gravity (g_pmove[clientNum]). A non-entity is the
        // object error "not an entity"; an entity without a client is ignored.
        Method(SetPlayerGravityHandler, (g, e) =>
        {
            if ((g.SessionModeStateForPmove & 0x10) == 0) return;
            if (e.classnum != 0) { GscVm.Scr_ObjectError(g.inst, "not an entity"); return; }
            int gravity = GscVm.Scr_GetInt(g.inst, 0);                                         // 005ec4f9
            uint client = g.mem.U32(T6GameMemory.Ent(e.entnum) + GE.client);
            if (client == 0) return;
            T6Pmove pm = g.g_pmove[g.mem.I32(client + GL.playerState_s.clientNum)];
            pm.HasGravityOverride = true;                                                       // 005ec51b
            pm.GravityOverride = gravity;                                                       // 005ec522
        });
        Method(ClearPlayerGravityHandler, (g, e) =>
        {
            if ((g.SessionModeStateForPmove & 0x10) == 0) return;
            if (e.classnum != 0) { GscVm.Scr_ObjectError(g.inst, "not an entity"); return; }
            uint client = g.mem.U32(T6GameMemory.Ent(e.entnum) + GE.client);
            if (client == 0) return;
            g.g_pmove[g.mem.I32(client + GL.playerState_s.clientNum)].HasGravityOverride = false;
        });
    }

    void SetAfterlife(scr_entref_t entref, bool enabled)
    {
        if ((SessionModeStateForPmove & 0x10) == 0) return;
        uint ent = PlayerOfEntref(entref);
        if (ent == 0) return;
        uint client = mem.U32(ent + GE.client);
        if (client == 0) return;
        ref uint flags = ref mem.U32(client + GL.playerState_s.otherFlags);
        flags = enabled ? flags | 0x20 : flags & ~0x20u;
    }

    [HudSuite("zombies-afterlife-methods")]
    static void ZombieAfterlifeMethodsRegression(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var g = rig.Game;
        static T6HudRig.EntityArg Player(int n) => new(n);
        rig.ConnectPlayer(0, 1);
        rig.SetModes(0x10, 0);
        foreach (var (name, handler) in new[] { ("enableafterlife", EnableAfterlifeHandler), ("disableafterlife", DisableAfterlifeHandler),
                     ("setplayergravity", SetPlayerGravityHandler), ("clearplayergravity", ClearPlayerGravityHandler) })
        {
            string n = name;
            int type = 0, min = 0, max = 0;
            rig.CheckEqual(GscBuiltins.Scr_GetMethod(g.inst, ref n, ref type, ref min, ref max), handler, $"the Zombies server links {name} to its own handler");
            n = name;
            rig.CheckEqual(GscBuiltins.Scr_GetMethod(ref n, ref type, ref min, ref max), 0x00909e90u, $"the MP table keeps {name} on the shared stub");
        }
        uint client = g.mem.U32(T6GameMemory.Ent(0) + GE.client);
        rig.Check(client != 0, "player 0 has a client");
        ref uint flags = ref g.mem.U32(client + GL.playerState_s.otherFlags);
        flags = 0x41;
        rig.CheckResult(rig.CallMethod(EnableAfterlifeHandler, Player(0)), "none", "enableafterlife");
        rig.CheckEqual(flags, 0x61u, "enableafterlife sets otherFlags 0x20 in Zombies");
        rig.CallMethod(DisableAfterlifeHandler, Player(0));
        rig.CheckEqual(flags, 0x41u, "disableafterlife clears it");
        int clientNum = g.mem.I32(client + GL.playerState_s.clientNum);
        rig.CheckResult(rig.CallMethod(SetPlayerGravityHandler, Player(0), 400), "none", "setplayergravity(400)");
        rig.Check(g.g_pmove[clientNum].HasGravityOverride && g.g_pmove[clientNum].GravityOverride == 400, "setplayergravity stores the override");
        rig.CallMethod(ClearPlayerGravityHandler, Player(0));
        rig.Check(!g.g_pmove[clientNum].HasGravityOverride, "clearplayergravity drops it");
        rig.SetModes(0, 0);
        rig.CallMethod(EnableAfterlifeHandler, Player(0));
        rig.CheckEqual(flags, 0x41u, "outside Zombies the handler does nothing");
        flags = 0;
    }
}
