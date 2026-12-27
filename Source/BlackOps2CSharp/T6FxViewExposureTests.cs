using System.Numerics;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("authored-fx-exposure")]
    static void CheckAuthoredFxExposure(T6HudRig rig)
    {
        static uint Bits(float v) => BitConverter.SingleToUInt32Bits(v);
        foreach (var c in new (float Old, float Target, uint Exposure, uint Linear)[]
        {
            (5, 2, 0x4099999a, 0x3d13088b), (2, 5, 0x4009999a, 0x3e66b859),
            (2, 2, 0x40000000, 0x3e800000), (-3, -5, 0xc0488889, 0x410c64c4)
        })
        {
            var owner = new T6FxViewExposure(c.Target,
                [new(0, c.Old, 1, 1, 0, 0)], [new(1, 0, 0, 0)]);
            rig.Check(owner.Initialize(Vector3.Zero) == c.Old, "original exposure initialization uses authored raw value");
            var sample = owner.Update(Vector3.UnitX, false, false, 0);
            rig.Check(Bits(sample.Exposure) == c.Exposure && Bits(sample.LinearExposure) == c.Linear,
                "original00728ca0 exposure adaptation and CRT power bits");
        }
        var volumes = new T6FxViewExposure.Volume[]
        {
            new(0x100, 10, 1, 1, 0, 0), new(0x20000, 3, .01f, .01f, .25f, 4)
        };
        var planes = new Vector4[] { new(0,0,0,-9), new(0,0,0,1), new(0,0,0,-2) };
        var captured = new T6FxViewExposure(99, volumes, planes);
        volumes[1] = default; planes[0] = default;
        var found = captured.Find(Vector3.Zero);
        rig.Check(found.Index == 1 && found.Feather == -9, "original selector carries feather from rejected volume and owns map data");
        rig.Check(captured.Initialize(Vector3.Zero) == 3, "initial exposure does not apply feather adjustment");
        var feathered = captured.Update(Vector3.Zero, true, false, 0);
        rig.Check(feathered.Exposure == -6, "negative feather product is not floored at zero");
        var floor = new T6FxViewExposure(99, [new(0,3,.01f,.01f,.25f,4)], [new(0,0,0,-2)]);
        floor.Initialize(Vector3.Zero);
        var floorSample = floor.Update(Vector3.Zero, false, false, 0);
        rig.Check(Bits(floorSample.Exposure) == 0x3f800000 && Bits(floorSample.LinearExposure) == 0x3f000000,
            "source volume target and adaptation rate floor");
        foreach (var c in new (float Exposure, uint Remap)[]
        {
            (-4.125f,0x408b95c2),(-1.25f,0x3f1837f0),(.1f,0x3e6edb41),(.1234567f,0x3e6b011a),
            (1.5f,0x3db504f3),(2.7182817f,0x3d1b9a27),(4.25f,0x3c5744fd),(7.77f,0x3a961f72)
        })
            rig.Check(Bits(T6FxViewExposure.Remap(c.Exposure)) == c.Remap,
                "original00728de0 narrows power before reciprocal");
        var tweak = floor.Update(Vector3.Zero, false, true, .1234567f);
        rig.Check(tweak.Exposure == 1 && tweak.LinearExposure == .5f && Bits(tweak.ExposureRemap) == 0x3e6b011a,
            "postFx tweak preserves actual refdef exposure and linear exposure");
        bool unavailable = false;
        try { new T6FxViewExposure(0, [], []).Update(Vector3.Zero, false, false, 0); }
        catch (InvalidOperationException) { unavailable = true; }
        rig.Check(unavailable, "missing view initialization cannot silently invent exposure state");
        var frames = new T6FxViewExposure(4.375f,
            [new(0,3.25f,1,1,0,0),new(0x10000,-1.125f,1,1,0,0)],
            [new(1,0,0,0),new(1,0,0,-1)]);
        frames.Initialize(Vector3.Zero);
        T6FxViewExposure.Sample retained = default;
        for (int i = 0; i < 120; ++i)
            retained = frames.Update(i < 60 ? Vector3.UnitX : new(2,0,0),false,false,0);
        rig.Check(Bits(retained.Exposure) == 0x4083fe96 && Bits(retained.LinearExposure) == 0x3d6ac7f8,
            "120 original source frames preserve exact retained adaptation bits without delta-time scaling");
        foreach (var world in rig.Game.Database.AssetsOfType(T6.Content.Loader.XAssetType.GfxWorld))
        {
            var map = T6FxViewExposure.Capture(rig.Game.Database.Memory,world.Header);
            float initial = map.Initialize(Vector3.Zero);
            var actual = map.Update(Vector3.Zero,true,false,0);
            rig.Check(float.IsFinite(initial) && float.IsFinite(actual.Exposure) && actual.LinearExposure > 0,
                "actual loaded map exposure tables capture into an owned view state");
        }
    }
}
