using System.Numerics;

namespace T6.Game;

// BotSearchInfo profile: searchEntNum1023, ground, hints enabled, links disabled.
// Ordered open-list comparisons and publication follow unchanged t6mp904cf0/902a10.
internal static class T6BotRoute
{
    internal readonly record struct Node(Vector3 Position, int Type, uint SpawnFlags,
        ushort Target, ushort TargetName, bool NoPatrol, uint Claims, uint Danger,
        int TotalLinks, int ActiveLinks);
    internal readonly record struct Link(int Target, float Distance, byte Flags, byte BadPlace);
    internal readonly record struct Point(Vector3 Position, int Node);
    internal static int Claims(uint value, int team)
    {
        int shift = (team * 4 - 4) & 31;
        return unchecked((int)(value & (0xfu << shift))) >> shift;
    }
    internal static float NodeCost(Node node, int team)
    {
        float cost = Claims(node.Claims, team) * 6553600f;
        cost *= BitConverter.Int32BitsToSingle(0x3a83126f);
        if ((uint)(team - 1) <= 7)
        {
            int shift = (team * 4 - 4) & 31;
            uint mask = 0xfu << shift;
            if (Claims(node.Danger, team) > 0) cost += 655360f;
            else if ((node.Danger & ~mask) != 0) cost *= 0.5f;
        }
        return cost;
    }
    internal static int[]? Search(int count, int start, int end, Vector3 goal, int team,
        uint flags, Func<int, Node> nodeAt, Func<int, int, Link> linkAt)
    {
        if ((uint)start >= count || (uint)end >= count) return null;
        float[] costs = new float[count], heuristic = new float[count], nodeCosts = new float[count];
        bool[] seen = new bool[count];
        // queued: the node is in the open list (at most once), so a node that is not is never searched for.
        bool[] queued = new bool[count];
        int[] parent = new int[count]; Array.Fill(parent, -1);
        List<int> open = [start]; seen[start] = true; queued[start] = true;
        // The open list is in ascending heuristic + cost order for as long as every total is a number: the place the
        // retail scan below stops at is then the lower bound, found by bisection.
        bool ordered = true;
        while (open.Count != 0)
        {
            int current = open[0];
            if (current == end) return parent;
            open.RemoveAt(0);
            queued[current] = false;
            Node node = nodeAt(current);
            for (int i = 0; i < node.ActiveLinks; ++i)
            {
                Link link = linkAt(current, i);
                if ((uint)link.Target >= count) throw new InvalidDataException("Path link outside loaded node pool");
                Node next = nodeAt(link.Target);
                if ((next.Type == 17 && Claims(next.Claims, team) >= 2)
                    || ((flags & 0x20000) != 0 && (link.Flags & 8) == 0)
                    || ((flags & 0x10000) != 0 && (link.Flags & 0x20) == 0)
                    || (link.Flags & 0x10) != 0 || node.NoPatrol
                    || (node.Type == 17 && next.Type == 18 && (node.SpawnFlags & 0x3c00000) == 0)) continue;
                float edge = link.Distance;
                if (link.BadPlace != 0) edge *= 100f;
                if (!seen[link.Target])
                {
                    seen[link.Target] = true;
                    nodeCosts[link.Target] = NodeCost(next, team);
                    Vector3 delta = goal - next.Position;
                    float squared = delta.X * delta.X + delta.Y * delta.Y;
                    squared += delta.Z * delta.Z;
                    heuristic[link.Target] = squared * BitConverter.Int32BitsToSingle(0x3a83126f);
                }
                else if (costs[current] + edge + nodeCosts[link.Target] >= costs[link.Target]) continue;
                if (queued[link.Target]) open.Remove(link.Target);
                costs[link.Target] = costs[current] + edge + nodeCosts[link.Target];
                parent[link.Target] = current;
                float total = heuristic[link.Target] + costs[link.Target];
                int insert = 0;
                if (ordered && !float.IsNaN(total))
                {
                    int high = open.Count;
                    while (insert < high)
                    {
                        int middle = (insert + high) >> 1;
                        if (heuristic[open[middle]] + costs[open[middle]] >= total) high = middle;
                        else insert = middle + 1;
                    }
                }
                else
                {
                    ordered = false;
                    // COMISS/JAE: unordered comparisons continue, equal stops.
                    while (insert < open.Count && !(heuristic[open[insert]] + costs[open[insert]] >= total)) ++insert;
                }
                open.Insert(insert, link.Target);
                queued[link.Target] = true;
            }
        }
        return null;
    }
    internal static bool NearDanger(int index, int team, Func<int, Node> nodeAt, Func<int, int, Link> linkAt)
    {
        if ((uint)(team - 1) > 7) return false;
        Node node = nodeAt(index);
        if (Claims(node.Danger, team) > 0) return true;
        for (int i = 0; i < node.TotalLinks; ++i)
        {
            Link link = linkAt(index, i);
            if ((link.Flags & 0x10) == 0 && Claims(nodeAt(link.Target).Danger, team) > 0) return true;
        }
        return false;
    }
    internal static void Smooth(int[] parent, int start, int end, int team, Func<int, Node> nodeAt,
        Func<int, int, Link> linkAt, Func<int, int, bool> nodesSmooth)
    {
        for (int current = end; current != start;)
        {
            int retained = parent[current], candidate = parent[retained];
            if (!NearDanger(current, team, nodeAt, linkAt))
                while (candidate != -1 && nodeAt(candidate).TotalLinks <= nodeAt(candidate).ActiveLinks
                    && !NearDanger(candidate, team, nodeAt, linkAt))
                {
                    if (nodesSmooth(current, candidate)) retained = candidate;
                    candidate = parent[candidate];
                }
            parent[current] = retained;
            current = retained;
        }
    }
    internal static (Point[] Points, int Negotiation, bool Truncated) Generate(int[] parent, int start, int end,
        Vector3 goal, Func<int, Node> nodeAt)
    {
        Node endpoint = nodeAt(end);
        List<Point> points = [];
        bool extraGoal = goal.X != endpoint.Position.X || goal.Y != endpoint.Position.Y;
        if (extraGoal) points.Add(new(goal, -1));
        int negotiation = 0;
        for (int current = end; ; current = parent[current])
        {
            if (current < 0 || points.Count > parent.Length) throw new InvalidDataException("Invalid path parent chain");
            Node node = nodeAt(current);
            points.Add(new(current == end && !extraGoal ? goal : node.Position, current));
            if (current == start) break;
            Node previous = nodeAt(parent[current]);
            if (previous.Type == 17 && node.Type == 18 && previous.Target == node.TargetName)
                negotiation = points.Count;
        }
        int removed = Math.Max(0, points.Count - 32);
        if (removed > 0) points.RemoveRange(0, removed);
        negotiation = Math.Max(0, negotiation - removed);
        return (points.ToArray(), negotiation, removed > 0);
    }
}
