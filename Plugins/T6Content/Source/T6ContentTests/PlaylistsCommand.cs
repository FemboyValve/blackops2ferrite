using System.Text;
using T6.Content.LuiCod;

// playlists [<gameRoot>]: the playlist file reader and selection (Playlists.cs, Playlist_ParsePlaylists 006b7ab0 of the
// server image) over the project's authored files main/playlists_mp.info and main/playlists_zm.info (NOT RETAIL content).
// Golden parse of both files, weight selection with a seeded CRT rand, MarkEntryPlayed / ResetWeights cycles, rule
// buffers, malformed inputs with the retail messages, stable hashes. Needs no retail install.
internal static class PlaylistsCommand
{
    // SHA-256 of the checked-in LF bytes, first 32 bits big endian (PlaylistVersion.Compute). Editing an authored file changes
    // them: update these two numbers together with the golden counts below.
    const uint MpGoldenHash = 4123116829;
    const uint ZmGoldenHash = 3218667008;

    sealed class RecordingSink : IPlaylistRulesSink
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

    static T6Playlists Parse(string text, bool zombies, out PlaylistTableHost host, int owned = 0xFE, uint seed = 1) =>
        Parse(Encoding.Latin1.GetBytes(text), zombies, out host, owned, seed);

    static T6Playlists Parse(byte[] bytes, bool zombies, out PlaylistTableHost host, int owned = 0xFE, uint seed = 1)
    {
        host = new PlaylistTableHost(zombies, owned, seed);
        var playlists = new T6Playlists(host);
        playlists.Load(bytes);
        return playlists;
    }

    static bool Has(T6Playlists p, PlaylistMessageKind kind, string text) =>
        p.Messages.Any(m => m.Kind == kind && m.Text == text);

    static string Lf(byte[] bytes) => Encoding.Latin1.GetString(bytes).Replace("\r\n", "\n");

    public static int Run(string[] args)
    {
        failures_ = 0;
        string? root = args.Length > 0 ? args[0] : PlaylistFiles.FindGameRoot(Directory.GetCurrentDirectory())
            ?? PlaylistFiles.FindGameRoot(AppContext.BaseDirectory);
        if (root is null)
        {
            Console.Error.WriteLine("playlists: no main/playlists_mp.info found from the current directory (pass the GAME root)");
            return 1;
        }
        byte[] mpFile = PlaylistFiles.TryRead(root, false) ?? throw new FileNotFoundException(PlaylistFiles.PathIn(root, false));
        byte[] zmFile = PlaylistFiles.TryRead(root, true) ?? throw new FileNotFoundException(PlaylistFiles.PathIn(root, true));

        HashChecks(mpFile, zmFile);
        MpGolden(mpFile);
        ZmGolden(zmFile);
        MpSelection(mpFile);
        PartyAndMigration(mpFile);
        ZmCycle(zmFile);
        Rules(mpFile, zmFile);
        Malformed();
        Lines(mpFile, zmFile);

        if (failures_ == 0)
            Console.WriteLine("playlists: OK");
        return failures_ == 0 ? 0 : 1;
    }

    // ------------------------------------------------------------------------------------------------------------

    static void HashChecks(byte[] mp, byte[] zm)
    {
        // playlist_version is NOT RETAIL: the first 32 bits (big endian) of the SHA-256 of the file bytes.
        CheckEq(PlaylistVersion.Compute(Encoding.Latin1.GetBytes(Lf(mp))), MpGoldenHash, "mp golden hash (LF form)");
        CheckEq(PlaylistVersion.Compute(Encoding.Latin1.GetBytes(Lf(zm))), ZmGoldenHash, "zm golden hash (LF form)");
        CheckEq(PlaylistVersion.Compute(mp), PlaylistVersion.Compute(mp), "hash is stable");
        byte[] edited = (byte[])mp.Clone();
        edited[^2] ^= 1;
        Check(PlaylistVersion.Compute(edited) != PlaylistVersion.Compute(mp), "one changed byte changes the hash");
        T6Playlists p = Parse(mp, false, out _);
        CheckEq(p.FileHash, PlaylistVersion.Compute(mp), "Load stores the file hash");
        CheckEq(PlaylistFiles.FileName(false), "playlists_mp.info", "mp file name (006b75d0)");
        CheckEq(PlaylistFiles.FileName(true), "playlists_zm.info", "zm file name (006b75d0)");
    }

