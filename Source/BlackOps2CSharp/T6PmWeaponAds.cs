namespace T6.Game;

// PM_Weapon: aim down sight, spin, scope zoom, hold breath, quick scope, aim spread.

internal sealed partial class T6PmWeapon
{
    /// <summary>DiffTrack (server 0x006f5560): the step toward the target, the target itself when close or overshooting.</summary>
    internal static float DiffTrack(float target, float current, float rate, float deltaTime)
    {
        float delta = target - current;
        float step = delta * rate * deltaTime;
        float distance = MathF.Abs(delta);
        // delta_min (0.001, the server's initialized data image); a NaN step falls through to the target (retail ja).
        if (T6PmoveSingle.DeltaMin < distance)
        {
            if (!(distance < MathF.Abs(step)))
                return step + current;
        }
        return target;
    }

    // ===== PM_IsAdsAllowed (server 0x00863490) =====
    bool IsAdsAllowed(T6Pmove pm, T6Pml pml)
    {
        var ps = pm.Ps;
        switch (ps.PmType)
        {
            case 1:
                if ((ps.LinkFlags & 4) != 0)
                    return true;
                if (pml.AlmostGroundPlane != 0)
                    return false;
                break;
            case 5:
            case 6:
            case 10:
            case 0xb:
                if ((ps.LinkFlags & 4) != 0)
                    return true;
                if ((ps.EFlags & 0x4000) == 0)
                    return false;
                if ((ps.EFlags2 & 0x10000000) == 0)
                    return false;
                break;
        }
        if ((ps.OtherFlags & 4) == 0)
            return false;
        uint weapon = host.PlayerWeapon(pm);
        var def = Def(weapon);
        if (!def.aimDownSight || (3 < ps.Waterlevel && ps.PmType != 1))
            return false;
        int s = ps.Weaponstate;
        if (T6WeaponStates.IsOffhand(s))
            return false;
        if (T6WeaponStates.IsRiotshield(s))
            return false;
        bool dropRaise = s >= 1 && s <= 5;
        if (dropRaise)
        {
            if (s != 2 && s != 5)
                return false;
            if (!T6BgWeapons.IsAltWeaponAdsOnly(defs, weapon))
                return false;
        }
        if ((s < 0x31 || 0x33 < s) && (ps.PmFlags & T6PmFlags.Mantle) == 0 && (ps.WeapFlags & T6WeapFlag.AdsDisabled) == 0 &&
            (!def.noAdsWhenMagEmpty || T6BgWeaponsAmmo.GetAmmoInClip(defs, ps, weapon) != 0))
            return true;
        return false;
    }

    // ===== PM_UpdateAimDownSightFlag (server 0x008635e0) =====
    public void UpdateAimDownSightFlag(T6Pmove pm, T6Pml pml)
    {
        var ps = pm.Ps;
        ps.PmFlags &= 0xffffffef;
        bool allowed = IsAdsAllowed(pm, pml);
        uint bits = pm.Cmd.ButtonBits0;
        if (!host.IsClientConsole && Bit(bits, 0x1e) && !Bit(bits, 7) &&
            (T6BgWeapons.GetOverlayReticle(defs, ps.WeaponData) == T6OverlayReticle.WEAPOVERLAYRETICLE_NONE || !Bit(bits, 0x12)))
        {
            MoveWeaponsExitAds(ps);
            allowed = false;
        }
        if (Bit(bits, 0x14) && allowed)
        {
            uint flags = ps.PmFlags;
            if ((flags & T6PmFlags.Prone) != 0 &&
                (T6BgWeapons.GetOverlayReticle(defs, ps.WeaponData) == T6OverlayReticle.WEAPOVERLAYRETICLE_NONE || ps.FWeaponPosFrac < 1.0f))
            {
                if (Bit(pm.Oldcmd.ButtonBits0, 0x14))
                {
                    if (pm.Cmd.Forwardmove != 0)
                        return;
                    if (pm.Cmd.Rightmove != 0)
                        return;
                }
                ps.PmFlags = flags | 0x210;
                return;
            }
            ps.PmFlags = flags | 0x10;
        }
    }

