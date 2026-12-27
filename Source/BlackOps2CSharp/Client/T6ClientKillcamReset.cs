using System.Buffers.Binary;

namespace T6.Game;

// ============================================================================
// The resource half of CG_TransitionKillcam (t6mp 007d22a0; recovered 00499de0, Engine/src/CIL_library/source_part25.cpp).
// The state half (inKillCam, the killcam entity fields, the lerp end time) is LuiCodCgameHudState.ApplyKillcamTransition;
// the entry-only input half (weapAnimLeft, weaponIdleTime, CG_SetEquippedOffHand) is T6ClientConnection.ApplyClientInputLifecycle.
// This composition runs once per boundary, inside the admitted snapshot transaction and after the client script world owns
// the packet, in retail's order:
//
//   entry (00499e9b..00499ee5)                      exit (00499ef9..0049a05b)
//     CG_RestartSmokeGrenades  (recovered 004563c0)   CG_RestartSmokeGrenades
//     CG_RestartDestructibles  (recovered 0072c310)   CG_RestartDestructibles
//     FX_ClearViewmodelMarks   (recovered 00554160)   FX_ClearViewmodelMarks
//     killcam_begin(localClient, time)                per nextSnap entity: ResetEntity_Internal(cent, 1, 1) (recovered 00498fa0),
//                                                       CG_UpdateClientFlags(cent, prevState.eFlags2, true) (recovered 00499b70),
//                                                       CG_ProcessClientFieldsForEntity(cent, true, false, null, null),
//                                                       the corpse / dog-corpse animation end
//                                                     killcam_end(localClient, time)
//
// What each exit step is on this client:
//  * ResetEntity_Internal(1, 1). prevState = nextState.lerp and pose = the next trajectory: the presentation owners drop
//    their previous sample (T6RemotePlayerPresentation.ResetEntityLerp, T6ClientScriptWorld.ResetKillcamExitModels), so no
//    entity blends from its replayed pose into its live one. CG_ShutdownEntity's attachModelNames / scripted clear and
//    CG_SafeDObjFree (entities above 0x6d) are the cgame model owner's reset of the general / script-mover entities.
//    param_4 = 1 returns before the per-type event-sequence switch, so no event owner is touched.
//    Its other callees have no state on this client yet, each one a census gap of the client game and not a reset this
//    composition skips: CG_KillEntityFX (fxLaserSight / fxHeartbeat: no laser or heartbeat effect owner), the ragdoll
//    handles (no skeletal ragdoll: an engine feature), and the script half of CG_ShutdownEntity (the entityshutdown
//    notify / callback and Scr_FreeEntityNum), which belongs to the CG_ProcessEntity / CG_ShutdownEntity script lifecycle
//    of client entities (entityspawned, client flags) that no snapshot transition runs yet. Aim-assist targets (aaGlob /
//    atGlob) are cleared on killcam exit via T6ClientAimAssist.ClearTargetsForKillcamExit.
//  * CG_UpdateClientFlags only feeds CG_ClientFlagCallback in CG_ProcessEntity: the same unported lifecycle.
//  * CG_ProcessClientFieldsForEntity is T6ClientScriptFieldCallbacks.QueueKillcamExitEntityFields.
//  * The animation end (XAnimSetTime(tree, anim, 1) on a corpse's non-looping animation, pfnSetAtEnd on a dog corpse)
//    resets a client XAnim tree. Player and corpse poses reach this client as evaluated bones in the snapshot
//    (T6ServerGame.PlayerPresentationExtension): there is no client tree to reset, and the first live snapshot carries
//    the live pose.
// ============================================================================
internal static class T6ClientKillcamReset
{
    /// <summary>The presentation owners of the live client. Every member is required: a host that runs client scripts
    /// without one of them cannot acknowledge a killcam boundary.</summary>
    internal sealed record Owners(
        Action<ServerSnapshot, int> RestartSmokeGrenades,
        Action<ServerSnapshot, int> RestartDestructibles,
        Action ClearViewmodelMarks,
        Action<ServerSnapshot> ResetEntityLerp)
    {
        internal Action<ServerSnapshot, int> RestartSmokeGrenades { get; } =
            RestartSmokeGrenades ?? throw new ArgumentNullException(nameof(RestartSmokeGrenades));
        internal Action<ServerSnapshot, int> RestartDestructibles { get; } =
            RestartDestructibles ?? throw new ArgumentNullException(nameof(RestartDestructibles));
        internal Action ClearViewmodelMarks { get; } =
            ClearViewmodelMarks ?? throw new ArgumentNullException(nameof(ClearViewmodelMarks));
        internal Action<ServerSnapshot> ResetEntityLerp { get; } =
            ResetEntityLerp ?? throw new ArgumentNullException(nameof(ResetEntityLerp));
    }

