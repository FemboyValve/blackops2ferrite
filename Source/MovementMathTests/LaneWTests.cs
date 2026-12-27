using System.Numerics;
using T6.Game;

/// <summary>
/// Lane W (walk/air/jump/sprint) source-equation vectors. Each expected value is computed by hand from the
/// retail instruction sequence cited in the ported routine: CoDMPServer_s_PC.exe, addresses from its .map.
/// </summary>
static class LaneWTests
{
    static void Fail(string message) => throw new Exception(message);

    static void Near(string name, float actual, float expected, float tolerance = 0.0001f)
    {
        if (!(MathF.Abs(actual - expected) <= tolerance))
            Fail($"{name}: expected {expected:R}, got {actual:R}");
    }

    static void Exact(string name, float actual, float expected)
    {
        if (BitConverter.SingleToInt32Bits(actual) != BitConverter.SingleToInt32Bits(expected))
            Fail($"{name}: expected {expected:R} (0x{BitConverter.SingleToInt32Bits(expected):x8}), got {actual:R} (0x{BitConverter.SingleToInt32Bits(actual):x8})");
    }

    static void Vec(string name, Vector3 actual, Vector3 expected, float tolerance = 0.0001f)
    {
        if (!(Vector3.Distance(actual, expected) <= tolerance))
            Fail($"{name}: expected {expected}, got {actual}");
    }

    static (T6Pmove Pm, T6Pml Pml) Walker(int forward, int right, float frametime = 0.05f)
    {
        var pm = new T6Pmove
        {
            Ps = { ViewHeightTarget = 60, GroundEntityNum = 0x3fe, JumpTime = -100000 },
            Cmd = new T6UserCmd { ServerTime = 10000, Forwardmove = (sbyte)forward, Rightmove = (sbyte)right }
        };
        var pml = new T6Pml
        {
            Frametime = frametime,
            Walking = 1,
            GroundPlane = 1,
            Forward = Vector3.UnitX,
            Right = new(0, -1, 0),
            GroundTrace = { Normal = Vector3.UnitZ, Fraction = 0.5f, Walkable = true }
        };
        return (pm, pml);
    }

