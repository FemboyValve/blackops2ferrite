namespace T6.Content.LuiCod;

// ============================================================================
// G4 (Docs/T6HudPort.md): the cgame state the HUD data path adds to the model of LuiCodCgame.cs, each field with the
// t6mp offset its writer uses. The writers are the configstring and server command handlers of LuiCodCgameHudState.
// ============================================================================

/// <summary>cgs.vote*: the vote configstrings (CG_ConfigStringModified 007d0670 cases 0xf / 0x11 / 0x12 / 0x10).</summary>
internal sealed partial class LuiCodCgs
{
    public int voteTime;                    // +0x1bc (CS 0xf)
    public int voteYes;                     // +0x1c0 (CS 0x11)
    public int voteNo;                      // +0x1c4 (CS 0x12)
    public byte[] voteString = [];          // +0x1c8, char[0x100] (CS 0x10: 007cfbc0)
    public int redCrosshairs;               // +0x2c8 (CS 0x16: g_redCrosshairs)
    /// <summary>cgs.serverCommandSequence: the last server command the cgame executed (CG_ExecuteNewServerCommands).</summary>
    public int serverCommandSequence;
}

/// <summary>One objective's configstring (CS 0x168 + i: "\ent\..\offs\x y z\mat\..\offmat\..\flags\.."), cg + 0x820e8
/// + i * 0x1c (CG_ParseObjectiveInfo, t6mp 005b10c0).</summary>
internal sealed class LuiCodObjectiveConfig
{
    public int ent = 0x3ff;                                 // +0x00
    public readonly float[] offs = new float[3];            // +0x04
    public int mat = -1;                                    // +0x10 (material configstring index)
    public int offmat = -1;                                 // +0x14
    public int flags;                                       // +0x18
}

internal sealed partial class LuiCodCgame
{
    /// <summary>cg + 0x6885c: the team scores the 'i' server command sets (the scoreboard's; the HUD's score panel reads
    /// the snapshot's MatchState).</summary>
    public readonly int[] serverTeamScores = new int[10];

    /// <summary>cg + 0x682cd (char[0x400]): the objective text the script's setclientcgobjectivetext sets (the '^' server
    /// command, dvar_cmd_t 2).</summary>
    public byte[] objectiveText = [];

    /// <summary>cg + 0x68754 (char[0x100]): the script main menu name (setclientscriptmainmenu, dvar_cmd_t 12).</summary>
    public byte[] scriptMainMenu = [];

    public int menuToggleTime;       // t6mp +0x69870
    public int showScores, scoresTop, selectedGamerIndex;

    /// <summary>cg + 0x820e8, [32] x 0x1c: the objectives' icon / entity configstrings.</summary>
    public readonly LuiCodObjectiveConfig[] objectiveConfig = Create<LuiCodObjectiveConfig>(32);
}
