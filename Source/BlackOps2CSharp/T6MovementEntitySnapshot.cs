using System.Buffers.Binary;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    internal const string MovementEntityStateExtension = "t6.movement-entities";

    // Full loopback entity images, including movers and actors that the model-presentation
    // extension intentionally does not submit. Visibility shares the presentation lanes'
    // authenticated svFlags/clientMask filter; full retail PVS admission remains separate.
    readonly List<int> movementEntitySlots_ = [];

    internal byte[] BuildMovementEntityStates(int localClient) => BuildMovementEntityStates(localClient, false);

    internal byte[] BuildMovementEntityStates(int localClient, bool includeSelf)
    {
        if ((uint)localClient >= T6GameMemory.MAX_CLIENTS)
            throw new ArgumentOutOfRangeException(nameof(localClient));
        BinaryWriter output = ExtensionWriter();
        MemoryStream bytes = extensionStream_;
        output.Write(1);
        movementEntitySlots_.Clear();
        for (int slot = 0; slot < T6GameMemory.MAX_GENTITIES; ++slot)
            if (PresentationVisibleTo(T6GameMemory.Ent(slot), localClient, includeSelf)) movementEntitySlots_.Add(slot);
        output.Write(movementEntitySlots_.Count);
        foreach (int slot in movementEntitySlots_)
        {
            uint ent = T6GameMemory.Ent(slot);
            output.Write(slot);
            output.Write(mem.I32(ent + GL.gentity_t.useCount));
            output.Write(GL.entityState_s.Size);
            output.Write(mem.Bytes(ent + GL.gentity_t.s, GL.entityState_s.Size));
        }
        return bytes.ToArray();
    }
}

// Owns decoded bytes. Pmove never dereferences mutable server entity/actor memory.
internal sealed class T6MovementEntitySnapshot
{
    internal readonly record struct State(int Slot, int Generation, byte[] Image);
    sealed class Entity
    {
        internal short NextType;
        internal int NextUnionWord;
        internal byte PreviousMoverByte;
        internal uint Flags;
    }
    readonly Entity[] entities = Enumerable.Range(0, T6GameMemory.MAX_GENTITIES).Select(_ => new Entity()).ToArray();
    ServerSnapshot? lastSnapshot;

    internal void Reset()
    {
        foreach (var entity in entities)
        {
            entity.NextType = 0; entity.NextUnionWord = 0;
            entity.PreviousMoverByte = 0; entity.Flags = 0;
        }
        lastSnapshot = null;
    }

