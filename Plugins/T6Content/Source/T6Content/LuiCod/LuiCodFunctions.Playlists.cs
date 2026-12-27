using System.Text;
using T6.Content.Hks;
using static T6.Content.Hks.Hks;
using static T6.Content.LuiCod.LuiCodExpDataType;

namespace T6.Content.LuiCod;

// ============================================================================
// O2b: the playlist front end of the online menus (Find Match): the Engine.* playlist bindings, the playlist rules / selection / map vote of the
// party, the connect screen's playlist gametype and the playlist UI expressions. The pure logic is PlaylistUi.cs over the O2a data model
// (Playlists.cs). Evidence tags: [recomp] = the recomp's client / engine sources, [recomp-unproven] = Demonware-adjacent recomp code (the
// reconstruction lui_cod_playlists_client.cpp, written against the installed Steam t6mp), [I] = inferred, [NEW] = NOT RETAIL.
// Registered addresses are the port's reference-image addresses of LuiCodRegister.Table.g.cs. GetMatchmakingProgress (00980610) and SearchTime
// (00970710) answer the O6 search's progress / seconds (Party.Matchmaking.cs).
// ============================================================================

internal sealed partial class LuiCodEngine
{
    /// <summary>NOT RETAIL: the loaded playlists of the running mode with their UI logic (null until first asked).</summary>
    public T6PlaylistUi? playlistUi_notRetail;

    /// <summary>Tests: the environment the playlist UI reads instead of the live one.</summary>
    public IPlaylistUiEnv? playlistEnv_notRetail;
}

/// <summary>The playlists of the running mode: loading, the live environment and the live rules sink.</summary>
internal static class LuiCodPlaylists
{
    static LuiCodEngine E => LuiCodEngine.Current;

    static Dvar? Find(string name) => Dvars.Current.Dvar_FindVar(Encoding.ASCII.GetBytes(name));

    internal static bool DvarBool(string name) => Find(name) is { } d && Dvars.Dvar_GetBool(d);

    internal static byte[] Lat(string s) => Encoding.Latin1.GetBytes(s);

    /// <summary>The playlist UI of the running mode, loading main/playlists_{mp,zm}.info from the GAME root on first use (NOT RETAIL: retail
    /// fetched them from Demonware storage). A missing or malformed file leaves the playlists not loaded (<see cref="T6Playlists.HavePlaylists"/>
    /// false) and the reason is printed.</summary>
    public static T6PlaylistUi Ui()
    {
        var e = E;
        if (e.playlistUi_notRetail is { } ui)
            return ui;
        bool zombies = e.ModeProfile.IsZombies;
        var playlists = new T6Playlists(new LivePlaylistHost(zombies));
        // Retail wire: the playlists are the online WAD's (LiveStorage_ProcessOnlineWAD 007f12b0, InstallRetail); the local file is never used. Until the WAD is read there are none.
        string? root = T6RetailWire.Enabled ? null : T6ContentPlugin.CurrentGameRoot ?? PlaylistFiles.FindGameRoot(Directory.GetCurrentDirectory());
        byte[]? file = root is null ? null : PlaylistFiles.TryRead(root, zombies);
        if (T6RetailWire.Enabled)
            LuiCodSeam.Print("T6 Playlists: retail wire: no playlists until the online WAD is read\n");
        else if (file is null)
            LuiCodSeam.Print($"T6 Playlists: {PlaylistFiles.FileName(zombies)} not found (GAME root {root ?? "unknown"}): no playlists\n");
        else
        {
            try
            {
                playlists.Load(file);
            }
            catch (PlaylistException ex)
            {
                LuiCodSeam.Print($"T6 Playlists: {PlaylistFiles.FileName(zombies)}: {ex.Message}\n");
            }
            foreach (var m in playlists.Messages)
                LuiCodSeam.Print(m.Text);
            LuiCodSeam.Print($"T6 Playlists: {PlaylistFiles.FileName(zombies)} loaded from {root}: have={playlists.HavePlaylists}, {playlists.SupercategoryCount} super categories, {playlists.CategoryCount} categories, {CountPopulated(playlists)} populated playlists, {playlists.Messages.Count} parser messages, hash 0x{playlists.FileHash:x8}\n");
        }
        ui = new T6PlaylistUi(playlists, e.playlistEnv_notRetail ?? new LivePlaylistEnv());
        e.playlistUi_notRetail = ui;
        return ui;
    }

    static int CountPopulated(T6Playlists playlists)
    {
        int n = 0;
        for (int id = 0; id < T6Playlists.MaxPlaylists; ++id)
            if (playlists.Playlist(id).NumEntries != 0)
                ++n;
        return n;
    }

    /// <summary>The one line a playlist binding logs per distinct answer: what the Lua asked and what it got (a menu that shows no entries is then never silent).</summary>
    internal static void LogAnswer(string binding, string arguments, string answer)
    {
        if (s_loggedAnswers.Add(binding + "|" + arguments + "|" + answer))
            LuiCodSeam.Print($"T6 Playlists: Engine.{binding}({arguments}) -> {answer}\n");
    }
    static readonly HashSet<string> s_loggedAnswers = new(StringComparer.Ordinal);

    /// <summary>Replaces the loaded playlists (tests, a reload).</summary>
    public static void Install(T6PlaylistUi? ui) => E.playlistUi_notRetail = ui;

