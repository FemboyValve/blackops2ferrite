using System.Numerics;
using Ferrite.Managed;
using T6.Content;
using T6.Content.Gsc;
using T6.Content.Loader;
using static T6.Game.T6FxEvaluation;
using static T6.Game.T6FxScheduling;

namespace T6.Game;

// FX_DrawElem_Model0080e1e0. Model particles retain their actual authored
// XModel/materials; sprite color/exposure is not an input to this source draw.
internal sealed class T6FxModelScene : IDisposable
{
    internal readonly record struct Placement(uint Model, Frame Pose, float Scale, uint RenderFlags);
    readonly record struct Identity(int Effect, int Definition, byte Sequence, int Begin);
    readonly World world;
    readonly T6FxGraph graph;
    readonly T6FxMotion motion;
    readonly T6LiveSession session;
    readonly T6LightGrid lighting;
    readonly T6ExplicitLightResolver explicitLights;
    readonly Dictionary<uint, string> names;
    readonly Dictionary<uint, SkeletalMesh> meshes = [];
    readonly T6LightGridDvars lightDvars = new();
    readonly T6TextureIdentityCache textureIdentities = new();
    sealed class Instance(uint model, CSkeletalMeshComponent component)
    {
        internal readonly T6LightingPublication Lighting = new();
        internal readonly uint Model = model;
        internal readonly CSkeletalMeshComponent Component = component;
        internal bool LightingValid;
        internal Vector3 LightingOrigin;
    }
    readonly Dictionary<Identity, Instance> instances = [];
    bool disposed, retiring;

    // Actual client00771e10 replaces projection near independently of FOV;
    // depth range is selected independently too. Source depthHackNear is .1.
    // FirstPersonViewModel changes camera/FOV/ownership too and is not a substitute.
    internal Action<CSkeletalMeshComponent, float>? ApplySourceDepthHack;
    internal Func<T6FxRuntime.ElementFrame, Frame>? PhysicsPose;

    internal T6FxModelScene(World world, T6LiveSession session, T6FxGraph graph, T6FxMotion motion)
    {
        this.world = world; this.session = session; this.graph = graph; this.motion = motion;
        names = CaptureModelNames(session.Database.Memory, graph);
        lighting = new(session.Database, session.Map);
        explicitLights = new(world);
    }

    internal static Dictionary<uint, string> CaptureModelNames(XMemory memory, T6FxGraph graph)
    {
        var result = new Dictionary<uint, string>();
        foreach (uint header in graph.Effects.Values.SelectMany(effect => effect.Elements)
            .Where(element => element.Type == 7).SelectMany(element => element.AssetVisuals).Distinct())
        {
            if (header == 0) continue;
            string name = memory.CString(memory.U32(header));
            if (name.Length == 0) continue;
            result.Add(header, name);
        }
        return result;
    }

    internal static uint RenderFlags(uint definitionFlags, ushort effectFlags, bool infrared) =>
        (definitionFlags & 0x1000) << 18 | ((effectFlags & 2) != 0 ? 64u : 0) |
        (infrared && (definitionFlags & 0x20000) != 0 ? 128u : 0);
    // R_RenderScene -> R_SetupWorldSurfacesDpvs(...,0x41).
    internal static bool NormalCameraVisible(uint flags) => (flags & 0x41) == 0;
    // R_AllocModelLighting0075fc80 retains the element's cached handle only
    // while its primaryLightIndex is valid and displacementSq is below4096.
    internal static bool ResampleLighting(bool valid, Vector3 previous, Vector3 current)
    {
        float dy = previous.Y-current.Y, dx = previous.X-current.X, dz = previous.Z-current.Z;
        return !valid || 4096 <= dy*dy + dx*dx + dz*dz;
    }

    internal static float RotationElapsed(float elapsed, int life, int atRestFraction)
    {
        float stopped = atRestFraction * (float)life * BitConverter.UInt32BitsToSingle(0x3b808081);
        float delta = elapsed - stopped;
        if (delta > 0)
            return delta < 300 ? elapsed - delta * delta * BitConverter.UInt32BitsToSingle(0x3ada740e) : stopped + 150;
        return elapsed;
    }

