using System.Buffers.Binary;
using System.Text;

namespace T6.Game;

internal static class T6ClientVisionSetTests
{
    [HudSuite("client-vision-sets")]
    static void Vision(T6HudRig rig)
    {
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["vision/thermal.vision"] = Encoding.Latin1.GetBytes(
                "r_filmEnable 1\nvc_LIB \"1 2 3 4\"\nvc_LIB \"9 9 9 9\"\nr_filmLut 3\n" +
                "r_reviveFX_edgeScale \"5 6 7\"\nsnd_masterRingmod 0.25\nr_postEmissiveBrightening 2\n"),
            ["vision/default.vision"] = Encoding.Latin1.GetBytes("r_filmEnable 0\nr_filmLut 4\n")
        };
        int loads = 0;
        var owner = new T6ClientVisionSets(path => { ++loads; return files.GetValueOrDefault(path); });
        rig.Check(!owner.SetInfrared("") && loads == 0 && owner.InfraredStyle == 0,
            "empty set follows client7d8940 early return without accessing files");
        rig.Check(owner.SetInfrared("thermal") && owner.InfraredName == "thermal" && owner.InfraredStyle == 1,
            "mode4 duration0 authentic successful load publishes immediate style1");
        byte[] state = owner.InfraredSettings.ToArray();
        rig.Check(state.Length == 480 && state[0] == 1 &&
            BinaryPrimitives.ReadSingleLittleEndian(state.AsSpan(4)) == 1 &&
            BinaryPrimitives.ReadSingleLittleEndian(state.AsSpan(16)) == 4 &&
            BinaryPrimitives.ReadSingleLittleEndian(state.AsSpan(372)) == 3 &&
            BinaryPrimitives.ReadSingleLittleEndian(state.AsSpan(396)) == 7 &&
            BinaryPrimitives.ReadSingleLittleEndian(state.AsSpan(444)) == 0.25f &&
            BinaryPrimitives.ReadSingleLittleEndian(state.AsSpan(476)) == 2,
            "complete descriptor offsets and first-successful-field semantics preserve all owner domains");
        int before = loads;
        rig.Check(owner.SetInfrared("THERMAL") && loads == before && owner.InfraredSettings.SequenceEqual(state),
            "case-insensitive eight-slot cache returns immutable captured state");
        rig.Check(!owner.SetInfrared("") && owner.InfraredName == "" && owner.InfraredStyle == 1 &&
            owner.InfraredSettings.SequenceEqual(state), "empty failed load copies name but preserves current settings and style");
        rig.Check(owner.SetInfrared("missing") && owner.InfraredSettings[0] == 0 &&
            BinaryPrimitives.ReadSingleLittleEndian(owner.InfraredSettings[372..]) == 4,
            "missing named file uses genuine default-file content");
        byte[] parsed = new byte[480];
        T6ClientVisionSets.Parse(Encoding.Latin1.GetBytes(
            "unknown 33\nr_filmEnable 0.5\nvc_LIB \"1 2\"\nvc_LIB \"8 7 6 5\"\nr_filmLut -2.5\n"), parsed);
        rig.Check(parsed[0] == 0 && BinaryPrimitives.ReadSingleLittleEndian(parsed.AsSpan(4)) == 8 &&
            BinaryPrimitives.ReadSingleLittleEndian(parsed.AsSpan(372)) == -2.5f,
            "integer bool scanning, malformed retry and unknown line skip match parser control flow");
        owner.Clear();
        rig.Check(owner.InfraredName == "" && owner.InfraredStyle == 0 && owner.InfraredSettings.IndexOfAnyExcept((byte)0) < 0,
            "level retirement clears vision records and cache names");
        var unavailable = new T6ClientVisionSets(_ => null);
        rig.Check(!unavailable.SetInfrared("thermal") && unavailable.InfraredStyle == 0,
            "absence of authored set and default never publishes invented settings");
    }
}
