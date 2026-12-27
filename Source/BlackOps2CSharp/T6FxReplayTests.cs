using System.Numerics;
using static T6.Game.T6FxEvaluation;
using static T6.Game.T6FxScheduling;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("authored-fx-rewind")]
    static void CheckAuthoredFxRewind(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game; game.G_SetupWeaponDef();
        uint frag = game.WeaponDefs.Def(game.G_GetWeaponForFullName("frag_grenade_mp")).projTrailEffect;
        uint flash = game.WeaponDefs.Def(game.G_GetWeaponForFullName("mp7_mp")).viewFlashEffect;
        var graph = T6FxGraph.Capture(game.Database.Memory, frag, flash);
        int randomCalls = 0;
        var runtime = new T6FxRuntime(graph, () => { ++randomCalls; return 17; }, (frame, _) => frame.SpawnFrame.Origin);
        int root = runtime.Play(frag, 0, Frame.Identity);
        int equalBegin = runtime.Play(frag, 50, Frame.Identity);
        int excluded = runtime.Play(frag, 0, Frame.Identity, rewindExcluded: true);
        int child = runtime.Play(frag, 0, Frame.Identity, owner: root);
        runtime.ReleaseCallerReference(child);
        int terminal = runtime.Play(frag, 0, Frame.Identity);
        runtime.FreeAttachedEffect(terminal);
        bool available = true;
        object boltOwner = new();
        runtime.ResolveBolt = (_, _) => new(available, 0, Frame.Identity);
        int bolt = runtime.PlayBolted(frag, 0, new(new(17, 12, 0x3ff), Frame.Identity, 0, boltOwner));
        runtime.Move(root, Frame.Identity with { Origin = new(graph[frag].Elements[0].Trail!.SplitDistance * 3, 0, 0) });
        var old = runtime.Update(100);
        var original = runtime.InspectReplay(root)!.Value;
        // Publications are pooled (valid across one further Update only): keep a copy.
        var oldRings = old.Trails.First(trail => trail.Effect == root).Rings.ToArray();
        int oldRandomCalls = randomCalls;
        rig.Check(!runtime.RewindTo(100) && !runtime.RewindTo(120) && runtime.InspectReplay(root) == original,
            "paired native rewind current/future time is a complete no-op");
        available = false;
        rig.Check(runtime.RewindTo(50), "authored backwards rewind admits source kill/restart pass");
        var replay = runtime.InspectReplay(root)!.Value;
        rig.Check(replay.Id == original.Id && replay.Seed == original.Seed && replay.Begin == original.Begin &&
            replay.Last == replay.Begin && replay.Spawn == original.Spawn && replay.Current == original.Current &&
            replay.Previous == original.Previous && replay.Distance == original.Distance && randomCalls == oldRandomCalls,
            "rewind preserves original effect identity seed frames distance and random stream");
        rig.Check(replay.Emitting == (graph[frag].LoopingLife != 0) && replay.Rings > 0,
            "paired native looping-life ref restarts original authored trail rings");
        rig.Check(runtime.InspectReplay(equalBegin) is { } equal && equal.Rings == 0 && !equal.Emitting,
            "paired native begin equal target retains caller container without restart");
        rig.Check(runtime.InspectReplay(excluded) is { } skip && skip.Excluded && skip.Rings == 0 && !skip.Emitting,
            "actual spawn exclusion flag prevents restart without deleting live caller reference");
        rig.Check(runtime.InspectReplay(child) is null && runtime.InspectReplay(bolt) is null,
            "unreferenced owned child and retired bolted owner cannot survive rewind GC");
        rig.Check(runtime.InspectReplay(terminal) is null,
            "source terminal attached root releases its caller and retires after rings are killed without restart");
        var rewound = runtime.Update(50);
        rig.Check(old.Trails.First(trail => trail.Effect == root).Rings.SequenceEqual(oldRings) &&
            rewound.Trails.Any(trail => trail.Effect == root),
            "previous publication survives real authored full rewind and one re-publication");
        int released = runtime.Play(frag, 50, Frame.Identity);
        runtime.ThroughWithEffect(released);
        var through = runtime.InspectReplay(released)!.Value;
        rig.Check(through.CallerReleased && through.Excluded && !through.Terminal && !through.Emitting && through.Rings > 0 &&
            !runtime.ReleaseCallerReference(released),
            "authentic Through marks looping exclusion releases caller once and preserves extant rings without terminal4000");
        runtime.Kill(released);
        rig.Check(runtime.InspectReplay(released) is null,
            "Through-owned transient container retires when its final authored rings are killed");

        // Real particle graph plus persistent motion, compared with an independent
        // original-time runtime. Same root identity and seed, no replay randomization.
        var leaf = graph.Effects.Values.First(effect => effect.Elements.Any(element =>
            element.Type == 0 && element.Life.Base > 20 && (element.Flags & 0x200) == 0));
        var particle = leaf.Elements.First(element => element.Type == 0 && element.Life.Base > 20 && (element.Flags & 0x200) == 0);
        ushort seed = EffectSeed(100, false, 17);
        int born = Begin(seed, 0, 100, particle.Delay);
        int life = Life(Seed(seed, 0, born), particle.Life);
        int target = Math.Max(101, born + Math.Max(1, life / 4));
        int later = Math.Max(target + 1, born + Math.Max(2, life / 2));
        var motion = new T6FxMotion(graph);
        var replayRuntime = new T6FxRuntime(graph, () => 17, motion.Position)
            { ResetMotionForRewind = motion.ResetEffects };
        var baselineMotion = new T6FxMotion(graph);
        var baseline = new T6FxRuntime(graph, () => 17, baselineMotion.Position);
        int particleRoot = replayRuntime.Play(leaf.Header, 100, Frame.Identity);
        baseline.Play(leaf.Header, 100, Frame.Identity);
        var before = replayRuntime.Update(later);
        rig.Check(before.Elements.Count > 0, "captured authored replay fixture contains actual live particles");
        replayRuntime.RewindTo(target);
        var after = replayRuntime.Update(target);
        var expected = baseline.Update(target);
        rig.Check(after.Elements.Count > 0 && after.Elements.SequenceEqual(expected.Elements) &&
            replayRuntime.InspectReplay(particleRoot)!.Value.Id == particleRoot,
            "full authored particle replay resets motion and matches independent original-time publication");
        var missing = new T6FxRuntime(graph, () => 17, (frame, _) => frame.SpawnFrame.Origin);
        int missingRoot = missing.Play(leaf.Header, 100, Frame.Identity);
        missing.Update(later);
        var unchanged = missing.InspectReplay(missingRoot);
        bool rejected = false;
        try { missing.RewindTo(target); } catch (InvalidOperationException) { rejected = true; }
        rig.Check(rejected && missing.InspectReplay(missingRoot) == unchanged,
            "absent particle replay authority rejects before mutating live state");
    }
}
