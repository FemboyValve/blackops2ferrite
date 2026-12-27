using System.Diagnostics;
using System.Text;
using T6.Content;
using T6.Content.Loader;
using T6.Content.Ui;

// ui-assets <install> [--level <map>] [--verbose]: boots a retail t6mp client's zone set (the startup zones, then the
// front end: patch_ui_mp, ui_mp, en_ui_mp) into one XAssetDatabase and checks the UI asset APIs (T6.Content.Ui) over
// it: the nine fonts of fonts/720 (glyph tables and R_GetCharacterGlyph), the FontIcon lookups (alias, size,
// $default), localized strings (SEH_StringEd_GetString), mp/mapsTable.csv lookups, the technique-2 state of the key
// 2D materials with their decoded images, and the Lua RawFiles. Then it unloads the front end (Com_UnloadFrontEnd)
// and checks it is gone, loads a level (default mp_raid), returns to the front end (which frees the level) and loads
// the level again. Every failed check prints FAIL and makes the exit code 1.
internal static class UiAssetsCommand
{
    static readonly string[] Fonts720 =
        ["consoleFont", "extraSmallFont", "smallItalicFont", "smallFont", "italicFont", "normalFont", "boldFont", "bigFont", "extraBigFont"];

    static readonly string[] FrontEndZones = ["patch_ui_mp", "ui_mp", "en_ui_mp"];

    static int failures_;
    static bool verbose_;

