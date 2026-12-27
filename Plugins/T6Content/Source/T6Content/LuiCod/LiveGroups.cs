using Ferrite.Managed;

namespace T6.Content.LuiCod;

// ============================================================================
// LiveGroups: the Demonware "group" counts retail shows as the online player count and the per playlist / match type populations.
//   Retail: recomp Engine/src/Online/live_groups_dw.cpp. LiveGroups_Init 007d6f90 (the set table, line 221), LiveGroups_GetGroupID 007d7b50 (line 131),
//   LiveGroups_GetCount 007d7ec0 (line 12), LiveGroups_GetCounts 007d7a10 (line 51; client t6zm 0084D400, called from the Live frame at
//   Game/Client/src/PC/cl_party_pc/cl_online_services_frame.cpp:234 for controller 0), LiveGroups_GetGroupCountsComplete 007d79b0 (line 109).
//   Readers: UIExpression GetLiveGroupCount 006e8bc0 (source_part61.cpp:1715), GetTotalPlayersOnlineString 006e7280 (source_part63.cpp:355, path "online"),
//   Engine.GetPlayerGroupCount 00981950 / GetPlayerGroupCountInt 0097df50 (Game/Client/src/PC/lui_cod_pc/lui_cod_online_menu_client.cpp:192, :206).
//   The Lua of the MP online menus (codmenu.lua, mapinfoimage.lua, mainlobby.lua GetOnlinePlayerCountText) shows
//   Engine.Localize("MENU_PLAYERS_ONLINE", Engine.GetPlayerGroupCount("matchtype/<public|league|private|theater>")) and hides it when the answer is "".
// What counts: a count is only requested while a reader TOUCHED the counts (s_touchedCounts); the request runs when the Demonware lobby is connected, at most every
// groupDownloadInterval seconds (default 900), one in flight, for every group id 0 .. s_groupCount-1 (bdGroup::getGroupCounts 0x1c / 4, a READ). The membership
// UPLOAD (LiveGroups_SetGroups: bdGroup::setGroups 0x1c / 1) is NOT ported and never will be on this plugin (it is a Demonware write): other players' uploads fill the counts.
// Transport: the engine's generic read-only Population service (OnlineServices.Population.QueryCountsAsync); the Demonware platform answers it with bdGroup::getGroupCounts
// (Plugins/OnlineDemonware/src/platform_population.cpp).
// ============================================================================
internal static class LuiCodGroups
{
    /// <summary>One entry of s_groupSets (LiveGroups_Init): the retail sets, the names of the two named sets, the capacity and the first group index.</summary>
    internal sealed class GroupSet
    {
        public string Name = "";
        public string[]? GroupNames;
        public int Capacity;
        public int Start;
    }

    // s_onlineNames (00bbd334) and s_matchtypeNames (00bbd344), Engine/Data/ghidra_data_definitions.cpp:141712-141717, :142056-142058.
    static readonly string[] s_onlineNames = ["mp", "sp", "zm"];
    static readonly string[] s_matchtypeNames = ["public", "league", "private", "theater", "systemlink", "splitscreen"];

    static GroupSet[] s_groupSets = [];
    static int s_groupCount;
    static bool s_zombies;
    static bool s_built;

    static readonly uint[] s_groupCounts = new uint[1024];   // s_groupCounts: memset(0x1000) = 1024 u32 (live_groups_dw.cpp:112)
    static bool s_touchedCounts;
    static bool s_groupCountsFetched;
    static long s_groupUpdateTime;
    static T6OnlineOp<IReadOnlyList<OnlinePopulationCount>>? s_op;
    static long s_requestedAt;
    const int RequestTimeoutMs = 60_000;

