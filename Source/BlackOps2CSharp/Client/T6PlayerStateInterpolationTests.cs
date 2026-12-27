using System.Buffers.Binary;
using System.Numerics;

namespace T6.Game;

internal static class T6PlayerStateInterpolationTests
{
    [HudSuite("prediction-interpolation")]
    static void AuthenticatedFields(T6HudRig rig)
    {
        // Expected values paired with unchanged t6mp client 007b93d0 oracle.
        var a = new T6PlayerState { CommandTime = 1000, BobCycle = 250, Origin = new(10, 20, 30), Velocity = new(2, 4, 6),
            ViewanglesPitch = 350, ViewanglesYaw = 10, ViewanglesRoll = 5,
            DeltaAnglesPitch = 350, DeltaAnglesYaw = 10, DeltaAnglesRoll = 5,
            LinkFlags = 4, LinkAngles = new(350, 10, 5), ViewHeightCurrent = 40,
            AimSpreadScale = 10, Leanf = .2f, FWeaponPosFrac = .2f };
        var b = new T6PlayerState { CommandTime = 1050, BobCycle = 5, Origin = new(30, 40, 50), Velocity = new(6, 8, 10),
            ViewanglesPitch = 10, ViewanglesYaw = 30, ViewanglesRoll = 15,
            DeltaAnglesPitch = 10, DeltaAnglesYaw = 30, DeltaAnglesRoll = 15,
            LinkAngles = new(10, 30, 15), ViewHeightCurrent = 60, ViewHeightLerpTime = 1,
            AimSpreadScale = 30, Leanf = .6f, FWeaponPosFrac = .6f, CursorHintString = 23, CursorHintEntIndex = 42 };
        var p = T6PlayerStateInterpolation.Interpolate(a, b, 1000, 1050, 1025);
        rig.Check(p.CommandTime == 1050 && p.BobCycle == 255 && p.Origin == new Vector3(20, 30, 40), "native next PS copy, bob wrap without output mask, position");
        rig.Check(p.Velocity == new Vector3(4, 6, 8) && p.ViewanglesPitch == 360 && p.DeltaAnglesPitch == 360 && p.LinkAngles == new Vector3(360, 20, 10), "native shortest angles preserve unnormalized output and all vector components");
        rig.Check(MathF.Abs(p.Leanf - .4f) < 1e-6 && MathF.Abs(p.FWeaponPosFrac - .4f) < 1e-6 && p.AimSpreadScale == 20 && p.ViewHeightCurrent == 50, "native lean ADS spread and active height blend");
        rig.Check(p.CursorHintString == -1 && p.CursorHintEntIndex == 1023, "native absent cursor reset");
        b.OtherFlags = 0x100; b.ViewHeightLerpTime = 0;
        p = T6PlayerStateInterpolation.Interpolate(a, b, 1000, 1050, 1025);
        rig.Check(p.ViewanglesPitch == 10 && p.DeltaAnglesPitch == 10 && p.LinkAngles == b.LinkAngles && p.ViewHeightCurrent == 60, "flag100 suppresses all angle blends; inactive height copies next");
        rig.Check(T6PlayerStateInterpolation.Fraction(1000, 1050, 975) == 0 && T6PlayerStateInterpolation.Fraction(1000, 1050, 1075) == 1.5f && T6PlayerStateInterpolation.Fraction(1000, 1000, 1025) == 0, "native fraction lower clamp, extrapolation, zero denominator");
        p = T6PlayerStateInterpolation.Interpolate(a, b, 1000, 1000, 1025);
        rig.Check(p.Origin == b.Origin && p.BobCycle == 5 && p.CursorHintString == 23, "equal times copy next without any interpolation side effects");
        a.VehicleStateEntity = b.VehicleStateEntity = 40;
        b.VehicleStateFlags = 4;
        a.VehicleStateOrigin = new(10, 20, 30); b.VehicleStateOrigin = new(30, 40, 50);
        a.VehicleStateAngles = new(350, 10, 5); b.VehicleStateAngles = new(10, 30, 15);
        a.VehicleStateAngVelocity = new(2, 4, 6); b.VehicleStateAngVelocity = new(6, 8, 10);
        a.VehicleStateTiltVelocity = new(2, 4); b.VehicleStateTiltVelocity = new(6, 8);
        p = T6PlayerStateInterpolation.Interpolate(a, b, 1000, 1050, 1025);
        rig.Check(p.VehicleStateOrigin == new Vector3(20, 30, 40) && p.VehicleStateAngles == new Vector3(360, 20, 10) &&
            p.VehicleStateAngVelocity == new Vector3(4, 6, 8) && p.VehicleStateTilt == new Vector2(360, 20) && p.VehicleStateTiltVelocity == new Vector2(4, 6),
            "same vehicle interpolates authored state and derives tilt from interpolated angles");
        a.VehicleStateEntity = 1023;
        p = T6PlayerStateInterpolation.Interpolate(a, b, 1000, 1050, 1025);
        rig.Check(p.VehicleStateOrigin == b.VehicleStateOrigin && p.VehicleStateAngles == b.VehicleStateAngles &&
            p.VehicleStateFlags == 0 && p.VehicleStateAngVelocity == Vector3.Zero && p.VehicleStateTilt == Vector2.Zero,
            "vehicle switch without captured pose falls back to next vehicle state origin/angles and resets velocities");
        p = T6PlayerStateInterpolation.Interpolate(a, b, 1000, 1050, 1025,
            entityPose: entity => entity == 40 ? (new Vector3(7, 8, 9), new Vector3(10, 11, 12)) : null);
        rig.Check(p.VehicleStateOrigin == new Vector3(7, 8, 9) && p.VehicleStateFlags == 0 && p.VehicleStateAngVelocity == Vector3.Zero,
            "vehicle switch adopts supplied captured pose and source velocity reset");

        // ViewClamp for a player in a vehicle (eFlags 0x4000) must interpolate cleanly without throwing.
        var vehPrev = new T6PlayerState { EFlags = 0x4000, VehicleStateEntity = 40,
            ViewAngleClampBase = new(350, 10), ViewAngleClampRange = new(20, 40) };
        var vehNext = new T6PlayerState { EFlags = 0x4000, VehicleStateEntity = 40,
            ViewAngleClampBase = new(10, 30), ViewAngleClampRange = new(60, 80) };
        var vehOut = vehNext.Clone();
        T6PlayerStateInterpolation.ViewClamp(vehPrev, vehNext, vehOut, 0.5f);
        rig.Check(vehOut.ViewAngleClampBase == new Vector2(360, 20) && vehOut.ViewAngleClampRange == new Vector2(40, 60),
            "vehicle ViewClamp interpolates clamp base and range for same viewlocked vehicle");
        vehPrev.VehicleStateEntity = 1023;
        vehOut = vehNext.Clone();
        T6PlayerStateInterpolation.ViewClamp(vehPrev, vehNext, vehOut, 0.5f);
        rig.Check(vehOut.ViewAngleClampBase == vehNext.ViewAngleClampBase && vehOut.ViewAngleClampRange == vehNext.ViewAngleClampRange,
            "vehicle ViewClamp without matching vehicle entity leaves next clamp without throwing");
        T6PlayerStateInterpolation.ViewClamp(vehPrev, vehNext, vehOut, 0.5f, _ => true);
        rig.Check(vehOut.ViewAngleClampBase == new Vector2(360, 20) && vehOut.ViewAngleClampRange == new Vector2(40, 60),
            "vehicle ViewClamp honours custom vehicleShouldInterpolateViewClamp callback");
    }