    static void MpGolden(byte[] mp)
    {
        T6Playlists p = Parse(mp, false, out PlaylistTableHost host);
        CheckEq(p.Messages.Count, 0, "mp parses without any message");
        Check(p.HavePlaylists, "mp: HavePlaylists after Load");
        CheckEq(p.VersionNumber, 1, "mp version line");
        CheckEq(p.GametypeCount, 9, "mp gametypes");
        CheckEq(p.CategoryCount, 4, "mp categories");
        CheckEq(p.SupercategoryCount, 2, "mp supercategories");
        CheckEq(p.MapListCount, 5, "mp map lists");
        CheckEq(p.TotalEntries, 285, "mp total entries");
        CheckEq(string.Join(",", p.DefinedPlaylists()), "1,2,3,4,5,6,7,8,9,10,20,21,22,23,40,41,42", "mp defined playlists");

        string[] gametypes = ["tdm", "dm", "dom", "conf", "koth", "ctf", "sd", "dem", "sab"];
        for (int i = 0; i < gametypes.Length; ++i)
        {
            CheckEq(p.Gametype(i).InternalName ?? "", gametypes[i], $"mp gametype {i} internal name");
            CheckEq(p.Gametype(i).ScriptName, gametypes[i], $"mp gametype {i} script");
            Check(p.Gametype(i).LocalizedName.Length > 0, $"mp gametype {i} has a localized name");
        }
        CheckEq(p.Gametype(0).LocalizedName, "Team Deathmatch", "mp tdm name");
        CheckEq(p.RulesText(p.Gametype(0).Rules), "scr_tdm_scorelimit 7500;scr_tdm_timelimit 10;", "mp tdm rules");
        CheckEq(p.RulesText(p.Gametype(6).Rules), "scr_sd_roundlimit 0;scr_sd_timelimit 2.5;", "mp sd rules");
        CheckEq(p.FindGametype("TDM").ScriptName, "tdm", "FindGametype is case insensitive");
        try
        {
            p.FindGametype("zzz");
            Check(false, "FindGametype of an unknown name throws");
        }
        catch (PlaylistException e)
        {
            Check(!e.Fatal && e.Message == "Unknown gametype name 'zzz' in playlist.\n", "unknown gametype is ERR_DROP with the retail text");
        }

        string[] categories = ["core", "objective", "dlcmaps", "hardcore"];
        int[] categoryCounts = [6, 4, 4, 3];
        int[] categorySuper = [0, 0, 0, 1];
        for (int i = 0; i < categories.Length; ++i)
        {
            CheckEq(p.GetCategoryIdByName(categories[i]), i, $"mp category {categories[i]} id");
            CheckEq(p.Category(i).PlaylistCount, categoryCounts[i], $"mp category {categories[i]} playlist count");
            CheckEq(p.Category(i).Supercategory, categorySuper[i], $"mp category {categories[i]} supercategory");
        }
        CheckEq(p.GetCategoryIdByName("CORE"), -1, "category names are case sensitive (006b7850 compares exactly)");
        CheckEq(p.GetCategoryIdByName("nope"), -1, "unknown category");
        CheckEq(p.GetSuperCategoryIdByName("hardcore"), 1, "supercategory id");
        CheckEq(p.Supercategory(0).PlaylistCount, 14, "supercategory standard playlist count");
        CheckEq(p.Supercategory(1).PlaylistCount, 3, "supercategory hardcore playlist count");
        CheckEq(p.RulesText(p.Category(3).Rules), "scr_hardcore 1;", "mp hardcore category rules");
        CheckEq(p.RulesText(p.Category(0).Rules), "", "mp core category has no rules");
        CheckEq(p.Category(0).LocalizedName, "Core", "category name");
        CheckEq(p.Supercategory(0).IconName, "playlist_standard", "supercategory icon");

        // id, entries, weight sum, category, min party, max party
        (int Id, int Entries, int Weight, int Category, int Min, int Max)[] table =
        [
            (1, 15, 1460, 0, 1, 6), (2, 15, 1460, 0, 1, 6), (3, 15, 1440, 0, 1, 6), (4, 15, 1460, 0, 1, 6), (5, 15, 1460, 0, 1, 6),
            (10, 57, 1440, 0, 1, 6), (6, 15, 1440, 1, 1, 6), (7, 15, 1440, 1, 2, 6), (8, 15, 1440, 1, 2, 6), (9, 15, 1440, 1, 1, 6),
            (20, 12, 400, 2, 1, 6), (21, 12, 400, 2, 1, 6), (22, 12, 400, 2, 1, 6), (23, 12, 400, 2, 1, 6),
            (40, 15, 1460, 3, 1, 6), (41, 15, 1440, 3, 1, 6), (42, 15, 1440, 3, 2, 6),
        ];
        foreach (var row in table)
        {
            CheckEq(p.GetNumEntries(row.Id), row.Entries, $"mp playlist {row.Id} entries");
            int sum = 0;
            for (int i = 0; i < row.Entries; ++i)
                sum += p.Entry(row.Id, i).FullWeight;
            CheckEq(sum, row.Weight, $"mp playlist {row.Id} weight sum");
            CheckEq(p.Playlist(row.Id).Category, row.Category, $"mp playlist {row.Id} category");
            CheckEq(p.GetMinPartySize(row.Id), row.Min, $"mp playlist {row.Id} min party");
            CheckEq(p.GetMaxPartySize(row.Id), row.Max, $"mp playlist {row.Id} max party");
            Check(p.Playlist(row.Id).Name.Length > 0 && p.Playlist(row.Id).Description.Length > 0, $"mp playlist {row.Id} name and description");
        }
        CheckEq(p.Playlist(1).Name, "Team Deathmatch", "mp playlist 1 name");
        CheckEq(p.Entry(1, 0).MapName, "mp_carrier", "mp playlist 1 first map");
        CheckEq(p.Entry(1, 13).MapName, "mp_village", "mp playlist 1 last base map");
        CheckEq(p.Entry(1, 14).MapName, "mp_nuketown_2020", "mp playlist 1 nuketown entry");
        CheckEq(p.Entry(1, 14).FullWeight, 60, "mp playlist 1 nuketown weight");
        CheckEq(p.Entry(1, 0).Gametype, "tdm", "mp playlist 1 gametype");
        CheckEq(p.Entry(1, 0).StartLoc, "", "mp entries have no start location");
        CheckEq(p.Entry(10, 14).Gametype, "dom", "mp playlist 10 second block");
        CheckEq(p.Entry(10, 56).MapName, "mp_nuketown_2020", "mp playlist 10 last entry");
        CheckEq(p.GetMaxPartySize(150), 0, "an undefined playlist has no party size");
        CheckEq(p.Playlist(7).Name, "Search and Destroy", "mp playlist 7 name");

        // map packs and the DLC masks
        CheckEq(p.GetMapPacksUsedByPlaylist(1), 2 | 4, "mp playlist 1 packs: base + nuketown");
        CheckEq(p.GetMapPacksUsedByPlaylist(20), 16, "mp playlist 20 packs");
        CheckEq(p.GetMapPacksUsedByPlaylist(21), 32, "mp playlist 21 packs");
        CheckEq(p.GetMapPacksUsedByPlaylist(22), 64, "mp playlist 22 packs");
        CheckEq(p.GetMapPacksUsedByPlaylist(23), 128, "mp playlist 23 packs");
        CheckEq(p.GetMapPacksUsedByPlaylist(199), 0, "no entries, no packs");
        for (int i = 0; i < 4; ++i)
        {
            CheckEq(p.Playlist(20 + i).RequiredDlcMask, 1u << (i + 2), $"mp playlist {20 + i} required dlc bit (1 << (n + 1))");
            Check(p.Playlist(20 + i).HideIfMissingDlc, $"mp playlist {20 + i} hides when the dlc is missing");
        }
        CheckEq(p.Playlist(1).RequiredDlcMask, 0u, "mp playlist 1 needs no dlc");
        Check(!p.IsLeaguePlaylist(1), "no league playlists");
        CheckEq(host.DvarWrites.Count, 0, "mp settings block sets no dvar");
        Check(p.StringBytesUsed < T6Playlists.StringBufferSize && p.RuleBytesUsed < T6Playlists.RuleBufferSize, "buffers are not exhausted");
    }