    /// <summary>
    /// Retail wire: installs the playlists of the online WAD (LiveStorage_ProcessOnlineWAD 007f12b0, source_part83.cpp:760-766: s_canSetConfigDvars = true,
    /// Playlist_ParsePlaylists(entry), s_havePlaylists = totalEntries > 0). The entry is Playlist_GetPlaylistFilename: playlists_zm.info / playlists_mp.info. False when the WAD has
    /// none or the parse leaves no entries.
    /// </summary>
    public static bool InstallRetail(T6RetailWad wad, bool zombies)
    {
        var entry = wad.Find(PlaylistFiles.FileName(zombies));
        if (entry is null)
        {
            LuiCodSeam.Print($"T6 Playlists: the online WAD has no {PlaylistFiles.FileName(zombies)}\n");
            return false;
        }
        LuiCodParty.DumpOnlinePlaylists(entry);
        var playlists = new T6Playlists(new LivePlaylistHost(zombies));
        try
        {
            playlists.Load(entry.Data);
        }
        catch (PlaylistException ex)
        {
            LuiCodSeam.Print($"T6 Playlists: online {entry.Name}: {ex.Message}\n");
            return false;
        }
        foreach (var m in playlists.Messages)
            LuiCodSeam.Print(m.Text);
        LuiCodSeam.Print($"T6 Playlists: online {entry.Name} installed: version {playlists.VersionNumber}, {CountPopulated(playlists)} populated playlists\n");
        Install(new T6PlaylistUi(playlists, E.playlistEnv_notRetail ?? new LivePlaylistEnv()));
        return CountPopulated(playlists) > 0;
    }
}

/// <summary>The host services of the playlist parser / selection over the running engine.</summary>
internal sealed class LivePlaylistHost(bool zombies) : IPlaylistHost
{
    readonly MsvcRand rand_ = new((uint)Environment.TickCount);
    static LuiCodEngine E => LuiCodEngine.Current;
    public bool ZombiesMode { get; } = zombies;
    public string Language => "english";
    public int GetMapIndex(string map) => LuiCodHost.Live_GetMapIndex_desc(Encoding.Latin1.GetBytes(map));
    public int MapPack(int index) => LuiCodHost.MapRichPresenceMapPack_desc(index);
    public int OwnedPackMask => LuiCodContent.Content_GetOwnedPackFlags();
    public bool AllowDevMaps => LuiCodPlaylists.DvarBool("playlist_allowdevmaps");
    public bool PartyLinearMapCycle => LuiCodPlaylists.DvarBool("party_linearMapCycle");
    public bool PartyLinearMapCycleRandom => LuiCodPlaylists.DvarBool("party_linearMapCycleRandom");
    public int Rand() => rand_.Next();
    public void SetDvarFromString(string name, string value) =>
        Dvars.Current.Dvar_SetFromStringByName(LuiCodPlaylists.Lat(name), LuiCodPlaylists.Lat(value));
    public bool DvarExists(string name) => Dvars.Current.Dvar_FindVar(LuiCodPlaylists.Lat(name)) != null;
    public int ProfileSettingByName(string name) => E.GamerProfile.GamerProfile_GetSettingByName(LuiCStr.Copy(LuiCodPlaylists.Lat(name)));
}

/// <summary>The live party / stats / content state the playlist UI reads.</summary>
internal sealed class LivePlaylistEnv : IPlaylistUiEnv
{
    static LuiCodEngine E => LuiCodEngine.Current;
    public bool UserReady(int controller) => controller == 0 && E.LiveStats_CanPerformStatOperation_desc(0);
    public int Rank(int controller) => UserReady(controller)
        ? LuiCodParty.CL_GetRankForXp_NotRetail((int)LuiCodParty.LiveStats_GetIntPlayerStatFromBuffer_NotRetail("RANKXP", E.liveStatsBuffer_notRetail))
        : 0;
    public int Prestige(int controller) => UserReady(controller)
        ? (int)LuiCodParty.LiveStats_GetIntPlayerStatFromBuffer_NotRetail("PLEVEL", E.liveStatsBuffer_notRetail)
        : 0;
    static uint RunningParty => LuiCodParty.Party_GetRunningInParty_desc() is var p && p != 0 ? p : LuiCodParty.g_partyData;
    public int PartySize
    {
        get
        {
            uint party = LuiCodParty.Party_GetRunningInParty_desc();
            return party == 0 ? 1 : Math.Max(1, LuiCodParty.Party_CountMembersEvenIfInactive(party));
        }
    }
    public int MaxLocalPlayers => LuiCodParty.DvarInt("party_maxlocalplayers"u8);
    public int AvailablePacks => LuiCodContent.Content_GetAvailablePackFlags();
    public int PartyPacks => LuiCodParty.Party_FullPartyMapPackFlags_desc(RunningParty);
    public int UserTier => 0;
    public bool FinishedSolo(int controller) => true;   // NOT RETAIL: the campaign stats are not part of the port
}