    /// <summary>LiveGroups_Init (live_groups_dw.cpp:221-400): the 22 sets in retail order. The RUNNING mode's set of each pair has the plain name: with
    /// sSessionModeState &amp; 0x10 (zombies) the pair is {X_mp, X}, otherwise {X, X_zm} (e.g. live_groups_dw.cpp:239-255: "live" becomes "live_mp" only
    /// when zombies, the second "live" becomes "live_zm" only when not). So the MP menus' "matchtype/public" is the MP public population.</summary>
    static void Build(bool zombies)
    {
        string Mp(string name) => zombies ? name + "_mp" : name;
        string Zm(string name) => zombies ? name : name + "_zm";
        // Retail: a pair is (mp set, zm set); in the MP image {X, X_zm}, in the ZM image {X_mp, X}. (Fixed 2026-12-04: the names were swapped, so the
        // MP front end read the Zombies "matchtype/public" count and showed 0 players while retail showed 143.)
        (string name, string[]? names, int capacity)[] table =
        [
            ("online", s_onlineNames, 0),
            (Mp("live"), null, 1), (Zm("live"), null, 1),
            (Mp("playlist"), null, 0x100), (Zm("playlist"), null, 0x20),
            (Mp("localplayers"), null, 4), (Zm("localplayers"), null, 4),
            (Mp("matchtype"), s_matchtypeNames, 0), (Zm("matchtype"), s_matchtypeNames, 0),
            (Mp("inparty"), null, 1), (Zm("inparty"), null, 1),
            (Mp("gametype"), null, 0x1a), (Zm("gametype"), null, 0xe),
            (Mp("maps"), null, 0x20), (Zm("maps"), null, 0x20),
            ("streaming", null, 2), ("dedicatedstatus", null, 3), ("playingondedicated", null, 1),
            ("dlc", null, 0xe), ("streamprovider", null, 5),
            (Mp("partysize"), null, 10), (Zm("partysize"), null, 5),
        ];
        var sets = new GroupSet[table.Length];
        int total = 0;
        for (int i = 0; i < table.Length; ++i)
        {
            var (name, names, capacity) = table[i];
            sets[i] = new GroupSet { Name = name, GroupNames = names, Start = total, Capacity = names?.Length ?? capacity };
            total += sets[i].Capacity;
        }
        s_groupSets = sets;
        s_groupCount = total;
        s_zombies = zombies;
        s_built = true;
    }

    /// <summary>Tests: the first group index a path resolves to in the given mode's table (-2 when the path does not resolve).</summary>
    internal static int GroupIndexForTest(bool zombies, string path)
    {
        Build(zombies);
        s_built = false;   // the next real reader rebuilds for the running mode
        return GetGroupId(path, out int id, out var set) && set is not null ? set.Start + Math.Max(id, 0) : -2;
    }

    static void EnsureBuilt()
    {
        bool zombies = LuiCodEngine.Current.ModeProfile.IsZombies;
        if (!s_built || s_zombies != zombies)
            Build(zombies);
    }

    /// <summary>LiveGroups_GetGroupID 007d7b50 (without the Com_PrintError lines of the client image 005429c0).</summary>
    static bool GetGroupId(string path, out int groupId, out GroupSet? set)
    {
        groupId = 0;
        set = null;
        int slash = path.IndexOf('/');
        string? sub = null;
        string setName = path;
        if (slash >= 0)
        {
            setName = path[..slash];
            sub = slash + 1 < path.Length ? path[(slash + 1)..] : null;
        }
        foreach (var candidate in s_groupSets)
        {
            if (!string.Equals(candidate.Name, setName, StringComparison.OrdinalIgnoreCase))
                continue;
            set = candidate;
            if (sub is null)
            {
                groupId = -1;
                return true;
            }
            if (candidate.GroupNames is { } names)
            {
                for (int j = 0; j < candidate.Capacity; ++j)
                {
                    if (string.Equals(sub, names[j], StringComparison.OrdinalIgnoreCase))
                    {
                        groupId = j;
                        return true;
                    }
                }
                return false;
            }
            groupId = int.TryParse(sub, out int parsed) ? parsed : 0;   // atoi
            return groupId <= candidate.Capacity;
        }
        return false;
    }

