using System.Buffers;
using System.Buffers.Binary;
using System.Numerics;
using Ferrite.Managed;
using T6.Content;
using T6.Content.LuiCod;

namespace T6.Game;

/// <summary>Snapshot-driven bodies and carried models, sharing the authoritative hit-detection poses.</summary>
internal sealed class T6RemotePlayerPresentation(World world, Action<string> log) : IDisposable
{
    readonly bool observeRenderedIdentity = Environment.GetEnvironmentVariable("FERRITE_CAPTURED_RENDERED_SOURCE_DIAGNOSTIC") == "1";
    int[]? observedRenderedSlots;
    int renderedIdentityRows;
    bool diagnosticWindowConfigured, diagnosticWindowValid;
    ulong diagnosticFirstTick, diagnosticLastTick;
    bool renderedIdentityOverflow;
    string? renderedIdentityCaptureSession;
    readonly Dictionary<int, Player> players = [];
    readonly T6PresentationWireReader wire = new();
    readonly HashSet<int> seenSlots = [];
    bool wireVersionReported;
    readonly Dictionary<string, SkeletalMesh> meshes = [];
    readonly HashSet<string> reported = [];
    int snapshotTime = int.MinValue;
    bool disposed;
    // The transport snapshots of the cgame pair this presentation last synchronised to (SetNextSnap'd / held).
    ServerSnapshot? receivedSnapshot, previousReceivedSnapshot, heldSnapshot;

    // The cgame's interpolation pair of this rendered frame: cg.snap / cg.nextSnap serverTime and cg.frameInterpolation
    // (CG_ProcessSnapshots). A presentation without a mounted cgame (a fixture decoding a packet) presents the newest
    // snapshot it received.
    T6CgameLerp FrameLerp()
    {
        if (T6ContentPlugin.LiveSession?.Client.ClientEngine.cgArray is { snap: not null, nextSnap: not null } cg)
            return T6CgameLerp.Of(cg);
        int next = receivedSnapshot?.ServerTime ?? 0;
        return new(previousReceivedSnapshot?.ServerTime ?? next, next, 1f);
    }
    float CgameFrameInterpolation() => FrameLerp().FrameInterpolation;
    // cg.time of this frame (the newest snapshot's time for a presentation without a cgame).
    int FrameTime() => T6ContentPlugin.LiveSession?.Client.ClientEngine.cgArray is { snap: not null } cg ? cg.time
        : receivedSnapshot?.ServerTime ?? 0;
    T6LightGrid? lighting;
    T6ExplicitLightResolver? explicitLights;
    readonly T6MissilePresentation missiles = new();
    IT6WeaponDefs? weaponDefs;
    T6PlayerState? predictedState;
    int clientTime;
    uint snapshotOtherFlags;
    int snapshotClientNum = -1;
    int renderingThirdPerson;
    T6PlayerPoseSampler? missileSampler;
    LuiCodCgame? publishedCgame;
    // Dvars resolved once (T6DvarHandle) instead of looked up by name for every entity of every frame.
    readonly T6LightGridDvars lightDvars = new();
    readonly T6TextureIdentityCache textureIdentities = new();
    readonly T6DvarHandle retrieveHintTime = new("cg_retrieveHintTime"), retrieveHintTimeStuck = new("cg_retrieveHintTimeStuck");
    readonly Dictionary<string, T6DvarHandle> namedDvars = [];
    Func<string, float>? gravityLookup;
    Action<string, string>? reportMissing;
    internal T6ClientCompletedEntityPoses? CompletedEntityPoses { get; set; }

    // One carried model. Its authoritative pose is held in snapshot bone order (names, previous and current samples);
    // the component bone each name resolves to is looked up once per pose layout, never per frame. The pose arrays are
    // private to the model (Previous may alias Current): Receive recycles the old previous arrays as the next current,
    // and ReceiveBoth rewrites an aliased pair in place.
    sealed class Model(string name, CSkeletalMeshComponent component)
    {
        public readonly string Name = name;
        public readonly CSkeletalMeshComponent Component = component;
        public readonly string[] BoneNames = component.GetBoneNames();
        public readonly T6LightingPublication Lighting = new();
        /// <summary>The model's place in the entity's DObj as the snapshot gave it (modelParents byte, ignore-collision bit).</summary>
        public byte Parent = 0xff;
        public bool IgnoreCollision;
        public T6AnimationLodRole LodRole = T6AnimationLodRole.WorldProp;
        public bool FootPlacementActive, FootPlacementProbed;
        public FootPlacementSettings? FootPlacementSettings;
        public int[]? CharacterBoneMap;
        public uint CharacterBoneMapHeader;
        string[] poseNames = [];
        Vector3[] previousPosition = [], position = [];
        Quaternion[] previousRotation = [], rotation = [];
        // The pose entries that resolved to a component bone, and the override published for each.
        int[] source = [], bones = [];
        BoneOverride[] overrides = [];
        // Bumped whenever the pose arrays or their bone resolution change; the last publication's inputs follow.
        ulong poseVersion = 1, publishedVersion, preparedVersion;
        uint publishedAlpha, preparedAlpha;
        Matrix4x4 publishedPlacement;
        bool placementPublished;
        internal int BonePublications { get; private set; }

        // NOT RETAIL, diagnostics (T6ClientStateHash): the pose version, the published placement and every published bone
        // override (the evaluated bone matrices) as bits.
        internal ulong MixPose(ulong h)
        {
            h = T6ClientStateHash.Mix(h, poseVersion);
            h = T6ClientStateHash.Mix(h, placementPublished ? 1u : 0u);
            if (placementPublished) h = T6ClientStateHash.Mix(h, in publishedPlacement);
            h = T6ClientStateHash.Mix(h, overrides.Length);
            foreach (ref readonly var item in overrides.AsSpan())
            {
                h = T6ClientStateHash.MixPair(h, (uint)item.Bone, (uint)(int)item.Space);
                h = T6ClientStateHash.Mix(h, item.Transform);
                h = T6ClientStateHash.Mix(h, item.Weight);
            }
            return h;
        }

        public bool HasPose => poseNames.Length != 0;

        // The interpolated bone transform every presented bone is published with.
        internal static Matrix4x4 Interpolate(Vector3 previousPosition, Quaternion previousRotation, Vector3 position, Quaternion rotation, float alpha) =>
            Matrix4x4.CreateFromQuaternion(Quaternion.Slerp(previousRotation, rotation, alpha)) *
            Matrix4x4.CreateTranslation(Vector3.Lerp(previousPosition, position, alpha));

        // A decoded snapshot pose becomes current and the old current becomes previous; a model's first pose is its own
        // previous. A bone absent from the previous pose interpolates from its current sample. The pose is copied: the
        // caller's spans are its reusable receive buffers. On an unchanged layout (the common case) the old previous
        // arrays are recycled as the new current, so a steady stream of snapshots allocates nothing here.
        public void Receive(string[] names, ReadOnlySpan<Vector3> positions, ReadOnlySpan<Quaternion> rotations, Action<string, string> missing)
        {
            if (poseNames.Length == 0)
            {
                var firstPositions = positions.ToArray();
                var firstRotations = rotations.ToArray();
                Install(names, firstPositions, firstRotations, firstPositions, firstRotations, missing);
                return;
            }
            if (ReferenceEquals(names, poseNames) || names.AsSpan().SequenceEqual(poseNames))
            {
                var recycledPositions = ReferenceEquals(previousPosition, position) ? new Vector3[names.Length] : previousPosition;
                var recycledRotations = ReferenceEquals(previousRotation, rotation) ? new Quaternion[names.Length] : previousRotation;
                previousPosition = position; previousRotation = rotation;
                positions.CopyTo(recycledPositions); rotations.CopyTo(recycledRotations);
                position = recycledPositions; rotation = recycledRotations;
                ++poseVersion;
                return;
            }
            var index = new Dictionary<string, int>(poseNames.Length);
            for (int i = 0; i < poseNames.Length; ++i) index[poseNames[i]] = i;
            var previousPositions = new Vector3[names.Length];
            var previousRotations = new Quaternion[names.Length];
            for (int i = 0; i < names.Length; ++i)
            {
                bool known = index.TryGetValue(names[i], out int old);
                previousPositions[i] = known ? position[old] : positions[i];
                previousRotations[i] = known ? rotation[old] : rotations[i];
            }
            Install(names, positions.ToArray(), rotations.ToArray(), previousPositions, previousRotations, missing);
        }

        // Both previous and current become this pose (a composition change, or a missile's bind / animated pose).
        public void ReceiveBoth(Dictionary<string, (Vector3 Position, Quaternion Rotation)> pose, Action<string, string> missing)
        {
            bool sameLayout = pose.Count == poseNames.Length;
            int at = 0;
            if (sameLayout)
                foreach (var entry in pose)
                    if (!string.Equals(entry.Key, poseNames[at++], StringComparison.Ordinal)) { sameLayout = false; break; }
            if (sameLayout && ReferenceEquals(previousPosition, position) && ReferenceEquals(previousRotation, rotation))
            {
                at = 0;
                foreach (var entry in pose) { position[at] = entry.Value.Position; rotation[at] = entry.Value.Rotation; ++at; }
                ++poseVersion;
                return;
            }
            var names = new string[pose.Count];
            var positions = new Vector3[pose.Count];
            var rotations = new Quaternion[pose.Count];
            at = 0;
            foreach (var entry in pose) { names[at] = entry.Key; positions[at] = entry.Value.Position; rotations[at] = entry.Value.Rotation; ++at; }
            Install(names, positions, rotations, positions, rotations, missing);
        }

        // ResetEntity_Internal: prevState = nextState.lerp.
        public void ResetLerp()
        {
            previousPosition = position; previousRotation = rotation;
            ++poseVersion;
        }

        void Install(string[] names, Vector3[] positions, Quaternion[] rotations, Vector3[] previousPositions,
            Quaternion[] previousRotations, Action<string, string> missing)
        {
            var unique = new HashSet<string>(names.Length);
            foreach (string name in names)
                if (!unique.Add(name)) throw new InvalidDataException($"Duplicate bone '{name}' in the presented pose of {Name}.");
            var resolvedSource = new int[names.Length];
            var resolvedBones = new int[names.Length];
            int count = 0;
            for (int i = 0; i < names.Length; ++i)
            {
                int bone = Component.FindBoneIndex(names[i]);
                if (bone < 0) { missing(Name, names[i]); continue; }
                resolvedSource[count] = i; resolvedBones[count] = bone; ++count;
            }
            poseNames = names;
            position = positions; rotation = rotations;
            previousPosition = previousPositions; previousRotation = previousRotations;
            source = resolvedSource.AsSpan(0, count).ToArray();
            bones = resolvedBones.AsSpan(0, count).ToArray();
            overrides = new BoneOverride[count];
            ++poseVersion;
        }

        // Precomputes interpolated bone overrides off-main-thread (pure math, no engine calls).
        public void PrepareOverrides(float alpha)
        {
            uint alphaBits = BitConverter.SingleToUInt32Bits(alpha);
            if (overrides.Length == 0 || (publishedVersion == poseVersion && publishedAlpha == alphaBits) ||
                (preparedVersion == poseVersion && preparedAlpha == alphaBits))
                return;
            for (int k = 0; k < overrides.Length; ++k)
            {
                int i = source[k];
                overrides[k] = new BoneOverride(bones[k], BoneSpace.Component,
                    Interpolate(previousPosition[i], previousRotation[i], position[i], rotation[i], alpha), 1);
            }
            preparedVersion = poseVersion;
            preparedAlpha = alphaBits;
        }

