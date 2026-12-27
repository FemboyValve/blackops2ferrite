using System.Text;
using T6.Content.Hks;

namespace T6.Content.LuiCod;

// ============================================================================
// The client's server command path: CG_ExecuteNewServerCommands (reference 00497ad0), CL_CGameNeedsServerCommand (t6mp
// 00511420; reference 004cf410) and CG_DeployServerCommand (t6mp 007d0950; reference 00496e50). The command text is
// tokenized with the client's tokenizer (Cmd_TokenizeStringKernel 008888f0); the first character selects the command
// through the jump table at t6mp 007d121c / 007d12c4 (the letters the server queues with SV_SendServerCommand).
// ============================================================================
internal sealed partial class LuiCodCgameHudState
{
    readonly LuiCodCmd.CmdArgs args_ = new();
    internal int ServerCommandTokenizationDepth => args_.nesting;
    byte[] bigConfigString_ = [0];

    // These adapters use the gameplay client's existing weapon-select owner. Commands
    // execute against the arriving snapshot, before cg.nextSnap transitions to it.
    internal Func<uint, uint>? ServerWeaponSelect;
    internal Func<uint, uint>? ServerOffHandSelect;

    // cg_scr_data.clientsysstatechange and gScrVarPub[CLIENT].timeArrayId.
    // The client VM bootstrap binds all three together; an inactive VM takes the
    // native early return, while an active but unbound VM remains a loud failure.
    internal uint ClientSystemStateChangeScript;
    internal uint ClientScriptTimeArrayId;
    internal Action<LuiCodClientSystemStateChange>? ExecuteClientSystemStateChange;

    // cg_scr_mp_data.activateexploder / deactivateexploder (CG_ParseExploderCommand, reference 004969b0).
    // The client VM bootstrap binds all three together; an inactive VM or missing callback handles take
    // the native early return, while active handles without an executor remain a loud failure.
    internal uint ActivateExploderScript;
    internal uint DeactivateExploderScript;
    internal Action<LuiCodExploderCommand>? ExecuteExploderCommand;

    /// <summary>The cgame vision set owner's configstring handlers (CG_ConfigStringModified cases 0x424, 0x425, 0xaf2):
    /// the configstring index and its new text.</summary>
    internal Action<int, byte[]>? VisionSetConfigString;

    /// <summary>The server's vision set command 'o' (t6mp 007d1199): CG_VisionSetStartLerp_To(VISIONSETMODE_SERVER,
    /// VISIONSETLERP_TO_LINEAR, argv[1], atoi(argv[2])).</summary>
    internal Action<string, int>? VisionSetServerCommand;

    // The 0x200 argv slots left in the tokenizer (0x200 - totalUsedArgvPool).
    int ArgvLeft => 0x200 - args_.totalUsedArgvPool;

    void Tokenize(byte[] text, int maxTokens, bool evalExpressions) =>
        args_.Cmd_TokenizeStringKernel(-1, 0, 0, text, 0, maxTokens, evalExpressions);

    // ===== reference 00497ad0: CG_ExecuteNewServerCommands(localClientNum, latestSequence) =====
    // Every command after cgs.serverCommandSequence up to latestSequence: CL_CGameNeedsServerCommand, then, when it
    // wants the command deployed, CG_DeployServerCommand; the command's tokenization level is dropped after.
    void CG_ExecuteNewServerCommands(int localClientNum, int latestSequence)
    {
        LuiCodCgs cgs = engine_.cgsArray ?? throw new HksTrapException(0x0113f168, "CG_ExecuteNewServerCommands: cgsArray is NULL");
        int received = gamestateCommandSequence_ + serverCommands_.Count;
        if (latestSequence > received)
            throw new HksTrapException(0x00511420, $"CL_CGameNeedsServerCommand: the snapshot's serverCommandSequence {latestSequence} is past the received commands ({received}): EXE_ERR_NOT_RECEIVED");
        while (cgs.serverCommandSequence < latestSequence)
        {
            ++cgs.serverCommandSequence;
            int initialNesting = args_.nesting;
            try
            {
                if (CL_CGameNeedsServerCommand(localClientNum, cgs.serverCommandSequence))
                    CG_DeployServerCommand(localClientNum);
            }
            finally
            {
                // Native deployment errors terminate processing. Managed HUD guards can recover
                // and draw another frame, so every opened command scope must unwind on a trap too.
                while (args_.nesting > initialNesting)
                    args_.Cmd_EndTokenizedString();
            }
        }
    }

