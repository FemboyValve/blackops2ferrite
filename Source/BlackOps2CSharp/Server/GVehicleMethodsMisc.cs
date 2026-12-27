using System.Numerics;
using T6.Content.Gsc;
using VD = T6.Content.Loader.L.VehicleDef;
using VH = T6.Game.GL.vehicle_t;
using VTG = T6.Game.GL.VehicleTags;

namespace T6.Game;

// ============================================================================
// The vehicle script methods about use, seats, avoidance, sentience, view clamps and the helicopter height lock
// (Docs/T6VehiclePort.md, group 4), under their t6mp handler addresses and transcribed from the t6mp bodies. The motion
// setters are in GVehicleMethods.cs.
// ============================================================================

internal sealed partial class T6ServerGame
{
    void RegisterVehicleMiscMethods()
    {
        // ---- type, model, owner ----
        Method(0x00536140, (g, e) => g.CMD_VEH_SetVehicleType(e));                               // setvehicletype
        Method(0x005b73a0, (g, e) => g.CMD_VEH_GetModel(e));                                     // vehgetmodel
        // 006f7480 getvehicleowner(): the entity of r.ownerNum (+0x14c), nothing without one.
        Method(0x006f7480, (g, e) =>
        {
            ushort owner = g.mem.U16(g.ScriptVehicleOfEntref(e) + GE.r_ownerNum);
            if (owner != 0)
                g.Scr_AddEntity(T6GameMemory.Ent(owner - 1));
        });

        // ---- use ----
        // 0043b720 isvehicleusable(): spawnflags (+0x184) bit 1. 00677120 makevehicleusable() / 0052ddb0
        // makevehicleunusable(): 006b50c0.
        Method(0x0043b720, (g, e) => GscVm.Scr_AddInt(g.inst, (g.mem.I32(g.ScriptVehicleOfEntref(e) + GE.spawnflags) & 1) != 0 ? 1 : 0));
        Method(0x00677120, (g, e) => g.G_MakeVehicleUsable(g.ScriptVehicleOfEntref(e), true));
        Method(0x0052ddb0, (g, e) => g.G_MakeVehicleUsable(g.ScriptVehicleOfEntref(e), false));
        Method(0x0059f180, (g, e) => g.CMD_VEH_SetVehicleLookAtText(e));                         // setvehiclelookattext
        // 0051aee0 setmantleenabled(bool): vehicle_t.flags bit 0x10.
        Method(0x0051aee0, (g, e) =>
        {
            uint ent = g.ScriptVehicleOfEntref(e);
            int enabled = GscVm.Scr_GetInt(g.inst, 0);
            uint veh = g.VehicleOf(ent);
            if (enabled != 0)
                g.mem.I32(veh + VH.flags) |= VEH_FLAG_MANTLE;
            else
                g.mem.I32(veh + VH.flags) &= ~VEH_FLAG_MANTLE;
        });
        Method(0x006fcb00, (g, e) => g.CMD_VEH_ReturnPlayerControl(e));                          // returnplayercontrol
        Method(0x00586040, (g, e) => g.CMD_VEH_SetViewClamp());                                  // setviewclamp
        Method(0x005890a0, (g, e) => g.CMD_VEH_ResetViewClamp(e));                               // resetviewclamp

        // ---- avoidance, sentience ----
        Method(0x004154f0, (g, e) => g.CMD_VEH_SetVehicleAvoidance(e));                          // setvehicleavoidance
        // 00664fd0 getvehicleavoidance(): vehicle_t.flags bit 8.
        Method(0x00664fd0, (g, e) => GscVm.Scr_AddInt(g.inst, (g.mem.I32(g.VehicleOf(g.ScriptVehicleOfEntref(e)) + VH.flags) >> 3) & 1));
        // 00674d50 getvehicleavoidancenodes([radius]): the array of the avoid nodes (0x14-byte records at 024a7dc8, their
        // count at 024b4c48) within the radius of phys.origin: that store has no port.
        Method(0x00674d50, (g, e) =>
        {
            g.ScriptVehicleOfEntref(e);
            throw Trap(0x00674d50, "getvehicleavoidancenodes: the vehicle avoid node store (024a7dc8 / 024b4c48) is not ported");
        });
        Method(0x00579fb0, (g, e) => g.CMD_VEH_MakeSentient(e));                                 // makesentient
        RegisterVehicleThreatBuiltins();                                                          // GVehicleThreat.cs

        // ---- wheels ----
        Method(0x00600b80, (g, e) => g.CMD_VEH_GetWheelSurface(e));                              // getwheelsurface

        // ---- seats ----
        Method(0x007056e0, (g, e) => g.CMD_VEH_GetOccupants(e));                                 // getvehoccupants
        // 00542910 getseatoccupant(seat): the seat's occupant entity (00674090), nothing without one.
        Method(0x00542910, (g, e) =>
        {
            uint ent = g.ScriptVehicleOfEntref(e);
            uint occupant = g.VEH_GetSeatOccupantEntityOfEnt(ent, GscVm.Scr_GetInt(g.inst, 0));
            if (occupant != 0)
                g.Scr_AddEntity(occupant);
        });
        // 0040c270 getoccupantseat(ent): the seat the entity occupies (0062b0f0), nothing when it has none.
        Method(0x0040c270, (g, e) =>
        {
            uint ent = g.ScriptVehicleOfEntref(e);
            int seat = g.VEH_GetSeatPlayerOccupies(ent, g.Scr_GetEntity(0));
            if (seat >= 0)
                GscVm.Scr_AddInt(g.inst, seat);
        });
        Method(0x00569270, (g, e) => g.CMD_VEH_SetSeatOccupied(e));                              // setseatoccupied

        // ---- helicopter height lock ----
        // 0083c810 setheliheightlock(bool): s.un2 bit 2 (the word at entity +0x90).
        Method(0x0083c810, (g, e) =>
        {
            uint ent = g.ScriptVehicleOfEntref(e);
            uint un2 = ent + GL.gentity_t.s + GL.entityState_s.un2;
            if (GscVm.Scr_GetInt(g.inst, 0) != 0)
                g.mem.U16(un2) |= 2;
            else
                g.mem.U16(un2) &= 0xfffd;
        });
        Method(0x0083c9c0, (g, e) => g.CMD_Heli_GetHeliHeightLockHeight());                      // getheliheightlockheight
        Method(0x0083c850, (g, e) => g.CMD_Heli_IsInsideHeliHeightLock(g.ScriptVehicleOfEntref(e), distance: true));    // isinsideheliheightlock
        // 00858d70 isinsideheightlock() / ismissileinsideheightlock() (one handler, any entity: 0057df30).
        Method(0x00858d70, (g, e) => g.CMD_Heli_IsInsideHeliHeightLock(g.EntityOfEntref(e), distance: false));
        Fn(0x006bbe80, g => g.GScr_SetHeliHeightPatchEnabled());                                 // setheliheightpatchenabled
    }

