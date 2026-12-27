using System.Numerics;
using T6.Content;
using T6.Content.Loader;
using static T6.Game.T6FxEvaluation;
using static T6.Game.T6FxScheduling;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("authored-fx-model")]
    static void CheckAuthoredFxModel(T6HudRig rig)
    {
        var failing = new FxReleaseFault { FailOnce = true };
        var independent = new FxReleaseFault();
        var retainedResources = new Dictionary<int, FxReleaseFault> { [17] = failing, [18] = independent };
        var errors = T6FxModelScene.Release(retainedResources, resource => resource.Dispose());
        rig.Check(errors.Count == 1 && retainedResources.Count == 1 && retainedResources.ContainsKey(17) &&
            failing.Releases == 0 && independent.Releases == 1,
            "model retirement retains a failed capability while releasing independent resources");
        errors = T6FxModelScene.Release(retainedResources, resource => resource.Dispose());
        rig.Check(errors.Count == 0 && retainedResources.Count == 0 && failing.Releases == 1 && independent.Releases == 1,
            "model retirement retries only retained owners without duplicate successful release");
        using var isolation = rig.Isolate();
        var game = rig.Game; game.G_SetupWeaponDef();
        uint weapon = game.G_GetWeaponForFullName("mp7_mp");
        var graph = T6FxGraph.Capture(game.Database.Memory, game.WeaponDefs.Def(weapon).viewShellEjectEffect);
        var original = graph.Effects.Values.First(effect => effect.Elements.Any(element => element.Type == 7));
        var authored = original.Elements.First(element => element.Type == 7);
        FloatRange[] angles = [new(.1f, .4f), new(-.2f, .5f), new(.3f, -.6f)];
        FloatRange[] velocity = [new(.001f, .0004f), new(-.002f, .0005f), new(.003f, -.0006f)];
        // Captured from unchanged0080e1e0, real643c60 radians and005de290.
        var fixtures = new (int Seed, int RestFraction, int Elapsed, float Scale, uint Flags, ushort EffectFlags,
            bool Infrared, int Count, int Index, Vector4 Quaternion, float ExpectedScale)[]
        {
            (0,255,250,2,0,0,false,1,0,new(.35735136f,.30705878f,-.20058331f,.8589419f),2.5f),
            (31,32,100,2,0,0,false,3,1,new(.1524943f,.16939361f,-.087271124f,.9697603f),2.2f),
            (31,32,300,2,0,0,false,3,1,new(.36091268f,.17835826f,-.26109424f,.8773597f),2.6f),
            (31,32,600,2,0,0,false,3,1,new(.39570573f,.17308588f,-.29111701f,.85364455f),3.2f),
            (200,0,300,2,0x1000,0,false,1,0,new(.17631884f,.3021115f,-.061229892f,.93482155f),2.6f),
            (200,0,600,2,0x21000,2,true,3,0,new(.17631884f,.3021115f,-.061229892f,.93482155f),3.2f),
            (0,255,250,0,0,0,false,1,0,default,0),
            (0,255,250,-2,0,0,false,1,0,new(.35735136f,.30705878f,-.20058331f,.8589419f),-2.5f)
        };
        foreach (var fixture in fixtures)
        {
            var definition = authored with
            {
                Flags = fixture.Flags, AngularVelocity = velocity, SpawnAngles = angles,
                VisualIntervals = 1, InitialRotation = default,
                Visuals = [new(new(0xff112233,0,0,Vector2.One,fixture.Scale),default),
                    new(new(0x01020304,0,0,Vector2.One,fixture.Scale*2),default)],
                AssetVisuals = fixture.Count == 1 ? [0x123450] : [0x123450,0x123460,0x123470]
            };
            var frame = new T6FxRuntime.ElementFrame(1,original.Header,definition.Index,0,0,1000,
                fixture.Seed,Frame.Identity,Frame.Identity,Frame.Identity,new(1,2,3));
            var result = T6FxModelScene.Evaluate(original with { Flags = fixture.EffectFlags }, definition,
                frame,fixture.Elapsed,fixture.RestFraction,fixture.Infrared);
            if (fixture.Scale == 0)
            { rig.Check(result is null,"actual0080e1e0 zero scale skips model publication"); continue; }
            var placement = result!.Value;
            Quaternion q = placement.Pose.Rotation;
            for (int lane = 0; lane < 4; ++lane)
                rig.Check(MathF.Abs(new Vector4(q.X,q.Y,q.Z,q.W)[lane]-fixture.Quaternion[lane]) < 2e-7f,
                    $"actual0080e1e0 radians/at-rest quaternion seed={fixture.Seed} elapsed={fixture.Elapsed} lane={lane}");
            rig.Check(placement.Pose.Origin == new Vector3(1,2,3) &&
                BitConverter.SingleToUInt32Bits(placement.Scale) == BitConverter.SingleToUInt32Bits(fixture.ExpectedScale),
                "actual0080e1e0 posWorld and authored signed visual scale");
            rig.Check(placement.Model == 0x123450u + fixture.Index*16u,
                "actual0080e1e0 visual selection reads lowushort seed+21");
            uint expectedFlags = (fixture.Flags & 0x1000) << 18 | (fixture.EffectFlags == 2 ? 64u : 0) |
                (fixture.Infrared && (fixture.Flags & 0x20000) != 0 ? 128u : 0);
            rig.Check(placement.RenderFlags == expectedFlags,
                "actual0080e1e0 source depth/normal-camera exclusion/infrared flags");
        }
        rig.Check(T6FxModelScene.RotationElapsed(300,1000,0) == 150 &&
            T6FxModelScene.RotationElapsed(600,1000,0) == 150,
            "actual0080e1e0 at-rest easing saturates after300ms at stopped+150ms");
        rig.Check(!T6FxModelScene.NormalCameraVisible(64) && T6FxModelScene.NormalCameraVisible(0x40000000),
            "normal R_RenderScene0x41 cull excludes source64 without changing source depth camera");
        rig.Check(!T6FxModelScene.ResampleLighting(true,Vector3.Zero,new(63.99f,0,0)) &&
            T6FxModelScene.ResampleLighting(true,Vector3.Zero,new(64,0,0)) &&
            T6FxModelScene.ResampleLighting(false,Vector3.Zero,Vector3.Zero),
            "source model lighting cache retains inside64 and refreshes inclusive boundary/invalid primary light");
        bool physicsQueried = false;
        var zero = authored with { Flags = 0x8000000, VisualIntervals = 1,
            Visuals = [default,default], AngularVelocity = velocity, SpawnAngles = angles };
        var zeroFrame = new T6FxRuntime.ElementFrame(1,original.Header,zero.Index,0,0,1000,0,
            Frame.Identity,Frame.Identity,Frame.Identity,Vector3.Zero);
        rig.Check(T6FxModelScene.Evaluate(original,zero,zeroFrame,100,255,false,
            _ => { physicsQueried = true; throw new InvalidOperationException(); }) is null && !physicsQueried,
            "actual model zero scale early return precedes physics authority query");

        foreach (string name in new[] { "mp7_mp","mk48_mp","hamr_mp" })
        {
            uint selected = game.G_GetWeaponForFullName(name);
            var selectedGraph = T6FxGraph.Capture(game.Database.Memory,game.WeaponDefs.Def(selected).viewShellEjectEffect);
            var captured = T6FxModelScene.CaptureModelNames(game.Database.Memory,selectedGraph);
            rig.Check(captured.Count != 0,$"actual selected {name} brass owns real XModels");
            foreach (var model in captured)
            {
                rig.Check(game.Database.FindXAssetHeader(XAssetType.XModel,model.Value) == model.Key,
                    $"actual selected {name} model identity remains its captured XModel");
                Console.WriteLine($"WEAPON_FX_MODEL {name} header={model.Key:x8} name={model.Value} identity={T6ContentPlugin.SkeletalIdentity(model.Value)}");
            }
            rig.Check(selectedGraph.Effects.Values.SelectMany(effect=>effect.Elements)
                .Any(element=>element.Type==7 && (element.Flags&0x1000)!=0),
                $"actual selected {name} brass requires independent scene-camera model depth range");
        }
    }
}
