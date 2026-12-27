using T6.Content.Loader;
using T6.Content.LuiCod;

namespace T6.Game;

/// <summary>
/// bg_weaponVariantDefs over the zone memory: the registry (<see cref="BgWeapons"/>, transcribed from t6mp's
/// bg_weapons_def / bg_weapons_ammo) holds the WeaponVariantDef addresses; this store reads the structs at those
/// addresses into the generated data classes (T6WeaponData.g.cs). Reads are cached per registry state: registering a
/// weapon (BG_SetupWeaponVariantDef writes indices into the zone structs) or clearing the registry drops the cache.
/// </summary>
internal sealed class T6ZoneWeaponDefs(XMemory zone, BgWeapons registry) : IT6WeaponDefs
{
    readonly XMemory z_ = zone;
    readonly BgWeapons registry_ = registry;
    readonly Dictionary<uint, T6WeaponVariantDef> variants_ = [];
    readonly Dictionary<uint, T6WeaponDef> defs_ = [];
    readonly Dictionary<uint, T6WeaponAttachment> attachments_ = [];
    readonly Dictionary<uint, T6WeaponAttachmentUnique> uniques_ = [];
    (int Registered, int Cleared) stamp_ = (-1, -1);

    public BgWeapons Registry => registry_;
    internal XMemory Memory => z_;

    void Sync()
    {
        var now = (registry_.bg_numWeapons, registry_.ClearCount);
        if (now == stamp_)
            return;
        stamp_ = now;
        variants_.Clear();
        defs_.Clear();
        attachments_.Clear();
        uniques_.Clear();
    }

    T6WeaponDef DefAt(uint address)
    {
        if (!defs_.TryGetValue(address, out var def))
            defs_[address] = def = T6WeaponDataReader.ReadWeaponDef(z_, address);
        return def;
    }

    T6WeaponAttachment AttachmentAt(uint address)
    {
        if (!attachments_.TryGetValue(address, out var a))
            attachments_[address] = a = T6WeaponDataReader.ReadWeaponAttachment(z_, address);
        return a;
    }

    public T6WeaponVariantDef? VariantOrNull(uint weaponData) => VariantAtAddress(registry_.bg_weaponVariantDefs[weaponData & 0xff]);

    T6WeaponVariantDef? VariantAtAddress(uint address)
    {
        if (address == 0)
            return null;
        Sync();
        if (!variants_.TryGetValue(address, out var variant))
        {
            variant = T6WeaponDataReader.ReadWeaponVariantDef(z_, address);
            variant.WeapDef = variant.weapDef == 0 ? null : DefAt(variant.weapDef);
            variants_[address] = variant;
        }
        return variant;
    }

    public T6WeaponAttachment? AttachmentOrNull(uint weaponData, uint field)
    {
        T6WeaponVariantDef variant = this.Variant(weaponData);
        if (variant.attachments == 0)
            throw new T6WeaponTrap(0x004a80b0, $"weapon {weaponData & 0xff} has no attachments array (retail reads NULL)");
        uint pointer = z_.U32(variant.attachments + field * 4);
        return pointer == 0 ? null : AttachmentAt(pointer);
    }

    public T6WeaponAttachment DefaultAttachment
    {
        get
        {
            Sync();
            return AttachmentAt(registry_.bg_weaponAttachmentDefault == 0
                ? throw new T6WeaponTrap(0x00707840, "bg_weaponAttachmentDefault is NULL: BG_ClearWeaponDef has not run")
                : registry_.bg_weaponAttachmentDefault);
        }
    }

    public int SharedAmmoCap(int index) => DefAt(registry_.bg_sharedAmmoCaps[index]).iSharedAmmoCap;

    public bool HasGunModel(uint weaponData, int index)
    {
        uint models = this.Def(weaponData).gunXModel;
        return models != 0 && z_.U32(models + (uint)index * 4) != 0;
    }

    /// <summary>The authored XModel name from WeaponDef.gunXModel[index] (16 entries).</summary>
    public string? GunModelName(uint weaponData, int index = 0)
    {
        if ((uint)index >= 16) throw new ArgumentOutOfRangeException(nameof(index));
        uint models = this.Def(weaponData).gunXModel;
        return models == 0 ? null : ModelName(z_.U32(models + (uint)index * 4));
    }

    public string? HandModelName(uint weaponData) => ModelName(this.Def(weaponData).handXModel);

    public string? WorldModelName(uint weaponData, int index = 0)
    {
        if ((uint)index >= 16) throw new ArgumentOutOfRangeException(nameof(index));
        uint models = this.Def(weaponData).worldModel;
        return models == 0 ? null : ModelName(z_.U32(models + (uint)index * 4));
    }

