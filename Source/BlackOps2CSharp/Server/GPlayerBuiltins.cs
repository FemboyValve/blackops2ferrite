using System.Numerics;
using System.Text;
using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// The player-state builtins of g_client_script_cmd_mp / g_scr_main_mp: the methods that read or write a player's
// playerState / client state / controls (buttons, stance, movement permissions, view angles, eye, sprint, EMP, ...).
// Each handler is transcribed from its t6mp disassembly (the address is in its banner); the dedicated server's recovered
// PlayerCmd_* names (g_client_script_cmd_mp.cpp) are the guide. The game memory is the authority: the playerState bridge
// (T6PlayerStateBridge, GClientThink.cs) loads it into the managed model at every think, so a builtin writes gclient_t.ps
// in place. Docs/T6PlayerBuiltins.md is the ledger.
// ============================================================================

/// <summary>gclient_t.flags bits the player builtins set (t6mp client + 0x5684); ClientEndFrame (00575ec0) copies the first and
/// third into pm_flags / otherFlags.</summary>
internal static class ClientFlags
{
    /// <summary>freezecontrols (00827c10): ClientEndFrame sets pm_flags 0x800 (T6PmFlags.WeaponFrozen2) from it.</summary>
    public const uint FreezeControls = 0x4;
    /// <summary>disableusability / enableusability (00827d90 / 00827e00).</summary>
    public const uint DisableUsability = 0x8;
    /// <summary>freezecontrolsallowlook: ClientEndFrame sets otherFlags 0x400 from it.</summary>
    public const uint FreezeControlsAllowLook = 0x10;
}

/// <summary>The script-visible button masks, per button_bits dword (the retail bitarray is two dwords).</summary>
internal static class ScriptButtons
{
    /// <summary>Dword 0: +attack (bit 31, 0053c480), +melee (29, 00580800), +frag (17, 006db910), the secondary offhand
    /// (16, 0050b310), +jump (21, 004817f0; the movement lane's T6ButtonBits.Jump).</summary>
    public const uint Attack = 1u << 31, Melee = 1u << 29, Frag = 1u << 17, SecondaryOffhand = 1u << 16, Jump = 1u << 21;
    /// <summary>Dword 1: action slot four (bit 15, 005f3840) and the inventory button (bit 10, 00665780).</summary>
    public const uint ActionSlotFour = 1u << 15, Inventory = 1u << 10;
}

/// <summary>playerState_s bits and values the player builtins test or write (each with the t6mp handler that does).</summary>
internal static class PlayerScriptBits
{
    /// <summary>ps.weapFlags: the offhand weapon is in hand (bit 1) or a second offhand state (bit 18); isusingoffhand (004234c0)
    /// tests the pair (0x40002).</summary>
    public const uint UsingOffhandMask = 0x40002;
    /// <summary>ps.otherFlags bit 6: the player is EMP jammed (isempjammed 00846ee0 / setempjammed 00846e20).</summary>
    public const uint OtherFlagsEmpJammed = 0x40;
    /// <summary>ps.eFlags2 bit 19: the EMP effect shown to the player (setempjammed 00846e20).</summary>
    public const uint EFlags2EmpJammed = 0x80000;
    /// <summary>ps.eFlags2 bit 12: the GPS jammer is active near the player (gpsjammeractive 0061aaf0 / gpsjammerinactive 006fa2b0).</summary>
    public const uint EFlags2GpsJammer = 0x1000;
    /// <summary>ps.eFlags2 bit 9: the spawn protection shield (spawnprotectionactive 0041dd60 / spawnprotectioninactive 006c1a30).</summary>
    public const uint EFlags2SpawnProtection = 0x200;
    /// <summary>ps.eFlags2 bit 1: a remote-controlled entity (isremotecontrolling 00825720 tests it with LinkedControl).</summary>
    public const uint EFlags2RemoteControl = 0x2;
    /// <summary>The perk the EMP jam ignores (setempjammed 00846e20: BG_HasPerk(ps, 0x20), specialty_immuneemp).</summary>
    public const int PerkImmuneEmp = 0x20;
    /// <summary>ps.linkFlags bit 1: the linked view offset is enabled (playerlinkedoffsetenable 008445f0).</summary>
    public const uint LinkFlagOffsetEnable = 0x2;
    /// <summary>ps.linkFlags bit 2: linked with PlayerLinkWeaponViewToDelta (playerlinkedsetusebaseangleforviewclamp 008446f0).</summary>
    public const uint LinkFlagWeaponViewDelta = 0x4;
    /// <summary>ps.viewHeightTarget of the crouch and prone stances (setstance 0084b7a0; the movement lane's T6Prone.CrouchViewHeight
    /// / ProneViewHeight).</summary>
    public const int CrouchViewHeight = 0x28, ProneViewHeight = 0xb;
    /// <summary>The stance events setstance raises (EV_STAND / EV_CROUCH / EV_PRONE: 8, 9, 0xa; 0084b7a0).</summary>
    public const int EventStand = 8, EventCrouch = 9, EventProne = 0xa;
    /// <summary>The cap of setsprintduration / setsprintcooldown seconds (005dd890 / 004afe30: "duration must be &lt; %d", 0x3fff).</summary>
    public const int SprintSecondsLimit = 0x3fff;
    public const float SprintSecondsLimitF = 16383.0f;
    /// <summary>__real@447a0000: seconds to milliseconds (005dd890, 004afe30).</summary>
    public const float MillisecondsPerSecond = 1000.0f;
    /// <summary>weapDef.guidedMissileType of the hellfire (controlled) missile (G_IsClientControlledMissile 005e2063).</summary>
    public const int GuidedMissileControlled = T6GuidedMissile.MISSILE_GUIDANCE_HELLFIRE;
}

/// <summary>The gentity members the player builtins write (offsets in GameLayout.g.cs; the meaning from the t6mp handler).</summary>
internal static class EntityScriptBits
{
    /// <summary>gentity_t.flags bit 9: setHintLowPriority (sethintlowpriority 0084bce0).</summary>
    public const uint FlagHintLowPriority = 0x200;
    /// <summary>entityState_s.lerp.eFlags2 bit 13: the turret / AI laser (laseron 0084adf0 / laseroff 0084ae10).</summary>
    public const uint EFlags2Laser = 0x2000;
    /// <summary>entityState_s.lerp.eFlags bit 11: aim assist target (enableaimassist 005bcc70).</summary>
    public const uint EFlagsAimAssist = 0x800;
    /// <summary>entityState_s.lerp.eFlags bit 6: the entity fires a fake shot (fakefire 0084ac50).</summary>
    public const uint EFlagsFakeFire = 0x40;
    /// <summary>The turret info flag startfiring / stopfiring set (0084ae70 / 0084aed0; TurretInfo + 8 bit 2).</summary>
    public const uint TurretFiring = 0x4;
    public const int TurretInfoFlags = 8;
}

