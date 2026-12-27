using System.Text.Json;
using T6.Content;

/// <summary>The packed channels of a corpus clip, as the oracle wrote them into the client's XAnimParts.</summary>
sealed class TreeChannels : IT6XAnimPartsData
{
    readonly byte[] boneCount, dataByte, randomDataByte;
    readonly ushort[] dataShort, indices;
    readonly float[] dataFloat;
    readonly short[] randomDataShort;

    public TreeChannels(JsonElement ch)
    {
        boneCount = [.. ch.GetProperty("counts").EnumerateArray().Select(v => (byte)v.GetInt32())];
        dataByte = [.. ch.GetProperty("data_byte").EnumerateArray().Select(v => (byte)v.GetInt32())];
        dataShort = [.. ch.GetProperty("data_short").EnumerateArray().Select(v => (ushort)v.GetInt32())];
        dataFloat = [.. ch.GetProperty("data_float").EnumerateArray().Select(v => BitConverter.UInt32BitsToSingle(v.GetUInt32()))];
        randomDataShort = [.. ch.GetProperty("random_short").EnumerateArray().Select(v => (short)v.GetInt32())];
        // The byte translation decode loads four bytes per sample: the client reads one byte past the last sample (zero in the harness).
        randomDataByte = [.. ch.GetProperty("random_byte").EnumerateArray().Select(v => (byte)v.GetInt32())];
        indices = [.. ch.GetProperty("indices").EnumerateArray().Select(v => (ushort)v.GetInt32())];
    }

    public ReadOnlySpan<byte> BoneCount => boneCount;
    public ReadOnlySpan<byte> DataByte => dataByte;
    public ReadOnlySpan<ushort> DataShort => dataShort;
    public ReadOnlySpan<float> DataFloat => dataFloat;
    public ReadOnlySpan<short> RandomDataShort => randomDataShort;
    public ReadOnlySpan<byte> RandomDataByte => randomDataByte;
    public ReadOnlySpan<ushort> Indices => indices;
}

/// <summary>
/// DObjCalcAnim against the retail client: Data/xanim_calc.json.gz (calc_oracle.py) holds trees the client's own setters
/// and update built over clips with generated channel data, and after every operation the pose its DObjCalcAnim (t6mp
/// 00449710 -> XAnimCalc 008e3ae0 and the leaf, blend and additive routines below it) wrote for a two-model object. The
/// port replays the operations and must produce the same DObjAnimMat bits for every bone (the buffer starts from the
/// oracle's pattern, so an untouched bone is checked too), the same DObj flags and the same skeleton part bits.
/// </summary>
static class TreeCalcCorpus
{
    public static void Run(string path)
    {
        using JsonDocument document = TreeViewHarness.Open(path);
        int steps = 0, poses = 0, failures = 0, caseNumber = 0;
        var calc = new T6XAnimCalcAnimInfo();
        foreach (JsonElement c in document.RootElement.GetProperty("cases").EnumerateArray())
        {
            var world = new TreeGeneralCorpus.World(document.RootElement);
            if (world.Build(c.GetProperty("spec")) is { } error)
                throw new InvalidOperationException($"calc case {caseNumber}: the port refused the XAnim_s ({error})");
            int stepNumber = 0;
            foreach (JsonElement step in c.GetProperty("steps").EnumerateArray())
            {
                TreeGeneralCorpus.Apply(world, step.GetProperty("op"));
                ++steps;
                bool ok = true;
                foreach (JsonElement pose in step.GetProperty("poses").EnumerateArray())
                {
                    T6XAnimDObj obj = world.Trees[pose.GetProperty("tree").GetInt32()].Obj;
                    int bones = obj.NumBones;
                    float[] mat = new float[bones * 8];
                    for (int i = 0; i < mat.Length; ++i)
                        mat[i] = 1000.0f * (i / 8) + (i % 8);
                    if (!pose.GetProperty("keep").GetBoolean())
                        Array.Clear(obj.SkelAnimPartBits);
                    uint[] bits = [.. pose.GetProperty("bits").EnumerateArray().Select(b => b.GetUInt32())];
                    T6XAnimCalc.DObjCalcAnim(obj, bits, calc, mat);
                    ++poses;
                    JsonElement expected = pose.GetProperty("mat");
                    bool same = obj.Flags == pose.GetProperty("flags").GetInt32() &&
                        obj.SkelAnimPartBits.SequenceEqual(pose.GetProperty("skel").EnumerateArray().Select(b => b.GetUInt32()));
                    for (int i = 0; i < mat.Length && same; ++i)
                        same = BitConverter.SingleToUInt32Bits(mat[i]) == expected[i].GetUInt32();
                    if (!same)
                    {
                        ok = false;
                        if (++failures <= 12)
                        {
                            int at = Enumerable.Range(0, mat.Length).FirstOrDefault(i => BitConverter.SingleToUInt32Bits(mat[i]) != expected[i].GetUInt32(), -1);
                            Console.WriteLine($"  calc case {caseNumber} step {stepNumber} ({step.GetProperty("op").GetProperty("op").GetString()}): the pose differs from the client" +
                                (at < 0 ? " (flags / part bits)" : $" at bone {at / 8} float {at % 8}: {mat[at]:R} vs {BitConverter.UInt32BitsToSingle(expected[at].GetUInt32()):R}"));
                        }
                    }
                }
                if (!ok)
                    break;
                ++stepNumber;
            }
            ++caseNumber;
        }
        Console.WriteLine($"xanim calc corpus: {poses} poses over {steps} operations in {caseNumber} cases, {failures} mismatches");
        if (failures != 0)
            throw new InvalidOperationException($"{failures} XAnim poses differ from the retail client");
        if (caseNumber != 200 || steps != 7074 || poses != 8964)
            throw new InvalidOperationException("the complete committed XAnim calc corpus was not replayed");
    }
}
