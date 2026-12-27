using System.Text;
using T6.Content.LuiCod;

namespace T6.Game;

// Rig suite "botclass": the bot class builtins (botsetdefaultclass 008244a0, botclassadditem 008245a0, botclassaddattachment
// 008247f0, botclasssetweaponoption 00824900, botleavegame 00824a80) on the real stats-table item data. The transaction logic
// itself is replayed against the retail routines by Tests/BotOracle/class_oracle.py (BotClassTests.csproj); this suite
// drives the registered methods through the VM and reads the written class back from the bot's CAC root.
internal static class GBotClassTests
{
    const uint BotSetDefaultClass = 0x008244a0, BotClassAddItem = 0x008245a0, BotClassAddAttachment = 0x008247f0,
        BotClassSetWeaponOption = 0x00824900, BotLeaveGame = 0x00824a80;

    const int SystemLinkSession = 1 << 1;

    [HudSuite("botclass")]
    static void BotClass(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        LuiCodEngine engine = rig.ClientEngine;
        BgUnlockables items = engine.Unlockables;
        if (items.maxItem == 0)
            items.BG_UnlockableItemsInit();
        rig.SetModes(SystemLinkSession, 0);
        const int Human = 4, Bot = 5;
        rig.ConnectPlayer(Human, 1);
        rig.ConnectPlayer(Bot, 2);
        "Alice\0"u8.CopyTo(g.mem.Bytes(T6GameMemory.Client(Human) + GC.sess_cs + GL.clientState_s.name, 32));
        var human = new T6HudRig.EntityArg(Human);
        var bot = new T6HudRig.EntityArg(Bot);
        g.svs_clients[Bot].bIsTestClient = true;

        // ---- the bot prologue: a human is refused with the retail text (botclasssetweaponoption keeps BotClassAddItem's) ----
        rig.CheckResult(rig.CallMethod(BotSetDefaultClass, human, 0, "class_smg"),
            "error:Illegal call to BotSetDefaultClass(). Player 'Alice' is not a bot.", "human botsetdefaultclass");
        rig.CheckResult(rig.CallMethod(BotClassAddItem, human, 0, "x"),
            "error:Illegal call to BotClassAddItem(). Player 'Alice' is not a bot.", "human botclassadditem");
        rig.CheckResult(rig.CallMethod(BotClassAddAttachment, human, 0, "x", "y", "z"),
            "error:Illegal call to BotClassAddAttachment(). Player 'Alice' is not a bot.", "human botclassaddattachment");
        rig.CheckResult(rig.CallMethod(BotClassSetWeaponOption, human, 0, 0, "camo", 1),
            "error:Illegal call to BotClassAddItem(). Player 'Alice' is not a bot.", "human botclasssetweaponoption");
        rig.CheckResult(rig.CallMethod(BotLeaveGame, human),
            "error:Illegal call to BotLeaveGame(). Player 'Alice' is not a bot.", "human botleavegame");
        rig.CheckResult(rig.CallMethod(BotSetDefaultClass, new T6HudRig.EntityArg(200), 0, "class_smg"),
            "error:entity 200 is not a player", "botsetdefaultclass on a non-player entity");

        // ---- SV_AddTestClient's memset of the stats buffer (00684f24) ----
        byte[] buffer = new byte[engine.GamerProfile.exeSettings.Length];
        Array.Fill(buffer, (byte)0xff);
        g.ClientCac(Bot).StatBuffer = buffer;
        g.ClearTestClientCacInputs(Bot);
        rig.Check(buffer.All(b => b == 0), "a test client's stats buffer starts zero");
        BgCacRoot Root() => new(g.ClientCac(Bot).StatBuffer, engine.GamerProfile.exeProfileCACState);
        int Slot(int cls, int slot) => LuiCodFunctions.BG_UnlockablesGetLoadoutItem(Root(), cls, slot);

        // ---- the class fixture is authenticated against the loaded profile DDL (the CacLoadouts schema of the system-link
        // root, 005da030): customClass is an array whose size bounds the custom classes the root can hold; a class outside it
        // does not resolve (DDL_MoveTo fails: reads -1, writes nothing), so the fixture is the last nonzero class it has ----
        LuiCodDdlState cacState = engine.GamerProfile.exeProfileCACState;
        var customClass = new LuiCodDdlState();
        rig.Check(LuiCodDdl.DDL_MoveTo(cacState, ref customClass, "customClass"u8.ToArray()), "the profile CAC root has a customClass member");
        int classCount = LuiCodDdl.MemberArraySize(customClass.member);
        rig.Check(classCount > 1, $"customClass holds more than one class ({classCount})");
        int Class = Math.Max(classCount - 1, 1);
        var probe = new LuiCodDdlState();
        rig.Check(LuiCodDdl.DDL_MoveTo(cacState, ref probe, "customClass"u8.ToArray(), Encoding.ASCII.GetBytes(Class.ToString()),
            "primary"u8.ToArray()), $"class {Class} resolves to a primary slot in the profile DDL (customClass size {classCount})");
        var beyond = new LuiCodDdlState();
        rig.Check(!LuiCodDdl.DDL_MoveTo(cacState, ref beyond, "customClass"u8.ToArray(), Encoding.ASCII.GetBytes(classCount.ToString()),
            "primary"u8.ToArray()), $"class {classCount} (one past the end) does not resolve");

        // ---- botsetdefaultclass: the class takes every slot of the default class (00424680, killstreaks included) ----
        rig.CheckResult(rig.CallMethod(BotSetDefaultClass, bot, 0, "nosuchclass"),
            "error:BotSetDefaultClass(): unknown class name nosuchclass", "unknown class name");
        const int DefaultClass = 11;
        rig.CheckResult(rig.CallMethod(BotSetDefaultClass, bot, 2, "class_cqb"), "none", "botsetdefaultclass(2, class_cqb)");
        int checkedSlots = 0;
        for (int slot = 0; slot < BgUnlockables.LOADOUTSLOT_COUNT; ++slot)
        {
            if (BgUnlockables.s_loadoutNames[slot] == null)
                continue;
            int expected = items.DefaultClassLoadout(DefaultClass * BgUnlockables.LOADOUTSLOT_COUNT + slot);
            if (expected == -1)
                expected = items.I16(BgUnlockables.defaultItemsOffset + slot * 2);
            if (expected < 0)
                continue;
            rig.CheckEqual(Slot(2, slot), expected, $"class_cqb default slot {slot}");
            ++checkedSlots;
        }
        rig.Check(checkedSlots > BgUnlockables.LOADOUTSLOT_COUNT / 2, $"the default class's slots were written and checked ({checkedSlots})");
        rig.Check(Slot(2, 0) > 0, "the default class has a primary weapon");

        // ---- botclassadditem on a clean class ----
        Array.Clear(g.ClientCac(Bot).StatBuffer);
        (int Index, int Group, int Slot, string Name)[] table = [.. Enumerable.Range(1, BgUnlockables.MAX_ITEMS - 1)
            .Select(i => (Index: i, Info: items.BG_UnlockablesGetItemInfo(i, 0)))
            .Where(t => t.Info >= 0 && (items.U8(t.Info + BgUnlockables.item_flags) & 1) == 0
                && items.BG_UnlockablesGetColStringForItemIndex(t.Index, 3) is { Length: > 1 })
            .Select(t => (t.Index, items.I32(t.Info + BgUnlockables.item_group), items.I32(t.Info + BgUnlockables.item_loadoutSlot),
                Encoding.Latin1.GetString(items.BG_UnlockablesGetColStringForItemIndex(t.Index, 3)!).TrimEnd('\0')))
            .Where(t => items.BG_UnlockablesGetItemIndexFromName(Encoding.Latin1.GetBytes(t.Item4)) == t.Index)];
        (int Index, int Group, int Slot, string Name)[] Pick(Func<(int Index, int Group, int Slot, string Name), bool> test) => [.. table.Where(test)];
        var primaries = Pick(t => t.Slot == 0 && t.Group != T6BotClassLoadout.GroupBonusCard);
        rig.Check(primaries.Length >= 2, "the item table has two primary weapons");

        // a primary goes to slot 0; the next primary finds it taken and goes to the secondary slot (10)
        rig.CheckResult(rig.CallMethod(BotClassAddItem, bot, Class, primaries[0].Name), "none", "add the first primary");
        rig.CheckEqual(Slot(Class, 0), primaries[0].Index, "first primary in slot 0");
        rig.CheckResult(rig.CallMethod(BotClassAddItem, bot, Class, primaries[1].Name), "none", "add the second primary");
        rig.CheckEqual(Slot(Class, 0), primaries[0].Index, "slot 0 keeps the first primary");
        rig.CheckEqual(Slot(Class, T6BotClassLoadout.SlotSecondary), primaries[1].Index, "second primary in the secondary slot");

        // a perk takes its slot; the same slot again takes the greed slot (+3)
        var perks = Pick(t => t.Group == T6BotClassLoadout.GroupSpecialty && t.Slot >= 0x15 && t.Slot <= 0x17);
        var sameSlotPerks = perks.GroupBy(p => p.Slot).FirstOrDefault(p => p.Count() >= 2)?.ToArray();
        rig.Check(sameSlotPerks != null, "the item table has two perks of one slot");
        if (sameSlotPerks != null)
        {
            rig.CheckResult(rig.CallMethod(BotClassAddItem, bot, Class, sameSlotPerks[0].Name), "none", "add a perk");
            rig.CheckEqual(Slot(Class, sameSlotPerks[0].Slot), sameSlotPerks[0].Index, "perk in its slot");
            rig.CheckResult(rig.CallMethod(BotClassAddItem, bot, Class, sameSlotPerks[1].Name), "none", "add a second perk of the slot");
            rig.CheckEqual(Slot(Class, sameSlotPerks[1].Slot + T6BotClassLoadout.SpecialtyGreedOffset), sameSlotPerks[1].Index,
                "second perk in the greed slot");
        }

        // bonus cards fill bonuscard1..3 in order; bonuscard_danger_close also makes the primary grenade count 2
        var cards = Pick(t => t.Group == T6BotClassLoadout.GroupBonusCard && !t.Name.Equals("bonuscard_danger_close", StringComparison.OrdinalIgnoreCase));
        rig.Check(cards.Length >= 2, "the item table has bonus cards");
        if (cards.Length >= 2)
        {
            rig.CheckResult(rig.CallMethod(BotClassAddItem, bot, Class, cards[0].Name), "none", "add a bonus card");
            rig.CheckResult(rig.CallMethod(BotClassAddItem, bot, Class, cards[1].Name), "none", "add a second bonus card");
            rig.CheckEqual(Slot(Class, T6BotClassLoadout.SlotBonusCard1), cards[0].Index, "bonus card 1");
            rig.CheckEqual(Slot(Class, T6BotClassLoadout.SlotBonusCard1 + 1), cards[1].Index, "bonus card 2");
        }
        var dangerClose = Pick(t => t.Name.Equals("bonuscard_danger_close", StringComparison.OrdinalIgnoreCase));
        rig.Check(dangerClose.Length == 1, "bonuscard_danger_close resolves by item name (column 3)");
        if (dangerClose.Length == 1 && cards.Length >= 2)
        {
            rig.CheckResult(rig.CallMethod(BotClassAddItem, bot, Class, "BonusCard_Danger_Close"), "none", "add bonuscard_danger_close");
            rig.CheckEqual(Slot(Class, T6BotClassLoadout.SlotBonusCard1 + 2), dangerClose[0].Index, "bonus card 3");
            rig.CheckEqual(Slot(Class, T6BotClassLoadout.SlotPrimaryGrenadeCount), 2, "danger close: primary grenade count 2");
        }

        // grenades: a primary grenade sets its count to 1; a special grenade's count is 1, then 2 once the slot is taken
        var lethals = Pick(t => t.Slot == T6BotClassLoadout.SlotPrimaryGrenade && t.Group != T6BotClassLoadout.GroupBonusCard);
        if (lethals.Length >= 1)
        {
            rig.CheckResult(rig.CallMethod(BotClassAddItem, bot, Class, lethals[0].Name), "none", "add a primary grenade");
            rig.CheckEqual(Slot(Class, T6BotClassLoadout.SlotPrimaryGrenade), lethals[0].Index, "primary grenade slot");
            rig.CheckEqual(Slot(Class, T6BotClassLoadout.SlotPrimaryGrenadeCount), 1, "primary grenade count 1");
        }
        var tacticals = Pick(t => t.Slot == T6BotClassLoadout.SlotSpecialGrenade && t.Group != T6BotClassLoadout.GroupBonusCard);
        if (tacticals.Length >= 1)
        {
            rig.CheckResult(rig.CallMethod(BotClassAddItem, bot, Class, tacticals[0].Name), "none", "add a special grenade");
            rig.CheckEqual(Slot(Class, T6BotClassLoadout.SlotSpecialGrenadeCount), 1, "first special grenade: count 1");
            rig.CheckResult(rig.CallMethod(BotClassAddItem, bot, Class, tacticals[0].Name), "none", "add a special grenade again");
            rig.CheckEqual(Slot(Class, T6BotClassLoadout.SlotSpecialGrenadeCount), 2, "second special grenade: count 2");
        }

        // class 0 clears the killstreak slots unless the item is a killstreak; a killstreak takes the first unusable slot
        var streaks = Pick(t => t.Group == T6BotClassLoadout.GroupKillstreak);
        rig.Check(streaks.Length >= 1, "the item table has killstreaks");
        if (streaks.Length >= 1)
        {
            rig.CheckResult(rig.CallMethod(BotClassAddItem, bot, 0, streaks[0].Name), "none", "add a killstreak to class 0");
            rig.CheckEqual(Slot(0, T6BotClassLoadout.SlotKillstreak1), streaks[0].Index, "killstreak in the first free killstreak slot");
            rig.CheckResult(rig.CallMethod(BotClassAddItem, bot, 0, primaries[0].Name), "none", "add a primary to class 0");
            rig.CheckEqual(Slot(0, T6BotClassLoadout.SlotKillstreak1), 0, "a non-killstreak item clears the killstreak slots of class 0");
        }

        // ---- botclassaddattachment: the attachment's position in the weapon's list, written to the named slot ----
        var withAttachments = primaries.Select(p => (Item: p, Info: items.BG_UnlockablesGetItemInfo(p.Index, 0)))
            .FirstOrDefault(p => items.U8(p.Info + BgUnlockables.item_numAttachments) > 1);
        rig.Check(withAttachments.Item.Name != null, "a primary weapon with attachments exists");
        if (withAttachments.Item.Name != null)
        {
            int attachment = (sbyte)items.U8(withAttachments.Info + BgUnlockables.item_attachments + 1);
            string attachmentName = Encoding.Latin1.GetString(BgWeaponAttachments.s_attachmentNames[attachment]);
            rig.CheckResult(rig.CallMethod(BotClassAddAttachment, bot, Class, withAttachments.Item.Name, attachmentName, "primaryattachment1"),
                "none", "add an attachment");
            rig.CheckEqual(Slot(Class, 1), 1, "primaryattachment1 holds the attachment's position in the weapon's list");
        }

        // ---- botclasssetweaponoption: camo / reticle of the primary (weapon 0) or the secondary ----
        rig.CheckResult(rig.CallMethod(BotClassSetWeaponOption, bot, Class, 0, "camo", 5), "none", "primary camo");
        rig.CheckEqual(Slot(Class, T6BotClassLoadout.SlotPrimaryCamo), 5, "primarycamo");
        rig.CheckResult(rig.CallMethod(BotClassSetWeaponOption, bot, Class, 0, "reticle", 3), "none", "primary reticle");
        rig.CheckEqual(Slot(Class, T6BotClassLoadout.SlotPrimaryReticle), 3, "primaryreticle");
        rig.CheckResult(rig.CallMethod(BotClassSetWeaponOption, bot, Class, 1, "camo", 4), "none", "secondary camo");
        rig.CheckEqual(Slot(Class, T6BotClassLoadout.SlotSecondaryCamo), 4, "secondarycamo");
        rig.CheckResult(rig.CallMethod(BotClassSetWeaponOption, bot, Class, 1, "reticle", 2), "none", "secondary reticle");
        rig.CheckEqual(Slot(Class, T6BotClassLoadout.SlotSecondaryReticle), 2, "secondaryreticle");
        rig.CheckResult(rig.CallMethod(BotClassSetWeaponOption, bot, Class, 0, "Camo", 6), "none", "the option compares case sensitively");
        rig.CheckEqual(Slot(Class, T6BotClassLoadout.SlotPrimaryCamo), 5, "an unknown option changes nothing");

        // ---- botleavegame: SV_DropClient(client, "EXE_DISCONNECTED", 1) (00824b18 005420d0) ----
        // The drop releases the bot's record (G_BotDisconnect 00521d00), so the suite binds level.bots to the bot arena as
        // G_InitBots does; then the slot is free and no longer a test client, and its entity is gone.
        // The rig loads no gametype script, so the disconnect callback (CodeCallback_PlayerDisconnect) has no thread to run.
        uint savedBots = g.LevelU32(GL.level_locals_t.bots);
        g.LevelU32(GL.level_locals_t.bots) = T6GameMemory.BotsAddress;
        IServerScriptRunner savedRunner = g.Scripts;
        g.Scripts = new NoServerScriptRunner();
        try
        {
            rig.CheckResult(rig.CallMethod(BotLeaveGame, bot), "none", "botleavegame on a bot drops the client");
        }
        finally
        {
            g.Scripts = savedRunner;
        }
        rig.CheckEqual(g.svs_clients[Bot].state, 0, "the dropped bot's slot is CS_FREE (a test client skips CS_ZOMBIE)");
        rig.Check(!g.svs_clients[Bot].bIsTestClient, "the slot is no longer a test client");
        rig.CheckEqual(g.mem.U8(T6GameMemory.Ent(Bot) + GE.r_inuse), (byte)0, "ClientDisconnect freed the bot's entity");
        rig.CheckEqual(g.mem.I32(T6GameMemory.Client(Bot) + GC.sess_connected), 0, "the game client is disconnected");
        g.LevelU32(GL.level_locals_t.bots) = savedBots;

        g.svs_clients[Bot].bIsTestClient = false;
        Array.Clear(g.ClientCac(Bot).StatBuffer);
    }
}
