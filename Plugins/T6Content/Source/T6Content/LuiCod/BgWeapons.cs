using T6.Content.Hks;
using T6.Content.Loader;
using WD = T6.Content.Loader.L.WeaponDef;
using WV = T6.Content.Loader.L.WeaponVariantDef;
using WA = T6.Content.Loader.L.WeaponAttachment;
using WU = T6.Content.Loader.L.WeaponAttachmentUnique;

namespace T6.Content.LuiCod;

// ============================================================================
// bg_weapons_def / bg_weapons_ammo as t6mp runs them: the weapon registry (bg_weaponVariantDefs, the name-hash table,
// the ammo / clip / shared-ammo-cap pools) that BG_GetWeaponForName fills by loading WeaponVariantDef assets from the
// database, transcribed from the decrypted t6mp image (an address banner above every function). Names from the
// recovered bg_weapons_def.obj / bg_weapons_ammo.obj (Game/Shared/Modules, the dedicated server's build: other
// addresses and, for the clip setup, another calling convention; t6mp decides).
//
// Globals (t6mp .bss): bg_weaponVariantDefs 0326dd88 (256), the {hash, index} name table 0326e188 (256 x 8) and its
// sorted flag 0326e998, bg_numWeapons 0326e990, 0326e988 / 0326e98c (the table-loaded counts BG_ShutdownWeaponDefFiles
// clears), the ammo pool 0326b558 (256 variants) / count 0326b154, the clip pool 0326b958 (256 variants) / count
// 0326b150, the shared-ammo-cap list 0326b158 (256 weapon defs) / count 0326bd58.
//
// The front end: nothing clears the registry before a game (BG_ClearWeaponDef 00707820, which installs the default
// weapon at index 0, is called only by the game / cgame weapon loader 00570370, from G_InitGame 006a21a0 and CG_Init
// 0040dfc0), so on a fresh boot index 0 is NULL and the tables are the .bss zeros; the CAC menus register weapons as
// they ask for them (Engine.GetMaxAmmoForItem). Registration writes the indices into the zone's asset structs (the
// retail zone memory is plain process memory).
//
// Not transcribed (loud traps): the raw-file weapon loader (fs_game set: 00950270), the "could not find ..." prints of
// a missing referenced weapon and the shared-ammo-cap mismatch print (they format the weapon with BG_GetWeaponName
// 00458190, whose attachment-name helper 004cbe90 is not ported), BG_ClearWeaponDef.
// ============================================================================

internal sealed partial class LuiCodEngine
{
    /// <summary>The bgame weapon registry (bg_weaponVariantDefs and its tables).</summary>
    public readonly BgWeapons Weapons = new();
}

internal sealed partial class BgWeapons
{
    public const int MAX_WEAPONS = 0x100;

    public readonly uint[] bg_weaponVariantDefs = new uint[MAX_WEAPONS];   // 0326dd88
    public int bg_numWeapons;                                               // 0326e990
    public int bg_numWeaponsLoadedFromTable_desc;                           // 0326e988
    public int bg_lastTableWeapon_desc;                                     // 0326e98c

    /// <summary>The name table {int hash, int index} x 256 (0326e188), qsorted lazily by hash.</summary>
    readonly byte[] bg_weaponNameHashTable = new byte[MAX_WEAPONS * 8];
    bool bg_weaponNameHashTableSorted;                                      // 0326e998

    public readonly uint[] bg_ammoPool = new uint[0x100];                   // 0326b558 (WeaponVariantDef *)
    public int bg_numAmmoTypes;                                             // 0326b154
    public readonly uint[] bg_clipPool = new uint[0x100];                   // 0326b958 (WeaponVariantDef *)
    public int bg_numWeapClips;                                             // 0326b150
    public readonly uint[] bg_sharedAmmoCaps = new uint[0x100];             // 0326b158 (WeaponDef *)
    public int bg_numSharedAmmoCaps;                                        // 0326bd58

    static XAssetDatabase Db =>
        (LuiCodEngine.Current.Assets ?? throw new InvalidOperationException("LuiCodEngine.Assets is not set")).Database;

    static XMemory Z => Db.Memory;

    /// <summary>The NUL-terminated zone string at a pointer (NULL: a loud trap at the reader's address).</summary>
    static ReadOnlySpan<byte> ZStr(uint address, uint reader)
    {
        if (address == 0)
            throw new HksTrapException(reader, "a NULL weapon string (retail dereferences it)");
        var tail = Z.Tail(address);
        int n = tail.IndexOf((byte)0);
        return n < 0 ? tail : tail[..n];
    }

    static bool ZStrEmpty(uint address, uint reader) => ZStr(address, reader).Length == 0;

