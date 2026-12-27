using T6.Content;
using T6.Content.Loader;
using T6.Content.LuiCod;
using T6.Content.Ui;
using L = T6.Content.Loader.L;

namespace T6.Game;

// Z-14: the compass tail of CG_LoadHudMenu (t6mp 007aa6bc..007aa701, t6zm 007a891d..007a8962). After the HUD lists are
// registered in cgDC, CL_LocalClient_GetActiveCount == 1 picks "Compass" (otherwise "Compass_mp") and the menu's
// window.rect w / h / y go to cgsArray->compassWidth / compassHeight / compassY (+0x138c / +0x1390 / +0x1394).
//
// The rig's database is the MP product's (common_mp). On a zm_ map the suite loads the Zombies product's database
// (resident zones, then t6zm's Com_LoadLevelFastFiles batch for the map, gamemode group zsurvival) and points the client
// engine's assets at it for the duration, so CG_LoadHudMenu's Zombies arm reads the zones a t6zm client has loaded.
internal static class T6CompassHudMenuTests
{
    // The retail values: the menu's window.rect as the retail zones carry it, read from the loaded fastfiles and
    // recorded here (null: the registered lists carry no such menu, so retail leaves the fields untouched). Finding: no
    // BO2 PC zone of either product carries either menu (the compass is drawn by LUI), so retail's tail finds nothing on
    // both maps and cgs.compassWidth / compassHeight / compassY keep the zero of the per-local-client allocation.
    static (float Width, float Height, float Y)? Expected(string map, string menu) => (map, menu) switch
    {
        ("zm_transit", "Compass") => null,
        ("zm_transit", "Compass_mp") => null,
        ("mp_raid", "Compass") => null,
        ("mp_raid", "Compass_mp") => null,
        _ => throw new ArgumentException($"no recorded retail compass values for {map}"),
    };

