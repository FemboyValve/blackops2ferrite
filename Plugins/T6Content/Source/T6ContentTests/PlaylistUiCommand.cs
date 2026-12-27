using System.Text;
using T6.Content.LuiCod;

// playlist-ui: the playlist front end logic (PlaylistUi.cs, LuiCodFunctions.Playlists.cs bindings' data) over an inline authored playlist
// file: listing with categories and DLC hiding, lock reasons (rank, prestige, party size, DLC, not ready), the GetPlaylistID fallback,
// SetPlaylistID's rules effects (recorded dvar / command calls), the lobby session flags and the map vote winner. Needs no install.
internal static class PlaylistUiCommand
{
    const string File = """
        version 1
        settings
        gametype tdm
        script tdm
        name english "Team Deathmatch"
        rule scr_tdm_scorelimit 7500

        supercategory standard
        name english "Standard"

        category core
        supercategory standard
        name english "Core"
        rule scr_core 1

        category packs
        supercategory standard
        name english "Packs"

        category vault
        supercategory standard
        name english "Vault"
        dlc 2
        hideifmissingdlc

        playlist 1
        name english "Loose"
        mp_raid,tdm,100

        playlist 2
        name english "Plain"
        category core
        rule scr_p2 1
        mp_raid,tdm,100

        playlist 3
        name english "Rank"
        category core
        unlockxp 5
        mp_raid,tdm,100

        playlist 4
        name english "Prestige"
        category core
        unlockPLevel 1
        mp_raid,tdm,100

        playlist 5
        name english "NoPrestige"
        category core
        unlockPLevel -1
        mp_raid,tdm,100

        playlist 6
        name english "Group"
        category core
        minparty 3
        maxparty 6
        mp_raid,tdm,100

        playlist 7
        name english "Duo"
        category core
        maxparty 2
        maxLocalPlayers 2
        mp_raid,tdm,100

        playlist 8
        name english "HiddenPack"
        category packs
        dlc 1
        hideifmissingdlc
        mp_raid,tdm,100

        playlist 9
        name english "LockedPack"
        category packs
        dlc 1
        mp_raid,tdm,100

        playlist 10
        name english "Vaulted"
        category vault
        mp_raid,tdm,100

        playlist 11
        name english "Solo"
        category core
        maxparty 1
        mp_raid,tdm,100
        """;

    sealed class Env : IPlaylistUiEnv
    {
        public bool Ready = true;
        public int RankValue, PrestigeValue, Party = 1, LocalPlayers = 1, Packs = 2, PartyPackValue = 2, Tier;
        public bool UserReady(int controller) => Ready;
        public int Rank(int controller) => RankValue;
        public int Prestige(int controller) => PrestigeValue;
        public int PartySize => Party;
        public int MaxLocalPlayers => LocalPlayers;
        public int AvailablePacks => Packs;
        public int PartyPacks => PartyPackValue;
        public int UserTier => Tier;
        public bool FinishedSolo(int controller) => true;
    }

    sealed class Sink : IPlaylistRulesSink
    {
        public readonly List<string> Calls = [];
        public bool WagerMode => false;
        public bool PartyChecksRulesAlways => false;
        public void SetStringDvar(string name, string value) => Calls.Add($"dvar {name}={value}");
        public void SetZmLocationContext(string startLocation) => Calls.Add($"zmctx {startLocation}");
        public void SetGametypeSettings(string scriptName) => Calls.Add($"gametype {scriptName}");
        public void LiveSetGametype(string scriptName) => Calls.Add($"live-gametype {scriptName}");
        public void ExecuteCommand(string commandLine) => Calls.Add($"cmd {commandLine}");
        public void ExecuteBuffer(string rules) => Calls.Add($"buf {rules}");
        public void SetWagerBet(int bet) => Calls.Add($"wager {bet}");
        public void DoubleXpSetServerGroupMasks() => Calls.Add("xp");
        public bool CheckPlaylistRules() => true;
    }

    static int failures_;

    static void Check(bool condition, string label)
    {
        if (condition)
            return;
        ++failures_;
        Console.Error.WriteLine("FAIL: " + label);
    }

    static void CheckEq<T>(T actual, T expected, string label) where T : notnull
    {
        if (EqualityComparer<T>.Default.Equals(actual, expected))
            return;
        ++failures_;
        Console.Error.WriteLine($"FAIL: {label}: expected [{expected}] actual [{actual}]");
    }

