using System.Numerics;

namespace T6.Game;

/// <summary>
/// The movement dvars PM_Footsteps and its callees read, at their retail registrations
/// (Plugins/T6Content/Source/T6Content/LuiCod/DvarCatalog.g.cs, generated from t6mp.exe).
/// </summary>
internal sealed class T6FootstepDvars
{
    public float PlayerMoveThreshhold = 2.0f;          // "player_moveThreshhold"
    public float PlayerRunThreshhold = 110.0f;         // "player_runThreshhold"
    public float PlayerRunbkThreshhold = 60.0f;        // "player_runbkThreshhold"
    public float PlayerSprintThreshhold = 185.0f;      // "player_sprintThreshhold"
    public float PlayerFootstepsThreshhold = 10.0f;    // "player_footstepsThreshhold"
    public float PlayerSprintCameraBob = 0.5f;         // "player_sprintCameraBob"
    public float BgWeaponBobFrequencySwimming = 0.1f;  // "bg_weaponBobFrequencySwimming"
    public float PlayerStrafeSpeedScale = 0.8f;        // "player_strafeSpeedScale"
    public float PlayerBackSpeedScale = 0.7f;          // "player_backSpeedScale"
    public int BgSlopeFrames = 10;                     // "bg_slopeFrames" (PM_Footsteps' slope history length, max 30)
    public float PlayerAnimWalkThreshhold = 30.0f;     // "player_animWalkThreshhold"
    public float PlayerAnimRunThreshhold = 140.0f;     // "player_animRunThreshhold"
    public bool PlayerEnableShuffleAnims;              // "player_enableShuffleAnims"
    public int PlayerDmgtimerStumbleTime = 500;        // "player_dmgtimer_stumbleTime"
    public int PlayerDmgtimerFlinchTime = 500;         // "player_dmgtimer_flinchTime"
}

/// <summary>
/// The WeaponDef fields the view and bob code reads through bg_weaponVariantDefs (WeaponDef layout offsets from
/// Plugins/T6Content/Source/T6Content/Loader/Layout.g.cs). Only index 0, defaultweapon_mp, is known: its fields
/// were read from the retail common_mp zone through the T6Content XAssetDatabase (LoadMpResidentZones,
/// Find(Weapon, "defaultweapon_mp"), header 0xC00223F0, weapDef 0x018B891C; the same read gives dsr50_mp
/// moveSpeedScale 0.95, matching T6MoveWeaponDef's cross-check). Any other weapon needs the weapon system (G5).
/// </summary>
internal readonly partial record struct T6ViewWeaponDef( // G5a: partial (the real-definition source is in T6ViewWeaponDefSource.cs)
    int InventoryType,              // +44
    float DuckedSprintCycleScale,   // +632 fDuckedSprintCycleScale
    float SprintCycleScale,         // +668 fSprintCycleScale
    float DtpCycleScale,            // +752 fDtpCycleScale
    int OverlayReticle,             // +1428 overlayReticle (WEAPOVERLAYRETICLE_NONE = 0)
    float AdsBobFactor,             // +1444 fAdsBobFactor
    float AdsViewBobMult,           // +1448 fAdsViewBobMult
    float IdleCrouchFactor,         // +1524 fIdleCrouchFactor
    float IdleProneFactor,          // +1528 fIdleProneFactor
    bool AimDownSight,              // +1592 aimDownSight
    bool AltWeaponAdsOnly)          // +1628 bAltWeaponAdsOnly
{
    /// <summary>defaultweapon_mp (raw words: 0, 0x00000000, 0x3F800000, 0x3F800000, 0, 0x3DCCCCCD, 0x3DCCCCCD,
    /// 0x3F400000, 0x3E800000, 1, 0).</summary>
    public static readonly T6ViewWeaponDef DefaultWeaponMp =
        new(0, 0.0f, 1.0f, 1.0f, 0, 0.1f, 0.1f, 0.75f, 0.25f, true, false);

    /// <summary>bg_weaponVariantDefs[weaponData &amp; 0xff]->weapDef: index 0 only (a loud trap otherwise, G5).</summary>
    public static T6ViewWeaponDef For(uint weaponData) => Source is { } defs ? FromDefs(defs, weaponData) // G5a
        : (weaponData & 0xff) == 0
        ? DefaultWeaponMp
        : throw new NotSupportedException($"weapon {weaponData:x}: bg_weaponVariantDefs view fields are not ported (G5)");

    /// <summary>
    /// BG_GetOverlayReticle (t6mp 0x0068fc50): the weapon's reticle unless an attachment overrides it. Weapon 0
    /// has no attachments (weaponData bits 8..25 are zero), so it is the WeaponDef value.
    /// </summary>
    public static int OverlayReticleOf(uint weaponData)
    {
        if (Source is { } defs) // G5a
            return T6BgWeapons.GetOverlayReticle(defs, weaponData);
        if ((weaponData & 0x03ffff00) != 0)
            throw new NotSupportedException($"BG_GetOverlayReticle({weaponData:x}): weapon attachments are not ported (G5)");
        return For(weaponData).OverlayReticle;
    }
}

