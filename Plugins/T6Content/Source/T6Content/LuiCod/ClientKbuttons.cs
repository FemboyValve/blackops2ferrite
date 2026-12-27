namespace T6.Content.LuiCod;

// ============================================================================
// The client's button state (cl_input): playersKb[lcn] (kbutton_t[0x2d], 0x438 bytes at t6mp 0x011545b0), the bound
// button commands that drive it (CL_ExecBinding, t6mp 0x004a5a20) and the usercmd button bits they produce
// (CL_CmdButtons, t6mp 0x007e6d20). Every address here is the CLIENT image (E:\GudStuff\t6mp.exe, sha256
// 7abd1a53...a8752), read from its disassembly (.task/tools in the port's evidence notes); the reconstruction's server
// addresses (004cd2c0 / 004cbb20 ...) are names only.
//
//   binding -> kbutton            CL_ExecBinding 004a5a20: gate (clientUIActives[lcn].flags bit 5, cg with a next snapshot;
//                                 +talk / -talk exempt), then the jump table at 004a6810 (binding - 1)
//   IN_KeyDown / IN_KeyUp         007e5890 / 007e58d0 (two keys per button, active + pressed-since-last-command latch)
//   kbutton -> button_bits        CL_CmdButtons 007e6d20 (the full word 0 / word 1 table, each row clears its latch)
//   ADS request + FinishMove      CL_KeyMove 007e6a80 (kb 9 vs clients+0x44 -> w0 0x100000) and the 00614710 usercmd
//                                 finish (weapon fields + the extraButton word merge) are the GAME's half
//                                 (T6UserCmdBuilder / T6WeaponSelectState); <see cref="TakeCommandInput"/> hands it the
//                                 kb 9 state, the toggle flag and the selection requests these bindings raised.
//
// The class depends on its host only through <see cref="IClientKbuttonsHost"/> so the production LuiCodHost and the
// focused tests drive the same code. No weapon definition is read here: selections that retail resolves against the
// predicted playerState inside the binding (CG_CycleWeapon 0069bae0, CG_SelectInventoryWeapon 0042ce50, the action
// slots 0042e6b0) are recorded as requests and resolved game-side with the same inputs (the game owns the playerState).
//
// Not ported (each is loud or listed in Docs/T6WeaponPort.md, never silently a stub): the single-shot jam
// redistribution of IN_Attack_Down (007e5d30: weapon def fire type + iJamFireTime), the cgame guards in front of
// 0069bae0 / 0042e6b0, the action-slot release 004ffe30, IN_MLookUp's recenter (007e6500), the spectator kb 12 arm of
// CL_CmdButtons (CL_SpectatorInput), +breath_sprint with ADS held (0053e6a0), centerview.
// ============================================================================

/// <summary>What the client host answers the kbutton table while it runs.</summary>
internal interface IClientKbuttonsHost
{
    /// <summary>clientUIActives[lcn].flags bit 5 and a cgame with a next snapshot (CL_ExecBinding's gate).</summary>
    bool InGame { get; }

    /// <summary>clientUIActives[0].connectionState (11c7848).</summary>
    int ConnectionState { get; }

    /// <summary>com_frameTime / Sys_Milliseconds (25e45b8): the time base of kbutton downtime and the use accounting.</summary>
    int Milliseconds { get; }

    /// <summary>cl_leanCountMin != 0 (CL_LeanCount_Increment).</summary>
    bool LeanCountEnabled { get; }

    /// <summary>The menu bit of CL_CmdButtons (button 2): a key catcher is up and the menu type is not 8.</summary>
    bool CommandMenuOpen { get; }

    /// <summary>clients+0x2bd0 == 0: the client's preferred stance is stand (+gostand presses +jump only then).</summary>
    bool PreferredStanceIsStand { get; }

    /// <summary>clientGameStates[lcn].lastInput (LAST_INPUT_GAMEPAD 0, keyboard 1): CL_FinishMove copies it into the usercmd
    /// (00614710 via 0067bc30) and PM_FlyMove / the dual-wield hand select read it.</summary>
    int LastInput { get; }

    /// <summary>The loud failure for a path the port has not transcribed.</summary>
    Exception Trap(uint address, string what);
}

