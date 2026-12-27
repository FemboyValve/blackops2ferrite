namespace T6.Game;

// The session / host / identity / level-flow builtins (GSession.cs) through the rig, against the t6mp instruction sequences
// (00853c20 .. 00858370, 00828680 .. 0082a0e0).
internal static class GSessionTests
{
    [HudSuite("zombies-remote-clients")]
    static void RemoteClients(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        rig.Run(() =>
        {
            var memory = T6.Content.Hks.HksVm.Current.Memory;
            uint party = T6.Content.LuiCod.LuiCodParty.g_lobbyData;
            byte[] saved = memory.Bytes(party, 0xb308).ToArray();
            try
            {
                memory.Bytes(party, 0xb308).Clear();
                foreach (int session in new[] { 0, 1, 2, 4, 6 })
                {
                    rig.SetModes(session, 1 << 4);
                    rig.CheckResult(rig.CallFn(0x005b30f0), "int:0", "empty lobby has no remote clients");
                    memory.W32(party + 0x958c, 1);
                    for (int slot = 0; slot < 18; ++slot)
                        memory.W8(T6.Content.LuiCod.LuiCodParty.Member(party, slot), 3);
                    rig.CheckResult(rig.CallFn(0x005b30f0), (session & 6) != 0 ? "int:17" : "int:0",
                        "session bits gate the actual eighteen-member lobby");
                    memory.W8(T6.Content.LuiCod.LuiCodParty.Member(party, 0), 2);
                    memory.W8(T6.Content.LuiCod.LuiCodParty.Member(party, 1) + 0x11c, 2);
                    rig.CheckResult(rig.CallFn(0x005b30f0), (session & 6) != 0 ? "int:15" : "int:0",
                        "inactive and excluded members do not count");
                    memory.Bytes(party, 0xb308).Clear();
                }
            }
            finally { saved.CopyTo(memory.Bytes(party, saved.Length)); }
        });
    }

    sealed class FakeServices : IServerSessionServices
    {
        public readonly List<string> Commands = [];
        public int Primary = 0;
        public readonly Dictionary<string, int> Profile = new() { ["safeArea_horizontal"] = 7 };
        public void Cbuf_AddText(int localClientNum, string text) => Commands.Add($"{localClientNum}:{text}");
        public int Com_ControllerIndexes_GetPrimary() => Primary;
        public int GamerProfile_GetIntByName(string name, int controllerIndex) => Profile.TryGetValue(name, out int v) ? v + controllerIndex : 0;
    }