    // ===== t6mp 00511420: CL_CGameNeedsServerCommand(localClientNum, sequence) (reference 004cf410) =====
    // Sequences are 1-based and count from the gamestate's serverCommandSequence: command n is serverCommands_[n - base - 1]. The command is tokenized (no expressions); by its
    // first character: '%' starts bigConfigString ("2 <index> <part>"), '&' appends a part, ''' appends the last part
    // and runs the assembled command as if it had arrived whole; '2' re-tokenizes to three tokens (the third the rest
    // of the line) and runs CL_ConfigstringModified, then asks for the deploy; '5' is the server's disconnect; 'e'
    // re-tokenizes to three tokens; 'J' / 'U' (map restart) clear the console notify state first; every other command
    // is deployed with the whole-line tokenization. Returns whether CG_DeployServerCommand runs (the tokenization level
    // is then still open).
    bool CL_CGameNeedsServerCommand(int localClientNum, int sequence)
    {
        byte[] text = serverCommands_[sequence - gamestateCommandSequence_ - 1];
        Tokenize(text, ArgvLeft, false);
        while (true)
        {
            ReadOnlySpan<byte> argv0 = args_.Cmd_Argv(0);
            byte c = argv0.Length == 0 ? (byte)0 : argv0[0];
            switch (c)
            {
                case (byte)'%':
                {
                    args_.Cmd_EndTokenizedString();
                    Tokenize(text, 3, true);
                    bigConfigString_ = [(byte)'2', (byte)' ', .. Truncated(args_.Cmd_Argv(1)), (byte)' ', .. Truncated(args_.Cmd_Argv(2)), 0];
                    args_.Cmd_EndTokenizedString();
                    return false;
                }
                case (byte)'&':
                {
                    args_.Cmd_EndTokenizedString();
                    Tokenize(text, 3, true);
                    AppendBigConfigString(args_.Cmd_Argv(2));
                    args_.Cmd_EndTokenizedString();
                    return false;
                }
                case (byte)'\'':
                {
                    args_.Cmd_EndTokenizedString();
                    Tokenize(text, 3, true);
                    AppendBigConfigString(args_.Cmd_Argv(2));
                    args_.Cmd_EndTokenizedString();
                    text = bigConfigString_;
                    Tokenize(text, ArgvLeft, false);
                    ReadOnlySpan<byte> assembled = args_.Cmd_Argv(0);
                    if (assembled.Length == 0 || assembled[0] < 0x25 || assembled[0] > 0x65)
                        return true;
                    continue;
                }
                case (byte)'2':
                {
                    args_.Cmd_EndTokenizedString();
                    Tokenize(text, 3, true);
                    int index = LuiCodSeam.atoi(LuiCStr.Copy(args_.Cmd_Argv(1)));
                    engine_.gameState.Modified(index, args_.Cmd_Argv(2));
                    return true;
                }
                case (byte)'5':
                    throw new HksTrapException(0x00511420, "CL_CGameNeedsServerCommand: the server's disconnect command '5' (EXE_SERVER_DISCONNECTED / CL_DisconnectError) is not ported");
                case (byte)'e':
                {
                    // The stats change of the server (SV_AddModifiedStats 0069e030, "e <more> y<yenc>") [recomp CL_CGameNeedsServerCommand 'e']:
                    // the cgame never sees it; the change goes straight into the user's stats buffer.
                    args_.Cmd_EndTokenizedString();
                    Tokenize(text, 3, true);
                    int more = LuiCodSeam.atoi(LuiCStr.Copy(args_.Cmd_Argv(1)));
                    byte[] encoded = args_.Cmd_Argv(2).ToArray();
                    args_.Cmd_EndTokenizedString();
                    ApplyServerStatsChange(more, encoded);
                    return false;
                }
                case (byte)'J':
                case (byte)'U':
                    CL_ClearNotify(localClientNum);
                    return true;
                default:
                    return true;
            }
        }
    }

    static byte[] Truncated(ReadOnlySpan<byte> s) => s.ToArray();

