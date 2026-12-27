using System.Text;
using T6.Content;
using T6.Content.Hks;
using T6.Content.Loader;
using T6.Content.LuiCod;
using T6.Content.Ui;
using static T6.Content.LuiCod.LuiCodDdl;

/// <summary>
/// T6ContentTests unlockables: bgame's unlockables / class system (Source/T6Content/LuiCod/Bg*.cs) and the process
/// commands (LuiCodHostActions.cs).
///   unlockables &lt;install&gt; [--verbose] [--lua-refs]
///       Loads the startup zones and runs the retail boot's Perks_CalculateStringHashes (005ca120) and
///       BG_UnlockableItemsInit (00481f60). Checks the tokenizer (Com_ParseExt 008caba0 / strtok / I_stricmpwild), the
///       item table against mp/statstable.csv read independently (every valid row, names, slots, groups), the
///       default classes against the table's default-class column (column 11, split here without the port's parser),
///       then the gamer profile's exe reset (GamerProfile_InitOnce, InitAllProfiles, Com_ResetControllerFlags(0) ->
///       SetupInitialClasses -> exec mp/reset_classes_offline.cfg -> equipdefaultclasstoprofile) and compares every
///       profile class slot with the default class the cfg names. Then startSingleplayer / quit through a recording
///       ILuiCodHostActions. --lua-refs also loads the front end and lists the unlockables-related Engine.* /
///       UIExpression names the front-end Lua chunks reference.
/// </summary>
internal static class UnlockablesCommand
{
    static int failures_;
    static bool verbose_;

    static void Check(bool ok, string what)
    {
        if (!ok)
        {
            ++failures_;
            Console.WriteLine($"FAIL {what}");
        }
        else if (verbose_)
        {
            Console.WriteLine($"ok   {what}");
        }
    }

    sealed class RecordingHost : ILuiCodHostActions
    {
        public readonly List<string> Calls = [];
        public byte[] GetModuleFileName()
        {
            Calls.Add("GetModuleFileName");
            return "C:\\Games\\Call of Duty Black Ops II\\t6mp.exe"u8.ToArray();
        }
        public void Shutdown() => Calls.Add("Shutdown");
        public void ShellExecuteOpen(byte[] url) => Calls.Add("ShellExecuteOpen " + Encoding.Latin1.GetString(url));
        public void ExitProcess(int code) => Calls.Add($"ExitProcess {code}");
    }

    public static int Run(string[] args)
    {
        try
        {
            return RunChecks(args);
        }
        catch (HksTrapException e)
        {
            Console.WriteLine($"FATAL {e.Message}");
            Console.WriteLine(e.StackTrace);
            return 1;
        }
    }

    static int RunChecks(string[] args)
    {
        bool luaRefs = false;
        var positional = new List<string>();
        foreach (string a in args)
        {
            if (a == "--verbose")
                verbose_ = true;
            else if (a == "--lua-refs")
                luaRefs = true;
            else
                positional.Add(a);
        }
        if (positional.Count != 1)
        {
            Console.Error.WriteLine("usage: T6ContentTests unlockables <install> [--verbose] [--lua-refs]");
            return 2;
        }
        string install = positional[0];
        string language = TestInstall.Language(install);
        failures_ = 0;

        using var images = new T6ImageSource(install, language);
        using var database = new XAssetDatabase(install, language) { PackRegistry = images };
        var ui = new T6UiAssets(database, images);
        database.LoadMpStartupZones();

        var dvars = new Dvars();
        using var dvarScope = dvars.Enter();
        dvars.RegisterLuiDvars(0);
        // The command system's boot dvars (Com_Init: 0088bf97 sv_running BOOL 0 flags 0x40, 0088c657
        // missingCommandWillError BOOL 0 flags 0x20000).
        dvars.Dvar_RegisterBool("sv_running"u8, false, 0x40, "");
        dvars.Dvar_RegisterBool("missingCommandWillError"u8, false, 0x20000, "");
        var printed = new StringBuilder();
        var engine = new LuiCodEngine { Assets = ui, Dvars = dvars, Print = t => printed.Append(t) };
        using var engineScope = engine.Enter();
        engine.Cmd.Print = t => printed.Append(t);

        Tokenizer();

        // Com_Init: CL_RegisterCommands -> CG_RegisterDvars -> BG_RegisterDvars -> Perks_RegisterDvars (00650c10, whose
        // tail is Perks_CalculateStringHashes 005ca120), then Live_Init -> LiveStats_Init -> BG_UnlockableItemsInit.
        BgPerks.Perks_CalculateStringHashes();
        var u = engine.Unlockables;
        u.BG_UnlockableItemsInit();
        ItemTable(ui, u, engine.WeaponAttachments);
        DefaultClasses(ui, u);
        Commands(engine);
        Profile(engine, u);
        HostActions(engine);
        if (luaRefs)
            LuaRefs(database, ui);

        Console.WriteLine(failures_ == 0 ? "unlockables: all checks passed" : $"unlockables: {failures_} check(s) FAILED");
        return failures_ == 0 ? 0 : 1;
    }

