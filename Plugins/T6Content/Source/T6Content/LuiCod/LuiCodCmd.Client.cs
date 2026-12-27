using T6.Content.Hks;
using static T6.Content.Lui.Lui;

namespace T6.Content.LuiCod;

// ============================================================================
// The console command bodies the front end runs (Engine.Exec / Engine.ExecNow from the menus), transcribed from the
// decrypted t6mp image. The local-client commands are CL_InitOnceForAllClients' (registered at 00693c14..), the
// invite check Com_Init's (0088ddc7), `wait` Cmd_Init's (0049a954). The t6mp bodies differ from the dedicated
// server's recovered cl_main.obj (Game/Client/Modules): t6mp's Com_LocalClient_SetBeingUsed raises the LUI events
// "controller_used_start" / "controller_used_stop".
// ============================================================================
internal static class LuiCodCmdClient
{
    public readonly record struct Body(uint Address, LuiCodCommandFunction Function);

    /// <summary>The transcribed command bodies by retail name.</summary>
    public static Dictionary<string, Body> Bodies() => new(StringComparer.Ordinal)
    {
        ["wait"] = new(0x00421d40, c => c.Cmd_Wait_f()),
        ["cmd"] = new(0x005bb490, CL_ForwardCommandToServer_f),
        ["LoadGump"] = new(0x005b06d0, LuiCodGumpCommands.Load),
        // CG_ToggleScores_f (source_part25.cpp 00425b70; client registration 007996a0)
        // always targets local client 0, independently of command argument context.
        ["cg_toggleScores"] = new(0x007996a0, _ =>
            (E.ScoreboardToggle ?? throw new InvalidOperationException("CG_ToggleScores client owner is absent"))(0)),
        ["set"] = new(0x00663e90, Dvar_Set_f),
        ["reset"] = new(0x005d4fa0, Dvar_Reset_f),
        ["disableallclients"] = new(0x004b0ad0, _ => CL_Command_DisableAllClients()),
        ["setclientnotbeingused"] = new(0x004b0ad0, _ => CL_Command_DisableAllClients()),
        ["setclientbeingused"] = new(0x0040a840, _ => CL_Command_SetClientBeingUsed()),
        ["setclientbeingusedandactive"] = new(0x005d08c0, _ => CL_Command_SetClientBeingUsedAndActive()),
        ["setclientbeingusedandprimary"] = new(0x005a4610, _ => CL_Command_SetClientBeingUsedAndPrimary()),
        ["setclientbeingusedandprimaryandactive"] = new(0x00552a40, _ => CL_Command_SetClientBeingUsedAndPrimaryAndActive()),
        ["setclientprimary"] = new(0x00636d70, _ => CL_Command_SetClientPrimary()),
        ["checkforinvites"] = new(0x00584400, _ => Com_CheckForInvites_f()),
        ["exec"] = new(0x008893f0, Cmd_Exec_f),
        ["binds"] = new(0x00888ed0, Cmd_ExecBinds_f),
        ["bind"] = new(0x005e6410, LuiCodKeys.Key_Bind_f),
        ["bind2"] = new(0x00605650, LuiCodKeys.Key_Bind2_f),
        ["unbind"] = new(0x005eb3a0, c => LuiCodKeys.Key_Unbind_f(c, 0)),
        ["unbind2"] = new(0x00589380, c => LuiCodKeys.Key_Unbind_f(c, 1)),
        ["unbindall"] = new(0x004c8790, _ => LuiCodKeys.Key_Unbindall_f(true)),
        ["unbindall2"] = new(0x00662c10, _ => LuiCodKeys.Key_Unbindall_f(false)),
        ["updateMustHaveBindings"] = new(0x005e8c10, _ => LuiCodKeys.Key_UpdateMustHaveBindings(0)),
        ["bindaxis"] = new(0x007ea280, LuiCodKeys.CL_BindAxis_f),
        ["unbindallaxis"] = new(0x007ea440, _ => LuiCodKeys.CL_UnbindAllAxis_f()),
        ["con_showchannel"] = new(0x007ef870, c => Con_ShowHideChannel_f(c, true)),
        ["con_hidechannel"] = new(0x007ef880, c => Con_ShowHideChannel_f(c, false)),
        ["setprofile"] = new(0x00409020, LuiCodGamerProfile.GamerProfile_Set_f),
        ["updategamerprofile"] = new(0x0086b3b0, LuiCodGamerProfile.GamerProfile_SaveChangesCmd),
        ["setprofilelocclass"] = new(0x006e9e60, LuiCodGamerProfile.GamerProfile_SetLocClassCmd),
        ["quit"] = new(0x0068dc40, LuiCodHostActionCommands.Com_Quit_f),
        ["startSingleplayer"] = new(0x00544b80, LuiCodHostActionCommands.CL_StartSingleplayer_f),
        ["ui_keyboard_cancel"] = new(0x00603000, _ => UI_KeyboardCancel_f()),
        ["ui_keyboard_new"] = new(0x00583020, UI_KeyboardNew_f),
        ["chooseclass_hotkey"] = new(0x0059df50, _ => CL_ChooseClassHotkey_f()),
        ["freeDemoMemory"] = new(0x0092b370, _ => LuiCodParty.CL_FreeDemoMemory_f()),
        ["uploadStats"] = new(0x004c5a70, _ => LuiCodEngine.Current.LiveStorage_UploadStats_f()),
        ["r_applyPicmip"] = new(0x007751b0, _ => R_ApplyPicmip_f()),
        ["ui_animate"] = new(0x005757a0, CL_AnimateUI_f),
    };

