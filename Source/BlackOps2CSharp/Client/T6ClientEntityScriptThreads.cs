using System.Buffers.Binary;
using T6.Content.Gsc;

namespace T6.Game;

// The script lifecycle of the client entities: the centity bits and callbacks CG_SetNextSnap (t6mp body 0049a8d0),
// CG_AddPacketEntities (00437ad0), CG_ProcessEntity (0043afb0) and CG_ShutdownEntity (004989a0) keep.
//
//  * centity flags378 bit 0x800 ("has its script thread"): CG_EntityNeedsScriptThread (00411560) is its complement under
//    cg_loadScripts. CG_ProcessEntity starts entityspawned(localClientNum) on an entity that needs one; CG_Player
//    (0046aad0) starts playerspawned(localClientNum) instead for a visible player with a DObj. CG_Corpse (0046b220) and
//    CG_Actor start entityspawned ahead of the common tail under gates that only move it earlier in the same call.
//  * flagIndex / flagState and bit 0x4000000: CG_UpdateClientFlags (00499b70) records the changed low 16 bits of
//    lerp.eFlags2 at the snapshot transition; CG_ClientFlagCallback (0043aef0) runs client_flag_callback(localClientNum,
//    flag, set) per recorded bit in CG_ProcessEntity and CG_ProcessEntity clears both words.
//  * CG_ShutdownEntity: the "entityshutdown" notify, entityshutdown_callback(localClientNum, entity) for an entity that
//    had its thread, then Scr_FreeEntityNum. CG_SetNextSnap runs it for every entity of the old snapshot that is not in
//    the next one, and ResetEntity_Internal (00498fa0) for a new incarnation; ResetEntity_Internal also starts
//    CodeCallback_CreatingCorpse on a corpse created from a player.
//
// The predicted player entity (cg.predictedPlayerEntity) is a centity of its own: CG_DrawActiveFrame processes it after
// CG_AddPacketEntities while the snapshot's player state has otherFlags & 6, and only CG_MapRestart / CG_Shutdown shut
// it down. Its client flags are those CG_SetNextSnap records on cg_entities[clientNum]: CG_PredictPlayerState copies
// them over on every prediction. Open: localClientChanged_callback (CG_PredictPlayerState 00470e81, when the predicted
// entity's number changes) is not run yet.
internal sealed partial class T6ClientScriptWorld
{
    sealed class CentScript
    {
        internal bool Thread;          // flags378 & 0x800
        internal bool FlagsPending;    // flags378 & 0x4000000
        internal ushort FlagIndex, FlagState;
        internal ushort PrevUseCount;  // prevState.useCount
        internal uint PrevFlags2;      // prevState.eFlags2
    }
    readonly Dictionary<int, CentScript> centScripts = [];
    readonly List<int> packetOrder = [];
    // centPresent: the entities of the snapshot being left (CG_SetNextSnap's local bit set).
    HashSet<int> centPresent = [];
    T6ClientScriptRuntime? scriptRuntime;
    public void BindRuntime(T6ClientScriptRuntime runtime) => scriptRuntime = runtime;
    internal T6ClientScriptRuntime? ScriptRuntime => scriptRuntime;
    bool predictedThread, centRestartSeen;
    uint centSnapFlags;
    int predictedSlot = -1;

    CentScript Cent(int number)
    {
        if (!centScripts.TryGetValue(number, out var cent)) centScripts[number] = cent = new();
        return cent;
    }

