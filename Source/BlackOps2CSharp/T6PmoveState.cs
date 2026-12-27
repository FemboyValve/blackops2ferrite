using System.Numerics;

namespace T6.Game;

/// <summary>
/// pmtype_t (recovered ghidra_types.h:20590). PmoveSingle switches on these values;
/// every type except <see cref="T6PmType.Normal"/> takes a non-walking branch.
/// </summary>
internal enum T6PmType
{
    Normal = 0,
    NormalLinked = 1,
    Filler1 = 2,
    Filler2 = 3,
    MpViewer = 4,
    Spectator = 5,
    Intermission = 6,
    LastStand = 7,
    Revivee = 8,
    LastStandTransition = 9,
    Dead = 10,
    DeadLinked = 11
}

/// <summary>
/// playerState_s pm_flags masks. The recovered code uses raw hex; each constant below
/// records the routine that reads or writes it so the role is evidence-based.
/// </summary>
internal static class T6PmFlags
{
    /// <summary>PM_CheckDuck: wasProne = pm_flags &amp; 1 (source_part98.cpp:2462, "prone flag at entry").</summary>
    public const uint Prone = 0x1;
    /// <summary>PMF_DUCKED: PM_CheckDuck sets it for crouch (source_part98 LAB_0084be5e: flags &amp; ~1 | 2) and
    /// set_stance gives it the 50-unit crouch hull. The recovery names that 50.0 literal DCONSTriotshield_placement_maxs
    /// only because the constant shares its address.</summary>
    public const uint Ducked = 0x2;
    /// <summary>Mantle_Check sets it; PmoveSingle's mantle path and Mantle_Move/CapView clear it (bg_mantle).</summary>
    public const uint Mantle = 0x4;
    /// <summary>PM_LadderMove dispatch and PM_UpdateViewAngles_LadderClamp (bg_pmove:1032).</summary>
    public const uint Ladder = 0x8;
    /// <summary>PM_UpdateAimDownSightFlag sets/clears it (bg_weapons:2054,2057).</summary>
    public const uint Ads = 0x10;
    /// <summary>PmoveSingle sets it when forwardmove &lt; 0 and clears it when moving forward/strafing (source_part102.cpp:851-857).</summary>
    public const uint BackwardOrStationary = 0x20;
    /// <summary>PM_UpdatePlayerWalkingFlag sets/clears it (source_part100.cpp:968-977).</summary>
    public const uint WalkingAds = 0x40;
    /// <summary>Set on damage (g_active:1361,1369); cleared by Jump_Start with 0x100.</summary>
    public const uint Damaged = 0x80;
    /// <summary>Knockback gate (bg_animconditions:570); cleared by Jump_Start with 0x80.</summary>
    public const uint KnockbackGate = 0x100;
    /// <summary>Set when a weapon raises while prone/gunner (bg_weapons:2387); PmoveSingle clears it at 00851490 and reads it with prone to zero move.</summary>
    public const uint WeaponProneRaise = 0x200;
    /// <summary>Blocks Jump_Check and weapon processing; PmoveSingle clears it when neither attack bit is held (source_part102.cpp:821).</summary>
    public const uint WeaponFrozen = 0x400;
    /// <summary>Alternate weapon-frozen gate (source_part102.cpp:626; bg_weapons:2846; PM_UpdateSprint:1144). Setter not recovered.</summary>
    public const uint WeaponFrozen2 = 0x800;
    /// <summary>Set when prone is denied (source_part98:2587) and for gunners (bg_pmove:907); PmoveSingle clears it at entry (source_part102.cpp:703).</summary>
    public const uint ProneBlocked = 0x1000;
    /// <summary>Set when Ladder is cleared (bg_pmove:904; source_part99:135); PM_CheckLadderMove clears it when walking/swimming.</summary>
    public const uint LadderWas = 0x2000;
    /// <summary>Jump_Start sets it (source_part79:808); Jump_ApplySlowdown/PM_DropTimers clear it.</summary>
    public const uint Jumped = 0x4000;
    /// <summary>PM_UpdateSprint sets/clears it (source_part100:1208,1216).</summary>
    public const uint Sprint = 0x8000;
    /// <summary>Melee charge: PmoveSingle forces forwardmove=127 while set (source_part102.cpp:622; bg_pmove:456).</summary>
    public const uint MeleeCharge = 0x20000;
    /// <summary>Blocks sprint start (source_part100:1183). Setter not recovered.</summary>
    public const uint SprintBlock = 0x40000;
    /// <summary>Blocks Jump_Check (bg_jump:74). Setter not recovered.</summary>
    public const uint JumpBlock = 0x80000;
    /// <summary>Dive-to-prone flag read by bg_dtp and PM_CheckDuck's Dtp_CanMove gate (source_part98:2510).</summary>
    public const uint Dive = 0x200000;
    /// <summary>Session/vehicle gate (g_active:62; bg_slidemove:1740).</summary>
    public const uint VehicleSession = 0x400000;
    /// <summary>Stance-disallow mask 0x3800000 component (source_part98:2522-2539).</summary>
    public const uint StanceDisallowA = 0x800000;
    /// <summary>Stance-disallow mask 0x3800000 component (source_part98:2522-2539).</summary>
    public const uint StanceDisallowB = 0x1000000;
    /// <summary>DDL gametype condition (source_part102.cpp:858-864).</summary>
    public const uint GametypeCondition = 0x2000000;
    /// <summary>Client-prediction flag (bg_pmove:213-225).</summary>
    public const uint ClientPredicted = 0x4000000;
    /// <summary>PM_DropTimers reads it with groundEntityNum == 0x3fe (source_part99:1021).</summary>
    public const uint LadderTop = 0x8000000;
}

