namespace T6.Game;

// ============================================================================
// PM_Weapon: the shared player weapon state machine (bg_weapons.obj / bg_pmove.obj of the retail dedicated server, the
// recovered source Engine/src/CIL_library/source_part98..102.cpp and Game/Shared/src/BG/bg_weapons.cpp). The server's
// ClientThink and the client's prediction run the same code on the playerState; the 1:1 port is here, split by family:
//   T6PmWeapon.cs          the context, PM_Weapon / PM_Weapon_Turret / PM_Weapon_WeaponTimeAdjust
//   T6PmWeaponChange.cs    weapon change: drop, raise, switch
//   T6PmWeaponReload.cs    reload, rechamber, fuel tank
//   T6PmWeaponFire.cs      firing, charge shot, continuous fire, plant, detonate
//   T6PmWeaponOffhand.cs   offhand (grenades), melee, grenade throw
//   T6PmWeaponStates.cs    sprint, dive-to-prone, slide, deploy, crawl, riotshield, mantle, swim
//   T6PmWeaponAds.cs       aim down sight, spin, scope zoom, hold breath, quick scope, spread
// Every routine keeps the retail control flow; the playerState is the managed T6PlayerState (the server bridges it to
// game memory around the call). What the retail code reaches outside the playerState goes through one seam:
// <see cref="IT6PmWeaponHost"/> (the traces, the animation script, the console, the host migration flag).
// ============================================================================

/// <summary>
/// playerState_s.weapFlags bits (the low dword; the high dword is untouched by every PM_Weapon routine). The role of each is
/// evidenced by the retail routine named in its comment.
/// </summary>
internal static class T6WeapFlag
{
    /// <summary>A reload the script / game asked for (PM_Weapon_CheckForReload consumes it).</summary>
    public const uint ForcedReload = 0x1;
    /// <summary>The offhand weapon is the one in hand (BG_GetViewmodelWeaponIndex, PM_UpdateGrenadeThrow).</summary>
    public const uint OffhandActive = 0x2;
    /// <summary>Breath held (PM_UpdateHoldBreath).</summary>
    public const uint HoldingBreath = 0x4;
    /// <summary>Aiming at a friendly (PM_Weapon_CheckFriendlyFire, zombies sessions).</summary>
    public const uint FriendlyInSights = 0x8;
    /// <summary>ADS disallowed (PM_IsAdsAllowed).</summary>
    public const uint AdsDisabled = 0x20;
    /// <summary>disableweapons (the GSC builtin).</summary>
    public const uint WeaponsDisabled = 0x80;
    /// <summary>disableoffhandweapons.</summary>
    public const uint OffhandDisabled = 0x100;
    /// <summary>disableweaponcycling (BG_SwitchWeaponsIfEmpty).</summary>
    public const uint CyclingDisabled = 0x200;
    /// <summary>A trigger pull is pending on the right / left gun (UpdatePendingTriggerPull).</summary>
    public const uint TriggerPullPendingRight = 0x400;
    public const uint TriggerPullPendingLeft = 0x800;
    /// <summary>A deployable (mountable) weapon is asked to deploy (PM_Weapon_CheckForDeploy).</summary>
    public const uint DeployRequested = 0x1000;
    /// <summary>The weapon is deployed; also "a weapon change is queued behind the mount" (PM_Weapon_CheckForChangeWeapon).</summary>
    public const uint Deployed = 0x2000;
    /// <summary>The weapon is lowered because the player is underwater (PM_Weapon, PM_WeaponSwimIn).</summary>
    public const uint SwimLowered = 0x4000;
    /// <summary>A TV-guided missile was fired (PM_Weapon_FireWeapon).</summary>
    public const uint TvGuidedFired = 0x10000;
    /// <summary>The second gun reload is pending (PM_Weapon_CheckForReload).</summary>
    public const uint DualReloadLeft = 0x20000;
    /// <summary>The weapon is put away for an offhand use (PM_Weapon_OffHandInit).</summary>
    public const uint HolsteredForOffhand = 0x40000;
    /// <summary>The weapon raise follows an offhand use (PM_Weapon_OffHandEnd, PM_Weapon_CheckForChangeWeapon).</summary>
    public const uint RaiseAfterOffhand = 0x100000;
    /// <summary>A TV-guided missile is in flight (PM_Weapon_StartFiring).</summary>
    public const uint TvGuidedInFlight = 0x200000;
    /// <summary>The held weapon is a riotshield (PM_BeginWeaponChange).</summary>
    public const uint RiotshieldHeld = 0x400000;
    /// <summary>The placement (riotshield / tactical insertion) is blocked (PM_AllowTacticalInsertion).</summary>
    public const uint PlacementBlocked = 0x2000000;
    /// <summary>A charge shot weapon is charging (PM_UpdateChargeShot).</summary>
    public const uint Charging = 0x4000000;
    /// <summary>A zombies friendly-fire override (PM_Weapon_CheckFriendlyFire).</summary>
    public const uint FriendlyFireOverride = 0x40000000;
}

