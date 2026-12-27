using System.Numerics;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Ferrite.Managed;
using T6.Content.Loader;
using T6.Content.LuiCod;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("selected-weapon-fx-census")]
    static void SelectedWeaponFxCensus(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game; game.G_SetupWeaponDef();
        foreach (string name in new[] { "mp7_mp", "mk48_mp", "hamr_mp" })
        {
            uint weapon = game.G_GetWeaponForFullName(name); var def = game.WeaponDefs.Def(weapon);
            var roots = new Dictionary<string, uint>
            {
                ["view-flash"] = T6WeaponEffectSelection.Flash(game.WeaponDefs, weapon, true),
                ["world-flash"] = T6WeaponEffectSelection.Flash(game.WeaponDefs, weapon, false),
                ["cooldown"] = def.barrelCooldownEffect, ["view-brass"] = def.viewShellEjectEffect,
                ["world-brass"] = def.worldShellEjectEffect, ["view-last-brass"] = def.viewLastShotEjectEffect,
                ["world-last-brass"] = def.worldLastShotEjectEffect
            };
            foreach (var root in roots)
            {
                if (root.Value == 0) { Console.WriteLine($"WEAPON_FX_CENSUS {name} {root.Key} authored-NULL"); continue; }
                var graph = T6FxGraph.Capture(game.Database.Memory, root.Value);
                int elements = graph.Effects.Values.Sum(effect => effect.Elements.Length);
                int colliding = graph.Effects.Values.Sum(effect => effect.Elements.Count(element => (element.Flags & 0x200) != 0));
                int physics = graph.Effects.Values.Sum(effect => effect.Elements.Count(element => element.Type == 7 && (element.Flags & 0x8000000) != 0));
                Console.WriteLine($"WEAPON_FX_CENSUS {name} {root.Key} root={graph[root.Value].Name} effects={graph.Effects.Count} elements={elements} collision={colliding} physics={physics}");
                foreach (var effect in graph.Effects.Values)
                foreach (var element in effect.Elements)
                    Console.WriteLine($"WEAPON_FX_ELEMENT {name} {root.Key} {effect.Name} index={element.Index} type={element.Type} flags={element.Flags:x8} onImpact={element.OnImpact:x8} onDeath={element.OnDeath:x8} emitted={element.Emitted:x8} attached={element.Attached:x8} collision={((element.Flags & 0x200) != 0)} physics={(element.Type == 7 && (element.Flags & 0x8000000) != 0)}");
                rig.Check(graph.Effects.Count > 0 && elements > 0, $"actual selected {name} {root.Key} recursively owns its authored dependencies");
            }
        }
    }
    [HudSuite("client-fx-scene-admission")]
    static void ClientFxSceneAdmission(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game; game.G_SetupWeaponDef();
        uint weapon = game.G_GetWeaponForFullName("mp7_mp");
        var receiver = new T6ClientWeaponEvents(game.WeaponDefs, 0);
        var player = new T6PlayerState { ClientNum = 0, WeaponData = weapon, Weaponstate = 6 };
        receiver.Prediction(player);
        player.PredictableEvents[0] = 0x20; player.PredictableEventSequence = 1;
        receiver.Prediction(player);
        uint pending = receiver.PendingFlags(0);
        var counters = new T6PlayerWeaponFx.Counters { Right = 8, Left = 9 };
        var frame = new T6PlayerWeaponFx.Frame(0, 0, weapon, weapon, true, true, 0, 0, 0, new(6, 6, 0));
        var preview = receiver.PreviewWeaponDraw(frame, 0, counters);
        rig.Check(preview.Count > 0 && receiver.PendingFlags(0) == pending && counters.Right == 8 && counters.Left == 9,
            "production FX preflight evaluates authentic pending requests without consuming flags or continuous counters");
        byte[] image = new byte[GL.entityState_s.Size];
        BinaryPrimitives.WriteInt16LittleEndian(image.AsSpan(GL.entityState_s.eType, 2), 1);
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, true))
        { writer.Write(1); writer.Write(1); writer.Write(0); writer.Write(87); writer.Write(image.Length); writer.Write(image); }
        receiver.Snapshot(new() { ServerTime = 100, PlayerState = new byte[GL.playerState_s.Size],
            MatchState = new byte[GL.MatchState.Size], ClientStates = [],
            Extensions = new Dictionary<string, byte[]> { [MovementEntityStateExtension] = stream.ToArray() } }, player);
        rig.Check(receiver.PreviewWeaponDraw(frame, 0, counters).SequenceEqual(preview) &&
            receiver.PreviewWeaponDraw(frame, 87, counters).Count == 0 && receiver.PendingFlags(0) == pending,
            "local playerState pending owner generation0 stays independent of the physical world model's snapshot generation");
        rig.Check(receiver.PreviewWeaponDraw(frame, 1, counters).Count == 0 && receiver.PendingFlags(0) == pending,
            "production FX preflight rejects retired entity generation without touching its current pending state");
        var dispatched = new List<T6PlayerWeaponFx.Request>();
        receiver.ConsumeWeaponDraw(frame, 0, counters, dispatched.Add);
        rig.Check(dispatched.SequenceEqual(preview) && receiver.PendingFlags(0) == (pending & 0xffffff83),
            "admitted production FX dispatch matches its preflight exactly and consumes flags only at source terminal");
        var fog = new T6ClientFog();
        fog.Parse("10 .125 .25 12 .25 .5 .75 0 2 .125 .25 .5 1 0 0 15 45 .9"u8, 0);
        var constants = T6ClientFxScene.SourceConstants(Matrix4x4.Identity, fog.FrameConstants(0, new(1, 2, 3)), 2, new(4, 5, 6, 7));
        var values = (Dictionary<int, Vector4>)typeof(T6FxViewConstants).GetField("values",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(constants)!;
        rig.Check(values[123] == new Vector4(2, 0, .5f, .5f) && values[40] == new Vector4(4, 5, 6, 7) &&
            values[49] == fog.FrameConstants(0, new(1, 2, 3)).FogColor,
            "source FX owner captures exact HDR exposureRemap/reciprocal and real game fog without guessed near values");
        bool rejected = false;
        try { T6ClientFxScene.SourceConstants(Matrix4x4.Identity, default, 0, default); }
        catch (InvalidDataException) { rejected = true; }
        rig.Check(rejected, "missing actual HDR owner cannot become a synthetic exposure-one frame");
        // FX_EvaluateOcclusionVisibility (0054d830): fade-in, fade-out, clamping, snap on <= 0 fade time.
        rig.Check(MathF.Abs(T6ClientFxScene.EvaluateOcclusionVisibility(50, 0f, 200, 100, 1f) - 0.25f) < 1e-6f &&
            MathF.Abs(T6ClientFxScene.EvaluateOcclusionVisibility(50, 1f, 200, 100, 0f) - 0.5f) < 1e-6f &&
            T6ClientFxScene.EvaluateOcclusionVisibility(500, 0.5f, 100, 100, 1f) == 1f &&
            T6ClientFxScene.EvaluateOcclusionVisibility(50, 0.25f, 0, 100, 1f) == 1f &&
            T6ClientFxScene.EvaluateOcclusionVisibility(-10, 0.5f, 100, 100, 1f) == 0.5f &&
            T6ClientFxScene.ResolveBatchOcclusionTarget(new TraceResult(TraceStatus.Ok, 0), default) == 1f &&
            T6ClientFxScene.ResolveBatchOcclusionTarget(new TraceResult(TraceStatus.Ok, 1),
                new HitResultCore(true, false, 0.5f, 50f, Vector3.Zero, Vector3.Zero, Vector3.UnitZ, Vector3.Zero, Vector3.UnitX)) == 0f,
            "FX_EvaluateOcclusionVisibility and TraceBatch occlusion target match retail fade and blocking semantics");
        // Zfeather FLOATZ view-input capability bits and authenticated source depth contract.
        var sampleExposure = new T6FxViewExposure.Sample(1f, 1f, 2f);
        var frameFog = fog.FrameConstants(0, new(1, 2, 3));
        var withoutFloatZ = T6ClientFxViewInputs.Build(new MinimalViewInfo(), sampleExposure, frameFog, 1f, 0.5625f, 90f, 4f, 0f);
        rig.Check(withoutFloatZ.FloatZ is null && !withoutFloatZ.AuthenticatedSourceDepth &&
            (withoutFloatZ.AdmissionCapabilities & 9) == 0 &&
            withoutFloatZ.Constants.TryGetCode(40, out var builtNear) &&
            MathF.Abs(builtNear.X - 4f * 0.984375f) < 1e-6f &&
            MathF.Abs(builtNear.Y - 4f * 0.015625f) < 1e-6f,
            "view inputs without FLOATZ keep zfeather capability bits clear and encode retail zNear");
        var syntheticFloatZ = (WorldViewTexture)RuntimeHelpers.GetUninitializedObject(typeof(WorldViewTexture));
        var withFloatZ = T6ClientFxViewInputs.Build(new MinimalViewInfo(), sampleExposure, frameFog, 1f, 0.5625f, 90f, 4f, 0f,
            floatZ: syntheticFloatZ, authenticatedSourceDepth: true);
        rig.Check(ReferenceEquals(withFloatZ.FloatZ, syntheticFloatZ) && withFloatZ.AuthenticatedSourceDepth &&
            (withFloatZ.AdmissionCapabilities & 9) == 9 &&
            withFloatZ.AdmissionCapabilities != withoutFloatZ.AdmissionCapabilities,
            "authenticated per-view FLOATZ enables zfeather admission capability bits");
        var unauthenticatedFloatZ = T6ClientFxViewInputs.Build(new MinimalViewInfo(), sampleExposure, frameFog, 1f, 0.5625f, 90f, 4f, 0f,
            floatZ: syntheticFloatZ, authenticatedSourceDepth: false);
        rig.Check(!unauthenticatedFloatZ.AuthenticatedSourceDepth && (unauthenticatedFloatZ.AdmissionCapabilities & 8) == 0,
            "unauthenticated FLOATZ texture cannot claim authenticated source depth encoding");
    }

    [HudSuite("client-fx-publication-storage")]
    static void ClientFxPublicationStorage(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game; game.G_SetupWeaponDef();
        uint trailRoot = game.WeaponDefs.Def(game.G_GetWeaponForFullName("frag_grenade_mp")).projTrailEffect;
        uint flash = game.WeaponDefs.Def(game.G_GetWeaponForFullName("mp7_mp")).viewFlashEffect;
        var graph = T6FxGraph.Capture(game.Database.Memory, trailRoot, flash);
        T6FxRuntime Make()
        {
            var runtime = new T6FxRuntime(graph, () => 17, (frame, _) => frame.SpawnFrame.Origin);
            runtime.Play(trailRoot, 0, T6FxScheduling.Frame.Identity);
            runtime.Play(flash, 0, T6FxScheduling.Frame.Identity);
            runtime.Move(1, T6FxScheduling.Frame.Identity with { Origin = new(graph[trailRoot].Elements[0].Trail?.SplitDistance ?? 0, 0, 0) });
            return runtime;
        }
        // Straightforward reference: an independent runtime fed the same clock,
        // its publication deep-copied the moment it is produced.
        var pooled = Make(); var reference = Make();
        // Publications are pooled: one may be held across exactly one further Update.
        T6FxRuntime.Publication? held = null;
        T6FxRuntime.ElementFrame[] heldElements = [];
        T6FxRuntime.TrailRing[][] heldRings = [];
        bool identical = true, retained = true;
        for (int now = 0; now <= 400; now += 20)
        {
            var actual = pooled.Update(now); var expected = reference.Update(now);
            if (held is not null)
            {
                retained &= held.Elements.SequenceEqual(heldElements) && held.Trails.Count == heldRings.Length;
                for (int i = 0; retained && i < heldRings.Length; ++i) retained &= held.Trails[i].Rings.SequenceEqual(heldRings[i]);
            }
            var expectedElements = expected.Elements.ToArray();
            var expectedRings = expected.Trails.Select(trail => trail.Rings.ToArray()).ToArray();
            identical &= actual.Time == expected.Time && actual.Elements.SequenceEqual(expectedElements)
                && actual.Trails.Count == expected.Trails.Count;
            for (int i = 0; identical && i < actual.Trails.Count; ++i)
                identical &= actual.Trails[i].Effect == expected.Trails[i].Effect
                    && actual.Trails[i].Header == expected.Trails[i].Header
                    && actual.Trails[i].Definition == expected.Trails[i].Definition
                    && actual.Trails[i].Rings.SequenceEqual(expectedRings[i]);
            held = actual; heldElements = expectedElements; heldRings = expectedRings;
        }
        rig.Check(identical, "pooled FX publication equals an independent reference construction at every timestamp");
        rig.Check(retained, "the previous FX publication stays unchanged across one further update (double buffer)");
        var steady = Make();
        steady.Update(100); steady.Update(100);
        var first = steady.Update(100); var second = steady.Update(100);
        rig.Check(steady.LastElementStorageReused && ReferenceEquals(first.Elements, second.Elements),
            "repeated Update of an unchanged frame reuses the element storage");
        rig.Check(steady.LastTrailStorageReused && ReferenceEquals(first.Trails, second.Trails) &&
            first.Trails.Zip(second.Trails).All(pair => ReferenceEquals(pair.First, pair.Second)),
            "repeated Update of an unchanged frame reuses the trail frames and their ring storage");
        var secondElements = second.Elements.ToArray();
        // An ElementFrame carries no update time, and this runtime's position callback returns the spawn origin,
        // so a particle alive at both timestamps publishes identical bytes and an unchanged element set is
        // (correctly) reused: a later time alone is not a changed frame (the mp7 flash's one long-lived element is
        // identical from 20 to 310 ms). The first timestamp at which a published element has expired
        // (Begin + Life <= now removes it) is a changed element frame.
        int changedTime = secondElements.Length == 0 ? 0 : secondElements.Min(frame => frame.Begin + frame.Life);
        var advanced = steady.Update(Math.Max(changedTime, 100));
        rig.Check(secondElements.Length != 0 && changedTime > 100 && !steady.LastElementStorageReused
            && advanced.Time == changedTime && second.Time == 100 && second.Elements.SequenceEqual(secondElements)
            && !ReferenceEquals(advanced.Elements, second.Elements),
            "a changed frame never rewrites the previous publication's storage");
    }

    // F-LGRID: a lit FX element's colour is FX_ApplyLightingFrac (00549260) of effect->lightGridColor, which
    // FX_SpawnEffect (t6mp 005483c0, server 00559b80) samples once per effect at spawn for a definition with flags 1:
    // R_GetAverageLightingAtPoint (t6mp 0075b050, bit-exact against the unicorn oracle in the lightgrid suite) at
    // (origin.x, origin.y, (float)lightingOriginOffset + origin.z) with primaryLightFraction (1.0 / 0x40 unless the CSC
    // playfx passes its own). On the loaded map at the gfx pose (PoseOf).
    [HudSuite("client-fx-lighting")]
    static void ClientFxLighting(T6HudRig rig)
    {
        var database = rig.Game.Database;
        var graph = T6FxGraph.Capture(database.Memory, database.AssetsOfType(XAssetType.Fx).Select(a => a.Header).ToArray());
        var lit = graph.Effects.Values.Where(e => (e.Flags & 1) != 0).OrderBy(e => e.Name, StringComparer.Ordinal).ToArray();
        var litElements = lit.Where(e => e.Elements.Any(LitDrawn)).ToArray();
        var unlitWithLitElements = graph.Effects.Values.Where(e => (e.Flags & 1) == 0 && e.Elements.Any(LitDrawn))
            .OrderBy(e => e.Name, StringComparer.Ordinal).ToArray();
        Console.WriteLine($"client-fx-lighting: {graph.Effects.Count} definitions, {lit.Length} lit (flags 1), {litElements.Length} with a lit " +
            $"drawn element, {unlitWithLitElements.Length} unlit with a lit drawn element");
        rig.Check(T6ClientScriptFxBuiltins.PrimaryLightFraction(-1) == 0 && Bits(T6ClientScriptFxBuiltins.PrimaryLightFraction(-0f)) == 0 &&
            T6ClientScriptFxBuiltins.PrimaryLightFraction(0) == 0 && T6ClientScriptFxBuiltins.PrimaryLightFraction(.25f) == .25f &&
            T6ClientScriptFxBuiltins.PrimaryLightFraction(1) == 1 && T6ClientScriptFxBuiltins.PrimaryLightFraction(7) == 1 &&
            float.IsNaN(T6ClientScriptFxBuiltins.PrimaryLightFraction(float.NaN)),
            "playfx primaryLightFraction clamp (00628748..00628789): <= 0 -> 0, >= 1 -> 1, NaN kept");
        foreach (var world in database.AssetsOfType(XAssetType.GfxWorld))
        {
            uint comWorld = database.Find(XAssetType.ComWorld, world.Name)?.Header ?? 0;
            var grid = new global::T6.Content.T6LightGrid(database.Memory, world.Header, comWorld);
            Vector3 origin = PoseOf(world.Name).Eye - new Vector3(0, 0, 60);
            Vector3 Retail(Vector3 at, int offset, float fraction) =>
                grid.AverageLightingAtPoint(new(at.X, at.Y, (float)offset + at.Z), fraction);
            int samples = 0;
            T6FxRuntime Bound() => new(graph, () => 17, (frame, _) => frame.SpawnFrame.Origin)
            { AverageLightingAtPoint = (point, fraction) => { ++samples; return grid.AverageLightingAtPoint(point, fraction); } };
            var subject = litElements.FirstOrDefault(SimpleFx);
            rig.Check(subject is not null || litElements.Length == 0,
                $"{world.Name}: a lit definition with a lit drawn element is playable on the bare runtime");
            if (subject is not null)
            {
                Vector3 expected = Retail(origin, 0x40, 1f);
                var runtime = Bound();
                int id = runtime.Play(subject.Header, 0, T6FxScheduling.Frame.Identity with { Origin = origin });
                rig.Check(id != 0 && samples == 1, $"{world.Name} '{subject.Name}': FX_SpawnEffect samples the light grid once, at spawn");
                var first = FirstLitFrame(runtime, graph, 0);
                rig.Check(first is not null, $"{world.Name} '{subject.Name}': a lit element is published");
                if (first is { } found)
                {
                    var color = T6ClientFxScene.SpawnedLightGridColor(found.Frame.LightGridColor, found.Definition);
                    rig.Check(SameBits(color, expected),
                        $"{world.Name} '{subject.Name}' element{found.Definition.Index}: the lit colour is R_GetAverageLightingAtPoint at spawn origin + (0,0,64), fraction 1 ({color})");
                    const uint authored = 0xc0a06080u; const float exposure = .25f;
                    rig.Check(T6FxEvaluation.ApplyLighting(authored, found.Definition.LightingFraction, color, exposure) ==
                        T6FxEvaluation.ApplyLighting(authored, found.Definition.LightingFraction, expected, exposure),
                        $"{world.Name} '{subject.Name}': the vertex colour (FX_ApplyLightingFrac) is the retail evaluation's");
                    Console.WriteLine($"client-fx-lighting: {world.Name} '{subject.Name}' element{found.Definition.Index} lightingFrac " +
                        $"{found.Definition.LightingFraction} grid {color} at {origin}");
                    // Moving the effect never re-samples: effect->lightGridColor has no writer after FX_SpawnEffect.
                    runtime.Move(id, T6FxScheduling.Frame.Identity with { Origin = origin + new Vector3(512, 512, 256) });
                    var moved = FirstLitFrame(runtime, graph, found.Frame.Begin + 25);
                    rig.Check(samples == 1 && (moved is null || SameBits(moved.Value.Frame.LightGridColor, expected)),
                        $"{world.Name} '{subject.Name}': the colour stays the spawn's after the effect moves");
                }
                // FX_PlayOrientedEffectWithLightingParams: the CSC playfx's own fraction and offset.
                var custom = Bound();
                custom.Play(subject.Header, 0, T6FxScheduling.Frame.Identity with { Origin = origin }, primaryLightFraction: .5f, lightingOriginOffset: 0);
                var withParams = FirstLitFrame(custom, graph, 0);
                rig.Check(withParams is { } p && SameBits(p.Frame.LightGridColor, Retail(origin, 0, .5f)),
                    $"{world.Name} '{subject.Name}': primaryLightFraction .5 / lightingOriginOffset 0 sample at the origin itself");
                var unbound = new T6FxRuntime(graph, () => 17, (frame, _) => frame.SpawnFrame.Origin);
                unbound.Play(subject.Header, 0, T6FxScheduling.Frame.Identity with { Origin = origin });
                rig.Check(FirstLitFrame(unbound, graph, 0) is { } u && u.Frame.LightGridColor is null,
                    $"{world.Name}: a runtime without R_GetAverageLightingAtPoint carries no colour (a drawing owner must bind it)");
            }
            var dark = unlitWithLitElements.FirstOrDefault(SimpleFx);
            if (dark is not null)
            {
                var runtime = Bound(); samples = 0;
                runtime.Play(dark.Header, 0, T6FxScheduling.Frame.Identity with { Origin = origin });
                var found = FirstLitFrame(runtime, graph, 0);
                rig.Check(samples == 0 && found is { } f && SameBits(f.Frame.LightGridColor, Vector3.Zero),
                    $"{world.Name} '{dark.Name}': a definition without flags 1 stores lightGridColor 0 and samples nothing");
            }
        }
    }
    static bool LitDrawn(T6FxGraph.Element e) => e.Type <= 5 && e.LightingFraction != 0;
    // A definition the bare runtime can update without the motion / emission owners.
    static bool SimpleFx(T6FxGraph.Effect effect) => effect.Elements.All(e => e.Emitted == 0 && e.OnDeath == 0 &&
        e.OnImpact == 0 && e.Attached == 0 && (e.Flags & 0x200) == 0 && e.Type != 12);
    static bool SameBits(Vector3? a, Vector3 b) =>
        a is { } v && Bits(v.X) == Bits(b.X) && Bits(v.Y) == Bits(b.Y) && Bits(v.Z) == Bits(b.Z);
    // The first published frame of a lit drawn element, within two seconds of from.
    static (T6FxRuntime.ElementFrame Frame, T6FxGraph.Element Definition)? FirstLitFrame(T6FxRuntime runtime, T6FxGraph graph, int from)
    {
        for (int now = from; now <= from + 2000; now += 25)
            foreach (var frame in runtime.Update(now).Elements)
                if (graph[frame.Header].Elements[frame.Definition] is var definition && LitDrawn(definition)) return (frame, definition);
        return null;
    }

    [HudSuite("client-fx-missile-trail")]
    static void ClientFxMissileTrail(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game; game.G_SetupWeaponDef();
        uint trailRoot = game.WeaponDefs.Def(game.G_GetWeaponForFullName("frag_grenade_mp")).projTrailEffect;
        uint ignitionRoot = game.WeaponDefs.Def(game.G_GetWeaponForFullName("mp7_mp")).viewFlashEffect;
        rig.Check(trailRoot != 0 && ignitionRoot != 0, "missile FX test fixture provides authored trail and ignition definitions");
        var graph = T6FxGraph.Capture(game.Database.Memory, trailRoot, ignitionRoot);
        float splitDistance = MathF.Max(graph[trailRoot].Elements[0].Trail?.SplitDistance ?? 16f, 1f);
        const int slot = 42, generation = 7, launchTime = 500, ignitionDelay = 100;
        Vector3 missileOrigin = new(10f, 20f, 30f);
        object boltOwner = new();
        var runtime = new T6FxRuntime(graph, () => 17, (frame, _) => frame.SpawnFrame.Origin)
        {
            ResolveBolt = (binding, _) => ReferenceEquals(binding.OwnerIdentity, boltOwner)
                ? new T6FxBoltLifecycle.Sample(true, 0, T6FxScheduling.Frame.Identity with { Origin = missileOrigin })
                : default
        };
        T6WeaponFxEmitter.CapturedBolt CaptureBolt(int s, int g, string tag) =>
            s == slot && g == generation && tag == "tag_fx"
                ? new T6WeaponFxEmitter.CapturedBolt(true, 0x1ff, 0, boltOwner)
                : default;
        int soundCalls = 0;
        string? lastSound = null;
        Vector3 lastSoundOrigin = default;
        void PlaySound(string alias, Vector3 origin) { ++soundCalls; lastSound = alias; lastSoundOrigin = origin; }

        byte[] image = new byte[GL.entityState_s.Size];
        BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(GL.entityState_s.number), slot);
        BinaryPrimitives.WriteInt16LittleEndian(image.AsSpan(GL.entityState_s.eType), 4);
        BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.u), launchTime);
        var missile = new T6MissilePresentation.Entity(new(slot, generation, image, false, -1, null), launchTime);
        var def = new T6WeaponDef
        {
            projTrailEffect = trailRoot,
            projIgnitionEffect = ignitionRoot,
            projIgnitionDelay = ignitionDelay,
            projIgnitionSound = "test_proj_ignition"
        };

        // Before LaunchTime + projIgnitionDelay: nothing plays.
        T6ClientFxScene.PlayMissileFx(runtime, CaptureBolt, PlaySound, slot, generation, missile, def, missileOrigin, launchTime + ignitionDelay - 1);
        rig.Check(!missile.IgnitionPlayed && !missile.TrailStarted && missile.TrailEffectId == 0 && soundCalls == 0 && !runtime.HasActiveEffects,
            "PlayMissileFx respects projIgnitionDelay before starting ignition or trail FX");

        // First eligible frame at LaunchTime + projIgnitionDelay: spawns ignition FX, ignition sound, and bolted trail FX.
        int startTime = launchTime + ignitionDelay;
        T6ClientFxScene.PlayMissileFx(runtime, CaptureBolt, PlaySound, slot, generation, missile, def, missileOrigin, startTime);
        int trailId = missile.TrailEffectId;
        rig.Check(missile.IgnitionPlayed && missile.TrailStarted && trailId != 0 &&
            soundCalls == 1 && lastSound == "test_proj_ignition" && lastSoundOrigin == missileOrigin &&
            runtime.ActiveEffects == 2,
            "PlayMissileFx spawns bolted ignition and trail FX plus ignition sound on the first eligible frame");
        _ = runtime.Update(startTime);
        int activeBeforeSecondCall = runtime.ActiveEffects;

        // Subsequent frames for the same missile incarnation move the bolted trail and emit rings without spawning duplicates.
        missileOrigin += new Vector3(splitDistance + 8f, 0f, 0f);
        T6ClientFxScene.PlayMissileFx(runtime, CaptureBolt, PlaySound, slot, generation, missile, def, missileOrigin, startTime + 20);
        rig.Check(missile.TrailEffectId == trailId && soundCalls == 1 && runtime.ActiveEffects == activeBeforeSecondCall,
            "PlayMissileFx does not spawn duplicate ignition or trail FX on subsequent frames");
        _ = runtime.Update(startTime + 20);

        missileOrigin += new Vector3(splitDistance + 8f, 0f, 0f);
        T6ClientFxScene.PlayMissileFx(runtime, CaptureBolt, PlaySound, slot, generation, missile, def, missileOrigin, startTime + 40);
        var publication = runtime.Update(startTime + 40);
        rig.Check(missile.TrailEffectId == trailId && soundCalls == 1 &&
            publication.Trails.Count == 1 && publication.Trails[0].Effect == trailId && publication.Trails[0].Rings.Count >= 2,
            "bolted missile trail advances rings as the missile moves without duplicating effects");
    }

    [HudSuite("client-fx-parallel-determinism")]
    static void ClientFxParallelDeterminism(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var database = rig.Game.Database;
        var graph = T6FxGraph.Capture(database.Memory, database.AssetsOfType(XAssetType.Fx).Select(a => a.Header).ToArray());
        // Select multi-element non-colliding, non-physics FX definitions (preferring those with velocity/gravity motion).
        var candidates = graph.Effects.Values
            .Where(e => e.Elements.Length > 0 && e.Elements.All(el =>
                (el.Flags & 0x200) == 0 && !(el.Type == 7 && (el.Flags & 0x8000000) != 0) &&
                el.OnImpact == 0 && el.Attached == 0 && el.Type != 12))
            .OrderByDescending(e => e.Elements.Count(el => (el.Flags & 0x7000000) != 0))
            .ThenByDescending(e => e.Elements.Length)
            .ThenBy(e => e.Name, StringComparer.Ordinal)
            .Take(12)
            .ToArray();
        rig.Check(candidates.Length > 0, "loaded FX graph provides multi-element non-colliding effects for parallel motion determinism");

        (T6FxRuntime Runtime, T6FxMotion Motion, int[] Ids) CreateTimeline(int threshold)
        {
            var motion = new T6FxMotion(graph);
            int rng = 17;
            var runtime = new T6FxRuntime(graph, () => { rng = unchecked(rng * 1103515245 + 12345); return (rng >> 16) & 0x7fff; }, motion.Position)
            {
                ParallelMotionThreshold = threshold
            };
            var ids = new int[candidates.Length];
            for (int i = 0; i < candidates.Length; ++i)
            {
                var origin = new Vector3(i * 32f, (i & 3) * 16f, 64f);
                ids[i] = runtime.Play(candidates[i].Header, 0, T6FxScheduling.Frame.Identity with { Origin = origin });
            }
            return (runtime, motion, ids);
        }

        var serial = CreateTimeline(int.MaxValue);
        var parallel = CreateTimeline(1);
        bool bitIdentical = true;
        bool hashesMatch = true;
        int maxElements = 0;
        int totalCompared = 0;
        for (int now = 0; now <= 600; now += 20)
        {
            if (now > 0 && now % 100 == 0)
            {
                for (int i = 0; i < serial.Ids.Length; ++i)
                {
                    var moved = T6FxScheduling.Frame.Identity with { Origin = new Vector3(i * 32f + now * 0.25f, (i & 3) * 16f, 64f + now * 0.05f) };
                    serial.Runtime.Move(serial.Ids[i], moved);
                    parallel.Runtime.Move(parallel.Ids[i], moved);
                }
            }
            var serialPub = serial.Runtime.Update(now);
            serial.Motion.Retain(serialPub);
            var parallelPub = parallel.Runtime.Update(now);
            parallel.Motion.Retain(parallelPub);

            var sElems = serialPub.ElementSpan;
            var pElems = parallelPub.ElementSpan;
            if (sElems.Length > maxElements) maxElements = sElems.Length;
            if (sElems.Length != pElems.Length)
            {
                bitIdentical = false;
                break;
            }
            for (int i = 0; i < sElems.Length; ++i)
            {
                ref readonly var a = ref sElems[i];
                ref readonly var b = ref pElems[i];
                ++totalCompared;
                if (a.Effect != b.Effect || a.Header != b.Header || a.Definition != b.Definition ||
                    a.Sequence != b.Sequence || a.Begin != b.Begin || a.Life != b.Life ||
                    a.Seed != b.Seed || !SameBits(a.Origin, b.Origin))
                {
                    bitIdentical = false;
                    break;
                }
            }
            if (!bitIdentical) break;
            if (serial.Runtime.StateHash(out int sCount) != parallel.Runtime.StateHash(out int pCount) || sCount != pCount)
                hashesMatch = false;
        }
        rig.Check(maxElements > 0 && totalCompared > 0,
            $"parallel motion determinism exercised active multi-element FX frames (max={maxElements}, compared={totalCompared})");
        rig.Check(bitIdentical,
            "forced-parallel T6FxRuntime.Update produces bit-for-bit identical ElementFrame arrays to strictly serial execution across all timestamps");
        rig.Check(hashesMatch,
            "forced-parallel T6FxRuntime.Update produces identical T6ClientStateHash words to strictly serial execution across all timestamps");
    }

    [HudSuite("impact-fx-decals")]
    static void ImpactFxDecals(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        game.G_SetupWeaponDef();
        var db = game.Database;

        uint impactTableHeader = T6ClientEntityEvents.ResolveImpactFxHeader(db);
        rig.Check(impactTableHeader != 0, "ResolveImpactFxHeader resolves the loaded map's ImpactFx table");

        uint mp7 = game.G_GetWeaponForFullName("mp7_mp");
        var mp7Def = game.WeaponDefs.Def(mp7);
        int SurfaceByName(string name)
        {
            var parms = global::T6.Content.T6SurfaceTypes.InfoParms;
            for (int i = 0; i < parms.Length; ++i)
                if (string.Equals(parms[i].Name, name, StringComparison.OrdinalIgnoreCase))
                    return i + 1;
            return -1;
        }
        foreach (string surfaceName in new[] { "concrete", "wood", "metal", "flesh" })
        {
            int surf = SurfaceByName(surfaceName);
            rig.Check(surf > 0, $"surface type '{surfaceName}' is in InfoParms ({surf})");
            uint fxHeader = T6ClientEntityEvents.ImpactEffectForWeapon(db, mp7Def, surf, 0);
            rig.Check(fxHeader != 0,
                $"ImpactEffectForWeapon returns an authored FX header for mp7_mp on {surfaceName} (surf={surf}, header=0x{fxHeader:x8})");
        }

        // Verify mark blend classification from LoadBits0.
        rig.CheckEqual(T6ClientFxScene.ClassifyMarkBlend(0x00000109u), RuntimeDecalBlend.Multiply,
            "DstColor * Src + Zero * Dst classifies as Multiply");
        rig.CheckEqual(T6ClientFxScene.ClassifyMarkBlend(0x00000131u), RuntimeDecalBlend.Multiply,
            "Zero * Src + SrcColor * Dst classifies as Multiply");
        rig.CheckEqual(T6ClientFxScene.ClassifyMarkBlend(0x00000125u), RuntimeDecalBlend.Additive,
            "SrcAlpha * Src + One * Dst classifies as Additive");
        rig.CheckEqual(T6ClientFxScene.ClassifyMarkBlend(0x00000165u), RuntimeDecalBlend.Alpha,
            "SrcAlpha * Src + InvSrcAlpha * Dst classifies as Alpha");

        // Extract colorMap + blend mode for retail Type 11 mark materials on the loaded map.
        var assets = new T6.Content.Ui.T6UiAssets(db);
        var graph = T6FxGraph.Capture(db.Memory, db.AssetsOfType(XAssetType.Fx).Select(a => a.Header).ToArray());
        var markHeaders = graph.Effects.Values
            .SelectMany(e => e.Elements.Where(el => el.Type == 11))
            .SelectMany(el => el.AssetVisuals)
            .Where(h => h != 0)
            .Distinct()
            .ToArray();
        rig.Check(markHeaders.Length > 0, $"loaded map has authored Type 11 mark materials ({markHeaders.Length})");
        int extracted = 0, multiplyCount = 0, alphaCount = 0;
        foreach (uint header in markHeaders)
        {
            var info = T6ClientFxScene.ExtractMarkMaterial(assets, header);
            if (info is not { } m) continue;
            ++extracted;
            if (m.Blend == RuntimeDecalBlend.Multiply) ++multiplyCount;
            else if (m.Blend == RuntimeDecalBlend.Alpha) ++alphaCount;
            var firstMip = m.ColorMap.Mips.First();
            rig.Check(firstMip.Width > 0 && firstMip.Height > 0,
                $"mark material '{m.Name}' resolves a non-empty colorMap ({m.Format}, {m.Blend})");
        }
        rig.Check(extracted > 0,
            $"ExtractMarkMaterial resolved {extracted}/{markHeaders.Length} retail mark materials (alpha={alphaCount}, multiply={multiplyCount})");
    }
}