internal sealed partial class T6ServerGame
{
    void RegisterPlayerBuiltins()
    {
        RegisterPlayerButtons();
        RegisterPlayerStateQueries();
        RegisterPlayerPermissions();
        RegisterPlayerStanceAndView();
        RegisterPlayerMisc();
        RegisterPlayerCorpseBuiltins();
        RegisterPlayerBots();
        RegisterPlayerLinkBuiltins();                                                       // GPlayerLink.cs
        RegisterPlayerSettings();                                                           // GPlayerLink.cs
        RegisterPerkMethods();                                                              // GPlayerPerks.cs
        RegisterShellShockMethods();                                                        // GPlayerShellShock.cs
    }

    // ---- prologues ----

    /// <summary>The client of a player method's entity (the PlayerCmd_* prologue, then gentity.client).</summary>
    uint PlayerClientOfEntref(scr_entref_t entref) => mem.U32(PlayerOfEntref(entref) + GE.client);

    // ===== t6mp 006f7940: the strict player prologue (getmovespeedscale / setmovespeedscale) =====
    // An entity without a client is the script error "only valid on players; called on entity %i at %.0f %.0f %.0f classname
    // %s targetname %s\n" (a missing targetname prints "<undefined>"). Returns the entity.
    uint StrictPlayerOfEntref(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        if (mem.U32(ent + GE.client) != 0)
            return ent;
        ushort targetname = mem.U16(ent + GE.targetname);
        string target = targetname == 0 ? "<undefined>" : ScriptStringForFormat(targetname);
        string classname = ScriptStringForFormat(mem.U16(ent + GE.classname));
        // printf's %.0f: the VS2010 CRT rounds a decimal tie away from zero.
        string F0(float v) => Math.Round((double)v, MidpointRounding.AwayFromZero).ToString("F0", System.Globalization.CultureInfo.InvariantCulture);
        GscVm.Scr_Error(inst, "only valid on players; called on entity " + entref.entnum + " at " +
            F0(mem.F32(ent + GE.r_currentOrigin)) + " " + F0(mem.F32(ent + GE.r_currentOrigin + 4)) + " " +
            F0(mem.F32(ent + GE.r_currentOrigin + 8)) + " classname " + classname + " targetname " + target + "\n", false);
        return ent;
    }

    // ===== t6mp 004be5b0: the text of a script string for a %s (index 0 is NULL, which printf prints as "(null)") =====
    string ScriptStringForFormat(ushort id) => id == 0 ? "(null)" : S(sl.SL_ConvertToString(id));

    static void AddBool(GscInstance inst, bool value) => GscVm.Scr_AddInt(inst, value ? 1 : 0);

    // ---- the button queries ----

    /// <summary>A button is pressed when its bit is set in button_bitsSinceLastFrame (the edges since the last frame) or
    /// button_bits (the held buttons) of that dword.</summary>
    bool ScriptButtonPressed(uint client, int dword, uint mask)
    {
        uint sinceLastFrame = mem.U32(CF(client, GL.gclient_t.button_bitsSinceLastFrame) + (uint)dword * 4);
        uint held = mem.U32(CF(client, GL.gclient_t.button_bits) + (uint)dword * 4);
        return ((sinceLastFrame | held) & mask) != 0;
    }

    void ButtonQuery(uint address, int dword, uint mask) =>
        Method(address, (g, e) => AddBool(g.inst, g.ScriptButtonPressed(g.PlayerClientOfEntref(e), dword, mask)));

    void RegisterPlayerButtons()
    {
        RegisterAdditionalPlayerButtons();
        ButtonQuery(0x0053c480, 0, ScriptButtons.Attack);                       // attackbuttonpressed
        ButtonQuery(0x00580800, 0, ScriptButtons.Melee);                        // meleebuttonpressed
        ButtonQuery(0x004817f0, 0, ScriptButtons.Jump);                         // jumpbuttonpressed
        ButtonQuery(0x006db910, 0, ScriptButtons.Frag);                         // fragbuttonpressed
        ButtonQuery(0x0050b310, 0, ScriptButtons.SecondaryOffhand);             // secondaryoffhandbuttonpressed
        ButtonQuery(0x005f3840, 1, ScriptButtons.ActionSlotFour);               // actionslotfourbuttonpressed
        ButtonQuery(0x00665780, 1, ScriptButtons.Inventory);                    // inventorybuttonpressed
    }

    // ---- the state queries ----

    void RegisterPlayerStateQueries()
    {
        // 00821c10 isfiring / 00821cc0 ismeleeing / 00821df0 isreloading: ps.weaponstate (+0x1d0) in the state class (T6WeaponStates:
        // firing + rechamber + continuous fire / melee / reload). isthrowinggrenade (00821ea0, offhand states) is the weapon lane's
        // (T6WeaponPlayerBuiltins4.cs).
        Method(0x00821c10, (g, e) => AddBool(g.inst, T6WeaponStates.IsFiringOrRechamber(g.PlayerWeaponstate(e)) || T6WeaponStates.IsMelee(g.PlayerWeaponstate(e))));
        Method(0x00821cc0, (g, e) => AddBool(g.inst, T6WeaponStates.IsMelee(g.PlayerWeaponstate(e))));
        Method(0x00821df0, (g, e) => AddBool(g.inst, T6WeaponStates.IsReload(g.PlayerWeaponstate(e))));
        // 004234c0 isusingoffhand: ps.weapFlags (+0x10) & 0x40002.
        Method(0x004234c0, (g, e) => AddBool(g.inst, (g.mem.U32(g.PlayerClientOfEntref(e) + GL.playerState_s.weapFlags) & PlayerScriptBits.UsingOffhandMask) != 0));
        // 00825720 isremotecontrolling: ps.eFlags2 (+0x100) has LinkedControl (0x10000000) or the remote bit (2).
        Method(0x00825720, (g, e) => AddBool(g.inst, (g.mem.U32(g.PlayerClientOfEntref(e) + GL.playerState_s.eFlags2) &
            (EntityFlags2.LinkedControl | PlayerScriptBits.EFlags2RemoteControl)) != 0));
        // 0041f4e0 isonladder / 00633430 ismantling: ps.pm_flags (+0xc) ladder / mantle bit.
        Method(0x0041f4e0, (g, e) => AddBool(g.inst, (g.mem.U32(g.PlayerClientOfEntref(e) + GL.playerState_s.pm_flags) & T6PmFlags.Ladder) != 0));
        Method(0x00633430, (g, e) => AddBool(g.inst, (g.mem.U32(g.PlayerClientOfEntref(e) + GL.playerState_s.pm_flags) & T6PmFlags.Mantle) != 0));
        // 00846ee0 isempjammed: the entity prologue (no "not a player" test), the error "IsEMPJammed: Entity must be a player
        // entity", then ps.otherFlags (+0x18) bit 6.
        Method(0x00846ee0, (g, e) =>
        {
            uint ent = g.EntityOfEntref(e);
            if (g.mem.U32(ent + GE.client) == 0)
                GscVm.Scr_Error(g.inst, "IsEMPJammed: Entity must be a player entity", false);
            AddBool(g.inst, (g.mem.U32(g.mem.U32(ent + GE.client) + GL.playerState_s.otherFlags) & PlayerScriptBits.OtherFlagsEmpJammed) != 0);
        });
        // 00859010 issprinting: "IsSprinting can only be called on a player." without a client; else BG_IsSprinting (00446e40):
        // sprintState.lastSprintStart != 0 and later than lastSprintEnd.
        Method(0x00859010, (g, e) =>
        {
            uint ent = g.EntityOfEntref(e);
            uint client = g.mem.U32(ent + GE.client);
            if (client == 0)
                GscVm.Scr_Error(g.inst, "IsSprinting can only be called on a player.", false);
            AddBool(g.inst, g.BG_IsSprinting(client));
        });
        // 00858e80 isonground([forceWorld]): a player on a turret / in a vehicle is grounded; else groundEntityNum (the playerState's
        // for a client, the entity state's otherwise): the world (0x3fe) is ground; none (0x3ff) is not; any other entity is ground
        // unless the optional parameter asks for the world only.
        Method(0x00858e80, (g, e) => g.ScriptEnt_IsOnGround(e));
        // 004a8ad0 playerads: ps.fWeaponPosFrac (+0x1e0). 00825630 getplayerviewheight: ps.viewHeightCurrent (+0x208).
        Method(0x004a8ad0, (g, e) => GscVm.Scr_AddFloat(g.inst, g.mem.F32(g.PlayerClientOfEntref(e) + GL.playerState_s.fWeaponPosFrac)));
        Method(0x00825630, (g, e) => GscVm.Scr_AddFloat(g.inst, g.mem.F32(g.PlayerClientOfEntref(e) + GL.playerState_s.viewHeightCurrent)));
        // 00848ff0 getmovespeedscale: sess.moveSpeedScaleMultiplier (+0x54e0), the strict player prologue.
        Method(0x00848ff0, (g, e) => GscVm.Scr_AddFloat(g.inst, g.mem.F32(g.mem.U32(g.StrictPlayerOfEntref(e) + GE.client) + GC.sess_moveSpeedScaleMultiplier)));
        // 005bfb90 needsrevive is in the control group below.
    }

