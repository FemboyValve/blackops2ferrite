using System.IO.Compression;
using System.Numerics;
using System.Text.Json;
using T6.Game;

/// <summary>
/// Lane H against the retail dedicated server: the vectors in LaneHOracle/Data/laneh.json.gz were computed by the
/// isolated CoDMPServer_s_PC.exe routines in unicorn (LaneHOracle/h_oracle.py). Every float is compared bit for bit; the
/// x87 results the retail routines return in ST0 are compared as doubles.
/// </summary>
static class LaneHOracleTests
{
    static float F(JsonElement e) => BitConverter.UInt32BitsToSingle(e.GetUInt32());
    static double D(JsonElement e) => BitConverter.UInt64BitsToDouble(e.GetUInt64());
    static Vector3 V(JsonElement e) => new(F(e[0]), F(e[1]), F(e[2]));
    static uint B(float f) => BitConverter.SingleToUInt32Bits(f);

    static int checks, failures, totalFailures;
    static readonly Dictionary<string, int> failuresBySuite = new();

    static void Expect(string suite, bool ok, Func<string> message)
    {
        ++checks;
        if (ok)
            return;
        ++failures;
        failuresBySuite[suite] = failuresBySuite.GetValueOrDefault(suite) + 1;
        if (failuresBySuite[suite] <= 6)
            Console.WriteLine($"  laneH {suite}: {message()}");
    }

    /// <summary>A world with no geometry for composites that read none.</summary>
    sealed class OracleWorld : IT6PmoveWorld
    {
        public Vector3 MeleeTarget;
        public bool MeleeTargetAvailable;
        public Vector3 MeleeTargetVelocity;
        public bool GetEntityVelocity(int localClientNum, int entityNum, out Vector3 velocity)
        { velocity = MeleeTargetVelocity; return true; }
        public bool GetEntityOriginAngles(int localClientNum, int entityNum, out Vector3 origin, out Vector3 angles)
        { origin = MeleeTarget; angles = default; return MeleeTargetAvailable; }
        public T6Trace HandlerTrace(Vector3 start, Vector3 mins, Vector3 maxs, Vector3 end, int passEntityNum, uint contentMask) => throw new InvalidOperationException();
        public T6Trace TracePointWorld(Vector3 start, Vector3 end, uint contentMask) => throw new InvalidOperationException();
        public T6Trace TracePointToEntity(Vector3 start, Vector3 end, int entityNum) => throw new InvalidOperationException();
        public bool IsEntWalkable(T6Pmove pm, int entityNum) => throw new InvalidOperationException();
        public bool GetWaterForce(Vector3 point, out Vector3 direction, out float force) => throw new InvalidOperationException();
        public IT6MantleAnims? MantleAnims => null;
        public T6MoveWeaponDef WeaponDef(uint weaponData) => throw new InvalidOperationException();
        public T6MoveWeaponAttachment WeaponAttachment(uint weaponData, uint index) => throw new InvalidOperationException();
        public T6MoveWeaponAttachment DefaultWeaponAttachment() => throw new InvalidOperationException();
        public int AmmoInClip(T6PlayerState ps, uint weaponData) => throw new InvalidOperationException();
    }

    /// <summary>The weapon definitions of the calcbob rows: the carried weapon is index 0 (defaultweapon_mp's cycle scales).</summary>
    sealed class WeaponZeroDefs : IT6MoveWeaponDefs
    {
        public T6MoveWeaponDef WeaponDef(uint weaponData) => (weaponData & 0xff) == 0 ? T6MoveWeaponDef.DefaultWeaponMp : throw new InvalidOperationException();
        public T6MoveWeaponAttachment WeaponAttachment(uint weaponData, uint index) => throw new InvalidOperationException();
        public T6MoveWeaponAttachment DefaultWeaponAttachment() => throw new InvalidOperationException();
    }

    static bool Same(float actual, JsonElement expectedBits) => B(actual) == expectedBits.GetUInt32();

    /// <summary>Replays both oracles: the dedicated-server vectors against the Server forms, the t6mp vectors against the
    /// Client forms (the default image).</summary>
    public static void Run(string serverData, string clientData)
    {
        T6ArithmeticImage saved = T6Arithmetic.Image;
        try
        {
            T6Arithmetic.Image = T6ArithmeticImage.Server;
            Replay(serverData, "server");
            T6Arithmetic.Image = T6ArithmeticImage.Client;
            Replay(clientData, "client");
        }
        finally
        {
            T6Arithmetic.Image = saved;
        }
        if (totalFailures != 0)
            throw new Exception($"lane H oracle: {totalFailures} vectors differ from the retail images");
    }