    [HudSuite("prediction-interpolation")]
    static void OwnedImagesAndAdmission(T6HudRig rig)
    {
        using var client = new T6PredictionClient(new T6StaticPmoveWorld(new Ferrite.Managed.CollisionQueryGeometry([], [])),
            () => throw new InvalidOperationException("follow admission must not enter Pmove"));
        ServerSnapshot Packet(int time, float x, uint flags = 2)
        {
            var ps = new byte[GL.playerState_s.Size];
            void I(int at, int value) => BinaryPrimitives.WriteInt32LittleEndian(ps.AsSpan(at), value);
            I(GL.playerState_s.commandTime, time);
            I(GL.playerState_s.otherFlags, (int)flags);
            I(GL.playerState_s.origin, BitConverter.SingleToInt32Bits(x));
            I(GL.playerState_s.vehicleState + GL.PlayerVehicleState.entity, 1023);
            I(GL.playerState_s.moverEntityNum, 1023);
            I(GL.playerState_s.delta_angles + 8, BitConverter.SingleToInt32Bits(42));
            I(GL.playerState_s.viewangles + 8, BitConverter.SingleToInt32Bits(24));
            I(GL.playerState_s.linkAngles, BitConverter.SingleToInt32Bits(13));
            I(GL.playerState_s.vehicleState + GL.PlayerVehicleState.origin, BitConverter.SingleToInt32Bits(17));
            ps[^1] = 0x79;
            return new() { ServerTime = time, PlayerState = ps, MatchState = new byte[GL.MatchState.Size], ClientStates = [] };
        }
        client.Update(1025);
        var first = Packet(1000, 10);
        client.OnSnapshot(first);
        Array.Clear(first.PlayerState);
        var second = Packet(1050, 30);
        client.OnSnapshot(second);
        Array.Clear(second.PlayerState);
        rig.Check(client.Predicted!.Origin.X == 20, "prediction owns both snapshots after transport buffers mutate");
        rig.Check(ReferenceEquals(client.Pm.Ps, client.Predicted), "follow publication replaces stale Pmove scratch PS for all consumers");
        client.AddCommand(new T6UserCmd { ServerTime = 1060 });
        client.AddCommand(new T6UserCmd { ServerTime = 1070 });
        rig.Check(client.CommandNumber == 2 && client.PendingCommands == 0 && client.Predicted.Origin.X == 20,
            "follow keeps monotonic commands without immediate Pmove or replay");
        byte[] captured = client.CapturePredictedImage()!;
        rig.Check(captured[^1] == 0x79 && BitConverter.ToSingle(captured, GL.playerState_s.origin) == 20,
            "full PS projection preserves unmapped byte while publishing interpolated origin");
        rig.Check(BitConverter.ToSingle(captured, GL.playerState_s.delta_angles + 8) == 42 &&
            BitConverter.ToSingle(captured, GL.playerState_s.viewangles + 8) == 24 &&
            BitConverter.ToSingle(captured, GL.playerState_s.linkAngles) == 13 &&
            BitConverter.ToSingle(captured, GL.playerState_s.vehicleState + GL.PlayerVehicleState.origin) == 17,
            "movement bridge retains newly modeled roll, link, and vehicle fields through owned image projection");
        Array.Clear(captured);
        rig.Check(client.CapturePredictedImage()![^1] == 0x79, "consumer image mutations do not modify owned state");
        // Returning live with fully acknowledged commands needs no collision query.
        client.OnSnapshot(Packet(1100, 50, 0));
        rig.Check(client.PredictsCommands && client.CommandNumber == 2 && client.PendingCommands == 0 && client.Predicted!.Origin.X == 50,
            "live transition preserves numbering and adopts current authoritative PS");
        rig.Check(ReferenceEquals(client.Pm.Ps, client.Predicted), "zero-pending live snapshot publishes current PS to the view consumer");
        client.DemoType = 1;
        client.Update(1075);
        rig.Check(!client.PredictsCommands && client.Predicted!.Origin.X == 40, "demo admission follows native interpolation independent of deltaTime");
        rig.Check(ReferenceEquals(client.Pm.Ps, client.Predicted), "frame interpolation refreshes Pmove consumer identity");

        bool synchronous = false;
        using var driver = new T6CgViewDriver(_ => { }, d => d.GSynchronousClients = synchronous);
        driver.Cg.StepViewChange = 3;
        driver.Cg.StepViewStart = 777;
        driver.PredictionFrame(client.Pm, client.ClientTime, client.PredictsCommands, client.ServerState!.PmType);
        rig.Check(driver.Cg.Time == 1075 && driver.Cg.Predicted.CommandTime == 1100 && driver.Cg.Predicted.Origin.X == 40,
            "view consumes owned interpolated PS while cg time remains current client time rather than PS command time");
        rig.Check(driver.Cg.StepViewChange == 3 && driver.Cg.StepViewStart == 777,
            "follow skips ordinary prediction step tail without clearing retained step history");
        synchronous = true;
        client.Update(1080);
        driver.PredictionFrame(client.Pm, client.ClientTime, false, client.ServerState.PmType);
        rig.Check(driver.Cg.Time == 1080 && driver.Cg.Predicted.Origin.X == 42,
            "synchronous view computes current owned PS without returning before camera calculation");
        var camera = default(Ferrite.Managed.MinimalViewInfo);
        driver.CalcCamera(new Ferrite.Managed.CameraFrame(.5, .05, 1), ref camera);
        rig.Check(driver.Cg.Time == 1080 && driver.Cg.Predicted.Origin.X == 42 && float.IsFinite(camera.Location.X),
            "render cadence camera blend does not reinterpolate PS or replace its transport-domain clock");
        var hudCg = new T6.Content.LuiCod.LuiCodCgame();
        rig.Check(CgameSnapshotFeed.PublishPredicted(client, hudCg) && hudCg.time == 1080 &&
            hudCg.predictedPlayerState.origin[0] == 42 && hudCg.predictedViewAngles[2] == 24 &&
            hudCg.predictedPlayerState.image![^1] == 0x79,
            "live HUD publication consumes complete current prediction, actual roll and unmodeled bytes at client time");
        hudCg.predictedPlayerState.image![^1] = 0;
        rig.Check(client.CapturePredictedImage()![^1] == 0x79,
            "HUD publication owns a detached image and cannot mutate prediction snapshot storage");
    }

