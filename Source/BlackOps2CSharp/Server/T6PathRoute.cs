using System.Numerics;

namespace T6.Game;

// CustomSearchInfo_FindPath / Path_AStarAlgorithm007a0390. Refill is an AI
// path search profile; it does not use BotSearchInfo's claims/danger heuristic.
internal static class T6PathRoute
{
    internal readonly record struct Node(T6BotRoute.Node Graph, short Users, float MinUseDistanceSquared,
        ushort Overlaps, int Owner);
    internal readonly record struct Profile(int SearchEntity, bool SearchDog, bool OwnerBigDog,
        bool Hints, bool Links, float OverlapCost, float[] RandomCosts, float[] ChokeCosts);
    internal static int[]? Search(int count, int start, int end, Vector3 origin, Vector3 goal,
        uint flags, Profile profile, Func<int, Node> nodeAt, Func<int, int, T6BotRoute.Link> linkAt)
    {
        if ((uint)start >= count || (uint)end >= count) return null;
        // The per-search working set is a thread-local scratch reused across searches (a zombie searches every think and the
        // node pool is thousands of entries: the previous per-search arrays were ~250 KB, i.e. large-object-heap garbage).
        // Every array is validated by a generation stamp, so nothing is cleared between searches; only the returned parent
        // array is fresh, because the caller keeps it.
        Scratch scratch = Scratch.Acquire(count);
        int generation = scratch.Generation;
        float[] costs = scratch.Costs, heuristic = scratch.Heuristic, nodeCosts = scratch.NodeCosts;
        int[] seenStamp = scratch.SeenStamp, queuedStamp = scratch.QueuedStamp, readStamp = scratch.ReadStamp;
        int[] parent = new int[count]; Array.Fill(parent, -1);
        List<int> open = scratch.Open;
        open.Add(start); seenStamp[start] = generation; queuedStamp[start] = generation;
        costs[start] = 0f; heuristic[start] = 0f; nodeCosts[start] = 0f;   // the start was never costed: zero, as a fresh array read
        // The search writes no node: each is read once (read) and not once per link that reaches it.
        Node[] nodes = scratch.Nodes;
        Node NodeAt(int index)
        {
            if (readStamp[index] != generation) { nodes[index] = nodeAt(index); readStamp[index] = generation; }
            return nodes[index];
        }
        // The open list is in ascending heuristic + cost order for as long as every total is a number: the place the
        // retail scan below stops at is then the lower bound, found by bisection.
        bool ordered = true;
        int randomIndex = 0;
        while (open.Count != 0)
        {
            int current = open[0];
            if (current == end) return parent;
            open.RemoveAt(0);
            queuedStamp[current] = 0;
            Node node = NodeAt(current);
            for (int i = 0; i < node.Graph.ActiveLinks; ++i)
            {
                T6BotRoute.Link link = linkAt(current, i);
                if ((uint)link.Target >= count) throw new InvalidDataException("Path link outside loaded node pool");
                Node next = NodeAt(link.Target);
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
                if (seenStamp[link.Target] != generation)
                {
                    seenStamp[link.Target] = generation;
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
                if (queuedStamp[link.Target] == generation) open.Remove(link.Target);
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
                    while (insert < open.Count && !(heuristic[open[insert]] + costs[open[insert]] >= total)) ++insert;
                }
                open.Insert(insert, link.Target);
                queuedStamp[link.Target] = generation;
            }
        }
        return null;
    }

    sealed class Scratch
    {
        [ThreadStatic] static Scratch? instance;
        public int Generation;
        public float[] Costs = [], Heuristic = [], NodeCosts = [];
        public int[] SeenStamp = [], QueuedStamp = [], ReadStamp = [];
        public Node[] Nodes = [];
        public readonly List<int> Open = [];

        // A scratch sized for count nodes with a fresh generation and an empty open list.
        public static Scratch Acquire(int count)
        {
            Scratch s = instance ??= new();
            if (s.Costs.Length < count)
            {
                s.Costs = new float[count]; s.Heuristic = new float[count]; s.NodeCosts = new float[count];
                s.SeenStamp = new int[count]; s.QueuedStamp = new int[count]; s.ReadStamp = new int[count];
                s.Nodes = new Node[count];
                s.Generation = 0;
            }
            if (s.Generation == int.MaxValue)
            {
                Array.Clear(s.SeenStamp); Array.Clear(s.QueuedStamp); Array.Clear(s.ReadStamp);
                s.Generation = 0;
            }
            ++s.Generation;
            s.Open.Clear();
            return s;
        }
    }
}