    int PlayerWeaponstate(scr_entref_t entref) => mem.I32(PlayerClientOfEntref(entref) + GL.playerState_s.weaponstate);

    // ===== t6mp 00446e40: BG_IsSprinting(ps) =====
    bool BG_IsSprinting(uint client)
    {
        int lastSprintStart = mem.I32(client + GL.playerState_s.sprintState + GL.SprintState.lastSprintStart);
        return lastSprintStart != 0 && lastSprintStart > mem.I32(client + GL.playerState_s.sprintState + GL.SprintState.lastSprintEnd);
    }

    // ===== t6mp 00858e80: isonground =====
    void ScriptEnt_IsOnGround(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        bool worldOnly = false;
        if (GscVm.Scr_GetNumParam(inst) >= 1)
            worldOnly = GscVm.Scr_GetInt(inst, 0) != 0;
        uint client = mem.U32(ent + GE.client);
        int groundEntityNum;
        if (client != 0)
        {
            if ((mem.U32(client + GL.playerState_s.eFlags) & (EntityFlags.TurretMask | EntityFlags.InVehicle)) != 0)
            {
                GscVm.Scr_AddInt(inst, 1);
                return;
            }
            groundEntityNum = mem.I32(client + GL.playerState_s.groundEntityNum);
        }
        else
            groundEntityNum = mem.U16(ent + GE.s_groundEntityNum);
        bool onGround = groundEntityNum == T6GameMemory.ENTITYNUM_WORLD
            || (!worldOnly && groundEntityNum != T6GameMemory.ENTITYNUM_NONE);
        GscVm.Scr_AddInt(inst, onGround ? 1 : 0);
    }

    // ---- movement permissions and client flags ----

    /// <summary>An allow* method that owns one "denied" bit of ps.pm_flags: the parameter clears (allowed) or sets (denied) it,
    /// and the previous permission (the bit was clear) is the result.</summary>
    void PmFlagPermission(uint address, uint deniedBit) => Method(address, (g, e) =>
    {
        uint client = g.PlayerClientOfEntref(e);
        bool wasAllowed = (g.mem.U32(client + GL.playerState_s.pm_flags) & deniedBit) == 0;
        if (GscVm.Scr_GetInt(g.inst, 0) != 0)                                                   // 004e5920
            g.mem.U32(client + GL.playerState_s.pm_flags) &= ~deniedBit;
        else
            g.mem.U32(client + GL.playerState_s.pm_flags) |= deniedBit;
        AddBool(g.inst, wasAllowed);                                                            // 00523b50
    });