        // The interpolated bone pose and the placement, published only for what changed since the last publication.
        // The overrides go in one bulk call (one pose evaluation) after the placement, so that evaluation already sees
        // the new placement; a placement-only change re-evaluates the completed pose.
        public void Publish(float alpha, in Matrix4x4 placement)
        {
            uint alphaBits = BitConverter.SingleToUInt32Bits(alpha);
            bool placementChanged = !placementPublished || !T6Bits.Equal(placement, publishedPlacement);
            bool poseChanged = publishedVersion != poseVersion || (overrides.Length != 0 && publishedAlpha != alphaBits);
            if (placementChanged) { Component.SetWorldTransform(placement); publishedPlacement = placement; placementPublished = true; }
            bool evaluated = false;
            if (poseChanged)
            {
                if (preparedVersion != poseVersion || preparedAlpha != alphaBits)
                {
                    for (int k = 0; k < overrides.Length; ++k)
                    {
                        int i = source[k];
                        overrides[k] = new BoneOverride(bones[k], BoneSpace.Component,
                            Interpolate(previousPosition[i], previousRotation[i], position[i], rotation[i], alpha), 1);
                    }
                    preparedVersion = poseVersion;
                    preparedAlpha = alphaBits;
                }
                if (overrides.Length != 0) { Component.SetBoneOverrides(overrides); evaluated = true; ++BonePublications; }
                publishedVersion = poseVersion; publishedAlpha = alphaBits;
            }
            if (!evaluated && (placementChanged || poseChanged)) Component.AnimationInstance.EvaluatePose();
        }
    }
    sealed class Player(int generation)
    {
        public readonly int Generation = generation;
        public int DiagnosticSnapshotSequence, DiagnosticSnapshotTime, DiagnosticSamples, DiagnosticPayloadBytes;
        public string? DiagnosticPayloadSha256;
        public Vector3 Previous, Current;
        public Quaternion PreviousRotation, Rotation;
        public uint EntityFlags;
        public int EntityType;
        public ulong BoltRevision;
        /// <summary>The missile model headers whose names <see cref="Models"/> were last reconciled to (null: not yet).</summary>
        public uint[]? MissileHeaders;
        public bool BoltPoseReady;
        public bool CompletedPoseReady;
        public int CompletedPoseTime;
        public Matrix4x4 RenderedDObjRoot;
        public readonly List<Model> Models = [];
        public readonly uint[] HidePartBits = new uint[5];
        public bool HidePartBitsDirty = true;
        public bool Animated;
    }

    // The local pose a missile's animation tree gives its DObj (entity, incarnation, the DObj's models), null while it
    // has none: the client script world's (T6ClientScriptWorld.CentAnimLocals).
    internal Func<int, int, uint[], T6BoneSample[][]?>? MissileAnimation { get; set; }

    // Invoked when a visible missile (ET_MISSILE) has been evaluated and its bolt pose is ready for trail/ignition FX.
    internal Action<int, int, T6MissilePresentation.Entity, T6WeaponDef, Vector3, int>? OnMissileEvaluated { get; set; }

    // The entity's pose.constantSet (G-B7a: published to each model as custom primitive data): the client script world's
    // (T6ClientScriptWorld.FindCentityConstantSet); null while no cgame owner is mounted.
    internal Func<int, T6ClientShaderConstantSet?>? ShaderConstants { get; set; }

    /// <summary>The client ragdolls (T6ClientRagdoll.cs) and CG_CalcEntityRagdollPositions' trajectory test of an entity
    /// incarnation (T6ClientScriptWorld.HasRagdollTrajectory).</summary>
    internal T6ClientRagdolls? Ragdolls { get; set; }
    internal Func<int, int, bool>? RagdollTrajectory { get; set; }

    // A player or corpse whose position trajectory is a ragdoll one gets its ragdoll (CG_CreateRagdollObject, made lazily
    // every frame until it can be): the body model's physics then poses the DObj (Ragdoll_DoControllers), and the
    // DObj's other models (head, gear) follow the body's bones by name, as the merged retail DObj skeleton does.
    bool RagdollDrives(int slot, Player player)
    {
        if (Ragdolls is not { } ragdolls || player.EntityType is not (1 or 2) || player.Models.Count == 0) return false;
        if (ragdolls.Drives(slot, player.Generation)) return true;
        return RagdollTrajectory?.Invoke(slot, player.Generation) == true &&
            ragdolls.Request(slot, player.Generation, player.Models[0].Component) && ragdolls.Drives(slot, player.Generation);
    }

    ServerSnapshot? lerpReset;

