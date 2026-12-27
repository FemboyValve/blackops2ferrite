namespace T6.Game;

// The weapon half of the pmove host (lane G5a): the PmoveSingle hooks that run the shared weapon state machine
// (T6PmWeapon) and the weapon predicates PmoveSingle asks of the playerState. A host without a weapon state machine
// (Weapons == null: the headless movement probes, a client before its weapon definitions load) keeps the old behaviour of
// those hooks (no weapon processing, the permissive predicate defaults).

internal sealed partial class T6PmoveHost
{
    /// <summary>The weapon state machine; null runs without weapons.</summary>
    public T6PmWeapon? Weapons { get; set; }

    /// <summary>pmoveHandlers getPlayerWeapon's turret arm (T6PmWeaponHost.TurretWeapon): the game that owns the entities sets it.</summary>
    public Func<T6PlayerState, uint>? TurretWeapon { get; set; }

    /// <summary>pmoveHandlers getPlayerWeapon's vehicle arm (T6PmWeaponHost.VehicleWeapon): the game that owns the entities sets it.</summary>
    public Func<T6PlayerState, uint>? VehicleWeapon { get; set; }

    /// <summary>
    /// Wires the shared weapon state machine over this host: the weapon host serves the traces, the PLAYER_MANTLE animations and
    /// the player animation script (<see cref="AnimScripts"/>, resolved dynamically via <see cref="IT6MoveEnvironment.AnimScriptEvent"/>
    /// even when attached after this call) from this host, the definitions and dvars are the
    /// game's. The server calls it once its weapon definitions are loaded, a client when its own load. Until then the weapon
    /// hooks keep their permissive behaviour. The world must answer the weapon definition questions from the same definitions
    /// (a <see cref="T6WeaponPmoveWorld"/> over a world that does not).
    /// </summary>
    public void AttachWeapons(IT6WeaponDefs defs, T6WeaponDvars dvars, bool clientIsConsole = false)
    {
        var weaponHost = new T6PmWeaponHost(this, defs, dvars)
        { ClientIsConsole = clientIsConsole, ShellshockAnimation = ShellshockAnimationAffect,
          TurretWeapon = ps => (TurretWeapon ?? throw new T6WeaponTrap(0x0062d5d0,
              "getPlayerWeapon for a player on a turret (eFlags 0x300): this pmove host has no turret weapon source"))(ps),
          VehicleWeapon = ps => (VehicleWeapon ?? throw new T6WeaponTrap(0x0062d5d0,
              "getPlayerWeapon for a player using a vehicle weapon: G_GetPlayerVehicleWeapon is not available"))(ps) };
        Weapons = new T6PmWeapon(defs, dvars, weaponHost);
    }

    void IT6PmoveHooks.Weapon(T6Pmove pm, T6Pml pml) => Weapons?.PmWeapon(pm, pml);
    void IT6PmoveHooks.MeleeChargeUpdate(T6Pmove pm, T6Pml pml) => Weapons?.MeleeChargeUpdate(pm, pml, world);

    void IT6PmoveHooks.WeaponIdle(T6PlayerState ps)
    {
        if (Weapons is not null)
            T6PmWeaponState.Idle(ps);
    }

    void IT6PmoveHooks.WeaponTurret(T6Pmove pm, T6Pml pml) => Weapons?.PmWeaponTurret(pm, pml);
    void IT6PmoveHooks.UpdateAimDownSightFlag(T6Pmove pm, T6Pml pml) => Weapons?.UpdateAimDownSightFlag(pm, pml);
    void IT6PmoveHooks.UpdateAimDownSightLerp(T6Pmove pm, T6Pml pml) => Weapons?.UpdateAimDownSightLerp(pm, pml);
    void IT6PmoveHooks.UpdateSpinLerp(T6Pmove pm, T6Pml pml) => Weapons?.UpdateSpinLerp(pm, pml);
    void IT6PmoveHooks.AdjustAimSpreadScale(T6Pmove pm, T6Pml pml) => Weapons?.AdjustAimSpreadScale(pm, pml);
    void IT6PmoveHooks.WeaponThrustCheck(T6Pmove pm, T6Pml pml) => Weapons?.WeaponThrustCheck(pm, pml);

    bool IT6PmoveHooks.OverlayReticleBlocksMove(T6PlayerState ps) => Weapons?.OverlayReticleBlocksMove(ps) ?? false;
    bool IT6PmoveHooks.WeaponAmmoAvailable(T6PlayerState ps) => Weapons?.WeaponAmmoAvailable(ps) ?? true;
    bool IT6PmoveHooks.WeaponOverheating(T6PlayerState ps) => Weapons?.WeaponOverheating(SessionModeState, ps) ?? false;
    bool IT6PmoveHooks.IsDualWield(T6PlayerState ps) => Weapons?.IsDualWieldWeapon(ps.WeaponData) ?? false;
    uint IT6PmoveHooks.DualWieldWeaponData(T6PlayerState ps) => Weapons?.DualWieldPartner(ps.WeaponData) ?? 0;
    bool IT6PmoveHooks.WeaponUnlimitedAmmo(T6PlayerState ps, uint weaponData) => Weapons?.UnlimitedAmmo(weaponData) ?? false;
    bool IT6PmoveHooks.PlayerDisableWeaponsOnVehicle() => Weapons?.DisableWeaponsOnVehicle ?? false;
}
