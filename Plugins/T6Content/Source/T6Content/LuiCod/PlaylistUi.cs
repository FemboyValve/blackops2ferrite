namespace T6.Content.LuiCod;

// ============================================================================
// O2b: the playlist front end (what Engine.GetPlaylists / GetPlaylistCategories / GetPlaylistSuperCategories / GetPlaylistID /
// SetPlaylistID / IsPlaylistLocked answer), as pure logic over the O2a data model (Playlists.cs) so it can be tested without a VM.
//
// Evidence: the recomp's Game/Client/src/PC/lui_cod_pc/lui_cod_playlists_client.cpp [recomp-unproven: a reconstruction written against the
// installed Steam t6mp's runtime image by another session; installed addresses 00938ad0.. differ from the port's reference image], the
// recomp's Party_GetLobbySessionFlags 004f1500 / Party_CheckPlaylistRules 004f2bf0 / Party_SetupPlayList 004fab10 /
// Party_ChooseNextPlaylist 004fac50 / Party_ChoosePlaylistEntry 004fabf0 / PartyHost_DetermineVoteWinner 005095f0 [recomp].
// NOT RETAIL: playerCount is 0 (the per-playlist population counters "playlist/%d" come from Demonware; no population service exists);
// league season name / news are empty (no league service); lock reason 11 (league team) holds for every league playlist (no league
// teams exist); reason 13 (finishedSoloRequired) is treated as satisfied (the campaign stats are not part of the port).
// ============================================================================

/// <summary>The party / stats / content state the playlist front end reads.</summary>
internal interface IPlaylistUiEnv
{
    /// <summary>Live_IsUserSignedInToDemonware with the stats fetched (lock reason 1 otherwise).</summary>
    bool UserReady(int controller);
    int Rank(int controller);
    int Prestige(int controller);
    /// <summary>The members of the running party (at least 1).</summary>
    int PartySize { get; }
    /// <summary>Party_GetMaxLocalPlayers (party_maxlocalplayers).</summary>
    int MaxLocalPlayers { get; }
    /// <summary>The packs we own (Content_GetAvailablePackFlags).</summary>
    int AvailablePacks { get; }
    /// <summary>The packs the whole party owns (Party_FullPartyMapPackFlags).</summary>
    int PartyPacks { get; }
    /// <summary>s_winUserData[c].tier (0 = normal user).</summary>
    int UserTier { get; }
    /// <summary>The campaign-finished condition of finishedSoloRequired.</summary>
    bool FinishedSolo(int controller);
}

internal sealed record PlaylistRow(int Index, string Name, string Description, int PlayerCount, string IconName, bool Locked, int LockReason,
                                   int LeagueId);

internal sealed record PlaylistCategoryRow(int Index, string Name, string Description, int PlayerCount, string IconName, bool Locked, string Filter,
                                           bool DirectToStore, string DlcRequiredPopupTitle, string DlcRequiredPopupDesc, bool PartyMissingDlc,
                                           IReadOnlyList<PlaylistRow> Playlists, string InternalName = "");

internal sealed record PlaylistSuperCategoryRow(int Index, string Name, string LoadName, string Description, int PlayerCount, string IconName, string Filter);

internal static class PlaylistLock
{
    public const int None = 0, NotReady = 1, Rank = 2, Prestige = 3, PartyTooBig = 4, PartyTooSmall = 5, MissingDlc = 9, LeagueTeam = 11,
        TooManyLocalPlayers = 12, FinishedSoloRequired = 13;
}

internal sealed class T6PlaylistUi(T6Playlists playlists, IPlaylistUiEnv env)
{
    public T6Playlists Playlists { get; } = playlists;
    public IPlaylistUiEnv Env { get; } = env;

    /// <summary>A requirement of the playlist file: positive = at least, negative = below its absolute value, 0 = none.</summary>
    public static bool MeetsRequirement(int value, int requirement) =>
        requirement == 0 || (requirement > 0 ? value >= requirement : value < -requirement);

    bool MissingDlc(uint mask) => (mask & ~(uint)Env.AvailablePacks) != 0;

    bool Populated(int id) => (uint)id < T6Playlists.MaxPlaylists && Playlists.Playlist(id).NumEntries != 0;

    /// <summary>00712650 (installed): the first failing rule, 0 when the playlist can be chosen.</summary>
    public int LockReason(int controller, int id)
    {
        if (!Env.UserReady(controller) || (uint)id >= T6Playlists.MaxPlaylists)
            return PlaylistLock.NotReady;
        PlaylistInfo p = Playlists.Playlist(id);
        if (!MeetsRequirement(Env.Rank(controller), p.UnlockXp))
            return PlaylistLock.Rank;
        if (!MeetsRequirement(Env.Prestige(controller), p.UnlockPLevel))
            return PlaylistLock.Prestige;
        int party = Math.Max(1, Env.PartySize);
        if (p.MaxPartySize > 0 && party > p.MaxPartySize)
            return PlaylistLock.PartyTooBig;
        if (party < p.MinPartySize)
            return PlaylistLock.PartyTooSmall;
        if (p.MaxLocalPlayers > 0 && Env.MaxLocalPlayers > p.MaxLocalPlayers)
            return PlaylistLock.TooManyLocalPlayers;
        if (p.FinishedSoloRequired && !Env.FinishedSolo(controller))
            return PlaylistLock.FinishedSoloRequired;
        if (p.LeagueId != 0)
            return PlaylistLock.LeagueTeam;
        if (MissingDlc(p.RequiredDlcMask))
            return PlaylistLock.MissingDlc;
        return PlaylistLock.None;
    }

    public bool IsLocked(int controller, int id) => LockReason(controller, id) != PlaylistLock.None;

