using System.Globalization;
using T6.Content.Hks;
using static T6.Content.LuiCod.LuiCodDdl;

namespace T6.Content.LuiCod;

// ============================================================================
// The emblem set (s_emblemSet) and the emblem swatch colours, built the way the installed build's emblem init does [t6mp-runtime via the recomp
// team]: t6mp 008b2020 (called from Com_Init 006c79b0, not on a dedicated server) -> 008b0ce0 builds the set into a static 59704-byte buffer from
// mp/emblemCategoriesOrLayers.csv (008b0430) and mp/emblemsOrBackings.csv (008b0ba0; rows 008b09e0 icon, 008b07d0 background); 008affd0 reads
// mp/emblemSwatchColors.csv; then the dvars below and "exec mp/default_emblems.cfg". The recomp's reconstruction (Game/Client/src/PC/cl_party_pc/
// cl_emblems_init.cpp [recomp-unproven]) was read for the row formats; this is a managed port of it:
//   categories CSV, column 0 = layer | category | icontype | bgcategory. layer: cost, unlockLevel, unlockPLevel (columns 1..3, at most 32);
//   the others: name, description (columns 1..2, at most 16 each). Pre-seeded: category "locked" (EM_CATEGORY_LOCKED) and "purchased"
//   (EM_CATEGORY_PURCHASED), bgCategory "locked" (EM_BG_CATEGORY_LOCKED), iconType "locked" (EM_TYPE_CATEGORY_LOCKED).
//   emblemsOrBackings CSV, column 0 = icon | background. icon: id(1, < 1024) sortKey(2) image(3) description(4) cost(5) unlockLevel(6) unlockPLevel(7)
//   unclassifyAt(8) category(9, mask 1 << index) iconType(10, mask) outlineSize(11 float). background: id(1, < 580) sortKey(2) material(3)
//   description(4) cost(5) unlockLevel(6) unlockPLevel(7) unclassifyAt(8) bgCategory(9, mask) MTX name(10 -> mtxIndex, -1 when empty).
//   iconCount / backgroundCount = highest id + 1; backgroundLookup = the background ids in sortKey order, compacted. An unknown category name
//   logs and uses index 0. A row whose image / material is the default asset is rejected (logged), as is a duplicate id.
// NOT RETAIL here: the images and materials are kept as names (the editor's renderer resolves them), the MTX index is -1 (the MTX table is not
// ported), the emblemPurchase* / emblem*FlushResults commands and the MTX side tables (008b00a0, 008b0d20) are not ported.
// The set is built on first use (the zones with the CSVs load after Com_Init in the port); the dvars register at boot (BG_UnlockableItemsInit).
// ============================================================================

internal sealed class LuiCodEmblemSet
{
    public const int MaxLayers = 32, MaxCategories = 16, MaxIcons = 1024, MaxBackgrounds = 580;

    public readonly record struct Layer(int Cost, int UnlockLevel, int UnlockPLevel);
    public readonly record struct Named(string Name, string Description);

    public sealed class Icon
    {
        public bool Valid;
        public int SortKey, Cost, UnlockLevel, UnlockPLevel, UnclassifyAt;
        public string Image = "", Description = "";
        public ushort Category, IconType;
        public float OutlineSize;
    }

    public sealed class Background
    {
        public bool Valid;
        public int SortKey, Cost, UnlockLevel, UnlockPLevel, UnclassifyAt, MtxIndex = -1;
        public string Material = "", Description = "";
        public ushort BgCategory;
    }

    public readonly List<Layer> Layers = [];
    public readonly List<Named> Categories = [], IconTypes = [], BgCategories = [];
    public readonly Icon[] Icons = new Icon[MaxIcons];
    public readonly Background[] Backgrounds = new Background[MaxBackgrounds];
    public int IconCount, BackgroundCount;
    public readonly List<int> BackgroundLookup = [];
    /// <summary>The emblem challenge links (installed 008b00a0): per icon / background the challenge index (-1 none) and, when above 0, the item index.</summary>
    public readonly int[] IconChallenge = Enumerable.Repeat(-1, MaxIcons).ToArray(), IconItem = new int[MaxIcons];
    public readonly int[] BackgroundChallenge = Enumerable.Repeat(-1, MaxBackgrounds).ToArray(), BackgroundItem = new int[MaxBackgrounds];
    /// <summary>mp/emblemSwatchColors.csv: 9 rows of 13 packed colours, byte-reversed as the installed build stores them.</summary>
    public readonly uint[,] SwatchColors = new uint[9, 13];