    // ---- test seams (GVehicleMethodsTests.cs) ----
    internal int TestVehicleBoneIndex(uint ent, string tag) => SV_DObjGetBoneIndex(ent, scr_const[tag]);
    internal T6Avoidance.Agent? TestAvoidAgent(int handle) => avoidance.Get(handle);
    internal bool TestAvoidEnabled => DvarBool("g_avoidEnabled");
    internal string TestScriptString(ushort s) => S(sl.SL_ConvertToString(s));

    // ===== t6mp 00536140: CMD_VEH_SetVehicleType (server 00624c30): setvehicletype(name) =====
    // VEH_GetDefFromName (00491af0 through 0066f490) of parameter 0; a def there: veh->defIndex (+0x2cc) and the entity's
    // s.un2 vehicle def index byte (+0x92) take the index.
    void CMD_VEH_SetVehicleType(scr_entref_t entref)
    {
        uint ent = ScriptVehicleOfEntref(entref);
        uint veh = VehicleOf(ent);
        int index = VehicleDefs.VEH_GetDefFromName(ParamString(0));
        if (index < 0)
            throw Trap(0x00536185, "setvehicletype: VEH_GetDefFromName answered no def (retail indexes bg_vehicleDefs[-1])");
        if (VehicleDefs.Def(index) == 0)
            return;
        mem.I16(veh + VH.defIndex) = (short)index;
        mem.U8(ent + GL.gentity_t.s + GL.entityState_s.un2 + 2) = (byte)index;
    }

    // ===== t6mp 005b73a0: CMD_VEH_GetModel (server 0061fe80): vehgetmodel() =====
    // The model name of the NitrousVehicle's collision model; a vehicle without one: "Incorrect usage of GetModelName()".
    void CMD_VEH_GetModel(scr_entref_t entref)
    {
        uint veh = VehicleOf(ScriptVehicleOfEntref(entref));
        if (mem.U32(veh + VH.nitrousVehicle) != 0)
            throw NitrousArm(0x005b73cf, "vehgetmodel");
        GscVm.Scr_Error(inst, "Incorrect usage of GetModelName()", false);
    }