    static void ZmGolden(byte[] zm)
    {
        T6Playlists p = Parse(zm, true, out _);
        CheckEq(p.Messages.Count, 0, "zm parses without any message");
        CheckEq(p.GametypeCount, 2, "zm gametypes");
        CheckEq(p.CategoryCount, 3, "zm categories (start locations transit, town, farm)");
        CheckEq(p.SupercategoryCount, 1, "zm supercategories");
        CheckEq(p.MapListCount, 1, "zm map lists");
        CheckEq(p.TotalEntries, 4, "zm total entries");
        CheckEq(string.Join(",", p.DefinedPlaylists()), "1,2,3,4", "zm defined playlists");
        CheckEq(p.Gametype(0).ScriptName + "," + p.Gametype(1).ScriptName, "zstandard,zclassic", "zm gametype scripts");
        CheckEq(p.GetNumEntries(1), 1, "zm playlist 1 entries");
        CheckEq(p.GetNumEntries(2), 1, "zm playlist 2 entries");
        CheckEq(p.GetNumEntries(3), 1, "zm playlist 3 entries");
        CheckEq(p.GetNumEntries(4), 1, "zm playlist 4 entries");
        // the only tuples the port's installed catalog evidence admits: zm_transit, zstandard at transit / town / farm, zclassic at transit
        string[] locations = ["transit", "town", "farm"];
        int[] survivalPlaylists = [1, 3, 4];
        for (int i = 0; i < 3; ++i)
        {
            PlaylistEntry e = p.Entry(survivalPlaylists[i], 0);
            CheckEq($"{e.MapName},{e.Gametype},{e.StartLoc},{e.FullWeight}", $"zm_transit,zstandard,{locations[i]},100", $"zm survival playlist {survivalPlaylists[i]} entry 0");
        }
        CheckEq(p.Entry(2, 0).MapName + "," + p.Entry(2, 0).Gametype + "," + p.Entry(2, 0).StartLoc, "zm_transit,zclassic,transit", "zm playlist 2 (story on zm_transit)");
        CheckEq(p.GetMinPartySize(1) * 10 + p.GetMaxPartySize(1), 14, "zm playlist 1 party 1..4");
        CheckEq(p.GetMapPacksUsedByPlaylist(1), 2, "zm playlist 1 packs: base");
        CheckEq(p.Category(p.GetCategoryIdByName("transit")).PlaylistCount, 2, "zm transit category playlist count (survival, story)");
        CheckEq(p.Supercategory(0).PlaylistCount, 4, "zm supercategory playlist count");

        // a Zombies host stores the start location column; a multiplayer host would not (006ba0a0 tests the session mode)
        T6Playlists asMp = Parse(zm, false, out _);
        Check(asMp.ErrorCount > 0 || asMp.TotalEntries != 4, "the zombies file is not a multiplayer file");
    }

