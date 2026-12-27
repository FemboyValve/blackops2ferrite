#pragma warning disable CS0649 // weapon members the PM_Weapon state machine (next in lane G5a) assigns
namespace T6.Game;

/// <summary>PlayerHeldWeapon (28 bytes, playerState_s.heldWeapons[15] at +584).</summary>
internal sealed class T6HeldWeapon
{
    public uint Weapon;            // +0
    public uint Options;           // +4 renderOptions_s
    public float HeatPercent;      // +8
    public int FuelTankTime;       // +12
    public int AdsZoomSelect;      // +16
    public bool OverHeating;       // +20
    public bool NeedsRechamber;    // +21
    public bool HeldBefore;        // +22
    public bool QuickReload;       // +23
    public bool BlockWeaponPickup; // +24
    public byte Model;             // +25

    public T6HeldWeapon Copy() => (T6HeldWeapon)MemberwiseClone();
}

/// <summary>
/// The weapon members of playerState_s (the movement subset lives in T6PmoveState.cs). Offsets are playerState_s
/// (server GameLayout, GL.playerState_s); the 64-bit weapFlags is <see cref="WeapFlags"/> (low dword, +16) and
/// <see cref="WeapFlagsHigh"/> (+20).
/// </summary>
internal sealed partial class T6PlayerState
{
    public const int MaxHeldWeapons = 15;

    public uint WeapFlagsHigh;              // +20
    public int WeaponDelay;                 // +80
    public int WeaponDelayLeft;             // +88
    public int GrenadeTimeLeft;             // +96
    public int ThrowBackGrenadeOwner;       // +100
    public int ThrowBackGrenadeTimeLeft;    // +104
    public int WeaponRestrictKickTime;      // +108
    public bool BCarryingTurret;            // +114
    public uint LastStandPrevWeapon;        // +444
    public uint LastWeaponAltModeSwitch;    // +448
    public uint StowedWeapon;               // +452
    public uint InventoryWeapon;            // +1392
    public uint WeaponShotCount;            // +472
    public uint WeaponShotCountLeft;        // +476
    public int AdsDelayTime;                // +484
    public int SpreadOverride;              // +488
    public int SpreadOverrideState;         // +492
    public float WeaponSpinLerp;            // +496
    public int DamageEvent,DamageYaw,DamagePitch; // +552/+556/+560
    public int DamageCount;                 // +564
    public int WeapAnim;                    // +1408
    public int WeapAnimLeft;                // +1412
    public int ChargeShotTimer;             // +1256
    public uint ChargeShotLevel;            // +1260
    public uint ShotsFiredFromChamber;      // +1264
    public float QuickScopeScale;           // +1268
    public int QuickScopeTimer;             // +1272
    public float HoldBreathScale;           // +1248
    public int HoldBreathTimer;             // +1252
    public uint AirburstMarkDistance;       // +1348
    public int WeapLockFlags;               // +1340
    public int WeapLockedEntnum;            // +1344
    public int AdsZoomSelect;               // +1476
    public int AdsZoomLatchTime;            // +1480
    public bool AdsZoomLatchState;          // +1484
    public int AdsPrevZoomSelect;           // +1488
    public int AdsPrevZoomSelectTime;       // +1492
    public int IntroShotsFired;             // +3064
    public int SmokeColorIndex;             // +1468
    /// <summary>deltaTime (+3052): the client's time offset against the server (CG_GetWeaponViewFov's variable zoom transition).</summary>
    public int DeltaTime;                   // +3052
    public int MeleeChargeEnt;              // +1328
    public int MeleeChargeDist;             // +1332
    public int MeleeChargeTime;             // +1336

    /// <summary>heldWeapons[15] (+584).</summary>
    public T6HeldWeapon[] HeldWeapons = NewHeldWeapons();
    /// <summary>ammoNotInClip[15].count (+1004).</summary>
    public int[] AmmoNotInClip = new int[MaxHeldWeapons];
    /// <summary>ammoInClip[15].count (+1064).</summary>
    public int[] AmmoInClip = new int[MaxHeldWeapons];
    /// <summary>actionSlotType[4] (+1360): 0 none, 1 a specified weapon, 2 the alt-weapon toggle, 3 nightvision.</summary>
    public int[] ActionSlotType = new int[4];
    /// <summary>actionSlotParam[4].specifyWeapon.weapon (+1376): the weapon selected by a type-1 action slot.</summary>
    public uint[] ActionSlotParam = new uint[4];

    static T6HeldWeapon[] NewHeldWeapons()
    {
        var held = new T6HeldWeapon[MaxHeldWeapons];
        for (int i = 0; i < held.Length; ++i)
            held[i] = new T6HeldWeapon();
        return held;
    }

    /// <summary>Called by <see cref="Clone"/>: deep-copies the weapon arrays.</summary>
    void CloneWeaponState(T6PlayerState copy)
    {
        copy.HeldWeapons = new T6HeldWeapon[MaxHeldWeapons];
        for (int i = 0; i < MaxHeldWeapons; ++i)
            copy.HeldWeapons[i] = HeldWeapons[i].Copy();
        copy.AmmoNotInClip = (int[])AmmoNotInClip.Clone();
        copy.AmmoInClip = (int[])AmmoInClip.Clone();
        copy.ActionSlotType = (int[])ActionSlotType.Clone();
        copy.ActionSlotParam = (uint[])ActionSlotParam.Clone();
    }
}