    /// <param name="snapshot">cg.nextSnap: the admitted snapshot that crossed the boundary.</param>
    /// <param name="time">cg.time at the transition.</param>
    /// <param name="world">The client script world that admitted <paramref name="snapshot"/> (null: no client VM).</param>
    /// <param name="scriptCallback">killcam_begin / killcam_end (null: no client VM).</param>
    /// <param name="aimAssist">The client's aim-assist owner whose targets are cleared on killcam exit (null in fixtures without one).</param>
    internal static void Transition(bool begin, ServerSnapshot snapshot, int time, Owners owners,
        T6ClientScriptWorld? world, Action<bool>? scriptCallback, T6ClientAimAssist? aimAssist = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(owners);
        owners.RestartSmokeGrenades(snapshot, time);                                            // 00499e9c / 00499efa
        owners.RestartDestructibles(snapshot, time);                                            // 00499ea2 / 00499f00
        owners.ClearViewmodelMarks();                                                           // 00499ea8 / 00499f06
        if (!begin)
        {
            // 00499f1b..0049a025: the entities of nextSnap, in packet order.
            aimAssist?.ClearTargetsForKillcamExit();
            world?.ResetKillcamExitModels(snapshot);
            owners.ResetEntityLerp(snapshot);
            world?.QueueKillcamExitEntityClientFields(snapshot);
        }
        scriptCallback?.Invoke(begin);                                                          // 00499eb9 / 0049a030
    }
}

// ============================================================================
// CG_RestartDestructibles (recovered 0072c310, Game/Shared/src/Misc/destructible.cpp; the t6mp body is 00590e60) while the
// client destructible presentation is not mounted. The retail loop rewinds cg_destructibles[0 .. cg_numDestructibles): the
// instances CG_DestructibleUpdate allocated for the received eFlags 0x20000 entities of types 6 / 14 / 15. A level that
// never sent one has cg_numDestructibles == 0 and the loop does nothing.
//
// ENGINE DEPENDENCY. A level that did send one (mp_raid: destructible_car_mp) needs T6ClientDestructibleSession (the
// cgame history exists) and its presentation, whose authored constraint / XDoll, bone-launch and compound-cylinder debris
// branches need engine physics that does not exist yet: constraint joints and compound collision primitives
// (Docs/T6ClientDestructibleSessionIntegration.md). Until it is mounted this client holds no destructible damage state at
// all: such an entity is drawn as a plain script mover, pristine in live play and in the replay alike. The rewind then has
// no state to restore; the census reports the dependency once per level through its log instead of ending the session.
// ============================================================================
internal sealed partial class T6ClientDestructibleCensus(Action<string> log)
{
    readonly Action<string> log = log ?? throw new ArgumentNullException(nameof(log));
    int snapFlags;
    bool haveSnapshot, reported;

    /// <summary>A destructible entity was admitted since the level (or its last restart) began.</summary>
    internal bool Admitted { get; private set; }

    /// <summary>Every admitted snapshot (T6ClientConnection.ActualSnapshotAdmitted).</summary>
    /// <remarks>The local client connects before the presentation owners exist; the owner seeds the census with the newest
    /// admitted snapshot, which still lists every entity the cgame holds.</remarks>
    internal void Admit(ServerSnapshot snapshot)
    {
        // The server-restart bit retires every cgame destructible (CG_MapRestart).
        if (haveSnapshot && ((snapFlags ^ snapshot.SnapFlags) & 4) != 0) { Admitted = false; reported = false; }
        snapFlags = snapshot.SnapFlags; haveSnapshot = true;
        if (Admitted || !snapshot.Extensions.TryGetValue(T6ServerGame.MovementEntityStateExtension, out var bytes)) return;
        foreach (var state in T6MovementEntitySnapshot.Decode(bytes))
        {
            if (!IsDestructible(state.Image)) continue;
            Admitted = true;
            if (Environment.GetEnvironmentVariable("T6_MENU_TRACE") == "1")
                Console.Error.WriteLine($"T6 menu trace: destructible entity {state.Slot} (type {BinaryPrimitives.ReadInt16LittleEndian(state.Image.AsSpan(GL.entityState_s.eType))}) admitted");
            return;
        }
    }

    internal void Restart(ServerSnapshot snapshot, int time)
    {
        if (!Admitted || reported) return;
        reported = true;
        log("CG_RestartDestructibles (t6mp 00590e60): this level sent destructible entities, and the client destructible " +
            "presentation is not mounted (engine: constraint joints, compound collision primitives). No destructible damage " +
            "state exists on this client to rewind for the killcam.");
    }

    /// <summary>
    /// The CG_RestartDestructibles owner for the destructible owners that exist. The session (cgame history + presentation)
    /// rewinds for real. The census may stand in only while no destructible presentation exists at all: a presentation
    /// mounted without the session that rewinds it would show damage the killcam cannot restore, and that is a loud trap.
    /// </summary>
    internal Action<ServerSnapshot, int> RestartOwner(IT6ClientDestructiblePresentation? presentation,
        T6ClientDestructibleSession? session)
    {
        if (session is not null)
            return session.Restart;
        if (presentation is not null)
            return (_, _) => throw new T6.Content.Gsc.GscTrapException(0x00590e60,
                "CG_RestartDestructibles: a destructible presentation is mounted without the session that rewinds its history");
        return Restart;
    }

    /// <summary>The dependency was reported for this level.</summary>
    internal bool Reported => reported;

    internal void Clear() { Admitted = false; haveSnapshot = false; snapFlags = 0; reported = false; }
}
