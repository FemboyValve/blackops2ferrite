using System.Numerics;
using T6.Content.Loader;
using static T6.Game.T6FxEvaluation;
using static T6.Game.T6FxScheduling;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("authored-fx-light-scene")]
    static void CheckAuthoredFxLightScene(T6HudRig rig)
    {
        var owner = new T6FxLightAdmission();
        foreach (var gates in new[] { (false, true), (true, false) })
        {
            var frame = owner.BeginFrame(gates.Item1 ? 2UL : 1UL, gates.Item1, gates.Item2);
            rig.Check(!frame.Enabled && !frame.TryAdmit(100), "original light registration/world gate does not reserve a slot");
        }
        var shared = owner.BeginFrame(3, true, true);
        rig.Check(!shared.TryAdmit(0) && !shared.TryAdmit(-1), "original nonpositive radius consumes no shared capacity");
        // Two independent producers receive the same scene qualification.
        var otherPublisher = shared;
        bool first31 = true;
        for (int i = 0; i < 31; ++i) first31 &= shared.TryAdmit(100);
        rig.Check(first31 && otherPublisher.TryAdmit(100) && !shared.TryAdmit(100),
            "original shared slot31 accepts and slot32 rejects across independent publishers");
        var next = owner.BeginFrame(4, true, true);
        rig.Check(next.TryAdmit(100), "R_ClearScene resets shared added-light admission");
        bool stale = false;
        try { shared.TryAdmit(100); } catch (InvalidOperationException) { stale = true; }
        rig.Check(stale, "retired source scene cannot mutate current admissions");
        rig.Check(next.TryAdmit(float.NaN), "original COMISS unordered radius admission is retained in source policy");
        rig.Check(T6FxLight.Evaluate(Vector3.Zero, float.NaN, Vector4.One) is { } unordered && unordered.Radius == 10000,
            "original unordered radius reserves a slot and takes the10000 radius clamp");

        var resources = new Dictionary<int, int> { [1] = 1, [2] = 2, [3] = 3 };
        bool fail = true;
        var released = new List<int>();
        void Release(int value)
        {
            if (value == 1 && fail) throw new IOException("injected release failure");
            released.Add(value);
        }
        var errors = T6FxLightScene.Release(resources, _ => true, Release);
        rig.Check(errors.Count == 1 && resources.Keys.SequenceEqual(new[] { 1 }) && released.SequenceEqual(new[] { 2, 3 }),
            "light retirement preserves failed owner and releases every independent handle");
        fail = false;
        errors = T6FxLightScene.Release(resources, _ => true, Release);
        rig.Check(errors.Count == 0 && resources.Count == 0 && released.SequenceEqual(new[] { 2, 3, 1 }),
            "light retirement retries retained capability without duplicate release");

        using var isolation = rig.Isolate();
        var game = rig.Game; game.G_SetupWeaponDef();
        uint weapon = game.G_GetWeaponForFullName("mp7_mp");
        var graph = T6FxGraph.Capture(game.Database.Memory, game.WeaponDefs.Def(weapon).viewFlashEffect);
        var effect = graph.Effects.Values.First(value => value.Elements.Any(element => element.Type == 8));
        var definition = effect.Elements.First(element => element.Type == 8) with
        {
            Flags = 0, FadeIn = new(10, 20), FadeOut = default, VisualIntervals = 1,
            // The authored color amplitude is the alternate endpoint, not
            // an additive delta. White at both endpoints isolates fades.
            Visuals = [new(new(0xffffffff, 0, 0, new(100, 100), 1), new(0xffffffff, 0, 0, Vector2.Zero, 0)),
                       new(new(0xffffffff, 0, 0, new(100, 100), 1), new(0xffffffff, 0, 0, Vector2.Zero, 0))]
        };
        var particle = new T6FxRuntime.ElementFrame(1, effect.Header, definition.Index, 0, 0, 1000, 0,
            Frame.Identity, Frame.Identity, Frame.Identity, new(20, 0, 0));
        var light = T6FxLightScene.Evaluate(effect, definition, particle, 100, Vector3.Zero, .125f, [])!.Value;
        rig.Check(light.Radius == 100 && BitConverter.SingleToUInt32Bits(light.LinearColor.X) == 1098841855u,
            "original0080dc40 half distance fade quantizes alpha127 before original00726240 radiance");
        var visible = T6FxLightScene.Evaluate(effect, definition, particle, 100, new(20, 0, 0), 0, [])!.Value;
        rig.Check(visible.LinearColor == new Vector3(32), "source camera origin participates and unflagged light ignores occlusion");
        var occluded = definition with { Flags = 0x8000, FadeIn = default };
        var occlusionEffect = effect with { OcclusionSize = new(.5f, 1) };
        light = T6FxLightScene.Evaluate(occlusionEffect, occluded, particle, 100, Vector3.Zero, .5f, [])!.Value;
        rig.Check(light.Radius == 100 && BitConverter.SingleToUInt32Bits(light.LinearColor.X) == 1098841855u,
            "source flag8000 applies effect visibility to scale and byte alpha before linear light publication");
        bool nonfinite = false;
        try { T6FxLightScene.Evaluate(effect, definition, particle with { Origin = new(float.NaN, 0, 0) },
            100, Vector3.Zero, 1, []); }
        catch (InvalidDataException) { nonfinite = true; }
        rig.Check(nonfinite, "nonfinite source publication is rejected explicitly before engine mutation");

        // Type9 spot light (R_AddSpotLightToScene 0088ae40): apex shift, radius, cone angles and linear radiance.
        var spotDef = definition with { Type = 9, SpotLightDef = new T6FxGraph.SpotLight(0.5f, 10f, 110f) };
        var spot = T6FxLightScene.EvaluateSpot(effect, spotDef, particle, 100, Vector3.Zero, 1f, [])!.Value;
        rig.Check(MathF.Abs(spot.OuterConeDegrees - 45f) < 1e-3f && MathF.Abs(spot.InnerConeDegrees - 22.5f) < 1e-3f &&
            MathF.Abs(spot.Radius - 110f) < 1e-3f && MathF.Abs(spot.Origin.X - 10f) < 1e-3f &&
            spot.Direction == Vector3.UnitX,
            "Type9 spot light evaluates retail R_AddSpotLightToScene apex shift, radius and inner/outer cone angles");
    }
}
