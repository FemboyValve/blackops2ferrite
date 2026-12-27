using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace T6.Content.LuiCod;

// ============================================================================
// The playlist file reader and the playlist selection of the recomp's client source Game/Client/src/UI/ui_playlists.cpp
// (ui_playlists.obj labels) [recomp], ported for the project's own playlist files (main/playlists_mp.info, main/playlists_zm.info).
//
// Evidence tags used below (the owner's caveat: the recomp is still being reconstructed around Demonware, so every
// reading says how it was established):
//   [DIS]  formerly read in a disassembly of an image that is no longer an allowed source; re-verified against the recomp's
//          Game/Client/src/UI/ui_playlists.cpp / Engine/src/CIL_library/source_part98.cpp and the strings of the t6mp.exe data [recomp]
//   [SRC]  the recovered source of I:/github/BlackOps2 only (ui_playlists.cpp, q_parse.cpp, source_part32.cpp);
//          the decompile is consistent but the instruction level was not re-read
//   [INF]  inferred (a decompile artefact whose meaning follows from the data layout)
//   [NEW]  NOT RETAIL: a bound or a guard this port adds (marked where it applies)
//
// Function labels of the recomp's banners (not image addresses; every label below exists in Game/Client/src/UI/ui_playlists.cpp or
// Engine/src/CIL_library/source_part98.cpp) [recomp]:
//   Playlist_ParsePlaylists 006b7ab0, ParseRequiredDLC 006b7a50, Strdup 006b75f0, Strdup_Newline 006b7670,
//   BeginRules 006b7700, AppendRules 006b7750, GetPlaylistFilename 006b75d0, GetLanguage 006b7810,
//   GetCategoryIdByName 006b7850, GetSuperCategoryIdByName 006b78f0, ParseIntRange 006b7990,
//   SetPlaylistEntry 006ba0a0, GetNumEntries 006ba100, IsLeaguePlaylist 006ba120, GetMapPacksUsedByPlaylist 006ba1d0,
//   ResetWeights(PartyData) 006ba250, ResetWeights(id) 006ba430, CalcTotalWeights 006ba490, FindEntryByWeight 006ba590,
//   FindGametype 006ba6e0, FindMaplist 006ba740, MarkEntryPlayed 006ba7a0, ChooseEntry(last, lastToLast) 006ba800,
//   ChooseEntry(party) 006ba980, MigrateHost 006baa20, GetMapName 006baab0, GetScriptGameTypeName 006bab00,
//   RunRules 006bab60, GetMaxPartySize 006baeb0, GetMinPartySize 006baed0, RegisterDvars 006baef0 (t6mp 005408f0, see
//   DvarCatalog.g.cs). The t6mp twins of the others are not known: the reference image (E:/GudStuff/t6mp.exe) is not on
//   the machine that authored this file and the installed Steam t6mp has another layout; only Live_GetMapIndex
//   (t6mp 005e1340, LuiCodHost.MapLoad.cs) is cited from existing port code.
// The retail files came from Demonware storage (playlists_mp.info / playlists_zm.info inside the online WAD); this port
// reads the project's own authored files from the GAME root (the project's main/ directory).
// ============================================================================

/// <summary>Com_Error from the playlist code: ERR_DROP (<see cref="Fatal"/> false) or ERR_FATAL.</summary>
internal sealed class PlaylistException : Exception
{
    public bool Fatal { get; }
    public PlaylistException(bool fatal, string message) : base(message) => Fatal = fatal;
}

/// <summary>One line the playlist code printed (Com_Printf / Com_PrintError / Com_PrintWarning, channel 10).</summary>
internal readonly record struct PlaylistMessage(PlaylistMessageKind Kind, string Text);

internal enum PlaylistMessageKind { Print, Error, Warning }

/// <summary>The services the playlist code reaches (dvars, the map table, the owned content packs).</summary>
internal interface IPlaylistHost
{
    /// <summary>sSessionModeState &amp; 0x10: the Zombies playlist file with its start location column.</summary>
    bool ZombiesMode { get; }
    /// <summary>Playlist_GetLanguage (006b7810): the language token the name / description lines are matched against.</summary>
    string Language { get; }
    /// <summary>Live_GetMapIndex (recomp 007d8750, t6mp 005e1340): the mapRichPresenceInfo index, -1 unknown.</summary>
    int GetMapIndex(string map);
    /// <summary>mapRichPresenceInfo[index].mapPack (16 byte records; the recomp's table).</summary>
    int MapPack(int index);
    /// <summary>The owned pack mask (the recomp's global; the complement is tested against mapPack).</summary>
    int OwnedPackMask { get; }
    /// <summary>playlist_allowdevmaps (dvar).</summary>
    bool AllowDevMaps { get; }
    /// <summary>party_linearMapCycle (dvar).</summary>
    bool PartyLinearMapCycle { get; }
    /// <summary>party_linearMapCycleRandom (dvar).</summary>
    bool PartyLinearMapCycleRandom { get; }
    /// <summary>The CRT rand(): 0..32767.</summary>
    int Rand();
    /// <summary>Dvar_SetFromStringByName (the "settings" block's setdvar lines).</summary>
    void SetDvarFromString(string name, string value);
    /// <summary>Dvar_FindVar != NULL (buy_dvar).</summary>
    bool DvarExists(string name);
    /// <summary>GamerProfile_GetSettingByName; a negative value is PROFILE_SETTING_INVALID (visible_profilevar).</summary>
    int ProfileSettingByName(string name);
}

/// <summary>What Playlist_RunRules (006bab60) does to the engine, in the order it does it.</summary>
internal interface IPlaylistRulesSink
{
    /// <summary>Dvar_SetStringFromSource(ui_mapname / ui_zm_mapstartlocation, ...).</summary>
    void SetStringDvar(string name, string value);
    /// <summary>Live_SetZmLocationContext(startloc) (Zombies only).</summary>
    void SetZmLocationContext(string startLocation);
    /// <summary>Com_GametypeSettings_SetGametype(scriptName, true).</summary>
    void SetGametypeSettings(string scriptName);
    /// <summary>Live_SetGametype(scriptName).</summary>
    void LiveSetGametype(string scriptName);
    /// <summary>Cmd_ExecuteSingleCommandInternal for one command line ("exec default_xboxlive.cfg").</summary>
    void ExecuteCommand(string commandLine);
    /// <summary>Cbuf_ExecuteBufferInternal over a rules string (commands separated by ';').</summary>
    void ExecuteBuffer(string rules);
    /// <summary>sGameModeState &amp; 8 (the wager game mode).</summary>
    bool WagerMode { get; }
    /// <summary>Dvar_SetIntFromSource(scr_wagerBet, bet, internal).</summary>
    void SetWagerBet(int bet);
    /// <summary>Live_DoubleXPSetServerGroupMasks.</summary>
    void DoubleXpSetServerGroupMasks();
    /// <summary>(sGameModeState &amp; 0x40) == 0 and tu2_partyCheckRulesAlways: Party_CheckPlaylistRules must run.</summary>
    bool PartyChecksRulesAlways { get; }
    /// <summary>Party_CheckPlaylistRules(controller).</summary>
    bool CheckPlaylistRules();
}

/// <summary>The default host over the project's map table (LuiCodHost.s_mapRichPresenceInfo) with explicit owned packs.</summary>
internal sealed class PlaylistTableHost : IPlaylistHost
{
    readonly MsvcRand rand_;
    readonly HashSet<string> existingDvars_ = new(StringComparer.OrdinalIgnoreCase);
    public PlaylistTableHost(bool zombies, int ownedPackMask, uint seed = 1)
    {
        ZombiesMode = zombies;
        OwnedPackMask = ownedPackMask;
        rand_ = new MsvcRand(seed);
    }
    public bool ZombiesMode { get; }
    public string Language { get; set; } = "english";
    public int OwnedPackMask { get; set; }
    public bool AllowDevMaps { get; set; }
    public bool PartyLinearMapCycle { get; set; }
    public bool PartyLinearMapCycleRandom { get; set; }
    /// <summary>The dvars set by "setdvar" lines, in order.</summary>
    public List<(string Name, string Value)> DvarWrites { get; } = [];
    public ISet<string> ExistingDvars => existingDvars_;
    public Func<string, int> ProfileLookup { get; set; } = _ => -1;
    public int GetMapIndex(string map) => LuiCodHost.Live_GetMapIndex_desc(Encoding.Latin1.GetBytes(map));
    public int MapPack(int index) => LuiCodHost.MapRichPresenceMapPack_desc(index);
    public int Rand() => rand_.Next();
    public void SetDvarFromString(string name, string value) => DvarWrites.Add((name, value));
    public bool DvarExists(string name) => existingDvars_.Contains(name);
    public int ProfileSettingByName(string name) => ProfileLookup(name);
}

/// <summary>The MSVC CRT rand(): holdrand = holdrand * 214013 + 2531011, result (holdrand &gt;&gt; 16) &amp; 0x7fff.</summary>
internal sealed class MsvcRand
{
    uint holdrand_;
    public MsvcRand(uint seed = 1) => holdrand_ = seed;
    public int Next()
    {
        holdrand_ = unchecked(holdrand_ * 214013u + 2531011u);
        return (int)((holdrand_ >> 16) & 0x7fff);
    }
}

/// <summary>playlist_version: NOT RETAIL. Retail's value came with the Demonware file; this port uses the first 32 bits
/// (big endian) of the SHA-256 of the exact file bytes, so any edit of an authored file changes it.</summary>
internal static class PlaylistVersion
{
    public static uint Compute(ReadOnlySpan<byte> file) =>
        BinaryPrimitives.ReadUInt32BigEndian(SHA256.HashData(file));
}

/// <summary>Where the project's authored playlist files live: the GAME root (the project's main/ directory).</summary>
internal static class PlaylistFiles
{
    /// <summary>Playlist_GetPlaylistFilename (006b75d0): playlists_zm.info for Zombies, else playlists_mp.info.</summary>
    public static string FileName(bool zombies) => zombies ? "playlists_zm.info" : "playlists_mp.info";