/// <summary>
/// PM_Footsteps (server 0x0084d140) and the callees that advance ps->bobCycle and pm->xyspeed: BG_CalcBob
/// (0x0084cda0), PM_GetBobMove (0x0084cb80) with bobFactorTable (server 0x00b6ea48, t6mp 0x00c8bd74, the same 48
/// bytes), PM_GetMaxSpeed (0x0084c9b0), PM_Footstep_LadderMove (0x0084c6d0), PM_Footsteps_NotMoving (0x0084c7d0),
/// PM_ShouldMakeFootsteps (0x0084c520), PM_FootstepEvent (0x0084c430) and PM_FootstepType (0x00849e20). Every
/// constant and comparison was read from the server image (the recovered source_part99.cpp rewrite agrees).
/// The animation calls (BG_AnimScriptAnimation / BG_AnimScriptEvent / PM_ApplyLegAnimations /
/// PM_ApplyMovementAnimations / PM_Footsteps_TurnAnim / PM_ShouldFlinch) only drive the third-person animation
/// state, which is not ported; PM_CalcPlayerPitch's slope history (pm->currentPitch/averagePitch) feeds only those
/// animations. The call sites keep their retail order through <see cref="IT6MoveEnvironment"/>.
/// </summary>
internal static class T6Footsteps
{
    /// <summary>bobFactorTable[PmStanceFrontBack][walking] (server 0x00b6ea48): stand, prone, crouch, then the
    /// three backward stances.</summary>
    internal static readonly float[] BobFactorTable =
    [
        BitConverter.UInt32BitsToSingle(0x3eab851f), BitConverter.UInt32BitsToSingle(0x3e8f5c29),
        BitConverter.UInt32BitsToSingle(0x3e800000), BitConverter.UInt32BitsToSingle(0x3e75c28f),
        BitConverter.UInt32BitsToSingle(0x3eae147b), BitConverter.UInt32BitsToSingle(0x3e947ae1),
        BitConverter.UInt32BitsToSingle(0x3eb851ec), BitConverter.UInt32BitsToSingle(0x3e99999a),
        BitConverter.UInt32BitsToSingle(0x3e800000), BitConverter.UInt32BitsToSingle(0x3e75c28f),
        BitConverter.UInt32BitsToSingle(0x3eae147b), BitConverter.UInt32BitsToSingle(0x3e947ae1),
    ];

    const float DtpBobMove = 0.24f;       // 0x3e75c28f (0x00ec34f4)
    const float VehicleBobMove = 0.33f;   // 0x3ea8f5c3 (0x00abcc68)

    // scriptAnimMoveTypes_t / scriptAnimEventTypes_t (ghidra_types.h:21115, 21072), forwarded to the animation hook.
    const int AnimMtIdle = 1, AnimMtClimbUp = 5, AnimMtClimbDown = 6, AnimMtSwim = 24;
    const int AnimEtRunToIdle = 15, AnimEtFlinch = 0x14;

