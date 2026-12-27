using System.Text.Json;
using System.IO.Compression;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    static JsonDocument SourceDspFixture(string file)
    {
        for (string? dir = AppContext.BaseDirectory; dir != null; dir = Path.GetDirectoryName(dir))
        {
            string candidate = Path.Combine(dir, "Tests", "ViewOracle", "Data", file);
            if (File.Exists(candidate)) return JsonDocument.Parse(File.ReadAllText(candidate));
        }
        throw new FileNotFoundException("Complete source DSP transaction fixture missing", file);
    }
    static byte[] SourceDspImage(JsonElement image, string property)
    {
        using var input = new MemoryStream(Convert.FromBase64String(image.GetProperty(property).GetString()!));
        using var zlib = new ZLibStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream(); zlib.CopyTo(output); return output.ToArray();
    }
    [HudSuite("authored-sound-master")]
    static unsafe void CheckSourceSoundMaster(T6HudRig rig)
    {
        using var original = SourceDspFixture("sound_master_client.json");
        rig.Check(sizeof(T6SdMasterMix.Param) == 512 && sizeof(T6SdMasterMix.BusParam) == 84, "source master parameter ABI image");
        foreach (var c in original.RootElement.GetProperty("cases").EnumerateArray())
        {
            var before = c.GetProperty("before");
            byte[] buses = SourceDspImage(before, "buses"), output = SourceDspImage(before, "output"), planar = SourceDspImage(before, "planar"),
                temp = SourceDspImage(before, "temp"), param = SourceDspImage(before, "param"), state = SourceDspImage(before, "state"), meters = SourceDspImage(before, "meters");
            fixed (byte* b = buses, o = output, p = planar, t = temp, mp = param, s = state, m = meters)
            {
                float* levels = stackalloc float[6];
                T6SdMasterMix.Mix((float*)b, (float*)o, (float*)p, (float*)t, (T6SdMasterMix.Param*)mp, s, (T6SndDsp.Meters*)m, levels);
            }
            foreach (var item in new (string Name, byte[] Bytes)[] { ("buses", buses), ("output", output), ("planar", planar), ("temp", temp), ("param", param), ("state", state), ("meters", meters) })
                rig.Check(item.Bytes.AsSpan().SequenceEqual(SourceDspImage(c.GetProperty("after"), item.Name)),
                    $"complete original master flags {c.GetProperty("flags")} enabled {c.GetProperty("enabled")} {item.Name}; real OS timestamp boundary only");
        }
    }
    [HudSuite("authored-sound-reverb")]
    static unsafe void CheckSourceSoundReverb(T6HudRig rig)
    {
        using var original = SourceDspFixture("sound_radverb_client.json");
        rig.Check(sizeof(T6SdRadverb.Param) == 112 && sizeof(T6SdRadverb.State) == 608, "source radverb full parameter/state layouts");
        foreach (var c in original.RootElement.GetProperty("cases").EnumerateArray())
        {
            var before = c.GetProperty("before");
            byte[] state = SourceDspImage(before, "state"), line = SourceDspImage(before, "line"), param = SourceDspImage(before, "params"), bus = SourceDspImage(before, "bus");
            fixed (byte* s = state, l = line, p = param, b = bus)
            {
                if (c.GetProperty("kind").GetString() == "init") T6SdRadverb.Init((T6SdRadverb.State*)s, (float*)l);
                else T6SdRadverb.Frame((T6SdRadverb.Param*)p, (T6SdRadverb.State*)s, (float*)l, 256, (float*)b, (float*)(b + 1024), (float*)(b + 4096), (float*)(b + 5120));
            }
            foreach (var item in new (string Name, byte[] Bytes)[] { ("state", state), ("line", line), ("params", param), ("bus", bus) })
                rig.Check(item.Bytes.AsSpan().SequenceEqual(SourceDspImage(c.GetProperty("after"), item.Name)),
                    $"unmodified full source reverb {c.GetProperty("kind")} matrix {c.GetProperty("matrix")} complete {item.Name}");
        }
    }
}
