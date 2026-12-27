using System.Numerics;
using Ferrite.Managed;
using T6.Content;
using T6.Content.Loader;
using T6.Content.LuiCod;

namespace T6.Game;

// Mounts received cgame DObjs beside the player producer. Model selection,
// centity attachments and lighting policy remain game-owned; Ferrite receives
// actual immutable meshes and evaluated component poses.
internal sealed class T6ReceivedCgameModelScene : IDisposable
{
    readonly T6ClientScriptWorld owner;
    readonly T6LiveSession session;
    readonly T6ClientModelScene scene;
    readonly T6PlayerPoseSampler sampler;
    readonly T6LightGrid lighting;
    readonly T6ExplicitLightResolver explicitLights;
    readonly Func<T6ClientDObjDispatch.Request, T6ClientDObjDispatch.Sample> otherDObjs;
    readonly T6ClientCompletedEntityPoses.Owner poseOwner;
    readonly Func<T6ClientDObjDispatch.Owner, bool> otherDObjExists;
    readonly Func<T6ClientDObjDispatch.Owner, uint[]?> otherDObjModels;
    Vector3 lightingOrigin;
    readonly T6LightGridDvars lightDvars = new();
    readonly T6TextureIdentityCache textureIdentities = new();
    bool disposed, refreshing;
    ulong epoch;
    // What the last completed pass was made from (T6ClientScriptWorld.CGameModelValidity.cs): a pass runs again only when
    // one of these moved. Every reader asks, and an unchanged cgame answers all of them from one pass. The entity tables
    // are one count (T6ClientScriptWorld.CGameEntityRevision), so the answer is a few comparisons.
    readonly T6ClientScriptWorld.CGameModelInputs inputs;
    T6ClientScriptWorld.CGameModelKey passKey;
    T6ClientModelScene.LightingKey passLighting;
    ulong passEntityRevision;
    bool passValid;
    // Diagnostic, off by default: T6_RECEIVEDSCENE_VERIFY=1 runs the pass for every ask, as before the validity key, and
    // fails when the result differs from the cached one the key would have answered with. It also keeps the entity
    // tables by value (CGameModelInputs), so a write no entity announced (a missing Touch) is named by its entity.
    static readonly bool VerifyValidity = Environment.GetEnvironmentVariable("T6_RECEIVEDSCENE_VERIFY") == "1";
    Dictionary<int, T6ClientModelScene.Description> lastPassRecord = [], thisPassRecord = [];

    internal T6ReceivedCgameModelScene(World world, T6LiveSession session, T6ClientScriptWorld owner,
        Func<T6ClientDObjDispatch.Request, T6ClientDObjDispatch.Sample> otherDObjs,
        Func<T6ClientDObjDispatch.Owner, bool> otherDObjExists,
        Func<T6ClientDObjDispatch.Owner, uint[]?> otherDObjModels)
    {
        this.otherDObjModels = otherDObjModels ?? throw new ArgumentNullException(nameof(otherDObjModels));
        this.otherDObjExists = otherDObjExists ?? throw new ArgumentNullException(nameof(otherDObjExists));
        this.owner = owner; this.session = session;
        inputs = new(owner);
        this.otherDObjs = otherDObjs ?? throw new ArgumentNullException(nameof(otherDObjs));
        var zone = session.Database.LevelZone ?? throw new InvalidOperationException("Received DObjs require the mounted level zone.");
        sampler = new(session.Database, session.Client.ClientEngine.Weapons);
        lighting = new(session.Database, session.Map);
        explicitLights = new(world);
        scene = new(world, zone, sampler, PublishLighting);
        owner.DObjs.Bind(Capture);
        owner.DObjs.BindExistence(Exists);
        owner.DObjs.BindModels(Models);
        // CG_General / CG_ScriptMover pose owner of the cgame pose resolver.
        poseOwner = EvaluatePose;
        owner.CompletedEntityPoses.RegisterOwner(0, poseOwner);
        owner.CompletedEntityPoses.RegisterOwner(6, poseOwner);
        owner.CompletedEntityPoses.RegisterOwner(T6ClientTurret.EntityType, poseOwner);   // CG_Turret (T6ClientTurretScene.cs)
        owner.CompletedEntityPoses.RegisterOwner(12, poseOwner);                          // ET_HELICOPTER
        owner.CompletedEntityPoses.RegisterOwner(13, poseOwner);                          // ET_PLANE
        owner.CompletedEntityPoses.RegisterOwner(14, poseOwner);                          // ET_VEHICLE
        owner.CompletedEntityPoses.RegisterOwner(15, poseOwner);                          // ET_VEHICLE_CORPSE
        owner.CompletedEntityPoses.RegisterOwner(T6ClientScriptWorld.ActorEntityType, poseOwner);         // CG_Actor (T6ClientActors.cs)
        owner.CompletedEntityPoses.RegisterOwner(T6ClientScriptWorld.ActorCorpseEntityType, poseOwner);   // CG_ActorCorpse
    }