/// <summary>scriptAnimEventTypes_t (T6AnimTables.EventTypes order): the events BG_AnimScriptEvent takes from the weapon code.</summary>
internal static class T6AnimEvent
{
    public const int FireWeapon = 2, DropWeapon = 5, RaiseWeapon = 6, FirstRaiseWeapon = 7, Reload = 8,
        MeleeAttack = 0x10, MeleeLeft = 0x11, KnifeMelee = 0x12, KnifeMeleeCharge = 0x13, PrimeGrenade = 0x24;
}

/// <summary>
/// Weapon state classes the retail code tests with literal ranges (weaponstate_t values, <see cref="T6WeaponState"/>).
/// </summary>
internal static class T6WeaponStates
{
    /// <summary>RAISING .. DROPPING_ALTSWITCH (1..5).</summary>
    public static bool IsRaiseOrDrop(int s) => s >= 1 && s <= 5;
    /// <summary>RELOADING .. RELOAD_QUICK_EMPTY (0xb..0x12).</summary>
    public static bool IsReload(int s) => s >= 0xb && s <= 0x12;
    /// <summary>MELEE_INIT .. MELEE_END (0x13..0x15).</summary>
    public static bool IsMelee(int s) => s >= 0x13 && s <= 0x15;
    /// <summary>OFFHAND_INIT .. OFFHAND_END (0x16..0x1d).</summary>
    public static bool IsOffhand(int s) => s >= 0x16 && s <= 0x1d;
    /// <summary>RIOTSHIELD_PREPARE .. RIOTSHIELD_END (0x1e..0x22).</summary>
    public static bool IsRiotshield(int s) => s >= 0x1e && s <= 0x22;
    /// <summary>DTP_IN .. DTP_OUT (0x31..0x33).</summary>
    public static bool IsDtp(int s) => s >= 0x31 && s <= 0x33;
    /// <summary>CRAWL_IN .. CRAWL_OUT (0x3b..0x40).</summary>
    public static bool IsCrawl(int s) => s >= 0x3b && s <= 0x40;
    /// <summary>FIRING, RECHAMBER_START, RECHAMBERING, CONT_FIRE_LOOP (6, 7, 8, 0x28).</summary>
    public static bool IsFiringOrRechamber(int s) => s == 6 || s == 7 || s == 8 || s == 0x28;
}

/// <summary>The trace_t fields PM_WeaponAllowPlant reads: fraction (+0x10), surface flags (+0x14), contents (+0x18), the hit entity.</summary>
internal readonly record struct T6PlantTrace(float Fraction, uint Sflags, uint Contents, int HitId);

/// <summary>What the retail weapon code reaches outside the playerState and the pmove services.</summary>
internal interface IT6PmWeaponHost
{
    /// <summary>
    /// BG_AnimScriptEvent(pm, event, isContinue, force, &amp;pml->holdrand): the third-person animation script event (a host
    /// without the animation system ignores it, as the movement code's own events do).
    /// </summary>
    void AnimScriptEvent(T6Pmove pm, T6Pml pml, int animEvent, int isContinue, int force);

    /// <summary>
    /// pmoveHandlers[pm->handler].getPlayerWeapon(ps, pm->localClientNum): the weapon the player is using for the aim / spin /
    /// charge computations (the viewmodel weapon, or a vehicle / turret weapon).
    /// </summary>
    uint PlayerWeapon(T6Pmove pm);

    /// <summary>
    /// bg_shellshockParms[shellshockIndex].animation.affect (shellshock_parms_t +0x1d8; PM_Weapon_StartFiring server
    /// 008691b0..008691c3). A host without the shellshock parameter table cannot answer: a loud trap.
    /// </summary>
    bool ShellshockAffectsAnimation(int shellshockIndex) => throw new T6WeaponTrap(0x008691b0,
        "PM_Weapon_StartFiring under shellshock: this host has no bg_shellshockParms");

    /// <summary>CM_TracePointDown's world point trace (the raw trace; <see cref="T6PmWeapon"/> applies the retail hit rule).</summary>
    T6Trace TracePointWorld(System.Numerics.Vector3 start, System.Numerics.Vector3 end, uint contentMask);