    // ===== t6mp 006b50c0: the vehicle's "usable" switch (ent, usable) =====
    // spawnflags (+0x184) bit 1 and r.contents (+0x118) bit 0x200000 set or cleared together. A usable vehicle whose entry
    // point tags are all missing (boneIndex.entryPoints[0..4], vehicle_t +0x70c) enters at tag_origin (SV_DObjGetBoneIndex
    // 00678630 into entryPoints[0]); a missing driver seat tag (boneIndex.seats[0], +0x6e0) becomes tag_origin too.
    internal void G_MakeVehicleUsable(uint ent, bool usable)
    {
        if (usable)
        {
            mem.I32(ent + GE.spawnflags) |= 1;
            mem.I32(ent + GE.r_contents) |= 0x200000;
        }
        else
        {
            mem.I32(ent + GE.spawnflags) &= ~1;
            mem.I32(ent + GE.r_contents) &= ~0x200000;
        }
        if ((mem.I32(ent + GE.r_contents) & 0x200000) == 0)
            return;
        uint veh = VehicleOf(ent);
        uint entryPoints = veh + VH.boneIndex + VTG.entryPoints;
        bool any = mem.I32(entryPoints) >= 0 || mem.I32(entryPoints + 4) >= 0 || mem.I32(entryPoints + 8) >= 0 || mem.I32(entryPoints + 12) >= 0;
        if (mem.I32(entryPoints + 16) < 0 && !any)
            mem.I32(VehicleOf(ent) + VH.boneIndex + VTG.entryPoints) = SV_DObjGetBoneIndex(ent, scr_const["tag_origin"]);
        uint seat0 = VehicleOf(ent) + VH.boneIndex + VTG.seats;
        if (mem.I32(seat0) < 0)
            mem.I32(seat0) = SV_DObjGetBoneIndex(ent, scr_const["tag_origin"]);
    }

    // ===== t6mp 0059f180: CMD_VEH_SetVehicleLookAtText (server 006229f0): setvehiclelookattext(text [, localized]) =====
    // lookAtText0 (+0x4e0) = parameter 0 (a const string, Scr_SetString 0045c740); with a second parameter lookAtText1
    // (+0x4e2) = it, a localized string (Scr_GetConstIString 0056e160).
    void CMD_VEH_SetVehicleLookAtText(scr_entref_t entref)
    {
        uint veh = VehicleOf(ScriptVehicleOfEntref(entref));
        sl.Scr_SetString(ref mem.U16(veh + VH.lookAtText0), GscVm.Scr_GetConstString(inst, 0));
        if (GscVm.Scr_GetNumParam(inst) > 1)
            sl.Scr_SetString(ref mem.U16(veh + VH.lookAtText1), GscVm.Scr_GetConstIString(inst, 1));
    }

    // ===== t6mp 006fcb00: CMD_VEH_ReturnPlayerControl (server 00624f90): returnplayercontrol() =====
    // An owned vehicle (r.ownerNum) cancels its AI move (cancelaimove 005bb6a0 on the same entity); flags &= ~6.
    void CMD_VEH_ReturnPlayerControl(scr_entref_t entref)
    {
        uint ent = ScriptVehicleOfEntref(entref);
        if (mem.U16(ent + GE.r_ownerNum) != 0)
            CMD_VEH_CancelAIMove(entref);
        uint veh = VehicleOf(ent);
        if (veh != 0)
            mem.I32(veh + VH.flags) &= ~(VEH_FLAG_ON_PATH | VEH_FLAG_PATH_GOAL);
    }

    // ===== t6mp 00586040: CMD_VEH_SetViewClamp (server 00622780): setviewclamp(player [, right, left, top, bottom]) =====
    // The method does not look at its vehicle. Parameter 0 (Scr_GetEntity) without a client: nothing. Each arc is its
    // parameter when given, else the player's current goal, limited to 0..180 (a value of 0 or less is 0); the right
    // (link_viewClamp +0x14) and top (+0x10) goals are stored negated, the left (+0x2c) and bottom (+0x28) as they are.
    void CMD_VEH_SetViewClamp()
    {
        uint count = GscVm.Scr_GetNumParam(inst);
        uint player = Scr_GetEntity(0);
        uint client = mem.U32(player + GE.client);
        if (client == 0)
            return;
        uint clamp = LinkMember(client, GL.gclient_t.link_viewClamp);
        float right = count > 1 ? (float)GscVm.Scr_GetFloat(inst, 1) : mem.F32(clamp + ViewClampMinGoal1);
        mem.F32(clamp + ViewClampMinGoal1) = -ViewClampArc(right);
        float left = count > 2 ? (float)GscVm.Scr_GetFloat(inst, 2) : mem.F32(clamp + ViewClampMaxGoal1);
        mem.F32(clamp + ViewClampMaxGoal1) = ViewClampArc(left);
        float top = count > 3 ? (float)GscVm.Scr_GetFloat(inst, 3) : mem.F32(clamp + ViewClampMinGoal0);
        mem.F32(clamp + ViewClampMinGoal0) = -ViewClampArc(top);
        float bottom = count > 4 ? (float)GscVm.Scr_GetFloat(inst, 4) : mem.F32(clamp + ViewClampMaxGoal0);
        mem.F32(clamp + ViewClampMaxGoal0) = ViewClampArc(bottom);
    }

