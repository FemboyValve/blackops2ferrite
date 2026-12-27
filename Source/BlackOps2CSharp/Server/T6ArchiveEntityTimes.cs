using System.Buffers.Binary;

namespace T6.Game;

// MSG_WriteEntity retimes temporary old/new entity images at the packet boundary.
// These private loopback extensions carry the same images without retail MSG
// encoding, so their delivered copies need the same UpdateEntTimesForTimeDelta.
internal static class T6ArchiveEntityTimes
{
    internal static void Retime(Span<byte> image, int delta)
    {
        if (image.Length != GL.entityState_s.Size)
            throw new InvalidDataException("Invalid archived entity image size.");
        Shift(image, GL.entityState_s.lerp + GL.LerpEntityState.pos + GL.trajectory_t.trTime, delta);
        Shift(image, GL.entityState_s.lerp + GL.LerpEntityState.apos + GL.trajectory_t.trTime, delta);
        Shift(image, GL.entityState_s.time2, delta);
        short type = BinaryPrimitives.ReadInt16LittleEndian(image[GL.entityState_s.eType..]);
        if (type is 4 or 0 or 0x61)
            Shift(image, GL.entityState_s.lerp + GL.LerpEntityState.u, delta);
    }

    static void Shift(Span<byte> image, int offset, int delta)
    {
        int value = BinaryPrimitives.ReadInt32LittleEndian(image[offset..]);
        if (value != 0) BinaryPrimitives.WriteInt32LittleEndian(image[offset..], unchecked(value + delta));
    }

    internal static byte[] RetimeMovement(byte[] bytes, int delta)
    {
        var states = T6MovementEntitySnapshot.Decode(bytes); // Complete validation before changing a copy.
        byte[] result = bytes.ToArray();
        int cursor = 8;
        foreach (var state in states)
        {
            cursor += 12;
            Retime(result.AsSpan(cursor, GL.entityState_s.Size), delta);
            cursor += state.Image.Length;
        }
        return result;
    }

    internal static byte[] RetimeMissiles(byte[] bytes, int delta)
    {
        var states = T6MissilePresentation.Decode(bytes);
        byte[] result = bytes.ToArray();
        int cursor = 8;
        foreach (var state in states)
        {
            cursor += 12;
            Retime(result.AsSpan(cursor, GL.entityState_s.Size), delta);
            cursor += state.Image.Length + 6; // Parent validity, generation and tag-presence byte.
            if (state.ParentTag.HasValue) cursor += 32;
        }
        return result;
    }

    internal static IReadOnlyDictionary<string, byte[]> RetimeWorld(IReadOnlyDictionary<string, byte[]> extensions, int delta)
    {
        var result = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var (id, bytes) in extensions)
            result.Add(id, id switch
            {
                T6ServerGame.MovementEntityStateExtension => RetimeMovement(bytes, delta),
                T6ServerGame.MissileStateExtension => RetimeMissiles(bytes, delta),
                _ => bytes, // Other lanes contain frozen poses or opaque data, not entity clocks.
            });
        return result;
    }
}
