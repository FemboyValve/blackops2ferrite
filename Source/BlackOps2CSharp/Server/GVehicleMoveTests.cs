using System.Buffers.Binary;
using System.Numerics;
using T6.Content.Gsc;
using VD = T6.Content.Loader.L.VehicleDef;
using VH = T6.Game.GL.vehicle_t;
using VP = T6.Game.GL.vehicle_physic_t;

namespace T6.Game;

// ============================================================================
// hud suites of the script-driven vehicle motion (GVehicleMove.cs, GVehicleSlideMove.cs, GVehicleHeightLock.cs):
//   vehicle-move-oracle   Tests/VehicleOracle/move_oracle.py's cases (isolated t6mp routines under unicorn) replayed
//                         bit for bit: every byte of vehicle_t, the results, the notifies, the random stream;
//   vehicle-move-flight   a script-flown helicopter reaches its goal, hovers, passes a fly-through goal, and collides;
//   vehicle-move-units    the slide move's plane clipping and the height lock against values derived from the bodies.
// ============================================================================

internal static class GVehicleMoveTests
{
    const int VehBytes = 0x780, Args = 40;
    const string HelicopterDef = "heli_ai_mp";

    static readonly int[] DefOffsets =
        [VD.maxSpeed, VD.maxSpeedVertical, VD.accel, VD.rotRate, VD.rotAccel, VD.maxBodyPitch, VD.maxBodyRoll, VD.tiltFromAcceleration, VD.tiltFromAcceleration + 4];

    static readonly string[] KindNames =
        ["VEH_GetNewSpeedAndAccel", "VEH_UpdateMove_CheckStop", "VEH_ClipVelocity", "VEH_UpdateTiltForAcceleration", "VEH_UpdateMoveToGoalAircraft",
         "VEH_UpdateHover", "VEH_Update", "VEH_HandleHeliLockHeight", "VEH_UpdateAvoidance"];

    static string OracleFile()
    {
        if (Environment.GetEnvironmentVariable("T6_VEHICLE_MOVE_ORACLE") is { Length: > 0 } path)
            return path;
        for (string? d = AppContext.BaseDirectory; d != null; d = Path.GetDirectoryName(d))
        {
            string candidate = Path.Combine(d, "Tests", "VehicleOracle", "Data", "move_cases.vmo");
            if (File.Exists(candidate))
                return candidate;
        }
        throw new FileNotFoundException("Run Tests/VehicleOracle/move_oracle.py (or set T6_VEHICLE_MOVE_ORACLE) for the t6mp cases.");
    }

    /// <summary>The scr_const member indices the motion code notifies (GscConsts.LoadOrder).</summary>
    static int NotifyMember(string name) => name switch
    {
        "goal" => 54,
        "goal_yaw" => 56,
        "near_goal" => 258,
        "veh_collision" => 259,
        "veh_predictedcollision" => 260,
        _ => -1,
    };