    static ushort UseCount(byte[] image) =>
        BinaryPrimitives.ReadUInt16LittleEndian(image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.useCount));
    static int EntityType(byte[] image) => BinaryPrimitives.ReadUInt16LittleEndian(image.AsSpan(GL.entityState_s.eType));
    static uint EFlags(byte[] image) =>
        BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.eFlags));
    static uint EFlags2(byte[] image) =>
        BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.eFlags2));

    // ===== CG_SetNextSnap (0049a8d0): the entity loop's CG_UpdateClientFlags, then the old snapshot's shutdown loop =====
    // `old` is the entity table the previous snapshot admitted, `next` the one being admitted, `order` the packet order of
    // the next snapshot's entities and `local` the slot the snapshot's player state projects (-1 when otherFlags & 6 is 0).
    void TransitionEntityScripts(IReadOnlyDictionary<int, Entity> old, IReadOnlyDictionary<int, Entity> next,
        IReadOnlyList<int> order, int local, uint snapFlags, bool initial)
    {
        // CG_ProcessSnapshots (0049c9f0): the first snapshot, and one whose server restart bit (snapFlags 4) differs
        // from the last, goes through CG_SetInitialSnapshot, whose CG_SetNextSnap(NULL) shuts every entity of the old
        // snapshot down; CG_SetNextSnap(snap) then finds no entity present, so each one is new.
        if (initial || centRestartSeen && ((centSnapFlags ^ snapFlags) & 4) != 0)
        {
            foreach (int number in packetOrder.ToArray())
                if (old.TryGetValue(number, out var previous)) ShutdownEntityScript(number, EntityType(previous.Image), force: true);
            centPresent.Clear(); packetOrder.Clear();
        }
        centSnapFlags = snapFlags; centRestartSeen = true;
        var present = new HashSet<int>();
        foreach (int number in next.Keys) centitiesAdmitted.Add(number);
        // The player-state half (cg_snapshot_mp.cpp 925-935): with otherFlags & 6 the centity of ps.clientNum takes
        // BG_PlayerStateToEntityState's image and its client flags are recorded like a packet entity's. Its
        // ResetEntity_Internal never shuts the cg.clientNum centity down, and it is not a packet entity.
        if (local >= 0)
        {
            byte[] image = next[local].Image;
            var cent = Cent(local);
            UpdateClientFlags(cent, EFlags2(image), cent.PrevFlags2, !centPresent.Contains(local) || UseCount(image) != cent.PrevUseCount);
            cent.PrevUseCount = UseCount(image); cent.PrevFlags2 = EFlags2(image);
            present.Add(local);
        }
        foreach (int number in order)
        {
            if (number == local) continue;
            byte[] image = next[number].Image;
            present.Add(number);
            var cent = Cent(number);
            ushort useCount = UseCount(image);
            bool newEntity = !centPresent.Contains(number) || useCount != cent.PrevUseCount;
            UpdateClientFlags(cent, EFlags2(image), cent.PrevFlags2, newEntity);
            if (newEntity)
            {
                // ResetEntity_Internal(cent, 1, 0) (00498fa0): CG_ShutdownEntity(cent, false) unless the incarnation
                // is unchanged and the type keeps its state across a reset (vehicle 0xe, helicopter 0xc, player,
                // corpse, actor, actor corpse, zbarrier). A centity with a destructible and no vehicle is left
                // alone; the destructible presentation is not mounted, so no centity has one.
                int type = EntityType(image);
                if (useCount != cent.PrevUseCount || type is not (0xe or 0xc or 1 or 2 or 0x10 or 0x12 or 0x14))
                    ShutdownEntityScript(number, type, force: false);
                // case 2 (a corpse) with eFlags 0x10: the corpse takes its script thread bit here and
                // CodeCallback_CreatingCorpse(localClientNum, player) runs on it, player being the centity of
                // nextState.clientNum.
                if (type == 2 && (EFlags(image) & 0x10) != 0 && scriptRuntime is { Started: true } runtime)
                {
                    cent.Thread = true;
                    var instance = runtime.Instance;
                    GscVm.Scr_AddObject(instance, GscVariable.Scr_GetEntityId(instance, image[GL.entityState_s.clientNum], 0, 0));
                    GscVm.Scr_AddInt(instance, 0);
                    runtime.ExecuteEntityCallback("CodeCallback_CreatingCorpse", number, 2);
                }
                ResetCentAnim(number, image);
            }
            // prevState: ResetEntity_Internal copies nextState.lerp now, CG_TransitionSnapshot later for the others.
            cent.PrevUseCount = useCount; cent.PrevFlags2 = EFlags2(image);
        }
        // The old snapshot's entities that are not in the next one.
        foreach (int number in packetOrder.ToArray())
        {
            if (present.Contains(number) || !old.TryGetValue(number, out var previous)) continue;
            ShutdownEntityScript(number, EntityType(previous.Image), force: true);
        }
        centPresent = present;
        packetOrder.Clear();
        packetOrder.AddRange(order.Where(number => number != local));
        predictedSlot = local;
    }

    // ===== CG_UpdateClientFlags (00499b70) =====
    static void UpdateClientFlags(CentScript cent, uint flags2, uint oldFlags2, bool newEntity)
    {
        if (!cent.FlagsPending) { cent.FlagIndex = 0; cent.FlagState = 0; }
        if (newEntity)
        {
            for (int bit = 0; bit < 16; ++bit)
            {
                if ((flags2 & 1u << bit) == 0) continue;
                cent.FlagIndex |= (ushort)(1 << bit); cent.FlagState |= (ushort)(1 << bit); cent.FlagsPending = true;
            }
            return;
        }
        if (((flags2 ^ oldFlags2) & 0xffff) == 0) return;
        for (int bit = 0; bit < 16; ++bit)
        {
            bool now = (flags2 & 1u << bit) != 0, before = (oldFlags2 & 1u << bit) != 0;
            if (now == before) continue;
            cent.FlagIndex |= (ushort)(1 << bit);
            if (now) cent.FlagState |= (ushort)(1 << bit); else cent.FlagState &= (ushort)~(1 << bit);
            cent.FlagsPending = true;
        }
    }

    // ===== CG_ShutdownEntity (004989a0), the script half =====
    // `force` is retail's third parameter: without it the centity of cg.clientNum is left alone.
    void ShutdownEntityScript(int number, int type, bool force = true)
    {
        if (type >= 0x15) return;
        if (!force && engine.cgArray is { } cg && cg.clientNum == number) return;
        var runtime = scriptRuntime;
        centScripts.TryGetValue(number, out var cent);
        if (runtime is { Started: true })
        {
            var instance = runtime.Instance;
            GscVm.CScr_NotifyNum(instance, 0, number, 0, instance.scr_const!["entityshutdown"], 0);
            if (cent is { Thread: true })
            {
                GscVm.Scr_AddObject(instance, GscVariable.Scr_GetEntityId(instance, number, 0, 0));
                GscVm.Scr_AddInt(instance, 0);
                runtime.ExecuteCallback("entityshutdown_callback", 2);
            }
            if (instance.gScrClassMap[0].entArrayId != 0) GscVariable.Scr_FreeEntityNum(instance, number, 0);
        }
        if (cent != null) cent.Thread = false;
    }

    // CG_MapRestart (004959b0, the server commands J / U) and CG_Shutdown: CG_ShutdownEntity(&cg.predictedPlayerEntity,
    // true). The map restart consumer of the client's server-command owner calls this.
    internal void ShutdownPredictedPlayer()
    {
        if (predictedSlot < 0) { predictedThread = false; return; }
        var runtime = scriptRuntime;
        if (runtime is { Started: true })
        {
            var instance = runtime.Instance;
            GscVm.CScr_NotifyNum(instance, 0, predictedSlot, 0, instance.scr_const!["entityshutdown"], 0);
            if (predictedThread)
            {
                GscVm.Scr_AddObject(instance, GscVariable.Scr_GetEntityId(instance, predictedSlot, 0, 0));
                GscVm.Scr_AddInt(instance, 0);
                runtime.ExecuteCallback("entityshutdown_callback", 2);
            }
            if (instance.gScrClassMap[0].entArrayId != 0) GscVariable.Scr_FreeEntityNum(instance, predictedSlot, 0);
        }
        predictedThread = false;
    }

    void ClearEntityScripts()
    {
        centScripts.Clear(); packetOrder.Clear(); centPresent = []; predictedThread = false; predictedSlot = -1;
        centRestartSeen = false; centSnapFlags = 0; centitiesAdmitted.Clear();
    }

    // ===== CG_AddPacketEntities (00437ad0): the UpdatePacketEnt (004378b0) pass and UpdateDelayedPacketEnts (00437940) =====
    // An entity linked to a parent that this frame has not updated yet waits for it, unless the parent is the predicted
    // client. Runs before the client script time step of the frame.
    // The pass runs every frame: its two work sets are kept between calls and cleared here (capacity stays), so the walk
    // allocates nothing. A script callback of an entity cannot run another pass (the frame owns the only call).
    readonly HashSet<int> updatedScratch = [];
    readonly List<int> delayedScratch = [];

    public void ProcessPacketEntityScripts(T6ClientScriptRuntime runtime)
    {
        RequireGameplayPhase();
        if (snapshot == null) return;
        var updated = updatedScratch;
        var delayed = delayedScratch;
        updated.Clear(); delayed.Clear();
        int predictedClient = predictedSlot;
        foreach (int number in packetOrder)
        {
            int parent = LinkParent(number);
            if (parent < 0 || updated.Contains(parent) || parent == predictedClient) Update(number);
            else delayed.Add(number);
        }
        // UpdateDelayedPacketEnts: passes over the list until one frees nothing (retail warns and leaves the rest).
        int remaining = delayed.Count;
        while (remaining != 0)
        {
            for (int index = 0; index < delayed.Count; )
            {
                int number = delayed[index], parent = LinkParent(number);
                if (parent < 0 || updated.Contains(parent) || parent == predictedClient)
                { delayed.RemoveAt(index); Update(number); }
                else ++index;
            }
            if (delayed.Count >= remaining) break;
            remaining = delayed.Count;
        }

        void Update(int number)
        {
            updated.Add(number);
            if (!entities.TryGetValue(number, out var entity)) return;
            int type = EntityType(entity.Image);
            if (type >= 0x15 || type is 8 or 9) return; // events; CG_AddPacketFxEntity never reaches CG_ProcessEntity
            // CG_ShouldDelayEntityPacketPostPS (t6mp 0079fef0): the turret the player is on or carries waits for the player state.
            if (type == 0xb && DelayTurretPacketPostPS(number, entity.Image)) return;   // T6ClientTurret.cs
            ProcessEntityScript(runtime, number, entity.Image, Cent(number), false);
        }
    }

    // CG_EntGetLinkToParent: the linked parent, when the snapshot holds it. A client script entity links through
    // linkto (T6ClientScriptLinks.cs).
    int LinkParent(int number)
    {
        if (number >= T6ClientFakeEntities.FirstEntity) return ClientLinkParent(number);
        if (!entities.TryGetValue(number, out var entity)) return -1;
        int parent = BinaryPrimitives.ReadUInt16LittleEndian(entity.Image.AsSpan(GL.entityState_s.clientLinkInfo)) - 1;
        return parent < 0 || parent == 0x3ff || !entities.ContainsKey(parent) ? -1 : parent;
    }

    // ===== CG_DrawActiveFrame (cg_view_mp.cpp 383 / 655): CG_ProcessEntity(&cg.predictedPlayerEntity) =====
    // After CG_AddPacketEntities, while the snapshot's player state has otherFlags & 6.
    public void ProcessPredictedPlayerScript(T6ClientScriptRuntime runtime)
    {
        RequireGameplayPhase();
        if (snapshot == null || predictedSlot < 0 || PredictedEntityImage is not { } image) return;
        // CG_PredictPlayerState (cg_predict_mp.cpp 181-182) copies flagIndex / flagState of cg_entities[cg.clientNum]
        // into the predicted entity on every prediction. Nothing processes that packet centity while the client is
        // its own player, so its record (and bit 0x4000000) stays until a later transition changes it.
        centScripts.TryGetValue(predictedSlot, out var source);
        var cent = new CentScript { Thread = predictedThread, FlagIndex = source?.FlagIndex ?? 0, FlagState = source?.FlagState ?? 0 };
        ProcessEntityScript(runtime, predictedSlot, image, cent, true);
        predictedThread = cent.Thread;
    }

    // ===== CG_ProcessEntity (0043afb0): the script tail, with CG_Player's playerspawned (0046aad0) ahead of it =====
    void ProcessEntityScript(T6ClientScriptRuntime runtime, int number, byte[] image, CentScript cent, bool predicted)
    {
        var instance = runtime.Instance;
        // CG_LoadScripts (004114f0). The client reads the dvar its registration names g_loadScripts (see
        // T6ClientScriptRuntime.LoadScriptAndLabel).
        bool loadScripts = LoadScriptsEnabled(instance);
        // CG_Player's two script-facing steps, behind its gates: playerspawned, and CG_DoTouchTriggers (0048cdb0) on
        // the player centity's pose. (Only a client trigger can be touched: without one, and with the thread started,
        // the DObj owner is not asked.)
        bool spawned = loadScripts && !cent.Thread;
        if (EntityType(image) == 1 && (spawned || HasClientTriggers))
        {
            uint flags = EFlags(image);
            // CG_Player: not hidden (0x20), eFlags 0x40000 clear, a DObj, the client's animation tree (every clientinfo
            // owns one from CG_Init on).
            if ((flags & 0x20) == 0 && (flags & 0x40000) == 0 && DObjs.Exists(new(number, predicted ? 0 :
                entities.TryGetValue(number, out var packet) ? packet.Generation : 0, predicted)))
            {
                if (spawned)
                {
                    cent.Thread = true;
                    using (T6Profile.Scope(T6ProfileScopes.CscEntitiesCallbacks))
                    {
                        GscVm.Scr_AddInt(instance, 0);
                        runtime.ExecuteEntityCallback("playerspawned", number, 1);
                    }
                }
                DoTouchTriggers(runtime, number, image, predicted
                    ? Vector(predictedPlayerState ?? throw new GscTrapException(0x0046aad0, "The predicted player entity has no predicted player state."), GL.playerState_s.origin)
                    : CentPose(number).Origin); // CG_DoTouchTriggers (0048cdb0) reads cent->pose.origin
            }
        }
        // CG_ProcessEntity (t6zm 004cd4e0) case 0x10: CG_Actor (00694470); case 0x12: CG_ActorCorpse (00528060).
        int type = EntityType(image);
        if (type == ActorEntityType)
        {
            using (T6Profile.Scope(T6ProfileScopes.CscEntitiesActors)) ProcessActor(runtime, number, image, cent, loadScripts);
        }
        else if (type == ActorCorpseEntityType) ProcessActorCorpse(number, image);
        // case 0x14: CG_ZBarrier (t6zm 0079fe50, T6ClientZBarriers.cs); its first call sets flag 0x800.
        else if (type == ZBarrierEntityType && !predicted) ProcessZBarrier(number, entities[number], cent);
        // CG_EntityNeedsScriptThread: cg_loadScripts, not Zombies on a second local client, bit 0x800 clear.
        if (loadScripts && !cent.Thread)
        {
            cent.Thread = true;
            using (T6Profile.Scope(T6ProfileScopes.CscEntitiesCallbacks))
            {
                GscVm.Scr_AddInt(instance, 0);
                runtime.ExecuteEntityCallback("entityspawned", number, 1);
            }
        }
        // CG_ClientFlagCallback (0043aef0).
        if (cent.FlagIndex != 0)
            for (int flag = 0; flag < 16; ++flag)
            {
                if ((cent.FlagIndex & 1 << flag) == 0) continue;
                GscVm.Scr_AddInt(instance, (cent.FlagState & 1 << flag) != 0 ? 1 : 0);
                GscVm.Scr_AddInt(instance, flag);
                GscVm.Scr_AddInt(instance, 0);
                using (T6Profile.Scope(T6ProfileScopes.CscEntitiesCallbacks))
                    runtime.ExecuteEntityCallback("client_flag_callback", number, 3);
            }
        cent.FlagsPending = false;
        cent.FlagIndex = 0; cent.FlagState = 0;
    }
}
