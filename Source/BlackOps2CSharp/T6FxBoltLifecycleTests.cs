using System.Numerics;
using static T6.Game.T6FxScheduling;
using static T6.Game.T6FxBoltLifecycle;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("authored-fx-bolt")]
    static void CheckAuthoredFxBolt(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game; game.G_SetupWeaponDef();
        uint frag = game.WeaponDefs.Def(game.G_GetWeaponForFullName("frag_grenade_mp")).projTrailEffect;
        uint flash = game.WeaponDefs.Def(game.G_GetWeaponForFullName("mp7_mp")).viewFlashEffect;
        var graph = T6FxGraph.Capture(game.Database.Memory, frag, flash);
        var trail = graph[frag];
        var leaf = graph.Effects.Values.First(effect => CanKillImmediate(effect)
            && effect.Elements.Any(element => element.Type == 0));
        var element = leaf.Elements.First(element => element.Type == 0);
        var simple = leaf with { LoopingCount = 0, OneShotCount = 1, EmissionCount = 0,
            Elements = [element with { Type = 0, Flags = 0 }] };
        rig.Check(CanKillImmediate(simple) && !NeedsUpdate(simple), "plain one-shot has immediate-kill admission and root following");
        rig.Check(!CanKillImmediate(simple with { EmissionCount = 1 }), "native00818b10 emission count prevents immediate kill");
        rig.Check(!CanKillImmediate(simple with { Elements = [element with { Type = 5 }] }), "native00818b10 trail prevents immediate kill");
        rig.Check(CanKillImmediate(simple with { Elements = [element, element with { Type = 5 }] }), "native00818b10 scan excludes entries outside loops plus shots");
        foreach (uint flags in new uint[] { 0, 0x40, 0x80, 0xc0, 0x100, 0x180 })
            rig.Check(NeedsUpdate(simple with { Elements = [element with { Type = 0, Flags = flags }] }) == (flags == 0x80),
                $"source0055a620 exact orientation mask flags={flags:x}");
        rig.Check(NeedsUpdate(simple with { Elements = [element with { Type = 5, Flags = 0 }] }), "trail always needs bone updates");
        object owner = new();
        var bolt = new Binding(new(17, 12, 0x3ff), Frame.Identity with { Origin = new(1, 2, 3) }, 0, owner);
        var rotatedBone = new Frame(new(10, 20, 30), new(0, 0, .70710677f, .70710677f));
        var composed = Compose(bolt.Offset, rotatedBone);
        rig.Check(Vector3.Distance(composed.Origin, new(8, 21, 33)) < .00001f,
            "native00818c00 orientation composition preserves authored local offset");
        rig.Check(Evaluate(simple, bolt, new(true, 0, rotatedBone)) == Outcome.Follow, "available same-temporal DObj follows");
        rig.Check(Evaluate(simple, bolt, new(false, 0, rotatedBone)) == Outcome.KillAndDetach, "native00818c00 missing plain DObj kills");
        rig.Check(Evaluate(trail, bolt, new(false, 0, rotatedBone)) == Outcome.StopAndDetach, "native00818c00 missing trail DObj stops and detaches");
        rig.Check(Evaluate(simple, bolt, new(true, 1, rotatedBone)) == Outcome.KillAndDetach, "native00818c00 teleport change kills eligible effect");
        rig.Check(Evaluate(simple with { Flags = 0x800 }, bolt, new(true, 1, rotatedBone)) == Outcome.Follow,
            "native00818c00 authored flag800 ignores teleport change independently of caller release");
        rig.Check(TemporalBit(simple, 0x700, 1) == 0 && TemporalBit(simple, 17, 3) == 1,
            "view DObj ignores teleport while world DObj retains only source temporal bit");

        bool available = true; int temporal = 0; int poseCalls = 0;
        Frame bone = Frame.Identity with { Origin = new(100, 200, 300) };
        var runtime = new T6FxRuntime(graph, () => 17, (frame, _) => frame.SpawnFrame.Origin);
        runtime.ResolveBolt = (captured, _) =>
        {
            ++poseCalls;
            rig.Check(ReferenceEquals(captured.OwnerIdentity, owner), "resolver retains captured owner generation identity");
            return new(available, temporal, bone);
        };
        int id = runtime.PlayBolted(leaf.Header, 100, bolt);
        var initial = runtime.Inspect(id)!.Value;
        rig.Check(initial.CallerReleased && initial.Emitting == (leaf.LoopingLife != 0) && !runtime.ReleaseCallerReference(id),
            "source caller reference releases exactly once without stopping emission");
        rig.Check(initial.Current.Origin == new Vector3(101, 202, 303), "bolted initial frame uses actual authored muzzle plus offset");
        rig.Check(initial.Bolt.Bone == (NeedsUpdate(leaf) ? 12 : 0x1ff), "source spawn chooses bone or root after initial muzzle evaluation");
        bone = bone with { Origin = new(400, 500, 600) };
        runtime.Update(100);
        rig.Check(runtime.Inspect(id)!.Value.Current.Origin == new Vector3(401, 502, 603), "actual current bone updates effect frame");
        available = false;
        var killed = runtime.Update(101);
        rig.Check(runtime.Inspect(id) is null && killed.Elements.All(frame => frame.Effect != id),
            "missing plain bolt kills immediately and cannot publish stale geometry");

        available = true; temporal = 0;
        int trailId = runtime.PlayBolted(frag, 200, bolt);
        runtime.Update(200);
        var last = runtime.Inspect(trailId)!.Value.Current;
        temporal = 1;
        var stopped = runtime.Update(201);
        var detached = runtime.Inspect(trailId)!.Value;
        rig.Check(!detached.Emitting && detached.Detached && detached.Bolt == Bolt.None && detached.Current == last,
            "teleported trail stops emission, detaches and retains its last valid frame");
        rig.Check(stopped.Trails.Count != 0, "source Stop retains already spawned authored trail rings");
        int calls = poseCalls;
        runtime.Update(202);
        rig.Check(poseCalls == calls, "detached effect never queries retired DObj again");
        runtime.Kill(trailId);
        rig.Check(runtime.Inspect(trailId) is null && runtime.Update(203).Trails.Count == 0, "Kill clears extant trail rings immediately");

        available = false;
        rig.Check(runtime.PlayBolted(leaf.Header, 300, bolt) == 0, "unavailable initial DObj produces no fabricated effect");
        runtime.Clear();
        int parent = runtime.Play(frag, 0, Frame.Identity);
        int child = runtime.Play(frag, 0, Frame.Identity, owner: parent);
        int grandchild = runtime.Play(frag, 0, Frame.Identity, owner: child);
        runtime.Stop(parent);
        rig.Check(new[] { parent, child, grandchild }.All(handle => !runtime.Inspect(handle)!.Value.Emitting),
            "source Stop recursively stops owned descendants");
        runtime.Kill(parent);
        rig.Check(new[] { parent, child, grandchild }.All(handle => runtime.Inspect(handle) is { } retained && !retained.Emitting),
            "source Kill removes elements and emission while retaining unreleased caller references");
        runtime.ReleaseCallerReference(grandchild); runtime.ReleaseCallerReference(child); runtime.ReleaseCallerReference(parent);
        runtime.Update(0);
        rig.Check(new[] { parent, child, grandchild }.All(handle => runtime.Inspect(handle) is not null),
            "source descendant references keep the released owner chain alive while nested elements remain");
        runtime.Kill(grandchild);
        rig.Check(new[] { parent, child, grandchild }.All(handle => runtime.Inspect(handle) is null),
            "source GC retires the released owner chain after its last descendant elements are killed");
        runtime.Clear();
        rig.Check(runtime.ActiveEffects == 0 && runtime.Update(0).Elements.Count == 0, "session clear removes bolt bindings and resets clock");

        // Use an actual captured runner definition. Source deferred children
        // receive identity boneOffset, and bone1ff selects mark-only ownership.
        available = true; temporal = 0;
        var runner = graph.Effects.Values.First(effect => effect.Elements.Any(e => e.Type == 12));
        int runnerId = runtime.PlayBolted(runner.Header, 0, bolt);
        runtime.Update(0);
        var runnerChild = runtime.Inspect(runnerId + 1)!.Value;
        bool markOnly = !NeedsUpdate(runner);
        rig.Check(runnerChild.Bolt.DObj == (markOnly ? 0x7ff : 17)
            && runnerChild.Bolt.Bone == (markOnly ? 0x1ff : 12), "source runner inherits real bone or root mark-only branch");
        rig.Check(runnerChild.CallerReleased && runtime.Inspect(runnerId) is not null,
            "deferred runner releases caller reference while retaining owner lifetime");
        var childInitial = runnerChild.Current;
        bone = bone with { Origin = new(700, 800, 900) };
        runtime.Update(0);
        rig.Check(runtime.Inspect(runnerId + 1)!.Value.Current == (markOnly ? childInitial : Compose(Frame.Identity, bone)),
            "source deferred runner uses identity bone offset; mark-only runner retains authored initial frame");
        runtime.Clear();
        runtime.ResolveBolt = null;
        bool rejected = false;
        try { runtime.PlayBolted(leaf.Header, 0, bolt); }
        catch (InvalidOperationException) { rejected = true; }
        rig.Check(rejected && runtime.ActiveEffects == 0, "absent pose provider explicitly rejects bolted play");
    }
}