    /// <summary>PM_playerTrace (server 0x00846d50): the GJK player-hull trace (PM_AllowTacticalInsertion's clearance test).</summary>
    void PlayerTrace(T6Pmove pm, T6GjkTraceResult results, System.Numerics.Vector3 start, System.Numerics.Vector3 mins,
        System.Numerics.Vector3 maxs, System.Numerics.Vector3 end, int passEntityNum, int contentMask);

    /// <summary>s_mantleAnims (the PLAYER_MANTLE animations Mantle_GetDuration reads), or null while unavailable.</summary>
    IT6MantleAnims? MantleAnims { get; }

    /// <summary>
    /// PM_trace(pm, &amp;trace, start, 0, 0, end, ENTITYNUM_NONE, 0x800a31) as PM_WeaponAllowPlant reads it: the trace through the
    /// pmove handler with the point hull, and the fields of the hit it looks at.
    /// </summary>
    T6PlantTrace PlantTrace(T6Pmove pm, System.Numerics.Vector3 start, System.Numerics.Vector3 end);

    /// <summary>pmoveHandlers[pm-&gt;handler].trace (the handler's box trace, an empty collision context): BG_CanPlaceRiotshield_Box's traces.</summary>
    T6Trace HandlerTrace(System.Numerics.Vector3 start, System.Numerics.Vector3 mins, System.Numerics.Vector3 maxs,
        System.Numerics.Vector3 end, int passEntityNum, uint contentMask);

    /// <summary>The player_standingViewHeight dvar (int).</summary>
    int PlayerStandingViewHeight { get; }

    /// <summary>level.hostMigrationActive (PM_UpdateGrenadeThrow: a migrating host freezes the cook-off).</summary>
    bool HostMigrationActive { get; }

    /// <summary>g_clientPlatform in {PS3, XENON, WIIU} (Com_IsClientConsole).</summary>
    bool IsClientConsole { get; }

    /// <summary>Cbuf_AddText(localClientNum, text).</summary>
    void CbufAddText(int localClientNum, string text);

    /// <summary>Com_Error(ERR_DROP, text).</summary>
    void ComErrorDrop(string text);
}

/// <summary>
/// The shared weapon state machine over a weapon definition store and the weapon dvars. One instance serves every
/// <see cref="T6Pmove"/> of a host (like <see cref="T6PmoveHost"/>): it holds no per-player state.
/// </summary>
internal sealed partial class T6PmWeapon(IT6WeaponDefs defs, T6WeaponDvars dvars, IT6PmWeaponHost host)
{
    readonly IT6WeaponDefs defs = defs ?? throw new ArgumentNullException(nameof(defs));
    readonly T6WeaponDvars dvars = dvars ?? throw new ArgumentNullException(nameof(dvars));
    readonly IT6PmWeaponHost host = host ?? throw new ArgumentNullException(nameof(host));

    /// <summary>The weapon definition store (the accessor the whole weapon code reads).</summary>
    public IT6WeaponDefs Defs => defs;

    // ---- shared primitives ----

    /// <summary>BG_AddPredictableEventToPlayerstate's inline form in the weapon code: no zero filter, ring of four.</summary>
    static void AddEvent(T6PlayerState ps, int ev, int parm = 0) => T6PmoveEvents.AddPredictableEvent(ps, ev, parm);

    /// <summary>~anim &amp; 0x400 | anim: the restart toggle of weapAnim / weapAnimLeft.</summary>
    static int ToggleAnim(int old, int anim) => (~old & 0x400) | anim;

    /// <summary>The right-hand weapon animation, only below pm_type 10 (PM_StartWeaponAnim's gate).</summary>
    static void SetAnim(T6PlayerState ps, int anim)
    {
        if (ps.PmType < 10)
            ps.WeapAnim = ToggleAnim(ps.WeapAnim, anim);
    }

    /// <summary>Both hands, the left one gated again (the "(ps->pm_type &lt; 10) &amp;&amp; (... , ps->pm_type &lt; 10)" pairs).</summary>
    static void SetAnimBoth(T6PlayerState ps, int anim)
    {
        if (ps.PmType < 10)
        {
            ps.WeapAnim = ToggleAnim(ps.WeapAnim, anim);
            if (ps.PmType < 10)
                ps.WeapAnimLeft = ToggleAnim(ps.WeapAnimLeft, anim);
        }
    }