    // ------------------------------------------------------------------------------------------------------------

    /// <summary>Expected picks of the retail algorithm (rand * total) >> 15 over the remaining weights, computed with an
    /// independent script (python) for the seeds below.</summary>
    static void MpSelection(byte[] mp)
    {
        // base + nuketown owned, seed 1: every entry eligible; last and last-to-last are excluded from each pick
        int[] expectedA = [0, 8, 3, 12, 8, 6, 4, 13, 11, 9, 2, 12, 9, 6, 3, 0, 2, 6, 1, 3, 14, 6, 1, 0];
        T6Playlists a = Parse(mp, false, out _, owned: 2 | 4, seed: 1);
        a.SelectedPlaylistId = 1;
        CheckEq(a.CalcTotalWeights(1, -1, -1), 0, "remaining weights are 0 until ResetWeights (SetPlaylistEntry does not set them)");
        int last = -1, lastLast = -1;
        var picks = new List<int>();
        foreach (int expected in expectedA)
        {
            int pick = a.ChooseEntry(last, lastLast);
            picks.Add(pick);
            lastLast = last;
            last = pick;
        }
        CheckEq(string.Join(",", picks), string.Join(",", expectedA), "seed 1 pick sequence");
        Check(!picks.Where((v, i) => i > 0 && picks[i - 1] == v).Any(), "an entry never repeats back to back");

        // only the base pack owned: the nuketown entry (pack 4) is not eligible
        int[] expectedB = [3, 8, 11, 9, 2, 10, 12, 1, 11, 9, 5, 6, 9, 8, 3, 6, 10, 3, 11, 1, 4, 5, 6, 7];
        T6Playlists b = Parse(mp, false, out _, owned: 2, seed: 12345);
        b.SelectedPlaylistId = 1;
        last = lastLast = -1;
        picks.Clear();
        for (int i = 0; i < expectedB.Length; ++i)
        {
            int pick = b.ChooseEntry(last, lastLast);
            picks.Add(pick);
            lastLast = last;
            last = pick;
        }
        CheckEq(string.Join(",", picks), string.Join(",", expectedB), "seed 12345 pick sequence without nuketown");
        Check(!picks.Contains(14), "the nuketown entry is never picked without its pack");
        CheckEq(b.CalcTotalWeights(1, -1, -1) > 0 ? 1 : 0, 1, "weights remain after the picks");

        // the same seed gives the same sequence on a second reader
        T6Playlists a2 = Parse(mp, false, out _, owned: 2 | 4, seed: 1);
        a2.SelectedPlaylistId = 1;
        last = lastLast = -1;
        picks.Clear();
        for (int i = 0; i < 6; ++i)
        {
            int pick = a2.ChooseEntry(last, lastLast);
            picks.Add(pick);
            lastLast = last;
            last = pick;
        }
        CheckEq(string.Join(",", picks), string.Join(",", expectedA.Take(6)), "determinism across readers");

        // MarkEntryPlayed / ResetWeights
        T6Playlists c = Parse(mp, false, out _, owned: 2 | 4);
        c.ResetWeights(1);
        CheckEq(c.Entry(1, 0).RemainingWeight, 100, "ResetWeights copies the full weight");
        CheckEq(c.CalcTotalWeights(1, -1, -1), 1460, "total weight of playlist 1");
        CheckEq(c.CalcTotalWeights(1, 0, 14), 1460 - 100 - 60, "last and last-to-last are left out of the total");
        c.MarkEntryPlayed(1, 0);
        CheckEq(c.Entry(1, 0).RemainingWeight, 99, "MarkEntryPlayed takes one unit");
        for (int i = 0; i < 99; ++i)
            c.MarkEntryPlayed(1, 0);
        CheckEq(c.Entry(1, 0).RemainingWeight, 0, "an entry can be played its weight times");
        int warnings = c.Messages.Count(m => m.Kind == PlaylistMessageKind.Warning);
        c.MarkEntryPlayed(1, 0);
        CheckEq(c.Messages.Count(m => m.Kind == PlaylistMessageKind.Warning), warnings + 1, "past its quota only a warning is printed");
        Check(Has(c, PlaylistMessageKind.Warning, "Trying to mark playlistId 1, entry 0 as played but it's already reached its quota for this playlist\n"), "the retail quota warning text");
        CheckEq(c.Entry(1, 0).RemainingWeight, 0, "the quota stays at 0");
        c.ResetWeights(1);
        CheckEq(c.Entry(1, 0).RemainingWeight, 100, "ResetWeights restores it");
        CheckEq(c.FindEntryByWeight(1, 0, -1, -1), 0, "FindEntryByWeight: weight 0 is the first entry");
        CheckEq(c.FindEntryByWeight(1, 99, -1, -1), 0, "weight 99 is still the first entry");
        CheckEq(c.FindEntryByWeight(1, 100, -1, -1), 1, "weight 100 is the second entry");
        CheckEq(c.FindEntryByWeight(1, 1459, -1, -1), 14, "the last unit is the last entry");
        CheckEq(c.FindEntryByWeight(1, 0, 0, -1), 1, "an excluded entry is skipped");
        try
        {
            c.FindEntryByWeight(1, 100000, -1, -1);
            Check(false, "a weight beyond the total throws");
        }
        catch (PlaylistException e)
        {
            Check(!e.Fatal && e.Message == "Invalid selectedWeight of 100000 for playlist 1, total weight for this playlist is 1460", "invalid selected weight is ERR_DROP with the retail text");
        }
        // an exhausted playlist: total 0 gives entry 0 (no error)
        T6Playlists d = Parse(mp, false, out _, owned: 2 | 4);
        CheckEq(d.FindEntryByWeight(1, 5, -1, -1), 0, "total 0: entry 0");

        // a playlist whose maps are not owned: nothing is eligible; ChooseEntry resets, finds 0 and warns
        T6Playlists e0 = Parse(mp, false, out PlaylistTableHost hostE, owned: 2 | 4, seed: 3);
        e0.SelectedPlaylistId = 20;
        CheckEq(e0.ChooseEntry(-1, -1), 0, "no eligible entry: entry 0 (the reset gave every entry its weight, so the mark is silent)");
        CheckEq(e0.Entry(20, 0).RemainingWeight, 39, "... and entry 0 was marked played");
        hostE.AllowDevMaps = true;
        int dev = e0.ChooseEntry(-1, -1);
        Check(dev >= 0 && dev < 12, "playlist_allowdevmaps makes the unowned maps eligible");
        e0.SelectedPlaylistId = 199;
        try
        {
            e0.ChooseEntry(-1, -1);
            Check(false, "an undefined playlist has no entries");
        }
        catch (PlaylistException ex)
        {
            Check(!ex.Fatal && ex.Message.StartsWith("Playlist "), "no entries is ERR_DROP");
        }

        // an unknown map name: "Invalid map name" and only with allowdevmaps
        T6Playlists f = Parse("gametype g\nscript g\nname english G\nplaylist 1\nmp_unknown_map,g,10\n", false, out PlaylistTableHost hostF, owned: 0xFE);
        f.ResetWeights(1);
        CheckEq(f.CalcTotalWeights(1, -1, -1), 0, "an unknown map is not eligible");
        Check(Has(f, PlaylistMessageKind.Print, "Invalid map name: mp_unknown_map\n"), "retail 'Invalid map name' text");
        hostF.AllowDevMaps = true;
        CheckEq(f.CalcTotalWeights(1, -1, -1), 10, "... unless playlist_allowdevmaps is set");

        // linear map cycle (party_linearMapCycle): in order, wrapping at the end
        T6Playlists g = Parse(mp, false, out PlaylistTableHost hostG, owned: 2 | 4);
        hostG.PartyLinearMapCycle = true;
        g.SelectedPlaylistId = 1;
        last = -1;
        var cycle = new List<int>();
        for (int i = 0; i < 17; ++i)
        {
            last = g.ChooseEntry(last, -1);
            cycle.Add(last);
        }
        CheckEq(string.Join(",", cycle), "0,1,2,3,4,5,6,7,8,9,10,11,12,13,14,0,1", "linear cycle wraps");
        // linear + random start: the first pick (no valid last entry) is a weighted pick
        T6Playlists h = Parse(mp, false, out PlaylistTableHost hostH, owned: 2 | 4, seed: 1);
        hostH.PartyLinearMapCycle = true;
        hostH.PartyLinearMapCycleRandom = true;
        h.SelectedPlaylistId = 1;
        CheckEq(h.ChooseEntry(-1, -1), expectedA[0], "random start is the weighted pick");
        CheckEq(h.ChooseEntry(expectedA[0], -1), expectedA[0] + 1, "... then in order");
    }

