using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// G4: the server's hud elem snapshot update: every frame each client's playerState_s hud (current[31] at +0xbfc,
// archival[31] at +0x1b00, hudelem_s 0x7c each) is rebuilt from g_hudelems for the elems that client may see. The
// cgame reads them from the snapshot's playerState (the HUD's native elem drawing).
// ============================================================================

internal sealed partial class T6ServerGame
{
    const int PS_HUD_CURRENT = 0xbfc, PS_HUD_ARCHIVAL = 0x1b00, HUD_ELEMS_PER_PS = 31, HUDELEM_S_SIZE = GL.hudelem_s.Size;
    const int HUDELEM_UPDATE_ARCHIVAL = 1, HUDELEM_UPDATE_CURRENT = 2;
    const int CLIENT_SESS_CS_TEAM = GCH.ClientStateTeam, TEAM_HUD_SPECTATOR = 9;

    // ===== t6mp 00549220: G_UpdateHudElemsToClients (server 005a3de0) =====
    // For every client slot in use: HudElem_UpdateClient(client, number, 3). G2: call at G_RunFrame's 00647547 position
    // (after G_UpdateObjectiveToClients, before ClientEndFrame).
    public void G_UpdateHudElemsToClients()
    {
        for (int i = 0; i < level_maxclients; ++i)
        {
            uint ent = T6GameMemory.Ent(i);
            if (mem.U8(ent + GE.r_inuse) != 0)
                HudElem_UpdateClient(mem.U32(ent + GE.client), mem.I32(ent + GE.s_number), HUDELEM_UPDATE_ARCHIVAL | HUDELEM_UPDATE_CURRENT);
        }
    }

    // ===== t6mp 005446c0: HudElem_UpdateClient(client, clientNum, mode) (server 00598f90) =====
    // Over g_hudelems in index order, an elem with type != 0 is sent when (its team is 0, or the client's team
    // (client + 0x54f4), or [the client is a spectator (team 9), the elem has flag 0x20000 and its team is the team of
    // level.clients[clientNum]]) and (its clientNum is 0x3ff or this client). An archived elem (archived != 0) goes into
    // ps.hud.archival (mode bit 1) and any other into ps.hud.current (mode bit 2), at most 31 each; the 0x7c bytes of
    // the elem are copied. Then (per mode bit) the slots after the last one written are zeroed while they are in use.
    public void HudElem_UpdateClient(uint client, int clientNum, int mode)
    {
        int clientTeam = mem.I32(client + CLIENT_SESS_CS_TEAM);
        int archivalCount = 0, currentCount = 0;
        for (int i = 0; i < MAX_HUDELEMS; ++i)
        {
            uint he = HudElem(i);
            if (Hm<byte>(he, HE_type) == 0)
                continue;
            int team = Hm<int>(he, GHE_team);
            bool spectatorSees = clientTeam == TEAM_HUD_SPECTATOR && (Hm<uint>(he, HE_flags) & 0x20000) != 0
                && team == mem.I32(LevelU32(GL.level_locals_t.clients) + (uint)clientNum * T6GameMemory.GCLIENT_SIZE + CLIENT_SESS_CS_TEAM);
            if (!(team == 0 || team == clientTeam || spectatorSees))
                continue;
            int elemClient = Hm<int>(he, GHE_clientNum);
            if (elemClient != 0x3ff && elemClient != clientNum)
                continue;
            uint destination;
            if (Hm<int>(he, GHE_archived) != 0)
            {
                if ((mode & HUDELEM_UPDATE_ARCHIVAL) == 0 || archivalCount >= HUD_ELEMS_PER_PS)
                    continue;
                destination = client + PS_HUD_ARCHIVAL + (uint)(archivalCount++ * HUDELEM_S_SIZE);
            }
            else
            {
                if ((mode & HUDELEM_UPDATE_CURRENT) == 0 || currentCount >= HUD_ELEMS_PER_PS)
                    continue;
                destination = client + PS_HUD_CURRENT + (uint)(currentCount++ * HUDELEM_S_SIZE);
            }
            mem.Bytes(he, HUDELEM_S_SIZE).CopyTo(mem.Bytes(destination, HUDELEM_S_SIZE));
        }
        if ((mode & HUDELEM_UPDATE_ARCHIVAL) != 0)
            HudElem_ClearTail(client + PS_HUD_ARCHIVAL, archivalCount);
        if ((mode & HUDELEM_UPDATE_CURRENT) != 0)
            HudElem_ClearTail(client + PS_HUD_CURRENT, currentCount);
    }

    // The slots from `count` on are zeroed while they are still in use (type != 0), stopping at the first free one.
    void HudElem_ClearTail(uint array, int count)
    {
        for (; count < HUD_ELEMS_PER_PS; ++count)
        {
            uint slot = array + (uint)(count * HUDELEM_S_SIZE);
            if (mem.U8(slot + GL.hudelem_s.type) == 0)
                break;
            mem.Clear(slot, HUDELEM_S_SIZE);
        }
    }
}
