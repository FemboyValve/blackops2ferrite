using System.Diagnostics;
using System.Text;
using System.Text.Json;
using T6.Content.Loader;
using T6.Content.LuiCod;

namespace T6.Game;

/// <summary>
/// Differential check of the bg weapon functions against the retail dedicated server image (unicorn, isolated
/// routines only; Tests/WeaponOracle/bg_oracle.py). The registry's weapon structs are copied out of the zone memory
/// into a snapshot (the pointer fields the routines follow relocated into the oracle's address space), the python
/// side runs the retail routines over every weapon and a set of attachment combinations, and the results are compared
/// with this code's.
/// </summary>
internal static class T6WeaponOracle
{
    const uint OracleBase = 0x40000000;

    sealed class Snapshot(XMemory z)
    {
        readonly XMemory z_ = z;
        readonly Dictionary<uint, uint> map_ = [];
        readonly List<(uint Address, byte[] Bytes)> regions_ = [];
        uint next_ = OracleBase;

        public IReadOnlyList<(uint Address, byte[] Bytes)> Regions => regions_;

        /// <summary>Copies size bytes at the zone address into the oracle space (once), returning the new address; pointerFields
        /// are (offset) of 4-byte pointers to relocate through <paramref name="relocate"/>.</summary>
        public uint Copy(uint address, int size, Action<byte[], uint>? relocate = null)
        {
            if (address == 0)
                return 0;
            if (map_.TryGetValue(address, out uint existing))
                return existing;
            uint target = next_;
            next_ += (uint)((size + 15) & ~15);
            map_[address] = target;
            var bytes = z_.Span(address, size).ToArray();
            relocate?.Invoke(bytes, target);
            regions_.Add((target, bytes));
            return target;
        }
    }

    static void PutU32(byte[] b, int offset, uint v) => BitConverter.TryWriteBytes(b.AsSpan(offset), v);

    /// <summary>The weapon image the python oracles load: the registered structs relocated to 0x40000000+, the weapon list (every
    /// registered weapon with up to eight single attachments and random attachment combinations), the variant table.</summary>
    internal sealed record OracleImage(string MetaPath, string BinPath, uint[] Weapons, uint[] VariantTable, uint DefaultAttachment);