    void RegisterPlayerControlBuiltins()
    {
        // 004c12a0 allowjump / 00416040 allowstand / 005f7570 allowcrouch / 0054d400 allowprone / 00481a10 allowlean /
        // 00828500 allowmelee (bool): pm_flags bits 19 / 23 / 24 / 25 / 28 / 29 deny the action.
        PmFlagPermission(0x004c12a0, 0x80000);
        PmFlagPermission(0x00416040, 0x800000);
        PmFlagPermission(0x005f7570, 0x1000000);
        PmFlagPermission(0x0054d400, 0x2000000);
        PmFlagPermission(0x00481a10, 0x10000000);
        PmFlagPermission(0x00828500, 0x20000000);
        // 005c2a90 allowads(bool): ps.weapFlags bit 5 denies aiming; the previous permission is the result. Denying also leaves
        // the sights (0043b6b0: the predictable event 0x11 and pm_flags bit 4 cleared).
        Method(0x005c2a90, (g, e) => g.WithPlayerPs(e, (ent, ps) =>
        {
            bool wasAllowed = (ps.WeapFlags & 0x20) == 0;                                       // 005c2aea
            if (GscVm.Scr_GetInt(g.inst, 0) != 0)                                               // 005c2b0a 004e5920
                ps.WeapFlags &= ~0x20u;                                                         // 005c2b1f
            else
            {
                ps.WeapFlags |= 0x20;                                                           // 005c2b31
                T6PmoveEvents.AddPredictableEvent(ps, 0x11, 0);                                 // 005c2b3f 0043b6b0 -> 004c9130 -> 00682a60
                ps.PmFlags &= ~0x10u;                                                           // 0043b6bd
            }
            AddBool(g.inst, wasAllowed);                                                        // 005c2b51 / 005c2b61
        }));
        // 00827c90 freezecontrolsallowlook(bool): client.flags (+0x5684) bit 4; 00827d10 arecontrolsfrozen(): bit 2.
        Method(0x00827c90, (g, e) => g.SetClientFlag(g.PlayerClientOfEntref(e), ClientFlags.FreezeControlsAllowLook, GscVm.Scr_GetInt(g.inst, 0) != 0));
        Method(0x00827d10, (g, e) => AddBool(g.inst, (g.mem.U32(CF(g.PlayerClientOfEntref(e), GL.gclient_t.flags)) & ClientFlags.FreezeControls) != 0));
        // 00829770 enableinvulnerability() / 008297e0 disableinvulnerability(): ps.otherFlags bit 0.
        Method(0x00829770, (g, e) => g.mem.U32(g.PlayerClientOfEntref(e) + GL.playerState_s.otherFlags) |= 1);
        Method(0x008297e0, (g, e) => g.mem.U32(g.PlayerClientOfEntref(e) + GL.playerState_s.otherFlags) &= ~1u);
        // 005e6cf0 setspreadoverride(spread): 1..63, else the parameter error; ps.spreadOverride and state 2.
        Method(0x005e6cf0, (g, e) =>
        {
            uint client = g.PlayerClientOfEntref(e);
            int spread = GscVm.Scr_GetInt(g.inst, 0);                                           // 005e6d44 004e5920
            if (spread <= 0)
            {
                GscVm.Scr_ParamError(g.inst, 0, "setspreadoverride: spread must be > 0");       // 005e6d59 00645aa0
                return;
            }
            if (spread >= 0x40)
            {
                GscVm.Scr_ParamError(g.inst, 0, $"setspreadoverride: spread must be < {0x40}"); // 005e6d79
                return;
            }
            g.mem.I32(client + GL.playerState_s.spreadOverride) = spread;                       // 005e6d89
            g.mem.I32(client + GL.playerState_s.spreadOverrideState) = 2;                       // 005e6d95
        });
        // 006b0d30 resetspreadoverride(): state 1 and ps.aimSpreadScale back to 255.
        Method(0x006b0d30, (g, e) =>
        {
            uint client = g.PlayerClientOfEntref(e);
            g.mem.I32(client + GL.playerState_s.spreadOverrideState) = 1;                       // 006b0d8e
            g.mem.F32(client + GL.playerState_s.aimSpreadScale) = 255.0f;                       // 006b0d9e (c26de8)
        });
        // 00824d10 forcegrenadethrow() -> 00824b30: a grenade being prepared, held or cooked (weaponstate 0x16 / 0x17 / 0x1a)
        // is thrown: state 0x18, weaponTime = BG_GetFireTime(offhand) (005d24b0), weapFlags |= 2, weaponDelay = the offhand
        // weapon's iFireDelay, and the throw animation (PM_StartWeaponAnim 0043d170: weapAnim keeps its toggle bit, anim 2).
        Method(0x00824d10, (g, e) => g.WithPlayerPs(e, (ent, ps) =>
        {
            if (ps.Weaponstate is not (0x16 or 0x17 or 0x1a))                                   // 00824b48..00824b55
                return;
            var def = g.WeaponDefs.Def(ps.OffHandWeaponData);                                       // 00824b38 005846f0
            ps.Weaponstate = 0x18;                                                              // 00824b5e
            ps.WeaponTime = T6BgWeapons.GetFireTime(g.WeaponDefs, ps.OffHandWeaponData);            // 00824b68 005d24b0
            ps.WeapFlags |= 2;                                                                  // 00824b7b
            ps.WeaponDelay = def.iFireDelay;                                                    // 00824b82
            if (ps.PmType < 10)
                ps.WeapAnim = (~ps.WeapAnim & 0x400) | 2;                                       // 00824b88 0043d170
        }));
        // 00825220 suicide(): the entity's health, ps.stats[0] (health), eFlags2 bit 28 and linkFlags bit 2 are cleared, then
        // player_die(self, self, self, 100000, MOD_SUICIDE 0xd, no weapon, no direction, hit location 0, time offset 0).
        Method(0x00825220, (g, e) =>
        {
            uint ent = g.PlayerOfEntref(e);
            uint client = g.mem.U32(ent + GE.client);
            g.mem.I32(ent + GE.health) = 0;                                                     // 0082527e (+0x1a8)
            g.mem.I32(client + GL.playerState_s.stats) = 0;                                     // 00825284
            g.mem.U32(client + GL.playerState_s.eFlags2) &= 0xefffffff;                         // 00825290
            g.mem.U32(client + GL.playerState_s.linkFlags) &= 0xfffffffb;                       // 008252a0
            g.player_die(ent, ent, ent, 100000, 0xd, 0, null, 0, 0);                            // 008252af 00522850
        });
        // 00822630 setorigin(origin): the player is unlinked, ps.origin is the point raised by one unit, the teleport bit of
        // ps.eFlags toggles (bit 1), the entity state follows (BG_PlayerStateToEntityState 004ea960, snap 1, handler 1),
        // r.currentOrigin is ps.origin and the player is linked again.
        Method(0x00822630, (g, e) =>
        {
            uint ent = g.PlayerOfEntref(e);
            uint client = g.mem.U32(ent + GE.client);
            Span<float> origin = stackalloc float[3];
            GscVm.Scr_GetVector(g.inst, 0, origin);                                             // 0082268c 006be970
            g.SV_UnlinkEntity(ent);                                                             // 00822692 0062f350
            g.mem.F32(client + GL.playerState_s.origin) = origin[0];                            // 008226a3
            g.mem.F32(client + GL.playerState_s.origin + 4) = origin[1];
            g.mem.F32(client + GL.playerState_s.origin + 8) = origin[2];
            g.mem.F32(client + GL.playerState_s.origin + 8) += 1.0f;                            // 008226c9 (c6bca8)
            g.mem.U32(client + GL.playerState_s.eFlags) ^= 2;                                   // 008226dc
            g.BG_PlayerStateToEntityState(client, ent, 1, 1);                                   // 008226ef 004ea960
            for (uint i = 0; i < 3; ++i)
                g.mem.F32(ent + GE.r_currentOrigin + i * 4) = g.mem.F32(client + GL.playerState_s.origin + i * 4);   // 008226fa..0082270d
            g.SV_LinkEntity(ent);                                                               // 00822716 004090a0
        });
        // 00822730 setvelocity(velocity): ps.velocity (+0x34).
        Method(0x00822730, (g, e) =>
        {
            uint client = g.PlayerClientOfEntref(e);
            Span<float> velocity = stackalloc float[3];
            GscVm.Scr_GetVector(g.inst, 0, velocity);                                           // 0082278c 006be970
            for (uint i = 0; i < 3; ++i)
                g.mem.F32(client + 0x34 + i * 4) = velocity[(int)i];                            // 0082279d..008227b6
        });
    }

