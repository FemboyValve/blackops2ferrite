using System.Numerics;

namespace T6.Game;

internal static class GBotPathRefillTests
{
    [HudSuite("botrefill")]
    static void OriginalRefillTransactions(T6HudRig rig)
    {
        T6PathRoute.Profile profile = new(1023, false, false, false, false, 300f, new float[4], new float[4]);
        T6PathRoute.Node[] nodes = Enumerable.Range(0,4).Select(i => new T6PathRoute.Node(
            new T6BotRoute.Node(new(i == 0 ? -100 : 0,0,0),0,0,0,0,false,0,0,0,i==0 ? 2 : i==3 ? 0 : 1),
            0,0,0,-1)).ToArray();
        T6BotRoute.Link[][] links = [[new(1,1,0,0),new(2,1,0,0)],[new(3,1,0,0)],[new(3,1,0,0)],[]];
        int[] Chain(int[]? parent)
        {
            if (parent == null) return [];
            List<int> chain = [];
            for (int n = 3; n >= 0; n = parent[n]) chain.Add(n);
            return chain.ToArray();
        }
        void SearchCheck(int[] expected, string label, uint flags = 0) => rig.Check(
            Chain(T6PathRoute.Search(4,0,3,nodes[0].Graph.Position,nodes[3].Graph.Position,flags,profile,
                i => nodes[i], (i,j) => links[i][j])).SequenceEqual(expected), label);
        SearchCheck([3,2,0], "complete original FindPath tie transaction");
        var original = nodes[2];
        nodes[2] = original with { Graph = original.Graph with { SpawnFlags = 0x200 } };
        SearchCheck([3,1,0], "refill excludes authored spawnflag200");
        nodes[2] = original with { Users = 1 }; SearchCheck([3,1,0], "refill uses signed negotiation user count, not bot claim bitfield");
        nodes[2] = original with { MinUseDistanceSquared = 20000 }; SearchCheck([3,1,0], "refill uses actual start position minUseDistSq penalty");
        nodes[2] = original with { Graph = original.Graph with { NoPatrol = true } }; SearchCheck([3,1,0], "source nopatrol excludes current node outgoing links");
        nodes[2] = original;
        links[0][0] = links[0][0] with { Flags = 8 }; links[1][0] = links[1][0] with { Flags = 8 };
        SearchCheck([3,1,0], "refill retains source type-restricted link flags",0x20000);
        links[0][0] = links[0][0] with { Flags = 0 }; links[1][0] = links[1][0] with { Flags = 0 };
        Vector3[] positions = [new(0,0,0),new(100,0,0),new(0,100,0),new(200,0,0)];
        for (int i = 0; i < 4; ++i) nodes[i] = nodes[i] with { Graph = nodes[i].Graph with { Position = positions[i] } };
        SearchCheck([3,1,0], "complete original FindPath Euclidean heuristic transaction");

        Vector3[] origins = [new(250,25,0),new(450,25,0),new(250,25,0),new(250,25,100)];
        float[] amounts = [32768,1000,100,32768];
        float[][] expectedAmounts = [[35268,6000,2600,35268],[27768,64,64,27768],[33705.5f,1132.352783203125f,1037.5f,32768]];
        for (int group = 0; group < 3; ++group)
            for (int item = 0; item < 4; ++item)
            {
                byte[] bytes = new byte[0x414]; Span<byte> p = bytes;
                T6BotPath.S(p,T6BotPath.Length,3); T6BotPath.S(p,T6BotPath.OriginalLength,5);
                T6BotPath.V(p,T6BotPath.Direction,new(-1,0,0)); T6BotPath.F(p,T6BotPath.Amount,amounts[item]);
                T6BotPath.F(p,T6BotPath.CurrentLength,100); T6BotPath.V(p,T6BotPath.CurrentPoint,new(200,0,0));
                for (int i = 0; i < 5; ++i)
                {
                    T6BotPath.V(p,i*28,new(i*100,0,0)); T6BotPath.F(p,i*28+12,-1);
                    T6BotPath.F(p,i*28+20,100);
                }
                if (group == 0) T6BotPath.AddTrimmedAmount(p,origins[item]);
                else if (group == 1) T6BotPath.SubtractTrimmedAmount(p,origins[item]);
                else T6BotPath.Backtrack(p,origins[item]);
                bool numeric = T6BotPath.F(p,T6BotPath.Amount) == expectedAmounts[group][item];
                if (group == 2)
                {
                    numeric &= T6BotPath.S(p,T6BotPath.Length) == (item == 3 ? 3 : 4);
                    numeric &= T6BotPath.I(p,T6BotPath.Flags) == (item == 3 ? 0x20 : 0x8000);
                    float x = item == 1 ? 207.05880737304688f : item == 3 ? 100f : 250f;
                    numeric &= T6BotPath.V(p,T6BotPath.CurrentPoint).X == x;
                }
                rig.Check(numeric,$"complete original retained path lifecycle group{group} case{item}");
            }
    }
}
