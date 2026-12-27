using T6.Content.LuiCod;

namespace T6.Game;

// The content-pack registry (Plugins/T6Content LuiCod/ContentPacks.cs: Content_Init t6mp 005cdf90, Content_AddPack 009963d0,
// Content_DoWeHaveContentPack 00509ba0 and its readers) against Steam clients that own nothing, everything, or own a DLC
// without having it installed.
internal static class T6ContentPackTests
{
    /// <summary>TEST DOUBLE: a Steam client that answers the two SteamApps questions from the given app id sets.</summary>
    sealed class Steam(Func<uint, bool> subscribed, Func<uint, bool> installed) : IT6SteamUser
    {
        public bool LoggedOn => false;
        public ulong SteamId => 0;
        public ulong SteamIdBase => 0;
        public byte[]? PersonaName => null;
        public bool IsSubscribedApp(uint appId) => subscribed(appId);
        public bool IsDlcInstalled(uint appId) => installed(appId);
    }

    static void Boot(LuiCodEngine e, IT6SteamUser steam)
    {
        e.SteamUser = steam;
        LuiCodContent.Content_InitSlots();                                                      // 004ccf30
        LuiCodContent.Content_AddKnownPacks();                                                  // 005cdf9f..005cdfd4
    }

    [HudSuite("content-packs")]
    static void ContentPacks(T6HudRig rig)
    {
        LuiCodEngine e = rig.ClientEngine;
        IT6SteamUser saved = e.SteamUser;
        try
        {
            // ---- the boot's registry: the rig's host has no Steam client, so no DLC ----
            rig.Check(LuiCodContent.Content_DoWeHaveContentPack(2), "boot: the base game (pack 2) is always there");
            foreach (int pack in (int[])[4, 8, 0x10, 0x20, 0x40, 0x80, 0x100, 0x1000, 0x8000])
                rig.Check(!LuiCodContent.Content_DoWeHaveContentPack(pack), $"boot without Steam DLC: pack 0x{pack:x} is not there");
            rig.CheckEqual(LuiCodContent.Content_GetAvailableMapPackFlags(), 2, "boot without Steam DLC: the map packs are the base game");
            rig.CheckEqual(LuiCodContent.Content_GetAvailablePackFlags(), 2, "boot without Steam DLC: the known packs we have");
            rig.CheckEqual(LuiCodContent.Content_GetOwnedPackFlags(), 2, "boot without Steam DLC: every pack we have");
            // Content_Init registered its seven packs even so: slots with the pack and its name, neither mounted nor enabled
            // (the two type-8 packs are mounted by their type and still not enabled).
            int[] registered = [4, 0x10, 0x20, 0x40, 0x80, 0x1000, 0x8000];
            string[] names = ["MENU_DLC0_MAPS", "MENU_DLC1_MAPS", "MENU_DLC2_MAPS", "MENU_DLC3_MAPS", "MENU_DLC4_MAPS", "MENU_DLC0DD_VERSION", "MENU_SEASON_PASS"];
            for (int i = 0; i < 7; ++i)
            {
                var slot = e.contentPacks[i];
                rig.CheckEqual((slot.Pack, System.Text.Encoding.Latin1.GetString(slot.Name), slot.Type), (registered[i], names[i], 0), $"boot: slot {i}");
                rig.CheckEqual((slot.Mounted, slot.Enabled), (registered[i] >= 0x1000, false), $"boot without Steam DLC: slot {i} mounted / enabled");
            }
            rig.Check(e.contentPacks.Skip(7).All(s => s.Pack == 1 && s.Name.Length == 0 && !s.Mounted && !s.Enabled), "boot: the other 41 slots are free");

            // ---- an account that owns and has installed every DLC ----
            Boot(e, new Steam(_ => true, _ => true));
            foreach (int pack in registered)
                rig.Check(LuiCodContent.Content_DoWeHaveContentPack(pack), $"owner: pack 0x{pack:x} is there");
            rig.Check(!LuiCodContent.Content_DoWeHaveContentPack(8), "owner: the zombies pack 8 is never registered by Content_Init");
            rig.Check(!LuiCodContent.Content_DoWeHaveContentPack(0x100), "owner: pack 0x100 (dlc5) is never registered by Content_Init");
            rig.CheckEqual(LuiCodContent.Content_GetAvailableMapPackFlags(), 0xf6, "owner: the map packs (2 | 4 | 0x10 | 0x20 | 0x40 | 0x80)");
            rig.CheckEqual(LuiCodContent.Content_GetAvailablePackFlags(), 0x90f6, "owner: the known packs we have");
            rig.CheckEqual(LuiCodContent.Content_GetOwnedPackFlags(), 0x90f6, "owner: every pack we have");
            rig.Check(e.contentPacks.Take(7).All(s => s.Mounted && s.Enabled), "owner: the seven slots are mounted and enabled");
            rig.Check(LuiCodContent.Content_IsIndexedContentPackEnabled(0) && LuiCodContent.Content_IsIndexedContentPackEnabled(1) &&
                !LuiCodContent.Content_IsIndexedContentPackEnabled(2) && LuiCodContent.Content_IsIndexedContentPackEnabled(3) &&
                !LuiCodContent.Content_IsIndexedContentPackEnabled(7) && !LuiCodContent.Content_IsIndexedContentPackEnabled(10),
                "owner: the indexed packs enabled (the base game, dlc0, dlc1; not dlczm0, dlc5 or record 10)");

            // ---- an account that owns only DLC1 (app 0x357d9) and has it installed ----
            Boot(e, new Steam(app => app == 0x357d9, app => app == 0x357d9));
            rig.Check(LuiCodContent.Content_DoWeHaveContentPack(0x10) && !LuiCodContent.Content_DoWeHaveContentPack(4) &&
                !LuiCodContent.Content_DoWeHaveContentPack(0x20), "DLC1 only: pack 0x10 alone");
            rig.CheckEqual(LuiCodContent.Content_GetAvailableMapPackFlags(), 0x12, "DLC1 only: the map packs");

            // ---- owned but not installed (BIsSubscribedApp without BIsDlcInstalled), and the reverse: neither counts ----
            Boot(e, new Steam(_ => true, _ => false));
            rig.Check(!LuiCodContent.Content_DoWeHaveContentPack(0x10), "owned, not installed: a map pack is not there (not mounted)");
            rig.Check(LuiCodContent.Content_DoWeHaveContentPack(0x1000) && LuiCodContent.Content_DoWeHaveContentPack(0x8000),
                "owned, not installed: the type-8 packs are mounted by their type and enabled by ownership");
            rig.CheckEqual(LuiCodContent.Content_GetAvailableMapPackFlags(), 2, "owned, not installed: the map packs");
            Boot(e, new Steam(_ => false, _ => true));
            rig.Check(registered.All(pack => !LuiCodContent.Content_DoWeHaveContentPack(pack)), "installed, not owned: no pack (not enabled)");

            // ---- the forced mask (t6mp 025ee16c; never stored to by the image) is honoured by every reader ----
            Boot(e, new Steam(_ => false, _ => false));
            e.contentPackForcedMask = 0x20;
            rig.Check(LuiCodContent.Content_DoWeHaveContentPack(0x20) && !LuiCodContent.Content_DoWeHaveContentPack(0x10), "forced mask: its pack is there");
            rig.CheckEqual(LuiCodContent.Content_GetAvailableMapPackFlags(), 0x22, "forced mask: the map packs");
            e.contentPackForcedMask = 0;

            // ---- a slot of type 1 only counts in an online session (sSessionModeState bit 2) ----
            Boot(e, new Steam(_ => true, _ => true));
            e.contentPacks[1].Type = 1;
            int session = e.sessionModeState;
            e.sessionModeState &= ~4;
            rig.Check(!LuiCodContent.Content_DoWeHaveContentPack(0x10), "a type-1 slot is not there offline");
            e.sessionModeState |= 4;
            rig.Check(LuiCodContent.Content_DoWeHaveContentPack(0x10), "a type-1 slot is there in an online session");
            e.sessionModeState = session;
        }
        finally
        {
            e.contentPackForcedMask = 0;
            Boot(e, saved);
        }
    }
}
