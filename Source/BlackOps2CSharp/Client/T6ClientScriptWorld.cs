using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using T6.Content;
using T6.Content.Gsc;
using T6.Content.Loader;
using T6.Content.LuiCod;

namespace T6.Game;

// The cgame owns these bytes. Neither field evaluation nor callback execution
// may dereference the server's entity memory after snapshot admission.
internal sealed partial class T6ClientScriptWorld : IT6ClientScriptWorld
{
    readonly IT6ClientGame game;
    internal T6EntityAnimRates EntityAnimRates => T6EntityAnimRates.For(game.Database);
    internal void RequireAnimRateLocalClient(int entity)
    {
        if (entity != ClientNum && game.EntityAnimRateDedicated)
            GscSys.Com_Error(GscSys.ERR_DROP, "You can't call this on the dedicated server, there is no local client!\n");
    }
    readonly LuiCodEngine engine;
    readonly Action requirePhase;
    readonly Func<T6ClientFieldProtocol> protocol;
    readonly Func<int> levelTime;
    readonly T6ClientScriptStructs structs;
    readonly Dictionary<int, Entity> entities = [];
    readonly Dictionary<uint, T6AnimTreeNode?[]> animationTrees = [];
    // The client AITypeScript records (Hunk data type 0, 0x44 bytes) by AI type name; aiTypes[index] is dword_112414C.
    internal sealed class ClientAIType(string name, uint main, uint precache, byte index)
    {
        internal readonly string Name = name;
        internal readonly byte Index = index;            // +13
        internal readonly uint Main = main;              // +16
        internal readonly uint Precache = precache;      // +20
        internal uint FootstepTable, FootstepFxTable;    // +24 / +28 (usefootsteptable / usefootstepfxtable)
        internal float DemoLockOn24, DemoLockOn2C, DemoLockOn30, DemoLockOn38, DemoLockOn3C; // +0x24 .. (setdemolockonvalues)
        internal int DemoLockOn28, DemoLockOn34;
        internal bool GeneratesFootstepCallback;         // +64 bAITypeGeneratesFootstepCallback (scriptcallbackonfootstepevent)
        internal bool PrecacheRan;                       // +65 (CScr_BuildClientsideAITypeList)
    }
    readonly Dictionary<string, ClientAIType> actorScripts = new(StringComparer.OrdinalIgnoreCase);
    readonly ClientAIType?[] aiTypes = new ClientAIType?[256];
    internal ClientAIType? AIType(byte index) => aiTypes[index];
    ServerSnapshot? snapshot;
    internal byte[]? PredictedEntityImage { get; private set; }
    // Actual paired CG_PredictPlayerState at005b3e81 sets predicted centity
    // flags378 bit1 only after BG_PlayerStateToEntityState publishes its image.
    // This belongs to the predicted owner, separately from packet centities.
    internal uint PredictedEntityFlags { get; private set; }
    internal void AdmitPrediction(byte[] playerState)
    {
        RequireGameplayPhase();
        PredictedEntityImage = T6ClientPlayerEntityProjection.Project(playerState.ToArray(), PredictedEntityImage, game.WeaponDefs);
        BinaryPrimitives.WriteInt32LittleEndian(PredictedEntityImage.AsSpan(GL.entityState_s.number),
            BinaryPrimitives.ReadInt32LittleEndian(playerState.AsSpan(GL.playerState_s.clientNum)));
        PredictedEntityFlags |= 2;
        // CG_Turret's controllers read it (CGameModelInputs): the new state is an input of the pass only if it differs.
        var admittedState = playerState.ToArray();
        if (predictedPlayerState == null || !predictedPlayerState.AsSpan().SequenceEqual(admittedState)) NoteCGameEntityTables();
        predictedPlayerState = admittedState;
        Motion.AdmitPrediction(playerState);
    }

