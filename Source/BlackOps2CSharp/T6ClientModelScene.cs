using System.Numerics;
using Ferrite.Managed;
using T6.Content;
using T6.Content.Loader;

namespace T6.Game;

// Received cgame DObjs. Ferrite owns evaluated components and immutable meshes;
// entity identity, model composition and the 160-part mask belong to T6.
internal sealed class T6ClientModelScene(World world, LoadedZone zone, T6PlayerPoseSampler sampler,
    Action<CSkeletalMeshComponent, Vector3, T6LightingPublication> publishLighting) : IDisposable
{
    /// <summary>The dvar-derived light-grid inputs of a sample; an object evaluated under the same key and description is not re-evaluated.</summary>
    internal readonly record struct LightingKey(bool Tweaks, uint Intensity, bool Missing, uint Contrast);
    // Trans / Rot: DObjModel_s's root adjust offsets of an attached model (DObjCreate keeps a root adjust matrix for a model
    // with either set; CalcSkelRootBonesWithParent applies it to the model's root bones).
    internal readonly record struct Model(uint Header, string? ParentTag = null, Vector3 Trans = default, Vector3 Rot = default);
    internal sealed record Description(int Entity, int Generation, int Type, Model[] Models,
        uint[] HiddenParts, Vector3 Origin, Vector3 Angles, bool Visible, T6BoneSample[][]? AnimatedLocals = null);
    sealed record Mesh(SkeletalMesh Asset, T6SkeletalModel Source, ushort[] Names, string[] Tags, T6BoneSample[] BaseLocals);
    // Immutable outputs of the retail composition lookup. No caller array is retained.
    internal sealed class Composition
    {
        readonly byte[] parentTags;
        readonly int[] parents, starts;
        readonly int[][] duplicates;
        readonly Model[] identity;
        readonly int entity, generation, type;
        internal Composition(Description description, ushort[][] names, string[][] tags)
        {
            var models = description.Models;
            identity = models.ToArray();
            entity = description.Entity; generation = description.Generation; type = description.Type;
            if (models.Length != names.Length || models.Length != tags.Length)
                throw new InvalidDataException("DObj composition tables disagree.");
            parentTags = Enumerable.Repeat((byte)0xff, models.Length).ToArray();
            parents = new int[models.Length]; starts = new int[models.Length];
            for (int model = 0; model < models.Length; ++model)
            {
                if (names[model].Length != tags[model].Length)
                    throw new InvalidDataException("DObj bone-name tables disagree.");
                if (model > 0) starts[model] = starts[model - 1] + names[model - 1].Length;
                string? tag = models[model].ParentTag;
                if (string.IsNullOrEmpty(tag)) continue;
                bool found = false;
                // The preceding composition is searched last-to-first, each model first-to-last.
                for (int previous = model - 1; previous >= 0 && !found; --previous)
                {
                    int bone = Array.IndexOf(tags[previous], tag);
                    if (bone < 0) continue;
                    parents[model] = previous; parentTags[model] = checked((byte)bone); found = true;
                }
                if (!found) throw new InvalidDataException($"Received DObj attachment tag '{tag}' is absent.");
            }
            duplicates = T6DObjPose.DuplicateSources(names, parentTags);
        }
        internal byte ParentTag(int model) => parentTags[model];
        internal int ParentModel(int model) => parents[model];
        internal int Start(int model) => starts[model];
        internal int Duplicate(int model, int bone) => duplicates[model][bone];
        internal bool Matches(Description description) => entity == description.Entity &&
            generation == description.Generation && type == description.Type && identity.AsSpan().SequenceEqual(description.Models);
    }
    // Exclusive scratch per nested evaluation. Retain at most four 160-record buffers.
    internal sealed class FlatScratch
    {
        readonly List<T6DObjAnimMat>?[] retained = new List<T6DObjAnimMat>?[4];
        int depth;
        internal List<T6DObjAnimMat> Rent()
        {
            int index = depth;
            var result = index < retained.Length ? retained[index] ??= new(160) : new List<T6DObjAnimMat>(160);
            ++depth;
            return result;
        }
        internal void Return(List<T6DObjAnimMat> buffer) { buffer.Clear(); --depth; }
    }
    // One component of a received DObj with what was last published to it: placement, bone overrides, the hidden-part
    // mask its sections were set from, and its lighting. Only a change is written to the engine.
    sealed class Part(Mesh mesh, CSkeletalMeshComponent component)
    {
        internal readonly Mesh Mesh = mesh;
        internal readonly CSkeletalMeshComponent Component = component;
        internal readonly BoneOverride[] Overrides = new BoneOverride[mesh.Source.Bones.Count];
        internal readonly BoneOverride[] PublishedOverrides = new BoneOverride[mesh.Source.Bones.Count];
        internal bool OverridesPublished, PlacementPublished, SectionsPublished;
        internal Matrix4x4 Placement;
        internal readonly uint[] PublishedHiddenParts = new uint[5];
        internal readonly T6LightingPublication Lighting = new();
    }
    sealed class Object(Description description, ulong revision)
    {
        internal Description Description = description;
        internal readonly ulong Revision = revision;
        internal readonly List<Part> Parts = [];
        internal Composition Composition = null!;
        internal readonly FlatScratch Scratch = new();
        internal bool Ready, Seen;
        internal LightingKey Lighting;
        internal WorldRigidBody? StaticCollisionBody;
        internal Vector3 StaticCollisionOrigin;
        internal Vector3 StaticCollisionAngles;

        // The published description's pose inputs are bit-identical to this one (the composition already matches).
        internal bool SamePose(Description next, LightingKey lighting)
        {
            var current = Description;
            if (!Ready || !Lighting.Equals(lighting) || !current.HiddenParts.AsSpan().SequenceEqual(next.HiddenParts) ||
                !T6Bits.Equal(current.Origin, next.Origin) || !T6Bits.Equal(current.Angles, next.Angles) ||
                (current.AnimatedLocals is null) != (next.AnimatedLocals is null)) return false;
            if (current.AnimatedLocals is null || next.AnimatedLocals is null) return true;
            for (int model = 0; model < current.AnimatedLocals.Length; ++model)
                if (!T6Bits.Equal(current.AnimatedLocals[model], next.AnimatedLocals[model])) return false;
            return true;
        }
    }
    readonly Dictionary<uint, Mesh> meshes = [];
    readonly Dictionary<uint, WorldPhysicsShape?> staticCollisionShapes = [];
    readonly Dictionary<int, Object> objects = [];
    ulong revision;
    bool disposed;
    /// <summary>When true, static world/script models attach a client-only static Jolt triangle-mesh body for cosmetic debris/ragdoll collision.</summary>
    internal bool EnableStaticModelCollision { get; set; } = true;
    /// <summary>The light-grid dvar inputs for the objects published next; set by the owner before each pass.</summary>
    internal LightingKey Lighting { get; set; }
    /// <summary>Component writes that reached the engine (bone batches, placements, lighting): the publish-on-change counters.</summary>
    internal int BoneBatches { get; private set; }
    internal int PlacementWrites { get; private set; }

    // A complete received census hides PVS losses while retaining incarnation
    // identity. Generation/type/composition changes retire the previous DObj.
    internal void Admit(IReadOnlyList<Description> descriptions)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (descriptions.Select(x => x.Entity).Distinct().Count() != descriptions.Count)
            throw new InvalidDataException("Duplicate received DObj entity.");
        BeginPass();
        try { foreach (var description in descriptions) Publish(description); }
        finally { EndPass(); }
    }

    // A census pass: every object is hidden unless the pass publishes it. Hiding happens once at the end for the objects
    // the pass did not publish, instead of hiding everything first and showing the published ones again.
    internal void BeginPass()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        foreach (var item in objects.Values) item.Seen = false;
    }

    internal void EndPass()
    {
        if (disposed) return;
        foreach (var item in objects.Values)
            if (!item.Seen)
            {
                foreach (var part in item.Parts) part.Component.Visible = false;
                DisposeStaticCollision(item);
            }
    }

    /// <summary>The client ragdolls and CG_CalcEntityRagdollPositions' trajectory test (T6ClientRagdoll.cs): an entity with a
    /// ragdoll trajectory gets its ragdoll, which then poses the DObj's first model while the others follow its bones.</summary>
    internal T6ClientRagdolls? Ragdolls { get; set; }
    internal Func<int, int, bool>? RagdollTrajectory { get; set; }

    bool RagdollDrives(Description description, Object obj)
    {
        if (Ragdolls is not { } ragdolls || obj.Parts.Count == 0 || !obj.Ready) return false;
        if (ragdolls.Drives(description.Entity, description.Generation)) return true;
        return RagdollTrajectory?.Invoke(description.Entity, description.Generation) == true &&
            ragdolls.Request(description.Entity, description.Generation, obj.Parts[0].Component) &&
            ragdolls.Drives(description.Entity, description.Generation);
    }

    internal void Publish(Description description)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if ((uint)description.Entity >= 0x700 || description.HiddenParts.Length != 5 || description.Models.Length > 32)
            throw new InvalidDataException("Invalid received DObj composition.");
        if (description.AnimatedLocals is { } animation && animation.Length != description.Models.Length)
            throw new InvalidDataException("Received DObj animation composition mismatch.");
        if (objects.TryGetValue(description.Entity, out var existing) && !existing.Composition.Matches(description))
        { Remove(description.Entity); existing = null; }
        if (description.Models.Length == 0) { Remove(description.Entity); return; }
        // A ragdoll poses this DObj (Ragdoll_DoControllers): only the visibility follows the description; the first
        // model's physics pose stands and the other models follow its bones by name (the merged DObj skeleton).
        if (existing != null && RagdollDrives(description, existing))
        {
            existing.Seen = true;
            if (existing.Description.Visible != description.Visible)
                existing.Description = existing.Description with { Visible = description.Visible };
            for (int part = 0; part < existing.Parts.Count; ++part)
            {
                var component = existing.Parts[part].Component;
                component.Visible = description.Visible;
                var leader = part == 0 ? null : existing.Parts[0].Component;
                if (!ReferenceEquals(component.LeaderPoseComponent, leader)) component.SetLeaderPoseComponent(leader);
            }
            return;
        }
        // Nothing but visibility can differ: the engine already holds this pose, so it is neither recomputed nor copied.
        if (existing != null && existing.SamePose(description, Lighting))
        {
            existing.Seen = true;
            if (existing.Description.Visible != description.Visible)
                existing.Description = existing.Description with { Visible = description.Visible };
            foreach (var part in existing.Parts) part.Component.Visible = description.Visible;
            SyncStaticCollision(existing, existing.Description);
            return;
        }
        // The caller's arrays are never retained.
        description = description with { Models = description.Models.ToArray(), HiddenParts = description.HiddenParts.ToArray(),
            AnimatedLocals = description.AnimatedLocals?.Select(x => x.ToArray()).ToArray() };
        if (existing == null)
        {
            var selected = description.Models.Select(x => Load(x.Header)).ToArray();
            T6WeaponBoltPose.ValidateComposition(selected.Select(x => x.Source.Bones.Select(b => b.Name).ToArray()));
            var candidate = new Object(description, checked(++revision));
            candidate.Composition = new(description, selected.Select(x => x.Names).ToArray(),
                selected.Select(x => x.Tags).ToArray());
            try
            {
                foreach (var mesh in selected)
                {
                    var component = world.AddSkeletalMeshComponent(mesh.Asset, Matrix4x4.Identity, false);
                    T6EngineAnimationFeatures.ConfigureLod(component, T6AnimationLodRole.WorldProp);
                    candidate.Parts.Add(new(mesh, component));
                }
                objects.Add(description.Entity, candidate); existing = candidate;
            }
            catch { foreach (var part in candidate.Parts) part.Component.Dispose(); throw; }
        }
        existing.Description = description; existing.Ready = false; existing.Seen = true; existing.Lighting = Lighting;
        Evaluate(existing);
    }

    Mesh Load(uint header)
    {
        if (header == 0) throw new InvalidDataException("Received DObj model is unresolved.");
        if (meshes.TryGetValue(header, out var existing)) return existing;
        var source = T6SkeletalExtractor.Extract(zone, header);
        SkeletalMesh asset;
        using (T6Profile.Scope(T6ProfileScopes.LoadSkeletalModels)) asset = world.LoadSkeletalMesh(T6ContentPlugin.SkeletalIdentity(source.Name, null));
        if (asset.LodCount != source.Lods.Count) { asset.Dispose(); throw new InvalidDataException("DObj LOD topology mismatch."); }
        uint table = zone.Database.Memory.U32(header + L.XModel.field5_0x8);
        ushort[] names = Enumerable.Range(0, source.Bones.Count).Select(x => zone.Database.Memory.U16(table + (uint)x * 2)).ToArray();
        var tags = source.Bones.Select((bone, index) => names[index] == 0 ? string.Empty : bone.Name).ToArray();
        T6BoneSample[] baseLocals;
        try { baseLocals = sampler.BaseLocals(header); }
        catch { asset.Dispose(); throw; }
        var mesh = new Mesh(asset, source, names, tags, baseLocals); meshes.Add(header, mesh); return mesh;
    }

    void Evaluate(Object obj)
    {
        var description = obj.Description;
        var composition = obj.Composition;
        var flat = obj.Scratch.Rent();
        try
        {
            Matrix4x4 placement = T6ClientDestructibleDObjs.Transform(description.Origin, description.Angles);
            for (int model = 0; model < obj.Parts.Count; ++model)
            {
                var part = obj.Parts[model];
                var locals = description.AnimatedLocals?[model] ?? part.Mesh.BaseLocals;
                if (locals.Length != part.Mesh.Source.Bones.Count) throw new InvalidDataException("DObj local skeleton mismatch.");
                for (int bone = 0; bone < locals.Length; ++bone)
                {
                    int parent = part.Mesh.Source.Bones[bone].Parent;
                    var pose = composition.Duplicate(model, bone) >= 0 ? flat[composition.Duplicate(model, bone)] : parent >= 0
                        ? T6DObjPose.Child(flat[composition.Start(model) + parent], locals[bone]) : composition.ParentTag(model) == 0xff
                        ? T6DObjPose.Root(locals[bone])
                        : T6DObjPose.Child(flat[composition.Start(composition.ParentModel(model)) + composition.ParentTag(model)],
                            RootAdjusted(description.Models[model], locals[bone]));
                    flat.Add(pose);
                    var neutral = pose.ToNeutral();
                    var matrix = Matrix4x4.CreateFromQuaternion(neutral.Rotation) * Matrix4x4.CreateTranslation(neutral.Translation);
                    part.Overrides[bone] = new BoneOverride(bone, BoneSpace.Component, matrix, 1);
                }
                // Placement first, then one bulk override publication whose single pose evaluation sees it; a change
                // of only the placement re-evaluates the completed pose.
                bool placementChanged = !part.PlacementPublished || !T6Bits.Equal(placement, part.Placement);
                if (placementChanged)
                {
                    part.Component.SetWorldTransform(placement);
                    part.Placement = placement; part.PlacementPublished = true; ++PlacementWrites;
                }
                bool overridesChanged = !part.OverridesPublished ||
                    !System.Runtime.InteropServices.MemoryMarshal.AsBytes(part.Overrides.AsSpan()).SequenceEqual(
                        System.Runtime.InteropServices.MemoryMarshal.AsBytes(part.PublishedOverrides.AsSpan()));
                if (overridesChanged && part.Overrides.Length != 0)
                {
                    part.Component.SetBoneOverrides(part.Overrides);
                    part.Overrides.CopyTo(part.PublishedOverrides, 0);
                    part.OverridesPublished = true; ++BoneBatches;
                }
                else if (placementChanged || !part.OverridesPublished)
                {
                    part.Component.AnimationInstance.EvaluatePose();
                    part.OverridesPublished = true;
                }
                // Sections follow the hidden-part mask and the composition (fixed for this object): written when the
                // mask changed since the sections were last set.
                if (!part.SectionsPublished || !part.PublishedHiddenParts.AsSpan().SequenceEqual(description.HiddenParts))
                {
                    for (int lod = 0; lod < part.Mesh.Source.Lods.Count; ++lod)
                    {
                        var sections = part.Mesh.Source.Lods[lod].SectionVisibility;
                        if (part.Component.GetSectionCount(lod) != sections.Count) throw new InvalidDataException("DObj section topology mismatch.");
                        for (int section = 0; section < sections.Count; ++section)
                            part.Component.SetSectionVisible(lod, section, sections[section].IsVisible(description.HiddenParts, composition.Start(model)));
                    }
                    description.HiddenParts.CopyTo(part.PublishedHiddenParts, 0);
                    part.SectionsPublished = true;
                }
                publishLighting(part.Component, description.Origin, part.Lighting);
                // A lighting callback can republish or retire this owner. Its newer evaluation
                // owns the components now; the outer pass must not overwrite it or mark it ready.
                if (disposed || !ReferenceEquals(obj.Description, description) ||
                    !objects.TryGetValue(description.Entity, out var current) || !ReferenceEquals(current, obj)) return;
                part.Component.Visible = description.Visible;
            }
            SyncStaticCollision(obj, description);
            obj.Ready = true;
        }
        finally { obj.Scratch.Return(flat); }
    }

    // Only non-animated general/script-mover models receive optional client cosmetic Jolt static collision;
    // T6CmTrace/T6Gjk* continue to use clipMap_t untouched.
    internal static bool SupportsStaticModelCollision(Description description) =>
        description.Type is 0 or 6 && description.AnimatedLocals is null && description.Models.Length > 0;

    WorldPhysicsShape? TryGetStaticCollisionShape(uint header, string modelName)
    {
        if (!EnableStaticModelCollision || world is null || string.IsNullOrEmpty(modelName)) return null;
        if (staticCollisionShapes.TryGetValue(header, out var cached)) return cached;
        try
        {
            if (!world.IsPhysicsModelCollisionAvailable) return null;
            WorldPhysicsShape? shape = null;
            if (!world.TryCapturePhysicsModelCollision(T6ContentPlugin.StaticMeshIdentity(modelName), out shape) &&
                !world.TryCapturePhysicsModelCollision(T6ContentPlugin.SkeletalIdentity(modelName, null), out shape))
            {
                shape = null;
            }
            staticCollisionShapes[header] = shape;
            return shape;
        }
        catch (NotSupportedException) { return null; }
        catch (InvalidOperationException) { return null; }
    }

    void SyncStaticCollision(Object obj, Description description)
    {
        if (!EnableStaticModelCollision || !description.Visible || !SupportsStaticModelCollision(description) ||
            obj.Parts.Count == 0 || world is null)
        {
            DisposeStaticCollision(obj);
            return;
        }
        if (obj.StaticCollisionBody is { IsValid: true } existingBody)
        {
            if (!T6Bits.Equal(obj.StaticCollisionOrigin, description.Origin) ||
                !T6Bits.Equal(obj.StaticCollisionAngles, description.Angles))
            {
                try
                {
                    existingBody.Update(new WorldRigidBodyUpdate
                    {
                        Fields = WorldBodyUpdateFields.Pose,
                        Position = description.Origin,
                        Angles = description.Angles,
                    });
                    obj.StaticCollisionOrigin = description.Origin;
                    obj.StaticCollisionAngles = description.Angles;
                }
                catch (InvalidOperationException) { }
            }
            return;
        }
        var shape = TryGetStaticCollisionShape(description.Models[0].Header, obj.Parts[0].Mesh.Source.Name);
        if (shape is null) return;
        try
        {
            obj.StaticCollisionBody = world.CreateRigidBody(shape, new WorldRigidBodyDescription
            {
                Motion = WorldBodyMotion.Static,
                Layer = WorldBodyLayer.NonMovingObject,
                Position = description.Origin,
                Angles = description.Angles,
                ReplicateMovement = false,
            });
            obj.StaticCollisionOrigin = description.Origin;
            obj.StaticCollisionAngles = description.Angles;
        }
        catch (NotSupportedException) { }
        catch (InvalidOperationException) { }
    }

    static void DisposeStaticCollision(Object obj)
    {
        if (obj.StaticCollisionBody is not { } body) return;
        obj.StaticCollisionBody = null;
        try { body.Dispose(); }
        catch (InvalidOperationException) { }
    }

    // CalcSkelRootBonesWithParent's root adjust (as T6ClientDObjTrace.cs): an attached model with DObjModel offsets turns
    // its root bones by AnglesToAxis(rot) and moves them by trans in the parent tag's space.
    static T6BoneSample RootAdjusted(Model model, T6BoneSample local)
    {
        if (model.Trans == Vector3.Zero && model.Rot == Vector3.Zero) return local;
        Span<float> axis = stackalloc float[9], quat = stackalloc float[4];
        T6.Content.Gsc.GscBuiltinsCommon.AnglesToAxis([model.Rot.X, model.Rot.Y, model.Rot.Z], axis);
        T6.Content.Gsc.GscBuiltinsCommon.AxisToQuat(axis, quat);
        return T6DObjPose.AdjustRoot(local, new Quaternion(quat[0], quat[1], quat[2], quat[3]), model.Trans);
    }

    // Com_GetClientDObj: the DObj CG_PreProcess_GetDObj (0043aaa0) keeps for this incarnation's composition.
    internal bool Has(int entity, int generation) =>
        !disposed && objects.TryGetValue(entity, out var obj) && obj.Description.Generation == generation;

    // DObj.models of that DObj; null without one.
    internal uint[]? Models(int entity, int generation) => Has(entity, generation)
        ? objects[entity].Description.Models.Select(model => model.Header).ToArray() : null;

    internal T6ClientDObjDispatch.Sample Capture(T6ClientDObjDispatch.Request request)
    {
        if (disposed || !objects.TryGetValue(request.Entity, out var obj) || !obj.Ready ||
            obj.Description.Generation != request.Generation) return default;
        if (request.Tag.Length == 0) return new(T6WeaponBoltPose.Result.MissingBone, default);
        bool found = T6WeaponBoltPose.FindBone(obj.Parts.Select(x => TagNames(x.Mesh)),
            request.Tag, out int model, out int bone, out _);
        if (!found) return new(T6WeaponBoltPose.Result.MissingBone, default);
        var component = obj.Parts[model].Component;
        T6EngineAnimationFeatures.EnsureAuthoritativeFullDetail(component);
        return new(T6WeaponBoltPose.Result.Bone,
            T6WeaponBoltPose.Compose(component.GetBoneTransform(bone, BoneSpace.World), Vector3.Zero));
    }

    internal Vector3 CaptureEvaluatedOrigin(int entity, int generation)
    {
        if (disposed || !objects.TryGetValue(entity, out var obj) || !obj.Ready ||
            obj.Description.Generation != generation || obj.Parts.Count == 0)
            throw new InvalidOperationException("Received entity has no completed incarnation-owned DObj pose.");
        return obj.Parts[0].Component.GetWorldLocation();
    }

    internal T6WeaponFxEmitter.CapturedBolt CaptureFxBolt(int entity, int generation, string tag, int temporalBit)
    {
        if (disposed || !objects.TryGetValue(entity, out var obj) || !obj.Ready ||
            obj.Description.Generation != generation) return default;
        // CG_PlayBoltedEffect (0043c800): no bone name, or a name the DObj does not have, bolts to the DObj's root
        // (bone 0x1ff).
        int model = -1, bone = -1, flat = 0x1ff;
        if (tag.Length != 0) T6WeaponBoltPose.FindBone(obj.Parts.Select(x => TagNames(x.Mesh)), tag, out model, out bone, out flat);
        var binding = new T6WeaponBoltPose.Binding(obj, obj.Revision, entity, generation, model, bone, flat, Vector3.Zero);
        return new(true, flat, temporalBit, binding);
    }

    internal T6FxBoltLifecycle.Sample ResolveFxBolt(T6FxBoltLifecycle.Binding binding, int temporalBit)
    {
        if (disposed || binding.OwnerIdentity is not T6WeaponBoltPose.Binding captured ||
            !objects.TryGetValue(captured.Entity, out var obj) || !obj.Ready ||
            !captured.Matches(obj, obj.Revision, captured.Entity, obj.Description.Generation)) return default;
        int flat = binding.Bolt.Bone;
        if (flat == 0x1ff)
            return new(true, temporalBit, T6WeaponBoltPose.BoneFrame(T6WeaponBoltPose.Compose(
                T6ClientDestructibleDObjs.Transform(obj.Description.Origin, obj.Description.Angles), Vector3.Zero)));
        foreach (var part in obj.Parts)
        {
            if ((uint)flat < part.Mesh.Source.Bones.Count)
            {
                T6EngineAnimationFeatures.EnsureAuthoritativeFullDetail(part.Component);
                var pose = T6WeaponBoltPose.Compose(part.Component.GetBoneTransform(flat, BoneSpace.World), Vector3.Zero);
                return new(true, temporalBit, T6WeaponBoltPose.BoneFrame(pose));
            }
            flat -= part.Mesh.Source.Bones.Count;
        }
        return default;
    }

    internal bool OwnsFxBolt(T6FxBoltLifecycle.Binding binding) =>
        binding.OwnerIdentity is T6WeaponBoltPose.Binding captured && captured.Owner is Object;

    // Extractor diagnostic bone_N labels for zero ids are never script tags.
    static string[] TagNames(Mesh mesh) => mesh.Tags;

    // Lighting uses the same evaluated component owner as drawing and tag
    // queries. Caller supplies an actual BSP/light-grid sample for each DObj.
    internal void PublishLighting(Action<CSkeletalMeshComponent, Vector3, T6LightingPublication> publish)
    {
        ArgumentNullException.ThrowIfNull(publish);
        foreach (var obj in objects.Values.Where(x => x.Ready && x.Description.Visible))
            foreach (var part in obj.Parts) publish(part.Component, obj.Description.Origin, part.Lighting);
    }
    // G-B7a: the entity's pose.constantSet as the custom primitive data of every component of its DObj (the retail scene
    // entity carries the copy, R_ScriptableConstantSet 00735900). A null set is the all-zero data.
    internal void PublishShaderConstants(int entity, T6ClientShaderConstantSet? set)
    {
        if (!objects.TryGetValue(entity, out var obj)) return;
        foreach (var part in obj.Parts) T6ClientShaderConstantPublication.Publish(part.Component, set);
    }
    internal void SetVisible(int entity, int generation, bool visible)
    {
        if (!objects.TryGetValue(entity, out var obj) || obj.Description.Generation != generation) return;
        obj.Description = obj.Description with { Visible = visible };
        foreach (var part in obj.Parts) part.Component.Visible = visible;
        SyncStaticCollision(obj, obj.Description);
    }
    internal void Remove(int entity)
    {
        if (!objects.Remove(entity, out var obj)) return;
        Ragdolls?.Release(entity);
        obj.Ready = false;
        DisposeStaticCollision(obj);
        // The hidden sections are the component's own state (the engine keeps them on its entity) and go with it. No
        // separate clear before the release: a clear is a state change, which a retiring world refuses ("the owner has no
        // live world"), and that refusal used to stop this teardown at its first DObj when the match ended (actor OnStop).
        foreach (var part in obj.Parts) part.Component.Dispose();
    }
    internal void Remove(int entity, int generation)
    {
        if (objects.TryGetValue(entity, out var obj) && obj.Description.Generation == generation) Remove(entity);
    }
    internal void Clear() { foreach (int entity in objects.Keys.ToArray()) Remove(entity); }
    public void Dispose()
    {
        if (disposed) return;
        Clear();
        foreach (var shape in staticCollisionShapes.Values)
        {
            if (shape is null) continue;
            try { shape.Dispose(); }
            catch (InvalidOperationException) { }
        }
        staticCollisionShapes.Clear();
        foreach (var mesh in meshes.Values) mesh.Asset.Dispose();
        meshes.Clear();
        disposed = true;
    }
}