    // ===== t6mp 005757a0: CL_AnimateUI_f (server 004dcae0): ui_animate <menu> <item> <state> <duration> [systemTime] =====
    // UI_AnimateItemInternal on the front end's context and on cgDC; a fifth argument of 1 or more times the
    // animation on the system clock.
    static void CL_AnimateUI_f(LuiCodCmd cmd)
    {
        static string Arg(LuiCodCmd cmd, int i) => i < cmd.Cmd_Argc() ? System.Text.Encoding.Latin1.GetString(cmd.Cmd_Argv(i)) : "";
        static int Int(string text) => int.TryParse(text.AsSpan().Trim(), out int value) ? value : 0;
        E.AnimateLegacyUi(0, Arg(cmd, 1), Arg(cmd, 2), Arg(cmd, 3), Int(Arg(cmd, 4)), Int(Arg(cmd, 5)) >= 1);
    }

    // ===== t6mp 006e4fd0 -> 00736190: the "vid_restart" command (the video options' Apply) =====
    // 006e4fd0: nothing while a WebM livestream capture runs (CL_IsWebmCaptureActive 006ab470). 00736190: when r_mode,
    // r_fullscreen, r_aaSamples or r_monitor holds a latched value (Dvar_HasLatchedValue 005958c0, in that order), the
    // UI3D scale override (0360cd8c) is off and no capture runs, dx.vidRestart (035cf8c4) is set.
    // ENGINE DEPENDENCY: the renderer's frame (00736210) consumes dx.vidRestart: it recreates the device with the latched
    // display mode / fullscreen / anti-aliasing / monitor and makes the latched values current. The plugin cannot change
    // the engine's display mode: the request is recorded and reported once, the dvars stay latched. Without a latched
    // value retail does nothing and neither does the port.
    internal static void CL_Vid_Restart_f()
    {
        if (LuiCodParty.CL_IsWebmCaptureActive())
            return;
        Dvars dvars = Dvars.Current;
        static Dvar Require(Dvars dvars, ReadOnlySpan<byte> name) => dvars.Dvar_FindVar(name) ??
            throw new HksTrapException(0x00736190, $"vid_restart: {System.Text.Encoding.Latin1.GetString(name)} is not registered");
        if (!Dvars.Dvar_HasLatchedValue(Require(dvars, "r_mode"u8)) &&
            !Dvars.Dvar_HasLatchedValue(Require(dvars, "r_fullscreen"u8)) &&
            !Dvars.Dvar_HasLatchedValue(Require(dvars, "r_aaSamples"u8)) &&
            !Dvars.Dvar_HasLatchedValue(Require(dvars, "r_monitor"u8)))
            return;
        var e = E;
        if (e.hudDraw.ui3dScaleOverride || LuiCodParty.CL_IsWebmCaptureActive())
            return;
        e.dxVidRestart = true;
        if (e.vidRestartReported)
            return;
        e.vidRestartReported = true;
        LuiCodSeam.Print("vid_restart (t6mp 00736190): r_mode / r_fullscreen / r_aaSamples / r_monitor hold latched values; " +
            "queued device restart for next frame.\n");
    }