    /// <summary>t6mp 0058608b..005860c2: 180 when the arc is 180 or more, 0 when it is 0 or less, else the arc.</summary>
    static float ViewClampArc(float arc)
    {
        float upper = arc - 180.0f >= 0.0f ? 180.0f : arc;
        return -arc >= 0.0f ? 0.0f : upper;
    }

    // ===== t6mp 005890a0: CMD_VEH_ResetViewClamp (server 00622930): resetviewclamp(player) =====
    // A player parameter that is not in a seat of the vehicle (0062b0f0): "ResetViewClamp: Player not on vehicle."; else
    // the seat's view clamps (VEH_SetLinkAngleClamps 00571100 with the player's view angles, client +0x1f8, and phys.angles).
    void CMD_VEH_ResetViewClamp(scr_entref_t entref)
    {
        uint ent = ScriptVehicleOfEntref(entref);
        uint veh = VehicleOf(ent);
        uint def = VehDefOf(veh);
        uint player = Scr_GetEntity(0);
        uint client = mem.U32(player + GE.client);
        if (client == 0)
            return;
        int seat = VEH_GetSeatPlayerOccupies(ent, player);
        if (seat < 0)
            GscVm.Scr_Error(inst, "ResetViewClamp: Player not on vehicle.", false);
        VEH_SetLinkAngleClamps(def, player, seat, client + 0x1f8, veh + VehPhysAngles);          // 0058912f 00571100
    }

    // ===== t6mp 00571100: VEH_SetLinkAngleClamps(def, player, seat, viewAngles, vehicleAngles) (server 00611e50) =====
    // Resets link_viewClamp to [-180, 180] with zero blend times; gunner seats (1..4) zero view angles and clamp to the
    // gunner weapon's arcs; driver (seat 0) applies turretViewLimits when turretClampPlayerView is set; passengers
    // (seat >= 5) apply passengerViewLimits[seat - 5] and set link_useTagAnglesForViewAngles, then G_UpdateViewAngleClamp.
    void VEH_SetLinkAngleClamps(uint def, uint player, int seat, uint viewAngles, uint vehicleAngles)
    {
        var z = Database.Memory;
        uint client = mem.U32(player + GE.client);
        uint clamp = LinkMember(client, GL.gclient_t.link_viewClamp);
        mem.F32(clamp + ViewClampMinGoal0) = -180.0f;
        mem.F32(clamp + ViewClampMinGoal1) = -180.0f;
        mem.F32(clamp + ViewClampMaxGoal0) = 180.0f;
        mem.F32(clamp + ViewClampMaxGoal1) = 180.0f;
        LinkViewClampSnapToGoals(clamp);
        mem.F32(clamp + ViewClampAccel) = 0.0f;
        mem.F32(clamp + ViewClampDecel) = 0.0f;
        mem.F32(clamp + ViewClampTotal) = 0.0f;
        if ((uint)(seat - 1) < 4)
        {
            var weapDef = WeaponDefs.Def((uint)(z.U16(def + VD.gunnerWeaponIndex + (uint)(seat - 1) * 2) & 0xff));
            SetClientViewAngle(player, 0.0f, 0.0f, 0.0f);
            mem.F32(client + GL.playerState_s.viewAngleClampBase) = (weapDef.bottomArc - weapDef.topArc) * 0.5f;
            mem.F32(client + GL.playerState_s.viewAngleClampBase + 4) = (weapDef.leftArc - weapDef.rightArc) * 0.5f;
            mem.F32(client + GL.playerState_s.viewAngleClampRange) = (MathF.Abs(weapDef.topArc) + MathF.Abs(weapDef.bottomArc)) * 0.5f;
            mem.F32(client + GL.playerState_s.viewAngleClampRange + 4) = (MathF.Abs(weapDef.leftArc) + MathF.Abs(weapDef.rightArc)) * 0.5f;
            return;
        }
        if (seat == 0)
        {
            if (z.I32(def + VD.turretClampPlayerView) != 0)
            {
                uint lim = def + VD.turretViewLimits;
                mem.F32(clamp + ViewClampMaxGoal0) = z.F32(lim + 12);
                mem.F32(clamp + ViewClampMinGoal0) = -z.F32(lim + 8);
                mem.F32(clamp + ViewClampMaxGoal1) = z.F32(lim);
                mem.F32(clamp + ViewClampMinGoal1) = -z.F32(lim + 4);
            }
        }
        else
        {
            uint lim = def + VD.passengerViewLimits + (uint)(seat - 5) * 32;
            mem.F32(clamp + ViewClampMaxGoal0) = z.F32(lim + 12);
            mem.F32(clamp + ViewClampMinGoal0) = -z.F32(lim + 8);
            mem.F32(clamp + ViewClampMaxGoal1) = z.F32(lim);
            mem.F32(clamp + ViewClampMinGoal1) = -z.F32(lim + 4);
            mem.U8(LinkMember(client, GL.gclient_t.link_useTagAnglesForViewAngles)) = 1;
        }
        Span<float> center = [mem.F32(viewAngles), mem.F32(viewAngles + 4), mem.F32(viewAngles + 8)];
        G_UpdateViewAngleClamp(client, center);
    }