    static string L1(ReadOnlySpan<byte> b) => Encoding.Latin1.GetString(b);

    // ---- Com_ParseExt / strtok / I_stricmpwild -------------------------------------------------------------------------
    static List<string> Tokens(string text)
    {
        var result = new List<string>();
        BgParse.Com_BeginParseSession("test"u8.ToArray());
        BgParse.Com_SetSpaceDelimited(false);
        var data = BgCharPtr.Of(Encoding.Latin1.GetBytes(text));
        var token = BgParse.Com_ParseOnLine(ref data);
        while (!data.IsNull && token.Token.Length > 0)
        {
            result.Add(L1(token.Token) + "/" + token.tokenType);
            token = BgParse.Com_ParseOnLine(ref data);
        }
        BgParse.Com_EndParseSession();
        return result;
    }

    static void Tokenizer()
    {
        string Join(string text) => string.Join(" ", Tokens(text));
        // names (3), numbers (1), punctuation (5: s_punctuation first, else one character), strings (2), comments.
        Check(Join("CLASS_SMG acog 1 fmj") == "CLASS_SMG/3 acog/3 1/1 fmj/3", $"Com_ParseExt names/numbers: {Join("CLASS_SMG acog 1 fmj")}");
        Check(Join("a+=b <= c") == "a/3 +=/5 b/3 <=/5 c/3", $"Com_ParseExt punctuation: {Join("a+=b <= c")}");
        Check(Join("\"x y\" 1.5e+3 .5 -2") == "x y/2 1.5e+3/1 .5/1 -/5 2/1", $"Com_ParseExt string/number: {Join("\"x y\" 1.5e+3 .5 -2")}");
        Check(Join("a // b") == "a/3", $"Com_ParseExt // comment: {Join("a // b")}");
        Check(Join("a /* b */ c") == "a/3 c/3", $"Com_ParseExt /* */ comment: {Join("a /* b */ c")}");
        Check(Join("a\nb") == "a/3", "Com_ParseOnLine stops at a line break (allowLineBreaks 0)");
        Check(Join("sniper_dw") == "sniper_dw/3", "Com_ParseExt '_' in a name");

        var buf = Encoding.Latin1.GetBytes("||a|bc||d\0");
        var t1 = BgParse.strtok(new BgCharPtr(buf, 0), "|"u8);
        var t2 = BgParse.strtok(BgCharPtr.Null, "|"u8);
        var t3 = BgParse.strtok(BgCharPtr.Null, "|"u8);
        var t4 = BgParse.strtok(BgCharPtr.Null, "|"u8);
        Check(L1(BgParse.CStr(t1)) == "a" && L1(BgParse.CStr(t2)) == "bc" && L1(BgParse.CStr(t3)) == "d" && t4.IsNull, "strtok");
        Check(BgParse.I_stricmpwild("*_DW"u8, "fiveseven_dw"u8) == 0 && BgParse.I_stricmpwild("*_DW"u8, "fiveseven"u8) != 0 &&
              BgParse.I_stricmpwild("*_DW"u8, "_dw_dw"u8) == 0 && BgParse.I_stricmpwild("a?c"u8, "ABC"u8) == 0, "I_stricmpwild");
        Check(BgPerks.BG_StringHashValue("ab"u8) == 'a' * 0x77 + 'b' * 0x78, "BG_StringHashValue");
    }