    void RegisterPlayerPermissions()
    {
        RegisterPlayerControlBuiltins();
        // Canonical t6mp 00825530 playerknockback; shipped t6zm 00823ed0..00823f42:
        // validate the player before parsing int 0. Only exactly 1 enables knockback; other integers set FL_NO_KNOCKBACK.
        Method(0x00825530, (g, e) =>
        {
            uint ent = g.PlayerOfEntref(e);
            if (GscVm.Scr_GetInt(g.inst, 0) == 1)
                g.mem.U32(ent + GE.flags) &= ~8u;
            else
                g.mem.U32(ent + GE.flags) |= 8u;
        });
        // 00827c10 freezecontrols(bool): client.flags (+0x5684) bit 2.
        Method(0x00827c10, (g, e) => g.SetClientFlag(g.PlayerClientOfEntref(e), ClientFlags.FreezeControls, GscVm.Scr_GetInt(g.inst, 0) != 0));
        // 00827d90 disableusability / 00827e00 enableusability: client.flags bit 3.
        Method(0x00827d90, (g, e) => g.SetClientFlag(g.PlayerClientOfEntref(e), ClientFlags.DisableUsability, true));
        Method(0x00827e00, (g, e) => g.SetClientFlag(g.PlayerClientOfEntref(e), ClientFlags.DisableUsability, false));
        // 00827f90 disabledeathstreak / enabledeathstreak: one handler for both; retail checks the entity (the player
        // prologue) and does nothing else.
        Method(0x00827f90, (g, e) => g.PlayerOfEntref(e));
        // 005b2120 allowsprint(bool): clears (allowed) or sets (denied) pm_flags 0x40000 (T6PmFlags.SprintBlock) and answers the
        // previous permission.
        Method(0x005b2120, (g, e) =>
        {
            uint client = g.PlayerClientOfEntref(e);
            uint flags = g.mem.U32(client + GL.playerState_s.pm_flags);
            if (GscVm.Scr_GetInt(g.inst, 0) != 0)
                g.mem.U32(client + GL.playerState_s.pm_flags) &= ~T6PmFlags.SprintBlock;
            else
                g.mem.U32(client + GL.playerState_s.pm_flags) |= T6PmFlags.SprintBlock;
            AddBool(g.inst, (flags & T6PmFlags.SprintBlock) == 0);
        });
        // 0061aaf0 gpsjammeractive / 006fa2b0 gpsjammerinactive: ps.eFlags2 (+0x100) bit 12.
        Method(0x0061aaf0, (g, e) => g.mem.U32(g.PlayerClientOfEntref(e) + GL.playerState_s.eFlags2) |= PlayerScriptBits.EFlags2GpsJammer);
        Method(0x006fa2b0, (g, e) => g.mem.U32(g.PlayerClientOfEntref(e) + GL.playerState_s.eFlags2) &= ~PlayerScriptBits.EFlags2GpsJammer);
        // 00846e20 setempjammed(bool): see ScriptEnt_SetEmpJammed.
        Method(0x00846e20, (g, e) => g.ScriptEnt_SetEmpJammed(e));
        // 00848fc0 setmovespeedscale(float): sess.moveSpeedScaleMultiplier (+0x54e0); the strict player prologue.
        Method(0x00848fc0, (g, e) =>
        {
            uint ent = g.StrictPlayerOfEntref(e);
            g.mem.F32(g.mem.U32(ent + GE.client) + GC.sess_moveSpeedScaleMultiplier) = (float)GscVm.Scr_GetFloat(g.inst, 0);
        });
        // 005dd890 setsprintduration(seconds) / 004afe30 setsprintcooldown(seconds): ps.sprintState.sprintDuration (+0x4cc) /
        // sprintCooldown (+0x4d0) = (int)(seconds * 1000).
        Method(0x005dd890, (g, e) => g.SetSprintMilliseconds(e, "setsprintduration", GL.SprintState.sprintDuration));
        Method(0x004afe30, (g, e) => g.SetSprintMilliseconds(e, "setsprintcooldown", GL.SprintState.sprintCooldown));
        // 00826fd0 setentertime(time): sess.enterTime (+0x54d0). The prologue is the player one.
        Method(0x00826fd0, (g, e) => g.mem.I32(g.PlayerClientOfEntref(e) + GC.sess_enterTime) = GscVm.Scr_GetInt(g.inst, 0));
    }

    void SetClientFlag(uint client, uint flag, bool set)
    {
        uint address = CF(client, GL.gclient_t.flags);
        if (set)
            mem.U32(address) |= flag;
        else
            mem.U32(address) &= ~flag;
    }

    // ===== t6mp 005dd890 / 004afe30: setsprintduration / setsprintcooldown =====
    // A negative duration is the parameter error "<name>: duration must be >= 0"; one at or above 16383 "<name>: duration must be
    // < 16383" (both on parameter 0); else ps.sprintState.<member> = (int)(seconds * 1000.0f) (cvttss2si).
    void SetSprintMilliseconds(scr_entref_t entref, string name, int member)
    {
        uint client = PlayerClientOfEntref(entref);
        float seconds = (float)GscVm.Scr_GetFloat(inst, 0);
        if (GscVm.Scr_GetFloat(inst, 0) < 0.0)
        {
            GscVm.Scr_ParamError(inst, 0, name + ": duration must be >= 0");
            return;
        }
        if (!(seconds < PlayerScriptBits.SprintSecondsLimitF))
        {
            GscVm.Scr_ParamError(inst, 0, name + ": duration must be < " + PlayerScriptBits.SprintSecondsLimit);
            return;
        }
        mem.I32(client + GL.playerState_s.sprintState + (uint)member) = T6PmoveMath.Cvttss2si(seconds * PlayerScriptBits.MillisecondsPerSecond);
    }

    // ===== t6mp 00846e20: setempjammed(bool) =====
    // The entity prologue and "SetEMPJammed: Entity must be a player entity". A player with the EMP-immune perk (BG_HasPerk,
    // the playerState bits first, then the weapon in hand) is never jammed: otherFlags bit 6 and eFlags2 0x80000 are cleared.
    // Otherwise they follow the parameter.
    void ScriptEnt_SetEmpJammed(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        uint client = mem.U32(ent + GE.client);
        if (client == 0)
            GscVm.Scr_Error(inst, "SetEMPJammed: Entity must be a player entity", false);
        bool jam = !PlayerHasPerk(client, PlayerScriptBits.PerkImmuneEmp) && GscVm.Scr_GetInt(inst, 0) != 0;
        if (jam)
        {
            mem.U32(client + GL.playerState_s.otherFlags) |= PlayerScriptBits.OtherFlagsEmpJammed;
            mem.U32(client + GL.playerState_s.eFlags2) |= PlayerScriptBits.EFlags2EmpJammed;
        }
        else
        {
            mem.U32(client + GL.playerState_s.otherFlags) &= ~PlayerScriptBits.OtherFlagsEmpJammed;
            mem.U32(client + GL.playerState_s.eFlags2) &= ~PlayerScriptBits.EFlags2EmpJammed;
        }
    }

    // ===== t6mp 00428d00 (BG_HasPerk, inlined at 00846e70): the playerState perk bits, else the viewmodel weapon's =====
    bool PlayerHasPerk(uint client, int perk)
    {
        T6PlayerState ps = new();
        T6PlayerStateBridge.Load(mem, client, ps);
        T6PlayerStateWeaponBridge.Load(mem, client, ps);
        return PlayerHasPerk(ps, (uint)perk);
    }

    // ---- stance, angles, eye ----