    // ===== recomp 007dc3d0 LiveStats_SetStatChanged -> 007dc290 LiveStats_SetStatChangedInternal =====
    // The command's argument is 'y' + Com_DecodeYEnc text (the caching arm skips the 'y'); the decoded bytes are runs {short byteOffset (big
    // endian), byte length, bytes} that DDL_SetRawBytes writes into the stats buffer. Applied only where the stats may be set (LiveStats_
    // ShouldSetStats: an online public game); the last chunk of a change (more == 0) saves the stats file (NOT RETAIL: retail's
    // LiveStats_CheckVsOriginalValues compares with the Demonware copy; the port's copy is the local file, written throttled and at the 'n' upload notice).
    void ApplyServerStatsChange(int more, byte[] encoded)
    {
        if ((engine_.sessionModeState & 4) == 0 || (engine_.sessionModeState & 8) != 0)
            return;
        byte[]? buffer = engine_.liveStatsBuffer_notRetail;
        if (buffer == null || encoded.Length == 0)
            return;
        byte[] data = ComYEnc.Decode(Encoding.Latin1.GetString(encoded, 1, encoded.Length - 1));
        int at = 0;
        while (at + 3 <= data.Length)
        {
            int offset = data[at] << 8 | data[at + 1];
            int length = data[at + 2];
            at += 3;
            if (length == 0 || at + length > data.Length)
                return;
            if (offset + length <= buffer.Length)
                data.AsSpan(at, length).CopyTo(buffer.AsSpan(offset));
            at += length;
        }
        if (more == 0)
            LuiCodParty.Live_SaveLocalStats_NotRetail(false);
    }

    // The 'bcs exceeded BIG_INFO_STRING' check: the text so far plus the part must fit in 0x5000 bytes (reference:
    // `0x4fff < strlen(bcs) + strlen(part)`).
    void AppendBigConfigString(ReadOnlySpan<byte> part)
    {
        int length = bigConfigString_.Length - 1;
        if (length + part.Length > 0x4fff)
            Lui.Lui.Com_Error(1, "bcs exceeded BIG_INFO_STRING");
        bigConfigString_ = [.. bigConfigString_.AsSpan(0, length), .. part.ToArray(), 0];
    }

    // Con_ClearNotify(lcn) (t6mp 00639d00: the four game-message windows' line state zeroed) and the client's 0x2200
    // bytes at clients + 0x42ca8 (the chat / notify text buffers). The game-message windows are G4's message state
    // (GHudMessages.cs).
    void CL_ClearNotify(int localClientNum)
    {
        ClearGameMessageWindows(localClientNum);
    }