/// <summary>Playlist_RunRules' effects on the running engine, in retail order.</summary>
internal sealed class LiveRulesSink(int controller) : IPlaylistRulesSink
{
    static LuiCodEngine E => LuiCodEngine.Current;
    public void SetStringDvar(string name, string value)
    {
        if (Dvars.Current.Dvar_FindVar(LuiCodPlaylists.Lat(name)) is { } d)
            Dvars.Current.Dvar_SetStringFromSource(d, LuiCodPlaylists.Lat(value));
    }
    public void SetZmLocationContext(string startLocation) { }   // NOT RETAIL: Live_SetZmLocationContext feeds the matchmaking attribute (O3 reads ui_zm_mapstartlocation)
    public void SetGametypeSettings(string scriptName)
    {
        E.GametypeSettings.Com_GametypeSettings_SetGametype(LuiCodPlaylists.Lat(scriptName), true, false);
        // NOT RETAIL: the Zombies game mode picker of the front end (the Lua GameTypes / GameTypeGroups tables) sets ui_zm_gamemodegroup
        // together with ui_gametype. A public match starts from the playlist entry alone, so the group follows the entry's gametype here;
        // left at its default (zclassic) the server scripts (which key the group) and the client scripts (which key the gametype) disagree
        // on the registered client fields and the level overlay zone is the wrong one.
        string? group = scriptName switch
        {
            "zclassic" => "zclassic",
            "zstandard" => "zsurvival",
            "zgrief" or "zcleansed" or "zmeat" => "zencounter",
            _ => null,
        };
        if (group != null && (E.sessionModeState & 0x10) != 0)
            SetStringDvar("ui_zm_gamemodegroup", group);
    }
    public void LiveSetGametype(string scriptName) { }           // NOT RETAIL: the matchmaking info's gametype id is not modelled (Live_SetCurrentGametype)
    public void ExecuteCommand(string commandLine) => E.Cmd.Cmd_ExecuteSingleCommandInternal(0, controller, 0, LuiCodPlaylists.Lat(commandLine), false);
    public void ExecuteBuffer(string rules) => E.Cmd.Cbuf_ExecuteBuffer(0, controller, LuiCodPlaylists.Lat(rules));
    public bool WagerMode => (E.gameModeState & 8) != 0;
    public void SetWagerBet(int bet)
    {
        if (Dvars.Current.Dvar_FindVar("scr_wagerBet"u8) is { } d)
            Dvars.Current.Dvar_SetIntFromSource(d, bet, DvarSetSource.Internal);
    }
    public void DoubleXpSetServerGroupMasks() { }                // NOT RETAIL: no double XP groups (Demonware)
    public bool PartyChecksRulesAlways => (E.gameModeState & 0x40) == 0 && LuiCodPlaylists.DvarBool("tu2_partyCheckRulesAlways");
    public bool CheckPlaylistRules() => LuiCodParty.Party_CheckPlaylistRules_desc(controller);
}

internal static partial class LuiCodParty
{
    // The lobby's playlist entry bookkeeping (g_lobbyData): lastEntries (+0xb2ac, 8 bytes), currentEntry (+0xb2b4).
    static int LobbyCurrentEntryIndex() => (int)(M.U32(g_lobbyData + 0xb2b4) & 7);
    static int LobbyPreviousEntryIndex() { int c = LobbyCurrentEntryIndex(); return c == 0 ? 7 : c - 1; }

    /// <summary>The playlist entry the lobby is on (lastEntries[currentEntry]); 0xff when none was chosen.</summary>
    internal static int Playlist_CurrentLobbyEntry_desc() => M.U8(g_lobbyData + 0xb2ac + (uint)LobbyCurrentEntryIndex());

    /// <summary>Playlist_RunRules (recomp 006bab60) on the selected playlist [recomp]; false when no playlist is loaded / selectable (NOT RETAIL
    /// guard) or the rules faulted (Com_Error).</summary>
    internal static bool Playlist_RunRules(int controller, int entry)
    {
        var ui = LuiCodPlaylists.Ui();
        int id = ui.Playlists.SelectedPlaylistId;
        if (!ui.Playlists.HavePlaylists || ui.Playlists.GetNumEntries(id) == 0)
            return false;
        try
        {
            return ui.Playlists.RunRules(new LiveRulesSink(controller), entry);
        }
        catch (PlaylistException ex)
        {
            Lui.Lui.Com_Error(ex.Fatal ? 0 : 1, ex.Message);
            return false;
        }
    }

    /// <summary>Party_CheckPlaylistRules (recomp 004f2bf0) [recomp]: outside an online session, or with the playlists loaded: true. Otherwise the
    /// party is stopped (tu2_stopPartyForPlaylistRules), then a delayed Com_Error (tu2_delayComErrorForPlaylistRules) or an immediate one, false.
    /// The text is the "fetching" description (empty in the recomp); NOT RETAIL: EXE_NO_SESSIONS_FOUND_UNABLE_TO_HOST so the error says something.</summary>
    internal static bool Party_CheckPlaylistRules_desc(int controller)
    {
        _ = controller;
        if (!Live_IsOnlineModeEnabled() || LuiCodPlaylists.Ui().Playlists.HavePlaylists)
            return true;
        if (LuiCodPlaylists.DvarBool("tu2_stopPartyForPlaylistRules"))
            Party_StopParty(g_lobbyData, false);
        if (LuiCodPlaylists.DvarBool("tu2_delayComErrorForPlaylistRules"))
        {
            Live_DelayedComError("EXE_NO_SESSIONS_FOUND_UNABLE_TO_HOST"u8);
            return false;
        }
        Lui.Lui.Com_Error(1, "EXE_NO_SESSIONS_FOUND_UNABLE_TO_HOST");
        return false;
    }

    /// <summary>Party_SetupPlayList (recomp 004fab10) [recomp]: entry 0xff or a rules run that succeeded, outside league play with
    /// tu2_partyCheckRulesOnSetup: Party_CheckPlaylistRules; then party_mapname / party_gametype from ui_mapname / ui_gametype.</summary>
    internal static void Party_SetupPlayList_desc(int controller, int entry)
    {
        bool check = entry == 0xff || Playlist_RunRules(controller, entry);
        if (check && !GameModeIsMode(6) && LuiCodPlaylists.DvarBool("tu2_partyCheckRulesOnSetup"))
            Party_CheckPlaylistRules_desc(controller);
        Party_SetMapName_desc(Dvars.Dvar_GetString(Dv("ui_mapname"u8)));
        Party_SetGametypeName_desc(Dvars.Dvar_GetString(Dv("ui_gametype"u8)));
    }

