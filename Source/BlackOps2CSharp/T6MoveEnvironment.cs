using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Numerics;

namespace T6.Game;

/// <summary>
/// The XAnim data Mantle_* reads from s_mantleAnims (XAnimCreateAnimsWithValues("PLAYER_MANTLE", 11)).
/// Indices follow s_mantleAnimNames: 0 mp_mantle_root, 1..7 mp_mantle_up_57..21,
/// 8 mp_mantle_over_high, 9 mp_mantle_over_mid, 10 player_mantle_over_low.
/// </summary>
internal interface IT6MantleAnims
{
    /// <summary>XAnimParts.numframes (ushort, +0xe).</summary>
    int NumFrames(int animIndex);
    /// <summary>XAnimParts.framerate (float, +0x30).</summary>
    float Framerate(int animIndex);
    /// <summary>XAnimGetAbsDelta's translation: XAnimCalcAbsDeltaParts(parts, 1.0, time).pos (xanim.cpp:724).</summary>
    Vector3 AbsDeltaTranslation(int animIndex, float time);
}

/// <summary>
/// The player animation script as the pmove calls it (BG_AnimScriptAnimation, BG_AnimScriptEvent, BG_PlayAnim). The game's
/// <c>T6AnimScriptHost</c> implements it over the plugin's script data; a pmove host without one chooses nothing.
/// </summary>
internal interface IT6PlayerAnimScript
{
    /// <summary>BG_AnimScriptAnimation(pm, moveType, force): 1 changed, 0 not changed, -1 nothing chosen.</summary>
    int AnimScriptAnimation(T6Pmove pm, int moveType, int force);
    /// <summary>BG_AnimScriptEvent(pm, scriptEvent, isContinue, force, &amp;holdrand): the forced duration, or -1.</summary>
    int AnimScriptEvent(T6Pmove pm, int scriptEvent, int isContinue, int force, ref uint holdrand);
    /// <summary>BG_PlayAnim(ps, animNum, bodyPart, forceDuration, setTimer, isContinue, force): the duration when the legs changed, else -1.</summary>
    int PlayAnim(T6PlayerState ps, int animNum, int bodyPart, int forceDuration, int setTimer, int isContinue, int force);
    /// <summary>BG_AnimScriptEventGetCommand's selection as PM_UpdateVisionAnims inlines it (server 008477e0): the first
    /// animation of the command the event's script picks for the client's current conditions (no condition update;
    /// <paramref name="holdrand"/> advances when an item with commands was found), or null when nothing is chosen.</summary>
    int? EventCommandAnimation(T6Pmove pm, int scriptEvent, ref uint holdrand);
}

/// <summary>
/// The engine and not-yet-ported routines the lane-M movement code calls. Each member names
/// the retail routine it stands for so call sites stay in retail order.
/// </summary>
internal interface IT6MoveEnvironment : IT6MoveWeaponDefs
{
    // The weapon definitions (IT6MoveWeaponDefs) PM_Footsteps' PM_GetMaxSpeed / BG_CalcBob read. An environment that does not
    // carry the weapon system knows weapon 0 only, as before the weapons landed; the pmove host answers from its world.
    T6MoveWeaponDef IT6MoveWeaponDefs.WeaponDef(uint weaponData) => (weaponData & 0xff) == 0
        ? T6MoveWeaponDef.DefaultWeaponMp
        : throw new NotSupportedException($"weapon {weaponData:x}: this environment has no weapon definitions");
    T6MoveWeaponAttachment IT6MoveWeaponDefs.WeaponAttachment(uint weaponData, uint index) =>
        throw new NotSupportedException($"weapon {weaponData:x} attachment {index}: this environment has no weapon definitions");
    T6MoveWeaponAttachment IT6MoveWeaponDefs.DefaultWeaponAttachment() =>
        throw new NotSupportedException("bg_weaponAttachmentDefault: this environment has no weapon definitions");

    T6MovementDvars Dvars { get; }
    /// <summary>sSessionModeState &amp; 0x10 (zombies): gates Hatch_Check and the TU mantle defaults.</summary>
    bool ZombieSessionMode { get; }

