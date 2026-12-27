using System.Numerics;

namespace T6.Game;

internal static class T6ClientModelSceneTests
{
    [HudSuite("client-model-composition-cache")]
    static void CompositionCache(T6HudRig rig)
    {
        T6ClientModelScene.Model[] models = [new(10), new(20), new(30, "tag")];
        ushort[][] names = [[1, 2], [1, 2], [2]];
        string[][] tags = [["root", "tag"], ["tag", "tag"], ["tip"]];
        var description = new T6ClientModelScene.Description(41, 3, 6, models, new uint[5], default, default, true);
        var composition = new T6ClientModelScene.Composition(description, names, tags);
        rig.CheckEqual(composition.Start(1), 2, "composition retains bone starts");
        rig.CheckEqual(composition.Start(2), 4, "composition retains cumulative bone starts");
        rig.CheckEqual(composition.ParentModel(2), 1, "tag search selects latest preceding model");
        rig.CheckEqual(composition.ParentTag(2), (byte)0, "tag search selects first matching bone in that model");
        rig.CheckEqual(composition.Duplicate(1, 0), 0, "untagged model melds preceding bone identity");
        rig.CheckEqual(composition.Duplicate(1, 1), 1, "duplicate source uses preceding flat index");
        rig.CheckEqual(composition.Duplicate(2, 0), -1, "tagged attachment does not meld duplicate bone");
        rig.Check(composition.Matches(description with { Models = models.ToArray(), Origin = new(10, 0, 0),
            Visible = false, HiddenParts = [1, 0, 0, 0, 0], AnimatedLocals = [[], [], []] }),
            "dynamic pose, visibility and masks do not invalidate immutable composition");
        rig.Check(!composition.Matches(description with { Generation = 4 }), "new incarnation cannot reuse composition");
        rig.Check(!composition.Matches(description with { Type = 0 }), "new owner type cannot reuse composition");
        rig.Check(!composition.Matches(description with { Entity = 42 }), "different entity cannot reuse composition");
        rig.Check(!composition.Matches(description with { Models = [new(10), new(20), new(30)] }),
            "parent tag change invalidates composition");
        rig.Check(!composition.Matches(description with { Models = [new(10), new(21), new(30, "tag")] }),
            "model change invalidates composition");
        models[0] = new(99);
        names[0][0] = 99;
        tags[1][0] = "changed";
        rig.Check(!composition.Matches(description), "caller model mutation does not rewrite retained identity");
        rig.CheckEqual(composition.Duplicate(1, 0), 0, "caller bone-table mutation cannot rewrite duplicate map");
        rig.CheckEqual(composition.ParentTag(2), (byte)0, "caller tag-table mutation cannot rewrite parent map");
        bool absent = false;
        try { _ = new T6ClientModelScene.Composition(description with { Models = [new(1), new(2, "missing")] },
            [[1], [2]], [["root"], ["tip"]]); }
        catch (InvalidDataException) { absent = true; }
        rig.Check(absent, "absent parent tag remains an error");
        bool limit = false;
        try { _ = new T6ClientModelScene.Composition(description with { Models = [new(1)] },
            [new ushort[161]], [new string[161]]); }
        catch (InvalidDataException) { limit = true; }
        rig.Check(limit, "cached composition preserves retail 160-bone limit");
    }

