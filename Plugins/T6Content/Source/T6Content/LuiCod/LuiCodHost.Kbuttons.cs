namespace T6.Content.LuiCod;

// ============================================================================
// The LuiCodHost end of the client's button state. The kbutton table, the CL_ExecBinding dispatch and CL_CmdButtons live in
// ClientKbuttons (LuiCod/ClientKbuttons.cs: standalone so the focused tests drive the same code); this file wires it to the
// host: the in-game gate, the frame clock, the menu state, CL_ClearKeys on a UI lock (LuiCod seam), the bindings that need
// the host's command system, and the per-command snapshot the game consumes.
// ============================================================================
internal sealed partial class LuiCodHost
{
    ClientKbuttons kbuttons_ = null!;

    /// <summary>
    /// clients+0x2bd0 == 0 (the client's preferred stance is stand), answered by the owner of the stance state machine (the
    /// game). Unset: a client without a stance machine, whose preferred stance is its zero-initialised stand.
    /// </summary>
    public Func<bool>? PreferredStanceIsStand;

    void InitKbuttons()
    {
        kbuttons_ = new ClientKbuttons(new KbuttonsHost(this));
        Engine.ScoreboardClose = ScoresUp;
        Engine.ScoreboardToggle = ToggleScores;
        // LUI_CoD_LuaCall_LockInput -> CL_ClearKeys (005788f0).
        Engine.ClearKeys = _ => kbuttons_.CL_ClearKeys();
        // CG_SelectWeaponIndex 0053aa62 -> 0042bd00(lcn, 0): a selection that is no alt switch leaves toggled ADS.
        Engine.ClearToggleAds = _ => kbuttons_.ClearToggleAds();
    }

    sealed class KbuttonsHost(LuiCodHost host) : IClientKbuttonsHost
    {
        // CL_ExecBinding's gate (004a5a20): clientUIActives[lcn].flags bit 5 and a cgame with a next snapshot.
        public bool InGame => (host.Engine.clientUIActiveFlags >> 5 & 1) != 0 && host.CgHasSnapshot;
        public int ConnectionState => host.ConnectionState;
        public int Milliseconds => Sys_Milliseconds_();
        public bool LeanCountEnabled =>
            host.Dvars.Dvar_FindVar("cl_leanCountMin") is { } leanCountMin && T6.Content.LuiCod.Dvars.Dvar_GetInt(leanCountMin) != 0;
        public bool CommandMenuOpen => host.KeyCatchers != 0 && host.Engine.currentMenuType != 8;
        public int LastInput => host.Engine.clientGameStates[0].lastInput;
        public bool PreferredStanceIsStand => host.PreferredStanceIsStand?.Invoke() ?? true;
        public Exception Trap(uint address, string what) => new Hks.HksTrapException(address, "CL_ExecBinding " + what);
    }

    // 004a5a20: CL_ExecBinding(lcn, binding, key, value). The kbutton bindings run in ClientKbuttons; the rest go to the host,
    // which owns the rest of the client's command handling (cl_input.cpp:506-567).
    internal void CL_ExecBinding(int localClientNum, int binding, int key, float value)
    {
        if (!kbuttons_.ExecBinding(binding, key, value))
            return;
        switch (binding)
        {
            case 0x61: ScoresDown(localClientNum); return;
            case 0x62: ScoresUp(localClientNum); return;
            case 0x69: CL_ToggleMenu(localClientNum); return;
            case 0x6c: Engine.Cmd.Cbuf_AddText(localClientNum, "chatmodepublic\n"u8); return;
            case 0x6d: Engine.Cmd.Cbuf_AddText(localClientNum, "chatmodeteam\n"u8); return;
            case 0x71: // togglecrouch (stance owned by WalkingCharacter / T6ClientStanceInput)
            case 0x72: // toggleprone
            case 0x73: // goprone
            case 0x74: // gocrouch
                return;
            case 0x79: Engine.Cmd.Cbuf_AddText(localClientNum, "screenshotJpeg\n"u8); return;
            case 0x7a: ToggleScores(localClientNum); return;
            case 0x7c: Engine.Cmd.Cbuf_AddText(localClientNum, "chooseclass_hotkey\n"u8); return;
            case 0x7d: Engine.Cmd.Cbuf_AddText(localClientNum, "acceptLastGameInvite\n"u8); return;
        }
        var exec = ExecBinding ?? throw new Hks.HksTrapException(0x004d8a40,
            $"CL_ExecBinding({(binding >= 0 && binding < LuiCod.g_bindCommands.Length ? System.Text.Encoding.Latin1.GetString(LuiCod.g_bindCommands[binding]) : binding.ToString())}): the host has no command system");
        exec(localClientNum, binding, key, value);
    }

    /// <summary>CL_ClearKeys (005788f0) for the local client.</summary>
    internal void CL_ClearKeys(int localClientNum) => kbuttons_.CL_ClearKeys();

    /// <summary>A new client session (connect, level load, reconnect): the key state and the input-owned clients_t fields reset.</summary>
    internal void ResetClientInput()
    {
        Engine.locSelInputState = 0;
        kbuttons_.ResetSession();
    }

    /// <summary>
    /// CL_CmdButtons (007e6d20) with the rest of what CL_CreateCmd reads from the key table (kb 9, the toggle-ADS flag, the
    /// recorded weapon-selection requests): everything the next usercmd needs from the client's bindings. Consumes the
    /// press latches and the requests; call it once per command.
    /// </summary>
    internal ClientCommandInput TakeCommandInput(int localClientNum) => kbuttons_.TakeCommandInput();
}