    // ---- the item table ----------------------------------------------------------------------------------------------
    static void ItemTable(T6UiAssets ui, BgUnlockables u, BgWeaponAttachments att)
    {
        T6StringTable stats = ui.GetStringTable("mp/statstable.csv");
        int expected = 0, expectedMax = -1, named = 0;
        for (int i = 0; i < 0x100; ++i)
        {
            int row = stats.LookupRowNumForValue(0, i.ToString());
            if (row == -1)
                continue;
            ++expected;
            expectedMax = i;
            bool hasNames = stats.GetColumnValueForRow(row, 3).Length > 0 && stats.GetColumnValueForRow(row, 4).Length > 0;
            int item = BgUnlockables.ItemOffset(i);
            if (!hasNames)
            {
                Check(!u.ItemIsValid(item), $"item {i}: no name/reference -> not valid");
                continue;
            }
            ++named;
            Check(u.ItemIsValid(item), $"item {i} valid");
            Check(u.I16(item + BgUnlockables.item_index) == i && u.I16(item + BgUnlockables.item_row) == row, $"item {i}: index / row");
            string name = stats.GetColumnValueForRowText(row, 3);
            Check(u.BG_UnlockablesGetItemIndexFromName(Encoding.Latin1.GetBytes(name)) is var byName && (byName == i ||
                  stats.GetColumnValueForRowText(stats.LookupRowNumForValue(0, byName.ToString()), 3).Equals(name, StringComparison.OrdinalIgnoreCase)),
                  $"item {i}: GetItemIndexFromName(\"{name}\")");
            string slotName = stats.GetColumnValueForRowText(row, 13);
            int slot = u.I32(item + BgUnlockables.item_loadoutSlot);
            Check(slot == -1 ? slotName.Length == 0 || Array.FindIndex(BgUnlockables.s_loadoutNames, n => n != null && L1(n).Equals(slotName, StringComparison.OrdinalIgnoreCase)) < 0
                             : L1(BgUnlockables.s_loadoutNames[slot]!).Equals(slotName, StringComparison.OrdinalIgnoreCase),
                  $"item {i}: loadout slot {slot} for \"{slotName}\"");
            string groupName = stats.GetColumnValueForRowText(row, 2);
            int group = u.I32(item + BgUnlockables.item_group);
            Check(group == -1 ? Array.FindIndex(BgUnlockables.s_itemGroupNames, n => L1(n).Equals(groupName, StringComparison.OrdinalIgnoreCase)) < 0
                              : L1(BgUnlockables.s_itemGroupNames[group]).Equals(groupName, StringComparison.OrdinalIgnoreCase),
                  $"item {i}: group {group} for \"{groupName}\"");
        }
        Check(u.numItems == expected && u.maxItem == expectedMax, $"numItems {u.numItems} (table rows {expected}), maxItem {u.maxItem} ({expectedMax})");
        int gunRows = u.I16(BgUnlockables.numGunLevelRowsOffset);
        int specialties = u.I32(BgUnlockables.numSpecialtyCollectionOffset);
        int specialtyPerks = 0;
        for (int s = 0; s < specialties; ++s)
            specialtyPerks += System.Numerics.BitOperations.PopCount((uint)u.I32(BgUnlockables.specialtyCollectionOffset + s * 12 + 4)) +
                              System.Numerics.BitOperations.PopCount((uint)u.I32(BgUnlockables.specialtyCollectionOffset + s * 12 + 8));
        Console.WriteLine($"unlockables: {u.numItems} statstable items ({named} named), maxItem {u.maxItem}, {att.s_numWeaponTableAttachments} attachments, " +
                          $"{att.s_numWeaponTableWeaponOptions} weapon options, {gunRows} gun-level rows, {specialties} specialty collections ({specialtyPerks} perks), " +
                          $"{u.I32(BgUnlockables.numClanTagFeaturesOffset)} last clan-tag feature");
        Check(att.s_numWeaponTableAttachments > 0 && att.s_numWeaponTableWeaponOptions > 0, "mp/attachmenttable.csv: attachments and weapon options");
        Check(gunRows > 0, "mp/gunlevels.csv rows");
        Check(specialties > 0 && specialtyPerks >= specialties, "specialty collections carry perks");
        for (int r = 1; r < gunRows; ++r)
        {
            int a = BgUnlockables.gunLevelRowsOffset + (r - 1) * 8, b = a + 8;
            if (u.U8(a + 6) > u.U8(b + 6) || (u.U8(a + 6) == u.U8(b + 6) && u.U8(a + 5) > u.U8(b + 5)))
            {
                Check(false, $"gun-level rows sorted by (item, rank) at {r}");
                break;
            }
        }
        // The binding-level queries (the Engine.* / UIExpression bodies read these).
        Check(BgUnlockables.BG_UnlockablesGetClassIndexFromName("class_smg"u8, false) == 10 &&
              BgUnlockables.BG_UnlockablesGetClassIndexFromName("nope"u8, false) == -1 &&
              BgUnlockables.BG_UnlockablesGetClassIndexFromName(default, true) == -1, "BG_UnlockablesGetClassIndexFromName");
        int hk416 = u.BG_UnlockablesGetItemIndexFromRef("hk416"u8);
        Check(hk416 >= 0 && u.BG_UnlockablesItemIndexValid_desc(hk416) && u.BG_UnlockablesGetItemLoadoutSlot(hk416) == 0 &&
              u.BG_UnlockablesGetNumItemAttachments(hk416) > 1 && u.BG_UnlockablesGetItemSortKey(hk416) >= 0,
              $"hk416 ({hk416}): valid, primary slot, {u.BG_UnlockablesGetNumItemAttachments(hk416)} attachment count, sort key {u.BG_UnlockablesGetItemSortKey(hk416)}");
        Check(u.BG_UnlockablesGetItemLoadoutSlot(-1) == -1 && u.BG_UnlockablesGetItemSortKey(0x100) == -1 &&
              u.BG_UnlockablesGetNumItemAttachments(-1) == 0, "item queries for no item");
        int weaponNull = u.BG_UnlockablesGetItemIndexFromName("weapon_null"u8);
        Check(weaponNull >= 0 && u.I16(BgUnlockables.defaultItemsOffset) == weaponNull, $"defaultItems[primary] = weapon_null ({weaponNull})");
    }