    public LuiCodEmblemSet()
    {
        for (int i = 0; i < Icons.Length; ++i)
            Icons[i] = new Icon();
        for (int i = 0; i < Backgrounds.Length; ++i)
            Backgrounds[i] = new Background();
    }

    static string Cell(T6.Content.Ui.T6StringTable table, int row, int column) =>
        System.Text.Encoding.Latin1.GetString(table.GetColumnValueForRow(row, column));

    static int CellInt(T6.Content.Ui.T6StringTable table, int row, int column) => LuiCodSeam.atoi(LuiCStr.Copy(table.GetColumnValueForRow(row, column)));

    static void Log(string text) => LuiCodSeam.Print("T6 emblems: " + text + "\n");

    static bool IsDefault(Loader.XAssetType type, string name)
    {
        var db = LuiCodEngine.Current.Assets?.Database;
        return db == null || db.IsDefault(type, name);
    }

    static void AddNamed(List<Named> list, int capacity, string name, string description, string what)
    {
        if (list.Count >= capacity)
            Log($"too many {what} ({capacity})");
        else
            list.Add(new Named(name, description));
    }

    static int FindNamed(List<Named> list, string name, string what)
    {
        for (int i = 0; i < list.Count; ++i)
            if (string.Equals(list[i].Name, name, StringComparison.OrdinalIgnoreCase))
                return i;
        Log($"unknown {what} {name}");
        return 0;
    }

    /// <summary>Builds the set from the zones' CSVs; null (logged) when a table is missing.</summary>
    public static LuiCodEmblemSet? Build()
    {
        var set = new LuiCodEmblemSet();
        var layers = LuiCodSeam.LUI_CoD_T0Seam_StringTableGetAsset(LuiCStr.Copy("mp/emblemCategoriesOrLayers.csv"u8));
        var icons = LuiCodSeam.LUI_CoD_T0Seam_StringTableGetAsset(LuiCStr.Copy("mp/emblemsOrBackings.csv"u8));
        if (layers.ColumnCount == 0 || layers.RowCount == 0 || icons.ColumnCount == 0 || icons.RowCount == 0)
        {
            Log("mp/emblemCategoriesOrLayers.csv or mp/emblemsOrBackings.csv is not loaded");
            return null;
        }
        AddNamed(set.Categories, MaxCategories, "locked", "EM_CATEGORY_LOCKED", "emblem categories");
        AddNamed(set.Categories, MaxCategories, "purchased", "EM_CATEGORY_PURCHASED", "emblem categories");
        AddNamed(set.BgCategories, MaxCategories, "locked", "EM_BG_CATEGORY_LOCKED", "background categories");
        AddNamed(set.IconTypes, MaxCategories, "locked", "EM_TYPE_CATEGORY_LOCKED", "icon types");
        for (int row = 0; row < layers.RowCount; ++row)
        {
            string kind = Cell(layers, row, 0);
            if (kind.Equals("layer", StringComparison.OrdinalIgnoreCase))
            {
                if (set.Layers.Count >= MaxLayers)
                    Log($"too many emblem layers ({MaxLayers})");
                else
                    set.Layers.Add(new Layer(CellInt(layers, row, 1), CellInt(layers, row, 2), CellInt(layers, row, 3)));
            }
            else if (kind.Equals("category", StringComparison.OrdinalIgnoreCase))
                AddNamed(set.Categories, MaxCategories, Cell(layers, row, 1), Cell(layers, row, 2), "emblem categories");
            else if (kind.Equals("icontype", StringComparison.OrdinalIgnoreCase))
                AddNamed(set.IconTypes, MaxCategories, Cell(layers, row, 1), Cell(layers, row, 2), "icon types");
            else if (kind.Equals("bgcategory", StringComparison.OrdinalIgnoreCase))
                AddNamed(set.BgCategories, MaxCategories, Cell(layers, row, 1), Cell(layers, row, 2), "background categories");
        }
        var lookup = new int[MaxBackgrounds];
        Array.Fill(lookup, -1);
        int highestIcon = -1, highestBackground = -1;
        for (int row = 0; row < icons.RowCount; ++row)
        {
            string kind = Cell(icons, row, 0);
            if (kind.Equals("background", StringComparison.OrdinalIgnoreCase))
                highestBackground = Math.Max(highestBackground, set.ParseBackground(icons, row, lookup));
            else if (kind.Equals("icon", StringComparison.OrdinalIgnoreCase))
                highestIcon = Math.Max(highestIcon, set.ParseIcon(icons, row));
        }
        set.IconCount = highestIcon + 1;
        set.BackgroundCount = highestBackground + 1;
        for (int sortKey = 0; sortKey < set.BackgroundCount && sortKey < lookup.Length; ++sortKey)
            if (lookup[sortKey] != -1)
                set.BackgroundLookup.Add(lookup[sortKey]);
        set.LoadSwatchColors();
        Log($"{set.IconCount} icons, {set.BackgroundCount} backgrounds, {set.Layers.Count} layers, {set.Categories.Count} categories");
        return set;
    }