    // The player / corpse / item / missile half of the CG_TransitionKillcam exit loop (t6mp 007d22a0): ResetEntity_Internal
    // (recovered 00498fa0) copies nextState.lerp over prevState and sets the pose from the next trajectory, so no entity
    // blends from its replayed pose into its live one. The presentation takes the snapshot after the admission that crossed
    // the boundary; the reset is applied when it does.
    internal void ResetEntityLerp(ServerSnapshot snapshot)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        lerpReset = snapshot ?? throw new ArgumentNullException(nameof(snapshot));
    }

    // ResetEntity_Internal (recovered 00498fa0): prevState = nextState.lerp for every retained missile.
    internal static void ResetMissileLerp(T6MissilePresentation missiles)
    {
        foreach (var entity in missiles.Entities.Values)
        {
            entity.Previous = entity.Current; entity.PreviousTime = entity.CurrentTime;
            entity.IgnitionPlayed = false; entity.TrailStarted = false; entity.TrailEffectId = 0;
        }
    }

    void ApplyLerpReset(ServerSnapshot? snapshot)
    {
        if (lerpReset is null || !ReferenceEquals(lerpReset, snapshot)) return;
        lerpReset = null;
        ResetMissileLerp(missiles);
        foreach (var player in players.Values)
        {
            player.Previous = player.Current; player.PreviousRotation = player.Rotation;
            foreach (var model in player.Models) model.ResetLerp();
        }
    }

    // The one diagnostic for a presented bone the component lacks, emitted when the pose layout is resolved.
    void ReportMissingBone(string model, string bone)
    {
        if (reported.Add(model + ":" + bone)) log($"Player mesh {model} lacks authoritative bone {bone}.");
    }

    float NamedDvarFloat(string name)
    {
        var dvars = (T6ContentPlugin.LiveSession ?? throw new InvalidOperationException("Player presentation requires its loaded T6 world.")).Client.ClientDvars;
        if (!namedDvars.TryGetValue(name, out var handle)) namedDvars.Add(name, handle = new(name));
        return handle.GetFloat(dvars);
    }

    /// <summary>
    /// Synchronises the entity states with the cgame pair (cg.snap, cg.nextSnap: T6ClientConnection.CgameSnapSource /
    /// CgameNextSnapSource). Each snapshot that became nextSnap is received once, in order (CG_SetNextSnap: prevState =
    /// the old nextState, nextState = its state); a snapshot the cgame transitioned through within one frame is received
    /// before it, and a held pair (snap == nextSnap: CG_TransitionSnapshot with no next snapshot yet) makes every entity's
    /// prevState its nextState.
    /// </summary>
    public void Snapshot(ServerSnapshot? snap, ServerSnapshot? next, IT6WeaponDefs? defs = null, T6PlayerState? predicted = null)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (defs is not null) weaponDefs = defs;
        if (predicted is not null) { predictedState = predicted; clientTime = predicted.CommandTime; }
        if (next is null) return;
        if (!ReferenceEquals(next, receivedSnapshot))
        {
            if (snap is not null && !ReferenceEquals(snap, next) && !ReferenceEquals(snap, receivedSnapshot))
                Receive(snap);
            Receive(next);
        }
        if (ReferenceEquals(snap, next) && !ReferenceEquals(heldSnapshot, next))
        {
            heldSnapshot = next;
            TransitionAll();
        }
    }

    void Receive(ServerSnapshot snapshot)
    {
        previousReceivedSnapshot = receivedSnapshot;
        receivedSnapshot = snapshot;
        try { SnapshotCore(snapshot); }
        finally { ApplyLerpReset(snapshot); }
    }

    // CG_TransitionSnapshot: prevState = nextState.lerp for every entity this presentation holds.
    void TransitionAll()
    {
        missiles.Transition();
        foreach (var player in players.Values)
        {
            if (player.Previous == player.Current && player.PreviousRotation == player.Rotation) continue;
            player.Previous = player.Current; player.PreviousRotation = player.Rotation;
            foreach (var model in player.Models) model.ResetLerp();
            player.BoltPoseReady = false;
            player.CompletedPoseReady = false;
        }
    }

    // The client-side animation of other players (Docs/T6ClientAnimation.md), created with the first derived record.
    T6DerivedPlayerPoses? derivedPoses;
    /// <summary>The comparison of derived against received poses of this presentation (compare mode); null before any derived record.</summary>
    internal T6DerivedPlayerPoses.Comparison? DerivedComparison => derivedPoses?.Compared;

    bool ResolveDerivedPoses(int slot, int generation, int modelCount, int time)
    {
        if (!wire.At(0).Derived) return wire.At(0).HasPoses;
        if (derivedPoses is null)
        {
            var session = T6ContentPlugin.LiveSession;
            if (session is null) return false;
            derivedPoses = new(session.Database, new T6PlayerPoseSampler(session.Database, session.Client.ClientEngine.Weapons), log);
            derivedPoses.Begin();
        }
        return derivedPoses.Resolve(slot, generation, wire, modelCount, time);
    }

    void SnapshotCore(ServerSnapshot? snapshot)
    {
        missiles.Snapshot(snapshot);
        if (snapshot is not null && snapshot.PlayerState.Length >= GL.playerState_s.clientNum + 4)
        {
            snapshotOtherFlags = BinaryPrimitives.ReadUInt32LittleEndian(snapshot.PlayerState.AsSpan(GL.playerState_s.otherFlags));
            snapshotClientNum = BinaryPrimitives.ReadInt32LittleEndian(snapshot.PlayerState.AsSpan(GL.playerState_s.clientNum));
        }
        if (snapshot is null || snapshot.ServerTime == snapshotTime ||
            !snapshot.Extensions.TryGetValue(T6ServerGame.PlayerPresentationExtension, out byte[]? data)) return;
        string? diagnosticPayloadSha256 = null;
        if (observeRenderedIdentity && RenderedDiagnosticTickSelected(out _) && data.Length <= 1048576)
            diagnosticPayloadSha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data)).ToLowerInvariant();
        snapshotTime = snapshot.ServerTime;
        using var input = new BinaryReader(new MemoryStream(data, writable: false));
        // A format this build does not read is ignored whole: the players keep their last-known poses.
        if (!wire.ReadPreamble(input))
        {
            if (wireVersionReported) return;
            wireVersionReported = true;
            log("T6 player presentation snapshot has an unsupported format version; presentation is not updated.");
            return;
        }
        int count = input.ReadInt32();
        if (count is < 0 or > T6GameMemory.MAX_GENTITIES) throw new InvalidDataException("Invalid player count.");
        seenSlots.Clear();
        var seen = seenSlots;
        derivedPoses?.Begin();
        for (int i = 0; i < count; ++i)
        {
            int slot = input.ReadInt32(), generation = input.ReadInt32();
            Vector3 origin = new(input.ReadSingle(), input.ReadSingle(), input.ReadSingle());
            Quaternion rotation = new(input.ReadSingle(), input.ReadSingle(), input.ReadSingle(), input.ReadSingle());
            _ = new Vector3(input.ReadSingle(), input.ReadSingle(), input.ReadSingle()); // authoritative trajectory delta
            uint entityFlags = input.ReadUInt32();
            int entityType = input.ReadInt32();
            if (entityType is < 1 or > 4) throw new InvalidDataException("Invalid presentation entity type.");
            Span<uint> incomingHideBits = stackalloc uint[5];
            for (int w = 0; w < 5; ++w) incomingHideBits[w] = input.ReadUInt32();
            int modelCount = input.ReadInt32();
            if (slot is < 0 or >= T6GameMemory.MAX_GENTITIES || !seen.Add(slot) || modelCount is < 0 or > 32)
                throw new InvalidDataException("Invalid player slot or model count.");
            // The model records are consumed here, before the player is touched: one whose table this client does not
            // hold (a late join, a lost definition, a new server epoch) skips the whole entity for this snapshot, which
            // leaves its player (if any) at the last-known pose until a snapshot carries the definition.
            bool modelsKnown = wire.ReadModels(input, modelCount);
            // A record without poses is animated here from the replicated animation numbers (T6DerivedPlayerPoses); one that
            // cannot be (a model the client does not hold) skips the entity like an unknown table does.
            if (modelsKnown && entityType != 4 && modelCount != 0 && !ResolveDerivedPoses(slot, generation, modelCount, snapshot.PresentationTime))
                modelsKnown = false;
            if (!modelsKnown && entityType != 4) continue;
            if (!players.TryGetValue(slot, out Player? player) || player.Generation != generation)
            {
                Remove(slot);
                player = new(generation) { Previous = origin, Current = origin, PreviousRotation = rotation, Rotation = rotation };
                players.Add(slot, player);
            }
            if (observeRenderedIdentity)
            { player.DiagnosticSnapshotSequence = snapshot.TransportSequence; player.DiagnosticSnapshotTime = snapshot.ServerTime;
                player.DiagnosticPayloadSha256 = diagnosticPayloadSha256; player.DiagnosticPayloadBytes = diagnosticPayloadSha256 is null ? 0 : data.Length; }
            player.Previous = player.Current; player.PreviousRotation = player.Rotation;
            player.Current = origin; player.Rotation = rotation;
            player.EntityFlags = entityFlags;
            int previousType = player.EntityType;
            player.EntityType = entityType;
            if (previousType != 0 && previousType != entityType)
            {
                var nextRole = T6EngineAnimationFeatures.RoleForEntityType(entityType);
                foreach (var existing in player.Models)
                {
                    if (existing.LodRole != nextRole)
                    {
                        T6EngineAnimationFeatures.ConfigureLod(existing.Component, nextRole);
                        existing.LodRole = nextRole;
                    }
                    if (previousType == 1 && entityType == 2)
                        T6EngineAnimationFeatures.TryBlendFromCurrentPose(existing.Component, 0.12f);
                }
            }
            player.BoltPoseReady = false;
            player.CompletedPoseReady = false;
            for (int w = 0; w < 5; ++w)
                if (player.HidePartBits[w] != incomingHideBits[w])
                {
                    player.HidePartBits[w] = incomingHideBits[w];
                    player.HidePartBitsDirty = true;
                }
            for (int m = 0; m < modelCount; ++m)
            {
                var staged = wire.At(m);
                string name = staged.Name;
                // CG_Missile chooses its client DObj, including retrieval pair.
                // Consume server payload without replacing that client-owned composition.
                if (entityType == 4) continue;
                player.MissileHeaders = null; // the snapshot path owns Models from here: the missile composition cache is stale
                if (m < player.Models.Count && player.Models[m].Name != name)
                {
                    player.BoltRevision = checked(player.BoltRevision + 1);
                    player.HidePartBitsDirty = true;
                    for (int n = player.Models.Count - 1; n >= m; --n)
                    { ReleaseObservedComponent(slot, player, n, "release-replacement"); player.Models.RemoveAt(n); }
                }
                if (m == player.Models.Count)
                {
                    player.BoltRevision = checked(player.BoltRevision + 1);
                    player.HidePartBitsDirty = true;
                    string identity = T6ContentPlugin.SkeletalIdentity(name, null);
                    if (!meshes.TryGetValue(identity, out var mesh))
                    {
                        bool loaded;
                        using (T6Profile.Scope(T6ProfileScopes.LoadSkeletalPlayer)) loaded = world.TryLoadSkeletalMesh(identity, out mesh);
                        if (!loaded || mesh is null)
                            throw new InvalidDataException($"Player model unavailable: {identity}");
                        meshes.Add(identity, mesh);
                    }
                    var component = world.AddSkeletalMeshComponent(mesh, Matrix4x4.CreateTranslation(origin));
                    component.Visible = ShouldDrawEntity(entityType, slot, entityFlags,
                        snapshotOtherFlags, snapshotClientNum, renderingThirdPerson);
                    var role = T6EngineAnimationFeatures.RoleForEntityType(entityType);
                    T6EngineAnimationFeatures.ConfigureLod(component, role);
                    player.Models.Add(new(name, component) { LodRole = role });
                }
                var model = player.Models[m];
                model.Parent = staged.Parent; model.IgnoreCollision = staged.IgnoreCollision;
                model.Receive(staged.Bones, staged.Positions.AsSpan(0, staged.Count), staged.Rotations.AsSpan(0, staged.Count),
                    reportMissing ??= ReportMissingBone);
            }
            for (int m = player.Models.Count - 1; entityType != 4 && m >= modelCount; --m)
            { player.BoltRevision = checked(player.BoltRevision + 1); player.HidePartBitsDirty = true; ReleaseObservedComponent(slot, player, m, "release-truncation"); player.Models.RemoveAt(m); }
            if (entityType != 4 && player.HidePartBitsDirty) ApplyHidePartBits(player);
        }
        if (input.BaseStream.Position != input.BaseStream.Length) throw new InvalidDataException("Trailing player snapshot bytes.");
        derivedPoses?.Release();
        staleSlots.Clear();
        foreach (int slot in players.Keys)
            if (!seen.Contains(slot)) staleSlots.Add(slot);
        foreach (int slot in staleSlots) Remove(slot);
    }

    static void ApplyHidePartBits(Player player)
    {
        player.HidePartBitsDirty = false;
        int flat = 0;
        foreach (var model in player.Models)
        {
            model.Component.BoneGeometry.ClearHiddenBones();
            int count = model.BoneNames.Length;
            for (int b = 0; b < count; ++b)
            {
                int global = flat + b;
                if ((uint)global < 160u && (player.HidePartBits[global >> 5] & (0x80000000u >> (global & 31))) != 0)
                    model.Component.BoneGeometry.SetBoneHidden(b, true);
            }
            flat += count;
        }
    }

    /// <summary>NOT RETAIL, diagnostics (T6ClientStateHash): every presented player's slot, generation and published pose as one
    /// word. Per-player words are summed, so the dictionary's order does not matter. Allocation free.</summary>
    internal ulong PoseStateHash()
    {
        ulong sum = 0;
        foreach (var (slot, player) in players)
        {
            ulong h = T6ClientStateHash.Mix(T6ClientStateHash.Mix(T6ClientStateHash.Mix(0, slot), player.Generation), player.EntityType);
            foreach (var model in player.Models) h = model.MixPose(h);
            sum += T6ClientStateHash.Mix(h, player.Models.Count);
        }
        return T6ClientStateHash.Mix(T6ClientStateHash.Mix(0, players.Count), sum);
    }

    readonly List<int> staleSlots = [];
    readonly List<Model> parallelModels = [];

    public void Render(int renderingThirdPerson = 0)
    {
        this.renderingThirdPerson = renderingThirdPerson;
        // cg.frameInterpolation and cg.time of this cgame frame (CG_DrawActiveFrame / CG_ProcessSnapshots): read, never
        // written, by the presentation.
        float alpha = CgameFrameInterpolation();
        clientTime = FrameTime();
        var cgame = T6ContentPlugin.LiveSession?.Client.ClientEngine.cgArray;
        if (cgame is not null) PublishRenderedPlayerPoses(cgame, alpha);
        // Precompute interpolated bone matrices across all remote player models in parallel (pure math, no engine calls).
        if (players.Count >= 4)
        {
            parallelModels.Clear();
            foreach (var (slot, player) in players)
            {
                if (player.EntityType == 4) continue;
                if (Ragdolls?.Drives(slot, player.Generation) == true) continue;
                foreach (var model in player.Models)
                    if (model.HasPose) parallelModels.Add(model);
            }
            if (parallelModels.Count >= 4)
                Parallel.For(0, parallelModels.Count, i => parallelModels[i].PrepareOverrides(alpha));
        }
        foreach (var (slot, player) in players) Evaluate(slot, player, alpha);
    }

    // CG_AddPacketEntity processes an entity (its pose and, in CG_Player / CG_Corpse / CG_Item / CG_Missile, its DObj)
    // before the client scripts of the frame run. Render does that work for every entity once per rendered frame; a
    // script that asks for a bolt on an entity admitted since then gets it evaluated here first, at the same
    // interpolation Render will use.
    internal void EnsureEvaluated(int entity)
    {
        if (disposed || !players.TryGetValue(entity, out var player) || player.BoltPoseReady || !CanEvaluate(player)) return;
        float alpha = CgameFrameInterpolation();
        clientTime = FrameTime();
        Evaluate(entity, player, alpha);
    }

    // What Evaluate needs outside a rendered frame: the loaded level, and for a missile its weapon definitions and the
    // predicted player state.
    bool CanEvaluate(Player player) => T6ContentPlugin.LiveSession != null &&
        (player.EntityType != 4 || weaponDefs != null && predictedState != null);

    void Evaluate(int slot, Player player, float alpha)
    {
        {
            player.BoltPoseReady = false;
            Vector3 location = Vector3.Lerp(player.Previous, player.Current, alpha);
            var session = T6ContentPlugin.LiveSession ?? throw new InvalidOperationException("Player presentation requires its loaded T6 world.");
            Matrix4x4 placement;
            bool drawn = true;
            T6MissilePresentation.Entity? evaluatedMissile = null;
            T6WeaponDef? evaluatedMissileDef = null;
            if (player.EntityType == 4)
            {
                if (!missiles.Entities.TryGetValue(slot, out var missile) || missile.Current.Generation != player.Generation)
                { foreach (var model in player.Models) model.Component.Visible = false; return; }
                // CG_Missile (t6mp 007a1450) returns before its DObj and draw code on a hidden frame (eFlags 0x20, before
                // the launch time): a DObj composed earlier stays, is not drawn, and still follows the entity's pose
                // (CG_CalcEntityLerpPositions runs for every packet entity), so a bolt on it resolves.
                drawn = T6MissilePresentation.Visible(missile.Current, clientTime);
                if (!drawn && player.Models.Count == 0) return;
                var defs = weaponDefs ?? throw new InvalidOperationException("Missile presentation requires loaded weapon definitions.");
                var def = defs.Def(T6MissilePresentation.ResolveWeapon(missile.Current, defs));
                evaluatedMissile = missile;
                evaluatedMissileDef = def;
                var clientDvars = session.Client.ClientDvars;
                if (drawn)
                {
                T6MissilePresentation.UpdateRetrievable(missile, def, clientTime);
                var ps = predictedState ?? throw new InvalidOperationException("Missile presentation requires the predicted player state.");
                uint worldModel2 = def.worldModel == 0 ? 0 : session.Database.Memory.U32(def.worldModel + 8);
                bool retrieveable = T6MissilePresentation.Retrieveable(missile, def, defs, ps, clientTime,
                    retrieveHintTime.GetInt(clientDvars), retrieveHintTimeStuck.GetInt(clientDvars), worldModel2 != 0);
                // Per frame and per missile: no LINQ, and the names (a string decode per header) only when the headers changed.
                uint[] headers = retrieveable
                    ? (worldModel2 != 0 ? (def.projectileModel != 0 ? [worldModel2, def.projectileModel] : [worldModel2]) : (def.projectileModel != 0 ? [def.projectileModel] : []))
                    : (def.projectileModel != 0 ? [def.projectileModel] : []);
                bool sameHeaders = player.MissileHeaders is { } lastHeaders && lastHeaders.AsSpan().SequenceEqual(headers) &&
                    player.Models.Count == headers.Length;
                string[]? names = null;
                if (!sameHeaders)
                {
                    names = new string[headers.Length];
                    for (int h = 0; h < headers.Length; ++h)
                        names[h] = session.Database.Memory.CString(session.Database.Memory.U32(headers[h]));
                }
                if (!sameHeaders && !ModelNamesEqual(player.Models, names!))
                {
                    missileSampler ??= new(session.Database, session.Client.ClientEngine.Weapons);
                    ReconcileMissileModels(player, names!);
                    var poses = T6MissileDObjPose.BindPoses(session.Database, missileSampler, headers);
                    for (int model = 0; model < poses.Length; ++model)
                        player.Models[model].ReceiveBoth(poses[model], reportMissing ??= ReportMissingBone);
                    player.Animated = false;
                }
                if (!sameHeaders) player.MissileHeaders = headers;
                // CG_Missile draws the DObj as DObjCalcAnim poses it: the tree's pose while one plays, the models'
                // own again once it is gone.
                var animated = MissileAnimation?.Invoke(slot, player.Generation, headers);
                if (animated != null || player.Animated)
                {
                    missileSampler ??= new(session.Database, session.Client.ClientEngine.Weapons);
                    var poses = T6MissileDObjPose.BindPoses(session.Database, missileSampler, headers, animated);
                    for (int model = 0; model < poses.Length; ++model)
                        player.Models[model].ReceiveBoth(poses[model], reportMissing ??= ReportMissingBone);
                    player.Animated = animated != null;
                }
                }
                var pose = missiles.WorldPose(missile, clientTime, FrameLerp(), gravityLookup ??= NamedDvarFloat,
                    def.guidedMissileType == 4);
                location = pose.Origin;
                T6View.AngleVectors(pose.Angles, out var forward, out var right, out var up);
                placement = new Matrix4x4(forward.X, forward.Y, forward.Z, 0, -right.X, -right.Y, -right.Z, 0,
                    up.X, up.Y, up.Z, 0, location.X, location.Y, location.Z, 1);
            }
            else
            {
                drawn = ShouldDrawEntity(player.EntityType, slot, player.EntityFlags,
                    snapshotOtherFlags, snapshotClientNum, renderingThirdPerson);
                placement = Matrix4x4.CreateFromQuaternion(Quaternion.Slerp(player.PreviousRotation, player.Rotation, alpha)) * Matrix4x4.CreateTranslation(location);
            }
            lighting ??= new T6LightGrid(session.Database, session.Map);
            explicitLights ??= new T6ExplicitLightResolver(world);
            var dvars = session.Client.ClientDvars;
            // CG_Player / CG_Corpse: stance12/20/32 and hero bit22; CG_Item / CG_Missile: +4Z without hero lighting.
            lightDvars.Sample(lighting, dvars, location + new Vector3(0, 0, LightingHeight(player.EntityFlags, player.EntityType)),
                UsesHeroLighting(player.EntityType) && lightDvars.HeroLighting(dvars));
            string? reflectionCubeIdentity = textureIdentities.Get(lighting.ReflectionCubeIdentity);
            bool ragdoll = player.EntityType != 4 && RagdollDrives(slot, player);
            bool allowFootPlacement = drawn && !ragdoll && player.EntityType == 1 && (player.EntityFlags & 8) == 0;
            for (int modelIndex = 0; modelIndex < player.Models.Count; ++modelIndex)
            {
                var model = player.Models[modelIndex];
                model.Component.Visible = drawn;
                if (modelIndex == 0)
                    T6EngineAnimationFeatures.SyncBipedFootPlacement(model.Component, allowFootPlacement,
                        ref model.FootPlacementActive, ref model.FootPlacementProbed, ref model.FootPlacementSettings);
                var leader = ragdoll && modelIndex != 0 ? player.Models[0].Component : null;
                if (!ReferenceEquals(model.Component.LeaderPoseComponent, leader)) model.Component.SetLeaderPoseComponent(leader);
                // A ragdoll poses the body from its simulation; the streamed pose and placement stop with it.
                if (!ragdoll) model.Publish(alpha, placement);
                T6ClientShaderConstantPublication.Publish(model.Component, ShaderConstants?.Invoke(slot));
                model.Lighting.Publish(model.Component, lighting.Texels, lighting.PrimaryLightVisibility,
                    reflectionCubeIdentity, lighting.SphericalHarmonics, lighting.SunDirection, lighting.SunRadiance,
                    explicitLights.Resolve(lighting.PrimaryLightIndex));
            }
            if (WeaponVisibility is not null && drawn && !ragdoll && player.EntityType == 1 && player.Models.Count != 0)
            {
                FeedWeaponVisibility(slot, player);
                FeedClipDrop(slot, player);
            }
            if (observeRenderedIdentity && player.DiagnosticSamples < 16 && player.EntityType == 1)
            {
                bool recorded = false;
                for (int modelOrdinal = 0; modelOrdinal < player.Models.Count; ++modelOrdinal)
                    recorded |= ObserveRenderedIdentity(slot, player, modelOrdinal, "evaluated");
                if (recorded) ++player.DiagnosticSamples;
            }
            player.RenderedDObjRoot = placement;
            player.CompletedPoseReady = true;
            player.CompletedPoseTime = clientTime;
            player.BoltPoseReady = player.Models.Count != 0 || (player.EntityType == 4 && drawn);
            if (evaluatedMissile is not null && evaluatedMissileDef is not null && drawn)
                OnMissileEvaluated?.Invoke(slot, player.Generation, evaluatedMissile, evaluatedMissileDef, location, clientTime);
            CompletedEntityPoses?.Publish(slot, player.Generation, player.EntityType, location, RootPose(player).Angles, clientTime);
        }
    }

    /// <summary>Retail wire: the lane that owns the clientinfo (T6RetailPlayerPresentation), fed the weapon visibility test of CG_UpdateWeaponVisibilityInternal 0046c020 for each drawn player.</summary>
    internal IT6RetailPlayerLane? WeaponVisibility { get; set; }
    /// <summary>refdef.vieworg of the frame (CG_IsWeaponVisible's second trace starts there).</summary>
    internal Func<Vector3>? WeaponViewOrigin { get; set; }
    /// <summary>CG_TraceCapsule of a point, contents 0x1001, the entity passed: start, end, entity number -> trace fraction.</summary>
    internal Func<Vector3, Vector3, int, float>? WeaponTrace { get; set; }

    // CG_UpdateWeaponVisibilityInternal (t6mp 0046c020): the weapon's attach tag matrix of the DObj as just posed (CG_DObjGetWorldBoneMatrix: the bone's world
    // translation and its first axis, the forward direction), the camera origin and the cgame trace go to the lane's ci->hideWeapon state.
    void FeedWeaponVisibility(int slot, Player player)
    {
        if (WeaponViewOrigin is not { } viewOrigin || WeaponTrace is not { } trace || WeaponVisibility is not { } lane) return;
        (Vector3, Vector3)? TagWorld(string tag)
        {
            if (!T6WeaponBoltPose.FindBone(player.Models.Select(model => model.BoneNames), tag, out int modelIndex, out int bone, out _)) return null;
            Matrix4x4 world = player.Models[modelIndex].Component.GetBoneTransform(bone, BoneSpace.World);
            return (world.Translation, new Vector3(world.M11, world.M12, world.M13));
        }
        lane.UpdateWeaponVisibility(slot, clientTime, TagWorld, viewOrigin(), (start, end) => trace(start, end, slot));
    }

    /// <summary>DynEntCl_CreateEntityModel for the clip CG_DropWeaponClip throws (the dynent owner of the cgame; null: none mounted, the note still clears its stamp).</summary>
    internal Action<T6RetailClipDrop>? WeaponClipDrop { get; set; }

    // CG_Player 0046aad0 (cg_players_mp.cpp:469) calls CG_DropWeaponClip with the DObj it just posed: the tag_clip matrix is the bone's world transform (its three axes
    // and translation, as CG_DObjGetWorldTagMatrix), the velocity CG_GetPlayerVelocity over the two snapshots the cgame interpolates between (g_speed is its clamp).
    void FeedClipDrop(int slot, Player player)
    {
        if (WeaponVisibility is not { } lane) return;
        (Vector3, Vector3, Vector3, Vector3)? TagMatrix(string tag)
        {
            if (!T6WeaponBoltPose.FindBone(player.Models.Select(model => model.BoneNames), tag, out int modelIndex, out int bone, out _)) return null;
            Matrix4x4 world = player.Models[modelIndex].Component.GetBoneTransform(bone, BoneSpace.World);
            return (world.Translation, new Vector3(world.M11, world.M12, world.M13), new Vector3(world.M21, world.M22, world.M23), new Vector3(world.M31, world.M32, world.M33));
        }
        Vector3 Velocity()
        {
            T6CgameLerp lerp = FrameLerp();
            return T6ClientDropWeaponClip.PlayerVelocity(player.Previous, player.Current, lerp.SnapTime, lerp.NextSnapTime, (int)NamedDvarFloat("g_speed"));
        }
        if (lane.DropWeaponClip(slot, FrameTime(), TagMatrix, Velocity) is { } drop)
            WeaponClipDrop?.Invoke(drop);
    }

    // centity_t.pose.origin / angles of a player, corpse, item or missile at the presentation's current interpolation:
    // the pose Render composes, for a reader that runs before it (the killcam entity camera, T6ClientKillcamCamera).
    internal (Vector3 Origin, Vector3 Angles)? EvaluateEntityPose(int slot)
    {
        if (disposed || !players.TryGetValue(slot, out var player)) return null;
        float alpha = CgameFrameInterpolation();
        if (player.EntityType == 4)
        {
            if (!missiles.Entities.TryGetValue(slot, out var missile) || missile.Current.Generation != player.Generation)
                return null;
            var session = T6ContentPlugin.LiveSession ?? throw new InvalidOperationException("Player presentation requires its loaded T6 world.");
            var defs = weaponDefs ?? throw new InvalidOperationException("Missile presentation requires loaded weapon definitions.");
            var def = defs.Def(T6MissilePresentation.ResolveWeapon(missile.Current, defs));
            var clientDvars = session.Client.ClientDvars;
            return missiles.WorldPose(missile, FrameTime(), FrameLerp(), gravityLookup ??= NamedDvarFloat,
                def.guidedMissileType == 4);
        }
        var transform = Matrix4x4.CreateFromQuaternion(Quaternion.Slerp(player.PreviousRotation, player.Rotation, alpha));
        Span<float> axis = stackalloc float[9] { transform.M11, transform.M12, transform.M13,
            transform.M21, transform.M22, transform.M23, transform.M31, transform.M32, transform.M33 };
        Span<float> angles = stackalloc float[3];
        T6.Content.Gsc.GscBuiltinsCommon.AxisToAngles(axis, angles);
        return (Vector3.Lerp(player.Previous, player.Current, alpha), new(angles[0], angles[1], angles[2]));
    }

    // CG_DObjGetWorldTagPos(pose, obj, tag).z - pose.origin.z on the DObj as it was last composed; null without the
    // DObj, the tag or a composed pose.
    internal float? EntityTagHeight(int slot, string tag)
    {
        if (disposed || !players.TryGetValue(slot, out var player) || player.Models.Count == 0 ||
            player.RenderedDObjRoot.M44 == 0) return null;
        if (!T6WeaponBoltPose.FindBone(player.Models.Select(model => model.BoneNames), tag, out int model, out int bone, out _))
            return null;
        return player.Models[model].Component.GetBoneTransform(bone, BoneSpace.World).Translation.Z -
            player.RenderedDObjRoot.Translation.Z;
    }

    internal bool TryGetEntityTagWorldPos(int slot, string tag, out Vector3 worldPos)
    {
        worldPos = Vector3.Zero;
        if (disposed || !players.TryGetValue(slot, out var player) || player.Models.Count == 0 ||
            player.RenderedDObjRoot.M44 == 0) return false;
        if (!T6WeaponBoltPose.FindBone(player.Models.Select(model => model.BoneNames), tag, out int model, out int bone, out _))
            return false;
        worldPos = player.Models[model].Component.GetBoneTransform(bone, BoneSpace.World).Translation;
        return true;
    }

    // The cgame pose resolver's owner of players, corpses, items and missiles (T6ClientCompletedEntityPoses): cent->pose
    // of an entity at the presentation's current interpolation. Retail has every packet entity's pose from
    // CG_CalcEntityLerpPositions before anything reads it; this presentation evaluates per rendered frame, so an
    // entity admitted or moved since then is evaluated here. Null when the presentation does not hold this incarnation
    // or cannot pose it (a missile it has not composed, a level being retired): the resolver interpolates then.
    internal T6ClientCompletedEntityPoses.Pose? CaptureEvaluatedEntityPose(int entity, int generation)
    {
        if (disposed || !players.TryGetValue(entity, out var player) || player.Generation != generation) return null;
        if (player.CompletedPoseReady) return RootPose(player);
        // Not drawn since the last snapshot: cent->pose alone (CG_CalcEntityLerpPositions), the placement Evaluate
        // composes, without the DObj, its lighting or its bones. A tag reader asks EnsureEvaluated for those.
        if (!CanEvaluate(player)) return null;
        return EvaluateEntityPose(entity) is { } pose ? new(pose.Origin, pose.Angles) : null;
    }

    static T6ClientCompletedEntityPoses.Pose RootPose(Player player)
    {
        var transform = player.RenderedDObjRoot;
        Span<float> axis = stackalloc float[9] { transform.M11, transform.M12, transform.M13,
            transform.M21, transform.M22, transform.M23, transform.M31, transform.M32, transform.M33 };
        Span<float> angles = stackalloc float[3];
        T6.Content.Gsc.GscBuiltinsCommon.AxisToAngles(axis, angles);
        return new(transform.Translation, new(angles[0], angles[1], angles[2]));
    }

    // Com_GetClientDObj for the player, corpse, item and missile entities this presentation owns. CG_Player / CG_Corpse /
    // CG_Item hold a DObj for the models of the admitted entity. CG_Missile (t6mp 007a1450) creates its DObj on the first
    // frame that passes its gates (not hidden, cg.time at or past the launch time) and returns before
    // CG_PreProcess_GetDObj on a later hidden frame, so that DObj stays. Render applies the same gates one step after
    // the client scripts of a frame run: a missile that Render has not composed yet is answered from those gates.
    internal bool HasDObj(int entity, int generation, bool predicted)
    {
        if (disposed || !players.TryGetValue(entity, out var player) || !predicted && player.Generation != generation) return false;
        if (player.Models.Count != 0) return true;
        if (player.EntityType != 4 || !missiles.Entities.TryGetValue(entity, out var missile) ||
            missile.Current.Generation != player.Generation) return false;
        var session = T6ContentPlugin.LiveSession ?? throw new InvalidOperationException("Player presentation requires its loaded T6 world.");
        int time = session.Client.ClientEngine.cgArray?.time ?? throw new InvalidOperationException("Missile DObj query requires the cgame clock.");
        if (!T6MissilePresentation.Visible(missile.Current, time)) return false;
        var defs = weaponDefs ?? throw new InvalidOperationException("Missile presentation requires loaded weapon definitions.");
        var def = defs.Def(T6MissilePresentation.ResolveWeapon(missile.Current, defs));
        // The base model is worldModel[2] when IsWeaponRetrieveable holds (which requires it) and projectileModel
        // otherwise, so only a weapon without a projectile model depends on the retrieval state of this frame.
        if (def.projectileModel != 0) return true;
        T6MissilePresentation.UpdateRetrievable(missile, def, time);
        var ps = predictedState ?? throw new InvalidOperationException("Missile presentation requires the predicted player state.");
        uint worldModel2 = def.worldModel == 0 ? 0 : session.Database.Memory.U32(def.worldModel + 8);
        var clientDvars = session.Client.ClientDvars;
        return T6MissilePresentation.Retrieveable(missile, def, defs, ps, time,
            retrieveHintTime.GetInt(clientDvars), retrieveHintTimeStuck.GetInt(clientDvars), worldModel2 != 0);
    }

    // DObj.models of the DObj HasDObj answers for, in DObj order; null without one. A missile Render has not composed
    // yet takes CG_Missile's own choice (the weapon's worldModel[2] ahead of projectileModel while it is retrievable).
    internal uint[]? DObjModels(int entity, int generation, bool predicted)
    {
        if (!HasDObj(entity, generation, predicted)) return null;
        var player = players[entity];
        var session = T6ContentPlugin.LiveSession ?? throw new InvalidOperationException("Player presentation requires its loaded T6 world.");
        if (player.Models.Count != 0)
            return player.Models.Select(model => session.Database.Find(T6.Content.Loader.XAssetType.XModel, model.Name)?.Header
                ?? throw new InvalidDataException($"Presented model '{model.Name}' has no XModel asset.")).ToArray();
        var missile = missiles.Entities[entity];
        int time = session.Client.ClientEngine.cgArray!.time;
        var defs = weaponDefs!;
        var def = defs.Def(T6MissilePresentation.ResolveWeapon(missile.Current, defs));
        T6MissilePresentation.UpdateRetrievable(missile, def, time);
        uint worldModel2 = def.worldModel == 0 ? 0 : session.Database.Memory.U32(def.worldModel + 8);
        var clientDvars = session.Client.ClientDvars;
        bool retrieveable = T6MissilePresentation.Retrieveable(missile, def, defs, predictedState!, time,
            retrieveHintTime.GetInt(clientDvars), retrieveHintTimeStuck.GetInt(clientDvars), worldModel2 != 0);
        uint[] headers = retrieveable ? [worldModel2, def.projectileModel] : [def.projectileModel];
        return headers.Where(header => header != 0).ToArray();
    }

    // The client DObj of a player or corpse for DObjTraceline (CG_PointTraceToEntity's hit-location arm): its models, their
    // composition as the snapshot carries it and the world matrices of every bone of every model in XModel bone order, as
    // the evaluated components hold them (the pose the bolts read: CG_Player / CG_Corpse posed the entity this frame).
    // Null without a DObj; a model bone the evaluated mesh lacks is a data error.
    internal T6ClientDObjDispatch.CharacterDObj? CharacterDObj(int entity, int generation, bool predicted)
    {
        if (!HasDObj(entity, generation, predicted)) return null;
        var player = players[entity];
        if (player.EntityType is not (1 or 2) || player.Models.Count == 0) return null;
        EnsureEvaluated(entity);
        if (!player.BoltPoseReady) return null;
        var session = T6ContentPlugin.LiveSession ?? throw new InvalidOperationException("Player presentation requires its loaded T6 world.");
        characterSampler ??= new(session.Database, session.Client.ClientEngine.Weapons);
        var headers = new uint[player.Models.Count];
        var parents = new byte[player.Models.Count];
        uint ignore = 0;
        var skeleton = new List<T6DObjAnimMat>();
        for (int m = 0; m < headers.Length; ++m)
        {
            var model = player.Models[m];
            headers[m] = session.Database.Find(T6.Content.Loader.XAssetType.XModel, model.Name)?.Header
                ?? throw new InvalidDataException($"Presented model '{model.Name}' has no XModel asset.");
            parents[m] = model.Parent;
            if (model.IgnoreCollision) ignore |= 1u << m;
            var sourceBones = characterSampler.Model(headers[m]).Bones;
            if (model.CharacterBoneMap is null || model.CharacterBoneMapHeader != headers[m] ||
                model.CharacterBoneMap.Length != sourceBones.Count)
            {
                var map = new int[sourceBones.Count];
                for (int b = 0; b < sourceBones.Count; ++b)
                {
                    int index = model.Component.FindBoneIndex(sourceBones[b].Name);
                    if (index < 0) throw new InvalidDataException($"Presented model '{model.Name}' lacks its XModel bone '{sourceBones[b].Name}'.");
                    map[b] = index;
                }
                model.CharacterBoneMap = map;
                model.CharacterBoneMapHeader = headers[m];
            }
            int meshBoneCount = model.Component.SkeletalMesh.BoneCount;
            Matrix4x4[] rented = ArrayPool<Matrix4x4>.Shared.Rent(meshBoneCount);
            try
            {
                T6EngineAnimationFeatures.ReadWorldPose(model.Component, rented.AsSpan(0, meshBoneCount));
                int[] boneMap = model.CharacterBoneMap;
                for (int b = 0; b < boneMap.Length; ++b)
                {
                    Matrix4x4 world = rented[boneMap[b]];
                    Quaternion rotation = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(world));
                    skeleton.Add(new T6DObjAnimMat(rotation, world.Translation, 2.0f /
                        (rotation.X * rotation.X + rotation.Y * rotation.Y + rotation.Z * rotation.Z + rotation.W * rotation.W)));
                }
            }
            finally { ArrayPool<Matrix4x4>.Shared.Return(rented); }
        }
        return new(headers, parents, ignore, skeleton.ToArray());
    }
    T6PlayerPoseSampler? characterSampler;

    internal T6WeaponBoltPose.Result CaptureWeaponBolt(int entity, int generation, string tag, Vector3 offset,
        out T6WeaponBoltPose.Binding binding, out T6FxEvaluation.Orientation orientation)
    {
        binding = default; orientation = default;
        if (disposed || !players.TryGetValue(entity, out var player) || player.Generation != generation ||
            !player.BoltPoseReady || (player.EntityFlags & 0x22) == 0x22) return T6WeaponBoltPose.Result.Unavailable;
        T6WeaponBoltPose.ValidateComposition(player.Models.Select(model => model.BoneNames));
        bool found = T6WeaponBoltPose.FindBone(player.Models.Select(model => model.BoneNames), tag, out int model, out int bone, out int flat);
        // The player object prevents an old binding from becoming valid again
        // when a slot is removed and later admitted with a repeated generation.
        binding = new(player, player.BoltRevision, entity, generation, model, bone, flat, offset);
        if (!ResolveWeaponBolt(binding, out orientation)) return T6WeaponBoltPose.Result.Unavailable;
        return found ? T6WeaponBoltPose.Result.Bone : T6WeaponBoltPose.Result.MissingBone;
    }

    internal bool ResolveWeaponBolt(in T6WeaponBoltPose.Binding binding, out T6FxEvaluation.Orientation orientation)
    {
        orientation = default;
        if (disposed || !players.TryGetValue(binding.Entity, out var player) || !player.BoltPoseReady ||
            !binding.Matches(player, player.BoltRevision, binding.Entity, player.Generation) ||
            (player.EntityFlags & 0x22) == 0x22) return false;
        Matrix4x4 boneWorld;
        if (binding.DObjBone == 0x1ff) boneWorld = player.RenderedDObjRoot;
        else
        {
            if ((uint)binding.Model >= player.Models.Count ||
                (uint)binding.ModelBone >= player.Models[binding.Model].BoneNames.Length) return false;
            boneWorld = player.Models[binding.Model].Component.GetBoneTransform(binding.ModelBone, BoneSpace.World);
        }
        orientation = T6WeaponBoltPose.Compose(boneWorld, binding.Offset);
        return true;
    }
    internal T6WeaponFxEmitter.CapturedBolt CaptureFxBolt(int localClient, int entity, int generation, string tag,
        bool requireExactTag = false)
    {
        if (localClient != 0) throw new InvalidOperationException("World presentation owns local client zero only.");
        var result = CaptureWeaponBolt(entity, generation, tag, Vector3.Zero, out var binding, out _);
        if (requireExactTag && result != T6WeaponBoltPose.Result.Bone) return default;
        return result == T6WeaponBoltPose.Result.Unavailable ? default : new(true, binding.DObjBone,
            (int)(players[entity].EntityFlags >> 1 & 1), binding);
    }
    internal T6WeaponFxEmitter.CapturedBolt CaptureLocalFxBolt(int localClient, int entity, string tag,
        bool requireExactTag = false)
    {
        // PlayerState event owner generation0 is independent of the real local
        // world's snapshot model lifetime. Capture that actual DObj identity;
        // the runtime resolver still checks its exact revision/generation.
        if (localClient != 0 || !players.TryGetValue(entity, out var player)) return default;
        return CaptureFxBolt(localClient, entity, player.Generation, tag, requireExactTag);
    }
    internal T6FxBoltLifecycle.Sample ResolveFxBolt(T6FxBoltLifecycle.Binding binding, int time)
    {
        if (binding.OwnerIdentity is not T6WeaponBoltPose.Binding captured || !players.TryGetValue(captured.Entity, out var player)) return default;
        if (!ResolveWeaponBolt(captured with { DObjBone = binding.Bolt.Bone, Offset = Vector3.Zero }, out var pose)) return default;
        return new(true, (int)(player.EntityFlags >> 1 & 1), T6WeaponBoltPose.BoneFrame(pose));
    }
    internal void PublishRenderedPlayerPoses(LuiCodCgame cgame, float alpha)
    {
        publishedCgame = cgame;
        // Share the exact interpolation used by Render's model placement.
        foreach (var entity in cgame.clientEntities) entity.poseOriginValid = false;
        foreach (var (slot, player) in players)
            if (player.EntityType is 1 or 2)
                cgame.PublishRenderedEntityPose(slot, Vector3.Lerp(player.Previous, player.Current, alpha));
        if (predictedState is { } local)
            cgame.PublishRenderedEntityPose(local.ClientNum, local.Origin);
    }
    internal static float LightingHeight(uint flags, int entityType = 1) => entityType is 3 or 4 ? 4 : (flags & 8) != 0 ? 12 : (flags & 4) != 0 ? 20 : 32;
    internal static bool UsesHeroLighting(int entityType) => entityType is 1 or 2;

    // CG_Player (t6mp 0060bc90 / server 0046aad0) and CG_Corpse (0046b260):
    // - ET_PLAYER (1): eFlags 0x20 (EF_NODRAW) or 0x40000 skips R_AddDObjToScene; when
    //   (nextSnap->ps.otherFlags & 6) != 0 && es->number == nextSnap->ps.clientNum &&
    //   cg->renderingThirdPerson == TP_OFF (0), the viewed player's third-person DObj is hidden
    //   (first-person killcam and follow spectating), while entity/lerp killcam (TP_FOR_MODEL = 1) draws it.
    // - ET_PLAYER_CORPSE (2): eFlags 0x20 (EF_NODRAW) skips R_AddDObjToScene.
    internal static bool ShouldDrawEntity(int entityType, int slot, uint entityFlags,
        uint snapshotOtherFlags, int snapshotClientNum, int renderingThirdPerson)
    {
        if (entityType == 1)
        {
            if ((entityFlags & 0x20u) != 0 || (entityFlags & 0x40000u) != 0)
                return false;
            if ((snapshotOtherFlags & 6u) != 0 && slot == snapshotClientNum && renderingThirdPerson == 0)
                return false;
        }
        else if (entityType == 2 && (entityFlags & 0x20u) != 0)
            return false;
        return true;
    }

    static bool ModelNamesEqual(List<Model> models, string[] names)
    {
        if (models.Count != names.Length) return false;
        for (int i = 0; i < names.Length; ++i)
            if (models[i].Name != names[i]) return false;
        return true;
    }

    void ReconcileMissileModels(Player player, string[] names)
    {
        bool mutated = false;
        for (int index = 0; index < names.Length; ++index)
        {
            if (index < player.Models.Count && player.Models[index].Name == names[index]) continue;
            mutated = true;
            for (int last = player.Models.Count - 1; last >= index; --last)
            { player.Models[last].Component.Dispose(); player.Models.RemoveAt(last); }
            string identity = T6ContentPlugin.SkeletalIdentity(names[index], null);
            if (!meshes.TryGetValue(identity, out var mesh))
            {
                bool loaded;
                using (T6Profile.Scope(T6ProfileScopes.LoadSkeletalMissile)) loaded = world.TryLoadSkeletalMesh(identity, out mesh);
                if (!loaded || mesh is null) throw new InvalidDataException($"Missile model unavailable: {identity}");
                meshes.Add(identity, mesh);
            }
            // CG_PreProcess_GetDObj creates the selected model in its authored bind pose.
            var missileComponent = world.AddSkeletalMeshComponent(mesh, Matrix4x4.Identity);
            T6EngineAnimationFeatures.ConfigureLod(missileComponent, T6AnimationLodRole.ItemOrMissile);
            player.Models.Add(new(names[index], missileComponent) { LodRole = T6AnimationLodRole.ItemOrMissile });
        }
        for (int last = player.Models.Count - 1; last >= names.Length; --last)
        { mutated = true; player.Models[last].Component.Dispose(); player.Models.RemoveAt(last); }
        if (mutated) player.BoltRevision = checked(player.BoltRevision + 1);
    }

    [HudSuite("remote-player-bone-publication")]
    static void BonePublication(T6HudRig rig)
    {
        // The publication math is the retail interpolation of the previous and current authoritative samples, bit for bit.
        var random = new Random(1337);
        float Next() => (float)(random.NextDouble() * 2 - 1);
        int mismatches = 0;
        for (int sample = 0; sample < 2000; ++sample)
        {
            Vector3 p0 = new(Next() * 100, Next() * 100, Next() * 100), p1 = new(Next() * 100, Next() * 100, Next() * 100);
            Quaternion q0 = Quaternion.Normalize(new(Next(), Next(), Next(), Next() + 2)), q1 = Quaternion.Normalize(new(Next(), Next(), Next(), Next() + 2));
            float alpha = sample % 5 == 0 ? 0 : sample % 7 == 0 ? 1 : (float)random.NextDouble();
            var expected = Matrix4x4.CreateFromQuaternion(Quaternion.Slerp(q0, q1, alpha)) * Matrix4x4.CreateTranslation(Vector3.Lerp(p0, p1, alpha));
            if (!T6Bits.Equal(expected, Model.Interpolate(p0, q0, p1, q1, alpha))) ++mismatches;
        }
        rig.CheckEqual(mismatches, 0, "presented bone interpolation is the previous formula bit for bit");
        var a = Matrix4x4.CreateTranslation(1, 2, 3);
        var b = a; b.M41 = BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(1f) + 1);
        rig.Check(T6Bits.Equal(a, a) && !T6Bits.Equal(a, b) && !T6Bits.Equal(0f, -0f) && !T6Bits.Equal(float.NaN, 1f),
            "bit equality distinguishes the last mantissa bit and the sign of zero");
        var registry = new T6.Content.LuiCod.Dvars();
        var handle = new T6DvarHandle("r_lightGridIntensity");
        var first = handle.Resolve(registry);
        rig.Check(ReferenceEquals(first, handle.Resolve(registry)) && ReferenceEquals(first, registry.Dvar_FindVar("r_lightGridIntensity")),
            "a resolved dvar handle is the registry's dvar, not a copy");
        var replacement = new T6.Content.LuiCod.Dvars();
        rig.Check(ReferenceEquals(handle.Resolve(replacement), replacement.Dvar_FindVar("r_lightGridIntensity")),
            "a handle follows a replaced registry");
        // CG_Player (0046aad0) / CG_Corpse (0046b260) third-person visibility gate:
        rig.Check(!ShouldDrawEntity(1, 3, 0u, 2u, 3, 0), "first-person killcam/follow hides followed player third-person mesh");
        rig.Check(!ShouldDrawEntity(1, 3, 0u, 4u, 3, 0), "first-person live player hides own third-person mesh");
        rig.Check(ShouldDrawEntity(1, 3, 0u, 2u, 3, 1), "entity/lerp killcam (TP_FOR_MODEL) shows followed player third-person mesh");
        rig.Check(ShouldDrawEntity(1, 4, 0u, 2u, 3, 0), "first-person killcam keeps other players visible");
        rig.Check(ShouldDrawEntity(1, 3, 0u, 0u, 3, 0), "without otherFlags & 6 the player mesh is not hidden");
        rig.Check(!ShouldDrawEntity(1, 4, 0x20u, 0u, 3, 0), "EF_NODRAW (0x20) hides player mesh");
        rig.Check(!ShouldDrawEntity(1, 4, 0x40000u, 0u, 3, 0), "eFlags 0x40000 hides player mesh");
        rig.Check(!ShouldDrawEntity(2, 20, 0x20u, 2u, 3, 0), "EF_NODRAW (0x20) hides corpse mesh");
        rig.Check(ShouldDrawEntity(2, 20, 0u, 2u, 3, 0), "visible corpse stays drawn during killcam");
    }

    [HudSuite("player-presentation")]
    internal static void CheckSnapshotPacket(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var expected = new[]
        {
            (Slot: 1, Origin: new Vector3(17, -31, 103), Velocity: new Vector3(7, 8, 9), Flags: 4u, Type: 1, Height: 20f, Hero: true),
            (Slot: 2, Origin: new Vector3(-41, 53, 107), Velocity: new Vector3(-11, 12, -13), Flags: 12u, Type: 1, Height: 12f, Hero: true),
            (Slot: 3, Origin: new Vector3(3, 5, 7), Velocity: new Vector3(17, 19, 23), Flags: 8u, Type: 2, Height: 12f, Hero: true),
            (Slot: 4, Origin: new Vector3(11, 13, 17), Velocity: new Vector3(29, 31, 37), Flags: 12u, Type: 3, Height: 4f, Hero: false),
            (Slot: 5, Origin: new Vector3(19, 23, 29), Velocity: new Vector3(41, 43, 47), Flags: 8u, Type: 4, Height: 4f, Hero: false)
        };
        rig.ConnectPlayer(0, 1);
        foreach (var entity in expected)
        {
            rig.ConnectPlayer(entity.Slot, 2);
            uint ent = T6GameMemory.Ent(entity.Slot);
            rig.Game.mem.U32(ent + GE.s_eFlags) = entity.Flags;
            rig.Game.mem.I16(ent + GE.s_eType) = (short)entity.Type;
            for (int axis = 0; axis < 3; ++axis)
            {
                rig.Game.mem.F32(ent + GE.r_currentOrigin + (uint)(axis * 4)) = entity.Origin[axis];
                rig.Game.mem.F32(ent + GE.s_pos + GL.trajectory_t.trDelta + (uint)(axis * 4)) = entity.Velocity[axis];
            }
        }
        var snapshot = new ServerSnapshot
        {
            ServerTime = 50, PlayerState = [], MatchState = [], ClientStates = [],
            Extensions = new Dictionary<string, byte[]> { [T6ServerGame.PlayerPresentationExtension] = rig.Game.BuildPlayerPresentation(0) }
        };
        // No model is attached: both real receivers can decode the authoritative packet without a native renderer.
        using var presentation = new T6RemotePlayerPresentation(null!, _ => { });
        presentation.Snapshot(snapshot, snapshot);
        rig.Check(presentation.players.Count == 5 && !presentation.players.ContainsKey(0), "v6 local player excluded from remote models");
        foreach (var entity in expected)
        {
            var player = presentation.players[entity.Slot];
            rig.Check(player.Current == entity.Origin, "v6 remote origin " + entity.Slot);
            rig.Check(player.EntityFlags == entity.Flags && player.EntityType == entity.Type &&
                LightingHeight(player.EntityFlags, player.EntityType) == entity.Height && UsesHeroLighting(player.EntityType) == entity.Hero,
                "v6 authoritative remote stance lighting " + entity.Slot);
        }
        T6ListenServer.CheckPresentationPacket(rig, snapshot,
            expected.Select(entity => (entity.Slot, entity.Origin, entity.Velocity)).ToArray());
        var cgame = new LuiCodCgame();
        var predicted = new T6PlayerState { ClientNum = 0, Origin = new(83, -71, 19) };
        foreach (var entity in expected)
            for (int axis = 0; axis < 3; ++axis)
                rig.Game.mem.F32(T6GameMemory.Ent(entity.Slot) + GE.r_currentOrigin + (uint)(axis * 4)) =
                    entity.Origin[axis] + new Vector3(20, -40, 60)[axis];
        var nextSnapshot = new ServerSnapshot { ServerTime = 100, PlayerState = [], MatchState = [], ClientStates = [],
            Extensions = new Dictionary<string, byte[]> { [T6ServerGame.PlayerPresentationExtension] = rig.Game.BuildPlayerPresentation(0) } };
        presentation.Snapshot(snapshot, nextSnapshot, predicted: predicted);
        presentation.PublishRenderedPlayerPoses(cgame, .5f);
        foreach (var entity in expected.Where(entity => entity.Type is 1 or 2))
            rig.Check(cgame.clientEntities[entity.Slot].poseOriginValid &&
                cgame.clientEntities[entity.Slot].poseOrigin == entity.Origin + new Vector3(10, -20, 30),
                "compass uses actual rendered remote interpolation " + entity.Slot);
        rig.Check(cgame.clientEntities[0].poseOriginValid && cgame.clientEntities[0].poseOrigin == predicted.Origin,
            "compass local pose shares the render owner's predicted actor origin");
        rig.Check(!cgame.clientEntities[4].poseOriginValid && !cgame.clientEntities[5].poseOriginValid,
            "item and missile slots cannot populate player death poses");
        presentation.Remove(1);
        rig.Check(!cgame.clientEntities[1].poseOriginValid, "removed rendered entity invalidates its cgame pose");
        presentation.Dispose();
        rig.Check(cgame.clientEntities.All(entity => !entity.poseOriginValid), "presentation retirement clears all its rendered death poses");
    }

    // Observational only: this maps a received useCount generation to its actual component object.
    // It never asserts native liveness, issued draws, completed fences or visible pixels.
    bool RenderedDiagnosticTickSelected(out SimulationTickContext tick)
    {
        tick = default;
        if (!diagnosticWindowConfigured)
        {
            diagnosticWindowConfigured = true;
            diagnosticWindowValid = ulong.TryParse(Environment.GetEnvironmentVariable("FERRITE_RENDERED_SOURCE_SAMPLE_FIRST_TICK"), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out diagnosticFirstTick) &&
                ulong.TryParse(Environment.GetEnvironmentVariable("FERRITE_RENDERED_SOURCE_SAMPLE_LAST_TICK"), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out diagnosticLastTick) &&
                diagnosticLastTick >= diagnosticFirstTick && diagnosticLastTick - diagnosticFirstTick < 256;
        }
        if (!diagnosticWindowValid) return false;
        try
        {
            if (world.TryGetTickContext(out tick) != SimulationTickStatus.Success || tick.SchemaVersion != 1 || tick.WorldGeneration == 0 ||
                tick.EngineTickIndex < diagnosticFirstTick || tick.EngineTickIndex > diagnosticLastTick) return false;
        }
        catch (InvalidOperationException) { return false; }
        return true;
    }

    bool renderedIdentityFaulted;
    bool ObserveRenderedIdentity(int slot, Player player, int modelOrdinal, string lifecycle)
    {
        if (!observeRenderedIdentity || renderedIdentityFaulted) return false;
        try { return ObserveRenderedIdentityCore(slot, player, modelOrdinal, lifecycle); }
        catch (Exception)
        {
            renderedIdentityFaulted = true;
            // Diagnostics cannot interrupt real pose publication or the original Dispose.
            // A missing failure row cannot supply the required positive evidence.
            try { log($"bot-render-map schema=1 captureSession={renderedIdentityCaptureSession} result=unqualified diagnosticFault=True"); }
            catch { }
            return false;
        }
    }

    bool ObserveRenderedIdentityCore(int slot, Player player, int modelOrdinal, string lifecycle)
    {
        if (!RenderedDiagnosticTickSelected(out var tick)) return false;
        if (observedRenderedSlots is null)
        {
            string selection = Environment.GetEnvironmentVariable("T6_RENDERED_DIAGNOSTIC_SLOTS") ?? "";
            if (selection.Length > 64) { observedRenderedSlots = []; return false; }
            var selected = new List<int>(8);
            foreach (string field in selection.Split(','))
            {
                if (!int.TryParse(field, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int value) ||
                    value < 0 || value >= T6GameMemory.MAX_GENTITIES || selected.Contains(value) || selected.Count == 8)
                { selected.Clear(); break; }
                selected.Add(value);
            }
            observedRenderedSlots = selected.ToArray();
            renderedIdentityCaptureSession = Environment.GetEnvironmentVariable("FERRITE_SHUTDOWN_SESSION_ID") ?? "unavailable";
        }
        if (Array.IndexOf(observedRenderedSlots, slot) < 0 || renderedIdentityOverflow) return false;
        if (renderedIdentityRows == 4096)
        {
            renderedIdentityOverflow = true;
            log($"bot-render-map schema=1 captureSession={renderedIdentityCaptureSession} overflow=True qualified=False");
            return false;
        }
        ++renderedIdentityRows;
        string nativeIdentity = FormattableString.Invariant($"engineTick={tick.EngineTickIndex} worldGeneration={tick.WorldGeneration} worldTick={tick.WorldTickIndex} sampleFirstTick={diagnosticFirstTick} sampleLastTick={diagnosticLastTick}");
        bool available = player.Models[modelOrdinal].Component.TryGetDiagnosticIdentity(out var identity);
        string componentIdentity = available
            ? FormattableString.Invariant($"issuedComponentToken={identity.IssuedComponentToken} engineSession={identity.EngineSession} tokenWorldGeneration={identity.WorldGeneration} nativeComponentIdentity={identity.ComponentIdentity} nativeOwnerActor={identity.OwnerGameObject} nativeEntity={identity.EntityId} nativeLodIncarnation={identity.LodInstanceGeneration} nativeGeometryRevision={identity.GeometryRevision} nativeEngineTick={identity.EngineTickIndex} nativeWorldTick={identity.WorldTickIndex} nativeSubstep={identity.SubstepIndex} nativePhase={identity.Phase} nativeOwnerContextAuthenticated={identity.NativeOwnerContextAuthenticated}")
            : "issuedComponentToken=unavailable engineSession=unavailable tokenWorldGeneration=unavailable";
        log(FormattableString.Invariant($"bot-render-map schema=1 ordinal={renderedIdentityRows} captureSession={renderedIdentityCaptureSession} {nativeIdentity} slot={slot} presentationUseCount={player.Generation} snapshotSequence={player.DiagnosticSnapshotSequence} snapshotServerTime={player.DiagnosticSnapshotTime} payloadSha256={player.DiagnosticPayloadSha256 ?? "unavailable"} payloadBytes={player.DiagnosticPayloadBytes} modelOrdinal={modelOrdinal} lifecycle={lifecycle} identityAvailable={available} {componentIdentity} nativeValidity=unproven renderedMutation=unproven"));
        return true;
    }

    void ReleaseObservedComponent(int slot, Player player, int ordinal, string lifecycle)
    {
        bool selected = observeRenderedIdentity && ObserveRenderedIdentity(slot, player, ordinal, lifecycle);
        var component = player.Models[ordinal].Component;
        var before = selected ? T6RenderedIdentityAcceptance.BeforeRelease(component, lifecycle, log) : default;
        component.Dispose(); // Exactly the original production retirement, never a test-induced player release.
        if (selected) T6RenderedIdentityAcceptance.AfterRelease(component, before, lifecycle, log);
    }

    void Remove(int slot)
    {
        if (!players.Remove(slot, out var player)) return;
        Ragdolls?.Release(slot);
        if (publishedCgame is { } cgame && (uint)slot < cgame.clientEntities.Length)
            cgame.clientEntities[slot].poseOriginValid = false;
        for (int modelOrdinal = 0; modelOrdinal < player.Models.Count; ++modelOrdinal)
        {
            ReleaseObservedComponent(slot, player, modelOrdinal, "release-player");
        }
    }
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        foreach (int slot in players.Keys.ToArray()) Remove(slot);
        foreach (var mesh in meshes.Values) mesh.Dispose();
        meshes.Clear();
        if (publishedCgame is { } cgame && predictedState is { } local && (uint)local.ClientNum < cgame.clientEntities.Length)
            cgame.clientEntities[local.ClientNum].poseOriginValid = false;
        publishedCgame = null;
    }
}

