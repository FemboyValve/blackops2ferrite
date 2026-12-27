using System.Numerics;
using System.Text;
using T6.Content;
using T6.Content.Loader;

namespace T6.Game;

/// <summary>
/// Faithful port of cg_weapon_options.cpp (WeaponOptions::InitWeaponOptions 004b3b90, IsValidRenderOption 004b4600,
/// SetupWeaponCamoRender 004b3ea0, SetReticle 004b45a0, SetupWeaponOptionsRender 004b4250). Reads mp/weaponoptions.csv
/// (or mp/weaponoptions_zm.csv) and WeaponCamo XAssets directly from zone memory to resolve camo material swaps,
/// pattern camo parameters (weaponParam2), and first-person optic reticle/lens material swaps.
/// </summary>
internal sealed class T6ClientWeaponOptions
{
    public const int MaxCamoLookup = 128;
    public const int ReticleTypeCount = 7;
    public const int MaxReticles = 64;
    public const float DefaultWeaponCamoLodDist = 500.0f;

    static readonly string[] ReticleRowNames =
    [
        "reflex", "reflex", "acog", "holo", "combo_up", "combo_down", "longbreath",
    ];

    internal readonly record struct CamoLookupEntry(int Index, bool IsMaterialCamo);
    internal readonly record struct ReticleEntry(uint ReticleMaterial, uint LensMaterial);

    internal readonly record struct MaterialSwap(uint ModelMask, uint BaseMaterial, uint OverrideMaterial, Vector4? WeaponParam6);
    internal readonly record struct PatternCamoOverride(uint ModelMask, uint SolidBaseImage, uint SolidCamoImage,
        uint PatternBaseImage, uint PatternCamoImage, Vector4 WeaponParam2);
    internal readonly record struct PartMaterialOverride(int PartIndex, int SlotIndex, string MaterialIdentity);

    internal sealed class ResolvedRenderOptions
    {
        public readonly List<MaterialSwap> MaterialSwaps = [];
        public readonly List<PatternCamoOverride> PatternCamos = [];
        public Vector4 WeaponParam2;
        public bool HasWeaponParam2;
    }

    readonly CamoLookupEntry[] camoLookup = new CamoLookupEntry[MaxCamoLookup];
    readonly ReticleEntry[,] reticles = new ReticleEntry[ReticleTypeCount, MaxReticles];
    uint meleeCamoHeader;
    uint emblemClearImageHeader;
    bool initialized;

    internal bool Initialized => initialized;
    internal uint MeleeCamoHeader => meleeCamoHeader;
    internal uint EmblemClearImageHeader => emblemClearImageHeader;
    internal CamoLookupEntry GetCamoLookup(int camoIndex) =>
        (uint)camoIndex < MaxCamoLookup ? camoLookup[camoIndex] : new(-1, false);
    internal ReticleEntry GetReticle(T6ClientWeaponAttachments.ReticleType type, int reticle) =>
        (uint)type < ReticleTypeCount && (uint)reticle < MaxReticles ? reticles[(int)type, reticle] : default;