    int ParseIcon(T6.Content.Ui.T6StringTable table, int row)
    {
        int id = CellInt(table, row, 1);
        if (id < 0 || id >= MaxIcons)
        {
            Log($"emblem icon id {id} out of range (0,{MaxIcons}), ignoring");
            return -1;
        }
        string image = Cell(table, row, 3);
        if (IsDefault(Loader.XAssetType.Image, image))
        {
            Log($"Missing emblem image: {image}");
            return -1;
        }
        var icon = Icons[id];
        if (icon.Valid)
        {
            Log($"emblem icon id {id} is a duplicate, ignoring");
            return -1;
        }
        icon.Valid = true;
        icon.SortKey = CellInt(table, row, 2);
        icon.Image = image;
        icon.Description = Cell(table, row, 4);
        icon.Cost = CellInt(table, row, 5);
        icon.UnlockLevel = CellInt(table, row, 6);
        icon.UnlockPLevel = CellInt(table, row, 7);
        icon.UnclassifyAt = CellInt(table, row, 8);
        string category = Cell(table, row, 9), iconType = Cell(table, row, 10);
        icon.Category = category.Length == 0 ? (ushort)0 : (ushort)(1u << FindNamed(Categories, category, "emblem category"));
        icon.IconType = iconType.Length == 0 ? (ushort)0 : (ushort)(1u << FindNamed(IconTypes, iconType, "emblem icon Type"));
        icon.OutlineSize = float.TryParse(Cell(table, row, 11), NumberStyles.Float, CultureInfo.InvariantCulture, out float outline) ? outline : 0f;
        return id;
    }

    int ParseBackground(T6.Content.Ui.T6StringTable table, int row, int[] lookup)
    {
        int id = CellInt(table, row, 1);
        if (id < 0 || id >= MaxBackgrounds)
        {
            Log($"emblem background id {id} out of range (0,{MaxBackgrounds}), ignoring");
            return -1;
        }
        var background = Backgrounds[id];
        if (background.Valid)
        {
            Log($"emblem background id {id} is a duplicate, ignoring");
            return -1;
        }
        int sortKey = CellInt(table, row, 2);
        if (sortKey < 0 || sortKey >= MaxBackgrounds)
        {
            Log($"emblem background sortKey {sortKey} out of range (0,{MaxBackgrounds}), ignoring");
            return -1;
        }
        if (lookup[sortKey] != -1)
        {
            Log($"emblem background sortKey {sortKey} is a duplicate, ignoring");
            return -1;
        }
        string material = Cell(table, row, 3);
        if (IsDefault(Loader.XAssetType.Material, material))
        {
            Log($"missing emblem background material: {material}");
            return -1;
        }
        lookup[sortKey] = id;
        background.Valid = true;
        background.SortKey = sortKey;
        background.Material = material;
        background.Description = Cell(table, row, 4);
        background.Cost = CellInt(table, row, 5);
        background.UnlockLevel = CellInt(table, row, 6);
        background.UnlockPLevel = CellInt(table, row, 7);
        background.UnclassifyAt = CellInt(table, row, 8);
        string category = Cell(table, row, 9);
        background.BgCategory = category.Length == 0 ? (ushort)0 : (ushort)(1u << FindNamed(BgCategories, category, "emblem background category"));
        background.MtxIndex = -1;   // Content_GetMTXID (the MTX table) is not ported
        return id;
    }