// ===== Snapshot transport of the "t6.player-models" extension (project-specific; not retail netcode) =====
// The extension is this project's own channel inside ServerSnapshot.Extensions, carried by the in-process loopback transport
// (reliable, ordered, one writer call per recipient and snapshot). It is not part of the retail snapshot wire format.
//
// Layout (little-endian BinaryWriter primitives):
//   int32 version (7)   int32 epoch   int32 definitionCount
//   definitionCount x { int32 modelId, string modelName, int32 boneCount, boneCount x string boneName }
//   int32 playerCount
//   playerCount x { int32 slot, int32 useCount, 3f origin, 4f rotation, 3f velocity, u32 eFlags, int32 eType,
//                   int32 modelCount, modelCount x { int32 modelId, int32 boneCount, boneCount x (3f translation, 4f rotation) } }
// A model's pose is in table (bone index) order, so bone names are never sent with a pose and a pose record is
// self-delimiting: it can be skipped without its table.
//
// Why this scheme: the model name and bone names are constant for a model, the poses change every snapshot. The writer keeps
// per-recipient state (the ids it has defined for that recipient, keyed by client slot, the archive's client generation and the
// transport object, so a reconnecting or replaced client starts again). A definition goes out
//   - the first time the recipient sees the model,
//   - again in every snapshot for a short window after that (the client presents the LAST snapshot it was given, not every
//     one, so a frame that skips a snapshot must not lose a definition),
//   - and for every referenced model once per refresh interval (a client that lost its tables, a replayed archive frame, a
//     client-side presentation rebuilt mid-session recovers within one interval).
// The epoch changes whenever the writer's ids are renumbered (a new game instance, a new database), which makes a reader drop
// every table it holds, so an id can never resolve to a model of an earlier epoch.
// The reader fails safe: an unknown version ignores the packet, an unknown id or a bone-count mismatch skips that entity for
// the snapshot (its player keeps the last-known pose) and consumes its bytes so the rest of the packet still applies.
// A structurally corrupt packet (bad counts, truncated data) still throws InvalidDataException, as before.
internal static class T6PresentationWire
{
    // 8: each model record carries its DObj composition (the parent's DObj-wide bone or 0xff, the ignore-collision bit).
    // 9: each entity carries its five DObj hidePartBits words (weapon attachment / script hide tags) before modelCount.
    // 10: a model record's bone-count word carries flags (PoseOmitted, DerivedInfo, ExplicitAttach). A derived record gives the
    //     client what it animates the model from (legsAnim / torsoAnim, the attachment transform) and may omit the poses
    //     (Docs/T6ClientAnimation.md); a record without flags is the v9 record.
    internal const int Version = 10;
    internal const int MaxModels = 32, MaxBones = 255, MaxDefinitions = 4096;
    internal const int CountMask = 0xFFFF, PoseOmitted = 0x10000, DerivedInfo = 0x20000, ExplicitAttach = 0x40000,
        ElapsedInfo = 0x80000, KnownFlags = PoseOmitted | DerivedInfo | ExplicitAttach | ElapsedInfo;

