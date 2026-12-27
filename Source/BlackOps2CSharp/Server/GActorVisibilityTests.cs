using T6.Content.LuiCod;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("zombies-actor-point-visibility")]
    static void ZombiesActorPointVisibilityRegression(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var game = rig.Game;
        game.G_InitActors();
        uint actor = game.Actor_Alloc();
        game.level_time = 1234;
        game.mem.I32(actor + 0x240) = game.level_time;
        game.WriteVec(actor + 0x244, [0f, 0f, 0f]);
        game.WriteVec(actor + 0x250, [1f, 0f, 0f]);
        try
        {
            foreach (var fixture in T6ZombiesActorVisibilityOracle.Cases)
            {
                float[] point = fixture.Point.Select(BitConverter.UInt32BitsToSingle).ToArray();
                float fov = BitConverter.UInt32BitsToSingle(fixture.Fov);
                float maximum = BitConverter.UInt32BitsToSingle(fixture.Maximum);
                game.LevelF32(GL.level_locals_t.fFogOpaqueDistSqrd) = BitConverter.UInt32BitsToSingle(fixture.Fog);
                float x = point[0] - (fixture.Active ? 1f : 0f);
                float y = point[1] - (fixture.Active ? 2f : 0f);
                float z = point[2] - (fixture.Active ? 3f : 0f);
                float squared = x * x + y * y;
                squared += z * z;
                byte[] before = game.mem.Bytes(actor, ActorSize).ToArray();
                rig.CheckEqual(game.Actor_PointVisibilityPolicy(actor, x, y, z, squared, fov, maximum), fixture.Visible,
                    "point distance, fog and FOV policy matches unchanged ZM00475690 CPU execution");
                rig.Check(game.mem.Bytes(actor, ActorSize).SequenceEqual(before),
                    "same-frame visibility policy preserves complete actor record");
                if (!fixture.Visible)
                {
                    int count = game.mem.I32(actor + 0x430);
                    rig.Check(!game.Actor_CanSeePointEx(actor, point, fov, maximum, 7,
                        fixture.Active ? new float[] { 1f, 2f, 3f } : Array.Empty<float>()),
                        "complete rejected point owner does not enter sight tracing");
                    rig.CheckEqual(game.mem.I32(actor + 0x430), count,
                        "policy rejection preserves native trace budget");
                }
            }
        }
        finally { game.Actor_ReleaseUnbound(actor); }
    }
}