/// <summary>
/// usercmd_s button_bits assignments recovered from the movement/weapon sources.
/// button_bits is a bitarray_64_ (two uints); only the bits the dispatch touches are named.
/// </summary>
internal static class T6ButtonBits
{
    /// <summary>Bit 2: PmoveSingle's location-selection gate (source_part102.cpp:693,768).</summary>
    public const uint Use = 1u << 2;
    /// <summary>Bit 21 (0x200000): +jump (bg_jump:77; PM_UpdateSprint:1168).</summary>
    public const uint Jump = 1u << 21;
    /// <summary>
    /// Bit 22 (0x400000): the crouch request. CL_AddCurrentStanceToCmd (server 0x004caad0) sets it for the client's
    /// preferred crouch and PM_CheckDuck (0x0084b4e0, 0x0084bb4a) reads it; the retail bitarray calls it button 9.
    /// </summary>
    public const uint Crouch = 1u << 22;
    /// <summary>Bit 23 (0x800000): the prone request (retail button 8), set the same way.</summary>
    public const uint Prone = 1u << 23;
    /// <summary>
    /// Bit 19 (0x80000): the stance key is held directly (CL_KeyMove 0x004cab40 sets it with +stance / +prone held, and
    /// CL_AddCurrentStanceToCmd clears it). PM_CheckDuck raises no stance-denied event while it is set.
    /// </summary>
    public const uint StanceHeld = 1u << 19;
    /// <summary>
    /// Word 1 bit 19 (0x80000): the dive button. CL_AddCurrentStanceToCmd (server 0x004caad0) sets it for the dive-to-prone
    /// stance and Dtp_IsDtp (0x00833b20) tests it.
    /// </summary>
    public const uint Dive = 1u << 19;
    /// <summary>Bit 24 (0x1000000): PM_UpdateLean's positive lean request (lean sign +1).</summary>
    public const uint LeanPositive = 1u << 24;
    /// <summary>Bit 25 (0x2000000): PM_UpdateLean's negative lean request (lean sign -1).</summary>
    public const uint LeanNegative = 1u << 25;
    /// <summary>Bit 30 (0x40000000): +sprint (PM_UpdateSprint:1144,1180).</summary>
    public const uint Sprint = 1u << 30;
    /// <summary>Bit 31 (0x80000000): +attack (PmoveSingle:786 reads sign bit).</summary>
    public const uint Attack = 1u << 31;