    public void GetLocalPlayers(GscInstance instance)
    {
        RequireGameplayPhase();
        GscVm.Scr_MakeArray(instance);
        if (!LocalClientUiActive || engine.cgArray?.nextSnap is null ||
            (PredictedEntityFlags & 2) == 0) return;
        byte[] image = PredictedEntityImage ??
            throw new InvalidOperationException("Valid predicted centity has no published entity image.");
        int number = BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(GL.entityState_s.number));
        uint id = GscVariable.Scr_GetEntityId(instance, number, 0, 0);
        GscVm.Scr_AddObject(instance, id);
        GscVm.Scr_AddArray(instance);
    }

    internal T6ClientVisionSets VisionSets { get; }

    internal T6ClientScriptFieldRegistry ClientFields { get; }
    internal T6ClientScriptFieldCallbacks FieldCallbacks { get; }
    internal sealed class Entity(byte[] image, int generation, CGameEntityRevision revision)
    {
        internal readonly byte[] Image = image;
        internal readonly int Generation = generation;
        Vector3 origin, angles;
        internal ushort OwnedTargetName;

        // The received cgame model pass reads Origin and Angles (T6ClientScriptWorld.CGameModelValidity.cs): a write that
        // changes the bits announces itself.
        internal Vector3 Origin
        {
            get => origin;
            set { if (T6Bits.Equal(origin, value)) return; origin = value; Touch(); }
        }
        internal Vector3 Angles
        {
            get => angles;
            set { if (T6Bits.Equal(angles, value)) return; angles = value; Touch(); }
        }

        /// <summary>
        /// Announces a write to <see cref="Image"/> (or a change of the entity's origin or angles) to the received cgame
        /// model pass; every writer of the image calls it AFTER it wrote. The pass reads packet entities (which can be the
        /// link parent of an owned one) and the entities of the types it owns; a client entity of any other type (a
        /// light, an effect) is not an input of it.
        /// </summary>
        internal void Touch()
        {
            if (BinaryPrimitives.ReadInt32LittleEndian(Image.AsSpan(GL.entityState_s.number)) < T6ClientFakeEntities.FirstEntity ||
                OwnsReceivedModel(BinaryPrimitives.ReadUInt16LittleEndian(Image.AsSpan(GL.entityState_s.eType))))
                revision.Bump();
        }
    }

    /// <summary>The listen host's world: its client game context is the adapter over the server object it shares the process with.</summary>
    internal T6ClientScriptWorld(T6ServerGame game, LuiCodEngine engine,
        Action requirePhase, Func<T6ClientFieldProtocol> protocol, Func<int> levelTime)
        : this(new T6ListenClientGame(game), engine, requirePhase, protocol, levelTime) { }

    internal T6ClientScriptWorld(IT6ClientGame game, LuiCodEngine engine,
        Action requirePhase, Func<T6ClientFieldProtocol> protocol, Func<int> levelTime)
    {
        this.game = game; this.engine = engine;
        FakeEntities = new(entityRevision);
        this.requirePhase = requirePhase ?? throw new ArgumentNullException(nameof(requirePhase));
        this.protocol = protocol ?? throw new ArgumentNullException(nameof(protocol));
        this.levelTime = levelTime ?? throw new ArgumentNullException(nameof(levelTime));
        ScriptFx = new(FakeEntities, ordinal => registeredEffects[ordinal] != 0 ? registeredEffects[ordinal] : RegisterEffect(ordinal),
            () => ClientTime);
        structs = new(game.clientInst, game.Database);
        VisionSets = T6ClientVisionSets.FromDatabase(game.Database);
        ClientFields = new(game.clientInst, protocol);
        FieldCallbacks = new(ClientFields);
    }

    // cgs.fxs (CG_RegisterGraphics t6zm 007a7ce0 / CG_ConfigStringModified t6zm 007cff00 for 0x636..0x6f9): each nonempty
    // effect configstring's FX_Register_FastFile (00810810: DB_FindXAssetHeader(ASSET_TYPE_FX, name, allowCreateDefault 1)).
    // A name no loaded zone defines gets the database's default FX entry, as retail does (e.g. a Classic-only TranZit
    // effect a Survival level script precaches).
    readonly uint[] registeredEffects = new uint[196];

    /// <summary>CG_RegisterGraphics' effect loop (ordinals 1..195, in order): called when the cgame takes the game state,
    /// before the client scripts load.</summary>
    internal void RegisterEffects()
    {
        RequireGameplayPhase();
        for (int ordinal = 1; ordinal < 196; ++ordinal) RegisterEffect(ordinal);
    }

    uint RegisterEffect(int ordinal)
    {
        string name = Encoding.Latin1.GetString(engine.gameState.Get(0x636 + ordinal));
        if (name.Length == 0) return 0;
        return registeredEffects[ordinal] = game.Database.FindXAssetHeader(XAssetType.Fx, name);
    }

    public void RequireGameplayPhase() => requirePhase();
    public int ClientTime => engine.cgArray?.time ?? throw new InvalidOperationException("Client script world has no cgame clock.");
    public int ServerTime => unchecked(ClientTime - (engine.cgArray?.nextSnap?.ps.deltaTime ?? 0));
    public bool DemoPlaying => engine.demoPlaying;
    public T6ClientFakeEntities FakeEntities { get; }
    public T6ClientScriptFx ScriptFx { get; }
    public T6SndPlaybackState SoundPlaybacks => T6SndDatabaseSession.TryGet(game.Database, out var owner) && owner != null
        ? owner.Playbacks : throw new GscTrapException(0x007bf510, "soundplaying has no client sound-session owner");
    public int ScriptLevelTime => levelTime();
    public T6SndEmitterCommands? SoundEmitters => T6SndDatabaseSession.TryGet(game.Database, out var owner) ? owner?.Emitters : null;
    public bool HasSnapshot => engine.cgArray?.nextSnap != null;
    public int ClientNum => engine.cgArray?.clientNum ?? throw new InvalidOperationException("Client script world has no local player owner.");
    public bool LocalClientUiActive => (engine.clientUIActiveFlags & 1) != 0;

    public void SetLocalRadarEnabled(bool enabled)
    {
        RequireGameplayPhase();
        var cg = engine.cgArray ?? throw new InvalidOperationException("Client script world has no cgame radar owner.");
        cg.hasLocalRadar = enabled ? 1 : 0;
    }

    public void SetLocalRadarPosition(Vector2 position)
    {
        RequireGameplayPhase();
        var cg = engine.cgArray ?? throw new InvalidOperationException("Client script world has no cgame radar owner.");
        cg.localRadarPos[0] = position.X;
        cg.localRadarPos[1] = position.Y;
    }

    // cg_level owns these independently of the map center or compass bounds.
    // Client007ce390 writes origin first (0114eadc/e0), then map scale
    // (0114ead4/d8), using four consecutive Scr_GetFloat(instance1) calls.
    internal Vector2 MapLatLong { get; private set; }
    internal Vector2 MapLatLongOrigin { get; private set; }
    public void SetMapLatLong(GscInstance instance)
    {
        RequireGameplayPhase();
        MapLatLongOrigin = new((float)GscVm.Scr_GetFloat(instance, 0), MapLatLongOrigin.Y);
        MapLatLongOrigin = new(MapLatLongOrigin.X, (float)GscVm.Scr_GetFloat(instance, 1));
        MapLatLong = new((float)GscVm.Scr_GetFloat(instance, 2), MapLatLong.Y);
        MapLatLong = new(MapLatLong.X, (float)GscVm.Scr_GetFloat(instance, 3));
    }

    // Paired t6mp007bdf80 calls00529260: this is a read-only lookup of
    // the received effect configstrings, not server precache or FX allocation.
    public void LoadEffect(GscInstance instance)
    {
        RequireGameplayPhase();
        ReadOnlySpan<byte> name = GscVm.Scr_GetString(instance, 0);
        if (name.StartsWith("fx/"u8))
        {
            GscVm.Scr_ParamError(instance, 0, "effect name should start after the 'fx' folder.");
            return;
        }
        int index = FindReceivedEffectIndex(engine.gameState, name);
        if (index == 0)
        {
            GscVm.Scr_Error(instance, $"loadedfx could not find effect {Encoding.Latin1.GetString(name)} - ensure that effect is precached in the server script, and included in appropriate CSVs.\n", false);
            return;
        }
        GscVm.Scr_AddInt(instance, index);
    }

    internal static int FindReceivedEffectIndex(LuiCodGameState state, ReadOnlySpan<byte> name)
    {
        for (int slot = 0x636; slot < 0x6fa; ++slot)
            if (state.Get(slot).SequenceEqual(name)) return slot - 0x636;
        return 0;
    }

    // CScr_GetEntArray (client004995e0, recovered00480750) walks the
    // cgame's active next-state entities, including an empty pre-snapshot world.
    public void GetEntityArray(GscInstance instance)
    {
        RequireGameplayPhase();
        int localClient = GscVm.Scr_GetInt(instance, 0);
        if (localClient != 0)
        {
            GscVm.Scr_Error(instance, $"Trying to get a local client index for a client '{localClient}' that is not a local client.", false);
            return;
        }
        uint hash = 0, stringId = 0;
        bool filtered = instance.gScrVmPub.outparamcount != 1;
        if (filtered)
        {
            uint value = GscVm.Scr_GetConstString(instance, 1);
            byte[] text = instance.sl.SL_ConvertToString(value).ToArray();
            hash = GscStringList.GetHashCode(text, (uint)text.Length);
            byte[] terminated = new byte[text.Length + 1];
            text.CopyTo(terminated, 0);
            stringId = instance.sl.SL_FindStringOfSize(terminated, (uint)terminated.Length);
            uint fieldString = GscVm.Scr_GetConstString(instance, 2);
            string field = Encoding.Latin1.GetString(instance.sl.SL_ConvertToString(fieldString));
            uint canonical = GscObjCompiler.SL_GetCanonicalString(instance, field, true);
            uint variable = GscVariable.FindVariable(instance, instance.gScrClassMap[0].id,
                (canonical + 0xff800000) & 0xffffff);
            // targetname is the sole direct F_STRING entry in cent_fields.
            // Computed name/model/type fields are not eligible string filters.
            if (variable == 0 || instance.gScrVarGlob.childVariableValue[variable].u != 3) return;
        }
        GscVm.Scr_MakeArray(instance);
        foreach (var item in LookupEntities())
        {
            if (filtered)
            {
                uint target = BinaryPrimitives.ReadUInt16LittleEndian(item.Value.Image.AsSpan(GL.entityState_s.targetname));
                if (target == 0 || target != (item.Key < 1024 ? hash : stringId)) continue;
            }
            int number = BinaryPrimitives.ReadInt32LittleEndian(item.Value.Image.AsSpan(GL.entityState_s.number));
            uint id = GscVariable.Scr_GetEntityId(instance, number, 0, localClient);
            GscVm.Scr_AddObject(instance, id);
            GscVm.Scr_AddArray(instance);
        }
    }

    internal void AdmitSnapshot(ServerSnapshot next, Func<int, (Vector3 Origin, Vector3 Angles)?> pose)
    {
        RequireGameplayPhase();
        if (!next.Extensions.TryGetValue(T6ServerGame.MovementEntityStateExtension, out var bytes))
            throw new InvalidDataException("Client scripts require the authenticated entity-state snapshot extension.");
        // CG_TransitionSnapshot precedes the next CG_SetNextSnap: client entities `delete` marked are freed.
        if (snapshot != null) TransitionClientEntities();
        var admitted = new Dictionary<int, Entity>();
        var order = new List<int>();
        foreach (var state in T6MovementEntitySnapshot.Decode(bytes))
        {
            order.Add(state.Slot);
            // The scripts write to their entity's image; the decoded states are shared and read only.
            var entity = new Entity(state.Image.ToArray(), state.Generation, entityRevision);
            var projected = pose(state.Slot);
            entity.Origin = projected?.Origin ?? Vector(state.Image, GL.entityState_s.lerp + GL.LerpEntityState.pos + GL.trajectory_t.trBase);
            entity.Angles = projected?.Angles ?? Vector(state.Image, GL.entityState_s.lerp + GL.LerpEntityState.apos + GL.trajectory_t.trBase);
            admitted.Add(state.Slot, entity);
        }
        // CG_SetInitialSnapshot / CG_TransitionSnapshot reconstruct the local
        // player's centity from nextSnap.ps, which need not appear in the packet entities.
        int local = BinaryPrimitives.ReadInt32LittleEndian(next.PlayerState.AsSpan(GL.playerState_s.clientNum));
        if ((uint)local >= T6GameMemory.MAX_CLIENTS) throw new InvalidDataException("Invalid local client entity identity.");
        bool localProjected = (BinaryPrimitives.ReadUInt32LittleEndian(next.PlayerState.AsSpan(GL.playerState_s.otherFlags)) & 6) != 0;
        if (localProjected)
        {
            entities.TryGetValue(local, out var previous);
            byte[] image = T6ClientPlayerEntityProjection.Project(next.PlayerState.ToArray(), previous?.Image, game.WeaponDefs);
            BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(GL.entityState_s.number), local);
            admitted[local] = new Entity(image, admitted.TryGetValue(local, out var transmitted) ? transmitted.Generation : -1, entityRevision)
            {
                Origin = Vector(image, GL.entityState_s.lerp + GL.LerpEntityState.pos + GL.trajectory_t.trBase),
                Angles = Vector(image, GL.entityState_s.lerp + GL.LerpEntityState.apos + GL.trajectory_t.trBase)
            };
        }
        try
        {
            foreach (var item in admitted)
            {
                var entity = item.Value;
                ushort value = BinaryPrimitives.ReadUInt16LittleEndian(entity.Image.AsSpan(GL.entityState_s.targetname));
                // Packet centities carry hashes; only client-created entities
                // in the upper range carry reference-counted SL string ids.
                if (item.Key < T6ClientFakeEntities.FirstEntity || value == 0) continue;
                game.sl.SL_AddRefToString(value);
                entity.OwnedTargetName = value;
            }
        }
        catch
        {
            ReleaseStrings(admitted.Values);
            throw;
        }
        ReleaseStrings(entities.Values);
        var left = new Dictionary<int, Entity>(entities);
        entities.Clear();
        foreach (var item in admitted) entities.Add(item.Key, item.Value);
        NoteCGameEntityTables();     // the packet table was replaced
        NoteEntCollSnapshot(left, admitted, order, localProjected ? local : -1);                   // CG_TransitionSnapshot's unlinks (T6ClientEntCollLink.cs)
        FieldCallbacks.AdmitSnapshot(next, snapshot is null);
        bool initialSnapshot = snapshot is null;
        snapshot = next;
        Motion.AdmitSnapshot(next);
        AdmitClientInfos(next);
        AdmitAnimClients(next);
        AdmitActorStates(next);                                                                     // t6zm 0043dbb8 (T6ClientActors.cs)
        if (localProjected) CompletedEntityPoses.AdmitSnapshot(next, local, admitted[local].Image, admitted[local].Generation);
        else CompletedEntityPoses.AdmitSnapshot(next);
        // CG_SetNextSnap runs its script callbacks (CG_ShutdownEntity, ResetEntity_Internal's corpse callback) on
        // centities that already hold the next snapshot's state: after every owner above admitted it.
        TransitionEntityScripts(left, admitted, order, localProjected ? local : -1, unchecked((uint)next.SnapFlags), initialSnapshot);
        UpdateActorDObjs(admitted);                                                                 // t6zm 0043e938 / 00445eb5 (T6ClientActors.cs)
        UpdateClientVehicles(engine.cgArray?.frametime ?? 0);                                       // t6mp 007a1ff0 (T6ClientVehicle.cs)
    }

    internal void ClearSnapshot()
    {
        Motion.Clear();
        CompletedEntityPoses.Clear();
        ClearVehicles();
        RequireGameplayPhase(); ReleaseStrings(entities.Values); entities.Clear(); ResetEntColl(); snapshot = null; PredictedEntityImage = null; PredictedEntityFlags = 0; FieldCallbacks.Reset();
        ClearEntityScripts();
        predictedPlayerState = null;
        NoteCGameEntityTables();
    }

    // Bounded tail for the eventual complete killcam-exit composition. The
    // caller must first perform actual entity/resource and flag resets; this
    // method does not satisfy ClientScriptKillcamResetOwner by itself.
    internal void QueueKillcamExitEntityClientFields(ServerSnapshot source)
    {
        RequireGameplayPhase();
        if (!ReferenceEquals(snapshot, source))
            throw new InvalidOperationException("Killcam exit clientfields require the completed CSC snapshot transaction.");
        var cg = engine.cgArray ?? throw new InvalidOperationException("Killcam exit requires its cgame owner.");
        if (cg.wasInKillCam == 0 || cg.inKillCam != 0)
            throw new InvalidOperationException("Killcam exit clientfields require an actual replay-to-live transition.");
        FieldCallbacks.QueueKillcamExitEntityFields(source);
    }

    void ReleaseStrings(IEnumerable<Entity> values)
    {
        foreach (var value in values)
        {
            if (value.OwnedTargetName != 0) game.sl.SL_RemoveRefToString(value.OwnedTargetName);
            value.OwnedTargetName = 0;
        }
    }

    internal void ClearLevel()
    {
        ClearAudioContext();
        ScriptFx.Clear();
        ClearScriptLights();
        ClearSnapshot(); ClearClientEntities(); ClearActors(); FakeEntities.Clear(); animationTrees.Clear(); actorScripts.Clear(); Array.Clear(aiTypes); zbarrierTypes.Clear(); ClearZBarriers(); scriptModelAnimTrees.Clear(); VisionSets.Clear();
        ClearXAnimOwners();
        MapLatLong = MapLatLongOrigin = default;
    }

    public void RegisterFields(T6ClientScriptRuntime runtime)
    {
        RequireGameplayPhase();
        foreach (var field in T6ClientScriptEntityFields.Tables)
            for (int index = 0; index < field.Fields.Length; ++index)
                AddClassField(runtime.Instance, field.Class, field.Fields[index].Name, (uint)(field.Bits | index));
        structs.RegisterRadiantFields();
        RegisterFieldBuiltins();
    }

    static readonly object fieldBuiltinGate = new();
    static bool fieldBuiltinsRegistered;
    // The handlers resolve their world through the calling instance, so one registration serves every level.
    internal static void RegisterFieldBuiltins()
    {
        lock (fieldBuiltinGate)
        {
            if (fieldBuiltinsRegistered) return;
            fieldBuiltinsRegistered = true;
        }
        GscNatives.Register(0x007cdc80, (GscBuiltinFunction)(instance =>
        {
            var owner = (instance.host as T6ClientScriptHost)?.Runtime.World as T6ClientScriptWorld
                ?? throw new GscTrapException(0x007cdc80, "registerclientfield has no admitted cgame world");
            owner.RequireGameplayPhase(); owner.ClientFields.Register();
        }));
        GscNatives.Register(0x007ce150, (GscBuiltinFunction)(instance =>
        {
            var owner = (instance.host as T6ClientScriptHost)?.Runtime.World as T6ClientScriptWorld
                ?? throw new GscTrapException(0x007ce150, "setupclientfieldcodecallbacks has no admitted cgame world");
            owner.RequireGameplayPhase();
            string setName = Encoding.Latin1.GetString(instance.sl.SL_ConvertToString(GscVm.Scr_GetConstString(instance, 0)));
            int set = owner.ClientFields.Fields.GetClientFieldSetFromSetName(setName);
            if (set < 0) { GscVm.Scr_ParamError(instance, 0, $"{setName} not a valid name for a clientfield set."); return; }
            int count = GscVm.Scr_GetInt(instance, 1);
            for (int i = 0; i < count; ++i)
            {
                string name = Encoding.Latin1.GetString(instance.sl.SL_ConvertToString(GscVm.Scr_GetConstString(instance, (uint)(i + 2))));
                var field = owner.ClientFields.Fields.GetClientField(set, name);
                if (field is not null && field.fieldType <= ClientFieldType.Float) owner.FieldCallbacks.RegisterCodeCallback(field);
            }
        }));
    }

    static void AddClassField(GscInstance instance, int @class, string name, uint offset)
    {
        uint parent = instance.gScrClassMap[@class].id;
        uint canonical = GscObjCompiler.SL_GetCanonicalString(instance, name, true);
        uint key = (canonical + 0xff800000) & 0xffffff;
        uint index = GscVariable.GetNewVariableIndexInternal2(instance, parent, key,
            (parent * 0x65 + key) & 0x1ffff, key >> 8 | parent << 16);
        ref var child = ref instance.gScrVarGlob.childVariableValue[index];
        child.type = 7; child.u = offset & 0xffff;
    }

    public void LoadEntityScripts(T6ClientScriptRuntime runtime)
    {
        RequireGameplayPhase();
        foreach (var fields in T6ClientScriptStructs.ReadEntities(game.CM_ClientEntityStrings()))
        {
            string name = fields.FirstOrDefault(f => f.Key.Equals("classname", StringComparison.OrdinalIgnoreCase)).Value ?? "";
            if (!name.StartsWith("actor_", StringComparison.Ordinal)) continue;
            name = name[6..];
            if (actorScripts.ContainsKey(name)) continue;
            // This owner retains both handles; no server AITypeScript clientMain
            // pointer or source-only fileData address is fabricated.
            string file = $"aitype/clientscripts/{name}";
            if (actorScripts.Count >= 255) throw new InvalidDataException("Client AI type index exceeds the retail byte range.");
            uint main = runtime.LoadScriptAndLabel(file, "main", true);
            uint precache = runtime.LoadScriptAndLabel(file, "precache", true);
            // CScr_LoadEntityScripts (t6zm 005ffc40): +13 = ++index, +65 = 0.
            var type = new ClientAIType(name, main, precache, (byte)(actorScripts.Count + 1));
            actorScripts.Add(name, type);
            aiTypes[type.Index] = type;
        }
    }

    // AITypeScript +24 / +28: the footstep and footstep FX tables usefootsteptable / usefootstepfxtable select.
    internal void UseActorFootstepTable(byte index, string table, bool fx)
    {
        RequireGameplayPhase();
        if (index == 0 || aiTypes[index] is not { } type) return;
        uint header = game.Database.FindXAssetHeader(fx ? XAssetType.FootstepFxTable : XAssetType.FootstepTable, table);
        if (fx) type.FootstepFxTable = header; else type.FootstepTable = header;
    }

    // The cgame bgs script-model animation tree list (bgs +8 / count *(bgs +0xc), t6zm 0042ae40), client tree indices in
    // authored order. Its readers are the Zombies script-mover animation owners (BG_ScriptMoverAnim_*, t6zm 006a3410),
    // which need the client DObj owner; a script mover reaching them without that owner is refused where it is read.
    readonly List<uint> scriptModelAnimTrees = [];
    internal IReadOnlyList<uint> ScriptModelAnimTrees => scriptModelAnimTrees;

    /// <summary>
    /// CG_CalcEntityRagdollPositions' test: the packet entity of this incarnation has a ragdoll position trajectory
    /// (trType 12..14, what GScr_StartRagdoll sets), so the client makes its ragdoll (CG_CreateRagdollObject).
    /// </summary>
    internal bool HasRagdollTrajectory(int number, int generation)
    {
        RequireGameplayPhase();
        if (FindPacketEntity(number) is not { } packet || packet.Generation != generation) return false;
        byte trType = packet.Image[GL.entityState_s.lerp + GL.LerpEntityState.pos + GL.trajectory_t.trType];
        return trType is >= 12 and <= 14;
    }
    /// <summary>DIAGNOSTIC (flow probe clentanim:): the script-model tree list, the packet's script-mover animation and cent->tree.</summary>
    internal string DiagnosticScriptMoverAnim(int number)
    {
        var packet = FindPacketEntity(number);
        string un2 = packet != null && TryReadScriptMoverAnim(packet.Image, EntityType(packet.Image), out byte treeId, out uint animIndex)
            ? $"tree_{treeId}_anim_{animIndex}" : packet == null ? "nopacket" : $"type_{EntityType(packet.Image)}";
        string cent = centAnims.TryGetValue(number, out var c)
            ? $"cent_tree_{(c.Tree == null ? "null" : c.Tree.Anims.Name)}_children_{c.Obj.Tree?.Children ?? 0}_gen_{c.Generation}_type_{c.Type}" +
              $"_models_{c.Models.Length}_packetgen_{packet?.Generation}" : "nocent";
        if (packet != null && TryReadScriptMoverAnim(packet.Image, EntityType(packet.Image), out byte t, out uint a) && t != 0 &&
            t <= scriptModelAnimTrees.Count && animationTrees.ContainsKey(scriptModelAnimTrees[t - 1]))
            cent += $"_nodes_{animationTrees[scriptModelAnimTrees[t - 1]].Length}_xanims_{xanims.ContainsKey(scriptModelAnimTrees[t - 1])}_names_{string.Join('.', animationTrees[scriptModelAnimTrees[t - 1]].Select(n => n?.Name))}";
        return $"trees_{string.Join('.', scriptModelAnimTrees.Select(t => animationTreeNames.GetValueOrDefault(t, t.ToString())))}_{un2}_{cent}";
    }
    internal void AddScriptModelAnimTree(uint tree)
    {
        RequireGameplayPhase();
        scriptModelAnimTrees.Add(tree);
    }

    // ===== t6zm 005e3cb0 (t6mp 0051ddb0): CScr_BuildClientsideAITypeList(reset) =====
    // CG_Init (after CScr_LoadStructs) and CG_MapRestart: with reset, every type's precache mark clears; then each map
    // entity classnamed actor_<type> whose loaded type has not precached runs its precache thread with the type's index
    // byte pushed through Scr_AddBool (an unnormalized byte: the index value itself), and is marked.
    public void BuildClientsideAITypeList(T6ClientScriptRuntime runtime, bool reset)
    {
        RequireGameplayPhase();
        if (reset) foreach (var each in actorScripts.Values) each.PrecacheRan = false;
        foreach (var fields in T6ClientScriptStructs.ReadEntities(game.CM_ClientEntityStrings()))
        {
            string classname = fields.FirstOrDefault(f => f.Key.Equals("classname", StringComparison.OrdinalIgnoreCase)).Value ?? "";
            if (!classname.StartsWith("actor_", StringComparison.Ordinal)) continue;
            string name = classname[6..];
            if (!actorScripts.TryGetValue(name, out var type) || type.PrecacheRan) continue;
            GscVm.Scr_AddInt(runtime.Instance, type.Index);
            runtime.Execute(type.Precache, 1);
            type.PrecacheRan = true;
        }
    }

    // ===== t6zm 0066a330 (t6mp 005dbaa0): CScr_SetupClientZBarrierIndices =====
    // Every map entity classnamed zbarrier_<def>: the def's client record (Hunk data type 3, created with
    // DB_FindXAssetHeader(ASSET_TYPE_ZBARRIER, def, 1) when absent) receives the next one-based index, and each board
    // (numBoardsInBarrier, ZBarrierBoard stride 80) gets an animation tree of root, the tear animation (index 1) and the
    // board animation (index 2), each created only for a nonempty name. The trees are the client DObj owner's; this world
    // keeps the indexed definition and the tree's authored animation names.
    internal sealed record ClientZBarrierType(byte Index, uint Def, (string? Tear, string? Board)[] Boards);
    readonly Dictionary<string, ClientZBarrierType> zbarrierTypes = new(StringComparer.Ordinal);
    internal IReadOnlyDictionary<string, ClientZBarrierType> ZBarrierTypes => zbarrierTypes;

    public void SetupClientZBarrierIndices()
    {
        RequireGameplayPhase();
        zbarrierTypes.Clear();
        byte index = 0;
        var memory = game.Database.Memory;
        foreach (var fields in T6ClientScriptStructs.ReadEntities(game.CM_ClientEntityStrings()))
        {
            string classname = fields.FirstOrDefault(f => f.Key.Equals("classname", StringComparison.OrdinalIgnoreCase)).Value ?? "";
            if (!classname.StartsWith("zbarrier_", StringComparison.Ordinal)) continue;
            string name = classname[9..];
            if (zbarrierTypes.ContainsKey(name)) continue;
            if (index == byte.MaxValue) throw new InvalidDataException("Client ZBarrier index exceeds the retail byte range.");
            uint def = game.Database.FindXAssetHeader(XAssetType.ZBarrier, name);
            int boards = memory.I32(def + L.ZBarrierDef.numBoardsInBarrier);
            if (boards < 0 || boards > 6) throw new InvalidDataException($"ZBarrier '{name}' has {boards} boards.");
            var trees = new (string? Tear, string? Board)[boards];
            for (int board = 0; board < boards; ++board)
            {
                uint record = def + L.ZBarrierDef.boards + (uint)(board * L.ZBarrierBoard.Size);
                string? Name(int offset)
                {
                    uint text = memory.U32(record + (uint)offset);
                    return text == 0 || memory.U8(text) == 0 ? null : memory.CString(text);
                }
                trees[board] = (Name(L.ZBarrierBoard.pTearAnim), Name(L.ZBarrierBoard.pBoardAnim));
            }
            zbarrierTypes.Add(name, new(++index, def, trees));
        }
    }

    public void LoadStructs(T6ClientScriptRuntime runtime, uint initstructs, uint createstruct)
    {
        RequireGameplayPhase();
        structs.Load(game.CM_ClientEntityStrings(), initstructs, createstruct, fields =>
        {
            // CG_SpawnNode creates a struct only for a script_noteworthy node;
            // path navigation data belongs to the separate client node owner.
            if (fields.Any(f => f.Key.Equals("script_noteworthy", StringComparison.OrdinalIgnoreCase)))
                structs.Spawn(fields, createstruct);
        }, text => game.ClientScriptEnvironment.Print(0, text, 0));
    }

    // The user-0 animation trees of the client instance by their #animtree value (LoadAnimationTrees' index).
    readonly Dictionary<uint, string> clientAnimTreeNames = [];
    internal string? ClientAnimTreeName(uint index) => clientAnimTreeNames.GetValueOrDefault(index);

    public void LoadAnimationTrees(GscInstance instance)
    {
        RequireGameplayPhase();
        for (uint index = 1; index <= instance.gScrAnimPub.xanim_num[0]; ++index)
        {
            uint variable = instance.gScrAnimGlob.using_xanim_lookup[0][index];
            ref var treeVariable = ref instance.gScrVarGlob.childVariableValue[variable];
            string name = Encoding.Latin1.GetString(instance.sl.SL_ConvertToString(treeVariable.name));
            clientAnimTreeNames[index] = name;   // using_xanim_lookup / the tree names are torn down after the load; the #animtree value stays this index
            uint names = GscVariable.GetArray(instance, GscVariable.GetVariable(instance, treeVariable.u, 0));
            var references = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
            for (uint child = instance.gScrVarGlob.objectVariableChildren[names].firstChild; child != 0;
                child = instance.gScrVarGlob.childVariableValue[child].nextSibling)
            {
                uint identifier = instance.gScrVarGlob.childVariableValue[child].name;
                if (identifier < 0x10000) references.Add(Encoding.Latin1.GetString(instance.sl.SL_ConvertToString(identifier)), child);
            }
            // Scr_LoadAnimTreeAtIndex (0076f2c0) for SCRIPTINSTANCE_CLIENT: CScr_RetrieveAnimTree (0076efc0) takes the server's
            // tree of this name and connects each client reference to the server's node of that name (case-insensitive).
            // PORT-DIVERGENCE: retail drops ("Couldn't find animtree '%s' on the server.") when the server has no such tree;
            // the port's server builds only its user-1 trees (every Zombies tree, the multiplayer player tree), so a tree it
            // did not build is built here from the client's own references, as the server would build it.
            var serverNodes = game.ServerAnimTreeEntriesForClient(name);
            // PORT-DIVERGENCE (open): the player trees (multiplayer, zombie_player) on the port's server lack the client-only
            // face group `head : client, separate { pf_* }` that clientscripts/mp/_clientfaceanim_mp.csc animates. The port's
            // server prunes as retail's ParseNode (0076d880) does: no server script, BG_FindAnims (00831540) or player anim
            // script names it and bAnimCheck is 0 (Com_Frame 0088c8cd), yet retail's client loads that script and
            // CScr_RetrieveAnimTree drops on a missing name, so retail adds those nodes by a step not found in the t6mp
            // decompile. Such a tree keeps the client's own build (as the server would build it from the client's
            // references) until that step is ported; every other tree is the server's, as in retail.
            if (serverNodes != null && references.Keys.Any(reference => !reference.Equals("root", StringComparison.OrdinalIgnoreCase) &&
                    !serverNodes.Skip(1).Any(node => node!.Name.Equals(reference, StringComparison.OrdinalIgnoreCase))))
            {
                var missing = references.Keys.Where(reference => !reference.Equals("root", StringComparison.OrdinalIgnoreCase) &&
                    !serverNodes.Skip(1).Any(node => node!.Name.Equals(reference, StringComparison.OrdinalIgnoreCase))).ToArray();
                Console.Error.WriteLine($"T6 client: PORT-DIVERGENCE animtree '{name}' on the server lacks {missing.Length} of the " +
                    $"{references.Count} anims the client scripts use ({string.Join(", ", missing.Take(40))}); the client builds its own");
                serverNodes = null;
            }
            T6AnimTreeNode?[] nodes;
            if (serverNodes != null)
            {
                nodes = serverNodes;
            }
            else
            {
                var entry = game.Database.Find(XAssetType.RawFile, $"animtrees/{name}.atr")
                    ?? throw new InvalidDataException($"Missing client animation tree '{name}'.");
                var memory = game.Database.Memory;
                var tree = T6AnimTree.Parse(T6AnimTree.DecodeAtr(memory.Span(memory.U32(entry.Header + L.RawFile.buffer),
                    memory.I32(entry.Header + L.RawFile.len))), name);
                nodes = T6PlayerAnimEntries.Build(tree, references.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase), instance.gScrAnimGlob.bAnimCheck != 0);
            }
            if (nodes.Length > ushort.MaxValue) throw new InvalidDataException("Client animation index exceeds the script animation value.");
            for (int animation = 0; animation < nodes.Length; ++animation)
            {
                string animationName = animation == 0 ? "root" : nodes[animation]!.Name;
                if (!references.TryGetValue(animationName, out uint child)) continue;
                ref var reference = ref instance.gScrVarGlob.childVariableValue[child];
                if (reference.u == 0) throw new InvalidDataException($"Duplicate client animation '{animationName}'.");
                var code = instance.scriptMemory ?? throw new InvalidOperationException("Client animation references have no bytecode owner.");
                var visited = new HashSet<uint>();
                for (uint patch = reference.u; patch != 0;)
                {
                    if (!visited.Add(patch)) throw new InvalidDataException("Cyclic client animation patch chain.");
                    uint next = code.U32(patch); code.W32(patch, index << 16 | (uint)animation); patch = next;
                }
                reference.u = 0;
            }
            foreach (var reference in references)
                if (instance.gScrVarGlob.childVariableValue[reference.Value].u != 0)
                    throw new InvalidDataException(serverNodes != null
                        ? $"Client Script uses anim '{reference.Key}' from tree '{name}' that doesn't exist on the server."
                        : $"Client animation '{reference.Key}' is not defined in '{name}'.");
            animationTrees.Add(index, nodes);
            animationTreeNames[index] = name;
            instance.gScrAnimPub.xanim_lookup[0][index] = index;
            // A script animation value refers to this owner's typed table by its
            // tree index. It is never an ATR asset header cast to XAnim_s*.
        }
    }

    public string XAnimGetAnimName(uint anims, int index)
    {
        RequireGameplayPhase();
        if (!animationTrees.TryGetValue(anims, out var nodes) || (uint)index >= nodes.Length)
            throw new InvalidDataException("Client animation query has no authored tree/index owner.");
        return index == 0 ? "root" : nodes[index]!.Name;
    }

    public void FinalizeClientFieldRegistration() { RequireGameplayPhase(); _ = protocol(); ClientFields.FinalizeRegistration(); }
    public void ExecuteClientFieldCallbacks(int localClientNum) { RequireGameplayPhase(); FieldCallbacks.Execute(game.clientInst, localClientNum); }
    public void GetEntityField(GscInstance instance, uint classnum, int entnum, int clientNum, int offset)
    {
        RequireGameplayPhase(); T6ClientScriptEntityFields.Get(this, instance, classnum, entnum, clientNum, offset);
    }
    public bool SetEntityField(GscInstance instance, uint classnum, int entnum, int clientNum, int offset)
    {
        RequireGameplayPhase(); return T6ClientScriptEntityFields.Set(this, instance, classnum, entnum, clientNum, offset);
    }
    /// <summary>The admitted entity <paramref name="number"/>, or null when no snapshot admitted it (before a snapshot included it, or after it left).</summary>
    internal Entity? FindAdmittedEntity(int number) =>
        FakeEntities.FindEntity(number) is { } fakeEntity ? fakeEntity : entities.TryGetValue(number, out var admitted) ? admitted : null;

    internal Entity RequireEntity(int number)
    {
        if (FakeEntities.FindEntity(number) is { } fakeEntity) return fakeEntity;
        if (snapshot == null) throw new GscTrapException(0x007bc890, "EXE_ENTITY_BEFORE_SNAPSHOT");
        return entities.TryGetValue(number, out var entity) ? entity
            : throw new GscTrapException(0x007bc890, $"Client entity {number} has no admitted state.");
    }
    internal LuiCodEngine Engine => engine;
    // cg.predictedPlayerEntity.nextState.number, +0x4ac90. Native cgame
    // allocation zeroes this before first prediction; it is not cg.clientNum.
    internal int PredictedEntityNumber => PredictedEntityImage is { } image
        ? BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(GL.entityState_s.number)) : 0;
    internal int LocalPlayerKillcam => engine.cgArray?.inKillCam ??
        throw new InvalidOperationException("Client script world has no killcam owner.");
    internal Entity? FindPacketEntity(int number) => snapshot != null && entities.TryGetValue(number, out var entity)
        ? entity : null;
    /// <summary>The entities of the admitted snapshot (none before the first).</summary>
    internal IEnumerable<Entity> PacketEntities => snapshot != null ? entities.Values : [];
    internal IT6ClientGame Game => game;
    static Vector3 Vector(byte[] image, int offset) => new(BitConverter.ToSingle(image, offset),
        BitConverter.ToSingle(image, offset + 4), BitConverter.ToSingle(image, offset + 8));

    public string ConstructMessageString(GscInstance instance, int first, int last, string context, uint limit) =>
        T6ClientScriptEntityFields.ConstructMessageString(this, instance, first, last, context, limit);
}

internal sealed partial class T6ServerGame
{
    internal T6ServerEnvironment ClientScriptEnvironment => env_;
}
