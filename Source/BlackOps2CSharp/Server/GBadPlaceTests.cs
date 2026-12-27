using System.Buffers.Binary;
using System.Numerics;
using T6.Content.Loader;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // Bad places over a four-node diamond A(0) - B(1) / C(2) - D(3): the A -> D search goes through B (the shorter side)
    // until a cylinder on B, queued as the stripped retail writer would (TestPendBadPlace) and drained by the frame's
    // Path_UpdateBadPlaces, raises the counts of B's links for the team's bit; A* then pays x100 on them and goes through
    // C. Also pinned: the team mask, the trim of a live actor path (Actor_BadPlacesChanged), the lookahead cylinder test,
    // the goal point test, and expiry (flagged at endtime, freed on the next frame).
    [HudSuite("zombies-bad-place")]
    static void ZombiesBadPlaceRegression(T6HudRig rig)
    {
        using var isolate = rig.Isolate();
        var game = rig.Game;
        game.G_InitActors();
        uint actor = game.Actor_Alloc(), path = actor + 0x540;
        uint originAddress = actor + 0xb60, goalAddress = actor + 0xb34;
        const uint zone = 0x7f900000, nodes = zone + 0x100, links = zone + 0x1000;
        uint? savedHeader = game.TestGameWorldMpHeader;
        int savedInUse = game.PathNodesInUse;
        game.RegisterBotRefillDvars();
        XMemory z = game.Database.Memory;
        z.Map(zone, 0x2000, "bad-place diamond graph");
        try
        {
            game.TestGameWorldMpHeader = zone;
            BinaryPrimitives.WriteInt32LittleEndian(z.Span(zone + (uint)L.GameWorldMp.path + (uint)L.PathData.nodeCount, 4), 4);
            BinaryPrimitives.WriteUInt32LittleEndian(z.Span(zone + (uint)L.GameWorldMp.path + (uint)L.PathData.nodes, 4), nodes);
            game.PathNodesInUse = 4;
            Vector3[] at = [new(0, 0, 0), new(100, 50, 0), new(100, -60, 0), new(200, 0, 0)];
            int[][] adjacency = [[1, 2], [0, 3], [0, 3], [1, 2]];
            uint nextLink = links;
            for (int n = 0; n < 4; ++n)
            {
                uint node = nodes + (uint)(n * L.pathnode_t.Size);
                Span<byte> s = z.Span(node, L.pathnode_t.Size);
                s.Clear();
                BinaryPrimitives.WriteInt32LittleEndian(s, 1);                                  // type: Path
                BinaryPrimitives.WriteSingleLittleEndian(s[0x18..], at[n].X);
                BinaryPrimitives.WriteSingleLittleEndian(s[0x1c..], at[n].Y);
                BinaryPrimitives.WriteSingleLittleEndian(s[0x20..], at[n].Z);
                BinaryPrimitives.WriteInt16LittleEndian(s[0x38..], -1);                         // wOverlapNode
                BinaryPrimitives.WriteInt16LittleEndian(s[0x3a..], -1);
                BinaryPrimitives.WriteUInt16LittleEndian(s[0x3c..], (ushort)adjacency[n].Length); // totalLinkCount
                BinaryPrimitives.WriteUInt32LittleEndian(s[0x40..], nextLink);
                BinaryPrimitives.WriteInt16LittleEndian(s[0x68..], (short)adjacency[n].Length); // wLinkCount
                foreach (int to in adjacency[n])
                {
                    Span<byte> l = z.Span(nextLink, L.pathlink_s.Size);
                    l.Clear();
                    BinaryPrimitives.WriteSingleLittleEndian(l, Vector3.Distance(at[n], at[to]));
                    BinaryPrimitives.WriteUInt16LittleEndian(l[4..], (ushort)to);
                    nextLink += (uint)L.pathlink_s.Size;
                }
            }
            uint Link(int from, int to)
            {
                uint node = nodes + (uint)(from * L.pathnode_t.Size), first = z.U32(node + 0x40);
                for (int i = 0; i < z.U16(node + 0x3c); ++i)
                    if (z.U16(first + (uint)(i * 16) + 4) == to) return first + (uint)(i * 16);
                throw new InvalidOperationException("no such link");
            }
            byte Count(int from, int to, int team) => z.U8(Link(from, to) + 9 + (uint)team);
            byte HasBad(int n) => z.U8(nodes + (uint)(n * L.pathnode_t.Size) + 0x70);

            // The actor: team 1 (sentient 0), species 2, state 1 (Actor_InitState).
            uint sentient = T6GameMemory.SentientsAddress;
            game.mem.U32(actor + 8) = sentient;
            game.mem.I32(sentient + 4) = 1;
            game.level_time = 1000;
            int[] Search(int team)
            {
                game.mem.Clear(path, 0x414);
                game.mem.I32(path + 0x408) = 1023;
                game.WriteVec(originAddress, [0, 0, 0]);
                game.WriteVec(goalAddress, [200, 0, 0]);
                var input = new PathFindInput { Path = path, StartPosition = originAddress, GoalPosition = goalAddress,
                    NodeFrom = nodes, NodeTo = nodes + 3 * (uint)L.pathnode_t.Size, SearchEntity = 1023, Team = team };
                if (!game.Path_FindPath(ref input)) return [];
                return Enumerable.Range(0, game.mem.I16(path + 0x380)).Select(i => game.mem.I32(path + (uint)(i * 0x1c) + 0x18)).ToArray();
            }
            string Show(int[] route) => string.Join(",", route);

            int[] baseline = Search(1);
            rig.Check(baseline.SequenceEqual([3, 1, 0]), $"no bad place: A -> D goes through B (got {Show(baseline)})");

            // A full cylinder on B for team 1 (teamflags bit 1), 500 ms.
            byte[] parms = new byte[0x1c];
            BinaryPrimitives.WriteSingleLittleEndian(parms, 100f);
            BinaryPrimitives.WriteSingleLittleEndian(parms.AsSpan(4), 50f);
            BinaryPrimitives.WriteSingleLittleEndian(parms.AsSpan(0xc), 20f);
            BinaryPrimitives.WriteSingleLittleEndian(parms.AsSpan(0x10), 50f);
            BinaryPrimitives.WriteSingleLittleEndian(parms.AsSpan(0x14), 0f);
            BinaryPrimitives.WriteSingleLittleEndian(parms.AsSpan(0x18), 360f);
            game.TestPendBadPlace(0, 500, 1 << 1, 1, parms);
            game.Path_UpdateBadPlaces();
            uint slot = BadPlace(0);
            rig.Check(game.mem.U8(slot + BP_type) == 1 && game.mem.U8(slot + BP_teamflags) == 2 &&
                game.mem.I32(slot + BP_endtime) == 1500 && game.mem.I32(slot + BP_pingTime) == 1000 &&
                game.mem.I32(slot + BP_depth) == 10 && game.mem.I32(BadPlacePendedCountAddress) == 0,
                "the queued cylinder takes slot 0 (endtime now + 500, depth 10) and the queue empties");
            // Only links that head inward count: the segment must pass at least 0.01 closer to the arc's centroid than its
            // node is (0059b365), so B's own links (B sits on the centroid) and the links through C stay at 0.
            rig.Check(Count(0, 1, 1) == 1 && Count(3, 1, 1) == 1, "the links into B count the bad place for team 1");
            rig.Check(Count(1, 0, 1) == 0 && Count(1, 3, 1) == 0, "B's outward links are not inward: untouched");
            rig.Check(Count(0, 1, 0) == 0 && Count(0, 1, 2) == 0 && Count(0, 2, 1) == 0 && Count(2, 3, 1) == 0 &&
                Count(2, 0, 1) == 0 && Count(3, 2, 1) == 0, "other teams and the links through C are untouched");
            rig.Check(HasBad(0) == 1 && HasBad(1) == 0 && HasBad(2) == 0 && HasBad(3) == 1, "hasBadPlaceLink follows the counts");

            // Actor_BadPlacesChanged trimmed the live path [D, B, A] at its first bad link from the goal end (A -> B):
            // Path_TrimLastNodes(2) leaves one point, which its length <= 1 arm turns into a node-less point (-1).
            rig.Check(game.mem.I16(path + 0x380) == 1 && game.mem.I32(path + 0x18) == -1,
                $"the actor's path is trimmed to the bad link (length {game.mem.I16(path + 0x380)})");

            int[] avoided = Search(1);
            rig.Check(avoided.SequenceEqual([3, 2, 0]), $"with B bad for team 1 the actor's path avoids B (got {Show(avoided)})");
            int[] otherTeam = Search(2);
            rig.Check(otherTeam.SequenceEqual([3, 1, 0]), $"team 2 is not in the mask: still through B (got {Show(otherTeam)})");

            rig.Check(game.Path_CheckLineSegmentIntersectsAnyBadPlaceCylinder(at[0], at[1], 2) &&
                !game.Path_CheckLineSegmentIntersectsAnyBadPlaceCylinder(at[0], at[1], 4) &&
                !game.Path_CheckLineSegmentIntersectsAnyBadPlaceCylinder(at[0], at[2], 2) &&
                !game.Path_CheckLineSegmentIntersectsAnyBadPlaceCylinder(at[1], at[1] + new Vector3(0, 0, 10), 2),
                "lookahead cylinder test: hit on A-B for the team bit only, miss on A-C and on a vertical segment");
            game.WriteVec(goalAddress, [105, 55, 0]);
            bool inside = game.Actor_BadPlace_IsPointInAnyBadPlace(goalAddress);
            game.WriteVec(goalAddress, [0, 0, 0]);
            rig.Check(inside && !game.Actor_BadPlace_IsPointInAnyBadPlace(goalAddress), "goal point test: inside B's cylinder, not at A");

            // Expiry: past endtime the slot is flagged, then freed on the next frame (counts back to 0).
            game.level_time = 1501;
            game.Path_UpdateBadPlaces();
            rig.Check(game.mem.U8(slot + BP_type) == 1 && Count(0, 1, 1) == 1 && game.mem.U8(BadPlaceFreePendingAddress) == 1,
                "past endtime the slot is only flagged for freeing");
            game.Path_UpdateBadPlaces();
            rig.Check(game.mem.U8(slot + BP_type) == 0 && Count(0, 1, 1) == 0 && Count(3, 1, 1) == 0 &&
                HasBad(0) == 0 && HasBad(3) == 0, "the next frame frees it and its counts");
            int[] restored = Search(1);
            rig.Check(restored.SequenceEqual([3, 1, 0]), $"after expiry the path goes through B again (got {Show(restored)})");
        }
        finally
        {
            game.TestGameWorldMpHeader = savedHeader;
            game.PathNodesInUse = savedInUse;
            z.Unmap(zone);
        }
    }
}