    // Real client643c60 uses radians and x87 fsincos rounded to float, then
    // scalar SSE products. Preserve its basis and addition order.
    internal static Frame Pose(T6FxGraph.Element definition, int seed, float elapsed, int life,
        int atRestFraction, Orientation orientation, Vector3 origin)
    {
        float time = RotationElapsed(elapsed, life, atRestFraction);
        float Angle(int lane) => definition.AngularVelocity[lane].Sample(T6FxRandom.Float(seed + 3 + lane)) * time +
            definition.SpawnAngles[lane].Sample(T6FxRandom.Float(seed + 12 + lane));
        float pitch = Angle(0), yaw = Angle(1), roll = Angle(2);
        float cp = (float)Math.Cos(pitch), sp = (float)Math.Sin(pitch);
        float cy = (float)Math.Cos(yaw), sy = (float)Math.Sin(yaw);
        float cr = (float)Math.Cos(roll), sr = (float)Math.Sin(roll);
        Vector3 Rotate(float x, float y, float z) => new(
            orientation.Right.X * y + orientation.Forward.X * x + orientation.Up.X * z,
            orientation.Right.Y * y + orientation.Forward.Y * x + orientation.Up.Y * z,
            orientation.Right.Z * y + orientation.Forward.Z * x + orientation.Up.Z * z);
        Vector3 forward = Rotate(cp * cy, cp * sy, -sp);
        Vector3 right = Rotate(sr * sp * cy - cr * sy, sr * sp * sy + cr * cy, sr * cp);
        Vector3 up = Rotate(cr * sp * cy + sr * sy, cr * sp * sy - sr * cy, cr * cp);
        Span<float> axis = stackalloc float[9] { forward.X, forward.Y, forward.Z,
            right.X, right.Y, right.Z, up.X, up.Y, up.Z };
        Span<float> quat = stackalloc float[4];
        GscBuiltinsCommon.AxisToQuat(axis, quat);
        return new(origin, new(quat[0], quat[1], quat[2], quat[3]));
    }

    internal static Placement? Evaluate(T6FxGraph.Effect effect, T6FxGraph.Element definition,
        T6FxRuntime.ElementFrame frame, int time, int atRestFraction, bool infrared,
        Func<T6FxRuntime.ElementFrame, Frame>? physicsPose = null)
    {
        float elapsed = time - frame.Begin;
        var visual = T6FxEvaluation.Evaluate(definition.Visuals, definition.VisualIntervals, definition.Flags,
            frame.Seed, elapsed / frame.Life, frame.Life, definition.InitialRotation);
        if (visual.Scale == 0) return null; // Negative scales remain source-valid.
        var orientation = T6FxMotion.Orientation(definition, frame.EffectSpawnFrame, frame.CurrentFrame, frame.Seed);
        Frame pose = Pose(definition, frame.Seed, elapsed, frame.Life, atRestFraction, orientation, frame.Origin);
        if ((definition.Flags & 0x8000000) != 0)
            pose = (physicsPose ?? throw new NotSupportedException("T6 Type7 physics requires its actual Phys_ObjGetPosition owner."))(frame);
        return new(definition.AssetVisuals[VisualIndex(frame.Seed, definition.AssetVisuals.Length)], pose,
            visual.Scale, RenderFlags(definition.Flags, effect.Flags, infrared));
    }

    internal void Preflight(T6FxGraph.Effect effect, T6FxGraph.Element definition, bool infrared)
    {
        ObjectDisposedException.ThrowIf(retiring || disposed, this);
        uint flags = RenderFlags(definition.Flags, effect.Flags, infrared);
        if ((definition.Flags & 0x8000000) != 0 && PhysicsPose is null)
            throw new NotSupportedException("T6 Type7 physics requires its actual Phys_ObjGetPosition owner.");
        if (!NormalCameraVisible(flags)) return;
        if ((flags & 128) != 0)
            throw new NotSupportedException("T6 infrared model FX requires the captured thermalMaterial/infraredWhite owner.");
        if ((flags & 0x40000000) != 0 && ApplySourceDepthHack is null)
            throw new NotSupportedException("T6 model FX requires scene FOV, source near .1 and independent foreground depth range.");
        foreach (uint model in definition.AssetVisuals) _ = Mesh(model);
    }

    SkeletalMesh Mesh(uint header)
    {
        if (meshes.TryGetValue(header, out var mesh)) return mesh;
        if (!names.TryGetValue(header, out string? name))
            throw new InvalidDataException("T6 selected model FX has an absent or unnamed captured XModel.");
        string identity = T6ContentPlugin.SkeletalIdentity(name);
        bool loaded;
        using (T6Profile.Scope(T6ProfileScopes.LoadSkeletalFxmodel)) loaded = world.TryLoadSkeletalMesh(identity, out mesh);
        if (!loaded || mesh is null)
            throw new InvalidOperationException($"T6 authored model FX asset unavailable: {identity}.");
        meshes.Add(header, mesh); return mesh;
    }

