using System.IO.Compression;
using System.Numerics;
using System.Text.Json;
using T6.Game;

/// <summary>
/// The first-person view port against the retail client: the vectors in ViewOracle/Data/view.json.gz were computed
/// by the isolated t6mp.exe routines in unicorn (ViewOracle/view_oracle.py). Every float is compared bit for bit;
/// the x87 results the retail routines return in ST0 are compared as doubles.
/// </summary>
static class ViewTests
{
    static float F(JsonElement e) => BitConverter.UInt32BitsToSingle(e.GetUInt32());
    static double D(JsonElement e) => BitConverter.UInt64BitsToDouble(e.GetUInt64());
    static Vector3 V(JsonElement e) => new(F(e[0]), F(e[1]), F(e[2]));
    static uint B(float f) => BitConverter.SingleToUInt32Bits(f);

    static int checks, failures;
    static readonly Dictionary<string, int> failuresBySuite = new();

    static void Expect(string suite, bool ok, Func<string> message)
    {
        ++checks;
        if (ok)
            return;
        ++failures;
        failuresBySuite[suite] = failuresBySuite.GetValueOrDefault(suite) + 1;
        if (failuresBySuite[suite] <= 5)
            Console.WriteLine($"  view {suite}: {message()}");
    }

    static void ExpectBits(string suite, Vector3 actual, JsonElement expected, Func<string> context) =>
        Expect(suite, B(actual.X) == expected[0].GetUInt32() && B(actual.Y) == expected[1].GetUInt32() &&
            B(actual.Z) == expected[2].GetUInt32(), () => $"{context()}: port {actual}, retail {V(expected)}");

    static T6ViewDvars Dvars(JsonElement e)
    {
        Vector2 P(string name) => new(F(e.GetProperty(name)[0]), F(e.GetProperty(name)[1]));
        return new T6ViewDvars
        {
            BgViewBobAmplitudeSwimming = P("swimming"), BgViewBobAmplitudeDtp = P("dtp"),
            BgViewBobAmplitudeProne = P("prone"), BgViewBobAmplitudeDucked = P("ducked"),
            BgViewBobAmplitudeDuckedAds = P("duckedAds"), BgViewBobAmplitudeSprinting = P("sprinting"),
            BgViewBobAmplitudeStanding = P("standing"), BgViewBobAmplitudeStandingAds = P("standingAds"),
            BgBobMax = F(e.GetProperty("bobMax")),
        };
    }

