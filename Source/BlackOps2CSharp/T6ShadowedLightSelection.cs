using System.Numerics;
using Ferrite.Managed;
using T6.Content;
using T6.Content.Gsc;
using T6.Content.Loader;

namespace T6.Game;

// ============================================================================
// R_ChooseShadowedLights (t6zm 008a7f00, Rr/gfx_d3d_r_primarylights.cpp:8): which primary lights draw a spot shadow
// this frame. Retail does not shadow every light with canUseShadowMap: it keeps a per-client history of at most
// sm_maxLights (registered 4, domain 0..4) shadowed lights and refreshes it once per scene time:
//
//   1. Filter (lights marked used by the frame's lit surfaces): a light of type other than 1 / 6 loses the shadow when
//      the view origin is farther from the light origin than (float)cullDist (squared compare), or when its
//      shadowmapVolume is nonzero and R_CheckShadowMapVolume (0088d2d0) puts the view origin outside the volume
//      (shadowmapVolume - 1 indexes GfxWorld.shadowMapVolumes; every plane of the volume must have the view origin
//      on its negative side).
//   2. R_FadeOutShadowHistoryEntries (008a7ea0): each entry not yet fading is flagged fading; an entry already fading
//      loses `fadeDelta` and is removed (swapped with the last entry) when its fade drops below 0.01.
//      fadeDelta = (float)(time - lastUpdateTime) * (delta_min 0.001 / sm_spotShadowFadeTime), clamped to 1; a time
//      difference below 0 is read as unsigned (+2^32).
//   3. R_AddPotentiallyShadowedLight (008a7da0): a surviving light with canUseShadowMap (sm_spotEnable permitting;
//      index 0 and the sun never) is a candidate scored by R_ShadowedSpotLightScore (008a7cb0). Candidates stay
//      sorted by score descending (an equal score goes after the earlier one) and are cut to sm_maxLights.
//   4. Each candidate already in the history stops fading and gains `fadeDelta` (clamped to 1); a new one takes an
//      entry (fade = fadeDelta) while the history holds fewer than sm_maxLights entries.
//   5. R_AddSpotShadowsForLight (008d9140) runs for every history entry (fading ones included) with its fade.
//
// Without a scene-time change since the last refresh only step 5 runs. With sm_enable off the function is not called
// and no light is shadowed.
//
// Data. The per-light fields are GfxLight's, which R_InitPrimaryLights (008a8b80) copies from comWorld.primaryLights:
// type, canUseShadowMap, shadowmapVolume, cullDist, color, dir, origin, radius. They are read from the loaded level
// zone here, not through the WJ01 world record: WJ01 is the engine's neutral format and carries no field for
// shadowmapVolume or the volume planes, and cullDist is a selection input the engine would only duplicate. A script
// light (CG_PrimaryLight) overrides colour, radius and, where it writes them, origin and dir; that is the value the
// front end's copy of refdef.primaryLights holds. ComPrimaryLight.priority has no reader in the retail renderer
// (R_InitPrimaryLights does not copy it into GfxLight), so it takes no part in the choice.
//
// PORT-DIVERGENCE:
//   * "used" lights. Retail only considers lights its frame's visible lit surfaces were assigned (shadowableLightIsUsed,
//     R_UpdateCachedLightUsage); the engine does not report per-light surface usage, so every light is treated as
//     used. cullDist and the volume test still bound the candidates exactly as retail does.
//   * The fade value (GfxSpotShadow.fade) is the shadow's strength in retail's lookup; the engine has no per-light
//     shadow strength. An entry is shadowed at full strength from its first frame in the history until the end of its
//     fade out, so the set of shadowed lights per frame matches retail's, the blend does not.
//   * The emissive spot light (frontEndDataOut->emissiveSpotLightShadowableLightIndex, scored 1e8) is a dynamic scene
//     light beyond the primary lights; it has no primary light index here.
// ============================================================================
internal sealed class T6ShadowedLightSelection
{
    /// <summary>sm_enable, sm_spotEnable, sm_maxLights and sm_spotShadowFadeTime as the client holds them.</summary>
    internal readonly record struct Settings(bool ShadowMapsEnabled, bool SpotEnabled, int MaxLights, float SpotShadowFadeTime);

    /// <summary>The rendered view: viewParms.origin, viewParms.axis[0] and sceneDef.time.</summary>
    internal readonly record struct View(Vector3 Origin, Vector3 Forward, int Time);

