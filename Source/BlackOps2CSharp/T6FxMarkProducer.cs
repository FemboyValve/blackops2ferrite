using System.Numerics;
using static T6.Game.T6FxEvaluation;
using static T6.Game.T6FxScheduling;

namespace T6.Game;

// FX_CreateImpactMarkInternal00815a00 selects two distinct authored material
// lanes and initial visual state. This request belongs to the marks scene, not
// the transient particle publication returned by T6FxRuntime.Update.
internal static class T6FxMarkProducer
{
    internal readonly record struct Request(uint WorldMaterial, uint ModelMaterial, Frame Frame,
        float Rotation, uint Color, float Radius, T6FxMarkPool.Fade Fade, int Entity, bool Viewmodel);
    internal static bool WithinRange(bool cameraValid, Vector3 cameraOrigin, float? configuredRange, Vector3 location)
    {
        if (!cameraValid) return true;
        if (configuredRange is not { } range || range <= 0) return false;
        float y = location.Y - cameraOrigin.Y, x = location.X - cameraOrigin.X, z = location.Z - cameraOrigin.Z;
        return y * y + x * x + z * z < range * range;
    }
    internal static bool BloodAllowed(uint flags, bool showBlood, bool matureContentEnabled) =>
        (flags & 0x80000000u) == 0 || showBlood && matureContentEnabled;
    internal static Request Evaluate(T6FxGraph.Element element, Frame played, int seed, int markEntity, bool viewmodel)
    {
        if (element.Type != 11 || element.AssetVisuals.Length == 0 || (element.AssetVisuals.Length & 1) != 0)
            throw new InvalidDataException("FX mark has no authored material-pair visuals.");
        // Mark creation evaluates t=0 with distance/occlusion fade exactly1.
        // Particle lifespan, wind and per-frame scale do not affect this request.
        var visual = T6FxEvaluation.Evaluate(element.Visuals, element.VisualIntervals, 0, seed, 0, 1, element.InitialRotation);
        // FX_GetElemInitialRotation005aab10 evaluates on x87 at53-bit precision
        // until its caller's fstp. A sequence of binary32 particle intermediates
        // changes initial mark rotation by one ULP for legitimate seeds.
        var first = element.Visuals[0];
        double rotation = first.Amplitude.RotationTotal * (double)T6FxRandom.Float(seed + 25) + first.Base.RotationTotal;
        rotation += T6FxRandom.Float(seed + 24) * (double)element.InitialRotation.Amplitude + element.InitialRotation.Base;
        int selected = VisualIndex(seed, element.AssetVisuals.Length / 2) * 2;
        T6FxMarkPool.Fade fade = default;
        if (element.Life.Base > 1 && element.Life.Base > element.AlphaFadeTime)
        {
            int limit = Life(seed, element.Life);
            fade = new(limit, limit - element.AlphaFadeTime);
        }
        return new(element.AssetVisuals[selected + 1], element.AssetVisuals[selected], played,
            (float)rotation, visual.Color, visual.Size.X, fade, markEntity, viewmodel);
    }
}
