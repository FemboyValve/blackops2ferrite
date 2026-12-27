using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using T6.Content.Gsc;
using T6.Content.Loader;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// Client aim assist on the mouse path: the aim-target registry, the screen targets and the auto-melee (knife lunge)
// selection that fills the usercmd's meleeChargeEnt / meleeChargeDist. The server half (PM_MeleeChargeStart /
// PM_MeleeChargeUpdate) is T6PmWeaponOffhand.cs / T6PmoveShared.cs.
//
// Addresses are t6zm / t6mp (server recovery in brackets). Arithmetic follows t6zm: SSE single precision unless a
// comment names the x87 stack (process-default 53-bit precision: double here, one rounding at the store).
//
//   AimTarget_UpdateClientTargets     005af4f0 / 00673e60 [004073f0]  CG_DrawActiveFrame after CG_AddPacketEntities
//   AimTarget_ProcessEntityInternal   0069a8f0 / 0042d9b0 [00407360]
//   AimTarget_IsTargetValid           00792070 / 00794640 [00406d40]
//   AimTarget_CreateTarget            007922b0 / 00794880 [00407160]
//   AimTarget_GetTargetBounds         00791c90 /          [00406550]
//   AimTarget_GetTagPos (centity)     00791b20 / 007940f0 [00406330]
//   AimTarget_GetTagUpdateInterval    00791a30 / 00794000 [00406150]
//   CachedTag_GetTagPos               0066dc80 / 0047ab00 [00457fb0]  (CachedTag_UpdateTagInternal [00457e10])
//   AimTarget_AddTargetToList         007919c0 / 00793f90 [004060e0]
//   AimTarget_GetClientTargetList     0060a500 / 006c51f0              std::_Sort 0042ef40 [004074e0], AimTarget_CompareTargets 0086b7f0
//   AimTarget_IsTargetVisible         006f2640 / 004fe0a0 [00406f20]  FX visibility 004bd670 (FX_GetClientVisibility 006806f0)
//   AimTarget_RegisterDvars           007917d0 / 00793d80 [00405d60]  (DvarCatalog.CgInit.g.cs)
//   CG_PlayerInViewFrustum            005dab80 / 004aec10 [0046c290]  R_CullPoint 00722d90 / 00725570 [0088a220]
//   R_SetupWorldSurfacesDpvs planes   00721790 / 00723f70 [00888a90]  R_FrustumClipPlanes 0071aca0
//   AimAssist_Setup                   0064c540 / 005f2cc0 [00402d00]  CG_ProcessSnapshots, after the initial transition
//   AimAssist_BackupPlayerState       004e8e30 / 00574e90 [00402dc0]  CG_PredictPlayerState
//   AimAssist_UpdateScreenTargets     0068bdd0 / 004f9440 [004038d0]  CG_DrawActiveFrame after the view
//   AimAssist_CreateScreenMatrix      0078f740 /          [00402f80]
//   AimAssist_ConvertToClipBounds     0078f7e0 /          [00403150]
//   AimAssist_AddToTargetList         0078fc10 / 007921d0 [00403640]
//   AimAssist_UpdateMouseInput        004d3090 / 0059f670 [00405cb0]  CL_MouseMove 004fbd20 (call 004fbece)
//   AimAssist_UpdateTweakables        007908d0 /          [00401270]
//   AimAssist_ApplyAutoMelee          004dd230 / 0049c2d0 [004057f0]
//   AA_GetAutoMeleeRange              0048c070 /          [004011e0]
//   AimAssist_IsMeleePressed          00791750 / 00793d00 [00405550]
//   AimAssist_GetTargetFromEntity     0078fdf0 / 007923b0 [00403cb0]
//   AimAssist_GetBestTarget           0078fe20 / 007923e0 [00403ce0]
//   AimAssit_ShouldMeleeChargeMoveLimit 00790770 /        [004055e0]
//   AimAssist_ClearAutoMeleeTarget    00790730 / 00792cf0 [004053c0]
//   AimAssist_ScreenTargetGetAimPos   00496000 / 00495090 [00405bd0]
//   AimAssist_CalcAimPos              0078fcf0 / 007922b0 [004037b0]
//   AimAssist_UpdateAutoMeleeTarget   00791630 / 00793be0 [00405400]
//
// Only the mouse path exists on PC: AimAssist_UpdateGamePadInput (0044cf70) and its auto-aim / lock-on / slowdown /
// turn-rate arms are never called with the keyboard-and-mouse last input; the fields it alone writes are not ported.
// ============================================================================
internal sealed class T6ClientAimAssist(IT6ClientGame game)
{
    // AimTarget (0x2c).
    internal struct AimTarget
    {
        public int EntIndex;
        public float WorldDistSqr;
        public Vector3 Mins, Maxs, Velocity;
    }

    // AimScreenTarget (0x44).
    internal struct ScreenTarget
    {
        public int EntIndex;
        public Vector2 ClipMins, ClipMaxs;
        public Vector3 AimPos, Velocity, Origin;
        public float DistSqr, CrosshairDistSqr;
        public bool AimPosValid;
    }

    // cached_client_tag_t (ClientTagCache: aim_head_tag, aim_highest_tag, tag_flash), the fields the aim tags read.
    sealed class CachedTag { public int Time; public Vector3 LastLocalTagOrigin; }
    sealed class ClientTagCache { public readonly CachedTag AimHead = new(), AimHighest = new(), TagFlash = new(); }

    // FxVisBlocker (0x10): retail FX_AddVisBlocker (00564640) / FX_GetClientVisibility (t6zm 006806f0 / 0055d830).
    internal struct FxVisBlocker
    {
        public Vector3 Origin;
        public ushort Radius;
        public ushort Visibility;
    }

    const int MaxTargets = 0x40, NoEntity = 0x3ff, MaxVisBlockers = 0x100;
    const int AMS_NOT_ACTIVE = 0, AIM_MELEE_STATE_TARGETED = 1, AIM_MELEE_STATE_UPDATING = 2;

    // ---- atGlobArray[lcn] (t6zm 0103cfc8) ----
    readonly AimTarget[] targets = new AimTarget[MaxTargets];
    int targetCount;

    // ---- aaGlobArray[lcn] (t6zm 0103bcd0) ----
    // AimAssistPlayerState (+0x00).
    Vector3 psOrigin, psViewangles, psVelocity, psLinkAngles;
    uint psEFlags, psLinkFlags, psPmFlags;
    int psPmType;
    ulong psWeapFlags;
    int psWeaponstate, psSpeed;
    float psWeaponPosFrac, psViewHeightCurrent;
    uint psWeapon, psMeleeWeapon;
    bool psHasAmmo, psIsDualWielding, psTargetAssistDisabled, psOnMovingPlatform;
    int localClientNum;                                     // +0x68
    bool initialized;                                       // +0x6c
    // AimTweakables (+0x70).
    float slowdownRegionWidth, slowdownRegionHeight, autoAimRegionWidth, autoAimRegionHeight,
        autoMeleeRegionWidth, autoMeleeRegionHeight, lockOnRegionWidth, lockOnRegionHeight;
    Vector3 viewOrigin, viewAngles;                         // +0x90 / +0x9c
    readonly float[] viewAxis = new float[9];               // +0xa8
    float fovTurnRateScale, fovScaleInv, adsLerp;           // +0xcc / +0xd0 / +0xd4
    float screenWidth, screenHeight;                        // +0xe0 / +0xe4
    readonly float[] screenMtx = new float[16], invScreenMtx = new float[16];   // +0xf0 / +0x130
    readonly ScreenTarget[] screenTargets = new ScreenTarget[MaxTargets];      // +0x170
    int screenTargetCount;                                  // +0x1270
    int autoAimTargetEnt;                                   // +0x1274
    bool autoAimActive, autoAimJustGotTarget, autoAimHasRealTarget, aimSlowdownActive;
    int aimSlowdownTargetEnt, autoMeleeTargetEnt;           // +0x1290 / +0x1294
    int autoMeleeState;                                     // +0x1298
    float autoMeleePitch, autoMeleePitchTarget, autoMeleeYaw, autoMeleeYawTarget;   // +0x129c..
    int lockOnTargetEnt;                                    // +0x12ac
    uint prevButtons0, prevButtons1;                        // +0x12b0 / +0x12b4
    bool overrideSnapWidthAndLerp;                          // +0x12b8
    float overrideAutoaimWidthValue;                        // +0x12c0

    // centity_t.clientTagCache of the client slots (CG_InitClientEntityCaches 00662070: one zeroed cache per entity below
    // com_maxclients, at CG_Init).
    readonly Dictionary<int, ClientTagCache> tagCaches = [];
    // dpvsGlob.views[lcn][0].frustumPlanes / frustumPlaneCount (R_SetupWorldSurfacesDpvs), the last rendered scene's.
    readonly Vector4[] frustumPlanes = new Vector4[6];
    int frustumPlaneCount;

    // FxSystem.visStateBufferWrite / visStateBufferRead (FX_AddVisBlocker 00564640 / FX_GetClientVisibility 0055d830).
    FxVisBlocker[] visWriteBuffer = new FxVisBlocker[MaxVisBlockers];
    FxVisBlocker[] visReadBuffer = new FxVisBlocker[MaxVisBlockers];
    int visWriteCount, visReadCount;

    // The frame's owners.
    T6ClientScriptWorld world = null!;
    LuiCodEngine engine = null!;
    LuiCodCgame cg = null!;
    T6CgView view = null!;
    bool useAlternateAimAssistParams;
    T6PlayerState predicted = null!;

    /// <summary>The cgame's world tag of a client entity's DObj (CG_DObjGetWorldTagPos 0045e5e0), null without the tag.
    /// Unset: the client DObj owner's (T6ClientDObjDispatch). A host without evaluated client DObjs may substitute its own.</summary>
    internal Func<int, int, string, Vector3?>? TagSource { get; set; }

    /// <summary>Whether a live effect can hold an FX_ELEM_BLOCK_SIGHT element (elemDef flags 0x2000, the producer of the
    /// FX visibility blockers FX_AddVisBlocker 00564640 adds during the FX draw). Null: the client has no FX system.</summary>
    internal Func<bool>? SightBlockingEffectsActive { get; set; }

    internal delegate ReadOnlySpan<FxVisBlocker> VisBlockersSource();

    /// <summary>Optional external source of the current frame's published FX visibility blockers (FX_GetClientVisibility 0055d830).
    /// When null, <see cref="FX_GetClientVisibility(Vector3, Vector3)"/> reads the internal double-buffered vis state filled via
    /// <see cref="AddVisBlocker"/> / <see cref="SwapVisState"/>.</summary>
    internal VisBlockersSource? VisBlockers { get; set; }