    string? ModelName(uint model)
    {
        if (model == 0) return null;
        uint name = z_.U32(model); // XModel.name +0
        return name == 0 ? null : z_.CString(name);
    }

    public string? ModelNameAt(uint model) => ModelName(model);
    public string? StringAt(uint pointer) => pointer == 0 ? null : z_.CString(pointer);
    public uint PointerAt(uint address) => address == 0 ? 0 : z_.U32(address);

    public string? XAnimName(uint weaponData, int slot)
    {
        uint names = this.Variant(weaponData).szXAnims;
        if (names == 0)
            return null;
        uint pointer = z_.U32(names + (uint)slot * 4);
        return pointer == 0 ? null : z_.CString(pointer);
    }

    // CG_CreateWeaponViewModelXAnimDefs (004b8090), CG_CreateWeaponViewModelXAnim (004b7f40).
    // Simulation deliberately keeps XAnimName's unmodified authored table.
    public string? ViewXAnimName(uint weapon, int slot)
    {
        if ((uint)slot >= 88 || slot == 0) return null;
        var variant = this.Variant(weapon);
        uint table = variant.szXAnims;
        bool dual = T6BgWeapons.IsDualWield(this, weapon);
        if (dual && slot is >= 0x4e and <= 0x54)
            table = this.Variant(T6BgWeapons.GetDualWieldWeapon(this, weapon)).szXAnims;
        else
        {
            uint attachmentWeapon = variant.WeapDef!.inventoryType == T6InventoryType.WEAPINVENTORY_ALTMODE &&
                !T6BgWeapons.IsAltWeaponAdsOnly(this, weapon) ? RemoveViewAltAttachment(weapon) : weapon;
            if (AttachmentUniqueOrNull(attachmentWeapon, 0) is { } baseline && !variant.bIgnoreAttachments)
            {
                if ((weapon & 0x3f00) != 0)
                {
                    uint mask = 0;
                    for (int i = 0; i < 3; ++i)
                        if (AttachmentUniqueOrNull(attachmentWeapon, (int)T6Bg.Attachment(attachmentWeapon, i)) is { } unique &&
                            T6Bg.Attachment(attachmentWeapon, i) != 0)
                            mask |= (uint)unique.animationOverrides[slot >> 5];
                    if ((mask & (1u << (slot & 31))) != 0)
                    {
                        string? overridden = ViewAnimationOverride(attachmentWeapon, slot);
                        // Alt-mode raise/drop and ADS-out retain the current alt weapon's table.
                        if (variant.WeapDef.inventoryType != T6InventoryType.WEAPINVENTORY_ALTMODE ||
                            slot is not (0x1a or 0x1b or 0x56))
                            return string.IsNullOrEmpty(overridden) && slot != 1 ? ViewXAnimName(weapon, 1) : overridden;
                    }
                }
                else if (!dual && slot is >= 0x4e and <= 0x54)
                    table = baseline.szXAnims;
            }
        }
        string? selected = ReadViewAnim(table, slot);
        if (string.IsNullOrEmpty(selected) && slot != 1 && !(slot is >= 0x4e and <= 0x54))
            return ViewXAnimName(weapon, 1);
        return ViewAnimFallback(selected, table);
    }

    string? ReadViewAnim(uint table, int slot) => table == 0 ? null : StringAt(z_.U32(table + (uint)slot * 4));
    string? ViewAnimFallback(string? name, uint table) => string.IsNullOrEmpty(name) ? ReadViewAnim(table, 1) : name;

    int ViewAttachmentChild(uint weapon, int index)
    {
        var original = AttachmentUniqueOrNull(weapon, index);
        if (index == 0 || original is null || original.childLink == 0) return index;
        uint mask = 0;
        for (int i = 0; i < 3; ++i) mask |= 1u << ((int)T6Bg.Attachment(weapon, i) & 31);
        mask &= ~(1u << (index & 31)) & 0xfffffffe;
        var visited = new HashSet<int>();
        for (int child = original.childLink; child != 0 && visited.Add(child);)
        {
            var candidate = AttachmentUniqueOrNull(weapon, child);
            if (candidate is null) break;
            if (((uint)candidate.combinedAttachmentTypeMask & mask) != 0) return child;
            child = candidate.siblingLink;
        }
        return index;
    }

    bool ViewOverrides(T6WeaponAttachmentUnique unique, int slot) =>
        ((uint)unique.animationOverrides[slot >> 5] & (1u << (slot & 31))) != 0;

