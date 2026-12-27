using System.IO.Compression;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json;
using T6.Content.LuiCod;
using T6.Content.Loader;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("zombies-path-find")]
    static void ZombiesInitialPathQueryRegression(T6HudRig rig)
    {
        using var isolate = rig.Isolate();
        var game = rig.Game;
        rig.Check(Marshal.SizeOf<PathFindInput>() == 0x34, "paired initial query is thirteen native words");
        string[] fields = ["Path", "StartPosition", "GoalPosition", "NodeFrom", "NodeTo", "AllowNegotiationLinks",
            "AllowNegotiationHints", "UseChokePoints", "IgnoreBadPlaces", "SearchEntity", "Team", "Radius", "Height"];
        for (int i = 0; i < fields.Length; ++i)
            rig.Check((int)Marshal.OffsetOf<PathFindInput>(fields[i]) == i * 4, $"paired query field {fields[i]} retains original offset");
        game.G_InitActors();
        uint actor = game.Actor_Alloc(), path = actor + 0x540;
        uint originAddress = actor + 0xb60, goalAddress = actor + 0xb34;
        const uint zone = 0x7fa00000, nodes = zone + 0x100;
        uint? savedHeader = game.TestGameWorldMpHeader;
        uint oldSeed = game.animHoldrand_;
        game.RegisterBotRefillDvars();
        float oldOverlap = game.DvarFloat("ai_pathNegotiationOverlapCost"), oldChoke = game.DvarFloat("ai_pathChokePointCost");
        game.Dvars.Dvar_SetFloatFromSource(game.Dvar("ai_pathNegotiationOverlapCost")!, 300, DvarSetSource.Internal);
        game.Dvars.Dvar_SetFloatFromSource(game.Dvar("ai_pathChokePointCost")!, 1024, DvarSetSource.Internal);
        game.Database.Memory.Map(zone, 0x6000, "unchanged paired initial-query graph storage");
        // ZM 004b60c0 reads nodes at [0xd66774]+0xc: the captured image places the GameWorld header at the
        // zone start (path = zone+4, nodes = zone+0xc). The original query never reads path.nodeCount, so the
        // capture left it 0; the managed loaded-graph bound needs the 48 captured nodes published there.
        game.TestGameWorldMpHeader = zone;
        using var stream = new ZLibStream(new MemoryStream(Convert.FromBase64String(T6PathFindOracle.Data)), CompressionMode.Decompress);
        using var cases = JsonDocument.Parse(stream);
        try
        {
            // ZM 009011ba reads level.time directly from 0x233d218. The capture harness stored its scratch
            // pointer 0x40000480 there (treating the word as a pointer to 1250), so every captured path
            // stamps +0x3d4 with that value: replay the clock the original actually observed.
            game.LevelI32(GL.level_locals_t.time) = 0x40000480;
            foreach (JsonElement c in cases.RootElement.EnumerateArray())
            {
                string name = c.GetProperty("name").GetString()!;
                Convert.FromBase64String(c.GetProperty("graph").GetString()!).CopyTo(game.Database.Memory.Span(zone, 0x6000));
                System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(
                    game.Database.Memory.Span(zone + (uint)L.GameWorldMp.path + (uint)L.PathData.nodeCount, 4), 48);
                Convert.FromHexString(c.GetProperty("before").GetString()!).CopyTo(game.mem.Bytes(path, 0x414));
                float[] origin = c.GetProperty("origin").EnumerateArray().Select(x => x.GetSingle()).ToArray();
                float[] goal = c.GetProperty("goal").EnumerateArray().Select(x => x.GetSingle()).ToArray();
                game.WriteVec(originAddress, origin); game.WriteVec(goalAddress, goal);
                game.animHoldrand_ = c.GetProperty("seed").GetUInt32();
                var input = new PathFindInput { Path = path, StartPosition = originAddress, GoalPosition = goalAddress,
                    NodeFrom = nodes, NodeTo = nodes + (uint)(c.GetProperty("end").GetInt32() * L.pathnode_t.Size),
                    AllowNegotiationLinks = c.GetProperty("links").GetInt32(), AllowNegotiationHints = c.GetProperty("hints").GetInt32(),
                    UseChokePoints = c.GetProperty("choke").GetInt32(), IgnoreBadPlaces = c.GetProperty("ignore").GetInt32(), SearchEntity = 1023, Team = 1 };
                bool result;
                if (c.GetProperty("leaf").GetBoolean())
                {
                    // Whole original same-node query executes all children. This
                    // comparison isolates the actual shared generation leaf; the
                    // initial query retains its nonzero transfer admission guard.
                    game.Path_FindProfile(1023, 1023, 0, false, false, false);
                    int[] parent = new int[48]; Array.Fill(parent, -1);
                    result = game.Path_GeneratePath(path, new(origin[0], origin[1], origin[2]), new(goal[0], goal[1], goal[2]),
                        0, 0, parent, false, false, false, 0, 0);
                }
                else result = game.Path_FindPath(ref input);
                rig.Check(result == (c.GetProperty("result").GetInt32() != 0), $"{name}: unchanged paired query return");
                byte[] expected = Convert.FromHexString(c.GetProperty("after").GetString()!);
                byte[] actualPath = game.mem.Bytes(path, 0x414).ToArray();
                int firstDiff = Enumerable.Range(0, 0x414).FirstOrDefault(o => actualPath[o] != expected[o], -1);
                rig.Check(firstDiff < 0, $"{name}: complete unchanged paired path record" + (firstDiff < 0 ? "" :
                    $" (first difference at +0x{firstDiff:x}: got {Convert.ToHexString(actualPath, firstDiff & ~3, Math.Min(16, 0x414 - (firstDiff & ~3)))}," +
                    $" expected {Convert.ToHexString(expected, firstDiff & ~3, Math.Min(16, 0x414 - (firstDiff & ~3)))})"));
                rig.Check(game.animHoldrand_ == c.GetProperty("rng").GetUInt32(), $"{name}: genuine RNG constructor consumption");
                int at = 0; bool users = true;
                foreach (JsonElement value in c.GetProperty("users").EnumerateArray())
                    users &= game.Database.Memory.I16(nodes + (uint)(at++ * L.pathnode_t.Size) + 0x6e) == value.GetInt16();
                rig.Check(users, $"{name}: old/new negotiation reference counts match original");
                if (!c.GetProperty("leaf").GetBoolean())
                    rig.Check(game.pathAttemptGoalPos == new Vector3(goal[0], goal[1], goal[2]), $"{name}: real attempted goal retained even for failed search");
            }
            var refused = new PathFindInput { Path = path, StartPosition = originAddress, GoalPosition = goalAddress, SearchEntity = 1023, Team = 1 };
            bool trapped = false;
            game.mem.Clear(path, 0x414); game.mem.U32(path + 0x3d0) = 0x10000;
            byte[] before = game.mem.Bytes(path, 0x414).ToArray(); trapped = false;
            try { game.Path_FindPath(ref refused); } catch (T6GameTrap t) { trapped = t.Address == 0x00900e00; }
            rig.Check(trapped && game.mem.Bytes(path, 0x414).SequenceEqual(before), "actual flying generation refuses atomically");

            // The corrected shared generation flag0x100 initialization can
            // select MinNodes2 before unsupported preceding-point lookahead.
            // Generated length is unknown until actual RNG/search, so whole
            // unresolved transfer admission must precede those owners.
            foreach (uint flags in new uint[] { 0x100, 0x300 })
            {
                game.mem.Bytes(path, 0x414).Fill(0x5a);
                game.mem.U32(path + 0x3d0) = flags; game.mem.F32(path + 0x3c4) = 32768;
                game.mem.I16(path + 0x380) = 3; game.mem.I16(path + 0x386) = 0;
                game.mem.I32(path + 0x408) = 1023; game.animHoldrand_ = 0x13579bdf;
                System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(game.Database.Memory.Span(nodes + 0x6e, 2), 7);
                before = game.mem.Bytes(path, 0x414).ToArray();
                byte[] graphBefore = game.Database.Memory.Span(zone, 0x6000).ToArray(); trapped = false;
                try { game.Path_RefillPath(path, new Vector3(0, 0, 0)); }
                catch (T6GameTrap t) { trapped = t.Address == 0x00900730; }
                rig.Check(trapped && game.mem.Bytes(path, 0x414).SequenceEqual(before) &&
                    game.Database.Memory.Span(zone, 0x6000).SequenceEqual(graphBefore) && game.animHoldrand_ == 0x13579bdf &&
                    game.Database.Memory.I16(nodes + 0x6e) == 7,
                    $"retained refill flags {flags:x} nonzero MinNodes2 domain refuses before complete path, graph/users or RNG mutation");
            }

            // Use the mounted map's actual node storage and dynamic users, with
            // no test graph header and no manufactured actor/bot path owner.
            game.TestGameWorldMpHeader = savedHeader;
            uint realNode = PathNodeAt(game.PathNodes, 0);
            Vector3 realPosition = game.BotNodePosition(realNode);
            game.WriteVec(originAddress, [realPosition.X, realPosition.Y, realPosition.Z]);
            game.WriteVec(goalAddress, [realPosition.X, realPosition.Y, realPosition.Z]);
            game.mem.Clear(path, 0x414); game.mem.I32(path + 0x408) = 1023;
            var real = new PathFindInput { Path = path, StartPosition = originAddress, GoalPosition = goalAddress,
                NodeFrom = realNode, NodeTo = realNode, SearchEntity = 1023, Team = 4 };
            rig.Check(game.Path_FindPath(ref real) && game.mem.I16(path + 0x380) == 1 && game.mem.I32(path + 24) == 0,
                "actual mounted node identity produces genuine same-node initial path");
            game.Path_Clear(path);
            rig.Check(game.mem.I32(path + 0x380) == 0, "actual initial path retires through shared genuine Path_Clear");
        }
        finally
        {
            game.TestGameWorldMpHeader = savedHeader; game.Database.Memory.Unmap(zone);
            game.animHoldrand_ = oldSeed;
            game.Dvars.Dvar_SetFloatFromSource(game.Dvar("ai_pathNegotiationOverlapCost")!, oldOverlap, DvarSetSource.Internal);
            game.Dvars.Dvar_SetFloatFromSource(game.Dvar("ai_pathChokePointCost")!, oldChoke, DvarSetSource.Internal);
            game.mem.Clear(actor, ActorSize); game.Actor_ReleaseUnbound(actor);
        }
    }
}