    /// <summary>Reset to the idle animation with the toggle flipped: weapAnim = ~weapAnim &amp; 0x400 (PM_Weapon's idle returns).</summary>
    static void SetIdleAnim(T6PlayerState ps) => SetAnim(ps, 0);

    /// <summary>button_bits bit test: array[n &gt;&gt; 5] &amp; (0x80000000 &gt;&gt; (n &amp; 31)) (the retail bitarray, bit 0 the sign bit of word 0).</summary>
    static bool Down(T6UserCmd cmd, uint button)
    {
        uint word = (button >> 5) == 0 ? cmd.ButtonBits0 : cmd.ButtonBits1;
        return (word & (0x80000000u >> (int)(button & 0x1f))) != 0;
    }

    /// <summary>(array[word] &gt;&gt; shift) &amp; 1: the retail tests of a named button bit.</summary>
    static bool Bit(uint word, int shift) => ((word >> shift) & 1) != 0;

    /// <summary>cmd.button_bits.array[0] &lt; 0: +attack (bit 31 of word 0).</summary>
    static bool Attack(T6UserCmd cmd) => (cmd.ButtonBits0 & 0x80000000u) != 0;

    /// <summary>x87 fistp (round to nearest even) of the value, 0x80000000 when it does not fit (the perk multiplier divisions).</summary>
    static int X87Round(double value)
    {
        double rounded = Math.Round(value, MidpointRounding.ToEven);
        return rounded >= -2147483648.0 && rounded < 2147483648.0 ? (int)rounded : int.MinValue;
    }

    /// <summary>(int)round(x + 2^-30) as the multiplier divisions compile it: fld float, fadd 2^-30 (qword 0x3e10000000000000), fistp.</summary>
    static int RoundWithBias(float value) => X87Round((double)value + 9.313225746154785E-10);

    // The accessors every routine starts with (bg_weaponVariantDefs[weapon &amp; 0xff]->weapDef).
    T6WeaponDef Def(uint weapon) => defs.Def(weapon);
    T6WeaponVariantDef Variant(uint weapon) => defs.Variant(weapon);

    uint DualWieldWeapon(uint weapon) => T6BgWeapons.GetDualWieldWeapon(defs, weapon);
    bool IsDualWield(uint weapon) => T6BgWeapons.IsDualWield(defs, weapon);
    int FireType(uint weapon) => T6BgWeapons.GetFireType(defs, weapon);
    static bool HasPlayerWeapon(T6PlayerState ps, uint weapon) => T6BgWeaponsPs.PlayerHasWeapon(ps, weapon);

    /// <summary>The weapon the hand of the running gun holds: ps.weapon, its dual wield partner for the left gun.</summary>
    uint RunningWeapon(T6PlayerState ps) => ps.BRunLeftGun ? DualWieldWeapon(ps.WeaponData) : ps.WeaponData;

    /// <summary>BG_GetViewmodelWeaponIndex (server 0x00862d00).</summary>
    uint ViewmodelWeapon(T6PlayerState ps) => T6BgWeaponsPs.GetViewmodelWeapon(defs, ps);

    /// <summary>BG_WeaponHasPerk (server bg_perks): the weapon variant's and its attachments' perk bit.</summary>
    readonly uint[] perkScratch_ = new uint[2];

    bool WeaponHasPerk(uint weapon, uint perk)
    {
        perkScratch_[0] = 0;
        perkScratch_[1] = 0;
        T6BgWeapons.GetPerks(defs, weapon, perkScratch_);
        return (perk >> 5) < 2 && (perkScratch_[perk >> 5] & (1u << (int)(perk & 0x1f))) != 0;
    }

    /// <summary>BG_HasPerk (server 0x00428d00): the playerState perk bits, else the viewmodel weapon's.</summary>
    bool HasPerk(T6PlayerState ps, uint perk)
    {
        uint bits = (perk >> 5) switch { 0 => ps.Perks0, 1 => ps.Perks1, 2 => ps.Perks2, _ => ps.Perks3 };
        if ((bits & (1u << (int)(perk & 0x1f))) != 0)
            return true;
        return WeaponHasPerk(ViewmodelWeapon(ps), perk);
    }

    // ---- Mantle helpers over the pmove's movement dvars ----

    bool MantleWeaponEquipped(T6Pmove pm) => T6Mantle.IsWeaponEquipped(pm.Ps, pm.Dvars);
    bool MantleWeaponInactive(T6Pmove pm) => T6Mantle.IsWeaponInactive(pm.Ps, pm.Dvars);