/// <summary>
/// One command's worth of client input: CL_CmdButtons' two words plus the state CL_KeyMove / CL_FinishMove read next to
/// them. Taking it consumes the press latches and the selection requests (one call per usercmd).
/// </summary>
/// <param name="Word0">button_bits.array[0] from the kbuttons.</param>
/// <param name="Word1">button_bits.array[1] from the kbuttons.</param>
/// <param name="AdsKeyActive">kb 9 (+speed_throw / +toggleads key) is held (CL_KeyMove's ADS arm input).</param>
/// <param name="ToggleAds">clients+0x44: the toggle-ADS flag (toggleads / IN_ToggleADS flip it, +speed_throw / leaveads clear it).</param>
/// <param name="CycleSteps">Net weapnext (+1) / weapprev (-1) / +weapnext_inventory release (+1) presses since the last command.</param>
/// <param name="InventoryRequest">The inventory key was pressed.</param>
/// <param name="ActionSlot">The last action slot (0..3) pressed since the last command, or -1.</param>
/// <param name="LastInput">clientGameStates[lcn].lastInput (CL_FinishMove's usercmd lastInput).</param>
/// <param name="DirectStanceHeld">Active +prone / +movedown kbuttons, which inhibit CL_ToggleStance and CL_SetStance. This is held state, not a consumed press latch.</param>
internal readonly record struct ClientCommandInput(uint Word0, uint Word1, bool AdsKeyActive, bool ToggleAds, int CycleSteps,
    bool InventoryRequest, int ActionSlot, int LastInput, bool DirectStanceHeld = false);

internal sealed partial class ClientKbuttons(IClientKbuttonsHost host)
{
    /// <summary>kbutton_t (cl_input): the two keys holding it, when it went down, the accumulated down time, the analog
    /// value, active and the pressed-since-last-command latch (offsets 0, 8, 0xc, 0x14, 0x10, 0x11 of a 0x18 entry).</summary>
    sealed class KButton
    {
        public readonly int[] down = new int[2];
        public uint downtime;
        public uint msec;
        public float val;
        public bool active;
        public bool wasPressed;
    }

    // playersKb[0] (one local client on PC).
    readonly KButton[] kb_ = [.. Enumerable.Range(0, 0x2d).Select(_ => new KButton())];

    // Bind_t values (g_bindCommands order, LuiCodEvents.Seam.cs: 0x63..0x66 lean, 0x67/+talk).
    const int BIND_ATTACK1 = 1, BIND_ATTACK0 = 2;
    const int BIND_MELEE1 = 3, BIND_MELEE0 = 4;
    const int BIND_FRAG1 = 5, BIND_FRAG0 = 6;
    const int BIND_SMOKE1 = 7, BIND_SMOKE0 = 8;
    const int BIND_BREATH_SPRINT1 = 9, BIND_BREATH_SPRINT0 = 10;
    const int BIND_USERELOAD1 = 11, BIND_USERELOAD0 = 12;
    const int BIND_SPEED_THROW1 = 13, BIND_SPEED_THROW0 = 14;
    const int BIND_TOGGLEADS_THROW1 = 15, BIND_TOGGLEADS_THROW0 = 16;
    const int BIND_ACTIONSLOT11 = 17, BIND_ACTIONSLOT10 = 18;
    const int BIND_ACTIONSLOT21 = 19, BIND_ACTIONSLOT20 = 20;
    const int BIND_ACTIONSLOT31 = 21, BIND_ACTIONSLOT30 = 22;
    const int BIND_ACTIONSLOT41 = 23, BIND_ACTIONSLOT40 = 24;
    const int BIND_STANCE1 = 31, BIND_STANCE0 = 32;
    const int BIND_GOSTAND1 = 33, BIND_GOSTAND0 = 34;
    const int BIND_SPECNEXT1 = 35, BIND_SPECNEXT0 = 36;
    const int BIND_SPECPREV1 = 37, BIND_SPECPREV0 = 38;
    const int BIND_TOGGLESPEC1 = 39, BIND_TOGGLESPEC0 = 40;
    const int BIND_MELEE_ZOOM1 = 41, BIND_MELEE_ZOOM0 = 42;
    const int BIND_WEAPNEXTINVENTORY1 = 45, BIND_WEAPNEXTINVENTORY0 = 46;
    const int BIND_GAS1 = 47, BIND_GAS0 = 48;
    const int BIND_REVERSE1 = 49, BIND_REVERSE0 = 50;
    const int BIND_HANDBRAKE1 = 51, BIND_HANDBRAKE0 = 52;
    const int BIND_VEHICLEATTACK1 = 53, BIND_VEHICLEATTACK0 = 54;
    const int BIND_VEHICLESECONDATTACK1 = 55, BIND_VEHICLESECONDATTACK0 = 56;
    const int BIND_VEHICLEBOOST1 = 57, BIND_VEHICLEBOOST0 = 58;
    const int BIND_VEHICLEMOVEUP1 = 59, BIND_VEHICLEMOVEUP0 = 60;
    const int BIND_VEHICLEMOVEDOWN1 = 61, BIND_VEHICLEMOVEDOWN0 = 62;
    const int BIND_VEHICLESWITCHSEAT1 = 63, BIND_VEHICLESWITCHSEAT0 = 64;
    const int BIND_FORWARD1 = 65, BIND_FORWARD0 = 66;
    const int BIND_BACK1 = 67, BIND_BACK0 = 68;
    const int BIND_MOVELEFT1 = 69, BIND_MOVELEFT0 = 70;
    const int BIND_MOVERIGHT1 = 71, BIND_MOVERIGHT0 = 72;
    const int BIND_MOVEDOWN1 = 73, BIND_MOVEDOWN0 = 74;
    const int BIND_LEFT1 = 75, BIND_LEFT0 = 76;
    const int BIND_RIGHT1 = 77, BIND_RIGHT0 = 78;
    const int BIND_LOOKUP1 = 79, BIND_LOOKUP0 = 80;
    const int BIND_LOOKDOWN1 = 81, BIND_LOOKDOWN0 = 82;
    const int BIND_STRAFE1 = 83, BIND_STRAFE0 = 84;
    const int BIND_HOLDBREATH1 = 85, BIND_HOLDBREATH0 = 86;
    const int BIND_ACTIVATE1 = 87, BIND_ACTIVATE0 = 88;
    const int BIND_RELOAD1 = 89, BIND_RELOAD0 = 90;
    const int BIND_PRONE1 = 91, BIND_PRONE0 = 92;
    const int BIND_MLOOK1 = 93, BIND_MLOOK0 = 94;
    const int BIND_SPRINT1 = 95, BIND_SPRINT0 = 96;
    const int BIND_LEANLEFT1 = 0x63, BIND_LEANLEFT0 = 0x64, BIND_LEANRIGHT1 = 0x65, BIND_LEANRIGHT0 = 0x66;
    const int BIND_TALK1 = 0x67, BIND_TALK0 = 0x68;
    const int BIND_WEAPNEXT = 106, BIND_INVENTORY = 110, BIND_WEAPPREV = 111, BIND_CENTERVIEW = 112;
    const int BIND_TOGGLEADS = 117, BIND_LEAVEADS = 118;

