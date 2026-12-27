using System.Numerics;
using Ferrite.Managed;

namespace T6.Game;

// ============================================================================
// Primary light publication: the cgame's refdef.primaryLights handed to the engine's light API (G-B6b).
//
// Primary lights. cg.refdef.primaryLights[] (GfxLight, 0x160 each) starts as R_InitPrimaryLights' copy of the level's
// ComPrimaryLights at CG_Init (cg_main_mp.cpp 876) and changes only where CG_PrimaryLight (t6mp 0079fa80, t6zm
// 0079dd50) writes the slot of a script light (T6ClientScriptLights.cs, ScriptPrimaryLights). The R_ front end copies
// the whole array into frontEndDataOut->shadowableLights every frame. The level's lights reach the engine as the world
// record's authored lights (G-B6a: WJ01 v11, stable id = primary light index, built from the same R_InitPrimaryLights
// values), so the publication only has to replace the slots the script lights changed: a keyed light with the slot's
// stable id overrides the authored light (docs/managed_world_lights.md "Runtime override of an authored light"). Each
// rendered frame (the front end's copy) compares the slot's description with the one last published and calls
// WorldLight.Update only when it differs. A slot keeps its override until the cgame shuts down (CG_Shutdown: the next
// CG_Init re-runs R_InitPrimaryLights, i.e. the authored values come back when the override is disposed).
//
// GfxLight -> WorldLightDescription, on top of the authored description of the slot:
//   color (= diffuseColor.rgb, CG_PrimaryLight writes both)  -> LinearColor, Intensity stays 1 (unitless, G-B6a);
//   dir (written when rotationLimit < 1)                     -> Direction = -dir (G-B6a's convention);
//   origin (written when translationLimit > 0)               -> Position;
//   radius > 0                                               -> Enabled = true, AttenuationRadius = radius;
//   radius <= 0 (setlightradius 0)                           -> Enabled = false, AttenuationRadius = 0 (light leaves
//                                                               Forward+ and the shadow budget, matching retail);
//   exponent > 0 (setlightexponent)                          -> Attenuation = Exponent(FalloffExponent = clamp(exp, 1..64));
//   cosHalfFovOuter / cosHalfFovInner (spots)                -> Outer / InnerConeAngle = acos in degrees (half angles).
// PORT-DIVERGENCE:
//   * a negative colour channel (frameInterpolation above 1 extrapolates a fading colour below 0; retail's lit
//     techniques would subtract): WorldLight's colour is nonnegative, the channel is published as 0. Logged once.
//   * exponent > 64 (retail setlightexponent allows up to 100; WorldLightAttenuation.FalloffExponent caps at 64) or
//     negative extrapolated exponent: clamped / ignored and logged once.
// PORT-OMITTED: SpotLightViewMatrix (t6mp 00472920: the engine derives the shadow view from Direction); a script light
// on a slot without an authored light (index 0, the sun slot, or a light G-B6a omitted) is not drawn and logged once.
//
// Shadowed lights (P4a). The world record publishes every light with canUseShadowMap as a shadow caster (76 on Town);
// retail shadows at most sm_maxLights of them per frame, chosen by R_ChooseShadowedLights (T6ShadowedLightSelection).
// With a selection, each rendered frame chooses the lights for the camera's view and a shadow capable authored light is
// published with CastShadows = "the selection holds it": a keyed override that changes only when the choice does.
// A light the selection holds stays with its authored settings (ShadowPriority is not touched: the non-chosen lights
// are unshadowed, so the engine's own shadow budget has nothing left to rank).
// ============================================================================
internal sealed class T6PrimaryLightPublication : IDisposable
{
    /// <summary>The engine side of the keyed lights (the World in game, a recorder in the suite).</summary>
    internal interface ISink
    {
        IReadOnlyList<WorldLightDescription> WorldLights();
        IKeyedLight Add(WorldLightDescription description);
    }

    internal interface IKeyedLight : IDisposable
    {
        void Update(WorldLightDescription description);
    }

    /// <summary>The owner world's light API (owner ABI v50).</summary>
    internal sealed class WorldSink(World world) : ISink
    {
        public IReadOnlyList<WorldLightDescription> WorldLights() => world.GetWorldLights();
        public IKeyedLight Add(WorldLightDescription description) => new Keyed(world.AddLight(description));

        sealed class Keyed(WorldLight light) : IKeyedLight
        {
            public void Update(WorldLightDescription description) => light.Update(description);
            public void Dispose() => light.Dispose();
        }
    }