    public static void Run(string dataPath)
    {
        using var file = File.OpenRead(dataPath);
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        using var doc = JsonDocument.Parse(gzip);
        JsonElement root = doc.RootElement;

        foreach (JsonElement v in root.GetProperty("bobcycle").EnumerateArray())
        {
            var ps = new T6PlayerState { BobCycle = v.GetProperty("bob").GetInt32() };
            double port = T6View.BgGetBobCycle(ps);
            Expect("BG_GetBobCycle", port == D(v.GetProperty("st0")), () => $"bob {ps.BobCycle}: {port} vs {D(v.GetProperty("st0"))}");
        }
        foreach (JsonElement v in root.GetProperty("speed").EnumerateArray())
        {
            var ps = new T6PlayerState { PmFlags = v.GetProperty("flags").GetUInt32(), Velocity = V(v.GetProperty("v")),
                JumpTime = v.GetProperty("jump").GetInt32() };
            double port = T6View.BgGetSpeed(ps, v.GetProperty("time").GetInt32());
            Expect("BG_GetSpeed", port == D(v.GetProperty("st0")), () => $"{ps.Velocity}: {port} vs {D(v.GetProperty("st0"))}");
        }
        foreach (string suite in new[] { "vbob", "hbob" })
            foreach (JsonElement v in root.GetProperty(suite).EnumerateArray())
            {
                T6ViewDvars d = Dvars(v.GetProperty("dvars"));
                var ps = new T6PlayerState
                {
                    PmFlags = v.GetProperty("flags").GetUInt32(), Waterlevel = v.GetProperty("wl").GetInt32(),
                    ViewHeightTarget = v.GetProperty("vht").GetInt32(), FWeaponPosFrac = F(v.GetProperty("frac")),
                };
                float cycle = F(v.GetProperty("cycle")), speed = F(v.GetProperty("speed"));
                double port = suite == "vbob"
                    ? T6View.VerticalBobFactor(ps, cycle, speed, d)
                    : T6View.HorizontalBobFactor(ps, cycle, speed, d);
                double retail = D(v.GetProperty("st0"));
                Expect(suite, port == retail, () => $"flags {ps.PmFlags:x} wl {ps.Waterlevel} vht {ps.ViewHeightTarget} " +
                    $"cycle {cycle} speed {speed}: {port:R} vs {retail:R}");
            }
        foreach (JsonElement v in root.GetProperty("adsbob").EnumerateArray())
        {
            var ps = new T6PlayerState
            {
                PmFlags = v.GetProperty("flags").GetUInt32(), Waterlevel = v.GetProperty("wl").GetInt32(),
                ViewHeightTarget = v.GetProperty("vht").GetInt32(), FWeaponPosFrac = F(v.GetProperty("frac")),
                EFlags = v.GetProperty("eflags").GetUInt32(), BobCycle = v.GetProperty("bob").GetInt32(),
            };
            Vector3 angles = V(v.GetProperty("angles"));
            T6View.CalculateAdsViewBob(ps, F(v.GetProperty("speed")), F(v.GetProperty("mult")),
                Dvars(v.GetProperty("dvars")), ref angles);
            ExpectBits("BG_CalculateViewMovement_AdsBob", angles, v.GetProperty("out"),
                () => $"bob {ps.BobCycle} flags {ps.PmFlags:x} eflags {ps.EFlags:x} wl {ps.Waterlevel} " +
                    $"vht {ps.ViewHeightTarget} frac {ps.FWeaponPosFrac} mult {F(v.GetProperty("mult"))}");
        }
        foreach (string suite in new[] { "scopedIdle", "scopedBob" })
        foreach (JsonElement v in root.GetProperty(suite).EnumerateArray())
        {
            var ps = new T6PlayerState
            {
                PmFlags = v.GetProperty("flags").GetUInt32(), Waterlevel = v.GetProperty("wl").GetInt32(),
                ViewHeightTarget = v.GetProperty("vht").GetInt32(), FWeaponPosFrac = F(v.GetProperty("frac")),
                EFlags = v.GetProperty("eflags").GetUInt32(), BobCycle = v.GetProperty("bob").GetInt32(),
                WeaponIdleTime = v.GetProperty("phase").GetInt32(), HoldBreathScale = F(v.GetProperty("breath")),
                QuickScopeScale = F(v.GetProperty("quick")),
            };
            JsonElement dv = v.GetProperty("dvars");
            Vector2 Pair(string name) => new(F(dv.GetProperty(name)[0]), F(dv.GetProperty(name)[1]));
            var d = new T6ViewDvars
            {
                BgAqs = v.GetProperty("aqs").GetBoolean(), BgAqsStyle = v.GetProperty("style").GetInt32(),
                BgWeaponBobLag = F(dv.GetProperty("Lag")), BgWeaponBobMax = F(dv.GetProperty("Max")),
                BgWeaponBobAmplitudeBaseLaser = F(dv.GetProperty("AmplitudeBaseLaser")),
                BgWeaponBobAmplitudeRoll = F(dv.GetProperty("AmplitudeRoll")),
                BgWeaponBobAmplitudeRollLaser = F(dv.GetProperty("AmplitudeRollLaser")),
                BgWeaponBobAmplitudeSwimming = Pair("Swimming"), BgWeaponBobAmplitudeDtp = Pair("Dtp"),
                BgWeaponBobAmplitudeProne = Pair("Prone"), BgWeaponBobAmplitudeDucked = Pair("Ducked"),
                BgWeaponBobAmplitudeStanding = Pair("Standing"), BgWeaponBobAmplitudeSprinting = Pair("Sprinting"),
            };
            var weapon = T6ViewWeaponDef.DefaultWeaponMp with
            {
                OverlayReticle = v.GetProperty("overlay").GetInt32(), AdsBobFactor = F(v.GetProperty("adsBob")),
                AimDownSight = v.GetProperty("aimDownSight").GetBoolean(),
                IdleCrouchFactor = F(v.GetProperty("crouch")), IdleProneFactor = F(v.GetProperty("prone")),
                HipIdleAmount = F(v.GetProperty("hip")), AdsIdleAmount = F(v.GetProperty("ads")),
                AntiQuickScopeSwayFactor = F(v.GetProperty("aqsSway")),
                SprintBob = new(F(v.GetProperty("sprint")[0]), F(v.GetProperty("sprint")[1])),
                DtpBob = new(F(v.GetProperty("dtp")[0]), F(v.GetProperty("dtp")[1])),
            };
            Vector3 angles = V(v.GetProperty("angles"));
            if (suite == "scopedIdle")
            {
                var cg = new T6CgView { FLastIdleFactor = F(v.GetProperty("last")), Frametime = v.GetProperty("frame").GetInt32() };
                T6View.CalculateScopedIdleAngles(cg, ps, weapon, d, ref angles);
            }
            else T6View.CalculateScopedBobAngles(ps, F(v.GetProperty("speed")), weapon, weapon, d, ref angles);
            ExpectBits(suite, angles, v.GetProperty("out"), () => $"bob {ps.BobCycle} flags {ps.PmFlags:x} " +
                $"wl {ps.Waterlevel} vht {ps.ViewHeightTarget} frac {ps.FWeaponPosFrac} phase {ps.WeaponIdleTime}");
        }
        foreach (JsonElement v in root.GetProperty("angvec").EnumerateArray())
        {
            T6View.AngleVectors(V(v.GetProperty("a")), out Vector3 f, out Vector3 r, out Vector3 u);
            ExpectBits("AngleVectors", f, v.GetProperty("f"), () => $"forward of {V(v.GetProperty("a"))}");
            ExpectBits("AngleVectors", r, v.GetProperty("r"), () => $"right of {V(v.GetProperty("a"))}");
            ExpectBits("AngleVectors", u, v.GetProperty("u"), () => $"up of {V(v.GetProperty("a"))}");
        }
        foreach (JsonElement v in root.GetProperty("lean").EnumerateArray())
        {
            Vector3 p = V(v.GetProperty("p"));
            T6View.AddLeanToPosition(ref p, F(v.GetProperty("yaw")), F(v.GetProperty("lean")), 16.0f, 20.0f);
            ExpectBits("AddLeanToPosition", p, v.GetProperty("out"), () => $"lean {F(v.GetProperty("lean"))}");
        }
        foreach (JsonElement v in root.GetProperty("smoothz").EnumerateArray())
        {
            var d = new T6ViewDvars { CgViewZSmoothingTime = F(v.GetProperty("smooth")) };
            var cg = new T6CgView
            {
                StepViewChange = F(v.GetProperty("change")), StepViewStart = v.GetProperty("start").GetInt32(),
                Time = v.GetProperty("time").GetInt32(), Vieworg = new(0, 0, F(v.GetProperty("z"))),
            };
            T6View.SmoothCameraZ(cg, d);
            Expect("CG_SmoothCameraZ", B(cg.Vieworg.Z) == v.GetProperty("out").GetUInt32(),
                () => $"change {cg.StepViewChange} t {cg.Time - cg.StepViewStart}: {cg.Vieworg.Z} vs {F(v.GetProperty("out"))}");
        }
        foreach (JsonElement v in root.GetProperty("offset").EnumerateArray())
        {
            T6ViewDvars d = Dvars(v.GetProperty("dvars"));
            var ps = new T6PlayerState
            {
                PmFlags = v.GetProperty("flags").GetUInt32(), Waterlevel = v.GetProperty("wl").GetInt32(),
                ViewHeightTarget = v.GetProperty("vht").GetInt32(), EFlags = v.GetProperty("eflags").GetUInt32(),
                VehicleStateEntity = v.GetProperty("vehicle").GetInt32(), Origin = V(v.GetProperty("origin")),
                ViewHeightCurrent = F(v.GetProperty("vhc")), Leanf = F(v.GetProperty("leanf")),
            };
            var cg = new T6CgView
            {
                Predicted = ps, Time = v.GetProperty("time").GetInt32(), DamageTime = v.GetProperty("damage").GetInt32(),
                VDmgPitch = F(v.GetProperty("vdmg")[0]), VDmgRoll = F(v.GetProperty("vdmg")[1]),
                FBobCycle = F(v.GetProperty("fbob")), Xyspeed = F(v.GetProperty("xy")),
                RefdefViewAngles = V(v.GetProperty("ang")), Vieworg = V(v.GetProperty("org")),
                LandTime = v.GetProperty("landtime").GetInt32(), LandChange = F(v.GetProperty("landchange")),
            };
            T6View.OffsetFirstPersonView(cg, v.GetProperty("nextpm").GetInt32(), d);
            string Ctx() => $"flags {ps.PmFlags:x} vht {ps.ViewHeightTarget} wl {ps.Waterlevel} dmg {cg.DamageTime} lean {ps.Leanf}";
            ExpectBits("CG_OffsetFirstPersonView vieworg", cg.Vieworg, v.GetProperty("out_org"), Ctx);
            ExpectBits("CG_OffsetFirstPersonView angles", cg.RefdefViewAngles, v.GetProperty("out_ang"), Ctx);
        }
        foreach (JsonElement v in root.GetProperty("fov").EnumerateArray())
        {
            var cg = new T6CgView
            {
                Time = v.GetProperty("time").GetInt32(), TweenStartTime = v.GetProperty("tweenStart").GetInt32(),
                TweenDuration = F(v.GetProperty("duration")), TweenStartFov = F(v.GetProperty("startFov")),
            };
            float fov = T6View.TweenFov(cg, F(v.GetProperty("fov")), F(v.GetProperty("aspect")), out float tanX, out float tanY);
            Expect("CG_CalcFov helper", B(fov) == v.GetProperty("out_fov").GetUInt32() &&
                B(tanX) == v.GetProperty("tanx").GetUInt32() && B(tanY) == v.GetProperty("tany").GetUInt32() &&
                B(cg.LastFov) == v.GetProperty("lastFov").GetUInt32() &&
                cg.TweenStartTime == v.GetProperty("tweenStartOut").GetInt32(),
                () => $"fov {F(v.GetProperty("fov"))} aspect {F(v.GetProperty("aspect"))}: port {fov}/{tanX:R}/{tanY:R} " +
                    $"retail {F(v.GetProperty("out_fov"))}/{F(v.GetProperty("tanx")):R}/{F(v.GetProperty("tany")):R}");
        }

        RunSemantics();
        foreach (var (suite, count) in failuresBySuite)
            Console.WriteLine($"  view {suite}: {count} mismatches");
        if (failures != 0)
            throw new Exception($"view: {failures} of {checks} retail checks differ");
        Console.WriteLine($"view: {checks} retail and semantic checks passed.");
    }

