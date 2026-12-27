using System.Numerics;
using Ferrite.Managed;
using T6.Game;

/// <summary>
/// Lane M (mantle / ladder / water) routine tests over a deterministic axis-aligned box world.
/// Expected values are computed from the recovered equations and the server-image constants.
/// </summary>
internal static class LaneMTests
{
    static int checks;

    static void Expect(bool condition, string name)
    {
        checks++;
        if (!condition)
            throw new Exception("lane M: " + name);
    }

    static void Near(string name, float actual, float expected, float tolerance = 1e-4f)
    {
        checks++;
        if (!(MathF.Abs(actual - expected) <= tolerance))
            throw new Exception($"lane M: {name}: expected {expected:R}, got {actual:R}");
    }

    static void Near(string name, Vector3 actual, Vector3 expected, float tolerance = 1e-4f)
    {
        Near(name + ".x", actual.X, expected.X, tolerance);
        Near(name + ".y", actual.Y, expected.Y, tolerance);
        Near(name + ".z", actual.Z, expected.Z, tolerance);
    }

    internal static void Run()
    {
        Transitions();
        Timeline();
        MantleOn();
        MantleOver();
        MantleRejections();
        CapView();
        LadderDetectAndClimb();
        LadderDescendAndGates();
        LadderClampAndPushOff();
        WaterHeight();
        SwimAndFriction();
        WorldWaterAndDebrisEngineFeatures();
        CmdScaleAndMovementDir();
        Console.WriteLine($"lane M (mantle/ladder/water): {checks} checks passed");
    }

    // ---- Mantle ----

    static void Transitions()
    {
        Expect(T6Mantle.FindTransition(0f, 57f) == 0, "FindTransition 57");
        Expect(T6Mantle.FindTransition(0f, 40f) == 3, "FindTransition 40 -> 39");
        Expect(T6Mantle.FindTransition(0f, 54f) == 0, "FindTransition tie keeps the earlier row");
        Expect(T6Mantle.FindTransition(10f, 30f) == 6, "FindTransition 20 -> 21");
        Expect(T6Mantle.FindTransition(0f, 200f) == 0, "FindTransition above table");
        Expect(T6Mantle.AnimNames[10] == "player_mantle_over_low", "anim table");
    }

    static void Timeline()
    {
        var anims = new FakeAnims();
        var dvars = new T6MovementDvars();
        var ps = new T6PlayerState { MantleTransIndex = 3, MantleStateFlags = 2 };
        Expect(T6Mantle.GetUpLength(ps, anims, dvars) == 1000, "up length");
        Expect(T6Mantle.GetDuration(ps, anims, dvars) == 1000, "duration (on)");
        ps.MantleStateFlags = 1;
        Expect(T6Mantle.GetDuration(ps, anims, dvars) == 1500, "duration (over)");
        ps.MantleTimer = 750;
        Near("mantle frac", T6Mantle.GetMantleFrac(ps, anims, dvars), 0.5f);
        ps.MantleStateFlags = 1 | 0x2000;
        Expect(T6Mantle.GetUpLength(ps, anims, dvars) == 400, "perk_mantleReduction 0.4");

        ps.MantleStateFlags = 1;
        ps.MantleYaw = 0f;
        Near("delta mid-up", T6Mantle.GetAnimDelta(ps, 500, anims, dvars), new(8f, 0f, 19.5f));
        Near("delta end-over", T6Mantle.GetAnimDelta(ps, 1500, anims, dvars), new(16f + 31f, 0f, 39f - 18f));
        ps.MantleYaw = 90f;
        Near("delta rotated", T6Mantle.GetAnimDelta(ps, 1000, anims, dvars), new(0f, 16f, 39f), 2e-5f);

        Expect(!T6Mantle.DoAnim(new T6PlayerState { MantleTransIndex = 6 }, dvars), "DoAnim 21 <= 32");
        Expect(T6Mantle.DoAnim(new T6PlayerState { MantleTransIndex = 0 }, dvars), "DoAnim 57 > 32");
    }

    static (T6Pmove Pm, T6Pml Pml) Standing(Vector3 origin, float yaw, bool jump)
    {
        var pm = new T6Pmove { Tracemask = 0x2810011, Mins = new(-15, -15, 0), Maxs = new(15, 15, 70) };
        pm.Ps.Origin = origin;
        pm.Ps.ViewanglesYaw = yaw;
        pm.Ps.Speed = 190;
        pm.Cmd.ServerTime = 1000;
        if (jump)
            pm.Cmd.ButtonBits0 |= T6ButtonBits.Jump;
        var pml = new T6Pml { Msec = 50, Frametime = 0.05f };
        T6PmoveSingle.AngleVectors(0f, yaw, out pml.Forward, out pml.Right, out pml.Up);
        return (pm, pml);
    }

    static void RunMantleToEnd(T6Pmove pm, T6Pml pml, FakeEnv env, int maxSlices = 100)
    {
        for (int i = 0; i < maxSlices && (pm.Ps.PmFlags & T6PmFlags.Mantle) != 0; ++i)
            T6Mantle.Move(pm, pm.Ps, pml, env);
    }

