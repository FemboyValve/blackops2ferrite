using System.Numerics;
using static T6.Game.T6FxScheduling;
using static T6.Game.T6FxBoltLifecycle;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("authored-fx-dynent-bolt")]
    static void DynEntBolts(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game; game.G_SetupWeaponDef();
        uint frag = game.WeaponDefs.Def(game.G_GetWeaponForFullName("frag_grenade_mp")).projTrailEffect;
        uint flash = game.WeaponDefs.Def(game.G_GetWeaponForFullName("mp7_mp")).viewFlashEffect;
        var graph = T6FxGraph.Capture(game.Database.Memory, frag, flash);
        var following = graph[frag];
        rig.Check(NeedsUpdate(following), "authored source trail requires mode2 body pose updates");
        var staticDefinition = graph.Effects.Values.First(effect => !NeedsUpdate(effect) &&
            effect.Elements.Any(element => element.Type == 0));
        var runnerGraph = T6FxGraph.Capture(game.Database.Memory,
            game.Database.AssetsOfType(T6.Content.Loader.XAssetType.Fx).Select(asset => asset.Header).ToArray());
        var runner = runnerGraph.Effects.Values.First(effect => NeedsUpdate(effect) &&
            effect.Elements.Take(effect.LoopingCount + effect.OneShotCount).Any(element => element.Type == 12));
        object original = new();
        object current = original;
        bool available = true;
        int calls = 0;
        Frame body = new(new(13, 17, 19), new(0, 0, .70710677f, .70710677f));
        var runtime = new T6FxRuntime(graph, () => 17, (frame, _) => frame.SpawnFrame.Origin)
        {
            ResetMotionForRewind = _ => { },
            ResolveBolt = (binding, _) =>
            {
                ++calls;
                rig.Check(binding.AttachmentKind == Kind.DynEnt && binding.Bolt.DObj == 0x7ff,
                    "resolver receives source mode2 rather than a player/viewmodel DObj");
                return new(available && ReferenceEquals(binding.OwnerIdentity, current), 1, body);
            }
        };
        var binding = Binding.DynEnt(0x1234, original);
        rig.Check(binding.Bolt.Bone == 0x1234, "absolute DynEnt id retains all16bits rather than nine-bit bone truncation");
        int id = runtime.PlayBolted(frag, 0, binding);
        rig.Check(runtime.Inspect(id) is { } initial && initial.Current == body && initial.CallerReleased,
            "mode2 starts at exact body frame and releases source caller reference");
        body = body with { Origin = new(23, 29, 31) };
        runtime.Update(0);
        rig.Check(runtime.Inspect(id)!.Value.Current == body, "mode2 copies body frame directly and ignores DObj temporalbit");
        rig.Check(Evaluate(following, binding, new(false, 0, body)) == Outcome.KillAndDetach,
            "invalid DynEnt always kills, including a trail that ordinary DObj policy would stop");
        current = new();
        runtime.Update(1);
        rig.Check(runtime.Inspect(id) is null, "reused absolute slot cannot bind an effect to a different body incarnation");

        current = original;
        id = runtime.PlayBolted(staticDefinition.Header, 10, binding);
        int afterSpawn = calls;
        var staticFrame = runtime.Inspect(id)!.Value.Current;
        runtime.Update(10);
        rig.Check(calls == afterSpawn && runtime.Inspect(id)!.Value.Bolt == Bolt.None,
            "nonfollowing definition emits source sentinel and retains no body-follow query");
        rig.Check(runtime.Inspect(id)!.Value.Current == staticFrame, "nonfollowing effect retains its actual spawn frame");
        runtime.Clear();
        id = runtime.PlayBolted(frag, 0, Binding.DynEnt(0x1ff, original));
        afterSpawn = calls;
        runtime.Update(0);
        rig.Check(calls == afterSpawn && runtime.Inspect(id)!.Value.Bolt == Bolt.None,
            "actual absolute-id511 aliases FX_SpawnEffect's unbolted sentinel");

        runtime.Clear();
        id = runtime.PlayBolted(frag, 0, binding);
        runtime.Update(20);
        afterSpawn = calls;
        available = false;
        rig.Check(runtime.RewindTo(10), "source DynEnt root participates in genuine backward rewind");
        rig.Check(calls == afterSpawn && runtime.Inspect(id) is not null,
            "rewind admission tests only DObj mode1 validity, retaining mode2 root until its update");
        runtime.Update(10);
        rig.Check(runtime.Inspect(id) is null, "post-rewind real update kills retired mode2 owner");

        runtime.Clear(); available = true;
        var runnerRuntime = new T6FxRuntime(runnerGraph, () => 17, (frame, _) => frame.SpawnFrame.Origin)
        { ResolveBolt = (_, _) => new(available, 0, body) };
        id = runnerRuntime.PlayBolted(runner.Header, 0, binding);
        runnerRuntime.Update(0);
        rig.Check(runnerRuntime.Inspect(id + 1) is { } child && child.Bolt == Bolt.None && child.CallerReleased,
            "FX_SpawnRunner deliberately drops DynEnt mode2 and releases its child caller reference");
        available = false;
        rig.Check(runtime.PlayBolted(frag, 30, binding) == 0, "missing initial body cannot manufacture a source bolt");
        runtime.Clear();
        runnerRuntime.Clear();
    }
}
