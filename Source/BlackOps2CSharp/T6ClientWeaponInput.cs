namespace T6.Game;

// ============================================================================
// The client weapon-input half of command creation, the game's side of the retail client's CL_CreateCmd
// (CL_CmdButtons 007e6d20 -> CL_KeyMove 007e6a80 -> CL_FinishMove 00614710, t6mp.exe client image; the reconstruction's
// server addresses are names only):
//
//   CL_CmdButtons   the plugin's kbutton table (LuiCod/ClientKbuttons.cs) produces the two button words
//   CL_KeyMove      007e6bb2: kb 9 (+speed_throw) vs clients+0x44 (toggle-ADS) -> w0 0x100000 (the ADS request)
//   CL_FinishMove   00614710: cmd.weapon / offHand / lastWeaponAltModeSwitch <- clients+0x2be8 / 0x2bec / 0x2bf0, the
//                   usercmd's lastInput <- clientGameStates.lastInput, the extraButton words OR'd in (clients+0x2c80/84)
//                   (the cgame's own extra words, cg +0x80b3c / +0x80b40, are merged in T6WeaponSelectState.Finish)
//
// plus the cgame state the weapon fields come from (cg.weaponSelect +0x69674, cg.equippedOffHand +0x696cc, written by
// 00552a60 CL_SetWeaponSelect from the draw frame: cg.weaponSelect, cg.equippedOffHand and CG_GetLastWeaponForAlt
// 004760b0). The selection requests (weapnext / weapprev / inventory / action slots) are resolved here against the predicted
// playerState, which retail's CG_CycleWeapon 0069bae0 / CG_SelectInventoryWeapon 0042ce50 / CG_ActionSlotDown 0042e6b0 do
// inside the binding; the selection owner itself (CG_SelectWeaponIndex and its state) is T6ClientWeaponSelect.cs.
//
// Stance, movement, sprint and the dive button stay in T6UserCmdBuilder / T6ClientStanceInput (dive lane): this file only
// ORs the weapon words and fills the weapon fields, never touching stance bits, so the dive button (w1 0x80000) and the
// prone-sprint predictable-event feedback are unchanged. The client's stance kbuttons (+stance / +prone / +gostand /
// +movedown, w0 0x800000 / 0x400000 / 0x200000 and w1 2) are masked at the bridge (T6ClientCommandBridge): the project's input
// actions are the stance device layer, and a second owner would double-process the same key.
// ============================================================================

/// <summary>Retail usercmd bits the weapon-input flow owns by name (the rest of the table is the plugin's CL_CmdButtons).</summary>
internal static class T6WeaponButtons
{
    /// <summary>CL_KeyMove ADS request (kb 9 +speed_throw vs clients+0x44 toggle, 007e6bb2) -> w0 0x100000.</summary>
    public const uint AdsRequest = 0x100000u;
}

/// <summary>
/// What the client's key bindings hold for the next usercmd besides the word-0 bits the device layer already carries
/// (<see cref="T6InputSample.ClientButtonBits0"/>): the second button word, the ADS request inputs of CL_KeyMove and the
/// weapon-selection requests the bindings raised. Default = nothing held, nothing requested.
/// </summary>
/// <param name="Word1">CL_CmdButtons button_bits.array[1] (not the dive button, which the stance machine owns).</param>
/// <param name="AdsKeyActive">kb 9 is held.</param>
/// <param name="ToggleAds">clients+0x44, the toggle-ADS flag.</param>
/// <param name="CycleSteps">Net weapnext (+) / weapprev (-) presses since the last command.</param>
/// <param name="InventoryRequest">The inventory key was pressed.</param>
/// <param name="ActionSlot">The action slot (0..3) pressed since the last command.</param>
/// <param name="LastInput">clientGameStates.lastInput (0 gamepad, 1 keyboard): the usercmd's lastInput.</param>
internal readonly record struct T6WeaponControls(uint Word1, bool AdsKeyActive, bool ToggleAds, int CycleSteps,
    bool InventoryRequest, int? ActionSlot, int LastInput)
{
    /// <summary>The bindings asked for a weapon selection that needs the playerState and the definitions to resolve.</summary>
    public bool HasSelectionRequest => CycleSteps != 0 || InventoryRequest || ActionSlot is not null;
}

