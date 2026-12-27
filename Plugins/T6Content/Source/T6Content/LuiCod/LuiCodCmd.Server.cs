using T6.Content.Hks;

namespace T6.Content.LuiCod;

// ============================================================================
// The server half of the command system a client runs: the commands every client lists with the shared no-op
// 00909e90 (Cmd_AddCommand) and registers a second time in the server command list with their real body
// (Cmd_AddServerCommand 005c5de0). A client command whose function is 00909e90 waits for the server
// (SV_WaitServer 005159c0) and runs the text again through Cmd_ExecuteServerString (006d7600), which tokenizes it
// into sv_cmd_args (0255dd48) and runs the server command of that name (Cmd_ExecuteSingleCommandInternal
// 00888bb3..00888bcd). Transcribed from the decrypted t6mp image.
//
// The list holds every Cmd_AddServerCommand registration a client makes at boot (s_serverCommands), each at the list
// head as Cmd_AddServerCommand links it. `map` and `devmap` (SV_Map_f 00891d30) run the client's level-load
// transition (LuiCodHost.MapLoad.cs); every other body is a loud trap naming its t6mp function.
// ============================================================================

/// <summary>The server command bodies the client's command system reaches (implemented by the LUI host).</summary>
internal interface ILuiCodServerCommands
{
    /// <summary>t6mp 00891d30: SV_Map_f (the `map` / `devmap` server command) over the tokenized sv_cmd_args.</summary>
    void SV_Map_f(LuiCodCmd cmd);

    /// <summary>t6mp 005bdba0: CL_Connect_f (the `connect &lt;server&gt;` command) over the tokenized sv_cmd_args; a host without a remote
    /// client driver keeps the loud trap.</summary>
    void CL_Connect_f(LuiCodCmd cmd) =>
        throw new HksTrapException(0x005bdba0, "CL_Connect_f: no remote client driver is attached to the host");

    /// <summary>The `disconnect` command (t6mp 007eb420) of a connection that has no session owner yet: true when a remote connection
    /// in its handshake / level load was ended.</summary>
    bool CL_DisconnectRemote(string reason) => false;

    /// <summary>t6mp 004e2d20: CL_ConnectFromParty, the party member's join of the host a `go` named (PartyClient_HandleGoMsg). <paramref name="endpoint"/> is the host's
    /// platform user as the `connect` command spells it (LOCAL:&lt;hex&gt; / STEAM:&lt;id&gt;; NOT RETAIL: retail passes the session info + netadr).</summary>
    void CL_ConnectFromParty(string endpoint) =>
        throw new HksTrapException(0x004e2d20, "CL_ConnectFromParty: no remote client driver is attached to the host");
}

internal sealed partial class LuiCodEngine
{
    /// <summary>The server command bodies (the LUI host); null leaves them loud traps.</summary>
    public ILuiCodServerCommands? ServerCommands;

    /// <summary>Where the client's reliable commands go (CL_AddReliableCommand 005e58e0: the `cmd` console command and the menu
    /// responses): the game's server in a listen server; null: the commands are dropped (no server to receive them).</summary>
    public ILuiCodClientCommands? ClientCommands;

    /// <summary>clientUIActives[0].connectionState (the host keeps it; 10 in game): the `cmd` command's gate.</summary>
    public int ClientConnectionState => ConnectionStateProvider?.Invoke() ?? 0;
    public Func<int>? ConnectionStateProvider;
}

/// <summary>The client's reliable command stream towards the server (clc.reliableCommands).</summary>
internal interface ILuiCodClientCommands
{
    /// <summary>CL_AddReliableCommand(localClientNum, text): the command line without the leading "cmd", e.g. "mr 3 5 autoassign".</summary>
    void AddReliableCommand(int localClientNum, string text);
    /// <summary>SV_MapRestart_f / SV_FastRestart_f forwards to the active listen game.</summary>
    void MapRestart(bool fast) => throw new HksTrapException(fast ? 0x00891f00u : 0x00891ef0u,
        "Map restart requires an active server game.");
    void Shutdown(string reason) => throw new HksTrapException(0x00623240, "Shutdown requires an active session owner.");
}

internal sealed partial class LuiCodCmd
{
    // The client's Cmd_AddServerCommand (005c5de0) calls, each group in its registration order (the function pushed
    // before each name): SV_AddOperatorCommands (005e94c0, from SV_Init; its say / tell group 005ec8b0 runs only with
    // the `dedicated` dvar set, 005e9831..005e9846, never on a client) and CL_InitOnceForAllClients (00693a10,
    // 00693f4d..00694043). A function 00909e90 is the shared empty body: the command does nothing on the server side.
    static readonly (string Name, uint Function)[] s_serverCommands =
    [
        ("heartbeat", 0x005dadc0), ("onlykick", 0x008921c0), ("banUser", 0x00892140), ("banClient", 0x00892180),
        ("kick", 0x00892120), ("tempBanUser", 0x00892120), ("tempBanClient", 0x00892210), ("clientkick", 0x008921d0),
        ("clientkick_for_reason", 0x008920b0), ("status", 0x00892260), ("teamstatus", 0x008923d0),
        ("serverinfo", 0x00892510), ("systeminfo", 0x00892530), ("dumpuser", 0x00892550), ("map_restart", 0x00891ef0),
        ("fast_restart", 0x00891f00), ("map", 0x00891d30), ("map_rotate", 0x00909e90), ("devmap", 0x00891d30),
        ("killserver", 0x00892590), ("scriptUsage", 0x008925a0), ("stringUsage", 0x0096e160), ("setPerk", 0x008925b0),
        ("hostmigration_start", 0x006ec8c0),
        ("connect", 0x005bdba0), ("disconnect", 0x007eb420), ("reconnect", 0x0061f710), ("vid_restart", 0x006e4fd0),
        ("checkinvite", 0x00909e90), ("skip_level", 0x007eb4a0), ("snd_restart", 0x005ccdf0),
    ];

