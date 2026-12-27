namespace T6.Game;

// ============================================================================
// WeaponRunXModelAnims (server 0x004b6890, client t6mp 0x007dc... via the same source; recovered source_part136.cpp:386):
// the first-person weapon animation SLOT CHOICE. Each frame the client maps the playerState's weapAnim / weapAnimLeft (and
// the weapon, ADS and dual wield state) to a weapAnimFiles_t slot of the viewmodel's variant (WeaponVariantDef.szXAnims),
// with the retail fallbacks (an empty slot falls back to another slot or to idle), and asks the animation tree to play it.
// The tree driving (XAnimSetGoalWeight, restarts, notifies) is the animation system's: it sits behind
// <see cref="IT6WeaponViewAnimHost"/>. This class owns only the choice and the per-hand bookkeeping the choice depends on.
// ============================================================================

/// <summary>ViewModelInfo.hand[i]: the slot currently playing on a hand and the weapAnim value last handled for it.</summary>
internal sealed class T6ViewModelHand
{
    /// <summary>iHandAnimIndex.</summary>
    public int HandAnimIndex;
    /// <summary>iPrevAnim: the weapAnim handled last (-1 forces the next frame to handle it again).</summary>
    public int PrevAnim = -1;
}

/// <summary>The two hands of the viewmodel.</summary>
internal sealed class T6ViewModelInfo
{
    public readonly T6ViewModelHand[] Hand = [new(), new()];
}

/// <summary>What the slot choice needs of the client and the animation tree.</summary>
internal interface IT6WeaponViewAnimHost
{
    /// <summary>XAnimHasFinished(tree, slot).</summary>
    bool XAnimHasFinished(int slot);

    /// <summary>StartWeaponAnim(LOCAL_CLIENT_0, weapon, obj, slot, transitionTime, newPlayerstate).</summary>
    void StartWeaponAnim(uint weapon, int slot, float transitionTime, bool newPlayerstate);

    void StartCameraAnim(uint weapon, int slot);
    void StopCameraAnim();

    /// <summary>PlayADSAnim(weaponPosFrac, weapon, obj, animIndex, isAltScope).</summary>
    void PlayAdsAnim(float weaponPosFrac, uint weapon, int animIndex, bool isAltScope);

    /// <summary>irand(min, max): [min, max).</summary>
    int Irand(int min, int max);

    /// <summary>EnsureValidLeftAnim's scan: any left-hand slot (0x4e..0x54) with a non-zero weight.</summary>
    bool AnyLeftHandAnimActive();

    /// <summary>cg.predictedPlayerEntity flag byte (+0x378) bit test: 8 left gun, 4 right gun fired.</summary>
    bool PredictedEntityFlag(int mask);

    /// <summary>cg_weaponSimulateFireAnims.</summary>
    bool SimulateFireAnimsEnabled { get; }

    /// <summary>cg.inKillCam != 0.</summary>
    bool InKillCam { get; }

    /// <summary>cg.prevViewmodelWeapon.</summary>
    uint PrevViewmodelWeapon { get; set; }

    /// <summary>cg.weaponForcedSelect.</summary>
    bool WeaponForcedSelect { set; }

    /// <summary>sSessionModeState (bit 0x10 = zombies).</summary>
    uint SessionMode { get; }

    /// <summary>perk_weapSwitchMultiplier.</summary>
    float PerkWeapSwitchMultiplier { get; }

    /// <summary>Mantle_DoAnim(ps).</summary>
    bool MantleDoAnim(T6PlayerState ps);

    /// <summary>Com_Printf of a debug channel message.</summary>
    void Print(string text);
}

internal sealed class T6WeaponViewAnims(IT6WeaponDefs defs, IT6WeaponViewAnimHost host)
{
    readonly IT6WeaponDefs defs = defs ?? throw new ArgumentNullException(nameof(defs));
    readonly IT6WeaponViewAnimHost host = host ?? throw new ArgumentNullException(nameof(host));