    // ===== PM_Weapon (server 0x0086d880; bg_weapons.cpp:2568) =====
    public void PmWeapon(T6Pmove pm, T6Pml pml)
    {
        var ps = pm.Ps;
        if (ps.BRunLeftGun && !IsDualWield(ps.WeaponData))
            return;
        if (ps.PmType > 9 && (ps.LinkFlags & 4) == 0 && (ps.EFlags2 & 0x10000000) == 0)
        {
            ps.WeaponData = 0;
            return;
        }
        if ((ps.PmFlags & T6PmFlags.WeaponFrozen) != 0)
            return;
        if ((ps.EFlags & 0x300) != 0)
        {
            if ((ps.EFlags2 & 0x10000000) == 0)
                return;
            if (ps.Weaponstate == 0)
                return;
        }

        int delayedAction;
        if (ps.Waterlevel < 4)
        {
            if (ps.Weaponstate == 0x2f)
            {
                ps.Weaponstate = 0x30;
                ps.WeaponTime = 1000;
            }
        }
        else
        {
            if (ps.Weaponstate > 0x1d && ps.Weaponstate < 0x23)
                SetRiotshieldModel(pm, false);
            delayedAction = WeaponTimeAdjust(pm, pml);
            if (!BurstFirePending(ps))
                CheckForMelee(pm, pml, delayedAction);
            int state = ps.Weaponstate;
            if (state == 0x2f)
            {
                if ((ps.WeapFlags & T6WeapFlag.SwimLowered) == 0)
                    return;
                ps.WeapFlags &= ~T6WeapFlag.SwimLowered;
            }
            else if ((state < 0x16 || 0x1c < state) && (state < 0x13 || 0x14 < state))
            {
                ps.WeapFlags |= T6WeapFlag.SwimLowered;
                ps.Weaponstate = 0x2f;
                ps.WeaponDelay = 0;
                ps.WeaponTime = state == 0x30 ? 1000 : 0;
                T6MoveWeapons.ExitAimDownSight(ps);
                ps.FWeaponPosFrac = 0.0f;
                ps.AdsDelayTime = 0;
            }
            else if (state == 0x2f)
            {
                if ((ps.WeapFlags & T6WeapFlag.SwimLowered) == 0)
                    return;
                ps.WeapFlags &= ~T6WeapFlag.SwimLowered;
            }
        }

        float oldWeaponFrac = ps.FWeaponPosFrac;
        if (!T6WeaponStates.IsRaiseOrDrop(ps.Weaponstate))
            ps.WeapFlags &= ~T6WeapFlag.RiotshieldHeld;
        UpdateAimDownSightLerp(pm, pml);
        UpdateSpinLerp(pm, pml);
        UpdateScopeZoom(pm);
        UpdateHoldBreath(pm, pml);
        UpdateSwayPrediction(ps, pml.Frametime);
        UpdateQuickScope(pm, pml, oldWeaponFrac);
        UpdateChargeShot(pm, pml);
        UpdateAirburstLase(pm);

        if (ps.BRunLeftGun)
        {
            if (!CheckForUniversalActionDW(pm, ps))
            {
                ps.WeaponstateLeft = ps.Weaponstate;
                ps.WeaponDelayLeft = 0;
                ps.WeaponTimeLeft = 0;
                ps.WeapAnimLeft = 0x58;
                return;
            }
            if (ps.BRunLeftGun && CheckForUniversalActionDW(pm, ps) && ps.WeapAnimLeft == 0x58)
            {
                ps.WeaponstateLeft = 0;
                ps.WeaponDelayLeft = 0;
                ps.WeaponTimeLeft = 0;
                if (ps.PmType > 9)
                    return;
                ps.WeapAnimLeft = 0x400;
                return;
            }
        }

        if (UpdateGrenadeThrow(pm, ps, pml))
            return;
        UpdatePendingTriggerPull(pm);
        delayedAction = WeaponTimeAdjust(pm, pml);
        if (!BurstFirePending(ps))
        {
            TurretNvgTrigger(pm);
            CheckForSprint(pm);
            CheckForDtp(pm);
            CheckForSlide(pm);
            CheckForDeploy(pm);
            CheckForOffHand(pm, pml);
            CheckForDeployRiotshield(pm);
            CheckForChangeWeapon(pm, pml);
            CheckForReload(pm, pml);
            CheckFuelTime(pm, pml);
            CheckForMelee(pm, pml, delayedAction);
            CheckForDetonation(pm);
            CheckForGrenadeThrowCancel(pm);
            CheckForMantle(pm);
            CheckForContinuousFire(pm, delayedAction);
            CheckForProne(pm);
            if (Bit(pm.Cmd.ButtonBits1, 0xc))
                pm.Ps.AirburstMarkDistance = (uint)pm.Cmd.AirburstMarkDistance;
        }
        if (CheckForRechamber(ps, delayedAction) != 0)
            return;
        int w = ps.Weaponstate;
        if (((ps.PmFlags & T6PmFlags.Prone) != 0 &&
             (pm.Cmd.Forwardmove != 0 || pm.Cmd.Rightmove != 0) && ps.FWeaponPosFrac != 1.0f) ||
            w == 0x13 || w == 0x14 || w == 0x15)
            ps.AimSpreadScale = 255.0f;

        if (!ps.BRunLeftGun)
        {
            if (delayedAction == 0)
            {
                if (ps.WeaponTime != 0)
                    return;
                if (ps.WeaponDelay != 0)
                    return;
            }
        }
        else if (delayedAction == 0)
        {
            if (ps.WeaponTimeLeft != 0)
                return;
            if (ps.WeaponDelayLeft != 0)
                return;
        }

        if (!ps.BRunLeftGun)
        {
            switch (ps.Weaponstate)
            {
                case 1:
                case 2:
                    FinishWeaponRaise(ps);
                    return;
                case 3:
                case 4:
                case 5:
                    FinishWeaponChange(pm, pml, ps.Weaponstate);
                    return;
                case 0xb:
                case 0xc:
                    FinishReload(pm, delayedAction);
                    return;
                case 0xd:
                case 0xe:
                case 0xf:
                    FinishReloadStart(pm, delayedAction);
                    return;
                case 0x10:
                    ps.Weaponstate = 0;
                    if (ps.PmType < 10)
                    {
                        ps.WeapAnim = ~ps.WeapAnim & 0x400;
                        return;
                    }
                    break;
                case 0x13:
                    MeleeFire(ps, 0);
                    return;
                case 0x14:
                    MeleeEnd(ps, 0);
                    return;
                case 0x15:
                case 0x1d:
                case 0x22:
                case 0x26:
                case 0x29:
                case 0x33:
                case 0x34:
                case 0x37:
                case 0x40:
                    T6PmWeaponState.Idle(ps);
                    return;
                case 0x16:
                    OffHandPrepare(pm, pml);
                    return;
                case 0x17:
                    OffHandHold(ps);
                    return;
                case 0x18:
                    OffHand(pm);
                    return;
                case 0x19:
                case 0x23:
                    Detonate(ps, delayedAction);
                    return;
                case 0x1a:
                    OffHandStart(pm, pml);
                    return;
                case 0x1b:
                    OffHandEnd(ps);
                    return;
                case 0x1c:
                    OffHandHoldUse(pm, pml);
                    return;
                case 0x1e:
                    ps.Weaponstate = 0x20;
                    ps.WeaponTime = 0;
                    ps.WeaponDelay = 0;
                    return;
                case 0x1f:
                    Riotshield(pm);
                    return;
                case 0x20:
                    RiotshieldStart(pm, pml);
                    return;
                case 0x24:
                    SprintStateLoop(ps);
                    return;
                case 0x25:
                case 0x2d:
                    return;
                case 0x27:
                    ContinuousFireStateLoop(ps);
                    FireOrRunLeft(pm, pml, delayedAction);
                    return;
                case 0x2a:
                case 0x2b:
                    if (ps.WeaponTime == 0)
                    {
                        ps.Weaponstate = 0;
                        if (ps.PmType < 10)
                        {
                            ps.WeapAnim = ~ps.WeapAnim & 0x400;
                            return;
                        }
                    }
                    return;
                case 0x2c:
                    AddEvent(ps, T6Event.EV_WEAPON_FINISH_DEPLOYING);
                    return;
                case 0x2e:
                    T6PmWeaponState.Idle(ps);
                    AddEvent(ps, T6Event.EV_WEAPON_FINISH_BREAKING_DOWN);
                    return;
                case 0x2f:
                    SwimIn(ps);
                    return;
                case 0x30:
                    SwimOut(ps);
                    return;
                case 0x31:
                    DtpStateLoop(ps);
                    return;
                case 0x32:
                    if (DtpIsSliding(pm, ps) || (ps.PmFlags & T6PmFlags.Dive) == 0)
                    {
                        DtpStateOut(ps);
                        return;
                    }
                    return;
                case 0x3b:
                    CrawlSetDirection(pm, delayedAction);
                    return;
                case 0x3c:
                case 0x3d:
                case 0x3e:
                case 0x3f:
                    CrawlStateContinueLoop(pm, delayedAction);
                    return;
                default:
                    FireOrRunLeft(pm, pml, delayedAction);
                    return;
            }
            return;
        }
        FireOrRunLeft(pm, pml, delayedAction);
    }

