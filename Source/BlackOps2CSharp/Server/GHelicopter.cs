using System.Numerics;
using T6.Content.Gsc;
using VD = T6.Content.Loader.L.VehicleDef;
using VH = T6.Game.GL.vehicle_t;
using VP = T6.Game.GL.vehicle_physic_t;
using VT = T6.Game.GL.VehicleTags;

namespace T6.Game;

// ============================================================================
// Helicopters (Docs/T6VehiclePort.md, group 3). An MP helicopter is a script vehicle (vehicle_t, handlers 0x19 / 0x1a)
// with eType 0xc whose def is forced to the helicopter type: spawnhelicopter, G_SpawnHelicopter, its first-think setup
// and freehelicopter. Transcribed from the t6mp bodies; the dedicated server's g_scr_helicopter.cpp names them. The
// table's own helicopter handler (0x1c: think 006d1d10, pain 005d3ea0, die 0050d460, controller 006fb770) is assigned
// by nothing.
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>The team / owner index of a helicopter without an owner (t6mp 0041e9d1: mov ecx, 0x120: client 18, team 0).</summary>
    const ushort HelicopterNoOwnerFaction = 0x120;

    // ===== t6mp 008487e0: GScr_SpawnHelicopter(owner, origin, angles, vehicledef, model) (server 005cef70) =====
    // A static vehicle entity (00645db0) of class script_vehicle at the origin and angles, made a helicopter of that def
    // and model; the entity is pushed.
    void GScr_SpawnHelicopter()
    {
        uint owner = SpawnScrGetEntity(0);                                                      // 008487e9 00443170
        Span<float> origin = stackalloc float[3], angles = stackalloc float[3];
        GscVm.Scr_GetVector(inst, 1, origin);
        GscVm.Scr_GetVector(inst, 2, angles);
        string vehicledef = ParamString(3);                                                     // 00848810 0054e990
        string model = ParamString(4);
        uint ent = G_SpawnVehicleEntity();                                                      // 00848822 00645db0
        sl.Scr_SetString(ref mem.U16(ent + GE.classname), scr_const["script_vehicle"]);
        for (uint i = 0; i < 3; ++i)
        {
            mem.F32(ent + GE.r_currentOrigin + i * 4) = origin[(int)i];
            mem.F32(ent + GE.r_currentAngles + i * 4) = angles[(int)i];
        }
        G_SpawnHelicopter(ent, owner, vehicledef, model);                                       // 00848895 0041e8f0
        Scr_AddEntity(ent);
    }

    // ===== t6mp 0041e8f0: G_SpawnHelicopter(ent, owner, vehicledef, model) (server 005ba720) =====
    internal void G_SpawnHelicopter(uint ent, uint owner, string vehicledef, string model)
    {
        G_SetModel(ent, model);                                                                 // 0041e8fb 004a8b40
        G_SpawnVehicle(ent, vehicledef, 1);                                                     // 0041e908 004b19d0
        uint veh = mem.U32(ent + (uint)GL.gentity_t.vehicle);
        mem.I32(ent + GE.clipmask) = 0x2800491;
        mem.I16(ent + GE.s_eType) = ET_HELICOPTER;
        // 0041e931: the def itself becomes a helicopter def (the short at def + 4 of the shared registry struct).
        ZoneW16(VehDefOf(veh) + VD.type, VEH_TYPE_HELICOPTER);
        mem.I32(veh + VH.targetEnt) = 0x3ff;
        for (uint i = 0; i < 3; ++i)
        {
            mem.F32(veh + VH.phys + VP.mins + i * 4) = -50.0f;                                  // 00c4ae04
            mem.F32(veh + VH.phys + VP.maxs + i * 4) = 50.0f;                                   // 00c31160
        }
        // 0041e98a: s.lerp.faction: the owner's client index << 4 | his team; no owning client: 0x120.
        uint client = owner == 0 ? 0 : mem.U32(owner + GE.client);
        mem.U16(ent + GE.s_lerp + GL.LerpEntityState.faction) = client != 0
            ? (ushort)((T6GameMemory.ClientNum(client) << 4) | (ushort)mem.I32(client + (uint)(GC.sess_cs + GL.clientState_s.team)))
            : HelicopterNoOwnerFaction;
        mem.U8(ent + GE.handler) = VehicleInitHandler;
        mem.U8(ent + GE.r_svFlags) |= 0x10;
        mem.I32(ent + GE.nextthink) = level_time + 50;
        mem.U16(ent + GE.s_lerp + GL.LerpEntityState.useCount) = (ushort)mem.I32(ent + GE.useCount);   // 0041e9ff
        Heli_InitFirstThink(ent);                                                               // 0041ea03 0083ca40
    }

    // ===== t6mp 0083ca40: Heli_InitFirstThink(ent) (server 005ba660) =====
    // The world height of each wheel bone the model has; the entity takes the physics pose, which is also the previous
    // pose; health 99999; the first think (handler 0x19) in 50 ms.
    void Heli_InitFirstThink(uint ent)
    {
        uint veh = mem.U32(ent + (uint)GL.gentity_t.vehicle);
        uint phys = veh + VH.phys;
        for (uint i = 0; i < 6; ++i)
        {
            int bone = mem.I32(veh + VH.boneIndex + VT.wheel + i * 4);
            if (bone < 0)
                continue;
            G_DObjGetWorldBoneIndexPos(ent, bone, out Vector3 pos);                             // 0083ca8d 00693470
            mem.F32(phys + VP.wheelZPos + i * 4) = pos.Z;
        }
        VEH_SetPositionFromPhys(ent);                                                           // 0083cab6 005536c0
        VehCopyPrevPose(phys);
        mem.I32(ent + GE.health) = 99999;
        mem.U8(ent + GE.handler) = VehicleInitHandler;
        mem.I32(ent + GE.nextthink) = level_time + 50;
    }

    // ===== t6mp 0083c7f0: CMD_Heli_FreeHelicopter (the freehelicopter method; server 005ba240) =====
    // G_FreeVehicle of the script vehicle (00558d70); the entity itself is left to the script (delete).
    void CMD_Heli_FreeHelicopter(scr_entref_t entref) => G_FreeVehicle(ScriptVehicleOfEntref(entref));
}