    public static void Run()
    {
        var hooks = new StubHooks();
        var env = new StubEnvironment();

        // ---- PM_CmdScale_Walk (0x00848820) ----
        static float WishSpeed(T6Pmove pm, StubHooks hooks) =>
            MathF.Sqrt(pm.Cmd.Forwardmove * pm.Cmd.Forwardmove + pm.Cmd.Rightmove * pm.Cmd.Rightmove) *
            T6PmoveWalk.CmdScaleWalk(pm, pm.Cmd, hooks);
        Near("walk forward", WishSpeed(Walker(127, 0).Pm, hooks), 190f, 0.001f);
        Near("walk back (player_backSpeedScale 0.7)", WishSpeed(Walker(-127, 0).Pm, hooks), 133f, 0.001f);
        Near("walk strafe (player_strafeSpeedScale 0.8)", WishSpeed(Walker(0, 127).Pm, hooks), 152f, 0.001f);
        Near("walk diagonal", WishSpeed(Walker(127, 127).Pm, hooks), 190f, 0.001f);
        var crouch = Walker(127, 0).Pm;
        crouch.Ps.ViewHeightTarget = 40;
        Near("crouch forward (0.65)", WishSpeed(crouch, hooks), 123.5f, 0.001f);
        var prone = Walker(127, 0).Pm;
        prone.Ps.ViewHeightTarget = 11;
        Near("prone forward (0.15)", WishSpeed(prone, hooks), 28.5f, 0.001f);
        var sprint = Walker(127, 0).Pm;
        sprint.Ps.PmFlags |= T6PmFlags.Sprint;
        Near("sprint forward (1.5 at standing view height)", WishSpeed(sprint, hooks), 285f, 0.001f);
        sprint.Ps.ViewHeightTarget = 40;
        Near("sprint crouched (no 1.5, 0.65)", WishSpeed(sprint, hooks), 123.5f, 0.001f);
        var lean = Walker(127, 0).Pm;
        lean.Ps.Leanf = 0.5f;
        Near("leaning (0.4)", WishSpeed(lean, hooks), 76f, 0.001f);
        var wading = Walker(127, 0).Pm;
        wading.Ps.Waterlevel = 1;
        float wadeFactor = 1.0f - 1f * BitConverter.Int32BitsToSingle(0x3eaaaaab) * BitConverter.Int32BitsToSingle(0x3ecccccc);
        Exact("wading factor", T6PmoveWalk.CmdScaleWalk(wading, wading.Cmd, hooks),
            190f * 127f / (MathF.Sqrt(127f * 127f) * 127f) * wadeFactor);
        var multiplier = Walker(127, 0).Pm;
        multiplier.Ps.MoveSpeedScaleMultiplier = 0.5f;
        Near("moveSpeedScaleMultiplier", WishSpeed(multiplier, hooks), 95f, 0.001f);
        if (T6PmoveWalk.CmdScaleWalk(Walker(0, 0).Pm, new T6UserCmd(), hooks) != 0f)
            Fail("PM_CmdScale_Walk must return 0 without input");

        // ---- PM_CmdScale (lane M's port, used by PM_AirMove) ----
        var air = Walker(-127, 0).Pm;
        Near("air back (no back scale)", 127f * T6PmoveShared.CmdScale(air.Ps, air.Cmd, air.Dvars), 190f, 0.001f);

        // ---- PM_DamageScale_Walk (0x00848b30) ----
        var dvars = new T6MovementDvars();
        Exact("damage scale, no timer", T6PmoveWalk.DamageScaleWalk(0, dvars), 1f);
        Exact("damage scale, minScale 0", T6PmoveWalk.DamageScaleWalk(375, dvars), 1f);
        dvars.PlayerDmgtimerMinScale = 0.5f;
        Exact("damage scale, 375 of 750", T6PmoveWalk.DamageScaleWalk(375, dvars), -1.0f / 750f * 0.5f * 375f + 1.0f);
        dvars.PlayerDmgtimerMaxTime = 0f;
        Exact("damage scale, maxTime 0", T6PmoveWalk.DamageScaleWalk(375, dvars), 1f);

        // ---- PM_CmdScaleForStance / PM_GetViewHeightLerp (0x008473c0 / 0x0084ae80) ----
        var lerp = Walker(127, 0).Pm;
        lerp.Ps.ViewHeightTarget = 11;
        lerp.Ps.ViewHeightLerpTime = lerp.Cmd.ServerTime - 300;
        lerp.Ps.ViewHeightLerpTarget = 11;
        Exact("crouch->prone half way", T6PmoveWalk.CmdScaleForStance(lerp), (1f - 0.5f) * 0.65f + 0.5f * 0.15f);
        lerp.Ps.PmFlags |= T6PmFlags.Dive;
        Exact("dive stance scale", T6PmoveWalk.CmdScaleForStance(lerp), 1f);

        // ---- PM_WalkMove (0x008498f0) ----
        var (walk, walkPml) = Walker(127, 0);
        T6PmoveWalk.WalkMove(walk, walkPml, hooks, env);
        // friction: speed 0 < 1 zeroes; wishspeed 190, accel 9: accelspeed = 0.05 * 9 * 190.
        Vec("walk accelerate", walk.Ps.Velocity, new(0.05f * 9f * 190f, 0, 0));
        if (hooks.LastStepSlideGravity != 0)
            Fail("PM_WalkMove must call PM_StepSlideMove(pm, pml, 0)");
        var (crouchWalk, crouchPml) = Walker(127, 0);
        crouchWalk.Ps.ViewHeightTarget = 40;
        T6PmoveWalk.WalkMove(crouchWalk, crouchPml, hooks, env);
        Near("crouch accelerate (12)", crouchWalk.Ps.Velocity.X, 0.05f * 12f * 123.5f, 0.001f);
        var (proneWalk, pronePml) = Walker(127, 0);
        proneWalk.Ps.ViewHeightTarget = 11;
        T6PmoveWalk.WalkMove(proneWalk, pronePml, hooks, env);
        Near("prone accelerate (19)", proneWalk.Ps.Velocity.X, 28.5f, 0.001f); // capped at addspeed 28.5
        var (damaged, damagedPml) = Walker(127, 0);
        damaged.Ps.PmFlags |= T6PmFlags.Damaged;
        T6PmoveWalk.WalkMove(damaged, damagedPml, hooks, env);
        Near("damaged accelerate (9 * 0.25)", damaged.Ps.Velocity.X, 0.05f * 9f * 0.25f * 190f, 0.001f);
        var (slick, slickPml) = Walker(127, 0);
        slickPml.GroundTrace.Sflags = 2;
        slick.Ps.Velocity = new(0, 0, 0);
        T6PmoveWalk.WalkMove(slick, slickPml, hooks, env);
        // slick ground: accel 2 (0.05*2*190 = 19 in x), then PM_DoSlideAdjustments on a flat slide surface
        // (flattened normal is zero: InverseLength(0) = 1, direction (0,0,0)), then gravity: vz -= 800 * 0.05.
        Near("slick walk x", slick.Ps.Velocity.X, 19f, 0.001f);
        Near("slick walk gravity", slick.Ps.Velocity.Z, -40f, 0.001f);
        var (sprintWalk, sprintPml) = Walker(127, 127);
        sprintWalk.Ps.PmFlags |= T6PmFlags.Sprint;
        T6PmoveWalk.WalkMove(sprintWalk, sprintPml, hooks, env);
        if (sprintWalk.Cmd.Rightmove != 84)
            Fail($"PM_WalkMove must write (int)(rightmove * 0.667) back into pm->cmd, got {sprintWalk.Cmd.Rightmove}");
        var (timer, timerPml) = Walker(0, 0);
        timer.Ps.DamageTimer = 100;
        T6PmoveWalk.WalkMove(timer, timerPml, hooks, env);
        if (timer.Ps.DamageTimer != 50)
            Fail($"damageTimer must drop by (int)(frametime * -1000), got {timer.Ps.DamageTimer}");

        // ---- Jump_Check / Jump_Start (0x00838140 / 0x00837d80) ----
        var (jumper, jumpPml) = Walker(0, 0);
        jumper.Cmd.ButtonBits0 = T6ButtonBits.Jump;
        jumper.Ps.AimSpreadScale = 200f;
        jumper.Ps.Origin = new(0, 0, 32);
        T6PmoveWalk.WalkMove(jumper, jumpPml, hooks, env);
        Exact("jump launch speed", jumper.Ps.Velocity.Z, MathF.Sqrt(800f * (39f * 2f)));
        if (jumper.Ps.JumpTime != 10000 || jumper.Ps.JumpOriginZ != 32f || jumper.Ps.GroundEntityNum != 0x3ff ||
            (jumper.Ps.PmFlags & T6PmFlags.Jumped) == 0 || jumpPml.Walking != 0)
            Fail("Jump_Start state differs");
        Exact("jump spread (+64, clamp 255)", jumper.Ps.AimSpreadScale, 255f);
        if (hooks.LastStepSlideGravity != 1)
            Fail("a jump must continue in PM_AirMove (PM_StepSlideMove gravity 1)");
        var (held, heldPml) = Walker(0, 0);
        held.Cmd.ButtonBits0 = T6ButtonBits.Jump;
        held.Oldcmd.ButtonBits0 = T6ButtonBits.Jump;
        if (T6Jump.Check(held, heldPml, hooks) || (held.Cmd.ButtonBits0 & T6ButtonBits.Jump) != 0)
            Fail("Jump_Check must consume a held +jump (0x008381a7)");
        var (cooldown, cooldownPml) = Walker(0, 0);
        cooldown.Cmd.ButtonBits0 = T6ButtonBits.Jump;
        cooldown.Ps.JumpTime = 10000 - 499;
        if (T6Jump.Check(cooldown, cooldownPml, hooks) || (cooldown.Cmd.ButtonBits0 & T6ButtonBits.Jump) == 0)
            Fail("Jump_Check cooldown: 499 ms must not jump nor clear the button");
        cooldown.Ps.JumpTime = 10000 - 500;
        if (!T6Jump.Check(cooldown, cooldownPml, hooks))
            Fail("Jump_Check cooldown: 500 ms must jump");
        var (slickJump, slickJumpPml) = Walker(0, 0);
        slickJump.Cmd.ButtonBits0 = T6ButtonBits.Jump;
        slickJumpPml.GroundTrace.Sflags = 2;
        if (T6Jump.Check(slickJump, slickJumpPml, hooks))
            Fail("Jump_Check must not jump from slick ground");
        var (landed, landedPml) = Walker(0, 0);
        landed.Cmd.ButtonBits0 = T6ButtonBits.Jump;
        landed.Ps.PmFlags |= T6PmFlags.Jumped;
        landed.Ps.PmTime = 1200;
        T6Jump.Start(landed, landedPml, T6Jump.JumpHeight);
        float landFactor = 1200f * 1.5f * BitConverter.Int32BitsToSingle(0x3a1a33cd) + 1f;
        Exact("double-jump launch", landed.Ps.Velocity.Z, MathF.Sqrt(800f * (39f * 2f) / landFactor));

        // ---- Jump_GetSlowdownFriction / Jump_ApplySlowdown (0x00837c90 / 0x00837bc0) ----
        var md = new T6MovementDvars();
        Exact("slowdown friction 0", T6Jump.GetSlowdownFriction(new T6PlayerState { PmTime = 0 }, md), 1f);
        Exact("slowdown friction 1699", T6Jump.GetSlowdownFriction(new T6PlayerState { PmTime = 1699 }, md),
            1699f * 1.5f * BitConverter.Int32BitsToSingle(0x3a1a33cd) + 1f);
        Exact("slowdown friction 1700", T6Jump.GetSlowdownFriction(new T6PlayerState { PmTime = 1700 }, md), 2.5f);
        md.JumpSlowdownEnable = false;
        Exact("slowdown disabled", T6Jump.GetSlowdownFriction(new T6PlayerState { PmTime = 1700 }, md), 1f);
        md.JumpSlowdownEnable = true;
        var high = new T6PlayerState { PmTime = 0, JumpOriginZ = 0, Origin = new(0, 0, 18), Velocity = new(100, 0, -10) };
        T6Jump.ApplySlowdown(high, md);
        Vec("landing at the apex band (0.5)", high.Velocity, new(50, 0, -5));
        if (high.PmTime != 1200) Fail("landing high must set pm_time 1200");
        var low = new T6PlayerState { PmTime = 0, JumpOriginZ = 0, Origin = new(0, 0, 17.9f), Velocity = new(100, 0, 0) };
        T6Jump.ApplySlowdown(low, md);
        Vec("landing below jumpOriginZ + 18 (0.65)", low.Velocity, new(65, 0, 0));
        if (low.PmTime != 1800) Fail("landing low must set pm_time 1800");
        var mid = new T6PlayerState { PmTime = 900, Velocity = new(100, 0, 0) };
        T6Jump.ApplySlowdown(mid, md);
        Vec("pm_time running (1.0)", mid.Velocity, new(100, 0, 0));
        var expired = new T6PlayerState { PmTime = 1801, PmFlags = T6PmFlags.Jumped, JumpOriginZ = 5, Velocity = new(100, 0, 0) };
        T6Jump.ApplySlowdown(expired, md);
        if ((expired.PmFlags & T6PmFlags.Jumped) != 0 || expired.JumpOriginZ != 0) Fail("expired slowdown must clear the jump");
        Vec("expired slowdown (0.65)", expired.Velocity, new(65, 0, 0));

        // ---- Jump_ClampVelocity / Jump_GetStepHeight (0x00837d00 / 0x00837b20) ----
        var clamp = new T6PlayerState { Gravity = 800, JumpOriginZ = 0, Origin = new(0, 0, 38.95f), Velocity = new(0, 0, 100) };
        T6Jump.ClampVelocity(clamp, new(0, 0, 38f));
        Exact("clamp at apex (< 0.1 left)", clamp.Velocity.Z, 0f);
        clamp = new T6PlayerState { Gravity = 800, JumpOriginZ = 0, Origin = new(0, 0, 30f), Velocity = new(0, 0, 200) };
        T6Jump.ClampVelocity(clamp, new(0, 0, 29f));
        Exact("clamp to sqrt(g * 2 * remaining)", clamp.Velocity.Z, (float)Math.Sqrt(800f * (9f * 2f)));
        if (!T6Jump.GetStepHeight(new T6PlayerState { JumpOriginZ = 0 }, new(0, 0, 30), md, out float step) || step != 9f)
            Fail("Jump_GetStepHeight near the apex must return apex - z");
        if (!T6Jump.GetStepHeight(new T6PlayerState { JumpOriginZ = 0 }, new(0, 0, 0), md, out step) || step != 18f)
            Fail("Jump_GetStepHeight must return jump_stepSize (18)");
        if (T6Jump.GetStepHeight(new T6PlayerState { JumpOriginZ = 0 }, new(0, 0, 39), md, out _))
            Fail("Jump_GetStepHeight at the apex must fail");

        // ---- Jump_PushOffLadder (0x00837ea0) ----
        var ladder = new T6PlayerState { Velocity = new(0, 0, 100), VLadderVec = new(-1, 0, 0), PmFlags = T6PmFlags.Ladder };
        T6Jump.PushOffLadder(ladder, new T6Pml { Forward = Vector3.UnitX }, md);
        Vec("push off a ladder faced head-on", ladder.Velocity, new(-128, 0, 75));
        if ((ladder.PmFlags & T6PmFlags.Ladder) != 0) Fail("Jump_PushOffLadder must clear the ladder flag");

        // ---- Jump_AddSurfaceEvent (0x008380a0) ----
        var surface = new T6PlayerState();
        T6Jump.AddSurfaceEvent(surface, new T6Pml { GroundTrace = { Sflags = 7u << 0x14 } });
        if (surface.PredictableEventSequence != 1 || surface.PredictableEvents[0] != 0x88 ||
            surface.PredictableEventParms[0] != 7)
            Fail("Jump_AddSurfaceEvent surface event differs");
        T6Jump.AddSurfaceEvent(surface, new T6Pml());
        if (surface.PredictableEventSequence != 1) Fail("Jump_AddSurfaceEvent must skip surface 0 on land");

        // ---- PM_AirMove (0x008490b0) ----
        var (airPm, airPml) = Walker(127, 0);
        airPml.Walking = 0;
        airPml.GroundPlane = 0;
        airPm.Ps.GroundEntityNum = 0x3ff;
        T6PmoveAir.AirMove(airPm, airPml, hooks, env);
        // PM_CmdScale 190/127, wishspeed 190, air accelerate 1.0: 0.05 * 1 * 190.
        Vec("air accelerate", airPm.Ps.Velocity, new(9.5f, 0, 0));
        if (hooks.LastStepSlideGravity != 1) Fail("PM_AirMove must call PM_StepSlideMove(pm, pml, 1)");
        var clipPs = new T6PlayerState { Velocity = new(0, 0, -100) };
        T6PmoveAir.ClipAirVelocity(clipPs, Vector3.UnitZ);
        // Server 0x00849465 keeps the backoff unrounded on the x87 stack; t6mp 0x0094731e rounds every step to float.
        Exact("air ground-plane clip (overbounce 1.001)", clipPs.Velocity.Z,
            T6Arithmetic.IsClient ? 1.0f * -(-100f - 100.0f * 0.001f) + -100f
                : (float)(1.0 * -((double)-100f - 100.0 * (double)0.001f) + -100f));

        // ---- PM_DoSlideAdjustments (0x00848210) ----
        var slidePs = new T6PlayerState { Velocity = new(600, 0, 0) };
        var slidePml = new T6Pml { Frametime = 0.05f, GroundTrace = { Sflags = 2, Normal = Vector3.Normalize(new(1, 0, 1)) } };
        T6PmoveAir.DoSlideAdjustments(slidePs, slidePml, md);
        // accelerate toward +x: addspeed 4000 - 600, accelspeed 0.05 * 2 * 4000 = 400 -> 1000; cap: 1000 > 500 * 500? no.
        Near("slide accelerate", slidePs.Velocity.X, 1000f, 0.001f);

        // ---- Sprint (PM_UpdateSprint 0x00847970, BG_GetMaxSprintTime 0x00844e50) ----
        var sprintPm = new T6Pmove { Ps = { SprintState = { SprintDuration = 4000 } } };
        if (T6Sprint.GetMaxSprintTime(sprintPm.Ps, sprintPm, hooks) != 4000)
            Fail("BG_GetMaxSprintTime must be sprintDuration * sprintDurationScale (1.0)");
        sprintPm.Ps.EFlags |= 0x4000;
        if (T6Sprint.GetMaxSprintTime(sprintPm.Ps, sprintPm, hooks) != 740)
            Fail("BG_GetMaxSprintTime in a vehicle must be 740");
        sprintPm.Ps.EFlags = 0;
        sprintPm.Ps.Perks1 = 1u << 5;
        if (T6Sprint.GetMaxSprintTime(sprintPm.Ps, sprintPm, hooks) != 8000)
            Fail("BG_GetMaxSprintTime with the long-sprint perk must double");
        sprintPm.Ps.SprintState.SprintDuration = 10000;
        if (T6Sprint.GetMaxSprintTime(sprintPm.Ps, sprintPm, hooks) != 0x3fff)
            Fail("BG_GetMaxSprintTime must clamp to 0x3fff");
        var shortSprint = new T6Pmove
        {
            Ps = { SprintState = { SprintDuration = 1000 } },
            Cmd = new T6UserCmd { ServerTime = 5000, Forwardmove = 127, ButtonBits0 = T6ButtonBits.Sprint }
        };
        T6Sprint.Update(shortSprint, hooks);
        if ((shortSprint.Ps.PmFlags & T6PmFlags.Sprint) != 0)
            Fail("PM_UpdateSprint must not start with 1000 ms or less left");
        shortSprint.Ps.SprintState.SprintDuration = 1001;
        T6Sprint.Update(shortSprint, hooks);
        if ((shortSprint.Ps.PmFlags & T6PmFlags.Sprint) == 0)
            Fail("PM_UpdateSprint must start with more than 1000 ms left");
        var jumpedSprint = new T6Pmove
        {
            Ps = { PmFlags = T6PmFlags.Jumped, PmTime = 0, SprintState = { SprintDuration = 4000 } },
            Cmd = new T6UserCmd { ServerTime = 5000, Forwardmove = 127, ButtonBits0 = T6ButtonBits.Sprint }
        };
        T6Sprint.Update(jumpedSprint, hooks);
        if ((jumpedSprint.Ps.PmFlags & T6PmFlags.Sprint) == 0)
            Fail("PM_SprintStartInterferingButtons: jumped with pm_time 0 does not interfere (0x00847342)");

        // ---- PmoveSingle's velocity correction and snap (0x00851f6a..0x00852060) ----
        var snap = new T6Pmove { Ps = { Origin = new(1, 0, 0), Velocity = new(100.7f, -3.7f, 0) } };
        var snapPml = new T6Pml { Frametime = 0.05f, PreviousOrigin = Vector3.Zero };
        T6PmoveSingle.CorrectVelocityFromDelta(snap, snapPml);
        // moved 1 unit: 1 / 0.0025 = 400 < (100.7^2 + 3.7^2) * 0.25 -> velocity = delta / frametime = (20, 0, 0).
        Vec("velocity from delta", snap.Ps.Velocity, new(20, 0, 0));
        var keep = new T6Pmove { Ps = { Origin = new(5, 0, 0), Velocity = new(100.7f, -3.7f, 0) } };
        T6PmoveSingle.CorrectVelocityFromDelta(keep, new T6Pml { Frametime = 0.05f });
        Vec("MP velocity truncation (cvttss2si)", keep.Ps.Velocity, new(100, -3, 0), 0f);
        var zombie = new T6Pmove { SessionModeState = 0x10, Ps = { Origin = new(5, 0, 0), OtherFlags = 0x20, Velocity = new(100.7f, -3.7f, 0) } };
        T6PmoveSingle.CorrectVelocityFromDelta(zombie, new T6Pml { Frametime = 0.05f });
        Vec("zombies otherFlags 0x20 keeps fractions", zombie.Ps.Velocity, new(100.7f, -3.7f, 0), 0f);

        // ---- PM_CheckDuck stance epilogue (0x0084bfd3..0x0084c09d) ----
        var duck = new T6Pmove { Ps = { ViewHeightTarget = 40, EFlags = 8 | 0x100, PmFlags = T6PmFlags.Prone | T6PmFlags.Sprint } };
        T6CheckDuck.ApplyEffectiveStance(duck);
        if (duck.Maxs.Z != 50f || duck.Ps.EFlags != (4u | 0x100) || duck.Ps.PmFlags != (T6PmFlags.Ducked | T6PmFlags.Sprint))
            Fail("PM_CheckDuck crouch epilogue differs");
        duck.Ps.ViewHeightTarget = 11;
        T6CheckDuck.ApplyEffectiveStance(duck);
        if (duck.Maxs.Z != 30f || duck.Ps.EFlags != (8u | 0x100) || duck.Ps.PmFlags != (T6PmFlags.Prone | T6PmFlags.Sprint))
            Fail("PM_CheckDuck prone epilogue differs");
        duck.Ps.ViewHeightTarget = 60;
        T6CheckDuck.ApplyEffectiveStance(duck);
        if (duck.Maxs.Z != 70f || duck.Ps.EFlags != 0x100u || duck.Ps.PmFlags != T6PmFlags.Sprint)
            Fail("PM_CheckDuck stand epilogue differs");
        duck.Ps.PmFlags |= T6PmFlags.Dive;
        duck.Ps.ViewHeightCurrent = 45f;
        T6CheckDuck.ApplyEffectiveStance(duck);
        if (duck.Maxs.Z != 50f) Fail("PM_CheckDuck dive hull follows viewHeightCurrent");

        // ---- T6PmoveMath ----
        if (T6PmoveMath.Cvttss2si(-3.7f) != -3 || T6PmoveMath.Cvttss2si(float.NaN) != int.MinValue ||
            T6PmoveMath.Cvttss2si(3e9f) != int.MinValue)
            Fail("cvttss2si semantics differ");
        Exact("inverse length guard", T6PmoveMath.InverseLength(0f), 1f);
    }
}