    void RegisterPlayerStanceAndView()
    {
        // 0084b8b0 getstance: "prone" when pm_flags bit 0, "crouch" when bit 1, else "stand"; "GetStance is only defined for
        // players." without a client.
        Method(0x0084b8b0, (g, e) =>
        {
            uint client = g.mem.U32(g.EntityOfEntref(e) + GE.client);
            if (client == 0)
            {
                GscVm.Scr_Error(g.inst, "GetStance is only defined for players.", false);
                return;
            }
            uint flags = g.mem.U32(client + GL.playerState_s.pm_flags);
            string stance = (flags & T6PmFlags.Prone) != 0 ? "prone" : (flags & T6PmFlags.Ducked) != 0 ? "crouch" : "stand";
            GscVm.Scr_AddConstString(g.inst, g.scr_const[stance]);
        });
        Method(0x0084b7a0, (g, e) => g.ScriptEnt_SetStance(e));
        Method(0x00822850, (g, e) => g.ScriptEnt_GetPlayerAngles(e));
        Method(0x008227c0, (g, e) => g.ScriptEnt_SetPlayerAngles(e));
        // 00849710 geteye: the sentient's eye; "getEye must be called on an AI or player, not on a '%s'" without one.
        Method(0x00849710, (g, e) =>
        {
            uint ent = g.EntityOfEntref(e);
            if (g.mem.U32(ent + GL.gentity_t.sentient) == 0)
                GscVm.Scr_Error(g.inst, $"getEye must be called on an AI or player, not on a '{g.ScriptStringForFormat(g.mem.U16(ent + GE.classname))}'", false);
            GscVm.Scr_AddVector(g.inst, g.Sentient_GetEye(g.mem.U32(ent + GL.gentity_t.sentient)));
        });
        // 00856290 getshootatpos: the sentient's eye, else Entity_GetShootAtPos (005b0280).
        Method(0x00856290, (g, e) =>
        {
            uint ent = g.EntityOfEntref(e);
            uint sentient = g.mem.U32(ent + GL.gentity_t.sentient);
            GscVm.Scr_AddVector(g.inst, sentient != 0 ? g.Sentient_GetEye(sentient) : g.Entity_GetShootAtPos(ent));
        });
    }

    // ===== t6mp 0084b7a0: setstance(stance) =====
    // A bot (SV_IsBot 00607480) records the stance in its bot record (Bot_SetStance 00669bf0). A human player: "stand" clears
    // pm_flags 3, ps.viewHeightTarget is player_standingViewHeight and EV_STAND is raised; "crouch" sets flag 2 (clearing 1),
    // viewHeightTarget 40 and EV_CROUCH; "prone" first latches proneDirection from the yaw when not already prone, sets flag 1
    // (clearing 2), viewHeightTarget 11 and EV_PRONE. Any other name does nothing. "SetStance is only defined for players."
    // without a client.
    void ScriptEnt_SetStance(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        ushort stance = (ushort)GscVm.Scr_GetConstString(inst, 0);
        uint client = mem.U32(ent + GE.client);
        if (client == 0)
        {
            GscVm.Scr_Error(inst, "SetStance is only defined for players.", false);
            return;
        }
        int clientNum = mem.I32(client + GL.playerState_s.clientNum);
        if (SV_IsBot(clientNum))
        {
            SetBotStance(clientNum, stance);
            return;
        }
        if (stance == scr_const["stand"])
        {
            mem.U32(client + GL.playerState_s.pm_flags) &= ~(T6PmFlags.Prone | T6PmFlags.Ducked);
            mem.I32(client + GL.playerState_s.viewHeightTarget) = DvarInt("player_standingViewHeight");
            G_AddEvent(ent, PlayerScriptBits.EventStand, 0);
        }
        else if (stance == scr_const["crouch"])
        {
            mem.U32(client + GL.playerState_s.pm_flags) = (mem.U32(client + GL.playerState_s.pm_flags) & ~T6PmFlags.Prone) | T6PmFlags.Ducked;
            mem.I32(client + GL.playerState_s.viewHeightTarget) = PlayerScriptBits.CrouchViewHeight;
            G_AddEvent(ent, PlayerScriptBits.EventCrouch, 0);
        }
        else if (stance == scr_const["prone"])
        {
            uint flags = mem.U32(client + GL.playerState_s.pm_flags);
            if ((flags & T6PmFlags.Prone) == 0)
                mem.F32(client + GL.playerState_s.proneDirection) = mem.F32(client + GL.playerState_s.viewangles + 4);
            mem.U32(client + GL.playerState_s.pm_flags) = (flags & ~T6PmFlags.Ducked) | T6PmFlags.Prone;
            mem.I32(client + GL.playerState_s.viewHeightTarget) = PlayerScriptBits.ProneViewHeight;
            G_AddEvent(ent, PlayerScriptBits.EventProne, 0);
        }
    }

    // ===== t6mp 00607480: SV_IsBot(clientNum) =====
    bool SV_IsBot(int clientNum) => svs_clients[clientNum].bIsTestClient;

    // ===== t6mp 00822850: getplayerangles =====
    // The view direction (G_GetPlayerViewAngleVectors 0045a390: a client controlling a missile uses that entity's angles, else
    // ps.viewangles) turned back into angles with vectoangles (005cd2a0): roll is always 0.
    void ScriptEnt_GetPlayerAngles(scr_entref_t entref)
    {
        uint ent = PlayerOfEntref(entref);
        uint client = mem.U32(ent + GE.client);
        Span<float> angles = stackalloc float[3];
        Span<float> forward = stackalloc float[3];
        if (G_IsClientControlledMissile(client))
        {
            uint controlled = T6GameMemory.Ent(mem.I16(client + GL.playerState_s.viewlocked_entNum));
            for (int i = 0; i < 3; ++i)
                angles[i] = mem.F32(controlled + GE.r_currentAngles + (uint)i * 4);
        }
        else
        {
            for (int i = 0; i < 3; ++i)
                angles[i] = mem.F32(client + GL.playerState_s.viewangles + (uint)i * 4);
        }
        GscVmMath.AngleVectors(angles, forward, default, default);
        GscVmMath.vectoangles(forward, angles);
        GscVm.Scr_AddVector(inst, angles);
    }

    // ===== t6mp 008227c0: setplayerangles(angles) =====
    // SetClientViewAngle (005633f0); a player not linked to a tag (gentity.tagInfo clear) has its entity pitch zeroed.
    void ScriptEnt_SetPlayerAngles(scr_entref_t entref)
    {
        uint ent = PlayerOfEntref(entref);
        Span<float> angles = stackalloc float[3];
        GscVm.Scr_GetVector(inst, 0, angles);
        SetClientViewAngle(ent, angles[0], angles[1], angles[2]);
        if (mem.U32(ent + GL.gentity_t.tagInfo) == 0)
            mem.F32(ent + GE.r_currentAngles) = 0.0f;
    }

    // ===== t6mp 006180a0: Sentient_GetEye(sentient) (server 007be520: Sentient_GetEyePosition) =====
    // An actor's eye (Actor_UpdateEyeInformation + eyeInfo.pos); a vehicle's barrel bone (G_DObjGetWorldBoneIndexPos
    // 00693470) or centroid (Sentient_GetCentroid 007be4a0); else the player's view origin (G_GetPlayerViewOrigin 00469d00).
    float[] Sentient_GetEye(uint sentient)
    {
        uint ent = mem.U32(sentient);
        uint actor = mem.U32(ent + GL.gentity_t.actor);
        if (actor != 0)
        {
            Actor_UpdateEyeInformation(actor);
            return ReadVec(actor + 0x244);
        }
        uint vehicle = mem.U32(ent + GL.gentity_t.vehicle);
        if (vehicle != 0)
        {
            int boneIndex = mem.I32(vehicle + GL.vehicle_t.boneIndex + GL.VehicleTags.barrel);
            if (boneIndex >= 0 && Com_GetServerDObj(mem.I32(ent + GE.s_number)) != null)
            {
                G_DObjGetWorldBoneIndexPos(ent, boneIndex, out Vector3 pos);
                return [pos.X, pos.Y, pos.Z];
            }
            return Sentient_GetCentroid(sentient);
        }
        var eye = G_GetPlayerViewOrigin(mem.U32(ent + GE.client));
        return [eye.X, eye.Y, eye.Z];
    }