    // Retail button masks applied to cmd.button_bits by PmoveSingle's weapon gates.
    public const uint FrozenByWeaponMask = 0x03200000;   // cleared when frozen by weapon (source_part102.cpp:633)
    public const uint LinkMask = 0x60200000;             // cleared when linked (source_part102.cpp:643)
    public const uint WeaponFrozenMask = 0x80c80000;     // kept when 0x400 set (source_part102.cpp:651)
    public const uint WeaponFrozen2Mask = 0x00c80000;    // kept in the alternate frozen path (source_part102.cpp:662)
    public const uint UseLocationMask = 0x40d80004;      // kept when bit 2 set (source_part102.cpp:695)
}

/// <summary>
/// SprintState (playerState_s +1208, 28 bytes; pdb_layout_checks.cpp:27654-27661).
/// </summary>
internal sealed class T6SprintState
{
    public int SprintButtonUpRequired; // +0
    public int SprintDelay;            // +4
    public int LastSprintStart;        // +8
    public int LastSprintEnd;          // +12
    public int SprintStartMaxLength;   // +16
    public int SprintDuration;         // +20
    public int SprintCooldown;         // +24
}

/// <summary>
/// usercmd_s as consumed by PmoveSingle. The retail struct is 68 bytes (Pmove_1 copies
/// 17 dwords from serverTime through button_bits); only the fields the dispatch reads are modelled.
/// </summary>
internal sealed partial class T6UserCmd // G5a: partial (weapon members in T6UserCmdWeapons.cs)
{
    public int ServerTime;
    public sbyte Forwardmove;
    public sbyte Rightmove;
    public uint ButtonBits0;
    public uint ButtonBits1;
    /// <summary>
    /// usercmd_s.angles[0] / [1] (cmd +0xc / +0x10), retail ints holding the unsigned 16-bit angle CL_FinishMove writes
    /// ((int)(angle * 0x43360b61) &amp; 0xffff, <see cref="T6Angles.AngleToUserCmd"/>); the wire carries the same value.
    /// PM_UpdateViewAngles_Clamp adds playerState.delta_angles to angle * 360/65536.
    /// </summary>
    public int AnglesPitch;
    public int AnglesYaw;
    public int AnglesRoll;
    public uint WeaponData;
    public int MeleeChargeEnt = 0x3ff; // AimAssist_ClearAutoMeleeState: no target until aim assist supplies one.

    internal T6UserCmd Copy() => new T6UserCmd
    {
        ServerTime = ServerTime,
        Forwardmove = Forwardmove,
        Rightmove = Rightmove,
        ButtonBits0 = ButtonBits0,
        ButtonBits1 = ButtonBits1,
        AnglesPitch = AnglesPitch,
        AnglesYaw = AnglesYaw,
        AnglesRoll = AnglesRoll,
        WeaponData = WeaponData,
        MeleeChargeEnt = MeleeChargeEnt
    }.CopyWeaponFields(this).CopyLocationFields(this); // G5a
}