    static void MantleOn()
    {
        // A 40-unit block with a MANTLE_ON face, 20 units ahead along +x.
        var env = new FakeEnv();
        env.Boxes.Add(new(new(20, -64, 0), new(84, 64, 40), 0x1000001, T6Mantle.SurfMantleOn));
        var (pm, pml) = Standing(Vector3.Zero, 0f, jump: false);

        T6Mantle.Check(pm, pml, env);
        Expect((pm.Ps.PmFlags & T6PmFlags.Mantle) == 0, "no mantle without +jump");
        Expect((pm.Ps.MantleStateFlags & 0x10) != 0, "mantle available flag");

        (pm, pml) = Standing(Vector3.Zero, 0f, jump: true);
        T6Mantle.Check(pm, pml, env);
        Expect((pm.Ps.PmFlags & T6PmFlags.Mantle) != 0, "mantle started");
        Expect(pm.MantleStarted && pm.MantleDuration == 1000, "mantle duration");
        Expect(pm.Ps.MantleTransIndex == 3, "transition for a 40-unit ledge");
        Expect((pm.Ps.MantleStateFlags & 3) == 2, "mantle on");
        Near("mantle end pos", pm.MantleEndPos, new(16f, 0f, 40f));
        Near("start snaps to end - delta", pm.Ps.Origin, new(0f, 0f, 1f));
        Expect((pm.Ps.EFlags & 0x8000) != 0 && pm.Ps.PredictableEventSequence == 1, "start event");

        RunMantleToEnd(pm, pml, env);
        Expect((pm.Ps.PmFlags & T6PmFlags.Mantle) == 0, "mantle finished");
        Near("mantle arrives at end", pm.Ps.Origin, new(16f, 0f, 40f), 1e-3f);
        Near("mantle-on end velocity cleared", pm.Ps.Velocity, Vector3.Zero);
        Expect((pm.Ps.MantleStateFlags & 0x100) != 0 && !pm.MantleStarted, "mantle end flags");
        Expect(env.AnimCalls.Contains(4 + 8), "BG_AnimScriptAnimation(ANIM_MT_MANTLE_UP_39)");
    }

    static void MantleOver()
    {
        // A 10-unit-thick MANTLE_OVER wall, 40 high, with open ground behind it.
        var env = new FakeEnv();
        env.Boxes.Add(new(new(20, -64, 0), new(30, 64, 40), 0x1000001, T6Mantle.SurfMantleOver));
        var (pm, pml) = Standing(Vector3.Zero, 0f, jump: true);
        T6Mantle.Check(pm, pml, env);
        Expect((pm.Ps.PmFlags & T6PmFlags.Mantle) != 0, "over started");
        Expect((pm.Ps.MantleStateFlags & 3) == 1, "over flag kept");
        Near("over end pos", pm.MantleEndPos, new(47f, 0f, 22f));
        Expect(pm.MantleDuration == 1500, "over duration");
        Expect((pm.Ps.MantleStateFlags & 8) != 0, "standing hull fits at the end");
        RunMantleToEnd(pm, pml, env);
        Near("over arrives", pm.Ps.Origin, new(47f, 0f, 22f), 1e-3f);
        Expect(env.EventCalls.Contains(3), "over ends with ANIM_ET_JUMP");
        Expect((pm.Ps.EFlags & 0x8000) == 0, "flag 8 clears the mantle eFlag");

        // Floor 10 below the drop point: CalcEndPos falls back to the ledge and clears over/on.
        env.Boxes.Add(new(new(30, -64, 0), new(90, 64, 30), 1, 0));
        (pm, pml) = Standing(Vector3.Zero, 0f, jump: true);
        T6Mantle.Check(pm, pml, env);
        Expect((pm.Ps.MantleStateFlags & 3) == 0, "blocked drop clears over/on");
        Near("blocked drop ends on the ledge", pm.MantleEndPos, new(16f, 0f, 40f));
    }

    static void MantleRejections()
    {
        var env = new FakeEnv();
        env.Boxes.Add(new(new(20, -64, 0), new(84, 64, 40), 0x1000001, T6Mantle.SurfMantleOn));

        var (pm, pml) = Standing(Vector3.Zero, 90f, jump: true); // facing +y, 90 degrees off
        T6Mantle.Check(pm, pml, env);
        Expect((pm.Ps.MantleStateFlags & 0x10) == 0, "not facing the surface");

        (pm, pml) = Standing(Vector3.Zero, 55f, jump: true);
        Expect(!T6Mantle.FindMantleSurface(pm, pml, out _, out _, env), "55 degrees: probe misses the face");

        (pm, pml) = Standing(Vector3.Zero, 0f, jump: true);
        pm.Ps.EFlags |= 4; // crouched
        T6Mantle.Check(pm, pml, env);
        Expect((pm.Ps.PmFlags & T6PmFlags.Mantle) == 0, "crouched cannot mantle");

        var plain = new FakeEnv();
        plain.Boxes.Add(new(new(20, -64, 0), new(84, 64, 40), 1, 0));
        (pm, pml) = Standing(Vector3.Zero, 0f, jump: true);
        T6Mantle.Check(pm, pml, plain);
        Expect((pm.Ps.MantleStateFlags & 0x10) == 0, "surface without mantle contents");

        var tall = new FakeEnv();
        tall.Boxes.Add(new(new(20, -64, 0), new(84, 64, 90), 0x1000001, T6Mantle.SurfMantleOn));
        (pm, pml) = Standing(Vector3.Zero, 0f, jump: true);
        T6Mantle.Check(pm, pml, tall);
        Expect((pm.Ps.MantleStateFlags & 0x10) == 0, "90-unit wall is out of reach");

        var low = new FakeEnv();
        low.Boxes.Add(new(new(20, -64, 0), new(84, 64, 16), 0x1000001, T6Mantle.SurfMantleOn));
        (pm, pml) = Standing(Vector3.Zero, 0f, jump: true);
        T6Mantle.Check(pm, pml, low);
        Expect((pm.Ps.MantleStateFlags & 0x10) == 0, "16-unit step is below the 18-unit ledge floor");

        env.Dvars.MantleEnable = false;
        (pm, pml) = Standing(Vector3.Zero, 0f, jump: true);
        T6Mantle.Check(pm, pml, env);
        Expect((pm.Ps.PmFlags & T6PmFlags.Mantle) == 0, "mantle_enable 0");
    }

