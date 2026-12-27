namespace T6.Game;

// ============================================================================
// The callees of the vehicle think that other parts of lane L5 own (Docs/T6VehiclePort.md): each is a loud trap under its
// retail name until its port lands, with the signature the think (GVehicleThink.cs, GVehicleSpawn.cs) calls. A suite may
// install VehiclePendingTestHook to run the think's own code over them (it receives the t6mp address of the callee).
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>TEST SEAM: when set, a pending callee calls it with its t6mp address and the entity instead of trapping.</summary>
    internal Action<uint, uint>? VehiclePendingTestHook { get; set; }

    void VehPending(uint address, uint ent, string name)
    {
        if (VehiclePendingTestHook is { } hook)
        {
            hook(address, ent);
            return;
        }
        throw Trap(address, $"{name} is not ported (vehicle entity {(ent == 0 ? -1 : mem.I32(ent + GE.s_number))})");
    }

    // ---- the motion models ----
    void VEH_UpdateClientPlane(uint ent) { if (VehiclePendingTestHook is { } hook) { hook(0x005e5000, ent); return; } VEH_UpdateClientPlaneImpl(ent); }
    void VEH_UpdateClientChopper(uint ent) { if (VehiclePendingTestHook is { } hook) { hook(0x0048ca20, ent); return; } VEH_UpdateClientChopperImpl(ent); }
    void VEH_UpdateClient(uint ent) { if (VehiclePendingTestHook is { } hook) { hook(0x00863eb0, ent); return; } VEH_UpdateClientImpl(ent); }


    // ---- sentient vehicles ----
    void Vehicle_UpdateSight(uint veh) { if (VehiclePendingTestHook is { } hook) { hook(0x005e7290, 0); return; } Vehicle_UpdateSightImpl(veh); }
    void Vehicle_UpdateThreat(uint veh) { if (VehiclePendingTestHook is { } hook) { hook(0x006261b0, 0); return; } Vehicle_UpdateThreatImpl(veh); }

    // ---- players in vehicles ----
    /// <summary>t6mp 00563d20: VEH_UnlinkPlayer(player, remoteControlled, error_msg).</summary>
    void VEH_UnlinkPlayer(uint player, bool remoteControlled, string? errorMsg)
    {
        if (VehiclePendingTestHook is { } hook) { hook(0x00563d20, player); return; }
        VEH_UnlinkPlayerImpl(player, remoteControlled, errorMsg);
    }
}