    static void PartyAndMigration(byte[] mp)
    {
        T6Playlists p = Parse(mp, false, out _, owned: 2 | 4, seed: 9);
        p.SelectedPlaylistId = 1;
        // two members; member 0 (status 3) played entries 1 and 2 (1 based), member 1 is below status 3 and does not count
        var members = new List<PlaylistPartyMember> { new(3, 1, 2, 0), new(2, 5, 0, 0) };
        p.ResetWeights(1, 2, members);
        CheckEq(p.Entry(1, 0).RemainingWeight, 100, "party reset: 100 * 2 members - 100 for the played entry");
        CheckEq(p.Entry(1, 1).RemainingWeight, 100, "party reset: second played entry");
        CheckEq(p.Entry(1, 2).RemainingWeight, 200, "party reset: unplayed entry keeps 100 * 2");
        CheckEq(p.Entry(1, 4).RemainingWeight, 200, "party reset: a member at status 2 does not count");
        CheckEq(p.Entry(1, 14).RemainingWeight, 120, "party reset: nuketown 60 * 2");
        p.ResetWeights(1, 0, []);
        CheckEq(p.Entry(1, 3).RemainingWeight, 100, "party reset: 0 members count as 1");
        p.ResetWeights(1, 1, [new PlaylistPartyMember(5, 15, 15, 15)]);
        CheckEq(p.Entry(1, 14).RemainingWeight, 0, "party reset clamps at 0");
        int pick = p.ChooseEntry(2, [new PlaylistPartyMember(3, 1, 0, 0)]);
        Check(pick >= 0 && pick < 15, "party ChooseEntry picks an entry");
        CheckEq(p.Entry(1, pick).RemainingWeight < 200 ? 1 : 0, 1, "party ChooseEntry marks the pick as played");

        // host migration: the last entries (0xff = none) are marked after a reset
        p.MigrateHost([0, 0, 3, 0xff, 0xff, 0xff, 0xff, 0xff]);
        CheckEq(p.Entry(1, 0).RemainingWeight, 98, "MigrateHost marks entry 0 twice");
        CheckEq(p.Entry(1, 3).RemainingWeight, 99, "MigrateHost marks entry 3");
        CheckEq(p.Entry(1, 1).RemainingWeight, 100, "MigrateHost resets the others");
    }