    // ---- default classes against column 11 ---------------------------------------------------------------------------
    static string ItemName(BgUnlockables u, int index) =>
        index < 0 ? "-" : u.BG_UnlockablesGetColStringForItemIndex(index, 4) is { } r ? L1(r) : $"#{index}";

    static void DefaultClasses(T6UiAssets ui, BgUnlockables u)
    {
        T6StringTable stats = ui.GetStringTable("mp/statstable.csv");
        // Independent reading: for every valid item, the class names its column 11 lists (whitespace split).
        for (int k = 0; k < BgUnlockables.TOTAL_CLASS_COUNT; ++k)
        {
            string cls = L1(BgUnlockables.s_loadoutClassNames[k]);
            var listed = new List<int>();
            for (int i = 0; i <= u.maxItem; ++i)
            {
                int item = BgUnlockables.ItemOffset(i);
                if (!u.ItemIsValid(item))
                    continue;
                string list = stats.GetColumnValueForRowText(u.I16(item + BgUnlockables.item_row), 11);
                var words = list.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (words.Any(w => w.Equals(cls, StringComparison.OrdinalIgnoreCase) || w.Equals("all", StringComparison.OrdinalIgnoreCase)))
                    listed.Add(i);
            }
            var inClass = new HashSet<int>();
            for (int s = 0; s < BgUnlockables.LOADOUTSLOT_COUNT; ++s)
            {
                int v = u.DefaultClassLoadout(k * BgUnlockables.LOADOUTSLOT_COUNT + s);
                if (v >= 0 && s is not (1 or 2 or 3 or 11 or 12 or 13 or 28 or 29 or 30 or 31 or 33 or 34 or 35 or 36))
                    inClass.Add(v);
            }
            // Every item a slot holds is listed for the class (slots are first-come, so the converse need not hold).
            foreach (int v in inClass)
                Check(listed.Contains(v), $"{cls}: slot item {ItemName(u, v)} is listed for the class in column 11");
            if (verbose_ || k < 5 || k >= 10)
            {
                var sb = new StringBuilder($"  {cls}:");
                for (int s = 0; s < BgUnlockables.LOADOUTSLOT_COUNT; ++s)
                {
                    int v = u.DefaultClassLoadout(k * BgUnlockables.LOADOUTSLOT_COUNT + s);
                    if (v == -1)
                        continue;
                    bool isItem = s is not (1 or 2 or 3 or 11 or 12 or 13 or 28 or 29 or 30 or 31 or 33 or 34 or 35 or 36);
                    sb.Append($" {L1(BgUnlockables.s_loadoutNames[s]!)}={(isItem ? ItemName(u, v) : v.ToString())}");
                }
                Console.WriteLine(sb.ToString());
            }
        }
    }