    /// <summary>Skips the version / epoch / definition section without keeping the tables, for a reader that needs only the
    /// entity headers (a pose record needs no table to be skipped). Throws on an unsupported version.</summary>
    internal static void SkipPreamble(BinaryReader input)
    {
        if (input.ReadInt32() != Version) throw new InvalidDataException("Unknown T6 player presentation snapshot version.");
        _ = input.ReadInt32();
        int definitions = input.ReadInt32();
        if (definitions is < 0 or > MaxDefinitions) throw new InvalidDataException("Invalid presentation definition count.");
        for (int i = 0; i < definitions; ++i)
        {
            _ = input.ReadInt32(); _ = input.ReadString();
            int bones = input.ReadInt32();
            if (bones is < 0 or > MaxBones) throw new InvalidDataException("Invalid presentation definition bone count.");
            for (int b = 0; b < bones; ++b) _ = input.ReadString();
        }
    }

    /// <summary>Skips the model pose records of one entity (see <see cref="SkipPreamble"/>).</summary>
    internal static void SkipModels(BinaryReader input, int modelCount)
    {
        if (modelCount is < 0 or > MaxModels) throw new InvalidDataException("Invalid model count.");
        for (int m = 0; m < modelCount; ++m)
        {
            _ = input.ReadInt32();
            _ = input.ReadByte(); _ = input.ReadBoolean();
            int word = input.ReadInt32();
            int bones = word & CountMask;
            if (word < 0 || (word & ~(CountMask | KnownFlags)) != 0 || bones > MaxBones) throw new InvalidDataException("Invalid bone count.");
            if ((word & DerivedInfo) != 0)
                input.BaseStream.Seek(2L * sizeof(short) + ((word & ExplicitAttach) != 0 ? 7L * sizeof(float) : 0) +
                    ((word & ElapsedInfo) != 0 ? 2L * sizeof(int) : 0), SeekOrigin.Current);
            if ((word & PoseOmitted) == 0) input.BaseStream.Seek(bones * 7L * sizeof(float), SeekOrigin.Current);
            if (input.BaseStream.Position > input.BaseStream.Length) throw new EndOfStreamException();
        }
    }
}