    internal void Snapshot(ServerSnapshot snapshot)
    {
        if (ReferenceEquals(snapshot, lastSnapshot)) return;
        State[] states = snapshot.Extensions.TryGetValue(T6ServerGame.MovementEntityStateExtension, out byte[]? bytes)
            ? Decode(bytes) : [];
        int localClient = -1, movementDir = 0;
        if (snapshot.PlayerState.Length != 0)
        {
            if (snapshot.PlayerState.Length != GL.playerState_s.Size)
                throw new InvalidDataException("Invalid movement playerState image size.");
            uint otherFlags = BinaryPrimitives.ReadUInt32LittleEndian(snapshot.PlayerState.AsSpan(GL.playerState_s.otherFlags));
            if ((otherFlags & 6) != 0)
            {
                localClient = BinaryPrimitives.ReadInt32LittleEndian(snapshot.PlayerState.AsSpan(GL.playerState_s.clientNum));
                if ((uint)localClient >= T6GameMemory.MAX_CLIENTS) throw new InvalidDataException("Invalid movement player client number.");
                movementDir = BinaryPrimitives.ReadInt16LittleEndian(snapshot.PlayerState.AsSpan(GL.playerState_s.movementDir));
            }
        }
        // Validate first, then publish. CG_SetNextSnap clears bit 2 for old entities;
        // omitted entities retain their state with invalid centity flags (not a new type).
        if (lastSnapshot != null && ((snapshot.SnapFlags ^ lastSnapshot.SnapFlags) & 4) != 0) Reset();
        foreach (var entity in entities) entity.Flags &= ~2u;
        foreach (var state in states)
        {
            var entity = entities[state.Slot];
            entity.NextType = BinaryPrimitives.ReadInt16LittleEndian(state.Image.AsSpan(GL.entityState_s.eType));
            entity.NextUnionWord = BinaryPrimitives.ReadInt32LittleEndian(
                state.Image.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.u + 4));
            entity.Flags |= 2;
            // AcceptSnapshot immediately adopts this authoritative playerState for replay.
            // Mirror CG_TransitionSnapshot's nextState.lerp -> prevState copy (31 dwords),
            // so prediction reads the current mover flag instead of a stale prior frame.
            entity.PreviousMoverByte = state.Image[GL.entityState_s.lerp + GL.LerpEntityState.u + 28];
        }
        // SV omits the receiving player's entity. CG_SetNextSnap reconstructs it from
        // ps only when otherFlags & 6 is nonzero; BG_PlayerToEntitySetMisc sets eType 1.
        if (localClient >= 0)
        {
            var local = entities[localClient];
            local.NextType = 1; local.NextUnionWord = movementDir; local.Flags |= 2;
        }
        lastSnapshot = snapshot;
    }

    internal bool IsEntWalkable(int entityNum)
    {
        if ((uint)entityNum >= entities.Length) throw new ArgumentOutOfRangeException(nameof(entityNum));
        var entity = entities[entityNum];
        return T6ClientEntityWalkability.Evaluate(entity.NextType, entity.Flags, entity.NextUnionWord, entity.PreviousMoverByte);
    }

    // A snapshot's blob is immutable and a dozen consumers decode it per admission: the states of a blob are decoded
    // once and shared. They are READ ONLY: a consumer that keeps an image to change it copies it first.
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<byte[], State[]> decoded_ = new();

    /// <summary>A blob array is about to be refilled in place (the receiver ring reuses arrays): drop its cached decode.</summary>
    internal static void Forget(byte[] bytes) => decoded_.Remove(bytes);

    internal static State[] Decode(byte[] bytes)
    {
        if (decoded_.TryGetValue(bytes, out State[]? known)) return known;
        State[] states = DecodeBlob(bytes);
        decoded_.AddOrUpdate(bytes, states);
        return states;
    }

    static State[] DecodeBlob(byte[] bytes)
    {
        ReadOnlySpan<byte> span = bytes;
        if (span.Length < 8) throw new EndOfStreamException("Truncated movement entity snapshot header.");
        if (BinaryPrimitives.ReadInt32LittleEndian(span) != 1) throw new InvalidDataException("Unknown movement entity snapshot version.");
        int count = BinaryPrimitives.ReadInt32LittleEndian(span.Slice(4));
        if (count is < 0 or > T6GameMemory.MAX_GENTITIES) throw new InvalidDataException("Invalid movement entity count.");
        var result = new State[count];
        Span<ulong> seen = stackalloc ulong[(T6GameMemory.MAX_GENTITIES + 63) / 64];
        int offset = 8;
        for (int index = 0; index < count; ++index)
        {
            if (offset + 12 > span.Length) throw new EndOfStreamException("Truncated movement entity header.");
            int slot = BinaryPrimitives.ReadInt32LittleEndian(span.Slice(offset));
            int generation = BinaryPrimitives.ReadInt32LittleEndian(span.Slice(offset + 4));
            int size = BinaryPrimitives.ReadInt32LittleEndian(span.Slice(offset + 8));
            offset += 12;
            if ((uint)slot >= T6GameMemory.MAX_GENTITIES || size != GL.entityState_s.Size)
                throw new InvalidDataException("Invalid movement entity identity or image size.");
            ulong mask = 1UL << (slot & 63);
            if ((seen[slot >> 6] & mask) != 0)
                throw new InvalidDataException("Invalid movement entity identity or image size.");
            seen[slot >> 6] |= mask;
            if (offset + size > span.Length) throw new EndOfStreamException("Truncated movement entity image.");
            ReadOnlySpan<byte> imageSpan = span.Slice(offset, size);
            offset += size;
            if (BinaryPrimitives.ReadInt32LittleEndian(imageSpan.Slice(GL.entityState_s.number)) != slot)
                throw new InvalidDataException("Movement entity image identity mismatch.");
            result[index] = new(slot, generation, imageSpan.ToArray());
        }
        if (offset != span.Length) throw new InvalidDataException("Trailing movement entity snapshot bytes.");
        return result;
    }
}
