using System.Numerics;
using Ferrite.Managed;
using T6.Content.Loader;

namespace T6.Game;

// Composite for retail client destructibles (CG_DestructibleUpdate / CG_DestructibleDamage /
// CG_DestructibleBreakPiece, Game/Shared/src/Misc/destructible.cpp): skeletal DObjs, marks,
// debris rigid bodies, stage FX and audio.
internal sealed class T6ClientDestructiblePresentation : IT6ClientDestructiblePresentation, IDisposable
{
    readonly XMemory zone;
    readonly T6ClientDestructibleDObjs objects;
    readonly T6FxMarkPool marks;
    readonly T6ClientDestructibleDebrisStages debris;
    readonly T6FxRuntime effects;
    readonly Func<XMemory> clientMemory;
    readonly Func<int> clientTime;
    readonly Action<int, string, Vector3>? playSound;
    readonly Func<float>? damageSfxThreshold;
    readonly Dictionary<int, int> generations = [];
    readonly HashSet<uint> prepared = [];
    uint holdrand;

    internal T6ClientDestructiblePresentation(World world, LoadedZone zone,
        T6FxMarkPool marks, T6ClientDestructibleDebrisStages debris, T6FxRuntime sharedEffects,
        Func<XMemory> clientMemory, Func<int> clientTime, uint sourceRandomSeed,
        Action<int, string, Vector3>? playSound = null, Func<float>? damageSfxThreshold = null)
    {
        this.zone = zone.Database.Memory; objects = new(world, zone);
        this.marks = marks; this.debris = debris; effects = sharedEffects;
        this.clientMemory = clientMemory; this.clientTime = clientTime;
        this.playSound = playSound; this.damageSfxThreshold = damageSfxThreshold;
        holdrand = sourceRandomSeed;
    }

    internal uint Prepare(uint definition)
    {
        if (definition == 0 || prepared.Contains(definition)) return definition;
        int count = zone.I32(definition + L.DestructibleDef.numPieces);
        if (count is < 0 or > 32) throw new InvalidDataException("Invalid destructible piece count.");
        debris.Prepare(definition);
        prepared.Add(definition);
        return definition;
    }

    internal bool OwnsFxBolt(T6FxBoltLifecycle.Binding binding) => objects.OwnsFxBolt(binding);
    internal T6FxBoltLifecycle.Sample ResolveFxBolt(T6FxBoltLifecycle.Binding binding, int _) => objects.ResolveFxBolt(binding);

    public void Publish(int entity, int generation, uint model, ReadOnlySpan<uint> hiddenParts, Vector3 origin, Vector3 angles)
    {
        if (generations.TryGetValue(entity, out int previous) && previous != generation)
        { marks.DetachEntity(entity); objects.Remove(entity, previous); }
        objects.Publish(entity, generation, model, hiddenParts, origin, angles);
        generations[entity] = generation;
    }
    public void DetachMarks(int entity, int generation)
    { if (generations.TryGetValue(entity, out int owned) && owned == generation) marks.DetachEntity(entity); }
    public void UpdateMarkVisibility(int entity, int generation, ReadOnlySpan<uint> oldParts, ReadOnlySpan<uint> newParts)
    { if (generations.TryGetValue(entity, out int owned) && owned == generation) marks.HideParts(entity, oldParts, newParts); }
    public void Remove(int entity, int generation)
    {
        if (!generations.TryGetValue(entity, out int owned) || owned != generation) return;
        objects.Remove(entity, generation); generations.Remove(entity);
    }
    public void SetVisible(int entity, int generation, bool visible) => objects.SetVisible(entity, generation, visible);

    public void Damage(T6ClientDestructibles.Instance instance, int piece, int oldHealth, int newHealth,
        Vector3 point, Vector3 direction, int mod, int eventCode)
    {
        if (!prepared.Contains(instance.Definition))
            throw new InvalidOperationException("Destructible must complete authored consumer preparation before admitting damage.");
        uint authored = zone.U32(instance.Definition + L.DestructibleDef.pieces) + (uint)(piece * L.DestructiblePiece.Size);
        int oldStage = T6ServerGame.Destructible_StageIndex(zone, instance.Definition, piece, oldHealth);
        int newStage = T6ServerGame.Destructible_StageIndex(zone, instance.Definition, piece, newHealth);
        int time = clientTime();
        var fx = new T6ClientDestructibleStageEffects(zone, clientMemory(), effects);
        if (mod == 0x11) fx.SetBurn(instance, piece, time, true);
        var transform = T6ClientDestructibleDObjs.Transform(instance.Origin, instance.Angles);
        ushort tag = zone.U16(authored + L.DestructibleStage.showBone);
        if (tag != 0 && objects.BoneWorldTransform(instance.Entity, instance.Generation, tag) is { } boneTransform)
            transform = boneTransform;
        // Retail CG_DestructibleDamage (0072cc60): play piece damageSound when damaged within the same stage.
        if (oldStage == newStage && oldStage != 5 && oldHealth != newHealth)
        {
            uint damageSound = zone.U32(authored + L.DestructiblePiece.damageSound);
            float threshold = damageSfxThreshold?.Invoke() ?? 0f;
            if (damageSound != 0 && (oldHealth - newHealth) >= threshold)
                playSound?.Invoke(instance.Entity, zone.CString(damageSound), transform.Translation);
            return;
        }
        if (oldStage == newStage || oldStage == 5) return;
        int stop = newStage;
        if (newStage == 5)
        {
            stop = 0;
            while (stop < 5 && zone.U16(authored + (uint)(stop * L.DestructibleStage.Size)) != 0) ++stop;
        }
        var frame = new T6FxScheduling.Frame(transform.Translation, Quaternion.CreateFromRotationMatrix(transform));
        var bolt = tag != 0 ? objects.CaptureFxBolt(instance.Entity, instance.Generation, tag) : null;
        for (int stage = oldStage; stage < stop; ++stage)
        {
            debris.Break(instance, piece, stage, time, transform, new(point, direction, mod), ref holdrand);
            fx.Break(instance, piece, stage, time, frame, bolt);
            uint breakSound = zone.U32(authored + (uint)(stage * L.DestructibleStage.Size + L.DestructibleStage.breakSound));
            if (breakSound != 0)
                playSound?.Invoke(instance.Entity, zone.CString(breakSound), transform.Translation);
        }
    }
    public void Dispose() { objects.Dispose(); generations.Clear(); prepared.Clear(); }
}