    internal void Update(T6FxRuntime.Publication publication, bool infrared)
    {
        ObjectDisposedException.ThrowIf(retiring || disposed, this);
        var pending = pendingScratch; pending.Clear();
        T6FxGraph.Effect? effect = null; // the elements of an effect are listed together
        foreach (ref readonly var frame in publication.ElementSpan)
        {
            if (effect is null || effect.Header != frame.Header) effect = graph[frame.Header];
            var definition = effect.Elements[frame.Definition];
            if (definition.Type != 7 || frame.Life <= 0) continue;
            Preflight(effect, definition, infrared);
            var placement = Evaluate(effect, definition, frame, publication.Time, motion.AtRestFraction(frame), infrared, PhysicsPose);
            if (placement is not { } value || !NormalCameraVisible(value.RenderFlags)) continue;
            pending.Add((new(frame.Effect, frame.Definition, frame.Sequence, frame.Begin), value));
        }
        var live = liveScratch; live.Clear();
        for (int pendingIndex = 0; pendingIndex < pending.Count; ++pendingIndex)
        {
            var (key, placement) = pending[pendingIndex];
            live.Add(key);
            if (instances.TryGetValue(key, out var old) && old.Model != placement.Model)
            { old.Component.Dispose(); instances.Remove(key); }
            if (!instances.TryGetValue(key, out var resource))
            {
                var component = world.AddSkeletalMeshComponent(Mesh(placement.Model), Matrix4x4.Identity, false);
                component.Visible = false;
                instances.Add(key, resource = new(placement.Model, component));
            }
            if ((placement.RenderFlags & 0x40000000) != 0) ApplySourceDepthHack!(resource.Component, .1f);
            Matrix4x4 transform = Matrix4x4.CreateScale(placement.Scale) * Matrix4x4.CreateFromQuaternion(placement.Pose.Rotation);
            transform.Translation = placement.Pose.Origin;
            resource.Component.SetWorldTransform(transform);
            // R_FilterXModelIntoScene721870 adds four source units to lighting
            // origin and supplies toleranceSq4096. No FX vertex tint is applied.
            Vector3 lightingOrigin = placement.Pose.Origin + new Vector3(0, 0, 4);
            if (ResampleLighting(resource.LightingValid, resource.LightingOrigin, lightingOrigin))
            {
                var dvars = session.Client.ClientDvars;
                lightDvars.Sample(lighting, dvars, lightingOrigin, false);
                resource.Lighting.Publish(resource.Component, lighting, textureIdentities, explicitLights);
                resource.LightingValid = lighting.PrimaryLightIndex != 255;
                resource.LightingOrigin = lightingOrigin;
            }
            resource.Component.Visible = true;
        }
        retireScratch.Clear();
        foreach (var key in instances.Keys)
            if (!live.Contains(key)) retireScratch.Add(key);
        for (int i = 0; i < retireScratch.Count; ++i)
        { instances[retireScratch[i]].Component.Dispose(); instances.Remove(retireScratch[i]); }
        retireScratch.Clear(); pending.Clear(); live.Clear();
    }
    // Per-frame scratch of Update, cleared at each use and never retained across calls.
    readonly List<(Identity Identity, Placement Placement)> pendingScratch = [];
    readonly HashSet<Identity> liveScratch = [];
    readonly List<Identity> retireScratch = [];

    internal void Clear()
    {
        var errors = Release(instances, resource => resource.Component.Dispose());
        if (errors.Count != 0) throw new AggregateException("Model FX instance retirement failed.", errors);
    }
    // Remove only successfully released capabilities. Failure must not orphan
    // later resources or discard the one capability required for a retry.
    internal static List<Exception> Release<TKey, TValue>(Dictionary<TKey, TValue> resources,
        Action<TValue> release) where TKey : notnull
    {
        var errors = new List<Exception>();
        foreach (var entry in resources.ToArray())
        {
            try { release(entry.Value); resources.Remove(entry.Key); }
            catch (Exception error) { errors.Add(error); }
        }
        return errors;
    }
    public void Dispose()
    {
        if (disposed) return;
        retiring = true;
        var errors = Release(instances, resource => resource.Component.Dispose());
        // A retained component still depends on its captured mesh. Release all
        // independent meshes, preserving exactly those needed by failed owners.
        var needed = instances.Values.Select(instance => instance.Model).ToHashSet();
        foreach (var entry in meshes.ToArray())
        {
            if (needed.Contains(entry.Key)) continue;
            try { entry.Value.Dispose(); meshes.Remove(entry.Key); }
            catch (Exception error) { errors.Add(error); }
        }
        disposed = instances.Count == 0 && meshes.Count == 0;
        if (errors.Count != 0) throw new AggregateException("Model FX retirement failed.", errors);
    }
}
