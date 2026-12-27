using System.Runtime.InteropServices;
using System.Text.Json;
using System.Buffers.Binary;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("authored-sound-pitch-decoder")]
    static void CheckSourceSoundPitchDecoder(T6HudRig rig)
    {
        string? fixture = null;
        for (string? dir = AppContext.BaseDirectory; dir != null; dir = Path.GetDirectoryName(dir))
        {
            string candidate = Path.Combine(dir, "Tests", "ViewOracle", "Data", "sound_pitch_client.json");
            if (File.Exists(candidate)) { fixture = candidate; break; }
        }
        if (fixture == null) throw new FileNotFoundException("Original whole client pitch transactions missing.");
        using var original = JsonDocument.Parse(File.ReadAllText(fixture));
        foreach (var c in original.RootElement.GetProperty("cases").EnumerateArray())
        {
            int channels = c.GetProperty("channels").GetInt32();
            var state = new T6SdPitch.DecoderOutput { Count = c.GetProperty("count").GetUInt32(), Head = c.GetProperty("head").GetUInt32() };
            float fraction = c.GetProperty("fraction").GetSingle();
            short[] ring = new short[8192];
            for (int i = 0; i < ring.Length; ++i) ring[i] = (short)(((i * 173 + i / 7 * 13) % 65536) - 32768);
            var scratch = new T6SdPitch.Scratch();
            short[][] shorts = [scratch.Sx, scratch.Sy, scratch.St];
            float[][] floats = [scratch.U, scratch.X, scratch.Y, scratch.T];
            foreach (short[] b in shorts) MemoryMarshal.AsBytes(b.AsSpan()).Fill(0x5a);
            foreach (float[] b in floats) MemoryMarshal.AsBytes(b.AsSpan()).Fill(0x3c);
            float[] output = new float[512]; MemoryMarshal.AsBytes(output.AsSpan()).Fill(0xa5);
            T6SdPitch.Decode(state, ring, channels, c.GetProperty("pitch").GetSingle(), ref fraction,
                output, c.GetProperty("frames").GetUInt32(), scratch);
            var after = c.GetProperty("after");
            byte[] expectedState = Convert.FromHexString(after.GetProperty("state").GetString()!);
            rig.Check(state.Count == BinaryPrimitives.ReadUInt32LittleEndian(expectedState.AsSpan(8)) &&
                state.Head == BinaryPrimitives.ReadUInt32LittleEndian(expectedState.AsSpan(4)) &&
                state.Starving == BinaryPrimitives.ReadUInt32LittleEndian(expectedState.AsSpan(12)) &&
                state.Priming == BinaryPrimitives.ReadUInt32LittleEndian(expectedState.AsSpan(16)),
                "unchanged client pitch decoder complete numeric ring state");
            rig.Check(BitConverter.GetBytes(fraction).AsSpan().SequenceEqual(Convert.FromHexString(after.GetProperty("fraction").GetString()!)),
                "unchanged client pitch fraction exact bits");
            rig.Check(MemoryMarshal.AsBytes(output.AsSpan()).SequenceEqual(Convert.FromHexString(after.GetProperty("output").GetString()!)),
                "unchanged client complete planar output including untouched mono tail");
            for (int i = 0; i < shorts.Length; ++i)
                rig.Check(MemoryMarshal.AsBytes(shorts[i].AsSpan()).SequenceEqual(Convert.FromHexString(after.GetProperty("shortBuffers")[i].GetString()!)),
                    "unchanged client whole pitch intermediate PCM buffer");
            for (int i = 0; i < floats.Length; ++i)
                rig.Check(MemoryMarshal.AsBytes(floats[i].AsSpan()).SequenceEqual(Convert.FromHexString(after.GetProperty("floatBuffers")[i].GetString()!)),
                    "unchanged client whole pitch intermediate float buffer");
        }
    }
}
