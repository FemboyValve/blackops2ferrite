using System.Text;
using T6.Content.Hks;
using T6.Content.Loader;
using WV = T6.Content.Loader.L.WeaponVariantDef;

namespace T6.Content.LuiCod;

// ============================================================================
// BG_ClearWeaponDef and its callees: the registry reset that installs the default weapon at index 0 (the one step
// BgWeapons.cs lists as not transcribed). t6mp 00707820 (server 008717c0, bg_weapons_def.obj), called by the game /
// cgame weapon loader 00570370 from G_InitGame 006a21a0 and CG_Init 0040dfc0:
//
//   bg_weaponVariantDefs[0] = BG_LoadDefaultWeaponVariantDef_FastFile (0044a990 -> 00957170:
//                             DB_FindXAssetHeader(ASSET_TYPE_WEAPON 0x19, "none", 1, -1): the default weapon stub)
//   name table entry 0      = BG_SetWeaponNameHashEntry_desc(entry 0, weapon 0) (005811d0); sorted flag (0326e998) = 0
//   bg_weaponAttachmentDefault (0326e994) = BG_LoadDefaultWeaponAttachment_FastFile (00464380 -> 007954d0:
//                             DB_FindXAssetHeader(ASSET_TYPE_ATTACHMENT 0x1d, "defaultattachment", 1, -1))
//   the ammo / clip / shared-cap pools (00407190): entry 0 = the default variant (the shared cap: its weapDef), all
//                             three counts = 1
//   BG_LoadPlayerAnimTypes (006f7260): the lines of "mp/playeranimtypes.txt"
//   weaponStrings (005dc850 -> 004fc990 -> 00503aa0 per animtype name), the grip-anim substring count (032700bc)
//   and the surface-type sound count (0326fe2c) = 0 (NOT transcribed: nothing in the port reads them yet; the
//   third-person weapon animation lookups that do are lane G6's)
// ============================================================================

internal sealed partial class BgWeapons
{
    /// <summary>bg_weaponAttachmentDefault (0326e994): the default WeaponAttachment asset.</summary>
    public uint bg_weaponAttachmentDefault;

    /// <summary>Counts every BG_ClearWeaponDef: derived data keyed to the registry is stale after it.</summary>
    public int ClearCount { get; private set; }

    /// <summary>g_playerAnimTypeNames (0326fe38, 0x20 entries) and its count (0326eaa0).</summary>
    public readonly List<string> g_playerAnimTypeNames = [];

    /// <summary>g_playerAnimTypeIndex_revivee (0326fe28; -1 until the file names it).</summary>
    public int g_playerAnimTypeIndex_revivee = -1;

    /// <summary>g_playerAnimTypeIndex_sniper (0326eaa8).</summary>
    public int g_playerAnimTypeIndex_sniper;

    /// <summary>g_playerAnimTypeIndex_briefcase (0326eacc).</summary>
    public int g_playerAnimTypeIndex_briefcase;

    /// <summary>g_playerAnimTypeIndex_sniper_rearclip (0326fe30; the name "rearclipsniper").</summary>
    public int g_playerAnimTypeIndex_sniper_rearclip;

    /// <summary>BG_FindWeaponForName (t6mp 005d8250): the registered weapon of the name, else 0 (the low byte is the index).</summary>
    public int FindWeaponForName(ReadOnlySpan<byte> name) => BG_FindWeaponForName(name);

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00707820: BG_ClearWeaponDef.
    // ---------------------------------------------------------------------------------------------------------------
    public void BG_ClearWeaponDef()
    {
        uint variant = Db.FindXAssetHeader(XAssetType.Weapon, "none");
        bg_weaponVariantDefs[0] = variant;
        BG_SetWeaponNameHashEntry_desc(0, 0);
        bg_weaponNameHashTableSorted = false;
        bg_weaponAttachmentDefault = Db.FindXAssetHeader(XAssetType.Attachment, "defaultattachment");

        // 00407190: the pools' entry 0 is the default weapon (a second BG_LoadDefaultWeaponVariantDef_FastFile call).
        uint ammoVariant = Db.FindXAssetHeader(XAssetType.Weapon, "none");
        bg_ammoPool[0] = ammoVariant;
        bg_numAmmoTypes = 1;
        bg_sharedAmmoCaps[0] = Z.U32(ammoVariant + WV.weapDef);
        bg_numSharedAmmoCaps = 1;
        bg_clipPool[0] = ammoVariant;
        bg_numWeapClips = 1;

        BG_LoadPlayerAnimTypes();
        ++ClearCount;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 006f7260: BG_LoadPlayerAnimTypes: count (0326eaa0) = 0, the revivee index (0326fe28) = -1; the RawFile
    // "mp/playeranimtypes.txt" (00407e00 -> 0088a370: its buffer; NULL is Com_Error ERR_FATAL with 00c5f9ac), a
    // parse session "BG_AnimParseAnimScript" (005b7060), then Com_Parse (006797a0) tokens until an empty one:
    // more than 0x20 already stored is Com_Error (00c031e8); the token is copied to g_playerAnimTypeNames[count]
    // (0326fe38); a case-sensitive match of "revivee" / "sniper" / "briefcase" / "rearclipsniper" (the first match
    // wins, in that order) stores count in 0326fe28 / 0326eaa8 / 0326eacc / 0326fe30; count + 1. Com_EndParseSession
    // (00436bb0), then the no-op file release (00909e90).
    // ---------------------------------------------------------------------------------------------------------------
    void BG_LoadPlayerAnimTypes()
    {
        g_playerAnimTypeNames.Clear();
        g_playerAnimTypeIndex_revivee = -1;
        var assets = LuiCodEngine.Current.Assets ?? throw new InvalidOperationException("BG_LoadPlayerAnimTypes: the UI assets are not attached");
        var file = assets.FindRawFile("mp/playeranimtypes.txt");
        if (file is null)
            throw new HksTrapException(0x006f7296, "BG_LoadPlayerAnimTypes: mp/playeranimtypes.txt is missing (Com_Error ERR_FATAL)");
        BgParse.Com_BeginParseSession("BG_AnimParseAnimScript"u8.ToArray());
        var data = BgCharPtr.Of(file.Bytes);
        for (var token = BgParse.Com_Parse(ref data).Token.ToArray(); token.Length != 0; token = BgParse.Com_Parse(ref data).Token.ToArray())
        {
            if (g_playerAnimTypeNames.Count >= 0x20)
                throw new HksTrapException(0x006f72dd, "BG_LoadPlayerAnimTypes: too many player anim types (Com_Error ERR_FATAL)");
            int index = g_playerAnimTypeNames.Count;
            string name = Encoding.Latin1.GetString(token);
            g_playerAnimTypeNames.Add(name);
            if (name == "revivee")
                g_playerAnimTypeIndex_revivee = index;
            else if (name == "sniper")
                g_playerAnimTypeIndex_sniper = index;
            else if (name == "briefcase")
                g_playerAnimTypeIndex_briefcase = index;
            else if (name == "rearclipsniper")
                g_playerAnimTypeIndex_sniper_rearclip = index;
        }
        BgParse.Com_EndParseSession();
    }
}