    /// <summary>PM_Footsteps (server 0x0084d140).</summary>
    internal static void Footsteps(T6Pmove pm, T6Pml pml, IT6MoveEnvironment env, T6FootstepDvars dvars)
    {
        T6PlayerState ps = pm.Ps;
        if (ps.PmType >= 10)
            return;
        // clientInfo[clientNum] + 0x680 is cleared for every client below com_maxclients (server 0x0084d176..0x0084d205).
        if (ps.ClientNum < env.MaxClients)
            env.ClearFootstepState(ps.ClientNum);
        // xyspeed: SSE (vx*vx + vy*vy), then the CRT sqrtf (fld; fsqrt) stored as float.
        pm.Xyspeed = (float)Math.Sqrt((double)(ps.Velocity.X * ps.Velocity.X + ps.Velocity.Y * ps.Velocity.Y));
        UpdateSlopeHistory(pm, pml, dvars);
        if ((ps.PmFlags & T6PmFlags.Dive) != 0)
            ps.BobCycle = CalcBob(pm, pml, ps.BobCycle, DtpBobMove, env);
        if ((ps.EFlags & 0x300) != 0)
        {
            env.AnimScriptAnimation(pm, AnimMtIdle, 0);
            return;
        }
        int stance = T6Prone.EffectiveStance(ps.ViewHeightTarget, ps.Waterlevel);
        uint flags = ps.PmFlags;
        int stanceFrontBack = (flags & T6PmFlags.BackwardOrStationary) != 0 ? stance + 3 : stance;
        if (ps.GroundEntityNum == 0x3ff && ps.PmType != 1 && ps.PmType != 7 && pml.AlmostGroundPlane == 0 &&
            ps.Waterlevel == 0 && (flags & 0x600000) == 0 && (flags & T6PmFlags.Mantle) == 0)
        {
            // PM_ApplyLegAnimations (third-person animation only) follows when the ladder test fails and
            // almostGroundPlane is set, which the enclosing test already excludes.
            LadderMove(pm, pml, env, dvars);
            return;
        }
        int speedWalking = (flags & T6PmFlags.WalkingAds) != 0 || ps.Leanf != 0.0f ? 1 : 0;
        int sprinting = (flags & T6PmFlags.Sprint) != 0 ? 1 : 0;
        float swimming = dvars.BgWeaponBobFrequencySwimming;
        // comiss threshold, xyspeed; ja: an unordered compare takes the moving path.
        bool moving = (!(dvars.PlayerMoveThreshhold > pm.Xyspeed) && ps.PmType != 1) ||
            (flags & 0x400000) != 0 || (flags & T6PmFlags.Mantle) != 0;
        if (!moving)
        {
            NotMoving(pm, pml, true, env, dvars);
            if (ps.Waterlevel >= 4)
                ps.BobCycle = CalcBob(pm, pml, ps.BobCycle, swimming, env);
            if ((ps.EFlags & 0x4000) != 0)
                throw new NotSupportedException("PM_Footsteps: BG_WeaponUsedOnVehicle (vehicles are not ported)");
            return;
        }
        if (pm.Cmd.Forwardmove == 0 && pm.Cmd.Rightmove == 0 && (ps.PmFlags & 0x400000) == 0 &&
            (ps.PmFlags & T6PmFlags.Dive) == 0)
        {
            // PM_Footstep_NotTryingToMove (0x0084ccf0) only selects the swim / idle animation (or the flinch event,
            // PM_ShouldFlinch, which needs the damage state that is not ported).
            NotTryingToMove(pm, pml, env, dvars);
            if (pm.Xyspeed >= dvars.PlayerRunThreshhold)
                env.AnimScriptEvent(pm, pml, AnimEtRunToIdle, 0, 0);
            if (ps.Waterlevel >= 4)
                ps.BobCycle = CalcBob(pm, pml, ps.BobCycle, swimming, env);
            return;
        }
        if (stance == 0 && (ps.PmFlags & T6PmFlags.Dive) == 0)
        {
            // fld xyspeed; fxch; fcompi: dvar >= xyspeed; then xyspeed >= dvar.
            speedWalking |= dvars.PlayerRunbkThreshhold >= pm.Xyspeed ? 1 : 0;
            sprinting &= pm.Xyspeed >= dvars.PlayerSprintThreshhold ? 1 : 0;
        }
        // The animation speed class (0x0084d5fa..0x0084d649): below player_animWalkThreshhold a walk (2 with shuffle anims), else a
        // run once xyspeed reaches player_animRunThreshhold (0) and a walk below it (1).
        int speedKind = dvars.PlayerAnimWalkThreshhold > pm.Xyspeed
            ? (dvars.PlayerEnableShuffleAnims ? 2 : 1)
            : (dvars.PlayerAnimRunThreshhold > pm.Xyspeed ? 1 : 0);
        ApplyMovementAnimations(pm, pml, stanceFrontBack, speedKind, sprinting != 0, env, dvars);
        float maxSpeed = GetMaxSpeed(pm, speedWalking, sprinting, dvars, env);
        float bobMove = GetBobMove(stanceFrontBack, pm.Xyspeed, maxSpeed, speedWalking, sprinting, dvars);
        if ((ps.PmFlags & 0x600000) != 0)
            return;
        int oldBobCycle = ps.BobCycle;
        if (ps.Waterlevel >= 4)
            bobMove = swimming;
        ps.BobCycle = CalcBob(pm, pml, oldBobCycle, bobMove, env);
        bool makeFootsteps = ShouldMakeFootsteps(pm, dvars);
        if (((ps.BobCycle ^ oldBobCycle) & unchecked((int)0xffffffc0)) != 0)
            FootstepEvent(pm, pml, makeFootsteps, dvars);
    }

