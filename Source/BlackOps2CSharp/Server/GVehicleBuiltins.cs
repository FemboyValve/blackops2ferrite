using T6.Content.Gsc;
using VD = T6.Content.Loader.L.VehicleDef;
using VH = T6.Game.GL.vehicle_t;

namespace T6.Game;

// ============================================================================
// The vehicle script builtins of the load / precache phase and the queries the common scripts make (Docs/T6VehicleDefs.md),
// registered under their t6mp handler addresses. precachevehicle is in GVehicle.cs. s_vehicles is mapped here at its
// t6mp address with the server header's vehicle_t layout (GL.vehicle_t, 0x2260 bytes: the stride of every t6mp loop over
// the store, e.g. 005afa05); the vehicle entity code is in the GVehicle*.cs files (Docs/T6VehiclePort.md).
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>MAX_VEHICLES: s_vehicles has 16 slots (t6mp 005af9e7 mov edi, 0x10; getmaxvehicles returns 16).</summary>
    public const int MaxVehicles = 16;

    /// <summary>The entNum of a free vehicle slot (ENTITYNUM_NONE, t6mp 005af9fc).</summary>
    public const int VehicleSlotFree = 0x3ff;

    // VehicleDef.type (the short at +4).
    internal const int VEH_TYPE_WHEELS_4 = 0, VEH_TYPE_TANK = 2, VEH_TYPE_PLANE = 3, VEH_TYPE_BOAT = 4, VEH_TYPE_ARTILLERY = 5,
        VEH_TYPE_HELICOPTER = 6;

    // vehicle_t.flags (+0x2d0) bits the bodies test.
    internal const int VEH_FLAG_AI_MOVE = 1, VEH_FLAG_ON_PATH = 2, VEH_FLAG_PATH_GOAL = 4, VEH_FLAG_AVOIDANCE = 8, VEH_FLAG_MANTLE = 0x10,
        VEH_FLAG_COLLMAP = 0x200, VEH_FLAG_CYLINDER = 0x400, VEH_FLAG_PREDICTED_CRASH = 0x1000, VEH_FLAG_AIRCRAFT_COLLISION = 0x2000;

    /// <summary>s_vehicles[16] (t6mp 0247ae80: 005afa22 mov dword ptr [level.vehicles], 0x247ae80; stride 0x2260).</summary>
    public const uint VehiclesAddress = 0x0247ae80;

    bool vehicleStoreMapped_;

    /// <summary>&amp;s_vehicles[index].</summary>
    internal static uint VehicleAt(int index) => VehiclesAddress + (uint)(index * VH.Size);

    /// <summary>ent->vehicle (gentity_t +0x168): 0 when the entity is not a vehicle.</summary>
    internal uint VehicleOf(uint ent) => mem.U32(ent + (uint)GL.gentity_t.vehicle);

    void MapVehicleStore()
    {
        if (vehicleStoreMapped_)
            return;
        mem.MapGlobal(VehiclesAddress, MaxVehicles * VH.Size, "s_vehicles (vehicle_t[16])");
        vehicleStoreMapped_ = true;
        for (int i = 0; i < MaxVehicles; ++i)
            mem.I32(VehicleAt(i) + VH.entNum) = VehicleSlotFree;
    }

    /// <summary>Test seam: the hud rig does not run G_InitGame, a suite that uses vehicles maps the store itself.</summary>
    internal void TestInitVehicles()
    {
        if (!vehicleStoreMapped_)
            G_InitScrVehicles();
    }

    /// <summary>The ET_ type of a vehicle spawner entity (the test in t6mp 004147e0: cmp word ptr [eax + 0xd8], 0xf).</summary>
    const int ET_VEHICLE_SPAWNER = 0xf;

    /// <summary>The spawnflag a spawner must carry to be listed (t6mp 004147e9: test byte ptr [eax + 0x184], 2).</summary>
    const int SPAWNFLAG_VEHICLE_LISTED = 2;

    /// <summary>"all" teams of a team mask (t6mp 00479a8b: mov edx, 0x1fe -- bits 1..8 and 0, every team).</summary>
    const int AllTeamsMask = 0x1fe;

    /// <summary>
    /// Test seam for suites of the vehicle functions that only need a vehicle_t behind an entity (not G_SpawnVehicle's
    /// whole init chain): a free slot is zeroed and bound to the entity as a script_vehicle of that def (registered if it
    /// is not), with the reset values G_SpawnVehicle / VEH_InitVehicle give the members named here. The vehicle_t address.
    /// </summary>
    internal uint TestAllocVehicle(uint ent, string defName)
    {
        TestInitVehicles();
        int index = 0;
        while (index < MaxVehicles && mem.I32(VehicleAt(index) + VH.entNum) != VehicleSlotFree)
            ++index;
        if (index == MaxVehicles)
            throw new InvalidOperationException("TestAllocVehicle: no free vehicle slot");
        int was = level_initializing;
        level_initializing = 1;
        int defIndex = VehicleDefs.VEH_GetDefFromName(defName);
        level_initializing = was;
        if (defIndex < 0)
            throw new InvalidOperationException($"TestAllocVehicle: no vehicle def '{defName}'");
        uint veh = VehicleAt(index);
        mem.Clear(veh, VH.Size);
        G_VehInitPathPos(veh + VH.pathPos);
        mem.I32(veh + VH.entNum) = mem.I32(ent + GE.s_number);
        mem.I16(veh + VH.defIndex) = (short)defIndex;
        mem.I32(veh + VH.targetEnt) = 0x3ff;
        for (uint i = 0; i < 11; ++i)
            mem.I32(veh + VH.seats + i * 4) = 0x3ff;
        mem.U32(ent + (uint)GL.gentity_t.vehicle) = veh;
        sl.Scr_SetString(ref mem.U16(ent + GE.classname), scr_const["script_vehicle"]);
        mem.I16(ent + GE.s_eType) = 0xe;
        return veh;
    }

    // ===== t6mp 005af9e0: G_InitScrVehicles (server 00613900) =====
    // Every slot: its path position is reset (0063a480, the vehicle path code's: G_VehInitPathPos) and its entity number
    // set to 0x3ff; level.vehicles (02366b98) = s_vehicles. The two floats 0247ae58 / 0247ae5c the function zeroes are
    // not modelled until their reader is ported.
    void G_InitScrVehicles()
    {
        MapVehicleStore();
        for (int i = 0; i < MaxVehicles; ++i)
        {
            uint veh = VehicleAt(i);
            G_VehInitPathPos(veh + VH.pathPos);                                                 // 005af9f7 0063a480
            mem.I32(veh + VH.entNum) = VehicleSlotFree;
        }
        LevelU32(GL.level_locals_t.vehicles) = VehiclesAddress;
    }

    // ===== t6mp 0068be30: G_GetNumVehicles (server 00614fc0) =====
    int G_GetNumVehicles()
    {
        if (!vehicleStoreMapped_)
            return 0;
        int count = 0;
        for (int i = 0; i < MaxVehicles; ++i)
        {
            if (mem.I32(VehicleAt(i) + VH.entNum) != VehicleSlotFree)
                ++count;
        }
        return count;
    }

    // ===== t6mp 00479a60: the team mask of the leading parameters =====
    // Every parameter (Scr_GetNumParam): the constant string "all" is 0x1fe, else 1 << Scr_GetTeam(i); the masks are OR'ed.
    int ParamTeamMask()
    {
        int mask = 0;
        for (uint i = 0; i < inst.gScrVmPub.outparamcount; ++i)
        {
            mask |= (ushort)GscVm.Scr_GetConstString(inst, i) == scr_const["all"] ? AllTeamsMask : 1 << Scr_GetTeam(i);
        }
        return mask;
    }

    // ===== t6mp 004147b0: the vehicle array (server GScr_GetVehicleArray 00613f80) =====
    // spawners: every in-use entity (r.inuse, 0xfb) of type 0xf with spawnflag 2, in entity order; else the entities of the
    // occupied vehicle slots whose team bit is in the mask, in slot order.
    void GScr_GetVehicleArray(int teamMask, bool spawners)
    {
        GscVm.Scr_MakeArray(inst);
        if (spawners)
        {
            for (int i = 0; i < T6GameMemory.MAX_GENTITIES; ++i)
            {
                uint ent = T6GameMemory.Ent(i);
                if (mem.U8(ent + GL.gentity_t.r + GL.entityShared_t.inuse) == 0
                    || mem.U16(ent + GL.entityState_s.eType) != ET_VEHICLE_SPAWNER
                    || (mem.I32(ent + GL.gentity_t.spawnflags) & SPAWNFLAG_VEHICLE_LISTED) == 0)
                    continue;
                Scr_AddEntity(ent);
                GscVm.Scr_AddArray(inst);
            }
            return;
        }
        if (!vehicleStoreMapped_)
            return;
        for (int i = 0; i < MaxVehicles; ++i)
        {
            uint veh = VehicleAt(i);
            int entNum = mem.I32(veh + VH.entNum);
            if (entNum == VehicleSlotFree || (teamMask & (1 << mem.I32(veh + VH.team))) == 0)
                continue;
            Scr_AddEntity(T6GameMemory.Ent(entNum));
            GscVm.Scr_AddArray(inst);
        }
    }

    void RegisterVehicleQueryBuiltins()
    {
        RegisterVehicleNodeBuiltins();                                                          // GVehicleNodes.cs
        // 00856230 isvehicle(ent): parameter 0 an entity object whose vehicle pointer (+0x168) is set -- the isplayer shape.
        Fn(0x00856230, g => g.AddEntityPointerTest(GL.gentity_t.vehicle));
        // 006ebe70 getnumvehicles(): G_GetNumVehicles.
        Fn(0x006ebe70, g => GscVm.Scr_AddInt(g.inst, g.G_GetNumVehicles()));
        // 008421f0 getvehiclearray([teams...]) / 008421d0 getvehiclespawnerarray([teams...]): the team mask of the
        // parameters (no parameter: every team) into the array builder.
        Fn(0x008421f0, g => g.GScr_GetVehicleArray(g.ParamTeamMaskOrAll(), false));
        Fn(0x008421d0, g => g.GScr_GetVehicleArray(g.ParamTeamMaskOrAll(), true));
        // 00489ff0 getvehicletreadfxarray(name) (server GScr_GetVehicleTreadFXArray 0061fab0): the def by name (an unknown
        // name is the script error "Cannot find vehicle info for [%s]\n"), then its 32 tread effects as an array of the
        // effect names ("" for a missing one).
        Fn(0x00489ff0, g =>
        {
            string name = g.ParamString(0);
            int index = g.VehicleDefs.VEH_GetDefFromName(name);
            if (index < 0)
                GscVm.Scr_Error(g.inst, $"Cannot find vehicle info for [{name}]\n", false);
            var z = g.Database.Memory;
            uint def = g.VehicleDefs.Def(index);
            GscVm.Scr_MakeArray(g.inst);
            for (uint i = 0; i < VehicleTreadFxCount; ++i)
            {
                uint fx = z.U32(def + VD.treadFx + i * 4);
                GscVm.Scr_AddString(g.inst, B(fx == 0 ? "" : z.CString(z.U32(fx))));
                GscVm.Scr_AddArray(g.inst);
            }
        });
        // 00848380 spawnvehicle, 008487e0 spawnhelicopter, freevehicle, freehelicopter: RegisterVehicleEntityBuiltins
        // (GVehicleSpawn.cs).
    }

    /// <summary>VehicleDef.treadFx[32] (t6mp 0048a03f: mov edi, 0x20).</summary>
    const int VehicleTreadFxCount = 32;

    int ParamTeamMaskOrAll()
    {
        int mask = ParamTeamMask();
        return mask == 0 ? AllTeamsMask : mask;
    }
}
