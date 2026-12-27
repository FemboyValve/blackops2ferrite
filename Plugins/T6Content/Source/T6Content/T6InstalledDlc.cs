namespace T6.Content;

/// <summary>
/// Detects installed Black Ops II DLC packs directly from an install directory's <c>zone/all</c> fastfiles,
/// without requiring Steam. Maps retail Steam App IDs (t6mp / server LiveSteam_GetAppIdForContentPack) to the
/// map/load fastfiles that ship in each pack.
/// </summary>
public sealed class T6InstalledDlc
{
    public const uint AppIdSp = 0x318da;          // 202970
    public const uint AppIdMp = 0x318ee;          // 202990
    public const uint AppIdZm = 0x33fae;          // 212910
    public const uint AppIdDlc0Mp = 0x357d3;      // 219091 (Nuketown 2025)
    public const uint AppIdDlcZm0 = 0x357d4;      // 219092 (Nuketown Zombies)
    public const uint AppIdDlc0Dd = 0x357d5;      // 219093 (Digital Deluxe)
    public const uint AppIdSeasonPass = 0x357d7;  // 219095 (Season Pass)
    public const uint AppIdDlc1Zm = 0x357d8;      // 219096 (Revolution ZM)
    public const uint AppIdDlc1Mp = 0x357d9;      // 219097 (Revolution MP)
    public const uint AppIdDlc2Mp = 0x357da;      // 219098 (Uprising MP)
    public const uint AppIdDlc2Zm = 0x357db;      // 219099 (Uprising ZM)
    public const uint AppIdDlc3Mp = 0x357dd;      // 219101 (Vengeance MP)
    public const uint AppIdDlc3Zm = 0x357de;      // 219102 (Vengeance ZM)
    public const uint AppIdDlc4Mp = 0x357df;      // 219103 (Apocalypse MP)
    public const uint AppIdDlc4Zm = 0x357e0;      // 219104 (Apocalypse ZM)

    static readonly (uint AppId, string[] RequiredZones)[] s_requiredPackZones =
    [
        (AppIdDlc0Mp, ["mp_nuketown_2020"]),
        (AppIdDlcZm0, ["zm_nuked"]),
        (AppIdDlc1Mp, ["mp_downhill", "mp_hydro", "mp_mirage", "mp_skate"]),
        (AppIdDlc1Zm, ["zm_highrise"]),
        (AppIdDlc2Mp, ["mp_concert", "mp_magma", "mp_studio", "mp_vertigo"]),
        (AppIdDlc2Zm, ["zm_prison"]),
        (AppIdDlc3Mp, ["mp_bridge", "mp_castaway", "mp_paintball", "mp_uplink"]),
        (AppIdDlc3Zm, ["zm_buried"]),
        (AppIdDlc4Mp, ["mp_dig", "mp_frostbite", "mp_pod", "mp_takeoff"]),
        (AppIdDlc4Zm, ["zm_tomb"]),
    ];

    public static T6InstalledDlc Empty { get; } = new(new HashSet<uint>());

    readonly HashSet<uint> installedAppIds_;

    T6InstalledDlc(HashSet<uint> installedAppIds)
    {
        installedAppIds_ = installedAppIds;
    }

    /// <summary>The Steam App IDs detected as installed on disk.</summary>
    public IReadOnlySet<uint> InstalledAppIds => installedAppIds_;

    /// <summary>The same install without the packs named by <paramref name="disabledAppIds"/>: a disabled pack is neither owned nor installed, like a retail account without it. Base apps stay. Disabling any DLC1..DLC4 pack also removes the Season Pass, which would own them all.</summary>
    public T6InstalledDlc Without(IReadOnlySet<uint> disabledAppIds)
    {
        if (disabledAppIds.Count == 0)
            return this;
        var remaining = new HashSet<uint>(installedAppIds_);
        foreach (uint appId in disabledAppIds)
        {
            if (appId is not (AppIdSp or AppIdMp or AppIdZm))
                remaining.Remove(appId);
        }
        if (disabledAppIds.Overlaps(T6DlcSwitch.MapPackAppIds))
            remaining.Remove(AppIdSeasonPass);
        return new T6InstalledDlc(remaining);
    }

    /// <summary>Whether <paramref name="appId"/> was detected in the probed install directory.</summary>
    public bool IsInstalled(uint appId) => installedAppIds_.Contains(appId);

