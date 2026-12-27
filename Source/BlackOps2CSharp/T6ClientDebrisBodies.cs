using System.Numerics;
using Ferrite.Managed;
using T6.Content;
using T6.Content.Gsc;
using T6.Content.Loader;

namespace T6.Game;

// Simulation and draw ownership for genuine destructible spawn XModels. This
// is the body/model consumer; the source DynEnt slot admission/fade policy and
// stage event dispatcher remain distinct client owners.
internal sealed class T6ClientDebrisBodies : IDisposable
{
    internal readonly record struct Hit(Vector3 Point, Vector3 Direction, int Mod);
    internal readonly record struct ImpactContact(int DebrisId, ulong SelfBodyId, ulong OtherBodyId,
        Vector3 Point, Vector3 Normal, float Impulse, float NormalSpeed, WorldBodyLayer? LayerOther,
        string SndAliasPrefix = "");
    internal delegate void ApplySourceForce(WorldRigidBody body, T6DestructiblePhysicsCapture.Preset preset, Hit hit);
    internal delegate WorldPhysicsShape CaptureSourceShape(T6DestructiblePhysicsCapture.Model source);
    internal sealed record Receiver(int Id, int OwnerEntity, int OwnerGeneration,
        uint Model, T6SkeletalModel BindGeometry, object Identity, Matrix4x4 Transform);
    sealed record Prepared(uint Model, T6SkeletalModel BindGeometry, T6DestructiblePhysicsCapture.Model Source,
        T6DestructiblePhysicsCapture.BodyProperties Properties, WorldPhysicsShape Shape, SkeletalMesh Mesh);
    sealed class Instance(int id, int ownerEntity, int ownerGeneration, int begin,
        Prepared definition, WorldRigidBody body, CSkeletalMeshComponent draw, int? expireAt = null)
    {
        internal readonly int Id = id;
        internal readonly int OwnerEntity = ownerEntity;
        internal readonly int OwnerGeneration = ownerGeneration;
        internal readonly int Begin = begin;
        internal readonly int? ExpireAt = expireAt;
        internal readonly Prepared Definition = definition;
        internal readonly WorldRigidBody Body = body;
        internal readonly CSkeletalMeshComponent Draw = draw;
        internal readonly T6LightingPublication Lighting = new();
        internal Vector3 LightingOrigin;
        internal bool LightingValid;
        internal bool PosePublished;
        internal bool WasAsleep;
        internal int LastImpactSoundTime = int.MinValue;
        internal List<WorldConstraint>? Constraints;
    }
    sealed record BoltIdentity(int DebrisId);
    const int ContactRingCapacity = 64;
    readonly World world;
    readonly LoadedZone zone;
    readonly CaptureSourceShape captureShape;
    readonly ApplySourceForce applyForce;
    readonly Dictionary<uint, Prepared> models = [];
    readonly HashSet<uint> unsupportedModels = [];
    readonly Dictionary<int, Instance> instances = [];
    readonly Dictionary<ulong, int> bodyToInstanceId = [];
    readonly T6LightGridDvars lightDvars = new();
    readonly T6TextureIdentityCache textureIdentities = new();
    ContactSubscription? contactSubscription;
    WorldContactEvent[]? contactBuffer;
    T6LightGrid? lighting;
    T6ExplicitLightResolver? explicitLights;
    int nextId;
    bool disposed;

    /// <summary>Native debris impact contacts (Begin phase) drained each <see cref="Frame"/> for client impact SFX/FX.</summary>
    internal event Action<ImpactContact>? Impacted;

    internal T6ClientDebrisBodies(World world, LoadedZone zone,
        CaptureSourceShape captureShape, ApplySourceForce applyForce)
    {
        this.world = world; this.zone = zone;
        this.captureShape = captureShape ?? throw new ArgumentNullException(nameof(captureShape));
        this.applyForce = applyForce ?? throw new ArgumentNullException(nameof(applyForce));
        TrySubscribeContacts();
    }