    readonly Dictionary<int, (int Generation, T6ClientCompletedEntityPoses.Pose Pose)> published = [];
    // The resolver asks for a general entity or a script mover that has no pose at the current cgame time: the scene
    // is brought up to the admitted snapshot (CG_CalcEntityLerpPositions, its link, its animation). Null inside that
    // pass (an entity of the pass is asked for through a link) and for an entity the scene does not compose.
    T6ClientCompletedEntityPoses.Pose? EvaluatePose(int entity, int generation)
    {
        if (disposed || refreshing) return null;
        // An entity that links to no parent is posed by its own trajectories: no pass is needed to read it.
        if (owner.EvaluateUnlinkedReceivedPose(entity, generation) is { } unlinked) return unlinked;
        Refresh();
        return published.TryGetValue(entity, out var pose) && pose.Generation == generation ? pose.Pose : null;
    }

    uint[]? Models(T6ClientDObjDispatch.Owner request)
    {
        var entity = request.Predicted ? null : owner.FindCGameModelEntity(request.Entity);
        int type = entity == null ? -1 : System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(entity.Image.AsSpan(GL.entityState_s.eType));
        if (!T6ClientScriptWorld.OwnsReceivedModel(type)) return otherDObjModels(request);
        Refresh();
        return scene.Models(request.Entity, request.Generation);
    }

    // CG_General / CG_ScriptMover create their DObj while CG_AddPacketEntities processes the entity, before the client
    // scripts of the frame run: the received scene is brought up to the admitted snapshot first. A client script
    // mover's is the scene's too (CG_ScriptMover_GetDObj from setmodel or its own frame).
    bool Exists(T6ClientDObjDispatch.Owner request)
    {
        var entity = request.Predicted ? null : owner.FindCGameModelEntity(request.Entity);
        int type = entity == null ? -1 : System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(entity.Image.AsSpan(GL.entityState_s.eType));
        if (!T6ClientScriptWorld.OwnsReceivedModel(type)) return otherDObjExists(request);
        Refresh();
        return scene.Has(request.Entity, request.Generation);
    }

    // Brings the scene up to the cgame the readers see: the pass runs when one of its inputs moved since the last
    // completed pass (snapshot, cgame clock, script and animation state, entity tables, configstrings, lighting dvars),
    // and every other ask is answered by that pass.
    // The per-tag cache is invalidated whenever evaluated components change.
    /// <summary>The client ragdolls of the received DObjs (T6ClientModelScene.Ragdolls).</summary>
    internal void BindRagdolls(T6ClientRagdolls? ragdolls, Func<int, int, bool>? trajectory)
    {
        scene.Ragdolls = ragdolls; scene.RagdollTrajectory = trajectory;
    }