    static T6PlaylistUi Make(Env env, out T6Playlists playlists)
    {
        playlists = new T6Playlists(new PlaylistTableHost(false, 0xFE));
        playlists.Load(Encoding.Latin1.GetBytes(File.Replace("\r\n", "\n") + "\n"));   // the parser drops a last line without a newline
        return new T6PlaylistUi(playlists, env);
    }

    static string Ids(IEnumerable<PlaylistRow> rows) => string.Join(",", rows.Select(r => r.Index));

    static string Reasons(T6PlaylistUi ui, params int[] ids) => string.Join(",", ids.Select(i => ui.LockReason(0, i)));

    public static int Run()
    {
        var env = new Env();
        T6PlaylistUi ui = Make(env, out T6Playlists playlists);
        Check(playlists.ErrorCount == 0, "the inline file parses without errors: " + string.Join("|", playlists.Messages.Select(m => m.Text.Trim())));

        // Listing: DLC hiding (8 hidden without pack 1) and every populated playlist otherwise.
        CheckEq(Ids(ui.GetPlaylists(0, -1)), "1,2,3,4,5,6,7,9,10,11", "all playlists, pack 1 missing: 8 hidden");
        CheckEq(Ids(ui.GetPlaylists(0, 0)), "2,3,4,5,6,7,11", "category core only");
        env.Packs = 2 | 4;   // dlc 1 = bit (1 + 1)
        CheckEq(Ids(ui.GetPlaylists(0, 1)), "8,9", "packs category with pack 1 owned");
        env.Packs = 2;

        // Lock reasons at rank 0 / prestige 0 / party 1.
        CheckEq(Reasons(ui, 1, 2, 3, 4, 5, 6, 7, 9, 10, 11), "0,0,2,3,0,5,0,9,0,0", "lock reasons: rank 3, prestige 4, party too small 6, missing DLC 9");
        env.RankValue = 5;
        CheckEq(ui.LockReason(0, 3), 0, "rank 5 meets unlockxp 5");
        env.PrestigeValue = 1;
        CheckEq(ui.LockReason(0, 4), 0, "prestige 1 meets unlockPLevel 1");
        CheckEq(ui.LockReason(0, 5), PlaylistLock.Prestige, "prestige 1 is not below 1: unlockPLevel -1 locks");
        env.RankValue = env.PrestigeValue = 0;
        env.Party = 3;
        CheckEq(Reasons(ui, 6, 7, 11), "0,4,4", "party of 3: group ok, duo and solo too big");
        env.Party = 1;
        env.LocalPlayers = 2;
        CheckEq(ui.LockReason(0, 2), PlaylistLock.TooManyLocalPlayers, "two local players: an unset maxLocalPlayers is the parser default 1 (NewPlaylist), so reason 12");
        CheckEq(ui.LockReason(0, 7), 0, "maxLocalPlayers 2 allows two local players");
        env.LocalPlayers = 1;
        env.Packs = 2 | 4;
        CheckEq(ui.LockReason(0, 9), 0, "pack 1 owned: unlocked");
        env.Packs = 2;
        env.Ready = false;
        CheckEq(Reasons(ui, 2, 3, 99), "1,1,1", "not ready / bad id: reason 1");
        Check(ui.IsLocked(0, 2), "IsPlaylistLocked is reason != 0");
        env.Ready = true;
        var rows = ui.GetPlaylists(0, -1);
        Check(rows.First(r => r.Index == 3).Locked && !rows.First(r => r.Index == 2).Locked, "locked flag follows the reason");
        CheckEq(rows.First(r => r.Index == 2).PlayerCount, 0, "playerCount is 0 (NOT RETAIL: no population service)");

        // Categories: super category filter, DLC hiding of category 2, nested playlists.
        var cats = ui.GetCategories(0, -1);
        CheckEq(string.Join(",", cats.Select(c => c.Index)), "0,1", "categories: vault hidden without dlc 2");
        CheckEq(Ids(cats[0].Playlists), "2,3,4,5,6,7,11", "core nests its playlists");
        CheckEq(Ids(cats[1].Playlists), "9", "packs nests the visible playlist only");
        CheckEq(cats[0].Name, "Core", "category name");
        CheckEq(ui.GetCategories(0, 0).Count, 2, "super category 0 filter keeps both");
        CheckEq(ui.GetCategories(0, 5).Count, 0, "unknown super category: none");
        env.Packs = 2 | 8;
        CheckEq(string.Join(",", ui.GetCategories(0, -1).Select(c => c.Index)), "0,1,2", "dlc 2 owned: vault listed");
        env.Packs = 2;
        env.PartyPackValue = 2;
        Check(ui.GetCategories(0, -1).Count == 2, "party packs do not hide categories");
        var supers = ui.GetSuperCategories();
        CheckEq(supers.Count, 1, "one super category");
        CheckEq(supers[0].LoadName, "standard", "super category loadName");

        // GetPlaylistID: a valid id stays; an invalid one falls to the first populated categorised playlist (not the loose playlist 1).
        playlists.SelectedPlaylistId = 7;
        var printed = new List<string>();
        CheckEq(ui.ValidatedPlaylistId(printed.Add), 7, "valid id kept");
        CheckEq(printed.Count, 0, "nothing printed for a valid id");
        playlists.SelectedPlaylistId = 150;
        CheckEq(ui.ValidatedPlaylistId(printed.Add), 2, "invalid id: forced to the first categorised playlist");
        CheckEq(playlists.SelectedPlaylistId, 2, "the forced id is stored");
        Check(printed.Count == 2 && printed[0].StartsWith("Invalid setting for their playlist 150"), "the retail message is printed");

        // SetPlaylistID + Playlist_RunRules effects.
        playlists.SelectedPlaylistId = 2;
        var sink = new Sink();
        Check(playlists.RunRules(sink, 0), "RunRules answers true without the party check");
        CheckEq(sink.Calls[0], "dvar ui_mapname=mp_raid", "ui_mapname set from entry 0");
        Check(sink.Calls.Contains("gametype tdm") && sink.Calls.Contains("live-gametype tdm"), "gametype set");
        int cmd = sink.Calls.IndexOf("cmd exec default_xboxlive.cfg");
        int core = sink.Calls.FindIndex(c => c.StartsWith("buf ") && c.Contains("scr_core"));
        int plist = sink.Calls.FindIndex(c => c.StartsWith("buf ") && c.Contains("scr_p2"));
        int gt = sink.Calls.FindIndex(c => c.StartsWith("buf ") && c.Contains("scr_tdm_scorelimit"));
        Check(cmd >= 0 && core > cmd && plist > core && gt > plist, $"rules order: config, category, playlist, gametype ({cmd},{core},{plist},{gt})");
        Check(sink.Calls[^1] == "xp", "double XP masks last");

        // Party_GetLobbySessionFlags in game mode 3 (recomp 004f1500): 0x72f below a max party size of 2 or unloaded, else 0x42f.
        playlists.SelectedPlaylistId = 6;
        CheckEq(ui.WagerSessionFlags(), 0x42f, "max party 6: 0x42f");
        playlists.SelectedPlaylistId = 11;
        CheckEq(ui.WagerSessionFlags(), 0x72f, "max party 1: 0x72f");
        playlists.SelectedPlaylistId = 2;
        CheckEq(ui.WagerSessionFlags(), 0x72f, "max party 0: 0x72f");
        CheckEq(new T6PlaylistUi(new T6Playlists(new PlaylistTableHost(false, 0xFE)), env).WagerSessionFlags(), 0x72f, "playlists not loaded: 0x72f");
        CheckEq(new T6PlaylistUi(new T6Playlists(new PlaylistTableHost(false, 0xFE)), env).GetPlaylists(0, -1).Count, 0, "nothing listed before the load");

        // Map vote winner (PartyHost_DetermineVoteWinner 005095f0): 1 rotational, 2 previous, 3 next; ties go to 1 then 3.
        CheckEq(T6PlaylistUi.VoteWinner(1, 0, 0), 1, "vote 1 wins");
        CheckEq(T6PlaylistUi.VoteWinner(0, 0, 2), 3, "vote 3 wins");
        CheckEq(T6PlaylistUi.VoteWinner(0, 3, 1), 2, "vote 2 wins");
        CheckEq(T6PlaylistUi.VoteWinner(2, 2, 2), 1, "a three way tie goes to 1");
        CheckEq(T6PlaylistUi.VoteWinner(0, 1, 1), 3, "a 2 / 3 tie goes to 3");
        CheckEq(T6PlaylistUi.VoteWinner(0, 0, 0), 1, "no votes: 1");

        if (failures_ == 0)
            Console.WriteLine("playlist-ui: all checks passed");
        else
            Console.Error.WriteLine($"playlist-ui: {failures_} check(s) failed");
        return failures_ == 0 ? 0 : 1;
    }
}