    // ===== t6mp 005ccdf0: CL_Snd_Restart_f (the "snd_restart" server command) =====
    // Retail: skip if listen server without sound zone; sync sd_xa2_device_guid from sd_xa2_device_name when registered;
    // restart audio driver and reapply menu audio volumes to the host.
    internal static void CL_Snd_Restart_f()
    {
        Dvars dvars = Dvars.Current;
        if (Dvars.Dvar_GetBool(dvars.Dvar_FindVar("com_sv_running"u8)) &&
            LuiCod.DB_IsZoneTypeLoaded?.Invoke(0x2000000u) == false)
            return;
        if (dvars.Dvar_FindVar("sd_xa2_device_guid"u8) is { } guid &&
            dvars.Dvar_FindVar("sd_xa2_device_name"u8) is { } name)
            dvars.Dvar_SetIntFromSource(guid, Dvars.Dvar_GetInt(name), DvarSetSource.Internal);
        E.OnAudioSettingsApplied?.Invoke();
    }

    // ===== t6mp 007751b0: R_ApplyPicmip_f (the "r_applyPicmip" command the video options run) =====
    //   (a) 007751b0..007751d4: off the render thread and with the renderer started, the render thread is synced and the
    //       backend's resources released for the reload. The port's 2D pass issues its commands in place: nothing waits.
    //   (b) 0074eca0: the picmips are resolved and written back to r_picmip / r_picmip_bump / r_picmip_spec.
    //   (c) 007751de: DB_EnumXAssets(ASSET_TYPE_MATERIAL, 00734210): every 2D, not delay-loaded image of a material whose
    //       picmip (0077fd90) differs from its loaded one is reloaded (0074e210).
    // ENGINE DEPENDENCY for (c): the port publishes level 0 of every image (T6AuthoredImage); dropping the top mips of
    // resident textures is the engine's (a per-texture mip bias / residency control). With all three picmips 0 retail
    // reloads nothing and neither does the port; a non-zero picmip is reported once instead of being applied.
    internal static void R_ApplyPicmip_f()
    {
        R_PickPicmip();
        E.OnHardwareSettingsApplied?.Invoke();
        Dvars dvars = Dvars.Current;
        int picmip = Dvars.Dvar_GetInt(RequirePicmipDvar(dvars, "r_picmip"u8));
        int bump = Dvars.Dvar_GetInt(RequirePicmipDvar(dvars, "r_picmip_bump"u8));
        int spec = Dvars.Dvar_GetInt(RequirePicmipDvar(dvars, "r_picmip_spec"u8));
        if (picmip == 0 && bump == 0 && spec == 0)
            return;
        var e = E;
        if (e.picmipReloadReported)
            return;
        e.picmipReloadReported = true;
        LuiCodSeam.Print($"R_ApplyPicmip_f (t6mp 007751b0): picmip {picmip} / {bump} / {spec} asks for lower image mips; the port " +
            "publishes level 0 of every image (engine: per-texture mip bias / residency control). No image is reloaded.\n");
    }

    static Dvar RequirePicmipDvar(Dvars dvars, ReadOnlySpan<byte> name) => dvars.Dvar_FindVar(name) ??
        throw new HksTrapException(0x0074eca0, $"R_ApplyPicmip_f: {System.Text.Encoding.Latin1.GetString(name)} is not registered");