    // Routines without an isolated t6mp oracle (their retail bodies are inside larger functions): the recovered
    // equations, with values worked from the retail constants.
    static void RunSemantics()
    {
        // Landing events (t6mp 0x004ef5a9..0x004ef6e3).
        var cg = new T6CgView { Time = 5000 };
        T6View.EntityEventLanding(cg, 0x89 + 3, 17);
        Expect("EV_LANDING", cg.LandChange == -17f && cg.LandTime == 5000, () => $"{cg.LandChange}@{cg.LandTime}");
        cg = new T6CgView { Time = 6000 };
        T6View.EntityEventLanding(cg, 0xa9, 50);   // 128 + 172 * 0.5 = 214 -> ((214-12)/26+1)*4 = 35.08 -> 24
        Expect("EV_LANDING_PAIN", cg.LandChange == -24f && cg.LandTime == 6000, () => $"{cg.LandChange}@{cg.LandTime}");
        cg = new T6CgView { Time = 6000, LandTime = 1, LandChange = -3 };
        T6View.EntityEventLanding(cg, 0x81, 5);    // a footstep: no dip
        Expect("footstep event", cg.LandChange == -3f && cg.LandTime == 1, () => $"{cg.LandChange}@{cg.LandTime}");

        // CG_CheckPlayerstateEvents: each new predictable event once, including across the byte wrap.
        var ps = new T6PlayerState();
        var ops = new T6TransPlayerState();
        ops.Extract(ps);
        T6PmoveEvents.AddPredictableEvent(ps, 0x89, 9);
        cg = new T6CgView { Time = 100 };
        T6View.CheckPlayerstateEvents(cg, ps, ops);
        Expect("playerstate events", cg.LandChange == -9f && cg.LandTime == 100, () => $"{cg.LandChange}");
        ops.Extract(ps);
        cg.Time = 200;
        T6View.CheckPlayerstateEvents(cg, ps, ops);
        Expect("playerstate events once", cg.LandTime == 100, () => $"{cg.LandTime}");
        ps.PredictableEventSequence = 0xff;
        ops.Extract(ps);
        T6PmoveEvents.AddPredictableEvent(ps, 0x8a, 4);   // sequence wraps to 0
        cg.Time = 300;
        T6View.CheckPlayerstateEvents(cg, ps, ops);
        Expect("playerstate events wrap", cg.LandChange == -4f && cg.LandTime == 300, () => $"{cg.LandChange}@{cg.LandTime}");

        // The step smoothing tail (server 0x004709e3..0x00470b60): a 9-unit step starts a 9 smoothing, a second one
        // 50 ms later adds the remaining half (0.1 s window) and clamps at cg_viewZSmoothingMax 16.
        var d = new T6ViewDvars();
        cg = new T6CgView { Time = 1000, StepViewStart = 0 };
        T6View.PredictStepSmoothing(cg, 9.0f, 1000, 0, d);
        Expect("step smoothing start", cg.StepViewChange == 9.0f && cg.StepViewStart == 1000, () => $"{cg.StepViewChange}");
        cg.Time = 1050;
        T6View.PredictStepSmoothing(cg, 9.0f, 1050, 0, d);
        Expect("step smoothing clamp", cg.StepViewChange == 13.5f && cg.StepViewStart == 1050, () => $"{cg.StepViewChange}");
        cg.Time = 1060;
        T6View.PredictStepSmoothing(cg, 9.0f, 1060, 0, d);
        Expect("step smoothing max", cg.StepViewChange == 16.0f, () => $"{cg.StepViewChange}");
        cg.Time = 1200;
        T6View.PredictStepSmoothing(cg, 0.0f, 1060, 0, d);
        Expect("step smoothing expiry", cg.StepViewChange == 0.0f, () => $"{cg.StepViewChange}");
        cg = new T6CgView { Time = 1000 };
        T6View.PredictStepSmoothing(cg, 0.5f, 1000, 0, d);
        Expect("step smoothing min", cg.StepViewChange == 0.0f && cg.StepViewStart == 0, () => $"{cg.StepViewChange}");

        // CG_InterpolatePlayerState(lcn, 1): origin / bob wrap / view height only while it lerps; angles are next's.
        var prev = new T6PlayerState { CommandTime = 100, Origin = new(0, 0, 0), BobCycle = 250, ViewHeightCurrent = 60,
            ViewanglesYaw = 10 };
        var next = new T6PlayerState { CommandTime = 116, Origin = new(16, 0, 8), BobCycle = 4, ViewHeightCurrent = 50,
            ViewHeightLerpTime = 90, ViewanglesYaw = 20 };
        cg = new T6CgView { FrameInterpolation = T6View.FrameInterpolation(108, 100, 116) };
        T6View.InterpolatePlayerState(cg, prev, next);
        Expect("interpolate", cg.FrameInterpolation == 0.5f && cg.Predicted.Origin == new Vector3(8, 0, 4) &&
            cg.Predicted.BobCycle == 255 && cg.Predicted.ViewHeightCurrent == 55 && cg.Predicted.ViewanglesYaw == 20,
            () => $"{cg.Predicted.Origin} bob {cg.Predicted.BobCycle} vh {cg.Predicted.ViewHeightCurrent}");
        next.ViewHeightLerpTime = 0;
        T6View.InterpolatePlayerState(cg, prev, next);
        Expect("interpolate settled view height", cg.Predicted.ViewHeightCurrent == 50, () => $"{cg.Predicted.ViewHeightCurrent}");

        // CG_GetViewFov / CG_CalcFov at cg_fov 65 on 16:9: tanHalfFovY = 0.75 * tan(32.5 degrees).
        cg = new T6CgView { Time = 1000 };
        T6View.CalcFov(cg, new T6PlayerState(), d, 16.0f / 9.0f);
        Expect("CG_CalcFov", cg.FovX == 65.0f && cg.TanHalfFovY == MathF.Tan(65.0f * 0.0174532924f * 0.5f) * 0.75f &&
            cg.LastAltScopeFracUpdateTime == 1000, () => $"{cg.FovX} {cg.TanHalfFovY}");
        d.CgFovScale = 1.2f;
        T6View.CalcFov(cg, new T6PlayerState(), d, 16.0f / 9.0f);
        Expect("cg_fovScale", cg.FovX == (float)(1.2f * (double)65.0f), () => $"{cg.FovX}");
        bool trapped = false;
        try { T6View.CalcFov(cg, new T6PlayerState { WeaponData = 5 }, d, 1.0f); }
        catch (NotSupportedException) { trapped = true; }
        Expect("weapon fov trap", trapped, () => "weapon 5 did not trap");

        // PM_Footsteps' bob (server 0x0084d140): 190 u/s standing for 16 ms advances bobCycle by
        // (int)(16 * 190/190 * 0.335) = 5; sprinting (bobMove 285/285 * 0.5, fSprintCycleScale 1) by 8.
        var pm = new T6Pmove();
        pm.Ps.Velocity = new(190, 0, 0);
        pm.Ps.GroundEntityNum = 0x3fe;
        pm.Ps.ViewHeightTarget = 60;
        pm.Cmd.Forwardmove = 127;
        var pml = new T6Pml { Msec = 16 };
        var env = new NullEnvironment();
        T6Footsteps.Footsteps(pm, pml, env, new T6FootstepDvars());
        Expect("PM_Footsteps walk", pm.Ps.BobCycle == 5 && pm.Xyspeed == 190f, () => $"bob {pm.Ps.BobCycle} xy {pm.Xyspeed}");
        pm.Ps.BobCycle = 0;
        pm.Ps.Velocity = new(285, 0, 0);
        pm.Ps.PmFlags |= T6PmFlags.Sprint;
        T6Footsteps.Footsteps(pm, pml, env, new T6FootstepDvars());
        Expect("PM_Footsteps sprint", pm.Ps.BobCycle == 8, () => $"bob {pm.Ps.BobCycle}");
        pm.Ps.PmFlags = 0;
        pm.Ps.Velocity = new(0.5f, 0, 0);
        pm.Cmd.Forwardmove = 0;
        T6Footsteps.Footsteps(pm, pml, env, new T6FootstepDvars());
        Expect("PM_Footsteps_NotMoving", pm.Ps.BobCycle == 0, () => $"bob {pm.Ps.BobCycle}");
        // A footstep event when the bob crosses a 64 boundary on the ground.
        pm.Ps.BobCycle = 60;
        pm.Ps.Velocity = new(190, 0, 0);
        pm.Cmd.Forwardmove = 127;
        int sequence = pm.Ps.PredictableEventSequence;
        T6Footsteps.Footsteps(pm, pml, env, new T6FootstepDvars());
        Expect("PM_FootstepEvent", pm.Ps.BobCycle == 65 && pm.Ps.PredictableEventSequence == sequence + 1 &&
            pm.Ps.PredictableEvents[sequence & 3] == 0x81, () => $"bob {pm.Ps.BobCycle} seq {pm.Ps.PredictableEventSequence}");
    }

