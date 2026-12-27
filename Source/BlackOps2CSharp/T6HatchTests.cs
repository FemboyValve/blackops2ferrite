using System.Numerics;
using Ferrite.Managed;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // Controlled trace/animation inputs test native hatch admission and its
    // release-to-arm contract. These fixtures do not establish live traversal.
    sealed class HatchFixtureAnims : IT6MantleAnims
    {
        public int NumFrames(int index) => 10;
        public float Framerate(int index) => 10f;
        public Vector3 AbsDeltaTranslation(int index, float time) => Vector3.Zero;
    }

    sealed class HatchFixtureWorld(CollisionQueryGeometry geometry) : T6StaticPmoveWorld(geometry)
    {
        public T6Trace Result = T6Trace.Clear;
        public Vector3 Start, End, Mins, Maxs;
        public uint Mask;
        public override IT6MantleAnims? MantleAnims => new HatchFixtureAnims();
        public override T6Trace HandlerTrace(Vector3 start, Vector3 mins, Vector3 maxs, Vector3 end, int pass, uint mask)
        {
            Start = start; End = end; Mins = mins; Maxs = maxs; Mask = mask;
            return Result;
        }
    }

    [HudSuite("zombies-hatch")]
    static void ZombieHatchRegression(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var world = new HatchFixtureWorld(rig.Game.LevelCollision.Geometry);
        var host = new T6PmoveHost(world, new T6MovementDvars()) { SessionModeState = 0x10 };
        var pm = new T6Pmove { Ps = new T6PlayerState { Origin = new(1f, 2f, 3f) } };
        var pml = new T6Pml { Up = Vector3.UnitZ, Forward = Vector3.UnitX };
        pm.Ps.MantleStateFlags = 0x800;
        rig.Check(!T6Mantle.CheckHatchSurface(pm, pml, host), "clear upward trace admits normal mantle search");
        rig.CheckEqual(pm.Ps.MantleStateFlags, 0, "missing surface clears hatch availability");
        rig.Check(world.Start == new Vector3(1f, 2f, -7f) && world.End == new Vector3(1f, 2f, 13f),
            "paired retail upward sweep preserves 10-unit backoff and hatch distance");
        rig.Check(world.Mins == new Vector3(-0.1f, -0.1f, 20f) && world.Maxs == new Vector3(0.1f, 0.1f, 70f)
            && world.Mask == 0x1000000, "hatch sweep retains unusual minimum-Z hull and mantle contents");
        world.Result = new T6Trace(0.5f, -Vector3.UnitZ, T6Mantle.SurfMantleOn, 1, 1022, false, true, false);
        rig.Check(!T6Mantle.CheckHatchSurface(pm, pml, host), "start-solid hatch brush is rejected");
        world.Result = world.Result with { StartSolid = false, Sflags = 0 };
        rig.Check(!T6Mantle.CheckHatchSurface(pm, pml, host), "unmarked surface is rejected");
        world.Result = world.Result with { Sflags = T6Mantle.SurfMantleOn };
        pm.Cmd.ButtonBits0 = 0x200000;
        rig.Check(T6Mantle.CheckHatchSurface(pm, pml, host) && !pm.MantleStarted,
            "holding input before availability suppresses ordinary mantle without starting hatch");
        pm.Cmd.ButtonBits0 = 0;
        rig.Check(T6Mantle.CheckHatchSurface(pm, pml, host) && pm.Ps.MantleStateFlags == 0x1800,
            "released input arms the actual hatch availability bits");
        pm.Cmd.ButtonBits0 = 0x200000;
        rig.Check(T6Mantle.CheckHatchSurface(pm, pml, host) && pm.MantleStarted,
            "press after release starts the existing mantle owner");
        rig.Check(pm.MantleEndPos == new Vector3(45f, 2f, 90f) && pm.Ps.MantleStateFlags == 0x100a,
            "paired retail hatch result uses view-forward44, surface-Z3 plus up10 plus77");
    }
}
