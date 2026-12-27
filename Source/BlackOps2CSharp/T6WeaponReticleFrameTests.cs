using System.Numerics;
using Ferrite.Managed;
using T6.Content.LuiCod;

namespace T6.Game;

internal static class T6WeaponReticleFrameTests
{
    [HudSuite("weapon-reticle-client")]
    static void CameraPublicationLifecycle(T6HudRig rig)
    {
        var channel = new LuiCodNativeReticleChannel();
        var camera = new MinimalViewInfo(new(10, 20, 30), new(1, 2, 3), 60)
        { SceneClip = new(100, 100, 600, 400, 1280, 720) };
        var frame = new LuiCodNativeReticleFrame(1, camera, [], 0, null, default, new(1280, 720));
        channel.Publish(frame);
        rig.Check(channel.Take(camera with { FieldOfView = 61 }, 1) is null,
            "native reticle rejects a camera from another render transaction");
        rig.Check(channel.Take(camera, 1) is null, "rejected transaction cannot be replayed later");
        channel.Publish(frame);
        rig.Check(ReferenceEquals(channel.Take(camera, 2), frame), "matching published camera consumes immutable commands");
        rig.Check(channel.Take(camera, 2) is null, "one camera consumes only once");
        channel.Publish(frame with { Sequence = 2 });
        rig.Check(channel.Take(camera, 2) is null, "new pending commands cannot replay into an old camera cache frame");
        channel.Publish(frame with { Sequence = 3 });
        rig.Check(channel.Take(camera, 3) is not null, "stationary camera still advances render publication");
        channel.Publish(frame with { Sequence = 4 });
        channel.Retire();
        rig.Check(channel.Take(camera, 4) is null, "world retirement clears pending scope commands");
        channel.Publish(frame with { Sequence = 5 });
        rig.Check(channel.Take(camera, 5) is null, "retired world rejects late camera publication");
        var replacement = new LuiCodNativeReticleChannel();
        replacement.Publish(frame);
        rig.Check(replacement.Take(camera with { SceneClip = null }, 6) is null,
            "scene clip is part of the matching camera transaction");
        replacement.Publish(frame);
        rig.Check(replacement.Take(camera, 1) is not null, "new session owns independent publication history");
    }
}
