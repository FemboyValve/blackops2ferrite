using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// Rig suite "stats" (BlackOps2CSharpTests hud <install> stats): the stat builtins' gates, parameter checks and the XP
// table, with expectations read off the t6mp disassembly (docs/T6HudPort.md "Stats"). The online arms are loud traps:
// each is asserted to trap at its address.
// ============================================================================

internal static class GStatsTests
{
    // sSessionModeState: bit 1 = system link, bit 2 = online, bit 3 = private (Com_SessionMode_*).
    const int SystemLink = 1 << 1, OnlinePublic = 1 << 2, OnlinePrivate = (1 << 2) | (1 << 3);

    static string? Trapped(Func<T6HudRig.Result> call)
    {
        try
        {
            call();
            return null;
        }
        catch (T6GameTrap e)
        {
            return $"{e.Address:x8}";
        }
    }

    [HudSuite("stats")]
    static void Run(T6HudRig rig)
    {
        if (!GscNatives.IsRegistered(0x00845760, true))
            rig.Game.RegisterStats();
        rig.ConnectPlayer(0, 1);
        var player = new T6HudRig.EntityArg(0);

        // ---- getdstat / getdstatarraycount: the session gates answer int 0 ----
        rig.SetModes(SystemLink, 0);
        rig.CheckResult(rig.CallMethod(0x00845760, player, "playerstatslist", "kills", "statvalue"), "int:0", "getdstat, system link");
        rig.CheckResult(rig.CallMethod(0x00845920, player, "x"), "int:0", "getdstatarraycount, system link");
        rig.SetModes(0, 1 << 2);
        rig.CheckResult(rig.CallMethod(0x00845760, player, "a"), "int:0", "getdstat, game mode 2");
        rig.SetModes(0, 0);
        rig.CheckEqual(Trapped(() => rig.CallMethod(0x00845760, player, "a")), "00628b92", "getdstat, offline: the path walk (Demonware buffer) traps");

        // ---- entity checks ----
        rig.SetModes(SystemLink, 0);
        rig.CheckResult(rig.CallMethod(0x00845760, new T6HudRig.EntityArg(0, 1), "a"), "error:not an entity", "getdstat on a non-entity class");
        rig.CheckResult(rig.CallMethod(0x00845760, new T6HudRig.EntityArg(40), "a"),
            "error:getdstat: entity must be a player entity", "getdstat on a non-client");
        rig.CheckResult(rig.CallMethod(0x008459d0, new T6HudRig.EntityArg(40), "a", 1), "error:setdstat: entity must be a player entity",
            "setdstat on a non-client");
        rig.CheckResult(rig.CallMethod(0x008469b0, new T6HudRig.EntityArg(40), "a", 1), "error:AddDStat: entity must be a player entity",
            "adddstat on a non-client");
        rig.CheckResult(rig.CallMethod(0x008467a0, new T6HudRig.EntityArg(40), "a", 1), "error:AddPlayerStat: entity must be a player entity",
            "addplayerstat on a non-client");

        // ---- the write gates: nothing unless online public ----
        foreach (int mode in new[] { 0, SystemLink, OnlinePrivate })
        {
            rig.SetModes(mode, 0);
            rig.CheckResult(rig.CallMethod(0x008459d0, player, "a", 1), "none", $"setdstat gated (session {mode})");
            rig.CheckResult(rig.CallMethod(0x008469b0, player, "a", 1), "none", $"adddstat gated (session {mode})");
            rig.CheckResult(rig.CallMethod(0x008467a0, player, "a", 1), "none", $"addplayerstat gated (session {mode})");
            rig.CheckResult(rig.CallMethod(0x00846970, player, "a", 1), "none", $"addplayerstatwithgametype gated (session {mode})");
            rig.CheckResult(rig.CallMethod(0x00846990, player, "a", 1), "none", $"addgametypestat gated (session {mode})");
            rig.CheckResult(rig.CallMethod(0x00845e40, player, "a", "b", "c"), "none", $"updatestatratio gated (session {mode})");
        }
        foreach (int mode in new[] { 0, SystemLink })
        {
            rig.SetModes(mode, 0);
            rig.CheckResult(rig.CallMethod(0x00846a60, player, 1, 2), "none", $"addbonuscardstat gated (session {mode})");
            rig.CheckResult(rig.CallMethod(0x00846c00, player, "w", "kills", 1), "none", $"addweaponstat gated (session {mode})");
            rig.CheckResult(rig.CallMethod(0x00846f50, player, "w", 1, 2, 3), "none", $"trackweaponfirenative gated (session {mode})");
        }
        rig.SetModes(OnlinePrivate, 0);
        rig.CheckResult(rig.CallMethod(0x00846a60, player, 1, 2), "none", "addbonuscardstat gated (private online)");

        // ---- online public: parameter checks, then the loud trap at the Demonware buffer ----
        rig.SetModes(OnlinePublic, 0);
        rig.CheckResult(rig.CallMethod(0x008459d0, player, "a", "b", "c", "d", "e", "f", "g", "h", "i", 1),
            "error:get/setdstat: path is too deep.", "setdstat path too deep");
        rig.CheckResult(rig.CallMethod(0x008459d0, player, 1.5f, 1),
            "error:get/setdstat: Expected strings or integers only.", "setdstat float path element");
        rig.CheckEqual(Trapped(() => rig.CallMethod(0x008459d0, player, "a", 1)), "00628b92", "setdstat online arm traps");
        rig.CheckEqual(Trapped(() => rig.CallMethod(0x00845760, player, "a")), "00628b92", "getdstat online arm traps");
        rig.CheckResult(rig.CallMethod(0x008467a0, player, "a", "x"), "error:addweaponstat: Expected floats or integers only.",
            "addplayerstat string delta");
        rig.CheckEqual(Trapped(() => rig.CallMethod(0x008467a0, player, "a", 1)), "008463d0", "addplayerstat online arm traps");
        rig.CheckResult(rig.CallMethod(0x00845e40, player, "a", 1.5f, "c"),
            "error:UpdateStatRatio: Expected strings or integers only.", "updatestatratio float parameter");
        rig.SetModes(OnlinePublic, 0);
        SetBool(rig, "scr_disableSetDStat", true);
        rig.CheckResult(rig.CallMethod(0x008459d0, player, "a", 1), "none", "setdstat: scr_disableSetDStat");
        SetBool(rig, "scr_disableSetDStat", false);

        // ---- setrank ----
        rig.SetModes(SystemLink, 0);
        rig.CheckResult(rig.CallMethod(0x00829850, player, 300), "error:'300' is an illegal rank value.  Must be less than 256.\n", "setrank range");
        rig.CheckResult(rig.CallMethod(0x00829850, player, 12, 3), "none", "setrank rank + prestige");
        rig.CheckEqual(rig.Game.mem.I32(T6GameMemory.Client(0) + GCH.Rank), 12, "setrank stores the rank at client + 0x5558");
        rig.CheckEqual(rig.Game.mem.I32(T6GameMemory.Client(0) + GCH.Prestige), 3, "setrank stores the prestige at client + 0x555c");
        rig.CheckResult(rig.CallMethod(0x00829850, player, 5, 256), "error:'256' is an illegal prestige value.  Must be less than 256.\n",
            "setrank prestige range");
        rig.CheckResult(rig.CallMethod(0x00829850, new T6HudRig.EntityArg(40), 5), "error:entity 40 is not a player", "setrank non-player");

        // ---- registerxp / addrankxp ----
        rig.CheckResult(rig.CallFn(0x0083f320, "kill", 100.0f), "none", "registerxp kill");
        rig.CheckResult(rig.CallFn(0x0083f320, "assist", 25.0f, 1, 1), "none", "registerxp assist with flags");
        rig.CheckResult(rig.CallFn(0x0083f320, "KILL", 5.0f), "none", "registerxp duplicate hash");
        rig.CheckResult(rig.CallMethod(0x00847250, player, "kill"), "none", "addrankxp offline: table hit, no arm");
        rig.CheckResult(rig.CallMethod(0x00847250, player, "kill", Undefined(), Undefined(), 50), "none", "addrankxp with a multiplier");
        rig.CheckResult(rig.CallMethod(0x00847250, player, "nosuchtype"), "error:AddRankXP: score type nosuchtype not found", "addrankxp unknown type");
        RankCallbacksAndBookmarks(rig, player);
        rig.SetModes(OnlinePublic, 0);
        rig.CheckEqual(Trapped(() => rig.CallMethod(0x00847250, player, "kill")), "006bde00", "addrankxp online public arm traps");
        SetBool(rig, "sv_running", true);
        rig.CheckEqual(Trapped(() => rig.CallMethod(0x00847250, player, "kill")), "0084744e", "addrankxp online game + sv_running arm traps");
        SetBool(rig, "sv_running", false);
        rig.SetModes(SystemLink, 0);
        rig.CheckResult(rig.CallMethod(0x008462d0, player, "x", "50"), "none", "addrankxpvalue gated");
        rig.CheckResult(rig.CallMethod(0x008462d0, player, "x", "0"), "none", "addrankxpvalue zero");
        rig.SetModes(OnlinePublic, 0);
        rig.CheckEqual(Trapped(() => rig.CallMethod(0x008462d0, player, "x", "50")), "006bde26", "addrankxpvalue online arm traps");

        // ---- incrementplayerstat / uploadstats ----
        rig.SetModes(SystemLink, 0);
        rig.CheckResult(rig.CallMethod(0x00826ce0, player, "a", 1), "none", "incrementplayerstat offline");
        rig.CheckResult(rig.CallMethod(0x00826ce0, new T6HudRig.EntityArg(40), "a", 1), "error:entity 40 is not a player", "incrementplayerstat non-player");
        rig.CheckResult(rig.CallFn(0x00840580, new T6HudRig.EntityArg(40)), "error:Non-player entity passed to UploadStats()", "uploadstats non-player");
    }