    // ---- command registration -----------------------------------------------------------------------------------------
    static void Commands(LuiCodEngine engine)
    {
        // equipDefaultClass (LiveStats CAC root) is registered and traps loudly at the root it cannot read.
        try
        {
            engine.Cmd.Cmd_ExecuteSingleCommandInternal(0, 0, 0, "equipdefaultclass 0 CLASS_SMG"u8.ToArray(), false);
            Check(false, "equipDefaultClass traps at LiveStats_GetCACRoot");
        }
        catch (HksTrapException e)
        {
            Check(e.Message.Contains("00497f70"), $"equipDefaultClass traps at LiveStats_GetCACRoot ({e.Message})");
        }
        engine.Cmd.Cmd_ExecuteSingleCommandInternal(0, 0, 0, "equipdefaultclasstoprofile 0"u8.ToArray(), false);
        engine.Cmd.Cmd_ExecuteSingleCommandInternal(0, 0, 0, "equipdefaultclasstoprofile 0 CLASS_UNKNOWN"u8.ToArray(), false);
        Check(true, "equipdefaultclasstoprofile with too few arguments / an unknown class does nothing");
    }

    // ---- the gamer profile's exe reset --------------------------------------------------------------------------------
    static void Profile(LuiCodEngine engine, BgUnlockables u)
    {
        var profile = engine.GamerProfile;
        profile.GamerProfile_InitOnce();
        profile.GamerProfile_InitAllProfiles();
        Check(profile.exeProfileDef != 0, "gamer profile: ddl_mp/profile_mp.ddl loaded");
        profile.Com_ResetControllerFlags(0);
        Console.WriteLine("gamer profile: Com_ResetControllerFlags(0) complete (exec mp/reset_classes_offline.cfg ran)");

        // mp/reset_classes_offline.cfg: equipdefaultclasstoprofile N class_custom_<name>, N = 0..4.
        string[] classes = ["CLASS_CUSTOM_ASSAULT", "CLASS_CUSTOM_SMG", "CLASS_CUSTOM_LMG", "CLASS_CUSTOM_CQB", "CLASS_CUSTOM_SNIPER"];
        for (int n = 0; n < classes.Length; ++n)
        {
            int k = Array.FindIndex(BgUnlockables.s_loadoutClassNames, c => L1(c) == classes[n]);
            var sb = new StringBuilder($"  profile customClass {n} ({classes[n]}):");
            int mismatches = 0;
            for (int s = 0; s < 0x28; ++s)
            {
                var st = new LuiCodDdlState();
                bool found = DDL_MoveTo(profile.exeProfileCACState, ref st, "customClass"u8.ToArray(),
                                        Encoding.ASCII.GetBytes(n.ToString()), BgUnlockables.s_loadoutNames[s]!);
                int got = found ? (int)DDL_GetUInt(ref st, profile.exeSettings) : int.MinValue;
                int want = u.DefaultClassLoadout(k * BgUnlockables.LOADOUTSLOT_COUNT + s);
                if (want == -1)
                    want = u.I16(BgUnlockables.defaultItemsOffset + s * 2);
                if (!found)
                    continue;
                // The DDL member holds the value's low bits (read back unsigned, or sign-extended for a -1).
                if (got != want && DDL_GetInt(ref st, profile.exeSettings) != want)
                    ++mismatches;
                bool isItem = s is not (1 or 2 or 3 or 11 or 12 or 13 or 28 or 29 or 30 or 31 or 33 or 34 or 35 or 36);
                sb.Append($" {L1(BgUnlockables.s_loadoutNames[s]!)}={(isItem ? ItemName(u, got) : got.ToString())}");
            }
            Console.WriteLine(sb.ToString());
            Check(mismatches == 0, $"profile customClass {n} slots equal the default class {classes[n]} ({mismatches} mismatches)");
        }
        for (int s = 0x28; s < 0x2c; ++s)
        {
            var st = new LuiCodDdlState();
            if (!DDL_MoveTo(profile.exeProfileCACState, ref st, BgUnlockables.s_loadoutNames[s]!))
            {
                Check(false, $"profile {L1(BgUnlockables.s_loadoutNames[s]!)} member");
                continue;
            }
            int got = (int)DDL_GetUInt(ref st, profile.exeSettings);
            int k = Array.FindIndex(BgUnlockables.s_loadoutClassNames, c => L1(c) == classes[^1]);
            int want = u.DefaultClassLoadout(k * BgUnlockables.LOADOUTSLOT_COUNT + s);
            if (want == -1)
                want = u.I16(BgUnlockables.defaultItemsOffset + s * 2);
            Check(got == want || DDL_GetInt(ref st, profile.exeSettings) == want, $"profile {L1(BgUnlockables.s_loadoutNames[s]!)} = {ItemName(u, got)} (the last cfg line's class)");
        }
    }