    /// <summary>
    /// PM_Footsteps' slope history (server 0x0084d237..0x0084d2aa): the frame's PM_CalcPlayerPitch goes into pm->currentPitch
    /// and a ring of bg_slopeFrames values; pm->averagePitch is their running mean (sum kept as average * frames).
    /// </summary>
    static void UpdateSlopeHistory(T6Pmove pm, T6Pml pml, T6FootstepDvars dvars)
    {
        double pitch = CalcPlayerPitch(pm.Ps, pml);
        pm.CurrentPitch = (float)pitch;
        int frames = dvars.BgSlopeFrames;
        float framesF = frames;
        int slot = pm.NextPitch;
        pm.AveragePitch = pm.AveragePitch * framesF - pm.PitchHistory[slot];
        pm.PitchHistory[slot] = (float)pitch;
        float sum = pm.AveragePitch + pm.CurrentPitch;
        pm.NextPitch = slot + 1;
        pm.AveragePitch = sum / framesF;
        if (pm.NextPitch >= frames)
            pm.NextPitch = 0;
    }

    /// <summary>
    /// PM_CalcPlayerPitch (server 0x0084cf60): the pitch of the ground slope along the way the player faces, zero without a
    /// ground plane, in the x87 stack's 53-bit precision (the caller stores it to float). Facing within 35 degrees of the
    /// slope's downhill yaw is a downhill pitch, more than 145 away an uphill one, between them flat.
    /// </summary>
    internal static double CalcPlayerPitch(T6PlayerState ps, T6Pml pml)
    {
        float playerYaw = T6Angles.Normalize360(ps.ViewanglesYaw);
        if (pml.GroundPlane == 0)
            return 0.0;
        Vector3 angles = T6Angles.VecToAngles(pml.GroundTrace.Normal);
        float groundYaw = T6Angles.Normalize360(angles.Y);
        float diff = (playerYaw - groundYaw) * T6Angles.Inv360;
        double exact = Math.Abs(T6Angles.SignedWrapDegrees(diff));
        float rounded = (float)exact;
        float pitch;
        if (35.0 > exact)
            pitch = -(angles.X + 90f);
        else if (rounded > 145f)
            pitch = angles.X + 90f;
        else
            pitch = 0f;
        float cycles = pitch * T6Angles.Inv360;
        return T6Angles.SignedWrapDegrees(cycles);
    }

    /// <summary>
    /// BG_CalcBob (server 0x0084cda0, t6mp 0x009426e0): (int)((float)msec * bobmove [* cycle scale] + (float)old) &amp; 0xff. The cycle
    /// scales are the viewmodel weapon-def fields of bg_weaponVariantDefs[ps.weapon] (BG_GetWeaponVariantDef 0x005846f0, +0x2f0 /
    /// +0x278 / +0x29c), read through <paramref name="weapons"/>.
    /// </summary>
    internal static int CalcBob(T6Pmove pm, T6Pml pml, int old, float bobmove, IT6MoveWeaponDefs weapons)
    {
        T6PlayerState ps = pm.Ps;
        float value = (float)pml.Msec * bobmove;
        if ((ps.PmFlags & T6PmFlags.Dive) != 0)
            value *= weapons.WeaponDef(ps.WeaponData).DtpCycleScale;
        else if ((ps.PmFlags & T6PmFlags.Sprint) != 0 && ps.ViewHeightTarget == 0x28)
            value *= weapons.WeaponDef(ps.WeaponData).DuckedSprintCycleScale;
        else if (((ps.PmFlags & T6PmFlags.Sprint) != 0 && (ps.WeapFlags & 0x1000000) == 0) || ps.Waterlevel >= 4)
            value *= weapons.WeaponDef(ps.WeaponData).SprintCycleScale;
        return T6PmoveMath.Cvttss2si(value + (float)old) & 0xff;
    }

