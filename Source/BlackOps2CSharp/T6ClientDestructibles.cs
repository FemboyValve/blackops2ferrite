using System.Buffers.Binary;
using System.Numerics;
using T6.Content.Loader;

namespace T6.Game;

// Resource consumers are required, rather than optional delegates which could
// acknowledge a break/reset without publishing its DObj, marks, FX and physics.
internal interface IT6ClientDestructiblePresentation
{
    void Publish(int entity, int generation, uint model, ReadOnlySpan<uint> hiddenParts, Vector3 origin, Vector3 angles);
    void DetachMarks(int entity, int generation);
    void UpdateMarkVisibility(int entity, int generation, ReadOnlySpan<uint> oldParts, ReadOnlySpan<uint> newParts);
    void Damage(T6ClientDestructibles.Instance instance, int piece, int oldHealth, int newHealth,
        Vector3 point, Vector3 direction, int mod, int eventCode);
    void Remove(int entity, int generation);
    void SetVisible(int entity, int generation, bool visible);
}

// Cgame instance table and piece allocator, independent of the server's memory.
// The client table is 0x90 entries (CG_GetFreeDestructible), not the server's 64.
internal sealed class T6ClientDestructibles : IDisposable
{
    const int Capacity = 0x90, InstanceSize = 0x70;
    const uint Table = 0x1000, Pool = 0x10000, Images = 0x30000;
    readonly XMemory client = new();
    readonly XMemory zone;
    readonly Func<int, string> configstring;
    readonly Func<string, uint> findDefinition;
    readonly IT6ClientDestructiblePresentation presentation;
    readonly T6FxRuntime effects;
    readonly Dictionary<int, Instance> instances = [];
    readonly Dictionary<int, (int Generation, int Sequence)> eventSequences = [];
    int flags;
    bool haveSnapshot, disposed;

    internal sealed class Instance(int entity, int generation, uint address, uint definition)
    {
        internal readonly int Entity = entity, Generation = generation;
        internal readonly uint Address = address, Definition = definition;
        internal Vector3 Origin, Angles;
        internal bool Valid, Visible, NitrousVehicle;
        internal readonly uint[] PublishedParts = new uint[5];
    }

    internal T6ClientDestructibles(XMemory zone, Func<int, string> configstring,
        Func<string, uint> findDefinition, IT6ClientDestructiblePresentation presentation, T6FxRuntime effects)
    {
        this.zone = zone; this.configstring = configstring; this.findDefinition = findDefinition;
        this.presentation = presentation; this.effects = effects;
        client.Map(Table, 0x70000, "cgame destructible instances, piece pool and retained entity images");
        Initialize();
    }

    void Initialize()
    {
        client.Span(Table, Capacity * InstanceSize).Clear();
        for (int index = 0; index < Capacity; ++index)
        {
            uint address = Table + (uint)(index * InstanceSize);
            client.W32(address, 0x3ff); client.W32(address + 0x28, 1);
        }
        T6PiecePool.Create(client, Pool, 0x12000, 2, 0, 0, 0);
    }

    internal XMemory Memory => client;
    internal IReadOnlyCollection<Instance> Instances => instances.Values;
    internal bool TryGet(int entity, out Instance? instance) => instances.TryGetValue(entity, out instance);

    /// <summary>XModel Z-extent (maxs.z - mins.z) of the destructible entity's model, for CG_UpdateDestructibleKillCam.</summary>
    internal float BoundsHeight(int entity)
    {
        if (!instances.TryGetValue(entity, out var instance)) return 0.0f;
        uint model = zone.U32(instance.Definition + (uint)L.DestructibleDef.pristineModel);
        if (model == 0) model = zone.U32(instance.Definition + (uint)L.DestructibleDef.model);
        if (model == 0) return 0.0f;
        float minZ = zone.F32(model + (uint)L.XModel.mins + 8);
        float maxZ = zone.F32(model + (uint)L.XModel.maxs + 8);
        float height = maxZ - minZ;
        return float.IsFinite(height) && height > 0.0f ? height : 0.0f;
    }