    /// <summary>FX_AddVisBlocker (00564640): records a sight-blocking FX sphere into the write vis buffer (max 256).</summary>
    internal void AddVisBlocker(Vector3 posWorld, float radius, float opacity)
    {
        if (visWriteCount >= MaxVisBlockers) return;
        visWriteBuffer[visWriteCount++] = new FxVisBlocker
        {
            Origin = posWorld,
            Radius = unchecked((ushort)(int)(radius * 16.0f)),
            Visibility = unchecked((ushort)(int)((1.0f - opacity) * 65535.0f + 0.5f)),
        };
    }

    /// <summary>Publishes the write vis buffer as the read vis buffer for the next visibility queries and resets the write count.</summary>
    internal void SwapVisState()
    {
        (visReadBuffer, visWriteBuffer) = (visWriteBuffer, visReadBuffer);
        visReadCount = visWriteCount;
        visWriteCount = 0;
    }

    internal bool Initialized => initialized;
    internal int AutoMeleeTargetEnt => autoMeleeTargetEnt;
    internal int AutoMeleeState => autoMeleeState;
    internal int ScreenTargetCount => screenTargetCount;
    internal int TargetCount => targetCount;

    // ===== AimAssist_Init (t6mp 004e05.. via CG_Init) + AimTarget_Init (t6zm 0056dd70) + CG_InitClientEntityCaches =====
    /// <summary>CG_Init: aaGlobArray[lcn] and atGlobArray[lcn] cleared, the client slots' tag caches created zeroed.</summary>
    internal void CgInit(int maxClients)
    {
        ClearAimAssist();
        Array.Clear(targets); targetCount = 0;
        frustumPlaneCount = 0;
        visWriteCount = 0; visReadCount = 0;
        tagCaches.Clear();
        for (int i = 0; i < maxClients; ++i) tagCaches[i] = new ClientTagCache();
    }

    /// <summary>ResetEntity_Internal (killcam exit): clears cached aim targets, screen targets, and active lock/melee target handles.</summary>
    internal void ClearTargetsForKillcamExit()
    {
        Array.Clear(targets);
        targetCount = 0;
        Array.Clear(screenTargets);
        screenTargetCount = 0;
        autoAimTargetEnt = autoMeleeTargetEnt = lockOnTargetEnt = aimSlowdownTargetEnt = NoEntity;
        autoAimActive = autoAimJustGotTarget = autoAimHasRealTarget = aimSlowdownActive = false;
        autoMeleeState = AMS_NOT_ACTIVE;
        autoMeleePitch = autoMeleePitchTarget = autoMeleeYaw = autoMeleeYawTarget = 0.0f;
    }

    // memset(aaGlob, 0, 0x12d0).
    void ClearAimAssist()
    {
        psOrigin = psViewangles = psVelocity = psLinkAngles = default;
        psEFlags = psLinkFlags = psPmFlags = 0; psPmType = 0; psWeapFlags = 0; psWeaponstate = psSpeed = 0;
        psWeaponPosFrac = psViewHeightCurrent = 0; psWeapon = psMeleeWeapon = 0;
        psHasAmmo = psIsDualWielding = psTargetAssistDisabled = psOnMovingPlatform = false;
        localClientNum = 0; initialized = false;
        slowdownRegionWidth = slowdownRegionHeight = autoAimRegionWidth = autoAimRegionHeight = 0;
        autoMeleeRegionWidth = autoMeleeRegionHeight = lockOnRegionWidth = lockOnRegionHeight = 0;
        viewOrigin = viewAngles = default; Array.Clear(viewAxis);
        fovTurnRateScale = fovScaleInv = adsLerp = screenWidth = screenHeight = 0;
        Array.Clear(screenMtx); Array.Clear(invScreenMtx); Array.Clear(screenTargets); screenTargetCount = 0;
        autoAimTargetEnt = 0; autoAimActive = autoAimJustGotTarget = autoAimHasRealTarget = aimSlowdownActive = false;
        aimSlowdownTargetEnt = autoMeleeTargetEnt = 0; autoMeleeState = 0;
        autoMeleePitch = autoMeleePitchTarget = autoMeleeYaw = autoMeleeYawTarget = 0;
        lockOnTargetEnt = 0; prevButtons0 = prevButtons1 = 0; overrideSnapWidthAndLerp = false; overrideAutoaimWidthValue = 0;
    }