    static void ZmCycle(byte[] zm)
    {
        // every Zombies playlist has one start location entry (the player picks the location as a category), so a pick always chooses that entry
        T6Playlists p = Parse(zm, true, out _, owned: 0xFE, seed: 7);
        foreach (int id in new[] { 1, 2, 3, 4 })
        {
            p.SelectedPlaylistId = id;
            for (int i = 0; i < 250; ++i)
                CheckEq(p.ChooseEntry(-1, -1), 0, $"single entry playlist {id} pick {i}");
        }
    }

    static void Rules(byte[] mp, byte[] zm)
    {
        T6Playlists p = Parse(mp, false, out _, owned: 2 | 4);
        p.SelectedPlaylistId = 1;
        var sink = new RecordingSink();
        Check(p.RunRules(sink, 0), "RunRules returns true");
        CheckEq(string.Join("|", sink.Calls),
            "dvar ui_mapname=mp_carrier|gametype tdm|live-gametype tdm|cmd exec default_xboxlive.cfg|buf |buf |buf scr_tdm_scorelimit 7500;scr_tdm_timelimit 10;|xp",
            "RunRules order on mp playlist 1 entry 0");
        p.SelectedPlaylistId = 41;
        sink = new RecordingSink();
        p.RunRules(sink, 1);
        CheckEq(string.Join("|", sink.Calls),
            "dvar ui_mapname=mp_dockside|gametype dom|live-gametype dom|cmd exec default_xboxlive.cfg|buf scr_hardcore 1;|buf |buf scr_dom_scorelimit 200;scr_dom_timelimit 15;|xp",
            "RunRules runs the category rules (hardcore) before the playlist's and the gametype's");
        CheckEq(p.GetScriptGameTypeName(1), "dom", "GetScriptGameTypeName of the selected playlist");
        CheckEq(p.GetMapName(1), "mp_dockside", "GetMapName of the selected playlist");
        CheckEq(p.GetMapName(5000), "", "GetMapName out of range is the null entry's");

        T6Playlists z = Parse(zm, true, out _, owned: 0xFE);
        z.SelectedPlaylistId = 3;
        sink = new RecordingSink();
        z.RunRules(sink, 0);
        CheckEq(string.Join("|", sink.Calls),
            "dvar ui_mapname=zm_transit|dvar ui_zm_mapstartlocation=town|zmctx town|gametype zstandard|live-gametype zstandard|cmd exec default_xboxlive.cfg|buf |buf |xp",
            "RunRules on zm playlist 3 (town) entry 0 sets the start location");
    }