    [HudSuite("vehicle-move-oracle")]
    static void Oracle(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        byte[] data = File.ReadAllBytes(OracleFile());
        rig.Check(data.Length > 8 && data.AsSpan(0, 4).SequenceEqual("VMO1"u8), "a move_oracle.py cases file");
        int count = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4));
        uint ent = g.G_Spawn();
        uint veh = g.TestAllocVehicle(ent, HelicopterDef);
        short defIndex = g.mem.I16(veh + VH.defIndex);
        uint def = g.VehicleDefs.Def(defIndex);
        var z = g.Database.Memory;
        byte[] savedDef = z.Span(def, VD.Size).ToArray();
        var sent = new List<int>();
        g.VehicleNotifyHook = (_, name, parameters) => sent.Add(NotifyMember(name) << 8 | parameters);
        int[] cases = new int[KindNames.Length], failed = new int[KindNames.Length];
        string?[] first = new string?[KindNames.Length];
        Span<uint> args = stackalloc uint[Args];
        Span<uint> results = stackalloc uint[8];
        int at = 8;
        try
        {
            for (int n = 0; n < count; ++n)
            {
                int kind = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(at));
                uint seed = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at + 4));
                at += 8;
                ReadOnlySpan<byte> before = data.AsSpan(at, VehBytes);
                at += VehBytes;
                ReadOnlySpan<byte> defFields = data.AsSpan(at, 48);
                at += 48;
                ReadOnlySpan<byte> entFields = data.AsSpan(at, 16);
                at += 16;
                for (int i = 0; i < Args; ++i)
                    args[i] = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at + i * 4));
                at += Args * 4;
                ReadOnlySpan<byte> after = data.AsSpan(at, VehBytes);
                at += VehBytes;
                ReadOnlySpan<byte> expectedResults = data.AsSpan(at, 32);
                at += 32;
                int expectedReturn = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(at));
                uint holdrandAfter = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at + 4));
                int notifyCount = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(at + 8));
                ReadOnlySpan<byte> expectedNotifies = data.AsSpan(at + 12, 32);
                at += 44;

                // ---- stage: the vehicle_t, the def, the entity, the random stream ----
                g.mem.Clear(veh, VH.Size);
                before.CopyTo(g.mem.Bytes(veh, VehBytes));
                g.mem.I16(veh + VH.defIndex) = defIndex;
                g.mem.U32(veh + VH.heliHeightLockOffset) = args[Args - 1];
                savedDef.CopyTo(z.Span(def, VD.Size));
                BinaryPrimitives.WriteUInt16LittleEndian(z.Span(def + VD.type, 2), (ushort)BinaryPrimitives.ReadUInt32LittleEndian(defFields));
                for (int i = 0; i < DefOffsets.Length; ++i)
                    z.W32(def + (uint)DefOffsets[i], BinaryPrimitives.ReadUInt32LittleEndian(defFields[(4 + i * 4)..]));
                z.W32(def + VD.vehHelicopterQuadRotor, BinaryPrimitives.ReadUInt32LittleEndian(defFields[40..]));
                z.W32(def + VD.isNitrous, BinaryPrimitives.ReadUInt32LittleEndian(defFields[44..]));
                g.mem.U8(ent + GL.gentity_t.s + GL.entityState_s.un2) = (byte)BinaryPrimitives.ReadUInt32LittleEndian(entFields[4..]);
                g.mem.U8(ent + (uint)GL.gentity_t.avoidHandle) = (byte)BinaryPrimitives.ReadUInt32LittleEndian(entFields[8..]);
                g.mem.I32(ent + GE.clipmask) = BinaryPrimitives.ReadInt32LittleEndian(entFields[12..]);
                GscRandom.G_srand(seed);
                sent.Clear();
                results.Clear();

                string? error = null;
                int returned = 0;
                try
                {
                    returned = g.TestVehicleMove(kind, ent, args, results);
                }
                catch (T6GameTrap trap)
                {
                    error = $"trap {trap.Address:x8}: {trap.Message}";
                }

                // ---- compare ----
                if (error == null)
                {
                    Span<byte> actual = g.mem.Bytes(veh, VehBytes);
                    for (int i = 0; i < VehBytes && error == null; i += 4)
                    {
                        if (i == (VH.defIndex & ~3))
                            continue;
                        uint e = BinaryPrimitives.ReadUInt32LittleEndian(after[i..]), a = BinaryPrimitives.ReadUInt32LittleEndian(actual[i..]);
                        if (e != a)
                            error = $"vehicle_t+0x{i:x}: {a:x8} ({BitConverter.UInt32BitsToSingle(a):R}), t6mp {e:x8} ({BitConverter.UInt32BitsToSingle(e):R})";
                    }
                    for (int i = 0; i < 8 && error == null; ++i)
                    {
                        uint e = BinaryPrimitives.ReadUInt32LittleEndian(expectedResults[(i * 4)..]);
                        if (e != results[i])
                            error = $"result {i}: {results[i]:x8} ({BitConverter.UInt32BitsToSingle(results[i]):R}), t6mp {e:x8} ({BitConverter.UInt32BitsToSingle(e):R})";
                    }
                    if (error == null && returned != expectedReturn)
                        error = $"returned {returned}, t6mp {expectedReturn}";
                    if (error == null && sent.Count != notifyCount)
                        error = $"{sent.Count} notifies, t6mp {notifyCount}";
                    for (int i = 0; i < Math.Min(notifyCount, 8) && error == null; ++i)
                    {
                        int e = BinaryPrimitives.ReadInt32LittleEndian(expectedNotifies[(i * 4)..]);
                        if (e != sent[i])
                            error = $"notify {i}: member {sent[i] >> 8} with {sent[i] & 0xff} parameters, t6mp member {e >> 8} with {e & 0xff}";
                    }
                    if (error == null && (uint)GscRandom.G_rand() != unchecked(holdrandAfter * 0x343fd + 0x269ec3) >> 17)
                        error = "the random stream is not where t6mp left it";
                }
                ++cases[kind];
                if (error != null)
                {
                    ++failed[kind];
                    first[kind] ??= $"case {n}: {error}";
                }
            }
        }
        finally
        {
            savedDef.CopyTo(z.Span(def, VD.Size));
            g.VehicleNotifyHook = null;
        }
        for (int kind = 0; kind < KindNames.Length; ++kind)
            rig.Check(cases[kind] > 0 && failed[kind] == 0,
                $"{KindNames[kind]}: {cases[kind]} random cases bit-identical to t6mp ({failed[kind]} mismatches{(first[kind] != null ? "; first " + first[kind] : "")})");
    }

    /// <summary>A helicopter vehicle_t as the spawn and setspeed / setvehgoalpos leave the members the motion code reads.</summary>
    static uint MakeHelicopter(T6ServerGame g, out uint ent, Vector3 origin)
    {
        ent = g.G_Spawn();
        uint veh = g.TestAllocVehicle(ent, HelicopterDef);
        uint phys = veh + VH.phys;
        WriteVec(g, phys + VP.origin, origin);
        WriteVec(g, phys + VP.prevOrigin, origin);
        WriteVec(g, phys + VP.mins, new(-60, -60, -40));
        WriteVec(g, phys + VP.maxs, new(60, 60, 40));
        WriteVec(g, phys + VP.maxAngleVel, new(90, 90, 90));
        g.mem.F32(phys + VP.yawAccel) = 90.0f;
        g.mem.F32(phys + VP.yawDecel) = 90.0f;
        g.mem.F32(veh + VH.turningAbility) = 0.5f;
        g.mem.F32(veh + VH.prevGoalYaw) = -1.0f;
        g.mem.F32(veh + VH.yawOverShoot) = 0.1f;
        g.mem.U8(ent + (uint)GL.gentity_t.avoidHandle) = T6Avoidance.Invalid;
        g.mem.I32(ent + GE.clipmask) = 0x2800491;                                               // G_SpawnHelicopter's clipmask
        return veh;
    }

    static void WriteVec(T6ServerGame g, uint address, Vector3 v)
    {
        g.mem.F32(address) = v.X;
        g.mem.F32(address + 4) = v.Y;
        g.mem.F32(address + 8) = v.Z;
    }

    static Vector3 ReadVec(T6ServerGame g, uint address) => new(g.mem.F32(address), g.mem.F32(address + 4), g.mem.F32(address + 8));

    /// <summary>setvehgoalpos with the script speed: an AI move toward the goal.</summary>
    static void SetGoal(T6ServerGame g, uint veh, Vector3 goal, bool stopAtGoal, float speed, float accel, float decel)
    {
        WriteVec(g, veh + VH.goalPosition, goal);
        g.mem.I32(veh + VH.flags) |= 1;
        g.mem.I32(veh + VH.moveState) = 1;
        g.mem.I32(veh + VH.stopAtGoal) = stopAtGoal ? 1 : 0;
        g.mem.I32(veh + VH.manualMode) = 1;
        g.mem.F32(veh + VH.manualSpeed) = speed;
        g.mem.F32(veh + VH.manualAccel) = accel;
        g.mem.F32(veh + VH.manualDecel) = decel;
    }

    [HudSuite("vehicle-move-flight")]
    static void Flight(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        rig.ConnectPlayer(0, 1);
        var z = g.Database.Memory;
        var notifies = new List<string>();
        g.VehicleNotifyHook = (_, name, _) => notifies.Add(name);
        Span<uint> none = stackalloc uint[Args];
        Span<uint> results = stackalloc uint[8];
        try
        {
            // ---- a helicopter 2000 units from a goal it must stop at ----
            Vector3 start = new(0, 0, 6000), goal = new(1600, 1200, 6000);
            uint veh = MakeHelicopter(g, out uint ent, start);
            uint phys = veh + VH.phys;
            rig.CheckEqual((int)(short)z.U16(g.VehicleDefs.Def(g.mem.I16(veh + VH.defIndex)) + VD.type), 6, $"{HelicopterDef} is a helicopter def (type 6)");
            SetGoal(g, veh, goal, true, 600.0f, 300.0f, 300.0f);
            float distance = Vector3.Distance(start, goal);
            float peakSpeed = 0, cruiseYaw = float.NaN;
            bool monotonic = true;
            int ticks = 0;
            for (; ticks < 2000 && g.mem.I32(veh + VH.moveState) == 1; ++ticks)
            {
                g.TestVehicleMove(100, ent, none, results);                                     // VEH_UpdateAIMove
                float now = Vector3.Distance(ReadVec(g, phys + VP.origin), goal);
                if (now > distance + 0.01f)
                    monotonic = false;
                distance = now;
                peakSpeed = MathF.Max(peakSpeed, g.mem.F32(veh + VH.speed));
                if (ticks == 60)
                    cruiseYaw = g.mem.F32(phys + VP.angles + 4);
                WriteVec(g, phys + VP.prevAngles, ReadVec(g, phys + VP.angles));                // VEH_SetPosition's part of the think
            }
            // 2000 units at 600 u/s with 300 u/s^2 ramps: 2 s up, 2 s down (600 units each), 800 units of cruise: 5.33 s.
            rig.Check(ticks is > 100 and < 130, $"the helicopter arrives after about 5.3 s of thinks: {ticks} ticks");
            rig.Check(monotonic, "the distance to the goal never grows");
            rig.Check(peakSpeed > 590.0f && peakSpeed <= 600.001f, $"it cruises at the script speed: peak {peakSpeed}");
            rig.Check(distance <= 2.0f, $"it stops within 2 units of the goal: {distance}");
            rig.CheckEqual(g.mem.I32(veh + VH.moveState), 2, "a helicopter that stops at its goal hovers (move state 2)");
            rig.Check(notifies.Count(n => n == "goal") == 1 && notifies.Count(n => n == "near_goal") == 1 && notifies[^1] == "goal",
                $"\"near_goal\" then \"goal\" once: {string.Join(", ", notifies)}");
            rig.Check(ReadVec(g, phys + VP.vel) == Vector3.Zero, "no hover radius: the velocity is zeroed at the goal");
            float yawToGoal = MathF.Atan2(goal.Y - start.Y, goal.X - start.X) * 180.0f / MathF.PI;
            // Without a goal / target yaw the last 15 degrees are turned at a fifth of the yaw rates (t6mp 00860f47).
            rig.Check(cruiseYaw > yawToGoal - 15.0f && cruiseYaw <= yawToGoal + 0.5f, $"after 3 s it is inside the 15 degree slow band of the yaw to the goal: yaw {cruiseYaw}, {yawToGoal} to the goal");

            // ---- hovering with a radius: it drifts inside it and never leaves ----
            notifies.Clear();
            g.mem.F32(veh + VH.hover + GL.VehicleHover.hoverRadius) = 50.0f;
            g.mem.F32(veh + VH.hover + GL.VehicleHover.hoverSpeed) = 30.0f;
            g.mem.F32(veh + VH.hover + GL.VehicleHover.hoverAccel) = 20.0f;
            GscRandom.G_srand(1234);
            float farthest = 0, moved = 0;
            Vector3 last = ReadVec(g, phys + VP.origin);
            for (int i = 0; i < 600; ++i)
            {
                g.TestVehicleMove(100, ent, none, results);
                Vector3 now = ReadVec(g, phys + VP.origin);
                farthest = MathF.Max(farthest, Vector3.Distance(now, goal));
                moved += Vector3.Distance(now, last);
                last = now;
                WriteVec(g, phys + VP.prevAngles, ReadVec(g, phys + VP.angles));
            }
            rig.Check(moved > 50.0f, $"a hovering helicopter drifts: {moved} units in 30 s");
            rig.Check(farthest < 200.0f, $"and stays around its goal (each offset is a draw of +-radius minus half the previous one: at most 2 radii per axis): {farthest}");
            rig.CheckEqual(g.mem.I32(veh + VH.moveState), 2, "it keeps hovering");
            rig.Check(!notifies.Contains("goal"), "hovering sends no goal notify");

            // ---- a goal it flies through (stopAtGoal 0): "goal" when one frame of travel reaches it, still moving ----
            notifies.Clear();
            g.mem.F32(veh + VH.hover + GL.VehicleHover.hoverRadius) = 0.0f;
            WriteVec(g, veh + VH.hover + GL.VehicleHover.hoverGoalPos, Vector3.Zero);
            g.mem.F32(veh + VH.nearGoalNotifyDist) = 300.0f;
            Vector3 second = ReadVec(g, phys + VP.origin) + new Vector3(-900, 0, 200);
            SetGoal(g, veh, second, false, 400.0f, 200.0f, 200.0f);
            int nearAt = -1, goalAt = -1;
            for (int i = 0; i < 400 && goalAt < 0; ++i)
            {
                g.TestVehicleMove(100, ent, none, results);
                if (nearAt < 0 && notifies.Contains("near_goal"))
                    nearAt = i;
                if (notifies.Contains("goal"))
                    goalAt = i;
                WriteVec(g, phys + VP.prevAngles, ReadVec(g, phys + VP.angles));
            }
            rig.Check(goalAt > 0 && nearAt >= 0 && nearAt < goalAt, $"\"near_goal\" (tick {nearAt}) before \"goal\" (tick {goalAt})");
            rig.Check(g.mem.F32(veh + VH.speed) > 100.0f, $"a fly-through goal does not stop the helicopter: speed {g.mem.F32(veh + VH.speed)}");
            rig.CheckEqual(g.mem.I32(veh + VH.moveState), 1, "and an aircraft keeps its move state");
            float reach = g.mem.F32(veh + VH.speed) * 0.05f;
            rig.Check(Vector3.Distance(ReadVec(g, phys + VP.origin), second) <= reach + 0.01f, "the goal is within one frame of travel when it is notified");
            g.G_FreeEntity(ent);

            // ---- aircraft collision: a hovering helicopter sent into the ground stops on it and notifies ----
            notifies.Clear();
            uint player = T6GameMemory.Ent(0);
            Vector3 ground = ReadVec(g, player + GE.r_currentOrigin);
            Vector3 above = ground + new Vector3(0, 0, 400);
            veh = MakeHelicopter(g, out ent, above);
            phys = veh + VH.phys;
            SetGoal(g, veh, ground - new Vector3(0, 0, 600), true, 300.0f, 300.0f, 300.0f);
            g.mem.I32(veh + VH.moveState) = 2;                                                  // hovering: the slide move runs
            g.mem.I32(veh + VH.flags) |= 0x2000;                                                // vehaircraftcollisionenabled
            g.mem.F32(veh + VH.hover + GL.VehicleHover.hoverSpeed) = 300.0f;
            g.mem.F32(veh + VH.hover + GL.VehicleHover.hoverAccel) = 300.0f;
            float lowest = float.MaxValue;
            for (int i = 0; i < 200; ++i)
            {
                g.TestVehicleMove(100, ent, none, results);
                lowest = MathF.Min(lowest, g.mem.F32(phys + VP.origin + 8));
                WriteVec(g, phys + VP.prevAngles, ReadVec(g, phys + VP.angles));
            }
            rig.Check(notifies.Contains("veh_collision"), "the slide move notifies \"veh_collision\"");
            rig.Check(lowest > ground.Z - 1.0f + 40.0f - 80.0f && lowest < above.Z - 100.0f,
                $"the helicopter descends and is stopped by the world (ground z {ground.Z}, bounds 40 below the origin): lowest origin z {lowest}");
            g.G_FreeEntity(ent);
        }
        finally
        {
            g.VehicleNotifyHook = null;
        }
    }

    [HudSuite("vehicle-move-units")]
    static void Units(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        Span<uint> args = stackalloc uint[Args];
        Span<uint> results = stackalloc uint[8];
        static uint B(float f) => BitConverter.SingleToUInt32Bits(f);
        static float F(uint u) => BitConverter.UInt32BitsToSingle(u);
        uint veh = MakeHelicopter(g, out uint ent, new(0, 0, 6000));

        // ---- VEH_ClipVelocity (t6mp 0085dc60) ----
        // A wall (normal.z < 0.7): backoff = dot * 1.01 into the plane.
        args[0] = B(100); args[1] = B(0); args[2] = B(0); args[3] = B(-1); args[4] = B(0); args[5] = B(0);
        g.TestVehicleMove(2, ent, args, results);
        rig.Check(F(results[0]) == 100.0f - -1.0f * (-100.0f * 1.0099999904632568f) && F(results[1]) == 0 && F(results[2]) == 0, $"into a wall: 1% overbounce: {F(results[0])}");
        // Flat ground under a mostly horizontal velocity: the horizontal part kept (scaled by normal.z), z onto the plane.
        args[0] = B(100); args[1] = B(50); args[2] = B(-20); args[3] = B(0); args[4] = B(0); args[5] = B(1);
        g.TestVehicleMove(2, ent, args, results);
        rig.Check(F(results[0]) == 100 && F(results[1]) == 50 && F(results[2]) == 0, "on flat ground the horizontal velocity is kept");
        // The same ground under a mostly vertical velocity: the plain backoff.
        args[0] = B(10); args[1] = B(0); args[2] = B(-200);
        g.TestVehicleMove(2, ent, args, results);
        rig.Check(F(results[0]) == 10 && F(results[2]) == -200.0f - (-200.0f * 1.0099999904632568f), $"a vertical velocity backs off the ground: {F(results[2])}");

        // ---- the slide move in open air: nothing hit, the origin advances by vel * dt ----
        uint phys = veh + VH.phys;
        WriteVec(g, phys + VP.vel, new(200, -100, 40));
        bool hit = g.TestVehicleSlideMove(ent, false, 0.05f, out int bump);
        rig.Check(!hit && bump == 0x3ff, "open air: nothing hit, no bump entity");
        rig.Check(ReadVec(g, phys + VP.origin) == new Vector3(200 * 0.05f, -100 * 0.05f + 0, 40 * 0.05f + 6000), $"the origin moved by vel * 0.05: {ReadVec(g, phys + VP.origin)}");

        // ---- collmap / cylinder vehicles take the GJK path: a loud trap ----
        g.mem.I32(veh + VH.flags) |= 0x400;
        uint trapped = 0;
        try { g.TestVehicleSlideMove(ent, false, 0.05f, out _); }
        catch (T6GameTrap trap) { trapped = trap.Address; }
        rig.CheckEqual(trapped, 0x0047f6e0u, "a cylinder-collision vehicle traps at the GJK slide move");
        g.mem.I32(veh + VH.flags) &= ~0x400;

        // ---- the height lock ----
        float height = 123.0f;
        rig.Check(!g.CM_GetHeliHeight([0, 0, 0], 3000.0f, ref height, false) && height == 123.0f, "no height patch: CM_GetHeliHeight is false and leaves the height");
        // VEH_HandleHeliLockHeight (t6mp 00687b40) without a patch compares against phys.heliLockHeight as it stands.
        // The point is origin + vel + mins.z - offset; diff = point.z - lockHeight.
        WriteVec(g, phys + VP.origin, new(0, 0, 1000));
        WriteVec(g, phys + VP.vel, Vector3.Zero);
        g.mem.F32(phys + VP.heliLockHeight) = 960.0f - 10.0f;                                    // mins.z -40: the bottom is 10 above
        rig.CheckEqual(g.TestVehicleMove(7, ent, args, results), 0, "10 units above the lock height: inside the 15 unit dead band");
        g.mem.F32(phys + VP.heliLockHeight) = 960.0f - 30.0f;
        rig.CheckEqual(g.TestVehicleMove(7, ent, args, results), (int)(30.0f * 0.019999999552965164f * -127.0f), "30 above: 2% per unit, downward (negative)");
        g.mem.F32(phys + VP.heliLockHeight) = 960.0f + 30.0f;
        rig.CheckEqual(g.TestVehicleMove(7, ent, args, results), (int)(30.0f * 0.019999999552965164f * 127.0f), "30 below: upward");
        g.mem.F32(phys + VP.heliLockHeight) = 960.0f + 80.0f;
        rig.CheckEqual(g.TestVehicleMove(7, ent, args, results), 127, "more than 50 below: full up");
        g.mem.F32(phys + VP.heliLockHeight) = 960.0f - 10.0f;
        g.mem.F32(phys + VP.vel + 8) = 5.0f;                                                    // the point moves with the velocity: 15 above, climbing
        rig.CheckEqual(g.TestVehicleMove(7, ent, args, results), -127, "climbing away faster than 4 units: full down");

        // ---- the level's height patches (heli_height_lock map entities) and CM_GetHeliHeight over them ----
        int patches = g.TestSpawnHeliHeightLocks();
        rig.Check(patches is >= 0 and <= T6ServerGame.HeliHeightPatchMax, $"the level's heli_height_lock entities: {patches} patches");
        rig.CheckEqual(g.TestSpawnHeliHeightLocks(), patches, "a model already stored is not stored twice");
        Console.WriteLine($"vehicle-move-units: the level has {patches} heli height-lock patches");
        if (patches > 0)
        {
            uint patch = T6ServerGame.HeliHeightPatchesAddress;
            Vector3 origin = ReadVec(g, patch + 4);
            rig.Check(g.mem.I32(patch) > 0 && g.mem.I32(patch + 0x14) == 1, $"patch 0: brush model *{g.mem.I32(patch)}, enabled");
            // Probe the patch on a grid around its origin: where it is hit, the height is on the mesh for both ranges and
            // a disabled patch is only seen by includeDisabled.
            int hits = 0;
            bool consistent = true, disabledSkipped = true;
            for (int x = -4; x <= 4; ++x)
            {
                for (int y = -4; y <= 4; ++y)
                {
                    float[] point = [origin.X + x * 500.0f, origin.Y + y * 500.0f, origin.Z];
                    float far = float.NaN, wide = float.NaN;
                    if (!g.CM_GetHeliHeight(point, 20000.0f, ref far, false))
                        continue;
                    ++hits;
                    point[2] = far + 50.0f;
                    if (!g.CM_GetHeliHeight(point, 200.0f, ref wide, false) || MathF.Abs(wide - far) > 0.5f)
                        consistent = false;
                    float none = 7.0f;
                    point[2] = far + 500.0f;
                    if (patches == 1 && (g.CM_GetHeliHeight(point, 200.0f, ref none, false) || none != 7.0f))
                        consistent = false;
                    if (patches == 1)
                    {
                        g.mem.I32(patch + 0x14) = 0;
                        float off = 7.0f, on = 7.0f;
                        point[2] = far;
                        if (g.CM_GetHeliHeight(point, 200.0f, ref off, false) || !g.CM_GetHeliHeight(point, 200.0f, ref on, true) || MathF.Abs(on - far) > 0.5f)
                            disabledSkipped = false;
                        g.mem.I32(patch + 0x14) = 1;
                    }
                }
            }
            rig.Check(hits > 0, $"the height mesh is hit under / over its origin grid: {hits} of 81 probes ({patches} patches)");
            rig.Check(consistent, "a hit height is found again from 50 units above it with a 200 unit range, and not from out of range");
            rig.Check(disabledSkipped, "a disabled patch is skipped unless includeDisabled");
        }
        g.G_FreeEntity(ent);
    }
}