    /// <summary>The ADS blend slots and the idle slots (weapAnimFiles_t).</summary>
    const int AdsSlot = 0x56, AdsInSlot = 0x55, AdsAltSlot = 0x57, IdleSlot = 1, EmptyIdleSlot = 2;
    const float HalfSecond = 0.5f;   // DCONSThud_flash_period_offhand

    bool Has(uint weapon, int slot) => !string.IsNullOrEmpty(defs.XAnimName(weapon, slot));

    // ===== WeaponShouldSimulateFireAnim (0x004b6830) =====
    bool ShouldSimulateFireAnim(T6PlayerState ps)
    {
        if (host.SimulateFireAnimsEnabled && T6WeaponStates.IsOffhand(ps.Weaponstate) == false)
            return (ps.OtherFlags & 2) != 0 || host.InKillCam;
        return false;
    }

    static bool IsFireAnim(int anim) => (1 < anim && anim < 6) || anim == 7 || anim == 8;

    // ===== CheckForValidAnimIDDW (0x004b6730) =====
    static bool IsValidDualWieldAnim(int animId) => animId is 1 or 2 or 4 or 6 or 7 or 0x10 or 0x12;

    /// <summary>
    /// WeaponRunXModelAnims(ps, viewModelInfo, newPlayerstate). <paramref name="hasPerk"/> is BG_HasPerk(ps, perk) of the client's
    /// perk state.
    /// </summary>
    public void Run(T6PlayerState ps, T6ViewModelInfo info, bool newPlayerstate, Func<T6PlayerState, uint, bool> hasPerk)
    {
        uint weapon = T6BgWeaponsPs.GetViewmodelWeapon(defs, ps);
        var def = defs.Def(weapon);

        // ---- the ADS blend ----
        if (!def.aimDownSight)
        {
            if (Has(weapon, AdsSlot))
                host.PlayAdsAnim(0.0f, weapon, AdsSlot, false);
        }
        else
        {
            bool reloadTransition = ps.Weaponstate == 0xb && 0 < ps.WeaponTime - def.iPositionReloadTransTime;
            bool adsHeld = (ps.PmFlags & T6PmFlags.Ads) != 0 && (ps.WeapFlags & T6WeapFlag.OffhandActive) == 0;
            int adsIndex = AdsSlot - ((!reloadTransition && adsHeld) ? 1 : 0);
            bool altScope = def.inventoryType == T6InventoryType.WEAPINVENTORY_ALTMODE && T6BgWeapons.IsAltWeaponAdsOnly(defs, weapon);
            host.PlayAdsAnim(ps.FWeaponPosFrac, weapon, adsIndex, altScope);
        }

        bool simulate = ShouldSimulateFireAnim(ps);
        int leftAnim = ps.WeapAnimLeft;
        bool leftFireSim = ShouldSimulateFireAnim(ps) && host.PredictedEntityFlag(8) && IsFireAnim(leftAnim & unchecked((int)0xfffffbff));
        bool dual = T6BgWeapons.IsDualWield(defs, weapon);

        // ---- the left hand ----
        if ((newPlayerstate || leftFireSim || weapon != host.PrevViewmodelWeapon || ps.WeapAnimLeft != info.Hand[1].PrevAnim) && dual)
        {
            float leftTransition = 0.0f;
            bool handled = true;
            switch (ps.WeapAnimLeft & unchecked((int)0xfffffbff))
            {
                case 0:
                case 1:
                    for (int slot = 0x4e; slot < 0x55; ++slot)
                    {
                        if (!host.XAnimHasFinished(slot) &&
                            (info.Hand[0].HandAnimIndex != slot || !IsValidDualWieldAnim(info.Hand[0].HandAnimIndex)))
                        {
                            info.Hand[1].PrevAnim = -1;
                            if ((ps.WeapAnimLeft & 1) == 0)
                            {
                                handled = false;
                                break;
                            }
                            if (!newPlayerstate)
                                leftTransition = HalfSecond;
                        }
                    }
                    if (handled)
                        PlayIdleInternal(ps, info, weapon, leftTransition, newPlayerstate, 1, 0x52, 0x51);
                    break;
                case 2:
                    info.Hand[1].HandAnimIndex = 0x4e;
                    if (!simulate || leftFireSim)
                        host.StartWeaponAnim(weapon, 0x4e, 0.0f, newPlayerstate);
                    break;
                case 4:
                    info.Hand[1].HandAnimIndex = 0x4f;
                    host.StartWeaponAnim(weapon, 0x4f, 0.0f, newPlayerstate);
                    break;
                case 0x11:
                    info.Hand[1].HandAnimIndex = 0x54;
                    host.StartWeaponAnim(weapon, 0x54, 0.0f, newPlayerstate);
                    break;
                case 0x12:
                    info.Hand[1].HandAnimIndex = 0x53;
                    host.StartWeaponAnim(weapon, 0x53, 0.0f, newPlayerstate);
                    break;
                default:
                    info.Hand[1].HandAnimIndex = 0x58;
                    break;
            }
            if (handled)
                info.Hand[1].PrevAnim = ps.WeapAnimLeft;
        }

        // ---- the right hand ----
        int anim = ps.WeapAnim;
        bool rightFireSim = ShouldSimulateFireAnim(ps) && host.PredictedEntityFlag(4) && IsFireAnim(anim & unchecked((int)0xfffffbff));
        if (!newPlayerstate && !rightFireSim && weapon == host.PrevViewmodelWeapon && ps.WeapAnim == info.Hand[0].PrevAnim)
        {
            EnsureLeft(ps, info, weapon, newPlayerstate, dual);
            return;
        }
        if (RightHand(ps, info, weapon, newPlayerstate, simulate, rightFireSim, leftFireSim, hasPerk))
            info.Hand[0].PrevAnim = ps.WeapAnim;
        host.PrevViewmodelWeapon = weapon;
        EnsureLeft(ps, info, weapon, newPlayerstate, dual);
    }