    public static int Run(string[] args)
    {
        string level = "mp_raid";
        var positional = new List<string>();
        for (int i = 0; i < args.Length; ++i)
        {
            if (args[i] == "--verbose")
                verbose_ = true;
            else if (args[i] == "--level" && i + 1 < args.Length)
                level = args[++i];
            else
                positional.Add(args[i]);
        }
        if (positional.Count != 1)
        {
            Console.Error.WriteLine("usage: T6ContentTests ui-assets <install> [--level <map>] [--verbose]");
            return 2;
        }
        string install = positional[0];
        string language = TestInstall.Language(install);
        failures_ = 0;

        using var images = new T6ImageSource(install, language);
        using var database = new XAssetDatabase(install, language) { PackRegistry = images };
        var ui = new T6UiAssets(database, images);

        var watch = Stopwatch.StartNew();
        database.LoadMpStartupZones();
        // R_Init (t6mp 007369e0) snapshots the FontIcon assets once the graphics zones are in, before the front end.
        int fontIconFiles = ui.InitFontIconHandles();
        uint startupEnd = database.ZoneMemoryEnd;
        database.LoadMpFrontEnd();
        Console.WriteLine($"client boot (startup zones + front end) in {watch.ElapsedMilliseconds} ms: " +
            $"{database.Zones.Count} zones, {database.AssetEntryCount} entries, {database.DefaultAssetCount} default stubs, " +
            $"zone memory end 0x{database.ZoneMemoryEnd:X8}");
        foreach (var zone in database.Zones)
            Console.WriteLine($"  [{zone.Index,2}] {zone.Name,-24} flags 0x{zone.Flags:X8} assets {zone.AssetsLoaded,6} at 0x{zone.MemoryStart:X8}");
        Check(database.IsFrontEndLoaded, "front end loaded (DB_IsZoneTypeLoaded(0x2000000))");
        foreach (string z in FrontEndZones)
            Check(database.Zone(z) != null, $"front-end zone {z} loaded");
        Check(database.Zone("en_patch_ui_mp") == null, "en_patch_ui_mp not loaded (0x8000000 has no localized companion)");
        Check(database.Zone("common_mp") == null, "common_mp not loaded at client boot (it first loads with a level)");
        Console.WriteLine($"  packs: {string.Join(", ", images.Packs.Select(p => p.Name))}");

        Fonts(ui, database);
        FontIcons(ui, database, fontIconFiles);
        Localize(ui);
        StringTables(ui);
        Materials(ui, database);
        LuaRawFiles(ui, database);

        // Com_UnloadFrontEnd, then a level load, a return to the front end and the level again.
        Console.WriteLine();
        uint luiBkg = database.Find(XAssetType.Material, "lui_bkg")?.Header ?? 0;
        database.UnloadFrontEnd();
        Console.WriteLine($"front end unloaded: {database.Zones.Count} zones, {database.AssetEntryCount} entries, " +
            $"{database.DefaultAssetCount} default stubs, zone memory end 0x{database.ZoneMemoryEnd:X8}");
        Check(!database.IsFrontEndLoaded, "front end no longer loaded");
        foreach (string z in FrontEndZones)
            Check(database.Zone(z) == null && !database.IsZoneLoaded(z), $"front-end zone {z} unloaded");
        Check(database.ZoneMemoryEnd == startupEnd, $"zone memory back to the startup end 0x{startupEnd:X8}");
        var bkg = database.Find(XAssetType.Material, "lui_bkg");
        Check(bkg == null || bkg.IsDefault, $"lui_bkg is gone or a default stub (was 0x{luiBkg:X8}, now {(bkg == null ? "freed" : "stub")})");
        Check(ui.FindRawFile("ui_mp/t6/mainmenu.lua") is null || !IsLuaFromFrontEnd(database, "ui_mp/t6/mainmenu.lua"),
            "no front-end Lua chunk is left registered");

        watch.Restart();
        var zoneLevel = database.LoadMpLevel(level);
        Console.WriteLine($"level {level} loaded in {watch.ElapsedMilliseconds} ms: " +
            string.Join(", ", database.Zones.Select(z => z.Name)));
        Check(database.Zone("common_mp") != null && database.Zone("common_patch_mp") != null && database.Zone("en_common_mp") != null,
            "Com_LoadCommonFastFile loaded common_mp, common_patch_mp, en_common_mp with the level");
        Check(zoneLevel.IsLoaded && database.LevelZone == zoneLevel, $"level zone {level} loaded");
        Check(database.ResidentZoneMemoryEnd != 0 && zoneLevel.MemoryStart >= database.ResidentZoneMemoryEnd,
            $"level memory 0x{zoneLevel.MemoryStart:X8} above the resident end 0x{database.ResidentZoneMemoryEnd:X8}");
        Check(!database.ContentLoadFastfilePending, "every content pack load fastfile is loaded");
        uint residentEnd = database.ResidentZoneMemoryEnd;

        database.LoadMpFrontEnd();
        Console.WriteLine($"back to the front end: {string.Join(", ", database.Zones.Select(z => z.Name))}");
        Check(database.IsFrontEndLoaded && !zoneLevel.IsLoaded && database.Zone(level) == null,
            "the front end freed the level (freeFlags 0x1c400) and loaded again");
        Check(database.Zones.All(z => (z.Flags & 0x18000) == 0), "no level zone left");
        Check(ui.RegisterMaterial("lui_bkg") is var m && !database.IsDefault(XAssetType.Material, "lui_bkg"),
            "lui_bkg is live again");

        var again = database.LoadMpLevel(level);
        Check(again.IsLoaded && !database.IsFrontEndLoaded && database.ResidentZoneMemoryEnd == residentEnd &&
            again.MemoryStart >= residentEnd, $"{level} loads again after the front end (resident end unchanged)");
        string other = level == "mp_dig" ? "mp_raid" : "mp_dig";
        var switched = database.LoadMpLevel(other);
        Check(switched.IsLoaded && !again.IsLoaded, $"map switch {level} -> {other}");

        Console.WriteLine(failures_ == 0 ? "ui-assets: all checks passed" : $"ui-assets: {failures_} check(s) FAILED");
        return failures_ == 0 ? 0 : 1;
    }

    static bool IsLuaFromFrontEnd(XAssetDatabase database, string name) =>
        database.Find(XAssetType.RawFile, name)?.DefiningZone is "patch_ui_mp";