    [HudSuite("client-model-scratch-ownership")]
    static void ScratchOwnership(T6HudRig rig)
    {
        var scratch = new T6ClientModelScene.FlatScratch();
        var active = new List<List<T6DObjAnimMat>>();
        for (int depth = 0; depth < 6; ++depth)
        {
            var buffer = scratch.Rent();
            rig.Check(!active.Any(previous => ReferenceEquals(previous, buffer)), "nested evaluation has exclusive scratch");
            buffer.Add(default);
            active.Add(buffer);
        }
        for (int depth = active.Count - 1; depth >= 0; --depth) scratch.Return(active[depth]);
        rig.Check(active.All(buffer => buffer.Count == 0), "every nested scratch is cleared on return");
        var outer = scratch.Rent();
        outer.Add(default);
        try
        {
            var inner = scratch.Rent();
            try { inner.Add(default); throw new InvalidOperationException("scratch-test"); }
            finally { scratch.Return(inner); }
        }
        catch (InvalidOperationException ex) when (ex.Message == "scratch-test") { }
        rig.CheckEqual(outer.Count, 1, "nested exception does not clear the outer evaluation");
        scratch.Return(outer);
        var reused = scratch.Rent();
        rig.Check(ReferenceEquals(reused, active[0]) && reused.Count == 0, "outer scratch reused cleanly after nested exception");
        scratch.Return(reused);
        long before = System.GC.GetAllocatedBytesForCurrentThread();
        for (int iteration = 0; iteration < 64; ++iteration)
        {
            var buffer = scratch.Rent(); buffer.Add(default); scratch.Return(buffer);
        }
        rig.CheckEqual(System.GC.GetAllocatedBytesForCurrentThread() - before, 0L, "warmed scratch adds no per-evaluation allocation");
        for (int depth = 0; depth < 4; ++depth) scratch.Rent();
        var overflow = scratch.Rent();
        rig.Check(!ReferenceEquals(overflow, active[4]), "overflow depth is not retained indefinitely");
        scratch.Return(overflow);
        for (int depth = 3; depth >= 0; --depth) scratch.Return(active[depth]);

        // A retired empty scene needs no live native assets to reject publication.
        var scene = new T6ClientModelScene(null!, null!, null!, (_, _, _) => {});
        scene.Dispose();
        bool dead = false;
        try { scene.Publish(new(1, 1, 6, [], new uint[5], Vector3.Zero, Vector3.Zero, true)); }
        catch (ObjectDisposedException) { dead = true; }
        rig.Check(dead && !scene.Has(1, 1), "dead scene cannot publish or admit a retained owner");
    }

    [HudSuite("client-model-selection")]
    static void Selection(T6HudRig rig)
    {
        var cases = new (int Enemy, int EntityTeam, int Owner, int Viewer, int ViewerTeam, int Expected)[]
        {
            (0, 1, 5, 0, 2, 12), // Missing alternate always retains friendly.
            (13, 0, 0, 0, 2, 12), // Local owner always sees its authored friendly model.
            (13, 0, 5, 0, 2, 13), // Neutral foreign-owned model uses alternate.
            (13, 1, 5, 0, 1, 12),
            (13, 1, 5, 0, 2, 13),
            (13, 2, 5, 0, 2, 12),
            (13, 2, 5, 0, 9, 13), // Spectator team is not silently treated as friendly.
            (13, 2, 7, 7, 1, 12)
        };
        foreach (var item in cases)
            rig.CheckEqual(T6ClientScriptWorld.SelectModel(12, item.Enemy, item.EntityTeam, item.Owner,
                item.Viewer, item.ViewerTeam), item.Expected, "received friendly/enemy model selection");

        T6ClientModelScene.Model[] staticModels = [new(10)];
        rig.Check(T6ClientModelScene.SupportsStaticModelCollision(new(1, 1, 6, staticModels, new uint[5], Vector3.Zero, Vector3.Zero, true)),
            "non-animated script mover supports optional static model collision");
        rig.Check(T6ClientModelScene.SupportsStaticModelCollision(new(2, 1, 0, staticModels, new uint[5], Vector3.Zero, Vector3.Zero, true)),
            "non-animated general entity supports optional static model collision");
        rig.Check(!T6ClientModelScene.SupportsStaticModelCollision(new(3, 1, 6, staticModels, new uint[5], Vector3.Zero, Vector3.Zero, true, [[]])),
            "animated script mover does not attach static triangle-mesh collision");
        rig.Check(!T6ClientModelScene.SupportsStaticModelCollision(new(4, 1, 14, staticModels, new uint[5], Vector3.Zero, Vector3.Zero, true)),
            "vehicle entity does not attach static model collision");
        rig.Check(!T6ClientModelScene.SupportsStaticModelCollision(new(5, 1, 6, [], new uint[5], Vector3.Zero, Vector3.Zero, true)),
            "empty model list does not attach static model collision");
    }
}