    /// <summary>WeaponOptions::InitWeaponOptions (004b3b90).</summary>
    internal void Init(XAssetDatabase database, bool isZombies)
    {
        for (int i = 0; i < MaxCamoLookup; ++i) camoLookup[i] = new(-1, false);
        Array.Clear(reticles);
        meleeCamoHeader = 0;
        emblemClearImageHeader = 0;
        initialized = false;

        string tableName = isZombies ? "mp/weaponoptions_zm.csv" : "mp/weaponoptions.csv";
        var tableEntry = database.Find(XAssetType.StringTable, tableName);
        if (tableEntry is null || tableEntry.Header == 0) return;

        var z = database.Memory;
        uint table = tableEntry.Header;
        int colCount = z.I32(table + L.StringTable.columnCount);
        int rowCount = z.I32(table + L.StringTable.rowCount);
        uint values = z.U32(table + L.StringTable.values);
        if (colCount <= 0 || rowCount <= 0 || values == 0) return;

        string Cell(int row, int col)
        {
            if (row < 0 || row >= rowCount || col < 0 || col >= colCount) return "";
            uint ptr = z.U32(values + (uint)((row * colCount + col) * L.StringTableCell.Size) + L.StringTableCell.@string);
            return ptr == 0 ? "" : z.CString(ptr);
        }

        // Index rows once so InitWeaponOptions is O(rowCount) instead of O(128 * rowCount).
        var camoRows = new Dictionary<int, int>();
        var reticleRows = new Dictionary<(string Group, int Id), int>();
        for (int row = 0; row < rowCount; ++row)
        {
            string kind = Cell(row, 1);
            if (kind.Equals("camo", StringComparison.OrdinalIgnoreCase))
            {
                if (int.TryParse(Cell(row, 0), out int id) && (uint)id < MaxCamoLookup)
                    camoRows.TryAdd(id, row);
            }
            else if (kind.Equals("reticle", StringComparison.OrdinalIgnoreCase))
            {
                if (int.TryParse(Cell(row, 0), out int id) && (uint)id < MaxReticles)
                    reticleRows.TryAdd((Cell(row, 2).ToLowerInvariant(), id), row);
            }
        }

        for (int i = 0; i < MaxCamoLookup; ++i)
        {
            if (!camoRows.TryGetValue(i, out int row)) continue;
            string isMatStr = Cell(row, 3);
            string idxStr = Cell(row, 4);
            if (isMatStr.Length == 0 || idxStr.Length == 0) continue;
            int.TryParse(idxStr, out int index);
            int.TryParse(isMatStr, out int isMat);
            camoLookup[i] = new(index, isMat != 0);
        }

        for (int type = 0; type < ReticleTypeCount; ++type)
        {
            string group = ReticleRowNames[type];
            // Retail 004b3c60: RMR (type == 1) reads reticle material from column 5; all others read column 3.
            int reticleCol = type == 1 ? 5 : 3;
            for (int r = 0; r < MaxReticles; ++r)
            {
                if (!reticleRows.TryGetValue((group, r), out int row)) continue;
                string retName = Cell(row, reticleCol);
                string lensName = Cell(row, 4);
                uint retMat = retName.Length == 0 ? 0 : database.FindXAssetHeader(XAssetType.Material, retName);
                uint lensMat = lensName.Length == 0 ? 0 : database.FindXAssetHeader(XAssetType.Material, lensName);
                reticles[type, r] = new(retMat, lensMat);
            }
        }

        emblemClearImageHeader = database.FindXAssetHeader(XAssetType.Image, "emblem_clear");
        meleeCamoHeader = database.FindXAssetHeader(XAssetType.WeaponCamo, "camo_knife");
        initialized = true;
    }

    /// <summary>WeaponOptions::IsValidRenderOption (004b4600).</summary>
    internal bool IsValidRenderOption(XMemory z, IT6WeaponDefs defs, uint renderOptions, uint weapon)
    {
        if (!initialized) return false;
        uint camo = renderOptions & 0x7fu;
        if (camo != 0 && (weapon & 0xff) != 0)
        {
            uint weaponCamo = defs.Def(weapon).weaponCamo;
            if (weaponCamo != 0)
            {
                var entry = camoLookup[camo];
                if (entry.Index <= 0) return false;
                uint idx = (uint)(entry.Index - 1);
                if (!entry.IsMaterialCamo)
                {
                    uint numSets = z.U32(weaponCamo + L.WeaponCamo.numCamoSets);
                    uint sets = z.U32(weaponCamo + L.WeaponCamo.camoSets);
                    if (sets == 0 || idx >= numSets) return false;
                    uint setAddr = sets + idx * L.WeaponCamoSet.Size;
                    if (z.U32(setAddr + L.WeaponCamoSet.patternCamoImage) == 0 ||
                        z.U32(setAddr + L.WeaponCamoSet.solidCamoImage) == 0)
                        return false;
                }
                else
                {
                    uint numMats = z.U32(weaponCamo + L.WeaponCamo.numCamoMaterials);
                    uint mats = z.U32(weaponCamo + L.WeaponCamo.camoMaterials);
                    if (mats == 0 || idx >= numMats) return false;
                    uint matSetAddr = mats + idx * L.WeaponCamoMaterialSet.Size;
                    if (z.U32(matSetAddr + L.WeaponCamoMaterialSet.numMaterials) == 0) return false;
                }
            }
        }
        int reticle = (int)((renderOptions >> 7) & 0x3fu);
        return reticles[0, reticle].ReticleMaterial != 0;
    }

    /// <summary>
    /// WeaponOptions::SetupWeaponOptionsRender (004b4250) + SetupWeaponCamoRender (004b3ea0) + SetReticle (004b45a0).
    /// </summary>
    internal ResolvedRenderOptions Resolve(XMemory z, T6ZoneWeaponDefs defs, uint renderOptions, uint meleeCamo,
        T6ClientWeaponAttachments.WeaponDobjInfo dobjInfo, bool firstPerson, float lodDist = 0.0f)
    {
        var result = new ResolvedRenderOptions();
        if (!initialized) return result;
        if (renderOptions != 0)
        {
            SetupWeaponCamoRender(z, lodDist, T6ClientWeaponAttachments.WeaponSlot.Held, renderOptions & 0x7fu, dobjInfo, result);
            if (firstPerson)
            {
                int reticle = (int)((renderOptions >> 7) & 0x3fu);
                if (reticle != 0)
                    SetupReticles(defs, reticle, dobjInfo, result);
            }
        }
        if (meleeCamo != 0)
            SetupWeaponCamoRender(z, 0.0f, T6ClientWeaponAttachments.WeaponSlot.Melee, meleeCamo & 0x7fu, dobjInfo, result);
        return result;
    }