    static void MoveWeaponsExitAds(T6PlayerState ps) => T6MoveWeapons.ExitAimDownSight(ps);

    // ===== PM_UpdateAimDownSightLerp (server 0x00864290) =====
    public void UpdateAimDownSightLerp(T6Pmove pm, T6Pml pml)
    {
        var ps = pm.Ps;
        uint weapon = host.PlayerWeapon(pm);
        var variant = Variant(weapon);
        var def = Def(weapon);
        if ((ps.EFlags2 & 0x40000) != 0 && 0.0f < ps.FWeaponPosFrac)
        {
            MoveWeaponsExitAds(ps);
            ps.FWeaponPosFrac = 0.0f;
            ps.AdsDelayTime = 0;
            return;
        }
        if ((ps.LinkFlags & 4) != 0)
        {
            ps.FWeaponPosFrac = (ps.PmFlags & T6PmFlags.Ads) != 0 ? 1.0f : 0.0f;
            ps.AdsDelayTime = 0;
            return;
        }
        if (dvars.PlayerScopeExitOnDamage && ps.DamageCount != 0 && def.overlayReticle != T6OverlayReticle.WEAPOVERLAYRETICLE_NONE)
        {
            MoveWeaponsExitAds(ps);
            ps.FWeaponPosFrac = 0.0f;
            ps.AdsDelayTime = 0;
            return;
        }
        if (!def.aimDownSight)
        {
            ps.FWeaponPosFrac = 0.0f;
            ps.AdsDelayTime = 0;
            return;
        }
        bool wantsAds = false;
        bool segmentedLike = T6BgWeapons.IsSegmentedReload(defs, weapon) ||
                             ((ps.EFlags & 0x4000) != 0 && T6BgWeaponsPs.WeaponUsedOnVehicle(dvars));
        int s = ps.Weaponstate;
        int transTime = def.iPositionReloadTransTime;
        bool transPending = ps.WeaponTime != transTime && -1 < ps.WeaponTime - transTime;
        if ((!def.bReloadWhileAds &&
             ((!segmentedLike && s == 0xb && transPending) ||
              (segmentedLike && ((s >= 0xb && s <= 0xf) || (s == 0x10 && transPending))))) ||
            (!def.bRechamberWhileAds && (s == 7 || s == 8)))
            wantsAds = false;
        else if ((ps.EFlags & 0x4000) == 0 || ps.VehiclePos < 1 || 4 < ps.VehiclePos || ps.Leanf <= 0.0f)
        {
            if ((ps.PmFlags & T6PmFlags.Ads) != 0)
                wantsAds = true;
        }
        else
            wantsAds = false;
        if (def.adsFireOnly &&
            (ps.WeaponDelay != 0 ||
             (FireType(weapon) == T6FireType.WEAPON_FIRETYPE_STACKED && (ps.WeapFlags & T6WeapFlag.TriggerPullPendingRight) != 0)) &&
            (ps.Weaponstate == 6 || ps.Weaponstate == 0x28))
            wantsAds = true;
        bool notFullAds = ps.FWeaponPosFrac != 1.0f;
        int exitDelay = dvars.PlayerAdsExitDelay;
        bool retract;
        if (notFullAds || wantsAds || exitDelay < 1)
        {
            ps.AdsDelayTime = 0;
            retract = !wantsAds;
        }
        else
        {
            if (ps.AdsDelayTime == 0)
                ps.AdsDelayTime = pm.Cmd.ServerTime + exitDelay;
            if (ps.AdsDelayTime <= pm.Cmd.ServerTime)
            {
                ps.AdsDelayTime = 0;
                retract = true;
            }
            else
            {
                wantsAds = true;
                retract = false;
            }
        }
        if (retract)
        {
            if (ps.FWeaponPosFrac == 0.0f)
                return;
        }
        else if (ps.FWeaponPosFrac == 1.0f)
            return;

        var (scaleIn, scaleOut) = T6BgWeapons.GetADSTransTimeScales(defs, weapon);
        float rate = wantsAds ? variant.fOOPosAnimLength[0] / scaleIn : -(variant.fOOPosAnimLength[1] / scaleOut);
        if (HasPerk(ps, 0xf) && def.playerAnimType != defs.PlayerAnimTypeSniper &&
            def.playerAnimType != defs.PlayerAnimTypeSniperRearclip)
            rate = rate / dvars.PerkWeapAdsMultiplier;
        if ((ps.EFlags & 0x4000) != 0)
        {
            rate = 0.0033333334f;
            if (ps.VehiclePos == 0)
                rate = 0.002f;
            if (!wantsAds)
                rate = -rate;
        }
        float frac = (float)pml.Msec * rate + ps.FWeaponPosFrac;
        float high = 1.0f;
        if (frac - 1.0f < 0.0f)
            high = frac;
        float result = 0.0f;
        if (-frac < 0.0f)
            result = high;
        ps.FWeaponPosFrac = result;
    }