    [HudSuite("prediction-interpolation")]
    static void AuthenticatedViewTimeDomain(T6HudRig rig)
    {
        // Native 007d5f17 subtracts delta before BG damageTime's zero sentinel.
        var cg = new T6CgView
        {
            Time = 1550, Frametime = 50, DamageTime = 1500, VDmgPitch = 4, VDmgRoll = 8,
            LandTime = 1300, StepViewStart = 1400, Predicted = new T6PlayerState { DeltaTime = 1500 },
        };
        T6View.OffsetFirstPersonView(cg, 0, new T6ViewDvars());
        rig.Check(cg.RefdefViewAngles == Vector3.Zero,
            "actual viewState damageTime subtraction preserves BG zero sentinel after replay shift");
        rig.Check(cg.Time == 1550 && cg.Frametime == 50 && cg.DamageTime == 1500 && cg.LandTime == 1300 && cg.StepViewStart == 1400,
            "view helper historical inputs do not mutate transport, damage, landing, frame or step clocks");
    }

    [HudSuite("prediction-interpolation")]
    static void MoverExtrapolationAndViewErrorDecay(T6HudRig rig)
    {
        var mover = new T6ServerGame.MoverInfo();
        mover.Init([100f, 0f, 10f], [0f, 355f, 0f], 1000);
        mover.AddRecord([120f, 10f, 10f], [0f, 5f, 0f], 1050);

        Span<float> o = stackalloc float[3], a = stackalloc float[3];
        mover.GetPositionWithExtrapolation(1025, o, a);
        rig.Check(MathF.Abs(o[0] - 110f) < 1e-4f && MathF.Abs(o[1] - 5f) < 1e-4f,
            "extrapolation delegates to exact GetPosition for times <= newest snapshot");

        mover.GetPositionWithExtrapolation(1075, o, a);
        rig.Check(MathF.Abs(o[0] - 130f) < 1e-4f && MathF.Abs(o[1] - 15f) < 1e-4f && MathF.Abs(a[1] - 10f) < 1e-4f,
            "extrapolation linearly predicts mover origin and shortest-arc yaw ahead of newest snapshot");

        mover.GetPositionWithExtrapolation(2000, o, a, maxExtrapolateMs: 150);
        rig.Check(MathF.Abs(o[0] - 180f) < 1e-4f && MathF.Abs(o[1] - 40f) < 1e-4f,
            "extrapolation clamps forward projection at maxExtrapolateMs");

        using var driver = new T6CgViewDriver(_ => { });
        driver.ApplyPredictionError(new Vector3(10f, -4f, 0f), 1000, isTeleport: false);
        rig.Check(driver.Cg.PredictedError == new Vector3(10f, -4f, 0f) && driver.Cg.PredictedErrorTime == 1000,
            "ApplyPredictionError records small prediction jump for 100 ms cg_errordecay");

        driver.ApplyPredictionError(new Vector3(2f, 0f, 0f), 1050, isTeleport: false);
        rig.Check(MathF.Abs(driver.Cg.PredictedError.X - 7f) < 1e-3f && MathF.Abs(driver.Cg.PredictedError.Y - (-2f)) < 1e-3f &&
            driver.Cg.PredictedErrorTime == 1050,
            "ApplyPredictionError decays prior error over elapsed time before adding new error");

        // Steady-state 20 Hz bus step (d = 15 u every 50 ms): 100 ms decay produces a continuous constant-velocity ramp.
        driver.MarkTeleported();
        for (int i = 0; i < 20; ++i)
            driver.ApplyPredictionError(new Vector3(-15f, 0f, 0f), 2000 + i * 50, isTeleport: false);
        rig.Check(MathF.Abs(driver.Cg.PredictedError.X - (-30f)) < 1e-2f,
            "20 Hz constant-velocity mover steps converge PredictedError to -2*d for C0/C1 smooth camera motion");

        driver.ApplyPredictionError(new Vector3(300f, 0f, 0f), 3060, isTeleport: false);
        rig.Check(driver.Cg.PredictedError == Vector3.Zero && driver.Cg.PredictedErrorTime == 0,
            "ApplyPredictionError clears error on > 256 unit teleport jump");
    }