    // ===== t6mp 007d0950: CG_DeployServerCommand(localClientNum) (reference 00496e50) =====
    // The first character of argv[0] through the jump table 007d12c4 / 007d121c. A character the table sends to the
    // default case prints "Unknown client game command: %s" (channel 0x19) and the arguments. A character with a case
    // the port has not transcribed is a loud trap naming the case's address.
    void CG_DeployServerCommand(int localClientNum)
    {
        LuiCodCgame cg = engine_.cgArray ?? throw new HksTrapException(0x0113f18c, "CG_DeployServerCommand: cgArray is NULL");
        ReadOnlySpan<byte> argv0 = args_.Cmd_Argv(0);
        byte c = argv0.Length == 0 ? (byte)0 : argv0[0];
        if (c == 0)
            return;
        switch ((char)c)
        {
            case 'J':                       // 007d0d68: CG_MapRestart(lcn, 0)
            case 'U':                       // 007d0c9d: CG_MapRestart(lcn, 1)
            {
                // The engine/game lifecycle consumer owns the restart systems;
                // the snapshot owner retains its authentic pending authority.
                var owned = new LuiCodPlayerState();
                owned.CopyFrom(cg.nextSnap?.ps ?? latest_!.ps);
                if (owned.image is { } image) owned.image = image.ToArray();
                TransitionConsumer?.Invoke(new(LuiCodSnapshotTransition.ActionKind.MapRestart,
                    owned.clientNum, c == 'U' ? 1 : 0, 0, owned));
                cg.mapRestart = true;
                cg.ModifierVolumesLifecycle.Capture(cg, LuiCodModifierVolumesLifecycle.Kind.MapRestart);
                return;
            }
            case 'h':                       // 007d09a1: held weapon -> CG_SelectWeaponIndex
                CG_ServerSelectWeapon(localClientNum, cg);
                return;
            case '\\':                      // 007d0d7d: none/offhand -> CG_SetEquippedOffHand
                CG_ServerEquipOffHand(localClientNum, cg);
                return;
            case '0':                       // 007d10cf: client-script system state change
                CG_ParseClientSystemStateChange(localClientNum);
                return;
            case '2':                       // 007d0a4e: CG_ConfigStringModified(lcn)
                CG_ConfigStringModified(localClientNum);
                return;
            case 'i':                       // 007d0dc0: cg->teamScores[atoi(argv[1])] = atoi(argv[2])
            {
                int score = LuiCodSeam.atoi(LuiCStr.Copy(args_.Cmd_Argv(2)));
                int team = LuiCodSeam.atoi(LuiCStr.Copy(args_.Cmd_Argv(1)));
                if ((uint)team >= cg.serverTeamScores.Length)
                    throw new HksTrapException(0x007d0dc0, $"CG_DeployServerCommand 'i': team {team} (retail writes cg.teamScores[{team}] unchecked)");
                cg.serverTeamScores[team] = score;
                return;
            }
            case 'c':                       // 007d111f: six atof conversions, retail discards every result.
                for (int i = 1; i <= 6; ++i)
                    _ = double.TryParse(Encoding.Latin1.GetString(args_.Cmd_Argv(i)),
                        System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _);
                return;
            case 'B':                       // 007d0cb2: LocalSound, then reliable-command dump on bad argc.
                CG_LocalSound(localClientNum, stop: false);
                return;
            case 'C':                       // 007d0cda: LocalSoundStop.
                CG_LocalSound(localClientNum, stop: true);
                return;
            case 'D':                       // 007d1186: CG_ParseLUINotify
                LuiCod.CG_ParseLUINotify(localClientNum, args_, engine_);
                return;
            case '^':                       // 007d0d24: CG_SetClientDvarFromServer
                CG_SetClientDvarFromServer(cg);
                return;
            case 'N':                       // 007d0ce9: CG_OpenScriptMenu
                CG_OpenScriptMenu(localClientNum);
                return;
            case 'M':                       // 007d0cfc: CG_CloseScriptMenu(lcn, 1)
                CG_CloseScriptMenu(localClientNum);
                return;
            case '@':                       // 007d0d11: closeingamemenu
                CG_CloseInGameMenu(localClientNum);
                return;
            case ')':                       // 007d09dd: the announcement message
                CG_AnnouncementMessage(localClientNum);
                return;
            case '<':                       // 007d0b33: the bold game message
                CG_BoldGameMessage(localClientNum);
                return;
            case ';':                       // 007d0afa: the game message
                CG_GameMessage(localClientNum, false);
                return;
            case 'O':                       // 007d0a61: the game message (team order sound first)
                CG_GameMessage(localClientNum, true);
                return;
            case '+':                       // 007d0b6e: chat
                CG_ChatMessage(localClientNum, false);
                return;
            case 'j':                       // 007d0bb2: team chat
                CG_ChatMessage(localClientNum, true);
                return;
            case '?':                       // 007d0df6: CG_MenuShowNotify
                CG_MenuShowNotify(localClientNum);
                return;
            case 'o':                       // 007d1199: the server's vision set
                (VisionSetServerCommand ?? throw new HksTrapException(0x007d1199,
                    "CG_DeployServerCommand 'o': the cgame vision set owner is not bound"))(
                    Encoding.Latin1.GetString(args_.Cmd_Argv(1)), LuiCodSeam.atoi(LuiCStr.Copy(args_.Cmd_Argv(2))));
                return;
            case '(':                       // 007d1034: CG_BlurServerCommand (reference 00496c40)
            {
                int time = LuiCodSeam.atoi(LuiCStr.Copy(args_.Cmd_Argv(1)));
                float blur = (float)CRuntime.Atof(args_.Cmd_Argv(2));
                int timeType = LuiCodSeam.atoi(LuiCStr.Copy(args_.Cmd_Argv(3)));
                int priority = LuiCodSeam.atoi(LuiCStr.Copy(args_.Cmd_Argv(4)));
                if (time == 0 && blur <= 0.0f && timeType == 0 && priority == 0)
                    cg.screenBlur = default;
                else
                    cg.CG_Blur(time, blur, timeType, priority);
                return;
            }
            case 'd':                       // 007d1047: CG_StartFadingBlurServerCommand (reference 00496d90)
            {
                int time = LuiCodSeam.atoi(LuiCStr.Copy(args_.Cmd_Argv(1)));
                float blur = (float)CRuntime.Atof(args_.Cmd_Argv(2));
                if (cg.screenBlur.priority < 2)
                    cg.screenBlur = cg.screenBlur with { start = blur, timeStart = cg.time, timeEnd = cg.time + 0x32 + time,
                        end = 0.0f, timeType = 0, priority = 1 };
                return;
            }
            case 'W':                       // 007d105a (t6zm 007d08ea): 007d0240 (t6zm 007cfad0), the setburn command
            {
                // atoi(argv[1]) milliseconds: 0 is CG_ClearBurn(lcn), anything else CG_SetBurn(lcn, ms) (t6zm 00529e90 /
                // 0048bba0). The server's setburn (0084ecd0) sends "W <ms>".
                int milliseconds = LuiCodSeam.atoi(LuiCStr.Copy(args_.Cmd_Argv(1)));
                if (milliseconds == 0)
                    cg.CG_ClearBurn(engine_.primaryLocalClient);
                else
                    cg.CG_SetBurn(localClientNum, milliseconds);
                return;
            }
            case 'Y':                       // 007d108a: CG_ElectrifiedServerCommand (reference 00496e50 case 'Y')
            {
                // atoi(argv[1]) milliseconds: 0 is CG_ClearElectrified(lcn), anything else CG_SetElectrified(lcn, ms)
                // (reference 0042a250 / 004ac2b0). The server's setelectrified (005daf40 / canonical 0084ede0) sends "Y <ms>".
                int milliseconds = LuiCodSeam.atoi(LuiCStr.Copy(args_.Cmd_Argv(1)));
                if (milliseconds == 0)
                    cg.CG_ClearElectrified(engine_.primaryLocalClient);
                else
                    cg.CG_SetElectrified(localClientNum, milliseconds);
                return;
            }
            case 'r':                       // 007d1069 (t6zm 007d08f9): 005e94a0 (t6zm 0068b8a0)(lcn, atoi(argv[1]))
                // The server's world fog bank (setworldfogactivebank 0084ed70): refdef.worldFogMode (cg +0x64632, a
                // 16-bit store) = the bank.
                cg.refdefWorldFogMode = unchecked((ushort)LuiCodSeam.atoi(LuiCStr.Copy(args_.Cmd_Argv(1))));
                return;
            case 'X':                       // 007d10fe: CG_ScrCamera(atoi(argv[1])) (t6zm 007cfbe0, t6mp 007d0350 bytes 1.0)
                CG_ScrCamera(cg, LuiCodSeam.atoi(LuiCStr.Copy(args_.Cmd_Argv(1))));
                return;
            case 'n':                       // 007d0ec0 (t6zm 007d01e0 case 0x6e): the uploadstats notice
                CG_UploadStatsServerCommand(localClientNum);
                return;
            case ':':                       // 007d11cc: CG_ParseExploderCommand(lcn, atoi(argv[1])) (reference 004969b0)
                CG_ParseExploderCommand(localClientNum, LuiCodSeam.atoi(LuiCStr.Copy(args_.Cmd_Argv(1))));
                return;
            case 's':                       // 007d11ed: CG_UpdateFov(CG_GetDefaultFovForView())
                bool thirdPerson = cg.renderingThirdPerson_desc != 0 || cg.predictedPlayerState.thirdPerson_desc != 0;
                var defaultFov = Dvars.Current.Dvar_FindVar(thirdPerson ? "cg_fov_default_thirdperson"u8 : "cg_fov_default"u8);
                var currentFov = Dvars.Current.Dvar_FindVar("cg_fov"u8);
                float fov = Dvars.Dvar_GetFloat(defaultFov);
                if (Dvars.Dvar_GetFloat(currentFov) != fov)
                    Dvars.Current.Dvar_SetFloatFromSource(currentFov, fov, DvarSetSource.Internal);
                return;
            default:
                if (DeployCaseAddress(c) is { } caseAddress)
                    throw new HksTrapException(caseAddress, $"CG_DeployServerCommand: the server command '{(char)c}' (case at {caseAddress:x8}) is not ported");
                LuiCodSeam.Print($"Unknown client game command: {Encoding.Latin1.GetString(argv0)}\n");
                return;
        }
    }