    // ===== PM_UpdateSpinLerp (server 0x00863890) =====
    public void UpdateSpinLerp(T6Pmove pm, T6Pml pml)
    {
        var ps = pm.Ps;
        uint weapon = host.PlayerWeapon(pm);
        var def = Def(weapon);
        int fireType = FireType(weapon);
        if (fireType == T6FireType.WEAPON_FIRETYPE_MINIGUN)
        {
            uint bits = pm.Cmd.ButtonBits0;
            float rate;
            int time;
            if (!Bit(bits, 0x14) && (int)bits >= 0)
            {
                ps.EFlags2 &= 0xffbfffff;
                time = def.iSpinDownTime;
                rate = -1.0f;
            }
            else
            {
                ps.EFlags2 |= 0x400000;
                time = def.iSpinUpTime;
                rate = 1.0f;
            }
            float lerp = (float)pml.Msec * (rate / (float)time) + ps.WeaponSpinLerp;
            float high = 1.0f;
            if (lerp - 1.0f < 0.0f)
                high = lerp;
            float result = 0.0f;
            if (-lerp < 0.0f)
                result = high;
            ps.WeaponSpinLerp = result;
            return;
        }
        if (fireType != T6FireType.WEAPON_FIRETYPE_JETGUN)
        {
            ps.WeaponSpinLerp = 0.0f;
            return;
        }
        int s = ps.Weaponstate;
        float spin;
        if (T6WeaponStates.IsRaiseOrDrop(s))
        {
            spin = 0.0f;
            ps.EFlags2 &= 0xffbfffff;
        }
        else if (0.0f < (float)def.iSpinUpTime)
        {
            if (!Attack(pm.Cmd) || PlayerWeaponOverheating(pm, ps.WeaponData))
            {
                ps.EFlags2 &= 0xffbfffff;
                spin = -1.0f / (float)def.iSpinDownTime;
            }
            else
            {
                ps.EFlags2 |= 0x400000;
                spin = 1.0f / (float)def.iSpinUpTime;
            }
        }
        else if (Attack(pm.Cmd) && !PlayerWeaponOverheating(pm, ps.WeaponData))
        {
            ps.EFlags2 |= 0x400000;
            spin = 0.5f;
        }
        else
        {
            spin = -0.5f;
            ps.EFlags2 &= 0xffbfffff;
        }
        // The jet gun's lerp runs in [-1, 0]: msec * DCONSTr_polygonOffsetScale (-1.0) * spin accumulates onto it.
        float next = (float)pml.Msec * -1.0f * spin + ps.WeaponSpinLerp;
        float clamped = next;
        if (0.0f <= next)
            clamped = 0.0f;
        if (-1.0f - next < 0.0f)
        {
            ps.WeaponSpinLerp = clamped;
            return;
        }
        ps.WeaponSpinLerp = -1.0f;
    }

    // ===== BG_PlayerWeaponGetADSSelect (server 0x004179c0) =====
    static int GetAdsSelect(T6PlayerState ps, uint weapon)
    {
        if (weapon != 0 && (weapon & 0xff) != 0)
        {
            var held = T6BgWeaponsPs.GetHeldWeapon(ps, weapon);
            if (held != null)
                return held.AdsZoomSelect;
        }
        return 0;
    }

