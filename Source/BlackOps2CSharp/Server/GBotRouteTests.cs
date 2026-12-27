using System.Numerics;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("botroute")]
    static void CheckBotRoute(T6HudRig rig)
    {
        // Literal expected parent chains/publication captured independently by
        // bot_route_client_oracle.py from unchanged t6mp904cf0/902a10/900b00.
        T6BotRoute.Node[] nodes = Enumerable.Range(0, 48).Select(_ =>
            new T6BotRoute.Node(default, 0, 0, 0, 0, false, 0, 0, 0, 0)).ToArray();
        Dictionary<int, T6BotRoute.Link[]> links = [];
        T6BotRoute.Node Node(int i) => nodes[i];
        T6BotRoute.Link Link(int i, int j) => links[i][j];
        void Edges(int i, params T6BotRoute.Link[] values)
        { links[i] = values; nodes[i] = nodes[i] with { TotalLinks = values.Length, ActiveLinks = values.Length }; }
        int[] Chain(int[] parent, int end)
        {
            List<int> result = [];
            for (int at = end; at >= 0; at = parent[at]) result.Add(at);
            return result.ToArray();
        }
        Edges(0, new(1, 1, 0, 0), new(2, 1, 0, 0));
        Edges(1, new T6BotRoute.Link(3, 1, 0, 0)); Edges(2, new T6BotRoute.Link(3, 1, 0, 0));
        int[] parent = T6BotRoute.Search(48, 0, 3, default, 1, 0x80380, Node, Link)!;
        rig.Check(Chain(parent, 3).SequenceEqual(new[] { 3, 2, 0 }), "native equal-cost newest successor first");
        Edges(0, new(1, 8, 0, 0), new(2, 1, 0, 0));
        Edges(2, new(1, 1, 0, 0), new(3, 10, 0, 0));
        parent = T6BotRoute.Search(48, 0, 3, default, 1, 0x80380, Node, Link)!;
        rig.Check(Chain(parent, 3).SequenceEqual(new[] { 3, 1, 2, 0 }), "native lower cost removes and reinserts open node");
        Edges(0, new T6BotRoute.Link(1, 1, 0x10, 0));
        rig.Check(T6BotRoute.Search(48, 0, 3, default, 1, 0x80380, Node, Link) == null, "native disabled link rejected");
        Edges(0, new T6BotRoute.Link(1, 1, 0, 0));
        nodes[0] = nodes[0] with { NoPatrol = true };
        rig.Check(T6BotRoute.Search(48, 0, 3, default, 1, 0x80380, Node, Link) == null, "native nopatrol current node rejected");
        nodes[0] = nodes[0] with { NoPatrol = false };

        parent = Enumerable.Range(0, 48).Select(i => i - 1).ToArray();
        for (int i = 0; i < 48; ++i)
            nodes[i] = new(new(i * 100, 0, 0), 0, 0, 0, 0, false, 0, 0, 0, 0);
        var exact = T6BotRoute.Generate(parent, 0, 3, new(300, 0, 0), Node);
        rig.Check(exact.Points.Select(p => p.Node).SequenceEqual(new[] { 3, 2, 1, 0 }) && !exact.Truncated,
            "native exact node retained once length4");
        var off = T6BotRoute.Generate(parent, 0, 3, new(350, 0, 0), Node);
        rig.Check(off.Points.Select(p => p.Node).SequenceEqual(new[] { -1, 3, 2, 1, 0 })
            && off.Points[0].Position == new Vector3(350, 0, 0), "native off-node goal adds one point length5");
        var elevated = T6BotRoute.Generate(parent, 0, 3, new(300, 0, 45), Node);
        rig.Check(elevated.Points.Length == 4 && elevated.Points[0].Node == 3
            && elevated.Points[0].Position == new Vector3(300, 0, 45), "native equal XY different Z keeps node identity");
        var truncated = T6BotRoute.Generate(parent, 0, 39, new(3900, 0, 0), Node);
        rig.Check(truncated.Points.Length == 32 && truncated.Truncated && truncated.Points[0].Node == 31
            && truncated.Points[^1].Node == 0, "native truncated40 publishes nearest32");

        Edges(0, new T6BotRoute.Link(1, 100, 0, 0)); Edges(1, new T6BotRoute.Link(2, 100, 0, 0)); Edges(2, new T6BotRoute.Link(3, 100, 0, 0));
        bool Smooth(int a, int b) => a == 3 && b == 0;
        T6BotRoute.Smooth(parent, 0, 3, 1, Node, Link, Smooth);
        rig.Check(Chain(parent, 3).SequenceEqual(new[] { 3, 0 }), "native authored directed smooth cache");
        parent = Enumerable.Range(0, 48).Select(i => i - 1).ToArray();
        nodes[3] = nodes[3] with { Danger = 1 };
        T6BotRoute.Smooth(parent, 0, 3, 1, Node, Link, Smooth);
        rig.Check(Chain(parent, 3).SequenceEqual(new[] { 3, 2, 1, 0 }), "native same-team danger blocks smoothing");
        parent = Enumerable.Range(0, 48).Select(i => i - 1).ToArray();
        nodes[3] = nodes[3] with { Danger = 0 };
        nodes[0] = nodes[0] with { TotalLinks = 1, ActiveLinks = 0 };
        T6BotRoute.Smooth(parent, 0, 3, 1, Node, Link, Smooth);
        rig.Check(Chain(parent, 3).SequenceEqual(new[] { 3, 2, 1, 0 }), "native disconnected candidate blocks smoothing");
        rig.Check(T6BotRoute.Claims(0xf0000000, 8) == -1, "native signed SAR team8 claim nibble");
    }
}