    internal int Count => instances.Count;
    internal bool IsPrepared(uint model) => models.ContainsKey(model);
    internal bool HasContactSubscription => contactSubscription is { IsValid: true };
    internal int SkippedSleepWrites { get; private set; }

    void TrySubscribeContacts()
    {
        if (world is null) return;
        try
        {
            var support = world.Contacts.QuerySupport();
            if (!support.Available) return;
            int capacity = support.MaxCapacity > 0 ? Math.Min(ContactRingCapacity, support.MaxCapacity) : ContactRingCapacity;
            if (capacity < 1) return;
            contactSubscription = world.Contacts.Subscribe(new ContactSubscriptionOptions
            {
                LayerMaskSelf = WorldContacts.LayerBit(WorldBodyLayer.Debris),
                Phases = ContactPhase.Begin,
                Capacity = capacity,
            });
            contactBuffer = new WorldContactEvent[capacity];
        }
        catch (NotSupportedException) { contactSubscription = null; contactBuffer = null; }
        catch (InvalidOperationException) { contactSubscription = null; contactBuffer = null; }
    }

    // Retail gjk_cylinder_t aligns along local +X; Ferrite WorldPhysicsPrimitive.Cylinder aligns along local +Y.
    static readonly Matrix4x4 CylinderYToX = new(
        0, 1, 0, 0,
        -1, 0, 0, 0,
        0, 0, 1, 0,
        0, 0, 0, 1);

    internal static WorldPhysicsShape CaptureCompoundShape(World world, T6DestructiblePhysicsCapture.Model source)
    {
        var primitives = new List<WorldPhysicsPrimitive>(source.Geometry.Count);
        foreach (var geometry in source.Geometry)
        {
            if (geometry.Type == T6DestructiblePhysicsCapture.Kind.Convex)
                primitives.Add(WorldPhysicsPrimitive.ConvexHull(
                    geometry.Points.ToArray(), geometry.LocalToModel, geometry.Contents, geometry.Contents));
            else
                primitives.Add(WorldPhysicsPrimitive.Cylinder(
                    geometry.HalfHeight, geometry.Radius, CylinderYToX * geometry.LocalToModel,
                    geometry.Contents, geometry.Contents));
        }
        return world.CapturePhysicsCompound(primitives);
    }

    // A PhysPreset's mass is the authored mass times Phys_CalcPreset's MassScale 0.001 (t6mp 006e6a7d, c5693c), so retail
    // simulates bodies of 0.001 .. 1 units. The engine's bodies are kilograms (kPhysicsMinBodyMass 0.1 .. 50000): a debris
    // body carries the authored mass (preset * 1000), and its inertia and every force applied to it scale by the same factor,
    // so its velocities are exactly retail's (dv = F / m).
    internal const float PresetMassToKilograms = 1000f;

    internal static void ApplyDynEntForce(WorldRigidBody body, T6DestructiblePhysicsCapture.Preset preset,
        Hit hit, Func<string, float> dvar, Func<int> crtRandom)
    {
        var state = body.ReadState();
        var tx = T6ClientDynEntForces.Capture(preset, hit, state.CenterOfMass, dvar, crtRandom);
        if (tx.DirectForceSum) body.AddForce(tx.Force * PresetMassToKilograms);
        else body.AddForceAtPoint(tx.Force * PresetMassToKilograms, tx.WorldPoint);
        if (tx.AngularVelocityDelta != Vector3.Zero)
            body.SetVelocity(state.LinearVelocity, state.AngularVelocity + tx.AngularVelocityDelta);
    }