    // ===== t6mp 004154f0: CMD_VEH_SetVehicleAvoidance (server 00627170): setvehicleavoidance(enable [, radius [, priority]]) =====
    // On: flags |= 8 and, without an avoid handle (entity +0x174 == 0x61), one is allocated (Avoid_Allocate 00485480: the
    // entity's number and origin, radius = the widest horizontal extent of the phys bounds (0053a750), at least 15, time
    // horizon 2, the def's maxSpeed, stubborn). Off: flags &= ~8 and the handle is freed (0042ea20). A defined parameter 1
    // sets the agent's radius (0068ccf0), a parameter 2 its priority (005923d0).
    void CMD_VEH_SetVehicleAvoidance(scr_entref_t entref)
    {
        uint ent = ScriptVehicleOfEntref(entref);
        uint handleAddress = ent + (uint)GL.gentity_t.avoidHandle;
        if (GscVm.Scr_GetInt(inst, 0) != 0)
        {
            uint veh = VehicleOf(ent);
            uint def = VehDefOf(veh);
            mem.I32(VehicleOf(ent) + VH.flags) |= VEH_FLAG_AVOIDANCE;
            if (mem.U8(handleAddress) == T6Avoidance.Invalid)
            {
                float extent = VEH_GetPhysRadius(VehicleOf(ent) + VH.phys);
                float radius = 15.0 - (double)extent >= 0.0 ? 15.0f : extent;                    // 00415579..00415596
                var origin = new Vector3(mem.F32(ent + GE.r_currentOrigin), mem.F32(ent + GE.r_currentOrigin + 4), mem.F32(ent + GE.r_currentOrigin + 8));
                mem.U8(handleAddress) = AvoidAllocate(mem.I32(ent + GE.s_number), origin, radius, Database.Memory.F32(def + VD.maxSpeed), true);
            }
        }
        else
        {
            mem.I32(VehicleOf(ent) + VH.flags) &= ~VEH_FLAG_AVOIDANCE;
            byte handle = mem.U8(handleAddress);
            if (handle != T6Avoidance.Invalid)
            {
                avoidance.Free(handle);
                mem.U8(handleAddress) = T6Avoidance.Invalid;
            }
        }
        if (GscVm.Scr_GetNumParam(inst) > 1 && GscVm.Scr_GetType(inst, 1) != 0)
        {
            float radius = (float)GscVm.Scr_GetFloat(inst, 1);
            if (mem.U8(handleAddress) != T6Avoidance.Invalid && avoidance.Get(mem.U8(handleAddress)) is T6Avoidance.Agent agent)
                agent.Radius = radius;
        }
        if (GscVm.Scr_GetNumParam(inst) > 2)
        {
            int priority = GscVm.Scr_GetInt(inst, 2);
            if (mem.U8(handleAddress) != T6Avoidance.Invalid && avoidance.Get(mem.U8(handleAddress)) is T6Avoidance.Agent agent)
                agent.Priority = priority;
        }
    }