    // BG_GetAttachmentAnimationOverride (00875cb0) and FirstRaiseOverride (00875b70).
    string? ViewAnimationOverride(uint weapon, int slot)
    {
        var variant = this.Variant(weapon);
        if (slot == 0x18)
        {
            int priority = 0;
            string? result = "";
            for (int i = 0; i < 3; ++i)
            {
                int attachment = (int)T6Bg.Attachment(weapon, i);
                int child = ViewAttachmentChild(weapon, attachment);
                if (child == 0 || AttachmentUniqueOrNull(weapon, child) is not { } unique || !ViewOverrides(unique, slot)) continue;
                int candidate = AttachmentOrNull(weapon, (uint)attachment)!.firstRaisePriority;
                if (i == 0 || candidate > priority) { priority = candidate; result = ReadViewAnim(unique.szXAnims, slot); }
            }
            return result;
        }
        if (variant.WeapDef!.inventoryType == T6InventoryType.WEAPINVENTORY_ALTMODE &&
            T6BgWeapons.IsAltWeaponAdsOnly(this, weapon) && (slot is 0x1a or 0x1b || slot is >= 0x55 and <= 0x57))
            return ReadViewAnim(variant.szXAnims, slot);
        if (slot is >= 0x3d and <= 0x40 || slot is >= 0x55 and <= 0x57)
            for (int i = 0; i < 3; ++i)
            {
                uint attachment = T6Bg.Attachment(weapon, i);
                if (attachment == 0 || AttachmentOrNull(weapon, attachment)?.attachmentPoint != 1) continue;
                if (AttachmentUniqueOrNull(weapon, ViewAttachmentChild(weapon, (int)attachment)) is { } ads && ViewOverrides(ads, slot))
                    return ReadViewAnim(ads.szXAnims, slot);
                break; // ADS attachment selection is the first matching attachment point, regardless of its mask.
            }
        // The recovered helper's nested fall-through deliberately stops if a preceding child index is zero.
        for (int i = 0; i < 3; ++i)
        {
            int child = ViewAttachmentChild(weapon, (int)T6Bg.Attachment(weapon, i));
            if (child == 0) break;
            if (AttachmentUniqueOrNull(weapon, child) is { } unique && ViewOverrides(unique, slot))
                return ReadViewAnim(unique.szXAnims, slot);
        }
        return ReadViewAnim(AttachmentUniqueOrNull(weapon, 0)!.szXAnims, slot);
    }

    uint RemoveViewAltAttachment(uint weapon)
    {
        int first = (int)T6Bg.Attachment(weapon, 0), second = (int)T6Bg.Attachment(weapon, 1);
        if (first != 0 && AttachmentUniqueOrNull(weapon, first)?.altWeaponIndex == (weapon & 0xff))
        {
            if ((weapon & 0xfc000) == 0) return weapon & 0xffffc0ff;
            uint shifted = ((weapon >> 6 ^ weapon) & 0x3f00) ^ weapon;
            return (weapon & 0x3f00000) != 0 ? (shifted & 0xfc003fff) | ((weapon >> 6) & 0xfc000) : shifted & 0xfff03fff;
        }
        if (second != 0 && AttachmentUniqueOrNull(weapon, second)?.altWeaponIndex == (weapon & 0xff))
            return (weapon & 0x3f00000) != 0 ? ((weapon >> 6) & 0xfc000) | (weapon & 0xfc003fff) : weapon & 0xfff03fff;
        return weapon & 0xfc0fffff;
    }

    public int LastParsedWeaponIndex => registry_.bg_numWeapons;

    public int PlayerAnimTypeSniper => registry_.g_playerAnimTypeIndex_sniper;

    public int PlayerAnimTypeSniperRearclip => registry_.g_playerAnimTypeIndex_sniper_rearclip;

    public IT6AttachmentTable AttachmentTable { get; } = new T6RegistryAttachmentTable();

    public T6WeaponAttachmentUnique? AttachmentUniqueOrNull(uint weaponData, int index)
    {
        T6WeaponVariantDef variant = this.Variant(weaponData);
        if (variant.attachmentUniques == 0)
            return null;
        uint pointer = z_.U32(variant.attachmentUniques + (uint)index * 4);
        if (pointer == 0)
            return null;
        if (!uniques_.TryGetValue(pointer, out var u))
            uniques_[pointer] = u = T6WeaponDataReader.ReadWeaponAttachmentUnique(z_, pointer);
        return u;
    }
}

