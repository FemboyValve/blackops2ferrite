using T6.Content.Hks;
using T6.Content.LuiCod;

namespace T6.Game;

/// <summary>
/// The weapon-dependent gates of the cgame's 2D hud elem list (<see cref="ILuiCodHudGates"/>), over the real weapon
/// definitions and the render frame's predicted player state (<see cref="T6CgView.Predicted"/>):
/// <list type="bullet">
/// <item>OverlayReticleActive: t6mp 00646700(&amp;cg.predictedPlayerState): BG_GetOverlayReticle(ps.weapon) != 0 and
/// ps.fWeaponPosFrac >= 1.0.</item>
/// <item>IsTvguided: t6mp 006b8460(lcn, 0), CG_IsTvguided, with 0043f390 (the scope zoom fraction), 005b4760 (the
/// viewmodel weapon variant's bTVGuided), 00625770 (BG_GetViewmodelWeaponIndex), 0056c870 (killcam test) and 006e2cc0 (demo test).</item>
/// </list>
/// Demo playback requires its playback-session owner. Killcam gates use the
/// retained cgame entity classification supplied by snapshot admission.
/// </summary>
internal sealed class T6HudWeaponGates(IT6WeaponDefs defs, Func<T6CgView> view, LuiCodEngine engine) : ILuiCodHudGates
{
    // t6mp 00646700.
    public bool OverlayReticleActive(LuiCodCgame cg)
    {
        T6PlayerState ps = view().Predicted;
        return T6BgWeapons.GetOverlayReticle(defs, ps.WeaponData) != 0 && ps.FWeaponPosFrac >= 1.0f;
    }

    // t6mp 006b8460(lcn, 0).
    public bool IsTvguided(LuiCodCgame cg)
    {
        // 006e2cc0: in demo playback the answer is the demo's state (0x31a4a00 + 0xd4c00 == 2): not transcribed.
        if (engine.demoPlaying)
            throw new HksTrapException(0x006e2cc0, "CG_IsTvguided: the demo playback session test is not transcribed");

        T6CgView v = view();
        T6PlayerState ps = v.Predicted;
        uint vm = T6BgWeaponsPs.GetViewmodelWeapon(defs, ps);

        if (v.RenderingThirdPerson == 0 && ScopeZoomActive(defs, v, ps, vm) && IsTvGuidedWeapon(vm))
            return true;

        if ((ps.EFlags2 & 0x10000000) == 0 || defs.Def(vm).guidedMissileType != T6GuidedMissile.MISSILE_GUIDANCE_TVGUIDED)
            return false;
        // 0056c870: a classified entity camera suppresses TV-guided weapon HUD.
        // Demo playback was explicitly checked above; ordinary archived player
        // killcam (KC_NO_ENTITY) must continue through the view-lock test.
        if (KillcamEntityEnabled(cg)) return false;
        return (cg.nextSnap ?? cg.snap) is { } snap && snap.ps.viewlockedEntNum != 0x3ff;
    }

    internal static bool KillcamEntityEnabled(LuiCodCgame cg) => cg.inKillCam != 0 && cg.killCamEntityType != 0;

    // t6mp 006e2d00: CG_IsInfrared (server 004ac4d0). Not while following (otherFlags 0x40) or in an entity killcam;
    // otherFlags 0x1000 forces it; else an infrared scope zoomed to at least 0.99 in first person off a turret.
    internal bool IsInfrared(LuiCodCgame cg)
    {
        if (engine.demoPlaying)
            throw new HksTrapException(0x006e2d00, "CG_IsInfrared: the demo camera mode test is not transcribed");
        T6CgView v = view();
        T6PlayerState ps = v.Predicted;
        if ((ps.OtherFlags >> 6 & 1) != 0)
            return false;
        if (cg.inKillCam == 1 && KillcamEntityEnabled(cg))
            return false;
        if ((ps.OtherFlags & 0x1000) != 0)
            return true;
        if ((ps.EFlags & 0x300) != 0 || v.RenderingThirdPerson != 0)
            return false;
        uint vm = T6BgWeaponsPs.GetViewmodelWeapon(defs, ps);
        return WeapReticleZoom(defs, v, ps, vm, out float zoom) && zoom >= 0.99f && IsInfraRedWeapon(vm);
    }