    /// <summary>The GfxLight fields R_ChooseShadowedLights reads.</summary>
    internal readonly record struct Light(byte Type, bool CanUseShadowMap, byte ShadowmapVolume, short CullDist,
        Vector3 Color, Vector3 Dir, Vector3 Origin, float Radius);

    /// <summary>GfxShadowedLightHistory.entries capacity (the history is 0x28 bytes: two words and four 8-byte entries).</summary>
    internal const int HistoryCapacity = 4;

    const float DeltaMin = 0.001f;              // delta_min (0.001 in the initialized data image)
    const float FadeRemoved = 0.01f;            // the threshold of R_FadeOutShadowHistoryEntries
    const float EyeOffset = 64f;                // ACTOR_EYE_OFFSET (0x42800000)
    const float ScoreDirection = -0.125f;       // 0xbe000000
    const float TwoPow32 = 4294967296f;         // 0x4f800000
    const uint VolumeEnabled = 0x8000000;       // GfxShadowMapVolume.control bit 27

    // vec3_colorintensity (com_vector4_const.obj 00abe2a0): the luminance weights.
    static readonly Vector3 ColorIntensity = new(0.299f, 0.587f, 0.114f);

    readonly Light[] lights;
    readonly int sunIndex;
    readonly uint[] volumeControl;
    readonly Vector4[] volumePlanes;

    // s_shadowHistory[localClientNum]: lastUpdateTime, entryCount and entries[].
    int lastUpdateTime;
    int entryCount;
    readonly byte[] entryLight = new byte[HistoryCapacity];
    readonly bool[] entryFadingOut = new bool[HistoryCapacity];
    readonly float[] entryFade = new float[HistoryCapacity];

    // The candidates of one refresh (GfxCandidateShadowedLight local_2c[5]).
    readonly int[] candidateLight = new int[HistoryCapacity + 1];
    readonly float[] candidateScore = new float[HistoryCapacity + 1];

    // frontEndDataOut->shadowableLightHasShadowMap for the spot shadows: the fade per light, -1 for none.
    readonly float[] shadowFade;
    int shadowedCount;

    /// <summary>True once <see cref="Choose"/> has run: until then no light's shadow is gated.</summary>
    internal bool HasResult { get; private set; }

    /// <summary>The number of lights that draw a spot shadow in the last <see cref="Choose"/>.</summary>
    internal int ShadowedCount => shadowedCount;

    /// <param name="lights">GfxLight[0 .. primaryLightCount) as R_InitPrimaryLights leaves them.</param>
    /// <param name="sunIndex">GfxWorld.sunPrimaryLightIndex.</param>
    /// <param name="volumeControl">GfxWorld.shadowMapVolumes[].control.</param>
    /// <param name="volumePlanes">GfxWorld.shadowMapVolumePlanes[].plane.</param>
    internal T6ShadowedLightSelection(Light[] lights, int sunIndex, uint[] volumeControl, Vector4[] volumePlanes)
    {
        this.lights = lights ?? throw new ArgumentNullException(nameof(lights));
        this.sunIndex = sunIndex;
        this.volumeControl = volumeControl ?? throw new ArgumentNullException(nameof(volumeControl));
        this.volumePlanes = volumePlanes ?? throw new ArgumentNullException(nameof(volumePlanes));
        // R_CheckShadowMapVolume does not bound the plane run; the port fails loudly on a volume that leaves the array.
        for (int volume = 0; volume < volumeControl.Length; ++volume)
        {
            uint control = volumeControl[volume];
            if ((control & VolumeEnabled) == 0) continue;
            long end = (long)(control & 0xffff) + (control >> 16 & 0xff) + 1;
            if (end > volumePlanes.Length)
                throw new InvalidDataException($"shadow map volume {volume} (control {control:x8}) reads planes up to {end}, " +
                    $"but GfxWorld holds {volumePlanes.Length}");
        }
        shadowFade = new float[lights.Length];
        Array.Fill(shadowFade, -1f);
    }