/// <summary>The plugin's attachment table (BgWeaponAttachments, filled by BG_LoadWeaponAttachmentTable) as the game sees it.</summary>
internal sealed class T6RegistryAttachmentTable : IT6AttachmentTable
{
    static BgWeaponAttachments Table => LuiCodEngine.Current.WeaponAttachments;

    public int Count => Table.s_numWeaponTableAttachments;
    public bool IsValid(int index) => Table.s_weaponTableAttachments[index].isValid;
    public int AttachmentIndex(int index) => Table.s_weaponTableAttachments[index].attachmentIndex;
    public int AttachmentPoint(int index) => Table.s_weaponTableAttachments[index].attachmentPointIndex;
    public ulong Compatible(int index) => Table.s_weaponTableAttachments[index].compatibleAttachments;

    public string? AttachmentName(int attachment)
    {
        if ((uint)attachment >= BgWeaponAttachments.ATTACHMENT_COUNT)
            return null;
        var name = BgWeaponAttachments.s_attachmentNames[attachment];
        int n = Array.IndexOf(name, (byte)0);
        return System.Text.Encoding.Latin1.GetString(name, 0, n < 0 ? name.Length : n);
    }
}

internal static class T6ViewAnimationTableTests
{
    // A standalone zone image exercises the real pointer reader and table construction without mutating retail assets.
    sealed class Fixture
    {
        internal readonly XMemory Memory = new();
        internal readonly T6ZoneWeaponDefs Defs;
        uint text = 0x60000;
        internal Fixture()
        {
            Memory.Map(0x1000, 0x70000, "viewmodel animation regression");
            var registry = new BgWeapons { bg_numWeapons = 2 };
            for (uint i = 1; i <= 2; ++i)
            {
                uint variant = 0x2000 + i * 0x400;
                registry.bg_weaponVariantDefs[i] = variant;
                Memory.W32(variant + 0x8, 0x10000 + i * 0x1000);
                Memory.W32(variant + 0x18, 0x31000);
                Memory.W32(variant + 0x1c, 0x30000);
                Memory.W32(variant + 0x20, i == 1 ? 0x20000u : 0x20400u);
            }
            for (uint i = 0; i <= 4; ++i)
            {
                Memory.W32(0x30000 + i * 4, 0x40000 + i * 0x400);
                Memory.W32(0x31000 + i * 4, 0x50000 + i * 0x100);
                Memory.W32(0x40000 + i * 0x400 + 0xe8, UniqueTable((int)i));
            }
            Defs = new(Memory, registry);
            Name(0x20000, 1, "main_idle"); Name(0x20400, 1, "dual_idle");
            Name(UniqueTable(0), 1, "baseline_idle");
        }
        internal static uint UniqueTable(int i) => 0x21000 + (uint)i * 0x200;
        internal void Name(uint table, int slot, string value)
        {
            byte[] bytes = System.Text.Encoding.ASCII.GetBytes(value + '\0');
            bytes.CopyTo(Memory.Span(text, bytes.Length));
            Memory.W32(table + (uint)slot * 4, text);
            text += (uint)bytes.Length;
        }
        internal T6WeaponAttachmentUnique Unique(int i) => Defs.AttachmentUniqueOrNull(1, i)!;
        internal void Override(int i, int slot, string name)
        {
            Unique(i).animationOverrides[slot >> 5] |= 1 << (slot & 31);
            Name(UniqueTable(i), slot, name);
        }
    }