    static void Check(bool ok, string what)
    {
        if (!ok)
            ++failures_;
        if (!ok || verbose_)
            Console.WriteLine($"  {(ok ? "ok  " : "FAIL")} {what}");
    }

    static string Text(byte[]? bytes) => bytes is null ? "(null)" : Encoding.UTF8.GetString(bytes).Replace("\n", "\\n");

    // ---- fonts ----------------------------------------------------------------------------------------------------

    static void Fonts(T6UiAssets ui, XAssetDatabase database)
    {
        Console.WriteLine();
        Console.WriteLine("fonts (R_RegisterFont(R_GetFontPathFromName(name)), r_fontResolution 720):");
        foreach (string f in Fonts720)
        {
            string path = T6UiAssets.FontPathFromName(f);
            bool isDefault = database.Find(XAssetType.Font, path) is null || database.IsDefault(XAssetType.Font, path);
            var font = ui.RegisterFont(path);
            var entry = database.Find(XAssetType.Font, path);
            Console.WriteLine($"  {path,-28} zone {entry?.DefiningZone,-20} pixelHeight {font.PixelHeight,2} glyphs {font.GlyphCount,3} " +
                $"kerning {font.KerningPairsCount} (0x{font.KerningPairs:X8}) scaling {font.IsScalingAllowed} " +
                $"material {font.Material.Name}{(font.GlowMaterial is { } glow ? " glow " + glow.Name : "")}");
            Check(!isDefault, $"{path} is defined by a loaded zone");
            Check(string.Equals(font.FontName, path, StringComparison.OrdinalIgnoreCase), $"{path} fontName is '{font.FontName}'");

            var glyphs = font.Glyphs;
            bool direct = Enumerable.Range(0, Math.Min(0x60, glyphs.Count)).All(i => glyphs[i].Letter == i + 0x20);
            bool sorted = Enumerable.Range(0x61, Math.Max(0, glyphs.Count - 0x61)).All(i => glyphs[i - 1].Letter < glyphs[i].Letter);
            Check(glyphs.Count > 0x60 && direct && sorted, $"{path}: glyphs[0..95] are 32..127, glyphs[96..] sorted");
            // R_GetCharacterGlyph: direct, binary-searched, and the glyphs[14] fallback.
            Check(font.GetCharacterGlyph('A').Index == 'A' - 0x20, $"{path}: 'A' -> glyphs[33]");
            foreach (var g in glyphs.Skip(0x60))
            {
                if (font.GetCharacterGlyph(g.Letter).Index != g.Index)
                {
                    Check(false, $"{path}: letter {g.Letter} does not find glyphs[{g.Index}]");
                    break;
                }
            }
            uint missing = 0x2603;
            Check(glyphs.All(g => g.Letter != missing) && font.GetCharacterGlyph(missing).Index == 14,
                $"{path}: U+2603 falls back to glyphs[14] ('{(char)glyphs[14].Letter}')");
            if (f == "smallFont")
            {
                var e = font.GetCharacterGlyph(0xe9);
                Console.WriteLine($"    smallFont 'A': {font.GetCharacterGlyph('A')}");
                Console.WriteLine($"    smallFont U+00E9: {e}");
                if (font.KerningPairs != 0 || font.KerningPairsCount != 0)
                    Console.WriteLine($"    kerning('A','V') = {font.GetKerningAmount('A', 'V')}");
            }
        }
        var fontMaterial = ui.RegisterFont(T6UiAssets.FontPathFromName("smallFont")).Material;
        Check(fontMaterial.Name == "fonts/720/gamefonts_pc", $"the fonts/720 material is {fontMaterial.Name}");
    }

    // ---- font icons -----------------------------------------------------------------------------------------------