    [HudSuite("compass-hud-menu")]
    static void CompassHudMenu(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var engine = rig.ClientEngine;
        XAssetDatabase rigDatabase = rig.Game.Database;
        LoadedZone rigZone = rigDatabase.LevelZone!;
        XAssetEntry clipMap = ((XAssetEntry[])[.. rigZone.OfType(XAssetType.ClipMapPvs), .. rigZone.OfType(XAssetType.ClipMap)])[0];
        string map = Path.GetFileNameWithoutExtension(clipMap.Name);   // maps/mp/mp_raid.d3dbsp, maps/zm_transit.d3dbsp
        bool zombies = map.StartsWith("zm_", StringComparison.Ordinal);

        XAssetDatabase? zmDatabase = null;
        var savedAssets = engine.Assets;
        var savedCg = engine.cgArray; var savedCgs = engine.cgsArray;
        int savedSession = engine.sessionModeState, savedFlags = engine.clientUIActiveFlags;
        Dvar gametype = Dvars.Current.Dvar_FindVar("g_gametype"u8);
        byte[] savedGametype = Dvars.Dvar_GetString(gametype).ToArray();
        try
        {
            if (zombies)
            {
                zmDatabase = new XAssetDatabase(rigDatabase.InstallRoot, rigDatabase.Language, T6ModeProfile.Zombies);
                zmDatabase.ConfigureClientSoundAssetRegistration(false);
                zmDatabase.LoadMpResidentZones();
                zmDatabase.LoadZombiesLevelFastFiles(map, "zsurvival");
                engine.Assets = new T6UiAssets(zmDatabase);
                engine.sessionModeState = savedSession | 0x10;
                Dvars.Current.Dvar_SetFromStringByNameFromSource("g_gametype"u8, "zstandard"u8, DvarSetSource.Internal);
            }
            else
                engine.sessionModeState = savedSession & ~0x10;
            var z = engine.Assets!.Database.Memory;
            Console.WriteLine($"{map}: g_gametype {System.Text.Encoding.Latin1.GetString(Dvars.Dvar_GetString(gametype)).TrimEnd('\0')}, " +
                $"lists {string.Join(", ", engine.Assets.Database.AssetsOfType(XAssetType.MenuList).Select(a => a.Name).Where(n => n.StartsWith("ui_mp/hud", StringComparison.Ordinal)))}");
            // The retail zones' census, independent of the cgDC hash: every menuDef of every loaded menu list and every
            // Menu asset whose window name is "Compass" / "Compass_mp" (Menus_FindByName lowercases, 008a15d4 tolower).
            var compassMenus = new SortedSet<string>(StringComparer.Ordinal);
            void Census(uint menuDef, string where)
            {
                string window = z.CString(z.U32(menuDef + L.menuDef_t.window + L.windowDef_t.name));
                if (window.Equals("Compass", StringComparison.OrdinalIgnoreCase) || window.Equals("Compass_mp", StringComparison.OrdinalIgnoreCase))
                    compassMenus.Add($"{where}:{window}");
            }
            foreach (var list in engine.Assets.Database.AssetsOfType(XAssetType.MenuList))
            {
                int count = z.I32(list.Header + L.MenuList.menuCount);
                uint menus = z.U32(list.Header + L.MenuList.menus);
                for (int i = 0; i < count; ++i)
                    Census(z.U32(menus + (uint)i * 4), list.Name);
            }
            foreach (var asset in engine.Assets.Database.AssetsOfType(XAssetType.Menu))
                Census(asset.Header, "menu " + asset.Name);
            Console.WriteLine($"{map}: compass menus in the loaded zones: {(compassMenus.Count == 0 ? "none" : string.Join(", ", compassMenus))}");
            rig.CheckEqual(compassMenus.Count != 0, Expected(map, "Compass") is not null || Expected(map, "Compass_mp") is not null,
                $"{map}: the loaded zones carry a Compass / Compass_mp menuDef exactly when values are recorded");
            engine.cgArray = new LuiCodCgame { time = 1000 };
            foreach (bool single in new[] { true, false })
            {
                string name = single ? "Compass" : "Compass_mp";
                engine.clientUIActiveFlags = single ? savedFlags | 1 : savedFlags & ~1;
                var cgs = engine.cgsArray = new LuiCodCgs { compassWidth = -1, compassHeight = -2, compassY = -3 };
                engine.LoadLegacyHudMenus();
                uint menu = engine.FindLegacyHudMenu(name);
                Console.WriteLine($"{map} {name}: {engine.LegacyHudMenuCount} HUD menus registered, {name} {(menu == 0 ? "absent" : "registered")}, " +
                    $"compass w {cgs.compassWidth:R} h {cgs.compassHeight:R} y {cgs.compassY:R}");
                rig.Check(engine.LegacyHudMenuCount != 0, $"{map}: CG_LoadHudMenu registers the HUD lists");
                var expected = Expected(map, name);
                if (expected is null)
                {
                    // No such menu in cgDC: retail leaves the fields as they were.
                    rig.CheckEqual(menu, 0u, $"{map}: {name} is not a registered HUD menu");
                    rig.CheckEqual((cgs.compassWidth, cgs.compassHeight, cgs.compassY), (-1f, -2f, -3f),
                        $"{map}: without {name} the compass fields keep their value");
                }
                else
                {
                    rig.Check(menu != 0, $"{map}: {name} is a registered HUD menu");
                    rig.CheckEqual((cgs.compassWidth, cgs.compassHeight, cgs.compassY), expected.Value,
                        $"{map}: CG_LoadHudMenu's tail writes {name}'s rect w / h / y");
                    if (menu != 0)
                    {
                        uint rect = menu + L.menuDef_t.window + L.windowDef_t.rect;
                        rig.CheckEqual((z.F32(rect + L.rectDef_s.w), z.F32(rect + L.rectDef_s.h), z.F32(rect + L.rectDef_s.y)),
                            expected.Value, $"{map}: the zone's {name} window.rect matches the recorded retail values");
                    }
                }
                engine.ClearLegacyHudMenus();
            }
            // Retail dereferences cgsArray only when the menu is found (007aa6e0): a NULL cgsArray traps there, and is
            // never read when the menu is absent.
            engine.clientUIActiveFlags = savedFlags | 1;
            engine.cgsArray = null;
            bool trapped = false;
            try { engine.LoadLegacyHudMenus(); }
            catch (T6.Content.Hks.HksTrapException e) when (e.Address == 0x007aa6e0) { trapped = true; }
            rig.CheckEqual(trapped, Expected(map, "Compass") is not null,
                $"{map}: CG_LoadHudMenu reads cgsArray (007aa6e0) only when Compass is registered");
        }
        finally
        {
            engine.ClearLegacyHudMenus();
            engine.Assets = savedAssets;
            engine.cgArray = savedCg; engine.cgsArray = savedCgs;
            engine.sessionModeState = savedSession; engine.clientUIActiveFlags = savedFlags;
            Dvars.Current.Dvar_SetFromStringByNameFromSource("g_gametype"u8, savedGametype.AsSpan().TrimEnd((byte)0), DvarSetSource.Internal);
            zmDatabase?.Dispose();
        }
    }
}
