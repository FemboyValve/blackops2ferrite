using System.Globalization;
using System.Reflection;
using System.Text;

namespace T6.Game;

// ============================================================================
// hud suite "playeroracle": t6mp's own player methods (run in unicorn by Tools/player_oracle.py) against the port. Each case is
// replayed on the same hand-built world (ResetWorld = the oracle's reset_world, the case's patches on top): the pushed value or
// script error must be equal, and so must every byte the handler changed in the watched memory (entities 0..23, clients 0..1).
// ============================================================================

internal static class GPlayerOracleTests
{
    const int EntityCount = 24, ClientCount = 2;

    internal static uint[] WatchAddresses() =>
    [
        .. Enumerable.Range(0, EntityCount).Select(n => T6GameMemory.Ent(n)),
        .. Enumerable.Range(0, ClientCount).Select(n => T6GameMemory.Client(n)),
    ];

    internal static int WatchSize(int index) => index < EntityCount ? T6GameMemory.GENTITY_SIZE : T6GameMemory.GCLIENT_SIZE;

    // The oracle's reset_world: entities zeroed with s.number = n and r.inuse = 1; entities 0 and 1 players (eType 1, client, ps.clientNum).
    internal static void ResetWorld(T6ServerGame g)
    {
        uint[] addresses = WatchAddresses();
        for (int i = 0; i < addresses.Length; ++i)
            g.mem.Clear(addresses[i], WatchSize(i));
        for (int n = 0; n < EntityCount; ++n)
        {
            g.mem.I32(T6GameMemory.Ent(n) + GE.s_number) = n;
            g.mem.U8(T6GameMemory.Ent(n) + GE.r_inuse) = 1;
        }
        for (int n = 0; n < ClientCount; ++n)
        {
            g.mem.I16(T6GameMemory.Ent(n) + GE.s_eType) = 1;
            g.mem.U32(T6GameMemory.Ent(n) + GE.client) = T6GameMemory.Client(n);
            g.mem.I32(T6GameMemory.Client(n) + GL.playerState_s.clientNum) = n;
            g.svs_clients[n].bIsTestClient = false;
        }
        g.LevelU32(GL.level_locals_t.clients) = T6GameMemory.ClientsAddress;
        g.level_time = 5000;
        g.level_maxclients = 18;
        g.LevelU32(GL.level_locals_t.bots) = 0;
        // The managed usercmds the view-angle code reads (sess.cmd in memory is derived from them).
        var sessCmd = (T6UserCmd[])typeof(T6ServerGame).GetField("sessCmd", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(g)!;
        for (int n = 0; n < ClientCount; ++n)
            sessCmd[n] = new T6UserCmd();
    }

    internal static byte[][] Snapshot(T6ServerGame g)
    {
        uint[] addresses = WatchAddresses();
        return [.. addresses.Select((a, i) => g.mem.Bytes(a, WatchSize(i)).ToArray())];
    }

    // The changed byte runs of the watched regions as "address:hex" (the oracle's diff).
    internal static string Diff(byte[][] before, byte[][] after)
    {
        uint[] addresses = WatchAddresses();
        var runs = new List<string>();
        for (int r = 0; r < addresses.Length; ++r)
        {
            int i = 0, size = before[r].Length;
            while (i < size)
            {
                if (before[r][i] == after[r][i])
                {
                    ++i;
                    continue;
                }
                int j = i;
                while (j < size && before[r][j] != after[r][j])
                    ++j;
                runs.Add($"{addresses[r] + (uint)i:x}:{Convert.ToHexString(after[r].AsSpan(i, j - i)).ToLowerInvariant()}");
                i = j;
            }
        }
        return string.Join(' ', runs);
    }

    // "address:hex" or "address:#constant" (a 16-bit script string constant) per patch.
    internal static void ApplyPatches(T6ServerGame g, string patches)
    {
        foreach (string patch in patches.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            int colon = patch.IndexOf(':');
            uint address = uint.Parse(patch[..colon], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            string data = patch[(colon + 1)..];
            if (data[0] == '#')
                g.mem.U16(address) = g.scr_const[data[1..]];
            else
                Convert.FromHexString(data).CopyTo(g.mem.Bytes(address, data.Length / 2));
        }
    }

    [HudSuite("playeroracle")]
    static void Replay(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        rig.ConnectPlayer(0, 1);
        rig.ConnectPlayer(1, 2);
        // The rig is shared by the suites: the watched memory, the level members and the managed usercmds come back as they were.
        byte[][] saved = Snapshot(g);
        uint savedClients = g.LevelU32(GL.level_locals_t.clients);
        int savedTime = g.level_time, savedMaxClients = g.level_maxclients;
        uint savedBots = g.LevelU32(GL.level_locals_t.bots);
        var sessCmd = (T6UserCmd[])typeof(T6ServerGame).GetField("sessCmd", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(g)!;
        T6UserCmd[] savedCmds = [.. sessCmd.Take(ClientCount)];
        int mismatches = 0, cases = 0;
        foreach (var (name, handler, entity, argTokens, patches, expected, changed) in PlayerOracle.Cases)
        {
            ++cases;
            ResetWorld(g);
            ApplyPatches(g, patches);
            byte[][] before = Snapshot(g);
            object[] args = [.. argTokens.Select(HudElemSuite.ParseOracleArg)];
            T6HudRig.Result r = rig.CallMethod(handler, new T6HudRig.EntityArg(entity & 0xffff, (uint)(entity >> 16)), args);
            string ourChanged = Diff(before, Snapshot(g));
            string ours = r.ToString(), theirs = HudElemSuite.OracleResultToRig(expected);
            if (ours != theirs || ourChanged != changed)
            {
                ++mismatches;
                if (mismatches <= 12)
                    Console.WriteLine($"MISMATCH {name}({string.Join(", ", argTokens)}) ent {entity} [{patches}]: t6mp '{theirs}' [{changed}] / port '{ours}' [{ourChanged}]");
            }
        }
        uint[] addresses = WatchAddresses();
        for (int i = 0; i < addresses.Length; ++i)
            saved[i].CopyTo(g.mem.Bytes(addresses[i], WatchSize(i)));
        g.LevelU32(GL.level_locals_t.clients) = savedClients;
        g.level_time = savedTime;
        g.level_maxclients = savedMaxClients;
        g.LevelU32(GL.level_locals_t.bots) = savedBots;
        for (int n = 0; n < ClientCount; ++n)
            sessCmd[n] = savedCmds[n];
        rig.CheckEqual(mismatches, 0, $"{cases} player oracle cases ({PlayerOracle.Sha1}) equal t6mp's own handlers");
        Console.WriteLine($"playeroracle: {cases} cases, {mismatches} mismatches");
    }
}