    // BG_IsInfraRed (server 00876130): the variant's bInfraRed or one of the weapon's three attachments'.
    bool IsInfraRedWeapon(uint weapon)
    {
        if (weapon == 0 || (weapon & 0xff) == 0)
            return false;
        if (defs.Variant(weapon).bInfraRed)
            return true;
        foreach (var attachment in T6BgWeapons.Attachments(defs, weapon))
        {
            if (attachment is null) return false;
            if (attachment.bInfraRed) return true;
        }
        return false;
    }

    // t6mp 0043f390: CG_GetWeapReticleZoom (server 0042f690): the scope zoom fraction, true above 0.01 (clamped to 1).
    internal static bool WeapReticleZoom(IT6WeaponDefs defs, T6CgView v, T6PlayerState ps, uint vm, out float zoom)
    {
        zoom = 0.0f;
        if (T6BgWeapons.GetOverlayReticle(defs, vm) == 0 && T6BgWeaponsView.GetOverlayMaterial(defs, vm) == 0)
            return false;
        float posFrac = ps.FWeaponPosFrac;
        if (posFrac == 0.0f)
            return false;
        float zoomFrac = v.PositionToAds ? T6BgWeapons.GetADSZoomInFrac(defs, vm) : T6BgWeaponsView.GetADSZoomOutFrac(defs, vm);
        zoom = posFrac - (1.0f - zoomFrac);
        if (0.0f < zoom)
            zoom /= zoomFrac;
        if (!(0.01f < zoom))
            return false;
        if (1.0f < zoom)
            zoom = 1.0f;
        return true;
    }

    // t6mp 00513c00: CG_IsAirborneKillstreak (server: cg_weapons). A client-controlled (hellfire) missile, eFlags2 bit 3
    // or remote eyes (linkFlags 4); else a TV-guided vehicle weapon while view-locked with eFlags2 0x10000000.
    internal bool IsAirborneKillstreak(LuiCodCgame cg, Func<int, byte[]?> entityState, T6WeaponDvars dvars,
        Func<T6PlayerState, uint>? vehicleWeapon = null)
    {
        T6PlayerState ps = view().Predicted;
        var locked = (cg.nextSnap ?? cg.snap)?.ps;
        int viewlocked = locked?.viewlockedEntNum ?? 0x3ff;
        // CG_IsClientControlledMissile (server 004c6240): the view-locked entity's weapon is hellfire-guided.
        bool controlledMissile = false;
        if ((ps.EFlags2 & 0x10000000) != 0 && viewlocked != 0x3ff && entityState(viewlocked) is { } state)
        {
            uint weapon = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(state.AsSpan(GL.entityState_s.weapon));
            controlledMissile = weapon != 0 && (weapon & 0xff) != 0 &&
                defs.Def(weapon).guidedMissileType == T6GuidedMissile.MISSILE_GUIDANCE_HELLFIRE;
        }
        if (controlledMissile || (ps.EFlags2 & 8) != 0 || (ps.LinkFlags & 4) != 0)
            return true;
        if ((ps.EFlags2 & 0x10000000) != 0 && viewlocked != 0x3ff && T6BgWeaponsPs.UsingVehicleWeapon(dvars, ps))
        {
            uint vehWeapon = vehicleWeapon?.Invoke(ps) ?? 0u;
            return IsTvGuidedWeapon(vehWeapon);
        }
        return false;
    }

    // t6mp 005b4760: weapon 0 / index 0 -> false, else the variant def's bTVGuided (+0x247 of the 0040b960 BG_GetWeaponVariantDef record).
    bool IsTvGuidedWeapon(uint weapon) => weapon != 0 && (weapon & 0xff) != 0 && defs.Variant(weapon).bTVGuided;