/// <summary>
/// The playerState_s fields PmoveSingle and its direct callees read or write.
/// The retail struct is ~0x1a00 bytes; only the movement-relevant subset is modelled.
/// </summary>
internal sealed partial class T6PlayerState
{
    public Vector3 Origin;
    public Vector3 Velocity;
    public float ViewanglesPitch;
    public float ViewanglesYaw;
    public int ViewHeightTarget;
    public float ViewHeightCurrent;
    public int Waterlevel;
    public uint PmFlags;
    public int PmType = (int)T6PmType.Normal;
    public uint EFlags;
    public uint EFlags2;
    public uint OtherFlags;
    public uint LinkFlags;
    public int Weaponstate;
    public int WeaponstateLeft;
    public int WeaponTime;
    public int WeaponTimeLeft;
    public int WeaponIdleTime;
    public uint WeapFlags;
    public float Leanf;
    public int CommandTime;
    public int GroundEntityNum = 0x3ff;
    public int JumpTime;
    public float JumpOriginZ;
    public int PmTime;
    /// <summary>playerState_s.gravity (+0x8c) is an int: PM_WalkMove/Jump_Start/Jump_ClampVelocity convert it with cvtdq2ps.</summary>
    public int Gravity = 800;
    /// <summary>playerState_s.speed (+0x94): ClientThink writes Dvar_GetInt(g_speed) (default 0xbe = 190) every command (g_active_mp 0057512x).</summary>
    public int Speed = 190;
    /// <summary>playerState_s.moveSpeedScaleMultiplier (+0x50c): PM_CmdScale_Walk's final factor; the MP scripts set it with setmovespeedscale(1).</summary>
    public float MoveSpeedScaleMultiplier = 1f;
    /// <summary>playerState_s.shellshockIndex (+0x58c): indexes bg_shellshockParms when pm_flags 0x10000 is set.</summary>
    public int ShellshockIndex;
    public int ShellshockTime, ShellshockDuration;
    /// <summary>playerState_s.visionSetLerpRatio (+0x5dc): above 0 while a flashbang's flare is on the player (PM_UpdateVisionAnims).</summary>
    public float VisionSetLerpRatio;
    /// <summary>playerState_s.movementDir (+0xf8): written by PM_SetMovementDir.</summary>
    public int MovementDir;
    /// <summary>playerState_s.legsTimer / torsoTimer: PM_DropTimers counts them down by pml.msec.</summary>
    public int LegsTimer;
    public int TorsoTimer;
    /// <summary>playerState_s.viewHeightLerpTime/Target/Down (+0x20c/+0x210/+0x214): read by PM_GetViewHeightLerp.</summary>
    public int ViewHeightLerpTime;
    public int ViewHeightLerpTarget;
    public int ViewHeightLerpDown;
    /// <summary>playerState_s.offHandWeapon / meleeWeapon weaponData: BG_GetViewmodelWeaponIndex selects them in the offhand/melee states.</summary>
    public uint OffHandWeaponData;
    public uint MeleeWeaponData;
    /// <summary>playerState_s.predictableEvents[4] / predictableEventParms[4]: the ring the BG event helpers write at sequence &amp; 3.</summary>
    public int[] PredictableEvents { get; private set; } = new int[4];
    public int[] PredictableEventParms { get; private set; } = new int[4];
    public float ProneDirection;
    public float FTorsoPitch;
    public float FWaistPitch;
    public T6SprintState SprintState = new();
    public int MantleStateFlags;
    public Vector3 VLadderVec;
    public uint Perks0;
    public uint Perks1;
    public uint Perks2;
    public uint Perks3;
    public int PredictableEventSequence;
    public int ClientNum;
    public float AimSpreadScale;
    public float FWeaponPosFrac;
    public int LocationSelectionInfo;
    public int LocationSelectionType;
    public uint WeaponData;
    public int VehicleStateEntity = 0x3ff;
    public Vector3 VehicleStateVelocity;
    public Vector3 VehicleStateOrigin, VehicleStateAngles, VehicleStateAngVelocity;
    public Vector2 VehicleStateTilt, VehicleStateTiltVelocity;
    public float VehicleStateTargetHeightDelta, VehicleStateLastGroundHeight;
    public bool VehicleStateFullPhysics;
    public uint VehicleStateFlags;
    public int MoverEntityNum;
    public int MoverTimestamp;
    public int DamageTimer;
    /// <summary>playerState_s.damageDuration (+0xe8): the length of the current damage effect; the stumble and flinch tests compare the timer with it.</summary>
    public int DamageDuration;
    /// <summary>legsAnimDuration (+220), milliseconds: the movement code's turn hold reads it (PM_Footsteps_NotMoving); the animation script writes it.</summary>
    public int LegsAnimDuration { get; set; }
    public bool BRunLeftGun;