    // ===== t6mp 0053a750: the widest horizontal half extent of a vehicle_physic_t's bounds =====
    // max(max(|mins[0]|, |maxs[0]|), max(|mins[1]|, |maxs[1]|)) (mins +0x44, maxs +0x50).
    internal float VEH_GetPhysRadius(uint phys)
    {
        float minX = MathF.Abs(mem.F32(phys + GL.vehicle_physic_t.mins)), maxX = MathF.Abs(mem.F32(phys + GL.vehicle_physic_t.maxs));
        float x = maxX - minX >= 0.0f ? maxX : minX;
        float minY = MathF.Abs(mem.F32(phys + GL.vehicle_physic_t.mins + 4)), maxY = MathF.Abs(mem.F32(phys + GL.vehicle_physic_t.maxs + 4));
        float y = maxY - minY >= 0.0f ? maxY : minY;
        return x - y >= 0.0f ? x : y;
    }

    // ===== t6mp 00579fb0: CMD_VEH_MakeSentient (server 00627ee0): makesentient() =====
    // Sentient_Alloc (0057ae20); with a sentient: veh->sentient (+0x1260), its team the vehicle's (006f3850), and the sight
    // defaults: sight.fovDot (+0x1264) 0.574, fovDotBusy (+0x132c) 0.819, fMaxSightDistSqrd (+0x1268) 8192^2, latency
    // (+0x1330) 100.
    void CMD_VEH_MakeSentient(scr_entref_t entref)
    {
        uint ent = ScriptVehicleOfEntref(entref);
        uint veh = VehicleOf(ent);
        Sentient_Alloc(ent);
        uint sentient = mem.U32(ent + (uint)GL.gentity_t.sentient);
        if (sentient == 0)
            return;
        mem.U32(veh + VH.sentient) = sentient;
        SetSentientTeam(ent, mem.I32(veh + VH.team));
        mem.F32(veh + VehSightFovDot) = 0.574f;
        mem.F32(veh + VehSightFovDotBusy) = 0.819f;
        mem.F32(veh + VehSightMaxDistSqrd) = 67108864.0f;
        mem.I32(veh + VehSightLatency) = 100;
    }

    // vehicle_t.sight (ActorSight, +0x1264) members the vehicle code names (t6mp 00579fb0, 004b1d60; the script fields
    // vehfovcosine 0x1264, vehmaxsightdistsqrd 0x1268, vehfovcosinebusy 0x132c, vehsightlatency 0x1330).
    const uint VehSightFovDot = 0x1264, VehSightMaxDistSqrd = 0x1268, VehSightFovDotBusy = 0x132c, VehSightLatency = 0x1330;

    void CMD_VEH_Threat(scr_entref_t entref, uint callee, string name)
    {
        ScriptVehicleOfEntref(entref);
        throw Trap(callee, $"{name}: the sentient vehicle's sight / enemy code (Vehicle\\vehicle_threat.cpp, Sentient_SetEnemy) is not ported");
    }

    // ===== t6mp 00600b80: CMD_VEH_GetWheelSurface (server 00622340): getwheelsurface(wheel) =====
    // Only a four wheel (def type 0), motorcycle (1) or tank (2): else "Vehicle type [%s] has no wheels\n"; the wheel is
    // front_left .. middle_right (0..5), another name the parameter error "Valid wheel names are: [...]\n"; a four wheel
    // vehicle has no middle wheels ("Vehicle has no middle wheels\n"); the name of phys.wheelSurfType[wheel] (+0x274,
    // Com_SurfaceTypeToName 0064e8f0), "none" for 0.
    void CMD_VEH_GetWheelSurface(scr_entref_t entref)
    {
        uint veh = VehicleOf(ScriptVehicleOfEntref(entref));
        var z = Database.Memory;
        uint def = VehDefOf(veh);
        uint wheelName = GscVm.Scr_GetConstString(inst, 0);
        ushort type = z.U16(def + VD.type);
        if (type != 2 && type != 0 && type != 1)
            GscVm.Scr_Error(inst, $"Vehicle type [{z.CString(z.U32(def + VD.name))}] has no wheels\n", false);
        int wheel = 0;
        if (wheelName == scr_const["front_left"])
            wheel = 0;
        else if (wheelName == scr_const["front_right"])
            wheel = 1;
        else if (wheelName == scr_const["back_left"])
            wheel = 2;
        else if (wheelName == scr_const["back_right"])
            wheel = 3;
        else if (wheelName == scr_const["middle_left"])
            wheel = 4;
        else if (wheelName == scr_const["middle_right"])
            wheel = 5;
        else
            GscVm.Scr_ParamError(inst, 0, "Valid wheel names are: [front_left, front_right, back_left, back_right, middle_left, middle_right]\n");
        if (z.U16(def + VD.type) == 0 && wheel > 3)
            GscVm.Scr_ParamError(inst, 0, "Vehicle has no middle wheels\n");
        int surface = mem.I32(veh + VehPhysWheelSurfType + (uint)wheel * 4);
        GscVm.Scr_AddString(inst, B(surface != 0 ? SurfaceTypeName(surface) : "none"));
    }