    /// <summary>PM_GetBobMove (server 0x0084cb80): xyspeed / maxSpeed times the stance factor (player_sprintCameraBob
    /// while sprinting upright).</summary>
    internal static float GetBobMove(int stanceFrontBack, float xyspeed, float maxSpeed, int walking, int sprinting,
        T6FootstepDvars dvars)
    {
        float factor = stanceFrontBack == 0 && sprinting != 0
            ? dvars.PlayerSprintCameraBob
            : BobFactorTable[stanceFrontBack * 2 + walking];
        return xyspeed / maxSpeed * factor;
    }

    /// <summary>
    /// PM_GetMaxSpeed (server 0x0084c9b0, t6mp 0x009446f0): the player's speed scaled by the stance of the movement keys (back and
    /// strafe), walking (0.4) or sprinting (1.5), the weapon, the stance (PM_CmdScaleForStance) and the speed multiplier. The weapon
    /// scale is, for a held weapon (a nonzero index), the weapon's moveSpeedScale through PM_GetMoveSpeedScale (t6mp 0x009408f0) when
    /// that is positive and the ADS pm_flag is clear, else BG_GetADSMoveSpeedScale (t6mp 0x004d3fe0: the weapon's adsMoveSpeedScale
    /// and the attachments'). PM_CmdScale_Walk applies the same choice (it additionally takes the ADS scale for a prone weapon raise).
    /// </summary>
    internal static float GetMaxSpeed(T6Pmove pm, int walking, int sprinting, T6FootstepDvars dvars, IT6MoveWeaponDefs weapons)
    {
        T6PlayerState ps = pm.Ps;
        float strafe = dvars.PlayerStrafeSpeedScale, back = dvars.PlayerBackSpeedScale;
        float max = (float)ps.Speed;
        if (pm.Cmd.Forwardmove != 0)
        {
            if (pm.Cmd.Rightmove != 0)
            {
                max *= ((strafe - 1.0f) * 0.75f + 1.0f + 1.0f) * 0.5f;
                if (pm.Cmd.Forwardmove < 0)
                    max *= (back + 1.0f) * 0.5f;
            }
            else if (pm.Cmd.Forwardmove < 0)
                max *= back;
        }
        else if (pm.Cmd.Rightmove != 0)
            max *= (strafe - 1.0f) * 0.75f + 1.0f;
        if (walking != 0)
            max *= 0.4f;    // 0x3ecccccd (t6mp 0x00c3b120, server 0x00ab63c0)
        else if (sprinting != 0)
            max *= 1.5f;    // 0x3fc00000 (t6mp 0x006fe030 loads 0x00c07f54, server 0x00ad1a50)
        uint weapon = ps.WeaponData;
        if (weapon != 0 && (weapon & 0xff) != 0)
        {
            // comiss moveSpeedScale, 0; jbe: a NaN or non-positive scale takes the ADS scale; so does the ADS pm_flag (0x40).
            T6MoveWeaponDef def = weapons.WeaponDef(weapon);
            max *= def.MoveSpeedScale > 0.0f && (ps.PmFlags & 0x40) == 0
                ? T6PmoveWalk.MoveSpeedScale(pm, def, weapons)
                : T6MoveWeapons.AdsMoveSpeedScale(weapon, weapons);
        }
        return ps.MoveSpeedScaleMultiplier * (T6PmoveWalk.CmdScaleForStance(pm) * max);
    }