    // ===== PM_UpdateScopeZoom (server 0x00863700) =====
    void UpdateScopeZoom(T6Pmove pm)
    {
        var ps = pm.Ps;
        uint weapon = ps.WeaponData;
        var variant = Variant(weapon);
        bool variableZoom = (defs.AttachmentOrNull(weapon, 0) is null && (variant.iAttachments & 0x20000000) != 0) ||
                            T6Bg.Attachment(weapon, 0) == T6AttachmentType.ATTACHMENT_VZOOM ||
                            T6Bg.Attachment(weapon, 1) == T6AttachmentType.ATTACHMENT_VZOOM ||
                            T6Bg.Attachment(weapon, 2) == T6AttachmentType.ATTACHMENT_VZOOM;
        if (!variableZoom)
            return;
        int serverTime = pm.Cmd.ServerTime;
        bool zoomButton = (pm.Cmd.ButtonBits0 & 0x20000000) != 0;
        if (!ps.AdsZoomLatchState && 0x28 < serverTime - ps.AdsZoomLatchTime && zoomButton && 1.0f <= ps.FWeaponPosFrac)
        {
            ps.AdsPrevZoomSelect = GetAdsSelect(ps, ps.WeaponData);
            ps.AdsPrevZoomSelectTime = serverTime;
            if (dvars.CgUseWeaponBasedVariableZoom)
            {
                if (!T6BgWeaponsPs.PlayerWeaponIncrementADSSelect(ps, ps.WeaponData))
                    return;
            }
            else
                ps.AdsZoomSelect += 1;
            ps.AdsZoomLatchState = true;
            ps.AdsZoomLatchTime = serverTime;
            AddEvent(ps, T6Event.EV_SCOPE_ZOOM);
            return;
        }
        if (0x28 < serverTime - ps.AdsZoomLatchTime && !zoomButton &&
            T6BgWeapons.GetOverlayReticle(defs, ps.WeaponData) != T6OverlayReticle.WEAPOVERLAYRETICLE_NONE &&
            1.0f <= ps.FWeaponPosFrac)
        {
            ps.AdsZoomLatchState = false;
            ps.AdsZoomLatchTime = serverTime;
        }
    }

    // ===== PM_UpdateHoldBreath (server 0x00864770) =====
    void UpdateHoldBreath(T6Pmove pm, T6Pml pml)
    {
        var ps = pm.Ps;
        uint view = ViewmodelWeapon(ps);
        var def = Def(view);
        int hold = T6PmoveMath.Cvttss2si(dvars.PlayerBreathHoldTime * 1000.0f);
        float gasp = dvars.PlayerBreathGaspTime * 1000.0f;
        if (Bit(ps.Perks0, 0x1e) || WeaponHasPerk(ViewmodelWeapon(ps), 0x1e))
            hold += T6PmoveMath.Cvttss2si(dvars.PerkExtraBreath * 1000.0f);
        if (hold < 1 || def.bAirburstWeapon)
        {
            ps.WeapFlags &= ~T6WeapFlag.HoldingBreath;
            ps.HoldBreathTimer = 0;
            ps.HoldBreathScale = 1.0f;
            return;
        }
        bool toTimer;
        if (ps.FWeaponPosFrac == 1.0f && def.weapClass != T6WeapClass.WEAPCLASS_ITEM && def.bHoldBreathToSteady)
        {
            if (Bit(pm.Cmd.ButtonBits0, 0x12))
            {
                toTimer = true;
                bool clear = false;
                if (0 < ps.QuickScopeTimer && dvars.BgAqs)
                    clear = true;
                else if ((pm.SessionModeState & 0x10) != 0 && HasPerk(ps, 7))
                    clear = true;
                if (clear)
                {
                    ps.WeapFlags &= ~T6WeapFlag.HoldingBreath;
                }
                else if (ps.HoldBreathTimer == 0)
                    ps.WeapFlags |= T6WeapFlag.HoldingBreath;
            }
            else
            {
                toTimer = true;
                ps.WeapFlags &= ~T6WeapFlag.HoldingBreath;
            }
        }
        else
        {
            toTimer = true;
            ps.WeapFlags &= ~T6WeapFlag.HoldingBreath;
        }
        _ = toTimer;
        uint flags = ps.WeapFlags;
        uint holding = flags & T6WeapFlag.HoldingBreath;
        if (holding == 0)
            ps.HoldBreathTimer -= pml.Msec;
        else
            ps.HoldBreathTimer += pml.Msec;
        if (ps.HoldBreathTimer < 0)
            ps.HoldBreathTimer = 0;
        int gaspTime = T6PmoveMath.Cvttss2si(gasp);
        if (holding != 0 && hold < ps.HoldBreathTimer)
        {
            ps.HoldBreathTimer = gaspTime + hold;
            ps.WeapFlags = flags & ~T6WeapFlag.HoldingBreath;
        }
        float target;
        float lerp;
        if ((ps.WeapFlags & T6WeapFlag.HoldingBreath) == 0)
        {
            int timer = ps.HoldBreathTimer;
            // fild timer / fidiv (gasp + hold) stored as a float, then (scale - 1) * ratio + 1 on the x87 stack
            float ratio = (float)((double)timer / (double)(gaspTime + hold));
            target = (float)(((double)dvars.PlayerBreathGaspScale - 1.0) * (double)ratio + 1.0);
            lerp = dvars.PlayerBreathGaspLerp;
        }
        else
        {
            target = 0.0f;
            lerp = dvars.PlayerBreathHoldLerp;
        }
        ps.HoldBreathScale = DiffTrack((target - 1.0f) * ps.FWeaponPosFrac + 1.0f, ps.HoldBreathScale, lerp, pml.Frametime);
    }

