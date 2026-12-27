using System.Text.Json;
using T6.Content;

/// <summary>
/// The root-motion queries against the retail client: Data/xanim_delta.json.gz (delta_oracle.py) holds trees the client's
/// own setters and update drive over clips with generated delta parts (bDelta / bDelta3D, absent, constant and keyed
/// tracks, byte and ushort samples and key tables, looping clips) and, after every operation, its XAnimCalcDelta (t6mp
/// 00407d00, by weight and by goal weight), XAnimCalcAbsDelta (006103d0) answers for several animations, plus once per
/// case XAnimGetAbsDelta (00620410) of every animation at a spread of times. The port must return the same float bits.
/// </summary>
static class TreeDeltaCorpus
{
    static float[] Floats(JsonElement e) => [.. e.EnumerateArray().Select(TreeViewHarness.F)];

    internal static T6XAnimDeltaPart DeltaPart(JsonElement d)
    {
        var part = new T6XAnimDeltaPart();
        if (d.GetProperty("trans") is { ValueKind: JsonValueKind.Object } t)
        {
            int size = t.GetProperty("size").GetInt32();
            var trans = new T6XAnimDeltaTrans { Size = size, SmallTrans = t.GetProperty("small").GetBoolean() };
            if (size == 0)
            {
                trans.Frame0 = Floats(t.GetProperty("frame0"));
            }
            else
            {
                trans.Mins = Floats(t.GetProperty("mins"));
                trans.Scale = Floats(t.GetProperty("scale"));
                trans.Frames = [.. t.GetProperty("frames").EnumerateArray().Select(v => (ushort)v.GetInt32())];
                trans.Indices = [.. t.GetProperty("indices").EnumerateArray().Select(v => (ushort)v.GetInt32())];
            }
            part.Trans = trans;
        }
        T6XAnimDeltaQuat? Quat(string name)
        {
            if (d.GetProperty(name) is not { ValueKind: JsonValueKind.Object } q)
                return null;
            int size = q.GetProperty("size").GetInt32();
            return new T6XAnimDeltaQuat
            {
                Size = size,
                Frames = [.. q.GetProperty("frames").EnumerateArray().Select(v => (short)v.GetInt32())],
                Indices = size == 0 ? [] : [.. q.GetProperty("indices").EnumerateArray().Select(v => (ushort)v.GetInt32())],
            };
        }
        part.Quat2 = Quat("quat2");
        part.Quat = Quat("quat");
        return part;
    }

    static bool Same(ReadOnlySpan<float> have, JsonElement expected)
    {
        for (int i = 0; i < have.Length; ++i)
            if (BitConverter.SingleToUInt32Bits(have[i]) != expected[i].GetUInt32())
                return false;
        return true;
    }

    public static void Run(string path)
    {
        using JsonDocument document = TreeViewHarness.Open(path);
        int steps = 0, relative = 0, absolute = 0, clips = 0, failures = 0, caseNumber = 0;
        Span<float> rot = stackalloc float[4];
        Span<float> trans = stackalloc float[3];
        void Fail(string text)
        {
            if (++failures <= 12)
                Console.WriteLine("  delta " + text);
        }
        foreach (JsonElement c in document.RootElement.GetProperty("cases").EnumerateArray())
        {
            var world = new TreeGeneralCorpus.World(document.RootElement);
            if (world.Build(c.GetProperty("spec")) is { } error)
                throw new InvalidOperationException($"delta case {caseNumber}: the port refused the XAnim_s ({error})");
            foreach (JsonElement clip in c.GetProperty("clips").EnumerateArray())
            {
                uint anim = clip.GetProperty("anim").GetUInt32();
                T6XAnimCalc.XAnimGetAbsDelta(world.Anims, anim, rot, trans, TreeViewHarness.F(clip.GetProperty("time")));
                ++clips;
                if (!Same(rot, clip.GetProperty("rot")) || !Same(trans, clip.GetProperty("trans")))
                    Fail($"case {caseNumber}: XAnimGetAbsDelta of animation {anim} at {TreeViewHarness.F(clip.GetProperty("time")):R} differs from the client");
            }
            int stepNumber = 0;
            foreach (JsonElement step in c.GetProperty("steps").EnumerateArray())
            {
                TreeGeneralCorpus.Apply(world, step.GetProperty("op"));
                ++steps;
                string label = $"case {caseNumber} step {stepNumber} ({step.GetProperty("op").GetProperty("op").GetString()})";
                bool ok = true;
                foreach (JsonElement q in step.GetProperty("queries").GetProperty("rel").EnumerateArray())
                {
                    T6XAnimDObj obj = world.Trees[q.GetProperty("tree").GetInt32()].Obj;
                    T6XAnimCalc.XAnimCalcDelta(obj, q.GetProperty("anim").GetUInt32(), rot[..2], trans, q.GetProperty("goal").GetBoolean());
                    ++relative;
                    if (!Same(rot[..2], q.GetProperty("rot")) || !Same(trans, q.GetProperty("trans")))
                    {
                        ok = false;
                        Fail($"{label}: XAnimCalcDelta below animation {q.GetProperty("anim").GetUInt32()} differs from the client");
                    }
                }
                foreach (JsonElement q in step.GetProperty("queries").GetProperty("abs").EnumerateArray())
                {
                    T6XAnimDObj obj = world.Trees[q.GetProperty("tree").GetInt32()].Obj;
                    T6XAnimCalc.XAnimCalcAbsDelta(obj, q.GetProperty("anim").GetUInt32(), rot, trans);
                    ++absolute;
                    if (!Same(rot, q.GetProperty("rot")) || !Same(trans, q.GetProperty("trans")))
                    {
                        ok = false;
                        Fail($"{label}: XAnimCalcAbsDelta of animation {q.GetProperty("anim").GetUInt32()} differs from the client");
                    }
                }
                if (!ok)
                    break;
                ++stepNumber;
            }
            ++caseNumber;
        }
        Console.WriteLine($"xanim delta corpus: {relative} relative, {absolute} absolute and {clips} clip deltas over {steps} operations in {caseNumber} cases, {failures} mismatches");
        if (failures != 0)
            throw new InvalidOperationException($"{failures} XAnim deltas differ from the retail client");
        if (caseNumber != 150 || steps != 4906 || relative != 21413 || absolute != 22209 || clips != 16878)
            throw new InvalidOperationException("the complete committed XAnim delta corpus was not replayed");
    }
}
