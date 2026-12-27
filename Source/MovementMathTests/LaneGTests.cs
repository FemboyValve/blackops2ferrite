using System.Numerics;
using T6.Game;

/// <summary>
/// Lane G: the GJK ground trace and step slide (T6PmoveGround over T6Gjk*) on synthetic clip maps of axis-aligned
/// brushes. The retail equations are checked bit for bit in Tests/GjkTests; these check the routines' composition.
/// </summary>
static class LaneGTests
{
    static void Fail(string message) => throw new Exception("lane G: " + message);

    sealed class GroundEnvironment : IT6GroundEnvironment
    {
        public bool IsEntWalkable(T6Pmove pm, int entityNum) => entityNum == 0x3fe;
        public int AnimScriptEvent(T6Pmove pm, T6Pml pml, int scriptEvent, int isContinue, int force) => -1;
        public bool ViewmodelWeaponHasPerk(T6PlayerState ps, int perk) => false;
        public bool CheckProneAt(T6Pmove pm, Vector3 origin) => true;
        public T6MovementDvars Dvars { get; } = new();
        public T6FootstepDvars FootstepDvars { get; } = new();
    }

    /// <summary>A one-leaf clip map whose leaf lists every box as a brush without sides (a gjk_aabb_t).</summary>
    internal static T6CollisionMap BoxMap(params (Vector3 Min, Vector3 Max)[] boxes)
    {
        var clip = new T6ClipMap
        {
            Planes = [new(Vector3.UnitX, 1e6f, 0, 0)],
            Nodes = [new(0, -1, -1)],
            Leafs = [new(0, 0, -1, 0, new(-1e5f), new(1e5f), 1, 0)],
            LeafBrushNodes = [new(0, 0, 0, -1, 0, 0, 0, 0), new(0, (short)boxes.Length, -1, 0, 0, 0, 0, 0)],
            LeafBrushes = [.. Enumerable.Range(0, boxes.Length).Select(i => (ushort)i)],
            Materials = [new(0, 1)],
            Brushes = [.. boxes.Select(b => new T6ClipMap.Brush(b.Min, 1, b.Max, 0, 0, new int[6], new int[6], 0, 0, 0))],
        };
        return new T6CollisionMap(clip);
    }

    static (T6Pmove, T6Pml) Player(T6CollisionMap map, Vector3 origin, Vector3 velocity)
    {
        var pm = new T6Pmove
        {
            Mins = new(-15, -15, 0),
            Maxs = new(15, 15, 70),
            Tracemask = 0x2818011,
            Handler = 1,
        };
        pm.Ps.Origin = origin;
        pm.Ps.Velocity = velocity;
        pm.Gjk = new T6GjkContext(map, origin);
        return (pm, new T6Pml { Msec = 16, Frametime = 0.016f });
    }

    static readonly (Vector3, Vector3) Floor = (new(-2000, -2000, -64), new(2000, 2000, 0));