    void EnsureLeft(T6PlayerState ps, T6ViewModelInfo info, uint weapon, bool newPlayerstate, bool dual)
    {
        if (dual)
            EnsureValidLeftAnim(info, weapon, newPlayerstate);
    }

    /// <summary>Starts a slot as the right hand's current animation.</summary>
    void Play(T6ViewModelInfo info, uint weapon, int slot, float transition, bool newPlayerstate)
    {
        info.Hand[0].HandAnimIndex = slot;
        host.StartWeaponAnim(weapon, slot, transition, newPlayerstate);
    }

    /// <summary>The slot when the weapon has it, else <paramref name="fallback"/> through <see cref="PlayOrIdle"/>-style callers.</summary>
    void PlayIfHas(T6ViewModelInfo info, uint weapon, int slot, float transition, bool newPlayerstate)
    {
        if (Has(weapon, slot))
            Play(info, weapon, slot, transition, newPlayerstate);
    }

    void PlayOrIdle(T6PlayerState ps, T6ViewModelInfo info, uint weapon, int slot, bool newPlayerstate)
    {
        if (!Has(weapon, slot))
            PlayIdle(ps, info, weapon, 0.0f, newPlayerstate);
        else
            Play(info, weapon, slot, 0.0f, newPlayerstate);
    }

    void PlayIdle(T6PlayerState ps, T6ViewModelInfo info, uint weapon, float transition, bool newPlayerstate) =>
        PlayIdleInternal(ps, info, weapon, transition, newPlayerstate, 0, EmptyIdleSlot, IdleSlot);

    // ===== PlayIdleAnimInternal (0x004b6440) =====
    void PlayIdleInternal(T6PlayerState ps, T6ViewModelInfo info, uint weapon, float transition, bool newPlayerstate,
        int hand, int emptyAnim, int idleAnim)
    {
        uint clipWeapon = hand == 1 ? T6BgWeapons.GetDualWieldWeapon(defs, weapon) : weapon;
        clipWeapon = T6BgWeaponsAmmo.GetWeaponForAmmoClip(defs, clipWeapon);
        int slot = T6BgWeaponsAmmo.FindHeld(ps, clipWeapon);
        if (slot >= 0 && ps.AmmoInClip[slot] != 0)
        {
            info.Hand[hand].HandAnimIndex = idleAnim;
            host.StartWeaponAnim(weapon, idleAnim, transition, newPlayerstate);
            return;
        }
        info.Hand[hand].HandAnimIndex = emptyAnim;
        host.StartWeaponAnim(weapon, emptyAnim, transition, newPlayerstate);
    }