    /// <summary>
    /// PM_trace (server 0x00846c80): refresh the player's proximity prims for the swept box (the update the GJK traces
    /// share), then the pmove handler's trace.
    /// </summary>
    T6Trace Trace(T6Pmove pm, Vector3 start, Vector3 mins, Vector3 maxs, Vector3 end,
        int passEntityNum, uint contentMask);
    /// <summary>
    /// pmoveHandlers[pm-&gt;handler].trace: the handler's capsule / box trace over the static world and the entities, with an
    /// empty collision context and no proximity update. BG_CheckProne calls it directly. The server's handler is
    /// G_TraceCapsule, the client's the cgame trace; the host implements it with its world.
    /// </summary>
    T6Trace HandlerTrace(Vector3 start, Vector3 mins, Vector3 maxs, Vector3 end, int passEntityNum, uint contentMask);
    /// <summary>
    /// PM_playerTrace (server 0x00846d50): the GJK player-hull trace plus the glass clip. is_not_penetrating (PM_CheckDuck's
    /// stance clearance) is a point test of it. The default is the lane G port over <c>pm.Gjk</c>.
    /// </summary>
    void PlayerTrace(T6Pmove pm, T6GjkTraceResult results, Vector3 start, Vector3 mins, Vector3 maxs, Vector3 end,
        int passEntityNum, int contentMask) =>
        T6PmoveGround.PlayerTrace(pm, results, start, mins, maxs, end, passEntityNum, contentMask);
    /// <summary>Dtp_IsSliding (server 0x00833390): the dive-to-prone slide state (T6Dtp, bg_dtp).</summary>
    bool DtpIsSliding(T6PlayerState ps) => T6Dtp.IsSliding(ps, Dvars);
    /// <summary>
    /// CM_TracePointDown's world trace (cm_trace.cpp:1495): a point trace through the world tree.
    /// Returns the raw trace; <see cref="T6Water.TracePointDown"/> applies the retail hit rule.
    /// </summary>
    T6Trace TracePointWorld(Vector3 start, Vector3 end, uint contentMask);
    /// <summary>SV_TracePointToEntity against sv.svEntities[entityNum] (CM_GetWaterHeight's waterbrush path).</summary>
    T6Trace TracePointToEntity(Vector3 start, Vector3 end, int entityNum);

    /// <summary>PM_StepSlideMove(pm, pml, gravity).</summary>
    void StepSlideMove(T6Pmove pm, T6Pml pml, int gravity);
    /// <summary>Jump_Check.</summary>
    bool JumpCheck(T6Pmove pm, T6Pml pml);
    /// <summary>PM_AirMove.</summary>
    void AirMove(T6Pmove pm, T6Pml pml);
    /// <summary>
    /// BG_AnimScriptEvent(pm, scriptEvent, isContinue, force, &amp;pml-&gt;holdrand) (server 0x0082e450): the script's choice for
    /// an event played into the playerState; returns the forced duration or -1. The retail call sites pass their own
    /// <paramref name="isContinue"/> and <paramref name="force"/> (PM_CheckDuck 0 / 1, the jump, land and ladder events 0 / 1,
    /// the flinch 1 / 0 or 1 / 1, the run-to-idle 0 / 0). <c>&amp;pml-&gt;holdrand</c> is the selection's random seed, advanced
    /// by the event selection. The default (no animation host) chooses nothing.
    /// </summary>
    int AnimScriptEvent(T6Pmove pm, T6Pml pml, int scriptEvent, int isContinue, int force) => -1;
    /// <summary>
    /// BG_AnimScriptAnimation(pm, moveType, force) (server 0x0082e310): the script's choice for a movement type played into
    /// the playerState (1 changed, 0 not changed, -1 nothing chosen). <paramref name="force"/> is 1 for the mantle, the
    /// vision-anim idle and the upward ladder climb, 0 for the footstep animations and the downward climb.
    /// </summary>
    int AnimScriptAnimation(T6Pmove pm, int moveType, int force) => -1;
    /// <summary>
    /// BG_PlayAnim(ps, animNum, bodyPart, forceDuration, setTimer, isContinue, force) (server 0x0082ddb0): starts a player
    /// animation and its leg / torso timers from the animation tables; returns the duration when the legs animation changed,
    /// else -1. The default (no animation host) plays nothing.
    /// </summary>
    int PlayAnim(T6PlayerState ps, int animNum, int bodyPart, int forceDuration, int setTimer, int isContinue, int force) => -1;
    /// <summary>
    /// bgs->clientinfo[clientNum].needsRevive (clientInfo_t +0x68): the last-stand player is waiting for a revive.
    /// PM_UpdateViewAngles skips the prone body turn for it. The client-info table is the game's; the default is false.
    /// </summary>
    bool ClientNeedsRevive(int clientNum) => false;