    /// <summary>Party_ChoosePlaylistEntry (recomp 004fabf0) [recomp]: league play picks by the members' recent entries, else by the weights
    /// excluding the last two entries. A faulting selection (no entries) is a Com_Error and answers 0xff.</summary>
    internal static int Party_ChoosePlaylistEntry_desc()
    {
        var pl = LuiCodPlaylists.Ui().Playlists;
        try
        {
            if (GameModeIsMode(6))
            {
                var members = new PlaylistPartyMember[T6Playlists.MaxPartyMembers];
                for (int i = 0; i < members.Length; ++i)
                {
                    uint m = Member(g_lobbyData, i);
                    members[i] = new PlaylistPartyMember(M.U8(m), M.U8(m + 0x13d), M.U8(m + 0x13e), M.U8(m + 0x13f));
                }
                return pl.ChooseEntry(members.Length, members);
            }
            return pl.ChooseEntry(M.U8(g_lobbyData + 0xb2ac + (uint)LobbyCurrentEntryIndex()),
                                  M.U8(g_lobbyData + 0xb2ac + (uint)LobbyPreviousEntryIndex()));
        }
        catch (PlaylistException ex)
        {
            Lui.Lui.Com_Error(ex.Fatal ? 0 : 1, ex.Message);
            return 0xff;
        }
    }

    /// <summary>Party_ChooseNextPlaylist (recomp 004fac50) = "xplaylistchoosegame" [recomp]: online only; a new entry advances currentEntry (mod 8).</summary>
    internal static void Party_ChooseNextPlaylist_desc(int controller)
    {
        if (!Live_IsOnlineModeEnabled())
            return;
        int entry = Party_ChoosePlaylistEntry_desc();
        if (M.U8(g_lobbyData + 0xb2ac + (uint)LobbyCurrentEntryIndex()) != entry)
        {
            int next = (LobbyCurrentEntryIndex() + 1) & 7;
            M.W32(g_lobbyData + 0xb2b4, (uint)next);
            M.W8(g_lobbyData + 0xb2ac + (uint)next, (byte)entry);
            PartyHost_GamestateChanged(g_lobbyData);
        }
        Party_SetupPlayList_desc(controller, entry);
    }

    /// <summary>Party_ChoosePreviousPlaylist (recomp 004fad10) = "xplaylistchoosepreviousgame" [recomp]: steps back one entry.</summary>
    internal static void Party_ChoosePreviousPlaylist_desc(int controller)
    {
        if (!Live_IsOnlineModeEnabled())
            return;
        int cur = LobbyCurrentEntryIndex(), prev = LobbyPreviousEntryIndex();
        M.W8(g_lobbyData + 0xb2ac + (uint)cur, 0xff);
        byte entry = M.U8(g_lobbyData + 0xb2ac + (uint)prev);
        M.W32(g_lobbyData + 0xb2b4, (uint)prev);
        PartyHost_GamestateChanged(g_lobbyData);
        Party_SetupPlayList_desc(controller, entry);
    }

    /// <summary>Party_ChooseNextAndPreviousPlaylist (recomp 004faca0) [recomp]: the next entry, then a second pick stored as the "previous" map vote
    /// candidate (lastEntries[currentEntry - 1]).</summary>
    internal static void Party_ChooseNextAndPreviousPlaylist_desc(int controller)
    {
        if (!Live_IsOnlineModeEnabled())
            return;
        Party_ChooseNextPlaylist_desc(controller);
        int entry = Party_ChoosePlaylistEntry_desc();
        M.W8(g_lobbyData + 0xb2ac + (uint)LobbyPreviousEntryIndex(), (byte)entry);
        PartyHost_GamestateChanged(g_lobbyData);
    }

    /// <summary>PartyHost_StartParty's online game-lobby arm (0x0042b8a7; recomp server 00504df0 [recomp-unproven] / the port's comment): the
    /// default_xboxlive.cfg config, the selected playlist validated, then the first two entries chosen. No playlists: EXE_NO_SESSIONS_FOUND_UNABLE_TO_HOST
    /// (the port's banner; the trigger is [I]).</summary>
    internal static void PartyHost_StartPartyPlaylistArm_desc(int controller)
    {
        var ui = LuiCodPlaylists.Ui();
        if (!ui.Playlists.HavePlaylists)
        {
            Live_DelayedComError("EXE_NO_SESSIONS_FOUND_UNABLE_TO_HOST"u8);
            return;
        }
        E.Cmd.Cmd_ExecuteSingleCommandInternal(0, controller, 0, "exec default_xboxlive.cfg"u8.ToArray(), false);
        E.Cmd.Cbuf_Execute(0, controller);
        ui.ValidatedPlaylistId(LuiCodSeam.Print);
        Party_ChooseNextAndPreviousPlaylist_desc(controller);
        PartyMatch_PublishLobbyInfo_NotRetail(controller);   // O6: playlist version / number, show in matchmaking, skill (the server's Live_SetPlaylistNum, 00504df0)
    }

    /// <summary>PartyHost_StartMatch 0x004b83a0 (tu9_rerunPlaylistRulesOnHost): the rules of the lobby's current entry run again on the host.</summary>
    internal static void PartyHost_RerunPlaylistRules_desc(int controller)
    {
        int entry = Playlist_CurrentLobbyEntry_desc();
        if (entry != 0xff)
            Playlist_RunRules(controller, entry);
    }

    /// <summary>The script name of the lobby's current playlist entry's gametype (the connect screen's online gametype), null without one [I].</summary>
    internal static string? Playlist_ConnectScreenGametype_desc()
    {
        var pl = LuiCodPlaylists.Ui().Playlists;
        int entry = Playlist_CurrentLobbyEntry_desc();
        if (!pl.HavePlaylists || entry == 0xff || pl.GetNumEntries(pl.SelectedPlaylistId) == 0)
            return null;
        try
        {
            string name = pl.GetScriptGameTypeName(entry);
            return name.Length == 0 ? null : name;
        }
        catch (PlaylistException)
        {
            return null;
        }
    }

