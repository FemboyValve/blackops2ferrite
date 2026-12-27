using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// sv_client_mp: the server half of a client joining and leaving (SV_DirectConnect's game-facing statements,
// SV_ClientEnterWorld) and g_client_common's ClientDisconnect. The network handshake around them (challenge,
// netchan, gamestate download, the client's "begin") is the transport's: the loopback transport calls these
// entry points in the order retail's packets would.
// ============================================================================

internal sealed partial class T6ServerGame
{
    // client_t.header.state values (clientConnectState_t).
    const int CS_FREE = 0, CS_ZOMBIE = 1, CS_CONNECTED = 3, CS_PRIMED = 4, CS_ACTIVE = 5;

    // ===== t6mp 00687ae0: SV_DirectConnect(...) -- the slot and game statements (server 00688xxx) =====
    // The slot is cleared (a reserved flag kept), its script id taken (an array object the scripts hang the player's
    // data on: AllocVariable with type VAR_ARRAY), the userinfo stored, ClientConnect run; a refusal string is returned to
    // the caller (retail prints "error\n%s" to the address). Accepted: state CS_CONNECTED, the snapshot clock started,
    // ClientUserinfoChanged applied.
    // The online handshake (challenge, xuid / party / session lookups, Netchan_Setup, bot-name collision) is the
    // transport's and the online session's; it is not modelled.
    public string? SV_DirectConnect(int slot, string userinfo, bool localAddress, bool testClient)
    {
        if (slot < 0 || slot >= level_maxclients)
            throw Com_Error(1, $"SV_DirectConnect: bad slot {slot}");
        client_t cl = svs_clients[slot];
        // 006887.. reconnect: a slot of the same client still in use (state above CS_ZOMBIE) is released first (SV_FreeClient 00687680: the
        // game's ClientDisconnect, the userinfo and the script id); a zombie was released by its SV_DropClient already. The caller (the
        // connectionless handshake, Server/SvConnectionless.cs) picked this slot as the retail loops do (same xuid, or the same address and qport).
        if (cl.state > CS_ZOMBIE)
            SV_FreeClient(slot);
        ArchiveClientConnected(slot);
        cl.Reset();
        cl.scriptId = (int)GscVariable.Scr_AllocArray(inst);
        cl.userinfo = userinfo.Length > 0x3ff ? userinfo[..0x3ff] : userinfo;
        cl.isLocalAddress = localAddress;
        cl.bIsTestClient = testClient;
        string? refused = ClientConnect(slot, (ushort)cl.scriptId);
        if (refused != null)
        {
            Com_Printf(0x1a, $"Client {slot} Game rejected a connection: {refused}\n");
            GscVariable.RemoveRefToObject(inst, (uint)cl.scriptId);
            cl.scriptId = 0;
            return refused;
        }
        Com_Printf(0x1a, $"Client {slot} Going from CS_FREE to CS_CONNECTED\n");
        cl.state = CS_CONNECTED;
        cl.gamestateMessageNum = -1;
        SV_UserinfoChanged(cl);
        ClientUserinfoChanged(slot);
        return null;
    }

    // ===== t6mp ?: SV_UserinfoChanged(cl) =====
    // The client name (userinfo "name") into client_t.name (32 bytes, the NUL kept).
    void SV_UserinfoChanged(client_t cl)
    {
        string name = Info_ValueForKey(cl.userinfo, "name");
        Array.Clear(cl.name);
        for (int i = 0; i < Math.Min(name.Length, cl.name.Length - 1); ++i)
            cl.name[i] = (byte)name[i];
        // 0061e947..0061e95e: client_t + 0x55d0 = atoi(userinfo "xPGroupMask"); 0061e964..0061e99c: with tu11_AddMapPackFlagsUserInfo and the
        // feature level test (0056b8a0(12): true unless the build-mode word 030f4404 is 2, the dedicated server's) client_t + 0x55d4 =
        // atoi("availableMapPackFlags").
        ClientCacInputs cac = ClientCac(Array.IndexOf(svs_clients, cl));
        cac.XpGroupMask = (uint)Atoi(Info_ValueForKey(cl.userinfo, "xPGroupMask"));
        if (DvarBool("tu11_AddMapPackFlagsUserInfo"))
            cac.MapPackFlags = (uint)Atoi(Info_ValueForKey(cl.userinfo, "availableMapPackFlags"));
    }

