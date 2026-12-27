using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// hud suite "messages": the game-message and client-HUD builtins against t6mp: the server commands they queue (letters
// and formats read from the disassembly), the configstrings and the level state they write.
// ============================================================================

internal static class GHudMessagesTests
{
    [HudSuite("obituary")]
    static void Obituary(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        T6ServerGame g = rig.Game;
        rig.ConnectPlayer(0, 1);
        rig.ConnectPlayer(1, 2);
        rig.ConnectPlayer(2, 1);
        typeof(T6ServerGame).GetMethod("G_SetupWeaponDef", System.Reflection.BindingFlags.NonPublic |
            System.Reflection.BindingFlags.Instance)!.Invoke(g, null);
        uint weapon = g.G_GetWeaponForFullName("defaultweapon_mp");
        // The unchanged client selector independently confirms these MOD cases;
        // this fixture additionally exercises the actual VM and entity allocation.
        foreach (var (mod, icon) in new[] { ("MOD_UNKNOWN", true), ("MOD_MELEE", false),
            ("MOD_IMPACT", false), ("MOD_HEAD_SHOT", false), ("MOD_SUICIDE", false),
            ("MOD_FALLING", false), ("MOD_CRUSH", false), ("MOD_TRIGGER_HURT", true) })
        {
            int before = g.level_num_entities;
            rig.CheckResult(rig.CallFn(0x0084c8d0, new T6HudRig.EntityArg(0), new T6HudRig.EntityArg(1),
                "defaultweapon_mp", mod), "none", "obituary builtin executes");
            uint temp = T6GameMemory.Ent(before);
            rig.CheckEqual(g.mem.U16(temp + GE.s_eType), (ushort)0x8b, "obituary event entity type");
            rig.CheckEqual(g.mem.U16(temp + (uint)GL.entityState_s.otherEntityNum), (ushort)0, "obituary victim");
            rig.CheckEqual(g.mem.U16(temp + (uint)GL.entityState_s.attackerEntityNum), (ushort)1, "obituary attacker");
            rig.CheckEqual(g.mem.U8(temp + GE.r_svFlags), (byte)8, "obituary broadcasts");
            rig.CheckEqual(g.mem.U8(temp + (uint)GL.entityState_s.weaponModel), icon ? (byte)1 : (byte)0, "obituary icon discriminator");
            if (icon) rig.CheckEqual(g.mem.U32(temp + (uint)GL.entityState_s.eventParm), weapon, "obituary packed weapon");
            rig.CheckEqual(g.mem.I32(temp + GE.freeAfterEvent), 1, "obituary event expires");
        }
        int reviveBefore = g.level_num_entities;
        rig.CheckResult(rig.CallFn(0x00473d30, new T6HudRig.EntityArg(0)), "none", "revive obituary executes");
        uint revive = T6GameMemory.Ent(reviveBefore);
        rig.CheckEqual(g.mem.U16(revive + GE.s_eType), (ushort)0x8c, "revive event entity type");
        rig.CheckEqual(g.mem.U32(revive + (uint)GL.entityState_s.clientMask), 0xfffffffau,
            "revive visible to same team players zero and two, excludes opposing one");
    }

    static string[] Commands(T6ServerGame g, int client) => [.. g.svs_clients[client].reliableCommands];

    static void Clear(T6ServerGame g)
    {
        foreach (var c in g.svs_clients)
            c.reliableCommands.Clear();
    }

    static void CheckCommands(T6HudRig rig, T6ServerGame g, int client, string[] expected, string what) =>
        rig.CheckEqual(string.Join("|", Commands(g, client)), string.Join("|", expected), what);