    /// <summary>The map vote event of the lobby system update (LuiCodSystems.cs 00878870) [I]: both candidate maps chosen (the previous and the
    /// next entry), then "map_vote_set_votes_and_maps" {controller, votes1..3 (the tally of PartyHost_DetermineVoteWinner), prevmap, nextmap,
    /// prevgametype, nextgametype, vote}. The event's field names are not known (the Lua is not readable here).</summary>
    internal static bool Playlist_MapVoteEvent_desc(int controller, ReadOnlySpan<byte> root)
    {
        int prev = M.U8(g_lobbyData + 0xb2ac + (uint)LobbyPreviousEntryIndex());
        int next = M.U8(g_lobbyData + 0xb2ac + (uint)LobbyCurrentEntryIndex());
        if (prev == 0xff || next == 0xff)
            return false;
        var pl = LuiCodPlaylists.Ui().Playlists;
        int id = pl.SelectedPlaylistId;
        if (LuiCodSeam_BeginEvent(root, "map_vote_set_votes_and_maps"u8) == 0)
            return false;
        uint L = Lui.Lui.LUI_luaVM;
        Lui.Lui.LUI_SetTableInt("controller"u8, controller, L);
        // The field names are the ones CoD.MapVoter's handler reads (ui/t6/mapvoter.lua of the install, disassembled): selfVote, previousMapName / previousGametype,
        // nextMapName / nextGametype and the three counts it setText()s as numbers: previous (vote 2), next (vote 3), random = the rotational map (vote 1).
        Lui.Lui.LUI_SetTableInt("previousMapVoteCount"u8, Party_CountMapVotes_desc(g_lobbyData, 2), L);
        Lui.Lui.LUI_SetTableInt("nextMapVoteCount"u8, Party_CountMapVotes_desc(g_lobbyData, 3), L);
        Lui.Lui.LUI_SetTableInt("randomMapVoteCount"u8, Party_CountMapVotes_desc(g_lobbyData, 1), L);
        Lui.Lui.LUI_SetTableInt("selfVote"u8, M.I32(g_lobbyData + 0x9594), L);
        Lui.Lui.LUI_SetTableString("previousMapName"u8, LuiCodPlaylists.Lat(pl.Entry(id, prev).MapName), L);
        Lui.Lui.LUI_SetTableString("nextMapName"u8, LuiCodPlaylists.Lat(pl.Entry(id, next).MapName), L);
        Lui.Lui.LUI_SetTableString("previousGametype"u8, LuiCodPlaylists.Lat(pl.Entry(id, prev).Gametype), L);
        Lui.Lui.LUI_SetTableString("nextGametype"u8, LuiCodPlaylists.Lat(pl.Entry(id, next).Gametype), L);
        Lui.Lui.LUI_EndEvent(L);
        return true;
    }

    static int LuiCodSeam_BeginEvent(ReadOnlySpan<byte> root, ReadOnlySpan<byte> name) =>
        Lui.Lui.LUI_BeginEvent(root, name, Lui.Lui.LUI_luaVM);

    /// <summary>The map vote the local player cast (xpartyveto; the running lobby / party's veto, +0x9594).</summary>
    internal static int Party_LocalVote_desc()
    {
        uint party = Party_IsRunningInParty(g_lobbyData) ? g_lobbyData : g_partyData;
        return M.I32(party + 0x9594);
    }

    /// <summary>"xpartyveto &lt;0|1|2|3&gt;" (recomp CL_Live_PartyMapVeto 004dc830 [recomp]): fewer than 2 arguments prints the usage; else g_lobbyData.veto = atoi.</summary>
    static void CL_Live_PartyMapVeto_f(LuiCodCmd cmd)
    {
        if (cmd.Cmd_Argc() < 2)
        {
            LuiCodSeam.Print("Error: xpartyveto <0|1|2|3>\n");
            return;
        }
        int.TryParse(Encoding.ASCII.GetString(cmd.Cmd_Argv(1)), out int vote);
        if (M.I32(g_lobbyData + 0x9594) != vote)
            M.W32(g_lobbyData + 0x9594, (uint)vote);
    }

    /// <summary>The playlist commands at their retail registration points (t6mp client list): xplaylistchoosegame 007ebf90,
    /// xplaylistchoosepreviousgame 007ebfa0, xpartyveto 00696790.</summary>
    public static void Party_RegisterPlaylistCommands(LuiCodCmd cmd)
    {
        cmd.Cmd_AddCommand("xplaylistchoosegame", 0x007ebf90, _ => Party_ChooseNextPlaylist_desc(0));
        cmd.Cmd_AddCommand("xplaylistchoosepreviousgame", 0x007ebfa0, _ => Party_ChoosePreviousPlaylist_desc(0));
        cmd.Cmd_AddCommand("xpartyveto", 0x00696790, CL_Live_PartyMapVeto_f);
    }
}

internal static partial class LuiCodFunctions
{
    static int PlOptionalInt(uint L, int idx, int dflt)
    {
        uint o = lui_t0_arg(L, idx);
        return o == 0 ? dflt : hks_ftoi_trunc(hks_tonumber_obj(L, o));
    }

    static void PlSetText(uint L, ReadOnlySpan<byte> key, string text) =>
        Lui.Lui.LUI_SetTableString(key, text.Length == 0 ? ""u8 : LuiCodSeam.UI_SafeTranslateString(LuiCStr.Copy(LuiCodPlaylists.Lat(text))).Bytes, L);

    static void PlSetIcon(uint L, string iconName)
    {
        if (iconName.Length == 0)
            return;
        var assets = Lui.Lui.Assets ?? throw new InvalidOperationException("Lui.Assets is not set");
        L_push(L, HksObject.Of(HKS_TLIGHTUSERDATA, assets.FindMaterial(LuiCodPlaylists.Lat(iconName))));
        hks_setfield(L, -2, "icon"u8);
    }

