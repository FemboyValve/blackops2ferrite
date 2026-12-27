using System.Numerics;

namespace T6.Game;

internal static class T6ClientFakeEntityTests
{
    // NextInUse is the ascending in-use walk (P10): it must visit exactly the slots a per-slot test of the whole range does,
    // including a slot freed or taken ahead of the cursor mid-walk.
    [HudSuite("client-fake-entities")]
    static void InUseWalk(T6HudRig rig)
    {
        var pool = new T6ClientFakeEntities();
        rig.CheckEqual(pool.NextInUse(0), -1, "an empty pool has no in-use slot");
        for (int slot = 0; slot <= 767; ++slot) pool.Allocate();
        foreach (int slot in new[] { 1, 2, 30, 31, 33, 100, 766 }) pool.Delete(slot);
        var live = new List<int>();
        for (int slot = pool.NextInUse(0); slot >= 0; slot = pool.NextInUse(slot + 1)) live.Add(slot);
        var expected = new List<int>();
        for (int slot = 0; slot < 768; ++slot) if (pool.FindEntity(1024 + slot) != null) expected.Add(slot);
        rig.CheckEqual(string.Join(',', live), string.Join(',', expected), "the walk visits the in-use slots in ascending order");
        rig.CheckEqual(pool.NextInUse(767), 767, "the last slot is found from itself");
        rig.CheckEqual(pool.NextInUse(768), -1, "past the range there is none");
        rig.CheckEqual(pool.NextInUse(-5), 0, "a negative start begins at slot 0");
        pool.Delete(767);
        rig.CheckEqual(pool.NextInUse(766), -1, "a freed last slot ends the walk");
        pool.Clear();
        pool.Allocate();
        pool.Allocate();
        rig.CheckEqual(pool.NextInUse(1), 1, "a slot taken ahead of the cursor is visited");
        pool.Delete(1);
        rig.CheckEqual(pool.NextInUse(1), -1, "a slot freed ahead of the cursor is skipped");
    }

    [HudSuite("client-fake-entities")]
    static void Pool(T6HudRig rig)
    {
        var pool = new T6ClientFakeEntities();
        for (int slot = 0; slot < 768; ++slot)
        {
            rig.CheckEqual(pool.Allocate(), slot, "paired first-free client fake entity allocation");
            rig.Check(pool.FindEntity(1024 + slot) != null, "fake centity has genuine local state");
        }
        rig.CheckEqual(pool.Allocate(), -1, "paired full fake entity range returns minus one");
        rig.CheckEqual(pool.Count, 768, "full range preserves count");
        foreach (int slot in new[] { 767, 32, 0, 31, 512, 127 }) pool.Delete(slot);
        foreach (int slot in new[] { 0, 31, 32, 127, 512, 767 })
        {
            rig.CheckEqual(pool.Allocate(), slot, "paired hole reuse follows ascending MSB-bit order");
            rig.CheckEqual(pool.FindEntity(1024 + slot)!.Generation, 1, "reuse advances local entity generation");
        }
        rig.Check(pool.SetOrigin(32, new Vector3(1, 2, 3)), "active fake entity accepts local pose");
        rig.Check(pool.FindEntity(1056)!.Origin == new Vector3(1, 2, 3), "fake entity pose is published to local owner");
        pool.Delete(32);
        rig.Check(!pool.SetOrigin(32, Vector3.One), "deleted fake entity rejects pose mutation");
        rig.Check(pool.FindEntity(1056) == null, "deleted fake entity is no longer readable");
        pool.Delete(32);
        rig.CheckEqual(pool.Count, 767, "repeated delete cannot underflow allocation count");
        pool.Clear();
        rig.CheckEqual(pool.Count, 0, "level retirement releases all fake entities");
        rig.CheckEqual(pool.Allocate(), 0, "new level may allocate from first slot");
        rig.Check(!pool.SetOrigin(-1, Vector3.Zero) && !pool.SetOrigin(768, Vector3.Zero), "invalid slot never indexes outside owned storage");
    }
}
