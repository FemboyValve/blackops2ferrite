using T6.Content.Gsc;

namespace T6.Game;

internal static class GMatchStateTests
{
    [HudSuite("matchstate")]
    static void MatchState(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        // setteamhasmeat / G_PopulateMatchState against the t6mp instruction sequence (00830f60, 00852350).
        rig.CheckResult(rig.CallFn(0x00852350, "allies", 1), "none", "setteamhasmeat allies 1");
        rig.CheckEqual(g.LevelI32(GL.level_locals_t.teamHasMeat + 4), 1, "teamHasMeat[1]");
        for (int t = 0; t < 9; ++t)
            g.LevelI32(GL.level_locals_t.teamScores + t * 4) = 10 + t;
        g.G_PopulateMatchState();
        for (int t = 0; t < 9; ++t)
            rig.CheckEqual(g.LevelI32(0x2fb4 + t * 4), 10 + t, $"unarchived teamScores[{t}]");
        rig.CheckEqual(g.mem.U8(T6GameMemory.Level(0x2ff0)), (byte)1, "sideHasMeat allies");
        rig.CallFn(0x00852350, "allies", 0);
        rig.CallFn(0x00852350, "axis", 1);
        g.G_PopulateMatchState();
        rig.CheckEqual(g.mem.U8(T6GameMemory.Level(0x2ff0)), (byte)2, "sideHasMeat axis");
        rig.CallFn(0x00852350, "axis", 0);
        rig.CallFn(0x00852350, "team3", 5);
        g.G_PopulateMatchState();
        rig.CheckEqual(g.mem.U8(T6GameMemory.Level(0x2ff0)), (byte)3, "sideHasMeat team3");
        rig.CallFn(0x00852350, "team3", 0);
        g.G_PopulateMatchState();
        rig.CheckEqual(g.mem.U8(T6GameMemory.Level(0x2ff0)), (byte)0, "sideHasMeat none");
        rig.CheckResult(rig.CallFn(0x00852350, "bogus", 1), "error:'bogus' is an illegal team string. Must be allies, axis, team3, team4, team5, team6, team7, team8, none, or spectator.", "setteamhasmeat bad team");
    }
}
