using System.Buffers.Binary;
using System.Numerics;
using T6.Content.Gsc;
using T6.Content.Loader;
using VD = T6.Content.Loader.L.VehicleDef;
using VH = T6.Game.GL.vehicle_t;
using VP = T6.Game.GL.vehicle_physic_t;
using VT = T6.Game.GL.VehicleTags;
using VTU = T6.Game.GL.VehicleTurret;

namespace T6.Game;

// ============================================================================
// hud suites of the vehicle turret / gunner aim (BlackOps2CSharpTests hud <install> <map> ...; GVehicleAim.cs,
// GVehicleWeapons.cs, GVehicleWeaponMethods.cs):
//   vehicle-aim-oracle   Tests/VehicleOracle/aim_oracle.py's cases (isolated t6mp routines under unicorn) replayed
//                        bit for bit: AngleNormalize180, the CRT sinf, BG_CalculateRotorArms, VEH_JoltBody,
//                        VEH_UpdateBody, VEH_UpdateAim and VEH_UpdateGunnerAim;
//   vehicle-aim          the escort drone (heli_guard_mp) and the VTOL (heli_player_gunner_mp) as the killstreak scripts
//                        spawn them: the main turret and the gunner turret turn to a script target at the def's rate and
//                        end on it, the bone controller poses the server DObj from the entity state, and the target
//                        script methods with their script errors.
// Expected values are the t6mp bodies' arithmetic (addresses in the messages), not the port's output.
// ============================================================================

internal static class GVehicleAimTests
{
    const int VehBytes = 0x780, Args = 16;
    internal const string GuardDef = "heli_guard_mp", GuardModel = "veh_t6_drone_overwatch_light";
    internal const string GunnerDef = "heli_player_gunner_mp", GunnerModel = "veh_t6_air_v78_vtol_killstreak";
    internal const string QrDroneDef = "qrdrone_mp", QrDroneModel = "veh_t6_drone_quad_rotor_mp";

    static readonly string[] KindNames =
        ["AngleNormalize180 004def60", "__libm_sse2_sinf 00a742b4", "BG_CalculateRotorArms 00417df0", "VEH_JoltBody 00674b20",
         "VEH_UpdateBody 00860270", "VEH_UpdateAim 0085ef00", "VEH_UpdateGunnerAim 0085f950"];

    static string OracleFile()
    {
        if (Environment.GetEnvironmentVariable("T6_VEHICLE_AIM_ORACLE") is { Length: > 0 } path)
            return path;
        for (string? d = AppContext.BaseDirectory; d != null; d = Path.GetDirectoryName(d))
        {
            string candidate = Path.Combine(d, "Tests", "VehicleOracle", "Data", "aim_cases.vao");
            if (File.Exists(candidate))
                return candidate;
        }
        throw new FileNotFoundException("Run Tests/VehicleOracle/aim_oracle.py (or set T6_VEHICLE_AIM_ORACLE) for the t6mp cases.");
    }

    /// <summary>The scr_const member indices the aim code notifies (t6mp 024e5588 + 2 * index; GscConsts.LoadOrder).</summary>
    static int NotifyMember(string name) => name switch
    {
        "turret_on_target" => 242,
        "gunner_turret_on_target" => 243,
        "turret_not_on_target" => 246,
        "turret_on_vistarget" => 247,
        "turret_no_vis" => 248,
        "turret_rotate_stopped" => 249,
        "turret_rotate_moving" => 250,
        _ => -1,
    };

    internal static Vector3 Vec(T6ServerGame g, uint a) => new(g.mem.F32(a), g.mem.F32(a + 4), g.mem.F32(a + 8));

    static void Put(Span<byte> at, int size, uint value)
    {
        if (size == 1)
            at[0] = (byte)value;
        else if (size == 2)
            BinaryPrimitives.WriteUInt16LittleEndian(at, (ushort)value);
        else
            BinaryPrimitives.WriteUInt32LittleEndian(at, value);
    }