    void CG_ServerSelectWeapon(int localClientNum, LuiCodCgame cg)
    {
        uint weapon = unchecked((uint)LuiCodSeam.atoi(LuiCStr.Copy(args_.Cmd_Argv(1))));
        var ps = latest_?.ps ?? cg.nextSnap?.ps;
        if (weapon == 0 || (weapon & 0xff) == 0 || ps == null || !ps.heldWeapons.Contains(weapon)) return;
        cg.weaponSelectTime = cg.time;
        var select = ServerWeaponSelect ?? throw new HksTrapException(0x0053a7d0,
            "CG_SelectWeaponIndex: the gameplay weapon-select adapter is not bound");
        uint previous = cg.weaponSelect_desc;
        cg.weaponSelect_desc = select(weapon);
        if (cg.weaponSelect_desc == weapon && previous != weapon)
            engine_.MenuShowNotify(localClientNum, 1);
    }

    void CG_ServerEquipOffHand(int localClientNum, LuiCodCgame cg)
    {
        uint weapon = unchecked((uint)LuiCodSeam.atoi(LuiCStr.Copy(args_.Cmd_Argv(1))));
        var select = ServerOffHandSelect ?? throw new HksTrapException(0x00684370,
            "CG_SetEquippedOffHand: the gameplay offhand adapter is not bound");
        uint equipped = select(weapon); // adapter checks none or offhandClass != NONE
        cg.equippedOffHand = equipped;
        if (equipped == weapon) engine_.MenuShowNotify(localClientNum, 1);
    }