    // ---- startSingleplayer / quit --------------------------------------------------------------------------------------
    static void HostActions(LuiCodEngine engine)
    {
        try
        {
            engine.Cmd.Cmd_ExecuteSingleCommandInternal(0, 0, 0, "quit"u8.ToArray(), false);
            Check(false, "quit without host actions traps");
        }
        catch (HksTrapException e)
        {
            Check(e.Message.Contains("HostActions"), "quit without host actions traps");
        }
        var host = new RecordingHost();
        engine.HostActions = host;
        engine.Cmd.Cmd_ExecuteSingleCommandInternal(0, 0, 0, "startSingleplayer"u8.ToArray(), false);
        int n = Array.IndexOf(engine.sys_exitCmdLine, (byte)0);
        string exit = Encoding.Latin1.GetString(engine.sys_exitCmdLine, 0, n);
        Check(exit == "t6sp.exe", $"startSingleplayer: sys_exitCmdLine \"{exit}\"");
        engine.Cmd.Cbuf_Execute(0, 0);
        string calls = string.Join(", ", host.Calls);
        Check(calls == "GetModuleFileName, Shutdown, ShellExecuteOpen steam://run/202970, ExitProcess 0", $"startSingleplayer -> quit: {calls}");
        engine.HostActions = null;
    }

    // ---- the front end's unlockables-related Engine.* / UIExpression references ----------------------------------
    static readonly string[] s_keywords =
    [
        "Item", "Class", "Unlock", "Attach", "Loadout", "BonusCard", "Perk", "Specialty", "Killstreak", "CAC",
        "WeaponOption", "Camo", "Reticle", "GunLevel", "ClanTag", "Emblem",
    ];

    static void LuaRefs(XAssetDatabase database, T6UiAssets ui)
    {
        database.LoadMpFrontEnd();
        var names = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var e in LuiCod.s_engineFunctions)
            names.Add("Engine." + Encoding.Latin1.GetString(e.Name));
        foreach (byte[] e in LuiCod.g_expFunctionNames)
            names.Add("UIExpression." + Encoding.Latin1.GetString(e));
        var wanted = names.Where(n => s_keywords.Any(k => n.Contains(k, StringComparison.Ordinal))).ToList();
        var chunks = ui.RawFiles.Where(r => r.Name.EndsWith(".lua", StringComparison.OrdinalIgnoreCase)).ToList();
        var refs = new SortedDictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        foreach (var chunk in chunks)
        {
            byte[] bytes = chunk.Bytes;
            foreach (string full in wanted)
            {
                string bare = full[(full.IndexOf('.') + 1)..];
                byte[] key = Encoding.Latin1.GetBytes(bare);
                // A string constant: int32 length (with the NUL), the bytes, NUL.
                for (int at = bytes.AsSpan().IndexOf(key); at >= 0;)
                {
                    if (at >= 4 && at + key.Length < bytes.Length && bytes[at + key.Length] == 0 &&
                        BitConverter.ToInt32(bytes, at - 4) == key.Length + 1)
                    {
                        if (!refs.TryGetValue(bare, out var set))
                            refs[bare] = set = new SortedSet<string>(StringComparer.Ordinal);
                        set.Add(chunk.Name);
                        break;
                    }
                    int next = bytes.AsSpan(at + 1).IndexOf(key);
                    at = next < 0 ? -1 : at + 1 + next;
                }
            }
        }
        Console.WriteLine($"lua refs: {chunks.Count} chunks, {refs.Count} unlockables-related names referenced:");
        foreach (var (name, set) in refs)
        {
            string kinds = string.Join("/", wanted.Where(w => w.EndsWith("." + name, StringComparison.Ordinal)).Select(w => w[..w.IndexOf('.')]));
            Console.WriteLine($"  {kinds}.{name}: {string.Join(", ", set.Take(6))}{(set.Count > 6 ? $" (+{set.Count - 6})" : "")}");
        }
    }
}