    /// <summary>PM_Footstep_LadderMove (server 0x0084c6d0): the ladder bob and its footsteps. Returns whether the
    /// player is on a ladder.</summary>
    internal static bool LadderMove(T6Pmove pm, T6Pml pml, IT6MoveEnvironment env, T6FootstepDvars dvars)
    {
        T6PlayerState ps = pm.Ps;
        if ((ps.PmFlags & T6PmFlags.Ladder) == 0)
            return false;
        if (pm.Cmd.ServerTime - ps.JumpTime < 300)
            return true;
        float vz = ps.Velocity.Z;
        // ucomiss leanf, 0; jp: leanf == 0 takes the running climb rate, a nonzero or unordered leanf the walking one.
        float scale = (ps.PmFlags & T6PmFlags.WalkingAds) == 0 && ps.Leanf == 0.0f
            ? vz * BitConverter.UInt32BitsToSingle(0x3c2c02b0) * BitConverter.UInt32BitsToSingle(0x3ee66666)
            : vz * BitConverter.UInt32BitsToSingle(0x3cd7035c) * BitConverter.UInt32BitsToSingle(0x3eb33333);
        env.AnimScriptAnimation(pm, vz >= 0.0f ? AnimMtClimbUp : AnimMtClimbDown, vz >= 0.0f ? 1 : 0);
        int old = ps.BobCycle;
        int bob = T6PmoveMath.Cvttss2si((float)pml.Msec * scale + (float)old) & 0xff;
        ps.BobCycle = bob;
        bool footstep = (bob & 0x7f) >= 0x40 && ps.Waterlevel < 5;
        if (((bob ^ old) & unchecked((int)0xffffffc0)) != 0)
            FootstepEvent(pm, pml, footstep, dvars);
        return true;
    }

    // PM_Footsteps_NotMoving's move type per turn state (server 0x00b6ea3c): not turning, turning one way, the other.
    static readonly int[] TurnMoveAnim = [1, 19, 20];

    /// <summary>
    /// PM_Footsteps_TurnAnim (server 0x0084c5a0, t6mp 0x00942190): while the animation system has a turn animation to play, the turn
    /// direction is the sign of the wrapped difference of the previous and the current usercmd yaw (1 positive, 2 negative, the last
    /// one when still), and the hold time is bgs time + 100; without one the hold is cleared. Returns the direction (0 none).
    /// </summary>
    internal static int TurnAnim(T6Pmove pm, ref T6ClientInfoTurn info, bool turnAnimActive, int animationTime)
    {
        if (!turnAnimActive)
        {
            if (info.Turn0 != 0)
                info.Turn0 = 0;
            return 0;
        }
        float turns = ((float)pm.Oldcmd.AnglesYaw * T6Angles.ShortToAngle - (float)pm.Cmd.AnglesYaw * T6Angles.ShortToAngle) * T6Angles.Inv360;
        double value = T6Angles.SignedWrapDegrees(turns);
        int direction = value > 0.0 ? 1 : (0f > (float)value ? 2 : info.Direction);
        info.SetDirection(direction);
        info.Turn0 = animationTime + 100;
        return direction;
    }

    /// <summary>
    /// PM_Footsteps_NotMoving (server 0x0084c7d0, t6mp 0x00942400): below 1 unit/s the bob cycle resets; the idle animation is the
    /// turn-in-place one while the turn state says so (which also starts the hold timer), swimming the swim animation; a flinch
    /// (when allowed) the flinch event; whatever the script does not have falls back to the flinch event (forced) or idle.
    /// </summary>
    internal static void NotMoving(T6Pmove pm, T6Pml pml, bool allowFlinch, IT6MoveEnvironment env, T6FootstepDvars dvars)
    {
        T6PlayerState ps = pm.Ps;
        if (pm.Xyspeed < 1.0f && ps.Waterlevel < 4)
        {
            if ((ps.EFlags & 0x4000) != 0)
                throw new NotSupportedException("PM_Footsteps_NotMoving: BG_WeaponUsedOnVehicle (vehicles are not ported)");
            ps.BobCycle = 0;
        }
        int turn = 0;
        bool haveInfo = ps.ClientNum < env.MaxClients;
        if (haveInfo && env.PlayerTurnAnims && (ps.PmFlags & T6PmFlags.Mantle) == 0)   // test byte [ps + 0xc], 4
            turn = TurnAnim(pm, ref env.ClientInfoTurn(ps.ClientNum), env.ClientInfoTurnAnimActive(ps.ClientNum), env.AnimationTime(pm));
        int moveType = TurnMoveAnim[turn];
        if (ps.Waterlevel >= 4)
        {
            env.AnimScriptAnimation(pm, AnimMtSwim, 0);
            return;
        }
        int result;
        if (turn != 0)
        {
            result = env.AnimScriptAnimation(pm, moveType, 0);
            if (result > 0)
            {
                ref T6ClientInfoTurn info = ref env.ClientInfoTurn(ps.ClientNum);
                if (info.Turn0 == 0)
                    info.Turn0 = env.AnimationTime(pm) + ps.LegsAnimDuration;
            }
        }
        else
        {
            if (allowFlinch && ShouldFlinch(ps, env, dvars))
            {
                env.AnimScriptEvent(pm, pml, AnimEtFlinch, 1, 0);
                return;
            }
            result = env.AnimScriptAnimation(pm, moveType, 0);
        }
        if (result >= 0)
            return;
        if (allowFlinch && ShouldFlinch(ps, env, dvars))
            env.AnimScriptEvent(pm, pml, AnimEtFlinch, 1, 1);
        else
            env.AnimScriptAnimation(pm, AnimMtIdle, 0);
    }