    /// <summary>GfxLight[] / volumes of the loaded level, the way R_InitPrimaryLights builds them (null: no level zone).</summary>
    internal static T6ShadowedLightSelection? Create(XAssetDatabase database)
    {
        var zone = database.LevelZone;
        if (zone == null) return null;
        // The same ComWorld the script light code reads (T6ClientScriptWorld.ComWorldHeader); the GfxWorld is the one
        // of that map (Com_GetBspFilename names both).
        uint comWorld = zone.OfType(XAssetType.ComWorld).FirstOrDefault()?.Header ?? 0;
        if (comWorld == 0) return null;
        var memory = database.Memory;
        string name = zone.String(memory.U32(comWorld + L.ComWorld.name));
        uint gfxWorld = database.Find(XAssetType.GfxWorld, name)?.Header ??
            throw new InvalidDataException($"The level has a ComWorld '{name}' but no GfxWorld of that name (rgp.world).");
        uint count = memory.U32(gfxWorld + L.GfxWorld.primaryLightCount);
        if (count != memory.U32(comWorld + L.ComWorld.primaryLightCount))
            throw new InvalidDataException($"GfxWorld.primaryLightCount {count} != ComWorld.primaryLightCount " +
                $"{memory.U32(comWorld + L.ComWorld.primaryLightCount)} (R_InitPrimaryLights loops the GfxWorld count over comWorld)");
        uint source = memory.U32(comWorld + L.ComWorld.primaryLights);
        if (count != 0 && source == 0) throw new InvalidDataException("ComWorld has primary lights but no primaryLights array");
        var lights = new Light[count];
        for (uint i = 0; i < count; ++i)
        {
            uint light = source + i * L.ComPrimaryLight.Size;
            Vector3 Vec(int at) => new(memory.F32(light + (uint)at), memory.F32(light + (uint)at + 4), memory.F32(light + (uint)at + 8));
            lights[i] = new(memory.U8(light + L.ComPrimaryLight.type), memory.U8(light + L.ComPrimaryLight.canUseShadowMap) != 0,
                memory.U8(light + L.ComPrimaryLight.shadowmapVolume), memory.I16(light + L.ComPrimaryLight.cullDist),
                Vec(L.ComPrimaryLight.color), Vec(L.ComPrimaryLight.dir), Vec(L.ComPrimaryLight.origin),
                memory.F32(light + L.ComPrimaryLight.radius));
        }
        uint volumeCount = memory.U32(gfxWorld + L.GfxWorld.shadowMapVolumeCount);
        var control = new uint[volumeCount];
        uint volumes = memory.U32(gfxWorld + L.GfxWorld.shadowMapVolumes);
        if (volumeCount != 0 && volumes == 0) throw new InvalidDataException("GfxWorld has shadow map volumes but no array");
        for (uint i = 0; i < volumeCount; ++i)
            control[i] = memory.U32(volumes + i * L.GfxShadowMapVolume.Size + L.GfxShadowMapVolume.control);
        uint planeCount = memory.U32(gfxWorld + L.GfxWorld.shadowMapVolumePlaneCount);
        var planes = new Vector4[planeCount];
        uint planeSource = memory.U32(gfxWorld + L.GfxWorld.shadowMapVolumePlanes);
        if (planeCount != 0 && planeSource == 0) throw new InvalidDataException("GfxWorld has shadow map volume planes but no array");
        for (uint i = 0; i < planeCount; ++i)
        {
            uint plane = planeSource + i * L.GfxVolumePlane.Size + L.GfxVolumePlane.plane;
            planes[i] = new(memory.F32(plane), memory.F32(plane + 4), memory.F32(plane + 8), memory.F32(plane + 12));
        }
        return new(lights, unchecked((int)memory.U32(gfxWorld + L.GfxWorld.sunPrimaryLightIndex)), control, planes);
    }

    /// <summary>sm_enable, sm_spotEnable, sm_maxLights and sm_spotShadowFadeTime of the client's dvars.</summary>
    internal static Settings ReadSettings(T6LiveSession session)
    {
        using (session.Client.Enter())
        {
            var dvars = session.Client.ClientDvars;
            return new(T6.Content.LuiCod.Dvars.Dvar_GetBool(dvars.Dvar_FindVar("sm_enable"u8)),
                T6.Content.LuiCod.Dvars.Dvar_GetBool(dvars.Dvar_FindVar("sm_spotEnable"u8)),
                T6.Content.LuiCod.Dvars.Dvar_GetInt(dvars.Dvar_FindVar("sm_maxLights"u8)),
                T6.Content.LuiCod.Dvars.Dvar_GetFloat(dvars.Dvar_FindVar("sm_spotShadowFadeTime"u8)));
        }
    }

