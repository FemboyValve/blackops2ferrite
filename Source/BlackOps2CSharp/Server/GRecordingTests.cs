using T6.Content.Gsc;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// Rig suite "recording" (BlackOps2CSharpTests hud <install> recording): the recording / telemetry builtins' entity checks,
// parameter reads and gates, with expectations read off the t6mp disassembly (Docs/T6HudPort.md "R1: recording"). The online
// arms are loud traps: each is asserted to trap at its address. sSessionModeState: bit 1 system link, bit 2 online, bit 3 private.
// ============================================================================

internal static class GRecordingTests
{
    [HudSuite("recording-zombies")]
    static void Zombies(T6HudRig rig)
    {
        rig.ConnectPlayer(0, 1);
        var player = new T6HudRig.EntityArg(0);
        var nonplayer = new T6HudRig.EntityArg(20);
        rig.Game.mem.U8(T6GameMemory.Ent(20) + GE.r_inuse) = 1;
        uint[] methods = [0x00826e30, 0x00826ea0, 0x00826f50, 0x00826d80];
        rig.SetModes(0x12, 0);
        SetServerRunning(rig, true);
        foreach (uint method in methods)
        {
            rig.CheckResult(rig.CallMethod(method, nonplayer), "error:entity 20 is not a player", $"ZM {method:x8}: receiver before params/gates");
            rig.CheckResult(rig.CallMethod(method, new T6HudRig.EntityArg(0, 1)), "error:not an entity", $"ZM {method:x8}: receiver class");
        }
        rig.CheckResult(rig.CallMethod(0x00826e30, player), "none", "ZM death: no argument required offline");
        rig.Check(rig.CallMethod(0x00826ea0, player).Failed, "ZM down: missing string errors offline");
        rig.Check(rig.CallMethod(0x00826ea0, player, player).Failed, "ZM down: entity cannot become string offline");
        rig.CheckResult(rig.CallMethod(0x00826ea0, player, ""), "none", "ZM down: empty string accepted offline");
        rig.CheckResult(rig.CallMethod(0x00826ea0, player, "FIRSTROOM"), "none", "ZM down: string accepted offline");
        rig.Check(rig.CallMethod(0x00826f50, player).Failed, "ZM revive: missing target errors offline");
        rig.Check(rig.CallMethod(0x00826f50, player, "wrong").Failed, "ZM revive: invalid target errors offline");
        rig.CheckResult(rig.CallMethod(0x00826f50, player, nonplayer), "none", "ZM revive: nonplayer target accepted");
        rig.CheckResult(rig.CallMethod(0x00826f50, player, player), "none", "ZM revive: normal first spawned-player call");
        rig.CheckResult(rig.CallMethod(0x00826d80, player, player, player), "none", "ZM zone: invalid arguments ignored offline");

        (string name, uint handler, uint backend, int max)[] rounds =
        [
            ("recordnumzombierounds", 0x00854280, 0x006a35b0, 1),
            ("recordmatchsummaryzombieendgamedata", 0x008543d0, 0x005dd920, 4),
            ("recordmatchinit", 0x00854490, 0x00560740, 2),
            ("recordzombieroundstart", 0x00854430, 0x00408330, 0),
            ("recordzombieroundend", 0x00854460, 0x00527d00, 0),
        ];
        foreach (var round in rounds)
        {
            string name = round.name;
            int type = -1, min = -1, max = -1;
            rig.CheckEqual(GscBuiltins.Scr_GetFunction(rig.Inst, ref name, ref type, ref min, ref max), round.handler, $"{name}: ZM distinct dispatch");
            rig.Check(type == 0 && min == 0 && max == round.max, $"{name}: authenticated ZM metadata");
            rig.CheckResult(rig.CallFn(round.handler, player, player, player, player), "none", $"{name}: offline ignores params");
            rig.CheckEqual(GscBuiltins.Scr_GetFunction(ref name, ref type, ref min, ref max), 0x00855810u, $"{name}: default MP stub unchanged");
            uint clientCatalog = GscBuiltins.CScr_GetFunction(ref name, ref type, ref min, ref max);
            rig.CheckEqual(GscBuiltins.CScr_GetFunction(rig.Inst, ref name, ref type, ref min, ref max), clientCatalog, $"{name}: client catalog unchanged");
        }
        rig.SetModes(SystemLink, 0);
        foreach (var round in rounds)
        {
            string name = round.name;
            int type = -1, min = -1, max = -1;
            rig.CheckEqual(GscBuiltins.Scr_GetFunction(rig.Inst, ref name, ref type, ref min, ref max), 0x00855810u, $"{name}: MP product stub unchanged");
        }
        // Online without a Zombies flag still reaches the retail wrapper gate.
        rig.SetModes(OnlinePrivate, 0);
        SetServerRunning(rig, false);
        rig.CheckResult(rig.CallMethod(0x00826e30, player), "none", "ZM death: online no server");
        rig.CheckResult(rig.CallMethod(0x00826d80, player), "none", "ZM zone: no server ignores args");
        rig.Check(rig.CallMethod(0x00826ea0, player).Failed, "ZM down: no server still reads argument");
        rig.Check(rig.CallMethod(0x00826f50, player).Failed, "ZM revive: no server still reads argument");
        foreach (var round in rounds)
            rig.CheckResult(rig.CallFn(round.handler), "none", $"{round.name}: no server ignores missing params");
        SetServerRunning(rig, true);
        rig.CheckEqual(Trapped(() => rig.CallMethod(0x00826e30, player)), "005fc450", "ZM death: authenticated backend");
        rig.CheckEqual(Trapped(() => rig.CallMethod(0x00826ea0, player, "firstroom")), "006bca10", "ZM down: authenticated backend");
        rig.CheckEqual(Trapped(() => rig.CallMethod(0x00826f50, player, player)), "004f6080", "ZM revive: authenticated backend");
        rig.CheckResult(rig.CallMethod(0x00826f50, player, nonplayer), "none", "ZM revive: nonplayer target returns online");
        rig.CheckEqual(Trapped(() => rig.CallMethod(0x00826d80, player, "start", "firstroom")), "005e4f50", "ZM zone: authenticated backend");
        rig.Check(rig.CallMethod(0x00826d80, player).Failed, "ZM zone: missing arguments errors online");
        foreach (var round in rounds)
            rig.CheckEqual(Trapped(() => rig.CallFn(round.handler, 1, "two", "three", 4)), $"{round.backend:x8}", $"{round.name}: authenticated backend");
        rig.Check(rig.CallFn(0x00854280).Failed, "ZM num rounds: missing int errors online");
        rig.CheckResult(rig.CallFn(0x008543d0), "error:parameter 4 does not exist", "ZM summary: arg3 read first");
        rig.CheckResult(rig.CallFn(0x008543d0, player, player, player, "wrong"), "error:type string is not an int", "ZM summary: int3 before strings");
        rig.CheckEqual(rig.CallFn(0x008543d0, player, "two", player, 4).Error,
            rig.CallFn(0x008543d0, "one", "two", player, 4).Error, "ZM summary: string2 errors before string0");
        rig.SetModes(SystemLink, 0);
    }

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