    // The scr_* dvars are DVAR_CONFIG (settable only while config loads, s_canSetConfigDvars): the test opens that window.
    static void SetBool(T6HudRig rig, string name, bool value)
    {
        rig.Game.Dvars.s_canSetConfigDvars = true;
        rig.Game.Dvars.Dvar_SetBoolFromSource(rig.Game.Dvars.Dvar_FindVar(name), value, T6.Content.LuiCod.DvarSetSource.Internal);
        rig.Game.Dvars.s_canSetConfigDvars = false;
    }

    static T6HudRig.Undefined Undefined() => T6HudRig.Undefined.Value;

    static void RankCallbacksAndBookmarks(T6HudRig rig, T6HudRig.EntityArg player)
    {
        var game = rig.Game;
        IServerScriptRunner savedRunner = game.Scripts;
        var runner = new MedalRunner(rig);
        int savedCount = game.RankDemoBookmarkCount, savedTime = game.level_time;
        uint roundsAt = T6GameMemory.Level(GL.level_locals_t.matchState) + 0x10;
        int savedRounds = game.mem.I32(roundsAt);
        var savedBookmarks = (T6ServerGame.RankDemoBookmark[])game.RankDemoBookmarks.Clone();
        uint savedCallback = game.g_scr_data.medal_callback;
        game.Scripts = runner;
        try
        {
            game.g_scr_data.medal_callback = 12345;
            game.RankDemoBookmarkCount = 0;
            game.level_time = 9123;
            game.mem.I32(roundsAt) = 258;
            rig.CheckResult(rig.CallMethod(0x00847250, player, "kill", 1),
                "error:addweaponstat: Expected strings or integers only.", "addrankxp integer weapon rejected despite source error wording");
            rig.CheckResult(rig.CallMethod(0x00847250, player, "kill", "none"), "none", "addrankxp zero weapon accepted");
            rig.CheckResult(rig.CallMethod(0x00847250, player, "assist"), "none", "addrankxp medal dispatches offline");
            rig.CheckEqual(runner.Calls.Single(), "12345:0:int:511", "medal callback receives source row only on player entity");
            rig.CheckEqual(game.RankDemoBookmarkCount, 0, "medal with zero priority creates no bookmark");
            rig.CallFn(0x0083f320, "rank_fixture_medal", 20.0f, 0, 1, 5, 7);
            game.RankDemoBookmarks[0].Metadata = 0xffe03fff;
            rig.CheckResult(rig.CallMethod(0x00847250, player, "rank_fixture_medal"), "none", "medal bookmark needs no popup argument or online gate");
            rig.CheckEqual(runner.Calls.Last(), "12345:0:int:7", "medal callback row comes from packed registration flags");
            rig.CheckEqual(game.RankDemoBookmarks[0].Identity, 8u | (0x3ffu << 7), "medal identity type8 world entity and player0");
            rig.CheckEqual(game.RankDemoBookmarks[0].Metadata, 0xffe00000u | (2u << 5) | (5u << 14), "bookmark round byte priority and reserved bits; camera bit cleared");
            rig.CheckEqual(game.RankDemoBookmarks[0].Time, 9123, "bookmark records level time");
            rig.CheckEqual(game.RankDemoBookmarks[0].BirthTime, 0, "score bookmark birthtime zero");
            rig.CallFn(0x0083f320, "rank_fixture_popup", 25.0f, 0, 0, 3, 8);
            rig.CallMethod(0x00847250, player, "rank_fixture_popup");
            rig.CheckEqual(game.RankDemoBookmarkCount, 1, "nonmedal needs explicit popup");
            rig.CallMethod(0x00847250, player, "rank_fixture_popup", Undefined(), 1);
            rig.CheckEqual(game.RankDemoBookmarks[1].Identity & 0x7f, 7u, "explicit popup type7");
            game.AddRankDemoBookmark(8, 18, 127);
            rig.CheckEqual(game.RankDemoBookmarks[2].Identity >> 17 & 31, 18u, "last supported bookmark client retained");
            game.AddRankDemoBookmark(8, 19, 1);
            rig.CheckEqual(game.RankDemoBookmarks[3].Identity >> 17 & 31, 0u, "bookmark client19 clamps to zero");
            game.AddRankDemoBookmark(8, -1, 1);
            rig.CheckEqual(game.RankDemoBookmarks[4].Identity >> 17 & 31, 31u, "signed negative client truncates to five source bits");
            game.RankDemoBookmarkCount = T6ServerGame.RankDemoBookmarkCapacity - 1;
            game.AddRankDemoBookmark(7, 0, 0);
            rig.CheckEqual(game.RankDemoBookmarkCount, 2499, "priority zero does not consume last slot");
            game.AddRankDemoBookmark(7, 0, 1);
            game.AddRankDemoBookmark(7, 0, 1);
            rig.CheckEqual(game.RankDemoBookmarkCount, 2500, "bookmark cap admits last slot then rejects overflow");
            int calls = runner.Calls.Count;
            rig.CallFn(0x0083f320, "rank_fixture_zero", 0.0f, 0, 1, 3, 7);
            rig.CallMethod(0x00847250, player, "rank_fixture_zero");
            rig.CheckEqual(runner.Calls.Count, calls, "zero XP bypasses medal callback");
        }
        finally
        {
            game.Scripts = savedRunner;
            game.g_scr_data.medal_callback = savedCallback;
            game.RankDemoBookmarkCount = savedCount;
            game.level_time = savedTime;
            game.mem.I32(roundsAt) = savedRounds;
            savedBookmarks.CopyTo(game.RankDemoBookmarks, 0);
        }
    }

    sealed class MedalRunner(T6HudRig rig) : IServerScriptRunner
    {
        internal readonly List<string> Calls = [];
        public void ExecThreadAndFree(T6ServerGame game, uint handle) { }
        public void ExecEntThreadAndFree(T6ServerGame game, int entnum, uint handle) { }
        public void ExecEntThreadAndFree(T6ServerGame game, int entnum, uint handle, uint paramcount)
        {
            Calls.Add($"{handle}:{entnum}:{rig.Format(game.inst.vmValues[game.inst.gScrVmPub.top])}");
            new NoServerScriptRunner().ExecEntThreadAndFree(game, entnum, handle, paramcount);
        }
    }
}
