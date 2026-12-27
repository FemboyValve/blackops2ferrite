using System.Numerics;

namespace T6.Game;

/// <summary>
/// The host of <see cref="T6PmWeapon"/> over the pmove's own services: the traces and the PLAYER_MANTLE animations of an
/// <see cref="IT6MoveEnvironment"/> (the same object <see cref="T6PmoveHost"/> serves the rest of Pmove from), the player animation
/// script (<see cref="IT6PlayerAnimScript"/>, the game's T6AnimScriptHost; when null, weapon animation events delegate to
/// <see cref="IT6MoveEnvironment.AnimScriptEvent"/> so hosts that attach scripts later still receive them), and the few engine facts
/// the weapon code reads (host migration, the console).
/// Everything a server or a client must supply differently is a virtual member or an assignable delegate.
/// </summary>
internal class T6PmWeaponHost(IT6MoveEnvironment env, IT6WeaponDefs defs, T6WeaponDvars dvars, IT6PlayerAnimScript? anim = null) : IT6PmWeaponHost
{
    readonly IT6MoveEnvironment env = env ?? throw new ArgumentNullException(nameof(env));
    readonly IT6WeaponDefs defs = defs ?? throw new ArgumentNullException(nameof(defs));
    readonly T6WeaponDvars dvars = dvars ?? throw new ArgumentNullException(nameof(dvars));

    /// <summary>Cbuf_AddText(localClientNum, text): the client's command buffer. A server has none; reaching it there is a loud trap.</summary>
    public Action<int, string>? Console { get; set; }

    /// <summary>level.hostMigrationActive (the server game's flag; false while no host migration exists).</summary>
    public Func<bool> HostMigration { get; set; } = () => false;

    /// <summary>g_clientPlatform is PS3, XENON or WIIU (false: the PC client and the dedicated server).</summary>
    public bool ClientIsConsole { get; set; }

    public virtual void AnimScriptEvent(T6Pmove pm, T6Pml pml, int animEvent, int isContinue, int force)
    {
        if (anim is not null)
            anim.AnimScriptEvent(pm, animEvent, isContinue, force, ref pml.Holdrand);
        else
            env.AnimScriptEvent(pm, pml, animEvent, isContinue, force);
    }

    /// <summary>
    /// pmoveHandlers[handler].getPlayerWeapon (G_GetPlayerWeapon server 0x0062d5d0, CG_GetPlayerWeapon client 0x004c5930): the
    /// viewmodel weapon, or the weapon of the turret / vehicle the player is in. A vehicle weapon is the vehicle lane's: a
    /// loud trap until it exists. On a turret (eFlags 0x300) the turret's weapon when it has one (weapon index != 0), else the
    /// viewmodel weapon.
    /// </summary>
    public virtual uint PlayerWeapon(T6Pmove pm)
    {
        var ps = pm.Ps;
        uint specialWeapon = 0;
        if (T6BgWeaponsPs.UsingVehicleWeapon(dvars, ps))
        {
            specialWeapon = (VehicleWeapon ?? throw new T6WeaponTrap(0x0062d5d0,
                "getPlayerWeapon for a player using a vehicle weapon: G_GetPlayerVehicleWeapon is not available"))(ps);
        }
        else if ((ps.EFlags & 0x300) != 0)
        {
            specialWeapon = (TurretWeapon ?? throw new T6WeaponTrap(0x0062d5d0,
                "getPlayerWeapon for a player on a turret (eFlags 0x300): this pmove host has no turret weapon source"))(ps);
        }
        if (specialWeapon != 0 && (specialWeapon & 0xff) != 0)
            return specialWeapon;
        return T6BgWeaponsPs.GetViewmodelWeapon(defs, ps);
    }

    /// <summary>
    /// The weapon of the vehicle seat the player is using (G_GetPlayerVehicleWeapon, server 0062d500).
    /// </summary>
    public Func<T6PlayerState, uint>? VehicleWeapon { get; set; }

    /// <summary>
    /// The weapon of the turret the player is on: the server's g_entities[ps.viewlocked_entNum].s.weapon while ps.viewlocked
    /// is set, else 0 (G_GetPlayerWeapon, t6mp 006087a0); the client's CG_GetPlayerTurretWeapon (t6mp 004db970).
    /// </summary>
    public Func<T6PlayerState, uint>? TurretWeapon { get; set; }

    /// <summary>bg_shellshockParms[index].animation.affect, from the pmove host's bound parameter table.</summary>
    public Func<int, bool>? ShellshockAnimation { get; set; }

    public bool ShellshockAffectsAnimation(int shellshockIndex) => ShellshockAnimation is { } affect
        ? affect(shellshockIndex)
        : throw new T6WeaponTrap(0x008691b0, "PM_Weapon_StartFiring under shellshock: this host has no bg_shellshockParms");

    public virtual bool HostMigrationActive => HostMigration();

    public bool IsClientConsole => ClientIsConsole;

    public void CbufAddText(int localClientNum, string text)
    {
        if (Console is null)
            throw new T6WeaponTrap(0x00661490, $"Cbuf_AddText(\"{text.TrimEnd()}\") from the weapon code: this host has no client command buffer");
        Console(localClientNum, text);
    }

    public void ComErrorDrop(string text) => throw new T6ComError(1, text);

    public T6Trace TracePointWorld(Vector3 start, Vector3 end, uint contentMask) => env.TracePointWorld(start, end, contentMask);

