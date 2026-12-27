using System.Numerics;
using T6.Content.Loader;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // T6BotRoute.Search against the retail-shaped open list it replaces (a full scan for every removal and insertion),
    // on the level's own path graph: the parent table of every search must be the same.
    [HudSuite("bot-route-search")]
    static void CheckBotRouteSearchOrder(T6HudRig rig)
    {
        T6ServerGame game = rig.Game;
        XMemory zone = game.Database.Memory;
        int count = game.PathStaticNodeCount;
        uint nodes = game.PathNodes;
        rig.Check(count >= 64, $"the level has a path graph ({count} nodes)");
        var random = new Random(0x726f);
        int salt = 0, team = 1;
        T6BotRoute.Node NodeAt(int index)
        {
            uint node = PathNodeAt(nodes, index);
            // Claims and danger vary per trial (salt): they are what gives equal totals and re-opened nodes.
            uint mix = unchecked((uint)(index * 2654435761u) ^ (uint)salt);
            uint claims = salt == 0 ? zone.U32(node + 0x4c) : (mix >> 7 & 3) == 0 ? mix >> 9 & 0x33 : 0;
            uint danger = salt == 0 ? zone.U32(node + 0x58) : (mix >> 17 & 7) == 0 ? mix >> 20 & 0x11 : 0;
            // The rig has not run Path_InitBotNodes: every authored link counts as active (one fewer on some nodes).
            int total = zone.U16(node + 0x3c);
            int active = salt != 0 && (mix >> 3 & 15) == 0 ? Math.Max(0, total - 1) : total;
            return new(game.BotNodePosition(node), zone.I32(node), zone.U32(node + 4), zone.U16(node + 14),
                zone.U16(node + 8), game.NodeString(node, L.pathnode_constant_t.script_noteworthy) == "nopatrol",
                claims, danger, total, active);
        }
        T6BotRoute.Link LinkAt(int index, int offset)
        {
            uint node = PathNodeAt(nodes, index), links = zone.U32(node + 0x40);
            uint link = links + (uint)(offset * L.pathlink_s.Size);
            return new(zone.U16(link + 4), zone.F32(link), zone.U8(link + 8), zone.U8(link + 9 + (uint)team));
        }
        int searches = 0, found = 0, different = 0, longest = 0;
        string first = "";
        for (int trial = 0; trial < 500; ++trial)
        {
            salt = trial % 3 == 0 ? 0 : random.Next(1, int.MaxValue);
            team = trial % 5 == 4 ? 0 : 1 + random.Next(2);
            int start = random.Next(count), end = random.Next(count);
            Vector3 goal = game.BotNodePosition(PathNodeAt(nodes, end));
            if (trial % 4 == 1) goal += new Vector3(random.NextSingle() - .5f, random.NextSingle() - .5f, 0) * 200f;
            if (trial % 16 == 7) goal = new(float.NaN, goal.Y, goal.Z);     // every total unordered: the scan's own path
            uint flags = trial % 7 == 3 ? 0x90380u : 0x80380u;
            int[]? want = ReferenceBotRouteSearch(count, start, end, goal, team, flags, NodeAt, LinkAt);
            int[]? got = T6BotRoute.Search(count, start, end, goal, team, flags, NodeAt, LinkAt);
            ++searches;
            if (want is not null)
            {
                ++found;
                int length = 0;
                for (int n = end; n != start && n >= 0 && length <= count; n = want[n]) ++length;
                longest = Math.Max(longest, length);
            }
            if ((want is null) != (got is null) || want is not null && !want.AsSpan().SequenceEqual(got))
                if (different++ == 0) first = $"trial {trial}: {start} -> {end} team {team} salt {salt}";
        }
        rig.CheckEqual(different, 0, $"every search has the reference's parent table ({first})");
        rig.Check(found >= 200 && longest >= 12, $"the trials find routes ({found} of {searches} found, longest {longest} links)");

        // The refill search (T6PathRoute.Search, CustomSearchInfo_FindPath) the same way.
        T6PathRoute.Node RefillNodeAt(int index)
        {
            uint mix = unchecked((uint)(index * 2246822519u) ^ (uint)salt);
            return new(NodeAt(index), (short)(salt != 0 && (mix >> 5 & 7) == 0 ? mix >> 9 & 3 : 0),
                salt != 0 && (mix >> 11 & 7) == 0 ? 90000f : 0f, (ushort)(salt != 0 && (mix >> 14 & 15) == 0 ? 1 : 0),
                salt != 0 && (mix >> 18 & 3) == 0 ? (int)(mix >> 20 & 7) : -1);
        }
        int refillFound = 0; different = 0; first = "";
        for (int trial = 0; trial < 500; ++trial)
        {
            salt = trial % 3 == 0 ? 0 : random.Next(1, int.MaxValue);
            team = 1 + random.Next(2);
            int start = random.Next(count), end = random.Next(count);
            Vector3 origin = game.BotNodePosition(PathNodeAt(nodes, start)), goal = game.BotNodePosition(PathNodeAt(nodes, end));
            if (trial % 16 == 7) goal = new(float.NaN, goal.Y, goal.Z);
            float[] randomCosts = new float[4], chokeCosts = new float[4];
            if (trial % 2 == 1) for (int i = 0; i < 4; ++i) randomCosts[i] = random.Next(40) * 5.12f;
            if (trial % 4 >= 2) for (int i = 0; i < 4; ++i) chokeCosts[i] = random.Next(2) * 1024f;
            var profile = new T6PathRoute.Profile(trial % 5 == 0 ? 3 : 1023, trial % 11 == 0, trial % 13 == 0, trial % 3 != 2,
                trial % 4 == 0, 256f, randomCosts, chokeCosts);
            uint flags = trial % 7 == 3 ? 0x90380u : 0x80380u;
            int[]? want = ReferencePathRouteSearch(count, start, end, origin, goal, flags, profile, RefillNodeAt, LinkAt);
            int[]? got = T6PathRoute.Search(count, start, end, origin, goal, flags, profile, RefillNodeAt, LinkAt);
            if (want is not null) ++refillFound;
            if ((want is null) != (got is null) || want is not null && !want.AsSpan().SequenceEqual(got))
                if (different++ == 0) first = $"trial {trial}: {start} -> {end} team {team} salt {salt}";
        }
        rig.CheckEqual(different, 0, $"every refill search has the reference's parent table ({first})");
        rig.Check(refillFound >= 200, $"the refill trials find routes ({refillFound} of 500)");
    }

    // T6PathRoute.Search as ported from Path_AStarAlgorithm 007a0390 before the open list kept its membership: the reference.
    static int[]? ReferencePathRouteSearch(int count, int start, int end, Vector3 origin, Vector3 goal,
        uint flags, T6PathRoute.Profile profile, Func<int, T6PathRoute.Node> nodeAt, Func<int, int, T6BotRoute.Link> linkAt)
    {
        if ((uint)start >= count || (uint)end >= count) return null;
        float[] costs = new float[count], heuristic = new float[count], nodeCosts = new float[count];
        bool[] seen = new bool[count];
        int[] parent = new int[count]; Array.Fill(parent, -1);
        List<int> open = [start]; seen[start] = true;
        int randomIndex = 0;
        while (open.Count != 0)
        {
            int current = open[0];
            if (current == end) return parent;
            open.RemoveAt(0);
            T6PathRoute.Node node = nodeAt(current);
            for (int i = 0; i < node.Graph.ActiveLinks; ++i)
            {
                T6BotRoute.Link link = linkAt(current, i);
                if ((uint)link.Target >= count) throw new InvalidDataException("Path link outside loaded node pool");
                T6PathRoute.Node next = nodeAt(link.Target);
                if ((next.Graph.SpawnFlags & 0x200) != 0 ||
                    (flags & 0x20000) != 0 && (link.Flags & 8) == 0 ||
                    (flags & 0x10000) != 0 && (link.Flags & 0x20) == 0 ||
                    (link.Flags & 0x10) != 0 || node.Graph.NoPatrol && !profile.SearchDog) continue;
                if (node.Graph.Type == 17 && next.Graph.Type == 18)
                {
                    uint negotiation = node.Graph.SpawnFlags & 0x3c00000;
                    if (negotiation != 0 && !profile.Hints && node.Graph.Target == next.Graph.TargetName ||
                        negotiation == 0 && !profile.Links ||
                        profile.SearchEntity != 1023 &&
                        (node.Overlaps != 0 && node.Owner >= 0 && node.Owner != profile.SearchEntity ||
                         next.Overlaps != 0 && next.Owner >= 0 && next.Owner != profile.SearchEntity)) continue;
                }
                float edge = link.Distance;
                if (link.BadPlace != 0 && !profile.OwnerBigDog) edge *= 100f;
                if (!seen[link.Target])
                {
                    seen[link.Target] = true;
                    float cost = next.Users * profile.OverlapCost + profile.RandomCosts[randomIndex];
                    Vector3 fromStart = origin - next.Graph.Position;
                    float startSquared = fromStart.X * fromStart.X + fromStart.Y * fromStart.Y + fromStart.Z * fromStart.Z;
                    if (next.MinUseDistanceSquared > 1f && startSquared < next.MinUseDistanceSquared)
                        cost += profile.OverlapCost;
                    if ((next.Graph.SpawnFlags & 0x1000) != 0) cost += profile.ChokeCosts[randomIndex];
                    randomIndex = (randomIndex + 1) & 3;
                    nodeCosts[link.Target] = cost;
                    Vector3 delta = goal - next.Graph.Position;
                    heuristic[link.Target] = MathF.Sqrt(delta.Y * delta.Y + delta.X * delta.X + delta.Z * delta.Z);
                }
                else if (costs[link.Target] <= costs[current] + edge + nodeCosts[link.Target]) continue;
                open.Remove(link.Target);
                costs[link.Target] = costs[current] + edge + nodeCosts[link.Target];
                parent[link.Target] = current;
                float total = heuristic[link.Target] + costs[link.Target];
                int insert = 0;
                while (insert < open.Count && !(heuristic[open[insert]] + costs[open[insert]] >= total)) ++insert;
                open.Insert(insert, link.Target);
            }
        }
        return null;
    }

    // The search as ported from t6mp 904cf0 / 902a10 before the open list kept its membership: the reference.
    static int[]? ReferenceBotRouteSearch(int count, int start, int end, Vector3 goal, int team,
        uint flags, Func<int, T6BotRoute.Node> nodeAt, Func<int, int, T6BotRoute.Link> linkAt)
    {
        if ((uint)start >= count || (uint)end >= count) return null;
        float[] costs = new float[count], heuristic = new float[count], nodeCosts = new float[count];
        bool[] seen = new bool[count];
        int[] parent = new int[count]; Array.Fill(parent, -1);
        List<int> open = [start]; seen[start] = true;
        while (open.Count != 0)
        {
            int current = open[0];
            if (current == end) return parent;
            open.RemoveAt(0);
            T6BotRoute.Node node = nodeAt(current);
            for (int i = 0; i < node.ActiveLinks; ++i)
            {
                T6BotRoute.Link link = linkAt(current, i);
                if ((uint)link.Target >= count) throw new InvalidDataException("Path link outside loaded node pool");
                T6BotRoute.Node next = nodeAt(link.Target);
                if ((next.Type == 17 && T6BotRoute.Claims(next.Claims, team) >= 2)
                    || ((flags & 0x20000) != 0 && (link.Flags & 8) == 0)
                    || ((flags & 0x10000) != 0 && (link.Flags & 0x20) == 0)
                    || (link.Flags & 0x10) != 0 || node.NoPatrol
                    || (node.Type == 17 && next.Type == 18 && (node.SpawnFlags & 0x3c00000) == 0)) continue;
                float edge = link.Distance;
                if (link.BadPlace != 0) edge *= 100f;
                if (!seen[link.Target])
                {
                    seen[link.Target] = true;
                    nodeCosts[link.Target] = T6BotRoute.NodeCost(next, team);
                    Vector3 delta = goal - next.Position;
                    float squared = delta.X * delta.X + delta.Y * delta.Y;
                    squared += delta.Z * delta.Z;
                    heuristic[link.Target] = squared * BitConverter.Int32BitsToSingle(0x3a83126f);
                }
                else if (costs[current] + edge + nodeCosts[link.Target] >= costs[link.Target]) continue;
                open.Remove(link.Target);
                costs[link.Target] = costs[current] + edge + nodeCosts[link.Target];
                parent[link.Target] = current;
                float total = heuristic[link.Target] + costs[link.Target];
                int insert = 0;
                // COMISS/JAE: unordered comparisons continue, equal stops.
                while (insert < open.Count && !(heuristic[open[insert]] + costs[open[insert]] >= total)) ++insert;
                open.Insert(insert, link.Target);
            }
        }
        return null;
    }
}
