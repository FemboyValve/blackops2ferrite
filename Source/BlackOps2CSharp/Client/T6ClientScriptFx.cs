using System.Buffers.Binary;
using System.Numerics;
using T6.Content.Gsc;
using static T6.Game.T6FxScheduling;

namespace T6.Game;

// The CSC owns fake entities; the existing client FX scene owns the actual
// effects, simulation, render publication and sound. No server FX pool aliases.
internal sealed class T6ClientScriptFx
{
    readonly T6ClientFakeEntities entities;
    readonly Func<int, uint> resolveDefinition;
    readonly Func<int> clientTime;
    readonly Dictionary<int, Spawned> spawned = [];
    T6FxRuntime? runtime;
    Action<uint>? preflight;
    Func<int, string, T6FxBoltLifecycle.Binding>? captureTag;
    sealed class Spawned(int generation, uint definition, Frame frame)
    {
        internal readonly int Generation = generation;
        internal readonly uint Definition = definition;
        internal readonly Frame Frame = frame;
        internal int? Trigger;
        internal int Effect;
    }

    internal T6ClientScriptFx(T6ClientFakeEntities entities, Func<int, uint> resolveDefinition, Func<int> clientTime)
    { this.entities = entities; this.resolveDefinition = resolveDefinition; this.clientTime = clientTime; }

    internal void Bind(T6FxRuntime runtime, Action<uint> preflight,
        Func<int, string, T6FxBoltLifecycle.Binding> captureTag)
    {
        if (this.runtime != null) throw new InvalidOperationException("The CSC FX owner is already bound.");
        this.runtime = runtime; this.preflight = preflight; this.captureTag = captureTag;
    }
    internal void Unbind()
    {
        Clear();
        runtime = null; preflight = null; captureTag = null; blocked.Clear();
    }
    internal bool Bound => runtime != null;
    T6FxRuntime Runtime => runtime ?? throw new InvalidOperationException("CSC FX requires the admitted client FX scene.");
    internal bool HasPendingTriggers(int time) => spawned.Values.Any(state => state.Trigger is { } begin && begin <= time);
    internal uint Definition(int ordinal)
    {
        if (ordinal <= 0 || ordinal >= 196) throw new ArgumentOutOfRangeException(nameof(ordinal));
        uint header = resolveDefinition(ordinal);
        if (header == 0) throw new InvalidDataException($"Client FX configstring ordinal {ordinal} has no captured FX definition.");
        return header;
    }
    /// <summary>Told once per effect definition the FX scene cannot play (its missing owner named).</summary>
    internal Action<Exception>? Blocked { get; set; }
    readonly HashSet<uint> blocked = [];
    // The FX scene refuses a definition with an element it has no owner for (collision, emission distance...). Retail
    // plays every effect: here that effect is not started, the script gets handle 0 and the scene's report names the
    // missing owner once. A script or an entity event never fails on it.
    bool Admit(uint definition)
    {
        if (blocked.Contains(definition)) return false;
        try { preflight!(definition); return true; }
        catch (NotSupportedException error)
        {
            blocked.Add(definition);
            Blocked?.Invoke(error);
            return false;
        }
    }
    /// <summary>DIAGNOSTIC: told of every effect this owner starts (definition, frame, handle).</summary>
    internal Action<uint, Frame, int>? Played { get; set; }
    /// <summary>FX_PlayOrientedEffectWithLightingParams (t6mp 00601680): FX_SpawnEffect with the caller's
    /// primaryLightFraction and lightingOriginOffset (1.0 and 0x40 unless the CSC playfx passed its arguments 6 / 7).</summary>
    internal int Play(uint definition, Frame frame, int begin,
        float primaryLightFraction = T6FxRuntime.DefaultPrimaryLightFraction, int lightingOriginOffset = T6FxRuntime.DefaultLightingOriginOffset)
    {
        var owner = Runtime;
        if (!Admit(definition)) return 0;
        int handle = owner.Play(definition, begin, frame,
            primaryLightFraction: primaryLightFraction, lightingOriginOffset: lightingOriginOffset);
        // FX_PlayEffect00601680 sets status8000 and drops its caller reference.
        owner.ReleaseCallerReference(handle);
        Played?.Invoke(definition, frame, handle);
        return handle;
    }
    internal int PlayOnTag(uint definition, int entity, string tag)
    {
        var owner = Runtime;
        if (!Admit(definition)) return 0;
        var binding = captureTag!(entity, tag);
        // The DObj owner could not capture a bolt (it reports why): no effect, handle 0.
        return binding.OwnerIdentity is null ? 0 : owner.PlayBolted(definition, clientTime(), binding);
    }
    internal bool IsPlaying(int handle) => Runtime.InspectReplay(handle) != null;
    internal void Delete(int handle, bool kill)
    {
        var owner = Runtime;
        if (kill)
        {
            owner.Kill(handle);
            owner.ReleaseCallerReference(handle);
        }
        else owner.ThroughWithEffect(handle);
    }
    internal int Spawn(uint definition, Frame frame)
    {
        int slot = entities.Allocate();
        if (slot < 0) return -1;
        var entity = entities.FindEntity(slot + T6ClientFakeEntities.FirstEntity)!;
        entity.Origin = frame.Origin;
        BinaryPrimitives.WriteUInt16LittleEndian(entity.Image.AsSpan(GL.entityState_s.eType), 8);
        entity.Touch();   // a fresh slot: the allocation announced it
        if (spawned.Remove(slot, out var old) && old.Effect != 0) Runtime.ThroughWithEffect(old.Effect);
        spawned.Add(slot, new(entity.Generation, definition, frame));
        return slot + T6ClientFakeEntities.FirstEntity;
    }
    internal bool Trigger(int entity, int begin)
    {
        int slot = entity - T6ClientFakeEntities.FirstEntity;
        if (!spawned.TryGetValue(slot, out var state) ||
            entities.FindEntity(entity) is not { } admitted || admitted.Generation != state.Generation) return false;
        state.Trigger = begin;
        return true;
    }
    internal void Frame(int time)
    {
        foreach (var pair in spawned.ToArray())
        {
            var state = pair.Value;
            var entity = entities.FindEntity(pair.Key + T6ClientFakeEntities.FirstEntity);
            if (entity == null || entity.Generation != state.Generation)
            {
                if (state.Effect != 0) Delete(state.Effect, true);
                spawned.Remove(pair.Key);
                continue;
            }
            if (state.Trigger is not { } begin || begin > time) continue;
            if (preflight != null && !Admit(state.Definition)) { state.Trigger = null; continue; }
            // CG_Fx hands the old effect through instead of killing its live
            // particles. ET_LOOP_FX is a different entity type/dispatcher.
            if (state.Effect != 0) Runtime.ThroughWithEffect(state.Effect);
            state.Effect = Play(state.Definition, state.Frame with { Origin = entity.Origin }, begin);
            state.Trigger = null;
        }
    }
    internal void Clear()
    {
        foreach (var pair in spawned)
        {
            if (pair.Value.Effect != 0 && runtime != null) Delete(pair.Value.Effect, true);
            int number = pair.Key + T6ClientFakeEntities.FirstEntity;
            if (entities.FindEntity(number)?.Generation == pair.Value.Generation) entities.Delete(pair.Key);
        }
        spawned.Clear();
    }
}