    public void PlayerTrace(T6Pmove pm, T6GjkTraceResult results, Vector3 start, Vector3 mins, Vector3 maxs, Vector3 end,
        int passEntityNum, int contentMask) => env.PlayerTrace(pm, results, start, mins, maxs, end, passEntityNum, contentMask);

    public IT6MantleAnims? MantleAnims => env.MantleAnims;

    public T6Trace HandlerTrace(Vector3 start, Vector3 mins, Vector3 maxs, Vector3 end, int passEntityNum, uint contentMask) =>
        env.HandlerTrace(start, mins, maxs, end, passEntityNum, contentMask);

    public int PlayerStandingViewHeight => env.Dvars.PlayerStandingViewHeight;

    /// <summary>
    /// PM_trace(pm, &amp;trace, start, vec3_origin, vec3_origin, end, ENTITYNUM_NONE, 0x800a31). The plant test reads the hit's contents
    /// (trace_t.cflags), which <see cref="T6Trace"/> carries only when its producer fills <see cref="T6Trace.Cflags"/>; a producer
    /// that does not is a loud trap, not a silent zero.
    /// </summary>
    public T6PlantTrace PlantTrace(T6Pmove pm, Vector3 start, Vector3 end)
    {
        T6Trace trace = env.Trace(pm, start, Vector3.Zero, Vector3.Zero, end, 0x3ff, 0x800a31);
        uint contents = trace.Cflags
            ?? throw new T6WeaponTrap(0x00846c80, "PM_WeaponAllowPlant: the pmove trace producer does not report trace_t.cflags (T6Trace.Cflags)");
        return new T6PlantTrace(trace.Fraction, trace.Sflags, contents, trace.HitId);
    }
}

/// <summary>
/// An <see cref="IT6PmoveWorld"/> that answers the weapon questions from the real weapon definitions and passes everything
/// else (the traces, entity ground, the undertow, the mantle animations) to the world it wraps. It is how a pmove host gets
/// weapons without its world implementing them.
/// </summary>
internal sealed class T6WeaponPmoveWorld(IT6PmoveWorld inner, IT6WeaponDefs defs,
    Func<int, (Vector3 Origin, Vector3 Angles)?>? entityPose = null,
    Func<int, Vector3?>? entityVelocity = null,
    Func<int, bool>? entityWalkable = null) : IT6PmoveWorld
{
    readonly IT6PmoveWorld inner = inner ?? throw new ArgumentNullException(nameof(inner));
    readonly IT6WeaponDefs defs = defs ?? throw new ArgumentNullException(nameof(defs));

    public bool GetEntityVelocity(int localClientNum, int entityNum, out Vector3 velocity)
    {
        if (entityVelocity is null) return inner.GetEntityVelocity(localClientNum, entityNum, out velocity);
        var value = entityVelocity(entityNum);
        velocity = value ?? default;
        return value.HasValue;
    }
    public void MeleeChargeRewind(T6Pmove pm) => inner.MeleeChargeRewind(pm);
    public void MeleeChargeRestore(T6Pmove pm) => inner.MeleeChargeRestore(pm);

    public bool GetEntityOriginAngles(int localClientNum, int entityNum, out Vector3 origin, out Vector3 angles)
    {
        if (entityPose is null)
            return inner.GetEntityOriginAngles(localClientNum, entityNum, out origin, out angles);
        var pose = entityPose(entityNum);
        origin = pose?.Origin ?? default;
        angles = pose?.Angles ?? default;
        return pose.HasValue;
    }

    public T6Trace HandlerTrace(Vector3 start, Vector3 mins, Vector3 maxs, Vector3 end, int passEntityNum, uint contentMask) =>
        inner.HandlerTrace(start, mins, maxs, end, passEntityNum, contentMask);
    public T6Trace TracePointWorld(Vector3 start, Vector3 end, uint contentMask) => inner.TracePointWorld(start, end, contentMask);
    public T6Trace TracePointToEntity(Vector3 start, Vector3 end, int entityNum) => inner.TracePointToEntity(start, end, entityNum);
    public bool IsEntWalkable(T6Pmove pm, int entityNum) => entityWalkable?.Invoke(entityNum) ?? inner.IsEntWalkable(pm, entityNum);
    public bool GetWaterForce(Vector3 point, out Vector3 direction, out float force) => inner.GetWaterForce(point, out direction, out force);
    public IT6MantleAnims? MantleAnims => inner.MantleAnims;
    public ref T6ClientInfoTurn ClientInfoTurn(int clientNum) => ref inner.ClientInfoTurn(clientNum);
    public void ClearFootstepState(int clientNum) => inner.ClearFootstepState(clientNum);
    public bool ClientInfoTurnAnimActive(int clientNum) => inner.ClientInfoTurnAnimActive(clientNum);
    public int MaxClients => inner.MaxClients;
    public int AnimationTime(T6Pmove pm) => inner.AnimationTime(pm);
    public bool PlayerTurnAnims => inner.PlayerTurnAnims;

    public T6MoveWeaponDef WeaponDef(uint weaponData) => defs.MoveDef(weaponData);
    public T6MoveWeaponAttachment WeaponAttachment(uint weaponData, uint index) => defs.MoveAttachment(weaponData, index);
    public T6MoveWeaponAttachment DefaultWeaponAttachment() => defs.MoveDefaultAttachment();
    public int AmmoInClip(T6PlayerState ps, uint weaponData) => T6BgWeaponsAmmo.GetAmmoInClip(defs, ps, weaponData);
    public bool WeaponFreezeMovementWhenFiring(T6PlayerState ps) => defs.Def(ps.WeaponData).freezeMovementWhenFiring;
}
