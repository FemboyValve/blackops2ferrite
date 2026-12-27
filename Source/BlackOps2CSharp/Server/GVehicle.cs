using T6.Content.Gsc;
using VD = T6.Content.Loader.L.VehicleDef;

namespace T6.Game;

// ============================================================================
// The server game's vehicle definition seam (Docs/T6VehicleDefs.md): the registry of GVehicleDefs.cs hosted by the
// server game, the vehicle builtins of the precache / level-load phase, and the G_InitGame reset. Vehicle entities,
// spawnvehicle, the vehicle physics and the vehicle script methods are not ported (they trap at their entry points).
// ============================================================================

internal sealed partial class T6ServerGame
{
    T6VehicleDefs? vehicleDefs_;

    /// <summary>bg_vehicleDefs / bg_numVehicleDefs (t6mp 0326abe8 / 0326abe0).</summary>
    public T6VehicleDefs VehicleDefs => vehicleDefs_ ??= new T6VehicleDefs(Database, new VehicleDefsHost(this));

    sealed class VehicleDefsHost(T6ServerGame game) : IT6VehicleDefsHost
    {
        public bool LevelInitializing => game.level_initializing != 0;
        public uint G_GetWeaponForFullName(string? name) => name == null ? 0 : game.G_GetWeaponForFullName(name);
        public void SV_SetConfigstring(int index, string name) => game.SV_SetConfigstring(index, name);
        public Exception Trap(uint t6mpAddress, string what) => T6ServerGame.Trap(t6mpAddress, what);
        public Exception ComError(string text) => T6ServerGame.Com_Error(1, text);
    }

    // ---- the vehicle builtins ----

    void RegisterVehicleBuiltins()
    {
        RegisterVehicleQueryBuiltins();                                                    // GVehicleBuiltins.cs
        RegisterPlaneBuiltins();                                                           // GPlane.cs
        RegisterVehicleEntityBuiltins();                                                   // GVehicleSpawn.cs
        RegisterVehicleMethods();                                                          // GVehicleMethods.cs
        RegisterVehicleWeaponMethods();                                                    // GVehicleWeaponMethods.cs
        RegisterVehicleDamageMethods();                                                    // GVehicleDamage.cs
        RegisterTurretBuiltins();                                                          // GTurret.cs
        // t6mp00825830/server005846c0 PlayerCmd_GetVehicleOccupied. Occupancy is
        // playerState.eFlags+ownerNum, not whether the owner has a vehicle pointer.
        Method(0x00825830, (g, entref) =>
        {
            uint ent = g.PlayerOfEntref(entref), client = g.mem.U32(ent + GE.client);
            if ((g.mem.U32(client + GL.playerState_s.eFlags) & 0x4000) == 0)
                return; // Native pushes nothing: the script result is undefined.
            ushort owner = g.mem.U16(ent + GE.r_ownerNum);
            if (owner == 0)
            {
                string name = g.CStr(client + (uint)(GC.sess_cs + GL.clientState_s.name), 32);
                GscVm.Scr_Error(g.inst, $"Player {name} is attached to a vehicle but has no owner", false);
                return;
            }
            g.Scr_AddEntity(T6GameMemory.Ent(owner - 1));
        });
        // 00592300 precachevehicle(name) (server GScr_PrecacheVehicle): the name (Scr_GetString, parameter 0); outside the
        // level script's load the script error "precacheVehicle must be called before any wait statements in the level
        // script\n"; VEH_GetDefFromName (00491af0); a negative index is the script error "Cannot find vehicle info for
        // [%s]\n"; then the def's turretWeapon (+0x16c) is resolved with BG_GetWeaponForFullName(name,
        // G_GetWeaponForName_Internal) (006f80f0), which registers that weapon (the result is unused).
        Fn(0x00592300, g =>
        {
            string name = g.ParamString(0);
            g.PrecacheAllowed("precacheVehicle", "the level script");
            int index = g.VehicleDefs.VEH_GetDefFromName(name);
            if (index < 0)
                GscVm.Scr_Error(g.inst, $"Cannot find vehicle info for [{name}]\n", false);
            var z = g.Database.Memory;
            uint turretWeapon = z.U32(g.VehicleDefs.Def(index) + VD.turretWeapon);
            if (turretWeapon != 0)
                g.G_GetWeaponForFullName(z.CString(turretWeapon));
        });
    }
}
