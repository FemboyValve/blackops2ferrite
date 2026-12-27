using T6.Content.Hks;

namespace T6.Content.LuiCod;

// ============================================================================
// The content-pack registry of t6mp (the DLC the local user owns): 48 slots of 0x11c bytes at 025eac20, filled once
// at boot by Content_Init (005cdf90) from the known content packs (knownContentPackData 00d52dd0) and the Steam
// client's answers about each pack's app id, and read by everything that asks "do we have this pack": the `map`
// command (SV_Map_f: PLATFORM_MISSINGMAP), the UI's map list, the party's map-pack flags, the unlockables.
//
//   slot +0x000  pack        the pack's flag (1: the slot is free)
//        +0x004  name[0x100] knownContentPackData[index].name ("MENU_DLC1_MAPS", ...)
//        +0x114  type        0 from Content_Init; a slot of type 1 only counts in an online session (0043e970) and
//                            takes its "enabled" from content_trialcontentpackbits (006bfab0). Nothing in the image
//                            stores 1 here (the trial packs of the console builds).
//        +0x118  mounted     Content_IsPackDlcInstalled (0057a3f0), or 1 for a pack of known type 8
//        +0x119  enabled     Content_IsPackInstalled (0052b790)
//   025ee16c     the forced pack mask: nothing in the image stores to it (.bss 0), every reader tests it.
//
// Ownership is the platform's answer (IT6SteamUser: SteamApps()->BIsSubscribedApp / BIsDlcInstalled of the pack's app
// id, 006960c0), exactly as retail: a `dedicated` process has every pack, a client has the packs its Steam account
// owns and has installed. The zone files being on disk is not ownership.
//
// Not ported: 0062f410 (the same seven adds again, then UI_LoadMaps; no caller in the image), the mtx_* commands
// (00526200: the Steam overlay's purchase flow). DB_LoadLoadFastfilesForNewContent reaches
// Content_IsIndexedContentPackEnabled (00421cf0, here) through XAssetDatabase.ContentPackEnabled, which the client
// (Ferrite/T6Client.cs) binds to its engine state.
// ============================================================================

internal sealed partial class LuiCodEngine
{
    /// <summary>One content-pack slot (t6mp 025eac20 + i * 0x11c).</summary>
    internal sealed class ContentPackSlot
    {
        public int Pack = 1;
        public byte[] Name = [];
        public int Type;
        public bool Mounted, Enabled;
    }

    /// <summary>The content-pack slots (t6mp 025eac20, 48 of 0x11c bytes).</summary>
    public readonly ContentPackSlot[] contentPacks = CreateContentPackSlots();

    /// <summary>t6mp 025ee16c: the forced pack mask (never stored to in the image).</summary>
    public int contentPackForcedMask;

    static ContentPackSlot[] CreateContentPackSlots()
    {
        var slots = new ContentPackSlot[48];
        for (int i = 0; i < slots.Length; ++i)
            slots[i] = new ContentPackSlot();
        return slots;
    }
}

internal static class LuiCodContent
{
    /// <summary>knownContentPackData[i].name (t6mp 00d52dd0 + i * 0x90, 0x84 bytes).</summary>
    static readonly string[] s_knownContentPackNames =
    [
        "MP_ORIGINAL_MAPS", "MENU_DLC0_MAPS", "MENU_DLCZM0_MAPS", "MENU_DLC1_MAPS", "MENU_DLC2_MAPS", "MENU_DLC3_MAPS",
        "MENU_DLC4_MAPS", "MENU_DLC5_MAPS", "MENU_DLC0DD_VERSION", "MENU_SEASON_PASS", "",
    ];

    static bool Dedicated => LuiCodParty.DvarInt("dedicated"u8) != 0;                            // 02562bc0, 00441060

    // ===== t6mp 004ccf30: every slot freed (pack 1, type 0, not mounted, not enabled, name "") =====
    // Also zeroes 025ee160 (8 bytes), 025eac14 (8) and 025eac00 (8): the registry's counters, which nothing ported reads.
    internal static void Content_InitSlots()
    {
        foreach (var slot in LuiCodEngine.Current.contentPacks)
        {
            slot.Pack = 1;
            slot.Type = 0;
            slot.Mounted = false;
            slot.Enabled = false;
            slot.Name = [];
        }
    }