    // mp/emblemSwatchColors.csv (008affd0): one row per swatch, one hex RRGGBBAA cell per shade, stored byte-reversed.
    void LoadSwatchColors()
    {
        var table = LuiCodSeam.LUI_CoD_T0Seam_StringTableGetAsset(LuiCStr.Copy("mp/emblemSwatchColors.csv"u8));
        int rows = Math.Min(table.RowCount, 9), columns = Math.Min(table.ColumnCount, 13);
        for (int row = 0; row < rows; ++row)
        {
            for (int column = 0; column < columns; ++column)
            {
                uint value = uint.TryParse(Cell(table, row, column), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint parsed) ? parsed : 0;
                SwatchColors[row, column] = (value >> 24) | ((value >> 8) & 0xff00u) | ((value << 8) & 0xff0000u) | (value << 24);
            }
        }
    }
}

internal sealed partial class LuiCodEngine
{
    LuiCodEmblemSet? emblemSet_;
    bool emblemSetTried_;

    /// <summary>s_emblemSet, built on first use (null, logged, when the zones' tables are missing).</summary>
    public LuiCodEmblemSet? EmblemSet
    {
        get
        {
            if (emblemSet_ == null && !emblemSetTried_)
            {
                emblemSetTried_ = true;
                emblemSet_ = LuiCodEmblemSet.Build();
                if (emblemSet_ != null)
                {
                    try { Cmd.Cmd_ExecuteSingleCommandInternal(LuiCodSeam.Com_ControllerIndex_GetLocalClientNum(0), 0, 0, "exec mp/default_emblems.cfg"u8.ToArray(), false); }
                    catch (HksTrapException trap) { LuiCodSeam.Print("T6 emblems: mp/default_emblems.cfg stopped at a native trap: " + trap.Message + "\n"); }
                    LuiCodChallenges.BuildEmblemLinks(emblemSet_);   // 008b00a0: after default_emblems.cfg
                }
            }
            return emblemSet_;
        }
    }
}

internal static class LuiCodEmblems
{
    /// <summary>The dvars of the installed emblem init (008b2020): allEmblemsUnlocked / allEmblemsPurchased (bool 0, 0x80), checkEmblemForRank /
    /// tu6_hideDLCImages (bool 1, 0x20000).</summary>
    public static void RegisterDvars(Dvars dvars)
    {
        dvars.Dvar_RegisterBool("allEmblemsUnlocked"u8, false, 0x80, "Unlock all emblem icons and layers");
        dvars.Dvar_RegisterBool("allEmblemsPurchased"u8, false, 0x80, "Allows all emblem icons and layers to be purchased");
        dvars.Dvar_RegisterBool("checkEmblemForRank"u8, true, 0x20000, "Check emblems against the player rank");
        dvars.Dvar_RegisterBool("tu6_hideDLCImages"u8, true, 0x20000, "Hide Images of DLC weapons");
    }

    /// <summary>The emblem purchase / flush commands of the installed emblem init (008b2020; handlers 0093cf10 / 0093d110 / 0093d120 / 0093d170 /
    /// 006f6ef0 / 004d5030). The recomp has no bodies for them (cl_emblems_init.cpp: "not restored"); the semantics below are the coordinator's
    /// description, evidence C: a purchase spends the item's cost from the stats' codpoints and sets its purchased flag
    /// (emblemStats.icons|backgrounds.&lt;id&gt;.purchased, emblemStats.layersPurchased: the paths of the recomp's BG_Emblems*Purchased readers); the
    /// flush commands invalidate the emblem result cache (BG_EmblemsGetResults' s_flushCount), which the port does not keep: no-ops.</summary>
    public static void RegisterCommands(LuiCodCmd cmd)
    {
        cmd.Cmd_AddCommand("emblemPurchaseLayer", 0x0093d110, _ => LuiCodParty.BG_EmblemsPurchaseLayer_NotRetail(0));
        cmd.Cmd_AddCommand("emblemPurchaseIcon", 0x0093cf10, c => LuiCodParty.BG_EmblemsPurchase_NotRetail(0, false, ArgInt(c, 1)));
        cmd.Cmd_AddCommand("emblemPurchaseBackgroundByID", 0x0093d120, c => LuiCodParty.BG_EmblemsPurchase_NotRetail(0, true, ArgInt(c, 1)));
        cmd.Cmd_AddCommand("emblemPurchaseBackgroundByIndex", 0x0093d170, c =>
        {
            var set = LuiCodEngine.Current.EmblemSet;
            int index = ArgInt(c, 1);
            if (set != null && (uint)index < (uint)set.BackgroundLookup.Count)
                LuiCodParty.BG_EmblemsPurchase_NotRetail(0, true, set.BackgroundLookup[index]);
        });
        LuiCodEngine.Current.EmblemEditor.Register(cmd);   // emblemSelect / Icon / Move / Scale / Rotate / Outline / Flip / Palette / Clear / Reset / SetAsDefault (EmblemEditor.cs)
        cmd.Cmd_AddCommand("emblemFlushResults", 0x006f6ef0, _ => { });
        cmd.Cmd_AddCommand("emblemBackgroundFlushResults", 0x004d5030, _ => { });
    }