    void SetupWeaponCamoRender(XMemory z, float dist, T6ClientWeaponAttachments.WeaponSlot weaponSlot, uint camo,
        T6ClientWeaponAttachments.WeaponDobjInfo dobjInfo, ResolvedRenderOptions output)
    {
        if (camo == 0 || camo >= MaxCamoLookup) return;
        var lookup = camoLookup[camo];
        if (lookup.Index <= 0 || dist >= DefaultWeaponCamoLodDist) return;
        uint uIdx = (uint)(lookup.Index - 1);

        for (int i = 0; i < dobjInfo.NumModelMasks; ++i)
        {
            ref readonly var entry = ref dobjInfo.ModelMasks[i];
            if (entry.Slot != weaponSlot) continue;
            uint weaponCamo = weaponSlot == T6ClientWeaponAttachments.WeaponSlot.Melee
                ? meleeCamoHeader
                : entry.IsWeapon ? (entry.WeaponDef?.weaponCamo ?? 0) : (entry.AttachmentUnique?.weaponCamo ?? 0);
            if (weaponCamo == 0) continue;

            if (!lookup.IsMaterialCamo)
            {
                uint numSets = z.U32(weaponCamo + L.WeaponCamo.numCamoSets);
                uint sets = z.U32(weaponCamo + L.WeaponCamo.camoSets);
                if (sets == 0 || uIdx >= numSets) continue;
                uint setAddr = sets + uIdx * L.WeaponCamoSet.Size;
                uint solidImg = z.U32(setAddr + L.WeaponCamoSet.solidCamoImage);
                uint patternImg = z.U32(setAddr + L.WeaponCamoSet.patternCamoImage);
                Vector4 wp2 = new(
                    z.F32(setAddr + L.WeaponCamoSet.patternOffset),
                    z.F32(setAddr + L.WeaponCamoSet.patternOffset + 4),
                    z.F32(setAddr + L.WeaponCamoSet.patternScale),
                    1.0f);
                output.PatternCamos.Add(new(entry.DObjModelMask,
                    z.U32(weaponCamo + L.WeaponCamo.solidBaseImage), solidImg,
                    z.U32(weaponCamo + L.WeaponCamo.patternBaseImage), patternImg, wp2));
                output.WeaponParam2 = wp2;
                output.HasWeaponParam2 = true;
            }
            else
            {
                uint numMatSets = z.U32(weaponCamo + L.WeaponCamo.numCamoMaterials);
                uint matSets = z.U32(weaponCamo + L.WeaponCamo.camoMaterials);
                if (matSets == 0 || uIdx >= numMatSets) continue;
                uint matSetAddr = matSets + uIdx * L.WeaponCamoMaterialSet.Size;
                uint numMats = z.U32(matSetAddr + L.WeaponCamoMaterialSet.numMaterials);
                uint matsArray = z.U32(matSetAddr + L.WeaponCamoMaterialSet.materials);
                if (matsArray == 0 || numMats == 0) continue;
                for (uint m = 0; m < numMats; ++m)
                {
                    uint camoMat = matsArray + m * L.WeaponCamoMaterial.Size;
                    ushort numBase = z.U16(camoMat + L.WeaponCamoMaterial.numBaseMaterials);
                    uint baseMats = z.U32(camoMat + L.WeaponCamoMaterial.baseMaterials);
                    uint replMats = z.U32(camoMat + L.WeaponCamoMaterial.camoMaterials);
                    if (baseMats == 0 || replMats == 0 || numBase == 0) continue;
                    Vector4 shaderConsts = new(
                        z.F32(camoMat + L.WeaponCamoMaterial.shaderConsts),
                        z.F32(camoMat + L.WeaponCamoMaterial.shaderConsts + 4),
                        z.F32(camoMat + L.WeaponCamoMaterial.shaderConsts + 8),
                        z.F32(camoMat + L.WeaponCamoMaterial.shaderConsts + 12));
                    for (uint b = 0; b < numBase; ++b)
                    {
                        uint baseMat = z.U32(baseMats + b * 4);
                        uint replMat = z.U32(replMats + b * 4);
                        if (baseMat != 0 && replMat != 0)
                            output.MaterialSwaps.Add(new(entry.DObjModelMask, baseMat, replMat, shaderConsts));
                    }
                }
            }
        }
    }