    /// <summary>
    /// Scans <c>&lt;installRoot&gt;/zone/all</c> for each known DLC pack's fastfiles. Never throws on missing
    /// or unreadable directories; returns <see cref="Empty"/> when no valid <c>zone/all</c> directory exists.
    /// </summary>
    public static T6InstalledDlc Probe(string? installRoot)
    {
        if (string.IsNullOrWhiteSpace(installRoot))
            return Empty;

        string zoneAll;
        try
        {
            zoneAll = Path.Combine(Path.GetFullPath(installRoot), "zone", "all");
            if (!Directory.Exists(zoneAll))
                return Empty;
        }
        catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException or System.Security.SecurityException)
        {
            return Empty;
        }

        var installed = new HashSet<uint> { AppIdSp, AppIdMp, AppIdZm };

        bool HasZone(string zoneName)
        {
            try
            {
                string file = Path.Combine(zoneAll, zoneName + ".ff");
                var info = new FileInfo(file);
                return info.Exists && info.Length > 0;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or System.Security.SecurityException)
            {
                return false;
            }
        }

        foreach (var (appId, requiredZones) in s_requiredPackZones)
        {
            bool allPresent = true;
            foreach (string zone in requiredZones)
            {
                if (!HasZone(zone))
                {
                    allPresent = false;
                    break;
                }
            }
            if (allPresent)
                installed.Add(appId);
        }

        if (HasZone("dlc0dd_load_mp") || HasZone("dlc0dd_load_zm"))
            installed.Add(AppIdDlc0Dd);

        bool allMpMapPacks = installed.Contains(AppIdDlc1Mp) && installed.Contains(AppIdDlc2Mp) &&
                             installed.Contains(AppIdDlc3Mp) && installed.Contains(AppIdDlc4Mp);
        bool allZmMapPacks = installed.Contains(AppIdDlc1Zm) && installed.Contains(AppIdDlc2Zm) &&
                             installed.Contains(AppIdDlc3Zm) && installed.Contains(AppIdDlc4Zm);
        if (HasZone("seasonpass_load_mp") || HasZone("seasonpass_load_zm") || allMpMapPacks || allZmMapPacks)
            installed.Add(AppIdSeasonPass);

        return new T6InstalledDlc(installed);
    }
}

/// <summary>
/// The DLC switch: names the content packs a run behaves as if it did not have (not owned, not installed, so no zones, no
/// map-pack bits, no playlists). Project data: <c>"Settings": {"Content": {"DisabledPacks": "dlc1,dlc2"}}</c> in the femproj
/// (<c>ProjectSettings</c> has no arrays, so a comma/space separated string), overridable per run with
/// <c>--disable-dlc=&lt;list&gt;</c>. Names: <c>dlc0</c>, <c>dlczm0</c>, <c>dlc0dd</c>, <c>seasonpass</c>, <c>dlc1</c>..<c>dlc4</c>
/// (the MP and ZM packs of that number) and <c>all</c> (every pack above; the base game stays). Unknown names are ignored.
/// </summary>
public static class T6DlcSwitch
{
    public const string SettingKey = "Content.DisabledPacks";
    public const string ArgumentName = "disable-dlc";

    static readonly (string Name, uint[] AppIds)[] s_packs =
    [
        ("dlc0", [T6InstalledDlc.AppIdDlc0Mp]),
        ("dlczm0", [T6InstalledDlc.AppIdDlcZm0]),
        ("dlc0dd", [T6InstalledDlc.AppIdDlc0Dd]),
        ("seasonpass", [T6InstalledDlc.AppIdSeasonPass]),
        ("dlc1", [T6InstalledDlc.AppIdDlc1Mp, T6InstalledDlc.AppIdDlc1Zm]),
        ("dlc2", [T6InstalledDlc.AppIdDlc2Mp, T6InstalledDlc.AppIdDlc2Zm]),
        ("dlc3", [T6InstalledDlc.AppIdDlc3Mp, T6InstalledDlc.AppIdDlc3Zm]),
        ("dlc4", [T6InstalledDlc.AppIdDlc4Mp, T6InstalledDlc.AppIdDlc4Zm]),
    ];