    /// <summary>BG_WeaponHasPerk(BG_GetViewmodelWeaponIndex(ps), perk).</summary>
    bool ViewmodelWeaponHasPerk(T6PlayerState ps, int perk);
    /// <summary>bg_weaponVariantDefs[ps-&gt;weapon]-&gt;weapDef-&gt;mountableWeapon.</summary>
    bool WeaponMountable(T6PlayerState ps);
    /// <summary>BG_GetAmmoInClip(ps, ps-&gt;weapon).</summary>
    int AmmoInClip(T6PlayerState ps);
    /// <summary>weapDef->weapType of the weapon (PM_ShouldFlinch skips type 8); 0 where no weapon definitions exist.</summary>
    int WeaponType(uint weaponData) => 0;
    // The per-client footstep animation state (see IT6PmoveWorld); defaults back it with one store per environment object.
    ref T6ClientInfoTurn ClientInfoTurn(int clientNum) => ref T6DefaultClientInfoStore.For(this).Turn[clientNum];
    void ClearFootstepState(int clientNum) => T6DefaultClientInfoStore.For(this).Turn[clientNum].Turn0 = 0;
    bool ClientInfoTurnAnimActive(int clientNum) => T6DefaultClientInfoStore.For(this).TurnAnimActive[clientNum] != 0;
    int MaxClients => T6DefaultClientInfoStore.Clients;
    int AnimationTime(T6Pmove pm) => pm.Ps.CommandTime;
    bool PlayerTurnAnims => true;

    /// <summary>CM_GetWaterForce (cm_trace.cpp:469): the undertow volume force at a point.</summary>
    bool GetWaterForce(Vector3 point, out Vector3 direction, out float force);
    /// <summary>PM_GetMeleeChargeFriction.</summary>
    float MeleeChargeFriction(T6Pmove pm, T6Pml pml);
    /// <summary>Dtp_ReduceFriction.</summary>
    float DtpReduceFriction(T6Pmove pm, T6PlayerState ps);

    /// <summary>
    /// Dtp_ReduceFriction as the unrounded scale. t6mp's routine (0x00652640) returns the quotient in st0 as a double, and PM_Friction
    /// multiplies it into the control speed before the float store; a host without a dive implementation inherits the float one.
    /// </summary>
    double DtpReduceFrictionScale(T6Pmove pm, T6PlayerState ps) => DtpReduceFriction(pm, ps);
    /// <summary>Hatch_FindHatchSurface + Hatch_CheckHatch (zombies only; source_part72.cpp:222,268).</summary>
    bool HatchCheck(T6Pmove pm, T6Pml pml);

    /// <summary>s_mantleAnims; null until the mantle XAnims are available.</summary>
    IT6MantleAnims? MantleAnims { get; }
}

/// <summary>
/// Retail dvar defaults the lane-M routines read. Values are read from the server image
/// (CoDMPServer_s_PC.exe) at the addresses the registration passes.
/// </summary>
internal sealed class T6MovementDvars
{
    public bool PlayerMeleeCalcSpeedFromTarget = true; // player_meleeCalcSpeedFromTarget
    public float PlayerMeleeChargeFriction = 1200f;    // player_meleeChargeFriction
    public float PlayerMeleeChargeMaxSpeed = 800f;    // multiplayer; zombies registers 600
    public bool ClampMeleeChargeJumping = true;
    public bool ClampMeleeChargeHorzLaunch = true;
    public float ClampMeleeChargeJumpingMaxZVel = 240f;
    // bg_mantle.obj Mantle_RegisterDvars (0x00838240).
    public bool MantleEnable = true;                    // "mantle_enable"
    public bool MantleDebug;                            // "mantle_debug"
    public float MantleCheckRange = 20f;                // DCONSTturret_placement_feet_trace_dist_z @00ab7340
    public float MantleCheckRangeMp = 10f;              // "mantle_check_range_mp" = con_outputBarSize @00ad1924
    public float MantleCheckRadius = 0.1f;              // MINIMUM_Z_NEAR_DEPTHHACK @00ab63ac
    public float MantleCheckAngle = 60f;                // ACTOR_PLAYER_PUSH_MIN_SPEED @00abcca0
    public float MantleCheckGlassExtraRange = 10f;      // con_outputBarSize @00ad1924
    public float MantleViewYawcap = 60f;                // ACTOR_PLAYER_PUSH_MIN_SPEED @00abcca0
    public float MantleWeaponHeight = 39f;              // __real_421c0000
    public float MantleWeaponAnimHeight = 32f;          // TEST_bullet_wh @00ad8e5c
    public float HatchMantleUp = 10f;                   // con_outputBarSize
    public float HatchMantleFwd = 44f;                  // AI_LEAN_DIST @00aba5ac
    /// <summary>"mantle_adjustment_tu" registers as (sSessionModeState &gt;&gt; 4 &amp; 1) == 0.</summary>
    public bool? MantleAdjustmentTu;