    // ===== EnsureValidLeftAnim (0x004b6770) =====
    void EnsureValidLeftAnim(T6ViewModelInfo info, uint weapon, bool newPlayerstate)
    {
        if (IsValidDualWieldAnim(info.Hand[0].HandAnimIndex) && !host.AnyLeftHandAnimActive())
        {
            info.Hand[1].HandAnimIndex = 0x51;
            host.StartWeaponAnim(weapon, 0x51, 0.0f, newPlayerstate);
        }
    }

    /// <summary>
    /// The right hand's switch on weapAnim (low 10 bits). Returns whether weapAnim is recorded as handled (the idle/transition
    /// scan of the "ready" animations can leave it unrecorded so the next frame retries).
    /// </summary>
    bool RightHand(T6PlayerState ps, T6ViewModelInfo info, uint weapon, bool np, bool simulate, bool rightFireSim, bool leftFireSim,
        Func<T6PlayerState, uint, bool> hasPerk)
    {
        float f = HalfSecond;
        var h = info.Hand;
        void Fire(int slot, bool simSensitive = true)
        {
            h[0].HandAnimIndex = slot;
            if (!simSensitive || !simulate || rightFireSim)
                host.StartWeaponAnim(weapon, slot, 0.0f, np);
        }
        void Camera(int check, bool start)
        {
            if (!Has(weapon, check))
                return;
            if (start)
                host.StartCameraAnim(weapon, check);
            else
                host.StopCameraAnim();
        }

        switch (ps.WeapAnim & unchecked((int)0xfffffbff))
        {
            case 0:
            case 1:
            {
                float multiplier = host.PerkWeapSwitchMultiplier;
                float transition = 0.0f;
                for (int slot = 1; slot < 0x55; ++slot)
                {
                    if (!host.XAnimHasFinished(slot) && h[1].HandAnimIndex != slot)
                    {
                        h[0].PrevAnim = -1;
                        if ((ps.WeapAnim & 1) == 0)
                            return false;
                        if (!np)
                            transition = HalfSecond;
                        if (hasPerk(ps, 0x16))
                            transition = multiplier * transition;
                    }
                }
                host.WeaponForcedSelect = false;
                PlayIdle(ps, info, weapon, transition, np);
                return true;
            }
            case 2:
                Fire(T6BgWeaponsPs.CheckIfIntroShot(defs, ps, weapon) ? 3 : 4);
                break;
            case 4:
                Fire(6);
                break;
            case 5:
                h[1].HandAnimIndex = 0x4f;
                if (!simulate || leftFireSim)
                    host.StartWeaponAnim(weapon, 0x4f, 0.0f, np);
                break;
            case 6:
                Fire(8, simSensitive: false);
                break;
            case 7:
                Fire(T6BgWeaponsPs.CheckIfIntroShot(defs, ps, weapon) ? 0x3f : 0x3d);
                break;
            case 8:
                Fire(0x3e);
                break;
            case 9:
                Play(info, weapon, 0x40, 0.0f, np);
                break;
            case 10:
                MeleeVariant(info, weapon, np);
                break;
            case 0xb:
                if (!Has(weapon, 0xd))
                    MeleeVariant(info, weapon, np);
                else
                    Play(info, weapon, 0xd, 0.0f, np);
                break;
            case 0xc:
                Play(info, weapon, 0xe, 0.0f, np);
                break;
            case 0xd:
                if (!Has(weapon, 0xf))
                    Play(info, weapon, 0xe, 0.0f, np);
                else
                    Play(info, weapon, 0xf, 0.0f, np);
                break;
            case 0xe: Play(info, weapon, 0x19, 0.0f, np); break;
            case 0xf: Play(info, weapon, 0x17, 0.0f, np); break;
            case 0x10: Play(info, weapon, 0x18, 0.0f, np); break;
            case 0x11: Play(info, weapon, 0x10, 0.0f, np); break;
            case 0x12: Play(info, weapon, 0x12, 0.0f, np); break;
            case 0x13: Play(info, weapon, 0x13, 0.0f, np); break;
            case 0x14: Play(info, weapon, 0x14, 0.0f, np); break;
            case 0x15: Play(info, weapon, 0x15, 0.0f, np); break;
            case 0x16: Play(info, weapon, 0x16, 0.0f, np); break;
            case 0x17: Play(info, weapon, 0x1b, 0.0f, np); break;
            case 0x18: Play(info, weapon, 0x1a, 0.0f, np); break;
            case 0x19: Play(info, weapon, 0x1d, 0.0f, np); break;
            case 0x1a: Play(info, weapon, 0x1c, 0.0f, np); break;
            case 0x1b: Play(info, weapon, 0x1f, 0.0f, np); break;
            case 0x1c: Play(info, weapon, 0x1e, 0.0f, np); break;
            case 0x1d:
                PlayIfHas(info, weapon, 0x20, 0.0f, np);
                break;
            case 0x1e:
                if (!Has(weapon, 0x20))
                    PlayIdle(ps, info, weapon, 0.0f, np);
                else
                    Play(info, weapon, 0x21, 0.0f, np);
                Camera(0x49, start: true);
                break;
            case 0x1f:
                PlayIfHas(info, weapon, 0x22, 0.0f, np);
                Camera(0x49, start: false);
                break;
            case 0x20:
                if (!Has(weapon, 0x23))
                    PlayIfHas(info, weapon, 0x20, 0.0f, np);
                else
                    Play(info, weapon, 0x23, 0.0f, np);
                break;
            case 0x21:
                if (!Has(weapon, 0x23))
                {
                    if (!Has(weapon, 0x20))
                        PlayIdle(ps, info, weapon, 0.0f, np);
                    else
                        Play(info, weapon, 0x21, 0.0f, np);
                }
                else
                    Play(info, weapon, 0x24, 0.0f, np);
                Camera(0x49, start: true);
                break;
            case 0x22:
                if (!Has(weapon, 0x25))
                    PlayIfHas(info, weapon, 0x22, 0.0f, np);
                else
                    Play(info, weapon, 0x25, 0.0f, np);
                Camera(0x49, start: false);
                break;
            case 0x23:
                if ((host.SessionMode & 0x10) == 0 || !Has(weapon, 0x26))
                    PlayIdle(ps, info, weapon, 0.0f, np);
                else
                    Play(info, weapon, 0x26, 0.0f, np);
                break;
            case 0x24:
                if ((host.SessionMode & 0x10) == 0 || !Has(weapon, 0x27))
                    PlayIdle(ps, info, weapon, 0.0f, np);
                else
                    Play(info, weapon, 0x27, 0.0f, np);
                break;
            case 0x25:
                if ((host.SessionMode & 0x10) == 0 || !Has(weapon, 0x28))
                    PlayIdle(ps, info, weapon, 0.0f, np);
                else
                    Play(info, weapon, 0x28, 0.0f, np);
                break;
            case 0x26: Play(info, weapon, 0x29, 0.0f, np); break;
            case 0x27: Play(info, weapon, 0x2a, 0.0f, np); break;
            case 0x28: Play(info, weapon, 0x2b, 0.0f, np); break;
            case 0x29: Play(info, weapon, 5, 0.0f, np); break;
            case 0x2a: Play(info, weapon, 0x3a, 0.0f, np); break;
            case 0x2b: Play(info, weapon, 0x3b, 0.0f, np); break;
            case 0x2c: Play(info, weapon, 0x3c, 0.0f, np); break;
            case 0x2d: Play(info, weapon, 0x38, 0.0f, np); break;
            case 0x2e: Play(info, weapon, 0x39, 0.0f, np); break;
            case 0x2f:
                PlayOrIdle(ps, info, weapon, 0x41, np);
                Camera(0x4a, start: true);
                break;
            case 0x30:
                PlayOrIdle(ps, info, weapon, 0x42, np);
                Camera(0x4b, start: true);
                break;
            case 0x31:
                PlayOrIdle(ps, info, weapon, 0x43, np);
                Camera(0x4c, start: true);
                break;
            case 0x32:
                if (!Has(weapon, 0x44))
                    PlayOrIdle(ps, info, weapon, 0x41, np);
                else
                    Play(info, weapon, 0x44, 0.0f, np);
                Camera(0x4a, start: true);
                break;
            case 0x33:
                if (!Has(weapon, 0x45))
                    PlayOrIdle(ps, info, weapon, 0x42, np);
                else
                    Play(info, weapon, 0x45, 0.0f, np);
                Camera(0x4b, start: true);
                break;
            case 0x34:
                if (!Has(weapon, 0x46))
                    PlayOrIdle(ps, info, weapon, 0x43, np);
                else
                    Play(info, weapon, 0x46, 0.0f, np);
                Camera(0x4c, start: true);
                break;
            case 0x35:
                PlayOrIdle(ps, info, weapon, 0x47, np);
                break;
            case 0x36:
                if (!Has(weapon, 0x48) || !host.MantleDoAnim(ps))
                    PlayIdle(ps, info, weapon, 0.0f, np);
                else
                    Play(info, weapon, 0x48, 0.0f, np);
                if (Has(weapon, 0x4d) && host.MantleDoAnim(ps))
                    host.StartCameraAnim(weapon, 0x4d);
                break;
            case 0x38: PlayIfHas(info, weapon, 0x2c, 0.0f, np); break;
            case 0x39: PlayIfHas(info, weapon, 0x2d, f, np); break;
            case 0x3a: PlayIfHas(info, weapon, 0x2e, f, np); break;
            case 0x3b: PlayIfHas(info, weapon, 0x2f, f, np); break;
            case 0x3c: PlayIfHas(info, weapon, 0x30, f, np); break;
            case 0x3d: PlayIfHas(info, weapon, 0x31, 0.0f, np); break;
            case 0x3e:
                if (!Has(weapon, 0x32))
                    PlayIfHas(info, weapon, 0x2c, 0.0f, np);
                else
                    Play(info, weapon, 0x32, 0.0f, np);
                break;
            case 0x3f:
                if (!Has(weapon, 0x33))
                    PlayIfHas(info, weapon, 0x2d, f, np);
                else
                    Play(info, weapon, 0x33, f, np);
                break;
            case 0x40:
                if (!Has(weapon, 0x34))
                    PlayIfHas(info, weapon, 0x2e, f, np);
                else
                    Play(info, weapon, 0x34, f, np);
                break;
            case 0x41:
                if (!Has(weapon, 0x35))
                    PlayIfHas(info, weapon, 0x2f, f, np);
                else
                    Play(info, weapon, 0x35, f, np);
                break;
            case 0x42:
                if (!Has(weapon, 0x36))
                    PlayIfHas(info, weapon, 0x30, f, np);
                else
                    Play(info, weapon, 0x36, f, np);
                break;
            case 0x43:
                if (!Has(weapon, 0x37))
                    PlayIfHas(info, weapon, 0x31, 0.0f, np);
                else
                    Play(info, weapon, 0x37, 0.0f, np);
                break;
            default:
                PlayIdleInternal(ps, info, weapon, 0.0f, np, 0, EmptyIdleSlot, IdleSlot);
                host.Print($"WeaponRunXModelAnims: Unknown weapon animation {ps.WeapAnim & unchecked((int)0xfffffbff)}\n");
                break;
        }
        return true;
    }

    /// <summary>The melee animation variants: slots 9.. up to the number the weapon has (1 to 4), one picked at random.</summary>
    void MeleeVariant(T6ViewModelInfo info, uint weapon, bool np)
    {
        int count = 1;
        if (Has(weapon, 10))
        {
            count = 2;
            if (Has(weapon, 11))
            {
                count = 3;
                if (Has(weapon, 12))
                    count = 4;
            }
        }
        int pick = host.Irand(0, count);
        Play(info, weapon, pick + 9, 0.0f, np);
    }
}