    // 00494d80 (reference00495060). Scr_AddString(state), Scr_AddString(name),
    // Scr_AddInt(localClientNum), Scr_ExecThread(CLIENT, handler, 3), release thread.
    // Request argument order below is the script-visible order (stack pushes reverse it).
    void CG_ParseClientSystemStateChange(int localClientNum)
    {
        if (ClientSystemStateChangeScript == 0 || ClientScriptTimeArrayId == 0) return;
        int index = LuiCodSeam.atoi(LuiCStr.Copy(args_.Cmd_Argv(1)));
        ReadOnlySpan<byte> value = LuiCodParty.Info_ValueForKey(args_.Cmd_Argv(2), "s"u8);
        int zero = value.IndexOf((byte)0);
        if (zero >= 0) value = value[..zero];
        byte[] state = value[..Math.Min(value.Length, 1023)].ToArray();
        for (int i = 0; i < state.Length; ++i)
            if (state[i] == (byte)'!') state[i] = (byte)' ';
        byte[] name = LuiCodParty.Info_ValueForKey(engine_.gameState.Get(index + 1000), "n"u8).ToArray();
        var execute = ExecuteClientSystemStateChange ?? throw new HksTrapException(0x00494d80,
            "CG_ParseClientSystemStateChange: active client script VM has no thread executor");
        execute(new(ClientSystemStateChangeScript, localClientNum, name, state));
    }

    // ===== reference 004969b0: CG_ParseExploderCommand(localClientNum, exploder) =====
    // Only on LOCAL_CLIENT_0 when both cg_scr_mp_data.activateexploder and deactivateexploder are non-zero:
    // Scr_AddInt(CLIENT, abs(exploder)), then Scr_ExecThread(CLIENT, exploder > 0 ? activate : deactivate, 1)
    // and RemoveRefToObject.
    void CG_ParseExploderCommand(int localClientNum, int exploder)
    {
        uint activate = ActivateExploderScript;
        uint deactivate = DeactivateExploderScript;
        if (localClientNum != 0 || activate == 0 || deactivate == 0)
            return;
        int id = unchecked((exploder ^ (exploder >> 31)) - (exploder >> 31));
        uint handle = exploder > 0 ? activate : deactivate;
        var execute = ExecuteExploderCommand ?? throw new HksTrapException(0x004969b0,
            "CG_ParseExploderCommand: active client script VM has no thread executor");
        execute(new(handle, id));
    }

