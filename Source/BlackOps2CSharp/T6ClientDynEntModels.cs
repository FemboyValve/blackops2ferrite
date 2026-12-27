using System.Numerics;
using static T6.Game.T6FxScheduling;

namespace T6.Game;

// The production adapter must own actual physics, renderer linking and burn
// constants. Mandatory operations prevent a pool transaction from certifying
// an acknowledged break whose corresponding resources were never produced.
internal interface IT6ClientDynEntModelResources
{
    void Prepare(uint model);
    object Create(ushort absoluteId, uint model, int ownerEntity, int ownerGeneration, int begin,
        Matrix4x4 transform, T6ClientDebrisBodies.Hit hit, T6DestructiblePhysicsCapture.Preset? presetOverride);
    Frame CompletedPose(object resource);
    bool HasPhysics(object resource);
    void RecreatePhysics(object resource);
    void DestroyPhysics(object resource);
    void Unlink(object resource);
    void PublishBurn(object resource, float amount);
}

// Extra model DynEnt ownership. Placed/brush DynEnts require their distinct
// authored lists and are not admitted through this256-slot source pool.
internal sealed class T6ClientDynEntModels : IDisposable
{
    internal sealed class Instance(ushort id, uint model, object resource, Frame pose)
    {
        internal readonly ushort Id = id;
        internal readonly uint Model = model;
        internal readonly object Resource = resource;
        internal Frame Pose = pose;
        internal ushort Flags = 3, BurnTime, FadeTime;
        internal int Health;
    }
    readonly record struct Fade(ushort Id, int Begin);
    readonly record struct Burn(ushort Id, int Effect);
    readonly Instance?[] slots = new Instance?[256];
    readonly Frame[] retainedPoses = new Frame[256];
    readonly ushort[] fadeTimes = new ushort[256];
    readonly List<Fade> fades = new(32);
    readonly List<Burn> burns = new(16);
    readonly HashSet<uint> prepared = [];
    readonly IT6ClientDynEntModelResources resources;
    readonly T6FxRuntime effects;
    readonly Func<int> time, spawnedLimit;
    readonly Func<bool> splitScreen;
    readonly Func<IReadOnlyList<Vector3>> activeViewOrigins;
    readonly uint burnDefinition;
    readonly ushort originalCount;
    ushort highWatermark;
    int count;
    bool disposed;

    internal T6ClientDynEntModels(ushort originalCount, IT6ClientDynEntModelResources resources,
        T6FxRuntime effects, uint burnDefinition, Func<int> time, Func<int> spawnedLimit,
        Func<bool> splitScreen, Func<IReadOnlyList<Vector3>> activeViewOrigins)
    {
        if (originalCount > ushort.MaxValue - 256)
            throw new InvalidDataException("Source DynEnt model count cannot represent its256 extra slots.");
        this.originalCount = originalCount; highWatermark = originalCount;
        this.resources = resources ?? throw new ArgumentNullException(nameof(resources));
        this.effects = effects ?? throw new ArgumentNullException(nameof(effects));
        this.burnDefinition = burnDefinition;
        this.time = time ?? throw new ArgumentNullException(nameof(time));
        this.spawnedLimit = spawnedLimit ?? throw new ArgumentNullException(nameof(spawnedLimit));
        this.splitScreen = splitScreen ?? throw new ArgumentNullException(nameof(splitScreen));
        this.activeViewOrigins = activeViewOrigins ?? throw new ArgumentNullException(nameof(activeViewOrigins));
    }

    internal int Count => count;
    internal ushort HighWatermark => highWatermark;
    internal int BurningCount => burns.Count;
    internal int FadingCount => fades.Count;
    internal void Prepare(uint model)
    { ObjectDisposedException.ThrowIf(disposed, this); resources.Prepare(model); prepared.Add(model); }