/// <summary>
/// The client's weapon-select state (cg.weaponSelect / cg.equippedOffHand): what the player asked for, which
/// <see cref="Finish"/> writes into the usercmd (CL_FinishMove) and the prediction / server act on
/// (ps.WeaponData != cmd.WeaponData in PM_Weapon_CheckForChangeWeapon 008687b0).
/// </summary>
internal sealed partial class T6WeaponSelectState
{
    // ps.weapFlags bit tested by CG_SelectWeaponIndex at 0053a8ae (T6WeapFlag.TvGuidedInFlight): the selection is ignored.
    // Literal on purpose: T6WeapFlag lives with the weapon PM, which this client-side file does not depend on.
    const uint WeapFlagsSelectBlocked = 0x200000u;

    /// <summary>cg.weaponSelect (the weapon the player asked for).</summary>
    public uint WeaponSelect { get; private set; }

    /// <summary>cg.equippedOffHand.</summary>
    public uint EquippedOffHand { get; private set; }

    /// <summary>A new local session with no cgame state: nothing selected, no equipped offhand (clients+0x2be8 / 0x2bec are zero).</summary>
    public void Clear()
    {
        WeaponSelect = 0;
        EquippedOffHand = 0;
        ClearSelectionOwner();
    }

    /// <summary>
    /// The first snapshot of a level (the cgame's initial-snapshot reset, 0052f670, from 00545768 / 005c0e48):
    /// cg.weaponSelect = the snapshot playerState's weapon when it has one. A spectator's weapon-zero first snapshot
    /// seeds nothing (the later server 'h' command selects the spawned weapon). Not repeated on ordinary snapshots.
    /// </summary>
    public void SeedInitialSnapshot(T6PlayerState ps)
    {
        if ((ps.WeaponData & 0xff) != 0)
            WeaponSelect = ps.WeaponData;
    }

    /// <summary>
    /// CG_Respawn (0045c3d0, from CG_PredictPlayerState 00649657 / 0064969c and 0068d87e when the playerState's spawn counter
    /// stats[3] differs from the previous snapshot's, and on the first prediction): cg.equippedOffHand = the new
    /// playerState's offHandWeapon (0045c423 / 00684370 at 0045c57f). It does NOT touch weaponSelect: the weapon the
    /// player spawns with arrives as the server's 'h' command.
    /// </summary>
    public void Respawn(T6PlayerState ps) => EquippedOffHand = ps.OffHandWeaponData;

    /// <summary>
    /// A fresh local simulation that owns its playerState (T6LocalPlayerSim.Spawn, no server): the initial-snapshot seed
    /// and the respawn reset on the player state it just built.
    /// </summary>
    public void Reset(T6PlayerState? ps)
    {
        Clear();
        if (ps is null)
            return;
        SeedInitialSnapshot(ps);
        Respawn(ps);
    }

    /// <summary>
    /// The server-forced selection: reliable server command 'h' (CG_ServerCommand case 0x68 at 007d09a1; the server's
    /// G_SelectWeapon, which scripts reach through switchtoweapon / setspawnweapon). The weapon is the argument; when the
    /// snapshot's playerState (cg.nextSnap->ps, the snapshot the command was queued before) holds it, it goes through
    /// CG_SelectWeaponIndex; otherwise the command is ignored. This is how a server switch to a weapon the player still
    /// holds retargets weaponSelect, so the client's next usercmd asks for it and the PM does not switch back.
    /// </summary>
    public void ServerSelectWeapon(uint weapon, T6PlayerState snapshotPs, IT6WeaponDefs defs)
    {
        if (!T6BgWeaponsPs.PlayerHasWeapon(snapshotPs, weapon))
            return;
        serverSelecting = true;
        try { SelectWeapon(weapon, snapshotPs, defs); }
        finally { serverSelecting = false; }
    }

    /// <summary>CG_SetEquippedOffHand (t6mp 004c9950): cg.equippedOffHand = the weapon, whatever its class
    /// (EV_SWITCH_OFFHAND, CG_SwitchOffHandCmd).</summary>
    internal void SetEquippedOffHand(uint weapon) => EquippedOffHand = weapon;

    /// <summary>
    /// Reliable server command '\' (CG_ServerCommand case 0x5c at 007d0d7d; the server's equipped-offhand update): the
    /// weapon becomes cg.equippedOffHand (00684370) when it is none or has an offhand class.
    /// </summary>
    public void ServerEquipOffHand(uint weapon, IT6WeaponDefs defs)
    {
        if ((weapon & 0xff) == 0 || defs.Def(weapon).offhandClass != T6OffhandClass.OFFHAND_CLASS_NONE)
            EquippedOffHand = weapon;
    }

