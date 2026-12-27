using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// More player weapon builtins (t6mp handlers): switching and selecting weapons, the weapon enable / disable flags, the
// weapon lists and the ammo grants. Same prologue and conventions as T6WeaponPlayerBuiltins.cs.
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>psoffset of weapFlags in gclient_t (ps is at 0): the low dword the weapon enable / disable builtins edit.</summary>
    ref uint ClientWeapFlags(uint ent) => ref mem.U32(mem.U32(ent + GL.gentity_t.client) + (uint)GL.playerState_s.weapFlags);

    // ===== t6mp 0067d510: G_SelectWeapon(clientNum, weapon) (server 0062d470) =====
    // A reliable server command "%c %i" (0x68, the weapon data); a test client (SV_IsBot 00607480) also stores the weapon in
    // its bot record (level.bots[clientNum].weapon +0x4dc, written inline at 0067d54c), which Bot_UpdateWeapon 0057ee50
    // copies into the bot's usercmd. The transactions are T6BotWeaponSelection (replayed against the retail routines).
    internal void G_SelectWeapon(int clientNum, uint weapon) =>
        T6BotWeaponSelection.SelectWeapon(new BotWeaponCalls(this, 0, null), clientNum, weapon);

    /// <summary>The game side of <see cref="IBotWeaponCalls"/>: <paramref name="ps"/> is the player's state for the switch
    /// transactions (null for a bare G_SelectWeapon).</summary>
    sealed class BotWeaponCalls(T6ServerGame game, uint ent, T6PlayerState? ps) : IBotWeaponCalls
    {
        public bool IsBot(int clientNum) => game.SV_IsBot(clientNum);
        public void SendSelectCommand(int clientNum, uint weapon) => game.SV_GameSendServerCommand(clientNum, 1, $"{(char)0x68} {(int)weapon}");
        public void StoreBotWeapon(int clientNum, uint weapon) => game.Bot_SetWeapon(clientNum, weapon);
        public bool HasWeapon(uint weapon) => T6BgWeaponsPs.PlayerHasWeapon(ps!, weapon);
        public void ClearPlayerWeapon()
        {
            ps!.WeaponData = 0;
            game.StorePlayerState(ent, ps);
        }
        public int PlayerClientNum => ps!.ClientNum;
        public void ReturnInt(int value) => GscVm.Scr_AddInt(game.inst, value);
    }

    // The weapon parameter 0 of the select builtins: the weapon named by the string; no index is
    // Scr_VerifyWeaponIndex (t6mp 00553060: the "none" / "Unknown weapon name" errors on parameter 0).
    uint SelectWeaponParam() => WeaponParam(0);

    // ===== t6mp 00822410: Player_SwitchToWeapon(ent, immediate) (server 0057d000) =====
    // The weapon of parameter 0 (VerifyWeaponIndex when it has no index), then T6BotWeaponSelection.SwitchToWeapon: a test client
    // (SV_IsBot of s.number) holding the weapon stores it in its bot record (0082245a..00822460; no server command, ps.weapon
    // untouched, `immediate` unused) and the result is 1, else 0; a human holding it: immediate clears ps.weapon first, then
    // G_SelectWeapon (ps.clientNum), result 1; else 0.
    void Player_SwitchToWeapon(uint ent, bool immediate)
    {
        uint weapon = SelectWeaponParam();
        var ps = LoadPlayerState(ent);
        T6BotWeaponSelection.SwitchToWeapon(new BotWeaponCalls(this, ent, ps), T6GameMemory.EntNum(ent), immediate, weapon);
    }

    void RegisterPlayerWeaponBuiltins2()
    {
        // 0056f3c0 switchtoweapon(weapon) / 00822510 switchtoweaponimmediate(weapon).
        Method(0x0056f3c0, (g, entref) => g.Player_SwitchToWeapon(g.PlayerOfEntref(entref), false));
        Method(0x00822510, (g, entref) => g.Player_SwitchToWeapon(g.PlayerOfEntref(entref), true));

        // 00822dc0 setspawnweapon(weapon) (PlayerCmd_setSpawnWeapon 0057fa40): a registered weapon the player holds becomes
        // the current weapon (weaponstate 0, lastWeaponAltModeSwitch cleared); it and, for an ALTMODE weapon, its alt weapon
        // are marked "ever held" (the alt weapon also becomes lastWeaponAltModeSwitch); G_SelectWeapon (and, for a test client,
        // the bot record's weapon again); else the error
        // "Player does not have weapon %s".
        Method(0x00822dc0, (g, entref) => g.WithPlayerPs(entref, (ent, ps) =>
        {
            string name = g.ParamString(0);
            uint weapon = g.G_GetWeaponForFullName(name);
            if ((weapon & 0xff) < (uint)g.WeaponDefs.LastParsedWeaponIndex + 1 && T6BgWeaponsPs.PlayerHasWeapon(ps, weapon))
            {
                ps.WeaponData = weapon;
                ps.Weaponstate = 0;
                ps.LastWeaponAltModeSwitch = 0;
                T6BgWeaponsPs.PlayerSetEverHadWeapon(ps, weapon, true);
                if (g.WeaponDefs.Def(weapon).inventoryType == T6InventoryType.WEAPINVENTORY_ALTMODE)
                {
                    uint alt = T6BgWeapons.GetAltWeapon(g.WeaponDefs, weapon);
                    T6BgWeaponsPs.PlayerSetEverHadWeapon(ps, alt, true);
                    ps.LastWeaponAltModeSwitch = alt;
                }
                T6BotWeaponSelection.SetSpawnWeaponTail(new BotWeaponCalls(g, ent, ps), T6GameMemory.EntNum(ent), weapon);   // 00822eb5..00822ed3
                return;
            }
            GscVm.Scr_Error(g.inst, $"Player does not have weapon {name}", false);
        }));

        // The weapon flag switches (weapFlags low dword): 00827e70 disableweapons (|= 0x80; a diving player (pm_flags
        // 0x200000) also loses the dive: the flag cleared, jumpTime / velocity zeroed, lastDtpEnd = commandTime,
        // sprintButtonUpRequired = 0), 00827f20 enableweapons (&= ~0x80), 00827fe0 / 00828050 disable / enable the
        // offhand weapons (0x100), 008280c0 / 00828130 disable / enable weapon cycling (0x200).
        Method(0x00827e70, (g, entref) => g.WithPlayerPs(entref, (ent, ps) =>
        {
            ps.WeapFlags |= 0x80;
            if ((ps.PmFlags & 0x200000) != 0)
            {
                ps.PmFlags &= 0xffdfffff;
                ps.JumpTime = 0;
                ps.Velocity = System.Numerics.Vector3.Zero;
                ps.LastDtpEnd = ps.CommandTime;
                ps.SprintState.SprintButtonUpRequired = 0;
            }
        }));
        Method(0x00827f20, (g, entref) => g.ClientWeapFlags(g.PlayerOfEntref(entref)) &= 0xffffff7f);
        Method(0x00827fe0, (g, entref) => g.ClientWeapFlags(g.PlayerOfEntref(entref)) |= 0x100);
        Method(0x00828050, (g, entref) => g.ClientWeapFlags(g.PlayerOfEntref(entref)) &= 0xfffffeff);
        Method(0x008280c0, (g, entref) => g.ClientWeapFlags(g.PlayerOfEntref(entref)) |= 0x200);
        Method(0x00828130, (g, entref) => g.ClientWeapFlags(g.PlayerOfEntref(entref)) &= 0xfffffdff);

        // 004afcf0 getweaponslist([includeAlt]) (PlayerCmd_GetWeaponsList 00589b60): an array of the weapon names of the held
        // weapons (slot order) that are not ALTMODE (unless includeAlt) nor DWLEFTHAND nor the left half of a
        // playerAnimType-1 dual wield weapon.
        Method(0x004afcf0, (g, entref) =>
        {
            var ps = g.LoadPlayerState(g.PlayerOfEntref(entref));
            bool includeAlt = GscVm.Scr_GetNumParam(g.inst) != 0 && GscVm.Scr_GetInt(g.inst, 0) != 0;
            g.AddWeaponsList(ps, includeAlt, primariesOnly: false);
        });
        // 0053a5c0 getweaponslistprimaries() (PlayerCmd_GetWeaponsListPrimaries 00589cb0): only PRIMARY inventory weapons
        // (a carried killstreak weapon only in a zombies session).
        Method(0x0053a5c0, (g, entref) => g.AddWeaponsList(g.LoadPlayerState(g.PlayerOfEntref(entref)), false, primariesOnly: true));

        // 0065a3b0 givemaxammo(weapon) (PlayerCmd_giveMaxAmmo 0057d660): a held weapon gets the pool brought up to
        // BG_GetAmmoPlayerMax (Add_Ammo without filling the clip).
        Method(0x0065a3b0, (g, entref) => g.WithPlayerPs(entref, (ent, ps) =>
        {
            uint weapon = g.G_GetWeaponForFullName(g.ParamString(0));
            if (!T6BgWeaponsPs.PlayerHasWeapon(ps, weapon))
                return;
            int max = T6BgWeaponsAmmo.GetAmmoPlayerMax(g.WeaponDefs, g.WeaponDvarsLive(), ps, weapon, 0);
            int missing = max - T6BgWeaponsAmmo.GetAmmoNotInClip(g.WeaponDefs, ps, weapon);
            if (missing > 0)
                g.Add_Ammo(ps, weapon, missing, false);
        }));
        // 0064c780 givestartammo(weapon) (PlayerCmd_giveStartAmmo 0057d590): a held weapon gets its start ammo (G_InitializeAmmo as if newly given: hadWeapon 0).
        Method(0x0064c780, (g, entref) => g.WithPlayerPs(entref, (ent, ps) =>
        {
            uint weapon = g.G_GetWeaponForFullName(g.ParamString(0));
            if (T6BgWeaponsPs.PlayerHasWeapon(ps, weapon))
                g.G_InitializeAmmo(ps, weapon, false);
        }));
    }

    void AddWeaponsList(T6PlayerState ps, bool includeAlt, bool primariesOnly)
    {
        var defs = WeaponDefs;
        GscVm.Scr_MakeArray(inst);
        foreach (var slot in ps.HeldWeapons)
        {
            uint weapon = slot.Weapon;
            if (weapon == 0 || (weapon & 0xff) == 0)
                continue;
            var def = defs.Def(weapon);
            if (primariesOnly)
            {
                if (def.inventoryType != T6InventoryType.WEAPINVENTORY_PRIMARY || def.bIsCarriedKillstreakWeapon || def.inventoryType == T6InventoryType.WEAPINVENTORY_DWLEFTHAND)
                    continue;
            }
            else if ((!includeAlt && def.inventoryType == T6InventoryType.WEAPINVENTORY_ALTMODE) || def.inventoryType == T6InventoryType.WEAPINVENTORY_DWLEFTHAND)
                continue;
            if (T6BgWeapons.IsDualWield(defs, weapon) && def.playerAnimType == 1)
                continue;
            AddString(T6BgWeaponsAttach.GetWeaponName(defs, weapon));
            GscVm.Scr_AddArray(inst);
        }
    }
}