    static void FontIcons(T6UiAssets ui, XAssetDatabase database, int files)
    {
        Console.WriteLine();
        Console.WriteLine($"font icons: rgp.fontIconFilesCount {files} at R_Init; live FontIcon assets now " +
            $"{database.AssetsOfType(XAssetType.FontIcon).Count()}");
        foreach (var file in ui.FontIconHandles)
        {
            var entry = database.Find(XAssetType.FontIcon, file.Name);
            Console.WriteLine($"  {file.Name} (zone {entry?.DefiningZone}): {file.NumEntries} entries, {file.NumAliasEntries} aliases");
            var entries = file.Entries;
            Check(entries.Zip(entries.Skip(1)).All(p => p.First.Hash <= p.Second.Hash), $"{file.Name}: entries sorted by hash");
            Check(entries.All(e => e.Hash == T6UiAssets.ComHashString(e.Name)), $"{file.Name}: entry hash = Com_HashString(name)");
            var aliases = file.Aliases;
            Check(aliases.Zip(aliases.Skip(1)).All(p => p.First.AliasHash < p.Second.AliasHash), $"{file.Name}: aliases sorted by hash");
            if (verbose_)
            {
                foreach (var e in entries)
                    Console.WriteLine($"    {e.Name,-28} size {e.Size,3} scale {e.XScale}x{e.YScale} {e.MaterialName}");
            }
        }
        Check(files >= 1, "fonticon/buttons.csv (or another FontIcon) registered at R_Init");

        // The ^B<name>^ icon tokens of the live localized strings, resolved as LUI_DrawText resolves them.
        var tokens = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var (_, value) in ui.LocalizeEntries)
        {
            string text = Encoding.Latin1.GetString(value);
            for (int at = text.IndexOf("^B", StringComparison.Ordinal); at >= 0; at = text.IndexOf("^B", at + 2, StringComparison.Ordinal))
            {
                int end = text.IndexOf('^', at + 2);
                if (end > at + 2)
                    tokens.Add(text[(at + 2)..end]);
            }
        }
        int viaAlias = 0, direct = 0, fallback = 0;
        string? aliasToA = null;
        int hashA = T6UiAssets.ComHashString("XenonButtonA");
        foreach (string token in tokens)
        {
            if (ui.GetFontAliasEntry(token) is { } a)
            {
                ++viaAlias;
                if (a.ButtonHash == hashA)
                    aliasToA ??= token;
            }
            else if (ui.GetFontIconEntryByHash(T6UiAssets.ComHashString(token), 0) is not null)
                ++direct;
            else
                ++fallback;
        }
        Console.WriteLine($"  ^B tokens in the localized strings: {tokens.Count} distinct; {viaAlias} aliases, {direct} entry names, " +
            $"{fallback} fall back to $default ({string.Join(", ", tokens.Where(t => ui.GetFontAliasEntry(t) is null && ui.GetFontIconEntryByHash(T6UiAssets.ComHashString(t), 0) is null).Take(10))})");
        Check(aliasToA is not null, $"an alias resolves to XenonButtonA ({aliasToA})");
        foreach (string name in new[] { aliasToA ?? "BUTTON_A", "XenonButtonA", "BUTTON_SELECTCHOICE", "no_such_icon" })
        {
            var alias = ui.GetFontAliasEntry(name);
            int size = 25;
            var info = ui.GetFontIconEntryInfo(name, size);
            Console.WriteLine($"  R_GetFontIconEntryInfo(\"{name}\", {size}): alias {(alias is { } a ? $"0x{a.AliasHash:X8} -> button 0x{a.ButtonHash:X8}" : "none")}, " +
                $"entry {(info.Entry is { } e ? $"{e.Name} size {e.Size}" : "none")}, material {info.Material.Name}, scale {info.Width}x{info.Height}");
            if (name == aliasToA)
                Check(alias is not null && info.Entry is { Name: "XenonButtonA" }, $"{name} resolves through its alias to XenonButtonA");
            if (name == "no_such_icon")
                Check(info.Entry is null && info.Material.Name == "$default" && info.Width == 1.0f && info.Height == 1.0f,
                    "an unknown icon falls back to $default at scale 1");
        }
        // Size selection: the first entry of the hash whose fontIconSize >= size, else the hash's first entry.
        foreach (var file in ui.FontIconHandles)
        {
            var groups = file.Entries.GroupBy(e => e.Hash).Where(g => g.Count() > 1).ToList();
            foreach (var group in groups.Take(1))
            {
                var bySize = group.ToList();
                foreach (int size in new[] { 0, bySize[0].Size + 1, bySize[^1].Size + 1 })
                {
                    var found = ui.GetFontIconEntryByHash(group.Key, size);
                    var expected = bySize.FirstOrDefault(e => e.Size >= size);
                    if (expected == default)
                        expected = bySize[0];
                    Console.WriteLine($"  R_GetFontIconEntryByHash({bySize[0].Name}, {size}) -> size {found?.Size}");
                    Check(found?.Address == expected.Address, $"{bySize[0].Name} size {size} selects the retail entry");
                }
            }
            if (groups.Count == 0)
                Console.WriteLine($"  {file.Name}: no hash has several sizes");
        }
    }

    // ---- localized strings ----------------------------------------------------------------------------------------

    static void Localize(T6UiAssets ui)
    {
        Console.WriteLine();
        var entries = ui.LocalizeEntries.ToList();
        Console.WriteLine($"localized strings: {entries.Count} live LocalizeEntry assets ({ui.Database.Language})");
        foreach (string reference in new[] { "PLATFORM_SELECT", "MPUI_RAID", "MPUI_RAID_CAPS", "MPUI_RAID_LOC", "MPUI_PLAYERS", "MENU_MULTIPLAYER" })
            Console.WriteLine($"  SEH_StringEd_GetString(\"{reference}\") = {Text(ui.StringEdGetString(reference))}");
        Check(ui.StringEdGetString("PLATFORM_SELECT") is not null, "PLATFORM_SELECT is localized");
        foreach (var (name, value) in entries.Where(e => e.Name.StartsWith("MPUI_", StringComparison.Ordinal)).OrderBy(e => e.Name, StringComparer.Ordinal).Take(3))
            Console.WriteLine($"  {name} = {Text(value)}");
        Check(Text(ui.StringEdGetString("^1RED")) == "^1RED", "a '^' reference is returned unchanged");
        Check(Text(ui.StringEdGetString("X")) == "X", "a one-character reference is returned unchanged");
        Check(ui.StringEdGetString("NO_SUCH_STRING_REFERENCE") is null, "an unknown reference is null (LocalizeEntry has no default here)");
    }

    // ---- string tables --------------------------------------------------------------------------------------------

    static void StringTables(T6UiAssets ui)
    {
        Console.WriteLine();
        var table = ui.GetStringTable("mp/mapsTable.csv");
        var entry = ui.Database.Find(XAssetType.StringTable, "mp/mapsTable.csv");
        Console.WriteLine($"string table {table.Name} (zone {entry?.DefiningZone}): {table.RowCount} rows x {table.ColumnCount} columns");
        Check(entry is { IsDefault: false }, "mp/mapsTable.csv is defined by a loaded zone");
        int row = table.LookupRowNumForValue(0, "mp_raid");
        string name = table.GetColumnValueForRowText(row, 3);
        Console.WriteLine($"  StringTable_LookupRowNumForValue(col 0, \"mp_raid\") = {row}; row: " +
            string.Join(" | ", Enumerable.Range(0, table.ColumnCount).Select(c => table.GetColumnValueForRowText(row, c))));
        Check(row >= 0, "mp_raid has a row");
        Check(table.LookupRowNumForValue(0, "MP_RAID") == row, "the key compares case-insensitively");
        Check(Encoding.Latin1.GetString(table.Lookup(0, "mp_raid", 3)) == name, "TableLookup(table, 0, mp_raid, 3)");
        foreach (string suffix in new[] { "", "_CAPS", "_LOC" })
            Console.WriteLine($"  {name}{suffix} -> {Text(ui.StringEdGetString(name + suffix))}");
        Check(name.Length != 0 && ui.StringEdGetString(name) is not null && ui.StringEdGetString(name + "_CAPS") is not null,
            $"mp_raid's display name {name} and {name}_CAPS are localized");
        Check(table.LookupRowNumForValue(0, "mp_no_such_map") == -1, "an unknown key has no row");
        Check(table.LookupRowNumForValues(0, "mp_raid", 3, name, -1, null) == row, "two-key lookup (006d1330)");
        Check(table.LookupRowNumForValues(0, "mp_raid", 3, "WRONG", -1, null) == -1, "two-key lookup rejects a wrong second key");
        var rows = table.FindRows(0x20, 0, "mp_raid");
        Check(rows.Count == 1 && rows[0] == row, $"TableFindRows(mp_raid) = [{string.Join(",", rows)}]");
        Check(table.LookupColumnNumForValue(row, "mp_raid") == 0, "TableLookupColumnNumForValue(row, mp_raid) = 0");
        Check(table.GetColumnValueForRow(row, table.ColumnCount).Length == 0 && table.GetColumnValueForRow(-1, 0).Length == 0,
            "out-of-range cells are empty");
        var again = ui.GetStringTable("MP/MAPSTABLE.CSV");
        Check(again.Header == table.Header, "StringTable_GetAsset_FastFile returns the same table for another spelling");
        var gametypes = ui.GetStringTable("mp/gametypesTable.csv");
        Console.WriteLine($"  {gametypes.Name}: {gametypes.RowCount} rows x {gametypes.ColumnCount} columns");
        var missing = ui.GetStringTable("mp/no_such_table.csv");
        Check(ui.Database.IsDefault(XAssetType.StringTable, "mp/no_such_table.csv"),
            $"a missing table becomes a default stub ({missing.RowCount} x {missing.ColumnCount}, a copy of mp/defaultStringTable.csv)");
    }

    // ---- materials ------------------------------------------------------------------------------------------------

    static void Materials(T6UiAssets ui, XAssetDatabase database)
    {
        Console.WriteLine();
        Console.WriteLine("2D materials (technique 2, TECHNIQUE_UNLIT):");
        foreach (string name in new[] { "lui_bkg", "menu_mp_title_screen", "white", "fonts/720/gamefonts_pc", "lui_loader", "$default" })
        {
            var entry = database.Find(XAssetType.Material, name);
            Check(entry is { IsDefault: false }, $"material {name} is defined by a loaded zone");
            var material = ui.RegisterMaterial(name);
            var technique = material.Technique(T6UiMaterial.TechniqueUnlit);
            Console.WriteLine($"  {name} (zone {entry?.DefiningZone}): techset {material.TechniqueSetName}, gameFlags 0x{material.GameFlags:X8}" +
                $"{(material.Premultiplied ? " premultiplied" : "")}, sortKey {material.SortKey}, technique 2 " +
                $"{(technique is null ? "ABSENT" : $"'{technique.Name}' flags 0x{technique.Flags:X4}, {technique.Passes.Count} pass(es)")}");
            Check(technique is not null, $"{name} has technique 2");
            if (technique is null)
                continue;
            foreach (var pass in technique.Passes)
            {
                Console.WriteLine($"    pass {pass.Index}: loadBits {pass.LoadBits0:X8}/{pass.LoadBits1:X8}, vs {pass.VertexShader}, ps {pass.PixelShader}, " +
                    $"args prim/obj/stable {pass.PerPrimArgCount}/{pass.PerObjArgCount}/{pass.StableArgCount}");
                foreach (var arg in pass.StableArguments)
                {
                    string detail = arg.Type switch
                    {
                        T6MaterialArgumentType.MaterialPixelSampler =>
                            $"texture[{arg.Texture!.Value.Index}] hash 0x{arg.Value:X8} semantic {arg.Texture.Value.Semantic} samplerState 0x{arg.Texture.Value.SamplerState:X2} image {arg.Texture.Value.ImageName}",
                        T6MaterialArgumentType.MaterialPixelConst or T6MaterialArgumentType.MaterialVertexConst =>
                            $"constant '{arg.Constant!.Value.Name}' ({arg.Constant.Value.X}, {arg.Constant.Value.Y}, {arg.Constant.Value.Z}, {arg.Constant.Value.W})",
                        T6MaterialArgumentType.LiteralPixelConst or T6MaterialArgumentType.LiteralVertexConst =>
                            $"literal ({string.Join(", ", arg.Literal!)})",
                        _ => $"u 0x{arg.Value:X8}",
                    };
                    Console.WriteLine($"      {arg.Type} tex/sampler {arg.TextureIndex}/{arg.SamplerIndex}: {detail}");
                }
                foreach (var sampler in pass.MaterialSamplers)
                {
                    var image = ui.DecodeImage(sampler.Texture!.Value.ImageName);
                    Console.WriteLine($"      image {sampler.Texture.Value.ImageName}: {(image is null ? "no pixels" : $"{image.Width}x{image.Height}")}");
                    Check(image is not null, $"{name}: image {sampler.Texture.Value.ImageName} decodes");
                }
            }
            foreach (var c in material.Constants)
                Console.WriteLine($"    constant '{c.Name}' 0x{c.NameHash:X8} = ({c.X}, {c.Y}, {c.Z}, {c.W})");
        }

        // The technique-2 sampler rule over every live material with technique 2, and the extractor's policy.
        int unlit = 0, noSampler = 0, oneImage = 0, several = 0, worldAlso = 0, unresolved = 0;
        var unresolvedNames = new List<string>();
        var severalNames = new List<string>();
        foreach (var e in database.AssetsOfType(XAssetType.Material))
        {
            var m = ui.MaterialAt(e.Header);
            if (!m.HasTechnique(T6UiMaterial.TechniqueUnlit))
                continue;
            ++unlit;
            if (new[] { 5, 4, 6, 7, 8, 9, 10, 11, 12, 13, 14, 3 }.Any(m.HasTechnique))
                ++worldAlso;
            T6MaterialTechnique t;
            try
            {
                t = m.Technique(T6UiMaterial.TechniqueUnlit)!;
            }
            catch (InvalidDataException ex)
            {
                ++unresolved;
                if (unresolvedNames.Count < 8)
                    unresolvedNames.Add($"{e.Name} [techset {m.TechniqueSetName}{(database.IsDefault(XAssetType.TechniqueSet, m.TechniqueSetName) ? " (default stub)" : "")}, " +
                        $"textures {string.Join("/", m.Textures.Select(x => $"{x.NameHash:X8}:{x.ImageName}"))}]: {ex.Message}");
                continue;
            }
            int distinct = t.Passes.Count == 0 ? 0 : t.Passes[0].MaterialSamplers.Select(a => a.Texture!.Value.ImageName).Distinct().Count();
            if (distinct == 0)
                ++noSampler;
            else if (distinct == 1)
                ++oneImage;
            else
            {
                ++several;
                severalNames.Add(e.Name);
            }
        }
        Console.WriteLine($"  live materials with technique 2: {unlit} ({worldAlso} also have a world technique); pass-0 material " +
            $"samplers: none {noSampler}, one image {oneImage}, several images {several}" +
            (several == 0 ? "" : $" ({string.Join(", ", severalNames.Take(8))}{(several > 8 ? ", ..." : "")})") +
            $"; sampler not in the texture table {unresolved}");
        foreach (string u in unresolvedNames)
            Console.WriteLine($"    {u}");
        foreach (string z in new[] { "ui_mp", "patch_ui_mp", "code_post_gfx_mp", "patch_mp" })
        {
            var zone = database.Zone(z)!;
            var policies = T6MaterialExtractor.Extract(zone);
            Console.WriteLine($"  T6MaterialExtractor.Extract({z}): {policies.Count} materials, " +
                $"{policies.Values.Count(p => p.Translucent)} translucent, {policies.Values.Count(p => p.ColorImage is null)} without an image");
        }
        var font = T6MaterialExtractor.Extract(database, ["fonts/720/gamefonts_pc", "lui_bkg", "white"]);
        foreach (var (name, info) in font)
            Console.WriteLine($"  MJ01 policy {name}: image {info.ColorImage}, translucent {info.Translucent}, cutoff {info.AlphaCutoff}, noCull {info.NoCull}");
        Check(font.TryGetValue("fonts/720/gamefonts_pc", out var fp) && fp.ColorImage == "gamefonts_pc_720",
            "the font material's image is its atlas gamefonts_pc_720");
    }

    // ---- Lua raw files --------------------------------------------------------------------------------------------

    static void LuaRawFiles(T6UiAssets ui, XAssetDatabase database)
    {
        Console.WriteLine();
        int definitions = 0;
        long bytes = 0;
        var perZone = new List<string>();
        foreach (var zone in database.Zones)
        {
            var lua = zone.OfType(XAssetType.RawFile).Where(a => !a.IsReference && a.Name.EndsWith(".lua", StringComparison.OrdinalIgnoreCase)).ToList();
            if (lua.Count == 0)
                continue;
            long zoneBytes = 0;
            foreach (var a in lua)
                zoneBytes += ui.RawFileAt(a.Header).Length;
            perZone.Add($"{zone.Name} {lua.Count} ({zoneBytes:N0} B)");
            definitions += lua.Count;
            bytes += zoneBytes;
        }
        var live = ui.RawFiles.Where(r => r.Name.EndsWith(".lua", StringComparison.OrdinalIgnoreCase)).ToList();
        long liveBytes = live.Sum(r => (long)r.Length);
        // A zone listing holds the live header of each name (an overridden definition lists the winner's), so the
        // per-zone bytes are those of the live chunk of each name the zone defines.
        Console.WriteLine($"Lua RawFiles: {definitions} definitions, {bytes:N0} B live ({string.Join(", ", perZone)}); " +
            $"{live.Count} live after overrides, {liveBytes:N0} B");
        Check(definitions == 479, "479 Lua chunk definitions (patch_mp + patch_ui_mp)");
        byte[] header = [0x1b, (byte)'L', (byte)'u', (byte)'a', 0x51, 0x0d];
        int bad = live.Count(r => !r.Bytes.AsSpan().StartsWith(header));
        Check(bad == 0, $"every live Lua chunk starts with the HKS header 1B 'Lua' 51 0D ({bad} do not)");
        var lui = ui.LuiFindLuaRawFileAsset("ui_mp/t6/HUD/Loading.lua");
        Console.WriteLine($"  LUI_FindLuaRawFileAsset(\"ui_mp/t6/HUD/Loading.lua\") -> {lui?.Name} {lui?.Length} B " +
            $"(zone {database.Find(XAssetType.RawFile, "ui_mp/t6/hud/loading.lua")?.DefiningZone})");
        Check(lui is { Length: 22921 }, "ui_mp/t6/hud/loading.lua is 22,921 bytes");
        var root = ui.LuiFindLuaRawFileAsset("ui/lui/lui.lua") ?? ui.LuiFindLuaRawFileAsset("ui_mp/lui/lui.lua");
        Console.WriteLine($"  LUI.LUI chunk: {root?.Name} {root?.Length} B");
        Check(ui.FindRawFile("no/such/chunk.lua") is null, "a missing RawFile is null (no default)");
    }
}