    // playersKb indices (CL_ExecBinding's jump table + CL_CmdButtons' reads, both checked against t6mp).
    const int KB_SPEED_THROW = 9, KB_JUMP = 10, KB_MOVEDOWN = 0x0b, KB_GOSTAND = 0x0c, KB_MLOOK = 0x0d;
    const int KB_ATTACK = 0x11, KB_HOLDBREATH = 0x12, KB_FRAG = 0x13, KB_SMOKE = 0x14;
    const int KB_MELEE = 0x16, KB_ACTIVATE = 0x17, KB_RELOAD = 0x18, KB_USERELOAD = 0x19;
    const int KB_LEANLEFT = 0x1a, KB_LEANRIGHT = 0x1b, KB_PRONE = 0x1c, KB_ADS_HOLD = 0x1e;
    const int KB_STANCE = 0x1f, KB_SPRINT = 0x20, KB_ATTACK_JAM = 0x2b;

    // IN_ToggleADS 007e64a0: the analog threshold of kb 0x1e's value (the float at 00c6c0fc).
    const float ToggleAdsThreshold = 0.1f;

    // g_leaned (CL_LeanCount_Increment 004f9b50): the lean presses counted for the lean stat while cl_leanCountMin != 0.
    int g_leaned_;

    // gAttackEdgeDetected[lcn] (1154a00): set on the first attack down, cleared on up. The single-shot jam redistribution
    // of IN_Attack_Down 007e5d30 (kb 0x2b instead of kb 0x11 for a click inside iJamFireTime of a single-shot weapon) needs
    // the weapon def and stays a documented remainder: without it the click fires through kb 0x11.
    bool gAttackEdgeDetected_;

    // clients+0x8a7b8/0x8a7bc/0x8a7c0: the +reload / +usereload / +activate tap accounting.
    bool useHeld_;
    int useHeldTime_;
    int useCount_;

    // clients+0x44 (toggle-ADS flag) and IN_ToggleADS' edge latch (1154a01).
    bool toggleAds_;
    bool adsLatch_;

    // The bindings that retail resolves immediately against the predicted playerState; recorded for the game (see header).
    int cycleSteps_;
    bool inventoryRequest_;
    int actionSlot_ = -1;
    bool weapNextInventoryHeld_;

    internal bool ToggleAdsFlag => toggleAds_;
    /// <summary>clients+0x44 = 0 (t6mp 0042bd00(lcn, 0)), from CG_SelectWeaponIndex (0053aa62).</summary>
    internal void ClearToggleAds() => toggleAds_ = false;
    internal bool AdsKeyActive => kb_[KB_SPEED_THROW].active;
    internal bool AttackEdgeDetected => gAttackEdgeDetected_;
    internal int LeanCount => g_leaned_;
    internal int UseCount => useCount_;

