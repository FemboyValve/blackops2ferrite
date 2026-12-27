using T6.Content.Loader;
using VD = T6.Content.Loader.L.VehicleDef;
using VH = T6.Game.GL.vehicle_t;
using VP = T6.Game.GL.vehicle_physic_t;
using VT = T6.Game.GL.VehicleTags;

namespace T6.Game;

// ============================================================================
// hud suites "vehicle-spawn" and "vehicle-think" (BlackOps2CSharpTests hud <install> <map> vehicle-spawn vehicle-think):
// G_SpawnVehicle and its init chain, G_FreeVehicle, spawnhelicopter and the two think handlers (GVehicleSpawn.cs,
// GVehicleThink.cs, GHelicopter.cs) against the t6mp bodies. The expected values are the constants of those bodies and the
// fields of the level's own VehicleDef assets.
//
// REGRESSION GUARD. "vehicle-spawn" is what detects the loss of the vehicle hooks in the shared file S/GSpawn.cs (a
// whole-file overwrite by another commit removed them once, 2026-10-06):
//   - G_FreeEntity's G_FreeVehicle call (t6mp 0069a733 -> 004582d0): without it "G_FreeEntity releases the vehicle_t"
//     fails and the store fills up ("Hit max vehicle count [16]");
//   - the SP_script_vehicle entry (0x5bf9a0) of the spawn function table;
//   - the heli_height_lock arm of G_CallSpawn (G_SpawnHeliHeightLock 00504620), which "vehicle-move-units" also reads.
// The suite must stay in the one-process hud run every lane runs before committing.
// ============================================================================

internal static class GVehicleSpawnTests
{
    internal readonly record struct DefInfo(string Name, int Type, bool Nitrous, bool Collmap, float Radius, string? Model, bool Sentient);

    /// <summary>Every VehicleDef asset of the loaded zones, by name.</summary>
    internal static List<DefInfo> Defs(T6ServerGame g)
    {
        XMemory z = g.Database.Memory;
        var list = new List<DefInfo>();
        foreach (XAssetEntry e in g.Database.AssetsOfType(XAssetType.VehicleDef))
        {
            if (g.Database.IsDefault(XAssetType.VehicleDef, e.Name))
                continue;
            uint def = e.Header;
            uint model = z.U32(def + VD.model);
            list.Add(new DefInfo(e.Name, z.I16(def + VD.type), z.I32(def + VD.isNitrous) != 0, z.I32(def + VD.useCollmap) != 0,
                z.F32(def + VD.radius), model == 0 ? null : z.CString(z.U32(model)), z.I32(def + VD.isSentient) != 0));
        }
        list.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        return list;
    }

    internal static void Prepare(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        g.TestVehSetupWeapons();
        g.CM_ClearWorldSectors([-8192, -8192, -4096], [8192, 8192, 8192]);                      // the rig does not run SV_SpawnServer
        g.TestInitVehicles();
    }

    /// <summary>spawnvehicle(model, "veh_test", def, origin, (0, 90, 0)): the entity number, -1 when the call failed.</summary>
    internal static int SpawnVehicle(T6HudRig rig, DefInfo def, float x, float y, float z, out string? error)
    {
        T6ServerGame g = rig.Game;
        var r = rig.CallFn(0x00848380, def.Model!, "veh_test", def.Name, new T6HudRig.VectorArg(x, y, z), new T6HudRig.VectorArg(0, 90, 0));
        error = r.Error;
        if (r.Error != null)
            return -1;
        for (int i = 0x3e; i < 0x4e; ++i)
        {
            uint ent = T6GameMemory.Ent(i);
            if (g.mem.U8(ent + GE.r_inuse) != 0 && g.mem.F32(ent + GE.r_currentOrigin) == x && g.mem.F32(ent + GE.r_currentOrigin + 4) == y)
                return i;
        }
        return -1;
    }

