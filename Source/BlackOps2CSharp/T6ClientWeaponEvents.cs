using System.Buffers.Binary;
using System.Numerics;

namespace T6.Game;

// Client policy only. Snapshot images are decoded in arrival order; neither
// event consumers nor later bolt resolution read mutable server entity memory.
// The event rings are walked by T6ClientEntityEvents (CG_CheckPlayerstateEvents / CG_CheckEntEvents); this is
// CG_EntityEvent's fire case (CG_FireWeapon) and the centity weapon-effect bits it leaves for the weapon draw.
internal sealed class T6ClientWeaponEvents
{
    internal enum Lane { Predicted, Unpredictable, Entity }
    internal readonly record struct Fire(Lane Source, int Entity, int Generation, int EntityType,
        int Sequence, int Event, int Parm, int Time, uint Weapon, bool Left, string Tag,
        uint ViewFlash, uint WorldFlash, Vector3 ViewFlashOffset, Vector3 WorldFlashOffset);
    sealed class Entity(int generation, int type)
    {
        internal readonly int Generation = generation;
        internal int Type = type;
        internal uint Flags;
        internal int ShotsFiredLast;
    }
    readonly IT6WeaponDefs defs;
    readonly int localClient;
    readonly Dictionary<int, Entity> entities = [];
    internal event Action<Fire, T6PlayerState?>? Fired;
    internal event Action? ResetOccurred;

    /// <summary>The event dispatcher this fire consumer is a case of; it owns the ring walks.</summary>
    internal T6ClientEntityEvents Events { get; }

    internal T6ClientWeaponEvents(IT6WeaponDefs defs, int localClient)
    {
        this.defs = defs; this.localClient = localClient;
        Events = new(this, defs, localClient);
    }

    internal void Reset() { Events.Reset(); ResetFire(); }

    // The fire consumer's half of a reset (the dispatcher calls it on the server restart bit).
    internal void ResetFire()
    {
        entities.Clear();
        ResetOccurred?.Invoke();
    }

    // CG_CheckPlayerstateEvents, the predictable ring: T6ClientEntityEvents.Prediction.
    internal void Prediction(T6PlayerState state) => Events.Prediction(state);

    // The unpredictable ring and CG_AddPacketEntities' event loop: T6ClientEntityEvents.Snapshot.
    internal void Snapshot(ServerSnapshot snapshot, T6PlayerState state) => Events.Snapshot(snapshot, state);

    // CG_ResetEntity: a new centity incarnation starts without pending weapon-effect bits.
    internal void AdmitEntity(int slot, int generation, int type) => entities[slot] = new(generation, type);
    internal void RetireEntity(int slot) => entities.Remove(slot);

    // CG_EntityEvent's fire cases (0x1f..0x24, 0x38, 0x39).
    internal void FireEvent(in T6ClientEntityEvents.Event e) => Dispatch(e.Lane switch
    {
        T6ClientEntityEvents.Source.Predicted => Lane.Predicted,
        T6ClientEntityEvents.Source.Unpredictable => Lane.Unpredictable,
        _ => Lane.Entity
    }, e.Number, e.Generation, e.Type, e.Sequence, e.Code, e.Parm, e.Time, e.Weapon, e.State);

