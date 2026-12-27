using System.Text.Json;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("authored-sound-dsp")]
    static unsafe void CheckSourceSoundDsp(T6HudRig rig)
    {
        string? fixture = null;
        for (string? dir = AppContext.BaseDirectory; dir != null; dir = Path.GetDirectoryName(dir))
        {
            string candidate = Path.Combine(dir, "Tests", "ViewOracle", "Data", "sound_dsp_client.json");
            if (File.Exists(candidate)) { fixture = candidate; break; }
        }
        if (fixture == null) throw new FileNotFoundException("Original complete DSP transactions missing.");
        using var original = JsonDocument.Parse(File.ReadAllText(fixture));
        rig.Check(sizeof(T6SndDsp.DynamoState) == 2176 && sizeof(T6SndDsp.FutzState) == 80 && sizeof(T6SndDsp.VoiceFilterState) == 60,
            "client source DSP state layouts and lookahead preserved");
        foreach (var c in original.RootElement.GetProperty("cases").EnumerateArray())
        {
            var before = c.GetProperty("before");
            byte[] param = Convert.FromHexString(before.GetProperty("param").GetString()!), state = Convert.FromHexString(before.GetProperty("state").GetString()!),
                buffer = Convert.FromHexString(before.GetProperty("buffer").GetString()!), t0 = Convert.FromHexString(before.GetProperty("temp0").GetString()!),
                t1 = Convert.FromHexString(before.GetProperty("temp1").GetString()!), meter = Convert.FromHexString(before.GetProperty("meter").GetString()!);
            string kind = c.GetProperty("kind").GetString()!;
            bool variant = c.GetProperty("variant").GetInt32() != 0;
            fixed (byte* p = param, s = state, b = buffer, a = t0, d = t1, m = meter)
            {
                switch (kind)
                {
                    case "biquad": T6SndDsp.Biquad((T6SndDsp.Coef*)p, (T6SndDsp.BiquadState*)s, 256, (float*)b); break;
                    case "low": T6SndDsp.LowShelf(48000, variant ? -6 : 3, variant ? 1200 : 60, .707f, (T6SndDsp.Coef*)p); break;
                    case "high": T6SndDsp.HighShelf(48000, variant ? -6 : 3, variant ? 1200 : 60, .707f, (T6SndDsp.Coef*)p); break;
                    case "peak": T6SndDsp.Peak(48000, variant ? -6 : 3, variant ? 1200 : 60, .707f, (T6SndDsp.Coef*)p); break;
                    case "band": T6SndDsp.BandPass(48000, variant ? 1200 : 60, .707f, (T6SndDsp.Coef*)p); break;
                    case "compressor": T6SndDsp.Compressor(256, 48000, (T6SndDsp.DynamoParam*)p, (T6SndDsp.DynamoState*)s, (float*)b, (float*)m); break;
                    case "futz": T6SndDsp.Futz((T6SndDsp.FutzParam*)p, (T6SndDsp.FutzState*)s, 48000, 256, (float*)b, (float*)a, (float*)d); break;
                    case "voice-filter": T6SndDsp.VoiceFilter(256, 48000, (T6SndDsp.VoiceFilterParam*)p, (T6SndDsp.VoiceFilterState*)s, .08f, (float*)b); break;
                    default: throw new InvalidDataException("Unknown original DSP transaction.");
                }
            }
            var after = c.GetProperty("after");
            foreach (var item in new (string Name, byte[] Bytes)[] { ("param", param), ("state", state), ("buffer", buffer), ("temp0", t0), ("temp1", t1), ("meter", meter) })
                rig.Check(item.Bytes.AsSpan().SequenceEqual(Convert.FromHexString(after.GetProperty(item.Name).GetString()!)),
                    $"unmodified client {kind} variant {variant} complete {item.Name} image");
        }
    }
}
