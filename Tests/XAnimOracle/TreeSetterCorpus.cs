using System.Text.Json;
using T6.Content;

/// <summary>
/// The setters, restart / clone creation and the allocator / free lifecycle of a flat tree against the retail client:
/// Data/xanim_setters.json.gz (codex/weapon-viewmodel's setter_oracle.py) holds operation sequences the client's own
/// XAnimSetGoalWeight (t6mp 005e27c0), XAnimSetTime (00464bc0), XAnimClearTreeGoalWeights (00606370), the two update
/// calls (008ded00 / 008dea30 with the real XAnimFreeInfo 008dcce0), XAnimHasFinished (00480d50) and XAnimGetWeight
/// (004535c0) ran over its own XAnimInfo pool, script-string table and XAnim_s. The general runtime replays each
/// sequence (the trees of a case share one pool) and is compared after EVERY operation, bit for bit: each instance's
/// pool node, animation, XAnimState, the instance order (clone placement), the allocator's next free nodes and free
/// count, the references on each leaf's animToModel string, and the query answers. The two exhaustion cases replay the
/// client's allocation failure, the string reference taken before the failed allocation included.
/// </summary>
static class TreeSetterCorpus
{
    static float F(JsonElement e) => TreeViewHarness.F(e);
    static uint B(float f) => TreeViewHarness.B(f);

    internal sealed class Case
    {
        public readonly T6XAnimStringTable Strings = new();
        public readonly T6XAnimInfoPool Pool;
        public readonly T6XAnims Anims;
        public readonly List<(T6XAnimTree Tree, T6XAnimDObj Obj)> Every = [];

        public Case(JsonElement c)
        {
            Pool = new T6XAnimInfoPool(Strings);
            Anims = TreeViewHarness.Anims(c.GetProperty("slots").EnumerateArray());
        }

        public T6XAnimInfoPool PoolOf() => Pool;

        public (T6XAnimTree Tree, T6XAnimDObj Obj) NewTree()
        {
            var tree = new T6XAnimTree(Anims, PoolOf());
            T6XAnimDObj obj = TreeViewHarness.NewObject();
            obj.Tree = tree;
            Every.Add((tree, obj));
            return (tree, obj);
        }

        /// <summary>The references the string table holds on the animToModel string of a slot.</summary>
        public int References(int anim) => Strings.References(T6XAnimTree.BuildAnimMap(Anims.Entries[anim].Parts!, TreeViewHarness.NewObject()));
    }

    // Returns the exhaustion error, or null when the operation ran.
    internal static string? Apply(T6XAnimTree tree, T6XAnimDObj obj, JsonElement op)
    {
        try
        {
            uint anim = op.TryGetProperty("anim", out JsonElement a) ? (uint)a.GetInt32() : 0;
            switch (op.GetProperty("op").GetString())
            {
                case "set":
                    tree.XAnimSetGoalWeight(obj, anim, F(op.GetProperty("gw")), F(op.GetProperty("gt")), F(op.GetProperty("rate")), 0, 0,
                        op.GetProperty("restart").GetBoolean());
                    break;
                case "time":
                    tree.XAnimSetTime(anim, F(op.GetProperty("time")));
                    break;
                case "clear":
                    tree.XAnimClearTreeGoalWeights(anim, F(op.GetProperty("blend")));
                    break;
                case "update":
                    tree.DObjUpdateClientInfo(obj, F(op.GetProperty("dtime")), 0);
                    break;
                case "setrate":
                    tree.XAnimSetAnimRate(anim, F(op.GetProperty("rate")));
                    break;
                case "cleargoal":
                    tree.XAnimClearGoalWeight(anim, F(op.GetProperty("blend")));
                    break;
                case "free":
                    tree.XAnimFreeTree();
                    break;
                case "fill":
                    for (int i = 0; i < op.GetProperty("count").GetInt32(); ++i)
                    {
                        tree.XAnimSetTime(anim, F(op.GetProperty("time")));
                        tree.XAnimSetGoalWeight(obj, anim, 1.0f, F(op.GetProperty("gt")), 1.0f, 0, 0, true);
                    }
                    break;
                default:
                    throw new InvalidOperationException("unknown operation " + op.GetProperty("op").GetString());
            }
        }
        catch (T6XAnimError e) when (e.Message == T6XAnimInfoPool.ExhaustedMessage)
        {
            return e.Message;
        }
        return null;
    }