    void Dispatch(Lane lane, int slot, int generation, int type, int sequence, int ev, int parm,
        int time, uint weapon, T6PlayerState? state)
    {
        // CG_EntityEvent right/left ordinary weapon and turret fire branches.
        bool left = ev is 0x22 or 0x23;
        string tag = ev == 0x39 ? "tag_flash2" : left ? "tag_flash1" : "tag_flash";
        if (ev is not (>= 0x1f and <= 0x24) && ev is not (0x38 or 0x39)) return;
        if (left) weapon = T6BgWeapons.GetDualWieldWeapon(defs, weapon);
        if ((weapon & 0xff) == 0) return;
        if ((weapon & 0xff) >= defs.LastParsedWeaponIndex + 1)
            throw new T6WeaponTrap(0x004c19f0, "CG_FireWeapon weapon >= BG_GetNumWeapons");
        if (ev == 0x20 && parm > 0 && T6BgWeapons.GetFireType(defs, weapon) == T6FireType.WEAPON_FIRETYPE_CHARGESHOT)
            throw new T6WeaponTrap(0x004be6d0, "charged shot client weapon selection not yet bound");
        var definition = defs.Def(weapon);
        bool last = ev is 0x21 or 0x23;
        if (!entities.TryGetValue(slot, out var entity)) entities.Add(slot, entity = new(generation, type));
        // Local CG_FireWeapon path excludes jetgun/turret. Remote nonfake
        // CG_WeaponFireSingle source_part24.cpp2829 sets its bits separately.
        if (lane == Lane.Entity || (definition.weapClass != T6WeapClass.WEAPCLASS_TURRET &&
            (state is null || (state.OtherFlags & 2) == 0)))
        {
            bool brass = !definition.bBoltAction && (lane == Lane.Entity ||
                T6BgWeapons.GetFireType(defs, weapon) != T6FireType.WEAPON_FIRETYPE_JETGUN);
            entity.Flags = SetFlags(entity.Flags, left, brass, last);
        }
        else entity.Flags = (entity.Flags & ~16u) | (last ? 16u : 0u);
        // WeaponFlash004b9970 selects overrides separately for each model lane.
        // Copy the authored offsets now; later pose publication must not read a
        // mutable definition or select the unmodified base effect again.
        uint viewFlash = T6WeaponEffectSelection.Flash(defs, weapon, true);
        uint worldFlash = T6WeaponEffectSelection.Flash(defs, weapon, false);
        Fired?.Invoke(new(lane, slot, generation, type, sequence, ev, parm, time, weapon, left, tag,
            viewFlash, worldFlash, definition.vViewFlashOffset, definition.vWorldFlashOffset), state);
    }

    // SetWeaponFxFlags004c1880 and the weapon draw's final &ffffff83.
    internal static uint SetFlags(uint flags, bool left, bool shellEject, bool lastShot) =>
        ((flags | (left ? 8u : 4u) | (shellEject ? left ? 64u : 32u : 0u)) & ~16u) | (lastShot ? 16u : 0u);
    internal uint PendingFlags(int slot) => entities.TryGetValue(slot, out var entity) ? entity.Flags : 0;
    internal IReadOnlyList<T6PlayerWeaponFx.Request> PreviewWeaponDraw(in T6PlayerWeaponFx.Frame frame, int generation,
        T6PlayerWeaponFx.Counters counters, Func<uint, int, uint>? chargedSelection = null)
    {
        if (!entities.TryGetValue(frame.Entity, out var entity) || entity.Generation != generation) return [];
        var pending = new T6PlayerWeaponFx.Pending { Flags = entity.Flags, ShotsFiredLast = entity.ShotsFiredLast };
        var copy = new T6PlayerWeaponFx.Counters { Right = counters.Right, Left = counters.Left };
        var requests = new List<T6PlayerWeaponFx.Request>();
        T6PlayerWeaponFx.Consume(frame, ref pending, copy, weapon => T6PlayerWeaponFx.ReadDefinition(defs, weapon), requests.Add, chargedSelection);
        return requests.AsReadOnly();
    }
    // The render owner calls after its actual draw admission using captured
    // player/entity state. A stale pose generation cannot consume new events.
    internal bool ConsumeWeaponDraw(in T6PlayerWeaponFx.Frame frame, int generation,
        T6PlayerWeaponFx.Counters counters, Action<T6PlayerWeaponFx.Request> emit,
        Func<uint, int, uint>? chargedSelection = null)
    {
        if (!entities.TryGetValue(frame.Entity, out var entity) || entity.Generation != generation) return false;
        var pending = new T6PlayerWeaponFx.Pending { Flags = entity.Flags, ShotsFiredLast = entity.ShotsFiredLast };
        try
        {
            return T6PlayerWeaponFx.Consume(frame, ref pending, counters,
                weapon => T6PlayerWeaponFx.ReadDefinition(defs, weapon), emit, chargedSelection);
        }
        finally
        {
            entity.Flags = pending.Flags;
            entity.ShotsFiredLast = pending.ShotsFiredLast;
        }
    }
    internal void CompleteWeaponDraw(int slot)
    { if (entities.TryGetValue(slot, out var entity)) entity.Flags &= 0xffffff83; }
    static short Read16(byte[] image, int offset) => BinaryPrimitives.ReadInt16LittleEndian(image.AsSpan(offset, 2));
    static int Read32(byte[] image, int offset) => BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(offset, 4));
}