    // ===== t6mp 00996320 [EAX = pack]: the knownContentPackData index of a pack flag, -1 for none =====
    internal static int Content_KnownPackIndex(int pack) => pack switch
    {
        2 => 0, 4 => 1, 8 => 2, 0x10 => 3, 0x20 => 4, 0x40 => 5, 0x80 => 6, 0x100 => 7, 0x1000 => 8, 0x8000 => 9,
        _ => -1,
    };

    static bool ZombiesMode => (LuiCodEngine.Current.sessionModeState & 0x10) != 0;

    // ===== t6mp 006960c0 / server 007e7c50: LiveSteam_GetAppIdForContentPack =====
    internal static uint Content_PackSteamAppId(int pack) => pack switch
    {
        2 => ZombiesMode ? 0x33faeu : 0x318eeu,
        4 => 0x357d3u,
        8 => 0x357d4u,
        0x10 => ZombiesMode ? 0x357d8u : 0x357d9u,
        0x20 => ZombiesMode ? 0x357dbu : 0x357dau,
        0x40 => ZombiesMode ? 0x357deu : 0x357ddu,
        0x80 => ZombiesMode ? 0x357e0u : 0x357dfu,
        0x1000 => 0x357d5u,
        0x8000 => 0x357d7u,
        _ => 0,
    };

    // ===== t6mp 0052b790: Content_IsPackInstalled(pack) =====
    // Packs 2 and 1 and a `dedicated` process: true. Else the pack's app id must be non-zero (00412ae0) and 00574790:
    // `dedicated`, else SteamApps()->BIsSubscribedApp(appId) (ISteamApps005 vtable +0x18).
    internal static bool Content_IsPackInstalled(int pack)
    {
        if (pack == 2 || pack == 1 || Dedicated)
            return true;
        uint appId = Content_PackSteamAppId(pack);
        return appId != 0 && (Dedicated || LuiCodEngine.Current.SteamUser.IsSubscribedApp(appId));
    }

    // ===== t6mp 0057a3f0: Content_IsPackDlcInstalled(pack) =====
    // As 0052b790 with 005e3e90: `dedicated`, else SteamApps()->BIsDlcInstalled(appId) (ISteamApps005 vtable +0x1c).
    internal static bool Content_IsPackDlcInstalled(int pack)
    {
        if (pack == 2 || pack == 1 || Dedicated)
            return true;
        uint appId = Content_PackSteamAppId(pack);
        return appId != 0 && (Dedicated || LuiCodEngine.Current.SteamUser.IsDlcInstalled(appId));
    }

    // ===== t6mp 009963d0: Content_AddPack(pack) =====
    // A pack that is no known pack (index above 9) or that finds no free slot (00502bb0: the first slot with an empty
    // name, -1 when all 48 are taken) adds nothing. The slot: pack; mounted = 1 for a known pack of type 8 (00669770:
    // the DLC0 digital-deluxe version and the season pass), else 0057a3f0; enabled = 0052b790; name = the known pack's
    // (004673f0, I_strncpyz 0x100).
    internal static void Content_AddPack(int pack)
    {
        int index = Content_KnownPackIndex(pack);                                               // 009963d8 00996320
        if ((uint)index > 9)
            return;
        LuiCodEngine.ContentPackSlot? slot = null;
        foreach (var candidate in LuiCodEngine.Current.contentPacks)                            // 009963e5 00502bb0
        {
            if (candidate.Name.Length == 0)
            {
                slot = candidate;
                break;
            }
        }
        if (slot == null)
            return;
        slot.Pack = pack;                                                                       // 00996400
        slot.Mounted = LuiCodParty.s_knownContentPackData[index].Mask == 8 || Content_IsPackDlcInstalled(pack);   // 00996402..00996421
        slot.Enabled = Content_IsPackInstalled(pack);                                           // 00996428 0052b790
        slot.Name = System.Text.Encoding.Latin1.GetBytes(s_knownContentPackNames[index]);       // 00996434..00996443
    }

    // ===== t6mp 005cdf9f..005cdfd4 / win_content.cpp Content_CheckDLCs: the seven packs a PC client registers =====
    // 4 (dlc0) in MP or 8 (dlczm0) in Zombies, 0x10 .. 0x80 (dlc1 .. dlc4), 0x1000 (the DLC0 digital-deluxe version),
    // 0x8000 (the season pass). Pack 0x100 (dlc5) is not registered.
    internal static void Content_AddKnownPacks()
    {
        Content_AddPack(ZombiesMode ? 8 : 4);
        Content_AddPack(0x10);
        Content_AddPack(0x20);
        Content_AddPack(0x40);
        Content_AddPack(0x80);
        Content_AddPack(0x1000);
        Content_AddPack(0x8000);
    }