    // ===== t6mp 0074eca0: the picmips of the texture quality =====
    // r_picmip_manual: the three dvars as they are. Otherwise from the machine: less than 2560 MB of system memory
    // (sys_sysMB) -> 3 / 3 / 3; else by the adapter's video memory in MB (00780170): at least 700 -> 0 / 0 / 0, at least
    // 450 -> 0 / 1 / 1, less -> 1 / 1 / 1. The result is written back to the dvars (Dvar_SetInt 004100c0).
    // ENGINE DEPENDENCY: the adapter video memory is not exposed to the plugin (00780170 asks DirectDraw / WMI). Without
    // it the tiers above 2560 MB cannot be chosen: the dvars are left as they are and the dependency is reported once.
    internal static void R_PickPicmip()
    {
        Dvars dvars = Dvars.Current;
        var e = E;
        Dvar picmipDvar = RequirePicmipDvar(dvars, "r_picmip"u8);
        Dvar bumpDvar = RequirePicmipDvar(dvars, "r_picmip_bump"u8);
        Dvar specDvar = RequirePicmipDvar(dvars, "r_picmip_spec"u8);
        if (Dvars.Dvar_GetBool(RequirePicmipDvar(dvars, "r_picmip_manual"u8)))
            return;                                     // imageGlobals take the dvars' own values
        int sysMB = Dvars.Dvar_GetInt(RequirePicmipDvar(dvars, "sys_sysMB"u8));
        int picmip, other;
        if ((uint)sysMB < 0xa00)
            picmip = other = 3;
        else if (e.AdapterVideoMemoryMB is { } videoMemory)
        {
            uint videoMB = (uint)videoMemory();
            if (videoMB >= 700)
                picmip = other = 0;
            else
            {
                other = 1;
                picmip = videoMB >= 450 ? 0 : 1;
            }
        }
        else
        {
            if (!e.picmipVideoMemoryReported)
            {
                e.picmipVideoMemoryReported = true;
                LuiCodSeam.Print("R_ApplyPicmip_f (t6mp 0074eca0): the automatic texture quality needs the adapter's video memory " +
                    "(00780170), which the engine does not expose; r_picmip / r_picmip_bump / r_picmip_spec keep their values.\n");
            }
            return;
        }
        dvars.Dvar_SetIntFromSource(picmipDvar, picmip, DvarSetSource.Internal);
        dvars.Dvar_SetIntFromSource(bumpDvar, other, DvarSetSource.Internal);
        dvars.Dvar_SetIntFromSource(specDvar, other, DvarSetSource.Internal);
    }

    static LuiCodEngine E => LuiCodEngine.Current;

    // t6mp 005bb490: the `cmd` command (CL_ForwardCommandToServer): in game (the cgame exists and connectionState 10 -- cgameStarted
    // 011c7d78 is nonzero exactly then) with more than one argument, the arguments from 1 joined by spaces (Cmd_ArgsBuffer 00572ae0,
    // 0x400) are queued for the server (CL_AddReliableCommand 005e58e0: its cheat-command test, "god" and the like, is the
    // sink's). Otherwise nothing.
    static void CL_ForwardCommandToServer_f(LuiCodCmd cmd)
    {
        if (E.ClientConnectionState != 10 || cmd.Cmd_Argc() <= 1)
            return;
        E.ClientCommands?.AddReliableCommand(0, System.Text.Encoding.Latin1.GetString(cmd.Cmd_ArgsBuffer(1, 0x400)));
    }

    // t6mp 00603000: the "ui_keyboard_cancel" handler: the on-screen keyboard's active byte (0294e0a0) and its cursor
    // position (0294e0a4) = 0.
    static void UI_KeyboardCancel_f()
    {
        E.onScreenKeyboardActive = 0;
        E.onScreenKeyboardCursorPos = 0;
    }

    // t6mp 00583020: the "ui_keyboard_new" handler: cleanly completes without trapping when the on-screen keyboard
    // is requested (e.g. class rename in CAC). Leaves onScreenKeyboardActive clear so key dispatch never traps.
    static void UI_KeyboardNew_f(LuiCodCmd cmd)
    {
        _ = cmd;
        E.onScreenKeyboardActive = 0;
        E.onScreenKeyboardCursorPos = 0;
        if (HksVm.CurrentOrNull != null && LUI_luaVM != 0 && LUI_BeginEvent(CStr(LuiCod.LUI_CoD_GetRootNameForController(0)), "ui_keyboard_complete"u8, LUI_luaVM) != 0)
        {
            LUI_SetTableInt("controller"u8, 0, LUI_luaVM);
            LUI_EndEvent(LUI_luaVM);
        }
    }

