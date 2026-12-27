using System.Runtime.InteropServices;

namespace T6.Content.LuiCod;

// ============================================================================
// G4: the client end of the replicated client fields (Docs/T6HudPort.md S4). The values of the client-field system live in
// words of the state records the snapshot already carries -- level.matchState (the world set: worldFields[8] at MatchState
// + 0x14..) and the client's playerState_s (toplayer: clientFields / clientFields2, allplayers: entityStateClientFields) --
// so the cgame keeps the received IMAGES of those records and the shared BgClientFields system (the cgame bgs's system,
// IsLevelBgs = false) reads them through IClientFieldWords, exactly as the server reads its game memory. The images are the
// transport's byte arrays in the t6mp layout (immutable once received: copies share them).
// ============================================================================

/// <summary>The 32-bit words of a received state record: a field's fieldOffset is a byte offset into the image.</summary>
internal sealed class ImageWords(byte[] image) : IClientFieldWords
{
    public ref uint Word(uint byteOffset)
    {
        if (byteOffset + 4 > (uint)image.Length)
            throw new InvalidDataException($"client field word at +0x{byteOffset:x} is outside the {image.Length}-byte record image");
        return ref MemoryMarshal.Cast<byte, uint>(image.AsSpan((int)byteOffset, 4))[0];
    }
}

internal sealed partial class LuiCodPlayerState
{
    /// <summary>The playerState_s image the snapshot carried (t6mp layout), or null where the host's source has none.</summary>
    public byte[]? image;

    /// <summary>The word view of the toplayer / allplayers sets over this player state; null without an image.</summary>
    public IClientFieldWords? ClientFieldWords => image == null ? null : new ImageWords(image);
}

internal sealed partial class LuiCodMatchState
{
    /// <summary>The MatchState image the snapshot carried (t6mp layout), or null where the host's source has none.</summary>
    public byte[]? image;

    void CopyImageFrom(LuiCodMatchState o) => image = o.image;

    /// <summary>The word view of the world set over the match state; null without an image.</summary>
    public IClientFieldWords? WorldFieldWords => image == null ? null : new ImageWords(image);
}
