using System.Numerics;
using Ferrite.Managed;
using T6.Content.LuiCod;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("client-render-exposure")]
    static void CheckClientRenderExposure(T6HudRig rig)
    {
        var cg = new LuiCodCgame(); var lifecycle = cg.ModifierVolumesLifecycle;
        lifecycle.Capture(cg, LuiCodModifierVolumesLifecycle.Kind.Initialize);
        var kernel = new T6FxViewExposure(4.375f,
            [new(0,3.25f,1,1,0,0),new(0x10000,-1.125f,1,1,0,0)],
            [new(1,0,0,0),new(1,0,0,-1)]);
        var store = rig.Game.Dvars;
        var value = store.Dvar_FindVar("r_exposureValue"u8) ?? throw new InvalidOperationException("Actual renderer exposure dvar missing.");
        var tweak = store.Dvar_FindVar("r_exposureTweak"u8) ?? throw new InvalidOperationException("Actual renderer tweak dvar missing.");
        float oldValue = Dvars.Dvar_GetFloat(value); bool oldTweak = Dvars.Dvar_GetBool(tweak);
        int writes = 0;
        try
        {
            store.Dvar_SetFloatFromSource(value, 3, DvarSetSource.Internal);
            store.Dvar_SetBoolFromSource(tweak, false, DvarSetSource.Internal);
            using var owner = new T6ClientViewExposure(kernel, lifecycle,
                () => new(Dvars.Dvar_GetBool(tweak), Dvars.Dvar_GetFloat(value), true, value.Current.Value),
                selected => { ++writes; store.Dvar_SetFloatFromSource(value, selected, DvarSetSource.Internal); },
                () => cg.playerTeleported);
            rig.Check(owner.IsInitialized && owner.InitializationEpoch == 1 && owner.RenderInvocations == 0,
                "late exposure owner consumes the genuine retained initial boundary without inventing a render");
            T6FxViewExposure.Sample sample = default;
            // Every render invokes adaptation, including repeated simulation
            // clocks and frames with no pending FX. Original paired120-frame bits.
            for (int i=0;i<120;++i) sample = owner.Frame(i<60 ? Vector3.UnitX : new(2,0,0));
            rig.Check(owner.RenderInvocations == 120 && BitConverter.SingleToUInt32Bits(sample.Exposure) == 0x4083fe96 &&
                BitConverter.SingleToUInt32Bits(sample.LinearExposure) == 0x3d6ac7f8,
                "120 render invocations preserve exact original exposure bits independently of command/server time");
            rig.Check(writes == 120 && Dvars.Dvar_GetFloat(value) == sample.Exposure,
                "untweaked changed samples call the actual Internal dvar setter");
            cg.playerTeleported = true;
            sample = owner.Frame(new(2,0,0));
            rig.Check(sample.Exposure == 4.375f, "source admitted playerTeleported snaps adaptation at final source origin");
            int before = writes; sample = owner.Frame(new(2,0,0));
            rig.Check(writes == before, "unchanged source exposure does not write its dvar");
            store.Dvar_SetBoolFromSource(tweak, true, DvarSetSource.Internal);
            store.Dvar_SetFloatFromSource(value, .1234567f, DvarSetSource.Internal);
            sample = owner.Frame(Vector3.UnitX);
            rig.Check(writes == before && sample.Exposure == -1.125f &&
                BitConverter.SingleToUInt32Bits(sample.ExposureRemap) == 0x3e6b011a,
                "actual tweak dvar controls postFx remap without replacing refdef adaptation or writing Internal value");
            cg.refdefVieworg[0] = 0;
            lifecycle.Capture(cg, LuiCodModifierVolumesLifecycle.Kind.MapRestart);
            rig.Check(owner.InitializationEpoch == 2 && owner.RenderInvocations == 123,
                "map restart consumes its source boundary without synthesizing an extra render");
            bool needsRender = false;
            try { _ = owner.LatestSample; } catch (InvalidOperationException) { needsRender = true; }
            rig.Check(needsRender, "map initialization cannot publish stale pre-restart HDR constants");
            cg.playerTeleported = false; sample = owner.Frame(Vector3.Zero);
            rig.Check(sample.Exposure == 3.25f, "restart initialization uses retained refdef origin and raw authored exposure");
            owner.Dispose();
            cg.refdefVieworg[0] = 99;
            lifecycle.Capture(cg, LuiCodModifierVolumesLifecycle.Kind.MapRestart);
            rig.Check(owner.InitializationEpoch == 2, "world cleanup detaches the actual lifecycle consumer");
            bool disposed = false;
            try { owner.Frame(Vector3.Zero); } catch (ObjectDisposedException) { disposed = true; }
            rig.Check(disposed, "retired exposure owner cannot advance or publish another camera invocation");
        }
        finally
        {
            store.Dvar_SetFloatFromSource(value, oldValue, DvarSetSource.Internal);
            store.Dvar_SetBoolFromSource(tweak, oldTweak, DvarSetSource.Internal);
        }
        var uninitializedCg = new LuiCodCgame();
        using var missing = new T6ClientViewExposure(new(0,[],[]), uninitializedCg.ModifierVolumesLifecycle,
            () => new(false,0,false,0), _ => throw new InvalidOperationException("Null source dvar must not be written"), () => false);
        bool refused = false;
        try { missing.Frame(Vector3.Zero); } catch (InvalidOperationException) { refused = true; }
        rig.Check(refused && missing.RenderInvocations == 0, "missing CG_Init boundary cannot invent exposure from a late PS/camera");
        uninitializedCg.ModifierVolumesLifecycle.Capture(uninitializedCg, LuiCodModifierVolumesLifecycle.Kind.Initialize);
        rig.Check(missing.Frame(Vector3.Zero).Exposure == 0,
            "actual null exposure-value pointer permits rendering without a fabricated dvar write");
        CheckViewPostProcess(rig);
    }

    static uint Bits(float value) => BitConverter.SingleToUInt32Bits(value);

    // G-B2a: the view owner's one PostProcessSettings (T6ViewPostProcess) carries R_SetExposure's exposureRemap
    // (t6zm 0088dca0 / t6mp 00728de0) as the E1 pre-exposure with the Gamma2 transfer, and nothing else of the engine's.
    static void CheckViewPostProcess(T6HudRig rig)
    {
        var settings = T6ViewPostProcess.CreateSettings();
        rig.Check(settings.AutoExposureMethod == AutoExposureMethod.Manual && settings.AutoExposureBias is { } bias && Bits(bias) == 0 &&
            settings.AutoExposureMinScale is null && settings.AutoExposureMaxScale is null && settings.AutoExposureSpeed is null &&
            settings.BloomIntensity == 0 && settings.BloomThreshold is null && settings.AmbientOcclusionIntensity == 0 &&
            settings.VignetteIntensity == 0 && settings.LocalContrastIntensity == 0 && settings.LocalContrastEdgeIntensity == 0 &&
            settings.BlurredVignetteIntensity == 0 && settings.SceneColorTransfer == SceneColorTransfer.Gamma2 &&
            settings.SceneColorPreExposure is null && settings.Blendables.Count == 0,
            "view settings: fixed exposure scale 1, engine bloom / AO / vignette / local contrast off, Gamma2 transfer");

        var submitted = new List<(PostProcessSettings? Settings, float? Pre)>();
        var view = new T6ViewPostProcess(s => submitted.Add((s, s?.SceneColorPreExposure)));
        rig.Check(view.Submissions == 0 && submitted.Count == 0, "no settings reach the engine before a rendered exposure sample");
        var three = new T6FxViewExposure.Sample(3, .125f, T6FxViewExposure.Remap(3));
        rig.Check(view.Publish(three) && submitted.Count == 1 && ReferenceEquals(submitted[0].Settings, view.Settings) &&
            submitted[0].Pre is { } pre3 && Bits(pre3) == 0x3d000000 && view.Settings.SceneColorTransfer == SceneColorTransfer.Gamma2,
            "exposure 3 submits pre-exposure 1/32 (retail hdrControl0.x = 2^-(3+2))");
        rig.Check(!view.Publish(three) && !view.Publish(three with { Exposure = 4 }) && submitted.Count == 1 && view.Submissions == 1,
            "an unchanged exposureRemap is not re-submitted (the refdef exposure alone is not the view's input)");
        var tweaked = new T6FxViewExposure.Sample(3, .125f, T6FxViewExposure.Remap(.1234567f));
        rig.Check(view.Publish(tweaked) && submitted.Count == 2 && submitted[1].Pre is { } preT && Bits(preT) == 0x3e6b011a,
            "a changed remap (r_exposureTweak's 0.1234567, original bits 3e6b011a) is re-submitted bit-exact");
        foreach (float bad in new[] { 0f, float.NaN, float.PositiveInfinity, -1f })
        {
            bool refused = false;
            try { view.Publish(new(0, 1, bad)); } catch (InvalidDataException) { refused = true; }
            rig.Check(refused && submitted.Count == 2, $"remap {bad} is not a retail view scale and is refused");
        }
        view.Dispose();
        rig.Check(submitted.Count == 3 && submitted[2].Settings is null, "the view owner removes its settings on teardown");
        view.Dispose();
        bool retired = false;
        try { view.Publish(three); } catch (ObjectDisposedException) { retired = true; }
        rig.Check(retired && submitted.Count == 3, "a retired view owner neither re-releases nor publishes");

        // Retail BO2 2-cascade sun shadow profile (sm_sunQuality 0..2 -> 1024..4096, ViewModelCascade = false).
        var sunSubmitted = new List<SunShadowSettings?>();
        var sunView = new T6ViewPostProcess(_ => { }, sunSubmitted.Add);
        rig.Check(sunView.Publish(three) && sunSubmitted.Count == 1 && sunView.SunShadowSubmissions == 1 &&
            sunSubmitted[0] is { CascadeCount: 2, CascadeResolution: 1024, ViewModelCascade: false },
            "first view submission publishes retail 2-cascade sun shadow settings (1024, ViewModelCascade = false)");
        rig.Check(!sunView.PublishSunShadows(0) && sunSubmitted.Count == 1,
            "unchanged sun shadow quality does not re-submit");
        rig.Check(sunView.PublishSunShadows(1) && sunSubmitted.Count == 2 &&
            sunSubmitted[1] is { CascadeCount: 2, CascadeResolution: 2048, ViewModelCascade: false },
            "sm_sunQuality 1 updates cascade resolution to 2048");
        sunView.Dispose();
        rig.Check(sunSubmitted.Count == 3 && sunSubmitted[2] is null,
            "disposing the view owner clears sun shadow settings");

        // The loaded map at the fixed graphics pose (Tests/Flow/gfx_raid_poses.txt, gfx_town_poses.txt; eye 60 above
        // the origin) on the spawn frame (playerTeleported): the first sample the live view publishes. Expected bits are
        // the unchanged retail routines over the same captured world tables (Tests/LaneHOracle/exposure_pose_oracle.py,
        // input dumped with T6_EXPOSURE_POSE_DUMP=<file>).
        foreach (var world in rig.Game.Database.AssetsOfType(T6.Content.Loader.XAssetType.GfxWorld))
        {
            var pose = PoseOf(world.Name);
            var map = T6FxViewExposure.Capture(rig.Game.Database.Memory, world.Header);
            var cg = new LuiCodCgame();
            cg.refdefVieworg[0] = pose.Eye.X; cg.refdefVieworg[1] = pose.Eye.Y; cg.refdefVieworg[2] = pose.Eye.Z;
            cg.ModifierVolumesLifecycle.Capture(cg, LuiCodModifierVolumesLifecycle.Kind.Initialize);
            cg.playerTeleported = true;
            using var owner = new T6ClientViewExposure(map, cg.ModifierVolumesLifecycle,
                () => new(false, 0, false, 0), _ => throw new InvalidOperationException("null r_exposureValue is never written"),
                () => cg.playerTeleported);
            var sample = owner.Frame(pose.Eye);
            var published = new List<PostProcessSettings?>();
            using var mapView = new T6ViewPostProcess(published.Add);
            mapView.Publish(sample);
            int volume = map.Find(pose.Eye).Index;
            Console.WriteLine(System.FormattableString.Invariant(
                $"exposure pose {world.Name} eye {pose.Eye}: sun {map.SunExposure} volume {volume}/{map.Volumes.Length} exposure {sample.Exposure} ({Bits(sample.Exposure):x8}) linear {Bits(sample.LinearExposure):x8} remap {sample.ExposureRemap} ({Bits(sample.ExposureRemap):x8})"));
            if (Environment.GetEnvironmentVariable("T6_EXPOSURE_POSE_DUMP") is { Length: > 0 } dump)
                File.WriteAllText(dump, PoseDump(world.Name, pose.Eye, map));
            rig.Check(published.Count == 1 && published[0] is { } applied &&
                applied.SceneColorPreExposure is { } pre && Bits(pre) == Bits(sample.ExposureRemap) &&
                applied.SceneColorTransfer == SceneColorTransfer.Gamma2 && applied.AutoExposureMethod == AutoExposureMethod.Manual,
                $"{world.Name}: the spawn frame's sample is the view's pre-exposure");
            if (pose.Expected is { } expected)
                rig.Check(Bits(sample.Exposure) == expected.Exposure && Bits(sample.LinearExposure) == expected.Linear &&
                    Bits(sample.ExposureRemap) == expected.Remap,
                    $"{world.Name}: exposure / linear / remap bits are retail's at {pose.Name} " +
                    $"({expected.Exposure:x8} {expected.Linear:x8} {expected.Remap:x8})");
            else
                rig.Check(float.IsFinite(sample.Exposure) && sample.ExposureRemap > 0,
                    $"{world.Name}: no recorded retail pose; the published sample is finite");
        }
    }

    readonly record struct ExpectedBits(uint Exposure, uint Linear, uint Remap);
    readonly record struct Pose(string Name, Vector3 Eye, ExpectedBits? Expected);

    static Pose PoseOf(string worldName)
    {
        if (worldName.Contains("mp_raid", StringComparison.OrdinalIgnoreCase))
            return new("raid-spawn", new(4524.2f, 3080.2f, 32.125f + 60f),
                new ExpectedBits(0x40200000, 0x3e3504f3, 0x3d3504f3)); // exposure volume 15 of 16: 2.5 -> pre 2^-4.5
        if (worldName.Contains("zm_transit", StringComparison.OrdinalIgnoreCase))
            return new("town-start", new(1544f, -188f, -61.875f + 60f),
                new ExpectedBits(0x40400000, 0x3e000000, 0x3d000000)); // no exposure volume (8): sun 3 -> pre 1/32
        return new("origin", Vector3.Zero, null);
    }

    static string PoseDump(string name, Vector3 eye, T6FxViewExposure map)
    {
        var text = new System.Text.StringBuilder();
        text.Append(System.FormattableString.Invariant(
            $"{{\"world\":\"{name}\",\"eye\":[{Bits(eye.X)},{Bits(eye.Y)},{Bits(eye.Z)}],\"sun\":{Bits(map.SunExposure)},\"volumes\":["));
        for (int i = 0; i < map.Volumes.Length; ++i)
        {
            var v = map.Volumes[i];
            text.Append(System.FormattableString.Invariant(
                $"{(i == 0 ? "" : ",")}[{v.Control},{Bits(v.Exposure)},{Bits(v.IncreaseScale)},{Bits(v.DecreaseScale)},{Bits(v.FeatherRange)},{Bits(v.FeatherAdjust)}]"));
        }
        text.Append("],\"planes\":[");
        for (int i = 0; i < map.Planes.Length; ++i)
        {
            var p = map.Planes[i];
            text.Append(System.FormattableString.Invariant(
                $"{(i == 0 ? "" : ",")}[{Bits(p.X)},{Bits(p.Y)},{Bits(p.Z)},{Bits(p.W)}]"));
        }
        text.Append("]}");
        return text.ToString();
    }
}