    // Lane M (mantle/ladder/swim) fields. mantleState is { yaw, timer, transIndex, flags }
    // (ghidra_types.h:47331); its flags word is MantleStateFlags above.
    public float MantleYaw;
    public int MantleTimer;
    public int MantleTransIndex;
    /// <summary>ps->delta_angles.y, adjusted by Mantle_CapView and PM_UpdateViewAngles_LadderClamp.</summary>
    public float DeltaAnglesYaw;
    public bool MountAvailable;
    public Vector3 MountPos;
    public float MountDir;
    public int CursorHintEntIndex = 0x3ff;

    // Lane G (ground trace / step slide) fields.
    /// <summary>playerState_s.groundType (+0xb0): PM_GroundTrace's (sflags &gt;&gt; 20) &amp; 0x3f.</summary>
    public int GroundType;
    /// <summary>playerState_s.slideTime: PM_GroundTrace's slick-surface (sflags 2) start time.</summary>
    public int SlideTime;
    /// <summary>playerState_s.bobCycle (+0x8): PM_Footsteps / BG_CalcBob and PM_StepSlideMove's stair bob advance.</summary>
    public int BobCycle;

    /// <summary>
    /// A copy of the whole modelled playerState: the cgame's snapshot / predictedPlayerState copies
    /// (memcpy of 0x2a08 bytes in CG_InterpolatePlayerState and CG_PredictPlayerState_Internal).
    /// </summary>
    internal T6PlayerState Clone()
    {
        var copy = (T6PlayerState)MemberwiseClone();
        copy.PredictableEvents = (int[])PredictableEvents.Clone();
        copy.PredictableEventParms = (int[])PredictableEventParms.Clone();
        copy.SprintState = new T6SprintState
        {
            SprintButtonUpRequired = SprintState.SprintButtonUpRequired,
            SprintDelay = SprintState.SprintDelay,
            LastSprintStart = SprintState.LastSprintStart,
            LastSprintEnd = SprintState.LastSprintEnd,
            SprintStartMaxLength = SprintState.SprintStartMaxLength,
            SprintDuration = SprintState.SprintDuration,
            SprintCooldown = SprintState.SprintCooldown,
        };
        CloneWeaponState(copy);
        return copy;
    }
}

/// <summary>
/// pml_t groundTrace subset. The retail trace_t is 0x90 bytes; the movement path only
/// reads fraction, sflags, walkable and normal.
/// </summary>
internal sealed class T6PmlGroundTrace
{
    public float Fraction = 1f;
    public uint Sflags;
    public int Cflags;
    public int HitId;
    public bool AllSolid, StartSolid;
    /// <summary>trace_t.hitType (pml+0x5c): PM_DoSlideAdjustments' slick branch requires TRACE_HITTYPE_NONE (0) to be false.</summary>
    public int HitType;
    public bool Walkable;
    public Vector3 Normal;

    /// <summary>pml->groundTrace = trace (PM_GroundTrace / PM_CorrectAllSolid copy the whole trace_t).</summary>
    public void CopyFrom(T6GjkTraceResult trace)
    {
        Fraction = trace.Fraction;
        Sflags = unchecked((uint)trace.Sflags);
        Cflags = trace.Cflags;
        HitId = trace.HitId;
        HitType = trace.HitType;
        AllSolid = trace.AllSolid;
        StartSolid = trace.StartSolid;
        Walkable = trace.Walkable;
        Normal = trace.Normal;
    }
}