    // ===== server 007be4a0: Sentient_GetCentroid(sentient) =====
    float[] Sentient_GetCentroid(uint sentient)
    {
        uint ent = mem.U32(sentient);
        float x = mem.F32(ent + GE.r_currentOrigin);
        float y = mem.F32(ent + GE.r_currentOrigin + 4);
        float z = mem.F32(ent + GE.r_currentOrigin + 8);
        if (mem.U32(ent + GL.gentity_t.actor) != 0)
            return [x, y, z + 24.0f];                                                          // DCONSTcg_rangefinderIndicatorSize
        if (mem.U32(ent + GL.gentity_t.vehicle) != 0)
        {
            float minsZ = mem.F32(ent + GE.r_mins + 8);
            float maxsZ = mem.F32(ent + GE.r_maxs + 8);
            return [x, y, (maxsZ - minsZ) * 0.5f + minsZ + z];
        }
        return [x, y, z + 35.0f];                                                              // MOUSE_RATE
    }

    // ===== t6mp 005b0280: Entity_GetShootAtPos(ent) =====
    // The centre of the entity's bounds ((mins + maxs) * 0.5 per axis) rotated by its angles (AnglesToAxis 004d01f0: forward, right, up rows)
    // plus its origin.
    float[] Entity_GetShootAtPos(uint ent)
    {
        Span<float> axis = stackalloc float[9];
        GscBuiltinsCommon.AnglesToAxis([mem.F32(ent + GE.r_currentAngles), mem.F32(ent + GE.r_currentAngles + 4), mem.F32(ent + GE.r_currentAngles + 8)], axis);
        const float Half = 0.5f;
        float cx = (mem.F32(ent + GE.r_mins) + mem.F32(ent + GE.r_maxs)) * Half;
        float cy = (mem.F32(ent + GE.r_mins + 4) + mem.F32(ent + GE.r_maxs + 4)) * Half;
        float cz = Half * (mem.F32(ent + GE.r_mins + 8) + mem.F32(ent + GE.r_maxs + 8));
        float x = axis[3] * cy + axis[0] * cx + axis[6] * cz;
        float y = axis[4] * cy + axis[1] * cx + axis[7] * cz;
        float z = axis[5] * cy + axis[2] * cx + axis[8] * cz;
        return [mem.F32(ent + GE.r_currentOrigin) + x, mem.F32(ent + GE.r_currentOrigin + 4) + y, mem.F32(ent + GE.r_currentOrigin + 8) + z];
    }

    // ---- the rest of the player state ----

    void RegisterPlayerMisc()
    {
        // 0083cb10 setdamagestage(n): a script_vehicle entity (00558d70: "not an entity", then 00868f80), entityState.un1 (+0xf6).
        Method(0x0083cb10, (g, e) => g.mem.U8(g.ScriptVehicleOfEntref(e) + (uint)GL.entityState_s.un1) = (byte)GscVm.Scr_GetInt(g.inst, 0));
        // 0084bce0 sethintlowpriority(bool): gentity.flags (+0x188) bit 9.
        Method(0x0084bce0, (g, e) =>
        {
            uint ent = g.EntityOfEntref(e);
            if (GscVm.Scr_GetInt(g.inst, 0) != 0)
                g.mem.U32(ent + GE.flags) |= EntityScriptBits.FlagHintLowPriority;
            else
                g.mem.U32(ent + GE.flags) &= ~EntityScriptBits.FlagHintLowPriority;
        });
        // 0084adf0 laseron / 0084ae10 laseroff: entityState.lerp.eFlags2 bit 13.
        Method(0x0084adf0, (g, e) => g.mem.U32(g.EntityOfEntref(e) + GE.s_lerp + GL.LerpEntityState.eFlags2) |= EntityScriptBits.EFlags2Laser);
        Method(0x0084ae10, (g, e) => g.mem.U32(g.EntityOfEntref(e) + GE.s_lerp + GL.LerpEntityState.eFlags2) &= ~EntityScriptBits.EFlags2Laser);
        // 005bcc70 enableaimassist: only brush models, actors and vehicles; eFlags bit 11.
        Method(0x005bcc70, (g, e) =>
        {
            uint ent = g.EntityOfEntref(e);
            if (g.mem.U8(ent + (uint)(GL.gentity_t.r + GL.entityShared_t.bmodel)) == 0 && g.mem.U32(ent + GL.gentity_t.actor) == 0 && g.mem.U32(ent + GL.gentity_t.vehicle) == 0)
                GscVm.Scr_Error(g.inst, "Currently only supported on entities with brush models or actors", false);
            g.mem.U32(ent + GE.s_lerp + GL.LerpEntityState.eFlags) |= EntityScriptBits.EFlagsAimAssist;
        });
        // 0084ae70 startfiring / 0084aed0 stopfiring: the turret info's flag 4; "entity type '%s' is not a turret" otherwise.
        Method(0x0084ae70, (g, e) => g.SetTurretFiring(e, true));
        Method(0x0084aed0, (g, e) => g.SetTurretFiring(e, false));
        // 005bfb90 needsrevive(bool): bgs->clientinfo[clientNum].needsRevive and the clientState's needsRevive.
        Method(0x005bfb90, (g, e) => g.ScriptEnt_NeedsRevive(e));
        // 008261e0 setcurrentspectatorclient(player): client.spectatorClient (+0x5680) = the entity's clientNum (entityState + 0xf3).
        Method(0x008261e0, (g, e) =>
        {
            uint client = g.PlayerClientOfEntref(e);
            uint other = g.Scr_GetEntity(0);
            g.mem.I32(CF(client, GL.gclient_t.spectatorClient)) = g.mem.U8(other + GE.s_clientNum);
        });
        Method(0x00853230, (g, e) => g.ScriptEnt_SendFaceEvent(e));
        Method(0x00828db0, (g, e) => g.ScriptEnt_SetActionSlot(e));
        Method(0x00850010, (g, e) => g.ScriptEnt_DirectionalHitIndicator(e));
        Method(0x008253d0, (g, e) => g.ScriptEnt_IsPlayerOnSameMachine(e));
        Method(0x00825330, (g, e) => g.ScriptEnt_IsSplitscreen(e));
    }

    void SetTurretFiring(scr_entref_t entref, bool firing)
    {
        uint ent = EntityOfEntref(entref);
        uint turret = mem.U32(ent + GL.gentity_t.pTurretInfo);
        if (turret == 0)
            GscVm.Scr_Error(inst, $"entity type '{ScriptStringForFormat(mem.U16(ent + GE.classname))}' is not a turret", false);
        if (firing)
            mem.U32(turret + EntityScriptBits.TurretInfoFlags) |= EntityScriptBits.TurretFiring;
        else
            mem.U32(turret + EntityScriptBits.TurretInfoFlags) &= ~EntityScriptBits.TurretFiring;
    }

    // bgs->clientinfo[n] (level_bgs, 0x808 each): the needsRevive member the cgame side reads (+0x100).
    const uint BgsClientInfoNeedsRevive = 0x100;