    static void CapView()
    {
        var dvars = new T6MovementDvars();
        var ps = new T6PlayerState { MantleYaw = 0f, ViewanglesYaw = 90f };
        T6Mantle.CapView(ps, dvars);
        Near("cap view yaw", ps.ViewanglesYaw, 60f);
        Near("cap view delta", ps.DeltaAnglesYaw, -30f);
        ps = new T6PlayerState { MantleYaw = 0f, ViewanglesYaw = 30f };
        T6Mantle.CapView(ps, dvars);
        Near("inside cap untouched", ps.ViewanglesYaw, 30f);
    }

    // ---- Ladder ----

    static (T6Pmove Pm, T6Pml Pml) OnLadderStart(float pitch, sbyte forward, bool walking)
    {
        var pm = new T6Pmove { Tracemask = 0x2810011, Mins = new(-15, -15, 0), Maxs = new(15, 15, 70) };
        pm.Ps.Speed = 190;
        pm.Ps.ViewanglesPitch = pitch;
        pm.Ps.JumpTime = -1000;
        pm.Cmd.ServerTime = 1000;
        pm.Cmd.Forwardmove = forward;
        var pml = new T6Pml { Msec = 50, Frametime = 0.05f, Walking = walking ? 1 : 0 };
        T6PmoveSingle.AngleVectors(pitch, 0f, out pml.Forward, out pml.Right, out pml.Up);
        return (pm, pml);
    }

    static FakeEnv LadderWorld()
    {
        var env = new FakeEnv();
        env.Boxes.Add(new(new(20, -32, 0), new(28, 32, 256), 1, T6Ladder.SurfLadder));
        return env;
    }

    static void LadderDetectAndClimb()
    {
        var env = LadderWorld();
        var (pm, pml) = OnLadderStart(0f, 127, walking: false);
        pm.Ps.Origin = new(0f, 0f, 20f);
        T6Ladder.CheckLadderMove(pm, pml, env);
        Expect((pm.Ps.PmFlags & T6PmFlags.Ladder) != 0, "ladder detected in the air within 30");
        Near("ladder normal", pm.Ps.VLadderVec, new(-1f, 0f, 0f));

        // Walking needs forwardmove > 0 and the 8-unit probe: 9-unit inset hull at x=0 -> face at 20 is 11 away.
        var (walkPm, walkPml) = OnLadderStart(0f, 127, walking: true);
        walkPm.Ps.Origin = new(0f, 0f, 0f);
        T6Ladder.CheckLadderMove(walkPm, walkPml, env);
        Expect((walkPm.Ps.PmFlags & T6PmFlags.Ladder) == 0, "walking probe is 8 units");
        walkPm.Ps.Origin = new(4f, 0f, 0f);
        T6Ladder.CheckLadderMove(walkPm, walkPml, env);
        Expect((walkPm.Ps.PmFlags & T6PmFlags.Ladder) != 0, "walking into the ladder");
        walkPm.Ps.PmFlags = 0;
        walkPm.Cmd.Forwardmove = 0;
        T6Ladder.CheckLadderMove(walkPm, walkPml, env);
        Expect((walkPm.Ps.PmFlags & T6PmFlags.Ladder) == 0, "walking without forwardmove");

        // Climb: level view -> climb 0.625, wish z = 0.625 * 0.5 * scale * 127.
        pm.Ps.Velocity = Vector3.Zero;
        T6Ladder.LadderMove(pm, pml, env);
        float scale = 190f * 127f / (MathF.Sqrt(127f * 127f) * 127f);
        float wishZ = 0.625f * 0.5f * scale * 127f;
        float step = 0.05f * 9f * wishZ;
        Near("climb z", pm.Ps.Velocity.Z, step);
        Near("pushed into ladder", pm.Ps.Velocity.X, 50f);
        Expect(env.StepSlideCalls == 1, "PM_StepSlideMove(pm, pml, 0)");
        Near("forward flattened", pml.Forward, new(1f, 0f, 0f));
        Expect(pm.Ps.MovementDir == 0, "movementDir facing the ladder");
        Expect(pm.Ps.MoverTimestamp == 1000, "moverTimestamp");
    }