    // bg_misc / bg_jump / bg_perks.
    public float BgLadderYawcap = 100f;                 // "bg_ladder_yawcap" __real_42c80000
    public float JumpLadderPushVel = 128f;              // "jump_ladderPushVel" DCONSTcg_hudDamageIconWidth @00ad3dd4
    public float PerkFastLadderClimbMultiplier = 1.75f; // __real_3fe00000
    public float PerkMantleReduction = 0.4f;            // DCONSTr_fovScaleThresholdSkinned @00ab63c0
    public float PlayerWaterSpeedScale = 1.3f;          // lookahead_time @00ea29cc
    public float PlayerSlidingFriction = 1.5f;          // DCONSTcl_anglespeedkey @00ad1a50
    public float PlayerSpectateSpeedScale = 1f;         // DCONSTcg_hudSplitscreenCompassScale @00ad3b7c
    public float StopSpeed = 100f;                      // "stopspeed"
    public int WaterbrushEntity = -1;                   // "waterbrush_entity" 0xffffffff
    /// <summary>g_clientPlatform: 0 PC, 1 PS3, 2 XENON, 3 WIIU (ghidra_types.h:17067).</summary>
    public int ClientPlatform;

    // ---- Lane W (walk/air/jump/sprint) dvars. Defaults are the retail registrations: the client catalog
    // Plugins/T6Content/Source/T6Content/LuiCod/DvarCatalog.g.cs (generated from t6mp.exe), and for g_speed the
    // server's G_RegisterDvars (DVAR_TYPE_INT, 0xbe). Constants that look like dvars but are literals in the
    // retail code (pm_accelerate 9, crouch/prone 12/19, air 1, friction 5.5, Jump_Check's 39) are not here.
    public float PlayerBackSpeedScale = 0.7f;           // "player_backSpeedScale"
    public float PlayerStrafeSpeedScale = 0.8f;         // "player_strafeSpeedScale"
    public int PlayerStandingViewHeight = 60;           // "player_standingViewHeight"
    public float PlayerSlidingWishspeed = 4000f;        // "player_sliding_wishspeed"
    public float PlayerSlidingVelocityCap = 500f;       // "player_sliding_velocity_cap"
    public float PlayerSlickWishspeed = 1000f;          // "player_slick_wishspeed"
    public float PlayerSlickInvspeed = 150f;            // "player_slick_invspeed"
    public float PlayerSlickAccel = 0.25f;              // "player_slick_accel"
    public float PlayerDmgtimerMaxTime = 750f;          // "player_dmgtimer_maxTime"
    public float PlayerDmgtimerMinScale = 0f;           // "player_dmgtimer_minScale"
    public float PlayerZombieSpeedScale = 1.21f;        // "player_zombieSpeedScale"
    public float PlayerZombieSprintSpeedScale = 1.37f;  // "player_zombieSprintSpeedScale"
    public int PlayerSprintForwardMinimum = 105;        // "player_sprintForwardMinimum"
    public float PerkSprintMultiplier = 2f;             // "perk_sprintMultiplier"
    public float BgGravity = 800f;                      // "bg_gravity"
    public float JumpStepSize = 18f;                    // "jump_stepSize"
    public float JumpSpreadAdd = 64f;                   // "jump_spreadAdd"
    public bool Dtp = true;                             // "dtp"
    public int GSpeed = 190;                            // "g_speed"
    /// <summary>"jump_slowdownEnable" registers as (sSessionModeState &gt;&gt; 4 &amp; 1) == 0 (Jump_RegisterDvars
    /// 0x00837920): true for a multiplayer session; a zombies session registers it false.</summary>
    public bool JumpSlowdownEnable = true;
    // ---- end lane W dvars.

