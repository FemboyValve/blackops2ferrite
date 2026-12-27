using System.Diagnostics;
using System.Text;
using T6.Content;
using T6.Content.Loader;
using T6.Content.Lui;
using T6.Content.LuiCod;
using T6.Content.Ui;
using VD = T6.Content.Loader.L.VehicleDef;

namespace T6.Game;

/// <summary>
/// Headless vehicle-definition checks (no renderer, no Ferrite session; ledger in Docs/T6VehicleDefs.md).
///   BlackOps2CSharpTests vehicles --oracle &lt;cases.bin&gt;
///       replays Tests/VehicleOracle/postfixup_oracle.py's cases: VehicleDef_PostLoadFixUp over random defs, every byte
///       of the block compared with what the retail dedicated server's routine (unicorn) wrote.
///   BlackOps2CSharpTests vehicles &lt;install&gt; [map]
///       the retail client boot up to the level's zones, then every VehicleDef asset of the database through the
///       registry (<see cref="T6VehicleDefs"/>: VEH_GetDefFromName, the fix-up, the weapon indices, the configstrings).
/// </summary>
public static class T6VehiclesHeadless
{
    static int failures_;

    static void Check(bool ok, string what)
    {
        Console.WriteLine((ok ? "ok   " : "FAIL ") + what);
        if (!ok)
            ++failures_;
    }

    public static int Run(string[] args)
    {
        if (args.Length == 2 && args[0] == "--oracle")
            return Oracle(args[1]);
        if (args.Length is < 1 or > 2)
        {
            Console.Error.WriteLine("usage: vehicles --oracle <cases.bin> | vehicles <install> [map]");
            return 2;
        }
        return Live(args[0], args.Length > 1 ? args[1] : "mp_raid");
    }

    // ---- the differential replay ----

    static int Oracle(string path)
    {
        var data = File.ReadAllBytes(path);
        var r = new BinaryReader(new MemoryStream(data));
        if (r.ReadUInt32() != 0x31464456)
            throw new InvalidDataException("not a VehicleOracle cases file");
        uint count = r.ReadUInt32();
        int mismatches = 0;
        for (uint c = 0; c < count; ++c)
        {
            uint address = r.ReadUInt32(), length = r.ReadUInt32(), defOffset = r.ReadUInt32(), defSize = r.ReadUInt32();
            byte[] before = r.ReadBytes((int)length), after = r.ReadBytes((int)length);
            if (defSize != L.VehicleDef.Size)
                throw new InvalidDataException($"the oracle's VehicleDef is {defSize} bytes, the loader layout {L.VehicleDef.Size}");
            var z = new XMemory();
            z.Map(address, length, "vehicle oracle case");
            before.CopyTo(z.Span(address, (int)length));
            T6VehicleDefs.VehicleDef_PostLoadFixUp(z, address + defOffset, name => throw new InvalidOperationException($"graph {name}"));
            var got = z.Span(address, (int)length).ToArray();
            if (!got.AsSpan().SequenceEqual(after))
            {
                if (++mismatches <= 5)
                {
                    int first = Enumerable.Range(0, got.Length).First(i => got[i] != after[i]);
                    Console.WriteLine($"case {c}: first difference at block +{first:x} (def +{first - defOffset:x}): got {got[first]:x2} want {after[first]:x2}");
                }
            }
        }
        Check(mismatches == 0, $"VehicleDef_PostLoadFixUp: {count} random defs byte-identical to the retail routine ({mismatches} mismatches)");
        return failures_ == 0 ? 0 : 1;
    }

    // ---- the live registry ----

    sealed class StubHost(BgWeapons weapons) : IT6VehicleDefsHost
    {
        public bool Initializing = true;
        public readonly Dictionary<int, string> Configstrings = [];
        public bool LevelInitializing => Initializing;

        public uint G_GetWeaponForFullName(string? name) =>
            name == null ? 0 : weapons.BG_GetWeaponForFullName(name, n => weapons.BG_GetWeaponForName(n.AsSpan(0, Array.IndexOf(n, (byte)0)), null));

        public void SV_SetConfigstring(int index, string name) => Configstrings[index] = name;
        public Exception Trap(uint t6mpAddress, string what) => new T6GameTrap(t6mpAddress, what);
        public Exception ComError(string text) => new T6ComError(1, text);
    }