sealed class StubHooks : IT6PmoveHooks
{
    public uint LastStepSlideGravity = uint.MaxValue;
    public bool OverlayReticleBlocksMove(T6PlayerState ps) => false;
    public bool WeaponAmmoAvailable(T6PlayerState ps) => true;
    public bool WeaponOverheating(T6PlayerState ps) => false;
    public bool IsDualWield(T6PlayerState ps) => false;
    public uint DualWieldWeaponData(T6PlayerState ps) => 0;
    public int AmmoInClip(T6PlayerState ps, uint weaponData) => 0;
    public bool WeaponUnlimitedAmmo(T6PlayerState ps, uint weaponData) => false;
    public bool PlayerDisableWeaponsOnVehicle() => false;
    public bool WeaponFreezeMovementWhenFiring(T6PlayerState ps) => false;
    public bool WeaponOffhandSlotIsEquipment(T6PlayerState ps) => false;
    public void VehicleMove(T6Pmove pm, T6Pml pml) { }
    public bool GametypeCondition(T6Pmove pm) => false;
    public void MeleeChargeUpdate(T6Pmove pm, T6Pml pml) { }
    public void AdjustAimSpreadScale(T6Pmove pm, T6Pml pml) { }
    public float GetWaterHeight(Vector3 origin) => -131072f;
    public void GroundTrace(T6Pmove pm, T6Pml pml) { }
    public bool CanCrouch(T6Pmove pm) => true;
    public bool CanStand(T6Pmove pm) => true;
    public void UpdateScriptedAnim(T6Pmove pm, T6Pml pml) { }
    public void UpdateAimDownSightFlag(T6Pmove pm, T6Pml pml) { }
    public void UpdateAimDownSightLerp(T6Pmove pm, T6Pml pml) { }
    public void UpdateSpinLerp(T6Pmove pm, T6Pml pml) { }
    public void FlyMove(T6Pmove pm, T6Pml pml) { }
    public void ClipCameraToHeliPatch(T6Pmove pm) { }
    public void WeaponIdle(T6PlayerState ps) { }
    public void WeaponTurret(T6Pmove pm, T6Pml pml) { }
    public void TurretNvgTrigger(T6Pmove pm) { }
    public void VehicleDrive(T6Pmove pm) { }
    public void DtpInterrupt(T6Pmove pm) { }
    public void UpdateVisionAnims(T6Pmove pm, T6Pml pml) { }
    public void DeadMove(T6PlayerState ps) { }
    public void CheckLadderMove(T6Pmove pm, T6Pml pml) { }
    public void WeaponThrustCheck(T6Pmove pm, T6Pml pml) { }
    public void DtpCheckForEnd(T6Pmove pm) { }
    public void AirMove(T6Pmove pm, T6Pml pml) { }
    public void WalkMove(T6Pmove pm, T6Pml pml) { }
    public void SwimMove(T6Pmove pm, T6Pml pml) { }
    public void LadderMove(T6Pmove pm, T6Pml pml) { }
    public void UpdatePush(T6Pmove pm) { }
    public void Footsteps(T6Pmove pm, T6Pml pml) { }
    public void Weapon(T6Pmove pm, T6Pml pml) { }
    public void FoliageSounds(T6Pmove pm, T6Pml pml) { }
    public void FootstepsNotMoving(T6Pmove pm, T6Pml pml, bool p) { }
    public void StepSlideMove(T6Pmove pm, T6Pml pml, uint gravity) => LastStepSlideGravity = gravity;
    public void MantleCheck(T6Pmove pm, T6Pml pml) { }
    public void MantleMove(T6Pmove pm, T6PlayerState ps, T6Pml pml) { }
    public T6MoveWeaponDef WeaponDef(uint weaponData) => (weaponData & 0xff) == 0
        ? T6MoveWeaponDef.DefaultWeaponMp : throw new InvalidOperationException("test weapon");
    public T6MoveWeaponAttachment WeaponAttachment(uint weaponData, uint index) =>
        throw new InvalidOperationException("test attachment");
    public T6MoveWeaponAttachment DefaultWeaponAttachment() => throw new InvalidOperationException("test attachment");
    public bool IsEntWalkable(T6Pmove pm, int entityNum) => true;
    public int DtpUpdate(T6Pmove pm, T6Pml pml) => 0;
    public void DtpAirMove(T6PlayerState ps, T6Pmove pm) => throw new InvalidOperationException("dtp");
    public float ZombieClientGravityScale(int clientNum) => 1f;
    public float ShellshockMovementScale(int shellshockIndex) => throw new InvalidOperationException("shellshock");
}

