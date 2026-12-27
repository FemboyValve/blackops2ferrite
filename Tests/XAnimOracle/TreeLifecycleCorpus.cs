using System.Text.Json;
using T6.Content;

/// <summary>
/// The remaining accessors / setters and the production lifecycle of a flat tree against the retail client:
/// Data/xanim_lifecycle.json.gz (codex/weapon-viewmodel's lifecycle_oracle.py) holds sequences of XAnimGetTime (t6mp
/// 006be0e0), XAnimSetAnimRate (0042f0b0), XAnimClearGoalWeight (0040aed0), XAnimFreeTree (006e8910), XAnimCreateTree
/// (00423e10) and the setter corpus's operations, in ChangeViewmodelDobj's order. Every case is replayed on the general
/// runtime (one pool per case) and compared after every operation, bit for bit, as the setter corpus is, with the
/// XAnimGetTime answer added; at the end of a case the references the client's string table still holds per slot (a
/// failed allocation's are never released) and the final free list are compared, and the pool's own reference count
/// must equal their sum.
/// </summary>
static class TreeLifecycleCorpus
{
    const int ExpectedCases = 375;
    const int ExpectedOperations = 16927;
    const int ExpectedAllocationErrors = 3;

    public static void Run(string path)
    {
        using JsonDocument document = TreeViewHarness.Open(path);
        int steps = 0, failures = 0, caseNumber = 0, errorSteps = 0;
        void Fail(string text)
        {
            if (++failures <= 8)
                Console.WriteLine("  lifecycle " + text);
        }
        foreach (JsonElement c in document.RootElement.GetProperty("cases").EnumerateArray())
        {
            var world = new TreeSetterCorpus.Case(c);
            int treeCount = c.GetProperty("trees").GetInt32();
            var slots = new (T6XAnimTree Tree, T6XAnimDObj Obj)[treeCount];
            for (int i = 0; i < treeCount; ++i)
                slots[i] = world.NewTree();
            T6XAnimInfoPool pool = world.PoolOf();
            int stepNumber = 0;
            bool aborted = false;
            foreach (JsonElement step in c.GetProperty("steps").EnumerateArray())
            {
                JsonElement op = step.GetProperty("op");
                int slot = op.GetProperty("tree").GetInt32();
                string? error = null;
                if (op.GetProperty("op").GetString() == "create")
                    slots[slot] = world.NewTree();
                else
                    error = TreeSetterCorpus.Apply(slots[slot].Tree, slots[slot].Obj, op);
                string label = $"case {caseNumber} step {stepNumber} ({op.GetProperty("op").GetString()})";
                JsonElement expectedError = step.GetProperty("error");
                if (error != (expectedError.ValueKind == JsonValueKind.Null ? null : expectedError.GetString()))
                {
                    Fail($"{label}: the client's outcome was {expectedError}, the port's was {error ?? "none"}");
                    aborted = true;
                    break;
                }
                if (error is not null)
                    ++errorSteps;
                bool ok = true;
                JsonElement expectedTrees = step.GetProperty("trees");
                for (int i = 0; i < treeCount; ++i)
                    ok &= TreeViewHarness.TreeSame(slots[i].Tree, expectedTrees[i], poolIndex: true);
                ok &= TreeSetterCorpus.PoolSame(pool, step.GetProperty("pool"));
                for (int i = 0; i < treeCount; ++i)
                {
                    foreach (JsonElement leaf in expectedTrees[i].GetProperty("leaves").EnumerateArray())
                        ok &= world.References(leaf.GetProperty("anim").GetInt32()) == leaf.GetProperty("refs").GetInt32();
                    foreach (JsonElement q in step.GetProperty("queries")[i].EnumerateArray())
                    {
                        uint anim = (uint)q.GetProperty("anim").GetInt32();
                        ok &= slots[i].Tree.XAnimHasFinished(anim) == (q.GetProperty("finished").GetInt32() != 0) &&
                            TreeViewHarness.B(slots[i].Tree.XAnimGetWeight(anim)) == q.GetProperty("weight").GetUInt32() &&
                            TreeViewHarness.B(slots[i].Tree.XAnimGetTime(anim)) == q.GetProperty("time").GetUInt32();
                    }
                }
                if (!ok)
                {
                    Fail($"{label}: the port differs from the client");
                    aborted = true;
                    break;
                }
                ++steps;
                ++stepNumber;
            }
            if (!aborted)
            {
                JsonElement finalRefs = c.GetProperty("final_refs");
                int held = 0;
                bool ok = true;
                for (int anim = 1; anim < TreeViewHarness.SlotCount; ++anim)
                {
                    int refs = world.References(anim);
                    held += refs;
                    ok &= refs == finalRefs[anim - 1].GetInt32();
                }
                ok &= TreeSetterCorpus.PoolSame(pool, c.GetProperty("final_pool")) && pool.StringReferences == held &&
                    world.Strings.TotalReferences == held;
                if (!ok)
                    Fail($"case {caseNumber}: the final pool / string-table state differs from the client");
            }
            ++caseNumber;
        }
        Console.WriteLine($"xanim lifecycle corpus: {steps} operations over {caseNumber} cases ({errorSteps} client allocation errors), {failures} mismatches");
        if (failures != 0)
            throw new InvalidOperationException($"{failures} XAnim lifecycle steps differ from the retail client");
        if (caseNumber != ExpectedCases || steps != ExpectedOperations || errorSteps != ExpectedAllocationErrors)
            throw new InvalidOperationException(
                $"the lifecycle corpus is incomplete: {caseNumber}/{ExpectedCases} cases, {steps}/{ExpectedOperations} operations, {errorSteps}/{ExpectedAllocationErrors} allocation errors");
    }
}