    /// <summary>The MP and ZM app ids of DLC1..DLC4.</summary>
    internal static readonly IReadOnlySet<uint> MapPackAppIds = new HashSet<uint>
    {
        T6InstalledDlc.AppIdDlc1Mp, T6InstalledDlc.AppIdDlc1Zm, T6InstalledDlc.AppIdDlc2Mp, T6InstalledDlc.AppIdDlc2Zm,
        T6InstalledDlc.AppIdDlc3Mp, T6InstalledDlc.AppIdDlc3Zm, T6InstalledDlc.AppIdDlc4Mp, T6InstalledDlc.AppIdDlc4Zm,
    };

    /// <summary>The app ids a list names ("dlc1, dlc2", "all"; separators: comma, semicolon, space).</summary>
    public static IReadOnlySet<uint> Parse(string? list)
    {
        var result = new HashSet<uint>();
        if (string.IsNullOrWhiteSpace(list))
            return result;
        foreach (string raw in list.Split([',', ';', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries))
        {
            string name = raw.Trim();
            bool all = string.Equals(name, "all", StringComparison.OrdinalIgnoreCase);
            foreach (var pack in s_packs)
            {
                if (!all && !string.Equals(pack.Name, name, StringComparison.OrdinalIgnoreCase))
                    continue;
                foreach (uint id in pack.AppIds)
                    result.Add(id);
            }
        }
        return result;
    }

    /// <summary>The list a launch argument list names (<c>--disable-dlc=X</c> or <c>--disable-dlc X</c>; the last wins), or null.</summary>
    public static string? FromArguments(IReadOnlyList<string>? arguments)
    {
        if (arguments is null)
            return null;
        string? found = null;
        for (int i = 0; i < arguments.Count; ++i)
        {
            string argument = arguments[i];
            if (argument.StartsWith("--" + ArgumentName + "=", StringComparison.OrdinalIgnoreCase))
                found = argument[(ArgumentName.Length + 3)..];
            else if (string.Equals(argument, "--" + ArgumentName, StringComparison.OrdinalIgnoreCase) && i + 1 < arguments.Count)
                found = arguments[i + 1];
        }
        return found;
    }

    /// <summary>The list this run uses. Precedence: the launch argument, then the player's own choice (the in-game DLC CONTENT screen; <see cref="UserStore"/>), then the project setting.</summary>
    public static string ResolveList(IReadOnlyList<string>? arguments) =>
        FromArguments(arguments) ?? ReadUserList() ?? Ferrite.Managed.ProjectSettings.GetString(SettingKey, "");

    /// <summary>The disabled app ids of this run.</summary>
    public static IReadOnlySet<uint> ResolveForRun() => Parse(ResolveList(Environment.GetCommandLineArgs()));

    // ---------------------------------------------------------------------------------------------------------------
    // NOT RETAIL: the player's own choice, edited on the in-game DLC CONTENT screen (LuiCod/LuiCodDlcMenu.cs) and kept per user.
    // ---------------------------------------------------------------------------------------------------------------

    /// <summary>The per-user key (the engine's UserSettings store: <c>Config/UserSettings.json</c> under the user data folder, never the repo or the game install).</summary>
    public const string UserSettingKey = "bo2.content.disabled_packs";

    /// <summary>Where the player's choice lives. Replaced by tests; the default is the engine's per-user settings store.</summary>
    public static IT6DlcUserStore? UserStore { get; set; } = new T6UserSettingsDlcStore();

    /// <summary>The packs the install has on disk (before the switch), for the screen. Set by the client at boot; null = unknown (the screen lists nothing).</summary>
    public static T6InstalledDlc? InstalledForUi { get; set; }

    /// <summary>The player's saved list ("dlc1,dlc3", "" = nothing disabled), or null when the player never chose.</summary>
    public static string? ReadUserList() => UserStore?.Read();

    /// <summary>Whether this run's launch arguments name the list (the screen's choice then has no effect on this run).</summary>
    public static bool ArgumentOverrides => FromArguments(Environment.GetCommandLineArgs()) != null;

    /// <summary>Pack names in the catalog order.</summary>
    public static IReadOnlyList<string> PackNames { get; } = s_packs.Select(static p => p.Name).ToArray();

    /// <summary>The pack names a list disables ("all" = every pack); unknown names are ignored.</summary>
    public static IReadOnlySet<string> ParseNames(string? list)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(list))
            return result;
        foreach (string raw in list.Split([',', ';', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (string.Equals(raw, "all", StringComparison.OrdinalIgnoreCase))
            {
                foreach (string name in PackNames)
                    result.Add(name);
            }
            else if (PackNames.Contains(raw, StringComparer.OrdinalIgnoreCase))
                result.Add(PackNames.First(n => string.Equals(n, raw, StringComparison.OrdinalIgnoreCase)));
        }
        return result;
    }

    /// <summary>The list text for a set of disabled pack names, in catalog order ("" = none).</summary>
    public static string FormatList(IEnumerable<string> disabledNames)
    {
        var set = new HashSet<string>(disabledNames, StringComparer.OrdinalIgnoreCase);
        return string.Join(",", PackNames.Where(set.Contains));
    }

    /// <summary>The pack names the player's saved choice disables right now (the screen's state: user choice, else the project setting).</summary>
    public static IReadOnlySet<string> CurrentDisabledNames() =>
        ParseNames(ReadUserList() ?? Ferrite.Managed.ProjectSettings.GetString(SettingKey, ""));

    /// <summary>Saves the player's choice. False when there is no store or it refused.</summary>
    public static bool SaveUserDisabled(IEnumerable<string> disabledNames) => UserStore?.Write(FormatList(disabledNames)) ?? false;

    /// <summary>Turns one pack on or off in the player's saved choice.</summary>
    public static bool SetPackEnabled(string name, bool enabled)
    {
        var disabled = new HashSet<string>(CurrentDisabledNames(), StringComparer.OrdinalIgnoreCase);
        if (enabled)
            disabled.Remove(name);
        else if (PackNames.Contains(name, StringComparer.OrdinalIgnoreCase))
            disabled.Add(name);
        return SaveUserDisabled(disabled);
    }

    /// <summary>One row of the DLC CONTENT screen.</summary>
    public readonly record struct UiPack(string Name, string EnglishName, string LocalizeKey, bool Enabled);

    /// <summary>The packs the install has, each with the player's current on/off state. Empty when the install is unknown.</summary>
    public static IReadOnlyList<UiPack> UiPacks()
    {
        var installed = InstalledForUi;
        var disabled = CurrentDisabledNames();
        var rows = new List<UiPack>();
        if (installed == null)
            return rows;
        foreach (var info in s_packInfo)
        {
            bool has = false;
            foreach (uint id in s_packs.First(p => p.Name == info.Name).AppIds)
                has |= installed.IsInstalled(id);
            if (has)
                rows.Add(new UiPack(info.Name, info.EnglishName, info.LocalizeKey, !disabled.Contains(info.Name)));
        }
        return rows;
    }

    // The names the game calls the packs. LocalizeKey is the retail string of the content-pack registry (LuiCodContent.s_knownContentPackNames) where it
    // names the pack correctly; "" where the retail string is a placeholder (MENU_DLC2_MAPS reads "First Strike Pack", MENU_DLC3_MAPS "Escalation Pack",
    // MENU_DLC4_MAPS "DLC4 Pack": names of other games' packs and a stub), so the product name is used.
    static readonly (string Name, string EnglishName, string LocalizeKey)[] s_packInfo =
    [
        ("dlc0", "Nuketown 2025", "MENU_DLC0_MAPS"),
        ("dlczm0", "Nuketown Zombies", "MENU_DLCZM0_MAPS"),
        ("dlc0dd", "Digital Deluxe", ""),
        ("seasonpass", "Season Pass", "MENU_SEASON_PASS"),
        ("dlc1", "Revolution", "MENU_DLC1_MAPS"),
        ("dlc2", "Uprising", ""),
        ("dlc3", "Vengeance", ""),
        ("dlc4", "Apocalypse", ""),
    ];
}

/// <summary>NOT RETAIL: where the player's DLC choice is kept.</summary>
public interface IT6DlcUserStore
{
    /// <summary>The saved list, or null when none was saved.</summary>
    string? Read();
    bool Write(string list);
}

/// <summary>The engine's per-user settings store (<c>Config/UserSettings.json</c> under the user data folder); unavailable outside a launched game.</summary>
sealed class T6UserSettingsDlcStore : IT6DlcUserStore
{
    public string? Read() =>
        Ferrite.Managed.UserSettings.IsAvailable && Ferrite.Managed.UserSettings.Has(T6DlcSwitch.UserSettingKey)
            ? Ferrite.Managed.UserSettings.GetString(T6DlcSwitch.UserSettingKey, "")
            : null;

    public bool Write(string list) =>
        Ferrite.Managed.UserSettings.IsAvailable && Ferrite.Managed.UserSettings.SetString(T6DlcSwitch.UserSettingKey, list) && Ferrite.Managed.UserSettings.Save();
}