sealed class StubEnvironment : IT6MoveEnvironment
{
    public T6MovementDvars Dvars { get; } = new();
    public bool ZombieSessionMode => false;
    public T6Trace Trace(T6Pmove pm, Vector3 start, Vector3 mins, Vector3 maxs, Vector3 end, int passEntityNum,
        uint contentMask) => T6Trace.Clear;
    public T6Trace TracePointWorld(Vector3 start, Vector3 end, uint contentMask) => T6Trace.Clear;
    public T6Trace TracePointToEntity(Vector3 start, Vector3 end, int entityNum) => T6Trace.Clear;
    public T6Trace HandlerTrace(Vector3 start, Vector3 mins, Vector3 maxs, Vector3 end, int passEntityNum, uint contentMask) => T6Trace.Clear;
    public void StepSlideMove(T6Pmove pm, T6Pml pml, int gravity) { }
    public bool JumpCheck(T6Pmove pm, T6Pml pml) => false;
    public void AirMove(T6Pmove pm, T6Pml pml) { }
    public bool ViewmodelWeaponHasPerk(T6PlayerState ps, int perk) => false;
    public bool WeaponMountable(T6PlayerState ps) => false;
    public int AmmoInClip(T6PlayerState ps) => 0;
    public bool GetWaterForce(Vector3 point, out Vector3 direction, out float force)
    {
        direction = Vector3.Zero;
        force = 0;
        return false;
    }
    public float MeleeChargeFriction(T6Pmove pm, T6Pml pml) => throw new InvalidOperationException("melee");
    public float DtpReduceFriction(T6Pmove pm, T6PlayerState ps) => throw new InvalidOperationException("dtp");
    public bool HatchCheck(T6Pmove pm, T6Pml pml) => false;
    public IT6MantleAnims? MantleAnims => null;
}