    internal ushort Spawn(uint model, int ownerEntity, int ownerGeneration, int begin,
        Matrix4x4 transform, T6ClientDebrisBodies.Hit hit, T6DestructiblePhysicsCapture.Preset? presetOverride = null)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!prepared.Contains(model)) throw new InvalidOperationException("DynEnt model must complete source resource precache before admission.");
        int limit = spawnedLimit();
        if (splitScreen()) limit /= 2; // Actual client008049d1..e1.
        if (limit < count) { CleanupOldModels(); if (count == 256) return ushort.MaxValue; }
        int slot = Array.FindIndex(slots, item => item == null);
        if (slot < 0)
            throw new InvalidDataException("Source DynEnt admission returned an unowned257th slot; no resource may be published.");
        ushort id = checked((ushort)(originalCount + slot));
        object resource = resources.Create(id, model, ownerEntity, ownerGeneration, begin, transform, hit, presetOverride);
        try
        {
            Frame pose = resources.CompletedPose(resource);
            slots[slot] = new(id, model, resource, pose);
            retainedPoses[slot] = pose;
            fadeTimes[slot] = 0;
            ++count;
            if (id == highWatermark) ++highWatermark;
            return id;
        }
        catch
        {
            try { resources.DestroyPhysics(resource); }
            finally { resources.Unlink(resource); }
            throw;
        }
    }

    internal Instance Require(ushort id)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        int slot = id - originalCount;
        if ((uint)slot >= 256 || slots[slot] is not { } instance)
            throw new InvalidOperationException("DynEnt id does not own a current extra model incarnation.");
        return instance;
    }

    internal T6FxBoltLifecycle.Binding CaptureBolt(ushort id) =>
        T6FxBoltLifecycle.Binding.DynEnt(id, Require(id));

    internal void InheritBurnTime(ushort id, ushort sourceBurnTime) => Require(id).BurnTime = sourceBurnTime;

    internal T6FxBoltLifecycle.Sample ResolveBolt(T6FxBoltLifecycle.Binding binding, int _)
    {
        if (disposed || binding.AttachmentKind != T6FxBoltLifecycle.Kind.DynEnt ||
            binding.OwnerIdentity is not Instance captured || binding.Bolt.Bone != captured.Id) return default;
        int slot = captured.Id - originalCount;
        if ((uint)slot >= 256 || !ReferenceEquals(slots[slot], captured)) return default;
        return new(true, 0, resources.CompletedPose(captured.Resource));
    }

    internal void Destroy(ushort id)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        int slot = id - originalCount;
        if ((uint)slot >= 256) throw new ArgumentOutOfRangeException(nameof(id));
        var instance = slots[slot];
        if (instance != null)
        {
            instance.Flags = 0; instance.Health = -1;
            retainedPoses[slot] = resources.CompletedPose(instance.Resource);
            resources.DestroyPhysics(instance.Resource);
        }
        RemoveFade(id);
        StopBurn(id);
        if (instance != null) resources.Unlink(instance.Resource);
        slots[slot] = null;
        if (id == highWatermark - 1) --highWatermark;
        --count;
    }

    void CleanupOldModels()
    {
        var views = activeViewOrigins();
        float greatest = 0;
        int selected = -1;
        for (int slot = 0; slot < highWatermark - originalCount; ++slot)
        {
            float closest = float.MaxValue;
            var pose = slots[slot] is { } instance ? resources.CompletedPose(instance.Resource) : retainedPoses[slot];
            foreach (var view in views)
            {
                float x = view.X - pose.Origin.X, y = view.Y - pose.Origin.Y, z = view.Z - pose.Origin.Z;
                float distance = (y * y + x * x) + z * z;
                if (closest - distance >= 0) closest = distance;
            }
            if (greatest < closest) { greatest = closest; selected = slot; }
        }
        if (selected < 0) return;
        // The unchanged routine scans retained holes too. Destroy still
        // updates the source counter when that already-unlinked row wins.
        // Its cleared physObjId/link state owns no second resource to destroy.
        Destroy(checked((ushort)(originalCount + selected)));
    }

    internal void SetFadeOut(ushort id)
    {
        _ = Require(id);
        int now = time();
        if (fades.Count < 32) { fades.Add(new(id, now)); return; }
        int greatest = -1000000, selected = 0;
        for (int index = 0; index < fades.Count; ++index)
        {
            int age = unchecked(now - fades[index].Begin);
            if (greatest < age) { greatest = age; selected = index; }
        }
        if (greatest <= -1000000) return;
        ushort previous = fades[selected].Id;
        fades[selected] = new(id, now);
        Destroy(previous);
    }

    void RemoveFade(ushort id)
    {
        for (int index = 0; index < fades.Count; ++index)
            if (fades[index].Id == id) { fades[index] = fades[^1]; fades.RemoveAt(fades.Count - 1); }
    }

    internal void SetBurning(ushort id, bool burning)
    {
        var instance = Require(id);
        if (burning)
        {
            if ((instance.Flags & 8) != 0)
            {
                if (!resources.HasPhysics(instance.Resource) && instance.Health < -50)
                    resources.RecreatePhysics(instance.Resource);
                return;
            }
            int handle = effects.PlayBolted(burnDefinition, time(), CaptureBolt(id));
            if (effects.Inspect(handle) == null) return;
            instance.Flags |= 8;
            if (burns.Count > 15)
            { effects.ThroughWithEffect(burns[0].Effect); burns[0] = new(id, handle); }
            else burns.Add(new(id, handle));
            return;
        }
        StopBurn(id);
        instance.Flags &= 0xfff7;
    }

    void StopBurn(ushort id)
    {
        for (int index = 0; index < burns.Count; ++index)
            if (burns[index].Id == id)
            {
                effects.ThroughWithEffect(burns[index].Effect);
                burns[index] = burns[^1]; burns.RemoveAt(burns.Count - 1);
            }
    }

    internal void Frame()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        for (int index = 0; index < burns.Count; ++index)
        {
            var burn = burns[index]; var instance = Require(burn.Id);
            var effect = effects.InspectReplay(burn.Effect);
            bool remove = effect == null;
            if (effect is { } live)
            {
                int age = unchecked(live.Last - live.Begin);
                int product = unchecked(burn.Id * 0xd431);
                int phase = unchecked(product / 5000 * 5000 - product + age - 2001);
                if ((uint)phase < 499 && !resources.HasPhysics(instance.Resource)) resources.RecreatePhysics(instance.Resource);
                if (instance.BurnTime < age)
                { instance.BurnTime = unchecked((ushort)age); if (instance.BurnTime > 30000) instance.BurnTime = 30000; }
                if (age > 5000 && (burns.Count > 4 || age > 20000))
                { effects.ThroughWithEffect(burn.Effect); remove = true; }
            }
            if (remove)
            { burns[index] = burns[^1]; burns.RemoveAt(burns.Count - 1); instance.Flags &= 0xfff7; }
        }
        int now = time();
        for (int index = 0; index < fades.Count; ++index)
        {
            var fade = fades[index]; int age = unchecked(now - fade.Begin);
            if (age <= 25000) continue;
            int slot = fade.Id - originalCount;
            ushort fadeTime = unchecked((ushort)(age - 25000));
            fadeTimes[slot] = fadeTime;
            if (slots[slot] is { } instance) instance.FadeTime = fadeTime;
            if (fadeTime > 1000) Destroy(fade.Id);
        }
        foreach (var instance in slots)
            if (instance != null)
            {
                instance.Pose = resources.CompletedPose(instance.Resource);
                retainedPoses[instance.Id - originalCount] = instance.Pose;
                float amount = Math.Clamp(instance.BurnTime * BitConverter.Int32BitsToSingle(0x3951b717), 0, 1);
                resources.PublishBurn(instance.Resource, amount);
            }
    }

    internal void Clear()
    {
        var failures = new List<Exception>();
        foreach (var instance in slots.ToArray())
            if (instance != null) try { Destroy(instance.Id); } catch (Exception failure) { failures.Add(failure); }
        if (failures.Count != 0) throw new AggregateException("DynEnt extra model retirement failed.", failures);
        highWatermark = originalCount; count = 0; fades.Clear(); burns.Clear();
        Array.Clear(retainedPoses); Array.Clear(fadeTimes);
    }
    public void Dispose() { if (disposed) return; Clear(); disposed = true; }
}
