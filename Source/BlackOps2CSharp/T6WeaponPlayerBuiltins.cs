using System.Text;
using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// The player weapon builtins (GSC player methods, t6mp handlers): giveweapon, takeweapon, hasweapon, getcurrentweapon,
// takeallweapons and the ammo accessors. Each starts with the player-method prologue (PlayerOfEntref: a non-entity is
// "not an entity", an entity without a client "entity %i is not a player"), then reads the weapon by its full name
// (G_GetWeaponForName: BG_GetWeaponForFullName with G_GetWeaponForName_Internal; no error for an unknown name).
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>Runs <paramref name="body"/> on the managed playerState of the method's player, stored back afterwards.</summary>
    void WithPlayerPs(scr_entref_t entref, Action<uint, T6PlayerState> body)
    {
        uint ent = PlayerOfEntref(entref);
        var ps = LoadPlayerState(ent);
        body(ent, ps);
        StorePlayerState(ent, ps);
    }

    void RegisterPlayerWeaponBuiltins()
    {
        // 005ff8a0 giveweapon(weapon [, model variant 0..15 [, weapon options]]) (server PlayerCmd_giveWeapon 0057a840).
        // The model variant selects weapDef->gunXModel[i] (a missing model falls back to 0); an out-of-range one is
        // the error "GiveWeapon called with an invalid model variant: %i, valid is 0-15". When the weapon was given: the
        // command letter 0x3f "1" (can-ignore) to the client and G_InitializeAmmo (t6mp 00821150).
        Method(0x005ff8a0, (g, entref) => g.WithPlayerPs(entref, (ent, ps) =>
        {
            uint weapon = g.G_GetWeaponForFullName(g.ParamString(0));
            bool hadWeapon = T6BgWeaponsPs.PlayerHasWeapon(ps, weapon);
            int altModelIndex = 0;
            uint options = 0;
            if (GscVm.Scr_GetNumParam(g.inst) >= 2)
            {
                int variant = GscVm.Scr_GetInt(g.inst, 1);
                if (variant < 0 || variant > 15)
                    GscVm.Scr_Error(g.inst, $"GiveWeapon called with an invalid model variant: {variant}, valid is 0-15", false);
                altModelIndex = g.WeaponDefs.HasGunModel(weapon, variant) ? variant : 0;
                if (GscVm.Scr_GetNumParam(g.inst) > 2)
                    options = (uint)GscVm.Scr_GetInt(g.inst, 2);
            }
            if (g.G_GivePlayerWeapon(ps, weapon, altModelIndex, options))
            {
                g.SV_GameSendServerCommand(T6GameMemory.EntNum(ent), 0, $"{(char)0x3f} \"1\"");
                g.G_InitializeAmmo(ps, weapon, hadWeapon);
            }
        }));

        // 006da120 takeweapon(weapon) (PlayerCmd_takeWeapon 0057bf80): the current weapon and the client's selected
        // weapon (sess.cmd.weapon) are cleared when it is the taken weapon, then BG_TakePlayerWeapon.
        Method(0x006da120, (g, entref) => g.WithPlayerPs(entref, (ent, ps) =>
        {
            uint weapon = g.G_GetWeaponForFullName(g.ParamString(0));
            if (weapon == ps.WeaponData)
            {
                ps.WeaponData = 0;
                g.SessCmdWeapon(ent) = 0;
            }
            T6BgWeaponsPs.TakePlayerWeapon(g.WeaponDefs, ps, weapon);
        }));

        // 00597bd0 hasweapon(weapon) (PlayerCmd_hasWeapon 0057cf10): BG_PlayerHasWeapon for a weapon with an index.
        Method(0x00597bd0, (g, entref) =>
        {
            uint ent = g.PlayerOfEntref(entref);
            var ps = g.LoadPlayerState(ent);
            uint weapon = g.G_GetWeaponForFullName(g.ParamString(0));
            GscVm.Scr_AddInt(g.inst, weapon != 0 && (weapon & 0xff) != 0 && T6BgWeaponsPs.PlayerHasWeapon(ps, weapon) ? 1 : 0);
        });

        // 00597dd0 getcurrentweapon() (PlayerCmd_getCurrentWeapon 0057c1b0): while the client is playing
        // (sessionState 0) and holds a weapon of an index other than 0 / 0xff, BG_GetWeaponName (00458190); else "none".
        Method(0x00597dd0, (g, entref) =>
        {
            uint ent = g.PlayerOfEntref(entref);
            uint client = g.mem.U32(ent + GL.gentity_t.client);
            var ps = g.LoadPlayerState(ent);
            uint index = ps.WeaponData & 0xff;
            if (g.mem.I32(client + (uint)(GL.gclient_t.sess + GL.clientSession_t.sessionState)) == 0 && index != 0 && index != 0xff)
                g.AddString(T6BgWeaponsAttach.GetWeaponName(g.WeaponDefs, ps.WeaponData));
            else
                g.AddString("none");
        });

        // 00668fb0 takeallweapons() (PlayerCmd_takeAllWeapons 0057c070): the current and selected weapons cleared, then
        // every held weapon (index set) taken through BG_TakePlayerWeapon, in slot order.
        Method(0x00668fb0, (g, entref) => g.WithPlayerPs(entref, (ent, ps) =>
        {
            ps.WeaponData = 0;
            g.SessCmdWeapon(ent) = 0;
            for (int i = 0; i < T6PlayerState.MaxHeldWeapons; ++i)
            {
                uint weapon = ps.HeldWeapons[i].Weapon;
                if (weapon != 0 && (weapon & 0xff) != 0)
                    T6BgWeaponsPs.TakePlayerWeapon(g.WeaponDefs, ps, weapon);
            }
        }));

        // 00825e80 setweaponammoclip(weapon, amount) (PlayerCmd_SetWeaponAmmoClip 00584f00): no weapon is 0; a weapon
        // that is not held is the error "Trying to give player ammo for weapon %s that they are not holding"; the amount
        // is clamped to 0..clip size; a dual wield weapon then sets its partner's clip to the clip size
        // (SetWeaponAmmoClipDualWield 00584e70).
        Method(0x00825e80, (g, entref) => g.WithPlayerPs(entref, (ent, ps) =>
        {
            uint weapon = g.G_GetWeaponForFullName(g.ParamString(0));
            int amount = GscVm.Scr_GetInt(g.inst, 1);
            if (weapon == 0 || (weapon & 0xff) == 0)
            {
                GscVm.Scr_AddInt(g.inst, 0);
                return;
            }
            var defs = g.WeaponDefs;
            var dvars = g.WeaponDvarsLive();
            if (T6BgWeaponsPs.GetHeldWeapon(ps, weapon) is null)
                GscVm.Scr_Error(g.inst, $"Trying to give player ammo for weapon {T6BgWeaponsAttach.GetWeaponName(defs, weapon)} that they are not holding", false);
            if (amount < 0)
                amount = 0;
            else if (T6BgWeaponsAmmo.GetClipSize(defs, dvars, weapon) < amount)
                amount = T6BgWeaponsAmmo.GetClipSize(defs, dvars, weapon);
            T6BgWeaponsAmmo.SetAmmoInClip(defs, ps, weapon, amount);
            if (T6BgWeapons.IsDualWield(defs, weapon))
            {
                uint dual = T6BgWeapons.GetDualWieldWeapon(defs, ps.WeaponData);
                if (dual != 0 && (dual & 0xff) != 0)
                {
                    if (T6BgWeaponsPs.GetHeldWeapon(ps, dual) is null)
                        GscVm.Scr_Error(g.inst, $"Trying to give player ammo for weapon {T6BgWeaponsAttach.GetWeaponName(defs, dual)} that they are not holding", false);
                    T6BgWeaponsAmmo.SetAmmoInClip(defs, ps, dual, T6BgWeaponsAmmo.GetClipSize(defs, dvars, dual));
                }
            }
        }));

        // 00825fb0 setweaponammostock(weapon, amount) (PlayerCmd_SetWeaponAmmoStock 00585080): a clip-only weapon sets its
        // clip (clamped to 0..clip size), others their pool (clamped to 0..BG_GetAmmoPlayerMax).
        Method(0x00825fb0, (g, entref) => g.WithPlayerPs(entref, (ent, ps) =>
        {
            uint weapon = g.G_GetWeaponForFullName(g.ParamString(0));
            int amount = GscVm.Scr_GetInt(g.inst, 1);
            if (weapon == 0 || (weapon & 0xff) == 0)
                return;
            var defs = g.WeaponDefs;
            var dvars = g.WeaponDvarsLive();
            if (defs.Def(weapon).bClipOnly)
            {
                int clip = T6BgWeaponsAmmo.GetClipSize(defs, dvars, weapon);
                if (clip <= amount)
                    amount = clip;
                T6BgWeaponsAmmo.SetAmmoInClip(defs, ps, weapon, amount < 1 ? 0 : amount);
                return;
            }
            int max = T6BgWeaponsAmmo.GetAmmoPlayerMax(defs, dvars, ps, weapon, 0);
            if (max <= amount)
                amount = max;
            T6BgWeaponsAmmo.SetAmmoInPool(defs, ps, weapon, amount < 1 ? 0 : amount, text => g.Com_Printf(0x1b, text));
        }));

        // 00826250 getweaponammoclip(weapon) (PlayerCmd_GetWeaponAmmoClip 005853f0): the clip count of a weapon with an
        // index (BG_GetAmmoInClip's slot walk), else 0.
        Method(0x00826250, (g, entref) =>
        {
            var ps = g.LoadPlayerState(g.PlayerOfEntref(entref));
            uint weapon = g.G_GetWeaponForFullName(g.ParamString(0));
            GscVm.Scr_AddInt(g.inst, weapon != 0 && (weapon & 0xff) != 0 ? T6BgWeaponsAmmo.GetAmmoInClip(g.WeaponDefs, ps, weapon) : 0);
        });

        // 008262f0 getweaponammostock(weapon) (PlayerCmd_GetWeaponAmmoStock 00585510): a clip-only weapon its clip count,
        // others the pool count; no weapon 0.
        Method(0x008262f0, (g, entref) =>
        {
            var ps = g.LoadPlayerState(g.PlayerOfEntref(entref));
            uint weapon = g.G_GetWeaponForFullName(g.ParamString(0));
            int count = 0;
            if (weapon != 0 && (weapon & 0xff) != 0)
                count = g.WeaponDefs.Def(weapon).bClipOnly
                    ? T6BgWeaponsAmmo.GetAmmoInClip(g.WeaponDefs, ps, weapon)
                    : T6BgWeaponsAmmo.GetAmmoNotInClip(g.WeaponDefs, ps, weapon);
            GscVm.Scr_AddInt(g.inst, count);
        });
    }
}