    [HudSuite("vehicle-spawn")]
    static void Spawn(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        Prepare(rig);
        XMemory z = g.Database.Memory;
        List<DefInfo> defs = Defs(g);
        Console.WriteLine("vehicle defs (name, type, isNitrous, useCollmap, radius, sentient, model):");
        foreach (DefInfo d in defs)
            Console.WriteLine($"  {d.Name,-28} type {d.Type} nitrous {(d.Nitrous ? 1 : 0)} collmap {(d.Collmap ? 1 : 0)} radius {d.Radius} sentient {(d.Sentient ? 1 : 0)} model {d.Model ?? "(none)"}");
        rig.Check(defs.Count > 0, "the level's zones hold vehicle defs");
        rig.CheckEqual(VH.Size, 0x2260, "vehicle_t is 0x2260 bytes (t6mp 004b1ac0)");
        rig.CheckEqual(VH.entNum, 0x2c8, "vehicle_t.entNum +0x2c8");
        rig.CheckEqual(VH.seats, 0x724, "vehicle_t.seats +0x724 (004582df)");
        rig.CheckEqual(VH.boneIndex, 0x660, "vehicle_t.boneIndex +0x660 (005129f1)");
        rig.CheckEqual(VH.phys, 0x1b0, "vehicle_t.phys +0x1b0");
        rig.CheckEqual(VH.sentient, 0x1260, "vehicle_t.sentient +0x1260 (004b1d4f)");
        rig.CheckEqual(VD.model, 0x324, "VehicleDef.model +0x324");
        rig.CheckEqual(VD.isNitrous, 0x4b0, "VehicleDef.isNitrous +0x4b0");
        rig.CheckEqual(VD.isSentient, 0x824, "VehicleDef.isSentient +0x824 (004b1d2d)");
        rig.CheckEqual(VD.eTeam, 0x438, "VehicleDef.eTeam +0x438 (008629f7)");

        // An unknown model name is the parameter error before anything is spawned into the def.
        DefInfo? pick = null;
        foreach (DefInfo d in defs)
        {
            if (!d.Nitrous && d.Model != null && (d.Radius > 0 || d.Collmap || d.Type == 6))
            {
                pick = d;
                break;
            }
        }
        rig.Check(pick != null, "a non-Nitrous vehicle def with a model exists");
        if (pick is not { } def)
            return;
        Console.WriteLine($"vehicle-spawn uses def {def.Name}");
        int number = SpawnVehicle(rig, def, 100, 200, 300, out string? error);
        rig.Check(number >= 0x3e && number < 0x4e, $"spawnvehicle takes a static vehicle entity (0x3e..0x4d): {number} {error}");
        if (number < 0)
            return;
        uint ent = T6GameMemory.Ent(number);
        uint veh = g.mem.U32(ent + (uint)GL.gentity_t.vehicle);
        int defIndex = g.VehicleDefs.VEH_GetDefFromName(def.Name);
        uint zdef = g.VehDef(defIndex);
        rig.CheckEqual(veh, T6ServerGame.VehiclesAddress, "the first free s_vehicles slot");
        rig.CheckEqual(g.mem.I32(veh + VH.entNum), number, "vehicle_t.entNum");
        rig.CheckEqual((int)g.mem.I16(veh + VH.defIndex), defIndex, "vehicle_t.defIndex");
        rig.CheckEqual((int)g.mem.U8(ent + 0x92), defIndex, "the def index in the entity state (+0x92)");
        rig.CheckEqual((int)g.mem.I16(ent + GE.s_eType), 0xe, "eType 0xe");
        rig.CheckEqual((int)g.mem.U8(ent + GE.handler), 0x19, "handler 0x19");
        rig.CheckEqual((int)g.mem.U8(ent + GE.r_svFlags), 4, "svFlags 4");
        rig.CheckEqual(g.mem.I32(ent + GE.clipmask), 0x800211, "clipmask 0x800211");
        rig.CheckEqual(g.mem.I32(ent + GE.r_contents) & 0xa12080, 0xa12080, "contents 0x812080 and the usable bit (spawnvehicle makes it usable)");
        rig.CheckEqual(g.mem.I32(ent + GE.spawnflags) & 1, 1, "spawnflags bit 1 (usable)");
        rig.CheckEqual((int)g.mem.U8(ent + GE.takedamage), 1, "takedamage");
        rig.CheckEqual(g.mem.I32(ent + GE.nextthink), g.level_time + 50, "nextthink + 50");
        rig.CheckEqual(g.mem.I32(ent + GE.flags) & 0x1800, 0x1800, "flags 0x1000 | 0x800");
        rig.CheckEqual((int)g.mem.U8(ent + 0x72), 0xff, "targetRotorSpeed 0xff (+0x72)");
        rig.CheckEqual((int)g.mem.U8(ent + GE.s_pos + (uint)GL.trajectory_t.trType), 1, "pos.trType 1");
        rig.CheckEqual((int)g.mem.U16(ent + GE.classname), (int)g.scr_const["script_vehicle"], "classname script_vehicle");
        for (uint i = 0; i < 11; ++i)
            rig.CheckEqual(g.mem.I32(veh + VH.seats + i * 4), 0x3ff, $"seat {i} is free");
        rig.CheckEqual(g.mem.I32(veh + VH.targetEnt), 0x3ff, "targetEnt none");
        rig.CheckEqual(g.mem.F32(veh + VH.turretRotScale), 1.0f, "turretRotScale 1");
        rig.CheckEqual(g.mem.F32(veh + VH.maxDragSpeed), 1056.0f, "maxDragSpeed 1056");
        rig.CheckEqual(g.mem.F32(veh + VH.turningAbility), 0.5f, "turningAbility 0.5");
        rig.CheckEqual(g.mem.F32(veh + VH.hover + GL.VehicleHover.hoverRadius), 30.0f, "hoverRadius 30");
        rig.CheckEqual(g.mem.F32(veh + VH.hover + GL.VehicleHover.hoverSpeed), 176.0f, "hoverSpeed 176");
        rig.CheckEqual(g.mem.F32(veh + VH.hover + GL.VehicleHover.hoverAccel), 88.0f, "hoverAccel 88");
        rig.CheckEqual(g.mem.F32(veh + VH.yawOverShoot), 0.1f, "yawOverShoot 0.1");
        rig.CheckEqual(g.mem.F32(veh + VH.prevGoalYaw), -1.0f, "prevGoalYaw -1");
        rig.CheckEqual(g.mem.I32(veh + VH.gunnerTargets + 8), 0x3ff, "gunner 0 has no target entity (+0x59c)");
        rig.CheckEqual(g.mem.I32(veh + VH.team), z.I32(zdef + VD.eTeam), "team = the def's");
        rig.CheckEqual(g.mem.F32(veh + VH.manualSpeed), z.F32(zdef + VD.maxSpeed), "manualSpeed = maxSpeed");
        rig.CheckEqual(g.mem.F32(veh + VH.manualAccel), z.F32(zdef + VD.accel), "manualAccel = accel");
        rig.CheckEqual(g.mem.F32(veh + VH.phys + VP.maxAngleVel + 4), z.F32(zdef + VD.rotRate), "yaw rate = rotRate");
        rig.CheckEqual(g.mem.F32(veh + VH.phys + VP.maxAngleVel), z.F32(zdef + VD.rotRate) * 0.5f, "pitch rate = rotRate / 2");
        rig.CheckEqual(g.mem.F32(veh + VH.phys + VP.yawDecel), z.F32(zdef + VD.rotAccel) * 0.65f, "yawDecel = 0.65 rotAccel");
        rig.CheckEqual(g.mem.F32(veh + VH.phys + VP.maxPitchAngle), z.F32(zdef + VD.maxBodyPitch), "maxPitchAngle");
        rig.CheckEqual(g.mem.F32(veh + VH.modelSwapDelay), z.F32(zdef + VD.modelSwapDelay), "modelSwapDelay");
        rig.CheckEqual(g.mem.F32(veh + VH.phys + VP.origin), 100.0f, "phys.origin.x");
        rig.CheckEqual(g.mem.F32(veh + VH.phys + VP.origin + 8), 300.0f, "phys.origin.z");
        rig.CheckEqual(g.mem.F32(veh + VH.phys + VP.angles + 4), 90.0f, "phys.angles.yaw");
        rig.CheckEqual(g.mem.F32(veh + VH.vehicle_cache + GL.vehicle_cache_t.lastOrigin), float.MaxValue, "the wheel cache starts invalid");
        rig.CheckEqual(g.mem.I32(veh + VH.vehicle_cache + GL.vehicle_cache_t.hit_indices), -1, "no cached wheel hit");
        // The bounds of the physics box, by the def's arm (t6mp 00862ca2..).
        if (def.Collmap)
            rig.CheckEqual(g.mem.I32(veh + VH.flags) & 0x200, 0x200, "a collmap def sets flag 0x200");
        else if (def.Radius > 0)
        {
            rig.CheckEqual(g.mem.F32(veh + VH.phys + VP.mins), -def.Radius, "phys.mins.x = -radius");
            rig.CheckEqual(g.mem.F32(veh + VH.phys + VP.maxs + 8), z.F32(zdef + VD.maxHeight), "phys.maxs.z = maxHeight");
            rig.CheckEqual((g.mem.I32(veh + VH.flags) & 0x400) != 0, def.Radius * 2.0f > z.F32(zdef + VD.maxHeight) - z.F32(zdef + VD.minHeight), "flag 0x400: flatter than wide");
        }
        // The tag table is the DObj's bone index of each tag.
        uint tags = veh + VH.boneIndex;
        rig.CheckEqual(g.mem.I32(tags + VT.body), g.TestVehBoneIndex(ent, "tag_body"), "tag_body");
        rig.CheckEqual(g.mem.I32(tags + VT.turret), g.TestVehBoneIndex(ent, "tag_turret"), "tag_turret");
        rig.CheckEqual(g.mem.I32(tags + VT.flash), g.TestVehBoneIndex(ent, "tag_flash"), "tag_flash");
        rig.CheckEqual(g.mem.I32(tags + VT.wheel + 4), g.TestVehBoneIndex(ent, "tag_wheel_front_right"), "tag_wheel_front_right");
        rig.CheckEqual(g.mem.I32(tags + VT.gunnerTags + GL.VehicleGunnerTags.barrel), g.TestVehBoneIndex(ent, "tag_gunner_barrel1"), "tag_gunner_barrel1");
        rig.Check(g.mem.I32(tags + VT.seats) >= 0, "a usable vehicle has a driver seat bone (tag_driver or tag_origin)");
        rig.CheckEqual(g.Com_GetServerDObj(number) != null, true, "the vehicle has a server DObj");

        // freevehicle: a corpse without a vehicle_t; the slot is free; "death" is notified.
        rig.CheckResult(rig.CallMethod(0x0062dbd0, new T6HudRig.EntityArg(number)), "none", "freevehicle");
        rig.CheckEqual(g.mem.U32(ent + (uint)GL.gentity_t.vehicle), 0u, "the entity has no vehicle_t");
        rig.CheckEqual(g.mem.I32(veh + VH.entNum), 0x3ff, "the slot is free");
        rig.CheckEqual((int)g.mem.I16(ent + GE.s_eType), 0xf, "eType 0xf (corpse)");
        rig.CheckEqual((int)g.mem.U8(ent + GE.handler), 0x1b, "handler 0x1b");
        rig.CheckEqual((int)g.mem.U8(ent + GE.takedamage), 0, "takedamage off");
        rig.CheckEqual(g.mem.I32(ent + GE.health), 0, "health 0");
        rig.CheckEqual((int)g.mem.U16(ent + GE.classname), (int)g.scr_const["script_vehicle_corpse"], "classname script_vehicle_corpse");
        rig.Check(rig.CallMethod(0x0062dbd0, new T6HudRig.EntityArg(number)).Error?.Contains("is not a script_vehicle", StringComparison.Ordinal) == true,
            "freevehicle of a corpse is the script error");
        g.G_FreeEntity(ent);

        // Sixteen vehicles fill the store and the static entities; the next spawn is the drop error.
        var numbers = new List<int>();
        for (int i = 0; i < 16; ++i)
        {
            int n = SpawnVehicle(rig, def, 1000 + i * 300, -1000, 500, out error);
            rig.Check(n >= 0, $"vehicle {i} spawns: {error}");
            numbers.Add(n);
        }
        rig.CheckEqual(g.mem.U32(T6GameMemory.Ent(numbers[0]) + (uint)GL.gentity_t.vehicle), T6ServerGame.VehiclesAddress, "the freed slot 0 is taken again");
        rig.CheckResult(rig.CallFn(0x006ebe70), "int:16", "getnumvehicles");
        string? full = null;
        try
        {
            SpawnVehicle(rig, def, 9000, 9000, 500, out full);
        }
        catch (Exception e)
        {
            full = e.Message;
        }
        rig.Check(full?.Contains("no free vehicle entities", StringComparison.Ordinal) == true, $"a seventeenth vehicle is the drop error: {full}");
        // G_FreeEntity of a live vehicle frees its vehicle_t (0069a733).
        uint last = T6GameMemory.Ent(numbers[15]);
        uint lastVeh = g.mem.U32(last + (uint)GL.gentity_t.vehicle);
        g.G_FreeEntity(last);
        rig.CheckEqual(g.mem.I32(lastVeh + VH.entNum), 0x3ff, "G_FreeEntity releases the vehicle_t");
        rig.CheckResult(rig.CallFn(0x006ebe70), "int:15", "getnumvehicles after the free");

        // VEH_SetPosition: nothing for an unchanged pose and velocity; a new velocity alone only changes trDelta; a height
        // outside the map (centre +- 65536) leaves the entity where it is and stops the physics there.
        uint e0 = T6GameMemory.Ent(numbers[0]);
        uint v0 = g.mem.U32(e0 + (uint)GL.gentity_t.vehicle);
        float[] o = [g.mem.F32(e0 + GE.r_currentOrigin), g.mem.F32(e0 + GE.r_currentOrigin + 4), g.mem.F32(e0 + GE.r_currentOrigin + 8)];
        float[] a = [g.mem.F32(e0 + GE.r_currentAngles), g.mem.F32(e0 + GE.r_currentAngles + 4), g.mem.F32(e0 + GE.r_currentAngles + 8)];
        g.VEH_SetPosition(e0, o, [5, 6, 7], a);
        rig.CheckEqual(g.mem.F32(e0 + GE.s_pos + (uint)GL.trajectory_t.trDelta + 4), 6.0f, "a velocity change alone is stored in trDelta");
        g.VEH_SetPosition(e0, [o[0] + 10, o[1], o[2]], [1, 2, 3], [0, 45, 0]);
        rig.CheckEqual(g.mem.F32(e0 + GE.r_currentOrigin), o[0] + 10, "the entity moved");
        rig.CheckEqual(g.mem.F32(e0 + GE.s_apos + (uint)GL.trajectory_t.trBase + 4), 45.0f, "apos.trBase is the new yaw");
        rig.CheckEqual(g.mem.F32(e0 + GE.s_pos + (uint)GL.trajectory_t.trDelta), 1.0f, "trDelta is the velocity");
        rig.CheckEqual((int)g.mem.U8(e0 + GE.s_apos + (uint)GL.trajectory_t.trType), 1, "apos.trType 1");
        g.mem.F32(v0 + VH.phys + VP.vel) = 99.0f;
        g.VEH_SetPosition(e0, [o[0], o[1], g.mapCenterBounds[2] + 70000.0f], [1, 2, 3], a);
        rig.CheckEqual(g.mem.F32(e0 + GE.r_currentOrigin), o[0] + 10, "a position out of the world does not move the entity");
        rig.CheckEqual(g.mem.F32(v0 + VH.phys + VP.vel), 0.0f, "and stops the physics");
        rig.CheckEqual(g.mem.F32(v0 + VH.phys + VP.origin), o[0] + 10, "at the entity's origin");

        // A Nitrous def spawns cleanly with its NitrousVehicle backing record.
        foreach (DefInfo d in defs)
        {
            if (!d.Nitrous || d.Model == null)
                continue;
            int nvNum = SpawnVehicle(rig, d, -3000, 3000, 100, out string? spawnErr);
            rig.Check(spawnErr == null && nvNum >= 0, $"spawning the Nitrous def {d.Name} succeeds ({spawnErr})");
            uint nvVeh = nvNum >= 0 ? g.mem.U32(T6GameMemory.Ent(nvNum) + (uint)GL.gentity_t.vehicle) : 0;
            rig.Check(nvVeh != 0 && g.mem.U32(nvVeh + VH.nitrousVehicle) != 0, $"Nitrous def {d.Name} allocates its NitrousVehicle record");
            break;
        }
    }