    // scriptAnimMoveTypes_t rows of PM_GetMoveAnim's table (server 0x00ab6dd0): [PmStanceFrontBack][speed kind 0..2][stumbling].
    static readonly int[] MoveAnimTable =
    [
        4, 21, 3, 22, 2, 2,   3, 3, 3, 3, 2, 2,   4, 21, 3, 21, 2, 2,
        4, 21, 3, 22, 2, 2,   3, 3, 3, 3, 2, 2,   4, 21, 3, 21, 2, 2,
    ];
    const int AnimMtDive = 0x19, AnimMtDiveSlide = 0x1a;

    /// <summary>
    /// PM_ShouldFlinch (server 0x0084c660): the view height is steady, the weapon is not a type 8 (the retail test of
    /// weapDef+0x1c), the weapon flags lack 0x400000, and the damage timer exceeds the damage duration less player_dmgtimer_flinchTime.
    /// </summary>
    internal static bool ShouldFlinch(T6PlayerState ps, IT6MoveEnvironment env, T6FootstepDvars dvars)
    {
        if (!((float)ps.ViewHeightTarget == ps.ViewHeightCurrent) || env.WeaponType(ps.WeaponData) == 8 ||
            (ps.WeapFlags & 0x400000) != 0)
            return false;
        int limit = Math.Max(ps.DamageDuration - dvars.PlayerDmgtimerFlinchTime, 0);
        return ps.DamageTimer > limit;
    }

    /// <summary>
    /// PM_GetMoveAnim (server 0x0084cc40): the movement animation of the stance, the speed class and the damage stumble;
    /// a sprint (standing only) is 7, the stumbling sprint 0x17; the dive 0x19, a dive slide (ground trace contents bit 2)
    /// 0x1a, swimming 0x18 override in that order.
    /// </summary>
    internal static int GetMoveAnim(T6PlayerState ps, T6Pml pml, int stanceFrontBack, int speedKind, bool sprinting, T6FootstepDvars dvars)
    {
        int stumbleLimit = Math.Max(ps.DamageDuration - dvars.PlayerDmgtimerStumbleTime, 0);
        int stumble = ps.DamageTimer > stumbleLimit ? 1 : 0;
        int anim = MoveAnimTable[(speedKind + stanceFrontBack * 3) * 2 + stumble];
        if (stanceFrontBack == 0 && sprinting)
            anim = 7 + (stumble != 0 ? 0x10 : 0);
        if ((ps.PmFlags & T6PmFlags.Dive) != 0)
            anim = AnimMtDive;
        if ((pml.GroundTrace.Cflags & 2) != 0)
            anim = AnimMtDiveSlide;
        if (ps.Waterlevel >= 4)
            anim = AnimMtSwim;
        return anim;
    }

