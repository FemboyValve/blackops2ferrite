using System.Numerics;
using T6.Content.Gsc;
using VH = T6.Game.GL.vehicle_t;

namespace T6.Game;

// ============================================================================
// Script method `launchvehicle` (t6mp 0x005394f0 / dedicated server 0x005e6700,
// GScr_VehicleLaunch in Game/Server/src/GameServer/g_scr_main_mp_part02.cpp).
//
// Called by `_rcbomb.gsc:jumpwaiter` and `_ai_tank.gsc:tank_fire_watch /
// tank_rocket_think / tank_rocket_watch`:
//   vehicle launchvehicle( <impulse>, [hitOffset], [isRelative] )
//
// Retail spawns an EV_VEHICLE_LAUNCH (0x5c, eType 0x71) temp entity carrying
// the integer-truncated impulse in s.pos.trBase, the target vehicle entity
// number in s.otherEntityNum, the optional relative flag in s.eventParm, and
// the hit offset (converted to vehicle-relative world space when eventParm == 0)
// in s.pos.trDelta. On the server we also apply the impulse directly to the
// Nitrous vehicle simulation (matching client CG_PhysLaunch -> Phys_ObjAddForce).
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>Event id for EV_VEHICLE_LAUNCH (eType = ET_EVENTS + 0x5c = 0x71).</summary>
    const int EV_VEHICLE_LAUNCH = 0x5c;

    /// <summary>Test seam: the most recent temp entity allocated by <see cref="GScr_VehicleLaunch"/>.</summary>
    internal uint LastVehicleLaunchTempEntity { get; private set; }

    /// <summary>Registers the `launchvehicle` vehicle entity method (t6mp 0x005394f0).</summary>
    internal void RegisterVehicleLaunchBuiltins()
    {
        Method(0x005394f0, (g, e) => g.GScr_VehicleLaunch(e));                                  // launchvehicle (server 005e6700)
    }

    // ===== t6mp 005394f0 / server 005e6700: GScr_VehicleLaunch(entref) =====
    // Prologue: class 0 -> g_entities[entnum], else script error "not an entity".
    // No-op when the entity is not a Nitrous vehicle (vehicle == 0 or nitrousVehicle == 0).
    // Param 0: impulse vector.
    // Param 1 (optional): contact / offset vector.
    // Param 2 (optional): relative flag (int, masked to 16 bits in s.eventParm).
    internal void GScr_VehicleLaunch(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        uint veh = mem.U32(ent + (uint)GL.gentity_t.vehicle);
        if (veh == 0 || mem.U32(veh + VH.nitrousVehicle) == 0)
            return;

        Span<float> impulse = stackalloc float[3];
        GscVm.Scr_GetVector(inst, 0, impulse);

        uint te = G_TempEntity(impulse, EV_VEHICLE_LAUNCH);
        LastVehicleLaunchTempEntity = te;
        mem.U16(te + (uint)(GL.gentity_t.s + GL.entityState_s.otherEntityNum)) = (ushort)mem.I32(ent + GE.s_number);

        uint eventParm = 0;
        uint numParams = GscVm.Scr_GetNumParam(inst);
        if (numParams > 2)
            eventParm = (uint)GscVm.Scr_GetInt(inst, 2) & 0xffffu;
        mem.U32(te + (uint)(GL.gentity_t.s + GL.entityState_s.eventParm)) = eventParm;

        uint trDelta = te + GE.s_pos + (uint)GL.trajectory_t.trDelta;
        Vector3 hitOffset = Vector3.Zero;
        if (numParams < 2)
        {
            mem.F32(trDelta) = 0.0f;
            mem.F32(trDelta + 4) = 0.0f;
            mem.F32(trDelta + 8) = 0.0f;
        }
        else
        {
            Span<float> offset = stackalloc float[3];
            GscVm.Scr_GetVector(inst, 1, offset);
            if (eventParm == 0)
            {
                offset[0] -= mem.F32(ent + GE.r_currentOrigin);
                offset[1] -= mem.F32(ent + GE.r_currentOrigin + 4);
                offset[2] -= mem.F32(ent + GE.r_currentOrigin + 8);
            }
            mem.F32(trDelta) = offset[0];
            mem.F32(trDelta + 4) = offset[1];
            mem.F32(trDelta + 8) = offset[2];
            hitOffset = new Vector3(offset[0], offset[1], offset[2]);
        }

        // Apply directly to the server's Nitrous rigid-body vehicle state (matches CG_PhysLaunch -> Phys_ObjAddForce).
        NitrousApplyImpulse(ent, new Vector3(impulse[0], impulse[1], impulse[2]), hitOffset, eventParm != 0);
    }
}
