using System.Numerics;
using static T6.Game.T6FxEvaluation;
using static T6.Game.T6FxScheduling;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("fx-scratch-allocation")]
    static void MeasureFxScratchAllocation(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game; game.G_SetupWeaponDef();
        uint weapon = game.G_GetWeaponForFullName("mp7_mp");
        var graph = T6FxGraph.Capture(game.Database.Memory, game.WeaponDefs.Def(weapon).viewFlashEffect);
        var leaf = graph.Effects.Values.First(effect => effect.Elements.All(element => element.Type != 12)
            && effect.Elements.Any(element => element.Type == 0));
        var billboard = leaf.Elements.First(element => element.Type == 0);
        int now = 101 + billboard.Delay.Base + billboard.Delay.Amplitude;
        var runtime = new T6FxRuntime(graph, () => 17, (frame, _) => frame.SpawnFrame.Origin);
        runtime.Play(leaf.Header, 100, Frame.Identity);
        var publication = runtime.Update(now);
        var motion = new T6FxMotion(graph);
        const int repetitions = 4096;
        for (int i = 0; i < repetitions; ++i) { runtime.Update(now); motion.Retain(publication); }
        var watch = new System.Diagnostics.Stopwatch();
        long before = System.GC.GetAllocatedBytesForCurrentThread();
        watch.Start();
        for (int i = 0; i < repetitions; ++i) runtime.Update(now);
        long runtimeBytes = System.GC.GetAllocatedBytesForCurrentThread() - before;
        watch.Stop();
        double runtimeUs = watch.Elapsed.TotalMicroseconds / repetitions;
        before = System.GC.GetAllocatedBytesForCurrentThread();
        watch.Restart();
        for (int i = 0; i < repetitions; ++i) motion.Retain(publication);
        long retainBytes = System.GC.GetAllocatedBytesForCurrentThread() - before;
        watch.Stop();
        Console.WriteLine($"FX scratch microbenchmark (fixed authored frame, no native draws): elements={publication.Elements.Count}, " +
            $"update bytes/call={(double)runtimeBytes / repetitions:F2}, us/call={runtimeUs:F3}; " +
            $"retain bytes/call={(double)retainBytes / repetitions:F2}, us/call={watch.Elapsed.TotalMicroseconds / repetitions:F3}");
        rig.Check(publication.Elements.Count != 0, "FX allocation probe uses a live authored particle publication");
    }

    [HudSuite("authored-fx-runtime")]
    static void CheckAuthoredFxRuntime(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        // Independent actual t6mp00817d50/00817940 captures. The unchanged
        // scheduler body executes while only allocation/culling boundaries are
        // intercepted. Persisted in LaneHOracle/fx_runtime_client_oracle.py;
        // this proves scheduling, not allocation, culling or rendering.
        var spawned = new List<Spawn>();
        Frame end = Frame.Identity with { Origin = new(30, 0, 0) };
        Loop(new(10, 4), 0, 0, 30, Frame.Identity, end, spawned.Add);
        rig.Check(spawned.Select(s => s.Sequence).SequenceEqual(new[] { 1, 2, 3 }), "loop boundary includes end and excludes sequence equal to count");
        rig.Check(spawned.Select(s => s.Played).SequenceEqual(new[] { 10, 20, 30 }), "loop scheduler preserves source time slots");
        rig.Check(spawned[2].Frame.Origin == end.Origin, "source end slot uses the end frame");
        spawned.Clear();
        Loop(new(10, 4), 0, 10, 30, Frame.Identity, end, spawned.Add);
        rig.Check(spawned.Select(s => s.Sequence).SequenceEqual(new[] { 2, 3 }), "adjacent updates do not repeat prior interval boundary");
        spawned.Clear();
        SplitTrail(10, 0, 30, 0, 90, Frame.Identity, end, spawned.Add);
        rig.Check(spawned.Select(s => s.Played).SequenceEqual(new[] { 30, 60 }), "trail strict end boundary leaves end to moving terminal ring");
        rig.Check(spawned.Select(s => s.Distance).SequenceEqual(new[] { 10f, 20f }), "authored split spacing sets distance coordinates");
        spawned.Clear();
        SplitTrail(10, 5, 10, 0, 10, Frame.Identity, end, spawned.Add);
        rig.Check(spawned.Count == 0, "half interval landing exactly on split produces no ring");
        SplitTrail(10, 5, 10.5f, 0, 55, Frame.Identity, end, spawned.Add);
        rig.Check(spawned.Count == 1 && spawned[0].Played == 50 && spawned[0].Distance == 10,
            "crossing a partial split preserves interpolated source timestamp");
        rig.Check(Bolt.Runner(0x200) == Bolt.None, "unbolted runner uses retail sentinel tuple");
        uint boneBolt = 0x100u | (17u << 10) | (12u << 22);
        rig.Check(Bolt.Runner(boneBolt) == new Bolt(17, 12, 0x3ff), "runner inherits actual parent object and bone fields");
        rig.Check(Bolt.Runner(0x7fc00000 | (22u << 10)) == new Bolt(0x7ff, 0x1ff, 22), "entity-mark runner branch retains mark entity instead of object bolt");
        foreach (var fixture in new (float Value, sbyte Expected)[]
        { (0, 0), (1, 127), (-1, -127), (.5f, 63), (-.5f, -63), (2, 127),
          (-2, -128), (.01f, 1), (-.01f, -1), (1.01f, 127), (-1.01f, -128) })
            rig.Check(CompressBasis(fixture.Value) == fixture.Expected,
                $"actual008178f0 authored basis compression input={fixture.Value}");
        // Actual00816870 with seed0, flag8, unchanged quaternion->axis,
        // RotatePointAroundVector, cross and AxisToQuat calls. Only the final
        // deferred queue insertion is intercepted by fx_runner_client_oracle.py.
        foreach (var fixture in new (Quaternion Parent, uint[] Bits)[]
        {
            (Quaternion.Identity, [0x3dc23b4c, 0, 0, 0x3f7ed89b]),
            (new(0, 0, .70710677f, .70710677f), [0x3d8957ae, 0x3d8957ad, 0x3f343412, 0x3f343414]),
            (new(.3f, .4f, .5f, .70710677f), [0x3ebb3e48, 0x3ee427e5, 0x3eeb6c45, 0x3f2ceb73])
        })
        {
            var rotation = RunnerRotation(Frame.Identity with { Rotation = fixture.Parent }, 0, true);
            float[] components = [rotation.X, rotation.Y, rotation.Z, rotation.W];
            for (int component = 0; component < 4; ++component)
                rig.Check(BitConverter.SingleToUInt32Bits(components[component]) == fixture.Bits[component],
                    $"actual00816870 runner quaternion component={component} parent={fixture.Parent}");
        }
        var nonrandom = RunnerRotation(Frame.Identity with { Rotation = new(.3f, .4f, .5f, .70710677f) }, 0, false);
        float[] nonrandomComponents = [nonrandom.X, nonrandom.Y, nonrandom.Z, nonrandom.W];
        uint[] nonrandomBits = [0x3e99999a, 0x3ecccccd, 0x3effffff, 0x3f3504f3];
        for (int component = 0; component < 4; ++component)
            rig.Check(BitConverter.SingleToUInt32Bits(nonrandomComponents[component]) == nonrandomBits[component],
                $"actual00816870 unrandomized axis/quaternion round trip component={component}");

        var g = rig.Game; g.G_SetupWeaponDef();
        uint weapon = g.G_GetWeaponForFullName("frag_grenade_mp");
        uint root = g.WeaponDefs.Def(weapon).projTrailEffect;
        var graph = T6FxGraph.Capture(g.Database.Memory, root);
        var authored = graph[root].Elements.Single();
        rig.Check(authored.Type == 5, "actual frag trail fixture uses authored trail branch");
        var runtime = new T6FxRuntime(graph, () => 17, (_, _) => throw new InvalidOperationException("Trail fixture must not use sprite position fallback."));
        int id = runtime.Play(root, 0, Frame.Identity);
        var initial = runtime.Update(0);
        rig.Check(initial.Trails.Count == 1 && initial.Trails[0].Rings.Count == 2,
            "source begin-loop creates initial and terminal trail rings");
        float distance = authored.Trail!.SplitDistance * 3;
        runtime.Move(id, Frame.Identity with { Origin = new(distance, 0, 0) });
        var moved = runtime.Update(30);
        // T6FxRuntime.Publication: a publication is valid until the second following Update, so the retention
        // check after the session clear below compares consumer copies taken inside that window.
        var initialRings = initial.Trails[0].Rings.ToArray();
        rig.Check(moved.Trails.Count == 1 && moved.Trails[0].Rings.Count == 4,
            "actual authored trail adds two interior distance splits");
        rig.Check(moved.Trails[0].Rings[^1].Distance == distance,
            "live terminal follows the new effect distance");
        rig.Check(initial.Trails[0].Rings.Count == 2 && initial.Trails[0].Rings[^1].Distance == 0,
            "published old frame owns its rings across runtime mutation");
        var movedRings = moved.Trails[0].Rings.ToArray();
        runtime.Stop(id); runtime.Move(id, Frame.Identity with { Origin = new(distance + 100, 0, 0) });
        var stopped = runtime.Update(31);
        rig.Check(stopped.Trails[0].Rings[^1].Distance == distance,
            "stopped trail retains terminal position while authored rings expire");
        runtime.Clear();
        rig.Check(runtime.ActiveEffects == 0 && runtime.Update(0).Trails.Count == 0,
            "client session reset clears effect ownership and allows new clock origin");
        var emptyFrame = runtime.Update(0);
        var advancedEmptyFrame = runtime.Update(10);
        rig.Check(ReferenceEquals(emptyFrame.Elements, advancedEmptyFrame.Elements) && advancedEmptyFrame.Time == 10,
            "identical immutable output reuse still advances publication time");
        bool backwardsRejected = false;
        try { runtime.Update(9); } catch (InvalidOperationException) { backwardsRejected = true; }
        rig.Check(backwardsRejected, "output reuse still advances simulation rewind gate");
        rig.Check(initialRings.Length == 2 && initialRings[^1].Distance == 0
            && movedRings.Length == 4 && movedRings[^1].Distance == distance,
            "copied trail publications survive scratch reuse and session clear");

        // Explicit authored cross-section, rather than a camera-facing ribbon.
        // Geometry fixtures below are source-derived; native packed vertex and
        // renderer acceptance is still an independent gate.
        var topology = new T6FxGraph.Trail(100, 10, 10,
            [new(new(1, 1), new(1, 0), .25f), new(new(-1, -1), new(0, 1), .75f)], [0, 1]);
        var segment = new T6FxTrailGeometry.Segment(new(10, 20, 30), Vector3.UnitY,
            Vector3.UnitZ, new(2, 3), 0, 1.5f, 0xaabbccdd);
        var ringVertices = T6FxTrailGeometry.Ring(topology, segment);
        rig.Check(ringVertices[0].Position == new Vector3(10, 22, 27) &&
            ringVertices[1].Position == new Vector3(10, 18, 33),
            "authored trail cross-section preserves separate axes and asymmetric XY dimensions");
        rig.Check(ringVertices[0].Normal == Vector3.UnitY && ringVertices[1].Normal == -Vector3.UnitZ,
            "source trail rotation basis retains negative second axis at zero rotation");
        rig.Check(ringVertices[0].UV == new Vector2(1.5f, .25f) && ringVertices[0].Color == 0xaabbccdd,
            "authored ring keeps longitudinal U and individual authored transverse coordinates");
        var mesh = T6FxTrailGeometry.Join(topology, [segment, segment, segment]);
        rig.Check(mesh.Vertices.Length == 6 && mesh.Indices.SequenceEqual(new uint[] { 0, 1, 2, 3, 2, 1, 2, 3, 4, 5, 4, 3 }),
            "authored trail edge pairs expand into retail FX_GenTrail_IndsForSegment triangle quads");
        rig.Check(T6FxTrailGeometry.TextureOffset(topology, 25, 25) == -2.25f,
            "source positive trail scroll subtracts time fraction from first-distance repeat origin");
        rig.Check(T6FxTrailGeometry.TextureOffset(topology with { ScrollTime = -100 }, 25, 25) == - .75f,
            "source negative trail scroll retains signed remainder and inverted fraction");

        // The original effect frame and each element's displaced spawn frame
        // are independently retained for FX_GetOrientation flags0x40/0x80.
        uint gun = g.G_GetWeaponForFullName("mp7_mp");
        uint flash = g.WeaponDefs.Def(gun).viewFlashEffect;
        var flashGraph = T6FxGraph.Capture(g.Database.Memory, flash);
        var leaf = flashGraph.Effects.Values.First(effect => effect.Elements.All(element => element.Type != 12)
            && effect.Elements.Any(element => element.Type == 0));
        Frame sourceFrame = Frame.Identity with { Origin = new(100, 200, 300) };
        var flashRuntime = new T6FxRuntime(flashGraph, () => 17, (frame, _) => frame.SpawnFrame.Origin);
        int flashId = flashRuntime.Play(leaf.Header, 100, sourceFrame);
        var firstBillboard = leaf.Elements.First(element => element.Type == 0);
        var flashFrames = flashRuntime.Update(101 + firstBillboard.Delay.Base + firstBillboard.Delay.Amplitude);
        rig.Check(flashFrames.Elements.Count != 0 && flashFrames.Elements.All(frame => frame.EffectSpawnFrame.Origin == sourceFrame.Origin),
            "element publication retains original effect frame for source orientation evaluator");
        int flashTime = flashFrames.Time; // the pooled publication object is rewritten two Updates later
        var sameFlash = flashRuntime.Update(flashTime);
        rig.Check(ReferenceEquals(flashFrames.Elements, sameFlash.Elements),
            "identical evaluated particle values reuse independently owned immutable publication storage");
        var changedSource = sourceFrame with { Origin = sourceFrame.Origin + Vector3.UnitX };
        flashRuntime.Move(flashId, changedSource);
        var changedFlash = flashRuntime.Update(flashTime);
        rig.Check(!ReferenceEquals(sameFlash.Elements, changedFlash.Elements)
            && changedFlash.Elements.All(frame => frame.CurrentFrame == changedSource),
            "same timestamp with changed owner frame evaluates and publishes new immutable values");
        var savedElements = changedFlash.Elements.ToArray();
        flashRuntime.Update(flashTime + 1);
        rig.Check(changedFlash.Elements.SequenceEqual(savedElements),
            "retained element publication survives one further update");
        flashRuntime.Clear(); flashRuntime.Update(0);

        bool negativeZero = false;
        var signedZeroRuntime = new T6FxRuntime(flashGraph, () => 17, (_, _) =>
            new(BitConverter.Int32BitsToSingle(negativeZero ? int.MinValue : 0), 0, 0));
        signedZeroRuntime.Play(leaf.Header, 100, sourceFrame);
        var positiveZeroFrame = signedZeroRuntime.Update(flashTime);
        negativeZero = true;
        var negativeZeroFrame = signedZeroRuntime.Update(flashTime);
        rig.Check(!ReferenceEquals(positiveZeroFrame.Elements, negativeZeroFrame.Elements)
            && BitConverter.SingleToInt32Bits(positiveZeroFrame.Elements[0].Origin.X) == 0
            && BitConverter.SingleToInt32Bits(negativeZeroFrame.Elements[0].Origin.X) == int.MinValue,
            "immutable output reuse preserves changed signed-zero particle bits");

        // Position callbacks can publish another effect. Only the effect set
        // captured at update entry is simulated in this update.
        T6FxRuntime callbackRuntime = null!;
        int callbackChild = 0;
        callbackRuntime = new(flashGraph, () => 17, (frame, now) =>
        {
            if (callbackChild == 0) callbackChild = callbackRuntime.Play(leaf.Header, now, sourceFrame);
            return frame.SpawnFrame.Origin;
        });
        callbackRuntime.Play(leaf.Header, 100, sourceFrame);
        var callbackFirst = callbackRuntime.Update(flashTime);
        rig.Check(callbackChild != 0 && callbackFirst.Elements.All(frame => frame.Effect != callbackChild),
            "callback-created effect stays outside iteration-start simulation set");
        var callbackNext = callbackRuntime.Update(flashTime + 1 + firstBillboard.Delay.Base + firstBillboard.Delay.Amplitude);
        rig.Check(callbackNext.Elements.Any(frame => frame.Effect == callbackChild),
            "callback-created effect is simulated on a subsequent update");

        T6FxRuntime nestedRuntime = null!;
        T6FxRuntime.Publication? nestedPublication = null;
        bool nested = false;
        nestedRuntime = new(flashGraph, () => 17, (frame, now) =>
        {
            if (!nested) { nested = true; nestedPublication = nestedRuntime.Update(now); }
            return frame.SpawnFrame.Origin;
        });
        nestedRuntime.Play(leaf.Header, 100, sourceFrame);
        var outerPublication = nestedRuntime.Update(flashTime);
        rig.Check(nestedPublication is { Elements.Count: > 0 } && outerPublication.Elements.Count == nestedPublication.Elements.Count,
            "reentrant update borrows separate iteration and publication scratch");
        // Nested and outer publications are both live; only the latest survives one further Update.
        var savedOuter = outerPublication.Elements.ToArray();
        nestedRuntime.Update(flashTime + 1);
        rig.Check(outerPublication.Elements.SequenceEqual(savedOuter),
            "reentrant publication remains unchanged across one further update after both workspaces are reused");

        // FX_ProcessEmitting (0055f1df..0055f5de): distance/residual emission and final-frame truncation.
        var emitStorage = (Dictionary<uint, T6FxGraph.Effect>)flashGraph.Effects;
        var emitChildElem = firstBillboard with { Index = 0, Type = 0, Spawn = new(1, 0), Delay = default,
            Life = new(500, 0), SpawnOrigin = [default, default, default], OnImpact = 0, OnDeath = 0, Emitted = 0, Attached = 0, SpawnSound = "", Flags = 0 };
        const uint emitChildHeader = 0x77001u, emitParentHeader = 0x77002u, decalParentHeader = 0x77003u;
        emitStorage[emitChildHeader] = leaf with { Header = emitChildHeader, LoopingCount = 0, OneShotCount = 1,
            EmissionCount = 0, LoopingLife = 0, Elements = [emitChildElem] };
        var emitParentElem = emitChildElem with { Life = new(100, 0), Emitted = emitChildHeader,
            EmitDistance = new(10f, 0f), EmitVariance = default };
        emitStorage[emitParentHeader] = leaf with { Header = emitParentHeader, LoopingCount = 0, OneShotCount = 1,
            EmissionCount = 0, LoopingLife = 0, Elements = [emitParentElem] };
        Vector3 emitPos = Vector3.Zero;
        var emitRuntime = new T6FxRuntime(flashGraph, () => 0, (_, _) => emitPos);
        emitRuntime.Play(emitParentHeader, 0, Frame.Identity);
        emitPos = new(25f, 0, 0);
        emitRuntime.Update(50);
        rig.Check(emitRuntime.ActiveEffects == 3, "FX_ProcessEmitting spawns 2 child effects across 25 units at emitDist 10 and retains 5-unit residual");
        emitPos = new(35f, 0, 0);
        emitRuntime.Update(120);
        rig.Check(emitRuntime.ActiveEffects >= 4, "FX_ProcessEmitting truncates final update to elemEnd and emits along remaining path before removal");

        // Type11 decal (FX_SpawnElem fx_system.cpp:1816): fires SpawnMark once and allocates no FxElem.
        var decalElem = emitChildElem with { Type = 11, AssetVisuals = [0x1111u, 0x2222u] };
        emitStorage[decalParentHeader] = leaf with { Header = decalParentHeader, LoopingCount = 0, OneShotCount = 1,
            EmissionCount = 0, LoopingLife = 0, Elements = [decalElem] };
        var marks = new List<T6FxMarkProducer.Request>();
        var decalRuntime = new T6FxRuntime(flashGraph, () => 0, (f, _) => f.SpawnFrame.Origin) { SpawnMark = marks.Add };
        decalRuntime.Play(decalParentHeader, 0, Frame.Identity);
        var decalPub = decalRuntime.Update(10);
        rig.Check(marks.Count == 1 && marks[0].WorldMaterial == 0x2222u && marks[0].ModelMaterial == 0x1111u && decalPub.Elements.Count == 0,
            "Type11 decal invokes SpawnMark once at spawn without allocating a particle element");
    }
}