    // ---- seats ----

    // ===== t6mp 00571020: VEH_IsSeatPresent(ent, seat, def) (server 00603c00) =====
    // def NULL: the def of the entity's vehicle. The driver seat (0) exists on a drivable (+0xb4) or remote controlled (+8)
    // vehicle; a gunner seat (1 .. numberOfGunners, +0xbc) unless it is the driver controlled gun position (+0xec) + 1; a
    // passenger seat (5 ..) below numberOfSeats (+0xb8) - isDrivable - numberOfGunners + 5.
    internal bool VEH_IsSeatPresent(uint ent, int seat, uint def)
    {
        if (def == 0)
            def = VehDefOf(VehicleOf(ent));
        var z = Database.Memory;
        if (seat < 1)
            return z.I32(def + VD.isDrivable) != 0 || z.I32(def + VD.remoteControl) != 0;
        int gunners = z.I32(def + VD.numberOfGunners);
        if (seat < gunners + 1)
            return z.I32(def + VD.driverControlledGunPos) + 1 != seat;
        return seat >= 5 && seat < z.I32(def + VD.numberOfSeats) - z.I32(def + VD.isDrivable) - gunners + 5;
    }

    // ===== t6mp 00674090: the seat occupant of a vehicle ENTITY (ent, seat) (server 00603cb0) =====
    internal uint VEH_GetSeatOccupantEntityOfEnt(uint ent, int seat)
    {
        uint veh = VehicleOf(ent);
        return veh == 0 ? 0 : VEH_GetSeatOccupantEntity(veh, seat);
    }

    // ===== t6mp 0062b0f0: VEH_GetSeatPlayerOccupies(vehicleEnt, player) (server 006150b0) =====
    // The first present seat whose occupant number is the player's s.number; -1 when the entity is no vehicle or the
    // player is in no seat.
    internal int VEH_GetSeatPlayerOccupies(uint ent, uint player)
    {
        uint veh = VehicleOf(ent);
        if (veh == 0)
            return -1;
        for (int seat = 0; seat < VehicleSeatCount; ++seat)
        {
            if (!VEH_IsSeatPresent(ent, seat, VehDefOf(VehicleOf(ent))))
                continue;
            if (mem.I32(veh + VH.seats + (uint)seat * 4) == mem.I32(player + GE.s_number))
                return seat;
        }
        return -1;
    }

    // ===== t6mp 004b0af0: VEH_IsOccupied(ent) (server 00603d10) =====
    // Any present seat that is not empty (a script-occupied seat counts).
    internal bool VEH_IsOccupied(uint ent)
    {
        if (VehicleOf(ent) == 0)
            return false;
        for (int seat = 0; seat < VehicleSeatCount; ++seat)
        {
            if (!VEH_IsSeatPresent(ent, seat, VehDefOf(VehicleOf(ent))))
                continue;
            uint veh = VehicleOf(ent);
            if (veh == 0)
                continue;
            if (mem.I32(veh + VH.seats + (uint)seat * 4) != T6GameMemory.ENTITYNUM_NONE)
                return true;
        }
        return false;
    }

    // ===== t6mp 005f8f00: VEH_GetSeat(ent, seat) =====
    // The address of the seat; an entity that is no vehicle is the object error "VEH_GetSeat(): Entity not a vehicle".
    uint VEH_GetSeat(uint ent, int seat)
    {
        uint veh = VehicleOf(ent);
        if (veh == 0)
        {
            GscVm.Scr_ObjectError(inst, "VEH_GetSeat(): Entity not a vehicle");
            return 0;
        }
        return veh + VH.seats + (uint)(seat * 4);
    }

    // ===== t6mp 007056e0: CMD_VEH_GetOccupants (server 00625f10): getvehoccupants() =====
    void CMD_VEH_GetOccupants(scr_entref_t entref)
    {
        uint ent = ScriptVehicleOfEntref(entref);
        GscVm.Scr_MakeArray(inst);
        for (int seat = 0; seat < VehicleSeatCount; ++seat)
        {
            uint occupant = VEH_GetSeatOccupantEntityOfEnt(ent, seat);
            if (occupant == 0)
                continue;
            Scr_AddEntity(occupant);
            GscVm.Scr_AddArray(inst);
        }
    }