    void Bind(T6ClientScriptWorld world, T6CgView view, bool useAlternate, T6PlayerState predicted)
    {
        this.world = world;
        engine = world.Engine;
        cg = engine.cgArray ?? throw new GscTrapException(0x005419e0, "Aim assist has no cgame");
        this.view = view;
        useAlternateAimAssistParams = useAlternate;
        this.predicted = predicted;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Dvars (the client's; a missing dvar reads 0 / false like the retail null-dvar arms)
    // ---------------------------------------------------------------------------------------------------------------
    uint Dvar(string name) => (engine.Dvars ?? throw new GscTrapException(0x005ff860, "Aim assist has no client dvars"))
        .FindVar(Encoding.Latin1.GetBytes(name));
    float DvarFloat(string name) { uint d = Dvar(name); return d == 0 ? 0.0f : engine.Dvars!.GetFloat(d); }
    bool DvarBool(string name) { uint d = Dvar(name); return d != 0 && engine.Dvars!.GetBool(d); }
    int DvarInt(string name) { uint d = Dvar(name); return d == 0 ? 0 : engine.Dvars!.GetInt(d); }

    static string ScrConst(string member)
    {
        foreach (var (_, name, text) in GscConsts.LoadOrder)
            if (name == member) return text;
        throw new KeyNotFoundException(member);
    }
    static readonly string AimBone = ScrConst("aim_bone"), AimHighestBone = ScrConst("aim_highest_bone"),
        AimVisBone = ScrConst("aim_vis_bone");

    // ===== t6zm 0064c540: AimAssist_Setup(lcn, ps) =====
    // The first snapshot's transition: aaGlob cleared, the screen size from the client's scrPlaceView (realViewportSize),
    // no targets, then AimAssist_BackupPlayerState.
    internal void Setup(T6ClientScriptWorld world, T6CgView view, bool useAlternate, T6PlayerState ps)
    {
        Bind(world, view, useAlternate, ps);
        var place = engine.hudDraw.ScrPlace_GetView(0);                                       // 0064c549 0058f9c0
        ClearAimAssist();
        initialized = true;
        localClientNum = 0;
        fovTurnRateScale = 1.0f;
        fovScaleInv = 1.0f;
        screenWidth = place.realViewportSize.X;
        screenHeight = place.realViewportSize.Y;
        autoAimTargetEnt = autoMeleeTargetEnt = lockOnTargetEnt = aimSlowdownTargetEnt = NoEntity;
        autoAimActive = false; autoAimJustGotTarget = false; autoAimHasRealTarget = false; aimSlowdownActive = false;
        BackupPlayerState(ps);
    }

    // ===== t6zm 004e8e30: AimAssist_BackupPlayerState(lcn, ps) =====
    internal void BackupPlayerState(T6PlayerState ps)
    {
        var defs = game.WeaponDefs;
        psVelocity = ps.VehicleStateEntity != NoEntity ? ps.VehicleStateVelocity : ps.Velocity;
        psLinkAngles = ps.LinkAngles;
        psOrigin = ps.Origin;
        psEFlags = ps.EFlags;
        psLinkFlags = ps.LinkFlags;
        psPmFlags = ps.PmFlags;
        psPmType = ps.PmType;
        psWeapFlags = ps.WeapFlags;
        psWeaponstate = ps.Weaponstate;
        psWeaponPosFrac = ps.FWeaponPosFrac;
        psViewHeightCurrent = ps.ViewHeightCurrent;
        psSpeed = ps.Speed;
        psWeapon = CG_GetPlayerWeapon(ps);                                                      // 004e8f00 00671a40
        // 004f9800: BG_IsUseAsMeleeWeapon(ps.weapon) ? ps.weapon : ps.meleeWeapon.
        psMeleeWeapon = T6BgWeaponsPs.IsUseAsMeleeWeapon(defs, ps.WeaponData) ? ps.WeaponData : ps.MeleeWeaponData;
        // On a moving platform: g_entities[groundEntityNum].s.lerp.eFlags2 bit 31 (the listen server's gentities).
        psOnMovingPlatform = ps.GroundEntityNum != NoEntity &&
            game.ServerImage is { } serverImage &&
            (serverImage.Memory.U32(T6GameMemory.Ent(ps.GroundEntityNum) + GE.s_lerp + (uint)GL.LerpEntityState.eFlags2) & 0x80000000) != 0;
        psViewangles = T6Angles.VecToAngles(CG_GetPlayerViewDirection(ps));                      // 004e8f4d 00598f40, 006d9c60
        psHasAmmo = T6BgWeaponsAmmo.WeaponAmmo(defs, ps, psWeapon) > 0 || ps.ThrowBackGrenadeTimeLeft > 0;
        psIsDualWielding = T6BgWeapons.IsDualWield(defs, psWeapon);
        psTargetAssistDisabled = true;
    }

    // t6zm 00671a40: CG_GetPlayerWeapon(ps, lcn).
    uint CG_GetPlayerWeapon(T6PlayerState ps)
    {
        uint weapon = 0;
        bool special = false;
        if (T6BgWeaponsPs.UsingVehicleWeapon(game.LiveWeaponDvars.Values, ps))
        {
            weapon = VehicleWeapon?.Invoke(ps) ?? 0u;
            special = true;
        }
        else if ((ps.EFlags & 0x300) != 0)
        {
            weapon = TurretWeapon?.Invoke(ps) ?? throw new GscTrapException(0x005a2680, "CG_GetPlayerTurretWeapon has no centity owner");
            special = true;
        }
        if (special && weapon != 0 && (weapon & 0xff) != 0) return weapon;
        return T6BgWeaponsPs.GetViewmodelWeapon(game.WeaponDefs, ps);                         // 00671a80 0066a0a0
    }

    /// <summary>CG_GetPlayerTurretWeapon (t6zm 005a2680): the prediction's turret weapon reader.</summary>
    internal Func<T6PlayerState, uint>? TurretWeapon { get; set; }

    /// <summary>CG_GetPlayerVehicleWeapon (t6zm 007e1d50): the prediction's vehicle weapon reader.</summary>
    internal Func<T6PlayerState, uint>? VehicleWeapon { get; set; }

    // t6zm 00598f40: CG_GetPlayerViewDirection(lcn, ps, forward, right, up), the forward vector.
    static Vector3 CG_GetPlayerViewDirection(T6PlayerState ps)
    {
        T6View.AngleVectors(new Vector3(ps.ViewanglesPitch, ps.ViewanglesYaw, ps.ViewanglesRoll), out var forward, out _, out _);
        return forward;
    }

    // ===============================================================================================================
    // The aim targets (atGlob)
    // ===============================================================================================================

    // ===== t6zm 005af4f0: AimTarget_UpdateClientTargets(lcn) =====
    void UpdateClientTargets()
    {
        targetCount = 0;
        // cg.nextSnap->entities: the admitted packet entities, in snapshot (entity number) order.
        foreach (var (number, image) in PacketEntities())
        {
            uint eFlags = U32(image, GL.entityState_s.lerp + GL.LerpEntityState.eFlags);
            // (cent flags 0x378 & 2) holds for every admitted packet entity.
            if ((eFlags & 0x20) != 0 || predicted.ClientNum == number) continue;               // 005af562..005af579
            switch (I16(image, GL.entityState_s.eType))
            {
                case 1: case 0x10:
                    if ((eFlags & 0x40000) == 0) ProcessEntityInternal(number, image);
                    break;
                case 6: case 0xc: case 0xe:
                    if ((eFlags & 0x800) != 0) ProcessEntityInternal(number, image);
                    break;
            }
        }
    }

    IEnumerable<(int Number, byte[] Image)> PacketEntities() =>
        world.PacketEntities.Select(e => (Number: BinaryPrimitives.ReadInt32LittleEndian(e.Image.AsSpan(GL.entityState_s.number)), e.Image))
            .OrderBy(e => e.Number).ToArray();

    // ===== t6zm 0069a8f0: AimTarget_ProcessEntityInternal(lcn, cent) =====
    void ProcessEntityInternal(int number, byte[] image)
    {
        if (engine.demoPlaying || (predicted.OtherFlags & 2) != 0) return;                       // 0069a8f3 / 0069a903
        if (predicted.PmType is 5 or 6 or 10 or 11) return;                                       // 0069a90c table
        if ((U32(image, GL.entityState_s.lerp + GL.LerpEntityState.eFlags2) & 0x1000000) != 0) return;
        // pose.eType (ResetEntity_Internal's copy of nextState.eType; one incarnation keeps its type).
        if (I16(image, GL.entityState_s.eType) == 0x10 && (U32(image, GL.entityState_s.lerp + GL.LerpEntityState.eFlags) & 0x40000) != 0)
            return;
        if (IsTargetValid(number, image)) CreateTarget(number, image);
    }

    Vector3 PlayerOrigin => predicted.VehicleStateEntity == NoEntity ? predicted.Origin : predicted.VehicleStateOrigin;

    // ===== t6zm 00792070: AimTarget_IsTargetValid(cg, cent) =====
    bool IsTargetValid(int number, byte[] image)
    {
        int type = I16(image, GL.entityState_s.eType);
        int me = predicted.ClientNum;
        uint eFlags = U32(image, GL.entityState_s.lerp + GL.LerpEntityState.eFlags);
        bool skipFlagTest = false;
        if (type == 1)
        {
            var target = ClientInfo(image[GL.entityState_s.clientNum]);
            if (!target.infoValid || target.model.Length == 0 || target.model[0] == 0) return false;
            int myTeam = ClientInfo(me).team;
            if (target.team == myTeam && myTeam != 0) return false;
            skipFlagTest = true;
        }
        else if (type == 0x10)
        {
            if (I32(image, GL.entityState_s.lerp + GL.LerpEntityState.u + 8) == ClientInfo(me).team) return false;   // 007920dd
        }
        else if (type is 0xe or 0xc or 0xd)
        {
            int faction = I16(image, GL.entityState_s.lerp + GL.LerpEntityState.faction);
            if ((faction & 0xf) == ClientInfo(me).team) return false;
            if ((eFlags & 0x800) == 0) return false;
            if (cg.clientNum == faction >> 4) return false;
            skipFlagTest = true;
        }
        if (!skipFlagTest && (eFlags & 0x800) == 0) return false;                                 // 007920e6
        Vector3 me3 = PlayerOrigin;
        Vector3 origin = world.CentPose(number).Origin;
        float dx = origin.X - me3.X, dy = origin.Y - me3.Y, dz = origin.Z - me3.Z;
        Vector3 axis0 = view.RefdefAxis0;
        float radius = GetTargetRadius(number, image, type);                                     // x87 return stored to float (007921dd)
        float dot = axis0.Y * dy + axis0.X * dx;
        dot += axis0.Z * dz;
        dot += radius;
        if (0.0f > dot) return false;                                                            // 00792210
        float min = DvarFloat("aim_target_frustum_min_distance");
        if (useAlternateAimAssistParams) min = DvarFloat("aim_target_alternate_frustum_min_distance");
        float sx = origin.X - me3.X, sy = origin.Y - me3.Y, sz = origin.Z - me3.Z;
        float dist = sx * sx;
        dist = sy * sy + dist;
        dist += sz * sz;
        if (min * min > dist) return true;                                                       // 00792282
        return CG_PlayerInViewFrustum(origin);                                                   // 00792294 005dab80
    }

    // ===== t6zm 005dab80: CG_PlayerInViewFrustum(lcn, cent) =====
    // The pose origin raised by cg_playerFrustumHalfHeight, against the frustum expanded by -halfHeight (the static
    // `expand` is the first call's value; the dvar is read-only in retail play).
    bool CG_PlayerInViewFrustum(Vector3 origin)
    {
        float half = DvarFloat("cg_playerFrustumHalfHeight");
        expand ??= half * -1.0f;
        return !R_CullPoint(new Vector3(origin.X, origin.Y, origin.Z + half), expand.Value);
    }
    float? expand;

    // ===== t6zm 00722d90: R_CullPoint(lcn, point, cutoff) =====
    internal bool R_CullPoint(Vector3 p, float cutoff)
    {
        for (int i = 0; i < frustumPlaneCount; ++i)
        {
            Vector4 pl = frustumPlanes[i];
            float d = pl.Y * p.Y + pl.X * p.X;
            d = pl.Z * p.Z + d;
            d += pl.W;
            if (d < cutoff) return true;
        }
        return false;
    }

    // ===== t6zm 00721790: R_SetupWorldSurfacesDpvs, its plane half =====
    // The view parms of the frame's refdef (R_SetViewParmsForScene 0072db80: the view matrix of vieworg / viewaxis and the
    // projection 1 / tanHalfFovX, 1 / tanHalfFovY); R_FrustumClipPlanes (0071aca0) of the four standard side planes
    // (w - x, w + x, w - y, w + y), the near plane forward . p + (0.1 - forward . org), and the far plane (-forward,
    // zfar + forward . org) when r_zfar, else the cull distance (R_SetCullDist: configstring 7), is positive.
    void SetupFrustumPlanes()
    {
        Span<float> vp = stackalloc float[16];
        ViewProjection(view.Vieworg, view.RefdefAxis0, view.RefdefAxis1, view.RefdefAxis2, view.TanHalfFovX, view.TanHalfFovY, vp);
        ReadOnlySpan<float> sides = [-1, 0, 0, 1, 1, 0, 0, 1, 0, -1, 0, 1, 0, 1, 0, 1];      // standardFrustumSidePlanes 00d1fd80
        for (int s = 0; s < 4; ++s)
        {
            Span<float> pl = stackalloc float[4];
            for (int i = 0; i < 4; ++i)
            {
                float v = vp[i * 4 + 1] * sides[s * 4 + 1] + vp[i * 4] * sides[s * 4];
                v += sides[s * 4 + 2] * vp[i * 4 + 2];
                v += vp[i * 4 + 3] * sides[s * 4 + 3];
                pl[i] = v;
            }
            float len = pl[1] * pl[1] + pl[0] * pl[0];
            len += pl[2] * pl[2];
            float inv = 1.0f / MathF.Sqrt(len);
            frustumPlanes[s] = new(pl[0] * inv, pl[1] * inv, pl[2] * inv, inv * pl[3]);
        }
        Vector3 org = view.Vieworg, fwd = view.RefdefAxis0;
        float dot = org.Y * fwd.Y + org.X * fwd.X;
        dot += org.Z * fwd.Z;
        frustumPlanes[4] = new(fwd.X, fwd.Y, fwd.Z, 0.1f - dot);                               // 0072196e
        float zfar = DvarFloat("r_zfar");
        if (zfar == 0.0f)
        {
            float cull = (float)T6.Content.LuiCod.CRuntime.Atof(engine.gameState.Get(7));         // R_SetCullDist(atof(CG_ConfigString(7)))
            zfar = 0.0f >= cull ? 0.0f : cull;
        }
        if (0.0f < zfar)
        {
            Vector3 n = -fwd;
            float d = org.Y * n.Y + org.X * n.X;
            d += org.Z * n.Z;
            frustumPlanes[5] = new(n.X, n.Y, n.Z, zfar - d);
            frustumPlaneCount = 6;
        }
        else frustumPlaneCount = 5;
    }

    // The row-vector view matrix (columns -left, up, forward; translation -axis . org) times the projection
    // (diag 1 / tanX, 1 / tanY; [2][3] = 1, [3][2] = zNear): MatrixMultiply44 with the zero products dropped.
    static void ViewProjection(Vector3 org, Vector3 a0, Vector3 a1, Vector3 a2, float tanX, float tanY, Span<float> m)
    {
        Span<float> v = stackalloc float[16];
        v[0] = -a1.X; v[1] = a2.X; v[2] = a0.X; v[3] = 0;
        v[4] = -a1.Y; v[5] = a2.Y; v[6] = a0.Y; v[7] = 0;
        v[8] = -a1.Z; v[9] = a2.Z; v[10] = a0.Z; v[11] = 0;
        float l = org.X * v[0] + org.Y * v[4] + org.Z * v[8];
        float u = org.X * v[1] + org.Y * v[5] + org.Z * v[9];
        float f = org.X * v[2] + org.Y * v[6] + org.Z * v[10];
        v[12] = -l; v[13] = -u; v[14] = -f; v[15] = 1;
        float px = 1.0f / tanX, py = 1.0f / tanY;
        for (int i = 0; i < 4; ++i)
        {
            m[i * 4] = v[i * 4] * px;
            m[i * 4 + 1] = v[i * 4 + 1] * py;
            m[i * 4 + 2] = v[i * 4 + 3];
            m[i * 4 + 3] = v[i * 4 + 2];
        }
    }

    // ===== AimTarget_GetTargetRadius, inlined in t6zm 00792070 (007921aa..007921dd) =====
    // A non-sentient: RadiusFromBounds (00498950) of cent->pose.absmin / absmax (cent +0x44 / +0x50), the x87 result
    // stored to float (007921dd); a player or an actor: aim_target_sentient_radius.
    float GetTargetRadius(int number, byte[] image, int type)
    {
        if (type is not 1 and not 0x10)
        {
            var (absmin, absmax) = AbsBounds(number, image);
            return (float)RadiusFromBounds(absmin, absmax);
        }
        return DvarFloat("aim_target_sentient_radius");
    }

    // ===== t6zm 00498950: RadiusFromBounds(mins, maxs) =====
    // Per axis the larger of |mins| and |maxs| (comiss / ja: an unordered pair takes |maxs|); fsqrt((y^2 + x^2) + z^2) on
    // the x87 stack (the products of floats are exact in double; the sums round as the 53-bit control word does).
    internal static double RadiusFromBounds(Vector3 mins, Vector3 maxs)
    {
        static float Larger(float a, float b) { a = MathF.Abs(a); b = MathF.Abs(b); return a > b ? a : b; }
        double x = Larger(mins.X, maxs.X), y = Larger(mins.Y, maxs.Y), z = Larger(mins.Z, maxs.Z);
        return Math.Sqrt((y * y + x * x) + z * z);
    }

    // cent->pose.absmin / absmax as CG_LinkEntity (0046cb10) keeps them, for the aim readers of a non-sentient target.
    (Vector3 Min, Vector3 Max) AbsBounds(int number, byte[] image) => world.CentAbsBounds(number);

    // ===== t6zm 007922b0: AimTarget_CreateTarget(lcn, cent, target) =====
    void CreateTarget(int number, byte[] image)
    {
        Vector3 me = PlayerOrigin;
        Vector3 origin = world.CentPose(number).Origin;
        var t = new AimTarget { EntIndex = number };
        float dx = origin.X - me.X, dy = origin.Y - me.Y, dz = origin.Z - me.Z;
        float d = dy * dy + dx * dx;
        d += dz * dz;
        t.WorldDistSqr = d;
        GetTargetBounds(number, image, out t.Mins, out t.Maxs);
        int snapTime = cg.snap?.serverTime ?? throw new GscTrapException(0x00792348, "AimTarget_CreateTarget has no cg.snap");
        int nextTime = cg.nextSnap?.serverTime ?? throw new GscTrapException(0x00792348, "AimTarget_CreateTarget has no cg.nextSnap");
        float seconds = (float)unchecked(nextTime - snapTime) * 0.001f;
        if (seconds > 0.0f)
        {
            Vector3 prev = EvaluateTrajectory(world.Motion.PreviousPosTrajectory(number), snapTime);
            Vector3 next = EvaluateTrajectory(world.Motion.NextPosTrajectory(number), nextTime);
            float scale = 1.0f / seconds;
            t.Velocity = new((next.X - prev.X) * scale, (next.Y - prev.Y) * scale, (next.Z - prev.Z) * scale);
        }
        AddTargetToList(t);
    }

    Vector3 EvaluateTrajectory(T6MissilePresentation.Trajectory tr, int time) =>
        T6MissilePresentation.Evaluate(tr, time, name => DvarFloat(name));

    // ===== t6zm 007919c0: AimTarget_AddTargetToList =====
    void AddTargetToList(in AimTarget target)
    {
        if (targetCount == MaxTargets) return;
        targets[targetCount++] = target;
    }

    // ===== t6zm 00791c90: AimTarget_GetTargetBounds(cent, mins, maxs) =====
    void GetTargetBounds(int number, byte[] image, out Vector3 mins, out Vector3 maxs)
    {
        int type = I16(image, GL.entityState_s.eType);
        Vector3 origin = world.CentPose(number).Origin;
        if (type == 0x10)
        {
            Vector3 angles = world.CentPose(number).Angles;
            T6View.AngleVectors(angles, out Vector3 forward, out Vector3 right, out _);          // 00791cbf 004865f0
            float r1 = DvarFloat("aim_target_sentient_radius");
            Vector3 p3 = right * r1;                                                             // [esp+0xc]
            Vector3 p4 = p3 * -1.0f;                                                             // [esp+0x18]
            float r2 = DvarFloat("aim_target_sentient_radius");
            Vector3 p1 = forward * r2;
            // 00791d7c..00791d93: (radius + 20) * -1 on the x87 stack, stored to float.
            double sx87 = ((double)DvarFloat("aim_target_sentient_radius") + 20.0) * -1.0;   // [00d39b58] 20, [00c4770c] -1
            float s = (float)sx87;                                                               // 00791da8 fst
            float p2x = forward.X * s;
            float p2y = (float)((double)forward.Y * sx87), p2z = (float)(sx87 * forward.Z);
            Vector3 p2 = new(p2x, p2y, p2z);
            mins = p1;
            if (mins.X > p2.X) mins.X = p2.X;
            if (mins.Y > p2.Y) mins.Y = p2.Y;
            if (mins.Z > p2.Z) mins.Z = p2.Z;
            if (mins.X > p3.X) mins.X = p3.X;
            if (mins.Y > p3.Y) mins.Y = p3.Y;
            if (mins.Z > p3.Z) mins.Z = p3.Z;
            if (mins.X > p4.X) mins.X = p4.X;
            if (mins.Y > p4.Y) mins.Y = p4.Y;
            if (mins.Z > p4.Z) mins.Z = p4.Z;
            maxs = p1;
            if (p2.X > maxs.X) maxs.X = p2.X;
            if (p2.Y > maxs.Y) maxs.Y = p2.Y;
            if (p2.Z > maxs.Z) maxs.Z = p2.Z;
            if (p3.X > maxs.X) maxs.X = p3.X;
            if (p3.Y > maxs.Y) maxs.Y = p3.Y;
            if (p3.Z > maxs.Z) maxs.Z = p3.Z;
            if (p4.X > maxs.X) maxs.X = p4.X;
            if (p4.Y > maxs.Y) maxs.Y = p4.Y;
            if (p4.Z > maxs.Z) maxs.Z = p4.Z;
            SentientTop(number, image, origin, ref maxs);
            return;
        }
        if (type == 1 && I32(image, GL.entityState_s.lerp + GL.LerpEntityState.u + 4) != 1)
        {
            float r = DvarFloat("aim_target_sentient_radius");
            mins = new(-r, -r, 0.0f);
            maxs = new(r, r, 0.0f);
            SentientTop(number, image, origin, ref maxs);
            return;
        }
        if (U32(image, GL.entityState_s.solid) == 0xffffff)
        {
            (mins, maxs) = game.CM_ModelBounds(I16(image, GL.entityState_s.index));               // 00791ffe 005d6d60
            return;
        }
        // 0079200d..00792036: Com_GetClientDObj, then DObjPhysicsGetBounds (00509800): the first model's XModel bounds.
        if (world.DObjPhysicsGetBounds(number) is { } physics)
        {
            (mins, maxs) = physics;
            return;
        }
        mins = new(-1.0f); maxs = new(1.0f);                                                      // 00792037 c4770c / c62600
    }

    // The sentient box top: aim_target_fixed_actor_size ? 2 * half height : the aim_highest_bone tag above the origin.
    void SentientTop(int number, byte[] image, Vector3 origin, ref Vector3 maxs)
    {
        if (DvarBool("aim_target_fixed_actor_size"))
        {
            maxs.Z = (float)((double)DvarFloat("aim_target_sentient_half_height") * 2.0);
            return;
        }
        Vector3 tag = GetTagPos(number, image, AimHighestBone, "aim_highest_bone");
        maxs.Z = tag.Z - origin.Z;
    }

    // ===== t6zm 00791b20: AimTarget_GetTagPos(cent, tagName, pos) =====
    Vector3 GetTagPos(int number, byte[] image, string tag, string member)
    {
        int type = I16(image, GL.entityState_s.eType);
        Vector3 origin = world.CentPose(number).Origin;
        if (type == 1)
        {
            bool force = aimSlowdownTargetEnt == number || autoMeleeTargetEnt == number || lockOnTargetEnt == number ||
                autoAimTargetEnt == number;                                                      // 00791b43 004ed020
            int interval = GetTagUpdateInterval(origin);                                         // 00791b4c 00791a30
            if (CachedTag_GetTagPos(number, image, tag, member, interval, force, out Vector3 pos) != 0) return pos;
            if (DvarBool("tu7_aim_assist_workaround_enabled"))
            {
                uint eFlags = U32(image, GL.entityState_s.lerp + GL.LerpEntityState.eFlags);
                float z = origin.Z;
                z += (eFlags & 8) != 0 ? 11.0f : (eFlags & 4) != 0 ? 40.0f : 60.0f;             // bd1f94 / c53ac0 / c62678
                return new(origin.X, origin.Y, z);
            }
            GscSys.Com_Error(GscSys.ERR_DROP, $"AimTarget_GetTagPos: Cannot find tag [{tag}] on player entity\n");
            return default;
        }
        if (WorldTagPos(number, tag) is { } found) return found;                                 // 00791bf5 0045e5e0
        if (DvarBool("tu7_aim_assist_workaround_enabled"))
        {
            var (absmin, absmax) = AbsBounds(number, image);
            return (absmin + absmax) * 0.5f;
        }
        GscSys.Com_Error(GscSys.ERR_DROP, $"AimTarget_GetTagPos: Cannot find tag [{tag}] on entity of type [{type}]\n");
        return default;
    }

    // Com_GetClientDObj + CG_DObjGetWorldTagPos: null without the DObj or the tag.
    Vector3? WorldTagPos(int number, string tag)
    {
        if (!world.HasClientDObj(number)) return null;
        int generation = world.FindPacketEntity(number)?.Generation ?? 0;
        if (TagSource is { } source) return source(number, generation, tag);
        return world.DObjs.SampleTag(new(number, generation, false, tag, world.ClientTime))?.Origin;
    }

    // ===== t6zm 0066dc80: CachedTag_GetTagPos(cent, tagName, pos, updateInterval, forceUpdate) =====
    int CachedTag_GetTagPos(int number, byte[] image, string tag, string member, int interval, bool force, out Vector3 pos)
    {
        pos = default;
        Vector3 origin = world.CentPose(number).Origin;
        if (I16(image, GL.entityState_s.eType) == 1 && tagCaches.TryGetValue(number, out var cache) && !engine.demoPlaying)
        {
            CachedTag cached = member switch
            {
                "aim_vis_bone" => cache.AimHead,
                "aim_highest_bone" => cache.AimHighest,
                "tag_flash" => cache.TagFlash,
                _ => throw new GscTrapException(0x0066dc80, "CachedTag_GetTagPos: Called for a tag that it is not set up for"),
            };
            // CachedTag_GetCachedTagPos (00457f40) -> CachedTag_UpdateTagInternal (00457e10).
            if (force || cg.time >= cached.Time + interval)
            {
                if (WorldTagPos(number, tag) is not { } fresh) return 0;
                cached.LastLocalTagOrigin = new(fresh.X - origin.X, fresh.Y - origin.Y, fresh.Z - origin.Z);
                cached.Time = cg.time;
            }
            pos = new(origin.X + cached.LastLocalTagOrigin.X, origin.Y + cached.LastLocalTagOrigin.Y, origin.Z + cached.LastLocalTagOrigin.Z);
            return cached.Time;
        }
        if (WorldTagPos(number, tag) is { } world1) { pos = world1; return cg.time; }
        if (!world.HasClientDObj(number)) pos = origin;
        return 0;
    }

    // ===== t6zm 00791a30: AimTarget_GetTagUpdateInterval(cent) =====
    int GetTagUpdateInterval(Vector3 origin)
    {
        float half = DvarFloat("aim_target_sentient_half_height");
        Vector3 p = new(origin.X, origin.Y, (float)((double)half + origin.Z));
        double dx = (double)origin.X - predicted.Origin.X, dy = (double)origin.Y - predicted.Origin.Y,
            dz = (double)origin.Z - predicted.Origin.Z;
        float dist = (float)((dx * dx + dy * dy) + dz * dz);
        float min = DvarFloat("aim_target_frustum_min_distance");
        if (min <= dist)
        {
            float expandFast = DvarFloat("aim_target_frustum_expand_fast_updates");
            return R_CullPoint(p, expandFast) ? DvarInt("aim_target_aim_tag_slow_update_interval")
                : DvarInt("aim_target_aim_tag_fast_update_interval");
        }
        return DvarInt("aim_target_aim_tag_fast_update_interval");
    }

    // ===== t6zm 006f2640: AimTarget_IsTargetVisible(lcn, targetEnt) =====
    bool IsTargetVisible(int number)
    {
        var packet = world.FindPacketEntity(number) ?? throw new GscTrapException(0x006f2640, $"AimTarget_IsTargetVisible: entity {number} is not admitted");
        byte[] image = packet.Image;
        int type = I16(image, GL.entityState_s.eType);
        Vector3 end;
        if (type is 1 or 0x10) end = GetTagPos(number, image, AimVisBone, "aim_vis_bone");
        else { var (absmin, absmax) = AbsBounds(number, image); end = (absmin + absmax) * 0.5f; }
        Vector3 start = view.Vieworg;
        T6Trace trace = world.CG_TraceCapsulePoint(start, end, predicted.ClientNum, 0x803003);   // 006f272f 00554df0
        if (trace.Fraction != 1.0f)
        {
            // Trace_GetEntityHitId (0044c430): dynents, glass and the like report the world.
            int hit = trace.HitType is 2 or 3 or 4 ? 0x3fe : trace.HitType == 1 ? trace.HitId : 0x3ff;
            if (hit != number)
            {
                if (U32(image, GL.entityState_s.solid) != 0xffffff)
                    return trace.HitType == 1 && world.HasZBarrier(trace.HitId);                // 006f27fd..006f281d
                Vector3 hitPos = new((end.X - start.X) * trace.Fraction + start.X,
                    (end.Y - start.Y) * trace.Fraction + start.Y,
                    (end.Z - start.Z) * trace.Fraction + start.Z);
                var pose = world.CentPose(number);
                if (CM_TransformedPointContents(hitPos, (uint)I16(image, GL.entityState_s.index), pose.Origin, pose.Angles) == 0)
                    return false;
            }
        }
        // 004bd670: FX_GetClientVisibility(lcn, start, end) >= 0.0001.
        return FX_GetClientVisibility(start, end) >= 9.999999747378752e-05f;
    }

    // ===== t6zm 006806f0 (recovered 0055d830): FX_GetClientVisibility(start, end) =====
    // Evaluates all published FX visibility blockers along the segment [start, end]. Returns 1.0 when no blockers are
    // present or when the trace distance is shorter than fx_visMinTraceDist.
    internal float FX_GetClientVisibility(Vector3 start, Vector3 end)
    {
        ReadOnlySpan<FxVisBlocker> blockers = VisBlockers != null ? VisBlockers() : visReadBuffer.AsSpan(0, visReadCount);
        if (blockers.Length == 0) return 1.0f;
        float dx = end.X - start.X, dy = end.Y - start.Y, dz = end.Z - start.Z;
        float dist = MathF.Sqrt(dy * dy + dx * dx + dz * dz);
        float denom = 0.0f <= -dist ? 1.0f : dist;
        float inv = 1.0f / denom;
        float minDist = DvarFloat("fx_visMinTraceDist");
        dx *= inv; dy *= inv; dz *= inv;
        if (minDist <= dist)
        {
            float vis = 1.0f;
            float halfDist = dist * 0.5f;
            for (int i = 0; i < blockers.Length; ++i)
            {
                ref readonly var b = ref blockers[i];
                float t = (b.Origin.X - start.X) * dx + (b.Origin.Y - start.Y) * dy + (b.Origin.Z - start.Z) * dz;
                if (MathF.Abs(t - halfDist) <= halfDist)
                {
                    float cx = (dx * t + start.X) - b.Origin.X;
                    float cy = (dy * t + start.Y) - b.Origin.Y;
                    float cz = (dz * t + start.Z) - b.Origin.Z;
                    float r = b.Radius * 0.0625f;
                    if (cy * cy + cx * cx + cz * cz < r * r)
                        vis = b.Visibility * 1.5259022e-5f * vis; // 1.0f / 65535.0f (0x37800080)
                }
            }
            return vis;
        }
        return 1.0f;
    }

    // ===== t6zm 004250f0 (recovered 00656710): CM_TransformedPointContents(p, model, origin, angles) =====
    int CM_TransformedPointContents(Vector3 p, uint model, Vector3 origin, Vector3 angles)
    {
        Vector3 local = new(p.X - origin.X, p.Y - origin.Y, p.Z - origin.Z);
        if (angles.X != 0.0f || angles.Y != 0.0f || angles.Z != 0.0f)
        {
            Span<float> axis = stackalloc float[9];
            GscBuiltinsCommon.AnglesToAxis([angles.X, angles.Y, angles.Z], axis);
            float lx = axis[0] * local.X + axis[1] * local.Y + axis[2] * local.Z;
            float ly = axis[3] * local.X + axis[4] * local.Y + axis[5] * local.Z;
            float lz = axis[6] * local.X + axis[7] * local.Y + axis[8] * local.Z;
            local = new(lx, ly, lz);
        }
        return CM_PointContents(local, model);
    }

    // ===== recovered 00656680: CM_PointContents(p, model) =====
    int CM_PointContents(Vector3 p, uint model)
    {
        uint clipMap = game.LevelClipMapHeader();
        XMemory m = game.Database.Memory;
        uint leaf;
        if (model == 0)
            leaf = m.U32(clipMap + L.clipMap_t.leafs) + (uint)(CM_PointLeafnum_r(m, clipMap, p) * L.cLeaf_s.Size);
        else if (model < m.U32(clipMap + L.clipMap_t.numSubModels))
            leaf = m.U32(clipMap + L.clipMap_t.cmodels) + model * (uint)L.cmodel_t.Size + (uint)L.cmodel_t.leaf;
        else
            return 0;
        uint leafBrushNode = m.U32(leaf + L.cLeaf_s.leafBrushNode);
        if (leafBrushNode == 0) return 0;
        if (m.F32(leaf + L.cLeaf_s.mins) < p.X && p.X < m.F32(leaf + L.cLeaf_s.maxs) &&
            m.F32(leaf + L.cLeaf_s.mins + 4) < p.Y && p.Y < m.F32(leaf + L.cLeaf_s.maxs + 4) &&
            m.F32(leaf + L.cLeaf_s.mins + 8) < p.Z && p.Z < m.F32(leaf + L.cLeaf_s.maxs + 8))
        {
            uint nodes = m.U32(clipMap + L.clipMap_t.info + L.ClipInfo.leafbrushNodes);
            return CM_PointContentsLeafBrushNode_r(m, clipMap, p, nodes + leafBrushNode * (uint)L.cLeafBrushNode_s.Size);
        }
        return 0;
    }

    // ===== recovered 00656440: CM_PointLeafnum_r(p) =====
    static int CM_PointLeafnum_r(XMemory m, uint clipMap, Vector3 p)
    {
        uint nodes = m.U32(clipMap + L.clipMap_t.nodes);
        int num = 0;
        do
        {
            uint node = nodes + (uint)(num * L.cNode_t.Size);
            uint plane = m.U32(node);
            byte type = m.U8(plane + 16);
            float d = type < 3
                ? (type == 0 ? p.X : type == 1 ? p.Y : p.Z)
                : m.F32(plane + 4) * p.Y + m.F32(plane) * p.X + m.F32(plane + 8) * p.Z;
            num = 0.0f <= d - m.F32(plane + 12) ? m.I16(node + 4) : m.I16(node + 6);
        } while (num >= 0);
        return -1 - num;
    }

    // ===== recovered 00656550: CM_PointContentsLeafBrushNode_r(p, node) =====
    static int CM_PointContentsLeafBrushNode_r(XMemory m, uint clipMap, Vector3 p, uint node)
    {
        const uint childOffset0 = 8;
        uint brushes = m.U32(clipMap + L.clipMap_t.info + L.ClipInfo.brushes);
        int contents = 0;
        while (true)
        {
            short count = m.I16(node + L.cLeafBrushNode_s.leafBrushCount);
            if (count != 0)
            {
                if (count > 0)
                {
                    uint list = m.U32(node + L.cLeafBrushNode_s.data);
                    for (int i = 0; i < count; ++i)
                    {
                        uint brush = brushes + m.U16(list + (uint)(i * 2)) * (uint)L.cbrush_t.Size;
                        if (p.X < m.F32(brush + L.cbrush_t.mins) || p.X > m.F32(brush + L.cbrush_t.maxs) ||
                            p.Y < m.F32(brush + L.cbrush_t.mins + 4) || p.Y > m.F32(brush + L.cbrush_t.maxs + 4) ||
                            p.Z < m.F32(brush + L.cbrush_t.mins + 8) || p.Z > m.F32(brush + L.cbrush_t.maxs + 8))
                            continue;
                        uint numSides = m.U32(brush + L.cbrush_t.numsides);
                        uint side = m.U32(brush + L.cbrush_t.sides);
                        bool inside = true;
                        for (; numSides != 0; --numSides, side += (uint)L.cbrushside_t.Size)
                        {
                            uint plane = m.U32(side + L.cbrushside_t.plane);
                            float d = m.F32(plane + L.cplane_s.normal + 4) * p.Y +
                                p.X * m.F32(plane + L.cplane_s.normal) +
                                m.F32(plane + L.cplane_s.normal + 8) * p.Z;
                            if (d > m.F32(plane + L.cplane_s.dist)) { inside = false; break; }
                        }
                        if (inside) contents |= m.I32(brush + L.cbrush_t.contents);
                    }
                    return contents;
                }
                contents |= CM_PointContentsLeafBrushNode_r(m, clipMap, p, node + (uint)L.cLeafBrushNode_s.Size);
            }
            int axis = m.U8(node + L.cLeafBrushNode_s.axis);
            float dist = m.F32(node + L.cLeafBrushNode_s.data);
            float coord = axis == 0 ? p.X : axis == 1 ? p.Y : p.Z;
            ushort offset = dist < coord
                ? m.U16(node + L.cLeafBrushNode_s.data + childOffset0)
                : m.U16(node + L.cLeafBrushNode_s.data + childOffset0 + 2);
            node += offset * (uint)L.cLeafBrushNode_s.Size;
        }
    }

    // ===============================================================================================================
    // The screen targets (aaGlob)
    // ===============================================================================================================

    /// <summary>
    /// CG_DrawActiveFrame's aim work after the view: AimAssist_BackupPlayerState (CG_PredictPlayerState),
    /// AimTarget_UpdateClientTargets (after CG_AddPacketEntities; R_CullPoint reads the previous scene's planes), the
    /// scene's dpvs planes (R_SetupWorldSurfacesDpvs) and AimAssist_UpdateScreenTargets.
    /// </summary>
    internal void DrawActiveFrame(T6ClientScriptWorld world, T6CgView view, bool useAlternate, T6PlayerState ps)
    {
        Bind(world, view, useAlternate, ps);
        BackupPlayerState(ps);
        UpdateClientTargets();
        SetupFrustumPlanes();
        UpdateScreenTargets();
    }

    // ===== t6zm 0068bdd0: AimAssist_UpdateScreenTargets(lcn, viewOrg, viewAngles, tanHalfFovX, tanHalfFovY) =====
    void UpdateScreenTargets()
    {
        if (!initialized) return;
        viewOrigin = view.Vieworg;
        viewAngles = view.RefdefViewAngles;
        GscBuiltinsCommon.AnglesToAxis([viewAngles.X, viewAngles.Y, viewAngles.Z], viewAxis);   // 0068be42 00429360
        float tanX = view.TanHalfFovX, tanY = view.TanHalfFovY;
        fovTurnRateScale = tanY * 2.092913866043091f;                                            // [00c208c8]
        // fptan(cg_fov * (pi / 180) * 0.5) * 0.75 / tanHalfFovY, on the x87 stack.
        double fov = (double)DvarFloat("cg_fov") * 0.01745329238474369 * 0.5;
        fovScaleInv = (float)(Math.Tan(fov) * 0.75 / tanY);
        CreateScreenMatrix(tanX, tanY);
        screenTargetCount = 0;
        SortTargets();                                                                           // 0060a500
        for (int i = 0; i < targetCount; ++i)
        {
            ref AimTarget t = ref targets[i];
            if (world.FindPacketEntity(t.EntIndex) is not { } packet) continue;                  // cent flags 0x378 & 2
            float min = DvarFloat("aim_assist_min_target_distance");
            double limit = (double)min * DvarFloat("aim_assist_min_target_distance");
            if (t.WorldDistSqr > limit) continue;                                                 // 0068bf51 fcompi
            var pose = world.CentPose(t.EntIndex);
            Span<float> axis = stackalloc float[12];
            GscBuiltinsCommon.AnglesToAxis([pose.Angles.X, pose.Angles.Y, pose.Angles.Z], axis);
            axis[9] = pose.Origin.X; axis[10] = pose.Origin.Y; axis[11] = pose.Origin.Z;
            if (!ConvertToClipBounds(t.Mins, t.Maxs, axis, out Vector3 clipMins, out Vector3 clipMaxs)) continue;
            float cy = (clipMaxs.Y + clipMins.Y) * 0.5f, cx = (clipMaxs.X + clipMins.X) * 0.5f;
            var s = new ScreenTarget
            {
                EntIndex = t.EntIndex,
                ClipMins = new(clipMins.X, clipMins.Y),
                ClipMaxs = new(clipMaxs.X, clipMaxs.Y),
                Velocity = t.Velocity,
                Origin = pose.Origin,
                DistSqr = t.WorldDistSqr,
                CrosshairDistSqr = cy * cy + cx * cx,
                AimPosValid = false,
            };
            AddToTargetList(s);
            _ = packet;
        }
    }

    // ===== t6zm 0078f740: AimAssist_CreateScreenMatrix(aaGlob, tanHalfFovX, tanHalfFovY) =====
    // The view matrix of viewOrigin / viewAxis (0050ea60), the projection 1 / tanX, 1 / tanY with zNear 1 (00528970),
    // MatrixMultiply44 (004bcc60), MatrixTranspose44 (0041c010), MatrixInverse44 (006fbef0).
    void CreateScreenMatrix(float tanX, float tanY)
    {
        Span<float> m = stackalloc float[16];
        ViewProjection(viewOrigin, new(viewAxis[0], viewAxis[1], viewAxis[2]), new(viewAxis[3], viewAxis[4], viewAxis[5]),
            new(viewAxis[6], viewAxis[7], viewAxis[8]), tanX, tanY, m);
        // zNear 1: [3][2] of the projection is 1, so column 2 is the view matrix's column 3 (0, 0, 0, 1).
        for (int i = 0; i < 4; ++i)
            for (int j = 0; j < 4; ++j)
                screenMtx[i * 4 + j] = m[j * 4 + i];
        // invScreenMtx is read by the auto-aim / lock-on arms only (not on the mouse path).
        Array.Clear(invScreenMtx);
    }

    // ===== t6zm 0078f7e0: AimAssist_ConvertToClipBounds(aaGlob, bounds, mtx, clipBounds) =====
    bool ConvertToClipBounds(Vector3 bMins, Vector3 bMaxs, ReadOnlySpan<float> mtx, out Vector3 lo, out Vector3 hi)
    {
        lo = new(131072.0f); hi = new(-131072.0f);                                                // ClearBounds 005f53d0
        float[] s = screenMtx;
        for (int i = 0; i < 8; ++i)
        {
            float cx = (i & 1) == 0 ? bMins.X : bMaxs.X;
            float cy = (i >> 1 & 1) == 0 ? bMins.Y : bMaxs.Y;
            float cz = (i >> 2 & 1) == 0 ? bMins.Z : bMaxs.Z;
            // MatrixTransformVector43 (008c54b0).
            float x = mtx[3] * cy + cx * mtx[0]; x += mtx[6] * cz; x += mtx[9];
            float y = mtx[1] * cx + mtx[4] * cy; y += mtx[7] * cz; y += mtx[10];
            float z = mtx[2] * cx + mtx[5] * cy; z += mtx[8] * cz; z += mtx[11];
            float w = s[12] * x + s[13] * y; w += s[14] * z; w += s[15];
            if (0.0f >= w) continue;                                                             // 0078f8a0
            float px = s[1] * y + x * s[0]; px += s[2] * z; px += s[3];
            float py = s[5] * y + s[4] * x; py += s[6] * z; py += s[7];
            float pz = s[9] * y + s[8] * x; pz += s[10] * z; pz += s[11];
            float inv = 1.0f / w;
            Vector3 p = new(inv * px, inv * py * -1.0f, inv * pz);
            // AddPointToBounds (004e76f0).
            if (lo.X > p.X) lo.X = p.X;
            if (p.X > hi.X) hi.X = p.X;
            if (lo.Y > p.Y) lo.Y = p.Y;
            if (p.Y > hi.Y) hi.Y = p.Y;
            if (lo.Z > p.Z) lo.Z = p.Z;
            if (p.Z > hi.Z) hi.Z = p.Z;
        }
        if (!(lo.X < hi.X) || !(lo.Y < hi.Y) || !(lo.Z < hi.Z)) return false;
        if (lo.X > 1.0f || lo.Y > 1.0f || lo.Z > 1.0f) return false;
        if (-1.0f > hi.X || -1.0f > hi.Y || 0.0f > hi.Z) return false;
        lo = new(I_fclamp(lo.X, -1.0f, 1.0f), I_fclamp(lo.Y, -1.0f, 1.0f), I_fclamp(lo.Z, 0.0f, 1.0f));
        hi = new(I_fclamp(hi.X, -1.0f, 1.0f), I_fclamp(hi.Y, -1.0f, 1.0f), I_fclamp(hi.Z, 0.0f, 1.0f));
        return true;
    }

    // t6zm 005fea80: I_fclamp(val, min, max).
    static float I_fclamp(float v, float min, float max)
    {
        float r = v - max >= 0.0f ? max : v;
        return min - v >= 0.0f ? min : r;
    }

    // ===== t6zm 0078fc10: AimAssist_AddToTargetList(aaGlob, screenTarget) =====
    void AddToTargetList(in ScreenTarget target)
    {
        int lo = 0;
        if (screenTargetCount > 0)
        {
            int hi = screenTargetCount;
            bool closestFirst = DvarBool("aim_target_closest_first");
            do
            {
                int mid = (hi + lo) / 2;
                bool after = closestFirst ? !(screenTargets[mid].DistSqr > target.DistSqr)
                    : !(screenTargets[mid].CrosshairDistSqr > target.CrosshairDistSqr);
                if (after) lo = mid + 1;
                else hi = mid;
            } while (lo < hi);
            if (lo >= MaxTargets) return;
        }
        if (screenTargetCount == MaxTargets) screenTargetCount = MaxTargets - 1;
        Array.Copy(screenTargets, lo, screenTargets, lo + 1, screenTargetCount - lo);
        screenTargets[lo] = target;
        ++screenTargetCount;
    }

    // ===============================================================================================================
    // The mouse input (CL_MouseMove's arm)
    // ===============================================================================================================

    internal readonly record struct Output(float Pitch, float Yaw, float MeleeChargeYaw, int MeleeChargeEnt, int MeleeChargeDist);

    /// <summary>
    /// AimAssist_UpdateMouseInput (t6zm 004d3090) with the AimInput CL_MouseMove builds (004fbe60..004fbeca): the command's
    /// two button words, the client's view pitch / yaw, the frame's delta time (read when the lunge turns the view), local client 0. Returns the AimOutput:
    /// the view angles CL_MouseMove writes back and the usercmd's meleeChargeEnt / meleeChargeDist.
    /// </summary>
    internal Output UpdateMouseInput(uint buttons0, uint buttons1, float pitch, float yaw, Func<float> deltaTime)
    {
        var output = new Output(pitch, yaw, 0, NoEntity, 0);
        if (!initialized) return output;
        UpdateTweakables(buttons0);                                                              // 004d30c0 007908d0
        // AimAssist_UpdateAdsLerp (inlined 004d30d7..004d3109).
        if (engine.demoPlaying) adsLerp = 0.0f;
        else
        {
            adsLerp = psWeaponPosFrac;
            if ((psEFlags & 0x300) != 0 && (buttons0 >> 0x14 & 1) != 0) adsLerp = 1.0f;
        }
        if (psWeaponstate < 0x38 || 0x3a < psWeaponstate)
            output = ApplyAutoMelee(buttons0, deltaTime, output);                                 // 004d3121 004dd230
        prevButtons0 = buttons0;
        prevButtons1 = buttons1;
        return output;
    }

    // ===== t6zm 007908d0: AimAssist_UpdateTweakables(input, lcn) =====
    // Each region: (cg_hudSplitscreenScale * size, stored) * the UI3D scale * scrPlace.scaleVirtualToReal / the screen size
    // [* fovScaleInv], on the x87 stack and stored once.
    void UpdateTweakables(uint buttons0)
    {
        var hud = engine.hudDraw;
        var place = hud.ScrPlace_GetView(0);
        float split = hud.cg_hudSplitscreenScale;
        float X(float size) => (float)((double)hud.Ui3dScaleX() * (float)((double)split * size) * place.scaleVirtualToReal.X / screenWidth);
        float Y(float size) => (float)((double)hud.Ui3dScaleY() * (float)((double)split * size) * place.scaleVirtualToReal.Y / screenHeight);
        float XF(float size) => (float)((double)hud.Ui3dScaleX() * (float)((double)split * size) * place.scaleVirtualToReal.X / screenWidth * fovScaleInv);
        float YF(float size) => (float)((double)hud.Ui3dScaleY() * (float)((double)split * size) * place.scaleVirtualToReal.Y / screenHeight * fovScaleInv);
        slowdownRegionWidth = X(DvarFloat(aimSlowdownActive ? "aim_slowdown_region_extended_width" : "aim_slowdown_region_width"));
        slowdownRegionHeight = Y(DvarFloat(aimSlowdownActive ? "aim_slowdown_region_extended_height" : "aim_slowdown_region_height"));
        autoAimRegionWidth = overrideSnapWidthAndLerp ? XF(overrideAutoaimWidthValue) : XF(DvarFloat("aim_autoaim_region_width"));
        autoAimRegionHeight = YF(DvarFloat("aim_autoaim_region_height"));
        autoMeleeRegionWidth = XF(320.0f);                                                       // [00c62784]
        autoMeleeRegionHeight = YF(240.0f);                                                      // [00c0a114]
        bool alternate = useAlternateAimAssistParams && (buttons0 >> 0x14 & 1) != 0;
        lockOnRegionWidth = X(alternate ? DvarFloat("aim_alternate_lockon_region_width") : 90.0f);   // [00c1bf88]
        lockOnRegionHeight = Y(alternate ? DvarFloat("aim_alternate_lockon_region_height") : 90.0f);
    }

    // ===== t6zm 004dd230: AimAssist_ApplyAutoMelee(input, output) =====
    Output ApplyAutoMelee(uint buttons0, Func<float> inputDeltaTime, Output output)
    {
        output = output with { MeleeChargeYaw = 0.0f, MeleeChargeDist = 0, MeleeChargeEnt = NoEntity };
        if (!DvarBool("aim_automelee_enabled") || psWeapon == 0 || (psWeapon & 0xff) == 0)      // 004dd269..004dd286
        {
            ClearAutoMeleeTarget();                                                              // 004dd5a8
            return output;
        }
        bool pressed = IsMeleePressed(buttons0);                                                 // 004dd290 00791750
        if (autoMeleeState != AIM_MELEE_STATE_UPDATING && pressed && (psPmFlags & 1) == 0)
        {
            float range = AA_GetAutoMeleeRange(psWeapon);                                         // 004dd2bb 0048c070
            int found = GetTargetFromEntity(autoMeleeTargetEnt);                                 // 004dd2cf 0078fdf0
            if (found < 0) found = GetBestTarget(range, autoMeleeRegionWidth, autoMeleeRegionHeight);   // 004dd2ff 0078fe20
            if (found < 0)
            {
                ClearAutoMeleeTarget();
                return output;
            }
            ref ScreenTarget target = ref screenTargets[found];
            autoMeleeTargetEnt = target.EntIndex;
            autoMeleeState = AIM_MELEE_STATE_TARGETED;
            autoMeleePitch = viewAngles.X;
            autoMeleePitchTarget = 0.0f;
            autoMeleeYaw = viewAngles.Y;
            autoMeleeYawTarget = 0.0f;
            if ((psPmFlags & 1) != 0 || 0.0010000000474974513f > target.DistSqr || !ShouldMeleeChargeMoveLimit(target))
                ClearAutoMeleeTarget();                                                          // 004dd403
            else
            {
                float dist = MathF.Sqrt(target.DistSqr) - 30.0f;                                  // [00bdaf44]
                if (dist > 0.0f)
                {
                    int chargeDist = dist > 255.0f ? 0xff : (byte)T6PmoveMath.Cvttss2si(dist);
                    Vector3 aim = ScreenTargetGetAimPos(ref target);                             // 004dd3b9 00496000
                    float dx = aim.X - viewOrigin.X, dy = aim.Y - viewOrigin.Y;
                    float yaw = T6PmoveShared.VecToYaw(dy, dx);                                  // 004dd3eb 00579730
                    output = output with { MeleeChargeDist = chargeDist, MeleeChargeYaw = yaw, MeleeChargeEnt = autoMeleeTargetEnt & 0xffff };
                }
            }
        }
        if (autoMeleeState == AIM_MELEE_STATE_TARGETED && psWeaponstate == 0x13)
            autoMeleeState = AIM_MELEE_STATE_UPDATING;
        int s = psWeaponstate;
        if (autoMeleeState != AIM_MELEE_STATE_UPDATING)
        {
            if (s is 0x13 or 0x14 or 0x15 || autoMeleeTargetEnt == NoEntity) return output;
            if (DvarBool("tu_aim_automelee_fix1")) ClearAutoMeleeTarget();
            return output;
        }
        if (s == 0x14 || s != 0x13 && s != 0x15)
        {
            ClearAutoMeleeTarget();
            return output;
        }
        if (!UpdateAutoMeleeTarget())
        {
            ClearAutoMeleeTarget();
            return output;
        }
        // 004dd4b9..004dd59d: DiffTrackAngle at 40 per second toward the target angles, the output moved by AngleSubtract.
        float deltaTime = inputDeltaTime();
        float newPitch = T6ClientTurretView.DiffTrackAngle(autoMeleePitchTarget, autoMeleePitch, 40.0f, deltaTime);
        float newYaw = T6ClientTurretView.DiffTrackAngle(autoMeleeYawTarget, autoMeleeYaw, 40.0f, deltaTime);
        float pitchDelta = (float)T6Angles.AngleSubtract(newPitch, autoMeleePitch);
        double yawDelta = T6Angles.AngleSubtract(newYaw, autoMeleeYaw);
        autoMeleeYaw = newYaw;
        autoMeleePitch = newPitch;
        return output with
        {
            Pitch = (float)((double)output.Pitch + pitchDelta),
            Yaw = (float)(yawDelta + output.Yaw),
        };
    }

    // ===== t6zm 00790730: AimAssist_ClearAutoMeleeTarget(aaGlob) =====
    void ClearAutoMeleeTarget()
    {
        autoMeleeState = AMS_NOT_ACTIVE;
        autoMeleeTargetEnt = NoEntity;
        autoMeleePitch = autoMeleePitchTarget = autoMeleeYaw = autoMeleeYawTarget = 0.0f;
    }

    // ===== t6zm 0048c070: AA_GetAutoMeleeRange(weapon) =====
    // A melee-charge weapon (weapType 7, or used as melee) uses its meleeChargeRange; else the bayonet or knife dvar.
    float AA_GetAutoMeleeRange(uint weapon)
    {
        var def = game.WeaponDefs.Def(weapon);
        if (def.meleeChargeRange != 0.0f && (def.weapType == 7 || T6BgWeaponsPs.IsUseAsMeleeWeapon(game.WeaponDefs, weapon)))
            return def.meleeChargeRange;
        return DvarFloat(def.bHasBayonet ? "aim_autobayonet_range" : "aim_automelee_range");
    }

    // ===== t6zm 00791750: AimAssist_IsMeleePressed(input, aaGlob) =====
    bool IsMeleePressed(uint buttons0)
    {
        var def = game.WeaponDefs.Def(psWeapon);
        if ((buttons0 >> 0x1d & 1) != 0 && (prevButtons0 >> 0x1d & 1) == 0) return true;
        if (def.weapType != 7) return false;
        if ((buttons0 >> 0x1f & 1) != 0 && (prevButtons0 >> 0x1f & 1) == 0) return true;
        return (buttons0 >> 7 & 1) != 0 && (prevButtons0 >> 7 & 1) == 0 && T6BgWeapons.IsDualWield(game.WeaponDefs, psWeapon);
    }

    // ===== t6zm 0078fdf0: AimAssist_GetTargetFromEntity(aaGlob, entIndex) =====
    int GetTargetFromEntity(int entIndex)
    {
        if (entIndex == NoEntity) return -1;
        for (int i = 0; i < screenTargetCount; ++i)
            if (screenTargets[i].EntIndex == entIndex) return i;
        return -1;
    }

    // ===== t6zm 0078fe20: AimAssist_GetBestTarget(aaGlob, range, regionWidth, regionHeight) =====
    int GetBestTarget(float range, float regionWidth, float regionHeight)
    {
        float range2 = range * range;
        for (int i = 0; i < screenTargetCount; ++i)
        {
            ref ScreenTarget t = ref screenTargets[i];
            if (t.DistSqr > range2) continue;
            bool horizontal = regionWidth >= t.ClipMins.X && t.ClipMaxs.X >= -regionWidth;
            bool vertical = regionHeight >= t.ClipMins.Y && t.ClipMaxs.Y >= -regionHeight;
            if (horizontal && vertical && IsTargetVisible(t.EntIndex)) return i;
        }
        return -1;
    }

    // ===== t6zm 00790770: AimAssit_ShouldMeleeChargeMoveLimit(aaGlob, screenTarget) =====
    bool ShouldMeleeChargeMoveLimit(in ScreenTarget target)
    {
        double rangeSq = (double)DvarFloat("aim_automelee_move_limit_range") * DvarFloat("aim_automelee_move_limit_range");
        if (!(target.DistSqr > rangeSq)) return true;
        float speed = MathF.Sqrt(psVelocity.X * psVelocity.X + psVelocity.Y * psVelocity.Y);
        double limit = (double)DvarFloat("aim_automelee_move_limit") * psSpeed;
        if (limit > speed) return false;
        float dx = target.Origin.X - psOrigin.X, dy = target.Origin.Y - psOrigin.Y;
        float len = MathF.Sqrt(dy * dy + dx * dx);
        if (-len >= 0.0f) len = 1.0f;
        float inv = 1.0f / len;
        float ny = dy * inv, nx = inv * dx;
        float vlen = MathF.Sqrt(psVelocity.X * psVelocity.X + psVelocity.Y * psVelocity.Y);
        float vdiv = -vlen >= 0.0f ? 1.0f : vlen;
        float vinv = 1.0f / vdiv;
        float vnx = psVelocity.X * vinv, vny = psVelocity.Y * vinv;
        if (!(vlen > 0.0010000000474974513f)) return true;
        float dot = (float)((double)vny * ny + (double)vnx * nx);
        return !(DvarFloat("aim_automelee_move_limit_angle") > dot);
    }

    // ===== t6zm 00496000: AimAssist_ScreenTargetGetAimPos(lcn, screenTarget, aimPos) =====
    Vector3 ScreenTargetGetAimPos(ref ScreenTarget target)
    {
        if (!target.AimPosValid)
        {
            CalcAimPos(target.EntIndex, out target.AimPos);
            target.AimPosValid = true;
        }
        return target.AimPos;
    }

    // ===== t6zm 0078fcf0: AimAssist_CalcAimPos(lcn, targetEnt, aimPos) =====
    bool CalcAimPos(int number, out Vector3 aimPos)
    {
        aimPos = default;
        var packet = world.FindPacketEntity(number) ?? throw new GscTrapException(0x0078fcf0, $"AimAssist_CalcAimPos: entity {number} is not admitted");
        int type = I16(packet.Image, GL.entityState_s.eType);
        if (type is not 1 and not 0x10)
        {
            var (absmin, absmax) = AbsBounds(number, packet.Image);                             // 0078fd0d 005d0df0
            aimPos = (absmin + absmax) * 0.5f;
            return true;
        }
        string tag = AimBone;
        if (useAlternateAimAssistParams)
        {
            var def = game.WeaponDefs.Def(predicted.WeaponData);
            if (def.weapClass != 3 && def.weapClass != 0xd && def.weapType != 1 && def.weapType != 2) tag = AimVisBone;
        }
        if (!world.HasClientDObj(number)) return false;                                          // 0078fd72 00612dd0
        if (WorldTagPos(number, tag) is { } pos) aimPos = pos;
        else GscSys.Com_Error(GscSys.ERR_DROP, $"AimTarget_GetTagPos: Cannot find tag [{tag}] on entity\n");
        // 0078fdb2..0078fde1: BG_AdjustPositionForMover(0, lcn, cg.predictedPlayerState.moverEntityNum, cg.time, cg.oldTime,
        // aimPos, NULL) (T6ClientMovers.cs): the aim point carried back by the mover the player rides over the frame.
        // cg.oldTime is the previous frame's cg.time (cg.time - cg.frametime).
        int mover = predicted.MoverEntityNum;
        if (mover != NoEntity && mover != 0x3fe)
        {
            Span<float> point = [aimPos.X, aimPos.Y, aimPos.Z];
            world.BG_AdjustPositionForMover(mover, view.Time, view.Time - view.Frametime, point, Span<float>.Empty);
            aimPos = new(point[0], point[1], point[2]);
        }
        return true;
    }

    // ===== t6zm 00791630: AimAssist_UpdateAutoMeleeTarget(aaGlob, lcn) =====
    bool UpdateAutoMeleeTarget()
    {
        if (autoMeleeTargetEnt == NoEntity) return false;
        Vector3 aim;
        int found = GetTargetFromEntity(autoMeleeTargetEnt);
        if (found >= 0) aim = ScreenTargetGetAimPos(ref screenTargets[found]);
        else
        {
            if (world.FindPacketEntity(autoMeleeTargetEnt) is null) return false;
            if (!CalcAimPos(autoMeleeTargetEnt, out aim)) return false;
        }
        Vector3 angles = T6Angles.VecToAngles(new(aim.X - viewOrigin.X, aim.Y - viewOrigin.Y, aim.Z - viewOrigin.Z));
        autoMeleePitchTarget = angles.X;
        autoMeleeYawTarget = angles.Y;
        return true;
    }

    // ===============================================================================================================
    // std::sort of the aim targets (VS2010 std::_Sort, t6zm 0042ef40) with AimTarget_CompareTargets (worldDistSqr <)
    // ===============================================================================================================
    void SortTargets() => Sort(0, targetCount, targetCount);

    static bool Less(in AimTarget a, in AimTarget b) => a.WorldDistSqr <= b.WorldDistSqr && b.WorldDistSqr != a.WorldDistSqr;

    void Sort(int first, int last, int ideal)
    {
        int count;
        for (count = last - first; count > 32 && ideal > 0; count = last - first)
        {
            var (mid0, mid1) = UnguardedPartition(first, last);
            ideal = ideal / 2 + ideal / 2 / 2;
            if (mid0 - first < last - mid1) { Sort(first, mid0, ideal); first = mid1; }
            else { Sort(mid1, last, ideal); last = mid0; }
        }
        if (count > 32)
        {
            if (last - first > 1) MakeHeap(first, last);
            SortHeap(first, last);
        }
        else if (count > 1) InsertionSort(first, last);
    }

    void InsertionSort(int first, int last)
    {
        for (int next = first + 1; next != last; ++next)
        {
            AimTarget val = targets[next];
            if (Less(val, targets[first]))
            {
                Array.Copy(targets, first, targets, first + 1, next - first);
                targets[first] = val;
            }
            else
            {
                int hole = next;
                for (int prev = next - 1; Less(val, targets[prev]); --prev)
                {
                    targets[hole] = targets[prev];
                    hole = prev;
                }
                targets[hole] = val;
            }
        }
    }

    void Med3(int a, int b, int c)
    {
        if (Less(targets[b], targets[a])) (targets[a], targets[b]) = (targets[b], targets[a]);
        if (Less(targets[c], targets[b])) (targets[b], targets[c]) = (targets[c], targets[b]);
        if (Less(targets[b], targets[a])) (targets[a], targets[b]) = (targets[b], targets[a]);
    }

    void Median(int first, int mid, int last)
    {
        int count = last - first;
        if (count > 40)
        {
            int step = (count + 1) / 8;
            Med3(first, first + step, first + 2 * step);
            Med3(mid - step, mid, mid + step);
            Med3(last - 2 * step, last - step, last);
            Med3(first + step, mid, last - step);
        }
        else Med3(first, mid, last);
    }

    (int, int) UnguardedPartition(int first, int last)
    {
        int mid = first + (last - first) / 2;
        Median(first, mid, last - 1);
        int pfirst = mid, plast = pfirst + 1;
        while (first < pfirst && !Less(targets[pfirst - 1], targets[pfirst]) && !Less(targets[pfirst], targets[pfirst - 1])) --pfirst;
        while (plast < last && !Less(targets[plast], targets[pfirst]) && !Less(targets[pfirst], targets[plast])) ++plast;
        int gfirst = plast, glast = pfirst;
        for (;;)
        {
            for (; gfirst < last; ++gfirst)
            {
                if (Less(targets[pfirst], targets[gfirst])) { }
                else if (Less(targets[gfirst], targets[pfirst])) break;
                else Swap(plast++, gfirst);
            }
            for (; first < glast; --glast)
            {
                if (Less(targets[glast - 1], targets[pfirst])) { }
                else if (Less(targets[pfirst], targets[glast - 1])) break;
                else Swap(--pfirst, glast - 1);
            }
            if (glast == first && gfirst == last) return (pfirst, plast);
            if (glast == first)
            {
                if (plast != gfirst) Swap(pfirst, plast);
                ++plast;
                Swap(pfirst++, gfirst++);
            }
            else if (gfirst == last)
            {
                if (--glast != --pfirst) Swap(glast, pfirst);
                Swap(pfirst, --plast);
            }
            else Swap(gfirst++, --glast);
        }
    }

    void Swap(int a, int b) => (targets[a], targets[b]) = (targets[b], targets[a]);

    void MakeHeap(int first, int last)
    {
        int bottom = last - first;
        for (int hole = bottom / 2; hole > 0;)
        {
            --hole;
            AdjustHeap(first, hole, bottom, targets[first + hole]);
        }
    }

    void SortHeap(int first, int last)
    {
        for (; last - first > 1; --last)
        {
            AimTarget val = targets[last - 1];
            targets[last - 1] = targets[first];
            AdjustHeap(first, 0, last - 1 - first, val);
        }
    }

    void AdjustHeap(int first, int hole, int bottom, AimTarget val)
    {
        int top = hole, idx = 2 * hole + 2;
        for (; idx < bottom; idx = 2 * idx + 2)
        {
            if (Less(targets[first + idx], targets[first + idx - 1])) --idx;
            targets[first + hole] = targets[first + idx];
            hole = idx;
        }
        if (idx == bottom)
        {
            targets[first + hole] = targets[first + bottom - 1];
            hole = bottom - 1;
        }
        for (int parent = (hole - 1) / 2; top < hole && Less(targets[first + parent], val); parent = (hole - 1) / 2)
        {
            targets[first + hole] = targets[first + parent];
            hole = parent;
        }
        targets[first + hole] = val;
    }

    // ---------------------------------------------------------------------------------------------------------------
    static int I16(byte[] image, int offset) => BinaryPrimitives.ReadInt16LittleEndian(image.AsSpan(offset));
    static int I32(byte[] image, int offset) => BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(offset));
    static uint U32(byte[] image, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(offset));
    LuiCodClientInfo ClientInfo(int index) => (uint)index < (uint)cg.clientinfo.Length ? cg.clientinfo[index]
        : throw new GscTrapException(0x00792087, $"cg.bgs.clientinfo[{index}] is outside the cgame's client table");
}
