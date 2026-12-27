using System.Numerics;
using static T6.Game.T6FxEvaluation;
using static T6.Game.T6FxScheduling;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("authored-fx-motion")]
    static void CheckAuthoredFxMotion(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        game.G_SetupWeaponDef();
        uint weapon = game.G_GetWeaponForFullName("mp7_mp");
        var graph = T6FxGraph.Capture(game.Database.Memory, game.WeaponDefs.Def(weapon).viewFlashEffect);
        var effect = graph.Effects.Values.First(e => e.Elements.Any(v => v.Type == 0));
        var authored = effect.Elements.First(v => v.Type == 0);
        var ranges = new FloatRange[] { new(1, 0), new(2, 0), new(3, 0) };
        var definition = authored with { Flags = 0x40, SpawnOrigin = ranges, OffsetRadius = default,
            OffsetHeight = default, Velocities = [default, default], VelocityIntervals = 1 };
        Frame original = Frame.Identity with { Origin = new(10, 20, 30) };
        Frame emitted = Frame.Identity with { Origin = new(100, 200, 300) };
        rig.Check(T6FxMotion.InitialLocal(definition, original, emitted, 0) == new Vector3(1, 2, 3),
            "effect-relative local initialization uses original effect frame");
        rig.Check(T6FxMotion.InitialLocal(definition with { Flags = 0 }, original, emitted, 0) == new Vector3(101, 202, 303),
            "world-relative local storage retains the emission position");
        rig.Check(T6FxMotion.InitialLocal(definition with { Flags = 0x80 }, original, emitted, 0) == new Vector3(1, 2, 3),
            "moving-relative storage is local to the original emission frame");
        rig.Check(T6FxMotion.InitialLocal(definition with { Flags = 0xc0 }, original, emitted, 0) == Vector3.Zero,
            "radial frame initialization does not duplicate its authored offset");
        rig.Check(T6FxMotion.Orientation(definition, original, emitted, 0).Transform(new(1, 2, 3)) == new Vector3(11, 22, 33),
            "effect-relative orientation stays attached to original frame");
        rig.Check(T6FxMotion.Orientation(definition with { Flags = 0x80 }, original, emitted, 0).Transform(new(1, 2, 3)) == new Vector3(101, 202, 303),
            "moving-relative orientation follows the current frame");
        var radial = T6FxMotion.Orientation(definition with { Flags = 0x100 }, original, emitted, 0);
        rig.Check(radial.Origin == new Vector3(101, 202, 303) && radial.Forward == Vector3.UnitX,
            "zero radial offset uses source fallback axis while preserving spawn translation");
        rig.Check(radial.Right == -Vector3.UnitZ && radial.Up == Vector3.UnitY,
            "actual0040f660 radial reference axis switches from parallel forward to frame right");
        foreach (var fixture in new (uint Flags, Vector3 Origin)[]
        { (0, Vector3.Zero), (0x40, new(10, 20, 30)), (0x80, new(100, 200, 300)),
          (0xc0, new(11, 22, 33)), (0x100, new(101, 202, 303)) })
            rig.Check(T6FxMotion.Orientation(definition with { Flags = fixture.Flags }, original, emitted, 0).Origin == fixture.Origin,
                $"actual0040f660 immutable source frame origin flags={fixture.Flags:x}");
        foreach (uint mode in new uint[] { 0xc0, 0x100 })
        foreach (int seed in new[] { 0, 17, 255 })
        {
            var radialDefinition = definition with { Flags = mode, OffsetRadius = new(3, 2), OffsetHeight = new(5, 4) };
            Frame relativeFrame = mode == 0xc0 ? original : emitted;
            var authoredOrigin = new Vector3(
                radialDefinition.SpawnOrigin[0].Sample(T6FxRandom.Float(seed + 6)),
                radialDefinition.SpawnOrigin[1].Sample(T6FxRandom.Float(seed + 7)),
                radialDefinition.SpawnOrigin[2].Sample(T6FxRandom.Float(seed + 8)));
            var sourceOffset = SpawnOrigin(radialDefinition with { SpawnOrigin = [default, default, default] },
                relativeFrame with { Origin = Vector3.Zero }, seed);
            var cached = T6FxMotion.Orientation(radialDefinition, original, emitted, seed);
            rig.Check(cached.Origin == relativeFrame.Origin + authoredOrigin + sourceOffset
                && T6FxMotion.Orientation(radialDefinition, original, emitted, seed) == cached,
                $"cached radial definition preserves source evaluator input and repeated result mode={mode:x} seed={seed}");
        }
        var local = new Vector3(1, 2, 3);
        var orient = new Orientation(new(10, 20, 30), Vector3.UnitY, -Vector3.UnitX, Vector3.UnitZ);
        rig.Check(T6FxMotion.ToLocal(orient, orient.Transform(local)) == local,
            "local storage roundtrip preserves source row axis convention");
        // Real authored graph, with its source sample tables and delayed births.
        var motion = new T6FxMotion(graph);
        var runtime = new T6FxRuntime(graph, () => 17, motion.Position);
        runtime.Play(effect.Header, 100, original);
        var first = runtime.Update(101);
        rig.Check(first.Elements.All(f => f.PlayedFrame == original),
            "immutable element publication retains emission frame separately from displaced origin");
        int probeTime = 101 + authored.Delay.Base + authored.Delay.Amplitude;
        var allocationFrame = runtime.Update(probeTime).Elements.First(frame =>
            (graph[frame.Header].Elements[frame.Definition].Flags & 0x200) == 0);
        const int repetitions = 4096;
        for (int i = 0; i < repetitions; ++i) motion.Position(allocationFrame, probeTime);
        long before = System.GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < repetitions; ++i) motion.Position(allocationFrame, probeTime);
        long positionBytes = System.GC.GetAllocatedBytesForCurrentThread() - before;
        rig.Check(positionBytes == 0,
            $"warmed noncolliding particle evaluation has no captured-frame allocation ({positionBytes} bytes)");

        // Invoke the production collision branch with source-derived arithmetic
        // and a forced trace. This checks callback identity/order under reentry;
        // the native collision-world acceptance remains a separate gate.
        var collisionMethod = typeof(T6FxMotion).GetMethod("CollidingPosition",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var collisionDefinition = authored with { Flags = 0x600, OnImpact = 12345,
            Velocities = [default, default], VelocityIntervals = 1, Gravity = default };
        var outerFrame = allocationFrame with { Effect = 1001, Begin = 1000, Life = 1000 };
        var innerFrame = outerFrame with { Effect = 1002, Sequence = 77, Begin = 1001 };
        var callbackFrames = new List<T6FxRuntime.ElementFrame>();
        var callbackOrder = new List<string>();
        motion.TraceSource = _ => { callbackOrder.Add("trace"); return new(.25f, Vector3.UnitZ, false, false); };
        motion.Impact = (frame, impact) =>
        {
            callbackFrames.Add(frame); callbackOrder.Add($"impact:{frame.Effect}");
            if (frame.Effect == outerFrame.Effect)
                collisionMethod.Invoke(motion, [collisionDefinition, new T6FxCollision.State(Vector3.Zero, 1001),
                    Orientation.Identity, innerFrame, 1051]);
        };
        collisionMethod.Invoke(motion, [collisionDefinition, new T6FxCollision.State(Vector3.Zero, 1000),
            Orientation.Identity, outerFrame, 1050]);
        rig.Check(callbackFrames.SequenceEqual(new[] { outerFrame, innerFrame })
            && callbackOrder.SequenceEqual(new[] { "trace", "impact:1001", "trace", "impact:1002" }),
            "collision helper preserves complete outer/inner particle identity and synchronous trace-impact order");
        runtime.Clear(); motion.Clear();
        rig.Check(runtime.Update(0).Elements.Count == 0, "session reset releases motion and effect ownership");
    }
}
