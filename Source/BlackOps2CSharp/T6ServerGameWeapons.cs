using System.Text;
using T6.Content.Gsc;
using T6.Content.Loader;
using T6.Content.LuiCod;
using WD = T6.Content.Loader.L.WeaponDef;
using WV = T6.Content.Loader.L.WeaponVariantDef;

namespace T6.Game;

// ============================================================================
// The server game's weapon registration (milestone G5a, docs: projects/BlackOps2CSharp/Docs/T6WeaponPort.md): G_SetupWeaponDef,
// the registering callback G_RegisterWeapon, the lookup the scripts reach (G_GetWeaponForName_Internal),
// SaveRegisteredWeapons and the weapon item builtins. The weapon registry itself (bg_weaponVariantDefs, the name
// table, the ammo / clip pools, the weapon table) is the bgame's, transcribed in the plugin (LuiCod/BgWeapons*.cs):
// the listen server's game and cgame share one registry in t6mp, so the game uses the client's. The addresses are
// t6mp's; the server numbers in the banners are the dedicated server's equivalents.
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>The bgame weapon registry (bg_weaponVariantDefs and its tables; one per process, as in retail).</summary>
    public BgWeapons WeaponRegistry => LuiCodEngine.Current.Weapons;

    T6ZoneWeaponDefs? weaponDefs_;

    /// <summary>
    /// bg_weaponVariantDefs read through the generated data classes: the accessor the shared weapon code (T6Bg*,
    /// the PM_Weapon state machine) and the weapon builtins take. Bound to the registry on first use.
    /// </summary>
    public IT6WeaponDefs WeaponDefs => weaponDefs_ ??= new T6ZoneWeaponDefs(Database.Memory, WeaponRegistry);

    /// <summary>itemRegistered[256] (t6mp 021ea230): the weapons G_RegisterWeapon met, for SaveRegisteredItems.</summary>
    readonly int[] itemRegistered_ = new int[256];

    // ===== t6mp 00570370: G_SetupWeaponDef (server 0062d2e0) =====
    // Only while no weapon is registered (bg_numWeapons, 0326e990, is 0): weaponInfoSource = 1 (0043f170), itemRegistered
    // cleared with entry 0 set (0063e7b0: memset 0x400), BG_ClearWeaponDef (00707820), the default weapon through
    // BG_GetWeaponForFullName("defaultweapon_mp", G_GetWeaponForName_Internal) and the weapon table
    // BG_LoadWeaponTable("_mp", G_RegisterWeapon). (t6mp always passes "_mp": the dedicated server picks "_zm" for a
    // zombies session; a zombies game takes this seam.)
    void G_SetupWeaponDef()
    {
        var registry = WeaponRegistry;
        if (registry.bg_numWeapons != 0)
            return;
        registry.weaponInfoSource = 1;                                          // 0043f170(1): BgWeapons.weaponInfoSource (025e4634)
        Array.Clear(itemRegistered_);
        itemRegistered_[0] = 1;
        registry.BG_ClearWeaponDef();
        registry.BG_GetWeaponForFullName("defaultweapon_mp", G_GetWeaponForName_Internal);
        registry.BG_LoadWeaponTable(T6ClientWeaponRegistry.WeaponTableSuffix(SessionModeStateForPmove), G_RegisterWeapon, G_ExitAfterConnectPaths());   // "_mp" (the one rule a remote client's CG_SetupWeaponDef shares)
    }

    // ===== t6mp 00420510: G_GetWeaponForName_Internal (server 0062d390) =====
    // While the level initializes: BG_GetWeaponForName(name, G_RegisterWeapon) (004b4270: loads and registers it);
    // afterwards: BG_FindWeaponForName (005d8250), the registered weapons only.
    uint G_GetWeaponForName_Internal(byte[] name)
    {
        int length = Array.IndexOf(name, (byte)0);
        var span = name.AsSpan(0, length < 0 ? name.Length : length);
        return level_initializing != 0
            ? WeaponRegistry.BG_GetWeaponForName(span, G_RegisterWeapon)
            : (uint)WeaponRegistry.FindWeaponForName(span);
    }

    /// <summary>The weapon a script names (a full name with attachments) as G_GetWeaponForName: 0 when unknown.</summary>
    internal uint G_GetWeaponForFullName(string name) => WeaponRegistry.BG_GetWeaponForFullName(name, G_GetWeaponForName_Internal);

    // ===== t6mp 005c8850: G_RegisterWeapon (server 0059bc10) =====
    // itemRegistered[weapon] = 1; level.bRegisterItems (02367dd0) and level.registerWeapons (02367dcc) = 1. Then, for
    // the weapon's WeaponDef: a use hint string (+0x8bc) is entered in the hint string table (G_HintStringIndex 006aa830
    // into iUseHintStringIndex +0x8c4) and so is the drop hint string (+0x8c0 into +0x8c8) -- a full table (0x60) is
    // Com_Error ERR_DROP "Too many different hintstring values on weapons. Max allowed is %i different strings"; the
    // world model (worldModel[0], +0x394) gets a model index (G_ModelIndex 0051e6b0) and, when that model is the
    // default stub, DB_ReplaceXAsset is retail's recovery (6967f0 with "defaultweapon"): not ported, a loud trap;
    // projectileModel (+0x6e8), worldModel[1], additionalMeleeModel (+0x3a4) and worldClipModel (+0x398) get model
    // indices when set; then the fire (+0x900), reload (+0x908) and melee impact (+0x904) rumbles, when set, get rumble
    // indices (G_RumbleIndex 00444ba0).
    void G_RegisterWeapon(uint weapon)
    {
        var registry = WeaponRegistry;
        itemRegistered_[weapon] = 1;
        LevelI32(GL.level_locals_t.bRegisterItems) = 1;
        LevelI32(GL.level_locals_t.registerWeapons) = 1;
        var z = Database.Memory;
        uint def = z.U32(registry.bg_weaponVariantDefs[weapon] + WV.weapDef);
        RegisterHintString(z, def + WD.szUseHintString, def + WD.iUseHintStringIndex);
        RegisterHintString(z, def + WD.dropHintString, def + WD.dropHintStringIndex);
        uint worldModels = z.U32(def + WD.worldModel);
        uint world0 = z.U32(worldModels);
        if (world0 != 0)
        {
            string modelName = ZoneString(z.U32(world0));
            G_ModelIndex(modelName);
            if (Database.IsDefault(XAssetType.XModel, modelName))
                throw Trap(0x006967f0, $"G_RegisterWeapon: the world model '{modelName}' of weapon {weapon} is a default stub (DB_ReplaceXAsset with \"defaultweapon\" is not ported)");
        }
        RegisterModel(z, z.U32(def + WD.projectileModel));
        RegisterModel(z, z.U32(worldModels + 4));
        RegisterModel(z, z.U32(def + WD.additionalMeleeModel));
        RegisterModel(z, z.U32(def + WD.worldClipModel));
        RegisterRumble(z, z.U32(def + WD.fireRumble));
        RegisterRumble(z, z.U32(def + WD.reloadRumble));
        RegisterRumble(z, z.U32(def + WD.meleeImpactRumble));
    }

    void RegisterHintString(XMemory z, uint stringField, uint indexField)
    {
        uint pointer = z.U32(stringField);
        if (pointer == 0 || z.U8(pointer) == 0)
            return;
        if (!G_HintStringIndex(ZoneString(pointer), out int index))
            throw Com_Error(1, "\x15Too many different hintstring values on weapons. Max allowed is 96 different strings");
        z.W32(indexField, (uint)index);
    }

    void RegisterModel(XMemory z, uint xmodel)
    {
        if (xmodel != 0)
            G_ModelIndex(ZoneString(z.U32(xmodel)));
    }

    void RegisterRumble(XMemory z, uint pointer)
    {
        if (pointer != 0 && z.U8(pointer) != 0)
            G_RumbleIndex(ZoneString(pointer));
    }

    string ZoneString(uint pointer)
    {
        var tail = Database.Memory.Tail(pointer);
        int n = tail.IndexOf((byte)0);
        return Encoding.Latin1.GetString(n < 0 ? tail : tail[..n]);
    }

    // ===== t6mp 00413dc0: SaveRegisteredWeapons (server 0059b800) =====
    // level.registerWeapons = 0; the weapon configstrings 0x92a.. (0x100 of them) get "%i %s" (the weapon index and its
    // internal name), or "%i %s %i" with the variant count, for every registered weapon 1..bg_numWeapons whose
    // variant count is not negative (a variant of another weapon); more than 0x100 is Com_Error ERR_DROP
    // "SaveRegisteredWeapons: Too many weapon configstrings.  Max is %i.\n". (The dedicated server then calls
    // CG_SetupWeaponDef; t6mp's cgame shares the registry and reads it on its own.)
    void SaveRegisteredWeapons()
    {
        LevelI32(GL.level_locals_t.registerWeapons) = 0;
        var registry = WeaponRegistry;
        var defs = WeaponDefs;
        int configstring = 0x92a;
        for (uint weapon = 1; weapon < (uint)(registry.bg_numWeapons + 1); ++weapon)
        {
            var variant = defs.Variant(weapon);
            int count = variant.iVariantCount;
            if (count < 0)
                continue;
            if (configstring - 0x92a >= 0x100)
                throw Com_Error(1, "SaveRegisteredWeapons: Too many weapon configstrings.  Max is 256.\n");
            string name = variant.szInternalName ?? "";
            SV_SetConfigstring(configstring, count == 0 ? $"{weapon} {name}" : $"{weapon} {name} {count}");
            ++configstring;
        }
    }

    // ---- the weapon builtins (registered by RegisterServerBuiltins; GscNatives, t6mp handler addresses) ----

    void RegisterWeaponBuiltins()
    {
        RegisterWeaponQueryBuiltins();
        Method(0x0056cea0, (g, e) => g.GScr_GetWeaponMuzzlePoint(e));                           // getweaponmuzzlepoint (GWeaponFire.cs)
        RegisterPlayerWeaponBuiltins();
        RegisterDroppedItemBuiltins();
        RegisterPlayerWeaponBuiltins2();
        RegisterPlayerWeaponBuiltins3();   // G5a
        RegisterWeaponAttachmentsBuiltin();   // G5a
        RegisterWeaponDamageBuiltins();   // G5a
        RegisterWeaponTableQueryBuiltins();   // G5a
        RegisterTdmWeaponBuiltinsA();   // G5a
        // 0084f4d0 precacheitem(name) (server Scr_PrecacheItem 005dbdb0): only while the level initializes ("precacheItem
        // must be called before any wait statements in the gametype or level script\n"); the full name through
        // BG_GetWeaponForFullName(name, G_GetWeaponForName_Internal) (00424bb0: registers the weapon and its
        // attachments' variant); a result without a weapon index is the script error "unknown weapon '%s'" (t6mp
        // Scr_ParamError 00645aa0 on parameter 0).
        Fn(0x0084f4d0, g =>
        {
            g.PrecacheAllowed("precacheItem");
            string name = g.ParamString(0);
            uint weapon = g.G_GetWeaponForFullName(name);
            if (weapon == 0 || (weapon & 0xff) == 0)
                GscVm.Scr_ParamError(g.inst, 0, $"unknown weapon '{name}'");
        });
    }
}