    static void LadderDescendAndGates()
    {
        var env = LadderWorld();
        var (pm, pml) = OnLadderStart(60f, 127, walking: false); // looking down
        pm.Ps.PmFlags |= T6PmFlags.Ladder;
        pm.Ps.VLadderVec = new(-1f, 0f, 0f);
        T6Ladder.LadderMove(pm, pml, env);
        Expect(pm.Ps.Velocity.Z < 0f, "looking down climbs down");
        float scale = 190f * 127f / (MathF.Sqrt(127f * 127f) * 127f);
        Near("climb clamps to -1", pm.Ps.Velocity.Z, -(0.05f * 9f * (0.5f * scale * 127f)));

        // No forwardmove: gravity drags vertical speed toward zero without crossing it.
        (pm, pml) = OnLadderStart(0f, 0, walking: false);
        pm.Ps.PmFlags |= T6PmFlags.Ladder;
        pm.Ps.VLadderVec = new(-1f, 0f, 0f);
        pm.Ps.Velocity = new(0f, 0f, 30f);
        T6Ladder.LadderMove(pm, pml, env);
        Near("gravity stops at zero", pm.Ps.Velocity.Z, 0f);

        // Strafe damping without rightmove: lateral speed 100 at 0.05 s -> 100 - 80.
        (pm, pml) = OnLadderStart(0f, 0, walking: true);
        pm.Ps.PmFlags |= T6PmFlags.Ladder;
        pm.Ps.VLadderVec = new(-1f, 0f, 0f);
        pm.Ps.Velocity = new(0f, -100f, 0f);
        T6Ladder.LadderMove(pm, pml, env);
        Near("lateral ladder friction", pm.Ps.Velocity.Y, -20f, 1e-3f);

        // Gates: prone, recent jump, LadderWas, weapon states 0x1e..0x22, dead.
        (pm, pml) = OnLadderStart(0f, 127, walking: false);
        pm.Ps.Origin = new(0f, 0f, 20f);
        pm.Ps.JumpTime = 800;
        T6Ladder.CheckLadderMove(pm, pml, env);
        Expect((pm.Ps.PmFlags & T6PmFlags.Ladder) == 0, "within 300 ms of a jump");
        pm.Ps.JumpTime = -1000;
        pm.Ps.PmFlags = T6PmFlags.LadderWas;
        T6Ladder.CheckLadderMove(pm, pml, env);
        Expect((pm.Ps.PmFlags & T6PmFlags.Ladder) == 0, "LadderWas blocks re-grab in the air");
        pml.Walking = 1;
        pm.Ps.Origin = new(4f, 0f, 20f);
        T6Ladder.CheckLadderMove(pm, pml, env);
        Expect((pm.Ps.PmFlags & (T6PmFlags.Ladder | T6PmFlags.LadderWas)) == T6PmFlags.Ladder,
            "walking clears LadderWas then grabs");
        pm.Ps.Weaponstate = 0x20;
        T6Ladder.CheckLadderMove(pm, pml, env);
        Expect((pm.Ps.PmFlags & (T6PmFlags.Ladder | T6PmFlags.LadderWas)) == T6PmFlags.LadderWas,
            "weaponstate 0x20 drops the ladder");
        pm.Ps.Weaponstate = 0;
        pm.Ps.PmFlags = T6PmFlags.Ladder;
        pm.Ps.PmType = (int)T6PmType.Dead;
        T6Ladder.CheckLadderMove(pm, pml, env);
        Expect(pm.Ps.PmFlags == T6PmFlags.LadderWas && pml.Walking == 0, "dead drops the ladder");

        // Jump from the ladder hands off to PM_AirMove.
        (pm, pml) = OnLadderStart(0f, 127, walking: false);
        env = LadderWorld();
        env.JumpResult = true;
        T6Ladder.LadderMove(pm, pml, env);
        Expect(env.AirMoveCalls == 1 && env.StepSlideCalls == 0, "Jump_Check -> PM_AirMove");
    }

    static void LadderClampAndPushOff()
    {
        var dvars = new T6MovementDvars();
        var ps = new T6PlayerState { VLadderVec = new(-1f, 0f, 0f), ViewanglesYaw = 150f };
        T6Ladder.UpdateViewAnglesLadderClamp(ps, dvars);
        Near("ladder yaw cap", ps.ViewanglesYaw, 100f, 1e-3f);
        Near("ladder delta angles", ps.DeltaAnglesYaw, -50f, 1e-3f);
        ps = new T6PlayerState { VLadderVec = new(-1f, 0f, 0f), ViewanglesYaw = 20f };
        T6Ladder.UpdateViewAnglesLadderClamp(ps, dvars);
        Near("inside ladder cap", ps.ViewanglesYaw, 20f);
    }

    // ---- Water ----