    // t6mp 0043f390 (the zoom fraction itself is unused by CG_IsTvguided): whether a scope overlay is zoomed in.
    internal static bool ScopeZoomActive(IT6WeaponDefs defs, T6CgView v, T6PlayerState ps, uint vm)
    {
        if (T6BgWeapons.GetOverlayReticle(defs, vm) == 0 && T6BgWeaponsView.GetOverlayMaterial(defs, vm) == 0)
            return false;
        float posFrac = ps.FWeaponPosFrac;
        if (posFrac == 0.0f)
            return false;
        float zoomFrac = v.PositionToAds ? T6BgWeapons.GetADSZoomInFrac(defs, vm) : T6BgWeaponsView.GetADSZoomOutFrac(defs, vm);
        float frac = posFrac - (1.0f - zoomFrac);
        if (frac > 0.0f)
            frac /= zoomFrac;
        return !(0.01f >= frac);
    }
}

// HUD publication uses the same source-equation ammo readers as PM; the inputs are
// the transport-owned player state, not whichever server frame happens to be current.
internal sealed class T6HudWeaponQueries(IT6WeaponDefs defs, T6WeaponDvars dvars) : ILuiCodHudWeaponQueries
{
    // The queries below only read the state, and the HUD asks several per frame: one scratch state per thread, refilled completely on every call
    // (every slot, so nothing of the previous call survives), instead of a new T6PlayerState with its 15 held weapons and four arrays each time.
    [ThreadStatic] static T6PlayerState? scratch;
    static T6PlayerState Snapshot(LuiCodPlayerState source)
    {
        var ps = scratch ??= new T6PlayerState();
        ps.WeaponData = source.weapon; ps.GrenadeTimeLeft = source.grenadeTimeLeft;
        ps.LastWeaponAltModeSwitch = source.lastWeaponAltModeSwitch;
        for (int i = 0; i < T6PlayerState.MaxHeldWeapons; ++i)
        {
            bool present = i < source.heldWeapons.Length;
            ps.HeldWeapons[i].Weapon = present ? source.heldWeapons[i] : 0;
            ps.AmmoInClip[i] = present ? source.ammoInClip[i] : 0;
            ps.AmmoNotInClip[i] = present ? source.ammoNotInClip[i] : 0;
        }
        return ps;
    }
    public int AmmoInClip(LuiCodPlayerState ps, uint weapon) => T6BgWeaponsAmmo.GetAmmoInClip(defs, Snapshot(ps), weapon);
    public int AmmoReserve(LuiCodPlayerState ps, uint weapon) => T6BgWeaponsAmmo.GetTotalAmmoReserve(defs, Snapshot(ps), weapon);
    public int WeaponAmmo(LuiCodPlayerState ps, uint weapon) => T6BgWeaponsAmmo.WeaponAmmo(defs, Snapshot(ps), weapon);
    public int ClipSize(uint weapon) => T6BgWeaponsAmmo.GetClipSize(defs, dvars, weapon);
    public bool IsDualWield(uint weapon) => T6BgWeapons.IsDualWield(defs, weapon);
    public uint DualWeapon(uint weapon) => T6BgWeapons.GetDualWieldWeapon(defs, weapon);
    public uint AltWeapon(uint weapon) => T6BgWeapons.GetAltWeapon(defs, weapon);
    public uint ClipWeapon(uint weapon) => T6BgWeaponsAmmo.GetWeaponForAmmoClip(defs, weapon);
    public uint PoolWeapon(uint weapon) => T6BgWeaponsAmmo.GetWeaponForAmmoPool(defs, weapon);
    public bool IsWeaponValid(LuiCodPlayerState ps, uint weapon) => T6BgWeaponsPs.IsWeaponValid(defs, Snapshot(ps), weapon);
    public bool HasAttachment(uint weapon, int attachmentType) => T6BgWeapons.WeaponHasAttachment(defs, weapon, attachmentType);
}