    static void Replay(string dataPath, string image)
    {
        checks = failures = 0;
        failuresBySuite.Clear();
        using var file = File.OpenRead(dataPath);
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        using var doc = JsonDocument.Parse(gzip);
        JsonElement root = doc.RootElement;

        if (root.TryGetProperty("meleeLifecycle", out JsonElement chargeRows))
            foreach (JsonElement row in chargeRows.EnumerateArray())
            {
                var world = new OracleWorld { MeleeTarget = V(row.GetProperty("target")), MeleeTargetAvailable = true,
                    MeleeTargetVelocity = V(row.GetProperty("targetVelocity")) };
                var host = new T6PmoveHost(world, new T6MovementDvars { PlayerMeleeCalcSpeedFromTarget = row.GetProperty("catchup").GetBoolean() });
                var weaponDvars = new T6WeaponDvars();
                var ps = new T6PlayerState { PmFlags = row.GetProperty("flags").GetUInt32(), PmType = row.GetProperty("pmtype").GetInt32(),
                    EFlags = row.GetProperty("eflags").GetUInt32(), GroundEntityNum = row.GetProperty("ground").GetInt32(),
                    Speed = row.GetProperty("speed").GetInt32(), MeleeChargeTime = row.GetProperty("time").GetInt32(),
                    MeleeChargeEnt = row.GetProperty("ent").GetInt32(), MeleeChargeDist = row.GetProperty("dist").GetInt32(),
                    Velocity = V(row.GetProperty("velocity")) };
                ps.Weaponstate = row.GetProperty("state").GetInt32(); ps.WeaponDelay = row.GetProperty("delay").GetInt32();
                var pm = new T6Pmove { Ps = ps, Dvars = host.Dvars };
                T6PmoveShared.MeleeChargeUpdate(pm, new T6Pml { Msec = row.GetProperty("msec").GetInt32(), Frametime = .016f }, world, weaponDvars);
                uint[] actual = [ps.PmFlags, (uint)ps.MeleeChargeEnt, (uint)ps.MeleeChargeDist, (uint)ps.MeleeChargeTime,
                    B(ps.Velocity.X), B(ps.Velocity.Y), B(ps.Velocity.Z)];
                uint[] expected = row.GetProperty("result").EnumerateArray().Select(x => x.GetUInt32()).ToArray();
                Expect("MeleeChargeLifecycle", actual.SequenceEqual(expected), () => $"port {string.Join(',',actual)}, retail {string.Join(',',expected)}");
            }

        if (root.TryGetProperty("meleeFriction", out JsonElement meleeRows))
            foreach (JsonElement row in meleeRows.EnumerateArray())
            {
                var world = new OracleWorld { MeleeTarget = V(row.GetProperty("target")), MeleeTargetAvailable = row.GetProperty("pose").GetBoolean() };
                var pm = new T6Pmove { Ps = new T6PlayerState {
                    Origin = V(row.GetProperty("origin")), Velocity = V(row.GetProperty("velocity")),
                    Weaponstate = row.GetProperty("state").GetInt32(), WeaponDelay = row.GetProperty("delay").GetInt32(),
                    WeaponDelayLeft = row.GetProperty("left").GetInt32(), MeleeChargeTime = row.GetProperty("time").GetInt32(),
                    MeleeChargeEnt = row.GetProperty("ent").GetInt32() },
                    Dvars = new T6MovementDvars { PlayerMeleeCalcSpeedFromTarget = row.GetProperty("enabled").GetBoolean(),
                        PlayerMeleeChargeFriction = F(row.GetProperty("friction")) } };
                float actual = T6PmoveShared.MeleeChargeFriction(pm, new T6Pml { Frametime = F(row.GetProperty("frame")) }, world);
                Expect("MeleeChargeFriction", Same(actual, row.GetProperty("result")), () => $"port {actual}, retail {F(row.GetProperty("result"))}");
            }

        foreach (JsonElement v in root.GetProperty("norm360").EnumerateArray())
        {
            float port = T6Angles.Normalize360(F(v[0]));
            Expect("AngleNormalize360", Same(port, v[1]), () => $"{F(v[0])}: port {port}, retail {F(v[1])}");
        }

        foreach (JsonElement v in root.GetProperty("angsub").EnumerateArray())
        {
            double port = T6Angles.AngleSubtract(F(v[0]), F(v[1]));
            Expect("AngleSubtract", BitConverter.DoubleToInt64Bits(port) == BitConverter.DoubleToInt64Bits(D(v[2])),
                () => $"{F(v[0])} - {F(v[1])}: port {port:R}, retail {D(v[2]):R}");
        }

        foreach (JsonElement v in root.GetProperty("vecpitch").EnumerateArray())
        {
            float port = T6Angles.VecToPitch(V(v[0]));
            Expect("vectopitch", Same(port, v[1]), () => $"{V(v[0])}: port {port}, retail {F(v[1])}");
        }

        foreach (JsonElement v in root.GetProperty("vecangles").EnumerateArray())
        {
            Vector3 port = T6Angles.VecToAngles(V(v[0]));
            Expect("vectoangles", B(port.X) == v[1][0].GetUInt32() && B(port.Y) == v[1][1].GetUInt32() &&
                B(port.Z) == v[1][2].GetUInt32(), () => $"{V(v[0])}: port {port}, retail {V(v[1])}");
        }

        foreach (JsonElement v in root.GetProperty("vecyaw").EnumerateArray())
        {
            float port = T6PmoveMath.VecToYaw(F(v[0][0]), F(v[0][1]));
            Expect("vectoyaw", Same(port, v[1]), () => $"({F(v[0][0])},{F(v[0][1])}): port {port}, retail {F(v[1])}");
        }

        foreach (JsonElement v in root.GetProperty("pyaw").EnumerateArray())
        {
            float port = T6Angles.PitchForYawOnNormal(F(v[0]), V(v[1]));
            Expect("PitchForYawOnNormal", Same(port, v[2]), () => $"yaw {F(v[0])} normal {V(v[1])}: port {port}, retail {F(v[2])}");
        }

        foreach (JsonElement v in root.GetProperty("lean").EnumerateArray())
        {
            Vector3 position = V(v[0]);
            T6Angles.AddLeanToPosition(ref position, F(v[1]), F(v[2]));
            Expect("AddLeanToPosition", B(position.X) == v[3][0].GetUInt32() && B(position.Y) == v[3][1].GetUInt32() &&
                B(position.Z) == v[3][2].GetUInt32(), () => $"pos {V(v[0])} yaw {F(v[1])} lean {F(v[2])}: port {position}, retail {V(v[3])}");
        }

        foreach (JsonElement v in root.GetProperty("calcpitch").EnumerateArray())
        {
            var ps = new T6PlayerState { ViewanglesYaw = F(v[0]) };
            var pml = new T6Pml { GroundPlane = v[1].GetInt32() };
            pml.GroundTrace.Normal = V(v[2]);
            double port = T6Footsteps.CalcPlayerPitch(ps, pml);
            Expect("PM_CalcPlayerPitch", BitConverter.DoubleToInt64Bits(port) == BitConverter.DoubleToInt64Bits(D(v[3])),
                () => $"yaw {F(v[0])} walking {v[1]} normal {V(v[2])}: port {port:R}, retail {D(v[3]):R}");
        }

        foreach (JsonElement v in root.GetProperty("clamp").EnumerateArray())
        {
            var dvars = new T6MovementDvars { PlayerViewPitchUp = F(v[0]), PlayerViewPitchDown = F(v[1]) };
            var cmd = new T6UserCmd { AnglesPitch = v[2][0].GetInt32(), AnglesYaw = v[2][1].GetInt32() };
            var ps = new T6PlayerState { DeltaAnglesPitch = F(v[3][0]), DeltaAnglesYaw = F(v[3][1]) };
            T6ViewAngles.Clamp(ps, cmd, dvars);
            Expect("PM_UpdateViewAngles_Clamp", Same(ps.DeltaAnglesPitch, v[4][0]) && Same(ps.DeltaAnglesYaw, v[4][1]) &&
                Same(ps.ViewanglesPitch, v[5][0]) && Same(ps.ViewanglesYaw, v[5][1]),
                () => $"up {dvars.PlayerViewPitchUp} down {dvars.PlayerViewPitchDown} cmd ({cmd.AnglesPitch},{cmd.AnglesYaw}) delta ({F(v[3][0])},{F(v[3][1])}): " +
                      $"port delta ({ps.DeltaAnglesPitch},{ps.DeltaAnglesYaw}) view ({ps.ViewanglesPitch},{ps.ViewanglesYaw}), " +
                      $"retail delta ({F(v[4][0])},{F(v[4][1])}) view ({F(v[5][0])},{F(v[5][1])})");
        }

        foreach (JsonElement v in root.GetProperty("range").EnumerateArray())
        {
            var ps = new T6PlayerState
            {
                ViewAngleClampBase = new(F(v[0][0]), F(v[0][1])), ViewAngleClampRange = new(F(v[1][0]), F(v[1][1])),
                ViewanglesPitch = F(v[2][0]), ViewanglesYaw = F(v[2][1]),
                DeltaAnglesPitch = F(v[3][0]), DeltaAnglesYaw = F(v[3][1])
            };
            T6ViewAngles.RangeLimited(ps);
            Expect("PM_UpdateViewAngles_RangeLimited", Same(ps.DeltaAnglesPitch, v[4][0]) && Same(ps.DeltaAnglesYaw, v[4][1]) &&
                Same(ps.ViewanglesPitch, v[5][0]) && Same(ps.ViewanglesYaw, v[5][1]),
                () => $"base ({F(v[0][0])},{F(v[0][1])}) range ({F(v[1][0])},{F(v[1][1])}) view ({F(v[2][0])},{F(v[2][1])}): " +
                      $"port delta ({ps.DeltaAnglesPitch},{ps.DeltaAnglesYaw}) view ({ps.ViewanglesPitch},{ps.ViewanglesYaw}), " +
                      $"retail delta ({F(v[4][0])},{F(v[4][1])}) view ({F(v[5][0])},{F(v[5][1])})");
        }

        foreach (JsonElement v in root.GetProperty("pitchclamp").EnumerateArray())
        {
            var ps = new T6PlayerState { ProneTorsoPitch = F(v[0]), ViewanglesPitch = F(v[1]), DeltaAnglesPitch = F(v[2]) };
            T6ViewAngles.PronePitchClamp(ps);
            Expect("PM_UpdateViewAngles_PronePitchClamp", Same(ps.DeltaAnglesPitch, v[3]) && Same(ps.ViewanglesPitch, v[4]),
                () => $"torso {F(v[0])} view {F(v[1])} delta {F(v[2])}: port ({ps.DeltaAnglesPitch},{ps.ViewanglesPitch}), retail ({F(v[3])},{F(v[4])})");
        }

        foreach (JsonElement v in root.GetProperty("yawclamp").EnumerateArray())
        {
            var dvars = new T6MovementDvars { BgProneYawcap = F(v[0]) };
            var ps = new T6PlayerState { ProneDirection = F(v[4]), ViewanglesYaw = F(v[5]), DeltaAnglesYaw = F(v[6]) };
            T6ViewAngles.ProneYawClamp(ps, F(v[1]), false, F(v[2]), F(v[3]), dvars);
            Expect("PM_UpdateViewAngles_ProneYawClamp", Same(ps.DeltaAnglesYaw, v[7]) && Same(ps.ViewanglesYaw, v[8]),
                () => $"cap {F(v[0])} delta {F(v[1])} direction {F(v[4])} view {F(v[5])} dyaw {F(v[6])}: " +
                      $"port ({ps.DeltaAnglesYaw},{ps.ViewanglesYaw}), retail ({F(v[7])},{F(v[8])})");
        }

        foreach (JsonElement v in root.GetProperty("ladderclamp").EnumerateArray())
        {
            var dvars = new T6MovementDvars { BgLadderYawcap = F(v[0]) };
            var ps = new T6PlayerState { VLadderVec = new(F(v[1][0]), F(v[1][1]), 0f), ViewanglesYaw = F(v[2]), DeltaAnglesYaw = F(v[3]) };
            T6Ladder.UpdateViewAnglesLadderClamp(ps, dvars);
            Expect("PM_UpdateViewAngles_LadderClamp", Same(ps.DeltaAnglesYaw, v[4]) && Same(ps.ViewanglesYaw, v[5]),
                () => $"cap {F(v[0])} vec ({F(v[1][0])},{F(v[1][1])}) view {F(v[2])} delta {F(v[3])}: port ({ps.DeltaAnglesYaw},{ps.ViewanglesYaw}), retail ({F(v[4])},{F(v[5])})");
        }

        foreach (JsonElement v in root.GetProperty("friction").EnumerateArray())
        {
            var ps = new T6PlayerState { Velocity = new(F(v[0]), F(v[1]), F(v[2])), PmFlags = v[3].GetUInt32(), Waterlevel = v[4].GetInt32(),
                PmType = v[5].GetInt32() };
            var pml = new T6Pml { Walking = v[6].GetInt32(), Frametime = F(v[8]) };
            pml.GroundTrace.Sflags = v[7].GetInt32() != 0 ? 2u : 0u;
            var host = new T6PmoveHost(new OracleWorld(), new T6MovementDvars { StopSpeed = F(v[9]), PlayerSlidingFriction = F(v[10]) });
            var pm = new T6Pmove { Ps = ps };
            T6PmoveShared.Friction(ps, pml, pm, host);
            Expect("PM_Friction", Same(ps.Velocity.X, v[11][0]) && Same(ps.Velocity.Y, v[11][1]) && Same(ps.Velocity.Z, v[11][2]),
                () => $"vel ({F(v[0])},{F(v[1])},{F(v[2])}) flags {v[3]} water {v[4]} type {v[5]} walking {v[6]} slick {v[7]} ft {F(v[8])} stop {F(v[9])} slide {F(v[10])}: " +
                      $"port {ps.Velocity}, retail ({F(v[11][0])},{F(v[11][1])},{F(v[11][2])})");
        }

        foreach (JsonElement v in root.GetProperty("setdir").EnumerateArray())
        {
            var ps = new T6PlayerState { Origin = new(F(v[0]), F(v[1]), F(v[2])), PmFlags = v[6].GetUInt32(), ViewanglesYaw = F(v[7]),
                ProneDirection = F(v[8]), VLadderVec = new(F(v[9]), F(v[10]), 0f), GroundEntityNum = v[11].GetInt32(), MovementDir = unchecked((int)0xdeadbeef) };
            var pml = new T6Pml { PreviousOrigin = new(F(v[3]), F(v[4]), F(v[5])), Frametime = F(v[14]) };
            var pm = new T6Pmove { Ps = ps };
            pm.Cmd.Forwardmove = (sbyte)v[12].GetInt32();
            pm.Cmd.Rightmove = (sbyte)v[13].GetInt32();
            T6PmoveShared.SetMovementDir(pm, pml);
            // The retail stores the clamped direction as a dword (movsx ecx, cl); a skipped store keeps the sentinel.
            Expect("PM_SetMovementDir", ps.MovementDir == unchecked((int)v[15].GetUInt32()),
                () => $"origin ({F(v[0])},{F(v[1])},{F(v[2])}) prev ({F(v[3])},{F(v[4])},{F(v[5])}) flags {v[6]} yaw {F(v[7])} ground {v[11]} fwd {v[12]} right {v[13]}: port {ps.MovementDir}, retail {unchecked((int)v[15].GetUInt32())}");
        }

        foreach (JsonElement v in root.GetProperty("doslide").EnumerateArray())
        {
            var ps = new T6PlayerState { Velocity = new(F(v[3]), F(v[4]), F(v[5])), PmFlags = v[6].GetUInt32() };
            var pml = new T6Pml { Frametime = F(v[9]) };
            pml.GroundTrace.Normal = new(F(v[0]), F(v[1]), F(v[2]));
            pml.GroundTrace.Sflags = v[7].GetInt32() != 0 ? 2u : 0u;
            pml.GroundTrace.HitType = v[8].GetInt32();
            var dvars = new T6MovementDvars { PlayerSlidingWishspeed = F(v[10]), PlayerSlidingVelocityCap = F(v[11]), PlayerSlickInvspeed = F(v[12]),
                PlayerSlickAccel = F(v[13]), PlayerSlickWishspeed = F(v[14]), StopSpeed = F(v[15]) };
            T6PmoveAir.DoSlideAdjustments(ps, pml, dvars);
            Expect("PM_DoSlideAdjustments", Same(ps.Velocity.X, v[16][0]) && Same(ps.Velocity.Y, v[16][1]) && Same(ps.Velocity.Z, v[16][2]),
                () => $"normal ({F(v[0])},{F(v[1])},{F(v[2])}) vel ({F(v[3])},{F(v[4])},{F(v[5])}) flags {v[6]} slide {v[7]} hit {v[8]}: port {ps.Velocity}, retail ({F(v[16][0])},{F(v[16][1])},{F(v[16][2])})");
        }

        foreach (JsonElement v in root.GetProperty("capview").EnumerateArray())
        {
            var ps = new T6PlayerState { ViewanglesYaw = F(v[0]), MantleYaw = F(v[1]), DeltaAnglesYaw = F(v[2]) };
            var dvars = new T6MovementDvars { MantleViewYawcap = F(v[3]), MantleEnable = v[4].GetInt32() != 0 };
            T6Mantle.CapView(ps, dvars);
            Expect("Mantle_CapView", Same(ps.DeltaAnglesYaw, v[5][0]) && Same(ps.ViewanglesYaw, v[5][1]),
                () => $"view {F(v[0])} mantle {F(v[1])} delta {F(v[2])} cap {F(v[3])} enable {v[4]}: port ({ps.DeltaAnglesYaw},{ps.ViewanglesYaw}), retail ({F(v[5][0])},{F(v[5][1])})");
        }

        foreach (JsonElement v in root.GetProperty("flymove").EnumerateArray())
        {
            var ps = new T6PlayerState { Speed = v[3].GetInt32(), Leanf = F(v[4]), PmFlags = v[5].GetUInt32(), PmType = v[6].GetInt32(),
                Velocity = new(F(v[7]), F(v[8]), F(v[9])), Waterlevel = v[15].GetInt32() };
            var pml = new T6Pml { Right = new(F(v[0]), F(v[1]), F(v[2])), Frametime = F(v[14]), Walking = v[16].GetInt32() };
            pml.GroundTrace.Sflags = v[17].GetInt32() != 0 ? 2u : 0u;
            var pm = new T6Pmove { Ps = ps };
            pm.Cmd.Forwardmove = (sbyte)v[10].GetInt32();
            pm.Cmd.Rightmove = (sbyte)v[11].GetInt32();
            pm.Cmd.ButtonBits0 = v[12].GetUInt32();
            pm.Cmd.LastInput = v[13].GetInt32();
            var host = new T6PmoveHost(new OracleWorld(), new T6MovementDvars { StopSpeed = F(v[18]), PlayerSlidingFriction = F(v[19]), PlayerSpectateSpeedScale = F(v[20]) });
            T6PmoveShared.FlyMoveAccelerate(pm, pml, host);
            Expect("PM_FlyMove", Same(ps.Velocity.X, v[21][0]) && Same(ps.Velocity.Y, v[21][1]) && Same(ps.Velocity.Z, v[21][2]),
                () => $"speed {v[3]} lean {F(v[4])} flags {v[5]} type {v[6]} vel ({F(v[7])},{F(v[8])},{F(v[9])}) cmd ({v[10]},{v[11]}) buttons {v[12]} last {v[13]}: port {ps.Velocity}, retail ({F(v[21][0])},{F(v[21][1])},{F(v[21][2])})");
        }

        foreach (JsonElement v in root.GetProperty("dmgscale").EnumerateArray())
        {
            var dvars = new T6MovementDvars { PlayerDmgtimerMaxTime = F(v[1]), PlayerDmgtimerMinScale = F(v[2]) };
            double port = T6PmoveWalk.DamageScaleWalkExact(v[0].GetInt32(), dvars);
            Expect("PM_DamageScale_Walk", BitConverter.DoubleToInt64Bits(port) == BitConverter.DoubleToInt64Bits(D(v[3])),
                () => $"timer {v[0]} max {F(v[1])} min {F(v[2])}: port {port:R}, retail {D(v[3]):R}");
        }

        foreach (JsonElement v in root.GetProperty("pronepitch").EnumerateArray())
        {
            // The +0x4d8 / +0x4dc pair is FTorsoPitch / FWaistPitch; the forced-crouch test reads both with the same bound.
            var ps = new T6PlayerState { GroundEntityNum = v[0].GetInt32(), ViewHeightTarget = v[1].GetInt32(), PmFlags = v[2].GetUInt32(),
                PmType = v[3].GetInt32(), ProneDirection = F(v[10]), ProneDirectionPitch = F(v[11]), ProneTorsoPitch = F(v[12]),
                ViewanglesYaw = F(v[13]), FTorsoPitch = F(v[14]), FWaistPitch = F(v[15]), Waterlevel = v[16].GetInt32() };
            var pml = new T6Pml { GroundPlane = v[4].GetInt32(), Frametime = F(v[9]) };
            pml.GroundTrace.Walkable = v[5].GetInt32() != 0;
            pml.GroundTrace.Normal = new(F(v[6]), F(v[7]), F(v[8]));
            var pm = new T6Pmove { Ps = ps };
            var host = new T6PmoveHost(new OracleWorld(), new T6MovementDvars());
            T6ViewAngles.UpdatePronePitch(pm, pml, host);
            JsonElement r = v[17];
            Expect("PM_UpdatePronePitch", Same(ps.ProneDirectionPitch, r[0]) && Same(ps.ProneTorsoPitch, r[1]) && ps.PmFlags == r[2].GetUInt32() &&
                (ps.PredictableEventSequence & 0xffff) == r[3].GetInt32(),
                () => $"ground {v[0]} vh {v[1]} flags {v[2]} plane {v[4]} walk {v[5]} n ({F(v[6])},{F(v[7])},{F(v[8])}) ft {F(v[9])} dir {F(v[10])} pitch {F(v[11])} torso {F(v[12])}: port ({ps.ProneDirectionPitch},{ps.ProneTorsoPitch},{ps.PmFlags},{ps.PredictableEventSequence}), retail ({F(r[0])},{F(r[1])},{r[2]},{r[3]})");
        }

        foreach (JsonElement v in root.GetProperty("calcbob").EnumerateArray())
        {
            var ps = new T6PlayerState { PmFlags = v[3].GetUInt32(), Waterlevel = v[4].GetInt32() };
            var pm = new T6Pmove { Ps = ps };
            var pml = new T6Pml { Msec = v[0].GetInt32() };
            int port = T6Footsteps.CalcBob(pm, pml, v[1].GetInt32(), F(v[2]), new WeaponZeroDefs());
            Expect("BG_CalcBob", port == (int)v[5].GetUInt32(), () => $"msec {v[0]} old {v[1]} bob {F(v[2])}: port {port}, retail {v[5]}");
        }

        foreach (JsonElement v in root.GetProperty("smooth").EnumerateArray())
        {
            // The row stores the start origin z and the rise; the end origin z is their float sum, as the harness wrote it.
            float startZ = F(v[0]);
            var ps = new T6PlayerState { Origin = new(0, 0, startZ + F(v[1])), Velocity = new(F(v[3]), F(v[4]), F(v[5])) };
            var pm = new T6Pmove { Ps = ps };
            T6PmoveGround.SmoothLandingVelocity(pm, new(0, 0, startZ), F(v[2]));
            JsonElement r = v[6];
            Expect("PM_StepSlideMove smooth", Same(ps.Velocity.X, r[0]) && Same(ps.Velocity.Y, r[1]) && Same(ps.Velocity.Z, r[2]) && Same(pm.Xyspeed, r[3]),
                () => $"z {startZ} rise {F(v[1])} step {F(v[2])} vel ({F(v[3])},{F(v[4])},{F(v[5])}): port ({ps.Velocity.X},{ps.Velocity.Y},{ps.Velocity.Z}) xy {pm.Xyspeed}, retail ({F(r[0])},{F(r[1])},{F(r[2])}) xy {F(r[3])}");
        }

        foreach (JsonElement v in root.GetProperty("airclip").EnumerateArray())
        {
            var ps = new T6PlayerState { Velocity = new(F(v[3]), F(v[4]), F(v[5])) };
            T6PmoveAir.ClipAirVelocity(ps, new(F(v[0]), F(v[1]), F(v[2])));
            JsonElement r = v[6];
            Expect("PM_AirMove ground clip", Same(ps.Velocity.X, r[0]) && Same(ps.Velocity.Y, r[1]) && Same(ps.Velocity.Z, r[2]),
                () => $"n ({F(v[0])},{F(v[1])},{F(v[2])}) vel ({F(v[3])},{F(v[4])},{F(v[5])}): port {ps.Velocity}, retail ({F(r[0])},{F(r[1])},{F(r[2])})");
        }

        foreach (JsonElement v in root.GetProperty("crashdmg").EnumerateArray())
        {
            int port = T6PmoveGround.FallDamage(F(v[0]));
            Expect("PM_CrashLand damage", port == v[1].GetInt32(), () => $"delta {F(v[0])}: port {port}, retail {v[1]}");
        }

        foreach (JsonElement v in root.GetProperty("dtpair").EnumerateArray())
        {
            // The row's second float is the origin z, the last one the vertical velocity.
            var ps = new T6PlayerState { JumpOriginZ = F(v[0]), Origin = new(0, 0, F(v[1])), JumpTime = v[2].GetInt32(), Velocity = new(0, 0, F(v[6])) };
            var pm = new T6Pmove { Ps = ps, Dvars = new T6MovementDvars { DtpNewTrajectory = v[5].GetInt32() != 0, DtpMaxApexDuration = v[4].GetInt32() } };
            pm.Cmd.ServerTime = v[3].GetInt32();
            T6Dtp.AirMove(ps, pm);
            Expect("Dtp_AirMove", Same(ps.Velocity.Z, v[7][0]),
                () => $"jumpZ {F(v[0])} z {F(v[1])} jt {v[2]} time {v[3]} apex {v[4]} on {v[5]} vz {F(v[6])}: port {ps.Velocity.Z}, retail {F(v[7][0])}");
        }

        foreach (JsonElement v in root.GetProperty("dtpfric").EnumerateArray())
        {
            // Row: jumpTime, serverTime, dtp_max_slide_duration, dtp_max_slide_addition, trace fraction, velocity (3), pm_flags.
            var ps = new T6PlayerState { JumpTime = v[0].GetInt32(), PmFlags = v[8].GetUInt32(), Velocity = new(F(v[5]), F(v[6]), F(v[7])), LastDtpEnd = 0x7777 };
            var pm = new T6Pmove { Ps = ps, Dvars = new T6MovementDvars { DtpMaxSlideDuration = F(v[2]), DtpMaxSlideAddition = F(v[3]) } };
            pm.Cmd.ServerTime = v[1].GetInt32();
            float fraction = F(v[4]);
            var env = new LaneHTests.HEnv { World = (_, _, _, _, _) => T6Trace.Clear with { Fraction = fraction } };
            double scale = T6Dtp.ReduceFriction(pm, ps, env);
            JsonElement r = v[9];
            Expect("Dtp_ReduceFriction", BitConverter.DoubleToInt64Bits(scale) == BitConverter.DoubleToInt64Bits(D(r[0])) &&
                ps.JumpTime == (int)r[1].GetUInt32() && ps.PmFlags == r[2].GetUInt32() && ps.LastDtpEnd == (int)r[3].GetUInt32() &&
                Same(ps.Velocity.X, r[4]) && Same(ps.Velocity.Y, r[5]) && Same(ps.Velocity.Z, r[6]),
                () => $"jt {v[0]} time {v[1]} dur {F(v[2])} add {F(v[3])} frac {fraction}: port {scale:R} jt {ps.JumpTime} flags {ps.PmFlags} end {ps.LastDtpEnd}, retail {D(r[0]):R} jt {(int)r[1].GetUInt32()} flags {r[2]} end {r[3]}");
        }

        foreach (JsonElement v in root.GetProperty("dtpstart").EnumerateArray())
        {
            var ps = new T6PlayerState { Gravity = v[0].GetInt32(), Origin = new(0, 0, F(v[1])), PmFlags = v[5].GetUInt32(), PmTime = 99 };
            var pm = new T6Pmove { Ps = ps, Dvars = new T6MovementDvars { DtpNewTrajectory = v[3].GetInt32() != 0, DtpNewTrajectoryMultiplier = F(v[4]) } };
            pm.Cmd.ServerTime = v[2].GetInt32();
            var pml = new T6Pml { Walking = 9, GroundPlane = 9, AlmostGroundPlane = 9 };
            T6Dtp.Start(pml, pm, new LaneHTests.HEnv());
            JsonElement r = v[6];
            Expect("Dtp_Start", Same(ps.Velocity.Z, r[0]) && ps.JumpTime == (int)r[1].GetUInt32() && ps.PmFlags == r[2].GetUInt32() && ps.PmTime == (int)r[3].GetUInt32() &&
                Same(ps.JumpOriginZ, r[4]) && ps.GroundEntityNum == (int)r[5].GetUInt32() && pml.Walking == (int)r[6].GetUInt32() &&
                pml.GroundPlane == (int)r[7].GetUInt32() && pml.AlmostGroundPlane == (int)r[8].GetUInt32(),
                () => $"grav {v[0]} z {F(v[1])} time {v[2]} on {v[3]} mult {F(v[4])} flags {v[5]}: port vz {ps.Velocity.Z} flags {ps.PmFlags}, retail vz {F(r[0])} flags {r[2]}");
        }

        foreach (JsonElement v in root.GetProperty("sprintscale").EnumerateArray())
        {
            sbyte port = T6PmoveWalk.SprintStrafe((sbyte)v[0].GetInt32());
            Expect("WalkMove sprint strafe", (byte)port == v[1].GetInt32(), () => $"rightmove {v[0]}: port {port}, retail {(sbyte)v[1].GetInt32()}");
        }

        foreach (JsonElement v in root.GetProperty("walk").EnumerateArray())
        {
            // Row: fwd, right, flags, speed, gravity, damageTimer, vht, water, leanf, msm, vel(3), pml.forward(3), pml.right(3), frametime, normal(3), sflags,
            // dvars (accel back cap dmax dmin inv slide stop strafe swish wish), out.
            var env = new LaneHTests.HEnv();
            T6MovementDvars dv = env.Dvars;
            dv.Dtp = false; dv.PlayerStandingViewHeight = 60;
            dv.PlayerSlickAccel = F(v[24]); dv.PlayerBackSpeedScale = F(v[25]); dv.PlayerSlidingVelocityCap = F(v[26]); dv.PlayerDmgtimerMaxTime = F(v[27]);
            dv.PlayerDmgtimerMinScale = F(v[28]); dv.PlayerSlickInvspeed = F(v[29]); dv.PlayerSlidingFriction = F(v[30]); dv.StopSpeed = F(v[31]);
            dv.PlayerStrafeSpeedScale = F(v[32]); dv.PlayerSlickWishspeed = F(v[33]); dv.PlayerSlidingWishspeed = F(v[34]);
            var ps = new T6PlayerState { PmFlags = v[2].GetUInt32(), Speed = v[3].GetInt32(), Gravity = v[4].GetInt32(), DamageTimer = v[5].GetInt32(),
                ViewHeightTarget = v[6].GetInt32(), Waterlevel = v[7].GetInt32(), Leanf = F(v[8]), MoveSpeedScaleMultiplier = F(v[9]),
                Velocity = new(F(v[10]), F(v[11]), F(v[12])) };
            var pm = new T6Pmove { Ps = ps, Dvars = dv };
            pm.Cmd.Forwardmove = (sbyte)v[0].GetInt32(); pm.Cmd.Rightmove = (sbyte)v[1].GetInt32();
            var pml = new T6Pml { Forward = new(F(v[13]), F(v[14]), F(v[15])), Right = new(F(v[16]), F(v[17]), F(v[18])), Frametime = F(v[19]), Walking = 1, GroundPlane = 1 };
            pml.GroundTrace.Normal = new(F(v[20]), F(v[21]), F(v[22]));
            pml.GroundTrace.Sflags = v[23].GetUInt32();
            T6PmoveWalk.WalkMove(pm, pml, new LaneHTests.SliceHooks(), env);
            JsonElement r = v[35];
            bool ok = Same(ps.Velocity.X, r[0]) && Same(ps.Velocity.Y, r[1]) && Same(ps.Velocity.Z, r[2]) && ps.DamageTimer == (int)r[3].GetUInt32() &&
                ps.PmFlags == r[4].GetUInt32() && (byte)pm.Cmd.Rightmove == r[5].GetInt32() && Same(pml.Forward.X, r[6]) && Same(pml.Forward.Y, r[7]) &&
                Same(pml.Forward.Z, r[8]) && Same(pml.Right.X, r[9]) && Same(pml.Right.Y, r[10]) && Same(pml.Right.Z, r[11]);
            Expect("PM_WalkMove", ok, () => $"cmd ({v[0]},{v[1]}) flags {v[2]} speed {v[3]} dmg {v[5]} vht {v[6]} water {v[7]} lean {F(v[8])}: port vel {ps.Velocity} dmg {ps.DamageTimer}, retail vel ({F(r[0])},{F(r[1])},{F(r[2])}) dmg {(int)r[3].GetUInt32()}");
        }

        foreach (JsonElement v in root.GetProperty("air").EnumerateArray())
        {
            // Row: the walk row up to the sprint flag (0..23), pmtype, ground plane, pml.up(3), dvars (accel back cap dmax dmin inv slide spect stop strafe swish water wish), out.
            var env = new LaneHTests.HEnv();
            T6MovementDvars dv = env.Dvars;
            dv.Dtp = false; dv.PlayerStandingViewHeight = 60;
            dv.PlayerSlickAccel = F(v[29]); dv.PlayerBackSpeedScale = F(v[30]); dv.PlayerSlidingVelocityCap = F(v[31]); dv.PlayerDmgtimerMaxTime = F(v[32]);
            dv.PlayerDmgtimerMinScale = F(v[33]); dv.PlayerSlickInvspeed = F(v[34]); dv.PlayerSlidingFriction = F(v[35]); dv.PlayerSpectateSpeedScale = F(v[36]);
            dv.StopSpeed = F(v[37]); dv.PlayerStrafeSpeedScale = F(v[38]); dv.PlayerSlickWishspeed = F(v[39]); dv.PlayerWaterSpeedScale = F(v[40]); dv.PlayerSlidingWishspeed = F(v[41]);
            var ps = new T6PlayerState { PmFlags = v[2].GetUInt32(), Speed = v[3].GetInt32(), Gravity = v[4].GetInt32(), DamageTimer = v[5].GetInt32(),
                ViewHeightTarget = v[6].GetInt32(), Waterlevel = v[7].GetInt32(), Leanf = F(v[8]), MoveSpeedScaleMultiplier = F(v[9]),
                Velocity = new(F(v[10]), F(v[11]), F(v[12])), PmType = v[24].GetInt32() };
            var pm = new T6Pmove { Ps = ps, Dvars = dv };
            pm.Cmd.Forwardmove = (sbyte)v[0].GetInt32(); pm.Cmd.Rightmove = (sbyte)v[1].GetInt32();
            var pml = new T6Pml { Forward = new(F(v[13]), F(v[14]), F(v[15])), Right = new(F(v[16]), F(v[17]), F(v[18])), Frametime = F(v[19]), Walking = 1, GroundPlane = v[25].GetInt32() };
            pml.GroundTrace.Normal = new(F(v[20]), F(v[21]), F(v[22]));
            pml.GroundTrace.Sflags = v[23].GetUInt32();
            T6PmoveAir.AirMove(pm, pml, new LaneHTests.SliceHooks(), env);
            JsonElement r = v[42];
            bool ok = Same(ps.Velocity.X, r[0]) && Same(ps.Velocity.Y, r[1]) && Same(ps.Velocity.Z, r[2]) && Same(pml.Forward.X, r[6]) && Same(pml.Forward.Y, r[7]) &&
                Same(pml.Forward.Z, r[8]) && Same(pml.Right.X, r[9]) && Same(pml.Right.Y, r[10]) && Same(pml.Right.Z, r[11]);
            Expect("PM_AirMove", ok, () => $"cmd ({v[0]},{v[1]}) flags {v[2]} speed {v[3]} water {v[7]} type {v[24]} plane {v[25]}: port vel {ps.Velocity}, retail vel ({F(r[0])},{F(r[1])},{F(r[2])})");
        }

        foreach (JsonElement v in root.GetProperty("swim").EnumerateArray())
        {
            // Row: the walk row up to the sprint flag (0..23), pmtype, ground plane, pml.up(3), dvars (accel back cap dmax dmin inv slide spect stop strafe swish water wish), out.
            var env = new LaneHTests.HEnv();
            T6MovementDvars dv = env.Dvars;
            dv.Dtp = false; dv.PlayerStandingViewHeight = 60;
            dv.PlayerSlickAccel = F(v[29]); dv.PlayerBackSpeedScale = F(v[30]); dv.PlayerSlidingVelocityCap = F(v[31]); dv.PlayerDmgtimerMaxTime = F(v[32]);
            dv.PlayerDmgtimerMinScale = F(v[33]); dv.PlayerSlickInvspeed = F(v[34]); dv.PlayerSlidingFriction = F(v[35]); dv.PlayerSpectateSpeedScale = F(v[36]);
            dv.StopSpeed = F(v[37]); dv.PlayerStrafeSpeedScale = F(v[38]); dv.PlayerSlickWishspeed = F(v[39]); dv.PlayerWaterSpeedScale = F(v[40]); dv.PlayerSlidingWishspeed = F(v[41]);
            var ps = new T6PlayerState { PmFlags = v[2].GetUInt32(), Speed = v[3].GetInt32(), Gravity = v[4].GetInt32(), DamageTimer = v[5].GetInt32(),
                ViewHeightTarget = v[6].GetInt32(), Waterlevel = v[7].GetInt32(), Leanf = F(v[8]), MoveSpeedScaleMultiplier = F(v[9]),
                Velocity = new(F(v[10]), F(v[11]), F(v[12])), PmType = v[24].GetInt32() };
            var pm = new T6Pmove { Ps = ps, Dvars = dv };
            pm.Cmd.Forwardmove = (sbyte)v[0].GetInt32(); pm.Cmd.Rightmove = (sbyte)v[1].GetInt32();
            var pml = new T6Pml { Forward = new(F(v[13]), F(v[14]), F(v[15])), Right = new(F(v[16]), F(v[17]), F(v[18])), Frametime = F(v[19]), Walking = 1, GroundPlane = v[25].GetInt32() };
            pml.GroundTrace.Normal = new(F(v[20]), F(v[21]), F(v[22]));
            pml.GroundTrace.Sflags = v[23].GetUInt32();
            T6Water.SwimMove(pm, pml, env);
            JsonElement r = v[42];
            bool ok = Same(ps.Velocity.X, r[0]) && Same(ps.Velocity.Y, r[1]) && Same(ps.Velocity.Z, r[2]) && Same(pml.Forward.X, r[6]) && Same(pml.Forward.Y, r[7]) &&
                Same(pml.Forward.Z, r[8]) && Same(pml.Right.X, r[9]) && Same(pml.Right.Y, r[10]) && Same(pml.Right.Z, r[11]);
            Expect("PM_SwimMove", ok, () => $"cmd ({v[0]},{v[1]}) flags {v[2]} speed {v[3]} water {v[7]} type {v[24]} plane {v[25]}: port vel {ps.Velocity}, retail vel ({F(r[0])},{F(r[1])},{F(r[2])})");
        }

        foreach (JsonElement v in root.GetProperty("dtpupdate").EnumerateArray())
        {
            // Row: flags, jumpTime, time, lastSprintEnd, lastSprintStart, lastDtpEnd, buttons1, vel(3), gravity, origin z, dtp, min speed, exhaustion, startup, multiplier,
            // new trajectory, waterlevel, sflags, out (ret, flags, vel z, vel x, vel y, jumpTime, lastDtpEnd, jumpOriginZ, pm_time, ground, event seq, 4 event types).
            var env = new LaneHTests.HEnv();
            T6MovementDvars dv = env.Dvars;
            dv.Dtp = v[12].GetInt32() != 0; dv.DtpMinSpeed = F(v[13]); dv.DtpExhaustionWindow = F(v[14]); dv.DtpStartupDelay = F(v[15]); dv.DtpNewTrajectoryMultiplier = F(v[16]);
            dv.DtpNewTrajectory = v[17].GetInt32() != 0;
            var ps = new T6PlayerState { PmFlags = v[0].GetUInt32(), JumpTime = v[1].GetInt32(), LastDtpEnd = v[5].GetInt32(), Velocity = new(F(v[7]), F(v[8]), F(v[9])),
                Gravity = v[10].GetInt32(), Origin = new(0, 0, F(v[11])), Waterlevel = v[18].GetInt32(), GroundEntityNum = 0, PmTime = 0 };
            ps.SprintState.LastSprintEnd = v[3].GetInt32(); ps.SprintState.LastSprintStart = v[4].GetInt32();
            var pm = new T6Pmove { Ps = ps, Dvars = dv };
            pm.Cmd.ServerTime = v[2].GetInt32(); pm.Cmd.ButtonBits1 = v[6].GetUInt32();
            var pml = new T6Pml();
            pml.GroundTrace.Sflags = v[19].GetUInt32();
            int ret = T6Dtp.Update(pm, pml, new LaneHTests.SliceHooks(), env);
            JsonElement r = v[20];
            bool ok = ret == (int)r[0].GetUInt32() && ps.PmFlags == r[1].GetUInt32() && Same(ps.Velocity.Z, r[2]) && Same(ps.Velocity.X, r[3]) && Same(ps.Velocity.Y, r[4]) &&
                ps.JumpTime == (int)r[5].GetUInt32() && ps.LastDtpEnd == (int)r[6].GetUInt32() && Same(ps.JumpOriginZ, r[7]) && ps.PmTime == (int)r[8].GetUInt32() &&
                ps.GroundEntityNum == (int)r[9].GetUInt32() && (ps.PredictableEventSequence & 0xffff) == (int)r[10].GetUInt32();
            Expect("Dtp_Update", ok, () => $"flags {v[0]} jt {v[1]} time {v[2]} lsend {v[3]} lsstart {v[4]} ldtp {v[5]} btn {v[6]}: port flags {ps.PmFlags} vz {ps.Velocity.Z} jt {ps.JumpTime}, retail flags {r[1]} vz {F(r[2])} jt {(int)r[5].GetUInt32()}");
        }

        foreach (JsonElement v in root.GetProperty("dtpend").EnumerateArray())
        {
            // Row: flags, jumpTime, time, lastSprintEnd, lastSprintStart, lastDtpEnd, buttons1, vel(3), gravity, origin z, dtp, min speed, exhaustion, startup, multiplier,
            // new trajectory, waterlevel, sflags, out (ret, flags, vel z, vel x, vel y, jumpTime, lastDtpEnd, jumpOriginZ, pm_time, ground, event seq, 4 event types).
            var env = new LaneHTests.HEnv();
            T6MovementDvars dv = env.Dvars;
            dv.Dtp = v[12].GetInt32() != 0; dv.DtpMinSpeed = F(v[13]); dv.DtpExhaustionWindow = F(v[14]); dv.DtpStartupDelay = F(v[15]); dv.DtpNewTrajectoryMultiplier = F(v[16]);
            dv.DtpNewTrajectory = v[17].GetInt32() != 0;
            var ps = new T6PlayerState { PmFlags = v[0].GetUInt32(), JumpTime = v[1].GetInt32(), LastDtpEnd = v[5].GetInt32(), Velocity = new(F(v[7]), F(v[8]), F(v[9])),
                Gravity = v[10].GetInt32(), Origin = new(0, 0, F(v[11])), Waterlevel = v[18].GetInt32(), GroundEntityNum = 0, PmTime = 0 };
            ps.SprintState.LastSprintEnd = v[3].GetInt32(); ps.SprintState.LastSprintStart = v[4].GetInt32();
            var pm = new T6Pmove { Ps = ps, Dvars = dv };
            pm.Cmd.ServerTime = v[2].GetInt32(); pm.Cmd.ButtonBits1 = v[6].GetUInt32();
            var pml = new T6Pml();
            pml.GroundTrace.Sflags = v[19].GetUInt32();
            T6Dtp.CheckForEnd(pm);
            JsonElement r = v[20];
            bool ok = true && ps.PmFlags == r[1].GetUInt32() && Same(ps.Velocity.Z, r[2]) && Same(ps.Velocity.X, r[3]) && Same(ps.Velocity.Y, r[4]) &&
                ps.JumpTime == (int)r[5].GetUInt32() && ps.LastDtpEnd == (int)r[6].GetUInt32() && Same(ps.JumpOriginZ, r[7]) && ps.PmTime == (int)r[8].GetUInt32() &&
                ps.GroundEntityNum == (int)r[9].GetUInt32() && (ps.PredictableEventSequence & 0xffff) == (int)r[10].GetUInt32();
            Expect("Dtp_CheckForEnd", ok, () => $"flags {v[0]} jt {v[1]} time {v[2]} lsend {v[3]} lsstart {v[4]} ldtp {v[5]} btn {v[6]}: port flags {ps.PmFlags} vz {ps.Velocity.Z} jt {ps.JumpTime}, retail flags {r[1]} vz {F(r[2])} jt {(int)r[5].GetUInt32()}");
        }

        foreach (var (suite, count) in failuresBySuite.OrderBy(k => k.Key))
            Console.WriteLine($"  laneH {suite}: {count} differ");
        Console.WriteLine($"lane H oracle ({image} image): {checks} retail differential checks, {failures} differ");
        totalFailures += failures;
    }
}