    /// <summary>A slot that counts (the test 00509ba0, 006d4030, 0056b030 and 00684c60 share): in use, mounted, enabled,
    /// and for a slot of type 1 an online session (Com_SessionMode_IsOnlineGame 0043e970: sSessionModeState bit 2).</summary>
    static bool SlotActive(LuiCodEngine e, LuiCodEngine.ContentPackSlot slot) =>
        slot.Pack != 1 && slot.Mounted && slot.Enabled && (slot.Type != 1 || ((e.sessionModeState >> 2) & 1) != 0);

    // ===== t6mp 00509ba0: Content_DoWeHaveContentPack(pack) =====
    // Pack 2 (the base game): true; a pack in the forced mask (025ee16c): true; else an active slot of exactly that pack.
    internal static bool Content_DoWeHaveContentPack(int pack) => Content_DoWeHaveContentPack(LuiCodEngine.Current, pack);

    internal static bool Content_DoWeHaveContentPack(LuiCodEngine e, int pack)
    {
        if (pack == 2)
            return true;
        if ((e.contentPackForcedMask & pack) != 0)                                              // 00509bae
            return true;
        foreach (var slot in e.contentPacks)
        {
            if (SlotActive(e, slot) && slot.Pack == pack)                                       // 00509bc2..00509be9
                return true;
        }
        return false;
    }

    // ===== t6mp 00421cf0: Content_IsIndexedContentPackEnabled(index) =====
    // knownContentPackData[index].pack is 2, in the forced mask, or Content_DoWeHaveContentPack.
    internal static bool Content_IsIndexedContentPackEnabled(int index) =>
        Content_IsIndexedContentPackEnabled(LuiCodEngine.Current, index);

    /// <summary>The same test against a given engine state; the database thread uses it
    /// (DB_LoadLoadFastfilesForNewContent), where no LUI engine is entered.</summary>
    internal static bool Content_IsIndexedContentPackEnabled(LuiCodEngine e, int index)
    {
        int pack = LuiCodParty.s_knownContentPackData[index].Pack;
        return pack == 2 || (e.contentPackForcedMask & pack) != 0 || Content_DoWeHaveContentPack(e, pack);
    }

    // ===== t6mp 006be230: the packs we have among the known packs =====
    // Every knownContentPackData pack (records 0..10) that is 2, in the forced mask or Content_DoWeHaveContentPack is
    // OR-ed; 2 when nothing.
    internal static int Content_GetAvailablePackFlags()
    {
        int flags = 0;
        for (int i = 0; i < LuiCodParty.s_knownContentPackData.Length; ++i)
        {
            if (Content_IsIndexedContentPackEnabled(i))
                flags |= LuiCodParty.s_knownContentPackData[i].Pack;
        }
        return flags == 0 ? 2 : flags;
    }

    // ===== t6mp 00548990: the map packs we have =====
    // 2, the forced mask's map-pack bits (0x1f6), and the pack of every slot whose pack has a map-pack bit (0x1f6), is
    // in use, mounted and enabled (this reader does not test the slot's type).
    internal static int Content_GetAvailableMapPackFlags()
    {
        var e = LuiCodEngine.Current;
        int flags = 2;
        foreach (var slot in e.contentPacks)
        {
            if ((slot.Pack & 0x1f6) != 0 && slot.Pack != 1 && slot.Mounted && slot.Enabled)     // 005489a6..005489be
                flags |= slot.Pack;
        }
        return (e.contentPackForcedMask & 0x1f6) | flags;                                       // 00548a90
    }

    // ===== t6mp 006d4030: every pack we have =====
    // 2, the forced mask, and the pack of every active slot.
    internal static int Content_GetOwnedPackFlags()
    {
        var e = LuiCodEngine.Current;
        int flags = 2;
        foreach (var slot in e.contentPacks)
        {
            if (SlotActive(e, slot))
                flags |= slot.Pack;
        }
        return e.contentPackForcedMask | flags;
    }
}