/// <summary>
/// pml_t (0xa0 bytes; source_part102.cpp:609 static_assert). Only the fields the
/// dispatch and its direct callees read are modelled.
/// </summary>
internal sealed class T6Pml
{
    public int Msec;
    public float Frametime;
    public Vector3 Forward;
    public Vector3 Right;
    public Vector3 Up;
    public Vector3 PreviousOrigin;
    public Vector3 PreviousVelocity;
    public int GroundPlane;
    public int AlmostGroundPlane;
    public int Walking;
    public uint Holdrand;
    public T6PmlGroundTrace GroundTrace = new();
}

/// <summary>
/// pmove_t: the per-player movement context passed to PmoveSingle.
/// </summary>
internal sealed class T6Pmove
{
    public T6PlayerState Ps = new();
    public T6UserCmd Cmd = new();
    public T6UserCmd Oldcmd = new();
    public uint Tracemask;
    public int Handler;
    public Vector3 Mins;
    public Vector3 Maxs;
    public int LocalClientNum;
    public int ProneChange;
    public int Numtouch;
    public int NumGlassTouch;
    /// <summary>pmove_t.touchGlasses[32]: the glass records PM_AddTouchGlass collected (ClientImpacts -> GlassSv_Touch).</summary>
    public readonly int[] TouchGlasses = new int[32];
    // Paired ZM pmove_t +0xc60/+0xc64: these survive the first 0x270-byte
    // ClientThink scratch clear and retire with the per-client context.
    public bool HasGravityOverride;
    public int GravityOverride;
    /// <summary>
    /// sSessionModeState (retail global, server 0x026647c8). Bit 0x10 is the zombies session: it gates the
    /// PM_AirMove gravity override, the PM_CmdScale_Walk zombie speed dvars, PM_GetMoveSpeedScale, the sprint
    /// button perk path and the PmoveSingle velocity truncation. 0 is a multiplayer session.
    /// </summary>
    public uint SessionModeState;
    /// <summary>
    /// The movement dvars (retail globals) at their registration defaults. WalkingCharacter's
    /// IT6MoveEnvironment.Dvars returns this same instance, so both access paths read one set of values.
    /// </summary>
    public T6MovementDvars Dvars = new();
    // Mantle_Start/Mantle_Move outputs read by ClientThink (G_AddPlayerMantleBlockage, "mantle_start").
    public bool MantleStarted;
    public Vector3 MantleEndPos;
    public int MantleDuration;
    // Lane G: the GJK player-trace state (pm->m_gjkcc_input, gjkcc_info and pm->proximity_data), and the
    // PM_StepSlideMove / PM_AddTouchEnt outputs.
    public T6GjkContext? Gjk;
    public float ViewChange;
    public int ViewChangeTime;
    public float Xyspeed;
    public readonly int[] Touchents = new int[0x20];
    /// <summary>
    /// pm->currentPitch / averagePitch / nextPitch / pitchHistory (pmove_t +0x1b4, +0x1b8, +0x1bc, +0x1c0, 30 floats):
    /// PM_Footsteps' slope history, bg_slopeFrames frames of PM_CalcPlayerPitch. The animation conditions read
    /// <see cref="AveragePitch"/> as the ground slope the player faces.
    /// </summary>
    public float CurrentPitch, AveragePitch;
    public int NextPitch;
    public readonly float[] PitchHistory = new float[30];

    /// <summary>Resets the per-think fields while preserving persistent per-client state (Gjk, Dvars, GravityOverride, Ps buffer).</summary>
    public void ResetForClientThink(int handler)
    {
        Tracemask = 0;
        Handler = handler;
        Mins = default;
        Maxs = default;
        LocalClientNum = -1;
        ProneChange = 0;
        Numtouch = 0;
        NumGlassTouch = 0;
        SessionModeState = 0;
        MantleStarted = false;
        MantleEndPos = default;
        MantleDuration = 0;
        ViewChange = 0;
        ViewChangeTime = 0;
        Xyspeed = 0;
        CurrentPitch = 0;
        AveragePitch = 0;
        NextPitch = 0;
        Array.Clear(PitchHistory);
    }
}