    // Precache from authenticated stage spawn models before snapshot events.
    // All source-only limitations must reject here, before publishing a break.
    // fallbackPreset: the geometry of a model without a PhysPreset is captured with it; Spawn's presetOverride is what a body gets.
    internal void Prepare(uint model, T6DestructiblePhysicsCapture.Preset? fallbackPreset = null)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (models.ContainsKey(model)) return;
        var source = T6DestructiblePhysicsCapture.CaptureModel(zone.Database.Memory, model, fallbackPreset: fallbackPreset);
        var properties = T6DestructiblePhysicsCapture.Properties(source);
        var extracted = T6SkeletalExtractor.Extract(zone, model);
        WorldPhysicsShape? shape = null;
        SkeletalMesh? mesh = null;
        try
        {
            shape = captureShape(source);
            using (T6Profile.Scope(T6ProfileScopes.LoadSkeletalDebris)) mesh = world.LoadSkeletalMesh(T6ContentPlugin.SkeletalIdentity(extracted.Name, null));
            if (mesh.LodCount != extracted.Lods.Count)
                throw new InvalidDataException("Debris authored/neutral LOD topology mismatch.");
            models.Add(model, new(model, extracted, source, properties, shape, mesh));
        }
        catch (Exception failure)
        {
            try { DisposePair(mesh, shape); }
            catch (Exception cleanup) { throw new AggregateException(failure, cleanup); }
            throw;
        }
    }

    // Retail PhysPreset.canFloat + buoyancyMin/Max -> Ferrite WorldRigidBody.SetFluid (owner ABI v66).
    // Neutral buoyancy is 1.0; 1.25 floats with ~80% submerged and damped water drag.
    internal const float DefaultDebrisBuoyancy = 1.25f;
    internal const float DefaultDebrisWaterLinearDrag = 2.0f;
    internal const float DefaultDebrisWaterAngularDrag = 1.5f;

    internal static bool TryBuildFluidSettings(
        T6DestructiblePhysicsCapture.Preset preset,
        T6DestructiblePhysicsCapture.BodyProperties properties,
        out FluidSettings settings)
    {
        if (preset.CanFloat == 0)
        {
            settings = FluidSettings.None;
            return false;
        }
        Vector3 size = preset.BuoyancyMax - preset.BuoyancyMin;
        bool validBuoyancyBox = float.IsFinite(size.X) && float.IsFinite(size.Y) && float.IsFinite(size.Z) &&
            size.X > 0f && size.Y > 0f && size.Z > 0f;
        if (!validBuoyancyBox)
            size = properties.BoundsMaximum - properties.BoundsMinimum;
        if (!float.IsFinite(size.X) || !float.IsFinite(size.Y) || !float.IsFinite(size.Z) ||
            size.X <= 0f || size.Y <= 0f || size.Z <= 0f)
        {
            settings = FluidSettings.None;
            return false;
        }
        settings = new FluidSettings(
            Buoyancy: DefaultDebrisBuoyancy,
            LinearDrag: DefaultDebrisWaterLinearDrag,
            AngularDrag: DefaultDebrisWaterAngularDrag,
            HalfExtents: size * 0.5f);
        return true;
    }

    static void TryApplyFluid(World world, WorldRigidBody body,
        T6DestructiblePhysicsCapture.Preset preset, T6DestructiblePhysicsCapture.BodyProperties properties)
    {
        if (!TryBuildFluidSettings(preset, properties, out var fluid)) return;
        try
        {
            if (world.Water.IsAvailable) body.SetFluid(fluid);
        }
        catch (NotSupportedException) { }
        catch (InvalidOperationException) { }
    }

    internal int Spawn(uint model, int ownerEntity, int ownerGeneration, int begin,
        Matrix4x4 transform, Hit hit, int? expireAt = null, T6DestructiblePhysicsCapture.Preset? presetOverride = null)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!models.TryGetValue(model, out var definition))
            throw new InvalidOperationException("Debris XModel has not completed authored physics/render precache.");
        if (presetOverride is not null)
        {
            // The preset of this spawn only: the cached shape and mesh stay owned by the models table.
            var overridden = definition.Source with { Physics = presetOverride };
            definition = definition with { Source = overridden, Properties = T6DestructiblePhysicsCapture.Properties(overridden) };
        }
        var preset = definition.Source.Physics;
        WorldRigidBody? body = null;
        CSkeletalMeshComponent? draw = null;
        try
        {
            body = world.CreateRigidBody(definition.Shape, new WorldRigidBodyDescription
            {
                Motion = WorldBodyMotion.Dynamic, Layer = WorldBodyLayer.Debris,
                Position = transform.Translation, Angles = Angles(transform),
                Mass = preset.Mass * PresetMassToKilograms, Friction = preset.Friction, Restitution = preset.Bounce,
                CenterOfMass = definition.Properties.CenterOfMass, Inertia = definition.Properties.Inertia * PresetMassToKilograms,
                // Phys_ObjCreateAxis does not consume PhysPreset.gravityScale.
                // Buoyancy is configured via WorldRigidBody.SetFluid when PhysPreset.canFloat != 0.
                GravityScale = 1, BuoyancyRequested = false,
                Contents = definition.Source.Contents, GameContents = definition.Source.Contents,
            });
            TryApplyFluid(world, body, preset, definition.Properties);
            applyForce(body, preset, hit);
            draw = world.AddSkeletalMeshComponent(definition.Mesh, transform, false);
            T6EngineAnimationFeatures.ConfigureLod(draw, T6AnimationLodRole.WorldProp);
            int id = checked(++nextId);
            var instance = new Instance(id, ownerEntity, ownerGeneration, begin, definition, body, draw, expireAt);
            PublishLighting(instance, transform.Translation + new Vector3(0, 0, 4));
            instances.Add(id, instance);
            if (body.Id != 0) bodyToInstanceId[body.Id] = id;
            return id;
        }
        catch (Exception failure)
        {
            try { DisposePair(draw, body); }
            catch (Exception cleanup) { throw new AggregateException(failure, cleanup); }
            throw;
        }
    }

    // Retail DynEntCl_CreateEntityModel (0053f430 / t6zm 006dbc20) for CScr_CreateDynEntAndLaunch:
    // clutter dynent with lazy model preparation, impulse launch, and 25 s fade-out retirement.
    internal int? SpawnLaunched(uint model, int beginTime, Matrix4x4 transform, Vector3 launchOrigin, Vector3 force,
        Action<string>? log = null, int fadeDurationMs = 25000)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (model == 0 || unsupportedModels.Contains(model)) return null;
        if (!models.ContainsKey(model))
        {
            try { Prepare(model); }
            catch (Exception ex)
            {
                unsupportedModels.Add(model);
                log?.Invoke($"T6ClientDebrisBodies: skipping launched gib model 0x{model:x8} ({ex.Message})");
                return null;
            }
        }
        return Spawn(model, -1, 0, beginTime, transform, new Hit(launchOrigin, force, 0),
            fadeDurationMs > 0 ? unchecked(beginTime + fadeDurationMs) : null);
    }

    internal T6FxBoltLifecycle.Binding CaptureFxBolt(int debrisId) =>
        new(new T6FxScheduling.Bolt(0x3fe, 0, 0), T6FxScheduling.Frame.Identity, 0, new BoltIdentity(debrisId));

    internal bool OwnsFxBolt(T6FxBoltLifecycle.Binding binding) => binding.OwnerIdentity is BoltIdentity;

    internal T6FxBoltLifecycle.Sample ResolveFxBolt(T6FxBoltLifecycle.Binding binding, int time)
    {
        if (disposed || binding.OwnerIdentity is not BoltIdentity bolt || !TryPose(bolt.DebrisId, out var transform))
            return default;
        var frame = new T6FxScheduling.Frame(transform.Translation, Quaternion.CreateFromRotationMatrix(transform));
        return new T6FxBoltLifecycle.Sample(true, 0, frame);
    }

    internal WorldConstraint? AttachConstraint(int debrisId, ConstraintDescription description)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentNullException.ThrowIfNull(description);
        if (world is null || !instances.TryGetValue(debrisId, out var instance)) return null;
        try
        {
            var support = world.Constraints.QuerySupport();
            if (!support.Available || !support.Supports(description.Kind)) return null;
            var created = world.Constraints.Create(description with
            {
                Attached = instance.Body,
                UserData = (ulong)(uint)debrisId,
            });
            (instance.Constraints ??= []).Add(created);
            return created;
        }
        catch (ArgumentException) { return null; }
        catch (NotSupportedException) { return null; }
        catch (InvalidOperationException) { return null; }
    }

    // Retail phys_effects.cpp (007410d0): phys_impact_fx, phys_impact_intensity_limit (50), phys_impact_distance_cutoff (800).
    internal const int ImpactSoundCooldownMs = 100;
    internal const string DefaultImpactSoundAlias = "phy_impact_default_default";

    internal static bool TrySelectImpactSoundAlias(in ImpactContact contact, Vector3 listenerOrigin,
        bool impactFxEnabled, float intensityLimit, float distanceCutoff, out string alias)
    {
        alias = "";
        if (!impactFxEnabled) return false;
        if (!float.IsFinite(contact.NormalSpeed) || contact.NormalSpeed < MathF.Max(0f, intensityLimit)) return false;
        if (!float.IsFinite(distanceCutoff) || distanceCutoff <= 0f) return false;
        if (Vector3.DistanceSquared(contact.Point, listenerOrigin) > distanceCutoff * distanceCutoff) return false;
        alias = string.IsNullOrWhiteSpace(contact.SndAliasPrefix) ? DefaultImpactSoundAlias : contact.SndAliasPrefix;
        return true;
    }

    internal void Frame(int? currentTime = null)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        DrainContacts(currentTime);
        List<int>? expired = null;
        foreach (var instance in instances.Values)
        {
            if (currentTime is int now && instance.ExpireAt is int expireAt && unchecked(now - expireAt) >= 0)
            {
                (expired ??= []).Add(instance.Id);
                continue;
            }
            var state = instance.Body.ReadState();
            if (state.IsAsleep && instance.PosePublished && instance.WasAsleep)
            {
                ++SkippedSleepWrites;
                continue;
            }
            instance.WasAsleep = state.IsAsleep;
            instance.PosePublished = true;
            instance.Draw.SetWorldTransform(T6ClientDestructibleDObjs.Transform(state.Position, state.Angles));
            Vector3 lightingOrigin = state.Position + new Vector3(0, 0, 4);
            if (!instance.LightingValid || Vector3.DistanceSquared(instance.LightingOrigin, lightingOrigin) >= 4096f)
                PublishLighting(instance, lightingOrigin);
        }
        if (expired is not null)
            foreach (int id in expired)
                Retire(id);
    }

    void DrainContacts(int? currentTime)
    {
        if (contactSubscription is not { IsValid: true } sub || contactBuffer is null) return;
        int count;
        try { count = sub.Read(contactBuffer); }
        catch (InvalidOperationException) { return; }
        var handler = Impacted;
        if (handler is null || count <= 0) return;
        for (int i = 0; i < count; ++i)
        {
            ref readonly var ev = ref contactBuffer[i];
            if ((ev.Phase & ContactPhase.Begin) == 0) continue;
            int debrisId = bodyToInstanceId.TryGetValue(ev.SelfBodyId, out int mapped) ? mapped : 0;
            string sndPrefix = "";
            if (debrisId != 0 && instances.TryGetValue(debrisId, out var inst))
            {
                if (currentTime is int now && inst.LastImpactSoundTime != int.MinValue &&
                    unchecked(now - inst.LastImpactSoundTime) < ImpactSoundCooldownMs)
                    continue;
                if (currentTime is int t) inst.LastImpactSoundTime = t;
                sndPrefix = inst.Definition.Source.Physics.SndAliasPrefix;
            }
            handler(new ImpactContact(debrisId, ev.SelfBodyId, ev.OtherBodyId,
                ev.Point, ev.Normal, ev.Impulse, ev.NormalSpeed, ev.LayerOther, sndPrefix));
        }
    }

    void PublishLighting(Instance instance, Vector3 lightingOrigin)
    {
        if (T6ContentPlugin.LiveSession is not { } session) return;
        lighting ??= new T6LightGrid(session.Database, session.Map);
        explicitLights ??= new T6ExplicitLightResolver(world);
        lightDvars.Sample(lighting, session.Client.ClientDvars, lightingOrigin, false);
        instance.Lighting.Publish(instance.Draw, lighting, textureIdentities, explicitLights);
        instance.LightingOrigin = lightingOrigin;
        instance.LightingValid = lighting.PrimaryLightIndex != 255;
    }

    // The actual DynEnt policy supplies exact identities to retire. A timer or
    // parent-PVS disappearance must not invent a debris death/reuse decision.
    internal bool Retire(int id)
    {
        if (!instances.TryGetValue(id, out var instance)) return false;
        instances.Remove(id);
        if (instance.Body.Id != 0) bodyToInstanceId.Remove(instance.Body.Id);
        DisposeInstance(instance);
        return true;
    }

    internal void Clear()
    {
        var failures = new List<Exception>();
        foreach (int id in instances.Keys.ToArray())
            try { Retire(id); } catch (Exception error) { failures.Add(error); }
        if (failures.Count != 0) throw new AggregateException("Debris instance retirement failed.", failures);
    }

    internal bool TryPose(int id, out Matrix4x4 transform)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!instances.TryGetValue(id, out var instance)) { transform = default; return false; }
        var state = instance.Body.ReadState();
        transform = T6ClientDestructibleDObjs.Transform(state.Position, state.Angles);
        return true;
    }

    // Internal physics IDs are not fabricated retail DObj/dynent IDs. The
    // source DynEnt admission owner maps them to an authenticated mark context.
    internal bool TryReceiver(int id, out Receiver? receiver)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!instances.TryGetValue(id, out var instance)) { receiver = null; return false; }
        var state = instance.Body.ReadState();
        receiver = new(id, instance.OwnerEntity, instance.OwnerGeneration, instance.Definition.Model,
            instance.Definition.BindGeometry, instance,
            T6ClientDestructibleDObjs.Transform(state.Position, state.Angles));
        return true;
    }

    static Vector3 Angles(Matrix4x4 transform)
    {
        Span<float> axis = stackalloc float[9] { transform.M11, transform.M12, transform.M13,
            transform.M21, transform.M22, transform.M23, transform.M31, transform.M32, transform.M33 };
        Span<float> result = stackalloc float[3];
        GscBuiltinsCommon.AxisToAngles(axis, result);
        return new(result[0], result[1], result[2]);
    }

    public void Dispose()
    {
        if (disposed) return;
        var failures = new List<Exception>();
        if (contactSubscription is { } sub)
        {
            contactSubscription = null;
            contactBuffer = null;
            try { sub.Dispose(); } catch (Exception error) { failures.Add(error); }
        }
        try { Clear(); } catch (Exception error) { failures.Add(error); }
        bodyToInstanceId.Clear();
        foreach (var definition in models.Values)
            try { DisposePair(definition.Mesh, definition.Shape); } catch (Exception error) { failures.Add(error); }
        models.Clear(); disposed = true;
        if (failures.Count != 0) throw new AggregateException("Debris owner shutdown failed.", failures);
    }

    static void DisposeInstance(Instance instance)
    {
        List<Exception>? failures = null;
        if (instance.Constraints is { Count: > 0 } constraints)
        {
            foreach (var constraint in constraints)
            {
                try { constraint.Dispose(); }
                catch (Exception error) { (failures ??= []).Add(error); }
            }
            constraints.Clear();
        }
        try { DisposePair(instance.Draw, instance.Body); }
        catch (Exception error) { (failures ??= []).Add(error); }
        if (failures is not null) throw new AggregateException("Debris instance disposal failed.", failures);
    }

    static void DisposePair(IDisposable? first, IDisposable? second)
    {
        Exception? firstFailure = null;
        try { first?.Dispose(); } catch (Exception error) { firstFailure = error; }
        try { second?.Dispose(); }
        catch (Exception error)
        {
            if (firstFailure is not null) throw new AggregateException(firstFailure, error);
            throw;
        }
        if (firstFailure is not null) throw new AggregateException(firstFailure);
    }
}