    static void WaterHeight()
    {
        var env = new FakeEnv();
        env.Boxes.Add(new(new(-512, -512, -100), new(512, 512, 50), T6Water.ContentsWater, 0x1400000));
        Near("water surface", T6Water.GetWaterHeight(new(0, 0, 0), T6Water.HeightUp, T6Water.HeightDown, env), 50f);
        Near("deep water: start solid reports the start", T6Water.GetWaterHeight(new(0, 0, -180),
            T6Water.HeightUp, T6Water.HeightDown, env), 20f);
        Near("out of range", T6Water.GetWaterHeight(new(0, 0, 400), T6Water.HeightUp, T6Water.HeightDown, env),
            T6Water.NoWater);

        var untyped = new FakeEnv();
        untyped.Boxes.Add(new(new(-512, -512, -100), new(512, 512, 50), T6Water.ContentsWater, 0));
        Near("water without a surface type is ignored",
            T6Water.GetWaterHeight(Vector3.Zero, T6Water.HeightUp, T6Water.HeightDown, untyped), T6Water.NoWater);

        Expect(T6Prone.WaterLevel(0f, 2.99f) == 0 && T6Prone.WaterLevel(0f, 3f) == 1, "level 1 at 0.05 * 60");
        Expect(T6Prone.WaterLevel(0f, 24f) == 2 && T6Prone.WaterLevel(0f, 38f) == 3, "levels 2/3");
        Expect(T6Prone.WaterLevel(0f, 45f) == 4 && T6Prone.WaterLevel(0f, 54f) == 5 &&
            T6Prone.WaterLevel(0f, 60f) == 6, "levels 4/5/6");
    }

    static void SwimAndFriction()
    {
        var env = new FakeEnv();
        var pm = new T6Pmove();
        pm.Ps.Speed = 190;
        pm.Ps.Waterlevel = 5;
        var pml = new T6Pml { Msec = 50, Frametime = 0.05f };
        T6PmoveSingle.AngleVectors(0f, 0f, out pml.Forward, out pml.Right, out pml.Up);
        T6Water.SwimMove(pm, pml, env);
        Near("idle buoyancy rises at 10", pm.Ps.Velocity.Z, 10f);
        Expect(env.StepSlideCalls == 1 && pml.Walking == 0, "swim slides without ground");

        pm = new T6Pmove();
        pm.Ps.Speed = 190;
        pm.Ps.Waterlevel = 5;
        pm.Ps.MoveSpeedScaleMultiplier = 0.5f;
        T6Water.SwimMove(pm, pml, env);
        Near("slow multiplier sinks", pm.Ps.Velocity.Z, -10f);

        pm = new T6Pmove();
        pm.Ps.Speed = 190;
        pm.Ps.Waterlevel = 4;
        pm.Cmd.Forwardmove = 127;
        pml = new T6Pml { Msec = 4, Frametime = 0.004f };
        T6PmoveSingle.AngleVectors(-45f, 0f, out pml.Forward, out pml.Right, out pml.Up); // looking up
        T6Water.SwimMove(pm, pml, env);
        float wishspeed = 127f * pml.Forward.X * (1.3f * (190f * 127f / (127f * 127f))); // z zeroed at level 4
        float accel = (3f - 0.004f * 240f) * 2f;
        Near("level 4 cannot swim upward", pm.Ps.Velocity.Z, 0f);
        Near("high-rate swim accel", pm.Ps.Velocity.X, 0.004f * accel * wishspeed, 1e-3f);

        // PM_Friction: walking through level-2 water adds 5.5 * 1.7 on top of ground friction.
        var ps = new T6PlayerState { Velocity = new(100f, 0f, 0f), Waterlevel = 2 };
        pml = new T6Pml { Frametime = 0.05f, Walking = 1 };
        T6PmoveShared.Friction(ps, pml, new T6Pmove { Ps = ps }, env);
        Near("wading friction", ps.Velocity.X, 100f - 100f * 5.5f * 1.7f * 0.05f, 1e-3f);
        ps = new T6PlayerState { Velocity = new(100f, 0f, 0f), Waterlevel = 1 };
        T6PmoveShared.Friction(ps, pml, new T6Pmove { Ps = ps }, env);
        Near("ankle-deep friction", ps.Velocity.X, 100f - (100f * 5.5f * 0.05f + 100f * 5.5f * 1f * 0.05f), 1e-3f);
        ps = new T6PlayerState { Velocity = new(100f, 0f, 0f), Waterlevel = 5 };
        pml = new T6Pml { Frametime = 0.05f, Walking = 0 };
        T6PmoveShared.Friction(ps, pml, new T6Pmove { Ps = ps }, env);
        Near("swimming has no water friction", ps.Velocity.X, 100f);
        Near("wading scale", T6Water.WadingScale(1f, 3), 1f - (3f * 0.33333334f) * 0.39999998f);
    }

