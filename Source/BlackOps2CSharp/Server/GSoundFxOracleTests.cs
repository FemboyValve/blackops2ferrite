using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// hud suite "soundfxoracle": t6mp's own sound / camera / screen-effect handlers (run in unicorn by Tools/soundfx_oracle.py) against the
// port, on the player oracle's world (GPlayerOracleTests.ResetWorld: entities 0..23, clients 0..1). The pushed value or script error, every
// byte the handler changed in the watched memory and the server commands it queued must be equal.
// ============================================================================

internal static class GSoundFxOracleTests
{
    // The commands queued since the clients' lists were cleared, as the oracle prints them: "cmd:<client>:<text with \x20 for spaces>".
    static string Commands(T6ServerGame g)
    {
        var parts = new List<string>();
        for (int n = 0; n < g.svs_clients.Length; ++n)
            foreach (string text in g.svs_clients[n].reliableCommands)
                parts.Add($"cmd:{n}:{text.Replace(" ", @"\x20")}");
        return string.Join(' ', parts);
    }

    [HudSuite("soundfxoracle")]
    static void Replay(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        rig.ConnectPlayer(0, 1);
        rig.ConnectPlayer(1, 2);
        byte[][] saved = GPlayerOracleTests.Snapshot(g);
        uint savedClients = g.LevelU32(GL.level_locals_t.clients);
        int savedTime = g.level_time, savedMaxClients = g.level_maxclients;
        uint savedBots = g.LevelU32(GL.level_locals_t.bots);
        var sessCmd = (T6UserCmd[])typeof(T6ServerGame).GetField("sessCmd", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(g)!;
        T6UserCmd[] savedCmds = [.. sessCmd.Take(2)];
        int mismatches = 0, cases = 0;
        foreach (var (name, handler, entity, argTokens, patches, expected, changed) in SoundFxOracle.Cases)
        {
            ++cases;
            GPlayerOracleTests.ResetWorld(g);
            GPlayerOracleTests.ApplyPatches(g, patches);
            foreach (var client in g.svs_clients)
                client.reliableCommands.Clear();
            byte[][] before = GPlayerOracleTests.Snapshot(g);
            object[] args = [.. argTokens.Select(HudElemSuite.ParseOracleArg)];
            T6HudRig.Result r = rig.CallMethod(handler, new T6HudRig.EntityArg(entity & 0xffff, (uint)(entity >> 16)), args);
            string ourChanged = (GPlayerOracleTests.Diff(before, GPlayerOracleTests.Snapshot(g)) + " " + Commands(g)).Trim();
            string ours = r.ToString(), theirs = HudElemSuite.OracleResultToRig(expected);
            if (ours != theirs || ourChanged != changed)
            {
                ++mismatches;
                if (mismatches <= 12)
                    Console.WriteLine($"MISMATCH {name}({string.Join(", ", argTokens)}) ent {entity} [{patches}]: t6mp '{theirs}' [{changed}] / port '{ours}' [{ourChanged}]");
            }
        }
        foreach (var client in g.svs_clients)
            client.reliableCommands.Clear();
        uint[] addresses = GPlayerOracleTests.WatchAddresses();
        for (int i = 0; i < addresses.Length; ++i)
            saved[i].CopyTo(g.mem.Bytes(addresses[i], GPlayerOracleTests.WatchSize(i)));
        g.LevelU32(GL.level_locals_t.clients) = savedClients;
        g.level_time = savedTime;
        g.level_maxclients = savedMaxClients;
        g.LevelU32(GL.level_locals_t.bots) = savedBots;
        for (int n = 0; n < 2; ++n)
            sessCmd[n] = savedCmds[n];
        rig.CheckEqual(mismatches, 0, $"{cases} sound / screen-effect oracle cases ({SoundFxOracle.Sha1}) equal t6mp's own handlers");
        Console.WriteLine($"soundfxoracle: {cases} cases, {mismatches} mismatches");
    }
}
