using T6.Content.Loader;
using T6.Content.LuiCod;
using T6.Content.Ui;
using L = T6.Content.Loader.L;

namespace T6.Game;

// ============================================================================
// IT6RetailWorld over the client's loaded content: what CL_ParseGamestate 004e7a60 asks of the map the gamestate names (recomp
// Game/Client/src/ClientCore/cl_parse.cpp:342..545). Retail has the map's zones loaded before the gamestate arrives (the party preloads them,
// CL_Client_PartyPreloadMap_desc, cl_main.cpp:571), so the lookups below read the live asset database:
//   configstring table  StringTable_GetAsset_FastFile("%s/configStrings/configStrings_%s.csv", s_mp, map)  cl_parse.cpp:~420 (mp / zm prefix of the mode)
//   rope longs          Rope_ReadGameState 0074cd00 (Game/Shared/src/Misc/rope_gamestate.cpp:7): for every cm.constraints entry of type 8, one long per
//                       attach point (attach_point_type1, attach_point_type2) equal to 2
//   glass count         GlassesClient (clGlasses): the first Glasses asset's numGlasses (0 = no glass sections, as T6ClientGjkEntities.GlassesClient_EnsureInitialized)
// A map whose zone is not loaded yields the default stub table (retail behaviour); the gamestate then fails EXE_CONFIGSTRINGMISMATCH, never a guess.
// ============================================================================
internal sealed class T6RetailContentWorld : IT6RetailWorld
{
    const int RopeConstraintType = 8, AttachPointEntity = 2;
    readonly T6UiAssets assets;
    readonly string prefix;
    string? cachedFor;
    T6RetailStringTable? cachedTable;

    public T6RetailContentWorld(T6UiAssets assets, bool zombies)
    {
        this.assets = assets;
        prefix = zombies ? "zm" : "mp";
    }

    /// <summary>The world of a client host; null when the host has no asset database (the session then ends at the first retail server message).</summary>
    public static T6RetailContentWorld? TryCreate(LuiCodHost host) =>
        host.Engine.Assets is { } assets ? new T6RetailContentWorld(assets, host.ModeProfile.IsZombies) : null;

    public T6RetailStringTable? ConfigStringTable(string mapName)
    {
        string name = prefix + "/configStrings/configStrings_" + mapName + ".csv";
        if (cachedFor == name)
            return cachedTable;
        T6StringTable table = assets.GetStringTable(name);
        cachedTable = new T6RetailStringTable(table.Name, table.ColumnCount, table.RowCount, (row, column) =>
        {
            byte[] cell = table.GetColumnValueForRow(row, column);
            return cell.Length == 0 ? null : cell;
        });
        cachedFor = name;
        return cachedTable;
    }

    XAssetEntry? ClipMap()
    {
        LoadedZone? zone = assets.Database.LevelZone;
        return zone?.OfType(XAssetType.ClipMapPvs).Concat(zone.OfType(XAssetType.ClipMap)).FirstOrDefault();
    }

    public int RopeTargetLongCount(string mapName)
    {
        XAssetEntry? clip = ClipMap();
        if (clip is null)
            return 0;
        XMemory memory = assets.Database.Memory;
        int count = memory.I32(clip.Header + L.clipMap_t.num_constraints);
        uint constraints = memory.U32(clip.Header + L.clipMap_t.constraints);
        int longs = 0;
        for (int i = 0; i < count; ++i)
        {
            uint c = constraints + (uint)i * L.PhysConstraint.Size;
            if (memory.I32(c + L.PhysConstraint.type) != RopeConstraintType)
                continue;
            if (memory.I32(c + L.PhysConstraint.attach_point_type1) == AttachPointEntity)
                ++longs;
            if (memory.I32(c + L.PhysConstraint.attach_point_type2) == AttachPointEntity)
                ++longs;
        }
        return longs;
    }

    public int GlassCount(string mapName)
    {
        foreach (XAssetEntry asset in assets.Database.AssetsOfType(XAssetType.Glasses))
            return Math.Max(0, assets.Database.Memory.I32(asset.Header + L.Glasses.numGlasses));
        return 0;
    }
}