    // ===== PM_UpdateSwayPrediction (server 0x0086d760) =====
    void UpdateSwayPrediction(T6PlayerState ps, float frametime)
    {
        if (ps.FWeaponPosFrac != 0.0f)
        {
            uint view = ViewmodelWeapon(ps);
            if ((view & 0xff) != 0)
            {
                IncrementViewMovementIdleTime(ps, frametime);
                IncrementWeaponMovementIdleTime(ps, frametime, ref ps.WeaponIdleTime);
            }
        }
    }

    // ===== BG_IncrementViewMovementIdleTime (server 0x0086d650) =====
    void IncrementViewMovementIdleTime(T6PlayerState ps, float frametime)
    {
        uint view = ViewmodelWeapon(ps);
        if (T6BgWeapons.GetOverlayReticle(defs, view) != T6OverlayReticle.WEAPOVERLAYRETICLE_NONE)
        {
            var def = Def(ViewmodelWeapon(ps));
            float idleSpeed = !def.aimDownSight
                ? def.hipIdleSpeed
                : (def.adsIdleSpeed - def.hipIdleSpeed) * ps.FWeaponPosFrac + def.hipIdleSpeed;
            ps.WeaponIdleTime += T6PmoveMath.Cvttss2si(ps.HoldBreathScale * frametime * 1000.0f * idleSpeed);
        }
    }

    // ===== BG_IncrementWeaponMovementIdleTime (server 0x0086d6d0) =====
    void IncrementWeaponMovementIdleTime(T6PlayerState ps, float frametime, ref int weaponIdleTime)
        => IncrementWeaponMovementIdleTime(defs,ps,frametime,ref weaponIdleTime);

    internal static void IncrementWeaponMovementIdleTime(IT6WeaponDefs defs,T6PlayerState ps,float frametime,ref int weaponIdleTime)
    {
        var def = defs.Def(T6BgWeaponsPs.GetViewmodelWeapon(defs,ps));
        float idleSpeed = !def.aimDownSight
            ? def.hipIdleSpeed
            : (def.adsIdleSpeed - def.hipIdleSpeed) * ps.FWeaponPosFrac + def.hipIdleSpeed;
        float breath = ps.HoldBreathScale;
        if (1.0f < breath)
            breath = (breath - 1.0f) * 0.5f + 1.0f;
        weaponIdleTime += T6PmoveMath.Cvttss2si(breath * frametime * 1000.0f * idleSpeed);
    }

