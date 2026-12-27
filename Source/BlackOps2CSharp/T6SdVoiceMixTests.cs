using System.Runtime.InteropServices;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    [HudSuite("authored-sound-mix-voice")]
    static unsafe void CheckSourceSoundMixVoice(T6HudRig rig)
    {
        using var original = SourceDspFixture("sound_mix_voice_client.json");
        rig.Check(sizeof(T6SdVoiceMix.Voice) == 384 && sizeof(T6SdVoiceMix.Param) == 256, "source mixer voice and param complete layout");
        var scratch = new T6SdVoiceMix.Scratch();
        foreach (var c in original.RootElement.GetProperty("cases").EnumerateArray())
        {
            var before = c.GetProperty("before");
            byte[] voice = SourceDspImage(before, "voice"), param = SourceDspImage(before, "param"), buses = SourceDspImage(before, "buses"), ring = SourceDspImage(before, "ring");
            scratch.Decoded[0] = 123.25f;
            scratch.Pan[^1] = -456.5f;
            bool result;
            fixed (byte* v = voice, p = param)
                result = T6SdVoiceMix.Mix((T6SdVoiceMix.Voice*)v, c.GetProperty("nullParam").GetBoolean() ? null : (T6SdVoiceMix.Param*)p,
                    MemoryMarshal.Cast<byte, float>(buses.AsSpan()), MemoryMarshal.Cast<byte, short>(ring), scratch);
            rig.Check(result == c.GetProperty("result").GetBoolean(), "source mix return includes real eligibility/starvation branches");
            if (!result)
                rig.Check(scratch.Decoded[0] == 123.25f && scratch.Pan[^1] == -456.5f,
                    "ineligible source voice returns before clearing owned scratch");
            foreach (var item in new (string Name, byte[] Bytes)[] { ("voice", voice), ("param", param), ("buses", buses), ("ring", ring) })
                rig.Check(item.Bytes.AsSpan().SequenceEqual(SourceDspImage(c.GetProperty("after"), item.Name)),
                    $"unmodified full source {c.GetProperty("channels")}channel {c.GetProperty("mode")} complete {item.Name}");
        }
    }
}