    /// <summary>The scene view of a rendered camera: viewParms.origin and axis[0] (AnglesToAxis of the camera's view angles,
    /// as T6ClientViewCollection.ForwardZ) at the scene time.</summary>
    internal static View ViewOf(in MinimalViewInfo camera, int time)
    {
        Span<float> axis = stackalloc float[9];
        GscBuiltinsCommon.AnglesToAxis([camera.Rotation.Pitch, camera.Rotation.Yaw, camera.Rotation.Roll], axis);
        return new(camera.Location, new(axis[0], axis[1], axis[2]), time);
    }

    /// <summary>Whether <paramref name="index"/> draws a spot shadow in the last <see cref="Choose"/>
    /// (frontEndDataOut->shadowableLightHasShadowMap), and the history fade it carries.</summary>
    internal bool TryGetShadow(int index, out float fade)
    {
        fade = -1f;
        if ((uint)index >= (uint)shadowFade.Length) return false;
        fade = shadowFade[index];
        return fade >= 0f;
    }

    /// <summary>R_ChooseShadowedLights for one rendered view.</summary>
    /// <param name="script">cg.refdef.primaryLights where CG_PrimaryLight replaced a slot (colour, radius, origin, dir).</param>
    internal void Choose(in View view, in Settings settings,
        IReadOnlyDictionary<int, T6ClientScriptWorld.ScriptPrimaryLight> script)
    {
        Array.Fill(shadowFade, -1f);
        shadowedCount = 0;
        HasResult = true;
        // Not called at all with sm_enable off: no shadow map is made (the history is left as it is).
        if (!settings.ShadowMapsEnabled) return;

        // sm_maxLights is registered 0..4; the history holds four entries and the candidate list five (the port clamps
        // a value outside the domain where retail would write past its arrays).
        int maxLights = Math.Clamp(settings.MaxLights, 0, HistoryCapacity);
        int delta = view.Time - lastUpdateTime;
        if (delta != 0)
        {
            int candidates = 0;
            for (int index = 0; index < lights.Length; ++index)
            {
                // R_AddPotentiallyShadowedLight: index 0 is "no light"; the sun is the sun shadow's.
                if (index == 0 || index == sunIndex) continue;
                Light light = Effective(index, script);
                // The filter of R_ChooseShadowedLights (lights of type 1 and 6 are not filtered), then the checks of
                // R_AddPotentiallyShadowedLight.
                if (light.Type != 1 && light.Type != 6 && IsCulled(view.Origin, light)) continue;
                if (!light.CanUseShadowMap || !settings.SpotEnabled) continue;
                candidates = AddCandidate(index, Score(view, light), candidates, maxLights);
            }
            lastUpdateTime = view.Time;
            float fadeDelta = FadeDelta(delta, settings.SpotShadowFadeTime);
            FadeOutHistory(fadeDelta);
            for (int candidate = 0; candidate < candidates; ++candidate)
                AddToHistory(candidateLight[candidate], fadeDelta, maxLights);
        }

        // R_AddSpotShadowsForLight for every entry, fading ones included.
        for (int entry = 0; entry < entryCount; ++entry)
        {
            int index = entryLight[entry];
            if (index >= lights.Length) continue;
            shadowFade[index] = entryFade[entry];
            ++shadowedCount;
        }
    }

    // The light as the front end's copy of refdef.primaryLights holds it.
    Light Effective(int index, IReadOnlyDictionary<int, T6ClientScriptWorld.ScriptPrimaryLight> script)
    {
        Light light = lights[index];
        if (script.TryGetValue(index, out var slot))
            light = light with { Color = slot.Color, Radius = slot.Radius, Dir = slot.Dir ?? light.Dir, Origin = slot.Origin ?? light.Origin };
        return light;
    }

    // (float)cullDist squared against the squared view-to-light distance, then the shadow map volume.
    bool IsCulled(Vector3 viewOrigin, Light light)
    {
        float y = viewOrigin.Y - light.Origin.Y, x = viewOrigin.X - light.Origin.X, z = viewOrigin.Z - light.Origin.Z;
        float cull = light.CullDist;
        if (cull * cull < y * y + x * x + z * z) return true;
        return light.ShadowmapVolume != 0 && !CheckShadowMapVolume(viewOrigin, (uint)light.ShadowmapVolume - 1);
    }