    static void CmdScaleAndMovementDir()
    {
        var dvars = new T6MovementDvars();
        var ps = new T6PlayerState { Speed = 190 };
        var cmd = new T6UserCmd { Forwardmove = 127, Rightmove = 127 };
        Near("PM_CmdScale diagonal", T6PmoveShared.CmdScale(ps, cmd, dvars),
            190f * 127f / (MathF.Sqrt(127f * 127f * 2f) * 127f));
        ps.Leanf = 1f;
        Near("PM_CmdScale lean", T6PmoveShared.CmdScale(ps, cmd, dvars),
            190f * 127f / (MathF.Sqrt(127f * 127f * 2f) * 127f) * 0.4f);
        Expect(T6PmoveShared.CmdScale(ps, new T6UserCmd(), dvars) == 0f, "PM_CmdScale idle");

        var pm = new T6Pmove();
        pm.Ps.PmFlags = T6PmFlags.Ladder;
        pm.Ps.VLadderVec = new(0f, -1f, 0f); // ladder faces -y: climbing faces +y (yaw 90)
        pm.Ps.ViewanglesYaw = 0f;
        T6PmoveShared.SetMovementDir(pm, new T6Pml());
        Expect(pm.Ps.MovementDir == 90, "ladder movementDir");
        pm.Ps.ViewanglesYaw = 200f;
        T6PmoveShared.SetMovementDir(pm, new T6Pml());
        Expect(pm.Ps.MovementDir == -90, "ladder movementDir clamps to 90");

        pm = new T6Pmove();
        pm.Ps.GroundEntityNum = 0x3fe;
        pm.Ps.Origin = new(0f, 10f, 0f);
        pm.Cmd.Forwardmove = -127;
        T6PmoveShared.SetMovementDir(pm, new T6Pml { Frametime = 0.05f });
        Expect(pm.Ps.MovementDir == -90, "backward move rotates by 180 then clamps");
        Near("VecToYaw quadrant", T6PmoveShared.VecToYaw(-1f, -1f), 225f, 1e-4f);
    }

    // ---- Fakes ----

    sealed class FakeAnims : IT6MantleAnims
    {
        // 30 frames at 30 fps = 1000 ms up, 15 frames = 500 ms over; linear root motion that
        // ends at the translations Mantle_CreateAnims validates: up (16, 0, height), over (31, 0, -18).
        public int NumFrames(int animIndex) => animIndex >= 8 ? 15 : 30;
        public float Framerate(int animIndex) => 30f;
        public Vector3 AbsDeltaTranslation(int animIndex, float time) => animIndex >= 8
            ? new Vector3(31f, 0f, -18f) * time
            : new Vector3(16f, 0f, T6Mantle.Transitions[animIndex - 1].Height) * time;
    }

    internal readonly record struct Box(Vector3 Min, Vector3 Max, uint Contents, uint Sflags,
        int HitType = T6TraceHitType.None);

    sealed class FakeEnv : IT6MoveEnvironment
    {
        public readonly List<Box> Boxes = [];
        public readonly List<int> AnimCalls = [];
        public readonly List<int> EventCalls = [];
        public int StepSlideCalls;
        public int AirMoveCalls;
        public bool JumpResult;
        public T6MovementDvars Dvars { get; } = new();
        public bool ZombieSessionMode => false;
        public IT6MantleAnims? MantleAnims { get; } = new FakeAnims();

        public T6Trace Trace(T6Pmove pm, Vector3 start, Vector3 mins, Vector3 maxs, Vector3 end,
            int passEntityNum, uint contentMask) => Sweep(start, mins, maxs, end, contentMask);
        public T6Trace TracePointWorld(Vector3 start, Vector3 end, uint contentMask) =>
            Sweep(start, Vector3.Zero, Vector3.Zero, end, contentMask);
        public T6Trace TracePointToEntity(Vector3 start, Vector3 end, int entityNum) => T6Trace.Clear;
        public T6Trace HandlerTrace(Vector3 start, Vector3 mins, Vector3 maxs, Vector3 end, int passEntityNum, uint contentMask) =>
            Sweep(start, mins, maxs, end, contentMask);
        public void StepSlideMove(T6Pmove pm, T6Pml pml, int gravity) => StepSlideCalls++;
        public bool JumpCheck(T6Pmove pm, T6Pml pml) => JumpResult;
        public void AirMove(T6Pmove pm, T6Pml pml) => AirMoveCalls++;
        public int AnimScriptEvent(T6Pmove pm, T6Pml pml, int scriptEvent, int isContinue, int force)
        {
            EventCalls.Add(scriptEvent);
            return -1;
        }
        public int AnimScriptAnimation(T6Pmove pm, int moveType, int force)
        {
            AnimCalls.Add(moveType);
            return -1;
        }
        public bool ViewmodelWeaponHasPerk(T6PlayerState ps, int perk) => false;
        public bool WeaponMountable(T6PlayerState ps) => false;
        public int AmmoInClip(T6PlayerState ps) => 1;
        public bool GetWaterForce(Vector3 point, out Vector3 direction, out float force)
        {
            direction = default;
            force = 0f;
            return false;
        }
        public float MeleeChargeFriction(T6Pmove pm, T6Pml pml) => 0f;
        public float DtpReduceFriction(T6Pmove pm, T6PlayerState ps) => 1f;
        public bool HatchCheck(T6Pmove pm, T6Pml pml) => false;