    [HudSuite("viewmodel-table")]
    static void Run(T6HudRig rig)
    {
        var f = new Fixture();
        uint weapon = 1u | (1u << 8) | (2u << 14);
        f.Name(0x20000, 16, "main_reload");
        f.Override(1, 16, "attachment_reload");
        rig.CheckEqual(f.Defs.XAnimName(weapon, 16), "main_reload", "simulation retains original reload table");
        rig.CheckEqual(f.Defs.ViewXAnimName(weapon, 16), "attachment_reload", "viewmodel uses selected attachment reload");
        f.Unique(1).childLink = 3;
        f.Unique(3).combinedAttachmentTypeMask = 1 << 2;
        f.Override(3, 16, "combined_reload");
        rig.CheckEqual(f.Defs.ViewXAnimName(weapon, 16), "combined_reload", "combined attachment child supplies reload");
        f.Override(2, 0x55, "scope_ads"); f.Override(1, 0x55, "first_ads");
        f.Defs.AttachmentOrNull(weapon, 2)!.attachmentPoint = 1;
        rig.CheckEqual(f.Defs.ViewXAnimName(weapon, 0x55), "scope_ads", "ADS attachment point precedes ordinary attachment order");
        f.Unique(1).childLink = 0;
        f.Override(1, 24, "first_raise"); f.Override(2, 24, "second_raise");
        f.Defs.AttachmentOrNull(weapon, 1)!.firstRaisePriority = 2;
        f.Defs.AttachmentOrNull(weapon, 2)!.firstRaisePriority = 5;
        rig.CheckEqual(f.Defs.ViewXAnimName(weapon, 24), "second_raise", "highest first-raise priority wins");
        f.Defs.AttachmentOrNull(weapon, 2)!.firstRaisePriority = 2;
        rig.CheckEqual(f.Defs.ViewXAnimName(weapon, 24), "first_raise", "first-raise equal priorities preserve first attachment");
        f.Override(1, 1, "attachment_idle");
        rig.CheckEqual(f.Defs.ViewXAnimName(weapon, 7), "attachment_idle", "empty main slot falls back to resolved attachment idle");
        f.Defs.Variant(1).bIgnoreAttachments = true;
        rig.CheckEqual(f.Defs.ViewXAnimName(weapon, 16), "main_reload", "ignore attachments preserves original view animation");
        f.Defs.Def(1).bDualWield = true;
        f.Defs.Def(1).dualWieldWeaponIndex = 2;
        f.Name(0x20000, 0x4e, "wrong_right_fire"); f.Name(0x20400, 0x4e, "left_fire");
        rig.CheckEqual(f.Defs.ViewXAnimName(weapon, 0x4e), "left_fire", "left firing clip comes from dual weapon table");
        rig.CheckEqual(f.Defs.ViewXAnimName(weapon, 0x4f), "dual_idle", "empty left slot falls back within dual table");
        rig.Check(f.Defs.ViewXAnimName(weapon, 0) is null && f.Defs.ViewXAnimName(weapon, 88) is null, "blend root and out-of-range slots are not leaf files");
    }
}

internal static class T6LiveScopedViewDvars
{
    internal static void Refresh(T6ViewDvars d)
    {
        if (T6.Content.T6ContentPlugin.LiveSession is not { } session) return;
        var vars = session.Client.ClientDvars;
        static System.Numerics.Vector2 Vec(T6.Content.LuiCod.Dvars vars, string name)
        {
            var value = T6.Content.LuiCod.Dvars.Dvar_GetVec2(vars.Dvar_FindVar(name));
            return new(value.X, value.Y);
        }
        float Float(string name) => T6.Content.LuiCod.Dvars.Dvar_GetFloat(vars.Dvar_FindVar(name));
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("T6_VIEW_DVARS")) &&
            vars.Dvar_FindVar("cg_fov_default") is { } fovDefault)
        {
            float fov = T6.Content.LuiCod.Dvars.Dvar_GetFloat(fovDefault);
            if (float.IsFinite(fov) && fov >= 10.0f)
                d.CgFov = fov;
        }
        d.BgAqs = T6.Content.LuiCod.Dvars.Dvar_GetBool(vars.Dvar_FindVar("bg_aqs"));
        d.BgAqsStyle = T6.Content.LuiCod.Dvars.Dvar_GetInt(vars.Dvar_FindVar("bg_aqsStyle"));
        d.ClPaused = T6.Content.LuiCod.Dvars.Dvar_GetInt(vars.Dvar_FindVar("cl_paused"));
        d.BgWeaponBobLag = Float("bg_weaponBobLag");
        d.BgWeaponBobAmplitudeBaseLaser = Float("bg_weaponBobAmplitudeBaseLaser");
        d.BgWeaponBobAmplitudeRoll = Float("bg_weaponBobAmplitudeRoll");
        d.BgWeaponBobAmplitudeRollLaser = Float("bg_weaponBobAmplitudeRollLaser");
        d.BgWeaponBobMax = Float("bg_weaponBobMax");
        d.BgWeaponBobAmplitudeSwimming = Vec(vars, "bg_weaponBobAmplitudeSwimming");
        d.BgWeaponBobAmplitudeDtp = Vec(vars, "bg_weaponBobAmplitudeDtp");
        d.BgWeaponBobAmplitudeProne = Vec(vars, "bg_weaponBobAmplitudeProne");
        d.BgWeaponBobAmplitudeDucked = Vec(vars, "bg_weaponBobAmplitudeDucked");
        d.BgWeaponBobAmplitudeStanding = Vec(vars, "bg_weaponBobAmplitudeStanding");
        d.BgWeaponBobAmplitudeSprinting = Vec(vars, "bg_weaponBobAmplitudeSprinting");
    }
}