    public static string PathIn(string gameRoot, bool zombies) => Path.Combine(gameRoot, FileName(zombies));

    /// <summary>Reads the authored file of a mode from a GAME root; null when it does not exist.</summary>
    public static byte[]? TryRead(string gameRoot, bool zombies)
    {
        string path = PathIn(gameRoot, zombies);
        return File.Exists(path) ? File.ReadAllBytes(path) : null;
    }

    /// <summary>Walks up from a start directory to the first main/playlists_mp.info (or projects/BlackOps2CSharp/main/...);
    /// returns the main directory, or null.</summary>
    public static string? FindGameRoot(string startDirectory)
    {
        string? dir = Path.GetFullPath(startDirectory);
        while (dir is not null)
        {
            foreach (string rel in new[] { "main", Path.Combine("projects", "BlackOps2CSharp", "main") })
            {
                string candidate = Path.Combine(dir, rel);
                if (File.Exists(Path.Combine(candidate, FileName(false))))
                    return candidate;
            }
            dir = Path.GetDirectoryName(dir);
        }
        return null;
    }
}

/// <summary>playlistInfo (0x60 bytes in retail).</summary>
internal sealed class PlaylistInfo
{
    public string Name = "", Description = "", LockDescription = "", IconName = "";
    /// <summary>Offset into the rule buffer (BeginRules' return); 0 = the playlist was never defined.</summary>
    public int Rules;
    public int Category, BaseEntry, NumEntries, UnlockXp, UnlockPLevel, GametypeBan, MaxPartySize, MinPartySize;
    public uint RequiredDlcMask;
    public bool Ranked, FinishedSoloRequired, DisableGuests, HideIfMissingDlc, VisibleProfileVar, BuyableDvar;
    public int WagerBet, WagerEntry, MaxLocalPlayers, VisProfileVar, LeagueId, ParkingPlaylist;
    public string? BuyDvar;
    public bool Defined => Rules != 0;
}

/// <summary>categoryInfo (supercategories use the same record).</summary>
internal sealed class PlaylistCategory
{
    public string? InternalName;
    public string Filter = "", LocalizedName = "", Description = "", LockDescription = "", IconName = "";
    public string DlcRequiredPopupTitle = "", DlcRequiredPopupDesc = "";
    public int UnlockXp, UnlockPLevel, PlaylistCount, Rules, Supercategory = -1, MinUserTier, VisProfileVar;
    public uint RequiredDlcMask;
    public bool FinishedSoloRequired, HideIfMissingDlc, DirectToStoreIfMissingDlc, VisibleProfileVar;
}

/// <summary>playlistGametype (16 bytes in retail).</summary>
internal sealed class PlaylistGametype
{
    public string? InternalName;
    public string ScriptName = "", LocalizedName = "";
    public int Rules;
}

/// <summary>playlistEntry (24 bytes in retail: map, gametype, startloc, fullWeight, remainingWeight, ignore).</summary>
internal sealed class PlaylistEntry
{
    public string MapName = "", Gametype = "", StartLoc = "";
    public int FullWeight, RemainingWeight, Ignore;
}

/// <summary>playlistMapList (12 bytes in retail).</summary>
internal sealed class PlaylistMapList
{
    public string Name = "";
    public int Base, Count;
}

/// <summary>A party member as ResetWeights(id, party) reads it: the member status byte (&gt; 2 counts) and the
/// three last-played entry numbers, 1 based, 0 = none (006ba250 reads the bytes at member+0x346-1 .. +1).</summary>
internal readonly record struct PlaylistPartyMember(int Status, byte Last0, byte Last1, byte Last2);

/// <summary>The playlist tables, the file reader and the weighted selection.</summary>
internal sealed class T6Playlists
{
    public const int MaxPlaylists = 200;               // 0x4b00 / 0x60 [DIS]
    public const int MaxEntries = 0x2000;              // totalEntries < 0x2000 [DIS]
    public const int MaxGametypes = 64;                // 0x400 / 16, numGametypes < 0x3f before the increment [DIS]
    public const int MaxCategories = 32;               // 0x900 / 0x48 [INF]; retail has no check (NOT RETAIL bound)
    public const int MaxMapLists = 32;                 // 0x180 / 12, s_mapListCount < 0x20 [DIS]
    public const int MaxMapNames = 256;                // 0x400 / 4, s_mapNameCount < 0x100 [DIS]
    public const int StringBufferSize = 0xC000;        // Playlist_Strdup 006b7610 cmp ebx, 0xc000 [DIS]
    public const int RuleBufferSize = 0x4000;          // BeginRules 006b7705 / AppendRules 006b77aa [DIS]
    public const int MaxFileBytes = 0x40000;           // the 0x40000 byte online WAD buffer (LiveStorage) [SRC]
    public const int MaxPartyMembers = 18;             // ResetWeights(party) loops 0x12 members [DIS]

    readonly IPlaylistHost host_;
    PlaylistInfo[] playlists_ = new PlaylistInfo[MaxPlaylists];
    readonly PlaylistEntry[] entries_ = new PlaylistEntry[MaxEntries];
    PlaylistGametype[] gametypes_ = new PlaylistGametype[MaxGametypes];
    PlaylistCategory[] categories_ = new PlaylistCategory[MaxCategories];
    PlaylistCategory[] supercategories_ = new PlaylistCategory[MaxCategories];
    readonly PlaylistMapList[] mapLists_ = new PlaylistMapList[MaxMapLists];
    readonly string[] mapNames_ = new string[MaxMapNames];
    readonly byte[] rules_ = new byte[RuleBufferSize + 2];
    readonly List<PlaylistMessage> messages_ = [];
    static readonly PlaylistEntry NullEntry = new();   // nullPlaylistEntry (00bc9a98)

    int totalEntries_, numGametypes_ = -1, categoryCount_ = -1, supercategoryCount_ = -1;
    int mapNameCount_, mapListCount_, stringUsed_, ruleBase_, ruleUsed_;
    int line_;          // the parse line the buffer errors report

    public T6Playlists(IPlaylistHost host)
    {
        host_ = host ?? throw new ArgumentNullException(nameof(host));
        ResetTables();
    }

    /// <summary>s_havePlaylists (set by the loader after the parse).</summary>
    public bool HavePlaylists { get; private set; }
    /// <summary>playlist_versionNum: the number of the file's "version" line.</summary>
    public int VersionNumber { get; private set; }
    /// <summary>playlist_version, NOT RETAIL: <see cref="PlaylistVersion.Compute"/> of the loaded file.</summary>
    public uint FileHash { get; private set; }
    /// <summary>s_playlistId (recomp global): the playlist the selection and RunRules work on.</summary>
    public int SelectedPlaylistId { get; set; }
    /// <summary>s_canSetConfigDvars (true while a settings block may set dvars).</summary>
    public bool CanSetConfigDvars { get; private set; }

    public IReadOnlyList<PlaylistMessage> Messages => messages_;
    public int ErrorCount => messages_.Count(m => m.Kind == PlaylistMessageKind.Error);
    public int TotalEntries => totalEntries_;
    public int GametypeCount => numGametypes_ + 1;
    public int CategoryCount => categoryCount_ + 1;
    public int SupercategoryCount => supercategoryCount_ + 1;
    public int MapListCount => mapListCount_;
    public int StringBytesUsed => stringUsed_;
    public int RuleBytesUsed => ruleUsed_;
    public PlaylistInfo Playlist(int id) => playlists_[id];
    public PlaylistGametype Gametype(int index) => gametypes_[index];
    public PlaylistCategory Category(int index) => categories_[index];
    public PlaylistCategory Supercategory(int index) => supercategories_[index];
    public PlaylistMapList MapList(int index) => mapLists_[index];
    public string MapName(int index) => mapNames_[index];

    /// <summary>The ids of the defined playlists, ascending.</summary>
    public IEnumerable<int> DefinedPlaylists()
    {
        for (int i = 0; i < MaxPlaylists; ++i)
            if (playlists_[i].Defined)
                yield return i;
    }

    /// <summary>The rules string of a rule buffer offset (BeginRules' value), the ';' separated command text.</summary>
    public string RulesText(int offset)
    {
        if (offset <= 0 || offset >= rules_.Length)
            return "";
        int end = offset;
        while (end < rules_.Length && rules_[end] != 0)
            ++end;
        return Encoding.Latin1.GetString(rules_, offset, end - offset);
    }

    void ResetTables()
    {
        for (int i = 0; i < MaxPlaylists; ++i) playlists_[i] = new PlaylistInfo();
        for (int i = 0; i < MaxGametypes; ++i) gametypes_[i] = new PlaylistGametype();
        for (int i = 0; i < MaxCategories; ++i) { categories_[i] = new PlaylistCategory(); supercategories_[i] = new PlaylistCategory(); }
        for (int i = 0; i < MaxMapLists; ++i) mapLists_[i] = new PlaylistMapList();
        Array.Clear(mapNames_);
        Array.Clear(entries_);
        Array.Clear(rules_);
        totalEntries_ = 0;
        numGametypes_ = categoryCount_ = supercategoryCount_ = -1;
        mapNameCount_ = mapListCount_ = stringUsed_ = ruleBase_ = ruleUsed_ = 0;
    }

    // ------------------------------------------------------------------------------------------------------------
    // Messages
    // ------------------------------------------------------------------------------------------------------------

    void Print(string text) => messages_.Add(new PlaylistMessage(PlaylistMessageKind.Print, text));
    void PrintError(string text) => messages_.Add(new PlaylistMessage(PlaylistMessageKind.Error, text));
    void PrintWarning(string text) => messages_.Add(new PlaylistMessage(PlaylistMessageKind.Warning, text));
    static PlaylistException Fatal(string text) => new(true, text);
    static PlaylistException Drop(string text) => new(false, text);

    // ------------------------------------------------------------------------------------------------------------
    // Strings and rules [DIS]
    // ------------------------------------------------------------------------------------------------------------

