namespace T6.Game;

/// <summary>
/// gclient_t.ps (t6mp layout, ps at offset 0) to and from the weapon members of the managed playerState
/// (T6PlayerStateWeapons.cs), exactly the bytes of playerState_s: the server game keeps the player state in game
/// memory and the weapon code (builtins, PM_Weapon) works on the managed model. The movement subset has its own
/// bridge (T6PlayerStateBridge); both must run for a full state: Load before the managed code, Store after it.
/// </summary>
internal static class T6PlayerStateWeaponBridge
{
    internal static void Load(T6GameMemory mem, uint client, T6PlayerState ps) => Sync(mem, client, ps, false);
    internal static void Store(T6GameMemory mem, uint client, T6PlayerState ps) => Sync(mem, client, ps, true);

    static void Sync(T6GameMemory m, uint c, T6PlayerState ps, bool store)
    {
        void I(ref int v, int off) { if (store) m.I32(c + (uint)off) = v; else v = m.I32(c + (uint)off); }
        void U(ref uint v, int off) { if (store) m.U32(c + (uint)off) = v; else v = m.U32(c + (uint)off); }
        void F(ref float v, int off) { if (store) m.F32(c + (uint)off) = v; else v = m.F32(c + (uint)off); }
        void B(ref bool v, int off) { if (store) m.U8(c + (uint)off) = (byte)(v ? 1 : 0); else v = m.U8(c + (uint)off) != 0; }

        U(ref ps.WeapFlags, GL.playerState_s.weapFlags);
        U(ref ps.WeapFlagsHigh, GL.playerState_s.weapFlags + 4);
        I(ref ps.WeaponDelay, GL.playerState_s.weaponDelay);
        I(ref ps.WeaponDelayLeft, GL.playerState_s.weaponDelayLeft);
        I(ref ps.GrenadeTimeLeft, GL.playerState_s.grenadeTimeLeft);
        I(ref ps.ThrowBackGrenadeOwner, GL.playerState_s.throwBackGrenadeOwner);
        I(ref ps.ThrowBackGrenadeTimeLeft, GL.playerState_s.throwBackGrenadeTimeLeft);
        I(ref ps.WeaponRestrictKickTime, GL.playerState_s.weaponRestrictKickTime);
        B(ref ps.BCarryingTurret, GL.playerState_s.bCarryingTurret);
        U(ref ps.LastStandPrevWeapon, GL.playerState_s.lastStandPrevWeapon);
        U(ref ps.LastWeaponAltModeSwitch, GL.playerState_s.lastWeaponAltModeSwitch);
        U(ref ps.StowedWeapon, GL.playerState_s.stowedWeapon);
        U(ref ps.InventoryWeapon, GL.playerState_s.inventoryWeapon);
        U(ref ps.WeaponShotCount, GL.playerState_s.weaponShotCount);
        U(ref ps.WeaponShotCountLeft, GL.playerState_s.weaponShotCountLeft);
        I(ref ps.AdsDelayTime, GL.playerState_s.adsDelayTime);
        I(ref ps.SpreadOverride, GL.playerState_s.spreadOverride);
        I(ref ps.SpreadOverrideState, GL.playerState_s.spreadOverrideState);
        F(ref ps.WeaponSpinLerp, GL.playerState_s.weaponSpinLerp);
        I(ref ps.DamageCount, GL.playerState_s.damageCount);
        I(ref ps.DamageEvent, GL.playerState_s.damageEvent);
        I(ref ps.DamageYaw, GL.playerState_s.damageYaw);
        I(ref ps.DamagePitch, GL.playerState_s.damagePitch);
        I(ref ps.WeapAnim, GL.playerState_s.weapAnim);
        I(ref ps.WeapAnimLeft, GL.playerState_s.weapAnimLeft);
        I(ref ps.ChargeShotTimer, GL.playerState_s.chargeShotTimer);
        U(ref ps.ChargeShotLevel, GL.playerState_s.chargeShotLevel);
        U(ref ps.ShotsFiredFromChamber, GL.playerState_s.shotsFiredFromChamber);
        F(ref ps.QuickScopeScale, GL.playerState_s.quickScopeScale);
        I(ref ps.QuickScopeTimer, GL.playerState_s.quickScopeTimer);
        F(ref ps.HoldBreathScale, GL.playerState_s.holdBreathScale);
        I(ref ps.HoldBreathTimer, GL.playerState_s.holdBreathTimer);
        U(ref ps.AirburstMarkDistance, GL.playerState_s.airburstMarkDistance);
        I(ref ps.WeapLockFlags, GL.playerState_s.weapLockFlags);
        I(ref ps.WeapLockedEntnum, GL.playerState_s.weapLockedEntnum);
        I(ref ps.AdsZoomSelect, GL.playerState_s.adsZoomSelect);
        I(ref ps.AdsZoomLatchTime, GL.playerState_s.adsZoomLatchTime);
        B(ref ps.AdsZoomLatchState, GL.playerState_s.adsZoomLatchState);
        I(ref ps.AdsPrevZoomSelect, GL.playerState_s.adsPrevZoomSelect);
        I(ref ps.AdsPrevZoomSelectTime, GL.playerState_s.adsPrevZoomSelectTime);
        I(ref ps.IntroShotsFired, GL.playerState_s.introShotsFired);
        I(ref ps.SmokeColorIndex, GL.playerState_s.smokeColorIndex);
        I(ref ps.MeleeChargeEnt, GL.playerState_s.meleeChargeEnt);
        I(ref ps.MeleeChargeDist, GL.playerState_s.meleeChargeDist);
        I(ref ps.MeleeChargeTime, GL.playerState_s.meleeChargeTime);
        for (int i = 0; i < ps.ActionSlotType.Length; ++i)
        {
            I(ref ps.ActionSlotType[i], GL.playerState_s.actionSlotType + i * 4);
            U(ref ps.ActionSlotParam[i], GL.playerState_s.actionSlotParam + i * 4);
        }
        for (int i = 0; i < T6PlayerState.MaxHeldWeapons; ++i)
        {
            int h = GL.playerState_s.heldWeapons + i * GL.PlayerHeldWeapon.Size;
            var w = ps.HeldWeapons[i];
            U(ref w.Weapon, h + GL.PlayerHeldWeapon.weapon);
            U(ref w.Options, h + GL.PlayerHeldWeapon.options);
            F(ref w.HeatPercent, h + GL.PlayerHeldWeapon.heatPercent);
            I(ref w.FuelTankTime, h + GL.PlayerHeldWeapon.fuelTankTime);
            I(ref w.AdsZoomSelect, h + GL.PlayerHeldWeapon.adsZoomSelect);
            B(ref w.OverHeating, h + GL.PlayerHeldWeapon.overHeating);
            B(ref w.NeedsRechamber, h + GL.PlayerHeldWeapon.needsRechamber);
            B(ref w.HeldBefore, h + GL.PlayerHeldWeapon.heldBefore);
            B(ref w.QuickReload, h + GL.PlayerHeldWeapon.quickReload);
            B(ref w.BlockWeaponPickup, h + GL.PlayerHeldWeapon.blockWeaponPickup);
            byte model = w.Model;
            if (store) m.U8(c + (uint)(h + GL.PlayerHeldWeapon.model)) = model; else w.Model = m.U8(c + (uint)(h + GL.PlayerHeldWeapon.model));
            I(ref ps.AmmoNotInClip[i], GL.playerState_s.ammoNotInClip + i * 4);
            I(ref ps.AmmoInClip[i], GL.playerState_s.ammoInClip + i * 4);
        }
    }
}