        // Exact swept AABB against the boxes (Minkowski sum + slab test). Touching is not solid.
        T6Trace Sweep(Vector3 start, Vector3 mins, Vector3 maxs, Vector3 end, uint contentMask)
        {
            T6Trace best = T6Trace.Clear;
            bool anyStartSolid = false, anyAllSolid = false;
            Vector3 delta = end - start;
            foreach (Box box in Boxes)
            {
                if ((box.Contents & contentMask) == 0)
                    continue;
                Vector3 lo = box.Min - maxs, hi = box.Max - mins;
                if (Inside(start, lo, hi))
                {
                    anyStartSolid = true;
                    if (Inside(end, lo, hi))
                        anyAllSolid = true;
                    if (best.Fraction > 0f || !best.StartSolid)
                        best = new(0f, Vector3.Zero, box.Sflags, box.HitType, 0, false, true, false);
                    continue;
                }
                float enter = 0f, exit = 1f;
                Vector3 normal = Vector3.Zero;
                bool miss = false;
                for (int axis = 0; axis < 3 && !miss; ++axis)
                {
                    float s = Get(start, axis), d = Get(delta, axis), a = Get(lo, axis), b = Get(hi, axis);
                    if (d == 0f)
                    {
                        if (!(a < s && s < b))
                            miss = true;
                        continue;
                    }
                    float t0 = (a - s) / d, t1 = (b - s) / d;
                    float sign = -1f;
                    if (t0 > t1)
                    {
                        (t0, t1) = (t1, t0);
                        sign = 1f;
                    }
                    if (t0 > enter)
                    {
                        enter = t0;
                        normal = Set(axis, sign);
                    }
                    exit = MathF.Min(exit, t1);
                    if (enter >= exit)
                        miss = true;
                }
                if (miss || normal == Vector3.Zero || enter >= best.Fraction)
                    continue;
                best = new(enter, normal, box.Sflags, box.HitType, 0, false, false, normal.Z >= 0.7f);
            }
            return best with { StartSolid = best.StartSolid || anyStartSolid, AllSolid = anyAllSolid };
        }

        static bool Inside(Vector3 p, Vector3 lo, Vector3 hi) =>
            lo.X < p.X && p.X < hi.X && lo.Y < p.Y && p.Y < hi.Y && lo.Z < p.Z && p.Z < hi.Z;
        static float Get(Vector3 v, int axis) => axis == 0 ? v.X : axis == 1 ? v.Y : v.Z;
        static Vector3 Set(int axis, float value) => axis == 0 ? new(value, 0, 0) :
            axis == 1 ? new(0, value, 0) : new(0, 0, value);
    }