    static void PlPushRows(uint L, IReadOnlyList<PlaylistRow> rows)
    {
        for (int i = 0; i < rows.Count; ++i)
        {
            var r = rows[i];
            lui_t0_pushnumber(L, i + 1);
            hks_createtable(L, 0, 0);
            Lui.Lui.LUI_SetTableInt("index"u8, r.Index, L);
            PlSetText(L, "name"u8, r.Name);
            PlSetText(L, "description"u8, r.Description);
            Lui.Lui.LUI_SetTableInt("playerCount"u8, r.PlayerCount, L);
            PlSetIcon(L, r.IconName);
            Lui.Lui.LUI_SetTableBool("locked"u8, r.Locked, L);
            if (r.LeagueId != 0)
            {
                Lui.Lui.LUI_SetTableInt("leagueID"u8, r.LeagueId, L);
                Lui.Lui.LUI_SetTableString("seasonName"u8, ""u8, L);
                Lui.Lui.LUI_SetTableString("leagueNews"u8, ""u8, L);
            }
            Lui.Lui.LUI_EndTable(L);
        }
    }

    // Engine.GetPlaylists([categoryId]) (reference 0096f4a0; installed 00938ad0 -> 007129b0) [recomp-unproven].
    [LuiCodFunction(0x0096f4a0)]
    public static int LUI_CoD_LuaCall_GetPlaylists(uint L)
    {
        int categoryFilter = PlOptionalInt(L, 1, -1);
        var rows = LuiCodPlaylists.Ui().GetPlaylists(LuiCodSeam.Com_ControllerIndexes_GetPrimary(), categoryFilter);
        LuiCodPlaylists.LogAnswer("GetPlaylists", categoryFilter.ToString(), $"{rows.Count} playlists");
        hks_createtable(L, 0, 0);
        PlPushRows(L, rows);
        return 1;
    }

    // Engine.GetPlaylistCategories([superCategoryId]) (0096f4f0; installed 00938b20 -> 007133b0) [recomp-unproven].
    [LuiCodFunction(0x0096f4f0)]
    public static int LUI_CoD_LuaCall_GetPlaylistCategories(uint L)
    {
        int superFilter = PlOptionalInt(L, 1, -1);
        var rows = LuiCodPlaylists.Ui().GetCategories(LuiCodSeam.Com_ControllerIndexes_GetPrimary(), superFilter);
        LuiCodPlaylists.LogAnswer("GetPlaylistCategories", superFilter.ToString(), $"{rows.Count} categories ({string.Join(", ", rows.Select(r => $"{r.Name}:{r.Playlists.Count} playlists{(r.Locked ? " locked" : "")}"))})");
        hks_createtable(L, 0, 0);
        for (int i = 0; i < rows.Count; ++i)
        {
            var r = rows[i];
            lui_t0_pushnumber(L, i + 1);
            hks_createtable(L, 0, 0);
            Lui.Lui.LUI_SetTableInt("index"u8, r.Index, L);
            PlSetText(L, "name"u8, r.Name);
            PlSetText(L, "description"u8, r.Description);
            Lui.Lui.LUI_SetTableInt("playerCount"u8, r.PlayerCount, L);
            PlSetIcon(L, r.IconName);
            Lui.Lui.LUI_SetTableBool("locked"u8, r.Locked, L);
            Lui.Lui.LUI_SetTableString("filter"u8, LuiCodPlaylists.Lat(r.Filter), L);
            // t6zm adds "ref" (the category's internal name; selectstartloczombie.lua runs string.gsub(category.ref, "_solo", "") on it); t6mp's builder 007133b0 has none
            // (recomp lui_cod_playlists_client.cpp, the BO2_ZM block).
            if (LuiCodEngine.Current.ModeProfile.IsZombies)
                Lui.Lui.LUI_SetTableString("ref"u8, LuiCodPlaylists.Lat(r.InternalName), L);
            Lui.Lui.LUI_SetTableBool("directtostore"u8, r.DirectToStore, L);
            if (r.DirectToStore)
            {
                PlSetText(L, "dlcRequiredPopupTitle"u8, r.DlcRequiredPopupTitle);
                PlSetText(L, "dlcRequiredPopupDesc"u8, r.DlcRequiredPopupDesc);
            }
            Lui.Lui.LUI_SetTableBool("partyMissingDLC"u8, r.PartyMissingDlc, L);
            Lui.Lui.LUI_BeginTable("playlists"u8, 0, 0, L);
            PlPushRows(L, r.Playlists);
            Lui.Lui.LUI_EndTable(L);
            Lui.Lui.LUI_EndTable(L);
        }
        return 1;
    }