    // ===== t6mp 006898b0: SV_ClientEnterWorld(cl, cmd) (server 006898b0) =====
    // The client is CS_ACTIVE, its snapshot clock restarts, its last usercmd is the one that entered; then (not a migrated
    // client) the entity number is set and ClientBegin runs.
    public void SV_ClientEnterWorld(int slot, T6UserCmd usercmd)
    {
        client_t cl = svs_clients[slot];
        Com_Printf(0x1a, $"Client {slot} Going from CS_CLIENTLOADING to CS_ACTIVE\n");
        cl.state = CS_ACTIVE;
        cl.lastSnapshotTime = -1;
        cl.nextSnapshotTime = svs_time;
        cl.lastCmd = usercmd.Copy();
        mem.I32(T6GameMemory.Ent(slot) + GE.s_number) = slot;
        cl.gameEntity = T6GameMemory.Ent(slot);
        ClientBegin(slot);
    }

    // ===== t6mp 0067f990 / 0051e5f0: the game-drop wrappers' client release =====
    // A test client's bot record is released (G_BotDisconnect 00521d00) right before ClientDisconnect 0041f150. The wrappers'
    // remaining calls (0052f4f0, 00568f90) are not transcribed.
    public void SV_GameClientDisconnect(int clientNum)
    {
        if (svs_clients[clientNum].bIsTestClient)
            G_BotDisconnect(clientNum);
        ClientDisconnect(clientNum);
        PortOmitted(0x0067f9ff, "game-drop wrapper tail (0052f4f0 / 00568f90)", "not transcribed; no ported state reads it");
    }

    // ===== server 00687680: SV_FreeClient(cl) =====
    // The game's release of a client: (in a running game) the test client's bot record and ClientDisconnect, the userinfo
    // (SV_SetUserinfo(slot) with the empty string) and the client's script object. The split-screen and migration members are
    // not modelled (the port has no split-screen clients over the network). The challenge / Steam / netchan resources are the
    // network layer's (Server/SvConnectionless.cs T6NetServerEndpoint), released when it drops the client.
    public void SV_FreeClient(int slot)
    {
        if ((uint)slot >= level_maxclients) throw Com_Error(1, $"SV_FreeClient: bad slot {slot}");
        client_t cl = svs_clients[slot];
        if (sv_state == serverState_t.SS_GAME)
            SV_GameClientDisconnect(slot);
        cl.userinfo = "";
        if (cl.scriptId != 0)
        {
            GscVariable.RemoveRefToObject(inst, (uint)cl.scriptId);
            cl.scriptId = 0;
        }
    }