    // ===== PM_UpdateQuickScope (server 0x00864b30) =====
    void UpdateQuickScope(T6Pmove pm, T6Pml pml, float oldWeaponFrac)
    {
        var ps = pm.Ps;
        var def = Def(ps.WeaponData);
        int period = T6PmoveMath.Cvttss2si(def.fAntiQuickScopeTime * 1000.0f);
        if (period < 1 || !Variant(ps.WeaponData).bAntiQuickScope)
        {
            ps.QuickScopeScale = 1.0f;
            ps.QuickScopeTimer = 0;
            return;
        }
        float frac = ps.FWeaponPosFrac;
        if (oldWeaponFrac <= frac)
        {
            if (T6PmoveSingle.DeltaMin <= frac)
            {
                if (1.0f <= frac)
                    ps.QuickScopeTimer -= pml.Msec;
                else
                    ps.QuickScopeTimer = period;
            }
            else
                ps.QuickScopeTimer = 0;
        }
        else
            ps.QuickScopeTimer = 0;
        if (ps.QuickScopeTimer < 0)
            ps.QuickScopeTimer = 0;
        int timer = ps.QuickScopeTimer;
        float scale = def.fAntiQuickScopeScale;
        float rate = dvars.PlayerBreathGaspLerp;
        float tracked = DiffTrack(((((float)timer / (float)period) * (scale - 1.0f) + 1.0f) - 1.0f) * frac + 1.0f,
            ps.QuickScopeScale, rate, pml.Frametime);
        ps.QuickScopeScale = tracked;
        if (tracked < 1.0f)
            ps.QuickScopeScale = 1.0f;
    }

    // ===== PM_UpdateAirburstLase (server 0x00864aa0) =====
    void UpdateAirburstLase(T6Pmove pm)
    {
        var ps = pm.Ps;
        bool lase;
        if ((ps.LinkFlags & 4) == 0)
        {
            if (ps.FWeaponPosFrac != 1.0f || !Def(ps.WeaponData).bAirburstWeapon)
                lase = false;
            else
                lase = Bit(pm.Cmd.ButtonBits1, 0xb);
        }
        else
            lase = Def(ps.WeaponData).bAirburstWeapon;
        if (lase)
        {
            ps.EFlags2 |= 0x2000;
            return;
        }
        if ((ps.EFlags2 & 0x2000) != 0)
            ps.EFlags2 &= 0xffffdfff;
    }

    // ===== PM_AddQuickScopeSpread (server 0x008677d0) =====
    float AddQuickScopeSpread(T6PlayerState ps)
    {
        if (dvars.BgAqs && 1.0f < ps.QuickScopeScale)
        {
            var def = Def(ps.WeaponData);
            if (ps.AimSpreadScale <= def.fAntiQuickScopeSpreadMax &&
                ps.QuickScopeTimer == T6PmoveMath.Cvttss2si(def.fAntiQuickScopeTime * 1000.0f))
                return (ps.QuickScopeScale - 1.0f) * def.fAntiQuickScopeSpreadMultiplier;
        }
        return 0.0f;
    }