    // ===== t6mp 00569270: CMD_VEH_SetSeatOccupied (server 00626110): setseatoccupied(seat [, occupied]) =====
    // No such seat: "Invalid seat specified for vehicle in SetSeatOccupied."; occupying (the default) a seat that is not
    // empty: "SetSeatOccupied already has an occupant so you can't call set occupied.", else 0x3fe; releasing a seat the
    // script does not hold: "SetSeatOccupied is either occupied by a player or not set occupied by the script.", else 0x3ff.
    void CMD_VEH_SetSeatOccupied(scr_entref_t entref)
    {
        uint ent = ScriptVehicleOfEntref(entref);
        int seatIndex = GscVm.Scr_GetInt(inst, 0);
        int occupied = 1;
        if (GscVm.Scr_GetNumParam(inst) > 1)
            occupied = GscVm.Scr_GetInt(inst, 1);
        uint seat = VEH_GetSeat(ent, seatIndex);
        if (seat == 0)
            GscVm.Scr_Error(inst, "Invalid seat specified for vehicle in SetSeatOccupied.", false);
        if (occupied != 0)
        {
            if (mem.I32(seat) != T6GameMemory.ENTITYNUM_NONE)
                GscVm.Scr_Error(inst, "SetSeatOccupied already has an occupant so you can't call set occupied.", false);
            mem.I32(seat) = VehicleSeatScript;
            return;
        }
        if (mem.I32(seat) != VehicleSeatScript)
        {
            GscVm.Scr_Error(inst, "SetSeatOccupied is either occupied by a player or not set occupied by the script.", false);
            return;
        }
        mem.I32(seat) = T6GameMemory.ENTITYNUM_NONE;
    }

    // ---- helicopter height lock ----

    // ===== t6mp 0083c9c0: CMD_Heli_GetHeliHeightLockHeight (server 005ba540): getheliheightlockheight(origin) =====
    // The height of the heli height mesh over the point (CM_GetHeliHeight 0046ccd0 with radius 200, then 3000); the point's
    // own height when neither finds one. The method does not look at its entity.
    void CMD_Heli_GetHeliHeightLockHeight()
    {
        Span<float> origin = stackalloc float[3];
        GscVm.Scr_GetVector(inst, 0, origin);
        float height = origin[2];
        if (!CM_GetHeliHeight(origin, 200.0f, ref height, false))
            CM_GetHeliHeight(origin, 3000.0f, ref height, false);
        GscVm.Scr_AddFloat(inst, height);
    }

    // ===== t6mp 0083c850 / 00858d70: isinsideheliheightlock() / isinsideheightlock() (server 005ba390) =====
    // The first enabled height lock patch whose bounds (its origin + its brush model's bounds, CM_ModelBounds 00677210)
    // hold the entity's r.currentOrigin in x and y. The helicopter method pushes the distance to the nearest of the four
    // edges as an integer (cvttss2si), the entity method 1; outside every patch both push 0.
    void CMD_Heli_IsInsideHeliHeightLock(uint ent, bool distance)
    {
        Span<float> mins = stackalloc float[3], maxs = stackalloc float[3];
        float x = mem.F32(ent + GE.r_currentOrigin), y = mem.F32(ent + GE.r_currentOrigin + 4);
        int count = HeliHeightLock_Count();
        for (int i = 0; i < count; ++i)
        {
            if (!HeliHeightLock_Enabled(i))
                continue;
            HeliHeightLock_Bounds(i, mins, maxs);
            if (x < mins[0] || maxs[0] < x || y < mins[1] || !(maxs[1] >= y))
                continue;
            if (!distance)
            {
                GscVm.Scr_AddInt(inst, 1);
                return;
            }
            float nearest = x - mins[0];
            float other = maxs[0] - x;
            if (!(other - nearest >= 0.0f))
                nearest = other;
            other = y - mins[1];
            if (!(other - nearest >= 0.0f))
                nearest = other;
            other = maxs[1] - y;
            if (!(other - nearest >= 0.0f))
                nearest = other;
            GscVm.Scr_AddInt(inst, T6GrenadeMath.Cvttss2si(nearest));
            return;
        }
        GscVm.Scr_AddInt(inst, 0);
    }

    // ===== t6mp 006bbe80: GScr_SetHeliHeightPatchEnabled (server 0061f9d0): setheliheightpatchenabled(targetname, enabled) =====
    // Every height lock patch of that targetname takes the enabled value.
    void GScr_SetHeliHeightPatchEnabled()
    {
        uint name = GscVm.Scr_GetConstString(inst, 0);
        int enabled = GscVm.Scr_GetInt(inst, 1);
        int count = HeliHeightLock_Count();
        for (int i = 0; i < count; ++i)
        {
            if (HeliHeightLock_Name(i) == name)
                HeliHeightLock_SetEnabled(i, enabled);
        }
    }
}