    readonly ISink sink;
    readonly Func<IReadOnlyDictionary<int, T6ClientScriptWorld.ScriptPrimaryLight>> primaryLights;
    readonly Action<string> log;
    // R_ChooseShadowedLights (T6ShadowedLightSelection) and the dvars it reads; both null: every authored shadow stays.
    readonly T6ShadowedLightSelection? selection;
    readonly Func<T6ShadowedLightSelection.Settings>? settings;
    Dictionary<ulong, WorldLightDescription>? authored;
    // The authored lights that can cast a shadow (canUseShadowMap), the ones the selection gates.
    (int Index, WorldLightDescription Baseline)[]? shadowCapable;
    HashSet<int>? shadowCapableIndices;
    // Scripted: the override carries a script light's values (otherwise it only carries the shadow choice).
    readonly Dictionary<int, (IKeyedLight Light, WorldLightDescription Value, bool Scripted)> published = [];
    readonly HashSet<(int Index, string Kind)> logged = [];
    bool disposed;
    const int TelemetryFrames = 120;
    int windowFrames, windowStartCalls;

    /// <summary>Native light calls made (adds + updates), for the suite's no-churn check.</summary>
    internal int PrimaryLightCalls { get; private set; }
    internal int PublishedPrimaryLights => published.Count;

    internal T6PrimaryLightPublication(ISink sink, Func<IReadOnlyDictionary<int, T6ClientScriptWorld.ScriptPrimaryLight>> primaryLights,
        Action<string> log, T6ShadowedLightSelection? selection = null, Func<T6ShadowedLightSelection.Settings>? settings = null)
    {
        this.sink = sink;
        this.primaryLights = primaryLights;
        this.log = log;
        this.selection = selection;
        this.settings = settings;
    }

    internal T6PrimaryLightPublication(World world, T6ClientScriptWorld scriptWorld, Action<string> log,
        Func<T6ShadowedLightSelection.Settings>? settings = null)
        : this(new WorldSink(world), () => scriptWorld.ScriptPrimaryLights, log,
            settings is null ? null : scriptWorld.CreateShadowedLightSelection(), settings) { }

    /// <summary>The front end's per-frame copy of refdef.primaryLights: the changed script-light slots to the engine.</summary>
    internal void PublishPrimaryLights() => PublishPrimaryLights(null);

