using System.Numerics;
using Ferrite.Managed;
using T6.Content;
using T6.Content.Loader;

namespace T6.Game;

// Actual client DObj producer: authored model assets and all-LOD per-instance
// section admission. The immutable mesh is shared; no bone transforms are
// scaled or destroyed to approximate hidden geometry.
internal sealed class T6ClientDestructibleDObjs(World world, LoadedZone zone) : IDisposable
{
    sealed record Mesh(SkeletalMesh Asset, T6SkeletalModel Source);
    sealed class DObj(int generation, uint model, Mesh mesh, CSkeletalMeshComponent component)
    {
        internal readonly int Generation = generation;
        internal readonly uint Model = model;
        internal readonly Mesh Mesh = mesh;
        internal readonly CSkeletalMeshComponent Component = component;
        internal readonly T6LightingPublication Lighting = new();
    }
    readonly Dictionary<uint, Mesh> meshes = [];
    readonly Dictionary<int, DObj> objects = [];
    readonly T6LightGridDvars lightDvars = new();
    readonly T6TextureIdentityCache textureIdentities = new();
    T6LightGrid? lighting;
    T6ExplicitLightResolver? explicitLights;
    bool disposed;

    internal void Publish(int entity, int generation, uint model, ReadOnlySpan<uint> hiddenParts,
        Vector3 origin, Vector3 angles)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (model == 0 || hiddenParts.Length != 5) throw new InvalidDataException("Invalid destructible DObj model/mask.");
        if (objects.TryGetValue(entity, out var existing) && (existing.Generation != generation || existing.Model != model))
        { Remove(entity, existing.Generation); existing = null; }
        if (existing is null)
        {
            if (!meshes.TryGetValue(model, out var mesh))
            {
                // All zone objects resolve through the same authenticated database.
                var source = T6SkeletalExtractor.Extract(zone, model);
                SkeletalMesh asset;
                using (T6Profile.Scope(T6ProfileScopes.LoadSkeletalDestructible)) asset = world.LoadSkeletalMesh(T6ContentPlugin.SkeletalIdentity(source.Name, null));
                if (asset.LodCount != source.Lods.Count)
                { asset.Dispose(); throw new InvalidDataException("Destructible authored/neutral LOD mismatch."); }
                mesh = new(asset, source); meshes.Add(model, mesh);
            }
            var component = world.AddSkeletalMeshComponent(mesh.Asset, Matrix4x4.Identity, false);
            T6EngineAnimationFeatures.ConfigureLod(component, T6AnimationLodRole.WorldProp);
            existing = new(generation, model, mesh, component); objects.Add(entity, existing);
        }
        existing.Component.SetWorldTransform(Transform(origin, angles));
        PublishLighting(existing.Component, origin + new Vector3(0, 0, 4), existing.Lighting);
        for (int lod = 0; lod < existing.Mesh.Source.Lods.Count; ++lod)
        {
            var sections = existing.Mesh.Source.Lods[lod].SectionVisibility;
            if (existing.Component.GetSectionCount(lod) != sections.Count)
                throw new InvalidDataException("Destructible authored/neutral section topology mismatch.");
            for (int section = 0; section < sections.Count; ++section)
                existing.Component.SetSectionVisible(lod, section, sections[section].IsVisible(hiddenParts));
        }
    }

    void PublishLighting(CSkeletalMeshComponent component, Vector3 lightingOrigin, T6LightingPublication publication)
    {
        if (T6ContentPlugin.LiveSession is not { } session) return;
        lighting ??= new T6LightGrid(session.Database, session.Map);
        explicitLights ??= new T6ExplicitLightResolver(world);
        lightDvars.Sample(lighting, session.Client.ClientDvars, lightingOrigin, false);
        publication.Publish(component, lighting, textureIdentities, explicitLights);
    }

    sealed record BoltIdentity(int Entity, int Generation, ushort BoneName);

    internal Matrix4x4? BoneWorldTransform(int entity, int generation, ushort boneName)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (boneName == 0 || !objects.TryGetValue(entity, out var obj) || obj.Generation != generation) return null;
        if (!T6ServerGame.XModelBoneIndex(zone.Database.Memory, obj.Model, boneName, out int index)) return null;
        T6EngineAnimationFeatures.EnsureAuthoritativeFullDetail(obj.Component);
        return obj.Component.GetBoneTransform(index, BoneSpace.World);
    }

    internal T6FxBoltLifecycle.Binding? CaptureFxBolt(int entity, int generation, ushort boneName)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (boneName == 0 || !objects.TryGetValue(entity, out var obj) || obj.Generation != generation) return null;
        if (!T6ServerGame.XModelBoneIndex(zone.Database.Memory, obj.Model, boneName, out int index)) return null;
        return new T6FxBoltLifecycle.Binding(
            new T6FxScheduling.Bolt(entity, index, 0),
            T6FxScheduling.Frame.Identity,
            0,
            new BoltIdentity(entity, generation, boneName));
    }

    internal bool OwnsFxBolt(T6FxBoltLifecycle.Binding binding) => binding.OwnerIdentity is BoltIdentity;

    internal T6FxBoltLifecycle.Sample ResolveFxBolt(T6FxBoltLifecycle.Binding binding)
    {
        if (disposed || binding.OwnerIdentity is not BoltIdentity id) return default;
        if (BoneWorldTransform(id.Entity, id.Generation, id.BoneName) is not { } transform) return default;
        var frame = new T6FxScheduling.Frame(transform.Translation, Quaternion.CreateFromRotationMatrix(transform));
        return new T6FxBoltLifecycle.Sample(true, 0, frame);
    }

    // Source AnglesToAxis: row vectors +X forward/+Y left/+Z up, in degrees.
    internal static Matrix4x4 Transform(Vector3 origin, Vector3 angles)
    {
        Span<float> axis = stackalloc float[9];
        T6.Content.Gsc.GscBuiltinsCommon.AnglesToAxis([angles.X, angles.Y, angles.Z], axis);
        return new(axis[0], axis[1], axis[2], 0, axis[3], axis[4], axis[5], 0,
            axis[6], axis[7], axis[8], 0, origin.X, origin.Y, origin.Z, 1);
    }

    internal void Remove(int entity, int generation)
    {
        if (!objects.TryGetValue(entity, out var obj) || obj.Generation != generation) return;
        // The component's hidden sections go with it (see T6ClientModelScene.Remove): no clear on a retiring world.
        obj.Component.Dispose(); objects.Remove(entity);
    }
    internal void SetVisible(int entity, int generation, bool visible)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (objects.TryGetValue(entity, out var obj) && obj.Generation == generation) obj.Component.Visible = visible;
    }
    public void Dispose()
    {
        if (disposed) return;
        foreach (var item in objects.ToArray()) Remove(item.Key, item.Value.Generation);
        foreach (var mesh in meshes.Values) mesh.Asset.Dispose();
        meshes.Clear(); disposed = true;
    }
}
