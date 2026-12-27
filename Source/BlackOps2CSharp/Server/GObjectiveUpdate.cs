using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// G4: the objectives' way to the clients -- the per-frame copy of level.objectives into each client's
// playerState_s.objective[32] (ps + 0x5ec, objective_t 0x30), filtered by the client's team and the objective's masks.
// G2 calls G_UpdateObjectiveToClients where G_RunFrame has the PortOmitted "G_UpdateObjectiveToClients" (t6mp 00647542)
// and G_UpdateObjectivesForClient from ClientEndFrame's caller (t6mp 0055f3b8). Docs/T6HudPort.md "G2 hooks".
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>clientState_s.team (sess.cs.team) of a client: t6mp client + 0x54f4.</summary>
    const int ClientSessTeam = GCH.ClientStateTeam;

    // ===== t6mp 0059c2c0: G_UpdateObjectivesForClient(clientNum, ps) (server 005a3920) =====
    // The client's entity in use: each objective is copied into ps.objective[i] unless it is empty, or its word at
    // +0x22 is 0 and (its team byte (+0x2e) is set and differs from the client's team, or the client's bit of the
    // objective's client mask word is set); then the slot's state is 0 (t6mp tests +0x22, the dword the reference calls
    // teamMask sits at +0x24 -- transcribed as t6mp reads it).
    public void G_UpdateObjectivesForClient(int clientNum, uint ps)
    {
        uint ent = T6GameMemory.Ent(clientNum);
        if (mem.U8(ent + GE.r_inuse) == 0)
            return;
        int team = mem.I32(mem.U32(ent + GE.client) + ClientSessTeam);
        CopyObjectivesToPlayerState(clientNum, team, ps);
    }

    // ===== t6mp 004fde40: G_UpdateObjectiveToClients (server 005a3b80) =====
    // For every client slot below level.maxclients whose entity is in use: the same copy into the client's own
    // playerState_s (g_clients[n].ps).
    public void G_UpdateObjectiveToClients()
    {
        for (int clientNum = 0; clientNum < level_maxclients; ++clientNum)
        {
            uint ent = T6GameMemory.Ent(clientNum);
            if (mem.U8(ent + GE.r_inuse) == 0)
                continue;
            uint client = mem.U32(ent + GE.client);
            CopyObjectivesToPlayerState(clientNum, mem.I32(client + ClientSessTeam), client + GC.ps);
        }
    }

    void CopyObjectivesToPlayerState(int clientNum, int team, uint ps)
    {
        int bit = 1 << (clientNum & 0x1f);
        for (int i = 0; i < MAX_OBJECTIVES; ++i)
        {
            uint source = ObjectiveAddress(i);
            uint destination = ps + (uint)GL.playerState_s.objective + (uint)i * GL.objective_t.Size;
            bool hidden = mem.I32(source + GL.objective_t.state) == 0
                || (mem.U16(source + GL.objective_t.name) == 0
                    && ((mem.U8(source + GL.objective_t.teamNum) != 0 && mem.U8(source + GL.objective_t.teamNum) != team)
                        || (mem.I32(ObjectiveMaskAddress(i) + (uint)((clientNum >> 5) * 4)) & bit) != 0));
            if (hidden)
                mem.I32(destination + GL.objective_t.state) = 0;
            else
                mem.Bytes(source, GL.objective_t.Size).CopyTo(mem.Bytes(destination, GL.objective_t.Size));
        }
    }
}