    internal void Refresh()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        // Asked for from inside its own pass (a tag or a pose of an entity the pass links to): the pass in progress
        // is the evaluation.
        if (refreshing) return;
        // The admitted snapshot first: its restart bumps the epoch the key holds.
        owner.AdmitCGameModelMotion();
        var lightingKey = lightDvars.Key(session.Client.ClientDvars);
        var key = owner.CGameModelKeyNow();
        bool current;
        // Profiler: the validity answer (key compare + entity-table revision) every reader pays; calls = asks.
        using (T6Profile.Scope(T6ProfileScopes.ClientReceivedsceneValidity))
            current = passValid && key.Equals(passKey) && lightingKey.Equals(passLighting) &&
                owner.CGameEntityRevisionNow == passEntityRevision;
        if (current && VerifyValidity && !inputs.Matches())
            throw new InvalidOperationException(inputs.Mismatch >= 0
                ? $"received scene entity revision missed a write: entity {inputs.Mismatch}"
                : "received scene entity revision missed a change of the entity tables");
        if (current && !VerifyValidity) return;
        // Profiler: one scope per evaluation pass (its call count is the passes per frame).
        using var pass = T6Profile.Scope(T6ProfileScopes.ClientReceivedscenePass);
        passValid = false;
        // The inputs as they stand before the pass reads them: a write during the pass leaves the pass stale.
        ulong entityRevision = owner.CGameEntityRevisionNow;
        if (VerifyValidity) inputs.Capture();
        if (VerifyValidity) thisPassRecord.Clear();
        refreshing = true;
        try
        {
            if (epoch != owner.CGameModelEpoch) { scene.Clear(); epoch = owner.CGameModelEpoch; }
            scene.Lighting = lightingKey;
            scene.BeginPass();
            published.Clear();
            try
            {
            owner.CaptureOwnedReceivedModels(description =>
            {
                if (description.Type == T6ClientTurret.EntityType)   // CG_Turret's bone controllers
                    description = owner.TurretControllers(description, sampler.Model, sampler.BaseLocals);
                if (VerifyValidity) thisPassRecord[description.Entity] = CopyOf(description);
                published[description.Entity] = (description.Generation, new(description.Origin, description.Angles));
                owner.CompletedEntityPoses.Publish(description.Entity, description.Generation,
                    description.Type, description.Origin, description.Angles, owner.ClientTime);
                if (description.Models.Length == 0) { scene.Remove(description.Entity); return; }
                lightingOrigin = owner.ActorLightingOrigin(description.Entity, description.Origin) ??
                    (owner.CGameUsesOriginLighting(description.Entity) ? description.Origin : BoundsCenter(description));
                scene.Publish(description);
                scene.PublishShaderConstants(description.Entity, owner.FindCentityConstantSet(description.Entity));
            }, request =>
            {
                var packet = owner.FindCGameModelEntity(request.Entity);
                int type = packet == null ? -1 : System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(
                    packet.Image.AsSpan(GL.entityState_s.eType));
                return !request.Predicted && T6ClientScriptWorld.OwnsReceivedModel(type) ? scene.Capture(request) : otherDObjs(request);
            });
            }
            finally { scene.EndPass(); }
            owner.DObjs.Invalidate();
            if (VerifyValidity)
            {
                if (current) RequireSameAsLastPass();
                (lastPassRecord, thisPassRecord) = (thisPassRecord, lastPassRecord);
            }
            passKey = key; passLighting = lightingKey; passEntityRevision = entityRevision; passValid = true;
        }
        finally { refreshing = false; }
    }

    // ----- T6_RECEIVEDSCENE_VERIFY -----
    // A pass the key called unnecessary must have published exactly what the cached pass did: a difference is an input of
    // the pass that no key, mutation count or entity-table comparison covers.
    internal static T6ClientModelScene.Description CopyOf(T6ClientModelScene.Description description) => description with
    {
        Models = description.Models.ToArray(), HiddenParts = description.HiddenParts.ToArray(),
        AnimatedLocals = description.AnimatedLocals?.Select(model => model.ToArray()).ToArray(),
    };

    static bool SameAnimation(T6BoneSample[][]? a, T6BoneSample[][]? b)
    {
        if (a is null || b is null) return a is null && b is null;
        if (a.Length != b.Length) return false;
        for (int model = 0; model < a.Length; ++model)
            if (!T6Bits.Equal(a[model], b[model])) return false;
        return true;
    }

    internal static bool SameDescription(T6ClientModelScene.Description a, T6ClientModelScene.Description b) =>
        a.Entity == b.Entity && a.Generation == b.Generation && a.Type == b.Type && a.Visible == b.Visible &&
        a.Models.AsSpan().SequenceEqual(b.Models) && a.HiddenParts.AsSpan().SequenceEqual(b.HiddenParts) &&
        T6Bits.Equal(a.Origin, b.Origin) && T6Bits.Equal(a.Angles, b.Angles) && SameAnimation(a.AnimatedLocals, b.AnimatedLocals);

    void RequireSameAsLastPass()
    {
        foreach (var (entity, description) in thisPassRecord)
            if (!lastPassRecord.TryGetValue(entity, out var cached) || !SameDescription(cached, description))
                throw new InvalidOperationException($"received scene validity key missed a mutation: entity {entity}");
        foreach (int entity in lastPassRecord.Keys)
            if (!thisPassRecord.ContainsKey(entity))
                throw new InvalidOperationException($"received scene validity key missed a mutation: entity {entity}");
    }

    T6ClientDObjDispatch.Sample Capture(T6ClientDObjDispatch.Request request)
    {
        Refresh();
        var entity = owner.FindCGameModelEntity(request.Entity);
        int type = entity == null ? -1 : System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(entity.Image.AsSpan(GL.entityState_s.eType));
        return !request.Predicted && T6ClientScriptWorld.OwnsReceivedModel(type) ? scene.Capture(request) : otherDObjs(request);
    }

    void PublishLighting(CSkeletalMeshComponent component, Vector3 _, T6LightingPublication publication)
    {
        lightDvars.Sample(lighting, session.Client.ClientDvars, lightingOrigin, false);
        publication.Publish(component, lighting, textureIdentities, explicitLights);
    }

    // DObjCalcBounds00715070 starts with [-4,-4,0]..[4,4,10]. The
    // recovered data-image confirms the misleading con_* scalar names are
    // 4 and10. Tagged children use authored baseMat, not an animated bone.
    Vector3 BoundsCenter(T6ClientModelScene.Description description)
    {
        var memory = session.Database.Memory;
        Vector3 minimum = new(-4, -4, 0), maximum = new(4, 4, 10);
        var baseModel = sampler.Model(description.Models[0].Header);
        foreach (var model in description.Models)
        {
            Vector3 low = Read(model.Header + L.XModel.mins), high = Read(model.Header + L.XModel.maxs);
            if (model.ParentTag is { Length: > 0 } tag)
            {
                int bone = baseModel.Bones.ToList().FindIndex(x => x.Name == tag);
                if (bone < 0) continue; // Same bounds branch as absent/invalid base-model tag.
                var bind = baseModel.Bones[bone];
                // XModelGetStaticBounds007233f0 uses each collision surface,
                // not the mesh-wide bounds, and omits children without them.
                uint count = memory.U32(model.Header + L.XModel.numCollSurfs);
                if (count == 0) continue;
                uint surfaces = memory.U32(model.Header + L.XModel.collSurfs);
                var transform = Matrix4x4.CreateFromQuaternion(bind.ModelRotation) *
                    Matrix4x4.CreateTranslation(bind.ModelTranslation);
                low = new(float.MaxValue); high = new(-float.MaxValue);
                for (uint surfaceIndex = 0; surfaceIndex < count; ++surfaceIndex)
                {
                    uint surface = surfaces + surfaceIndex * (uint)L.XModelCollSurf_s.Size;
                    TransformBounds(Read(surface + L.XModelCollSurf_s.mins),
                        Read(surface + L.XModelCollSurf_s.maxs), transform, out var surfaceLow, out var surfaceHigh);
                    low = Vector3.Min(low, surfaceLow); high = Vector3.Max(high, surfaceHigh);
                }
            }
            minimum = Vector3.Min(minimum, low); maximum = Vector3.Max(maximum, high);
        }
        TransformBounds(minimum, maximum, T6ClientDestructibleDObjs.Transform(description.Origin, description.Angles),
            out minimum, out maximum);
        return (minimum + maximum) * .5f;
        Vector3 Read(uint address) => new(memory.F32(address), memory.F32(address + 4), memory.F32(address + 8));
    }

    static void TransformBounds(Vector3 minimum, Vector3 maximum, Matrix4x4 transform,
        out Vector3 transformedMinimum, out Vector3 transformedMaximum)
    {
        Vector3 low = new(float.MaxValue), high = new(-float.MaxValue);
        for (int corner = 0; corner < 8; ++corner)
        {
            var point = Vector3.Transform(new Vector3((corner & 1) == 0 ? minimum.X : maximum.X,
                (corner & 2) == 0 ? minimum.Y : maximum.Y, (corner & 4) == 0 ? minimum.Z : maximum.Z), transform);
            low = Vector3.Min(low, point); high = Vector3.Max(high, point);
        }
        transformedMinimum = low; transformedMaximum = high;
    }

    internal T6WeaponFxEmitter.CapturedBolt CaptureFxBolt(int entity, int generation, string tag, int temporalBit) =>
        scene.CaptureFxBolt(entity, generation, tag, temporalBit);
    internal bool OwnsFxBolt(T6FxBoltLifecycle.Binding binding) => scene.OwnsFxBolt(binding);
    internal T6FxBoltLifecycle.Sample ResolveFxBolt(T6FxBoltLifecycle.Binding binding, int time)
    {
        var packet = owner.FindCGameModelEntity(binding.Bolt.DObj);
        if (packet == null || binding.OwnerIdentity is not T6WeaponBoltPose.Binding captured ||
            packet.Generation != captured.Generation) return default;
        int temporalBit = (int)(System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(
            packet.Image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.eFlags)) >> 1 & 1);
        return scene.ResolveFxBolt(binding, temporalBit);
    }
    internal void Clear() { passValid = false; scene.Clear(); owner.ClearCGameModelOwners(); }
    public void Dispose()
    {
        if (disposed) return;
        owner.CompletedEntityPoses.UnregisterOwner(0, poseOwner); owner.CompletedEntityPoses.UnregisterOwner(6, poseOwner);
        owner.CompletedEntityPoses.UnregisterOwner(T6ClientTurret.EntityType, poseOwner);
        owner.CompletedEntityPoses.UnregisterOwner(12, poseOwner); owner.CompletedEntityPoses.UnregisterOwner(13, poseOwner);
        owner.CompletedEntityPoses.UnregisterOwner(14, poseOwner); owner.CompletedEntityPoses.UnregisterOwner(15, poseOwner);
        owner.CompletedEntityPoses.UnregisterOwner(T6ClientScriptWorld.ActorEntityType, poseOwner);
        owner.CompletedEntityPoses.UnregisterOwner(T6ClientScriptWorld.ActorCorpseEntityType, poseOwner);
        owner.DObjs.Unbind(); scene.Dispose(); owner.ClearCGameModelOwners(); disposed = true;
    }
}