    int CategoryLockReason(int controller, PlaylistCategory c)
    {
        if (!Env.UserReady(controller))
            return PlaylistLock.NotReady;
        if (!MeetsRequirement(Env.Rank(controller), c.UnlockXp))
            return PlaylistLock.Rank;
        if (!MeetsRequirement(Env.Prestige(controller), c.UnlockPLevel))
            return PlaylistLock.Prestige;
        return PlaylistLock.None;
    }

    /// <summary>007129b0: the listed playlists of a category (-1 = all): entries present, the category matches, not hidden by missing DLC.</summary>
    public List<PlaylistRow> GetPlaylists(int controller, int categoryFilter)
    {
        var rows = new List<PlaylistRow>();
        for (int id = 0; id < T6Playlists.MaxPlaylists; ++id)
        {
            if (!Populated(id))
                continue;
            PlaylistInfo p = Playlists.Playlist(id);
            if (categoryFilter != -1 && p.Category != categoryFilter)
                continue;
            if (p.HideIfMissingDlc && MissingDlc(p.RequiredDlcMask))
                continue;
            int reason = LockReason(controller, id);
            string description = reason != 0 && p.LockDescription.Length != 0 ? p.LockDescription : p.Description;
            rows.Add(new PlaylistRow(id, p.Name, description, 0, p.IconName, reason != 0, reason, p.LeagueId));
        }
        return rows;
    }

    /// <summary>007133b0: the populated, visible categories of a super category (-1 = all) with their nested playlists.</summary>
    public List<PlaylistCategoryRow> GetCategories(int controller, int superCategoryFilter)
    {
        var rows = new List<PlaylistCategoryRow>();
        for (int id = 0; id < Math.Min(Playlists.CategoryCount, T6Playlists.MaxCategories); ++id)
        {
            PlaylistCategory c = Playlists.Category(id);
            if (superCategoryFilter != -1 && c.Supercategory != superCategoryFilter)
                continue;
            if (c.PlaylistCount == 0 || (c.HideIfMissingDlc && MissingDlc(c.RequiredDlcMask)) || c.MinUserTier > Env.UserTier)
                continue;
            int reason = CategoryLockReason(controller, c);
            bool directToStore = c.DirectToStoreIfMissingDlc && MissingDlc(c.RequiredDlcMask);
            bool partyMissing = (c.RequiredDlcMask & ~(uint)Env.PartyPacks) != 0;
            string description = reason != 0 && c.LockDescription.Length != 0 ? c.LockDescription : c.Description;
            rows.Add(new PlaylistCategoryRow(id, c.LocalizedName, description, 0, c.IconName, reason != 0, c.Filter, directToStore,
                directToStore ? c.DlcRequiredPopupTitle : "", directToStore ? c.DlcRequiredPopupDesc : "", partyMissing,
                GetPlaylists(controller, id), c.InternalName ?? ""));
        }
        return rows;
    }

    /// <summary>00712880.</summary>
    public List<PlaylistSuperCategoryRow> GetSuperCategories()
    {
        var rows = new List<PlaylistSuperCategoryRow>();
        for (int id = 0; id < Math.Min(Playlists.SupercategoryCount, T6Playlists.MaxCategories); ++id)
        {
            PlaylistCategory s = Playlists.Supercategory(id);
            if (s.PlaylistCount == 0 || (s.HideIfMissingDlc && MissingDlc(s.RequiredDlcMask)))
                continue;
            rows.Add(new PlaylistSuperCategoryRow(id, s.LocalizedName, s.InternalName ?? "", s.Description, 0, s.IconName, s.Filter));
        }
        return rows;
    }

    /// <summary>00712b90: s_playlistId when it is below 200 with entries; else "Invalid setting for their playlist %d" is printed and the first
    /// populated playlist whose category is not -1 is forced (the id stays when there is none).</summary>
    public int ValidatedPlaylistId(Action<string>? print = null)
    {
        int id = Playlists.SelectedPlaylistId;
        if (Populated(id))
            return id;
        print?.Invoke($"Invalid setting for their playlist {id}\n");
        for (int i = 0; i < T6Playlists.MaxPlaylists; ++i)
        {
            if (Playlists.Playlist(i).Category != -1 && Populated(i))
            {
                print?.Invoke($"Forcing playlist to {i}\n");
                Playlists.SelectedPlaylistId = i;
                return i;
            }
        }
        return id;
    }

    /// <summary>The current playlist (s_playlistId) when it is valid, else null (the getters answer empty).</summary>
    public PlaylistInfo? Current => (uint)Playlists.SelectedPlaylistId < T6Playlists.MaxPlaylists && Playlists.HavePlaylists
        ? Playlists.Playlist(Playlists.SelectedPlaylistId) : null;

    /// <summary>GetPlaylistMaxPartySize (006e5010): 0 before the playlists loaded.</summary>
    public int CurrentMaxPartySize => Playlists.GetMaxPartySize(Playlists.SelectedPlaylistId);

    /// <summary>Party_GetLobbySessionFlags in game mode 3 (004f1500): 0x32f when the playlists are not loaded or the maximum party size is below 2,
    /// else 0x2f; | 0x400.</summary>
    public int WagerSessionFlags() => (Playlists.HavePlaylists && CurrentMaxPartySize >= 2 ? 0x2f : 0x32f) | 0x400;

    /// <summary>The winner of the map vote (PartyHost_DetermineVoteWinner 005095f0): 1 rotational map, 2 previous map, 3 next rotational map.
    /// Ties go to 1, then 3.</summary>
    public static int VoteWinner(int votes1, int votes2, int votes3)
    {
        int best = Math.Max(votes1, Math.Max(votes3, votes2));
        return best == votes1 ? 1 : best == votes3 ? 3 : 2;
    }
}