    [HudSuite("session")]
    static void Session(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        var services = new FakeServices();
        g.SessionServices = services;
        rig.SetModes(0, 0);
        rig.ConnectPlayer(4, 1);
        var self = new T6HudRig.EntityArg(4);

        // ---- console commands ----
        rig.CheckResult(rig.CallFn(0x00853c20, 5), "none", "ban");
        rig.CheckResult(rig.CallFn(0x00853bf0, 6), "none", "kick");
        rig.CheckResult(rig.CallFn(0x00855870), "none", "endlobby");
        rig.CheckResult(rig.CallFn(0x008583a0), "none", "starthostmigration");
        rig.CheckEqual(string.Join("|", services.Commands), "0:banClient 5\n|0:tempBanClient 6\n|0:xpartydisbandafterround\n|0:hostmigration_start\n",
            "the console commands, to the primary local client");
        services.Commands.Clear();

        // ---- map_restart / exitlevel ----
        g.LevelI32(GL.level_locals_t.finished) = 0;
        rig.CheckResult(rig.CallFn(0x00853430, 9), "none", "map_restart(9)");
        rig.CheckEqual(g.LevelI32(GL.level_locals_t.finished), 1, "map_restart: level.finished = 1");
        rig.CheckEqual(g.LevelI32(GL.level_locals_t.savepersist), 9, "map_restart: savepersist = the parameter");
        rig.CheckEqual(string.Join("|", services.Commands), "0:fast_restart\n", "map_restart queues fast_restart");
        rig.CheckResult(rig.CallFn(0x00853430), "error:map_restart already called", "map_restart twice");
        rig.CheckResult(rig.CallFn(0x00853590), "error:map_restart already called", "exitlevel after map_restart");
        g.LevelI32(GL.level_locals_t.finished) = 0;
        g.mem.I32(T6GameMemory.Client(4) + GC.sess_connected) = 2;
        rig.CheckResult(rig.CallFn(0x00853590), "none", "exitlevel()");
        rig.CheckEqual(g.LevelI32(GL.level_locals_t.finished), 3, "exitlevel: level.finished = 3");
        rig.CheckEqual(g.LevelI32(GL.level_locals_t.savepersist), 0, "exitlevel: savepersist 0 without a parameter");
        rig.CheckEqual(g.mem.I32(T6GameMemory.Client(4) + GC.sess_connected), 1, "exitlevel: connected clients become connecting");
        rig.Check(g.ShutdownRequested && g.ShutdownReason == "EXE_MATCHENDED", "exitlevel: an offline session ends with EXE_MATCHENDED");
        rig.CheckResult(rig.CallFn(0x00853590), "error:exitlevel already called", "exitlevel twice");
        // An online session with no active client and no Live session: "hostquit".
        g.LevelI32(GL.level_locals_t.finished) = 0;
        g.ShutdownRequested = false;
        foreach (var c in g.svs_clients.Where(c => c.state == 5))
            c.state = 4;   // other suites' active clients would take the online arm (a loud trap)
        rig.SetModes(4, 0);
        rig.CheckResult(rig.CallFn(0x00853590, 1), "none", "exitlevel(1) online");
        rig.CheckEqual(g.ShutdownReason, "hostquit", "exitlevel: online without a Live session says hostquit");
        rig.CheckEqual(g.LevelI32(GL.level_locals_t.savepersist), 1, "exitlevel(1): savepersist");
        g.LevelI32(GL.level_locals_t.finished) = 0;
        rig.SetModes(0, 0);

        // ---- host migration, advertisement, pregame ----
        rig.CheckResult(rig.CallFn(0x00858370, 1), "none", "sethostmigrationstatus(1)");
        rig.CheckEqual(g.mem.U8(T6GameMemory.Level(GL.level_locals_t.hostMigrationActive)), (byte)1, "hostMigrationActive");
        rig.CheckEqual(g.LevelI32(GL.level_locals_t.hostMigrationStart), g.level_time, "hostMigrationStart = level.time");
        rig.CheckResult(rig.CallFn(0x00858370, 0), "none", "sethostmigrationstatus(0)");
        rig.CheckEqual(g.mem.U8(T6GameMemory.Level(GL.level_locals_t.hostMigrationActive)), (byte)0, "hostMigrationActive cleared");
        rig.CheckResult(rig.CallFn(0x008581d0, 5), "none", "changeadvertisedstatus(5)");
        rig.CheckEqual((g.SessionLive.AdvertisedStatus, g.SessionLive.AdvertisementDirty), (1, 1), "advertisement set and dirty");
        g.SessionLive.AdvertisementDirty = 0;
        rig.CallFn(0x008581d0, 3);
        rig.CheckEqual(g.SessionLive.AdvertisementDirty, 0, "an unchanged advertisement is not dirtied");
        rig.CheckResult(rig.CallMethod(0x00858090, self), "undefined", "getpregameclass");

        // ---- profile ----
        services.Primary = 2;
        rig.CheckResult(rig.CallFn(0x00841350, "safeArea_horizontal"), "int:9", "getlocalprofileint = profile value of the primary controller");

        // ---- precacheleaderboards ----
        rig.CheckResult(rig.CallFn(0x00842320, "LB_A"), "none", "precacheleaderboards(LB_A)");
        rig.CheckResult(rig.CallFn(0x00842320, "LB_B"), "none", "precacheleaderboards(LB_B)");
        rig.CheckEqual(g.LeaderboardList, "LB_A LB_B", "the leaderboard list");
        rig.CheckEqual(g.LevelI32(GL.level_locals_t.bRegisterLeaderboards), 1, "bRegisterLeaderboards");
        int initializing = g.level_initializing;
        g.level_initializing = 0;
        rig.CheckResult(rig.CallFn(0x00842320, "LB_C"),
            "error:precacheLeaderboards must be called before any wait statements in the gametype or level script\n", "precacheleaderboards after the load");
        g.level_initializing = initializing;

        // ---- giveachievement ----
        rig.CheckResult(rig.CallMethod(0x00855d30, self, ""), "error:giveachievement: achievement must be named", "empty achievement");
        rig.CheckResult(rig.CallMethod(0x00855d30, new T6HudRig.EntityArg(30), "ACH_X"), "error:giveachievement: entity must be a player entity", "not a player");
        rig.CheckResult(rig.CallMethod(0x00855d30, new T6HudRig.EntityArg(4, 1), "ACH_X"), "error:not an entity", "a hud elem reference");
        g.svs_clients[4].reliableCommands.Clear();
        rig.CheckResult(rig.CallMethod(0x00855d30, self, "ACH_X"), "none", "giveachievement");
        rig.CheckEqual(string.Join("|", g.svs_clients[4].reliableCommands), "# ACH_X", "the '#' server command");

        // ---- identity ----
        g.ClientGuid[4] = 0x1234;
        rig.CheckResult(rig.CallMethod(0x00828680, self), "int:4660", "getguid");
        rig.CheckResult(rig.CallMethod(0x00828680, new T6HudRig.EntityArg(30)), "error:entity 30 is not a player", "getguid of a non-player");
        rig.CheckResult(rig.CallMethod(0x00828680, new T6HudRig.EntityArg(4, 1)), "error:not an entity", "getguid of a non-entity");
        g.PartyXuid[4] = 0x0110000100abcdefUL;
        rig.CheckResult(rig.CallMethod(0x008286e0, self), "string:110000100abcdef", "getxuid = %llx");
        g.PartyXuid[4] = 0;
        rig.CheckResult(rig.CallMethod(0x008286e0, self), "string:0", "getxuid of an unset xuid");
        rig.CheckResult(rig.CallMethod(0x008286e0, self, 1, 2), "error:USAGE: self getXuid()\n", "getxuid with two parameters");
        rig.CheckResult(rig.CallMethod(0x008287d0, self), "int:0", "ishost of client 4 (offline: only client 0 hosts)");
        rig.ConnectPlayer(0, 1);
        rig.CheckResult(rig.CallMethod(0x008287d0, new T6HudRig.EntityArg(0)), "int:1", "ishost of client 0");
        g.SessionLive.PartySessionSlot = 0x02f5d830;
        g.SessionLive.PartyConnected = 1;
        g.SessionLive.PartyHostIndex = 4;
        rig.CheckResult(rig.CallMethod(0x008287d0, self), "int:1", "ishost follows the connected party session's host index");
        rig.CheckResult(rig.CallMethod(0x008287d0, new T6HudRig.EntityArg(0)), "int:0", "client 0 is not the party host then");
        // 00828860 ishostforbots: ishost's player checks and result (the wrapper tail-calls 008287d0), as _utility::gethostplayerforbots reads it.
        rig.CheckResult(rig.CallMethod(0x00828860, self), "int:1", "ishostforbots follows ishost: the party host");
        rig.CheckResult(rig.CallMethod(0x00828860, new T6HudRig.EntityArg(0)), "int:0", "ishostforbots of a client that is not the party host");
        rig.CheckResult(rig.CallMethod(0x00828860, new T6HudRig.EntityArg(30)), "error:entity 30 is not a player", "ishostforbots of a non-player");
        rig.CheckResult(rig.CallMethod(0x00828860, new T6HudRig.EntityArg(4, 1)), "error:not an entity", "ishostforbots of a non-entity");
        g.SessionLive.PartyConnected = 0;
        g.SessionLive.PartySessionSlot = 0;
        rig.CheckResult(rig.CallMethod(0x0082a0e0, self), "string:", "getleagueteamid outside a league game");
        rig.SetModes(0, 1 << 6);
        g.mem.R<long>(T6GameMemory.Client(4) + (uint)GCH.LeagueTeamId) = -77L;
        rig.CheckResult(rig.CallMethod(0x0082a0e0, self), "string:-77", "getleagueteamid in a league game (%lld)");
        rig.SetModes(0, 0);
    }
}