    static void WorldWaterAndDebrisEngineFeatures()
    {
        // 1. World.Water plane extraction from CONTENTS_WATER collision brushes.
        var solidBrush = new CollisionQueryBrush(new(-100, -100, -50), new(100, 100, 0),
            CollisionObjectTypes.Solid, 1u, 1u, []);
        var waterBrush = new CollisionQueryBrush(new(-64, -32, -48), new(64, 32, 12),
            CollisionObjectTypes.Water, T6Water.ContentsWater, 2u, []);
        var degenerateWater = new CollisionQueryBrush(new(10, 10, 0), new(10, 20, 5),
            CollisionObjectTypes.Water, T6Water.ContentsWater, 3u, []);
        var geom = new CollisionQueryGeometry([], [solidBrush, waterBrush, degenerateWater]);
        var planes = T6Water.ExtractWaterPlanes(geom);
        Expect(planes.Length == 1, "extracts only valid CONTENTS_WATER brushes");
        Near("water plane minX", planes[0].MinX, -64f);
        Near("water plane maxX", planes[0].MaxX, 64f);
        Near("water plane minY", planes[0].MinY, -32f);
        Near("water plane maxY", planes[0].MaxY, 32f);
        Near("water plane surfaceZ", planes[0].SurfaceZ, 12f);
        Near("water plane depth", planes[0].Depth, 60f);
        Expect(T6Water.TryRegisterWorldWater(null, geom) is null, "null world safely skips water registration");

        // 2. Debris buoyancy (PhysPreset.canFloat + buoyancyMin/Max -> FluidSettings).
        var sinkPreset = new T6DestructiblePhysicsCapture.Preset("sink", 0, 1f, 0.2f, 0.5f, 1f, 1f, 0f, 0f,
            CanFloat: 0, GravityScale: 1f, Vector3.Zero, new(-4, -4, -4), new(4, 4, 4), "phy_metal_small");
        var floatPreset = sinkPreset with { Name = "crate", CanFloat = 1, BuoyancyMin = new(-6, -8, -4), BuoyancyMax = new(6, 8, 4) };
        var fallbackBoundsPreset = floatPreset with { BuoyancyMin = Vector3.Zero, BuoyancyMax = Vector3.Zero };
        var bodyProps = new T6DestructiblePhysicsCapture.BodyProperties(new(-10, -10, -10), new(10, 10, 10), Vector3.Zero, Vector3.One);

        Expect(!T6ClientDebrisBodies.TryBuildFluidSettings(sinkPreset, bodyProps, out _), "canFloat=0 disables fluid buoyancy");
        Expect(T6ClientDebrisBodies.TryBuildFluidSettings(floatPreset, bodyProps, out var fluid), "canFloat=1 produces fluid settings");
        Near("buoyancy half extents", fluid.HalfExtents, new(6f, 8f, 4f));
        Expect(fluid.Buoyancy > 1f && fluid.LinearDrag > 0f && fluid.AngularDrag > 0f, "floating debris has positive buoyancy and drag");
        Expect(T6ClientDebrisBodies.TryBuildFluidSettings(fallbackBoundsPreset, bodyProps, out var fallbackFluid), "empty buoyancy box falls back to body bounds");
        Near("fallback half extents", fallbackFluid.HalfExtents, new(10f, 10f, 10f));

        // 3. Debris contact impact audio gating (phys_impact_fx, intensity_limit, distance_cutoff, sndAliasPrefix).
        var loudContact = new T6ClientDebrisBodies.ImpactContact(1, 10, 20, new(100, 0, 0), Vector3.UnitZ, 250f, 80f, WorldBodyLayer.NonMovingWorld, "phy_wood_small");
        Expect(T6ClientDebrisBodies.TrySelectImpactSoundAlias(loudContact, Vector3.Zero, true, 50f, 800f, out string alias) && alias == "phy_wood_small",
            "loud nearby debris impact selects preset sound alias");
        Expect(!T6ClientDebrisBodies.TrySelectImpactSoundAlias(loudContact, Vector3.Zero, false, 50f, 800f, out _),
            "phys_impact_fx=0 suppresses debris impact audio");
        Expect(!T6ClientDebrisBodies.TrySelectImpactSoundAlias(loudContact with { NormalSpeed = 20f }, Vector3.Zero, true, 50f, 800f, out _),
            "speed below phys_impact_intensity_limit suppresses debris impact audio");
        Expect(!T6ClientDebrisBodies.TrySelectImpactSoundAlias(loudContact, new(1000, 0, 0), true, 50f, 800f, out _),
            "distance beyond phys_impact_distance_cutoff suppresses debris impact audio");
        Expect(T6ClientDebrisBodies.TrySelectImpactSoundAlias(loudContact with { SndAliasPrefix = "" }, Vector3.Zero, true, 50f, 800f, out string fallbackAlias) &&
            fallbackAlias == T6ClientDebrisBodies.DefaultImpactSoundAlias,
            "empty preset prefix falls back to default physics impact alias");

        // 4. Batched FX occlusion target resolution (World.TraceBatch -> visibility target).
        var clearRes = new TraceResult(TraceStatus.Ok, 0);
        var hitRes = new TraceResult(TraceStatus.Ok, 1);
        var blockingHit = new HitResultCore(true, false, 0.4f, 40f, Vector3.Zero, Vector3.Zero, Vector3.UnitZ, Vector3.Zero, Vector3.UnitX);
        var clearHit = new HitResultCore(false, false, 1f, 100f, Vector3.UnitX, Vector3.UnitX, Vector3.Zero, Vector3.Zero, Vector3.UnitX);
        Near("FX batch occlusion clear", T6ClientFxScene.ResolveBatchOcclusionTarget(clearRes, clearHit), 1f);
        Near("FX batch occlusion blocked", T6ClientFxScene.ResolveBatchOcclusionTarget(hitRes, blockingHit), 0f);
        Near("FX batch occlusion penetrating", T6ClientFxScene.ResolveBatchOcclusionTarget(hitRes, clearHit with { StartPenetrating = true }), 0f);

        // 5. Hipfire crosshair presentation (CG_DrawCrosshair -> CG_DrawReticleCenter + CG_DrawReticleSides).
        Expect(T6WeaponReticlePresentation.CrosshairWeaponStateAllowed(0) &&
            T6WeaponReticlePresentation.CrosshairWeaponStateAllowed(7) &&
            !T6WeaponReticlePresentation.CrosshairWeaponStateAllowed(11),
            "crosshair allowed on ready/firing and hidden during reload/sprint");
        Near("crosshair hip alpha", T6WeaponReticlePresentation.CrosshairAlpha(1f, 0f, false, false, 0.5f, 0.5f, false, 0f), 1f);
        Near("crosshair full ADS hidden", T6WeaponReticlePresentation.CrosshairAlpha(1f, 1f, true, false, 0.5f, 0.5f, false, 0f), 0f);
        Near("crosshair keepWhenADS", T6WeaponReticlePresentation.CrosshairAlpha(1f, 1f, true, true, 0.5f, 0.5f, false, 0f), 1f);
        float ofs = T6WeaponReticlePresentation.CrosshairSpreadOffset(4f, 0.63707f, 8, 1f);
        Expect(ofs > 8f, "spread angle expands crosshair offset past minimum");
        var crosshairOut = new List<T6.Content.LuiCod.LuiCodNativeQuadPic>(5);
        var placement = new T6WeaponReticlePresentation.Placement(new(2f, 2f), new(1280f, 720f), Vector2.Zero, 1f);
        T6WeaponReticlePresentation.BuildCrosshair(0x100u, 8, 0x200u, 12, ofs, Vector2.Zero, Vector4.One, placement, crosshairOut);
        Expect(crosshairOut.Count == 5 && crosshairOut[0].Material == 0x100u && crosshairOut[1].Material == 0x200u,
            "BuildCrosshair emits center dot and 4 rotated side ticks");
    }
}
