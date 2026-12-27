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
// The callees Scr_Vehicle_Think (GVehicleThink.cs) runs on every think after the motion that are not aim or weapons:
// the move trace of a goal-driven vehicle, the turret state decay and the steering angle. The turret / gunner aim is
// GVehicleAim.cs; the driver and gunner weapons, the body jolt and the rotor arms are GVehicleWeapons.cs.
// ============================================================================

internal sealed partial class T6ServerGame
{
    // ===== t6mp 0085df20: VEH_MoveTrace(ent in edi) (server 00608600) =====
    // While the script system runs, a vehicle that moved this think traces its entity box (grown in z to its larger
    // horizontal extent when flatter) from the previous origin to the origin against 0x2081; a hit on the world notifies
    // "script_vehicle_collision" with the hit normal.
    void VEH_MoveTrace(uint ent)
    {
        if (!Scr_IsSystemActive())
            return;
        uint phys = mem.U32(ent + (uint)GL.gentity_t.vehicle) + VH.phys;
        float ox = mem.F32(phys + VP.origin), oy = mem.F32(phys + VP.origin + 4), oz = mem.F32(phys + VP.origin + 8);
        float px = mem.F32(phys + VP.prevOrigin), py = mem.F32(phys + VP.prevOrigin + 4), pz = mem.F32(phys + VP.prevOrigin + 8);
        float dx = ox - px, dy = oy - py, dz = oz - pz;
        if (dy * dy + dx * dx + dz * dz == 0.0f)
            return;
        var mins = new Vector3(mem.F32(ent + GE.r_mins), mem.F32(ent + GE.r_mins + 4), mem.F32(ent + GE.r_mins + 8));
        var maxs = new Vector3(mem.F32(ent + GE.r_maxs), mem.F32(ent + GE.r_maxs + 4), mem.F32(ent + GE.r_maxs + 8));
        float ex = maxs.X - mins.X, ey = maxs.Y - mins.Y, ez = maxs.Z - mins.Z;
        float width = ex >= ey ? ex : ey;
        if (width > ez)
            maxs.Z = width - ez + maxs.Z;
        T6Trace trace = GTraceWorld.HandlerTrace(new(px, py, pz), mins, maxs, new(ox, oy, oz), mem.I32(ent + GE.s_number), 0x2081);   // 0085e04c 0057cc20
        if (!(1.0f > trace.Fraction) || VehTraceEntityHitId(trace) != 0x3fe)                    // 0085e068 004ac3d0
            return;
        Span<float> normal = [trace.Normal.X, trace.Normal.Y, trace.Normal.Z];
        GscVm.Scr_AddVector(inst, normal);                                                      // 0085e081 0052c450
        VehNotify(ent, "script_vehicle_collision", 1);                                          // 0085e091 00415b40
    }

    /// <summary>The turret state of a turret that is not aiming steps down: 2 -> 1 -> 0 (t6mp 0085f916, 0085f9ae).</summary>
    void VehTurretStateDecay(uint turret)
    {
        ref int state = ref mem.I32(turret + VTU.turretState);
        if (state == 2)
            state = 1;
        else if (state == 1)
            state = 0;
    }

    // ===== t6mp 008603b0: VEH_UpdateSteering(ent in edi) (server 0060afc0) =====
    // s.lerp.u.vehicle.steerYaw: 0 for every def but the four-wheel type; else the yaw change of this think times 10
    // (-10 when the velocity points backwards), clamped to +-45 degrees, as a fraction of 45.
    void VEH_UpdateSteering(uint ent)
    {
        uint veh = mem.U32(ent + (uint)GL.gentity_t.vehicle);
        if (VehDefType(VehDefOf(veh)) != VEH_TYPE_WHEELS_4)
        {
            mem.F32(ent + VehLerp) = 0.0f;
            return;
        }
        uint phys = veh + VH.phys;
        float vx = mem.F32(phys + VP.vel), vy = mem.F32(phys + VP.vel + 4), vz = mem.F32(phys + VP.vel + 8);
        bool reversing = false;
        if (vx * vx + vy * vy + vz * vz != 0.0f)
        {
            Span<float> angles = [mem.F32(phys + VP.angles), mem.F32(phys + VP.angles + 4), mem.F32(phys + VP.angles + 8)];
            Span<float> axis = stackalloc float[9];
            GscBuiltinsCommon.AnglesToAxis(angles, axis);                                       // 00860428 0056bdc0 (AngleVectors: forward only)
            reversing = 0.0f > vy * axis[1] + vx * axis[0] + vz * axis[2];
        }
        float turn = VehAngleNormalize180(mem.F32(phys + VP.angles + 4) - mem.F32(phys + VP.prevAngles + 4));
        float scaled = (reversing ? -10.0f : 10.0f) * turn;
        float steer = scaled - 45.0f >= 0.0f ? 45.0f : scaled;
        if (-45.0f - scaled >= 0.0f)
            steer = -45.0f;
        mem.F32(ent + VehLerp) = steer * 0.022222223f;
    }
}