    /// <summary>006b75f0 Playlist_Strdup: the string buffer takes length + 1 bytes; used + length + 1 above 0xc000 is
    /// Com_Error(ERR_FATAL, "ERROR: Playlist string '%s' overflows playlist string buffer, line %d\n").</summary>
    string Strdup(string s)
    {
        int need = stringUsed_ + s.Length + 1;
        if (need > StringBufferSize)
            throw Fatal($"ERROR: Playlist string '{s}' overflows playlist string buffer, line {line_}\n");
        stringUsed_ = need;
        return s;
    }

    /// <summary>006b7670 Playlist_Strdup_Newline: as Strdup (the check uses the source length) with every backslash-n pair
    /// turned into a line feed.</summary>
    string StrdupNewline(string s)
    {
        int need = stringUsed_ + s.Length + 1;
        if (need > StringBufferSize)
            throw Fatal($"ERROR: Playlist string '{s}' overflows playlist string buffer, line {line_}\n");
        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length;)
        {
            if (s[i] == '\\' && i + 1 < s.Length && s[i + 1] == 'n')
            {
                sb.Append('\n');
                i += 2;
            }
            else
            {
                sb.Append(s[i]);
                ++i;
            }
        }
        stringUsed_ = need;
        return sb.ToString();
    }

    /// <summary>006b7700 Playlist_BeginRules: a new rule string starts one byte further (offset 0 is never a rule);
    /// at 0x4000 used bytes Com_Error(ERR_FATAL, "ERROR: New playlist rule string overflows playlist rule string buffer").</summary>
    int BeginRules()
    {
        if (ruleUsed_ >= RuleBufferSize)
            throw Fatal($"ERROR: New playlist rule string overflows playlist rule string buffer\n, line {line_}");
        ++ruleUsed_;
        ruleBase_ = ruleUsed_;
        rules_[ruleUsed_] = 0;
        return ruleUsed_;
    }

    /// <summary>006b7750 Playlist_AppendRules(base, token): only the rule string begun last can grow
    /// ("rule buffer de-sync" otherwise); the token and a ';' are appended and the string is re-terminated.</summary>
    bool AppendRules(int baseOffset, string token)
    {
        if (baseOffset != ruleBase_)
            throw Fatal($"ERROR: rule buffer de-sync for new rule '{token}', line {line_}\n");
        int len = token.Length;
        int edi = ruleUsed_ + len;
        if (edi + 2 > RuleBufferSize)
            throw Fatal($"ERROR: Playlist rule string '{token}' overflows playlist rule string buffer, line {line_}\n");
        for (int i = 0; i < len; ++i)
            rules_[ruleUsed_ + i] = (byte)token[i];
        rules_[edi] = (byte)';';
        rules_[edi + 1] = 0;
        ruleUsed_ = edi + 1;
        return true;
    }

    // ------------------------------------------------------------------------------------------------------------
    // Lookups [DIS]
    // ------------------------------------------------------------------------------------------------------------

    /// <summary>006b7850: the first category whose internal name equals the name EXACTLY (case sensitive; the loop
    /// compares through slot categoryCount, which is empty), -1 when none.</summary>
    public int GetCategoryIdByName(string name)
    {
        for (int i = 0; i <= categoryCount_ && i < MaxCategories; ++i)
            if (categories_[i].InternalName is { } n && string.Equals(n, name, StringComparison.Ordinal))
                return i;
        return -1;
    }

    /// <summary>006b78f0: the same over the supercategories.</summary>
    public int GetSuperCategoryIdByName(string name)
    {
        for (int i = 0; i <= supercategoryCount_ && i < MaxCategories; ++i)
            if (supercategories_[i].InternalName is { } n && string.Equals(n, name, StringComparison.Ordinal))
                return i;
        return -1;
    }

    /// <summary>006ba6e0: the gametype whose internal name equals (case insensitive); unknown is
    /// Com_Error(ERR_DROP, "Unknown gametype name '%s' in playlist.").</summary>
    public PlaylistGametype FindGametype(string name)
    {
        for (int i = 0; i < MaxGametypes; ++i)
            if (gametypes_[i].InternalName is { } n && string.Equals(n, name, StringComparison.OrdinalIgnoreCase))
                return gametypes_[i];
        throw Drop($"Unknown gametype name '{name}' in playlist.\n");
    }

    /// <summary>006ba740: the map list of that name (case insensitive), null when none.</summary>
    public PlaylistMapList? FindMaplist(string name)
    {
        for (int i = 0; i < mapListCount_; ++i)
            if (string.Equals(mapLists_[i].Name, name, StringComparison.OrdinalIgnoreCase))
                return mapLists_[i];
        return null;
    }

    /// <summary>006ba100.</summary>
    public int GetNumEntries(int playlistId) => (uint)playlistId < MaxPlaylists ? playlists_[playlistId].NumEntries : 0;

    /// <summary>The entry of a playlist as every retail accessor reads it: nullPlaylistEntry for a bad id, an empty
    /// playlist or an out-of-range number (the id &gt; 0xc7 / numEntries &lt; 1 / n &lt; 0 / n &gt;= numEntries tests).</summary>
    public PlaylistEntry Entry(int playlistId, int entryNum)
    {
        if ((uint)playlistId < MaxPlaylists)
        {
            PlaylistInfo p = playlists_[playlistId];
            if (p.NumEntries > 0 && entryNum >= 0 && entryNum < p.NumEntries)
                return entries_[p.BaseEntry + entryNum] ?? NullEntry;
        }
        return NullEntry;
    }

    /// <summary>006ba120.</summary>
    public bool IsLeaguePlaylist(int playlistId) => HavePlaylists && InRange(playlistId) && playlists_[playlistId].LeagueId != 0;

    /// <summary>006baeb0: 0 before the playlists loaded.</summary>
    public int GetMaxPartySize(int playlistId) => HavePlaylists && InRange(playlistId) ? playlists_[playlistId].MaxPartySize : 0;

    /// <summary>006baed0: 0 before the playlists loaded.</summary>
    public int GetMinPartySize(int playlistId) => HavePlaylists && InRange(playlistId) ? playlists_[playlistId].MinPartySize : 0;

    static bool InRange(int id) => (uint)id < MaxPlaylists;   // NOT RETAIL: retail indexes without a check

    /// <summary>006baab0 Playlist_GetMapName(entryNum) of the selected playlist.</summary>
    public string GetMapName(int entryNum) => InRange(SelectedPlaylistId) ? Entry(SelectedPlaylistId, entryNum).MapName : NullEntry.MapName;

    /// <summary>006bab00 Playlist_GetScriptGameTypeName(entryNum): the script name of the entry's gametype.</summary>
    public string GetScriptGameTypeName(int entryNum) => FindGametype(Entry(SelectedPlaylistId, entryNum).Gametype).ScriptName;

    /// <summary>006ba1d0 Playlist_GetMapPacksUsedByPlaylist: the OR of the packs of the playlist's maps; an unknown map
    /// adds 2 (the base pack).</summary>
    public int GetMapPacksUsedByPlaylist(int playlistId)
    {
        int packs = 0;
        int n = GetNumEntries(playlistId);
        for (int i = 0; i < n; ++i)
        {
            int index = host_.GetMapIndex(Entry(playlistId, i).MapName);
            packs |= index < 0 ? 2 : host_.MapPack(index);
        }
        return packs;
    }

    // ------------------------------------------------------------------------------------------------------------
    // Weights and selection [DIS]
    // ------------------------------------------------------------------------------------------------------------

    /// <summary>The per-entry test CalcTotalWeights / FindEntryByWeight share (006ba4fe..006ba567): an entry with
    /// ignore != 0 never counts; a map index above 0x27 prints "Invalid map name: %s"; a map whose pack is not fully
    /// owned (mapPack &amp; ~owned) or that is unknown counts only with playlist_allowdevmaps.</summary>
    bool Eligible(PlaylistEntry e)
    {
        if (e.Ignore != 0)
            return false;
        int index = host_.GetMapIndex(e.MapName);
        if ((uint)index <= 0x27)
        {
            if ((host_.MapPack(index) & ~host_.OwnedPackMask) == 0)
                return true;
        }
        else
        {
            Print($"Invalid map name: {e.MapName}\n");
        }
        return host_.AllowDevMaps;
    }

    /// <summary>006ba490 Playlist_CalcTotalWeights(id, last, lastToLast): the sum of the remaining weights of the
    /// eligible entries other than the last two played.</summary>
    public int CalcTotalWeights(int playlistId, int lastSelection, int lastToLastSelection)
    {
        int total = 0;
        for (int i = 0; i < GetNumEntries(playlistId); ++i)
        {
            if (i == lastSelection || i == lastToLastSelection)
                continue;
            PlaylistEntry e = Entry(playlistId, i);
            if (Eligible(e))
                total += e.RemainingWeight;
        }
        return total;
    }

    /// <summary>006ba590 Playlist_FindEntryByWeight(id, selectedWeight, last, lastToLast): the first eligible entry
    /// whose running weight sum exceeds selectedWeight. When none does: 0 if the total is 0, else
    /// Com_Error(ERR_DROP, "Invalid selectedWeight of %i for playlist %i, total weight for this playlist is %i").</summary>
    public int FindEntryByWeight(int playlistId, int selectedWeight, int lastSelection, int lastToLastSelection)
    {
        int acc = 0;
        for (int i = 0; i < GetNumEntries(playlistId); ++i)
        {
            if (i == lastSelection || i == lastToLastSelection)
                continue;
            PlaylistEntry e = Entry(playlistId, i);
            if (!Eligible(e))
                continue;
            acc += e.RemainingWeight;
            if (selectedWeight < acc)
                return i;
        }
        if (CalcTotalWeights(playlistId, lastSelection, lastToLastSelection) == 0)
            return 0;
        int total = CalcTotalWeights(playlistId, lastSelection, lastToLastSelection);
        throw Drop($"Invalid selectedWeight of {selectedWeight} for playlist {playlistId}, total weight for this playlist is {total}");
    }

    /// <summary>006ba7a0 Playlist_MarkEntryPlayed: one unit of the entry's remaining weight is used; at 0 it only warns.</summary>
    public void MarkEntryPlayed(int playlistId, int entryNum)
    {
        PlaylistEntry e = Entry(playlistId, entryNum);
        if (e.RemainingWeight == 0)
        {
            PrintWarning($"Trying to mark playlistId {playlistId}, entry {entryNum} as played but it's already reached its quota for this playlist\n");
            return;
        }
        --e.RemainingWeight;
    }

    /// <summary>006ba430 Playlist_ResetWeights(id): remaining = full for every entry that is not ignored.</summary>
    public void ResetWeights(int playlistId)
    {
        int n = GetNumEntries(playlistId);
        for (int i = 0; i < n; ++i)
        {
            PlaylistEntry e = Entry(playlistId, i);
            if (e.Ignore == 0)
                e.RemainingWeight = e.FullWeight;
        }
    }

    /// <summary>006ba250 Playlist_ResetWeights(id, party): remaining = full * members (Party_CountMembersEvenIfInactive,
    /// 0 counts as 1), then every member above status 2 takes one full weight off each of its three last-played
    /// entries (1 based, 0 = none), not below 0. [DIS for the loop; the member layout is the t6mp-shared PartyData_s
    /// +0x346 reading of the recomp and was not re-verified against t6mp]</summary>
    public void ResetWeights(int playlistId, int memberCount, IReadOnlyList<PlaylistPartyMember> members)
    {
        int mult = memberCount == 0 ? 1 : memberCount;
        int numEntries = GetNumEntries(playlistId);
        for (int i = 0; i < numEntries; ++i)
        {
            PlaylistEntry e = Entry(playlistId, i);
            if (e.Ignore == 0)
                e.RemainingWeight = e.FullWeight * mult;
        }
        for (int m = 0; m < MaxPartyMembers && m < members.Count; ++m)
        {
            if (members[m].Status <= 2)
                continue;
            foreach (byte b in new[] { members[m].Last0, members[m].Last1, members[m].Last2 })
            {
                if (b == 0 || b - 1 >= numEntries)
                    continue;
                PlaylistEntry e = Entry(playlistId, b - 1);
                if (e.Ignore != 0)
                    continue;
                e.RemainingWeight -= e.FullWeight;
                if (e.RemainingWeight < 0)
                    e.RemainingWeight = 0;
            }
        }
    }

    /// <summary>(rand * total) &gt;&gt; 15 with a 64 bit product: the retail __allmul + shrd 0xf (006ba8d9 / 006ba9e2).</summary>
    int PickWeight(int total) => (int)((ulong)((long)host_.Rand() * total) >> 15);

    /// <summary>006ba800 Playlist_ChooseEntry(last, lastToLast) on the selected playlist: no entries is
    /// Com_Error(ERR_DROP, "Playlist %s has no entries"); a zero total resets the weights; party_linearMapCycle (or
    /// its random variant) walks the entries in order and wraps (the random variant starts at a weighted pick when no
    /// valid last entry exists); else the weighted pick. The chosen entry is marked played. [DIS + SRC with the
    /// recovery fixes the source documents]</summary>
    public int ChooseEntry(int lastSelection, int lastToLastSelection)
    {
        int id = SelectedPlaylistId;
        if (id < 0 || id >= MaxPlaylists || playlists_[id].NumEntries == 0)
            throw Drop($"Playlist {(InRange(id) ? playlists_[id].Name : "")} has no entries\n");
        int total = CalcTotalWeights(id, lastSelection, lastToLastSelection);
        if (total == 0)
        {
            ResetWeights(id);
            total = CalcTotalWeights(id, lastSelection, lastToLastSelection);
        }
        bool linear = host_.PartyLinearMapCycle || host_.PartyLinearMapCycleRandom;
        if (linear)
        {
            int n = playlists_[id].NumEntries;
            if (lastSelection < 0 || n <= lastSelection)
            {
                if (!host_.PartyLinearMapCycleRandom)
                    return MarkAndReturn(id, 0);
            }
            else
            {
                return MarkAndReturn(id, lastSelection == n - 1 ? 0 : lastSelection + 1);
            }
        }
        int entry = FindEntryByWeight(id, PickWeight(total), lastSelection, lastToLastSelection);
        return MarkAndReturn(id, entry);
    }

    int MarkAndReturn(int id, int entry)
    {
        MarkEntryPlayed(id, entry);
        return entry;
    }

    /// <summary>006ba980 Playlist_ChooseEntry(party): ResetWeights(id, party), then a weighted pick over all entries
    /// (no last entries excluded) and MarkEntryPlayed.</summary>
    public int ChooseEntry(int memberCount, IReadOnlyList<PlaylistPartyMember> members)
    {
        int id = SelectedPlaylistId;
        if (id < 0 || id >= MaxPlaylists || playlists_[id].NumEntries == 0)
            throw Drop($"Playlist {(InRange(id) ? playlists_[id].Name : "")} has no entries\n");
        ResetWeights(id, memberCount, members);
        int total = CalcTotalWeights(id, -1, -1);
        int entry = FindEntryByWeight(id, PickWeight(total), -1, -1);
        MarkEntryPlayed(id, entry);
        return entry;
    }

    /// <summary>006baa20 Playlist_MigrateHost(lastEntries[8]): ResetWeights, then every entry number that is not 0xff
    /// loses one remaining weight (a warning when it is already 0).</summary>
    public void MigrateHost(ReadOnlySpan<byte> lastEntries)
    {
        int id = SelectedPlaylistId;
        ResetWeights(id);
        for (int i = 0; i < 8 && i < lastEntries.Length; ++i)
        {
            if (lastEntries[i] == 0xff)
                continue;
            PlaylistEntry e = Entry(id, lastEntries[i]);
            if (e.RemainingWeight == 0)
                PrintWarning($"Trying to mark playlistId {id}, entry {lastEntries[i]} as played but it's already reached its quota for this playlist\n");
            else
                --e.RemainingWeight;
        }
    }

    /// <summary>006bab60 Playlist_RunRules(controller, entryNum): sets ui_mapname (and for Zombies the start location
    /// dvar and context), the gametype, then runs default_xboxlive.cfg, the category's rules, the playlist's rules and
    /// the gametype's rules, and (tu2_partyCheckRulesAlways) checks the party. A playlist without a category (-1)
    /// skips the category rules (NOT RETAIL: retail reads categories[-1]).</summary>
    public bool RunRules(IPlaylistRulesSink sink, int entryNum)
    {
        int id = SelectedPlaylistId;
        PlaylistInfo playlist = playlists_[id];
        int category = playlist.NumEntries == 0 ? -1 : playlist.Category;
        PlaylistEntry entry = Entry(id, entryNum);
        PlaylistGametype gametype = FindGametype(entry.Gametype);
        sink.SetStringDvar("ui_mapname", entry.MapName);
        if (host_.ZombiesMode)
        {
            sink.SetStringDvar("ui_zm_mapstartlocation", entry.StartLoc);
            sink.SetZmLocationContext(entry.StartLoc);
        }
        sink.SetGametypeSettings(gametype.ScriptName);
        sink.LiveSetGametype(gametype.ScriptName);
        sink.ExecuteCommand("exec default_xboxlive.cfg");
        if (category >= 0)
            sink.ExecuteBuffer(RulesText(categories_[category].Rules));
        if (sink.WagerMode)
            sink.SetWagerBet(playlist.WagerBet);
        sink.ExecuteBuffer(RulesText(playlist.Rules));
        string gametypeRules = RulesText(gametype.Rules);
        if (gametypeRules.Length != 0)
            sink.ExecuteBuffer(gametypeRules);
        sink.DoubleXpSetServerGroupMasks();
        return sink.PartyChecksRulesAlways ? sink.CheckPlaylistRules() : true;
    }

    // ------------------------------------------------------------------------------------------------------------
    // Loading
    // ------------------------------------------------------------------------------------------------------------

    /// <summary>The loader of the online WAD entry (source_part83.cpp): s_canSetConfigDvars = true, Playlist_ParsePlaylists,
    /// s_havePlaylists = true. <see cref="FileHash"/> is the NOT RETAIL playlist_version.</summary>
    public void Load(ReadOnlySpan<byte> file)
    {
        CanSetConfigDvars = true;
        try
        {
            ParsePlaylists(file);
        }
        finally
        {
            CanSetConfigDvars = false;
        }
        HavePlaylists = true;
        FileHash = PlaylistVersion.Compute(file);
    }

    /// <summary>006b7ab0 Playlist_ParsePlaylists(text): clears the tables and parses the whole file; faults on the file
    /// (an error message, the line skipped) are recorded in <see cref="Messages"/>, buffer overflows throw.</summary>
    public void ParsePlaylists(ReadOnlySpan<byte> file)
    {
        if (file.Length >= MaxFileBytes)
            throw Fatal($"playlist file of {file.Length} bytes does not fit the {MaxFileBytes:x} byte playlist buffer (NOT RETAIL guard)");
        ResetTables();
        messages_.Clear();
        new ParseRun(this, file.ToArray()).Run();
    }

    static int Atoi(string s)
    {
        int i = 0;
        while (i < s.Length && (s[i] == ' ' || (s[i] >= '\t' && s[i] <= '\r')))
            ++i;
        bool neg = false;
        if (i < s.Length && (s[i] == '+' || s[i] == '-'))
            neg = s[i++] == '-';
        long v = 0;
        for (; i < s.Length && s[i] >= '0' && s[i] <= '9'; ++i)
        {
            v = v * 10 + (s[i] - '0');
            if (v > 0x80000000L)
                v = 0x80000000L;
        }
        if (neg)
            v = -v;
        return (int)Math.Clamp(v, int.MinValue, int.MaxValue);
    }

    /// <summary>The ParseThreadInfo / parseInfo_t session of q_parse over a NUL terminated byte text: Com_ParseExt
    /// (00706190, space delimited mode, the only one the playlist parser uses), Com_ParseCSV (007060a0), Com_ParseOnLine,
    /// Com_ParseRestOfLine, Com_SkipRestOfLine, Com_UngetToken. Pos -1 is a NULL text pointer.</summary>
    sealed class Tokenizer
    {
        readonly byte[] t_;   // the file plus one NUL
        public int Pos, Lines = 1, BackupPos, BackupLines;
        public bool Unget, Csv;
        public string Token = "";

        public Tokenizer(byte[] file)
        {
            t_ = new byte[file.Length + 1];
            file.CopyTo(t_, 0);
        }

        int At(int i) => (uint)i < (uint)t_.Length ? t_[i] : 0;
        /// <summary>*pos == 0 (also for a NULL pointer, which retail would fault on).</summary>
        public bool AtNul => Pos < 0 || At(Pos) == 0;

        /// <summary>Com_ParseExt(&amp;pos, allowLineBreaks).</summary>
        public string ParseExt(bool allowLineBreaks)
        {
            Token = "";
            if (Pos < 0)
                return Token;
            BackupLines = Lines;
            BackupPos = Pos;
            if (Csv)
                return ParseCsv(allowLineBreaks);
            int p = Pos;
            while (true)
            {
                int newlines = 0;
                int c = At(p);
                while ((sbyte)c < '!')          // signed char compare: bytes >= 0x80 skip as white space
                {
                    if (c == 0)
                    {
                        Pos = -1;
                        return Token;
                    }
                    if (c == '\n')
                        ++newlines;
                    ++p;
                    c = At(p);
                }
                if (newlines > 0 && !allowLineBreaks)
                    return Token;               // the pointer stays before the white space
                Lines += newlines;
                if (c == '/' && At(p + 1) == '/')
                {
                    int u = '/';
                    do
                    {
                        if (u == '\n')
                            break;
                        u = At(p + 1);
                        ++p;
                    } while (u != 0);
                    continue;
                }
                if (c == '/' && At(p + 1) == '*')
                {
                    do
                    {
                        if (At(p) == '*' && At(p + 1) == '/')
                        {
                            p += 2;
                            break;
                        }
                        if (At(p) == '\n')
                            ++Lines;
                        ++p;
                    } while (At(p) != 0);
                    continue;
                }
                break;
            }
            var sb = new StringBuilder();
            int first = At(p);
            if (first == '"')
            {
                ++p;
                while (true)
                {
                    int c2 = At(p);
                    int next = p + 1;
                    bool escaped = false;
                    if (c2 == '\\')
                    {
                        int c3 = At(next);
                        if (c3 == '"' || c3 == '\\')
                        {
                            next = p + 2;
                            c2 = c3;
                            escaped = true;
                        }
                    }
                    if (!escaped)
                    {
                        if (c2 == '"' || c2 == 0)
                        {
                            Pos = Math.Min(next, t_.Length - 1);
                            Token = sb.ToString();
                            return Token;
                        }
                        if (At(next) == '\n')
                            ++Lines;
                    }
                    p = next;
                    if (sb.Length < 0x3ff)
                        sb.Append((char)c2);
                }
            }
            // space delimited word: the first character unconditionally, then while ' ' < (signed char)c
            int ch = first;
            do
            {
                if (sb.Length < 0x3ff)
                    sb.Append((char)ch);
                ch = At(p + 1);
                ++p;
            } while (' ' < (sbyte)ch);
            Pos = p;
            Token = sb.ToString();
            return Token;
        }

        string ParseCsv(bool allowLineBreaks)
        {
            int p = Pos;
            var sb = new StringBuilder();
            Token = "";
            if (!allowLineBreaks)
            {
                if (At(p) == '\r' || At(p) == '\n')
                    return Token;               // pointer unchanged
            }
            else
            {
                while (At(p) == '\r' || At(p) == '\n')
                    ++p;
            }
            int c = At(p);
            bool store = false;
            if (c != 0)
            {
                while (true)
                {
                    c = At(p);
                    if (c == ',' || c == '\n')
                    {
                        if (c != '\n')
                            ++p;
                        store = At(p) != 0 || sb.Length != 0;
                        break;
                    }
                    if (c != '\r')
                    {
                        if (c == '"')
                        {
                            ++p;
                            while (true)
                            {
                                int q = At(p);
                                if (q == 0)
                                    break;      // NOT RETAIL: retail walks past the terminator
                                if (q != '"')
                                {
                                    if (sb.Length < 0x3ff)
                                        sb.Append((char)q);
                                    ++p;
                                    continue;
                                }
                                if (At(p + 1) != '"')
                                    break;      // the closing quote
                                if (sb.Length < 0x3ff)
                                    sb.Append('"');
                                p += 2;
                            }
                        }
                        else if (sb.Length < 0x3ff)
                        {
                            sb.Append((char)c);
                        }
                    }
                    ++p;
                    if (At(p) == 0)
                    {
                        store = sb.Length != 0;
                        break;
                    }
                }
            }
            Token = sb.ToString();
            Pos = store ? p : -1;
            return Token;
        }

        /// <summary>Com_ParseOnLine.</summary>
        public string ParseOnLine()
        {
            if (Unget)
            {
                Unget = false;
                Pos = BackupPos;                // spaceDelimited: Rewind
                Lines = BackupLines;
            }
            return ParseExt(false);
        }

        /// <summary>Com_ParseRestOfLine: the remaining tokens of the line joined by single spaces (1023 characters at most).</summary>
        public string ParseRestOfLine()
        {
            var line = new StringBuilder();
            while (true)
            {
                string tok = ParseOnLine();
                if (tok.Length == 0)
                    return line.ToString();
                if (line.Length != 0 && line.Length < 0x3ff)
                    line.Append(' ');
                foreach (char ch in tok)
                    if (line.Length < 0x3ff)
                        line.Append(ch);
            }
        }

        /// <summary>Com_SkipRestOfLine: to just after the next line feed (counting the line), or the terminator.</summary>
        public void SkipRestOfLine()
        {
            if (Pos < 0)
                return;
            int p = Pos;
            int c = At(p);
            if (c != 0)
            {
                while (true)
                {
                    ++p;
                    if (c == '\n')
                    {
                        ++Lines;
                        break;
                    }
                    c = At(p);
                    if (c == 0)
                    {
                        Pos = p;
                        return;
                    }
                }
            }
            Pos = p;
        }

        /// <summary>Com_UngetToken: the next Com_ParseOnLine re-reads from the start of the last ParseExt.</summary>
        public void UngetToken()
        {
            if (Unget)
                throw Drop("UngetToken called twice");
            Unget = true;
        }
    }

    /// <summary>One run of Playlist_ParsePlaylists (006b7ab0): the line state machine. State: 0 none, 1 gametype,
    /// 2 playlist, 3 supercategory, 4 category, 6 settings, 7 maplist (5 exists in the code and is never entered).
    /// [DIS for the helpers and Com_Parse*; SRC for the keyword chain, whose branch order is kept]</summary>
    sealed class ParseRun
    {
        readonly T6Playlists p_;
        readonly Tokenizer t_;
        int state_;             // iVar9 / local_4d8
        int cur_;               // pcVar19 / local_4dc: the playlist being defined
        bool nameSet_;          // local_4d0
        bool descSet_;          // local_4d4

        public ParseRun(T6Playlists owner, byte[] file)
        {
            p_ = owner;
            t_ = new Tokenizer(file);
        }

        string Language => p_.host_.Language;
        static bool Is(string token, string keyword) => string.Equals(token, keyword, StringComparison.OrdinalIgnoreCase);
        int Line => t_.Lines;
        /// <summary>(token == NULL) || *text == 0: retail's "missing token" test (the token pointer is never NULL, so
        /// in practice only the end of the text counts).</summary>
        bool Bad => t_.AtNul;
        void Print(string s) => p_.Print(s);
        void PrintError(string s) => p_.PrintError(s);
        PlaylistCategory? CurrentCategory => p_.categoryCount_ >= 0 ? p_.categories_[p_.categoryCount_] : null;

        public void Run()
        {
            t_.Pos = 0;
            while (true)
            {
                p_.line_ = t_.Lines;
                if (t_.Unget)
                {
                    t_.Unget = false;
                    t_.Pos = t_.BackupPos;
                    t_.Lines = t_.BackupLines;
                }
                string token = t_.ParseExt(false);
                if (t_.Pos < 0)
                    return;                                 // Com_EndParseSession + high water marks
                if (t_.AtNul)
                    continue;                               // a last token without a terminator is dropped
                p_.line_ = t_.Lines;
                if (token.Length == 0)
                {
                    t_.SkipRestOfLine();                    // an empty line (switchD_006b99ff_caseD_5)
                    continue;
                }
                Dispatch(token);
            }
        }

        int ParseIntRange(string field, int min, int max)
        {
            string s = t_.ParseOnLine();
            if (s.Length == 0)
            {
                PrintError($"Playlist error: line {Line}: Expected '{field}' number after '{field}' command\n");
                return min;
            }
            int v = Atoi(s);
            if (v < min)
            {
                PrintError($"Playlist error: line {Line}: '{field}' number ({v}) must be >= {min}, \n");
                return min;
            }
            if (max < v)
            {
                PrintError($"Playlist error: line {Line}: '{field}' number ({v}) must be <= {max}, \n");
                v = max;
            }
            return v;
        }

        bool ParseRequiredDlc(string name, out string result)
        {
            string s = t_.ParseOnLine();
            if (!Bad)
            {
                result = p_.StrdupNewline(s);
                return true;
            }
            result = "";
            t_.SkipRestOfLine();
            Print($"Category error: line {Line}: Expected string reference for DLC Required Popup {name}.\n");
            return false;
        }

        static string Trim63(string s) => s.Length > 63 ? s[..63] : s;

        void Dispatch(string tok)
        {
            if (Is(tok, "version")) { Version(); return; }
            if (Is(tok, "settings")) { state_ = 6; t_.SkipRestOfLine(); return; }
            if (Is(tok, "gametype")) { NewGametype(); return; }
            if (Is(tok, "supercategory") || Is(tok, "supercategories")) { Supercategory(); return; }
            if (Is(tok, "category") || Is(tok, "categoryCoop") || Is(tok, "categories")) { Category(); return; }
            if (Is(tok, "maplist")) { Maplist(); return; }
            if (Is(tok, "playlist") || Is(tok, "playlistCoop")) { NewPlaylist(); return; }
            if (Is(tok, "script")) { Script(); return; }
            if (Is(tok, "rule") || Is(tok, "set")) { Rule(); return; }
            if (Is(tok, "name")) { Name(); return; }
            if (Is(tok, "icon")) { Icon(); return; }
            if (Is(tok, "filter")) { Filter(); return; }
            if (Is(tok, "description")) { Description(); return; }
            if (Is(tok, "lockdescription")) { LockDescription(); return; }
            if (Is(tok, "setdvar")) { SetDvar(); return; }
            if (Is(tok, "ranked"))
            {
                t_.SkipRestOfLine();
                if (state_ == 2)
                    p_.playlists_[cur_].Ranked = true;
                else
                    PrintError($"Playlist error: line {Line}: found 'ranked' flag outside of playlist definition.\n");
                return;
            }
            if (Is(tok, "visible_profilevar")) { VisibleProfileVar(); return; }
            if (Is(tok, "buy_dvar")) { BuyDvar(); return; }
            if (Is(tok, "finishedsolo"))
            {
                t_.SkipRestOfLine();
                if (state_ == 2) p_.playlists_[cur_].FinishedSoloRequired = true;
                else if (state_ == 3) p_.supercategories_[p_.supercategoryCount_].FinishedSoloRequired = true;
                else if (state_ == 4) p_.categories_[p_.categoryCount_].FinishedSoloRequired = true;
                else PrintError($"Playlist error: line {Line}: found 'finishedsolo' flag outside of playlist or category definition.\n");
                return;
            }
            if (state_ == 5 || state_ == 0)
            {
                t_.SkipRestOfLine();                         // switchD_006b8186_default
                return;
            }
            if (Is(tok, "unlockxp")) { Unlock("unlockxp", true); return; }
            if (Is(tok, "unlockPLevel")) { Unlock("unlockPLevel", false); return; }
            if (Is(tok, "gametypeban")) { PlaylistOnlyInt("gametypeban", "gametypeban", 0, int.MaxValue, (pl, v) => pl.GametypeBan = v); return; }
            if (Is(tok, "wagerbet")) { PlaylistOnlyInt("wagerbet", "wagerbet", 0, int.MaxValue, (pl, v) => pl.WagerBet = v); return; }
            if (Is(tok, "wagerentry")) { PlaylistOnlyInt("wagerentry", "wagerentry", 0, int.MaxValue, (pl, v) => pl.WagerEntry = v); return; }
            if (Is(tok, "maxLocalPlayers"))
            {
                // the stray message keeps retail's spelling "maxlocalplayres"
                PlaylistOnlyInt("maxlocalplayers", "maxlocalplayres", 0, int.MaxValue, (pl, v) => pl.MaxLocalPlayers = v);
                return;
            }
            if (Is(tok, "leagueID")) { PlaylistOnlyInt("leagueID", "leagueID", 1, int.MaxValue, (pl, v) => pl.LeagueId = v); return; }
            if (Is(tok, "disableGuests"))
            {
                if (state_ == 2)
                    p_.playlists_[cur_].DisableGuests = true;
                else
                    PrintError($"Playlist error: line {Line}: Stray 'disableGuests' line outside of playlist block\n");
                t_.SkipRestOfLine();
                return;
            }
            if (Is(tok, "dlc")) { Dlc(); return; }
            if (Is(tok, "hideifmissingdlc"))
            {
                if (state_ == 2) p_.playlists_[cur_].HideIfMissingDlc = true;
                else if (state_ == 3) p_.supercategories_[p_.supercategoryCount_].HideIfMissingDlc = true;
                else if (state_ == 4) p_.categories_[p_.categoryCount_].HideIfMissingDlc = true;
                else PrintError($"Playlist error: line {Line}: Stray 'hideifmissingdlc' line outside of playlist or category block\n");
                t_.SkipRestOfLine();
                return;
            }
            if (Is(tok, "minusertier"))
            {
                int tier = ParseIntRange("minUserTier", 0, 2);
                if (state_ == 4)
                    p_.categories_[p_.categoryCount_].MinUserTier = tier;
                else
                    PrintError($"Playlist error: line {Line}: Stray 'minUserTier' line outside of category block\n");
                t_.SkipRestOfLine();
                return;
            }
            if (Is(tok, "directtostoreifmissingdlc")) { DirectToStore(); return; }
            if (Is(tok, "maxparty")) { PlaylistOnlyInt("maxparty", "maxparty", 1, 0x12, (pl, v) => pl.MaxPartySize = v); return; }
            if (Is(tok, "minparty")) { PlaylistOnlyInt("minparty", "minparty", 0, 0x12, (pl, v) => pl.MinPartySize = v); return; }
            if (Is(tok, "parkingplaylist")) { PlaylistOnlyInt("parkingPlaylist", "parkingplaylist", 0, int.MaxValue, (pl, v) => pl.ParkingPlaylist = v); return; }
            if (Is(tok, "pc"))
            {
                string next = t_.ParseOnLine();
                if (Bad)
                {
                    Print("Playlist error: expected token after pc command\n");
                    t_.SkipRestOfLine();
                    return;
                }
                if (!Is(next, "VAR"))
                {
                    EntryOrMapName(next);
                    return;
                }
                t_.ParseOnLine();
                if (Bad)
                {
                    Print("Playlist error: expected index after pc VAR\n");
                    t_.SkipRestOfLine();
                    return;
                }
                t_.ParseOnLine();
                if (Bad)
                {
                    Print("Playlist error: expected integer after pc VAR <index>\n");
                    t_.SkipRestOfLine();
                    return;
                }
                t_.SkipRestOfLine();
                return;
            }
            EntryOrMapName(tok);
        }

        void Version()
        {
            t_.ParseOnLine();
            if (Bad)
            {
                Print($"Playlist error: line {Line}: Expected version number after version command\n");
                t_.SkipRestOfLine();
                return;
            }
            p_.VersionNumber = Atoi(t_.Token);
            if (p_.VersionNumber < 0)
                Print($"Playlist error: line {Line}: Invalid version number {p_.VersionNumber} after version command\n");
            t_.SkipRestOfLine();
        }

        void NewGametype()
        {
            string name = t_.ParseOnLine();
            if (Bad)
            {
                Print($"Playlist error: line {Line}: Expected gametype name after gametype command\n");
                t_.SkipRestOfLine();
                return;
            }
            if (p_.numGametypes_ >= MaxGametypes - 1)
            {
                Print($"Playlist error: line {Line}: More than {MaxGametypes} gametypes specified in playlist\n");
                t_.SkipRestOfLine();
                return;
            }
            if (p_.numGametypes_ >= 0)
            {
                PlaylistGametype prev = p_.gametypes_[p_.numGametypes_];
                if (prev.ScriptName.Length == 0)
                    PrintError($"Playlist error: line {Line}: gametype {prev.LocalizedName} has no script definition\n");
                if (prev.LocalizedName.Length == 0)
                    PrintError($"Playlist error: line {Line}: gametype {prev.InternalName} has no localized name\n");
            }
            ++p_.numGametypes_;
            state_ = 1;
            nameSet_ = false;
            PlaylistGametype g = p_.gametypes_[p_.numGametypes_];
            g.InternalName = p_.Strdup(name);
            g.Rules = p_.BeginRules();
            g.ScriptName = "";
            g.LocalizedName = "";
            t_.SkipRestOfLine();
        }

        void Supercategory()
        {
            if (state_ != 4)
            {
                string name = t_.ParseOnLine();
                if (Bad)
                {
                    Print($"Supercategory error: line {Line}: Expected supercategory name after supercategory command\n");
                    t_.SkipRestOfLine();
                    return;
                }
                if (p_.supercategoryCount_ >= MaxCategories - 1)    // NOT RETAIL bound
                {
                    Print($"Supercategory error: line {Line}: Exceed maximum supercategory count at supercategory {name}\n");
                    t_.SkipRestOfLine();
                    return;
                }
                ++p_.supercategoryCount_;
                nameSet_ = false;
                descSet_ = false;
                state_ = 3;
                PlaylistCategory c = p_.supercategories_[p_.supercategoryCount_];
                c.InternalName = p_.Strdup(name);
                c.Rules = p_.BeginRules();
                c.Filter = c.LocalizedName = c.Description = c.LockDescription = c.IconName = "";
                c.PlaylistCount = 0;
                t_.SkipRestOfLine();
                return;
            }
            PlaylistCategory cat = p_.categories_[p_.categoryCount_];
            if (cat.Supercategory != -1)
            {
                Print($"Category error: line {Line}: category entry already has a supercategory assigned\n");
                t_.SkipRestOfLine();
                return;
            }
            string sname = t_.ParseOnLine();
            if (Bad)
            {
                Print($"Category error: line {Line}: Expected at least one category name after category command\n");
                t_.SkipRestOfLine();
                return;
            }
            int id = p_.GetSuperCategoryIdByName(sname);
            if (id >= 0)
            {
                cat.Supercategory = id;
                t_.SkipRestOfLine();
                return;
            }
            Print($"Category error: line {Line}: There is no existing supercategory named {sname}.\n");
            t_.SkipRestOfLine();
        }

        void Category()
        {
            if (state_ != 2)
            {
                string name = t_.ParseOnLine();
                if (Bad)
                {
                    Print($"Playlist error: line {Line}: Expected category name after category command\n");
                    t_.SkipRestOfLine();
                    return;
                }
                if (p_.categoryCount_ >= MaxCategories - 1)         // NOT RETAIL bound
                {
                    Print($"Playlist error: line {Line}: Exceed maximum category count at category {name}\n");
                    t_.SkipRestOfLine();
                    return;
                }
                ++p_.categoryCount_;
                state_ = 4;
                nameSet_ = false;
                descSet_ = false;
                PlaylistCategory c = p_.categories_[p_.categoryCount_];
                c.InternalName = p_.Strdup(name);
                c.Rules = p_.BeginRules();
                c.Filter = c.LocalizedName = c.Description = c.LockDescription = c.IconName = "";
                c.PlaylistCount = 0;
                c.Supercategory = -1;
                c.MinUserTier = 0;
                t_.SkipRestOfLine();
                return;
            }
            PlaylistInfo pl = p_.playlists_[cur_];
            if (pl.Category != -1)
            {
                Print($"Playlist error: line {Line}: playlist entry already has a category assigned\n");
                t_.SkipRestOfLine();
                return;
            }
            string cname = t_.ParseOnLine();
            if (Bad)
            {
                Print($"Playlist error: line {Line}: Expected at least one category name after category command\n");
                t_.SkipRestOfLine();
                return;
            }
            int id = p_.GetCategoryIdByName(cname);
            if (id >= 0)
            {
                ++p_.categories_[id].PlaylistCount;
                int super = p_.categories_[id].Supercategory;
                pl.Category = id;
                if (super >= 0)
                    ++p_.supercategories_[super].PlaylistCount;
                t_.SkipRestOfLine();
                return;
            }
            Print($"Playlist error: line {Line}: There is no existing category named {cname}.\n");
            t_.SkipRestOfLine();
        }

        void Maplist()
        {
            string name = t_.ParseOnLine();
            if (Bad)
            {
                Print($"Maplist error: line {Line}: Expected maplist name after maplist command\n");
                t_.SkipRestOfLine();
                return;
            }
            if (p_.mapListCount_ >= MaxMapLists)
            {
                Print($"Maplist error: line {Line}: Exceed maximum maplist count at maplist {name}\n");
                t_.SkipRestOfLine();
                return;
            }
            PlaylistMapList list = p_.mapLists_[p_.mapListCount_];
            list.Name = p_.Strdup(name);
            list.Base = p_.mapNameCount_;
            list.Count = 0;
            ++p_.mapListCount_;
            state_ = 7;
            t_.SkipRestOfLine();
        }

        void NewPlaylist()
        {
            string num = t_.ParseOnLine();
            if (Bad)
            {
                Print($"Playlist error: line {Line}: Expected playlist number after playlist command\n");
                t_.SkipRestOfLine();
                return;
            }
            int id = Atoi(num);
            if ((uint)id >= MaxPlaylists)
            {
                Print($"Playlist error: line {Line}: Invalid playlist number {id} after playlist command\n");
                t_.SkipRestOfLine();
                return;
            }
            state_ = 2;
            cur_ = id;
            nameSet_ = false;
            descSet_ = false;
            PlaylistInfo pl = p_.playlists_[id];
            pl.Rules = p_.BeginRules();
            pl.Name = pl.Description = pl.LockDescription = pl.IconName = "";
            pl.BaseEntry = p_.totalEntries_;
            pl.Category = -1;
            pl.NumEntries = 0;
            pl.Ranked = false;
            pl.UnlockXp = pl.UnlockPLevel = pl.GametypeBan = 0;
            pl.MaxPartySize = 1;
            pl.MinPartySize = 0;
            pl.MaxLocalPlayers = 1;
            pl.DisableGuests = false;
            pl.LeagueId = 0;
            pl.ParkingPlaylist = 0;
            t_.SkipRestOfLine();
        }

        void Script()
        {
            if (state_ != 1)
            {
                Print($"Playlist error: line {Line}: Stray 'script' line outside of gametype block\n");
                t_.SkipRestOfLine();
                return;
            }
            string name = t_.ParseOnLine();
            if (Bad)
            {
                Print($"Playlist error: line {Line}: Expected script name after script command\n");
                t_.SkipRestOfLine();
                return;
            }
            p_.gametypes_[p_.numGametypes_].ScriptName = p_.Strdup(name);
            t_.SkipRestOfLine();
        }

        void Rule()
        {
            string rule = t_.ParseRestOfLine();
            switch (state_)
            {
                case 1:
                    if (!p_.AppendRules(p_.gametypes_[p_.numGametypes_].Rules, rule))
                    {
                        PrintError($"Error adding '{rule}' to gametype {p_.gametypes_[p_.numGametypes_].InternalName} rules\n");
                        t_.SkipRestOfLine();
                        return;
                    }
                    break;
                case 2:
                    if (!p_.AppendRules(p_.playlists_[cur_].Rules, rule))
                    {
                        PrintError($"Error adding '{rule}' to playlist {cur_} rules\n");
                        t_.SkipRestOfLine();
                        return;
                    }
                    break;
                case 3:
                    if (!p_.AppendRules(p_.supercategories_[p_.supercategoryCount_].Rules, rule))
                    {
                        PrintError($"Error adding '{rule}' to supercategory {p_.supercategories_[p_.supercategoryCount_].InternalName} rules\n");
                        t_.SkipRestOfLine();
                        return;
                    }
                    break;
                case 4:
                    if (!p_.AppendRules(p_.categories_[p_.categoryCount_].Rules, rule))
                    {
                        PrintError($"Error adding '{rule}' to category {p_.categories_[p_.categoryCount_].InternalName} rules\n");
                        t_.SkipRestOfLine();
                        return;
                    }
                    break;
                case 5:
                    break;
                default:
                    PrintError($"Playlist error: line {Line}: 'rule' found outside of any gametype or playlist block\n");
                    t_.SkipRestOfLine();
                    return;
            }
            t_.SkipRestOfLine();
        }

        void StoreName(string value)
        {
            switch (state_)
            {
                case 1: p_.gametypes_[p_.numGametypes_].LocalizedName = p_.Strdup(value); break;
                case 2: p_.playlists_[cur_].Name = p_.Strdup(value); break;
                case 3: p_.supercategories_[p_.supercategoryCount_].LocalizedName = p_.Strdup(value); break;
                case 4: p_.categories_[p_.categoryCount_].LocalizedName = p_.Strdup(value); break;
            }
        }

        void Name()
        {
            string lang = t_.ParseOnLine();
            if (Bad)
            {
                Print("Playlist error: Expected language name after name command\n");
                t_.SkipRestOfLine();
                return;
            }
            bool match = Is(lang, Language);
            if (match || (!nameSet_ && Is(lang, "english")))
            {
                string value = t_.ParseOnLine();
                if (Bad)
                {
                    Print($"Playlist error: line {Line}: Expected {(state_ != 2 ? "gametype" : "playlist")} name after name command\n");
                    t_.SkipRestOfLine();
                    return;
                }
                if (match)
                    nameSet_ = true;
                if (state_ >= 1 && state_ <= 4)
                    StoreName(value);
            }
            t_.SkipRestOfLine();
        }

        void Icon()
        {
            if (state_ != 5 && state_ != 0)
            {
                if (state_ == 2)
                {
                    string v = t_.ParseOnLine();
                    p_.playlists_[cur_].IconName = p_.Strdup(v);
                }
                else if (state_ == 3)
                {
                    string v = t_.ParseOnLine();
                    p_.supercategories_[p_.supercategoryCount_].IconName = p_.Strdup(v);
                }
                else if (state_ == 4)
                {
                    string v = t_.ParseOnLine();
                    p_.categories_[p_.categoryCount_].IconName = p_.Strdup(v);
                }
                else
                {
                    PrintError($"Playlist error: line {Line}: Stray 'icon' line outside of category/playlist block\n");
                }
            }
            t_.SkipRestOfLine();
        }

        void Filter()
        {
            if (state_ != 5 && state_ != 0)
            {
                if (state_ == 3)
                    p_.supercategories_[p_.supercategoryCount_].Filter = p_.Strdup(t_.ParseRestOfLine());
                else if (state_ == 4)
                    p_.categories_[p_.categoryCount_].Filter = p_.Strdup(t_.ParseRestOfLine());
                else
                {
                    Print($"Playlist error: line {Line}: filter keyword outside of category block\n");
                    t_.SkipRestOfLine();
                    return;
                }
                return;
            }
            t_.SkipRestOfLine();
        }

        void SetDescription(string text, bool lockText)
        {
            string value = p_.StrdupNewline(text);
            if (state_ == 2)
            {
                if (lockText) p_.playlists_[cur_].LockDescription = value; else p_.playlists_[cur_].Description = value;
            }
            else if (CurrentCategory is { } c)      // retail writes categories[categoryCount] for every other state
            {
                if (lockText) c.LockDescription = value; else c.Description = value;
            }
        }

        void Description()
        {
            if (state_ == 5 || state_ == 0)
            {
                t_.SkipRestOfLine();
                return;
            }
            string lang = t_.ParseOnLine();
            if (Bad)
            {
                Print($"Playlist error: line {Line}: Expected language name after description command\n");
                t_.SkipRestOfLine();
                return;
            }
            if (Is(lang, Language))
            {
                string text = t_.ParseOnLine();
                if (!Bad)
                {
                    descSet_ = true;
                    SetDescription(text, false);
                    t_.SkipRestOfLine();
                    return;
                }
            }
            else
            {
                if (descSet_ || !Is(lang, "english"))
                {
                    t_.SkipRestOfLine();
                    return;
                }
                string text = t_.ParseOnLine();
                if (!Bad)
                {
                    SetDescription(text, false);
                    t_.SkipRestOfLine();
                    return;
                }
            }
            Print($"Playlist error: line {Line}: Expected playlist description after description <language> command\n");
            t_.SkipRestOfLine();
        }

        void LockDescription()
        {
            if (state_ == 5 || state_ == 0)
            {
                t_.SkipRestOfLine();
                return;
            }
            string lang = t_.ParseOnLine();
            if (Bad)
            {
                Print($"Playlist error: line {Line}: Expected language name after lockdescription command\n");
                t_.SkipRestOfLine();
                return;
            }
            if (Is(lang, Language))
            {
                string text = t_.ParseOnLine();
                if (Bad)
                    Print($"Playlist error: line {Line}: Expected playlist lockdescription after description <language> command\n");
                else
                {
                    descSet_ = true;
                    SetDescription(text, true);
                }
                t_.SkipRestOfLine();
                return;
            }
            if (!descSet_ && Is(lang, "english"))
            {
                string text = t_.ParseOnLine();
                if (Bad)
                    Print($"Playlist error: line {Line}: Expected playlist lockdescription after lockdescription <language> command\n");
                else
                    SetDescription(text, true);
            }
            t_.SkipRestOfLine();
        }

        void SetDvar()
        {
            if (state_ != 6)
            {
                PrintError($"Playlist error: line {Line}: found 'setdvar' flag outside of settings definition.\n");
                t_.SkipRestOfLine();
                return;
            }
            string name = t_.ParseOnLine();
            string value = t_.ParseOnLine();
            p_.host_.SetDvarFromString(name, value);
            t_.SkipRestOfLine();
        }

        void VisibleProfileVar()
        {
            string name = t_.ParseOnLine();
            t_.SkipRestOfLine();
            if (state_ == 2)
            {
                PlaylistInfo pl = p_.playlists_[cur_];
                pl.VisibleProfileVar = true;
                pl.VisProfileVar = p_.host_.ProfileSettingByName(name);
                if (pl.VisProfileVar >= 0)
                    return;
                pl.VisibleProfileVar = false;
            }
            else if (state_ == 3 || state_ == 4)
            {
                PlaylistCategory c = state_ == 3 ? p_.supercategories_[p_.supercategoryCount_] : p_.categories_[p_.categoryCount_];
                c.VisibleProfileVar = true;
                c.VisProfileVar = p_.host_.ProfileSettingByName(name);
                if (c.VisProfileVar >= 0)
                    return;
                c.VisibleProfileVar = false;
            }
            else
            {
                PrintError($"Playlist error: line {Line}: found 'visible_profilevar' flag outside of playlist or category definition.\n");
                return;
            }
            PrintError($"Playlist error: line {Line}: found 'visible_profilevar' but no matching DVAR.\n");
        }

        void BuyDvar()
        {
            string name = t_.ParseOnLine();
            t_.SkipRestOfLine();
            if (state_ != 2)
                return;
            PlaylistInfo pl = p_.playlists_[cur_];
            pl.BuyableDvar = true;
            if (p_.host_.DvarExists(name))
                pl.BuyDvar = name;
            else
            {
                pl.BuyDvar = null;
                PrintError($"Playlist error: line {Line}: found 'buy_dvar' but no matching DVAR.\n");
            }
        }

        void Unlock(string field, bool isXp)
        {
            if (state_ == 2)
            {
                int v = ParseIntRange(field, int.MinValue, int.MaxValue);
                if (isXp) p_.playlists_[cur_].UnlockXp = v; else p_.playlists_[cur_].UnlockPLevel = v;
            }
            else if (state_ == 3 || state_ == 4)
            {
                int v = ParseIntRange(field, 0, int.MaxValue);
                PlaylistCategory c = state_ == 3 ? p_.supercategories_[p_.supercategoryCount_] : p_.categories_[p_.categoryCount_];
                if (isXp) c.UnlockXp = v; else c.UnlockPLevel = v;
            }
            else
            {
                PrintError($"Playlist error: line {Line}: Stray '{field}' line outside of playlist or category block\n");
            }
            t_.SkipRestOfLine();
        }

        /// <summary>A playlist-block-only integer line: state 2 parses and stores, any other state prints the "Stray" error.</summary>
        void PlaylistOnlyInt(string field, string strayName, int min, int max, Action<PlaylistInfo, int> store)
        {
            if (state_ == 2)
                store(p_.playlists_[cur_], ParseIntRange(field, min, max));
            else
                PrintError($"Playlist error: line {Line}: Stray '{strayName}' line outside of playlist block\n");
            t_.SkipRestOfLine();
        }

        void Dlc()
        {
            if (state_ == 2 || state_ == 3 || state_ == 4)
            {
                int pack = ParseIntRange("dlc", 1, int.MaxValue);
                uint bit = 1u << ((pack + 1) & 0x1f);
                if (state_ == 2) p_.playlists_[cur_].RequiredDlcMask |= bit;
                else if (state_ == 3) p_.supercategories_[p_.supercategoryCount_].RequiredDlcMask |= bit;
                else p_.categories_[p_.categoryCount_].RequiredDlcMask |= bit;
            }
            else
            {
                PrintError($"Playlist error: line {Line}: Stray 'requiredDlcPack' line outside of playlist or category block\n");
            }
            t_.SkipRestOfLine();
        }

        void DirectToStore()
        {
            if (state_ != 4)
            {
                PrintError($"Category error: line {Line}: Stray 'directtostoreifmissingdlc' line outside category block\n");
                t_.SkipRestOfLine();
                return;
            }
            PlaylistCategory c = p_.categories_[p_.categoryCount_];
            c.DirectToStoreIfMissingDlc = true;
            if (ParseRequiredDlc("Title", out string title))
            {
                c.DlcRequiredPopupTitle = title;
                if (ParseRequiredDlc("Description", out string desc))
                {
                    c.DlcRequiredPopupDesc = desc;
                    t_.SkipRestOfLine();
                }
            }
        }

        /// <summary>LAB_006b955f: a token that is no keyword. In a maplist block it is a map name (one per line);
        /// in a playlist block the line is an entry row "map,gametype[,startloc],weight" read from the line start in
        /// CSV mode; in any other state the token is ignored and the line is NOT skipped (the rest of the line is
        /// read as further keywords).</summary>
        void EntryOrMapName(string token)
        {
            if (state_ != 2)
            {
                if (state_ == 7)
                {
                    if (p_.mapNameCount_ < MaxMapNames)
                    {
                        p_.mapNames_[p_.mapNameCount_++] = p_.Strdup(token);
                        ++p_.mapLists_[p_.mapListCount_ - 1].Count;
                        t_.SkipRestOfLine();
                        return;
                    }
                    PrintError($"line {Line}: Exceeded max total mapnames {MaxMapNames} in maplist {p_.mapLists_[p_.mapListCount_ - 1].Name}\n");
                }
                return;
            }
            t_.UngetToken();
            t_.Csv = true;
            if (!ParseEntryRow(out string map, out string gametype, out string startLoc, out int weight))
            {
                t_.SkipRestOfLine();
                t_.Csv = false;
                return;
            }
            t_.SkipRestOfLine();
            t_.Csv = false;
            ExpandEntry(map, gametype, startLoc, weight);
        }

        bool ParseEntryRow(out string map, out string gametype, out string startLoc, out int weight)
        {
            map = gametype = startLoc = "";
            weight = 0;
            string f = t_.ParseOnLine();
            if (!Bad)
            {
                map = Trim63(f);
                f = t_.ParseOnLine();
                if (!Bad)
                {
                    gametype = Trim63(f);
                    bool ok = true;
                    if (p_.host_.ZombiesMode)
                    {
                        f = t_.ParseOnLine();
                        if (Bad)
                            ok = false;
                        else
                            startLoc = Trim63(f);
                    }
                    if (ok)
                    {
                        f = t_.ParseOnLine();
                        if (!Bad)
                        {
                            weight = Atoi(f);
                            if (weight >= 1)
                                return true;
                        }
                    }
                }
            }
            PrintError($"line {Line}: Invalid line in playlist {cur_}\n");
            return false;
        }

        /// <summary>The entry row after FindMaplist of its map and start location fields (006b9...): a map list in
        /// either column expands to one entry per name (both: the cross product), each with the row's weight.</summary>
        void ExpandEntry(string map, string gametype, string startLoc, int weight)
        {
            PlaylistMapList? mapList = p_.FindMaplist(map);
            PlaylistMapList? locList = p_.FindMaplist(startLoc);
            if (mapList is null)
            {
                if (locList is null)
                {
                    if (p_.totalEntries_ < MaxEntries)
                    {
                        string sl = p_.Strdup(startLoc), gt = p_.Strdup(gametype), mp = p_.Strdup(map);
                        SetEntry(mp, gt, sl, weight);
                        return;
                    }
                }
                else if (locList.Count + p_.totalEntries_ < MaxEntries)
                {
                    for (int j = locList.Base; j < locList.Base + locList.Count; ++j)
                    {
                        string gt = p_.Strdup(gametype), mp = p_.Strdup(map);
                        SetEntry(mp, gt, p_.mapNames_[j], weight);
                    }
                    return;
                }
            }
            else if (locList is not null || mapList.Count + p_.totalEntries_ < MaxEntries)
            {
                for (int k = mapList.Base; k < mapList.Base + mapList.Count; ++k)
                {
                    if (locList is null)
                    {
                        string sl = p_.Strdup(startLoc), gt = p_.Strdup(gametype);
                        SetEntry(p_.mapNames_[k], gt, sl, weight);
                    }
                    else if (locList.Count + p_.totalEntries_ < MaxEntries)
                    {
                        for (int j = locList.Base; j < locList.Base + locList.Count; ++j)
                        {
                            string gt = p_.Strdup(gametype);
                            SetEntry(p_.mapNames_[k], gt, p_.mapNames_[j], weight);
                        }
                    }
                    else
                    {
                        PrintError($"line {Line}: Exceeded max total entries {MaxEntries} in playlist {cur_}\n");
                    }
                }
                return;
            }
            PrintError($"line {Line}: Exceeded max total entries {MaxEntries} in playlist {cur_}\n");
        }

        /// <summary>006ba0a0 Playlist_SetPlaylistEntry: appends the entry, ignore = 0; the remaining weight is NOT set
        /// (ResetWeights does that), and the start location is stored only in Zombies mode.</summary>
        void SetEntry(string map, string gametype, string startLoc, int weight)
        {
            var e = new PlaylistEntry { MapName = map, Gametype = gametype, FullWeight = weight, Ignore = 0 };
            if (p_.host_.ZombiesMode)
                e.StartLoc = startLoc;
            p_.entries_[p_.totalEntries_] = e;
            ++p_.playlists_[cur_].NumEntries;
            ++p_.totalEntries_;
        }
    }
}