    // Engine.GetPlaylistSuperCategories() (0096f540; installed 00938b70 -> 00712880) [recomp-unproven].
    [LuiCodFunction(0x0096f540)]
    public static int LUI_CoD_LuaCall_GetPlaylistSuperCategories(uint L)
    {
        var rows = LuiCodPlaylists.Ui().GetSuperCategories();
        LuiCodPlaylists.LogAnswer("GetPlaylistSuperCategories", "", $"{rows.Count} super categories ({string.Join(", ", rows.Select(r => $"#{r.Index} loadName='{r.LoadName}' filter='{r.Filter}' name='{r.Name}'"))})");
        hks_createtable(L, 0, 0);
        for (int i = 0; i < rows.Count; ++i)
        {
            var r = rows[i];
            lui_t0_pushnumber(L, i + 1);
            hks_createtable(L, 0, 0);
            Lui.Lui.LUI_SetTableInt("index"u8, r.Index, L);
            PlSetText(L, "name"u8, r.Name);
            Lui.Lui.LUI_SetTableString("loadName"u8, LuiCodPlaylists.Lat(r.LoadName), L);
            PlSetText(L, "description"u8, r.Description);
            Lui.Lui.LUI_SetTableInt("playerCount"u8, r.PlayerCount, L);
            PlSetIcon(L, r.IconName);
            Lui.Lui.LUI_SetTableString("filter"u8, LuiCodPlaylists.Lat(r.Filter), L);
            Lui.Lui.LUI_EndTable(L);
        }
        return 1;
    }

    // Engine.GetPlaylistID() (0096f560; installed 00938b90 -> 00712b90) [recomp-unproven].
    [LuiCodFunction(0x0096f560)]
    public static int LUI_CoD_LuaCall_GetPlaylistID(uint L)
    {
        lui_t0_pushnumber(L, LuiCodPlaylists.Ui().ValidatedPlaylistId(LuiCodSeam.Print));
        return 1;
    }

    // Engine.SetPlaylistID(id) (0096f590; installed 00938bc0 -> 00710250, then Playlist_RunRules(primary controller, 0) 007130e0) [recomp-unproven].
    // NOT RETAIL guard: an id outside 0..199 is ignored (retail indexes without a check).
    [LuiCodFunction(0x0096f590)]
    public static int LUI_CoD_LuaCall_SetPlaylistID(uint L)
    {
        var ui = LuiCodPlaylists.Ui();
        int id = PlOptionalInt(L, 1, 0);
        if ((uint)id >= T6Playlists.MaxPlaylists)
            return 0;
        ui.Playlists.SelectedPlaylistId = id;
        LuiCodParty.Playlist_RunRules(LuiCodSeam.Com_ControllerIndexes_GetPrimary(), 0);
        return 0;
    }

    // Engine.IsPlaylistLocked(controller, id) (0096f630; installed 00938c60 -> 00712650): the lock reason != 0 [recomp-unproven].
    [LuiCodFunction(0x0096f630)]
    public static int LUI_CoD_LuaCall_IsPlaylistLocked(uint L)
    {
        lui_t0_pushboolean(L, LuiCodPlaylists.Ui().IsLocked(PlOptionalInt(L, 1, 0), PlOptionalInt(L, 2, 0)) ? 1 : 0);
        return 1;
    }

    // The per-playlist getters (0097edf0 / 0097ee80 / 0097ef10 / 0097efa0 / 0097f030) [I]: the bodies are not readable; they answer for the
    // CURRENT playlist (s_playlistId) like their UI expression twins (GetPlaylistName 006e4a40 ..): "" without a loaded playlist. Arguments ignored
    // (a leading controller argument is the usual shape of these bindings).
    static int PlPushCurrentText(uint L, Func<T6PlaylistUi, PlaylistInfo, string> pick, bool translate)
    {
        var ui = LuiCodPlaylists.Ui();
        string text = ui.Current is { } p ? pick(ui, p) : "";
        LuiCStr s = LuiCStr.Copy(LuiCodPlaylists.Lat(text));
        lui_t0_pushstring(L, translate && text.Length != 0 ? LuiCodSeam.UI_SafeTranslateString(s) : s);
        return 1;
    }

    [LuiCodFunction(0x0097edf0)]
    public static int LUI_CoD_LuaCall_GetPlaylistName(uint L) => PlPushCurrentText(L, (_, p) => p.Name, true);

    [LuiCodFunction(0x0097ef10)]
    public static int LUI_CoD_LuaCall_GetPlaylistDesc(uint L) => PlPushCurrentText(L, (_, p) => p.Description, true);

    [LuiCodFunction(0x0097efa0)]
    public static int LUI_CoD_LuaCall_GetPlaylistIconName(uint L) => PlPushCurrentText(L, (_, p) => p.IconName, false);

    // Engine.GetPlaylistCategoryFilter(controller, playlistId): the Lua (publicgamelobby.lua, partylobby.lua) passes the playlist id as argument 2 and compares the answer
    // with CoD.PlaylistCategoryFilter ("playermatch" for Find Match, "leaguematch"); without that argument the current playlist (the older [I] reading). The popup
    // PlaylistSelectionPopup.lua lists only the categories whose "filter" equals that value, so the authored files must give their categories a filter line.
    [LuiCodFunction(0x0097f030)]
    public static int LUI_CoD_LuaCall_GetPlaylistCategoryFilter(uint L)
    {
        var ui = LuiCodPlaylists.Ui();
        int id = PlOptionalInt(L, 2, ui.Playlists.SelectedPlaylistId);
        string filter = "";
        if (ui.Playlists.HavePlaylists && (uint)id < T6Playlists.MaxPlaylists)
        {
            var p = ui.Playlists.Playlist(id);
            if (p.NumEntries != 0 && p.Category >= 0 && p.Category < ui.Playlists.CategoryCount)
                filter = ui.Playlists.Category(p.Category).Filter;
        }
        LuiCodPlaylists.LogAnswer("GetPlaylistCategoryFilter", id.ToString(), "'" + filter + "'");
        lui_t0_pushstring(L, LuiCStr.Copy(LuiCodPlaylists.Lat(filter)));
        return 1;
    }

    // GetPlaylistGameType([controller, playlistId]): with a playlist id (selectstartloczombie.lua calls Engine.GetPlaylistGameType(controller, option.index) for every playlist
    // of a start location and indexes CoD.Zombie.GameTypeGroups with the answer) the script name of that playlist's first entry's gametype; without one the gametype of the
    // lobby's current entry (entry 0 without one) [I].
    [LuiCodFunction(0x0097ee80)]
    public static int LUI_CoD_LuaCall_GetPlaylistGameType(uint L)
    {
        var pl = LuiCodPlaylists.Ui().Playlists;
        string name = "";
        uint idArg = lui_t0_arg(L, 2);
        if (idArg != 0 && pl.HavePlaylists)
        {
            int id = PlOptionalInt(L, 2, -1);
            if ((uint)id < T6Playlists.MaxPlaylists && pl.GetNumEntries(id) != 0)
                name = pl.FindGametype(pl.Entry(id, 0).Gametype).ScriptName;
            LuiCodPlaylists.LogAnswer("GetPlaylistGameType", id.ToString(), "'" + name + "'");
        }
        else if (pl.HavePlaylists && pl.GetNumEntries(pl.SelectedPlaylistId) != 0)
        {
            int entry = LuiCodParty.Playlist_CurrentLobbyEntry_desc();
            try
            {
                name = pl.GetScriptGameTypeName(entry == 0xff ? 0 : entry);
            }
            catch (PlaylistException)
            {
            }
        }
        lui_t0_pushstring(L, LuiCStr.Copy(LuiCodPlaylists.Lat(name)));
        return 1;
    }

    // Engine.GetVote (00980990) [I]: the map vote the local player cast (the lobby's veto: 0 none, 1 rotational, 2 previous, 3 next).
    [LuiCodFunction(0x00980990)]
    public static int LUI_CoD_LuaCall_GetVote(uint L)
    {
        lui_t0_pushnumber(L, LuiCodParty.Party_LocalVote_desc());
        return 1;
    }

    // Engine.GetPlaylistSuperCategoryID (0096f5d0) [I, evidence C]: no body is readable and its only recomp counterpart is the parser's
    // Playlist_GetSuperCategoryIdByName (006b78f0, exact case-sensitive name). A name (the `loadName` of GetPlaylistSuperCategories) answers the
    // super category's id; a number is taken as a category id and answers that category's super category (-1 when none / unknown). Unknown: -1.
    [LuiCodFunction(0x0096f5d0)]
    public static int LUI_CoD_LuaCall_GetPlaylistSuperCategoryID(uint L)
    {
        var pl = LuiCodPlaylists.Ui().Playlists;
        uint o = lui_t0_arg(L, 1);
        int id = -1;
        if (o != 0)
        {
            if (lui_cod_isnumber_obj(L, o))
            {
                int category = lui_t0_tointeger(L, 1);
                if (category >= 0 && category < pl.CategoryCount)
                    id = pl.Category(category).Supercategory;
            }
            else
            {
                LuiCStr name = lui_t0_tostring(L, 1);
                if (!name.IsNull)
                    id = pl.GetSuperCategoryIdByName(System.Text.Encoding.Latin1.GetString(name.Bytes));
            }
        }
        lui_t0_pushnumber(L, id);
        return 1;
    }

    // Engine.SearchTime (00970710) [I, O6]: the seconds the prober's search has run (T6MatchSearch.SearchSeconds); 0 without a search.
    [LuiCodFunction(0x00970710)]
    public static int LUI_CoD_LuaCall_SearchTime(uint L)
    {
        lui_t0_pushnumber(L, LuiCodParty.PartyMatch_SearchSeconds());
        return 1;
    }

    // Engine.GetMinimumContentMapPacks (t6mp 0097b0c0; recomp lui_cod_matchmaking_progress_client.cpp:289-294, dump 00944760): the packs every client has: the product's base
    // packs (0055eb80: MP 6, t6zm 007a9f30: Zombies 2) | 2. The stage function of ui_mp/t6/matchmaking.lua calls it (its absence was "Error calling SetupMatchmakingStage").
    [LuiCodFunction(0x0097b0c0)]
    public static int LUI_CoD_LuaCall_GetMinimumContentMapPacks(uint L)
    {
        bool zombies = (LuiCodEngine.Current.sessionModeState & 0x10) != 0;
        lui_t0_pushnumber(L, (zombies ? 2 : 6) | 2);
        return 1;
    }

    // Engine.GetDesiredContentMapPacks (t6mp 0097b0f0; recomp :296-301, dump 00944790): CL_Party_MatchmakingMapPacks(s_playlistId) = 005649b0, the packs of the desired lobby.
    [LuiCodFunction(0x0097b0f0)]
    public static int LUI_CoD_LuaCall_GetDesiredContentMapPacks(uint L)
    {
        lui_t0_pushnumber(L, LuiCodParty.Live_CurrentDesiredLobbyMapPackFlags_desc(LuiCodPlaylists.Ui().Playlists.SelectedPlaylistId));
        return 1;
    }
}

internal static partial class LuiCodUiExpr
{
    // GetPlaylistName (006e4a40 recomp; expression 333) / GetPlaylistCategoryName (expression 368) / GetPlaylistMaxPartySize (006e5010; expression
    // 161) of the selected playlist [recomp]: "" / 0 before the playlists loaded.
    internal static void GetPlaylistName(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack) =>
        lui_t0_expr_push_string(stack, LuiCStr.Copy(LuiCodPlaylists.Lat(LuiCodPlaylists.Ui().Current?.Name ?? "")));

    internal static void GetPlaylistCategoryName(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack)
    {
        var ui = LuiCodPlaylists.Ui();
        string text = "";
        if (ui.Current is { NumEntries: > 0 } p && p.Category >= 0 && p.Category < ui.Playlists.CategoryCount)
            text = ui.Playlists.Category(p.Category).LocalizedName;
        lui_t0_expr_push_string(stack, LuiCStr.Copy(LuiCodPlaylists.Lat(text)));
    }

    internal static void GetPlaylistMaxPartySize(int localClientNum, uint itemDef, LUI_CoD_OperandStack stack) =>
        lui_t0_expr_push(stack, VAL_INT, LuiCodPlaylists.Ui().CurrentMaxPartySize);

    internal static readonly LUI_CoD_ExpressionFunction s_GetPlaylistName = GetPlaylistName;
    internal static readonly LUI_CoD_ExpressionFunction s_GetPlaylistCategoryName = GetPlaylistCategoryName;
    internal static readonly LUI_CoD_ExpressionFunction s_GetPlaylistMaxPartySize = GetPlaylistMaxPartySize;
}
