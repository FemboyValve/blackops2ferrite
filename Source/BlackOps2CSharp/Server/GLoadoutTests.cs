using System.Text;
using T6.Content.LuiCod;

namespace T6.Game;

// G4 / R3 rig suite "loadout": the loadout player methods against the t6mp instruction sequences
// (00854660 / 00854680 / 00854a70 / 00854590 / 00854200 / 008216a0 / 00821750 / 00821870).
internal static class GLoadoutTests
{
    const uint GetLoadoutItem = 0x00854660, GetLoadoutItemRef = 0x00854680, GetLoadoutPerks = 0x00854a70,
        IsBonusCardActive = 0x00854590, IsItemLocked = 0x00854200, CalcPlayerOptions = 0x008216a0,
        SetPlayerRenderOptions = 0x00821750, NextPlayerRenderOption = 0x00821870;

    const int SystemLinkSession = 1 << 1;

    [HudSuite("loadout")]
    static void Loadout(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        using var isolate = rig.Isolate();                                                  // slot 5 is flagged a test client below
        LuiCodEngine engine = rig.ClientEngine;
        BgUnlockables items = engine.Unlockables;
        if (items.maxItem == 0)
            items.BG_UnlockableItemsInit();
        rig.SetModes(SystemLinkSession, 0);
        const int Player = 4, Bot = 5;
        rig.ConnectPlayer(Player, 1);
        rig.ConnectPlayer(Bot, 2);
        g.svs_clients[Bot].bIsTestClient = true;
        var self = new T6HudRig.EntityArg(Player);

        // ---- the class root: the client's stat buffer read with the profile's CAC state (005da030) ----
        int primary = Enumerable.Range(1, BgUnlockables.MAX_ITEMS - 1).FirstOrDefault(i =>
            items.BG_UnlockablesGetItemInfo(i, 0) is var info and >= 0 && items.I32(info + BgUnlockables.item_loadoutSlot) == 0
            && items.BG_UnlockablesGetColStringForItemIndex(i, 4) is { Length: > 1 });
        rig.Check(primary > 0, "the item table has a primary weapon item");
        byte[] buffer = new byte[engine.GamerProfile.exeSettings.Length];
        g.ReceiveClientStats(Player, buffer);
        var root = new BgCacRoot(g.ClientCac(Player).StatBuffer, engine.GamerProfile.exeProfileCACState);
        BgUnlockables.BG_UnlockablesSetLoadoutItem(root, 2, 0, primary);

        // getloadoutitem: the item set in class 2 slot "primary"; an unknown slot is -1.
        rig.CheckResult(rig.CallMethod(GetLoadoutItem, self, 2, "primary"), $"int:{primary}", "getloadoutitem(2, primary)");
        rig.CheckResult(rig.CallMethod(GetLoadoutItem, self, 2, "nosuchslot"), "int:-1", "getloadoutitem(2, unknown slot)");
        rig.CheckResult(rig.CallMethod(GetLoadoutItem, new T6HudRig.EntityArg(200), 2, "primary"),
            "error:getloadoutitem: entity must be a player entity", "getloadoutitem on a non-player entity");
        rig.CheckResult(rig.CallMethod(GetLoadoutItem, new T6HudRig.EntityArg(Player, 1), 2, "primary"), "error:not an entity",
            "getloadoutitem on a hud elem reference");

        // getloadoutitemref: the reference string (item column 4), "weapon_null_mp" for no item.
        string? reference = items.BG_UnlockablesGetColStringForItemIndex(primary, 4) is { } r ? Encoding.Latin1.GetString(r).TrimEnd((char)0) : null;
        rig.CheckResult(rig.CallMethod(GetLoadoutItemRef, self, 2, "primary"), $"string:{reference}", "getloadoutitemref(2, primary)");
        rig.CheckResult(rig.CallMethod(GetLoadoutItemRef, self, 2, "nosuchslot"), "string:weapon_null_mp", "getloadoutitemref(unknown slot)");

        // getloadoutperks: an array (the object is pushed); a non-player is the error.
        T6HudRig.Result perks = rig.CallMethod(GetLoadoutPerks, self, 2);
        rig.Check(!perks.Failed && perks.Value == "object21", $"getloadoutperks(2) pushes an array ({perks})");
        rig.CheckResult(rig.CallMethod(GetLoadoutPerks, new T6HudRig.EntityArg(200), 2), "error:getloadoutperks: entity must be a player entity",
            "getloadoutperks on a non-player entity");

        // isbonuscardactive: bots 0; card > 7 / class > 14 are errors; a class above 10 is 0; the client's table decides.
        rig.CheckResult(rig.CallMethod(IsBonusCardActive, new T6HudRig.EntityArg(Bot), 1, 1), "int:0", "isbonuscardactive of a test client");
        rig.CheckResult(rig.CallMethod(IsBonusCardActive, self, 8, 1), "error:AddBonusCardStat: Invalid bonuscard.", "bonus card 8");
        rig.CheckResult(rig.CallMethod(IsBonusCardActive, self, 1, 15), "error:AddBonusCardStat: Invalid loadoutClass.", "class 15");
        rig.CheckResult(rig.CallMethod(IsBonusCardActive, self, 1, 12), "int:0", "class 12 answers 0");
        rig.CheckResult(rig.CallMethod(IsBonusCardActive, self, 2, 3), "int:0", "card 2 / class 3 inactive");
        g.ClientCac(Player).BonusCardsActive[3] = 1 << 2;
        rig.CheckResult(rig.CallMethod(IsBonusCardActive, self, 2, 3), "int:1", "card 2 / class 3 active in the client's table");
        rig.CheckResult(rig.CallMethod(IsBonusCardActive, self, 2, 10), "int:0", "class 10 is never active (005c0450: class >= 10)");

        // isitemlocked: parameter count, item bounds, the rank / prestige test (00481880) outside offline modes.
        rig.CheckResult(rig.CallMethod(IsItemLocked, self), "error:isItemLocked: takes one parameter.", "isitemlocked without a parameter");
        rig.CheckResult(rig.CallMethod(IsItemLocked, new T6HudRig.EntityArg(200), 5), "error:isItemLocked: entity must be a player entity",
            "isitemlocked on a non-player");
        rig.CheckResult(rig.CallMethod(IsItemLocked, self, 0), "int:0", "item 0 is never locked");
        engine.clientUIActiveFlags = 1;
        int levelItem = Enumerable.Range(1, BgUnlockables.MAX_ITEMS - 1).FirstOrDefault(i =>
            items.BG_UnlockablesGetItemInfo(i, 0) is var info and >= 0 && (sbyte)items.U8(info + BgUnlockables.item_unlockLevel) > 3
            && (sbyte)items.U8(info + BgUnlockables.item_unlockPLevel) >= 0);
        rig.Check(levelItem != 0, "the item table has an item with a level requirement");
        rig.CheckResult(rig.CallMethod(IsItemLocked, self, levelItem), "int:0", "system link: nothing is locked by rank");
        rig.SetModes(0, 0);
        uint client = T6GameMemory.Client(Player);
        g.mem.I32(client + GCH.Rank) = 0;
        g.mem.I32(client + GCH.Prestige) = 0;
        rig.CheckResult(rig.CallMethod(IsItemLocked, self, levelItem), "int:1", "rank 0 does not meet the item's level");
        g.mem.I32(client + GCH.Rank) = 100;
        rig.CheckResult(rig.CallMethod(IsItemLocked, self, levelItem), "int:0", "rank 100 meets it");
        engine.clientUIActiveFlags = 0;
        g.mem.I32(client + GCH.Rank) = 0;
        rig.CheckResult(rig.CallMethod(IsItemLocked, self, levelItem), "int:0", "no active local client: not locked");
        rig.SetModes(SystemLinkSession, 0);

        // calcplayeroptions / setplayerrenderoptions / nextplayerrenderoption.
        rig.CheckResult(rig.CallMethod(CalcPlayerOptions, self, 2), "int:0", "calcplayeroptions(class)");
        rig.CheckResult(rig.CallMethod(CalcPlayerOptions, self), "int:0", "calcplayeroptions()");
        rig.CheckResult(rig.CallMethod(CalcPlayerOptions, new T6HudRig.EntityArg(200), 2), "error:entity 200 is not a player", "calcplayeroptions non-player");
        rig.CheckResult(rig.CallMethod(SetPlayerRenderOptions, self, 0x1234), "none", "setplayerrenderoptions");
        rig.CheckEqual(g.mem.I32(client + GL.playerState_s.renderOptions), 0x1234, "ps.renderOptions");
        rig.CheckResult(rig.CallMethod(SetPlayerRenderOptions, new T6HudRig.EntityArg(200), 1), "error:entity 200 is not a player", "setplayerrenderoptions non-player");
        rig.CheckResult(rig.CallMethod(NextPlayerRenderOption, self, "camo"),
            "error:NextPlayerRenderOption takes 2 arguments: <optionName> <forward>", "nextplayerrenderoption argument count");
        rig.CheckResult(rig.CallMethod(NextPlayerRenderOption, self, "bogus", 1),
            "error:NextPlayerRenderOption: Unknown option name: 'bogus'", "nextplayerrenderoption unknown option");
    }
}
