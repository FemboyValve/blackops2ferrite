using System.Numerics;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("authored-fx-light")]
    static void CheckAuthoredFxLight(T6HudRig rig)
    {
        foreach (var fixture in new (float Radius, Vector4 Color, float ExpectedRadius, uint[] Bits)[]
        {
            (100, new(.01f, .02f, .03f, .5f), 100, [1011541464, 1019930072, 1024994402]),
            (100, new(.5f, .25f, 1, .5f), 100, [1079717274, 1062232946, 1098907648]),
            (100000, new(1, 1, 1, 2), 10000, [1115684864, 1115684864, 1115684864])
        })
        {
            var light = T6FxLight.Evaluate(new(1, 2, 3), fixture.Radius, fixture.Color)!.Value;
            rig.Check(light.Radius == fixture.ExpectedRadius && light.Origin == new Vector3(1, 2, 3),
                "actual00726240 source radius clamp and supplied origin");
            for (int lane = 0; lane < 3; ++lane)
                rig.Check(BitConverter.SingleToUInt32Bits(light.LinearColor[lane]) == fixture.Bits[lane],
                    $"actual00726240 linear light radiance lane={lane}");
        }
        rig.Check(T6FxLight.Evaluate(Vector3.Zero, 0, Vector4.One) is null,
            "actual00726240 rejects nonpositive radius");
        Vector4[] planes = [new(1, 0, 0, 0), new(0, 1, 0, 0), new(0, 0, 1, 0),
            new(-1, 0, 0, -100), new(0, -1, 0, -100), new(0, 0, -1, -100)];
        rig.Check(T6FxLight.Culled(new(-10, 20, 20), 10, 0, planes), "source light sphere touching a plane is culled inclusively");
        rig.Check(!T6FxLight.Culled(new(-9, 20, 20), 10, 0, planes), "source light sphere crossing a plane remains visible");
        rig.Check(T6FxLight.Culled(new(20, 20, 110), 10, 0, planes), "source light camera far plane participates normally");
        rig.Check(!T6FxLight.Culled(new(20, 20, 110), 10, 0x800, planes), "source flag0x800 skips only the sixth plane");
        rig.Check(!T6FxLight.Culled(Vector3.Zero, 1, 0, []), "source zero-plane camera does not cull");
        bool invalidCamera = false;
        try { T6FxLight.Culled(Vector3.Zero, 1, 0x800, []); } catch (ArgumentException) { invalidCamera = true; }
        rig.Check(invalidCamera, "source flagged camera cannot substitute missing planes");
    }
}