    // SV_DropClient 00688d00 in the recovered server (SV_FreeClient above, then the state change and the messages).
    // Bots leave CS_ZOMBIE immediately.
    public void SV_DropClient(int slot, string reason, bool tellThem)
    {
        if ((uint)slot >= level_maxclients) throw Com_Error(1, $"SV_DropClient: bad slot {slot}");
        client_t cl = svs_clients[slot];
        if (cl.state == CS_FREE || cl.state == CS_ZOMBIE) return;
        bool testClient = cl.bIsTestClient;
        int oldState = cl.state;
        SV_FreeClient(slot);
        cl.state = oldState == 2 ? CS_FREE : CS_ZOMBIE;
        if (tellThem && oldState != 2)
            SV_SendServerCommand(cl, 1, $"{(char)0x35} \"{reason.Replace("\"", "")}\"");  // SV_SendDisconnect 00688d10, state 5: "%c \"%s\"" with 0x35, the byte the client's CL_ParseCommandString (cl_cgame_mp, case 0x35) turns into CL_DisconnectError
        cl.bIsTestClient = false;
        if (testClient && cl.state == CS_ZOMBIE) cl.state = CS_FREE;
        Com_Printf(0x1a, $"{slot}:{S(cl.name)} {reason}\n");
    }

    // ===== t6mp 0041f150: ClientDisconnect(clientNum) (server 00577930) =====
    // The script is told "menuresponse" ("disconnect", "-1") while scripts run; spectators following this client stop
    // (StopFollowing 00420e60), a driven vehicle is unlinked, the client's hudelems go (G4), CodeCallback_PlayerDisconnect
    // runs, every entity's renderOptions naming this client is reset, the objective use masks drop the client, a used
    // turret is released (tu_cleanUpTurretOnDisconnect), the entity is freed and the slot returns to CON_DISCONNECTED
    // (its client state zeroed); the ranks are recalculated.
    public void ClientDisconnect(int clientNum)
    {
        uint client = T6GameMemory.Client(clientNum);
        uint ent = T6GameMemory.Ent(clientNum);
        if (inst.gScrVarPub.timeArrayId != 0 && inst.gScrVarPub.error_message == null)
        {
            GscVm.Scr_AddString(inst, "disconnect"u8);
            GscVm.Scr_AddString(inst, "-1"u8);
            GscVm.Scr_NotifyNum(inst, mem.I32(ent + GE.s_number), 0, scr_const["menuresponse"], 2);
        }
        for (int i = 0; i < level_maxclients; ++i)
        {
            uint other = T6GameMemory.Client(i);
            if (mem.I32(other + GC.sess_connected) != 0 && mem.I32(other + GC.sess) == SESS_STATE_SPECTATOR
                && mem.I32(other + (uint)GC.AfterSess(GL.gclient_t.spectatorClient)) == clientNum
                && mem.I32(other + GC.sess_archiveTime) <= 0)
            {
                StopFollowing(T6GameMemory.Ent(i));                                              // 0041f1fc 00420e60 (GSpectator.cs)
                mem.I32(other + GC.sess_archiveTime) = 0;
            }
        }
        if (mem.I32(client + GC.sess) == SESS_STATE_SPECTATOR)
            StopFollowing(ent);                                                                  // 0041f242 00420e60
        if ((mem.U32(client + GL.playerState_s.eFlags) & 0x4000) != 0)
            VEH_UnlinkPlayerImpl(ent, false, "ClientDisconnect");                               // 00563d20 (GVehiclePlayer.cs)
        HudElem_ClientDisconnect(ent);                                                           // 0041f267 00701090 (GHudElem.cs)
        if (inst.gScrVarPub.timeArrayId != 0 && inst.gScrVarPub.error_message == null)
        {
            ExecEntThreadAndFree(mem.I32(ent + GE.s_number), g_scr_data.gametype_playerdisconnect);
        }
        int number = mem.I32(ent + GE.s_number);
        for (int i = 0; i < 1024; ++i)
        {
            uint ro = T6GameMemory.Ent(i) + GL.entityState_s.renderOptions;
            uint v = mem.U32(ro);
            if (((v >> 15) & 0x1f) - 1 == (uint)number)
                mem.U32(ro) = (v & 0xfff0ffff) | 0x8000;
        }
        for (int o = 0; o < 32; ++o)
        {
            uint mask = T6GameMemory.Level(GL.level_locals_t.objectives + o * GL.objective_t.Size + GL.objective_t.clientUseMask + (clientNum >> 5) * 4);
            mem.U32(mask) &= ~(1u << (clientNum & 0x1f));
        }
        if (DvarBool("tu_cleanUpTurretOnDisconnect") && (mem.U32(client + GL.playerState_s.eFlags) & 0x300) != 0
            && (mem.U32(client + GL.playerState_s.eFlags2) & 0x10000000) == 0)
        {
            uint turretEnt = T6GameMemory.Ent(mem.I16(client + GL.playerState_s.viewlocked_entNum));
            if (mem.U32(turretEnt + 0x160) != 0)
                G_ClientStopUsingTurret(turretEnt);                                             // 0041f3a4 006d0980 (GTurretPlayer.cs)
        }
        G_FreeEntity(ent);
        mem.U32(ent + GE.client) = client;
        ClientClearFields(client);
        mem.I32(client + GC.sess_connected) = CON_DISCONNECTED;
        mem.Clear(client + (uint)GC.sess_cs, GL.clientState_s.Size);
        CalculateRanks();
    }
}
