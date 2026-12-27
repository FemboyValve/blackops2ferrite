using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// G4: the match state the snapshot carries to the HUD (level.matchState, t6mp level + 0x2f80, MatchState 0x80):
// G_PopulateMatchState (the per-frame copy of level.teamScores into the unarchived state and the meat holder side) and
// the builtin that feeds the latter. G2's G_RunFrame calls G_PopulateMatchState at t6mp 006475xx (PortOmitted
// "G_PopulateMatchState"); the snapshot builder (G2) reads level.matchState.
//
// UnarchivedMatchState (ghidra_types.h 47581, t6mp-verified offsets): teamScores[9] +0x00, matchUIVisibilityFlags +0x24,
// scoreboardColumnTypes[5] +0x28, sideHasMeat +0x3c (byte), initialPlayersConnected +0x3d, talkFlags +0x40.
// ============================================================================

internal sealed partial class T6ServerGame
{
    const int MatchStateUnarchived = GL.level_locals_t.matchState + GL.MatchState.unarchivedState;   // level + 0x2fb4
    const int UnarchivedTeamScores = 0x00, UnarchivedSideHasMeat = 0x3c;

    // ===== t6mp 00830f60: G_PopulateMatchState (server 005a?) =====
    // matchState.unarchivedState.teamScores[0..8] = level.teamScores[0..8] (nine ints: 00830f60..00830fd1), matchState.index = 0
    // (level + 0x2f80), and sideHasMeat (level + 0x2ff0): 1 when level.teamHasMeat[1] is set, else 2 when teamHasMeat[2] is,
    // else 3 when teamHasMeat[3] is, else 0 (`neg eax; sbb al, al; and al, 3`).
    public void G_PopulateMatchState()
    {
        for (int i = 0; i < 9; ++i)
            LevelI32(MatchStateUnarchived + UnarchivedTeamScores + i * 4) = LevelI32(GL.level_locals_t.teamScores + i * 4);
        LevelI32(GL.level_locals_t.matchState + GL.MatchState.index) = 0;
        int meat = GL.level_locals_t.teamHasMeat;
        byte side;
        if (LevelI32(meat + 1 * 4) != 0)
            side = 1;
        else if (LevelI32(meat + 2 * 4) != 0)
            side = 2;
        else
            side = LevelI32(meat + 3 * 4) != 0 ? (byte)3 : (byte)0;
        mem.U8(T6GameMemory.Level(MatchStateUnarchived + UnarchivedSideHasMeat)) = side;
    }

    void RegisterMatchState()
    {
        // 00852350 setteamhasmeat(team, value) (server GScr_SetTeamHasMeat): level.teamHasMeat[team] = Scr_GetInt(1)
        // (Scr_GetTeam 00617b30 on parameter 0 first).
        Fn(0x00852350, g =>
        {
            int team = g.Scr_GetTeam(0);
            g.LevelI32(GL.level_locals_t.teamHasMeat + team * 4) = GscVm.Scr_GetInt(g.inst, 1);
        });
    }
}