/// <summary>The server half: builds the definition section and tracks, per recipient, what that recipient has been sent.</summary>
internal sealed class T6PresentationWireWriter(int slotCount, int refreshMilliseconds, int repeatMilliseconds = 500)
{
    sealed class Slot
    {
        public long Generation;
        public object? Transport;
        public bool Live;
        public int LastFull;
        public readonly Dictionary<int, int> Sent = [];       // model id -> server time it was first defined for this recipient
    }

    static int epochs;
    int epoch;
    object? database;
    readonly Dictionary<long, int> ids = [];                   // (model header, bone count) -> id
    readonly List<(string Name, string[] Bones)> definitions = [];
    readonly Slot?[] slots = new Slot?[slotCount];
    readonly MemoryStream bodyStream = new();
    BinaryWriter? body;
    readonly List<int> used = new(16);
    readonly HashSet<int> usedSet = [];
    Slot? current;
    bool full, selfContained;
    int time;
    // what the last Finish changed in its recipient's state, so a packet that does not fit can be taken back (UndoFinish)
    readonly List<int> addedSent = new(16);
    Slot? finished;
    int previousLastFull;

    internal int Epoch => epoch;

    /// <summary>Starts a packet for one recipient. <paramref name="owner"/> identifies the model namespace (the database the
    /// model headers live in): a different owner renumbers the ids under a new epoch. Returns the writer the caller writes
    /// playerCount and the entity records to.</summary>
    internal BinaryWriter Begin(int slot, long generation, object? transport, object? owner, int serverTime, bool selfContained = false)
    {
        if ((uint)slot >= (uint)slots.Length) throw new ArgumentOutOfRangeException(nameof(slot));
        if (epoch == 0 || !ReferenceEquals(owner, database))
        {
            database = owner;
            epoch = Interlocked.Increment(ref epochs);
            ids.Clear(); definitions.Clear(); Array.Clear(slots);
        }
        this.selfContained = selfContained;
        time = serverTime;
        if (selfContained)
        {
            current = null;
            full = true;
        }
        else
        {
            var state = slots[slot] ??= new Slot();
            bool fresh = !state.Live || state.Generation != generation || !ReferenceEquals(state.Transport, transport);
            if (fresh)
            {
                state.Sent.Clear();
                state.Generation = generation; state.Transport = transport; state.Live = true;
            }
            current = state;
            full = fresh || (uint)(serverTime - state.LastFull) >= (uint)refreshMilliseconds;
        }
        bodyStream.SetLength(0);
        used.Clear(); usedSet.Clear();
        return body ??= new BinaryWriter(bodyStream);
    }