    /// <summary>LiveGroups_GetCount 007d7ec0: the count of one group, or the sum of a whole set (a path without '/'). Marks the counts as in use.</summary>
    internal static uint GetCount(string path)
    {
        EnsureBuilt();
        if (!GetGroupId(path, out int groupId, out var set) || set is null)
            return 0;
        s_touchedCounts = true;
        if (groupId >= 0)
            return Index(set.Start + groupId);
        uint sum = 0;
        for (int i = 0; i < set.Capacity; ++i)
            sum += Index(set.Start + i);
        return sum;
    }

    static uint Index(int at) => (uint)at < (uint)s_groupCounts.Length ? s_groupCounts[at] : 0;

    /// <summary>The "counts available" test of Engine.GetPlayerGroupCount(Int) (lui_cod_online_menu_client.cpp:128): marks the counts in use, answers whether they were fetched.</summary>
    /// <summary>The path argument as text ("" for a missing one).</summary>
    internal static string PathOf(LuiCStr path) => path.IsNull ? "" : System.Text.Encoding.ASCII.GetString(path.Bytes).TrimEnd((char)0);

    internal static bool GroupCountsAvailable()
    {
        s_touchedCounts = true;
        return s_groupCountsFetched;
    }

    internal static void Reset()
    {
        s_op = null;
        s_touchedCounts = false;
        s_groupCountsFetched = false;
        s_groupUpdateTime = 0;
        Array.Clear(s_groupCounts);
    }

    /// <summary>LiveGroups_GetCounts 007d7a10 + the completion 007d79b0, once per Live frame while the Demonware lobby is connected (controller 0).</summary>
    internal static void Frame(IT6Online online, Action<string> log)
    {
        if (!T6RetailWire.Enabled)
            return;
        EnsureBuilt();
        long clock = Environment.TickCount64;
        if (s_op is { } op)
        {
            if (op.IsDone)
            {
                s_op = null;
                Complete(op, log);
            }
            else if (clock - s_requestedAt > RequestTimeoutMs)
            {
                s_op = null;
                s_groupUpdateTime = 0;   // NOT RETAIL: the platform never answered, ask again at the next touch
                log("T6 live groups: the group count request timed out\n");
            }
            return;
        }
        if (!s_touchedCounts)
            return;
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        int interval = IntervalSeconds();
        if (!(interval < now - s_groupUpdateTime))
            return;
        s_touchedCounts = false;
        s_groupUpdateTime = now;
        s_requestedAt = clock;
        try
        {
            var ids = new uint[s_groupCount];   // retail: every group id 0 .. s_groupCount-1
            for (int i = 0; i < ids.Length; ++i)
                ids[i] = (uint)i;
            s_op = online.QueryPopulationCounts(ids);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            s_groupUpdateTime = 0;
            log("T6 live groups: the group count request could not start: " + e.Message + "\n");
        }
    }

    static int IntervalSeconds()
    {
        var dvar = Dvars.Current.Dvar_FindVar("groupDownloadInterval"u8);
        return dvar is null ? 900 : Dvars.Dvar_GetInt(dvar);
    }

    static void Complete(T6OnlineOp<IReadOnlyList<OnlinePopulationCount>> op, Action<string> log)
    {
        if (!op.IsOk || op.Value is not { } rows)
        {
            var result = op.Result;
            s_groupUpdateTime = 0;   // NOT RETAIL: a failed request is asked again at the next touch (retail waits for the interval)
            log($"T6 live groups: the group count request failed: {result.Code} {result.Message}".TrimEnd() + "\n");
            return;
        }
        // LiveGroups_GetGroupCountsComplete: s_groupCounts cleared, then s_groupCounts[id] = count per row; s_groupCountsFetched = true.
        Array.Clear(s_groupCounts);
        foreach (var row in rows)
        {
            if (row.GroupId < (uint)s_groupCounts.Length)
                s_groupCounts[row.GroupId] = row.Count;
        }
        s_groupCountsFetched = true;
        uint online = Index(0) + Index(1) + Index(2);   // the "online" set (start 0, 3 names), read without marking the counts in use
        log($"T6 live groups: {rows.Count} group counts received; players online {online}\n");
    }
}