    // ===== t6mp 005bfb90: needsrevive(bool) =====
    // The entity prologue only (a non-player entity faults in retail); the flag goes to the bgs clientinfo and the level's
    // clientState (clientState_s.needsRevive, 00642860 + 0xc0) of the player's client number.
    void ScriptEnt_NeedsRevive(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        uint client = mem.U32(ent + GE.client);
        if (client == 0)
            throw Trap(0x005bfbc7, "needsrevive on an entity without a client dereferences NULL in retail");
        int value = GscVm.Scr_GetInt(inst, 0) != 0 ? 1 : 0;
        int clientNum = mem.I32(client + GL.playerState_s.clientNum);
        mem.I32(T6GameMemory.ClientInfoAddress + (uint)clientNum * 0x808 + BgsClientInfoNeedsRevive) = value;
        mem.I32(T6GameMemory.Client(clientNum) + (uint)GC.sess_cs + GL.clientState_s.needsRevive) = value;
    }

    // ===== t6mp 00853230: sendfaceevent(face) =====
    // The face name's index (face_casual 0 .. face_melee 6, face_react 7 .. face_death 0xb) as the parameter of EV_FACE (0xe2)
    // on the entity; an unknown name raises nothing.
    const int EventFace = 0xe2;
    static readonly string[] FaceEventNames =
    [
        "face_casual", "face_alert", "face_cqb", "face_running", "face_shoot_single", "face_shoot_burst", "face_melee",
        "face_react", "face_talk", "face_talk_long", "face_pain", "face_death",
    ];

    void ScriptEnt_SendFaceEvent(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        ushort name = (ushort)GscVm.Scr_GetConstString(inst, 0);
        for (int i = 0; i < FaceEventNames.Length; ++i)
        {
            if (name == scr_const[FaceEventNames[i]])
            {
                G_AddEvent(ent, EventFace, i);
                return;
            }
        }
    }

    // ===== t6mp 00828db0: setactionslot(slot, type [, weapon]) =====
    // Slot 1..4 ("Invalid slot (%i) given, expecting 1 - 4\n"); the type "weapon" (1, with the weapon name of parameter 2 through
    // BG_FindWeaponForName: "Unknown weapon name "%s".\n"), "altmode" (2), "nightvision" (3) or "" (0, clears); anything else is
    // 'Invalid option: expected "weapon", "altweapon", or "nightvision".\n'. ps.actionSlotType[slot - 1] / actionSlotParam.
    const int ActionSlotCount = 4;
    const int ActionSlotNone = 0, ActionSlotWeapon = 1, ActionSlotAltMode = 2, ActionSlotNightVision = 3;

    void ScriptEnt_SetActionSlot(scr_entref_t entref)
    {
        uint client = PlayerClientOfEntref(entref);
        int slot = GscVm.Scr_GetInt(inst, 0);
        if ((uint)(slot - 1) > ActionSlotCount - 1)
        {
            GscVm.Scr_Error(inst, $"Invalid slot ({slot}) given, expecting 1 - {ActionSlotCount}\n", false);
            return;
        }
        string type = ParamString(1);
        uint typeAddress = client + GL.playerState_s.actionSlotType + (uint)(slot - 1) * 4;
        uint paramAddress = client + GL.playerState_s.actionSlotParam + (uint)(slot - 1) * 4;
        if (string.Equals(type, "weapon", StringComparison.OrdinalIgnoreCase))
        {
            string name = ParamString(2);
            uint weapon = (uint)WeaponRegistry.FindWeaponForName(Encoding.Latin1.GetBytes(name));
            if (weapon == 0 || (weapon & 0xff) == 0)
            {
                GscVm.Scr_ParamError(inst, 2, $"Unknown weapon name \"{name}\".\n");
                return;
            }
            mem.I32(typeAddress) = ActionSlotWeapon;
            mem.U32(paramAddress) = weapon;
        }
        else if (string.Equals(type, "altmode", StringComparison.OrdinalIgnoreCase))
            mem.I32(typeAddress) = ActionSlotAltMode;
        else if (string.Equals(type, "nightvision", StringComparison.OrdinalIgnoreCase))
            mem.I32(typeAddress) = ActionSlotNightVision;
        else if (type.Length == 0)
            mem.I32(typeAddress) = ActionSlotNone;
        else
            GscVm.Scr_Error(inst, "Invalid option: expected \"weapon\", \"altweapon\", or \"nightvision\".\n", false);
    }

    // ===== t6mp 00850010: directionalhitindicator(angle [, type]) =====
    // A temp entity EV_DIRECTIONAL_HIT_INDICATOR (0x78) at the origin 0 with event parameters angle and type (both as 16-bit values),
    // visible to this player only.
    const int EventDirectionalHitIndicator = 0x78;

    void ScriptEnt_DirectionalHitIndicator(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        int angle = GscVm.Scr_GetInt(inst, 0);
        int type = GscVm.Scr_GetNumParam(inst) == 2 ? GscVm.Scr_GetInt(inst, 1) : 0;
        uint temp = G_TempEntity([0f, 0f, 0f], EventDirectionalHitIndicator);
        uint eventParms = temp + (uint)(GL.gentity_t.s + GL.entityState_s.eventParms);
        mem.I32(eventParms + 4) = (ushort)type;
        mem.I32(eventParms) = (ushort)angle;
        SetVisibleToClientOnly(temp, mem.I32(mem.U32(ent + GE.client) + GL.playerState_s.clientNum));
    }

    // ===== t6mp 00825330: issplitscreen() =====
    // The player's client is connected (state >= CS_CONNECTED) and joined as a split-screen player.
    void ScriptEnt_IsSplitscreen(scr_entref_t entref)
    {
        uint ent = PlayerOfEntref(entref);
        client_t cl = svs_clients[mem.I32(ent + GE.s_number)];
        AddBool(inst, cl.state >= CS_CONNECTED && cl.bIsSplitscreenClient);
    }

    // ===== t6mp 008253d0: isplayeronsamemachine(player) =====
    // Parameter 0 a player ("IsPlayerOnSameMachine: Player must be passed in."); both clients active (CS_ACTIVE) split-screen players
    // with the same remote address (IsTheSameAddr 0081f9f0, SV_ClientsShareAddress).
    void ScriptEnt_IsPlayerOnSameMachine(scr_entref_t entref)
    {
        uint ent = PlayerOfEntref(entref);
        if (GscVm.Scr_GetType(inst, 0) == 0 || GscVm.Scr_GetPointerType(inst, 0) != VarEntity)
            GscVm.Scr_Error(inst, "IsPlayerOnSameMachine: Player must be passed in.", false);
        uint other = Scr_GetEntity(0);
        if (mem.U32(other + GE.client) == 0)
            GscVm.Scr_Error(inst, "IsPlayerOnSameMachine: Player must be passed in.", false);
        int a = mem.I32(ent + GE.s_number), b = mem.I32(other + GE.s_number);
        bool same = svs_clients[a].state >= CS_ACTIVE && svs_clients[a].bIsSplitscreenClient &&
                    svs_clients[b].state >= CS_ACTIVE && svs_clients[b].bIsSplitscreenClient && SV_ClientsShareAddress(a, b);
        AddBool(inst, same);
    }
}