    /// <summary>
    /// The default branch of PM_Weapon's switch (LAB_0086dcb2 caseD_6): the left gun's reload / melee states, then the
    /// trigger: PM_Weapon_FireWeapon when the weapon should be firing.
    /// </summary>
    void FireOrRunLeft(T6Pmove pm, T6Pml pml, int delayedAction)
    {
        var ps = pm.Ps;
        if (ps.BRunLeftGun)
        {
            switch (ps.WeaponstateLeft)
            {
                case 0xb:
                case 0xc:
                    FinishReload(pm, delayedAction);
                    return;
                case 0x13:
                    MeleeFire(ps, 1);
                    return;
                case 0x14:
                    MeleeEnd(ps, 1);
                    return;
            }
        }
        if ((ps.WeaponData & 0xff) != 0 && ShouldBeFiring(pm, delayedAction, false, ps.BRunLeftGun) != 0 &&
            CheckFriendlyFire(pm) == 0)
        {
            if (delayedAction != 0)
            {
                var psNow = pm.Ps;
                if (IsHoldingGrenade(pm))
                {
                    psNow.WeaponDelay = 1;
                    return;
                }
            }
            if ((ps.PmFlags & T6PmFlags.WeaponFrozen2) == 0 && ps.Weaponstate != 0x2c && (ps.OtherFlags & 0x400) == 0)
                FireWeapon(pm, pml, delayedAction);
        }
    }