    internal static bool PoolSame(T6XAnimInfoPool pool, JsonElement expected) =>
        pool.NextFree(8).SequenceEqual(expected.GetProperty("head").EnumerateArray().Select(e => e.GetInt32())) &&
        pool.FreeCount == expected.GetProperty("free").GetInt32();

    public static void Run(string path)
    {
        using JsonDocument document = TreeViewHarness.Open(path);
        int steps = 0, failures = 0, caseNumber = 0, errorSteps = 0, exhaust = 0;
        void Fail(string text)
        {
            if (++failures <= 8)
                Console.WriteLine("  setter " + text);
        }
        foreach (JsonElement c in document.RootElement.GetProperty("cases").EnumerateArray())
        {
            var world = new Case(c);
            int treeCount = c.GetProperty("trees").GetInt32();
            var trees = new (T6XAnimTree Tree, T6XAnimDObj Obj)[treeCount];
            for (int i = 0; i < treeCount; ++i)
                trees[i] = world.NewTree();
            T6XAnimInfoPool pool = world.PoolOf();
            int stepNumber = 0;
            bool aborted = false;
            foreach (JsonElement step in c.GetProperty("steps").EnumerateArray())
            {
                JsonElement op = step.GetProperty("op");
                var (tree, obj) = trees[op.GetProperty("tree").GetInt32()];
                string? error = Apply(tree, obj, op);
                string label = $"case {caseNumber} step {stepNumber} ({op.GetProperty("op").GetString()})";
                JsonElement expectedError = step.GetProperty("error");
                if (expectedError.ValueKind != JsonValueKind.Null)
                {
                    ++errorSteps;
                    if (error != expectedError.GetString())
                        Fail($"{label}: the client failed the operation ({expectedError.GetString()}), the port did not");
                    aborted = true;
                    break;
                }
                if (error is not null)
                {
                    Fail($"{label}: the port failed the operation, the client did not");
                    aborted = true;
                    break;
                }
                ++steps;
                bool ok = true;
                JsonElement expectedTrees = step.GetProperty("trees");
                for (int i = 0; i < treeCount; ++i)
                    ok &= TreeViewHarness.TreeSame(trees[i].Tree, expectedTrees[i], poolIndex: true);
                ok &= PoolSame(pool, step.GetProperty("pool"));
                for (int i = 0; i < treeCount; ++i)
                {
                    foreach (JsonElement leaf in expectedTrees[i].GetProperty("leaves").EnumerateArray())
                        ok &= world.References(leaf.GetProperty("anim").GetInt32()) == leaf.GetProperty("refs").GetInt32();
                    foreach (JsonElement q in step.GetProperty("queries")[i].EnumerateArray())
                    {
                        uint anim = (uint)q.GetProperty("anim").GetInt32();
                        ok &= trees[i].Tree.XAnimHasFinished(anim) == (q.GetProperty("finished").GetInt32() != 0) &&
                            B(trees[i].Tree.XAnimGetWeight(anim)) == q.GetProperty("weight").GetUInt32();
                    }
                }
                if (!ok)
                {
                    Fail($"{label}: the port differs from the client");
                    aborted = true;
                    break;
                }
                ++stepNumber;
            }
            if (!aborted)
            {
                if (c.TryGetProperty("exhaust", out JsonElement exhaustSpec))
                {
                    ++exhaust;
                    ReplayExhaust(exhaustSpec, world, trees[0], caseNumber, Fail);
                }
                if (c.TryGetProperty("exhaust_new", out JsonElement exhaustNew))
                {
                    ++exhaust;
                    ReplayExhaustNew(exhaustNew, world, trees[0], caseNumber, Fail);
                }
            }
            ++caseNumber;
        }
        Console.WriteLine($"xanim setter corpus: {steps} operations over {caseNumber} cases ({errorSteps} client allocation errors, {exhaust} pool exhaustions), {failures} mismatches");
        if (caseNumber != 422 || exhaust != 2)
            throw new InvalidOperationException("the complete committed XAnim setter corpus was not replayed");
        if (failures != 0)
            throw new InvalidOperationException($"{failures} XAnim setter steps differ from the retail client");
    }