    internal void Snapshot(ServerSnapshot snapshot, int time, bool inKillcam)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!snapshot.Extensions.TryGetValue(T6ServerGame.MovementEntityStateExtension, out var data))
            throw new InvalidDataException("Client destructibles require the retained entity-state images.");
        var states = T6MovementEntitySnapshot.Decode(data); // Complete validation precedes retirement.
        if (haveSnapshot && ((flags ^ snapshot.SnapFlags) & 4) != 0) Clear();
        flags = snapshot.SnapFlags; haveSnapshot = true;
        foreach (var instance in instances.Values)
        { instance.Valid = false; presentation.SetVisible(instance.Entity, instance.Generation, false); }
        foreach (var state in states)
        {
            if (instances.TryGetValue(state.Slot, out var prior) && prior.Generation != state.Generation)
                Free(prior);
            int type = BinaryPrimitives.ReadInt16LittleEndian(state.Image.AsSpan(GL.entityState_s.eType));
            uint entityFlags = BinaryPrimitives.ReadUInt32LittleEndian(state.Image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.eFlags));
            if ((entityFlags & 0x20000) == 0 || type is not (6 or 14 or 15)) continue;
            uint image = Images + (uint)(state.Slot * GL.entityState_s.Size);
            state.Image.CopyTo(client.Span(image, GL.entityState_s.Size));
            if (!instances.TryGetValue(state.Slot, out var instance))
            {
                uint definition = findDefinition(configstring(0xaa2 + state.Image[GL.entityState_s.un1]));
                if (definition == 0) continue; // Original precache may return no definition.
                instance = Allocate(state.Slot, state.Generation, definition, time);
            }
            instance.Valid = true;
            instance.Origin = Vector(image + GL.entityState_s.lerp + GL.LerpEntityState.pos + GL.trajectory_t.trBase);
            instance.Angles = Vector(image + GL.entityState_s.lerp + GL.LerpEntityState.apos + GL.trajectory_t.trBase);
            uint eFlags2 = client.U32(image + GL.entityState_s.lerp + GL.LerpEntityState.eFlags2);
            if ((eFlags2 & 0x8000000) != 0)
            {
                for (int piece = 0; piece < client.I32(instance.Address + 0x10); ++piece)
                    WriteHealth(instance, piece, -1);
                client.W32(instance.Address + 0x18, client.U32(instance.Address + 0x18) & ~4u);
            }
            instance.Visible = (entityFlags & 0x20) == 0;
            Publish(instance);
        }
        // Invisible entities retain their real history. Freeing them here would
        // erase rewind state on PVS loss; generation reuse/map shutdown retire it.
        foreach (var state in states) AdmitEvents(state, time, inKillcam);
        foreach (int slot in eventSequences.Keys.Except(states.Select(s => s.Slot)).ToArray()) eventSequences.Remove(slot);
    }

    Instance Allocate(int entity, int generation, uint definition, int time)
    {
        int pieces = zone.I32(definition + L.DestructibleDef.numPieces);
        if (pieces is < 0 or > 32) throw new InvalidDataException("Destructible definition exceeds its packed three-bit state.");
        uint address = 0;
        for (int index = 0; index < Capacity; ++index)
        {
            uint candidate = Table + (uint)(index * InstanceSize);
            if (client.I32(candidate) == 0x3ff) { address = candidate; break; }
        }
        if (address == 0) throw new InvalidDataException("Ran out of cg destructibles.");
        uint mutable = T6PiecePool.Alloc(client, Pool, pieces * 24, 4);
        if (mutable == 0) throw new InvalidDataException("Client destructible piece pool exhausted.");
        client.Span(mutable, pieces * 24).Clear();
        var instance = new Instance(entity, generation, address, definition);
        client.W32(address, (uint)entity); client.W32(address + 4, mutable);
        client.W32(address + 0x10, (uint)pieces); client.W32(address + 0x14, definition);
        client.W32(address + 0x18, zone.U32(definition + L.DestructibleDef.pristineModel) != 0 ? 6u : 2u);
        uint authored = zone.U32(definition + L.DestructibleDef.pieces);
        for (int piece = 0; piece < pieces; ++piece)
            WriteHealth(instance, piece, zone.I32(authored + (uint)(piece * L.DestructiblePiece.Size + L.DestructiblePiece.health)));
        StoreInitialState(instance, time);
        instances.Add(entity, instance);
        return instance;
    }

    void StoreInitialState(Instance instance, int time)
    {
        Span<uint> words = stackalloc uint[3]; words.Clear();
        for (int piece = 0; piece < client.I32(instance.Address + 0x10); ++piece)
        {
            int stage = T6ServerGame.Destructible_StageIndex(zone, instance.Definition, piece, Health(instance, piece));
            int bit = piece * 3;
            for (int lane = 0; lane < 3; ++lane)
                words[(bit + lane) >> 5] |= (uint)((stage >> lane) & 1) << ((bit + lane) & 31);
        }
        uint history = instance.Address + 0x1c;
        for (int word = 0; word < 3; ++word) client.W32(history + (uint)(word * 4), words[word]);
        client.W32(history + 12, unchecked((uint)time));
    }

    void AdmitEvents(T6MovementEntitySnapshot.State state, int time, bool inKillcam)
    {
        int after = BinaryPrimitives.ReadInt16LittleEndian(state.Image.AsSpan(GL.entityState_s.eventSequence));
        int type = BinaryPrimitives.ReadInt16LittleEndian(state.Image.AsSpan(GL.entityState_s.eType));
        bool existing = eventSequences.TryGetValue(state.Slot, out var previous) && previous.Generation == state.Generation;
        eventSequences[state.Slot] = (state.Generation, after);
        // CG_ResetEntity seeds regular centities; new ET_EVENTS process their event.
        int before = existing ? previous.Sequence : type == 16 ? 0 : after;
        if (after == 0) return;
        if (after + 0x40 < before) before -= 0x100;
        if (after - before > 4) before = after - 4;
        for (int sequence = before; sequence < after; ++sequence)
        {
            int code = state.Image[GL.entityState_s.events + (sequence & 3)];
            if (code is 0x45 or 0x46) Hit(state.Image, code, time, inKillcam);
        }
    }

    internal void Hit(byte[] image, int eventCode, int time, bool inKillcam)
    {
        if (image.Length != GL.entityState_s.Size || eventCode is not (0x45 or 0x46)) throw new ArgumentException("Invalid destructible hit image.");
        int target = BinaryPrimitives.ReadInt16LittleEndian(image.AsSpan(GL.entityState_s.otherEntityNum));
        if (!instances.TryGetValue(target, out var instance) || !instance.Valid) return;
        int union = GL.entityState_s.lerp + GL.LerpEntityState.u;
        uint Word(int at) => BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(at));
        var incoming = new T6DestructibleRewind.State(Word(union), Word(union + 4), Word(union + 8), time);
        if ((client.U32(instance.Address + 0x18) & 4) != 0)
        {
            client.W32(instance.Address + 0x18, client.U32(instance.Address + 0x18) & ~4u);
            presentation.DetachMarks(instance.Entity, instance.Generation);
            presentation.Remove(instance.Entity, instance.Generation);
            Publish(instance);
        }
        if (!inKillcam)
        {
            Span<T6DestructibleRewind.State> history = stackalloc T6DestructibleRewind.State[5];
            for (int i = 0; i < 5; ++i)
            {
                uint at = instance.Address + 0x1c + (uint)(i * 16);
                history[i] = new(client.U32(at), client.U32(at + 4), client.U32(at + 8), client.I32(at + 12));
            }
            bool hit = client.U8(instance.Address + 0x6c) != 0;
            T6DestructibleHistory.Store(history, incoming, instance.NitrousVehicle, ref hit);
            for (int i = 0; i < 5; ++i)
            {
                uint at = instance.Address + 0x1c + (uint)(i * 16);
                for (int word = 0; word < 3; ++word) client.W32(at + (uint)(word * 4), history[i].Word(word));
                client.W32(at + 12, unchecked((uint)history[i].Time));
            }
            client.Span(instance.Address + 0x6c, 1)[0] = hit ? (byte)1 : (byte)0;
        }
        Vector3 Vec(int at) => new(BitConverter.UInt32BitsToSingle(Word(at)), BitConverter.UInt32BitsToSingle(Word(at + 4)), BitConverter.UInt32BitsToSingle(Word(at + 8)));
        Vector3 point = Vec(GL.entityState_s.lerp + GL.LerpEntityState.pos + GL.trajectory_t.trBase);
        Vector3 direction = Vec(GL.entityState_s.lerp + GL.LerpEntityState.pos + GL.trajectory_t.trDelta);
        if (eventCode == 0x46)
        {
            Vector3 delta = instance.Origin - point;
            float lenSq = delta.LengthSquared();
            direction = lenSq <= 0.001f ? Vector3.UnitZ : delta / MathF.Sqrt(lenSq);
        }
        Span<float> thresholds = stackalloc float[5];
        uint authored = zone.U32(instance.Definition + L.DestructibleDef.pieces);
        for (int piece = 0; piece < client.I32(instance.Address + 0x10); ++piece)
        {
            uint definition = authored + (uint)(piece * L.DestructiblePiece.Size);
            for (int stage = 0; stage < 5; ++stage) thresholds[stage] = zone.F32(definition + (uint)(stage * L.DestructibleStage.Size + L.DestructibleStage.breakHealth));
            int stageCode = incoming.Stage(piece);
            int fullHealth = zone.I32(definition + L.DestructiblePiece.health);
            int next = EventHealth(fullHealth, stageCode, thresholds);
            int old = Health(instance, piece);
            if (next >= old) continue;
            // The actual resource owner performs stage breaks, burning, debris,
            // constraints and point impulse. Never acknowledge a missing owner.
            WriteHealth(instance, piece, next);
            presentation.Damage(instance, piece, old, next, point, direction, image[GL.entityState_s.un1], eventCode);
            Publish(instance);
        }
    }

    internal void Rewind(int time)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        foreach (var instance in instances.Values)
            if (T6DestructibleRewind.Apply(zone, client, instance.Address,
                Images + (uint)(instance.Entity * GL.entityState_s.Size), time, 0, effects)) Publish(instance);
    }

    internal int Health(Instance instance, int piece) => client.I16(client.U32(instance.Address + 4) + (uint)(piece * 24));
    // GetHealthFromState returns an int. Rewind stores a short; using its helper
    // here would change the health comparison for large authored health values.
    internal static int EventHealth(int fullHealth, int stage, ReadOnlySpan<float> thresholds)
    {
        if (stage == 5) return -1;
        if (stage == 0) return fullHealth;
        if (stage is < 1 or > 4 || thresholds.Length != 5) throw new InvalidDataException("Invalid hit-event destructible stage.");
        float product = fullHealth * thresholds[stage - 1];
        int value = !float.IsFinite(product) || product >= 2147483648f || product < -2147483648f ? int.MinValue : (int)product;
        return unchecked(value - 1);
    }
    void WriteHealth(Instance instance, int piece, int value) => BinaryPrimitives.WriteInt16LittleEndian(client.Span(client.U32(instance.Address + 4) + (uint)(piece * 24), 2), unchecked((short)value));
    Vector3 Vector(uint at) => new(client.F32(at), client.F32(at + 4), client.F32(at + 8));

    void Publish(Instance instance)
    {
        uint image = Images + (uint)(instance.Entity * GL.entityState_s.Size);
        uint bits = image + GL.entityState_s.partBits;
        bool pristine = (client.U32(instance.Address + 0x18) & 4) != 0;
        if (pristine) client.Span(bits, 20).Clear();
        else T6ServerGame.Destructible_HiddenParts(zone, client, instance.Address, bits);
        Span<uint> hidden = stackalloc uint[5];
        for (int word = 0; word < 5; ++word) hidden[word] = client.U32(bits + (uint)(word * 4));
        uint model = zone.U32(instance.Definition + (uint)(pristine ? L.DestructibleDef.pristineModel : L.DestructibleDef.model));
        if (model == 0) return;
        presentation.Publish(instance.Entity, instance.Generation, model, hidden, instance.Origin, instance.Angles);
        presentation.SetVisible(instance.Entity, instance.Generation, instance.Visible);
        if (!hidden.SequenceEqual(instance.PublishedParts)) presentation.UpdateMarkVisibility(instance.Entity, instance.Generation, instance.PublishedParts, hidden);
        hidden.CopyTo(instance.PublishedParts);
    }

    void Free(Instance instance)
    {
        presentation.DetachMarks(instance.Entity, instance.Generation);
        presentation.Remove(instance.Entity, instance.Generation);
        uint mutable = client.U32(instance.Address + 4);
        for (int piece = 0; piece < client.I32(instance.Address + 0x10); ++piece)
            foreach (uint offset in new uint[] { 8, 16 })
            {
                int handle = unchecked((int)client.U32(mutable + (uint)(piece * 24) + offset));
                if (handle != 0) { effects.Kill(handle); effects.ReleaseCallerReference(handle); }
            }
        T6PiecePool.Free(client, Pool, mutable);
        client.Span(instance.Address, InstanceSize).Clear(); client.W32(instance.Address, 0x3ff);
        instances.Remove(instance.Entity);
    }

    internal void Clear()
    {
        foreach (var instance in instances.Values.ToArray()) Free(instance);
        eventSequences.Clear(); Initialize(); haveSnapshot = false;
    }
    public void Dispose()
    {
        if (disposed) return;
        Clear(); client.Clear(); disposed = true;
    }
}
