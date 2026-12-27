using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// g_cmds: the client commands that reach the game (the arguments of a client's "cmd ..." after the server has taken it). The retail t6mp
// dispatches them from a registered command table (thunks at 0065ef50..: "follownext", "followprev", "mr", ..., "callvote", "vote"); the
// reference ClientCommand (server 0058e220) is the same dispatch as a string chain, ported here with the arguments as a string array
// (sv_cmd_args). The command names compare case-insensitively and whole (I_strnicmp with an unbounded count).
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>The "mr" client command's argument count (mr serverId menu response) and the highest menu configstring index.</summary>
    const int MenuResponseArgc = 4, MenuNameCount = 0x20, MenuNameConfigstringBase = 0x80a, PlayerPmTypeIntermission = 6;

    // ===== t6mp (table) / server 0058e220: ClientCommand(clientNum, args) =====
    // Nothing for a slot without a client or an empty command. say / say_team are chat (Cmd_Say_f: not ported); the rest are ignored in
    // intermission (pm_type 6): follownext / followprev cycle the spectated client, mr is the menu response, sl the sound length, where
    // the position print, callvote / vote the vote (not ported), spawndebug_user_badspawn the spawn system's bad-spawn report.
    public void ClientCommand(int clientNum, string[] args)
    {
        uint ent = T6GameMemory.Ent(clientNum);
        uint client = mem.U32(ent + GE.client);
        if (client == 0)
            return;
        string command = args.Length < 1 ? "" : args[0];
        if (command.Length == 0)
            return;
        bool Is(string name) => string.Equals(command, name, StringComparison.OrdinalIgnoreCase);
        if (Is("say"))
            throw Trap(0x0058dfc0, "Cmd_Say_f: chat is not ported");
        if (Is("say_team"))
            throw Trap(0x0058dfc0, "Cmd_Say_f (team): chat is not ported");
        if (mem.I32(client + GL.playerState_s.pm_type) == PlayerPmTypeIntermission)
            return;
        if (Is("follownext"))
            Cmd_FollowCycle_f(ent, 1);
        else if (Is("followprev"))
            Cmd_FollowCycle_f(ent, -1);
        else if (Is("mr"))
            Cmd_MenuResponse_f(ent, args);
        else if (Is("sl"))
            Cmd_SetSoundLength_f(args);
        else if (Is("where"))
            Cmd_Where_f(ent);
        else if (Is("callvote") || Is("vote"))
            throw Trap(0x0058d1c0, "Cmd_CallVote_f / Cmd_Vote_f: votes are not ported");
        else if (Is("spawndebug_user_badspawn"))
            throw Trap(0x00000000, "SpawnSystem_Cmd_User_BadSpawn: the bad-spawn report is not ported");
    }

    // ===== t6mp (table "where") / server 0058d130: Cmd_Where_f(ent) =====
    // Prints the player's integer position back to it: the server command 'O "<0x15>(x y z)<newline>"' (the 0x15 prefix is the localization escape).
    void Cmd_Where_f(uint ent)
    {
        if (mem.U32(ent + GE.client) == 0)
            return;
        string position = $"({(int)mem.F32(ent + GE.r_currentOrigin)} {(int)mem.F32(ent + GE.r_currentOrigin + 4)} {(int)mem.F32(ent + GE.r_currentOrigin + 8)})";
        SV_GameSendServerCommand(mem.I32(ent + GE.s_number), 0, $"{CommandChar(0x4f)} \"\u0015{position}\n\"");
    }

    // ===== t6mp (table "mr") / server 0058dcc0: Cmd_MenuResponse_f(ent, args) =====
    // "mr <serverId> <menu> <response>": a wrong argument count is the response "bad" for no menu; a serverId that is not this server's is
    // ignored; the menu is an index into the menu configstrings (0x80a + n, below 0x20) else the text as given. A "badspawn" response is the
    // spawn system's report, anything else calls CodeCallback_MenuResponse(response, menu) on the player.
    void Cmd_MenuResponse_f(uint ent, string[] args)
    {
        string menu, response;
        if (args.Length != MenuResponseArgc)
        {
            menu = "";
            response = "bad";
        }
        else
        {
            if (Atoi(args[1]) != sv_serverId)
                return;
            menu = args[2];
            uint index = (uint)Atoi(menu);
            if (index < MenuNameCount)
                menu = SV_GetConfigstring((int)index + MenuNameConfigstringBase);
            response = args[3];
        }
        if (string.Equals(response, "badspawn", StringComparison.OrdinalIgnoreCase))
            throw Trap(0x00000000, "SpawnSystem_Cmd_User_BadSpawn: the bad-spawn report is not ported");
        GscVm.Scr_AddString(inst, Z(response));
        GscVm.Scr_AddString(inst, Z(menu));
        Scripts.ExecEntThreadAndFree(this, mem.I32(ent + GE.s_number), g_scr_data.menuresponse_callback, 2);   // Scr_ExecEntThreadNum + RemoveRefToObject
    }

    /// <summary>
    /// What the client UI sends when a menu is answered: "mr serverId menuIndex response", the menu given by its name's index in the menu
    /// configstrings (0x80a + n). TEST/host helper: finds the index of <paramref name="menuName"/> and runs ClientCommand.
    /// </summary>
    public int MenuIndex(string menuName)
    {
        for (int n = 0; n < MenuNameCount; ++n)
            if (SV_GetConfigstring(MenuNameConfigstringBase + n) == menuName)
                return n;
        throw new InvalidOperationException($"menu '{menuName}' is not in the menu configstrings");
    }

    /// <summary>sv_serverId as the clients' "mr" commands carry it.</summary>
    public int ServerId => sv_serverId;

    public void SendMenuResponse(int clientNum, string menuName, string response)
    {
        for (int n = 0; n < MenuNameCount; ++n)
            if (SV_GetConfigstring(MenuNameConfigstringBase + n) == menuName)
            {
                ClientCommand(clientNum, ["mr", sv_serverId.ToString(), n.ToString(), response]);
                return;
            }
        throw new InvalidOperationException($"menu '{menuName}' is not in the menu configstrings");
    }
}