    // ===== PM_Weapon_Turret (server 0x0086e110) =====
    public void PmWeaponTurret(T6Pmove pm, T6Pml pml)
    {
        var ps = pm.Ps;
        if (ps.PmType > 9)
        {
            ps.WeaponData = 0;
            return;
        }
        if ((ps.PmFlags & T6PmFlags.WeaponFrozen) == 0)
        {
            if ((ps.EFlags & 0x4000) != 0 && T6BgWeaponsPs.WeaponNotUsedOnVehicle(dvars))
                return;
            if (!BurstFirePending(ps))
                CheckForChangeWeapon(pm, pml);
        }
    }

    // ===== PM_Weapon_WeaponTimeAdjust (server 0x008680c0; source_part102.cpp) =====
    // Counts the running gun's weaponTime and weaponDelay down by the perk-scaled frame time; the result is 1 when the delay
    // (the delayed action) expired this frame.
    int WeaponTimeAdjust(T6Pmove pm, T6Pml pml)
    {
        var ps = pm.Ps;
        bool left = ps.BRunLeftGun;
        ref int state = ref (left ? ref ps.WeaponstateLeft : ref ps.Weaponstate);
        ref int time = ref (left ? ref ps.WeaponTimeLeft : ref ps.WeaponTime);
        ref int delay = ref (left ? ref ps.WeaponDelayLeft : ref ps.WeaponDelay);
        ref uint shotCount = ref (left ? ref ps.WeaponShotCountLeft : ref ps.WeaponShotCount);

        uint weapon = ps.WeaponData;
        if (left)
            weapon = DualWieldWeapon(weapon);
        var weapDef = Def(weapon);
        var offHandDef = Def(ps.OffHandWeaponData);
        if (0 < ps.WeaponRestrictKickTime)
        {
            int remaining = ps.WeaponRestrictKickTime - pml.Msec;
            ps.WeaponRestrictKickTime = remaining < 0 ? 0 : remaining;
        }
        var perks = new[] { ps.Perks0, ps.Perks1 };
        T6BgWeapons.GetPerks(defs, weapon, perks);
        uint perks0 = perks[0], perks1 = perks[1];

        int s = state;
        int step;
        if (T6WeaponStates.IsReload(s) && Bit(perks0, 0x14))
        {
            float multiplier = dvars.PerkWeapReloadMultiplier;
            if (multiplier != 0.0f)
                step = RoundWithBias((float)pml.Msec / multiplier + (float)pml.Msec * 0.0f);
            else
                step = Math.Max(delay, time);
        }
        else
        {
            bool notFiringFamily = s != 6 && s != 7 && s != 8 && s != 0x28 && s != 0x14 && s != 0x15;
            if (notFiringFamily || s == 0x13 || s == 0x14 || s == 0x15 || !Bit(perks1, 0x14))
            {
                if (!Bit(perks0, 0x16) || !T6WeaponStates.IsRaiseOrDrop(s) ||
                    weapDef.offhandSlot == T6OffhandSlot.OFFHAND_SLOT_SPECIFIC_USE)
                {
                    if (s == 0x15 && Bit(perks0, 0x13) && (pm.SessionModeState & 0x10) == 0)
                    {
                        float f = (float)pml.Msec / dvars.PerkWeapMeleeMultiplier;
                        step = RoundWithBias(f);
                    }
                    else if (s < 0x16 || 0x1d < s)
                        step = pml.Msec;
                    else if (!Bit(perks0, 0x15) || offHandDef.offhandSlot == T6OffhandSlot.OFFHAND_SLOT_EQUIPMENT)
                    {
                        if (0x1d < s || !Bit(perks0, 0x10) || offHandDef.offhandSlot != T6OffhandSlot.OFFHAND_SLOT_EQUIPMENT)
                            step = pml.Msec;
                        else
                            step = RoundWithBias((float)pml.Msec / dvars.PerkWeapEquipmentUseMultiplier);
                    }
                    else
                        step = RoundWithBias((float)pml.Msec / dvars.PerkWeapTossMultiplier);
                }
                else
                    step = RoundWithBias((float)pml.Msec / dvars.PerkWeapSwitchMultiplier);
            }
            else
            {
                float multiplier = dvars.PerkWeapRateMultiplier;
                if (multiplier != 0.0f)
                    step = RoundWithBias((float)pml.Msec / multiplier);
                else
                    step = Math.Max(delay, time);
            }
        }

        if (time != 0)
        {
            time -= step;
            int fireType = FireType(ps.WeaponData);
            bool continueBelow = false;
            if (fireType == T6FireType.WEAPON_FIRETYPE_STACKED && BurstFirePending(ps))
                time = 0;
            else if (0 < time)
                continueBelow = true;
            if (!continueBelow)
            {
                int weaponFireType;
                if ((state == 6 || state == 0x28) && (weapon & 0xff) != 0 &&
                    (weaponFireType = FireType(weapon)) > 1 &&
                    (weaponFireType < 6 || weaponFireType == T6FireType.WEAPON_FIRETYPE_CHARGESHOT) &&
                    !BurstFirePending(ps))
                {
                    time = weapDef.iBurstDelayTime == 0 ? 1 : weapDef.iBurstDelayTime;
                    ContinueWeaponAnim(ps, 0, ps.BRunLeftGun ? 1 : 0);
                    state = 0;
                    return 0;
                }
                bool zeroShotCount = false;
                if (BurstFireWaitingForTriggerRelease(pm, weapDef, weapon, state))
                {
                    time = state == 2 || state == 5 ? 0 : 1;
                    int w = state;
                    if (!T6WeaponStates.IsReload(w))
                    {
                        if (w == 8)
                            FinishRechamber(ps);
                        else if (w == 6 || w == 7 || w == 0x28 || T6WeaponStates.IsMelee(w))
                        {
                            ContinueWeaponAnim(ps, 0, ps.BRunLeftGun ? 1 : 0);
                            state = 0;
                        }
                        goto after;
                    }
                    time = 0;
                    zeroShotCount = true;
                }
                else
                {
                    uint button = GetWeaponFireButton(ps.WeaponData, pm, ps.BRunLeftGun);
                    if ((!Down(pm.Cmd, button) || TriggerPullPending(ps)) && !BurstFirePending(ps))
                        shotCount = 0;
                }
                if (zeroShotCount)
                    shotCount = 0;
                else
                    time = 0;
            }
        }
    after:
        int rightState = ps.Weaponstate;
        if (0x3a < rightState && rightState < 0x41 && rightState != 0x3b && rightState != 0x40)
        {
            uint rightButton = GetWeaponFireButton(ps.WeaponData, pm, false);
            bool rightDown = Down(pm.Cmd, rightButton);
            uint leftButton = GetWeaponFireButton(ps.WeaponData, pm, true);
            bool leftDown = Down(pm.Cmd, leftButton);
            if ((!rightDown || TriggerPullPending(ps)) && !BurstFirePending(ps))
                ps.WeaponShotCount = 0;
            ps.BRunLeftGun = !ps.BRunLeftGun;
            if ((!leftDown || TriggerPullPending(ps)) && !BurstFirePending(ps))
                ps.WeaponShotCountLeft = 0;
            ps.BRunLeftGun = !ps.BRunLeftGun;
        }
        if (delay != 0)
        {
            delay -= step;
            if (delay < 1)
            {
                delay = 0;
                return 1;
            }
        }
        return 0;
    }
}
