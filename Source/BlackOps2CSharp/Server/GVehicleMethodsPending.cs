namespace T6.Game;

// ============================================================================
// Callees of the vehicle script methods (GVehicleMethods*.cs, GVehicleFields.cs) that belong to other parts of the
// vehicle port (Docs/T6VehiclePort.md): loud traps under their retail names and signatures until those parts land. The
// part that ports one deletes its stub here.
// ============================================================================

internal sealed partial class T6ServerGame
{
    // ---- the heli height mesh and the height lock patches (g_helicopter.cpp / bg_helicopter.cpp; G_SpawnHeliHeightLock) ----







    // ---- vehicle paths (g_vehicle_path.cpp) ----

    /// <summary>VP_FindCustomPath(start, goal, vpp) (t6mp 005d84b0; server 0061aa80): a custom path into the path position.</summary>
    bool VP_FindCustomPath(ReadOnlySpan<float> start, ReadOnlySpan<float> goal, uint vpp) =>
        throw Trap(0x005d84b0, "VP_FindCustomPath: the vehicle custom paths are not ported");

    /// <summary>VP_FindAIPath(start, goal, vpp, ent, aircraft, radius, height) (t6mp 00615ea0; server 0061a880): an AI
    /// pathnode path into the path position.</summary>
    bool VP_FindAIPath(ReadOnlySpan<float> start, ReadOnlySpan<float> goal, uint vpp, uint ent, bool aircraft, float radius, float height) =>
        throw Trap(0x00615ea0, "VP_FindAIPath: the vehicle AI paths are not ported");
}