    /// <summary>The id of a model already defined, marking it used by this packet.</summary>
    internal bool TryModel(uint header, int boneCount, out int id)
    {
        if (!ids.TryGetValue(Key(header, boneCount), out id)) return false;
        if (usedSet.Add(id)) used.Add(id);
        return true;
    }

    /// <summary>Defines a model (boneNames in pose index order) and marks it used by this packet.</summary>
    internal int Define(uint header, string name, string[] boneNames)
    {
        int id = definitions.Count;
        definitions.Add((name, boneNames));
        ids.Add(Key(header, boneNames.Length), id);
        usedSet.Add(id); used.Add(id);
        return id;
    }

    static long Key(uint header, int boneCount) => (long)header << 32 | (uint)boneCount;

    /// <summary>Writes the packet head (version, epoch, the definitions this recipient needs) and then the entity section.</summary>
    internal void Finish(BinaryWriter output)
    {
        if (selfContained)
        {
            body!.Flush();
            output.Write(T6PresentationWire.Version);
            output.Write(epoch);
            output.Write(used.Count);
            foreach (int id in used)
            {
                var (name, bones) = definitions[id];
                output.Write(id); output.Write(name); output.Write(bones.Length);
                foreach (string bone in bones) output.Write(bone);
            }
            bodyStream.WriteTo(output.BaseStream);
            selfContained = false;
            return;
        }
        var state = current ?? throw new InvalidOperationException("Finish without Begin.");
        body!.Flush();
        output.Write(T6PresentationWire.Version);
        output.Write(epoch);
        int count = 0;
        foreach (int id in used) if (Needed(state, id)) ++count;
        output.Write(count);
        addedSent.Clear();
        previousLastFull = state.LastFull;
        finished = state;
        foreach (int id in used)
        {
            if (!Needed(state, id)) continue;
            var (name, bones) = definitions[id];
            output.Write(id); output.Write(name); output.Write(bones.Length);
            foreach (string bone in bones) output.Write(bone);
            if (state.Sent.TryAdd(id, time)) addedSent.Add(id);
        }
        if (full) state.LastFull = time;
        bodyStream.WriteTo(output.BaseStream);
        current = null;
    }