    void SetupReticles(T6ZoneWeaponDefs defs, int reticle, T6ClientWeaponAttachments.WeaponDobjInfo dobjInfo,
        ResolvedRenderOptions output)
    {
        if ((uint)reticle >= MaxReticles) return;
        for (int i = 0; i < dobjInfo.NumModelMasks; ++i)
        {
            ref readonly var entry = ref dobjInfo.ModelMasks[i];
            if (entry.Slot != T6ClientWeaponAttachments.WeaponSlot.Held || entry.IsWeapon || entry.AttachmentUnique is null)
                continue;
            string? viewModelName = entry.AttachmentUnique.viewModel != 0
                ? defs.ModelNameAt(entry.AttachmentUnique.viewModel) : null;
            var types = T6ClientWeaponAttachments.ResolveReticleTypes(entry.AttachmentUnique.attachmentType, viewModelName);
            foreach (var type in types)
            {
                var baseEntry = reticles[(int)type, 0];
                var replEntry = reticles[(int)type, reticle];
                if (baseEntry.ReticleMaterial != 0 && replEntry.ReticleMaterial != 0)
                    output.MaterialSwaps.Add(new(entry.DObjModelMask, baseEntry.ReticleMaterial, replEntry.ReticleMaterial, null));
                if (baseEntry.LensMaterial != 0 && replEntry.LensMaterial != 0)
                    output.MaterialSwaps.Add(new(entry.DObjModelMask, baseEntry.LensMaterial, replEntry.LensMaterial, null));
            }
        }
    }

    /// <summary>
    /// Maps resolved material swaps onto Ferrite skeletal mesh material slot indices for each part of a DObj
    /// composition (matching T6SkeletalModel's LOD-0 distinct material order).
    /// </summary>
    internal static List<PartMaterialOverride> ResolvePartMaterialOverrides(XAssetDatabase database,
        IReadOnlyList<string> partModelNames, ResolvedRenderOptions resolved)
    {
        var overrides = new List<PartMaterialOverride>();
        if (resolved.MaterialSwaps.Count == 0) return overrides;
        var z = database.Memory;
        for (int partIdx = 0; partIdx < partModelNames.Count; ++partIdx)
        {
            uint partBit = 1u << (partIdx & 31);
            bool anyForPart = false;
            for (int s = 0; s < resolved.MaterialSwaps.Count; ++s)
                if ((resolved.MaterialSwaps[s].ModelMask & partBit) != 0) { anyForPart = true; break; }
            if (!anyForPart) continue;

            var modelAsset = database.Find(XAssetType.XModel, partModelNames[partIdx]);
            if (modelAsset is null || modelAsset.Header == 0) continue;
            uint[] slots = ReadModelMaterialSlots(z, modelAsset.Header);
            for (int slot = 0; slot < slots.Length; ++slot)
            {
                uint baseMat = slots[slot];
                for (int s = 0; s < resolved.MaterialSwaps.Count; ++s)
                {
                    var swap = resolved.MaterialSwaps[s];
                    if ((swap.ModelMask & partBit) == 0 || swap.BaseMaterial != baseMat) continue;
                    uint namePtr = z.U32(swap.OverrideMaterial); // Material.info.name (+0)
                    if (namePtr == 0) continue;
                    string matName = z.CString(namePtr);
                    if (matName.Length != 0)
                        overrides.Add(new(partIdx, slot, T6ContentPlugin.MaterialIdentity(matName)));
                    break;
                }
            }
        }
        return overrides;
    }

    // Distinct non-none-cameraRegion material headers of an XModel in LOD 0..numLods order (matches T6SkeletalModel).
    internal static uint[] ReadModelMaterialSlots(XMemory z, uint modelHeader)
    {
        const byte CameraRegionNone = 10;
        int numLods = Math.Min((int)z.I16(modelHeader + L.XModel.numLods), 4);
        uint materialHandles = z.U32(modelHeader + L.XModel.materialHandles);
        int totalSurfs = z.U8(modelHeader + L.XModel.numsurfs);
        if (materialHandles == 0 || totalSurfs == 0) return [];
        var list = new List<uint>(8);
        var seen = new HashSet<uint>();
        for (int lod = 0; lod < numLods; ++lod)
        {
            uint lodAddr = modelHeader + L.XModel.lodInfo + (uint)lod * L.XModelLodInfo.Size;
            int numSurfs = z.U16(lodAddr + L.XModelLodInfo.numsurfs);
            int surfIndex = z.U16(lodAddr + L.XModelLodInfo.surfIndex);
            if (surfIndex + numSurfs > totalSurfs) continue;
            for (int k = 0; k < numSurfs; ++k)
            {
                uint matPtr = z.U32(materialHandles + (uint)(surfIndex + k) * 4);
                if (matPtr == 0 || z.U8(matPtr + L.Material.cameraRegion) == CameraRegionNone) continue;
                if (seen.Add(matPtr)) list.Add(matPtr);
            }
        }
        return list.ToArray();
    }
}