    // ===== t6zm 007cfbe0 / t6mp 007d0350: CG_ScrCamera(cmd) over cg.cameraData.scriptCam =====
    // flags |= cmd, then by cmd: 0 clears bit 0; 2 clears bit 2 and reads origin / angles (argv 2..7, atof); 4 clears
    // bit 1 and reads originCent (argv 2, atoi); 8 clears bits 4 and 5 and reads lookat (argv 2..4); 0x10 clears bits 3
    // and 5 and reads lookAtCent; 0x20 clears bits 3 and 4. Any other cmd only ORs its bits in.
    void CG_ScrCamera(LuiCodCgame cg, int cmd)
    {
        ref var cam = ref cg.scriptCamera;
        cam.flags |= cmd;
        float F(int index) => (float)CRuntime.Atof(args_.Cmd_Argv(index));
        int I(int index) => LuiCodSeam.atoi(LuiCStr.Copy(args_.Cmd_Argv(index)));
        switch (cmd)
        {
            case 0: cam.flags &= ~1; break;
            case 2:
                cam.flags &= ~4;
                cam.originX = F(2); cam.originY = F(3); cam.originZ = F(4);
                cam.anglesX = F(5); cam.anglesY = F(6); cam.anglesZ = F(7);
                break;
            case 4: cam.flags &= ~2; cam.originCent = I(2); break;
            case 8: cam.flags &= ~0x30; cam.lookatX = F(2); cam.lookatY = F(3); cam.lookatZ = F(4); break;
            case 0x10: cam.flags &= ~0x28; cam.lookAtCent = I(2); break;
            case 0x20: cam.flags &= ~0x18; break;
        }
    }

    // ===== t6mp 007d0ec0 / t6zm case 0x6e of 007d01e0: 'n' =====
    // LiveStats_CompareStatsVsStableBuffer(controller, onlyCheckValidStats 1) (t6mp 00564180 / t6zm 005c7410): false at
    // once while tu7_skipStableStats is set in a system-link or offline session (Com_SessionMode_IsMode 1 or 0);
    // otherwise it compares the Demonware stats buffers (trap). Then the stats upload (t6mp 005862f0 / t6zm 006f08a0):
    // only for a user with signInState 2 (t6zm 006df360) signed in to the Demonware lobby, the Demonware write (trap).
    void CG_UploadStatsServerCommand(int localClientNum)
    {
        int controller = LuiCodSeam.Com_LocalClient_GetControllerIndex(localClientNum);
        if ((engine_.sessionModeState & 4) != 0)
        {
            // An online game: retail compares the stats with the stable Demonware buffers and uploads them (Demonware write). NOT RETAIL: the user's
            // stats are the local stats file, so the upload is the file write (forced).
            LuiCodParty.Live_SaveLocalStats_NotRetail(true);
            return;
        }
        bool skipStable = Dvars.Dvar_GetBool(Dvars.Current.Dvar_FindVar("tu7_skipStableStats"u8)
            ?? throw new HksTrapException(0x005c7410, "LiveStats_CompareStatsVsStableBuffer: tu7_skipStableStats is not registered"));
        if (!skipStable || (engine_.sessionModeState & 3) == 0)
            throw new HksTrapException(0x005c7410, "LiveStats_CompareStatsVsStableBuffer: comparing the Demonware stats buffers is not ported");
        controller = LuiCodSeam.Com_LocalClient_GetControllerIndex(localClientNum);
        if (controller != 0)
            throw new HksTrapException(0x006df360, $"s_winUserData[{controller}]: PC has one Live user record");
        // 006f08a0 (t6mp 005862f0): the stats upload of a Demonware-signed-in user. NOT RETAIL: the local profile is the user's stats,
        // there is no remote copy to upload.
    }

