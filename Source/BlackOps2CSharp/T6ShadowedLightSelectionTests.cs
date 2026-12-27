using System.Numerics;

namespace T6.Game;

internal static class T6ShadowedLightSelectionTests
{
    // R_ChooseShadowedLights (t6zm 008a7f00) over synthetic GfxLights: the score, the cullDist / shadow map volume filter,
    // the sm_maxLights cut, the history (a full history keeps its lights while they fade out) and the dvar gates.
    [HudSuite("client-shadowed-light-selection")]
    static void Selection(T6HudRig rig)
    {
        var view = new T6ShadowedLightSelection.View(Vector3.Zero, Vector3.UnitX, 100);
        var settings = new T6ShadowedLightSelection.Settings(true, true, 2, 1f);

        // R_ShadowedSpotLightScore: luminance weights, radius, and the distance from the pulled-back light origin to the
        // point 64 units ahead of the eye.
        var probe = new T6ShadowedLightSelection.Light(2, true, 0, 1000, Vector3.One, Vector3.Zero, new(64, 0, 0), 100f);
        rig.Check(MathF.Abs(T6ShadowedLightSelection.Score(view, probe) - 100f) < 1e-3f,
            "a light at the eye point scores luminance (1.0) * radius / (0 + 1)");
        var pulledBack = probe with { Dir = new(0, 0, 1), Origin = new(64, 0, 25) };
        // back = radius * -0.125 = -12.5: the origin moves 12.5 along -dir (z 25 -> 12.5); the distance is 12.5.
        rig.Check(MathF.Abs(T6ShadowedLightSelection.Score(view, pulledBack) - 100f / 13.5f) < 1e-3f,
            "the score measures from origin + dir * radius * -0.125");

        // Lights 2..5 are spots 100 units ahead, brighter first; 6 is out of its cullDist; 7 and 8 sit in shadow map volumes.
        T6ShadowedLightSelection.Light Spot(float brightness, short cull = 1000, byte volume = 0) =>
            new(2, true, volume, cull, new(brightness), Vector3.Zero, new(100, 0, 0), 100f);
        T6ShadowedLightSelection.Light[] lights =
        [
            default, new(1, true, 0, 1000, Vector3.One, Vector3.Zero, Vector3.Zero, 100f) /* the sun */,
            Spot(4), Spot(3), Spot(2), Spot(1),
            Spot(9, cull: 10),
            Spot(8, volume: 1),
            Spot(7, volume: 2),
        ];
        // Volume 0 (index 1 - 1): one plane, the view origin on its negative side. Volume 1: the origin on the positive side.
        uint[] control = [0x8000000u, 0x8000000u | 1u, 0u];
        Vector4[] planes = [new(1, 0, 0, -50), new(1, 0, 0, 50)];
        var selection = new T6ShadowedLightSelection(lights, sunIndex: 1, control, planes);
        var none = new Dictionary<int, T6ClientScriptWorld.ScriptPrimaryLight>();
        rig.Check(!selection.HasResult && !selection.TryGetShadow(2, out _), "no light is gated before the first choice");

        rig.Check(selection.CheckShadowMapVolume(Vector3.Zero, 0) && !selection.CheckShadowMapVolume(Vector3.Zero, 1) &&
            selection.CheckShadowMapVolume(Vector3.Zero, 2) && selection.CheckShadowMapVolume(Vector3.Zero, 77),
            "R_CheckShadowMapVolume: inside every plane passes; a plane the position is in front of fails; a disabled or missing volume passes");

        // t = 100: candidates 2..5 and the volume-0 light 7 (score 8 * 100 / 37); light 6 is beyond its cullDist 10 and
        // light 8 outside its volume. The best two are light 7 and light 2.
        selection.Choose(view, settings, none);
        rig.Check(selection.HasResult && selection.ShadowedCount == 2, "sm_maxLights 2 keeps two lights");
        rig.Check(selection.TryGetShadow(7, out float fade) && selection.TryGetShadow(2, out _) &&
            !selection.TryGetShadow(3, out _) && !selection.TryGetShadow(6, out _) && !selection.TryGetShadow(8, out _),
            "the two best scores outside cullDist / volume exclusions are shadowed");
        rig.Check(MathF.Abs(fade - 0.1f) < 1e-6f, "a new entry starts at (time delta 100 ms * delta_min / sm_spotShadowFadeTime)");

        // The same scene time: only the history is replayed.
        selection.Choose(view, settings with { MaxLights = 0 }, none);
        rig.Check(selection.TryGetShadow(7, out _) && selection.TryGetShadow(2, out _) && selection.ShadowedCount == 2,
            "no scene time change: the history stands whatever sm_maxLights says");

        // t = 116: the shadowed pair goes dark in the script lights, but a full history keeps its entries (they only start
        // to fade out); the brighter newcomers wait.
        var dark = new Dictionary<int, T6ClientScriptWorld.ScriptPrimaryLight>
        {
            [7] = new(Vector3.Zero, null, null, 100f, 0f, 0f, 0), [2] = new(Vector3.Zero, null, null, 100f, 0f, 0f, 0),
        };
        selection.Choose(view with { Time = 116 }, settings, dark);
        rig.Check(selection.TryGetShadow(7, out _) && selection.TryGetShadow(2, out _) && !selection.TryGetShadow(3, out _) &&
            !selection.TryGetShadow(4, out _), "a full history keeps its fading lights; the new best lights wait for an entry");

        // t = 1116: the fade step is 1 (clamped), the fading entries drop below 0.01 and the best lights enter.
        selection.Choose(view with { Time = 1116 }, settings, dark);
        rig.Check(selection.ShadowedCount == 2 && selection.TryGetShadow(3, out float entered) && selection.TryGetShadow(4, out _) &&
            !selection.TryGetShadow(7, out _) && !selection.TryGetShadow(2, out _) && MathF.Abs(entered - 1f) < 1e-6f,
            "after the fade out the next two scores take the entries");

        // sm_enable off: R_ChooseShadowedLights is not called, nothing is shadowed (and the history is kept).
        selection.Choose(view with { Time = 1200 }, settings with { ShadowMapsEnabled = false }, dark);
        rig.Check(selection.HasResult && selection.ShadowedCount == 0, "sm_enable 0 shadows nothing");

        // sm_spotEnable off: no candidates; the existing entries only fade out.
        var fresh = new T6ShadowedLightSelection(lights, 1, control, planes);
        fresh.Choose(view, settings with { SpotEnabled = false }, none);
        rig.Check(fresh.ShadowedCount == 0, "sm_spotEnable 0 adds no candidate");
        rig.Check(fresh.TryGetShadow(-1, out _) == false && fresh.TryGetShadow(99, out _) == false, "an index outside the lights is not shadowed");
    }
}