    static int ArgInt(LuiCodCmd c, int i) => c.Cmd_Argc() > i ? LuiCodSeam.atoi(LuiCStr.Copy(c.Cmd_Argv(i))) : -1;
}

internal static partial class LuiCodParty
{
    // BG_EmblemsIsIconLocked (recomp 00834400 [recomp-unproven]): the emblem challenge lock (BG_UnlockablesEmblemLockedByChallenge, LuiCodChallenges.EmblemLockedByChallenge: the challenge table
    // and the emblem links of Challenges.cs); then the prestige gate (unlockPLevel != 0: PLEVEL < it), else any prestige unlocks, else rank < unlockLevel.
    // allEmblemsUnlocked (dvar) unlocks everything.
    internal static bool BG_EmblemsIsIconLocked_NotRetail(int controller, int id)
    {
        var set = E.EmblemSet;
        if (set == null || id < 0 || id >= set.IconCount)
            return true;
        if (Dvars.Dvar_GetBool(Dvars.Current.Dvar_FindVar("allEmblemsUnlocked"u8)))
            return false;
        if (LuiCodChallenges.EmblemLockedByChallenge(controller, false, id))   // BG_UnlockablesEmblemLockedByChallenge (0085ad70)
            return true;
        var icon = set.Icons[id];
        int plevel = LiveStorage_DoWeHaveAllStats_desc(controller) ? LiveStats_GetPrestige_desc(controller) : 0;
        if (icon.UnlockPLevel != 0)
            return plevel < icon.UnlockPLevel;
        if (plevel > 0)
            return false;
        return LiveStats_GetRank_desc(controller) < icon.UnlockLevel;
    }

    // BG_EmblemsIsIconHidden (recomp 00834370): not Elite-only (no Elite) and not DLC-locked (no challenge lookup) -> hidden when locked and unclassifyAt > 0.
    internal static bool BG_EmblemsIsIconHidden_NotRetail(int controller, int id)
    {
        var set = E.EmblemSet;
        if (set == null || id < 0 || id >= set.IconCount)
            return false;
        // installed 008b1000 (recomp 00834370): (an Elite emblem and Elite disabled: the port has no Elite emblems) or the challenge's DLC is locked
        // (BG_EmblemsCheckDLCLocked) or (locked and unclassifyAt > 0).
        return LuiCodChallenges.EmblemDlcLocked(set.IconChallenge[id], set.IconItem[id])
            || (BG_EmblemsIsIconLocked_NotRetail(controller, id) && set.Icons[id].UnclassifyAt > 0);
    }

    // BG_EmblemsIsBackgroundLocked (recomp 00834890): the same rule on the backgrounds (the "classified" test needs the challenge table: never).
    internal static bool BG_EmblemsIsBackgroundLocked_NotRetail(int controller, int id)
    {
        var set = E.EmblemSet;
        if (set == null || id < 0 || id >= set.BackgroundCount)
            return true;
        if (Dvars.Dvar_GetBool(Dvars.Current.Dvar_FindVar("allEmblemsUnlocked"u8)))
            return false;
        if (LuiCodChallenges.EmblemLockedByChallenge(controller, true, id))   // BG_UnlockablesEmblemBackingLockedByChallenge (0085aed0)
            return true;
        var background = set.Backgrounds[id];
        int plevel = LiveStorage_DoWeHaveAllStats_desc(controller) ? LiveStats_GetPrestige_desc(controller) : 0;
        if (background.UnlockPLevel != 0)
            return plevel < background.UnlockPLevel;
        if (plevel > 0)
            return false;
        return LiveStats_GetRank_desc(controller) < background.UnlockLevel;
    }