    static int Live(string install, string map)
    {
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
        database.LoadLevelFastFiles(map);
        Console.WriteLine($"boot + zones: {watch.ElapsedMilliseconds} ms");

        using (host.Enter())
        {
            var weapons = host.Engine.Weapons;
            weapons.BG_ClearWeaponDef();
            var z = database.Memory;
            var assets = database.AssetsOfType(XAssetType.VehicleDef).OrderBy(e => e.Name, StringComparer.Ordinal).ToList();
            Check(assets.Count == 10, $"{assets.Count} VehicleDef assets in the level's zones");
            string Str(uint def, int offset) => z.U32(def + (uint)offset) is { } p and not 0 ? z.CString(p) : "";

            var stub = new StubHost(weapons);
            var registry = new T6VehicleDefs(database, stub);
            Check(registry.VEH_GetDefFromName(null) == -1 && registry.VEH_GetDefFromName("") == -1, "NULL and \"\" are -1");
            foreach (var asset in assets)
            {
                int index = registry.VEH_GetDefFromName(asset.Name);
                Check(index == registry.Count - 1 && registry.Def(index) == asset.Header, $"{asset.Name}: registered as {index}");
                Check(stub.Configstrings.GetValueOrDefault(T6VehicleDefs.ConfigstringBase + index) == asset.Name, $"{asset.Name}: configstring {T6VehicleDefs.ConfigstringBase + index:x}");
                Check(registry.VEH_GetDefFromName(asset.Name.ToUpperInvariant()) == index, $"{asset.Name}: found again case-insensitively");

                // the fix-up's results, read back from the zone against an independent computation
                uint def = asset.Header;
                for (uint i = 0; i < 2; ++i)
                {
                    string snd = Str(def, VD.sndNames + (int)i * 4);
                    Check(z.U32(def + VD.sndIndices + i * 4) == T6SndHash.SND_HashName(Encoding.Latin1.GetBytes(snd)), $"{asset.Name}: sndIndices[{i}] = SND_HashName(\"{snd}\")");
                }
                string gas = Str(def, VD.gasButtonName);
                Check((int)z.U32(def + VD.gasButton) == LuiCodKeys.Key_StringToKeynum(Encoding.Latin1.GetBytes(gas)), $"{asset.Name}: gasButton for \"{gas}\" = {(int)z.U32(def + VD.gasButton)}");
                int named = 0, hashed = 0;
                void CheckAlias(uint nameField, uint aliasField)
                {
                    string text = z.U32(nameField) is { } p and not 0 ? z.CString(p) : "";
                    named += text.Length != 0 ? 1 : 0;
                    uint want = T6SndHash.SND_HashName(Encoding.Latin1.GetBytes(text));
                    hashed += z.U32(aliasField) == want ? 1 : 0;
                }
                for (uint i = 0; i < T6VehicleDefs.DriveBySoundCount; ++i)
                    CheckAlias(def + VD.driveBySounds + i * L.VehicleDriveBySound.Size + L.VehicleDriveBySound.name, def + VD.driveBySounds + i * L.VehicleDriveBySound.Size + L.VehicleDriveBySound.alias);
                for (uint i = 0; i < T6VehicleDefs.EngineSoundCount; ++i)
                {
                    uint on = def + VD.engine + L.VehicleEngine.onload + i * L.VehicleEngineSound.Size;
                    uint off = def + VD.engine + L.VehicleEngine.offload + i * L.VehicleEngineSound.Size;
                    CheckAlias(on + L.VehicleEngineSound.name, on + L.VehicleEngineSound.alias);
                    CheckAlias(off + L.VehicleEngineSound.name, off + L.VehicleEngineSound.alias);
                }
                Check(hashed == T6VehicleDefs.DriveBySoundCount + 2 * T6VehicleDefs.EngineSoundCount, $"{asset.Name}: all {hashed} drive-by / engine sound aliases are SND_HashName of their names ({named} named)");
                string gunner = Str(def, VD.gunnerWeapon);
                ushort gunnerIndex = z.U16(def + VD.gunnerWeaponIndex);
                Check((gunner.Length == 0) == (gunnerIndex == 0), $"{asset.Name}: gunnerWeaponIndex[0] = {gunnerIndex} for \"{gunner}\"");
            }
            Check(registry.Count == 10, "bg_numVehicleDefs = 10");

            registry.Reset();
            Check(registry.Count == 0, "Reset: bg_numVehicleDefs = 0");
            registry.VEH_GetDefFromName("heli_ai_mp");
            stub.Initializing = false;
            Check(registry.VEH_GetDefFromName("HELI_AI_MP") == 0, "after the level load a registered def is still found");
            bool noDefault = false;
            try
            {
                registry.VEH_GetDefFromName("no_such_vehicle_mp");
            }
            catch (T6ComError e)
            {
                noDefault = e.Message.Contains("Cannot find vehicle info for 'defaultvehicle'");
            }
            Check(noDefault && registry.Count == 1, "after the level load an unknown name with no registered default is Com_Error");
            stub.Initializing = true;
            int defaultIndex = registry.VEH_GetDefFromName("defaultvehicle_mp");
            stub.Initializing = false;
            Check(registry.VEH_GetDefFromName("no_such_vehicle_mp") == defaultIndex && registry.Count == 2, "after the level load an unknown name is the registered defaultvehicle_mp");
            stub.Initializing = true;
            int stubIndex = registry.VEH_GetDefFromName("no_such_vehicle_mp");
            Check(stubIndex == 2 && registry.Count == 3, $"while initializing an unknown name registers a default stub def ('{Str(registry.Def(stubIndex), VD.name)}')");
            bool trapped = false;
            try
            {
                for (int i = 0; i < T6VehicleDefs.MaxVehicleDefs; ++i)
                    registry.VEH_GetDefFromName($"overflow_{i}");
            }
            catch (T6GameTrap)
            {
                trapped = true;
            }
            Check(trapped && registry.Count == T6VehicleDefs.MaxVehicleDefs, $"a 33rd def is a loud trap ({registry.Count} registered)");
        }
        return failures_ == 0 ? 0 : 1;
    }
}
