using System.Buffers.Binary;

namespace T6.Game;

// Shared entity-state classification; snapshot admission and reset ownership remain with the census.
internal sealed partial class T6ClientDestructibleCensus
{
    /// <summary>The entity states the cgame gives a Destructible (centity_t.destructible): a script mover, vehicle or
    /// type-15 entity with eFlags 0x20000.</summary>
    internal static bool IsDestructible(byte[] entityState)
    {
        int type = BinaryPrimitives.ReadInt16LittleEndian(entityState.AsSpan(GL.entityState_s.eType));
        uint flags = BinaryPrimitives.ReadUInt32LittleEndian(
            entityState.AsSpan(GL.entityState_s.lerp + GL.LerpEntityState.eFlags));
        return (flags & 0x20000) != 0 && type is 6 or 14 or 15;
    }

}
