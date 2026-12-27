using System.Diagnostics;
using System.Text;
using T6.Content;
using T6.Content.Loader;
using T6.Content.Lui;
using T6.Content.LuiCod;
using T6.Content.Ui;

namespace T6.Game;

/// <summary>
/// Headless weapon-definition check (no renderer, no Ferrite session): the retail client boot up to the MP startup
/// zones, BG_ClearWeaponDef, then every Weapon asset the database holds registered through BG_GetWeaponForName (the
/// retail path: BG_SetupWeaponVariantDef with alt / dual-wield / ammo / clip / mounted setup) and read back through
/// <see cref="T6ZoneWeaponDefs"/>. Spot-checks the fields the shared weapon code reads against the retail stringtables
/// and the values earlier lanes read from the zone.
///   BlackOps2CSharpTests weapons &lt;install&gt; [map]
/// </summary>
public static class T6WeaponsHeadless
{
    public static int Run(string[] args)
    {
        bool oracle = args.Contains("--oracle");
        bool pmOracle = args.Contains("--pm-oracle");
        args = [.. args.Where(a => a != "--oracle" && a != "--pm-oracle")];
        if (args.Length is < 1 or > 2)
        {
            Console.Error.WriteLine("usage: weapons <install> [map] [--oracle] [--pm-oracle]");
            return 2;
        }
        string install = args[0];
        string? map = args.Length > 1 ? args[1] : null;
        int failures = 0;
        void Check(bool ok, string what)
        {
            Console.WriteLine((ok ? "ok   " : "FAIL ") + what);
            if (!ok)
                ++failures;
        }

        string language = T6ContentPlugin.LocalizationLanguage(install, out _) ?? "english";
        using var images = new T6ImageSource(install, language);
        using var database = new XAssetDatabase(install, language) { PackRegistry = images };
        var ui = new T6UiAssets(database, images);
        var watch = Stopwatch.StartNew();
        database.LoadMpStartupZones();
        ui.InitFontIconHandles();
        using var host = new LuiCodHost(ui, new LuiRenderRecordingSink());
        host.Print = text => { };
        host.Hardware = new T6SystemHardwareFacts(install, 1280, 720, windowFullscreen: false);
        host.LoadedFraction = () => 1.0f;
        host.SetTime(1000);
        host.ComInit();
        host.PrepareFrontEnd();
        database.LoadMpFrontEnd();
        host.Init(frontEnd: true);
        if (map != null)
            database.LoadLevelFastFiles(map);
        Console.WriteLine($"boot: {watch.ElapsedMilliseconds} ms");

        using (host.Enter())
        {
            var registry = host.Engine.Weapons;
            var defs = new T6ZoneWeaponDefs(database.Memory, registry);
            registry.BG_ClearWeaponDef();
            Check(registry.bg_weaponVariantDefs[0] != 0, "BG_ClearWeaponDef installs the default weapon at index 0");
            // bg_weaponVariantDefs[0] is DB_FindXAssetHeader(WEAPON, "none"): a stub named "none" copied from the type's
            // default asset, which DB_FindXAssetDefaultHeaderInternal (server 0x00528fc0) takes from the END of the
            // override chain of "defaultweapon_mp" (the lowest-priority definition, not patch_mp's). Weapon index 0
            // means "no weapon": the movement code never reads its fields (PM_CmdScale_Walk skips weaponIdx 0).
            T6WeaponDef def0 = defs.Def(0);
            Check(defs.Variant(0).szInternalName == "none", $"index 0 is the \"none\" default stub ({defs.Variant(0).szInternalName})");
            Console.WriteLine($"     weapon 0 def: move {def0.moveSpeedScale} ads {def0.adsMoveSpeedScale} sprint {def0.sprintDurationScale} aimDownSight {def0.aimDownSight} inv {def0.inventoryType}");
            Check(defs.DefaultAttachment.szInternalName == "defaultattachment", "defaultattachment loaded");
            Check(registry.g_playerAnimTypeNames.Count > 0, $"mp/playeranimtypes.txt: {registry.g_playerAnimTypeNames.Count} types, sniper {registry.g_playerAnimTypeIndex_sniper}");

            // G_SetupWeaponDef (t6mp 00570370): the default weapon by full name, then the statstable's weapon table.
            uint ResolveFullName(byte[] n) => registry.BG_GetWeaponForName(n.AsSpan(0, Array.IndexOf(n, (byte)0)), null);
            registry.BG_GetWeaponForFullName("defaultweapon_mp", ResolveFullName);
            watch.Restart();
            registry.BG_LoadWeaponTable("_mp", null, false);
            Console.WriteLine($"weapon table: {registry.bg_numWeapons} weapons in {watch.ElapsedMilliseconds} ms (first {registry.bg_numWeaponsLoadedFromTable_desc}, last {registry.bg_lastTableWeapon_desc})");
            Check(registry.bg_numWeapons > 100 && registry.bg_numWeapons < 256, $"the table registered {registry.bg_numWeapons} weapons (limit 255)");
            {
                var counts = new Dictionary<string, int>();
                for (uint w = 1; w <= (uint)registry.bg_numWeapons; ++w)
                    if (defs.Variant(w).iVariantCount < 0)
                        counts["variants"] = counts.GetValueOrDefault("variants") + 1;
                    else
                        counts["bases"] = counts.GetValueOrDefault("bases") + 1;
                Console.WriteLine($"     {counts.GetValueOrDefault("bases")} base weapons, {counts.GetValueOrDefault("variants")} variants of another weapon");
                for (uint w = 1; w <= 12 && w <= (uint)registry.bg_numWeapons; ++w)
                    Console.WriteLine($"     weapon {w}: {defs.Variant(w).szInternalName} variantCount {defs.Variant(w).iVariantCount} itemIndex {defs.Def(w).itemIndex}");
            }
            uint full = registry.BG_GetWeaponForFullName("an94_mp+acog", ResolveFullName);
            Check((full & 0xff) != 0, $"an94_mp+acog resolves to weapon {full & 0xff} with attachments {(full >> 8) & 0x3f}, {(full >> 14) & 0x3f}, {(full >> 20) & 0x3f}");
            Check(registry.BG_GetWeaponForFullName("an94_mp+acog+grip", ResolveFullName) == registry.BG_GetWeaponForFullName("an94_mp+grip+acog", ResolveFullName),
                "attachment order does not matter (BG_SortWeaponAttachments)");
            var names = database.AssetsOfType(XAssetType.Weapon).Select(e => e.Name).Where(n => n.EndsWith("_mp", StringComparison.OrdinalIgnoreCase)).OrderBy(n => n, StringComparer.Ordinal).ToList();
            Console.WriteLine($"{names.Count} MP weapon assets");
            var registered = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
            foreach (string name in names)
            {
                uint weapon = registry.BG_GetWeaponForName(Encoding.Latin1.GetBytes(name), null);
                if (weapon != 0)
                    registered[name] = weapon;
            }
            Check(registered.Count > 0, $"registered {registered.Count} of {names.Count} MP weapons ({registry.bg_numWeapons} weapon indices, {registry.bg_numAmmoTypes} ammo types, {registry.bg_numWeapClips} clips, {registry.bg_numSharedAmmoCaps} shared caps)");
            foreach ((string name, uint weapon) in registered)
            {
                T6WeaponVariantDef v = defs.Variant(weapon);
                if (!string.Equals(v.szInternalName, name, StringComparison.OrdinalIgnoreCase))
                    Check(false, $"{name}: variant name {v.szInternalName}");
            }

            foreach ((string name, float move, float ads) in new[] { ("dsr50_mp", 0.95f, -1f), ("lsat_mp", 0.9f, 0.8f) })
            {
                if (!registered.TryGetValue(name, out uint w))
                    continue;
                T6WeaponDef d = defs.Def(w);
                Check(d.moveSpeedScale == move && (ads < 0 || d.adsMoveSpeedScale == ads), $"{name}: moveSpeedScale {d.moveSpeedScale} adsMoveSpeedScale {d.adsMoveSpeedScale}");
            }
            if (pmOracle)
            {
                string dir = Environment.GetEnvironmentVariable("T6_WEAPON_ORACLE_DIR")
                    ?? Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "Tests", "WeaponOracle"));
                string python = Environment.GetEnvironmentVariable("T6_PYTHON") ?? "python";
                int cases = int.TryParse(Environment.GetEnvironmentVariable("T6_PM_ORACLE_CASES"), out int n) ? n : 400;
                failures += T6PmWeaponOracle.Run(database.Memory, registry, defs, python, Path.Combine(dir, "pm_oracle.py"),
                    Path.Combine(Path.GetTempPath(), "t6weapon_oracle"), Check, cases);
            }
            if (oracle)
            {
                string dir = Environment.GetEnvironmentVariable("T6_WEAPON_ORACLE_DIR")
                    ?? Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "Tests", "WeaponOracle"));
                string python = Environment.GetEnvironmentVariable("T6_PYTHON") ?? "python";
                failures += T6WeaponOracle.Run(database.Memory, registry, defs, python, Path.Combine(dir, "bg_oracle.py"),
                    Path.Combine(Path.GetTempPath(), "t6weapon_oracle"), Check);
            }
        }
        Console.WriteLine(failures == 0 ? "weapons checks passed" : $"{failures} weapon checks FAILED");
        return failures == 0 ? 0 : 1;
    }
}
