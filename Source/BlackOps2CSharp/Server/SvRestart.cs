using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// map_restart: SV_MapRestart (t6mp 00684380, server 00684380), SV_RestartGameProgs (0068d390) and SV_ReconnectClients (00684280).
//
// A fast restart (the same gametype and map, no maxclients change) keeps the server and the clients: the game shuts down
// (G_ShutdownGame(false)), starts again with restart = 1 (SV_InitGameVM -> G_InitGame) and every connected client is run
// through ClientConnect / SV_ClientEnterWorld again. Anything else is a full SV_SpawnServer of the current map.
//
// G_InitGame's restart = 1 tail is GScr_RebuildLevelZBarrierArray (GScrLoad.cs; zbarrier maps trap loudly); the pathnode link
// map, mover-info and dynamic-entity resets are PortOmitted subsystems (GMain.cs). The rig's fast restart (scripts off) runs the
// whole path: shutdown, InitGame, ClientConnect, SV_ClientEnterWorld.
// ============================================================================

internal sealed partial class T6ServerGame
{
    // ===== t6mp 00684380: SV_MapRestart(fast) =====
    // fast != 0 is the map_restart command's fast restart, 0 a full restart (SV_SpawnServer). Without a running server nothing
    // happens ("Server is not running."). The gametype is re-read (SV_SetGametype); a changed gametype or maxclients forces the
    // full path. The fast path: every connected client is told (a test client is dropped unless persistence is kept, the others
    // get the "fastrestart" out-of-band message), the snapshot buffers restart, the server id's low nibble advances and the
    // snapshot server bit toggles (clients treat the next snapshot as a new game), the state is SS_LOADING / restarting, the game
    // restarts (SV_RestartGameProgs) and the clients reconnect (SV_ReconnectClients).
    public void SV_MapRestart(bool fast)
    {
        if (!DvarBool("sv_running"))
        {
            Com_Printf(0, "Server is not running.\n");
            return;
        }
        byte[] gametype = DvarString("g_gametype");
        bool sameGametype = gametype.AsSpan().SequenceEqual(sv_gametype);
        sv_gametype = gametype;
        bool maxclientsModified = Dvar("com_maxclients") is { Modified: true };
        int savepersist = LevelI32(GL.level_locals_t.savepersist);
        if (!maxclientsModified && sameGametype && fast)
        {
            for (int i = 0; i < level_maxclients; ++i)
            {
                client_t cl = svs_clients[i];
                if (cl.state <= 2)
                    continue;
                if (savepersist == 0 && cl.bIsTestClient)
                {
                    SV_DropClient(i, "", false);
                    continue;
                }
                PortOmitted(0x004ecc60, "NET_OutOfBandPrint(\"fastrestart\")", "the loopback transport has no out-of-band channel; clients are reconnected in-process");
            }
            PortOmitted(0x00694400, "SV_InitSnapshot / svs.next* snapshot buffers", "the transport sends full snapshots; there are no cached buffers to reset");
            sv_serverId = (byte)(((sv_serverId + 1) & 0xf) + (sv_serverId & 0xf0));
            sv_state = serverState_t.SS_LOADING;
            sv_restarting = 1;
            PortOmitted(0x0068a700, "g_slowmoCommon reset / level_bgs.scriptmoveranim_tree_count", "slow motion and the bg anim system are not ported");
            SV_RestartGameProgs(savepersist);
            SV_ReconnectClients(savepersist);
            SV_SaveSystemInfo();                                                                // 0068c900 (server 0068e2f0): serverinfo, codinfo dvars, then SS_GAME / restarting = 0 (SvSystemInfo.cs)
            SvMoverInfoLevelInit();                                                             // sv_mover_info_level_init (server 0087f910; GMoverInfo.cs)
            return;
        }
        LevelI32(GL.level_locals_t.savepersist) = 0;
        SV_SpawnServer(MapName, preloaded: false, migrate: 0);
    }

    // ===== t6mp 0068d390: SV_RestartGameProgs(savepersist) =====
    void SV_RestartGameProgs(int savepersist)
    {
        G_ShutdownGame(false);
        if (savepersist == 0)
            PortOmitted(0x004f9d00, "s_scoreInfoTable.numScoreInfos = 0", "the score info table (stats) is the HUD lane's and has no restart state yet");
        SV_InitGameVM(1, savepersist == 0);
    }

    // ===== t6mp 00684280: SV_ReconnectClients(savepersist) =====
    // Every client past CS_ZOMBIE is told with a reliable command ('J' after a persistence-keeping restart, 'U' otherwise: the
    // cgame's CG_MapRestart), its migration state cleared, ClientConnect run again with its script id; accepted and active:
    // SV_ClientEnterWorld with its last usercmd; refused: dropped ("denied").
    void SV_ReconnectClients(int savepersist)
    {
        for (int i = 0; i < level_maxclients; ++i)
        {
            client_t cl = svs_clients[i];
            if (cl.state <= 2)
                continue;
            SV_SendServerCommand(cl, 0, ((char)(savepersist != 0 ? 0x4a + 0xb : 0x4a)).ToString());
            string? refused = ClientConnect(i, (ushort)cl.scriptId);
            if (refused is null)
            {
                if (cl.state == CS_ACTIVE)
                    SV_ClientEnterWorld(i, cl.lastCmd);
            }
            else
            {
                Com_Printf(0, $"SV_MapRestart_f: dropped client {i} - denied!\n");
                SV_DropClient(i, refused, true);
            }
        }
    }
}