    sealed class NullEnvironment : IT6MoveEnvironment
    {
        public T6MovementDvars Dvars { get; } = new();
        public bool ZombieSessionMode => false;
        public T6Trace Trace(T6Pmove pm, Vector3 start, Vector3 mins, Vector3 maxs, Vector3 end, int passEntityNum, uint contentMask) => T6Trace.Clear;
        public T6Trace TracePointWorld(Vector3 start, Vector3 end, uint contentMask) => T6Trace.Clear;
        public T6Trace TracePointToEntity(Vector3 start, Vector3 end, int entityNum) => T6Trace.Clear;
        public T6Trace HandlerTrace(Vector3 start, Vector3 mins, Vector3 maxs, Vector3 end, int passEntityNum, uint contentMask) => T6Trace.Clear;
        public void StepSlideMove(T6Pmove pm, T6Pml pml, int gravity) { }
        public bool JumpCheck(T6Pmove pm, T6Pml pml) => false;
        public void AirMove(T6Pmove pm, T6Pml pml) { }
        public bool ViewmodelWeaponHasPerk(T6PlayerState ps, int perk) => false;
        public bool WeaponMountable(T6PlayerState ps) => false;
        public int AmmoInClip(T6PlayerState ps) => 0;
        public bool GetWaterForce(Vector3 point, out Vector3 direction, out float force) { direction = default; force = 0; return false; }
        public float MeleeChargeFriction(T6Pmove pm, T6Pml pml) => 0;
        public float DtpReduceFriction(T6Pmove pm, T6PlayerState ps) => 0;
        public bool HatchCheck(T6Pmove pm, T6Pml pml) => false;
        public IT6MantleAnims? MantleAnims => null;
    }
}