    // Restart one mid-play slot until the pool runs out: every restart clones (SetTime keeps it mid-play, nothing updates, nothing fades).
    static void ReplayExhaust(JsonElement spec, Case world, (T6XAnimTree Tree, T6XAnimDObj Obj) t, int caseNumber, Action<string> fail)
    {
        uint anim = (uint)spec.GetProperty("anim").GetInt32();
        int restarts = 0;
        string? error = null;
        while (error is null)
        {
            t.Tree.XAnimSetTime(anim, F(spec.GetProperty("time")));
            try
            {
                t.Tree.XAnimSetGoalWeight(t.Obj, anim, 1.0f, F(spec.GetProperty("gt")), 1.0f, 0, 0, true);
            }
            catch (T6XAnimError e) when (e.Message == T6XAnimInfoPool.ExhaustedMessage)
            {
                error = e.Message;
            }
            if (++restarts > 5000)
                throw new InvalidOperationException("the port's pool never ran out");
        }
        if (restarts != spec.GetProperty("restarts").GetInt32() || error != spec.GetProperty("error").GetString() ||
            world.PoolOf().FreeCount != spec.GetProperty("free_at_error").GetInt32() ||
            !TreeViewHarness.TreeSame(t.Tree, spec.GetProperty("tree_at_error"), poolIndex: true) ||
            world.References((int)anim) != spec.GetProperty("refs_at_error").GetInt32())
            fail($"case {caseNumber}: the clone-allocation exhaustion differs from the client (restarts {restarts} vs {spec.GetProperty("restarts").GetInt32()}, " +
                $"string references {world.References((int)anim)} vs {spec.GetProperty("refs_at_error").GetInt32()})");
    }

    // Fill the pool to its last node, then set a NEW slot: the string reference is taken before the allocation fails and stays taken.
    static void ReplayExhaustNew(JsonElement spec, Case world, (T6XAnimTree Tree, T6XAnimDObj Obj) t, int caseNumber, Action<string> fail)
    {
        uint anim = (uint)spec.GetProperty("anim").GetInt32();
        uint fresh = (uint)spec.GetProperty("fresh").GetInt32();
        T6XAnimInfoPool pool = world.PoolOf();
        t.Tree.XAnimSetGoalWeight(t.Obj, 0, 1.0f, 0.0f, 1.0f);
        t.Tree.XAnimSetGoalWeight(t.Obj, anim, 1.0f, F(spec.GetProperty("gt")), 1.0f);
        for (int i = 0; i < spec.GetProperty("restarts").GetInt32(); ++i)
        {
            t.Tree.XAnimSetTime(anim, F(spec.GetProperty("time")));
            t.Tree.XAnimSetGoalWeight(t.Obj, anim, 1.0f, F(spec.GetProperty("gt")), 1.0f, 0, 0, true);
        }
        string? error = null;
        int freeBefore = pool.FreeCount;
        try
        {
            t.Tree.XAnimSetGoalWeight(t.Obj, fresh, 1.0f, 0.0f, 1.0f);
        }
        catch (T6XAnimError e) when (e.Message == T6XAnimInfoPool.ExhaustedMessage)
        {
            error = e.Message;
        }
        // The oracle took one more reference through the real string table afterwards, so the client's count is the leaked reference + 1.
        if (freeBefore != spec.GetProperty("free_before").GetInt32() || error != spec.GetProperty("error").GetString() ||
            pool.FreeCount != spec.GetProperty("free_at_error").GetInt32() ||
            !TreeViewHarness.TreeSame(t.Tree, spec.GetProperty("tree_at_error"), poolIndex: true) ||
            world.References((int)fresh) + 1 != spec.GetProperty("fresh_string_refs").GetInt32() || t.Tree.GetInfo(fresh) is not null)
            fail($"case {caseNumber}: the new-slot exhaustion differs from the client (string references {world.References((int)fresh) + 1} vs " +
                $"{spec.GetProperty("fresh_string_refs").GetInt32()})");
    }
}