    // The jump table of 007d0950 (007d121c, indexed through the byte table 007d12c4): the case address of each
    // command character; null for the characters that reach the default case.
    static uint? DeployCaseAddress(byte c) => c switch
    {
        (byte)'h' => 0x007d09a1, (byte)')' => 0x007d09dd, (byte)'O' => 0x007d0a61, (byte)';' => 0x007d0afa,
        (byte)'<' => 0x007d0b33, (byte)'+' => 0x007d0b6e, (byte)'j' => 0x007d0bb2, (byte)'7' => 0x007d0bd6,
        (byte)'U' => 0x007d0c9d, (byte)'B' => 0x007d0cb2, (byte)'C' => 0x007d0cd6, (byte)'N' => 0x007d0ce9,
        (byte)'M' => 0x007d0cfc, (byte)'@' => 0x007d0d11, (byte)'^' => 0x007d0d24, (byte)'J' => 0x007d0d68,
        (byte)'\\' => 0x007d0d7d, (byte)'?' => 0x007d0df6, (byte)'e' => 0x007d0e17, (byte)'f' => 0x007d0e97,
        (byte)'m' => 0x007d0eb1, (byte)'n' => 0x007d0ec0, (byte)'_' => 0x007d0eea, (byte)'V' => 0x007d0f28,
        (byte)'(' => 0x007d1034, (byte)'d' => 0x007d1047, (byte)'W' => 0x007d105a, (byte)'r' => 0x007d1069,
        (byte)'Y' => 0x007d108a, (byte)'p' => 0x007d1099, (byte)'#' => 0x007d10a8, (byte)'0' => 0x007d10cf,
        (byte)'X' => 0x007d10fe, (byte)'c' => 0x007d111f, (byte)'D' => 0x007d1186, (byte)'o' => 0x007d1199,
        (byte)':' => 0x007d11cc, (byte)'s' => 0x007d11ed,
        _ => null,
    };
}

// The executor owns Scr_ExecThread and RemoveRefToObject in the client VM lane.
internal readonly record struct LuiCodClientSystemStateChange(uint Script, int LocalClientNum,
    byte[] SystemName, byte[] State);

internal readonly record struct LuiCodExploderCommand(uint Script, int ExploderId);

/// <summary>s_screenBlur[lcn] (BlurTime 0 relative to cg.time, 1 absolute Sys_Milliseconds; BlurPriority 0 none, 1 script).</summary>
internal record struct LuiCodScreenBlur(int timeStart, int timeEnd, float start, float end, float radius, int timeType, int priority);

internal struct LuiCodScriptCamera
{
    public int flags;                                   // +0
    public float originX, originY, originZ, anglesX, anglesY, anglesZ, lookatX, lookatY, lookatZ;
    public int originCent, lookAtCent;
}

internal sealed partial class LuiCodCgame
{
    /// <summary>cg.cameraData.scriptCam (cg +0x6496c, the server command 'X'): read by T6ClientScriptCamera.CalcView (CG_ScrCamCalcView).</summary>
    public LuiCodScriptCamera scriptCamera;

    /// <summary>s_screenBlur[lcn] (t6zm 01071f28, 28 bytes): the scripted screen blur.</summary>
    public LuiCodScreenBlur screenBlur;
    /// <summary>cg.refdef.blurRadius (cg +0x4dae8): CG_CalcViewValues' sqrt(cgDC.blurRadiusOut^2 + s_screenBlur.radius^2 +
    /// legacy UI blur^2).</summary>
    public float refdefBlurRadius;

    // ===== t6zm 00699b80 / reference 0042a2a0: CG_Blur(lcn, time, endBlur, timeType, priority) =====
    // Only a priority at least the current one replaces the blur: it starts now (Sys_Milliseconds for an absolute time,
    // else cg.time) from the refdef's current blur radius toward endBlur over time milliseconds.
    internal void CG_Blur(int time, float endBlur, int timeType, int priority)
    {
        if (screenBlur.priority > priority)
            return;
        int now = timeType == 1 ? T6.Content.Lui.Lui.Sys_Milliseconds() : this.time;
        screenBlur = screenBlur with { timeStart = now, timeEnd = now + time, start = refdefBlurRadius, end = endBlur,
            timeType = timeType, priority = priority };
    }

    // ===== reference 0042a380: CG_ScreenBlur(lcn) (CG_Draw2D, when the indicators are drawn) =====
    internal void CG_ScreenBlur()
    {
        int now = screenBlur.timeType == 1 ? T6.Content.Lui.Lui.Sys_Milliseconds() : time;
        if (screenBlur.timeStart == 0)
            return;
        if (now < screenBlur.timeEnd)
        {
            screenBlur.radius = (float)(now - screenBlur.timeStart) / (float)(screenBlur.timeEnd - screenBlur.timeStart) *
                (screenBlur.end - screenBlur.start) + screenBlur.start;
            return;
        }
        screenBlur = screenBlur with { timeStart = 0, timeEnd = 0, priority = 0, radius = screenBlur.end };
    }
    public int weaponSelectTime; // +0x69678
    public uint equippedOffHand; // +0x696cc
}