    [HudSuite("vehicle-think")]
    static void Think(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        Prepare(rig);
        rig.ConnectPlayer(2, 1);
        XMemory z = g.Database.Memory;
        DefInfo? pick = null;
        foreach (DefInfo d in Defs(g))
        {
            if (!d.Nitrous && d.Model != null && d.Type == 6)
            {
                pick = d;
                break;
            }
        }
        rig.Check(pick != null, "a non-Nitrous helicopter def with a model exists");
        if (pick is not { } def)
            return;
        Console.WriteLine($"vehicle-think uses def {def.Name}");

        // spawnhelicopter(owner, origin, angles, vehicledef, model).
        var r = rig.CallFn(0x008487e0, new T6HudRig.EntityArg(2), new T6HudRig.VectorArg(500, 600, 2000), new T6HudRig.VectorArg(0, 30, 0), def.Name, def.Model!);
        rig.Check(r.Error == null && r.Pushed == 1, $"spawnhelicopter returns the entity: {r}");
        int number = -1;
        for (int i = 0x3e; i < 0x4e; ++i)
        {
            if (g.mem.U8(T6GameMemory.Ent(i) + GE.r_inuse) != 0)
                number = i;
        }
        rig.Check(number >= 0, "the helicopter takes a static vehicle entity");
        if (number < 0)
            return;
        uint ent = T6GameMemory.Ent(number);
        uint veh = g.mem.U32(ent + (uint)GL.gentity_t.vehicle);
        uint phys = veh + VH.phys;
        uint zdef = g.VehDefOf(veh);
        rig.CheckEqual((int)g.mem.I16(ent + GE.s_eType), 0xc, "eType 0xc");
        rig.CheckEqual(g.mem.I32(ent + GE.clipmask), 0x2800491, "clipmask 0x2800491");
        rig.CheckEqual((int)z.I16(zdef + VD.type), 6, "the def is a helicopter def");
        rig.CheckEqual(g.mem.F32(phys + VP.mins), -50.0f, "phys.mins -50");
        rig.CheckEqual(g.mem.F32(phys + VP.maxs + 8), 50.0f, "phys.maxs 50");
        rig.CheckEqual((int)g.mem.U16(ent + GE.s_lerp + GL.LerpEntityState.faction), (2 << 4) | 1, "faction = owner client << 4 | team");
        rig.CheckEqual((int)g.mem.U8(ent + GE.r_svFlags) & 0x14, 0x14, "svFlags 4 | 0x10");
        rig.CheckEqual(g.mem.I32(ent + GE.health), 99999, "health 99999");
        rig.CheckEqual((int)g.mem.U8(ent + GE.handler), 0x19, "handler 0x19");
        rig.CheckEqual(g.mem.I32(ent + GE.r_contents) & 0x812080, 0x812080, "contents 0x812080 (VEH_InitEntity)");
        rig.CheckEqual(g.mem.F32(phys + VP.prevOrigin + 8), 2000.0f, "the previous pose is the pose");
        rig.CheckEqual(g.mem.F32(ent + GE.r_currentAngles + 4), 30.0f, "the entity's yaw");

        var calls = new List<uint>();
        g.VehiclePendingTestHook = (address, e) => calls.Add(address);
        try
        {
            // The first think: a helicopter is not planted; the handler becomes 0x1a.
            g.Scr_Vehicle_Init(ent);
            rig.CheckEqual(calls.Count, 0, "Scr_Vehicle_Init of a helicopter calls no ground plant");
            rig.CheckEqual((int)g.mem.U8(ent + GE.handler), 0x1a, "handler 0x1a after the first think");
            rig.CheckEqual(g.mem.I32(ent + GE.nextthink), g.level_time + 50, "nextthink + 50");

            // An idle helicopter (no path, no goal, no driver) thinks end to end: VEH_Update and the weapon / aim / body chain.
            g.mem.F32(phys + VP.origin) = 510.0f;
            g.mem.I32(veh + VH.hasDefaultPitch) = 1;
            g.mem.F32(veh + VH.defaultPitch) = 10.0f;
            g.mem.I32(veh + VH.turret + GL.VehicleTurret.flags) = 3;
            g.mem.I32(veh + VH.turret + GL.VehicleTurret.turretState) = 2;
            g.mem.I32(veh + VH.gunnerTurrets + GL.VehicleTurret.turretState) = 2;
            g.mem.F32(ent + 0x54) = 0.5f;
            g.Scr_Vehicle_Think(ent);
            rig.CheckEqual(calls.Count, 0, "an idle helicopter reaches no unported callee");
            rig.CheckEqual(g.mem.F32(phys + VP.prevOrigin), 510.0f, "prevOrigin is the origin at the start of the think");
            rig.CheckEqual(g.mem.F32(T6ServerGame.VehBackupPhysAddress + VP.origin), 510.0f, "s_backup holds the physics state");
            rig.CheckEqual(g.mem.F32(ent + GE.r_currentAngles) - g.mem.F32(phys + VP.angles), 10.0f, "the entity is posed with the default pitch, the physics pose is without it");
            rig.CheckEqual(g.mem.I32(veh + VH.turret + GL.VehicleTurret.flags), 2, "turret flag 1 is cleared every think");
            rig.CheckEqual(g.mem.I32(veh + VH.turret + GL.VehicleTurret.turretState), 1, "an idle turret's state steps down (2 -> 1)");
            rig.CheckEqual(g.mem.I32(veh + VH.gunnerTurrets + GL.VehicleTurret.turretState), 2, "a live vehicle's gunner state is kept");
            rig.CheckEqual(g.mem.F32(ent + 0x54), 0.0f, "steerYaw is 0 for a def that is not four-wheeled");
            rig.CheckEqual(g.mem.I32(ent + GE.nextthink), g.level_time + 50, "the think reschedules itself");

            // On a path (flags & 2): VEH_UpdatePath. A player in it (s.un2 bit 1): the player-flown helicopter model.
            g.mem.I32(veh + VH.flags) = 2;
            g.Scr_Vehicle_Think(ent);
            rig.CheckEqual(string.Join(",", calls.ConvertAll(c => c.ToString("x8"))), "00866910", "a path vehicle runs VEH_UpdatePath");
            calls.Clear();
            g.mem.I32(veh + VH.flags) = 0;
            g.mem.U8(ent + 0x90) |= 1;
            g.Scr_Vehicle_Think(ent);
            rig.CheckEqual(string.Join(",", calls.ConvertAll(c => c.ToString("x8"))), "0048ca20", "an occupied helicopter runs VEH_UpdateClientChopper");
            g.mem.U8(ent + 0x90) &= 0xfe;
        }
        finally
        {
            g.VehiclePendingTestHook = null;
        }

        // freehelicopter releases the vehicle_t and leaves the entity to the script.
        rig.CheckResult(rig.CallMethod(0x0083c7f0, new T6HudRig.EntityArg(number)), "none", "freehelicopter");
        rig.CheckEqual(g.mem.U32(ent + (uint)GL.gentity_t.vehicle), 0u, "no vehicle_t");
        rig.CheckEqual((int)g.mem.U8(ent + GE.handler), 0x1b, "handler 0x1b");
        rig.CheckEqual((int)g.mem.U8(ent + GE.r_inuse), 1, "the entity stays in use");
    }
}