    internal static OracleImage WriteImage(XMemory z, BgWeapons registry, IT6WeaponDefs defs, string workDir)
    {
        Directory.CreateDirectory(workDir);
        var snap = new Snapshot(z);
        var variantTable = new uint[256];
        var testWeapons = new List<uint>();
        var rng = new Random(12345);

        uint RelocateAttachmentArray(uint array, int count)
        {
            if (array == 0)
                return 0;
            return snap.Copy(array, count * 4, (bytes, _) =>
            {
                for (int i = 0; i < count; ++i)
                {
                    uint p = BitConverter.ToUInt32(bytes, i * 4);
                    PutU32(bytes, i * 4, snap.Copy(p, 284));
                }
            });
        }

        // variant->szXAnims: weapAnimFiles_t pointers to the clip names (the melee test reads the first byte of one)
        uint RelocateXAnims(uint array)
        {
            if (array == 0)
                return 0;
            return snap.Copy(array, 88 * 4, (bytes, _) =>
            {
                for (int i = 0; i < 88; ++i)
                {
                    uint p = BitConverter.ToUInt32(bytes, i * 4);
                    PutU32(bytes, i * 4, p == 0 ? 0 : snap.Copy(p, z.CString(p).Length + 1));
                }
            });
        }

        uint RelocateUniqueArray(uint array)
        {
            if (array == 0)
                return 0;
            return snap.Copy(array, 95 * 4, (bytes, _) =>
            {
                for (int i = 0; i < 95; ++i)
                {
                    uint p = BitConverter.ToUInt32(bytes, i * 4);
                    PutU32(bytes, i * 4, snap.Copy(p, 424));
                }
            });
        }

        for (uint w = 0; w <= (uint)registry.bg_numWeapons; ++w)
        {
            uint variant = registry.bg_weaponVariantDefs[w];
            if (variant == 0)
                continue;
            variantTable[w] = snap.Copy(variant, 716, (bytes, _) =>
            {
                PutU32(bytes, 8, snap.Copy(BitConverter.ToUInt32(bytes, 8), 2448, (def, _) =>
                {
                    // weapDef->gunXModel (+4): 16 XModel pointers; the weapon code only tests them against NULL
                    uint models = BitConverter.ToUInt32(def, 4);
                    PutU32(def, 4, models == 0 ? 0 : snap.Copy(models, 16 * 4));
                }));
                PutU32(bytes, 0x18, RelocateAttachmentArray(BitConverter.ToUInt32(bytes, 0x18), 30));
                PutU32(bytes, 0x20, RelocateXAnims(BitConverter.ToUInt32(bytes, 0x20)));
                PutU32(bytes, 0x1c, RelocateUniqueArray(BitConverter.ToUInt32(bytes, 0x1c)));
            });
            if (w == 0)
                continue;
            testWeapons.Add(w);
            var v = defs.Variant(w);
            var fields = new List<uint>();
            for (uint f = 1; f < 30; ++f)
                if (v.attachments != 0 && defs.AttachmentOrNull(w, f) is not null)
                    fields.Add(f);
            foreach (uint f in fields.Take(8))
                testWeapons.Add(w | f << 8);
            for (int k = 0; k < 6 && fields.Count >= 2; ++k)
            {
                uint a = fields[rng.Next(fields.Count)], b = fields[rng.Next(fields.Count)], c = fields[rng.Next(fields.Count)];
                testWeapons.Add(w | a << 8 | b << 14 | (k % 2 == 0 ? c << 20 : 0));
            }
        }
        uint defaultAttachment = snap.Copy(registry.bg_weaponAttachmentDefault, 284);

        string binPath = Path.Combine(workDir, "weapons.regions.bin");
        using (var bin = new BinaryWriter(File.Create(binPath)))
        {
            bin.Write(snap.Regions.Count);
            foreach (var (address, bytes) in snap.Regions)
            {
                bin.Write(address);
                bin.Write(bytes.Length);
                bin.Write(bytes);
            }
        }
        var meta = new
        {
            variants = variantTable,
            defaultAttachment,
            lastParsed = registry.bg_numWeapons,
            weapons = testWeapons.Distinct().ToArray(),
        };
        string metaPath = Path.Combine(workDir, "weapons.meta.json");
        File.WriteAllText(metaPath, JsonSerializer.Serialize(meta));
        return new OracleImage(metaPath, binPath, testWeapons.Distinct().ToArray(), variantTable, defaultAttachment);
    }

    public static int Run(XMemory z, BgWeapons registry, IT6WeaponDefs defs, string oraclePython, string script, string workDir, Action<bool, string> check)
    {
        var image = WriteImage(z, registry, defs, workDir);
        string metaPath = image.MetaPath, binPath = image.BinPath;
        string outPath = Path.Combine(workDir, "weapons.oracle.json");
        var psi = new ProcessStartInfo(oraclePython, $"\"{script}\" \"{metaPath}\" \"{binPath}\" \"{outPath}\"") { RedirectStandardOutput = true, RedirectStandardError = true };
        using (var p = Process.Start(psi)!)
        {
            p.PriorityClass = ProcessPriorityClass.BelowNormal;
            string output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            p.WaitForExit();
            if (p.ExitCode != 0)
            {
                check(false, "oracle failed: " + output);
                return 1;
            }
        }
        using var doc = JsonDocument.Parse(File.ReadAllText(outPath));
        var dvars = new T6WeaponDvars();
        int compared = 0, mismatches = 0;
        foreach (var function in doc.RootElement.EnumerateObject())
        {
            int functionMismatches = 0;
            foreach (var row in function.Value.EnumerateArray())
            {
                uint weapon = row[0].GetUInt32();
                double expected = row[1].GetDouble();
                object? ours = Ours(function.Name, defs, dvars, weapon);
                ++compared;
                bool equal = ours switch
                {
                    null => true,
                    float f => BitConverter.SingleToUInt32Bits(f) == BitConverter.SingleToUInt32Bits((float)expected),
                    bool b => (b ? 1 : 0) == (int)expected,
                    uint u => u == (uint)expected,
                    int i => i == (int)expected,
                    _ => false,
                };
                if (!equal)
                {
                    if (++functionMismatches <= 3)
                        Console.WriteLine($"     {function.Name}({weapon:x8}): retail {expected} ours {ours}");
                }
            }
            mismatches += functionMismatches;
            check(functionMismatches == 0, $"oracle {function.Name}: {function.Value.GetArrayLength()} weapons, {functionMismatches} mismatches");
        }
        Console.WriteLine($"     {compared} retail results compared, {mismatches} mismatches");
        return mismatches == 0 ? 0 : 1;
    }