    /// <summary>R_CheckShadowMapVolume (t6zm 0088d2d0): true when the volume is absent / disabled or the position is on the
    /// negative side of every one of its planes.</summary>
    internal bool CheckShadowMapVolume(Vector3 position, uint volumeIndex)
    {
        if (volumeIndex >= (uint)volumeControl.Length) return true;
        uint control = volumeControl[volumeIndex];
        if ((control & VolumeEnabled) == 0) return true;
        uint last = control >> 16 & 0xff;
        for (uint plane = 0; plane < last + 1; ++plane)
        {
            Vector4 p = volumePlanes[(control & 0xffff) + plane];
            if (0f < p.Y * position.Y + position.X * p.X + p.Z * position.Z + p.W)
                return false;
        }
        return true;
    }

    /// <summary>R_ShadowedSpotLightScore (t6zm 008a7cb0): luminance * radius over the distance from the light's pulled-back
    /// origin to the point 64 units ahead of the eye.</summary>
    internal static float Score(in View view, in Light light)
    {
        float y = light.Color.Y * ColorIntensity.Y, x = light.Color.X * ColorIntensity.X, z = light.Color.Z * ColorIntensity.Z;
        float radius = light.Radius;
        float back = radius * ScoreDirection;
        float dy = light.Dir.Y * back + (light.Origin.Y - (view.Forward.Y * EyeOffset + view.Origin.Y));
        float dx = light.Dir.X * back + (light.Origin.X - (view.Forward.X * EyeOffset + view.Origin.X));
        float dz = light.Dir.Z * back + (light.Origin.Z - (view.Forward.Z * EyeOffset + view.Origin.Z));
        float distance = MathF.Sqrt(dy * dy + dx * dx + dz * dz);
        return (z + x + y) * radius / (distance + 1f);
    }

    // R_AddPotentiallyShadowedLight's insertion: sorted by score descending, an equal score after the earlier light,
    // the list cut to sm_maxLights.
    int AddCandidate(int index, float score, int count, int maxLights)
    {
        int at = count;
        while (at != 0 && !(score < candidateScore[at - 1] || score == candidateScore[at - 1]))
        {
            candidateLight[at] = candidateLight[at - 1];
            candidateScore[at] = candidateScore[at - 1];
            --at;
        }
        candidateLight[at] = index;
        candidateScore[at] = score;
        // The list never grows past sm_maxLights (a dvar of 0 keeps it empty).
        return Math.Max(0, Math.Min(count + 1, maxLights));
    }

    static float FadeDelta(int delta, float fadeTime)
    {
        float step = delta;
        if (delta < 0) step += TwoPow32;
        step *= DeltaMin / fadeTime;
        if (0f <= step - 1f) step = 1f;
        return step;
    }

    // R_FadeOutShadowHistoryEntries (008a7ea0).
    void FadeOutHistory(float fadeDelta)
    {
        int visited = 0, at = 0;
        if (entryCount == 0) return;
        do
        {
            if (!entryFadingOut[at])
            {
                entryFadingOut[at] = true;
                ++visited;
                ++at;
            }
            else
            {
                float fade = entryFade[at] - fadeDelta;
                entryFade[at] = fade;
                if (fade < FadeRemoved)
                {
                    --entryCount;
                    entryLight[at] = entryLight[entryCount];
                    entryFadingOut[at] = entryFadingOut[entryCount];
                    entryFade[at] = entryFade[entryCount];
                }
                else
                {
                    ++visited;
                    ++at;
                }
            }
        } while (visited != entryCount);
    }

    // The candidate loop of R_ChooseShadowedLights.
    void AddToHistory(int index, float fadeDelta, int maxLights)
    {
        for (int entry = 0; entry < entryCount; ++entry)
        {
            if (entryLight[entry] != index) continue;
            entryFadingOut[entry] = false;
            float fade = entryFade[entry] + fadeDelta;
            if (0f <= fade - 1f) fade = 1f;
            entryFade[entry] = fade;
            return;
        }
        if (entryCount < maxLights && entryCount < HistoryCapacity)
        {
            entryLight[entryCount] = (byte)index;
            entryFadingOut[entryCount] = false;
            entryFade[entryCount] = fadeDelta;
            ++entryCount;
        }
    }
}