    [HudSuite("messages")]
    static void Run(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        rig.ConnectPlayer(0, 1);
        rig.ConnectPlayer(1, 2);
        rig.ConnectPlayer(2, 9);

        // iprintln: plain strings are prefixed by 0x15; every client gets `; "<text>"`.
        Clear(g);
        rig.CheckResult(rig.CallFn(0x0083ccb0, "hello"), "none", "iprintln");
        CheckCommands(rig, g, 0, ["; \"\u0015hello\""], "iprintln queues ; \"text\" on client 0");
        CheckCommands(rig, g, 1, ["; \"\u0015hello\""], "iprintln reaches client 1");
        rig.CheckEqual(Commands(g, 5).Length, 0, "a client slot not connected gets nothing");
        Clear(g);
        rig.CallFn(0x0083cd10, "a", "b");
        CheckCommands(rig, g, 0, ["< \"\u0015a\u0015b\""], "iprintlnbold joins plain strings, each with its 0x15");
        Clear(g);
        rig.CheckResult(rig.CallMethod(0x00826530, new T6HudRig.EntityArg(1), "to you"), "none", "player.iprintln");
        CheckCommands(rig, g, 1, ["; \"\u0015to you\""], "player.iprintln goes to that client");
        rig.CheckEqual(Commands(g, 0).Length, 0, "and not to the others");
        rig.CheckResult(rig.CallMethod(0x00826530, new T6HudRig.EntityArg(100), "x"), "error:entity 100 is not a player",
            "player.iprintln on a non-client");
        rig.CheckResult(rig.CallMethod(0x00826530, new T6HudRig.EntityArg(1, 1), "x"), "error:not an entity", "player.iprintln on a hud elem");
        rig.CheckResult(rig.CallFn(0x0083ccb0, "\u00141"), "error:bad escape character (20) present in string", "escape character");

        // allclientsprint / clientprint / announcement.
        Clear(g);
        rig.CallFn(0x00853a70, "all");
        CheckCommands(rig, g, 0, ["O \"all\""], "allclientsprint");
        Clear(g);
        rig.CallFn(0x00853c50, new T6HudRig.EntityArg(1), "one");
        rig.CheckEqual((Commands(g, 0).Length, Commands(g, 1).Length), (0, 1), "clientprint reaches one client");
        CheckCommands(rig, g, 1, ["O \"one\""], "clientprint text");
        Clear(g);
        rig.CallFn(0x00852210, "ann", 7);
        CheckCommands(rig, g, 0, [") \"\u0015ann\" 7"], "announcement");
        Clear(g);
        rig.CallFn(0x00852270, new T6HudRig.EntityArg(0), "me", 3);
        rig.CheckEqual((Commands(g, 0).Length, Commands(g, 1).Length), (1, 0), "clientannouncement reaches one client");
        CheckCommands(rig, g, 0, [") \"\u0015me\" 3"], "clientannouncement text");

        // The winner key of configstring 0x15.
        rig.CallFn(0x00852110, new T6HudRig.EntityArg(1));
        rig.CheckEqual(g.SV_GetConfigstring(0x15), "\\winner\\2", "setwinningplayer is the entity number + 1");
        rig.CallFn(0x00852190, "axis");
        rig.CheckEqual(g.SV_GetConfigstring(0x15), "\\winner\\-2", "setwinningteam is -team");

        // Team state.
        rig.CallFn(0x00852300, "allies", 42);
        rig.CheckResult(rig.CallFn(0x008522e0, "allies"), "int:42", "getteamscore");
        rig.CallFn(0x00855650, "axis", 1);
        rig.CheckResult(rig.CallFn(0x00855680, "axis"), "int:1", "setteamspyplane / getteamspyplane");
        rig.CallFn(0x008556a0, "axis", 1);
        rig.CheckResult(rig.CallFn(0x008556d0, "axis"), "int:1", "setteamsatellite / getteamsatellite");
        rig.CheckResult(rig.CallFn(0x00855680, "bogus"),
            "error:'bogus' is an illegal team string. Must be allies, axis, team3, team4, team5, team6, team7, team8, none, or spectator.",
            "getteamspyplane(bogus)");

        // Rounds, bomb timers, talk flags.
        rig.CallFn(0x00853700, 3);
        rig.CheckEqual(g.LevelI32(0x2f90), 3, "setroundsplayed");
        rig.CallFn(0x00853670, "A", 100);
        rig.CallFn(0x00853670, "secondary", 200);
        rig.CheckEqual((g.LevelI32(0x2f88), g.LevelI32(0x2f8c)), (100, 200), "setbombtimer A / secondary");
        rig.CheckResult(rig.CallFn(0x00853670, "C", 1), "error:GScr_SetBombTimer: Unknown bomb timer name C", "setbombtimer(C)");
        rig.CallFn(0x00853730, "DeadChatWithTeam", 1);
        rig.CheckEqual(g.LevelI32(0x2ff4), 4, "setmatchtalkflag sets its bit");
        rig.CallFn(0x00853730, "DeadChatWithTeam", 0);
        rig.CheckEqual(g.LevelI32(0x2ff4), 0, "and clears it");
        rig.CheckResult(rig.CallFn(0x00853730, "nope", 1),
            "error:GScr_SetMatchTalkFlag: Couldn't find a matching bit for flag name : nope ", "setmatchtalkflag(nope)");
        rig.CallFn(0x00853720);
        rig.CheckEqual((int)g.mem.U8(T6GameMemory.Level(0x2ff1)), 1, "setinitialplayersconnected");

        // Votes: configstrings 0xf time, 0x10 text, 0x11 yes, 0x12 no.
        rig.CallFn(0x00853ad0, "vote?");
        rig.CheckEqual((g.SV_GetConfigstring(0x10), g.SV_GetConfigstring(0xf)), ("vote?", "0"), "setvotestring");
        rig.CallFn(0x00853b30, 9);
        rig.CheckEqual(g.SV_GetConfigstring(0xf), "9", "setvotetime");
        rig.CallFn(0x00853b90, 4);
        rig.CheckEqual(g.SV_GetConfigstring(0x11), "4", "setvoteyescount");
        rig.CallFn(0x00853bd0, 2);
        rig.CheckEqual(g.SV_GetConfigstring(0x12), "2", "setvotenocount");

        // Client settings: `^ <index> "<value>"` (type 1).
        Clear(g);
        rig.CheckResult(rig.CallMethod(0x00827570, new T6HudRig.EntityArg(0), 90), "none", "setclientfov");
        CheckCommands(rig, g, 0, ["^ 5 \"90\""], "setclientfov is setting 5");
        Clear(g);
        rig.CallMethod(0x00827630, new T6HudRig.EntityArg(1), "a\"b");
        CheckCommands(rig, g, 1, ["^ 12 \"a'b\""], "double quotes become single quotes");
        rig.CheckResult(rig.CallMethod(0x00827570, new T6HudRig.EntityArg(100), 90), "error:entity 100 is not a player", "setclientfov on a non-client");
        rig.CallMethod(0x00827670, new T6HudRig.EntityArg(0), 1);
        rig.CheckEqual((int)g.mem.U8(T6GameMemory.Client(0) + 0x84), 1, "setclientthirdperson writes client + 0x84");

        // UI visibility flags: client + 0x5604.
        rig.CallMethod(0x00827840, new T6HudRig.EntityArg(0), "hud_visible", 1);
        rig.CallMethod(0x00827840, new T6HudRig.EntityArg(0), "radar_client", 1);
        rig.CheckEqual(g.mem.U32(T6GameMemory.Client(0) + GCH.ClientUIVisibilityFlags), 5u, "hud_visible (bit 0) and radar_client (bit 2)");
        rig.CallMethod(0x00827840, new T6HudRig.EntityArg(0), "hud_visible", 0);
        rig.CheckEqual(g.mem.U32(T6GameMemory.Client(0) + GCH.ClientUIVisibilityFlags), 4u, "cleared bit 0");
        rig.CheckResult(rig.CallMethod(0x00827840, new T6HudRig.EntityArg(0), "nope", 1),
            "error:PlayerCmd_SetClientFlag: Couldn't find a matching bit for flag name : nope ", "uivisibilityflag(nope)");

        // LUI notify: an undefined event is index 0; the count check; the spectator route.
        Clear(g);
        rig.CallFn(0x00842210, T6HudRig.Undefined.Value);
        CheckCommands(rig, g, 0, ["D 0 0"], "luinotifyevent(undefined) to everyone");
        rig.CheckResult(rig.CallFn(0x00842210, T6HudRig.Undefined.Value, 3, 5),
            "error:Argument and parameter count mismatch. args: 3 paramters: 5", "luinotifyevent count mismatch");
        Clear(g);
        rig.CallMethod(0x00653b70, new T6HudRig.EntityArg(0), T6HudRig.Undefined.Value, 1, 12);
        CheckCommands(rig, g, 0, ["D 0 1 12"], "player.luinotifyevent with an int argument");
        rig.CheckResult(rig.CallMethod(0x00653b70, new T6HudRig.EntityArg(100), T6HudRig.Undefined.Value),
            "error:LUINotifyEvent: entity must be a player entity", "player.luinotifyevent on a non-client");
        // Client 2 is a spectator (team 9) following client 0.
        g.mem.I32(T6GameMemory.Client(2) + GCH.SpectatorClient) = 0;
        Clear(g);
        rig.CallMethod(0x00858170, new T6HudRig.EntityArg(0), T6HudRig.Undefined.Value);
        rig.CheckEqual((Commands(g, 0).Length, Commands(g, 2).Length), (0, 1), "luinotifyeventtospectators goes to the spectators only");

        // Menus.
        g.SV_SetConfigstring(0x80a + 3, "menu_x");
        g.SV_SetConfigstring(0x1e8 + 1, "open_ingame_menu");
        Clear(g);
        rig.CheckResult(rig.CallMethod(0x00825b10, new T6HudRig.EntityArg(0), "menu_x"), "int:1", "openmenu");
        CheckCommands(rig, g, 0, ["N 3", "D 1 1 3"], "openmenu: N <menu>, then the LUI open_ingame_menu event");
        Clear(g);
        rig.CheckResult(rig.CallMethod(0x00825c30, new T6HudRig.EntityArg(0), "menu_x"), "int:1", "openmenunomouse");
        CheckCommands(rig, g, 0, ["N 3 1"], "openmenunomouse");
        rig.CheckResult(rig.CallMethod(0x00825b10, new T6HudRig.EntityArg(0), "missing"), "error:Menu 'missing' was not precached\n",
            "openmenu of an unprecached menu");
        Clear(g);
        rig.CallMethod(0x00825cf0, new T6HudRig.EntityArg(1));
        rig.CallMethod(0x00825d70, new T6HudRig.EntityArg(1));
        CheckCommands(rig, g, 1, ["M", "@"], "closemenu / closeingamemenu");

        // setclientnamemode / updateclientnames.
        rig.CheckResult(rig.CallFn(0x008523d0), "error:Only works in [manual_change] mode", "updateclientnames in auto mode");
        rig.CheckResult(rig.CallFn(0x00852380, "sideways"), "error:Unknown mode", "setclientnamemode(sideways)");
        rig.CallFn(0x00852380, "manual_change");
        rig.CheckEqual(g.LevelI32(GL.level_locals_t.manualNameChange), 1, "manual_change");
    }
}