    static bool LiveStats_EmblemMarkedOld_NotRetail(string kind, int id, bool? set)
    {
        var buffer = E.liveStatsBuffer_notRetail;
        var st = new LuiCodDdlState();
        if (buffer == null || !DDL_MoveTo(E.g_statsRootState, ref st, "emblemStats"u8.ToArray(), System.Text.Encoding.ASCII.GetBytes(kind),
                System.Text.Encoding.ASCII.GetBytes(id.ToString()), "markedOld"u8.ToArray()))
            return true;   // no path: nothing to be new
        if (set is { } value)
            DDL_SetInt(ref st, value ? 1 : 0, buffer);
        return DDL_GetUInt(ref st, buffer) != 0;
    }

    /// <summary>Engine.IsAnyEmblemIconNew (t6mp 009744f0 -> 0041a8e0, recomp lui_cod_functions_mp.cpp [recomp-unproven]): an icon that is not locked, has
    /// cost >= 0, is not hidden and whose emblemStats.icons.&lt;id&gt;.markedOld reads 0.</summary>
    internal static bool BG_EmblemsIsAnyIconNew_NotRetail(int controller)
    {
        var set = E.EmblemSet;
        if (set == null || !E.liveStorageHaveAllStats)
            return false;
        for (int id = 0; id < set.IconCount; ++id)
        {
            if (!set.Icons[id].Valid || BG_EmblemsIsIconLocked_NotRetail(controller, id) || set.Icons[id].Cost < 0 || BG_EmblemsIsIconHidden_NotRetail(controller, id))
                continue;
            if (!LiveStats_EmblemMarkedOld_NotRetail("icons", id, null))
                return true;
        }
        return false;
    }

    /// <summary>Engine.IsAnyEmblemBackgroundNew (009745 40): the backgrounds' twin over emblemStats.backgrounds.&lt;id&gt;.markedOld (the path by analogy with the
    /// icons, evidence C).</summary>
    internal static bool BG_EmblemsIsAnyBackgroundNew_NotRetail(int controller)
    {
        var set = E.EmblemSet;
        if (set == null || !E.liveStorageHaveAllStats)
            return false;
        for (int id = 0; id < set.BackgroundCount; ++id)
        {
            if (!set.Backgrounds[id].Valid || BG_EmblemsIsBackgroundLocked_NotRetail(controller, id) || set.Backgrounds[id].Cost < 0)
                continue;
            if (!LiveStats_EmblemMarkedOld_NotRetail("backgrounds", id, null))
                return true;
        }
        return false;
    }

    internal static void BG_EmblemsSetIconOld_NotRetail(int id) => LiveStats_EmblemMarkedOld_NotRetail("icons", id, true);
    internal static void BG_EmblemsSetBackgroundOld_NotRetail(int id) => LiveStats_EmblemMarkedOld_NotRetail("backgrounds", id, true);

    // BG_EmblemsGetPurchasedLayerCount (recomp 00833de0): emblemStats.layersPurchased.
    internal static int BG_EmblemsGetPurchasedLayerCount_NotRetail()
    {
        var st = new LuiCodDdlState();
        var buffer = E.liveStatsBuffer_notRetail;
        return buffer != null && DDL_MoveTo(E.g_statsRootState, ref st, "emblemStats"u8.ToArray(), "layersPurchased"u8.ToArray()) ? (int)DDL_GetUInt(ref st, buffer) : 0;
    }

    // BG_EmblemsGetUnlockedLayerCount (recomp 00833d80): every layer with a prestige, else the layers whose unlockLevel the rank has reached.
    internal static int BG_EmblemsGetUnlockedLayerCount_NotRetail(int controller)
    {
        var set = E.EmblemSet;
        if (set == null)
            return 0;
        int rank = LiveStats_GetRank_desc(controller);
        if (LiveStorage_DoWeHaveAllStats_desc(controller) && LiveStats_GetPrestige_desc(controller) > 0)
            return set.Layers.Count;
        int count = 0;
        while (count < set.Layers.Count && rank >= set.Layers[count].UnlockLevel)
            ++count;
        return count;
    }