    // ---- Lane H (stance, view angles, prone) dvars and the retail globals they sit beside. Defaults are the retail
    // registrations: the client catalog Plugins/T6Content/Source/T6Content/LuiCod/DvarCatalog.g.cs (generated from t6mp.exe).
    public float PlayerViewPitchUp = 85f;               // "player_view_pitch_up"   (PM_UpdateViewAngles_Clamp)
    public float PlayerViewPitchDown = 85f;             // "player_view_pitch_down"
    public float BgProneYawcap = 45f;                   // "bg_prone_yawcap"        (PM_UpdateViewAngles_Prone / ProneYawClamp)
    /// <summary>"player_viewLockEnt": nonzero locks the view onto that entity (PM_UpdateViewLockedEnt, a loud trap).</summary>
    public int PlayerViewLockEnt;
    /// <summary>"enable_new_prone_check": 0 keeps BG_CheckProne's old waist-pitch gate (the registered default).</summary>
    public int EnableNewProneCheck;
    public bool BgAds = true;                           // "bg_ads": PM_ViewHeightAdjust's aimSpreadScale kick
    /// <summary>"bg_movingPlatformPitchScale": how much of a mover's pitch change Pmove adds to delta_angles.x.</summary>
    public float BgMovingPlatformPitchScale;
    public bool DtpNewTrajectory = true;                // "dtp_new_trajectory"
    public float DtpPostMovePause = 100f;               // "dtp_post_move_pause"
    public float DtpExhaustionWindow = 1500f;           // "dtp_exhaustion_window"
    public float DtpStartupDelay = 250f;                // "dtp_startup_delay"
    public float DtpMinSpeed = 3.16f;                   // "dtp_min_speed"
    public float DtpMaxSlideDuration = 300f;            // "dtp_max_slide_duration"
    public float DtpMaxSlideAddition;                   // "dtp_max_slide_addition"
    public float DtpNewTrajectoryMultiplier = 2f;       // "dtp_new_trajectory_multiplier"
    public int DtpMaxApexDuration = 400;                // "dtp_max_apex_duration"
    public float DtpFallDamageMinHeight = 65f;          // "dtp_fall_damage_min_height"
    public float DtpFallDamageMaxHeight = 200f;         // "dtp_fall_damage_max_height"
    /// <summary>
    /// lastStandDistScale (server data 0x00ec34f0, initial -0.75): BG_CheckProne scales the body length and the waist
    /// distance of a last-stand (pm_type 7) player by it, which reverses the body trace. A zombies session
    /// (sSessionModeState bit 0x10) overwrites the global with -0.5 on every such call.
    /// </summary>
    public float LastStandDistScale = -0.75f;
    // ---- end lane H dvars.

    internal bool AdjustmentTu(bool zombies) => MantleAdjustmentTu ?? !zombies;
    internal bool IsConsolePlatform => unchecked((uint)(ClientPlatform - 1)) < 3;
}

/// <summary>
/// The two words of the bgs clientInfo_t the footstep animation keeps per client (the turn-in-place state of PM_Footsteps_TurnAnim and
/// PM_Footsteps_NotMoving): <see cref="Turn0"/> at clientInfo + 0x680 (the time the turn animation holds until, bgs time + 100, cleared by
/// PM_Footsteps for every client below com_maxclients and by the turn code itself), <see cref="Turn1"/> at + 0x684 (the byte holding the
/// last turn direction, 1 or 2; the other three bytes are never touched). Offsets are relative to clientInfo + 0x98 in the retail code
/// (+0x5e8 / +0x5ec). Blittable so a server can back it with its game memory.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct T6ClientInfoTurn
{
    /// <summary>clientInfo + 0x680.</summary>
    public int Turn0;
    /// <summary>clientInfo + 0x684 (the low byte is the direction).</summary>
    public int Turn1;

    /// <summary>The direction byte, sign-extended as the retail <c>movsx</c> reads it.</summary>
    public readonly int Direction => (sbyte)(Turn1 & 0xff);

    /// <summary>Stores the direction byte, leaving the other bytes alone.</summary>
    public void SetDirection(int direction) => Turn1 = (Turn1 & ~0xff) | (direction & 0xff);
}

/// <summary>
/// The default backing of the per-client footstep animation state for a world that has no game memory: one store per world object
/// (an array of 18 clients, retail's com_maxclients limit). A server overrides the members of <see cref="IT6PmoveWorld"/> to use its
/// clientInfo memory instead.
/// </summary>
internal sealed class T6DefaultClientInfoStore
{
    static readonly ConditionalWeakTable<object, T6DefaultClientInfoStore> stores = new();

    public const int Clients = 18;
    public readonly T6ClientInfoTurn[] Turn = new T6ClientInfoTurn[Clients];
    /// <summary>The word at clientInfo + 0x4f0 (rel. +0x458) the turn code reads: nonzero while the animation system has a turn animation to play.</summary>
    public readonly int[] TurnAnimActive = new int[Clients];

    public static T6DefaultClientInfoStore For(object owner) => stores.GetValue(owner, _ => new T6DefaultClientInfoStore());
}