    sealed class FakeEntityLadderTracer(int entityId) : IT6ClientEntityTracer
    {
        public int Calls;
        public void TraceCapsuleEntities(Vector3 start, Vector3 mins, Vector3 maxs, Vector3 end, int passEntityNum,
            uint contentMask, ref T6Trace trace)
        {
            ++Calls;
            if (end.X > start.X && trace.Fraction > 0.25f)
                trace = new(0.25f, new Vector3(-1f, 0f, 0f), T6Ladder.SurfLadder, T6TraceHitType.Entity, entityId,
                    false, false, false, 1u);
        }
    }

    [HudSuite("prediction-interpolation")]
    static void ClientEntityLadderPrediction(T6HudRig rig)
    {
        using var client = new T6PredictionClient(new T6StaticPmoveWorld(new Ferrite.Managed.CollisionQueryGeometry([], [])), () => []);
        var tracer = new FakeEntityLadderTracer(entityId: 77);
        client.EntityTracer = tracer;
        var pm = new T6Pmove
        {
            Ps = new T6PlayerState { Origin = Vector3.Zero, ViewHeightCurrent = 60f, ViewHeightTarget = 60, GroundEntityNum = 0x3fe },
            Cmd = new T6UserCmd { ServerTime = 1000, Forwardmove = 127 },
            Mins = new(-15f, -15f, 0f),
            Maxs = new(15f, 15f, 70f),
            Tracemask = T6PmoveDriver.PlayerClipMask,
            Dvars = new T6MovementDvars(),
        };
        var pml = new T6Pml { Walking = 1, Forward = Vector3.UnitX };
        T6Ladder.CheckLadderMove(pm, pml, client.Host);
        rig.Check(tracer.Calls >= 2 && (pm.Ps.PmFlags & T6PmFlags.Ladder) != 0 && pm.Ps.MoverEntityNum == 77,
            "client prediction HandlerTrace visits EntityTracer so entity ladders attach and bind MoverEntityNum");
    }
}
