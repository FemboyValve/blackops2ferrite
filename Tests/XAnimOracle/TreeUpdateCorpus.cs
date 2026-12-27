using System.Text.Json;
using T6.Content;

/// <summary>
/// The per-frame update of a flat tree against the retail client: Data/xanim.json.gz (codex/weapon-viewmodel's
/// xanim_oracle.py) holds what XAnimUpdateOldTime (t6mp 008ded00) and XAnimUpdateTimeAndNotetrack (008dea30, the leaf
/// update 008de810, CheckFree 008dce30) did to randomised XAnimInfo arrays: weights, goal times, rates, times, cycle
/// counts, cloned leaves, looping and non-looping clips. The general runtime starts from the same nodes (root on node 1,
/// leaves on 2 + position, through the LoadInfo seam) and must end on the same bits, the same instance order and the
/// same freed nodes after every step: no tolerance.
/// </summary>
static class TreeUpdateCorpus
{
    static void Load(T6XAnimInfo info, JsonElement s)
    {
        info.CurrentAnimTime = TreeViewHarness.F(s.GetProperty("cur"));
        info.OldTime = TreeViewHarness.F(s.GetProperty("old"));
        info.CycleCount = (short)s.GetProperty("cycle").GetInt32();
        info.OldCycleCount = (short)s.GetProperty("ocycle").GetInt32();
        info.GoalTime = TreeViewHarness.F(s.GetProperty("gt"));
        info.GoalWeight = TreeViewHarness.F(s.GetProperty("gw"));
        info.Weight = TreeViewHarness.F(s.GetProperty("w"));
        info.Rate = TreeViewHarness.F(s.GetProperty("rate"));
        info.InstantWeightChange = s.GetProperty("inst").GetBoolean();
    }

    public static void Run(string path)
    {
        using JsonDocument document = TreeViewHarness.Open(path);
        int steps = 0, failures = 0, caseNumber = 0;
        foreach (JsonElement c in document.RootElement.GetProperty("cases").EnumerateArray())
        {
            JsonElement spec = c.GetProperty("tree");
            var pool = new T6XAnimInfoPool();
            var tree = new T6XAnimTree(TreeViewHarness.Anims(spec.GetProperty("leaves").EnumerateArray()), pool);
            T6XAnimDObj obj = TreeViewHarness.NewObject();
            obj.Tree = tree;
            Load(tree.LoadInfo(1, 0, 0, 0), spec.GetProperty("root"));
            int node = 2;
            foreach (JsonElement leaf in spec.GetProperty("leaves").EnumerateArray())
            {
                uint anim = (uint)leaf.GetProperty("anim").GetInt32();
                uint animToModel = T6XAnimTree.XAnimGetAnimMap(pool, tree.Anims.Entries[anim].Parts!, obj);
                Load(tree.LoadInfo(node++, anim, 1, animToModel), leaf);
            }
            int stepNumber = 0;
            foreach (JsonElement step in c.GetProperty("steps").EnumerateArray())
            {
                var before = tree.Infos().Select(i => i.PoolIndex).ToList();
                // The oracle ran the update with flags 3 and both notetrack scans hooked out: no list, no entity.
                tree.DObjUpdateClientInfo(obj, TreeViewHarness.F(step.GetProperty("dtime")), 0);
                ++steps;
                var freed = before.Except(tree.Infos().Select(i => i.PoolIndex)).Order().ToList();
                bool ok = TreeViewHarness.TreeSame(tree, step.GetProperty("after"), poolIndex: false) &&
                    freed.SequenceEqual(step.GetProperty("freed").EnumerateArray().Select(e => e.GetInt32()).Order());
                if (!ok && ++failures <= 5)
                    Console.WriteLine($"  update case {caseNumber} step {stepNumber}: the tree differs from the retail client update");
                ++stepNumber;
            }
            ++caseNumber;
        }
        Console.WriteLine($"xanim update corpus: {steps} steps over {caseNumber} trees, {failures} mismatches");
        if (caseNumber != 600 || steps != 11918)
            throw new InvalidOperationException("the complete committed XAnim update corpus was not replayed");
        if (failures != 0)
            throw new InvalidOperationException($"{failures} XAnim update steps differ from the retail client");
    }
}