    static void Malformed()
    {
        T6Playlists p;
        PlaylistTableHost host;

        p = Parse("playlist 200\n", false, out _);
        Check(Has(p, PlaylistMessageKind.Print, "Playlist error: line 1: Invalid playlist number 200 after playlist command\n"), "playlist number out of range");
        p = Parse("version -5\n", false, out _);
        Check(Has(p, PlaylistMessageKind.Print, "Playlist error: line 1: Invalid version number -5 after version command\n"), "negative version");
        CheckEq(p.VersionNumber, -5, "the invalid version number is still stored (retail stores before the check)");
        // Com_ParseExt (00706190) skips white space to the next token before it tests for a line break, so a bare
        // "version" line is followed by the next line's first token: the on-line parse returns "" with the pointer
        // still on a character, and retail only tests the pointer: atoi("") = 0, no message.
        p = Parse("version\nplaylist 1\n", false, out _);
        CheckEq(p.Messages.Count, 0, "a version line without a number is accepted as 0 (retail only tests the text end)");
        CheckEq(p.VersionNumber, 0, "... version 0");
        // At the very end of the text the same skip runs into the terminator: the pointer becomes NULL, retail's next
        // dereference faults; this port reports the missing number instead.
        p = Parse("version\n", false, out _);
        Check(Has(p, PlaylistMessageKind.Print, "Playlist error: line 1: Expected version number after version command\n"), "a version line at the end of the text reports the missing number");
        p = Parse("rule foo\n", false, out _);
        Check(Has(p, PlaylistMessageKind.Error, "Playlist error: line 1: 'rule' found outside of any gametype or playlist block\n"), "rule outside a block");
        p = Parse("playlist 1\ncategory nope\n", false, out _);
        Check(Has(p, PlaylistMessageKind.Print, "Playlist error: line 2: There is no existing category named nope.\n"), "unknown category");
        p = Parse("category c\nsupercategory nope\n", false, out _);
        Check(Has(p, PlaylistMessageKind.Print, "Category error: line 2: There is no existing supercategory named nope.\n"), "unknown supercategory");
        p = Parse("category c\nplaylist 1\ncategory c\ncategory c\n", false, out _);
        Check(Has(p, PlaylistMessageKind.Print, "Playlist error: line 4: playlist entry already has a category assigned\n"), "category assigned twice");
        CheckEq(p.Category(0).PlaylistCount, 1, "... and counted once");
        p = Parse("playlist 1\nmaxparty 99\n", false, out _);
        Check(Has(p, PlaylistMessageKind.Error, "Playlist error: line 2: 'maxparty' number (99) must be <= 18, \n"), "maxparty above the range");
        CheckEq(p.Playlist(1).MaxPartySize, 18, "... is clamped");
        p = Parse("playlist 1\nmaxparty 0\n", false, out _);
        Check(Has(p, PlaylistMessageKind.Error, "Playlist error: line 2: 'maxparty' number (0) must be >= 1, \n"), "maxparty below the range");
        CheckEq(p.Playlist(1).MaxPartySize, 1, "... is raised");
        p = Parse("playlist 1\nminparty\n", false, out _);
        Check(Has(p, PlaylistMessageKind.Error, "Playlist error: line 2: Expected 'minparty' number after 'minparty' command\n"), "missing number");
        p = Parse("maxparty 3\n", false, out _);
        CheckEq(p.Messages.Count, 0, "a playlist line in no block is skipped silently (state 0)");
        p = Parse("settings\nmaxparty 3\n", false, out _);
        Check(Has(p, PlaylistMessageKind.Error, "Playlist error: line 2: Stray 'maxparty' line outside of playlist block\n"), "stray maxparty in the settings block");

        p = Parse("playlist 1\nmp_la,tdm,0\n", false, out _);
        Check(Has(p, PlaylistMessageKind.Error, "line 2: Invalid line in playlist 1\n"), "weight 0");
        CheckEq(p.GetNumEntries(1), 0, "... adds no entry");
        p = Parse("playlist 1\nmp_la,tdm\n", false, out _);
        Check(Has(p, PlaylistMessageKind.Error, "line 2: Invalid line in playlist 1\n"), "missing weight");
        p = Parse("playlist 1\nunknownword\n", false, out _);
        Check(Has(p, PlaylistMessageKind.Error, "line 2: Invalid line in playlist 1\n"), "a stray word in a playlist block is a bad entry row");
        p = Parse("playlist 1\nmp_la,tdm,5", false, out _);
        CheckEq(p.Messages.Count + p.GetNumEntries(1), 0, "a last token at the end of the text (no line feed) is dropped, as in retail");
        p = Parse("gametype tdm\nscript tdm\nname english T\nplaylist 1\nmp_la,tdm,5\nmp_raid,tdm,7\n", false, out _);
        CheckEq(p.GetNumEntries(1), 2, "two rows");
        p = Parse("gametype tdm\nscript tdm\nname english T\nplaylist 1\nmp_la,tdm,5 \n", false, out _);
        CheckEq(p.Entry(1, 0).FullWeight, 5, "a trailing blank after the weight (atoi stops at it)");

        p = Parse("setdvar foo 1\n", false, out _);
        Check(Has(p, PlaylistMessageKind.Error, "Playlist error: line 1: found 'setdvar' flag outside of settings definition.\n"), "setdvar outside settings");
        p = Parse("settings\nsetdvar foo 1\nsetdvar bar baz\n", false, out host);
        CheckEq(string.Join(",", host.DvarWrites.Select(w => w.Name + "=" + w.Value)), "foo=1,bar=baz", "setdvar in the settings block");
        p = Parse("playlist 1\nbuy_dvar nothere\n", false, out _);
        Check(Has(p, PlaylistMessageKind.Error, "Playlist error: line 3: found 'buy_dvar' but no matching DVAR.\n"), "buy_dvar of a missing dvar (the line number is read after the line was skipped)");
        p = Parse("playlist 1\nvisible_profilevar nothere\n", false, out _);
        Check(Has(p, PlaylistMessageKind.Error, "Playlist error: line 3: found 'visible_profilevar' but no matching DVAR.\n"), "visible_profilevar of an unknown setting (line read after the skip)");

        // limits
        var sb = new StringBuilder();
        for (int i = 0; i < 65; ++i)
            sb.Append("gametype g").Append(i).Append('\n');
        p = Parse(sb.ToString(), false, out _);
        Check(Has(p, PlaylistMessageKind.Print, "Playlist error: line 65: More than 64 gametypes specified in playlist\n"), "gametype limit");
        CheckEq(p.GametypeCount, 64, "... 64 gametypes kept");
        Check(Has(p, PlaylistMessageKind.Error, "Playlist error: line 2: gametype  has no script definition\n"), "a gametype without a script is reported when the next one starts");
        sb.Clear();
        for (int i = 0; i < 33; ++i)
            sb.Append("maplist m").Append(i).Append('\n');
        p = Parse(sb.ToString(), false, out _);
        Check(Has(p, PlaylistMessageKind.Print, "Maplist error: line 33: Exceed maximum maplist count at maplist m32\n"), "maplist limit");

        sb.Clear().Append("playlist 1\n");
        for (int i = 0; i < 20; ++i)
            sb.Append("rule ").Append('a', 900).Append('\n');
        try
        {
            Parse(sb.ToString(), false, out _);
            Check(false, "the rule buffer overflows");
        }
        catch (PlaylistException e)
        {
            Check(e.Fatal && e.Message.Contains("overflows playlist rule string buffer"), "rule buffer overflow is ERR_FATAL");
        }
        sb.Clear();
        for (int i = 0; i < 50; ++i)
            sb.Append("gametype ").Append(i % 10).Append('a', 999).Append('\n');
        try
        {
            Parse(sb.ToString(), false, out _);
            Check(false, "the string buffer overflows");
        }
        catch (PlaylistException e)
        {
            Check(e.Fatal && e.Message.Contains("overflows playlist string buffer"), "string buffer overflow is ERR_FATAL");
        }
        try
        {
            new T6Playlists(new PlaylistTableHost(false, 0xFE)).Load(new byte[T6Playlists.MaxFileBytes]);
            Check(false, "an oversized file is refused");
        }
        catch (PlaylistException e)
        {
            Check(e.Fatal, "an oversized file is refused loudly");
        }

        // map lists: one list in either column, and both (the cross product, in list order)
        p = Parse("maplist a\nm1\nm2\nmaplist b\nl1\nl2\ngametype g\nscript g\nname english G\nplaylist 1\nm,g,b,5\na,g,b,5\n", true, out _);
        CheckEq(p.GetNumEntries(1), 6, "map list expansion: 2 + 4 entries");
        CheckEq(string.Join(" ", Enumerable.Range(0, 6).Select(i => p.Entry(1, i).MapName + ":" + p.Entry(1, i).StartLoc)), "m:l1 m:l2 m1:l1 m1:l2 m2:l1 m2:l2", "expansion order");
        p = Parse("maplist a\nm1\nm2\ngametype g\nscript g\nname english G\nplaylist 1\na,g,7\n", false, out _);
        CheckEq(p.GetNumEntries(1) * 100 + p.Entry(1, 1).FullWeight, 207, "a map list in the map column: one entry per name, each with the row's weight");
        CheckEq(p.MapList(0).Count, 2, "maplist count");

        // quoting, escapes, \n in descriptions, comments
        p = Parse("gametype g\nname english \"A \\\"quoted\\\" name\"\nscript g\nplaylist 1\ndescription english \"line one\\nline two\"\n// a comment line\nicon x\n", false, out _);
        CheckEq(p.Gametype(0).LocalizedName, "A \"quoted\" name", "escaped quotes in a quoted token");
        CheckEq(p.Playlist(1).Description, "line one\nline two", "backslash n becomes a line feed in a description");
        CheckEq(p.Playlist(1).IconName, "x", "the line after a // comment parses (multi-line /* */ comments do not: retail returns before committing the position)");
        p = Parse("playlist 1\nname french Bonjour\nname english Hello\n", false, out _);
        CheckEq(p.Playlist(1).Name, "Hello", "a line in another language is ignored");
        p = Parse("playlist 1\nname english \"One\"\nname english \"Two\"\n", false, out _);
        CheckEq(p.Playlist(1).Name, "Two", "the language match overwrites");
        p = Parse("category c\nminusertier 5\n", false, out _);
        Check(Has(p, PlaylistMessageKind.Error, "Playlist error: line 2: 'minUserTier' number (5) must be <= 2, \n"), "minUserTier range");
    }

    static void Lines(byte[] mp, byte[] zm)
    {
        // The same files with CRLF line ends parse to the same tables (the retail text came from a Windows tool chain).
        foreach ((byte[] file, bool zombies, int entries) in new[] { (mp, false, 285), (zm, true, 4) })
        {
            string crlf = Lf(file).Replace("\n", "\r\n");
            T6Playlists p = Parse(crlf, zombies, out _);
            CheckEq(p.Messages.Count, 0, $"CRLF {(zombies ? "zm" : "mp")} parses without a message");
            CheckEq(p.TotalEntries, entries, $"CRLF {(zombies ? "zm" : "mp")} entries");
        }
        T6Playlists lf = Parse(mp, false, out _);
        T6Playlists crlfMp = Parse(Lf(mp).Replace("\n", "\r\n"), false, out _);
        CheckEq(crlfMp.RulesText(crlfMp.Gametype(0).Rules), lf.RulesText(lf.Gametype(0).Rules), "CRLF rules text equal");
        CheckEq(crlfMp.Playlist(1).Description, lf.Playlist(1).Description, "CRLF description equal");
    }
}
