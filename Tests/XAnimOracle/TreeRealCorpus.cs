using System.Text;
using System.Text.Json;
using T6.Content;

/// <summary>
/// DObjCalcAnim on real clips against the retail client. Data/xanim_real_clips.json.gz holds XAnimParts of the retail
/// install exactly as the port's zone adapter reads them (XAnimRealDump: the header values and the channel streams as
/// T6XAnimZoneParts slices them); Data/xanim_real.json.gz (real_oracle.py) holds the poses the client's own
/// DObjCalcAnim (t6mp 00449710) wrote for each clip, played as the one leaf of a tree on an object with the clip's bones
/// (shuffled, some dropped, some foreign), at 0, 1, the frame boundaries, random times and the frame in front of every
/// notetrack. The port must produce the same DObjAnimMat bits for every bone of every pose.
/// </summary>
static class TreeRealCorpus
{
    public static void Run(string clipsPath, string posesPath)
    {
        using JsonDocument clips = TreeViewHarness.Open(clipsPath);
        using JsonDocument poses = TreeViewHarness.Open(posesPath);
        int clipCount = 0, poseCount = 0, bonePoses = 0, deltaCount = 0, failures = 0;
        var calc = new T6XAnimCalcAnimInfo();
        foreach (JsonElement c in poses.RootElement.GetProperty("cases").EnumerateArray())
        {
            JsonElement clip = clips.RootElement.GetProperty("clips")[c.GetProperty("clip").GetInt32()];
            if (clip.GetProperty("name").GetString() != c.GetProperty("name").GetString())
                throw new InvalidOperationException("the pose corpus was made from another clip dump");
            var strings = new T6XAnimStringTable();
            var pool = new T6XAnimInfoPool(strings);
            var boneIds = new Dictionary<string, uint>(StringComparer.Ordinal);
            uint Bone(string name)
            {
                if (!boneIds.TryGetValue(name, out uint id))
                    boneIds.Add(name, id = (uint)(0x300 + boneIds.Count * 7));
                return id;
            }
            uint Note(string name) => name switch
            {
                "end" => strings.EndNotetrackName,
                "jumpcut" => strings.JumpcutName,
                _ => strings.GetStringOfSize(Encoding.Latin1.GetBytes(name + "\0")),
            };
            var parts = new T6XAnimParts
            {
                Name = clip.GetProperty("name").GetString()!,
                Frequency = TreeViewHarness.F(clip.GetProperty("freq")),
                Loop = clip.GetProperty("loop").GetBoolean(),
                LoopEntryTime = TreeViewHarness.F(clip.GetProperty("entry")),
                LeftHandGripIK = clip.GetProperty("ik").GetBoolean(),
                NumFrames = clip.GetProperty("numframes").GetInt32(),
                Delta = clip.GetProperty("delta") is { ValueKind: JsonValueKind.Object } d2 && d2.GetProperty("kind").GetInt32() == 1,
                Delta3D = clip.GetProperty("delta") is { ValueKind: JsonValueKind.Object } d3 && d3.GetProperty("kind").GetInt32() == 2,
                DeltaPart = clip.GetProperty("delta") is { ValueKind: JsonValueKind.Object } dp ? TreeDeltaCorpus.DeltaPart(dp) : null,
                Notify = [.. clip.GetProperty("notes").EnumerateArray().Select(n => new T6XAnimNotifyInfo(Note(n[0].GetString()!), TreeViewHarness.F(n[1])))],
                Data = new TreeChannels(clip),
            };
            JsonElement model = c.GetProperty("model");
            // Bone names are compared by id only, so the ids need to be distinct per name, not the oracle's.
            uint[] modelBones = [.. model.GetProperty("bones").EnumerateArray().Select(b => Bone(b.GetString()!))];
            parts.BoneNames = [.. clip.GetProperty("bones").EnumerateArray().Select(b => Bone(b.GetString()!))];
            var anims = new T6XAnims("REAL", 2);
            anims.Create(1, parts);
            anims.Blend(0, "root", 1, 1, 0);
            anims.SetupSyncNodes();
            var tree = new T6XAnimTree(anims, pool);
            var obj = new T6XAnimDObj
            {
                Tree = tree,
                ModelBoneNames = [modelBones],
                Models =
                [
                    new T6XAnimModel
                    {
                        NumBones = modelBones.Length,
                        NumRootBones = model.GetProperty("roots").GetInt32(),
                        LocalQuats = [.. model.GetProperty("quats").EnumerateArray().SelectMany(q => q.EnumerateArray().Select(v => (short)v.GetInt32()))],
                    },
                ],
            };
            tree.XAnimSetGoalWeight(obj, 0, 1.0f, 0.0f, 1.0f);
            tree.XAnimSetGoalWeight(obj, 1, 1.0f, 0.0f, 1.0f);
            float[] mat = new float[modelBones.Length * 8];
            foreach (JsonElement pose in c.GetProperty("poses").EnumerateArray())
            {
                tree.XAnimSetTime(1, TreeViewHarness.F(pose.GetProperty("time")));
                for (int i = 0; i < mat.Length; ++i)
                    mat[i] = 1000.0f * (i / 8) + (i % 8);
                Array.Clear(obj.SkelAnimPartBits);
                T6XAnimCalc.DObjCalcAnim(obj, [0xffffffff, 0xffffffff, 0xffffffff, 0xffffffff, 0xffffffff], calc, mat);
                ++poseCount;
                bonePoses += modelBones.Length;
                JsonElement expected = pose.GetProperty("mat");
                int at = -1;
                for (int i = 0; i < mat.Length && at < 0; ++i)
                    if (BitConverter.SingleToUInt32Bits(mat[i]) != expected[i].GetUInt32())
                        at = i;
                if (at >= 0 || obj.Flags != pose.GetProperty("flags").GetInt32())
                {
                    if (++failures <= 12)
                        Console.WriteLine($"  real clip '{parts.Name}' at time {TreeViewHarness.F(pose.GetProperty("time")):R}: " +
                            (at < 0 ? "the DObj flags differ" : $"bone {at / 8} float {at % 8} is {mat[at]:R}, the client's {BitConverter.UInt32BitsToSingle(expected[at].GetUInt32()):R}"));
                }
            }
            Span<float> rot = stackalloc float[4];
            Span<float> trans = stackalloc float[3];
            foreach (JsonElement delta in c.GetProperty("deltas").EnumerateArray())
            {
                T6XAnimCalc.XAnimGetAbsDelta(anims, 1, rot, trans, TreeViewHarness.F(delta.GetProperty("time")));
                ++deltaCount;
                bool same = true;
                for (int i = 0; i < 4; ++i)
                    same &= BitConverter.SingleToUInt32Bits(rot[i]) == delta.GetProperty("rot")[i].GetUInt32();
                for (int i = 0; i < 3; ++i)
                    same &= BitConverter.SingleToUInt32Bits(trans[i]) == delta.GetProperty("trans")[i].GetUInt32();
                if (!same && ++failures <= 12)
                    Console.WriteLine($"  real clip '{parts.Name}' at time {TreeViewHarness.F(delta.GetProperty("time")):R}: the absolute delta differs from the client");
            }
            ++clipCount;
        }
        Console.WriteLine($"xanim real-clip corpus: {poseCount} poses ({bonePoses} bone poses) and {deltaCount} absolute deltas of {clipCount} retail clips, {failures} mismatches");
        if (failures != 0)
            throw new InvalidOperationException($"{failures} real-clip poses differ from the retail client");
    }
}