    /// <summary>
    /// PM_ApplyMovementAnimations (server 0x0084ce90): the chosen movement animation (forced while sprinting); when the script
    /// has none for it (a negative result) the idle animation. PM_ApplyLegAnimations (0x0084cee0) is reachable only from the
    /// ladder branch after PM_Footstep_LadderMove fails with almostGroundPlane set, which the branch's own entry test
    /// (almostGroundPlane == 0) excludes, so it is not ported.
    /// </summary>
    internal static void ApplyMovementAnimations(T6Pmove pm, T6Pml pml, int stanceFrontBack, int speedKind, bool sprinting,
        IT6MoveEnvironment env, T6FootstepDvars dvars)
    {
        int moveAnim = GetMoveAnim(pm.Ps, pml, stanceFrontBack, speedKind, sprinting, dvars);
        if (env.AnimScriptAnimation(pm, moveAnim, sprinting ? 1 : 0) < 0)
            env.AnimScriptAnimation(pm, AnimMtIdle, 0);
    }

    /// <summary>
    /// PM_Footstep_NotTryingToMove (server 0x0084ccf0): above 120 units/s nothing; swimming the swim animation; a flinch the flinch
    /// event (continue 1, force 0); otherwise idle.
    /// </summary>
    internal static void NotTryingToMove(T6Pmove pm, T6Pml pml, IT6MoveEnvironment env, T6FootstepDvars dvars)
    {
        T6PlayerState ps = pm.Ps;
        if (pm.Xyspeed > 120.0f)
            return;
        if (ps.Waterlevel >= 4)
            env.AnimScriptAnimation(pm, AnimMtSwim, 0);
        else if (ShouldFlinch(ps, env, dvars))
            env.AnimScriptEvent(pm, pml, AnimEtFlinch, 1, 0);
        else
            env.AnimScriptAnimation(pm, AnimMtIdle, 0);
    }

    /// <summary>PM_ShouldMakeFootsteps (server 0x0084c520).</summary>
    internal static bool ShouldMakeFootsteps(T6Pmove pm, T6FootstepDvars dvars) =>
        (pm.Ps.BobCycle & 0x7f) >= 0x40 && pm.Ps.Waterlevel < 5 && pm.Xyspeed >= dvars.PlayerFootstepsThreshhold;

    /// <summary>PM_FootstepEvent (server 0x0084c430): the ladder rung events (0x81/0x86, parm 13) and the footstep
    /// event of PM_FootstepType with the ground surface.</summary>
    internal static void FootstepEvent(T6Pmove pm, T6Pml pml, bool footStep, T6FootstepDvars dvars)
    {
        T6PlayerState ps = pm.Ps;
        if (ps.GroundEntityNum == 0x3ff)
        {
            if (!footStep || (ps.PmFlags & T6PmFlags.Ladder) == 0)
                return;
            if ((ps.PmFlags & T6PmFlags.ClientPredicted) == 0)
            {
                T6PmoveEvents.AddPredictableEvent(ps, 0x81, 0xd);
                ps.PmFlags |= T6PmFlags.ClientPredicted;
                return;
            }
            T6PmoveEvents.AddPredictableEvent(ps, 0x86, 0xd);
            ps.PmFlags &= ~T6PmFlags.ClientPredicted;
            return;
        }
        if (!footStep)
            return;
        uint sflags = pml.GroundTrace.Sflags;
        int surface = (sflags & 0x2000) != 0 ? 0 : ps.Waterlevel != 0 ? 0x14 : (int)((int)sflags >> 0x14 & 0x3f);
        int type = FootstepType(pm, dvars);
        // BG_AddPredictableEventToPlayerstate (0x00842680): event 0 is dropped; PM_FootstepType never returns 0.
        T6PmoveEvents.AddPredictableEvent(ps, type, surface);
    }

    /// <summary>PM_FootstepType (server 0x00849e20).</summary>
    internal static int FootstepType(T6Pmove pm, T6FootstepDvars dvars)
    {
        T6PlayerState ps = pm.Ps;
        float run = dvars.PlayerRunThreshhold;
        uint flags = ps.PmFlags;
        if ((flags & 1) != 0)
            return 0x85;
        if ((flags & 2) != 0)
            return (flags & 0x40) == 0 && ps.Leanf == 0.0f && run <= pm.Xyspeed ? 0x83 : 0x84;
        if ((flags & 0x40) == 0 && ps.Leanf == 0.0f)
        {
            if ((flags & 0x8000) != 0)
                return 0x80;
            if (run <= pm.Xyspeed)
                return 0x81;
        }
        return 0x82;
    }
}