    /// <summary>CL_ClearKeys (005788f0): playersKb[lcn] zeroed and gAttackEdgeDetected[lcn] = 0 (a UI lock; nothing else).</summary>
    internal void CL_ClearKeys()
    {
        foreach (KButton b in kb_)
        {
            b.down[0] = 0; b.down[1] = 0; b.downtime = 0; b.msec = 0; b.val = 0.0f;
            b.active = false; b.wasPressed = false;
        }
        gAttackEdgeDetected_ = false;
    }

    /// <summary>
    /// A new client session (connect / level load / reconnect): the clients_t reset CL_ClearState performs for the input
    /// fields (toggle-ADS flag, use accounting, the recorded selection requests) together with the key
    /// state. The next session must not inherit a held key, a half-pressed toggle or a queued weapon request.
    /// </summary>
    internal void ResetSession()
    {
        CL_ClearKeys();
        toggleAds_ = false;
        adsLatch_ = false;
        useHeld_ = false;
        useHeldTime_ = 0;
        useCount_ = 0;
        weapNextInventoryHeld_ = false;
        ClearSelectionRequests();
    }

    void ClearSelectionRequests()
    {
        cycleSteps_ = 0;
        inventoryRequest_ = false;
        actionSlot_ = -1;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // 004a5a20: CL_ExecBinding(lcn, binding, key, value). Every binding but +talk / -talk needs the local client in game
    // with a cgame that has a next snapshot; then the button bindings press or release their kbutton at com_frameTime.
    // Returns true when the binding is not a kbutton binding and still needs the host's command system.
    // ---------------------------------------------------------------------------------------------------------------
    internal bool ExecBinding(int binding, int key, float value)
    {
        if (binding != BIND_TALK0 && binding != BIND_TALK1 && !host.InGame)
            return false;
        uint time = (uint)host.Milliseconds;
        switch (binding)
        {
            case BIND_ATTACK1: IN_Attack_Down(key, time, value); return false;
            case BIND_ATTACK0: IN_Attack_Up(key, time); return false;
            case BIND_MELEE1: IN_KeyDown(kb_[KB_MELEE], key, time, value); return false;
            case BIND_MELEE0: IN_KeyUp(kb_[KB_MELEE], key, time); return false;
            case BIND_FRAG1: IN_KeyDown(kb_[KB_FRAG], key, time, value); return false;
            case BIND_FRAG0: IN_KeyUp(kb_[KB_FRAG], key, time); return false;
            case BIND_SMOKE1: IN_KeyDown(kb_[KB_SMOKE], key, time, value); return false;
            case BIND_SMOKE0: IN_KeyUp(kb_[KB_SMOKE], key, time); return false;
            case BIND_BREATH_SPRINT1:
                IN_KeyDown(kb_[KB_HOLDBREATH], key, time, value);
                IN_KeyDown(kb_[KB_SPRINT], key, time, value);
                if (kb_[KB_ADS_HOLD].active)
                    throw host.Trap(0x0053e6a0, "+breath_sprint with ADS held: CG_AdsAltWeaponDown needs the cgame");
                return false;
            case BIND_BREATH_SPRINT0:
                IN_KeyUp(kb_[KB_HOLDBREATH], key, time);
                IN_KeyUp(kb_[KB_SPRINT], key, time);
                return false;
            case BIND_USERELOAD1: IN_UseReload_Down(key, time, value); return false;
            case BIND_USERELOAD0: IN_UseReload_Up(key, time); return false;
            case BIND_SPEED_THROW1:
                toggleAds_ = false;
                IN_KeyDown(kb_[KB_SPEED_THROW], key, time, value);
                IN_KeyDown(kb_[KB_ADS_HOLD], key, time, value);
                return false;
            case BIND_SPEED_THROW0:
                toggleAds_ = false;
                IN_KeyUp(kb_[KB_SPEED_THROW], key, time);
                IN_KeyUp(kb_[KB_ADS_HOLD], key, time);
                return false;
            case BIND_TOGGLEADS_THROW1:
                IN_KeyDown(kb_[KB_ADS_HOLD], key, time, value);
                IN_ToggleADS();
                return false;
            case BIND_TOGGLEADS_THROW0:
                IN_KeyUp(kb_[KB_ADS_HOLD], key, time);
                IN_ToggleADS();
                return false;
            case BIND_ACTIONSLOT11: ActionSlotDown(0); return false;
            case BIND_ACTIONSLOT21: ActionSlotDown(1); return false;
            case BIND_ACTIONSLOT31: ActionSlotDown(2); return false;
            case BIND_ACTIONSLOT41: ActionSlotDown(3); return false;
            case BIND_ACTIONSLOT10:
            case BIND_ACTIONSLOT20:
            case BIND_ACTIONSLOT30:
            case BIND_ACTIONSLOT40:
            case 25: // +actionslot 5..7 / -actionslot 5..7: no-op in retail CL_ExecBinding (cl_input.cpp).
            case 26:
            case 27:
            case 28:
            case 29:
            case 30:
                return false;
            case BIND_STANCE1:
                // IN_Stance_Down 007e61e0: the kbutton part here; the preferred-stance state (clients+0x2bd0/0x2bcc) is the
                // game's single stance owner (T6ClientStanceInput) and the bridge keeps the stance bits out of the command.
                IN_KeyDown(kb_[KB_STANCE], key, time, value);
                return false;
            case BIND_STANCE0:
                IN_KeyUp(kb_[KB_STANCE], key, time);
                return false;
            case BIND_GOSTAND1:
                // 004a5e91: kb 12 always; then a client whose preferred stance is not stand is stood up (60f9b0) and does
                // not jump, one already standing also presses kb 10 (+jump).
                IN_KeyDown(kb_[KB_GOSTAND], key, time, value);
                if (host.PreferredStanceIsStand)
                    IN_KeyDown(kb_[KB_JUMP], key, time, value);
                return false;
            case BIND_GOSTAND0:
                IN_KeyUp(kb_[KB_GOSTAND], key, time);
                IN_KeyUp(kb_[KB_JUMP], key, time);
                return false;
            case BIND_SPECNEXT1: IN_KeyDown(kb_[0x0f], key, time, value); return false;
            case BIND_SPECNEXT0: IN_KeyUp(kb_[0x0f], key, time); return false;
            case BIND_SPECPREV1: IN_KeyDown(kb_[0x10], key, time, value); return false;
            case BIND_SPECPREV0: IN_KeyUp(kb_[0x10], key, time); return false;
            case BIND_TOGGLESPEC1: IN_KeyDown(kb_[0x0e], key, time, value); return false;
            case BIND_TOGGLESPEC0: IN_KeyUp(kb_[0x0e], key, time); return false;
            case BIND_MELEE_ZOOM1: IN_KeyDown(kb_[KB_MELEE], key, time, value); return false;
            case BIND_MELEE_ZOOM0: IN_KeyUp(kb_[KB_MELEE], key, time); return false;
            case BIND_WEAPNEXTINVENTORY1:
                // 007e6430: armed while connected (connectionState >= 6).
                if (host.ConnectionState >= 6)
                    weapNextInventoryHeld_ = true;
                return false;
            case BIND_WEAPNEXTINVENTORY0:
                // 007e6460: the release cycles forward once if the press armed it.
                if (host.ConnectionState >= 6 && weapNextInventoryHeld_)
                {
                    ++cycleSteps_;
                    weapNextInventoryHeld_ = false;
                }
                return false;
            case BIND_GAS1: IN_KeyDown(kb_[0x22], key, time, value); return false;
            case BIND_GAS0: IN_KeyUp(kb_[0x22], key, time); return false;
            case BIND_REVERSE1: IN_KeyDown(kb_[0x23], key, time, value); return false;
            case BIND_REVERSE0: IN_KeyUp(kb_[0x23], key, time); return false;
            case BIND_HANDBRAKE1: IN_KeyDown(kb_[0x24], key, time, value); return false;
            case BIND_HANDBRAKE0: IN_KeyUp(kb_[0x24], key, time); return false;
            case BIND_VEHICLEATTACK1: IN_KeyDown(kb_[0x26], key, time, value); return false;
            case BIND_VEHICLEATTACK0: IN_KeyUp(kb_[0x26], key, time); return false;
            case BIND_VEHICLESECONDATTACK1: IN_KeyDown(kb_[0x27], key, time, value); return false;
            case BIND_VEHICLESECONDATTACK0: IN_KeyUp(kb_[0x27], key, time); return false;
            case BIND_VEHICLEBOOST1: IN_KeyDown(kb_[0x2a], key, time, value); return false;
            case BIND_VEHICLEBOOST0: IN_KeyUp(kb_[0x2a], key, time); return false;
            case BIND_VEHICLEMOVEUP1: IN_KeyDown(kb_[0x28], key, time, value); return false;
            case BIND_VEHICLEMOVEUP0: IN_KeyUp(kb_[0x28], key, time); return false;
            case BIND_VEHICLEMOVEDOWN1: IN_KeyDown(kb_[0x29], key, time, value); return false;
            case BIND_VEHICLEMOVEDOWN0: IN_KeyUp(kb_[0x29], key, time); return false;
            case BIND_VEHICLESWITCHSEAT1: IN_KeyDown(kb_[0x25], key, time, value); return false;
            case BIND_VEHICLESWITCHSEAT0: IN_KeyUp(kb_[0x25], key, time); return false;
            case BIND_FORWARD1: IN_KeyDown(kb_[2], key, time, value); return false;
            case BIND_FORWARD0: IN_KeyUp(kb_[2], key, time); return false;
            case BIND_BACK1: IN_KeyDown(kb_[3], key, time, value); return false;
            case BIND_BACK0: IN_KeyUp(kb_[3], key, time); return false;
            case BIND_MOVELEFT1: IN_KeyDown(kb_[6], key, time, value); return false;
            case BIND_MOVELEFT0: IN_KeyUp(kb_[6], key, time); return false;
            case BIND_MOVERIGHT1: IN_KeyDown(kb_[7], key, time, value); return false;
            case BIND_MOVERIGHT0: IN_KeyUp(kb_[7], key, time); return false;
            case BIND_MOVEDOWN1: IN_KeyDown(kb_[KB_MOVEDOWN], key, time, value); return false;
            case BIND_MOVEDOWN0: IN_KeyUp(kb_[KB_MOVEDOWN], key, time); return false;
            case BIND_LEFT1: IN_KeyDown(kb_[0], key, time, value); return false;
            case BIND_LEFT0: IN_KeyUp(kb_[0], key, time); return false;
            case BIND_RIGHT1: IN_KeyDown(kb_[1], key, time, value); return false;
            case BIND_RIGHT0: IN_KeyUp(kb_[1], key, time); return false;
            case BIND_LOOKUP1: IN_KeyDown(kb_[4], key, time, value); return false;
            case BIND_LOOKUP0: IN_KeyUp(kb_[4], key, time); return false;
            case BIND_LOOKDOWN1: IN_KeyDown(kb_[5], key, time, value); return false;
            case BIND_LOOKDOWN0: IN_KeyUp(kb_[5], key, time); return false;
            case BIND_STRAFE1: IN_KeyDown(kb_[8], key, time, value); return false;
            case BIND_STRAFE0: IN_KeyUp(kb_[8], key, time); return false;
            case BIND_HOLDBREATH1: IN_KeyDown(kb_[KB_HOLDBREATH], key, time, value); return false;
            case BIND_HOLDBREATH0: IN_KeyUp(kb_[KB_HOLDBREATH], key, time); return false;
            case BIND_ACTIVATE1: IN_Activate_Down(key, time, value); return false;
            case BIND_ACTIVATE0: IN_Activate_Up(key, time); return false;
            case BIND_RELOAD1: IN_Reload_Down(key, time, value); return false;
            case BIND_RELOAD0: IN_Reload_Up(key, time); return false;
            case BIND_PRONE1: IN_KeyDown(kb_[KB_PRONE], key, time, value); return false;
            case BIND_PRONE0: IN_KeyUp(kb_[KB_PRONE], key, time); return false;
            case BIND_MLOOK1: kb_[KB_MLOOK].active = true; return false;
            case BIND_MLOOK0:
                // 004a663a also runs 00478710 and IN_MLookUp's recenter (007e6500); the view recenter is the view lane's.
                kb_[KB_MLOOK].active = false;
                return false;
            case BIND_SPRINT1: IN_KeyDown(kb_[KB_SPRINT], key, time, value); return false;
            case BIND_SPRINT0: IN_KeyUp(kb_[KB_SPRINT], key, time); return false;
            case BIND_LEANLEFT1:
                CL_LeanCount_Increment();
                IN_KeyDown(kb_[KB_LEANLEFT], key, time, value);
                return false;
            case BIND_LEANLEFT0:
                IN_KeyUp(kb_[KB_LEANLEFT], key, time);
                return false;
            case BIND_LEANRIGHT1:
                CL_LeanCount_Increment();
                IN_KeyDown(kb_[KB_LEANRIGHT], key, time, value);
                return false;
            case BIND_LEANRIGHT0:
                IN_KeyUp(kb_[KB_LEANRIGHT], key, time);
                return false;
            case BIND_TALK1: IN_KeyDown(kb_[0x2c], key, time, value); return false;
            case BIND_TALK0: IN_KeyUp(kb_[0x2c], key, time); return false;
            case BIND_WEAPNEXT: ++cycleSteps_; return false;
            case BIND_WEAPPREV: --cycleSteps_; return false;
            case BIND_INVENTORY: inventoryRequest_ = true; return false;
            case BIND_CENTERVIEW:
                throw host.Trap(0x007e6500, "centerview: IN_CenterView needs the client viewangles (view lane)");
            case BIND_TOGGLEADS: toggleAds_ = !toggleAds_; return false;
            case BIND_LEAVEADS: toggleAds_ = false; return false;
        }
        return true;
    }

    // Action-slot +down (42e6b0 slots 0-3): the cgame resolves it against the predicted action-slot type (specify-weapon,
    // alt-toggle, nightvision). The request is recorded and the game resolves it (or traps) when the command is built; the
    // release (4ffe30) and the cgame guards are not ported.
    void ActionSlotDown(int slot) => actionSlot_ = slot;

    // 004f9b50: CL_LeanCount_Increment: g_leaned counts while cl_leanCountMin (int 1 [0, 10]) is nonzero.
    void CL_LeanCount_Increment()
    {
        if (host.LeanCountEnabled)
            ++g_leaned_;
    }

    // 007e5d30: IN_Attack_Down (without the single-shot jam redistribution, see the header).
    void IN_Attack_Down(int key, uint time, float value)
    {
        gAttackEdgeDetected_ = true;
        IN_KeyDown(kb_[KB_ATTACK], key, time, value);
    }

    // 007e5eb0: IN_Attack_Up clears the edge and both the fire button and the jam button.
    void IN_Attack_Up(int key, uint time)
    {
        gAttackEdgeDetected_ = false;
        IN_KeyUp(kb_[KB_ATTACK], key, time);
        IN_KeyUp(kb_[KB_ATTACK_JAM], key, time);
    }

    // 007e5a30 / 007e5a80, 007e5b30 / 007e5b80, 007e5c30 / 007e5c80: IN_Activate / IN_Reload / IN_UseReload Down / Up.
    void IN_Activate_Down(int key, uint time, float value)
    {
        IN_UpdateUseHeld();
        IN_KeyDown(kb_[KB_ACTIVATE], key, time, value);
    }

    void IN_Activate_Up(int key, uint time)
    {
        IN_UpdateUseCount();
        IN_KeyUp(kb_[KB_ACTIVATE], key, time);
    }

    void IN_Reload_Down(int key, uint time, float value)
    {
        IN_UpdateUseHeld();
        IN_KeyDown(kb_[KB_RELOAD], key, time, value);
    }

    void IN_Reload_Up(int key, uint time)
    {
        IN_UpdateUseCount();
        IN_KeyUp(kb_[KB_RELOAD], key, time);
    }

    void IN_UseReload_Down(int key, uint time, float value)
    {
        IN_UpdateUseHeld();
        IN_KeyDown(kb_[KB_USERELOAD], key, time, value);
    }

    void IN_UseReload_Up(int key, uint time)
    {
        IN_UpdateUseCount();
        IN_KeyUp(kb_[KB_USERELOAD], key, time);
    }

    // IN_UpdateUseHeld: clients+0x8a7b8 = 1, +0x8a7bc = now when connected.
    void IN_UpdateUseHeld()
    {
        if (5 < host.ConnectionState && !useHeld_)
        {
            useCount_ = 0;
            useHeld_ = true;
            useHeldTime_ = host.Milliseconds;
        }
    }

    // IN_UpdateUseCount: within 500 ms of held: count++, else reset.
    void IN_UpdateUseCount()
    {
        if (5 < host.ConnectionState)
        {
            if (host.Milliseconds - useHeldTime_ < 500)
                ++useCount_;
            else
                useCount_ = 0;
            useHeld_ = false;
        }
    }

    // 007e64a0: IN_ToggleADS (latch on the analog edge of kb 0x1e; flips clients+0x44), active while connectionState >= 6.
    void IN_ToggleADS()
    {
        if (host.ConnectionState < 6)
            return;
        float val = kb_[KB_ADS_HOLD].val;
        if (ToggleAdsThreshold > val)
            adsLatch_ = false;
        if (val >= ToggleAdsThreshold && !adsLatch_)
        {
            toggleAds_ = !toggleAds_;
            adsLatch_ = true;
        }
    }

    // 007e5890: IN_KeyDown(b, key, time, value).
    static void IN_KeyDown(KButton b, int key, uint time, float value)
    {
        b.val = value;
        if (key == b.down[0] || key == b.down[1])
            return;
        if (b.down[0] == 0)
            b.down[0] = key;
        else if (b.down[1] == 0)
            b.down[1] = key;
        else
            return;   // Com_Printf(0x19, "Three keys down for a button!\n")
        if (!b.active)
        {
            b.downtime = time;
            b.active = true;
            b.wasPressed = true;
        }
    }

    // 007e58d0: IN_KeyUp(b, key, time). (time is never 0 here: the frame_msec / 2 arm is not reached.)
    static void IN_KeyUp(KButton b, int key, uint time)
    {
        int first = b.down[0];
        if (first == key)
            b.down[0] = 0;
        else if (b.down[1] == key)
        {
            b.down[1] = 0;
            if (first != 0)
                return;
        }
        else
            return;
        if (b.down[1] != 0)
            return;
        b.active = false;
        b.msec += time - b.downtime;
        b.val = 0.0f;
    }

    static void EmitWord0(uint[] words, int kb, uint mask, KButton[] all)
    {
        if (all[kb].active || all[kb].wasPressed)
            words[0] |= mask;
        all[kb].wasPressed = false;
    }

    static void EmitWord1(uint[] words, int kb, uint mask, KButton[] all)
    {
        if (all[kb].active || all[kb].wasPressed)
            words[1] |= mask;
        all[kb].wasPressed = false;
    }

    // 0049b310: CL_UpdateCmdButton (the analog gas row: kb 0x22 val spread over 3 bits from button 0x13).
    void UpdateCmdButton(uint[] words, int kbButton, int buttonBit, int numBits)
    {
        KButton b = kb_[kbButton];
        if (b.active || b.wasPressed)
        {
            if (numBits == 1)
            {
                words[(uint)buttonBit >> 5] |= 0x80000000u >> (buttonBit & 0x1f);
                b.wasPressed = false;
                return;
            }
            uint bit = 1;
            float scale = (1 << numBits) - 1;
            for (int i = 0; i < numBits; ++i)
            {
                if ((((int)(scale * b.val)) & bit) != 0)
                    words[(uint)buttonBit >> 5] |= 0x80000000u >> (buttonBit & 0x1f);
                ++buttonBit;
                bit = bit << 1 | (bit >> 31);
            }
        }
        b.wasPressed = false;
    }

    // CL_CmdButtons 007e6d20: word 0 / word 1 rows in the retail order; every row clears its press latch.
    void CmdButtonsBoth(uint[] words)
    {
        EmitWord0(words, KB_ATTACK, 0x80000000u, kb_);
        EmitWord0(words, KB_HOLDBREATH, 0x40000u, kb_);
        EmitWord0(words, KB_FRAG, 0x20000u, kb_);
        // kb 0x15 -> word1 0x10 (no ExecBinding writer in MP; stays zero unless driven externally).
        EmitWord1(words, 0x15, 0x10u, kb_);
        EmitWord0(words, KB_SMOKE, 0x10000u, kb_);
        EmitWord0(words, KB_MELEE, 0x20000000u, kb_);
        EmitWord0(words, KB_ACTIVATE, 0x10000000u, kb_);
        EmitWord0(words, KB_RELOAD, 0x8000000u, kb_);
        EmitWord0(words, KB_USERELOAD, 0x4000000u, kb_);
        EmitWord0(words, KB_LEANLEFT, 0x2000000u, kb_);
        EmitWord0(words, KB_LEANRIGHT, 0x1000000u, kb_);
        EmitWord0(words, KB_PRONE, 0x800000u, kb_);
        EmitWord0(words, 0x1d, 0x400000u, kb_);
        EmitWord0(words, KB_JUMP, 0x200000u, kb_);
        EmitWord0(words, KB_ADS_HOLD, 0x80u, kb_);
        UpdateCmdButton(words, 0x22, 0x13, 3);
        EmitWord0(words, 0x23, 0x200u, kb_);
        EmitWord0(words, 0x24, 0x100u, kb_);
        EmitWord0(words, 0x25, 8u, kb_);
        EmitWord1(words, 0x26, 0x20000000u, kb_);
        EmitWord1(words, 0x27, 0x10000000u, kb_);
        EmitWord1(words, 0x28, 0x8000000u, kb_);
        EmitWord1(words, 0x29, 0x4000000u, kb_);
        EmitWord1(words, 0x2a, 1u, kb_);
        EmitWord1(words, KB_ATTACK_JAM, 0x2000000u, kb_);
        EmitWord1(words, KB_STANCE, 2u, kb_);
        if (host.CommandMenuOpen)
            words[0] |= 4u;
        // The spectator arm (connectionState > 6 and the predicted pm_type 5 -> kb 12 as w0 0x200000, 007e7023) needs the
        // predicted playerState and stays unported: spectator input is its lane (CL_SpectatorInput 007e6800).
    }

    /// <summary>
    /// CL_CmdButtons plus the state the rest of CL_CreateCmd reads from the key table: the next usercmd's two button
    /// words (the press latches clear), kb 9 and the toggle-ADS flag (CL_KeyMove 007e6bb2), and the selection requests
    /// the weapon bindings raised since the last command (cleared). Call it once per usercmd.
    /// </summary>
    internal ClientCommandInput TakeCommandInput()
    {
        var words = new uint[2];
        CmdButtonsBoth(words);
        var input = new ClientCommandInput(words[0], words[1], kb_[KB_SPEED_THROW].active, toggleAds_, cycleSteps_,
            inventoryRequest_, actionSlot_, host.LastInput, kb_[KB_PRONE].active || kb_[KB_MOVEDOWN].active);
        ClearSelectionRequests();
        return input;
    }
}
