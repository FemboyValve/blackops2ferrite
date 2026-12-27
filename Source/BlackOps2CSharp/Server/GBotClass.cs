using T6.Content.Gsc;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// The bot class builtins the bot loadout script (bots/_bot_loadout) drives a bot's custom class with: botsetdefaultclass,
// botclassadditem, botclassaddattachment, botclasssetweaponoption, and botleavegame. A bot is a test client with its own
// client_t stats buffer (client + 0x40298, zero at SV_AddTestClient), so its class is written to the same CAC DDL root a
// human's is read from (SV_GetClassLoadoutRoot 00468ff0); getloadoutitem and the spawn's loadout then read it back.
// Each method opens with the bot prologue the press builtins share (GPlayerBots.cs): the player entity test, then
// "Illegal call to <name>(). Player '<name>' is not a bot." for a human. The loadout transactions live in
// GBotClassLoadout.cs, which calls this file's BotClassCalls for every retail callee (replayed against the retail routines
// by Tests/BotOracle/class_oracle.py). Docs/T6BotPort.md.
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>The retail callees of a bot class transaction (GBotClassLoadout.cs) on the game: the script parameters, the
    /// item tables of the loadout system and the bot's CAC root.</summary>
    sealed class BotClassCalls(T6ServerGame game, uint ent) : IBotClassCalls<BgCacRoot>
    {
        static LuiCodEngine Engine => LuiCodEngine.Current;

        static byte[] Bytes(string s) => System.Text.Encoding.Latin1.GetBytes(s);

        public int GetInt(int index) => GscVm.Scr_GetInt(game.inst, (uint)index);

        public string GetString(int index) => S(GscVm.Scr_GetString(game.inst, (uint)index));

        public int ClassIndexFromName(string name) => BgUnlockables.BG_UnlockablesGetClassIndexFromName(Bytes(name), false);

        public int ItemIndexFromName(string name) => Engine.Unlockables.BG_UnlockablesGetItemIndexFromName(Bytes(name));

        public int AttachmentIndex(string name) => Engine.WeaponAttachments.BG_GetAttachmentIndex(Bytes(name), false);

        public int AttachmentPosition(int item, int attachment) => ItemAttachmentPosition(item, attachment);

        public BgCacRoot Root(int cls) => game.SV_GetClassLoadoutRoot(ent, cls);

        public void Error(string message) => GscVm.Scr_Error(game.inst, message, false);

        public int ItemGroup(int item)
        {
            BgUnlockables items = Engine.Unlockables;
            int info = items.BG_UnlockablesGetItemInfo(item, 0x00539b10);
            return info < 0 ? -1 : items.I32(info + BgUnlockables.item_group);
        }

        public int ItemLoadoutSlot(int item) => T6ServerGame.ItemLoadoutSlot(item);

        public bool ItemUsable(int item) => Engine.Unlockables.BG_UnlockablesItemIndexValid_desc(item);

        public int GetLoadoutItem(BgCacRoot root, int cls, int slot) => LuiCodFunctions.BG_UnlockablesGetLoadoutItem(root, cls, slot);

        public void SetLoadoutItem(BgCacRoot root, int cls, int slot, int item) => BgUnlockables.BG_UnlockablesSetLoadoutItem(root, cls, slot, item);

        public void EquipDefaultClass(BgCacRoot root, int cls, int defaultClass, bool resetKillstreaks) =>
            Engine.Unlockables.BG_UnlockablesEquipDefaultClass(root, cls, defaultClass, resetKillstreaks);

        public void SetClassItem(BgCacRoot root, int cls, int item, string slotName) =>
            LuiCodFunctions.BG_UnlockablesSetClassItem(root, cls, item, LuiCStr.Copy(Bytes(slotName)));
    }

    // ===== t6mp 00684f24: SV_AddTestClient's memset(client + 0x40298, 0, 0xc400) =====
    // The span is the client's stats buffer (the 0xc400 bytes end before bonusCardActive at +0x4c7b8): a bot reusing a slot
    // never inherits the CAC the slot's previous client left, and its class is written from the zero state.
    internal void ClearTestClientCacInputs(int slot) => Array.Clear(clientCac_[slot].StatBuffer);

    void RegisterBotClass()
    {
        Method(0x008244a0, (g, e) => g.BotClassMethod(e, "BotSetDefaultClass", T6BotClassLoadout.SetDefaultClass));
        Method(0x008245a0, (g, e) => g.BotClassMethod(e, "BotClassAddItem", T6BotClassLoadout.AddItem));
        Method(0x008247f0, (g, e) => g.BotClassMethod(e, "BotClassAddAttachment", T6BotClassLoadout.AddAttachment));
        // The retail copy of the prologue in 00824900 was never renamed: its error names BotClassAddItem().
        Method(0x00824900, (g, e) => g.BotClassMethod(e, "BotClassAddItem", T6BotClassLoadout.SetWeaponOption));
        Method(0x00824a80, (g, e) => g.BotLeaveGame(e));
    }

    /// <summary>The bot prologue (t6mp 008244a0..008244e0 and its copies): the player test, then the bot test with the
    /// retail error naming the builtin as the script wrote it; the entity, or 0 after the script error.</summary>
    uint BotPlayerOfEntref(scr_entref_t entref, string name)
    {
        uint ent = PlayerOfEntref(entref);
        if (!SV_IsBot(mem.I32(ent + GE.s_number)))
        {
            BotCallError(name, ent);
            return 0;
        }
        return ent;
    }

    /// <summary>A bot class method: the prologue, then the transaction over the game's callees.</summary>
    void BotClassMethod(scr_entref_t entref, string errorName, Action<IBotClassCalls<BgCacRoot>> transaction)
    {
        uint ent = BotPlayerOfEntref(entref, errorName);
        if (ent != 0)
            transaction(new BotClassCalls(this, ent));
    }

    // ===== t6mp 00416490: the position of an attachment in a weapon item's attachment list =====
    // A valid item (index < 0x100, not -1, flag 4), attachment neither 0 nor -1: the first position below numAttachments[0]
    // whose attachment byte (+0x32) equals it, else -1.
    static int ItemAttachmentPosition(int item, int attachment)
    {
        BgUnlockables items = LuiCodEngine.Current.Unlockables;
        int info = items.BG_UnlockablesGetItemInfo(item, 0x00416490);
        if (info < 0 || attachment == 0 || attachment == -1)
            return -1;
        int count = items.U8(info + BgUnlockables.item_numAttachments);
        for (int i = 0; i < count; ++i)
        {
            if ((sbyte)items.U8(info + BgUnlockables.item_attachments + i) == attachment)
                return i;
        }
        return -1;
    }

    // ===== t6mp 00824a80: botleavegame() =====
    // The bot test, then SV_DropClient 005420d0(client, "EXE_DISCONNECTED", 1).
    void BotLeaveGame(scr_entref_t entref)
    {
        uint ent = BotPlayerOfEntref(entref, "BotLeaveGame");
        if (ent == 0)
            return;
        SV_DropClient(mem.I32(ent + GE.s_number), "EXE_DISCONNECTED", true);
    }
}
