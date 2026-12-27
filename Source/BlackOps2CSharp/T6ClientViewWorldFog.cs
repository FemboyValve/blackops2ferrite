using System.Numerics;
using Ferrite.Managed;
using T6.Content;
using T6.Content.LuiCod;

namespace T6.Game;

/// <summary>
/// The fog code constants of the rendered view as the material parameter collection <see cref="Collection"/>: every
/// material that declares them as collection parameters (the sky, T6SkyShader.Parameters) reads the values the retail
/// renderer would set for this frame. Parameter names are the retail shader constant names.
/// </summary>
internal static class T6WorldFogParameters
{
    internal const string Collection = "T6WorldFog";

    internal static void Publish(in T6ClientFog.Constants fog)
    {
        var collection = Engine.MaterialParameterCollections.GetInstance(Collection);
        collection.SetVectorParameterValue("fogColor", fog.FogColor);
        collection.SetVectorParameterValue("fogConsts", fog.FogConsts);
        collection.SetVectorParameterValue("fogConsts2", fog.FogConsts2);
        collection.SetVectorParameterValue("sunFogDir", fog.SunFogDirection);
        collection.SetVectorParameterValue("sunFogColor", fog.SunFogColor);
        collection.SetVectorParameterValue("sunFog", fog.SunFog);
    }
}

// The gameplay client's world fog: one refdef fog owner per allocated cgame world, run per rendered frame like the
// exposure owner (R_RenderScene: R_UpdateWorldFrameFog, R_UpdateFrameFog; R_SetFrameFog on the backend). Its inputs are
// the cgame's refdef: time (cg.time), worldFogMode (refdefWorldFogMode), playerTeleported, and the initialization
// boundaries of R_InitModifierVolumes (the cgame's modifier-volume lifecycle). refdef.worldFogSnapTransition is set only
// by the demo player switch, which this client does not have.
//
// One frame's GfxFog record has two consumers, both fed here from the same record: the transcribed retail kernels (sky,
// lprobe, cloth, tile blend, FX) read R_SetFrameFog's constants from the T6WorldFog collection, and the engine-lit
// families read the record as the view's height fog through the view's one post-process writer (T6ViewPostProcess,
// G-B14h), which rebuilds the same constants on the engine side (Docs/Status/G-E18.md mapping).
internal sealed class T6ClientViewWorldFog
{
    readonly T6ViewWorldFog fog;
    readonly T6LiveSession session;
    readonly LuiCodCgame cg;
    readonly T6ViewPostProcess view;
    readonly Action<string>? log;
    long epoch;
    (short Volume, short Modifier, ushort Bank) logged = (short.MinValue, short.MinValue, 0);
    internal T6ClientFog.Constants Latest { get; private set; }
    /// <summary>The GfxFog record <see cref="Latest"/> was built from (what R_SetFrameFog read; the view's height fog).</summary>
    internal T6ClientFog.Settings LatestSettings { get; private set; }
    /// <summary>Whether <see cref="Latest"/> is a rendered frame's constants (R_SetFrameFog ran once).</summary>
    internal bool HasLatest { get; private set; }

    T6ClientViewWorldFog(T6ViewWorldFog fog, T6LiveSession session, LuiCodCgame cg, T6ViewPostProcess view, Action<string>? log)
    {
        this.fog = fog; this.session = session; this.cg = cg; this.view = view; this.log = log;
    }

    /// <summary>
    /// The world fog owner of the session's cgame; <paramref name="view"/> is the view's post-process owner that carries
    /// the frame fog to the engine, <paramref name="log"/> hears each change of selected volume.
    /// </summary>
    internal static T6ClientViewWorldFog Capture(T6LiveSession session, T6ViewPostProcess view, Action<string>? log = null)
    {
        ArgumentNullException.ThrowIfNull(view);
        var zone = session.Database.Zone(session.Map) ??
            throw new InvalidDataException($"World fog map zone is not retained: {session.Map}");
        var cg = session.Client.ClientEngine.cgArray ?? throw new InvalidOperationException("World fog has no allocated cgame owner.");
        return new(T6ViewWorldFog.Capture(session.Database.Memory, T6WorldSky.GfxWorldOf(zone)), session, cg, view, log);
    }

    /// <summary>
    /// One rendered frame at the final source view origin; publishes the constants to the T6WorldFog collection and the
    /// record to the view's height fog (re-submitted only when it changed).
    /// </summary>
    internal void Frame(Vector3 actualFinalSourceOrigin)
    {
        using (session.Client.Enter())
        {
            if (!ReferenceEquals(cg, session.Client.ClientEngine.cgArray))
                throw new InvalidOperationException("World fog cannot render a retired cgame world.");
            if (cg.ModifierVolumesLifecycle.Latest is not { } boundary) return; // before CG_Init's boundary: no refdef
            if (boundary.Epoch != epoch)
            {
                fog.Initialize(boundary.Origin);
                epoch = boundary.Epoch;
            }
            // R_UpdateWorldFrameFog + R_UpdateFrameFog: the frame's GfxFog; R_SetFrameFog 008db110: its constants.
            LatestSettings = fog.UpdateSettings(actualFinalSourceOrigin, cg.time, cg.refdefWorldFogMode, cg.playerTeleported, cg.Fog);
            Latest = T6ClientFog.BuildFrameConstants(LatestSettings, actualFinalSourceOrigin);
            HasLatest = true;
            var selected = (fog.CurrentVolume, fog.CurrentModifierVolume, cg.refdefWorldFogMode);
            if (log is not null && selected != logged)
            {
                logged = selected;
                log(System.FormattableString.Invariant(
                    $"T6 world fog: volume={fog.CurrentVolume}/{fog.VolumeCount} modifier={fog.CurrentModifierVolume}/{fog.ModifierVolumeCount} bank={cg.refdefWorldFogMode} at {actualFinalSourceOrigin}; fogColor={Latest.FogColor} fogConsts={Latest.FogConsts}"));
            }
        }
        T6WorldFogParameters.Publish(Latest);
        view.PublishFog(LatestSettings);
    }
}