    public static void Run()
    {
        var env = new GroundEnvironment();

        // PM_GroundTrace: standing on the floor, then 5 units above it.
        {
            var (pm, pml) = Player(BoxMap(Floor), Vector3.Zero, Vector3.Zero);
            pm.Gjk!.Prolog(pm.Ps.Origin);
            T6PmoveGround.GroundTrace(pm, pml, env);
            if (pml.Walking != 1 || pm.Ps.GroundEntityNum != 0x3fe || pml.GroundTrace.Normal.Z < 0.99f)
                Fail($"a player on the floor must walk on the world (walking {pml.Walking}, ground {pm.Ps.GroundEntityNum:x}, " +
                    $"normal {pml.GroundTrace.Normal})");
            pm.Ps.Origin = new(0, 0, 5);
            T6PmoveGround.GroundTrace(pm, pml, env);
            if (pml.Walking != 0 || pm.Ps.GroundEntityNum != 0x3ff)
                Fail("a player 5 units up must be in the air");
            pm.Gjk.Epilog(pm.Ps.Origin);
        }

        // Free flight: gjk_slide_move1's trapezoidal gravity step, launched at Jump_Start's sqrt(800 * 39 * 2),
        // tops out at 39 (sampled at 16-ms frames).
        {
            var (pm, pml) = Player(BoxMap(Floor), Vector3.Zero, new(0, 0, MathF.Sqrt(62400f)));
            pm.Ps.GroundEntityNum = 0x3ff;
            float apex = 0f;
            for (int frame = 0; frame < 60 && pm.Ps.Velocity.Z > -200f; ++frame)
            {
                pm.Gjk!.Prolog(pm.Ps.Origin);
                pml.GroundPlane = 0;
                T6PmoveGround.StepSlideMove(pm, pml, 1, env);
                pm.Gjk.Epilog(pm.Ps.Origin);
                apex = MathF.Max(apex, pm.Ps.Origin.Z);
            }
            if (!(apex > 38.9f && apex <= 39.0001f))
                Fail($"jump apex {apex}, retail 39");
        }

        // A wall stops the walk where the 12-gon hull's vertex (radius 14.625 / cos 15 degrees, plus the 0.5 geom
        // radius) touches it: 40 - 15.141 - 0.5. The hull's bottom (inset 0.375, radius 0.5) rests 0.125 below the
        // origin, so a standing origin is 0.125 above the floor.
        {
            var (pm, pml) = Player(BoxMap(Floor, (new(40, -200, -64), new(80, 200, 200))), Vector3.Zero, new(190, 0, 0));
            Walk(pm, pml, env, 40);
            if (MathF.Abs(pm.Ps.Origin.X - 24.359f) > 0.01f || MathF.Abs(pm.Ps.Origin.Z - 0.125f) > 0.01f)
                Fail($"walking into a wall ended at {pm.Ps.Origin}");
        }

        // A 16-unit step is climbed; PM_StepSlideMove's 18-unit step plus the 2-unit foot bevel climbs up to 20, so a
        // 21-unit step is not.
        {
            var (pm, pml) = Player(BoxMap(Floor, (new(40, -200, -64), new(400, 200, 16))), Vector3.Zero, new(190, 0, 0));
            Walk(pm, pml, env, 40);
            // The hull's bevelled foot (the 12-gon ring sits 2 units above the bottom point) rides the step edge like a
            // ramp; the player comes to rest inside the 0.125 contact margin of the top, as it arrived from below.
            if (!(pm.Ps.Origin.X > 60f) || !(pm.Ps.Origin.Z >= 16f && pm.Ps.Origin.Z <= 16.126f))
                Fail($"a 16-unit step was not climbed: {pm.Ps.Origin}");
            (pm, pml) = Player(BoxMap(Floor, (new(40, -200, -64), new(400, 200, 21))), Vector3.Zero, new(190, 0, 0));
            Walk(pm, pml, env, 40);
            if (MathF.Abs(pm.Ps.Origin.X - 24.359f) > 0.01f || MathF.Abs(pm.Ps.Origin.Z - 0.125f) > 0.01f)
                Fail($"a 21-unit step was climbed: {pm.Ps.Origin}");
        }
        Console.WriteLine("lane G: ground trace, jump apex 39, wall, step up 16 / blocked at 21: ok");
    }

    // Grounded frames: PM_GroundTrace, then PM_StepSlideMove(gravity 0) at a held walk velocity.
    static void Walk(T6Pmove pm, T6Pml pml, IT6GroundEnvironment env, int frames)
    {
        for (int frame = 0; frame < frames; ++frame)
        {
            pm.Gjk!.Prolog(pm.Ps.Origin);
            T6PmoveGround.GroundTrace(pm, pml, env);
            pm.Ps.Velocity = new(190, 0, 0);
            T6PmoveGround.StepSlideMove(pm, pml, pml.Walking != 0 ? 0 : 1, env);
            T6PmoveGround.GroundTrace(pm, pml, env);
            pm.Gjk.Epilog(pm.Ps.Origin);
            if (Environment.GetEnvironmentVariable("LANEG_TRACE") == "1")
                Console.WriteLine($"  frame {frame}: origin {pm.Ps.Origin} walking {pml.Walking} v {pm.Ps.Velocity}");
        }
    }
}