    // ===== PM_AdjustAimSpreadScale (server 0x00867870) =====
    // The hip fire spread decays every frame and grows with turning (cmd - oldcmd angles) and movement. The turn and
    // movement growth are x87 expression chains (double precision) stored to a float local, as the retail compiler left them.
    public void AdjustAimSpreadScale(T6Pmove pm, T6Pml pml)
    {
        var ps = pm.Ps;
        var def = Def(ps.WeaponData);
        float decay = def.fHipSpreadDecayRate;
        float decayStep = 1.0f;
        float standFrac = 1.0f;
        if (decay != 0.0f)
        {
            float spreadOverride = (float)ps.SpreadOverride;
            standFrac = (spreadOverride - def.fHipSpreadStandMin) / (def.hipSpreadStandMax - def.fHipSpreadStandMin);
            bool skip = false;
            if (ps.GroundEntityNum == 0x3ff && ps.PmType != 1)
                decay = decay * 0.5f;
            else
            {
                float multiplier = 0, min = 0, max = 0;
                if ((ps.EFlags & 8) == 0)
                {
                    if ((ps.EFlags & 4) == 0)
                        skip = true;
                    else
                    {
                        multiplier = def.fHipSpreadDuckedDecay;
                        min = def.fHipSpreadDuckedMin;
                        max = def.hipSpreadDuckedMax;
                    }
                }
                else
                {
                    multiplier = def.fHipSpreadProneDecay;
                    min = def.fHipSpreadProneMin;
                    max = def.hipSpreadProneMax;
                }
                if (!skip)
                {
                    decay = decay * multiplier;
                    standFrac = (spreadOverride - min) / (max - min);
                }
            }
            if (ps.SpreadOverrideState == 1)
                decayStep = pml.Frametime * decay / standFrac;
            else
            {
                decayStep = pml.Frametime * decay;
                bool grow;
                if (ps.FWeaponPosFrac == 1.0f)
                {
                    grow = dvars.BgAqs && ps.QuickScopeTimer != 0;
                    if (!grow && dvars.AdsZeroSpread)
                        ps.AimSpreadScale = 0.0f;
                }
                else
                    grow = true;
                if (grow)
                {
                    float growth = AddQuickScopeSpread(ps);
                    float turnAdd = def.fHipSpreadTurnAdd;
                    if (turnAdd != 0.0f)
                    {
                        float inverseFrametime = 1.0f / pml.Frametime;
                        for (int i = 0; i < 2; ++i)
                        {
                            int now = i == 0 ? pm.Cmd.AnglesPitch : pm.Cmd.AnglesYaw;
                            int before = i == 0 ? pm.Oldcmd.AnglesPitch : pm.Oldcmd.AnglesYaw;
                            float turns = ((float)now * 0.0054931640625f - (float)before * 0.0054931640625f) * 0.0027777778f;
                            double wrapped = ((double)turns - (double)MathF.Floor(turns + 0.5f)) * 360.0;
                            float wrappedFloat = (float)wrapped;
                            growth = (float)((double)MathF.Abs(wrappedFloat) * (double)0.01f * turnAdd * inverseFrametime + growth);
                        }
                    }
                    if (def.fHipSpreadMoveAdd != 0.0f)
                    {
                        if (pm.Cmd.Forwardmove != 0 || pm.Cmd.Rightmove != 0)
                        {
                            float speedSquared = ps.Velocity.X * ps.Velocity.X + ps.Velocity.Y * ps.Velocity.Y;
                            float threshold = dvars.BgAimSpreadMoveSpeedThreshold;
                            if (threshold * threshold < speedSquared)
                            {
                                double speed = Math.Sqrt(speedSquared); // _sqrtf is fld / fsqrt: the root stays a 53-bit value
                                growth = (float)(speed * def.fHipSpreadMoveAdd / (double)ps.Speed + growth);
                            }
                        }
                        if ((ps.EFlags & 0x4000) != 0 && T6BgWeaponsPs.WeaponUsedOnVehicle(dvars))
                            throw new T6WeaponTrap(0x00867be4, "PM_AdjustAimSpreadScale on a vehicle weapon: the pmove handlers' getEntityVelocity / getVehicleTypeString are not ported");
                    }
                    if (ps.GroundEntityNum == 0x3ff && ps.PmType != 1)
                        growth = growth + 1.28f + 1.28f;
                    growth = pml.Frametime * growth;
                    if (0.0f < growth)
                    {
                        ps.AimSpreadScale = growth * 255.0f + ps.AimSpreadScale;
                        goto clampOverride;
                    }
                }
            }
        }
        ps.AimSpreadScale = ps.AimSpreadScale - decayStep * 255.0f;
    clampOverride:
        if (ps.SpreadOverrideState == 1)
        {
            float scaled = ps.AimSpreadScale * standFrac;
            if (scaled < 255.0f)
            {
                ps.SpreadOverrideState = 0;
                ps.AimSpreadScale = scaled;
            }
        }
        if (0.0f <= ps.AimSpreadScale)
        {
            if (255.0f < ps.AimSpreadScale)
                ps.AimSpreadScale = 255.0f;
            return;
        }
        ps.AimSpreadScale = 0.0f;
    }
}