    /// <summary>The same, with the rendered view R_ChooseShadowedLights chooses the frame's shadowed lights for: a shadow
    /// capable authored light casts one only while the selection holds it (<paramref name="view"/> null: the last choice
    /// stands, and before the first choice the authored shadows).</summary>
    internal void PublishPrimaryLights(T6ShadowedLightSelection.View? view)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        // DIAGNOSTIC (not retail): every TelemetryFrames frames, how many slots were published and how many native light
        // calls (adds + updates) the window made; each call is also one call of the client.primarylights.update scope.
        if (++windowFrames >= TelemetryFrames)
        {
            log($"primary light publication: published={published.Count} updates={PrimaryLightCalls - windowStartCalls} " +
                $"frames={windowFrames}");
            windowFrames = 0;
            windowStartCalls = PrimaryLightCalls;
        }
        var lights = primaryLights();
        bool gating = selection is not null && settings is not null;
        if (lights.Count == 0 && published.Count == 0 && !gating) return;
        authored ??= sink.WorldLights().Where(light => light.StableId != 0).ToDictionary(light => light.StableId);
        if (gating && view is { } frame)
            selection!.Choose(frame, settings!(), lights);
        foreach (var (index, light) in lights)
        {
            if (!authored.TryGetValue((ulong)index, out var baseline))
            {
                Once(index, "unauthored", $"PORT-OMITTED primary light {index}: driven by a script light but the world record has no " +
                    "light with this stable id (index 0, the sun slot or a light G-B6a omitted); not drawn");
                continue;
            }
            var value = Describe(baseline, light, (kind, text) => Once(index, kind, $"primary light {index}: {text}"));
            Publish(index, baseline, value, scripted: true);
        }
        if (gating && selection!.HasResult)
        {
            shadowCapable ??= authored.Where(pair => pair.Value.CastShadows).Select(pair => ((int)pair.Key, pair.Value)).ToArray();
            foreach (var (index, baseline) in shadowCapable)
            {
                if (lights.ContainsKey(index)) continue;
                bool shadowed = selection!.TryGetShadow(index, out _);
                // Nothing to do while the override already carries the choice (the common frame), or while no override
                // is needed because the choice is the authored one.
                if (published.TryGetValue(index, out var current) ? !current.Scripted && current.Value.CastShadows == shadowed
                        : baseline.CastShadows == shadowed)
                    continue;
                Publish(index, baseline, baseline, scripted: false);
            }
        }
        // A slot the script world no longer holds (its level was cleared): R_InitPrimaryLights' value is back, apart
        // from the shadow choice of a shadow capable light, which keeps its override.
        bool stale = false;
        foreach (int index in published.Keys)
            if (!lights.ContainsKey(index) && !IsShadowGated(index)) { stale = true; break; }
        if (stale)
            foreach (int index in published.Keys.Where(index => !lights.ContainsKey(index) && !IsShadowGated(index)).ToArray())
            {
                published[index].Light.Dispose();
                published.Remove(index);
            }
    }

    bool IsShadowGated(int index)
    {
        if (selection is not { HasResult: true } || shadowCapable is null) return false;
        shadowCapableIndices ??= shadowCapable.Select(pair => pair.Index).ToHashSet();
        return shadowCapableIndices.Contains(index);
    }

    // The slot's value to the engine, with the selection's shadow choice for a shadow capable light.
    void Publish(int index, WorldLightDescription baseline, WorldLightDescription value, bool scripted)
    {
        if (baseline.CastShadows && selection is { HasResult: true })
        {
            bool shadowed = selection.TryGetShadow(index, out _);
            if (value.CastShadows != shadowed) value = value with { CastShadows = shadowed };
        }
        if (published.TryGetValue(index, out var current))
        {
            if (current.Value == value)
            {
                if (current.Scripted != scripted) published[index] = (current.Light, value, scripted);
                return;
            }
            using (T6Profile.Scope(T6ProfileScopes.ClientPrimarylightsUpdate)) current.Light.Update(value);
            published[index] = (current.Light, value, scripted);
            ++PrimaryLightCalls;
        }
        else if (value != baseline)
        {
            using (T6Profile.Scope(T6ProfileScopes.ClientPrimarylightsUpdate)) published.Add(index, (sink.Add(value), value, scripted));
            ++PrimaryLightCalls;
        }
    }

    /// <summary>The slot's GfxLight as a description, on the slot's authored description (see the header).</summary>
    internal static WorldLightDescription Describe(WorldLightDescription authored, T6ClientScriptWorld.ScriptPrimaryLight light,
        Action<string, string> note)
    {
        Vector3 color = light.Color;
        if (!float.IsFinite(color.X) || !float.IsFinite(color.Y) || !float.IsFinite(color.Z))
            throw new InvalidDataException($"CG_PrimaryLight produced a non-finite colour {color}");
        if (color.X < 0f || color.Y < 0f || color.Z < 0f)
        {
            note("negative", $"PORT-DIVERGENCE colour {color} has a negative channel (frameInterpolation above 1); published as 0");
            color = Vector3.Max(color, Vector3.Zero);
        }
        var value = authored with { LinearColor = color };
        if (light.Exponent > 0)
        {
            float falloffExponent = light.Exponent;
            if (falloffExponent > 64f)
            {
                note("exponent", $"PORT-DIVERGENCE exponent {light.Exponent} exceeds engine maximum 64; clamped to 64");
                falloffExponent = 64f;
            }
            value = value with
            {
                Attenuation = authored.Attenuation with
                {
                    Model = WorldLightAttenuationModel.Exponent,
                    FalloffExponent = falloffExponent,
                },
            };
        }
        else if (light.Exponent < 0)
        {
            note("exponent", $"PORT-DIVERGENCE negative exponent {light.Exponent} (frameInterpolation above 1); keeping authored attenuation");
        }
        if (light.Radius > 0f)
            value = value with { Enabled = true, AttenuationRadius = light.Radius };
        else
        {
            if (!float.IsFinite(light.Radius) && !float.IsNegativeInfinity(light.Radius))
                throw new InvalidDataException($"CG_PrimaryLight produced a non-finite radius {light.Radius}");
            value = value with { Enabled = false, AttenuationRadius = 0f };
        }
        if (light.Origin is { } origin) value = value with { Position = origin };
        if (authored.Kind == WorldLightKind.Spot)
        {
            if (light.Dir is { } dir) value = value with { Direction = -dir };
            float outer = ConeAngle(light.CosHalfFovOuter), inner = ConeAngle(light.CosHalfFovInner);
            if (!(outer > 0f) || outer > 89f || !(inner >= 0f) || inner > outer)
                throw new InvalidDataException($"primary light cone outer {outer} / inner {inner} degrees (cosines " +
                    $"{light.CosHalfFovOuter} / {light.CosHalfFovInner}) is outside 0 <= inner <= outer <= 89");
            value = value with { OuterConeAngle = outer, InnerConeAngle = inner };
        }
        return value;
    }

    /// <summary>acos of a half-angle cosine in degrees: G-B6a's conversion (T6WorldLights.ConeAngle), so an unchanged
    /// cosine gives exactly the authored angle.</summary>
    internal static float ConeAngle(float cosine) =>
        (float)(Math.Acos(Math.Clamp((double)cosine, -1.0, 1.0)) * (180.0 / Math.PI));

    void Once(int index, string kind, string text)
    {
        if (logged.Add((index, kind))) log(text);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        var errors = new List<Exception>();
        foreach (var (light, _, _) in published.Values)
            try { light.Dispose(); }
            catch (Exception error) { errors.Add(error); }
        published.Clear();
        if (errors.Count != 0) throw new AggregateException("Primary light retirement failed.", errors);
    }
}
