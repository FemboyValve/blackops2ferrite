using T6.Content.Gsc;
using T6.Content.Ui;

namespace T6.Game;

// ============================================================================
// G4 batch "stats, recording, session" (Docs/T6ServerGame.md), recording / telemetry group: the match recorder and
// blackbox builtins, from t6mp.
//
// How retail holds the match recorder (t6mp, measured): ONE data block, the match_record DDL (ddl_mp/match_record.ddl)
// whose pointer lives at 0182d85c and whose buffer is 01814838 / 01814850. MatchRecord_Init (00802a80) loads it, and its
// only callers are 004fb190 (SV_SpawnServer 004a13e0 at 004a13f9, behind Com_SessionMode_IsOnlineGame 0043e970) and 00687650
// (a network-message handler). Every recorder entry point first tests that pointer (00410040, 00653180, 004d38c0, ...)
// or the online-game gate (0043e970, sSessionModeState bit 2) itself, so an offline / system-link game runs every one of
// them as a no-op, after the script parameters have been read (their type errors are script-visible).
//
// The port keeps that as the rule: <see cref="MatchRecorderEntry"/> is reached exactly where retail calls into the
// recorder; it returns when the session is not an online game (the DDL pointer is null in retail) and is a loud trap
// naming the recorder function when it is (the DDL buffer and the Demonware upload are not modelled; the port's
// SV_SpawnServer does not run MatchRecord_Init).
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>Com_SessionMode_IsOnlineGame && com_sv_running: the gate of the record* methods (t6mp 0043e970, then
    /// 00478710 on the dvar pointer 02562bc8 = sv_running).</summary>
    bool MatchRecorderRunning() => Com_SessionMode_IsOnlineGame() && DvarBool("sv_running");

    /// <summary>A call into the match recorder (the DDL at 0182d85c, MatchRecord_Init 00802a80). Offline: the DDL pointer is
    /// NULL (004fb190 is reached from SV_SpawnServer only for an online game), so the callee returns at once. Online: the
    /// recorder's buffer is not modelled -- a loud trap at the callee.</summary>
    void MatchRecorderEntry(uint callee, string what)
    {
        if (!Com_SessionMode_IsOnlineGame())
            return;
        OnlineGap(callee, $"{what}: the match recorder (ddl_mp/match_record.ddl, MatchRecord_Init 00802a80) of an online game is not modelled");
    }

    /// <summary>The player entity every record* method starts with (t6mp, e.g. 00826950..00826a00): a class other than 0 is the
    /// object error "not an entity" (006303e0, string c43d0c); a non-client entity "entity %i is not a player".</summary>
    uint RecordEntity(scr_entref_t entref)
    {
        if (entref.classnum != 0)
            GscVm.Scr_ObjectError(inst, "not an entity");
        uint ent = T6GameMemory.Ent(entref.entnum);
        if (mem.U32(ent + GE.client) == 0)
            GscVm.Scr_ObjectError(inst, $"entity {entref.entnum} is not a player");
        return ent;
    }

    /// <summary>The player entity of the GScr_* methods that use 0057df30 + Scr_Error: "not an entity", then the builtin's own
    /// text when the entity has no client.</summary>
    uint RecordEntityOrError(scr_entref_t entref, string notAPlayer)
    {
        if (entref.classnum != 0)
            GscVm.Scr_ObjectError(inst, "not an entity");
        uint ent = T6GameMemory.Ent(entref.entnum);
        if (mem.U32(ent + GE.client) == 0)
            GscVm.Scr_Error(inst, notAPlayer, false);
        return ent;
    }

    /// <summary>The gamerep threshold flags (t6mp 02f089a0, 15 bytes: gamerepthresholdexceeded 00848ca0 -> 004aabc0).</summary>
    readonly bool[] gamerepThresholdExceeded_ = new bool[GamerepThresholdCount];
    const int GamerepThresholdCount = 15;

    /// <summary>The demo file id (t6mp 03225378, 64 bits): set by demo recording, which the port does not run -- .bss zero.</summary>
    internal long DemoFileId { get; set; }

    internal bool GamerepThresholdExceeded(int index) => (uint)index < GamerepThresholdCount && gamerepThresholdExceeded_[index];

    void RegisterRecording()
    {
        RegisterRecordingMethods();
        RegisterRecordingFunctions();
    }

    void RegisterRecordingMethods()
    {
        // Shipped t6zm 00825470/008254f0/008255b0/008253c0. The managed
        // method catalog retains MP keys; real ZM addresses overlap unrelated MP
        // handlers (008255b0 is MP getplayercamerapos), so never alias globally.
        Method(0x00826e30, (g, entref) =>
        {
            g.RecordEntity(entref);
            if (g.MatchRecorderRunning())
                g.ZombieMatchRecorderEntry(0x005fc450, "recordplayerdeathzombies");
        });
        Method(0x00826ea0, (g, entref) =>
        {
            g.RecordEntity(entref);
            g.ZombieRecordStringHash(0);
            if (g.MatchRecorderRunning())
                g.ZombieMatchRecorderEntry(0x006bca10, "recordplayerdownzombies");
        });
        Method(0x00826f50, (g, entref) =>
        {
            g.RecordEntity(entref);
            uint target = g.Scr_GetEntity(0);
            if (g.mem.U32(target + GE.client) != 0 && g.MatchRecorderRunning())
                g.ZombieMatchRecorderEntry(0x004f6080, "recordplayerrevivezombies");
        });
        Method(0x00826d80, (g, entref) =>
        {
            g.RecordEntity(entref);
            if (!g.MatchRecorderRunning())
                return;
            GscVm.Scr_GetString(g.inst, 0);
            g.ZombieRecordStringHash(1);
            g.ZombieMatchRecorderEntry(0x005e4f50, "recordzombiezone");
        });

        // The record* methods that pass one string / integer to the recorder behind the online gate:
        // 00826950 recordgameevent(name) -> 00504420, 008269e0 recordkillmodifier(name) -> 006fe4f0 (strings, GScr_GetString(0));
        // 00826830 recordkillstreakevent(n) -> 0056d990, 008268c0 recordkillstreakendevent(n) -> 00430bd0,
        // 00826c50 recordmultikill(n) -> 00547fa0 (integers, Scr_GetInt(0)). The parameter is read only inside the gate.
        RecordParameterMethod(0x00826950, 0x00504420, "recordgameevent", integer: false);
        RecordParameterMethod(0x008269e0, 0x006fe4f0, "recordkillmodifier", integer: false);
        RecordParameterMethod(0x00826830, 0x0056d990, "recordkillstreakevent", integer: true);
        RecordParameterMethod(0x008268c0, 0x00430bd0, "recordkillstreakendevent", integer: true);
        RecordParameterMethod(0x00826c50, 0x00547fa0, "recordmultikill", integer: true);

        // 00826b00 recordloadoutperksandkillstreaks(primary, secondary, ... 4 weapon names, then 3 integers): every parameter is
        // read before the gate (four names through 0062c7f0, the weapon-name lookup -- a pure table lookup whose results
        // only the recorder call below consumes -- then three Scr_GetInt); the gate is the online game with a running server and
        // client.sess.sessionState (+0x5410) == 0 (playing); the recorder entry is 00528cb0.
        Method(0x00826b00, (g, entref) =>
        {
            g.RecordEntity(entref);
            for (uint i = 0; i < 4; ++i)
                GscVm.Scr_GetString(g.inst, i);
            for (uint i = 4; i < 7; ++i)
                GscVm.Scr_GetInt(g.inst, i);
            if (g.MatchRecorderRunning() && g.mem.I32(g.mem.U32(T6GameMemory.Ent(entref.entnum) + GE.client) + GC.sess_sessionState) == 0)
                g.MatchRecorderEntry(0x00528cb0, "recordloadoutperksandkillstreaks");
        });

        // 008217c0 bbclasschoice(classNum[, a, b]) (blackbox class choice): the entity checks, Scr_GetInt(0), and, when the
        // instance has more than one parameter, Scr_GetString(1) and (2) (their types are checked, the values unused). In between
        // retail builds the blackbox record on its stack (468ff0 class-info pointers, 574050 / 48b4d0 loadout item name lookups
        // into the item tables) and never reads it again: the bb* printing is compiled out of the release build. Those helpers are
        // pure table lookups (no state written, no script error path), so they are not run.
        Method(0x008217c0, (g, entref) =>
        {
            g.RecordEntity(entref);
            GscVm.Scr_GetInt(g.inst, 0);
            if (g.inst.gScrVmPub.outparamcount > 1)
            {
                GscVm.Scr_GetString(g.inst, 1);
                GscVm.Scr_GetString(g.inst, 2);
            }
        });

        // 00846050 gamehistorystartmatch(n): the entity ("not an entity"; "setdstat: entity must be a player entity" via
        // Scr_Error -- the text t6mp shares with setdstat), then scr_disableSetDStat (025e4588) clear and an online public game ->
        // 00455b20(entity.s.clientNum, n); the integer is read only behind the gate.
        Method(0x00846050, (g, entref) =>
        {
            g.RecordEntityOrError(entref, "setdstat: entity must be a player entity");
            if (g.StatDvar("scr_disableSetDStat") || !g.Com_SessionMode_IsOnlinePublicGame())
                return;
            GscVm.Scr_GetInt(g.inst, 0);
            g.OnlineGap(0x00455b20, "gamehistorystartmatch: the game history upload (6c85f0 / 91e260) of an online public game is not modelled");
        });

        // 008460e0 gamehistoryfinishmatch(a, b, c, d, e, f): the same entity and gates; behind them five integers and a float
        // (Scr_GetInt 0..4, Scr_GetFloat 5) go to 00455db0.
        Method(0x008460e0, (g, entref) =>
        {
            g.RecordEntityOrError(entref, "setdstat: entity must be a player entity");
            if (g.StatDvar("scr_disableSetDStat") || !g.Com_SessionMode_IsOnlinePublicGame())
                return;
            for (uint i = 0; i < 5; ++i)
                GscVm.Scr_GetInt(g.inst, i);
            GscVm.Scr_GetFloat(g.inst, 5);
            g.OnlineGap(0x00455db0, "gamehistoryfinishmatch: the game history upload of an online public game is not modelled");
        });

        // 008580a0 recordleaguepreloser(): the entity (0057df30; "RecordLeaguePreLoser: entity must be a player entity" via
        // Scr_Error), then the league arm: Com_GameMode_IsMode(6) (005b44c0), client.sess.connected == CON_CONNECTED (client + 0x5428),
        // and not 00607480(clientNum) (client_t + 0x4028c == 1: the Demonware stats state, never set here) -- it sends the server command
        // "_ \"3\" <leaguePoints>" built from the league team table (012ad7a8..) to the client. League play is not modelled.
        Method(0x008580a0, (g, entref) =>
        {
            uint ent = g.RecordEntityOrError(entref, "RecordLeaguePreLoser: entity must be a player entity");
            if (g.Com_GameMode_IsMode(6) && g.mem.I32(g.mem.U32(ent + GE.client) + GC.sess_connected) == CON_CONNECTED)
                throw Trap(0x00607480, "recordleaguepreloser: the league team data (012ad7a8, leagueTeamData) of a league match is not modelled");
        });

        // 008582d0 setnemesisxuid(xuidString): Scr_GetString(0) first, the entity (0057df30, "setnemesisxuid: entity must be a
        // player entity" via Scr_Error), then, for a non-empty string, "AfterActionReportStats.nemesisXuid" on the client's stats
        // DDL (the root state 02f615d4 walked with 004b3940, the string parsed base 16 by 005a2940) is written by 004b6060:
        // which returns at once unless the client_t's stats buffer is loaded (client_t + 0x4e050 == -1, + 0x4e054 == 0x1ff,
        // state >= 2): the Demonware stats load, online only.
        Method(0x008582d0, (g, entref) =>
        {
            ReadOnlySpan<byte> xuid = GscVm.Scr_GetString(g.inst, 0);
            g.RecordEntityOrError(entref, "setnemesisxuid: entity must be a player entity");
            if (xuid.Length != 0 && g.Com_SessionMode_IsOnlineGame())
                g.OnlineGap(0x004b6060, "setnemesisxuid: the client's stats buffer (client_t + 0x40298, loaded by the Demonware stats read) is not modelled");
        });
    }

    // One record* method with one parameter behind the gate (see RegisterRecordingMethods).
    void RecordParameterMethod(uint handler, uint recorderEntry, string name, bool integer)
    {
        Method(handler, (g, entref) =>
        {
            g.RecordEntity(entref);
            if (!g.MatchRecorderRunning())
                return;
            if (integer)
                GscVm.Scr_GetInt(g.inst, 0);
            else
                GscVm.Scr_GetString(g.inst, 0);
            g.MatchRecorderEntry(recorderEntry, name);
        });
    }

    void RegisterRecordingFunctions()
    {
        // Distinct shipped ZM server wrappers. Every parameter read follows
        // online && com_sv_running; there is no additional zombie-bit gate.
        Fn(0x00854280, g =>
        {
            if (!g.MatchRecorderRunning())
                return;
            GscVm.Scr_GetInt(g.inst, 0);
            g.ZombieMatchRecorderEntry(0x006a35b0, "recordnumzombierounds");
        });
        Fn(0x008543d0, g =>
        {
            if (!g.MatchRecorderRunning())
                return;
            GscVm.Scr_GetInt(g.inst, 3);
            GscVm.Scr_GetString(g.inst, 2);
            GscVm.Scr_GetString(g.inst, 1);
            GscVm.Scr_GetString(g.inst, 0);
            g.ZombieMatchRecorderEntry(0x005dd920, "recordmatchsummaryzombieendgamedata");
        });
        Fn(0x00854490, g =>
        {
            if (g.MatchRecorderRunning())
                g.ZombieMatchRecorderEntry(0x00560740, "recordmatchinit");
        });
        Fn(0x00854430, g =>
        {
            if (g.MatchRecorderRunning())
                g.ZombieMatchRecorderEntry(0x00408330, "recordzombieroundstart");
        });
        Fn(0x00854460, g =>
        {
            if (g.MatchRecorderRunning())
                g.ZombieMatchRecorderEntry(0x00527d00, "recordzombieroundend");
        });

        // 0084c9e0 adddemobookmark(nine integers[, a tenth]): behind 0069dc50 (false when 0043b6d0, else the online-game test
        // 0043e970 and more) and 0063d100 (demo recording state 030f4404 == 1): the integers go to 0048fca0 (the demo bookmark
        // list). Neither gate holds for an offline game, and no parameter is read before them.
        Fn(0x0084c9e0, g =>
        {
            if (!g.Com_SessionMode_IsOnlineGame())
                return;
            g.OnlineGap(0x0069dc50, "adddemobookmark: demo recording (030f4404, the demo bookmark list 0048fca0) of an online game is not modelled");
        });

        // 00847e30 getdemofileid(): Scr_AddString(va("%lld", demoFileId)) -- the 64-bit id at 03225378 (set by demo recording).
        Fn(0x00847e30, g => GscVm.Scr_AddString(g.inst, B(g.DemoFileId.ToString(System.Globalization.CultureInfo.InvariantCulture))));

        // 00848ca0 gamerepthresholdexceeded(index): Scr_GetInt(0), then 004aabc0: flags[index] = 1 when index <= 14.
        Fn(0x00848ca0, g =>
        {
            int index = GscVm.Scr_GetInt(g.inst, 0);
            if ((uint)index < GamerepThresholdCount)
                g.gamerepThresholdExceeded_[index] = true;
        });

        // 008581f0 incrementcounter(name, value): Scr_GetString(0), Scr_GetInt(1); for value > 0 the counter id (005f6900: the
        // name in the gamerep config rawfile) and 005d44e0 adds it to the counter table -- which returns at once while the
        // gamerep switch (02f0a3d4) is 0. The switch is set by 00419950 (the gamerep config rawfile loaded at DB load,
        // callers 0068fd90 / 00922970 ...), which the port does not run: the table is not modelled, the call has no effect a
        // script can observe (the counters only feed the online gamerep upload).
        Fn(0x008581f0, g =>
        {
            GscVm.Scr_GetString(g.inst, 0);
            GscVm.Scr_GetInt(g.inst, 1);
            g.PortOmitted(0x005d44e0, "incrementcounter / gamerep counters", "the gamerep config (00419950) is not loaded; the counters feed the online gamerep upload only");
        });

        // 008540c0 recordmatchbegin(): a jump to 005495b0 (the recorder's begin-match writes behind 0043e970).
        Fn(0x008540c0, g => g.MatchRecorderEntry(0x005495b0, "recordmatchbegin"));

        // 00855830 recordmatchrecorderincrementheaderstat(name, n): behind 0043e970 and sv_running: Scr_GetInt(1), Scr_GetString(0),
        // then 00410040 (the recorder).
        Fn(0x00855830, g =>
        {
            if (!g.MatchRecorderRunning())
                return;
            GscVm.Scr_GetInt(g.inst, 1);
            GscVm.Scr_GetString(g.inst, 0);
            g.MatchRecorderEntry(0x00410040, "matchrecorderincrementheaderstat");
        });

        // 008556f0 recordgameresult(team): Scr_GetConstString(0) (draw / allies / axis / team3..team8, else 0), then 00653180
        // (the recorder: isDraw / winningTeam), which tests the DDL pointer.
        Fn(0x008556f0, g =>
        {
            GscVm.Scr_GetConstString(g.inst, 0);
            g.MatchRecorderEntry(0x00653180, "recordgameresult");
        });

        // 00854070 recordplayermatchend(player): Scr_GetEntity(0) ("recordplayermatchend Error: param 0 is not an entity." /
        // "... is not an player." as parameter errors), then 004ed570(client) (UTCLeaveTime ... behind 0043e970).
        Fn(0x00854070, g =>
        {
            uint ent = g.Scr_GetEntity(0);
            if (ent == 0)
                GscVm.Scr_ParamError(g.inst, 0, "recordplayermatchend Error: param 0 is not an entity.");
            if (g.mem.U32(ent + GE.client) == 0)
                GscVm.Scr_ParamError(g.inst, 0, "recordplayermatchend Error: param 0 is not an player.");
            g.MatchRecorderEntry(0x004ed570, "recordplayermatchend");
        });

        // 00853ff0 recordplayerstats(player, name, value): the entity as above ("recordPlayerStats Error: ..."), a string name
        // (parameter error index 1), Scr_GetInt(2), then 004d38c0 (behind 0043e970 and the recorder DDL).
        Fn(0x00853ff0, g =>
        {
            uint ent = g.Scr_GetEntity(0);
            if (ent == 0)
                GscVm.Scr_ParamError(g.inst, 0, "recordPlayerStats Error: param 0 is not an entity.");
            if (g.mem.U32(ent + GE.client) == 0)
                GscVm.Scr_ParamError(g.inst, 0, "recordPlayerStats Error: param 0 is not an player.");
            GscVm.Scr_GetString(g.inst, 1);
            GscVm.Scr_GetInt(g.inst, 2);
            g.MatchRecorderEntry(0x004d38c0, "recordplayerstats");
        });

        // 00853e00 skillupdate(a, b): Scr_GetInt(1) first, then Com_GameMode_IsMode(0) (005b44c0) and 00627090 (an online public
        // game, game mode 0 and the profile DDL's skill_rating / skill_variance members at 02f615d4); behind them the
        // per-client skill rating is computed (004c9330) and written (006cc630). Skill ratings belong to Demonware matchmaking.
        Fn(0x00853e00, g =>
        {
            GscVm.Scr_GetInt(g.inst, 1);
            if (g.Com_GameMode_IsMode(0) && g.Com_SessionMode_IsOnlinePublicGame())
                g.OnlineGap(0x00627090, "skillupdate: the skill rating update (004c9330 / 006cc630 over the profile DDL) of an online public game is not modelled");
        });
    }

    int ZombieRecordStringHash(uint index)
    {
        uint value = GscVm.Scr_GetConstString(inst, index);
        return value == 0 ? 0 : T6UiAssets.ComHashString(inst.sl.SL_ConvertToString(value));
    }

    void ZombieMatchRecorderEntry(uint callee, string what)
    {
        if (!Com_SessionMode_IsOnlineGame())
            return;
        OnlineGap(callee, $"{what}: the Zombies match recorder DDL (0180375c, buffer/root 017ea738/017ea750) of an online game is not modelled");
    }
}