    static void SetServerRunning(T6HudRig rig, bool running) =>
        rig.Game.Dvars.Dvar_SetBoolFromSource(rig.Game.Dvars.Dvar_FindVar("sv_running"), running, DvarSetSource.Internal);

    [HudSuite("recording")]
    static void Run(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        rig.ConnectPlayer(0, 1);
        var player = new T6HudRig.EntityArg(0);
        var notPlayer = new T6HudRig.EntityArg(20);
        g.mem.U8(T6GameMemory.Ent(20) + GE.r_inuse) = 1;

        uint[] handlers =
        [
            0x0084c9e0, 0x008217c0, 0x00846050, 0x008460e0, 0x00847e30, 0x00848ca0, 0x008581f0, 0x00855830, 0x00826950, 0x008556f0,
            0x008269e0, 0x008268c0, 0x00826830, 0x008580a0, 0x00826b00, 0x008540c0, 0x00826c50, 0x00854070, 0x00853ff0, 0x008582d0,
            0x00853e00,
        ];
        foreach (uint handler in handlers)
            rig.Check(GscNatives.IsRegistered(handler, true) || GscNatives.IsRegistered(handler, false), $"{handler:x8} is registered");

        // ---- the entity checks every record* method starts with ----
        rig.SetModes(SystemLink, 0);
        rig.CheckResult(rig.CallMethod(0x00826950, notPlayer, "event"), "error:entity 20 is not a player", "recordgameevent: not a player");
        rig.CheckResult(rig.CallMethod(0x00826950, new T6HudRig.EntityArg(0, 1), "event"), "error:not an entity", "recordgameevent: not an entity");
        foreach (uint handler in new uint[] { 0x008269e0, 0x00826830, 0x008268c0, 0x00826c50, 0x00826b00, 0x008217c0 })
            rig.CheckResult(rig.CallMethod(handler, notPlayer, "x", "x", "x", "x", 1, 1, 1), "error:entity 20 is not a player", $"{handler:x8}: not a player");

        // ---- offline: the parameters are not read (no parameter at all is fine), nothing is recorded ----
        foreach (uint handler in new uint[] { 0x00826950, 0x008269e0, 0x00826830, 0x008268c0, 0x00826c50 })
            rig.CheckResult(rig.CallMethod(handler, player), "none", $"{handler:x8}: offline, no parameters");
        // recordloadoutperksandkillstreaks reads all seven parameters before its gate; a missing one is a script error.
        rig.Check(rig.CallMethod(0x00826b00, player, "a", "b", "c", "d", 1, 2, 3).Value == "none", "recordloadoutperksandkillstreaks: seven parameters");
        rig.Check(rig.CallMethod(0x00826b00, player, "a", "b", "c").Failed, "recordloadoutperksandkillstreaks: a missing parameter is an error");
        // bbclasschoice: Scr_GetInt(0), and strings 1 and 2 when there is more than one parameter.
        rig.CheckResult(rig.CallMethod(0x008217c0, player, 3), "none", "bbclasschoice: one parameter");
        rig.CheckResult(rig.CallMethod(0x008217c0, player, 3, "a", "b"), "none", "bbclasschoice: three parameters");
        rig.Check(rig.CallMethod(0x008217c0, player, 3, "a").Failed, "bbclasschoice: parameter 2 missing");

        // ---- online game with a running server: the recorder entries are loud traps (parameters read first) ----
        rig.SetModes(OnlinePublic, 0);
        SetServerRunning(rig, true);
        rig.CheckEqual(Trapped(() => rig.CallMethod(0x00826950, player, "event")), "00504420", "recordgameevent -> 00504420");
        rig.CheckEqual(Trapped(() => rig.CallMethod(0x008269e0, player, "mod")), "006fe4f0", "recordkillmodifier -> 006fe4f0");
        rig.CheckEqual(Trapped(() => rig.CallMethod(0x00826830, player, 4)), "0056d990", "recordkillstreakevent -> 0056d990");
        rig.CheckEqual(Trapped(() => rig.CallMethod(0x008268c0, player, 4)), "00430bd0", "recordkillstreakendevent -> 00430bd0");
        rig.CheckEqual(Trapped(() => rig.CallMethod(0x00826c50, player, 4)), "00547fa0", "recordmultikill -> 00547fa0");
        rig.Check(rig.CallMethod(0x00826950, player).Failed, "recordgameevent online: the missing parameter is the script error");
        rig.CheckEqual(Trapped(() => rig.CallMethod(0x00826b00, player, "a", "b", "c", "d", 1, 2, 3)), "00528cb0",
            "recordloadoutperksandkillstreaks -> 00528cb0 (sess.sessionState 0: playing)");
        g.mem.I32(T6GameMemory.Client(0) + GC.sess_sessionState) = 1;
        rig.CheckEqual(Trapped(() => rig.CallMethod(0x00826b00, player, "a", "b", "c", "d", 1, 2, 3)), null,
            "recordloadoutperksandkillstreaks: not playing, nothing recorded");
        g.mem.I32(T6GameMemory.Client(0) + GC.sess_sessionState) = 0;
        SetServerRunning(rig, false);
        rig.CheckEqual(Trapped(() => rig.CallMethod(0x00826950, player, "event")), null, "recordgameevent: online but no server running");

        // ---- game history: scr_disableSetDStat and an online PUBLIC game ----
        rig.SetModes(OnlinePublic, 0);
        rig.CheckResult(rig.CallMethod(0x00846050, notPlayer, 1), "error:setdstat: entity must be a player entity", "gamehistorystartmatch: not a player");
        rig.CheckEqual(Trapped(() => rig.CallMethod(0x00846050, player, 1)), "00455b20", "gamehistorystartmatch -> 00455b20");
        rig.CheckEqual(Trapped(() => rig.CallMethod(0x008460e0, player, 1, 2, 3, 4, 5, 6.0f)), "00455db0", "gamehistoryfinishmatch -> 00455db0");
        rig.SetModes(OnlinePrivate, 0);
        rig.CheckResult(rig.CallMethod(0x00846050, player), "none", "gamehistorystartmatch: private online game");
        rig.SetModes(SystemLink, 0);
        rig.CheckResult(rig.CallMethod(0x008460e0, player), "none", "gamehistoryfinishmatch: system link");

        // ---- league pre-loser: game mode 6 and a connected client ----
        rig.SetModes(SystemLink, 0);
        rig.CheckResult(rig.CallMethod(0x008580a0, player), "none", "recordleaguepreloser: not a league game");
        rig.CheckResult(rig.CallMethod(0x008580a0, notPlayer), "error:RecordLeaguePreLoser: entity must be a player entity", "recordleaguepreloser: not a player");
        rig.SetModes(SystemLink, 1 << 6);
        rig.CheckEqual(Trapped(() => rig.CallMethod(0x008580a0, player)), "00607480", "recordleaguepreloser: league arm");
        rig.SetModes(SystemLink, 0);

        // ---- setnemesisxuid ----
        rig.CheckResult(rig.CallMethod(0x008582d0, notPlayer, "1234"), "error:setnemesisxuid: entity must be a player entity", "setnemesisxuid: not a player");
        rig.CheckResult(rig.CallMethod(0x008582d0, player, "1234"), "none", "setnemesisxuid: offline, the stats buffer is not loaded");
        rig.SetModes(OnlinePublic, 0);
        rig.CheckEqual(Trapped(() => rig.CallMethod(0x008582d0, player, "1234")), "004b6060", "setnemesisxuid: online -> 004b6060");
        rig.CheckResult(rig.CallMethod(0x008582d0, player, ""), "none", "setnemesisxuid: empty string");
        rig.SetModes(SystemLink, 0);

        // ---- functions ----
        rig.CheckResult(rig.CallFn(0x0084c9e0, 1, 2, 3, 4, 5, 6, 7, 8, 9), "none", "adddemobookmark: offline");
        rig.SetModes(OnlinePublic, 0);
        rig.CheckEqual(Trapped(() => rig.CallFn(0x0084c9e0, 1, 2, 3, 4, 5, 6, 7, 8, 9)), "0069dc50", "adddemobookmark: online");
        rig.SetModes(SystemLink, 0);
        rig.CheckResult(rig.CallFn(0x00847e30), "string:0", "getdemofileid: no demo, id 0");
        g.DemoFileId = 1234567890123L;
        rig.CheckResult(rig.CallFn(0x00847e30), "string:1234567890123", "getdemofileid: %lld of the 64-bit id");
        g.DemoFileId = 0;
        rig.CheckResult(rig.CallFn(0x00848ca0, 3), "none", "gamerepthresholdexceeded(3)");
        rig.Check(g.GamerepThresholdExceeded(3) && !g.GamerepThresholdExceeded(4), "threshold flag 3 only");
        rig.CheckResult(rig.CallFn(0x00848ca0, 15), "none", "gamerepthresholdexceeded(15): beyond the table");
        rig.Check(!g.GamerepThresholdExceeded(15), "no flag 15");
        rig.CheckResult(rig.CallFn(0x008581f0, "counter", 5), "none", "incrementcounter");
        rig.Check(rig.CallFn(0x008581f0, "counter", "x").Failed, "incrementcounter: the value must be an integer");
        rig.CheckResult(rig.CallFn(0x008540c0), "none", "recordmatchbegin: offline");
        rig.SetModes(OnlinePublic, 0);
        rig.CheckEqual(Trapped(() => rig.CallFn(0x008540c0)), "005495b0", "recordmatchbegin: online");
        rig.CheckEqual(Trapped(() => rig.CallFn(0x008556f0, "allies")), "00653180", "recordgameresult: online");
        SetServerRunning(rig, true);
        rig.CheckEqual(Trapped(() => rig.CallFn(0x00855830, "stat", 1)), "00410040", "matchrecorderincrementheaderstat: online");
        SetServerRunning(rig, false);
        rig.CheckResult(rig.CallFn(0x00855830, "stat", 1), "none", "matchrecorderincrementheaderstat: no server");
        rig.SetModes(SystemLink, 0);
        rig.CheckResult(rig.CallFn(0x008556f0, "allies"), "none", "recordgameresult: offline");
        rig.Check(rig.CallFn(0x008556f0).Failed, "recordgameresult: Scr_GetConstString(0) with no parameter is the script error");

        // recordplayermatchend / recordplayerstats: the entity parameter errors, then the recorder.
        rig.CheckResult(rig.CallFn(0x00854070, notPlayer), "error:recordplayermatchend Error: param 0 is not an player.", "recordplayermatchend: not a player");
        rig.CheckResult(rig.CallFn(0x00854070, player), "none", "recordplayermatchend: offline");
        rig.CheckResult(rig.CallFn(0x00853ff0, notPlayer, "s", 1), "error:recordPlayerStats Error: param 0 is not an player.", "recordplayerstats: not a player");
        rig.CheckResult(rig.CallFn(0x00853ff0, player, "s", 1), "none", "recordplayerstats: offline");
        rig.Check(rig.CallFn(0x00853ff0, player, "s").Failed, "recordplayerstats: the third parameter");
        rig.SetModes(OnlinePublic, 0);
        rig.CheckEqual(Trapped(() => rig.CallFn(0x00854070, player)), "004ed570", "recordplayermatchend: online");
        rig.CheckEqual(Trapped(() => rig.CallFn(0x00853ff0, player, "s", 1)), "004d38c0", "recordplayerstats: online");

        // skillupdate: Scr_GetInt(1) first; the rating arm needs an online public game in game mode 0.
        rig.SetModes(SystemLink, 0);
        rig.CheckResult(rig.CallFn(0x00853e00, 1, 2), "none", "skillupdate: offline");
        rig.Check(rig.CallFn(0x00853e00, 1).Failed, "skillupdate: the second parameter is read first");
        rig.SetModes(OnlinePublic, 1);
        rig.CheckEqual(Trapped(() => rig.CallFn(0x00853e00, 1, 2)), "00627090", "skillupdate: online public, game mode 0");
        rig.SetModes(OnlinePublic, 0);
        rig.CheckResult(rig.CallFn(0x00853e00, 1, 2), "none", "skillupdate: game mode bit 0 clear");
        rig.SetModes(SystemLink, 0);
    }
}