    /// <summary>Takes back what the last <see cref="Finish"/> recorded as sent to its recipient (the packet was not sent, or was built for a
    /// lane that was then dropped): the next packet defines the same models again and refreshes on the same schedule.</summary>
    internal void UndoFinish()
    {
        if (finished is not { } state) return;
        foreach (int id in addedSent) state.Sent.Remove(id);
        state.LastFull = previousLastFull;
        addedSent.Clear();
        finished = null;
    }

    /// <summary><see cref="UndoFinish()"/> for the packet of <paramref name="slot"/> only: a no-op when the last Finish was another
    /// recipient's (its packet is not the one that was dropped).</summary>
    internal void UndoFinish(int slot)
    {
        if ((uint)slot < (uint)slots.Length && finished is not null && ReferenceEquals(finished, slots[slot])) UndoFinish();
    }

    bool Needed(Slot state, int id) =>
        full || !state.Sent.TryGetValue(id, out int first) || (uint)(time - first) < (uint)repeatMilliseconds;
}

/// <summary>The client half: the model tables received so far and the reusable buffers poses are decoded into.</summary>
internal sealed class T6PresentationWireReader
{
    sealed record Table(string Name, string[] Bones);

    /// <summary>One decoded model record. The arrays are reused across reads and sized for the largest pose seen: only the
    /// first <see cref="Count"/> entries are valid, and only while <see cref="Known"/>.</summary>
    internal sealed class Record
    {
        public bool Known;
        public string Name = "";
        public string[] Bones = [];
        public int Count;
        /// <summary>DObjCreate's modelParents byte of the model (the parent's DObj-wide bone, 0xff none) and its ignore-collision bit.</summary>
        public byte Parent = 0xff;
        public bool IgnoreCollision;
        /// <summary>The record carries what the client animates the model from (<see cref="Legs"/>, <see cref="Torso"/>, the attachment).</summary>
        public bool Derived;
        /// <summary>The record carries bone poses (false: <see cref="Positions"/> / <see cref="Rotations"/> hold stale data).</summary>
        public bool HasPoses = true;
        /// <summary>playerState legsAnim / torsoAnim of the entity (the retail replicated animation numbers).</summary>
        public int Legs, Torso;
        /// <summary>Milliseconds the server's clips of legs / torso had played when it sampled the pose (record 0 of an entity only).</summary>
        public bool HasElapsed;
        public int LegsElapsed, TorsoElapsed;
        /// <summary>DObj attachment transform of a model parented to a tag (identity unless the record said otherwise).</summary>
        public Quaternion AttachRotation = Quaternion.Identity;
        public Vector3 AttachTranslation;
        public Vector3[] Positions = [];
        public Quaternion[] Rotations = [];
    }

    readonly Dictionary<int, Table> tables = [];
    readonly List<Record> staged = [];
    bool haveEpoch;
    int epoch;

    internal int TableCount => tables.Count;

    /// <summary>Reads the version, epoch and definitions. False (nothing read further, nothing changed) for a version this
    /// reader does not understand.</summary>
    internal bool ReadPreamble(BinaryReader input)
    {
        if (input.ReadInt32() != T6PresentationWire.Version) return false;
        int packetEpoch = input.ReadInt32();
        if (!haveEpoch || packetEpoch != epoch) { tables.Clear(); epoch = packetEpoch; haveEpoch = true; }
        int definitions = input.ReadInt32();
        if (definitions is < 0 or > T6PresentationWire.MaxDefinitions) throw new InvalidDataException("Invalid presentation definition count.");
        for (int i = 0; i < definitions; ++i)
        {
            int id = input.ReadInt32();
            string name = input.ReadString();
            int boneCount = input.ReadInt32();
            if (id < 0 || boneCount is < 0 or > T6PresentationWire.MaxBones) throw new InvalidDataException("Invalid presentation definition.");
            string[] bones = new string[boneCount];
            for (int b = 0; b < boneCount; ++b) bones[b] = input.ReadString();
            // An unchanged definition keeps its table (and so the identity of its bone-name array) across refreshes.
            if (tables.TryGetValue(id, out var existing) && existing.Name == name && existing.Bones.AsSpan().SequenceEqual(bones)) continue;
            tables[id] = new Table(name, bones);
        }
        return true;
    }

    /// <summary>Reads the model records of one entity into the staging buffers, always consuming them whole. True when every
    /// model resolved to a received table of the same bone count.</summary>
    internal bool ReadModels(BinaryReader input, int modelCount)
    {
        if (modelCount is < 0 or > T6PresentationWire.MaxModels) throw new InvalidDataException("Invalid model count.");
        while (staged.Count < modelCount) staged.Add(new Record());
        bool allKnown = true;
        for (int m = 0; m < modelCount; ++m)
        {
            var record = staged[m];
            int id = input.ReadInt32();
            record.Parent = input.ReadByte();
            record.IgnoreCollision = input.ReadBoolean();
            int word = input.ReadInt32();
            int boneCount = word & T6PresentationWire.CountMask;
            if (word < 0 || (word & ~(T6PresentationWire.CountMask | T6PresentationWire.KnownFlags)) != 0 || boneCount > T6PresentationWire.MaxBones)
                throw new InvalidDataException("Invalid bone count.");
            record.Derived = (word & T6PresentationWire.DerivedInfo) != 0;
            record.HasPoses = (word & T6PresentationWire.PoseOmitted) == 0;
            record.Legs = record.Torso = 0; record.HasElapsed = false; record.LegsElapsed = record.TorsoElapsed = 0;
            record.AttachRotation = Quaternion.Identity; record.AttachTranslation = default;
            if (record.Derived)
            {
                record.Legs = input.ReadInt16(); record.Torso = input.ReadInt16();
                if ((word & T6PresentationWire.ExplicitAttach) != 0)
                {
                    record.AttachRotation = new(input.ReadSingle(), input.ReadSingle(), input.ReadSingle(), input.ReadSingle());
                    record.AttachTranslation = new(input.ReadSingle(), input.ReadSingle(), input.ReadSingle());
                }
                if ((word & T6PresentationWire.ElapsedInfo) != 0)
                { record.HasElapsed = true; record.LegsElapsed = input.ReadInt32(); record.TorsoElapsed = input.ReadInt32(); }
            }
            if (record.Positions.Length < boneCount)
            {
                int capacity = Math.Max(boneCount, record.Positions.Length * 2);
                record.Positions = new Vector3[capacity]; record.Rotations = new Quaternion[capacity];
            }
            for (int b = 0; record.HasPoses && b < boneCount; ++b)
            {
                record.Positions[b] = new(input.ReadSingle(), input.ReadSingle(), input.ReadSingle());
                record.Rotations[b] = new(input.ReadSingle(), input.ReadSingle(), input.ReadSingle(), input.ReadSingle());
            }
            record.Count = boneCount;
            record.Known = tables.TryGetValue(id, out var table) && table.Bones.Length == boneCount;
            record.Name = record.Known ? table!.Name : "";
            record.Bones = record.Known ? table!.Bones : [];
            allKnown &= record.Known;
        }
        return allKnown;
    }

    /// <summary>The model record <paramref name="index"/> of the last <see cref="ReadModels"/>.</summary>
    internal Record At(int index) => staged[index];
}