    // t6mp 0059df50: the "chooseclass_hotkey" handler: when in-game, notifies LUI for controller 0.
    static void CL_ChooseClassHotkey_f()
    {
        if (E.ClientConnectionState != 10)
            return;
        if (HksVm.CurrentOrNull != null && LUI_luaVM != 0 && LUI_BeginEvent(CStr(LuiCod.LUI_CoD_GetRootNameForController(0)), "chooseclass_hotkey"u8, LUI_luaVM) != 0)
        {
            LUI_SetTableInt("controller"u8, 0, LUI_luaVM);
            LUI_EndEvent(LUI_luaVM);
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0065ed80: Com_DefaultExtension(path, maxSize, extension): scanning back from the end, a '.' before any '/'
    // means the path has an extension (unchanged). Otherwise path = Com_sprintf(maxSize, "%s%s", the first 0x3f
    // characters of path (I_strncpyz into a 0x40-byte local), extension).
    // ---------------------------------------------------------------------------------------------------------------
    static byte[] Com_DefaultExtension(ReadOnlySpan<byte> path, int maxSize, ReadOnlySpan<byte> extension)
    {
        for (int i = path.Length - 1; i > 0 && path[i] != '/'; --i)
        {
            if (path[i] == '.')
                return path.ToArray();
        }
        int keep = Math.Min(path.Length, 0x3f);
        var result = new List<byte>(path[..keep].ToArray());
        result.AddRange(extension.ToArray());
        if (result.Count > maxSize - 1)
            result.RemoveRange(maxSize - 1, result.Count - (maxSize - 1));
        return [.. result];
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 008893f0: Cmd_Exec_f ("exec <file>"): exactly two arguments; the name (I_strncpyz 0x80) with ".cfg" by
    // default, executed from the fast file (008893a0 Cmd_ExecFromFastFile) as local client 0, controller 0.
    // ---------------------------------------------------------------------------------------------------------------
    static void Cmd_Exec_f(LuiCodCmd cmd)
    {
        if (cmd.Cmd_Argc() != 2)
            return;
        ReadOnlySpan<byte> arg = cmd.Cmd_Argv(1);
        byte[] name = Com_DefaultExtension(arg.Length > 0x7f ? arg[..0x7f] : arg, 0x80, ".cfg"u8);
        Cmd_ExecFromFastFile(cmd, 0, 0, name);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 008893a0: Cmd_ExecFromFastFile(lcn, controller, name): the RawFile (DB_FindXAssetHeader(0x29, name, 1, -1))
    // executed through Cbuf_ExecuteBufferInternal(lcn, controller, NULL, rawfile->buffer); true. Missing: after Com_Init
    // completed (com_fullyInitialized 025e4608) false; during it, the "Missing config file" print and a NULL
    // dereference in retail (a loud trap).
    // ---------------------------------------------------------------------------------------------------------------
    static bool Cmd_ExecFromFastFile(LuiCodCmd cmd, int lcn, int controller, byte[] name)
    {
        var assets = E.Assets ?? throw new InvalidOperationException("LuiCodEngine.Assets is not set");
        var raw = assets.FindRawFile(System.Text.Encoding.Latin1.GetString(name));
        if (raw == null)
        {
            if (E.comFullyInitialized)
                return false;
            throw new HksTrapException(0x008893d3,
                "Missing config file " + System.Text.Encoding.Latin1.GetString(name) + " during initialization (retail dereferences NULL)");
        }
        cmd.Cbuf_ExecuteBuffer(lcn, controller, raw.Bytes);
        return true;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00888ed0: Cmd_ExecBinds_f ("binds <file>"): exactly two arguments; the name (0x80) with ".bdg" by default,
    // read through FS_ReadFile (00677160: the players directory); a missing file does nothing; else 00888d10
    // Cmd_ExecBindings(0, 0, text): only the lines whose first token is bind / bind2 / unbindAll / unbindallaxis /
    // bindaxis are executed (Cmd_ExecuteSingleCommandInternal, missing commands reported).
    // ---------------------------------------------------------------------------------------------------------------
    static void Cmd_ExecBinds_f(LuiCodCmd cmd)
    {
        if (cmd.Cmd_Argc() != 2)
            return;
        ReadOnlySpan<byte> arg = cmd.Cmd_Argv(1);
        byte[] name = Com_DefaultExtension(arg.Length > 0x7f ? arg[..0x7f] : arg, 0x80, ".bdg"u8);
        byte[]? text = E.PlayersFiles.Read(System.Text.Encoding.Latin1.GetString(name));
        if (text == null)
            return;
        cmd.Cmd_ExecBindings(0, 0, text);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 007ef800 (con_showchannel 007ef870 / con_hidechannel 007ef880): with at least two arguments, every argument
    // is matched (Com_Filter 005af580) against the registered console channel names (012a4589, 0x21 bytes each) and
    // the matching channels' bits set / cleared in the local client's filter (012a6668); then the filter-changed flag
    // (02a1ac14) |= 1. The port has no console, so no channel is registered and only the flag changes.
    // ---------------------------------------------------------------------------------------------------------------
    static void Con_ShowHideChannel_f(LuiCodCmd cmd, bool show)
    {
        _ = show;
        if (cmd.Cmd_Argc() < 2)
            return;
        E.conChannelFilterFlags |= 1;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00663e90: Dvar_Set_f ("set"): fewer than three arguments, or a name Dvar_IsValidName (0069f890) rejects:
    // nothing. Otherwise Cmd_ArgsBuffer(2, 0x1000) and Dvar_SetCommand(argv[1], text) (00462310).
    // ---------------------------------------------------------------------------------------------------------------
    static void Dvar_Set_f(LuiCodCmd cmd)
    {
        if (cmd.Cmd_Argc() < 3)
            return;
        if (!Dvars.Dvar_IsValidName(cmd.Cmd_Argv(1)))
            return;
        byte[] text = cmd.Cmd_ArgsBuffer(2, 0x1000);
        Dvars.Current.Dvar_SetCommand(cmd.Cmd_Argv(1), text);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 005d4fa0: Dvar_Reset_f ("reset"): exactly two arguments, else nothing. Dvar_FindVar(argv[1]) (0042d410);
    // found: Dvar_Reset(dvar, DVAR_SOURCE_EXTERNAL) (006ea280: Dvar_SetVariant(dvar, dvar->reset, source) 008c9130).
    // ---------------------------------------------------------------------------------------------------------------
    static void Dvar_Reset_f(LuiCodCmd cmd)
    {
        if (cmd.Cmd_Argc() != 2)
            return;
        var dvars = Dvars.Current;
        var dvar = dvars.Dvar_FindVar(cmd.Cmd_Argv(1));
        if (dvar != null)
            dvars.Dvar_SetVariant(dvar, dvar.Reset, DvarSetSource.External);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00548b80: Com_LocalClient_SetBeingUsed (descriptive): lcn -1 does nothing. The controller is the record's
    // when it belongs to lcn, else -1. Setting a client that is not in use (flags & 1 clear) sets the bit and raises
    // "controller_used_start"; clearing one in use clears it and raises "controller_used_stop"; either event goes to
    // the controller's root (0057bcc0) with {controller = controller}. No change: nothing.
    // ---------------------------------------------------------------------------------------------------------------
    static void Com_LocalClient_SetBeingUsed(int localClientNum, bool used)
    {
        if (localClientNum == -1)
            return;
        var state = E.clientGameStates[localClientNum];
        int controller = state.localClientNum != localClientNum ? -1 : state.controllerIndex;
        ReadOnlySpan<byte> eventName;
        if (used)
        {
            if ((state.flags & 1) != 0)
                return;
            state.flags |= 1;
            eventName = "controller_used_start"u8;
        }
        else
        {
            if ((state.flags & 1) == 0)
                return;
            state.flags &= ~1;
            eventName = "controller_used_stop"u8;
        }
        if (LUI_BeginEvent(CStr(LuiCod.LUI_CoD_GetRootNameForController(controller)), eventName, LUI_luaVM) != 0)
        {
            LUI_SetTableInt("controller"u8, controller, LUI_luaVM);
            LUI_EndEvent(LUI_luaVM);
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00554840: CL_SetLocalClientActive (descriptive): no change of clientUIActives[lcn].flags bit 0: nothing.
    // Deactivating: a client at or past CA_CONNECTING (connectionState >= 4) is disconnected first (CL_Disconnect
    // 004a2ee0, a trap: no connection exists in the port), then the bit is cleared; activating sets it. Then
    // Dvar_SetInt(splitscreen_playerCount, 1) (004100c0 -> 00413900, source 0; PC counts its one client).
    // ---------------------------------------------------------------------------------------------------------------
    static void CL_SetLocalClientActive(int localClientNum, bool active)
    {
        _ = localClientNum;   // PC: clientUIActives[0]
        var e = E;
        if (((e.clientUIActiveFlags & 1) != 0) == active)
            return;
        if (!active)
        {
            var host = RenderHost ?? throw new InvalidOperationException("Lui.RenderHost is not set");
            if (host.ClientConnectionState >= 4)
                throw new HksTrapException(0x004a2ee0, "CL_Disconnect (deactivating a connected local client) is not transcribed yet");
            e.clientUIActiveFlags &= ~1;
        }
        else
        {
            e.clientUIActiveFlags |= 1;
        }
        var dvars = Dvars.Current;
        var playerCount = dvars.Dvar_FindVar("splitscreen_playerCount")
            ?? throw new HksTrapException(0x011c364c, "CL_SetLocalClientActive: dvar splitscreen_playerCount is not registered in the port");
        dvars.Dvar_SetIntFromSource(playerCount, 1, DvarSetSource.Internal);
    }

    // t6mp 004348b0: Com_LocalClients_SetPrimary (descriptive): set -> primaryLocalClient = lcn; clear -> -1 when lcn
    // is the primary.
    static void Com_LocalClients_SetPrimary(int localClientNum, bool primary)
    {
        if (primary)
            E.primaryLocalClient = localClientNum;
        else if (E.primaryLocalClient == localClientNum)
            E.primaryLocalClient = -1;
    }

    // t6mp 004b0ad0 ("disableallclients", "setclientnotbeingused"): CL_SetLocalClientActive(0, false),
    // Com_LocalClient_SetBeingUsed(0, false).
    static void CL_Command_DisableAllClients()
    {
        CL_SetLocalClientActive(0, false);
        Com_LocalClient_SetBeingUsed(0, false);
    }

    // t6mp 0040a840 ("setclientbeingused"): Com_LocalClient_SetBeingUsed(0, true).
    static void CL_Command_SetClientBeingUsed() => Com_LocalClient_SetBeingUsed(0, true);

    // t6mp 005d08c0 ("setclientbeingusedandactive"): SetBeingUsed(0, true), CL_SetLocalClientActive(0, true).
    static void CL_Command_SetClientBeingUsedAndActive()
    {
        Com_LocalClient_SetBeingUsed(0, true);
        CL_SetLocalClientActive(0, true);
    }

    // t6mp 005a4610 ("setclientbeingusedandprimary"): SetBeingUsed(0, true), Com_LocalClients_SetPrimary(0, true).
    static void CL_Command_SetClientBeingUsedAndPrimary()
    {
        Com_LocalClient_SetBeingUsed(0, true);
        Com_LocalClients_SetPrimary(0, true);
    }

    // t6mp 00552a40 ("setclientbeingusedandprimaryandactive"): the three, in that order.
    static void CL_Command_SetClientBeingUsedAndPrimaryAndActive()
    {
        Com_LocalClient_SetBeingUsed(0, true);
        Com_LocalClients_SetPrimary(0, true);
        CL_SetLocalClientActive(0, true);
    }

    // t6mp 00636d70 ("setclientprimary"): Com_LocalClients_SetPrimary(0, true).
    static void CL_Command_SetClientPrimary() => Com_LocalClients_SetPrimary(0, true);

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00584400: Com_CheckForInvites_f. xuid = _strtoui64(Dvar_GetString(FriendXuidToJoinOnBoot), 0, 10)
    // (0302ec44; 005575d0). Non-zero: the Steam friend join (00539660 / 004aefa0 / 0047f0a0: not transcribed, a
    // trap). Zero: xuid = _strtoui64(GamerProfile_GetString(inviteXuidDecimal (0x30), controller 0)) (0052f600);
    // non-zero sets the invite-pending byte (02b6dcb1). With the byte set, "invite_accepted" {controller = 0} goes to
    // controller 0's root.
    // ---------------------------------------------------------------------------------------------------------------
    const int PROFILE_INVITE_XUID_DECIMAL = 0x30;

    static void Com_CheckForInvites_f()
    {
        var e = E;
        var dvars = Dvars.Current;
        var friendXuid = dvars.Dvar_FindVar("FriendXuidToJoinOnBoot")
            ?? throw new HksTrapException(0x0302ec44, "Com_CheckForInvites_f: dvar FriendXuidToJoinOnBoot is not registered in the port");
        if (_strtoui64(Dvars.Dvar_GetString(friendXuid)) != 0)
            throw new HksTrapException(0x00584437, "Com_CheckForInvites_f: joining FriendXuidToJoinOnBoot (Steam) is not transcribed yet");
        if (_strtoui64(e.GamerProfile.GamerProfile_GetString(PROFILE_INVITE_XUID_DECIMAL, 0).Bytes) != 0)
            e.invitePending = true;
        else if (!e.invitePending)
            return;
        if (LUI_BeginEvent(CStr(LuiCod.LUI_CoD_GetRootNameForController(0)), "invite_accepted"u8, LUI_luaVM) != 0)
        {
            LUI_SetTableInt("controller"u8, 0, LUI_luaVM);
            LUI_EndEvent(LUI_luaVM);
        }
    }

    // t6mp 005575d0 -> 00a79f3c: _strtoui64(s, NULL, 10) (LIBCMT: white space, sign, decimal digits, saturating).
    static ulong _strtoui64(ReadOnlySpan<byte> s)
    {
        int i = 0;
        while (i < s.Length && HksCrt.isspace(s[i]))
            ++i;
        bool negative = false;
        if (i < s.Length && (s[i] == '+' || s[i] == '-'))
        {
            negative = s[i] == '-';
            ++i;
        }
        ulong value = 0;
        bool overflow = false;
        for (; i < s.Length && s[i] >= '0' && s[i] <= '9'; ++i)
        {
            ulong digit = (ulong)(s[i] - '0');
            if (value > (ulong.MaxValue - digit) / 10)
                overflow = true;
            else
                value = value * 10 + digit;
        }
        if (overflow)
            return ulong.MaxValue;
        return negative ? unchecked(0 - value) : value;
    }
}

internal sealed partial class LuiCodEngine
{
    /// <summary>com_fullyInitialized (t6mp 025e4608): set at the end of Com_Init (0088df85).</summary>
    public bool comFullyInitialized;

    /// <summary>The invite-pending byte (t6mp 02b6dcb1) Com_CheckForInvites_f sets.</summary>
    public bool invitePending;
}

internal sealed partial class LuiCodEngine
{
    /// <summary>The adapter's video memory in MB (t6mp 00780170), when the host can supply it. Null: an engine gap the
    /// automatic texture quality reports (R_PickPicmip).</summary>
    public Func<int>? AdapterVideoMemoryMB;

    internal bool picmipVideoMemoryReported, picmipReloadReported;

    /// <summary>dx.vidRestart (t6mp 035cf8c4): "vid_restart" asked for a device restart (CL_Vid_Restart_f).</summary>
    public bool dxVidRestart;

    internal bool vidRestartReported;
}