    /// <summary>sv_cmd_functions (t6mp 02538b50): most recently executed first.</summary>
    List<CmdFunction>? sv_cmd_functions_;

    List<CmdFunction> SvCmdFunctions()
    {
        if (sv_cmd_functions_ != null)
            return sv_cmd_functions_;
        var list = new List<CmdFunction>();
        foreach (var (name, function) in s_serverCommands)
        {
            // Cmd_AddServerCommand links at the head: the last registration is first.
            LuiCodCommandFunction body = function switch
            {
                0x00891d30 => c => (LuiCodEngine.Current.ServerCommands ??
                                    throw new HksTrapException(0x00891d30, "SV_Map_f: no server command host is attached")).SV_Map_f(c),
                0x005bdba0 => c => (LuiCodEngine.Current.ServerCommands ??
                                    throw new HksTrapException(0x005bdba0, "CL_Connect_f: no server command host is attached")).CL_Connect_f(c),
                0x00891ef0 or 0x00891f00 => _ => (LuiCodEngine.Current.ClientCommands ??
                    throw new HksTrapException(function, "Map restart requires an active server game.")).MapRestart(function == 0x00891f00),
                0x00892590 => _ => (LuiCodEngine.Current.ClientCommands ??
                    throw new HksTrapException(function, "Kill server requires the local session owner.")).Shutdown("EXE_SERVERKILLED"),
                0x007eb420 => _ =>
                {
                    var engine = LuiCodEngine.Current;
                    if (engine.ClientConnectionState == 0) return;
                    // A connection that has no cgame session yet (the handshake, the level load of a remote client) ends in the driver.
                    if (engine.ClientCommands is null && engine.ServerCommands is { } remote &&
                        remote.CL_DisconnectRemote("PLATFORM_DISCONNECTED_FROM_SERVER")) return;
                    (engine.ClientCommands ?? throw new HksTrapException(function, "Disconnect requires the local session owner."))
                        .Shutdown("PLATFORM_DISCONNECTED_FROM_SERVER");
                },
                0x00909e90 => _ => { },
                0x006e4fd0 => _ => LuiCodCmdClient.CL_Vid_Restart_f(),
                0x005ccdf0 => _ => LuiCodCmdClient.CL_Snd_Restart_f(),
                _ => _ => throw new HksTrapException(function, $"server command \"{name}\" is not transcribed yet"),
            };
            list.Insert(0, new CmdFunction(name, function, body));
        }
        return sv_cmd_functions_ = list;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 005159c0: SV_WaitServer: with com_inServerFrame (0290b8a8) set it clears it, waits for the server's
    // network frame and the job queue; the port runs no server frame thread, so the flag is never set: nothing.
    // ---------------------------------------------------------------------------------------------------------------
    static void SV_WaitServer()
    {
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 006d7600: Cmd_ExecuteServerString(text): Cmd_TokenizeStringKernel(-1, 0, NULL, text, 0x200 - sv_cmd_args
    // .totalUsedArgvPool, expressions 1) into sv_cmd_args (006d7605..006d761f); no tokens: done. "if" (00c44f14,
    // I_stricmp) with more than two arguments: atoi(argv[1]) == 0 ends (tail jump 004dde20 = the end of the tokenized
    // string), else Cmd_ShiftArgs(2, &sv_cmd_args). Then the server command of name argv[0] (I_stricmp 005b9a00),
    // moved to the list head, runs its function when it has one. Always ends sv_cmd_args' level (006d7715..006d774a).
    // ---------------------------------------------------------------------------------------------------------------
    public void Cmd_ExecuteServerString(byte[] text)
    {
        var args = sv_cmd_args;
        args.Cmd_TokenizeStringKernel(-1, 0, 0, text, 0, 0x200 - args.totalUsedArgvPool, true);
        try
        {
            if (args.Cmd_Argc() == 0)
                return;
            if (I_stricmp(args.Cmd_Argv(0), "if"u8) == 0 && args.Cmd_Argc() > 2)
            {
                if (LuiCodSeam.atoi(LuiCStr.Copy(args.Cmd_Argv(1))) == 0)
                    return;
                args.Cmd_ShiftArgs(2);
            }
            var list = SvCmdFunctions();
            byte[] name = args.Cmd_Argv(0).ToArray();
            for (int i = 0; i < list.Count; ++i)
            {
                var f = list[i];
                if (I_stricmp(name, f.NameBytes) != 0)
                    continue;
                list.RemoveAt(i);
                list.Insert(0, f);
                f.Function?.Invoke(this);
                return;
            }
        }
        finally
        {
            args.Cmd_EndTokenizedString();
        }
    }
}