    [HudSuite("vehicle-aim-oracle")]
    static void Oracle(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        using var isolation = rig.Isolate();
        GVehicleSpawnTests.Prepare(rig);
        byte[] data = File.ReadAllBytes(OracleFile());
        rig.Check(data.Length > 8 && data.AsSpan(0, 4).SequenceEqual("VAO1"u8), "an aim_oracle.py cases file");
        int count = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4));
        // The layout the oracle stages by number.
        rig.CheckEqual(VH.turret, 0x2dc, "vehicle_t.turret +0x2dc");
        rig.CheckEqual(VH.turretRotScale, 0x300, "vehicle_t.turretRotScale +0x300");
        rig.CheckEqual(VH.gunnerTurrets, 0x35c, "vehicle_t.gunnerTurrets +0x35c");
        rig.CheckEqual(VH.hasTarget, 0x504, "vehicle_t.hasTarget +0x504 (0085ef2e)");
        rig.CheckEqual(VH.targetEnt, 0x518, "vehicle_t.targetEnt +0x518 (0085ef4e)");
        rig.CheckEqual(VH.gunnerTargets, 0x594, "vehicle_t.gunnerTargets +0x594");
        rig.CheckEqual(VH.joltTime, 0x650, "vehicle_t.joltTime +0x650 (0086028a)");
        rig.CheckEqual(VH.boneIndex + VT.barrel, 0x674, "vehicle_t.boneIndex.barrel +0x674 (0085f02a)");
        rig.CheckEqual(VH.turretHitNum, 0x720, "vehicle_t.turretHitNum +0x720 (0085f81a)");
        rig.CheckEqual(VD.turretRotRate, 0x190, "VehicleDef.turretRotRate +0x190");
        rig.CheckEqual(VD.gunnerRestAngles, 0x1b8, "VehicleDef.gunnerRestAngles +0x1b8 (0085fe1c)");
        rig.CheckEqual(VD.driverControlledGunPos, 0xec, "VehicleDef.driverControlledGunPos +0xec (0085fe04)");
        rig.CheckEqual(VD.joltWaves, 0x534, "VehicleDef.joltWaves +0x534 (0086029e)");
        rig.CheckEqual((int)GE.r_currentOrigin, 0x134, "gentity_t.r.currentOrigin +0x134 (0085ee83)");
        rig.CheckEqual(GL.playerState_s.vehiclePos, 0x478, "playerState_s.vehiclePos +0x478 (0085f0eb)");

        uint ent = g.G_Spawn();
        uint veh = g.TestAllocVehicle(ent, "heli_ai_mp");
        short defIndex = g.mem.I16(veh + VH.defIndex);
        uint def = g.VehicleDefs.Def(defIndex);
        var z = g.Database.Memory;
        byte[] savedDef = z.Span(def, VD.Size).ToArray();
        T6WeaponDef weapDef = g.WeaponDefs.Def(1);
        var savedArcs = (weapDef.leftArc, weapDef.rightArc, weapDef.topArc, weapDef.bottomArc);
        var lockDvar = g.Dvars.Dvar_FindVar("vehLockTurretToPlayerView"u8);
        rig.Check(lockDvar != null, "vehLockTurretToPlayerView is registered");
        var sent = new List<int>();
        g.VehicleNotifyHook = (_, name, parameters) => sent.Add(NotifyMember(name) << 8 | parameters);
        int[] cases = new int[KindNames.Length], failed = new int[KindNames.Length];
        string?[] first = new string?[KindNames.Length];
        Span<uint> args = stackalloc uint[Args];
        Span<uint> results = stackalloc uint[4];
        float[] barrel = new float[3], matrix = new float[12];
        int[] staged = [0, 1, 40];
        int at = 8;
        try
        {
            for (int n = 0; n < count; ++n)
            {
                int kind = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(at));
                int gunner = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(at + 4));
                at += 8;
                for (int i = 0; i < Args; ++i)
                    args[i] = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at + i * 4));
                at += Args * 4;
                int writes = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(at));
                at += 4;

                // ---- stage: zeroed state, then the case's writes ----
                savedDef.CopyTo(z.Span(def, VD.Size));
                z.Span(def + 4, VD.Size - 4).Clear();                                            // everything but the name
                g.mem.Clear(ent + 0x54, 0x20);
                g.mem.U16(ent + GE.r_ownerNum) = 0;
                g.mem.U32(ent + (uint)GL.gentity_t.sentient) = 0;
                g.mem.I32(ent + GE.health) = 0;
                foreach (int index in staged)
                {
                    uint other = T6GameMemory.Ent(index);
                    g.mem.U32(other + GE.client) = 0;
                    g.mem.Clear(other + GE.r_currentOrigin, 12);
                    g.mem.I32(other + GE.s_number) = index;
                    if (index < 2)
                        g.mem.Clear(T6GameMemory.Client(index), 0x600);
                }
                (weapDef.leftArc, weapDef.rightArc, weapDef.topArc, weapDef.bottomArc) = (0, 0, 0, 0);
                g.Dvars.Dvar_SetBool(lockDvar, false);
                for (int i = 0; i < writes; ++i, at += 16)
                {
                    uint region = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at));
                    int index = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(at + 4));
                    uint where = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at + 8));
                    uint value = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at + 12));
                    uint offset = where & 0xffffff;
                    int size = (int)(where >> 24);
                    switch (region)
                    {
                        case 0:
                            Put(g.mem.Bytes(ent + offset, size), size, value);
                            break;
                        case 1:
                            if (offset == 0x154)
                                value = value != 0 ? T6GameMemory.Client(index) : 0;
                            Put(g.mem.Bytes(T6GameMemory.Ent(index) + offset, size), size, value);
                            break;
                        case 2:
                            Put(g.mem.Bytes(T6GameMemory.Client(index) + offset, size), size, value);
                            break;
                        case 3:
                            Put(z.Span(def + offset, size), size, value);
                            break;
                        case 4:
                        {
                            float arc = BitConverter.UInt32BitsToSingle(value);
                            if (offset == 0)
                                weapDef.leftArc = arc;
                            else if (offset == 1)
                                weapDef.rightArc = arc;
                            else if (offset == 2)
                                weapDef.topArc = arc;
                            else
                                weapDef.bottomArc = arc;
                            break;
                        }
                        case 5:
                            g.Dvars.Dvar_SetBool(lockDvar, value != 0);
                            break;
                    }
                }
                ReadOnlySpan<byte> before = data.AsSpan(at, VehBytes);
                at += VehBytes;
                for (int i = 0; i < 3; ++i)
                    barrel[i] = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(at + i * 4));
                for (int i = 0; i < 12; ++i)
                    matrix[i] = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(at + 12 + i * 4));
                at += 60;
                ReadOnlySpan<byte> after = data.AsSpan(at, VehBytes);
                at += VehBytes;
                ReadOnlySpan<byte> entAfter = data.AsSpan(at, 0x20);
                at += 0x20;
                ReadOnlySpan<byte> expectedResults = data.AsSpan(at, 16);
                at += 16;
                int notifyCount = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(at));
                ReadOnlySpan<byte> expectedNotifies = data.AsSpan(at + 4, 32);
                at += 36;
                g.mem.Clear(veh, VH.Size);
                before.CopyTo(g.mem.Bytes(veh, VehBytes));
                g.mem.I16(veh + VH.defIndex) = defIndex;
                g.TestVehAimBarrel = barrel;
                g.TestVehAimBase = matrix;
                sent.Clear();
                results.Clear();

                string? error = null;
                try
                {
                    g.TestVehicleAim(kind, ent, gunner, args, results);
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
                    Span<byte> entActual = g.mem.Bytes(ent + 0x54, 0x20);
                    for (int i = 0; i < 0x20 && error == null; i += 2)
                    {
                        ushort e = BinaryPrimitives.ReadUInt16LittleEndian(entAfter[i..]), a = BinaryPrimitives.ReadUInt16LittleEndian(entActual[i..]);
                        if (e != a)
                            error = $"entity+0x{0x54 + i:x}: {a:x4}, t6mp {e:x4}";
                    }
                    for (int i = 0; i < 4 && error == null; ++i)
                    {
                        uint e = BinaryPrimitives.ReadUInt32LittleEndian(expectedResults[(i * 4)..]);
                        if (e != results[i])
                            error = $"result {i}: {results[i]:x8} ({BitConverter.UInt32BitsToSingle(results[i]):R}), t6mp {e:x8} ({BitConverter.UInt32BitsToSingle(e):R}) for {BitConverter.UInt32BitsToSingle(args[0]):R}";
                    }
                    if (error == null && sent.Count != notifyCount)
                        error = $"{sent.Count} notifies, t6mp {notifyCount}";
                    for (int i = 0; i < Math.Min(notifyCount, 8) && error == null; ++i)
                    {
                        int e = BinaryPrimitives.ReadInt32LittleEndian(expectedNotifies[(i * 4)..]);
                        if (e != sent[i])
                            error = $"notify {i}: member {sent[i] >> 8} with {sent[i] & 0xff} parameters, t6mp member {e >> 8} with {e & 0xff}";
                    }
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
            (weapDef.leftArc, weapDef.rightArc, weapDef.topArc, weapDef.bottomArc) = savedArcs;
            g.Dvars.Dvar_SetBool(lockDvar, false);
            g.VehicleNotifyHook = null;
            g.TestVehAimBarrel = null;
            g.TestVehAimBase = null;
        }
        for (int kind = 0; kind < KindNames.Length; ++kind)
            rig.Check(cases[kind] > 0 && failed[kind] == 0,
                $"{KindNames[kind]}: {cases[kind]} random cases bit-identical to t6mp ({failed[kind]} mismatches{(first[kind] != null ? "; first " + first[kind] : "")})");
    }
}