    /// <summary>
    /// The server's 'h' request for a weapon the player must hold: none and a weapon that is not held and valid
    /// (BG_IsWeaponValid 00862eb0) are ignored, the rest is CG_SelectWeaponIndex (0053a7d0, T6ClientWeaponSelect.cs).
    /// Returns whether the select changed.
    /// </summary>
    public bool SelectWeapon(uint weapon, T6PlayerState ps, IT6WeaponDefs defs)
    {
        if (weapon == 0 || (weapon & 0xff) == 0)
            return false;
        if (!T6BgWeaponsPs.IsWeaponValid(defs, ps, weapon))
            return false;
        uint previous = WeaponSelect;
        SelectWeaponIndex(weapon, ps, defs);
        return WeaponSelect != previous;
    }

    /// <summary>
    /// Resolves the selection requests the bindings raised since the last command against the predicted playerState, in
    /// the retail binding order's net effect: cycles (CG_CycleWeapon 0069bae0), the inventory key (CG_SelectInventoryWeapon 0042ce50), the action slot
    /// (CG_ActionSlotDown 0042e6b0). A request with no playerState or no definitions cannot be resolved and traps
    /// instead of being dropped.
    /// </summary>
    public void Apply(in T6WeaponControls controls, T6PlayerState? ps, IT6WeaponDefs? defs)
    {
        if (!controls.HasSelectionRequest)
            return;
        if (ps is null || defs is null)
            throw new T6WeaponTrap(0x0069bae0, "weapon selection requested before the predicted playerState / weapon definitions exist");
        for (int i = 0; i < Math.Abs(controls.CycleSteps); ++i)
            CycleWeapon(controls.CycleSteps > 0, ps, defs);
        if (controls.InventoryRequest)
            SelectInventoryWeapon(ps, defs);
        if (controls.ActionSlot is { } slot)
            ActionSlotDown(slot, ps, defs);
    }

    bool selectingInventoryWeapon;
    int inventoryHoldFrames;

    /// <summary>
    /// CL_CreateCmd's weapon half (00676fa0 with CL_FinishMove 00614710): weapon / offhand / lastInput, the last-alt-mode
    /// weapon = CG_GetLastWeaponForAlt(cg, ps, cg.weaponSelect) (004760b0), and the cgame's extra button words OR'd into
    /// the command's and cleared (00676fc3).
    /// </summary>
    public void Finish(T6UserCmd cmd, int lastInput, T6PlayerState? ps, IT6WeaponDefs? defs)
    {
        cmd.WeaponData = WeaponSelect;
        cmd.OffHandWeapon = EquippedOffHand;
        cmd.LastWeaponAltModeSwitch = ps is not null && defs is not null ? GetLastWeaponForAlt(ps, defs, WeaponSelect) : 0;
        cmd.LastInput = lastInput;
        if (selectingInventoryWeapon)
        {
            if (ps is null || ps.InventoryWeapon == 0 || WeaponSelect != ps.InventoryWeapon)
            {
                selectingInventoryWeapon = false;
                inventoryHoldFrames = 0;
            }
            else
            {
                cmd.ButtonBits1 |= 1u << 10;                                                    // ScriptButtons.Inventory (inventorybuttonpressed, t6mp 00665780)
                if (ps.WeaponData == ps.InventoryWeapon)
                {
                    // Keep ScriptButtons.Inventory held across the server's weapon_change + waittillframeend tick
                    // (maps/mp/killstreaks/_killstreaks::killstreakwaiter checks inventorybuttonpressed()).
                    if (++inventoryHoldFrames >= 4)
                    {
                        selectingInventoryWeapon = false;
                        inventoryHoldFrames = 0;
                    }
                }
                else
                {
                    inventoryHoldFrames = 0;
                }
            }
        }
        cmd.ButtonBits0 |= ExtraButtons0;
        cmd.ButtonBits1 |= ExtraButtons1;
        ExtraButtons0 = ExtraButtons1 = 0;
    }

    /// <summary>
    /// CL_KeyMove's ADS arm (007e6bb2): kb 9 held equals toggle-off sets w0 0x100000, else clears it.
    /// </summary>
    public static uint AdsRequestBit(bool kb9Active, bool toggleAds) =>
        kb9Active == !toggleAds ? T6WeaponButtons.AdsRequest : 0u;
}