    static object? Ours(string name, IT6WeaponDefs defs, T6WeaponDvars dvars, uint w) => name switch
    {
        "BG_GetFireTime" => T6BgWeapons.GetFireTime(defs, w),
        "BG_GetReloadTime" => T6BgWeapons.GetReloadTime(defs, w),
        "BG_GetReloadEmptyTime" => T6BgWeapons.GetReloadEmptyTime(defs, w),
        "BG_GetReloadAddTime" => T6BgWeapons.GetReloadAddTime(defs, w),
        "BG_GetReloadQuickTime" => T6BgWeapons.GetReloadQuickTime(defs, w),
        "BG_GetReloadQuickEmptyTime" => T6BgWeapons.GetReloadQuickEmptyTime(defs, w),
        "BG_GetReloadQuickAddTime" => T6BgWeapons.GetReloadQuickAddTime(defs, w),
        "BG_GetFireType" => T6BgWeapons.GetFireType(defs, w),
        "BG_GetFirstRaiseTime" => T6BgWeapons.GetFirstRaiseTime(defs, w),
        "BG_GetAltDropTime" => T6BgWeapons.GetAltDropTime(defs, w),
        "BG_GetAltRaiseTime" => T6BgWeapons.GetAltRaiseTime(defs, w),
        "BG_GetReloadAmmoAdd" => T6BgWeapons.GetReloadAmmoAdd(defs, w),
        "BG_GetReloadStartAdd" => T6BgWeapons.GetReloadStartAdd(defs, w),
        "BG_GetOverlayReticle" => T6BgWeapons.GetOverlayReticle(defs, w),
        "BG_GetAltWeapon" => T6BgWeapons.GetAltWeapon(defs, w),
        "BG_GetDualWieldWeapon" => T6BgWeapons.GetDualWieldWeapon(defs, w),
        "BG_IsDualWield" => T6BgWeapons.IsDualWield(defs, w),
        "BG_IsDualMag" => T6BgWeapons.IsDualMag(defs, w),
        "BG_IsSharedAmmo" => T6BgWeapons.IsSharedAmmo(defs, w),
        "BG_IsSegmentedReload" => T6BgWeapons.IsSegmentedReload(defs, w),
        "BG_IsAltWeaponAdsOnly" => T6BgWeapons.IsAltWeaponAdsOnly(defs, w),
        "BG_IsAltWeaponDisableSwitching" => T6BgWeapons.IsAltWeaponDisableSwitching(defs, w),
        "BG_GetClipSize" => T6BgWeaponsAmmo.GetClipSize(defs, dvars, w),
        "BG_GetDamageRangeScale" => T6BgWeapons.GetDamageRangeScale(defs, w),
        "BG_GetADSZoomInFrac" => T6BgWeapons.GetADSZoomInFrac(defs, w),
        _ => throw new InvalidOperationException("no port for " + name),
    };
}