    // The inline strcmp of the pool searches (byte compare up to the NUL): 0 when equal.
    static bool ZStrEqual(uint a, uint b, uint reader) => ZStr(a, reader).SequenceEqual(ZStr(b, reader));

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0040b960: BG_GetWeaponVariantDef(weapon): bg_weaponVariantDefs[weapon & 0xff].
    // ---------------------------------------------------------------------------------------------------------------
    public uint BG_GetWeaponVariantDef(uint weapon) => bg_weaponVariantDefs[weapon & 0xff];

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 005846f0: BG_GetWeaponDef(weapon): bg_weaponVariantDefs[weapon & 0xff]->weapDef (+8). A NULL variant (index
    // 0 before BG_ClearWeaponDef, an unregistered index) faults in retail: a loud trap.
    // ---------------------------------------------------------------------------------------------------------------
    public uint BG_GetWeaponDef(uint weapon)
    {
        uint variant = bg_weaponVariantDefs[weapon & 0xff];
        if (variant == 0)
            throw new HksTrapException(0x005846f9, $"BG_GetWeaponDef: bg_weaponVariantDefs[{weapon & 0xff}] is NULL (retail reads NULL->weapDef)");
        return Z.U32(variant + WV.weapDef);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 004a80b0: BG_GetWeaponAttachments_desc(weapon, attachments[3]): the variant's attachments (+0x18, a pointer
    // array) at the 6-bit fields of weapon bits 8, 14 and 20; a zero field is NULL.
    // ---------------------------------------------------------------------------------------------------------------
    internal uint[] BG_GetWeaponAttachments_desc(uint weapon)
    {
        uint variant = BG_GetWeaponVariantDef(weapon);
        var result = new uint[3];
        int[] shifts = [8, 14, 20];
        for (int i = 0; i < 3; ++i)
        {
            uint field = (weapon >> shifts[i]) & 0x3f;
            result[i] = field == 0 ? 0 : Z.U32(Z.U32(variant + WV.attachments) + field * 4);
        }
        return result;
    }

    // BG_GetWeaponAttachmentUniques (008756a0): leading holes inherit unique zero;
    // the third selected field retains NULL, matching the retail leading-list walk.
    internal uint BG_GetDpadIcon(uint weapon, out int ratio)
    {
        uint variant = BG_GetWeaponVariantDef(weapon);
        uint uniques = Z.U32(variant + WV.attachmentUniques);
        uint first = Z.U32(uniques);
        uint icon = Z.U32(variant + WV.dpadIcon);
        ratio = Z.I32(variant + WV.dpadIconRatio);
        if (first == 0)
            return icon;
        uint[] selected = new uint[3];
        uint third = (weapon >> 20) & 63;
        if (third != 0)
        {
            selected[0] = selected[1] = first;
            selected[2] = Z.U32(uniques + third * 4);
        }
        uint second = (weapon >> 14) & 63;
        if (second != 0)
        {
            selected[0] = first;
            selected[1] = Z.U32(uniques + second * 4);
            if (selected[1] == 0) selected[1] = first;
        }
        uint primary = (weapon >> 8) & 63;
        if (primary != 0)
        {
            selected[0] = Z.U32(uniques + primary * 4);
            if (selected[0] == 0) selected[0] = first;
        }
        foreach (uint unique in selected)
        {
            if (unique == 0) break;
            uint alt = Z.U32(unique + WU.altWeaponIndex);
            if (alt == 0 || icon != 0) continue;
            uint alternate = BG_GetWeaponVariantDef(alt);
            ratio = Z.I32(alternate + WV.dpadIconRatio);
            return Z.U32(alternate + WV.dpadIcon);
        }
        return icon;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 005bfa30: BG_WeaponHasSharedAmmo_desc(weapon): no weapon (0 or a zero low byte) -> 0; weapDef->sharedAmmo
    // (+0x630) -> 1; the variant's bIgnoreAttachments (+0x1d8) -> 0; else any of the weapon's attachments (004a80b0,
    // up to the first NULL) with sharedAmmo (+0x32).
    // ---------------------------------------------------------------------------------------------------------------
    bool BG_WeaponHasSharedAmmo_desc(uint weapon)
    {
        if (weapon == 0 || (weapon & 0xff) == 0)
            return false;
        if (Z.U8(BG_GetWeaponDef(weapon) + WD.sharedAmmo) != 0)
            return true;
        if (Z.U8(BG_GetWeaponVariantDef(weapon) + WV.bIgnoreAttachments) != 0)
            return false;
        foreach (uint attachment in BG_GetWeaponAttachments_desc(weapon))
        {
            if (attachment == 0)
                return false;
            if (Z.U8(attachment + WA.sharedAmmo) != 0)
                return true;
        }
        return false;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 006625b0: BG_WeaponHasDualWield_desc(weapon): no weapon -> 0; weapDef->bDualWield (+0x64f) -> 1; else any of
    // the weapon's attachments (004a80b0, up to the first NULL) with bDualWield (+0x31).
    // ---------------------------------------------------------------------------------------------------------------
    bool BG_WeaponHasDualWield_desc(uint weapon)
    {
        if (weapon == 0 || (weapon & 0xff) == 0)
            return false;
        if (Z.U8(BG_GetWeaponDef(weapon) + WD.bDualWield) != 0)
            return true;
        foreach (uint attachment in BG_GetWeaponAttachments_desc(weapon))
        {
            if (attachment == 0)
                return false;
            if (Z.U8(attachment + WA.bDualWield) != 0)
                return true;
        }
        return false;
    }

    // t6mp 00955bb0: the name table's comparator: the first dwords (the hashes), signed: 1 / 0 / -1.
    int CompareHashEntries(int a, int b)
    {
        int ha = BitConverter.ToInt32(bg_weaponNameHashTable, a);
        int hb = BitConverter.ToInt32(bg_weaponNameHashTable, b);
        return ha > hb ? 1 : ha >= hb ? 0 : -1;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 005d8250: BG_FindWeaponForName(name): NULL -> 0. key = Com_HashString(name, 0) (005baac0); unless sorted
    // (0326e998), qsort (00a730f0) the table's bg_numWeapons + 1 entries by 00955bb0 and mark it sorted; bsearch
    // (00a7ca5f, the LIBCMT body: the middle at half or half - 1 by num's parity) for the key -> the entry's index low
    // byte, else 0.
    // ---------------------------------------------------------------------------------------------------------------
    int BG_FindWeaponForName(ReadOnlySpan<byte> name)
    {
        int key = BgParse.HashLower(name, false);
        int num = bg_numWeapons + 1;
        if (!bg_weaponNameHashTableSorted)
        {
            BgParse.qsort(bg_weaponNameHashTable, 0, num, 8, CompareHashEntries);
            bg_weaponNameHashTableSorted = true;
        }
        int lo = 0, hi = (num - 1) * 8;
        while (lo <= hi)
        {
            int half = num / 2;
            if (half != 0)
            {
                int odd = num & 1;
                int mid = lo + (odd != 0 ? half : half - 1) * 8;
                int h = BitConverter.ToInt32(bg_weaponNameHashTable, mid);
                int result = key > h ? 1 : key >= h ? 0 : -1;
                if (result == 0)
                    return bg_weaponNameHashTable[mid + 4];
                if (result < 0)
                {
                    hi = mid - 8;
                    num = odd != 0 ? half : half - 1;
                }
                else
                {
                    lo = mid + 8;
                    num = half;
                }
            }
            else
            {
                if (num != 0 && BitConverter.ToInt32(bg_weaponNameHashTable, lo) == key)
                    return bg_weaponNameHashTable[lo + 4];
                return 0;
            }
        }
        return 0;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 005811d0 (thiscall, the entry in ECX): the name-table entry of weapon: index = weapon; hash = the
    // variant's szInternalName hashed with the tolower loop (5381, * 33), 0 for a NULL name.
    // ---------------------------------------------------------------------------------------------------------------
    void BG_SetWeaponNameHashEntry_desc(int entry, int weapon)
    {
        BitConverter.TryWriteBytes(bg_weaponNameHashTable.AsSpan(entry * 8 + 4), weapon);
        uint name = Z.U32(bg_weaponVariantDefs[weapon]);
        int hash = name == 0 ? 0 : BgParse.HashLower(ZStr(name, 0x005811f1), false);
        BitConverter.TryWriteBytes(bg_weaponNameHashTable.AsSpan(entry * 8), hash);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0045bbc0: DB_IsXAssetDefault(type, name): the entry (DB hash 007fc400, I_stricmp of the names) not found
    // -> 1; else its zone index (+8) == 0.
    // ---------------------------------------------------------------------------------------------------------------
    static bool DB_IsXAssetDefault(XAssetType type, string name)
    {
        var entry = Db.Find(type, name);
        return entry == null || entry.ZoneIndex == 0;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00633180: BG_LoadWeaponVariantDef(name): fs_game (029f0bc0) empty -> BG_LoadWeaponVariantDef_FastFile
    // (009502e0: "" -> NULL; DB_FindXAssetHeader(ASSET_TYPE_WEAPON 0x19, name, 1, -1) (0060b610), which creates the
    // default stub for a missing name); else BG_LoadWeaponVariantDef_LoadObj (00950270, the weapons/mp raw files):
    // a loud trap.
    // ---------------------------------------------------------------------------------------------------------------
    static uint BG_LoadWeaponVariantDef(ReadOnlySpan<byte> name)
    {
        if (!FsGameEmpty())
            throw new HksTrapException(0x00950270, "BG_LoadWeaponVariantDef_LoadObj (fs_game set: the raw weapon files) is not transcribed");
        if (name.Length == 0)
            return 0;
        return Db.FindXAssetHeader(XAssetType.Weapon, System.Text.Encoding.Latin1.GetString(name));
    }

    static bool FsGameEmpty()
    {
        var fsGame = Dvars.Current.Dvar_FindVar("fs_game"u8)
            ?? throw new HksTrapException(0x00633180, "fs_game is not registered");
        return Dvars.Dvar_GetString(fsGame).Length == 0;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 004b4270: BG_GetWeaponForName(name, regWeap): NULL, "" or "none" (I_stricmp 005b9a00) -> 0.
    // BG_FindWeaponForName (005d8250) -> its index when nonzero. Else variant = BG_LoadWeaponVariantDef (00633180);
    // NULL -> 0; with fs_game empty a default asset (DB_IsXAssetDefault(0x19, name) 0045bbc0) -> 0; else
    // BG_SetupWeaponVariantDef(variant, regWeap) (00955c70), its low byte.
    // ---------------------------------------------------------------------------------------------------------------
    public uint BG_GetWeaponForName(ReadOnlySpan<byte> name, Action<uint>? regWeap)
    {
        if (name.Length == 0 || name[0] == 0 || BgParse.I_stricmp(name, "none"u8) == 0)
            return 0;
        int found = BG_FindWeaponForName(name);
        if ((byte)found != 0)
            return (uint)found;
        uint variant = BG_LoadWeaponVariantDef(name);
        if (variant == 0)
            return 0;
        if (FsGameEmpty() && DB_IsXAssetDefault(XAssetType.Weapon, System.Text.Encoding.Latin1.GetString(name)))
            return 0;
        return BG_SetupWeaponVariantDef(variant, regWeap) & 0xff;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00955c70: BG_SetupWeaponVariantDef(variant, regWeap (EDI)): bg_numWeapons++; weapon = its low byte;
    // bg_weaponVariantDefs[weapon] = variant; the name-table entry (005811d0) and the sorted flag cleared; then
    // BG_SetupWeaponAlts (009558e0), BG_SetupDualWieldAlts (00955980), BG_SetUpAmmoForWeapon (004c8f50),
    // BG_SetupWeaponMountedVersions (00955a30); regWeap(weapon) when given. Returns weapon.
    // ---------------------------------------------------------------------------------------------------------------
    uint BG_SetupWeaponVariantDef(uint variant, Action<uint>? regWeap)
    {
        int n = bg_numWeapons + 1;
        int weapon = n & 0xff;
        bg_numWeapons = n;
        if (n >= MAX_WEAPONS)
            throw new HksTrapException(0x00955c7b, $"BG_SetupWeaponVariantDef: weapon {n} wraps bg_weaponVariantDefs (256 entries)");
        bg_weaponVariantDefs[weapon] = variant;
        BG_SetWeaponNameHashEntry_desc(weapon, weapon);
        bg_weaponNameHashTableSorted = false;
        BG_SetupWeaponAlts((uint)weapon, regWeap);
        BG_SetupDualWieldAlts((uint)weapon, regWeap);
        BG_SetUpAmmoForWeapon((uint)weapon);
        BG_SetupWeaponMountedVersions((uint)weapon, regWeap);
        regWeap?.Invoke((uint)weapon);
        return (uint)weapon;
    }

    static HksTrapException MissingWeaponPrint(uint address, string what) =>
        new(address, what + ": the \"could not find\" print (BG_GetWeaponName 00458190) is not transcribed");

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 009558e0: BG_SetupWeaponAlts(weapon, regWeap): variant->altWeaponIndex (+0x1d0) = 0; unless weapDef->
    // inventoryType (+0x2c) is 3, BG_SetupAttachmentAlts (009556e0). A non-empty szAltWeaponName (+0x10):
    // alt = BG_GetWeaponForName(name, regWeap); a zero low byte prints "could not find altWeapon" (a loud trap here);
    // altWeaponIndex = alt's low byte.
    // ---------------------------------------------------------------------------------------------------------------
    void BG_SetupWeaponAlts(uint weapon, Action<uint>? regWeap)
    {
        uint variant = bg_weaponVariantDefs[weapon & 0xff];
        uint weapDef = Z.U32(variant + WV.weapDef);
        Z.W32(variant + WV.altWeaponIndex, 0);
        if (Z.I32(weapDef + WD.inventoryType) != 3)
            BG_SetupAttachmentAlts(weapon, regWeap);
        uint name = Z.U32(variant + WV.szAltWeaponName);
        if (ZStrEmpty(name, 0x0095591e))
            return;
        uint alt = BG_GetWeaponForName(ZStr(name, 0x00955926), regWeap);
        if ((byte)alt == 0)
            throw MissingWeaponPrint(0x0095594a, $"BG_SetupWeaponAlts: altWeapon '{System.Text.Encoding.Latin1.GetString(ZStr(name, 0))}'");
        Z.W32(variant + WV.altWeaponIndex, alt & 0xff);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 009556e0: BG_SetupAttachmentAlts(weapon, regWeap): for each of the variant's 95 attachmentUniques (+0x1c):
    // a unique with a non-empty szAltWeaponName (+0x14): its altWeaponIndex (+0x18) = 0 first; alt =
    // BG_GetWeaponForName(name, regWeap) (a zero low byte prints "could not find altWeapon ... for attachment": a loud
    // trap here); the alt's variant: iVariantCount (+4) = -(weapon & 0xff), attachments / attachmentUniques (+0x18 /
    // +0x1c) = the weapon's, altWeaponIndex (+0x1d0) = weapon & 0xff; the unique's altWeaponIndex = alt & 0xff; for an
    // attachmentType 0xb unique whose alt has a weapDef with a parentWeaponName (+0x40): weapDef->itemIndex (+0x3c) =
    // BG_UnlockablesGetItemIndexFromName(parentWeaponName) (00401cf0).
    // ---------------------------------------------------------------------------------------------------------------
    void BG_SetupAttachmentAlts(uint weapon, Action<uint>? regWeap)
    {
        uint variant = bg_weaponVariantDefs[weapon & 0xff];
        for (uint i = 0; i < 0x17c; i += 4)
        {
            uint unique = Z.U32(Z.U32(variant + WV.attachmentUniques) + i);
            if (unique == 0)
                continue;
            uint name = Z.U32(unique + WU.szAltWeaponName);
            Z.W32(unique + WU.altWeaponIndex, 0);
            if (ZStrEmpty(name, 0x0095571b))
                continue;
            uint alt = BG_GetWeaponForName(ZStr(name, 0x0095572d), regWeap);
            if ((byte)alt == 0)
                throw MissingWeaponPrint(0x00955751, $"BG_SetupAttachmentAlts: altWeapon '{System.Text.Encoding.Latin1.GetString(ZStr(name, 0))}'");
            uint altVariant = bg_weaponVariantDefs[alt & 0xff];
            Z.W32(altVariant + WV.iVariantCount, (uint)-(int)(weapon & 0xff));
            Z.W32(altVariant + WV.attachments, Z.U32(variant + WV.attachments));
            Z.W32(altVariant + WV.attachmentUniques, Z.U32(variant + WV.attachmentUniques));
            Z.W32(altVariant + WV.altWeaponIndex, weapon & 0xff);
            Z.W32(unique + WU.altWeaponIndex, alt & 0xff);
            if (Z.I32(unique + WU.attachmentType) != 0xb)
                continue;
            uint altDef = Z.U32(altVariant + WV.weapDef);
            if (altDef == 0)
                continue;
            uint parent = Z.U32(altDef + WD.parentWeaponName);
            if (parent == 0)
                continue;
            int item = LuiCodEngine.Current.Unlockables.BG_UnlockablesGetItemIndexFromName(ZStr(parent, 0x009557be));
            Z.W32(altDef + WD.itemIndex, (uint)item);
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 009557f0: BG_SetupAttachmentDualWield(weapon, regWeap): for each of the 95 attachmentUniques with a
    // non-empty szDualWieldWeaponName (+0x1c): its dualWieldWeaponIndex (+0x20) = 0 first; dw =
    // BG_GetWeaponForName(name, regWeap) (a zero low byte prints "could not find dualwield ... for attachment": a loud
    // trap here); dw's variant: iVariantCount = -(weapon & 0xff), attachments / attachmentUniques = the weapon's,
    // weapDef->dualWieldWeaponIndex (+0x67c) = weapon & 0xff; the unique's dualWieldWeaponIndex = dw & 0xff.
    // ---------------------------------------------------------------------------------------------------------------
    void BG_SetupAttachmentDualWield(uint weapon, Action<uint>? regWeap)
    {
        uint variant = bg_weaponVariantDefs[weapon & 0xff];
        for (uint i = 0; i < 0x17c; i += 4)
        {
            uint unique = Z.U32(Z.U32(variant + WV.attachmentUniques) + i);
            if (unique == 0)
                continue;
            uint name = Z.U32(unique + WU.szDualWieldWeaponName);
            Z.W32(unique + WU.dualWieldWeaponIndex, 0);
            if (ZStrEmpty(name, 0x00955828))
                continue;
            uint dw = BG_GetWeaponForName(ZStr(name, 0x0095583a), regWeap);
            if ((byte)dw == 0)
                throw MissingWeaponPrint(0x0095585e, $"BG_SetupAttachmentDualWield: dualwield '{System.Text.Encoding.Latin1.GetString(ZStr(name, 0))}'");
            uint dwVariant = bg_weaponVariantDefs[dw & 0xff];
            Z.W32(dwVariant + WV.iVariantCount, (uint)-(int)(weapon & 0xff));
            Z.W32(dwVariant + WV.attachments, Z.U32(variant + WV.attachments));
            Z.W32(dwVariant + WV.attachmentUniques, Z.U32(variant + WV.attachmentUniques));
            Z.W32(Z.U32(dwVariant + WV.weapDef) + WD.dualWieldWeaponIndex, weapon & 0xff);
            Z.W32(unique + WU.dualWieldWeaponIndex, dw & 0xff);
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00955980: BG_SetupDualWieldAlts(weapon, regWeap): BG_SetupAttachmentDualWield (009557f0); then with
    // BG_WeaponHasDualWield (006625b0): weapDef->dualWieldWeaponIndex (+0x67c) = 0; a non-empty szDualWieldWeaponName
    // (+0x678): dw = BG_GetWeaponForName(name, regWeap) (a zero low byte prints "could not find alt Dual Wield
    // Weapon": a loud trap here); dualWieldWeaponIndex = dw & 0xff.
    // ---------------------------------------------------------------------------------------------------------------
    void BG_SetupDualWieldAlts(uint weapon, Action<uint>? regWeap)
    {
        uint weapDef = Z.U32(bg_weaponVariantDefs[weapon & 0xff] + WV.weapDef);
        BG_SetupAttachmentDualWield(weapon, regWeap);
        if (!BG_WeaponHasDualWield_desc(weapon))
            return;
        uint name = Z.U32(weapDef + WD.szDualWieldWeaponName);
        Z.W32(weapDef + WD.dualWieldWeaponIndex, 0);
        if (ZStrEmpty(name, 0x009559c8))
            return;
        uint dw = BG_GetWeaponForName(ZStr(name, 0x009559d0), regWeap);
        if ((byte)dw == 0)
            throw MissingWeaponPrint(0x009559f4, $"BG_SetupDualWieldAlts: alt Dual Wield Weapon '{System.Text.Encoding.Latin1.GetString(ZStr(name, 0))}'");
        Z.W32(weapDef + WD.dualWieldWeaponIndex, dw & 0xff);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00955a30: BG_SetupWeaponMountedVersions(weapon, regWeap): weapDef's stand / crouch / prone mounted indices
    // (+0x1c4 / +0x1c8 / +0x1cc) = 0; for each non-empty mounted weapdef name (+0x1b8 / +0x1bc / +0x1c0): the index =
    // BG_GetWeaponForName(name, regWeap) & 0xff (a zero low byte prints "could not find standingWeapdef" etc.: a loud
    // trap here).
    // ---------------------------------------------------------------------------------------------------------------
    void BG_SetupWeaponMountedVersions(uint weapon, Action<uint>? regWeap)
    {
        uint weapDef = Z.U32(bg_weaponVariantDefs[weapon & 0xff] + WV.weapDef);
        Z.W32(weapDef + WD.standMountedIndex, 0);
        Z.W32(weapDef + WD.crouchMountedIndex, 0);
        Z.W32(weapDef + WD.proneMountedIndex, 0);
        (uint NameAt, uint IndexAt, uint Print, string What)[] mounted =
        [
            ((uint)WD.standMountedWeapdef, (uint)WD.standMountedIndex, 0x00955aa9, "standingWeapdef"),
            ((uint)WD.crouchMountedWeapdef, (uint)WD.crouchMountedIndex, 0x00955b0c, "crouchingWeapdef"),
            ((uint)WD.proneMountedWeapdef, (uint)WD.proneMountedIndex, 0x00955b6f, "proneWeapdef"),
        ];
        foreach (var (nameAt, indexAt, print, what) in mounted)
        {
            uint name = Z.U32(weapDef + nameAt);
            if (ZStrEmpty(name, 0x00955a77))
                continue;
            uint index = BG_GetWeaponForName(ZStr(name, 0x00955a7e), regWeap);
            if ((byte)index == 0)
                throw MissingWeaponPrint(print, $"BG_SetupWeaponMountedVersions: {what} '{System.Text.Encoding.Latin1.GetString(ZStr(name, 0))}'");
            Z.W32(weapDef + indexAt, index & 0xff);
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 004c8f50: BG_SetUpAmmoForWeapon(weapon): with its weapDef and variant, in order
    // BG_SetupWeaponDefAmmoIndexes (004dd430), BG_SetupWeaponAttachmentsAmmoIndexes (004632a0),
    // BG_SetupWeaponDefSharedAmmoIndexes (0045d500), BG_SetupWeaponDefClipIndexes (0066be00),
    // BG_SetupWeaponAttachmentsClipIndexes (00697d80).
    // ---------------------------------------------------------------------------------------------------------------
    void BG_SetUpAmmoForWeapon(uint weapon)
    {
        uint Variant() => bg_weaponVariantDefs[weapon & 0xff];
        uint Def() => Z.U32(Variant() + WV.weapDef);
        BG_SetupWeaponDefAmmoIndexes(weapon, Def(), Variant());
        BG_SetupWeaponAttachmentsAmmoIndexes(weapon, Def(), Variant());
        BG_SetupWeaponDefSharedAmmoIndexes(weapon, Def());
        BG_SetupWeaponDefClipIndexes(weapon, Def(), Variant());
        BG_SetupWeaponAttachmentsClipIndexes(weapon, Def(), Variant());
    }

    static void CheckPool(int count, uint address, string pool)
    {
        if (count >= 0x100)
            throw new HksTrapException(address, $"{pool}: entry {count} runs past the 256-entry pool (retail writes the next global)");
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 004dd430: BG_SetupWeaponDefAmmoIndexes(weapon, weapDef, variant): with shared ammo (005bfa30), the ammo
    // pool's variant whose szAmmoName (+0x200) strcmp's equal -> variant->iAmmoIndex (+0x204) = it. Else a current
    // iAmmoIndex in [0, count) whose pool entry is this variant stays. Else with dual wield (006625b0): dw =
    // BG_GetWeaponForName(weapDef->szDualWieldWeaponName, NULL) (00597c70); a nonzero low byte whose variant's
    // iAmmoIndex is in [0, count) with that pool entry being the dw variant -> this variant's iAmmoIndex = it. Else
    // the pool gets this variant at count (iAmmoIndex = count, count++).
    // ---------------------------------------------------------------------------------------------------------------
    void BG_SetupWeaponDefAmmoIndexes(uint weapon, uint weapDef, uint variant)
    {
        if (BG_WeaponHasSharedAmmo_desc(weapon))
        {
            for (int k = 0; k < bg_numAmmoTypes; ++k)
            {
                if (ZStrEqual(Z.U32(bg_ammoPool[k] + WV.szAmmoName), Z.U32(variant + WV.szAmmoName), 0x004dd470))
                {
                    Z.W32(variant + WV.iAmmoIndex, (uint)k);
                    return;
                }
            }
        }
        int current = Z.I32(variant + WV.iAmmoIndex);
        if (current >= 0 && current < bg_numAmmoTypes && bg_ammoPool[current] == variant)
            return;
        if (BG_WeaponHasDualWield_desc(weapon))
        {
            uint dw = BG_GetWeaponForName(ZStr(Z.U32(weapDef + WD.szDualWieldWeaponName), 0x004dd4d5), null);
            if (dw != 0 && (byte)dw != 0)
            {
                uint dwVariant = BG_GetWeaponVariantDef(dw);
                int dwIndex = Z.I32(dwVariant + WV.iAmmoIndex);
                if (dwIndex >= 0 && dwIndex < bg_numAmmoTypes && bg_ammoPool[dwIndex] == dwVariant)
                {
                    Z.W32(variant + WV.iAmmoIndex, (uint)dwIndex);
                    return;
                }
            }
        }
        CheckPool(bg_numAmmoTypes, 0x004dd527, "BG_SetupWeaponDefAmmoIndexes");
        bg_ammoPool[bg_numAmmoTypes] = variant;
        Z.W32(variant + WV.iAmmoIndex, (uint)bg_numAmmoTypes);
        ++bg_numAmmoTypes;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 004632a0: BG_SetupWeaponAttachmentsAmmoIndexes(weapon, weapDef, variant): nothing for inventoryType 3. For
    // each of the 63 attachment slots with an attachmentUnique (+0x1c) whose attachment (+0x18) has sharedAmmo (+0x32):
    // the ammo pool's variant whose szAmmoName strcmp's the WEAPON variant's -> the unique's iAmmoIndex (+0x154) = it;
    // else a unique iAmmoIndex in [0, count) whose pool entry is the weapon variant stays; else the pool gets the weapon
    // variant at count (the unique's iAmmoIndex = count, count++).
    // ---------------------------------------------------------------------------------------------------------------
    void BG_SetupWeaponAttachmentsAmmoIndexes(uint weapon, uint weapDef, uint variant)
    {
        if (Z.I32(weapDef + WD.inventoryType) == 3)
            return;
        for (uint i = 0; i < 0xfc; i += 4)
        {
            uint unique = Z.U32(Z.U32(variant + WV.attachmentUniques) + i);
            if (unique == 0)
                continue;
            uint attachment = Z.U32(Z.U32(variant + WV.attachments) + i);
            if (attachment == 0)
                throw new HksTrapException(0x004632d7, "BG_SetupWeaponAttachmentsAmmoIndexes: a unique without an attachment (retail dereferences NULL)");
            if (Z.U8(attachment + WA.sharedAmmo) == 0)
                continue;
            bool found = false;
            for (int k = 0; k < bg_numAmmoTypes; ++k)
            {
                if (ZStrEqual(Z.U32(bg_ammoPool[k] + WV.szAmmoName), Z.U32(variant + WV.szAmmoName), 0x00463300))
                {
                    Z.W32(unique + WU.iAmmoIndex, (uint)k);
                    found = true;
                    break;
                }
            }
            if (found)
                continue;
            int current = Z.I32(unique + WU.iAmmoIndex);
            if (current >= 0 && current < bg_numAmmoTypes && bg_ammoPool[current] == variant)
                continue;
            CheckPool(bg_numAmmoTypes, 0x0046334d, "BG_SetupWeaponAttachmentsAmmoIndexes");
            bg_ammoPool[bg_numAmmoTypes] = variant;
            Z.W32(unique + WU.iAmmoIndex, (uint)bg_numAmmoTypes);
            ++bg_numAmmoTypes;
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0045d500: BG_SetupWeaponDefSharedAmmoIndexes(weapon, weapDef): iSharedAmmoCapIndex (+0x3d8) = -1; an empty
    // szSharedAmmoCapName (+0x3d4): nothing. The list's weapon def whose name I_stricmp's equal -> index = it; when its
    // iSharedAmmoCap (+0x3dc) differs and it is not entry 0, every registered weapon 1 .. (weapon & 0xff) - 1 with the
    // same cap name and the list entry's cap would print "Shared ammo cap mismatch" (a loud trap here). Not found: the
    // list gets weapDef at count (index = count, count++).
    // ---------------------------------------------------------------------------------------------------------------
    void BG_SetupWeaponDefSharedAmmoIndexes(uint weapon, uint weapDef)
    {
        Z.W32(weapDef + WD.iSharedAmmoCapIndex, 0xffffffff);
        uint name = Z.U32(weapDef + WD.szSharedAmmoCapName);
        if (ZStrEmpty(name, 0x0045d51e))
            return;
        for (int k = 0; k < bg_numSharedAmmoCaps; ++k)
        {
            if (BgParse.I_stricmp(ZStr(Z.U32(bg_sharedAmmoCaps[k] + WD.szSharedAmmoCapName), 0x0045d547), ZStr(name, 0x0045d547)) != 0)
                continue;
            Z.W32(weapDef + WD.iSharedAmmoCapIndex, (uint)k);
            uint listed = bg_sharedAmmoCaps[k];
            if (Z.I32(listed + WD.iSharedAmmoCap) == Z.I32(weapDef + WD.iSharedAmmoCap) || k == 0)
                return;
            for (uint other = 1; other < (weapon & 0xff); other = (other + 1) & 0xff)
            {
                uint otherDef = BG_GetWeaponDef(other);
                if (BgParse.I_stricmp(ZStr(Z.U32(otherDef + WD.szSharedAmmoCapName), 0x0045d5d0), ZStr(Z.U32(listed + WD.szSharedAmmoCapName), 0x0045d5d0)) == 0 &&
                    Z.I32(otherDef + WD.iSharedAmmoCap) == Z.I32(listed + WD.iSharedAmmoCap))
                    throw new HksTrapException(0x0045d5fd, "BG_SetupWeaponDefSharedAmmoIndexes: the \"Shared ammo cap mismatch\" print (BG_GetWeaponName 00458190) is not transcribed");
            }
            return;
        }
        CheckPool(bg_numSharedAmmoCaps, 0x0045d562, "BG_SetupWeaponDefSharedAmmoIndexes");
        bg_sharedAmmoCaps[bg_numSharedAmmoCaps] = weapDef;
        Z.W32(weapDef + WD.iSharedAmmoCapIndex, (uint)bg_numSharedAmmoCaps);
        ++bg_numSharedAmmoCaps;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0066be00: BG_SetupWeaponDefClipIndexes(weapon, weapDef, variant): unlimitedAmmo (+0x3e0) -> variant->
    // iClipIndex (+0x20c) = -1. Else with shared ammo (005bfa30) the clip pool's variant whose szClipName (+0x208)
    // strcmp's equal -> iClipIndex = it; else a current iClipIndex in [0, count) whose pool entry is this variant
    // stays; else the pool gets the variant at count (iClipIndex = count, count++).
    // ---------------------------------------------------------------------------------------------------------------
    void BG_SetupWeaponDefClipIndexes(uint weapon, uint weapDef, uint variant)
    {
        if (Z.U8(weapDef + WD.unlimitedAmmo) != 0)
        {
            Z.W32(variant + WV.iClipIndex, 0xffffffff);
            return;
        }
        if (BG_WeaponHasSharedAmmo_desc(weapon))
        {
            for (int k = 0; k < bg_numWeapClips; ++k)
            {
                if (ZStrEqual(Z.U32(bg_clipPool[k] + WV.szClipName), Z.U32(variant + WV.szClipName), 0x0066be60))
                {
                    Z.W32(variant + WV.iClipIndex, (uint)k);
                    return;
                }
            }
        }
        int current = Z.I32(variant + WV.iClipIndex);
        if (current >= 0 && current < bg_numWeapClips && bg_clipPool[current] == variant)
            return;
        CheckPool(bg_numWeapClips, 0x0066bea5, "BG_SetupWeaponDefClipIndexes");
        bg_clipPool[bg_numWeapClips] = variant;
        Z.W32(variant + WV.iClipIndex, (uint)bg_numWeapClips);
        ++bg_numWeapClips;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00697d80: BG_SetupWeaponAttachmentsClipIndexes(weapon, weapDef, variant): nothing for inventoryType 3. For
    // each of the 63 attachment slots (three per iteration) with an attachment (+0x18): an attachment with attachment
    // 0's iClipSize (+0xec) and a clipSizeScale (+0xe8) equal to 1.0 (ordered) is skipped; else its attachmentUnique
    // (+0x1c), when present and not unique 0: a unique iClipIndex (+0x158) in [0, count) whose pool entry is the weapon
    // variant stays; else the clip pool gets the weapon variant at count (the unique's iClipIndex = count, count++).
    // ---------------------------------------------------------------------------------------------------------------
    void BG_SetupWeaponAttachmentsClipIndexes(uint weapon, uint weapDef, uint variant)
    {
        _ = weapon;
        if (Z.I32(weapDef + WD.inventoryType) == 3)
            return;
        uint uniques = Z.U32(variant + WV.attachmentUniques);
        uint unique0 = Z.U32(uniques);
        for (uint i = 0; i < 0xfc; i += 4)
        {
            uint attachments = Z.U32(variant + WV.attachments);
            uint attachment = Z.U32(attachments + i);
            if (attachment == 0)
                continue;
            uint first = Z.U32(attachments);
            if (first == 0)
                throw new HksTrapException(0x00697dba, "BG_SetupWeaponAttachmentsClipIndexes: attachment 0 is NULL (retail reads NULL->iClipSize)");
            if (Z.I32(attachment + WA.iClipSize) == Z.I32(first + WA.iClipSize) && Z.F32(attachment + WA.clipSizeScale) == 1.0f)
                continue;
            uint unique = Z.U32(Z.U32(variant + WV.attachmentUniques) + i);
            if (unique == 0 || unique == unique0)
                continue;
            int current = Z.I32(unique + WU.iClipIndex);
            if (current >= 0 && current < bg_numWeapClips && bg_clipPool[current] == variant)
                continue;
            CheckPool(bg_numWeapClips, 0x00697e00, "BG_SetupWeaponAttachmentsClipIndexes");
            bg_clipPool[bg_numWeapClips] = variant;
            Z.W32(unique + WU.iClipIndex, (uint)bg_numWeapClips);
            ++bg_numWeapClips;
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 005b8930: BG_ShutdownWeaponDefFiles: with fs_game set, the loaded-weapon-file frees (0052c410, 00955580: a
    // loud trap here); bg_numWeapons, 0326e988 and 0326e98c = 0 (the variant table, the name table and its sorted flag
    // keep their contents).
    // ---------------------------------------------------------------------------------------------------------------
    public void BG_ShutdownWeaponDefFiles()
    {
        if (!FsGameEmpty())
            throw new HksTrapException(0x005b8943, "BG_ShutdownWeaponDefFiles: fs_game's raw weapon-file frees (0052c410 / 00955580) are not transcribed");
        bg_numWeapons = 0;
        bg_numWeaponsLoadedFromTable_desc = 0;
        bg_lastTableWeapon_desc = 0;
    }

    /// <summary>weaponInfoSource (t6mp 025e4634): who set the weapon definitions up (1 the server game, G_SetupWeaponDef's
    /// 0043f170(1); 2 the cgame). One per process, like the registry.</summary>
    public int weaponInfoSource;

    // t6mp 006afec0(source): when weaponInfoSource is that source: weaponInfoSource = 0 and BG_ShutdownWeaponDefFiles.
    public void BG_ShutdownWeaponDefFilesOfSource_desc(int source)
    {
        if (weaponInfoSource != source)
            return;
        weaponInfoSource = 0;
        BG_ShutdownWeaponDefFiles();
    }
}