    // BG_EmblemsIsBackgroundPurchased (recomp 008349f0) / BG_EmblemsIsIconPurchased (00834560): free items (cost 0) are purchased; an item with an MTX index
    // (none here) is not; else the stats' purchased flag.
    internal static bool BG_EmblemsIsPurchased_NotRetail(int controller, bool background, int id)
    {
        var set = E.EmblemSet;
        if (set == null)
            return false;
        if (!background && BG_EmblemsIsIconLocked_NotRetail(controller, id))
            return false;
        if (id >= 0 && id < (background ? set.BackgroundCount : set.IconCount) && (background ? set.Backgrounds[id].Cost : set.Icons[id].Cost) == 0)
            return true;
        var st = new LuiCodDdlState();
        var buffer = E.liveStatsBuffer_notRetail;
        return buffer != null && DDL_MoveTo(E.g_statsRootState, ref st, "emblemStats"u8.ToArray(), System.Text.Encoding.ASCII.GetBytes(background ? "backgrounds" : "icons"),
            System.Text.Encoding.ASCII.GetBytes(id.ToString()), "purchased"u8.ToArray()) && DDL_GetUInt(ref st, buffer) != 0;
    }

    static bool SpendCodPoints_NotRetail(int cost)
    {
        var buffer = E.liveStatsBuffer_notRetail;
        var st = new LuiCodDdlState();
        if (buffer == null || !DDL_MoveTo(E.g_statsRootState, ref st, "PlayerStatsList"u8.ToArray(), "CODPOINTS"u8.ToArray(), "StatValue"u8.ToArray()))
            return false;
        if (Dvars.Dvar_GetBool(Dvars.Current.Dvar_FindVar("allEmblemsPurchased"u8)))
            return true;
        int points = (int)DDL_GetUInt(ref st, buffer);
        if (points < cost)
            return false;
        DDL_SetInt(ref st, points - cost, buffer);
        return true;
    }

    /// <summary>emblemPurchaseIcon / emblemPurchaseBackgroundByID (evidence C, see <see cref="LuiCodEmblems.RegisterCommands"/>).</summary>
    internal static void BG_EmblemsPurchase_NotRetail(int controller, bool background, int id)
    {
        var set = E.EmblemSet;
        if (set == null || !E.liveStorageHaveAllStats || id < 0 || id >= (background ? set.BackgroundCount : set.IconCount))
            return;
        bool valid = background ? set.Backgrounds[id].Valid : set.Icons[id].Valid;
        bool locked = background ? BG_EmblemsIsBackgroundLocked_NotRetail(controller, id) : BG_EmblemsIsIconLocked_NotRetail(controller, id);
        if (!valid || locked || BG_EmblemsIsPurchased_NotRetail(controller, background, id))
            return;
        int cost = background ? set.Backgrounds[id].Cost : set.Icons[id].Cost;
        if (cost < 0 || (background && set.Backgrounds[id].MtxIndex != -1) || !SpendCodPoints_NotRetail(cost))
            return;
        var st = new LuiCodDdlState();
        if (DDL_MoveTo(E.g_statsRootState, ref st, "emblemStats"u8.ToArray(), System.Text.Encoding.ASCII.GetBytes(background ? "backgrounds" : "icons"),
                System.Text.Encoding.ASCII.GetBytes(id.ToString()), "purchased"u8.ToArray()))
            DDL_SetInt(ref st, 1, E.liveStatsBuffer_notRetail!);
    }

    /// <summary>emblemPurchaseLayer (evidence C): the next layer (layersPurchased) when it is unlocked and its cost can be paid.</summary>
    internal static void BG_EmblemsPurchaseLayer_NotRetail(int controller)
    {
        var set = E.EmblemSet;
        int bought = BG_EmblemsGetPurchasedLayerCount_NotRetail();
        if (set == null || !E.liveStorageHaveAllStats || bought >= set.Layers.Count || bought >= BG_EmblemsGetUnlockedLayerCount_NotRetail(controller))
            return;
        if (!SpendCodPoints_NotRetail(set.Layers[bought].Cost))
            return;
        var st = new LuiCodDdlState();
        if (DDL_MoveTo(E.g_statsRootState, ref st, "emblemStats"u8.ToArray(), "layersPurchased"u8.ToArray()))
            DDL_SetInt(ref st, bought + 1, E.liveStatsBuffer_notRetail!);
    }
}
