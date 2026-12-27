using System.Buffers.Binary;
using T6.Content;
using T6.Content.Loader;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("authored-fx-textures")]
    static void CheckAuthoredFxTextures(T6HudRig rig)
    {
        // Actual BC1 8x4 chain: 16 + 8 + 8 + 8 bytes, never synthesized.
        byte[] original = Enumerable.Range(0, 40).Select(i => (byte)i).ToArray();
        var captured = T6CapturedImage.Fastfile("fixture", 8, 4, new(0, 0, 72, original));
        Array.Fill(original, (byte)255);
        rig.Check(captured.Format == 72 && captured.Srgb && captured.Mips.Count == 4,
            "FX retains original BC1 sRGB format and all authored levels");
        rig.Check(captured.Mips[0].Width == 8 && captured.Mips[0].Height == 4 &&
            captured.Mips[0].RowPitch == 16 && captured.Mips[0].ByteCount == 16,
            "FX raw BC row pitch and first mip dimensions");
        rig.Check(captured.Mips[3].Width == 1 && captured.Mips[3].Height == 1 &&
            captured.Mips[3].RowPitch == 8 && captured.Mips[3].Bytes.SequenceEqual(new byte[] { 32,33,34,35,36,37,38,39 }),
            "FX smallest authored BC mip owns its source bytes after caller overwrite");
        var single = T6CapturedImage.Fastfile("nomips", 8, 4, new(1, 2, 71, new byte[16]));
        rig.Check(single.Mips.Count == 1 && !single.Srgb, "FX no-mips flag preserves source single-level texture");
        // IWI uses reverse level storage. Keep all BC blocks without decoding.
        byte[] iwi = new byte[0x40 + 40];
        "IWi"u8.CopyTo(iwi); iwi[3] = 0x1b; iwi[4] = 0xb;
        BinaryPrimitives.WriteInt16LittleEndian(iwi.AsSpan(6), 8);
        BinaryPrimitives.WriteInt16LittleEndian(iwi.AsSpan(8), 4);
        BinaryPrimitives.WriteInt16LittleEndian(iwi.AsSpan(10), 1);
        BinaryPrimitives.WriteInt32LittleEndian(iwi.AsSpan(0x20), iwi.Length);
        for (int i = 0; i < 40; ++i) iwi[0x40+i] = (byte)i;
        var streamed = T6CapturedImage.Iwi("streamed", iwi, "IPak fixture");
        Array.Clear(iwi);
        rig.Check(streamed.Mips.Count == 4 && streamed.Mips[0].Bytes[0] == 24 &&
            streamed.Mips[3].Bytes[0] == 0 && streamed.Origin == "IPak fixture",
            "FX owns original reverse-stored IWI mip ordering after file buffer retirement");
        bool truncated = false;
        try { T6CapturedImage.Fastfile("truncated", 8, 4, new(0, 0, 71, new byte[39])); }
        catch (InvalidDataException) { truncated = true; }
        rig.Check(truncated, "FX cannot fabricate missing lower levels");
        // Other source formats retain compressed blocks or float components,
        // rather than using the UI's mip0 RGBA8 conversion.
        foreach (int format in new[] { 74, 75, 77, 78, 83 })
        {
            var blocks = T6CapturedImage.Fastfile("block-format", 4, 4, new(1, 2, format, new byte[16]));
            rig.Check(blocks.Format == format && blocks.Mips[0].RowPitch == 16 && blocks.Mips[0].ByteCount == 16,
                $"FX retains original DXGI {format} compressed subresource");
        }
        var hdr = T6CapturedImage.Fastfile("hdr", 2, 1, new(1, 2, 10, new byte[16]));
        rig.Check(hdr.Format == 10 && hdr.Mips[0].RowPitch == 16 && hdr.Mips[0].ByteCount == 16,
            "FX resident float16 texture preserves component storage without quantization");
        byte[] floatIwi = new byte[0x40 + 128];
        "IWi"u8.CopyTo(floatIwi); floatIwi[3] = 0x1b; floatIwi[4] = 0x13; floatIwi[5] = 2;
        BinaryPrimitives.WriteInt16LittleEndian(floatIwi.AsSpan(6), 1);
        BinaryPrimitives.WriteInt16LittleEndian(floatIwi.AsSpan(8), 1);
        BinaryPrimitives.WriteInt16LittleEndian(floatIwi.AsSpan(10), 1);
        BinaryPrimitives.WriteInt32LittleEndian(floatIwi.AsSpan(0x20), floatIwi.Length);
        var padded = T6CapturedImage.Iwi("float-iwi", floatIwi, "fixture");
        rig.Check(padded.Format == 10 && padded.Mips[0].RowPitch == 128 && padded.Mips[0].ByteCount == 128,
            "FX preserves source IWI float16 block storage and descriptor pitch without reshaping");
        string metadata = System.Text.Json.JsonSerializer.Serialize(captured);
        rig.Check(metadata.Contains(captured.Mips[0].Sha256, StringComparison.Ordinal) &&
            !metadata.Contains("\"Bytes\"", StringComparison.Ordinal),
            "FX census publishes immutable mip identities without exposing mutable byte storage");
    }
}
