using System.IO.Compression;
using System.Text.Json;
using T6.Content;
using T6.Content.Loader;

// XAnimRealDump <install> <map> <out.json.gz> [clips]
//
// Writes real XAnimParts of the retail install for Tests/XAnimOracle/real_oracle.py: the MP resident zones and the
// map's level zones are loaded, every XAnimParts is censused, and a deterministic sample (every clip with external
// key tables up to a cap, wide clips, clips with a "jumpcut" notetrack, then an even stride over the rest) is written
// with exactly what the runtime reads of it. The channel streams are written from the spans T6XAnimZoneParts hands
// XAnimCalc, not read a second way: a wrong stream length in the adapter shows as a pose the client disagrees with.
//
// This program compiles a private mirror of the T6Content sources at HEAD (XAnimRealDump.csproj), so it needs no
// shared project. Reading the install is all it does; nothing of the retail tree is built or run.
if (args.Length < 3)
{
    Console.Error.WriteLine("usage: XAnimRealDump <install> <map> <out.json.gz> [clips]");
    return 2;
}
string install = args[0], map = args[1], output = args[2];
int wanted = args.Length > 3 ? int.Parse(args[3]) : 140;
string language = T6ContentPlugin.LocalizationLanguage(install, out _) ?? "english";
using var images = new T6ImageSource(install, language);
using var database = new XAssetDatabase(install, language) { PackRegistry = images };
database.LoadMpResidentZones();
database.LoadMpLevel(map);

var strings = new Dictionary<string, uint>(StringComparer.Ordinal);
uint Intern(string s)
{
    if (!strings.TryGetValue(s, out uint id))
        strings.Add(s, id = (uint)strings.Count + 1);
    return id;
}
string NameOf(uint id) => strings.First(p => p.Value == id).Key;

var clips = new List<(string Zone, T6XAnimParts Parts, IT6XAnimPartsData Data)>();
var seen = new HashSet<uint>();
int crossChecked = 0, crossPoses = 0, crossFailures = 0;
double worstRotation = 0, worstTranslation = 0;
var crossPool = new T6XAnimInfoPool();
var crossCalc = new T6XAnimCalcAnimInfo();
foreach (LoadedZone zone in database.Zones)
    foreach (XAssetEntry entry in zone.OfType(XAssetType.XAnimParts))
    {
        if (entry.IsReference || entry.Header == 0 || !seen.Add(entry.Header))
            continue;
        T6XAnimParts parts = T6XAnimZoneParts.Create(zone, entry.Header, Intern, entry.IsDefault);
        clips.Add((zone.Name, parts, parts.Data!));
        CrossCheck(zone, entry.Header, parts);
    }

// An independent reading of the same zone memory: T6AnimExtractor.Decode (the provider's per-frame decoder, written
// before this runtime) against XAnimCalc through the adapter, at the first, a middle and the last frame of EVERY clip.
// The extractor's rotations are sign-continuous per bone, so rotations are compared as directions.
void CrossCheck(LoadedZone zone, uint header, T6XAnimParts parts)
{
    if (parts.BoneNames.Length == 0 || parts.BoneNames.Length > 158 || parts.BoneNames.Distinct().Count() != parts.BoneNames.Length)
        return;
    T6DecodedAnim decoded = T6AnimExtractor.Decode(zone, header);
    var anims = new T6XAnims("CROSS", 2);
    anims.Create(1, parts);
    anims.Blend(0, "root", 1, 1, 0);
    var tree = new T6XAnimTree(anims, crossPool);
    var obj = new T6XAnimDObj
    {
        Tree = tree,
        ModelBoneNames = [parts.BoneNames],
        Models = [new T6XAnimModel { NumBones = parts.BoneNames.Length, NumRootBones = parts.BoneNames.Length }],
    };
    tree.XAnimSetGoalWeight(obj, 0, 1.0f, 0.0f, 1.0f);
    tree.XAnimSetGoalWeight(obj, 1, 1.0f, 0.0f, 1.0f);
    float[] mat = new float[parts.BoneNames.Length * 8];
    int last = parts.NumFrames;
    ++crossChecked;
    foreach (int frame in new[] { 0, last / 2, last }.Distinct())
    {
        tree.XAnimSetTime(1, last == 0 || frame == last ? 1.0f : (float)frame / last);
        Array.Clear(obj.SkelAnimPartBits);
        T6XAnimCalc.DObjCalcAnim(obj, [0xffffffff, 0xffffffff, 0xffffffff, 0xffffffff, 0xffffffff], crossCalc, mat);
        ++crossPoses;
        bool bad = false;
        for (int bone = 0; bone < parts.BoneNames.Length; ++bone)
        {
            var q = new System.Numerics.Quaternion(mat[bone * 8], mat[bone * 8 + 1], mat[bone * 8 + 2], mat[bone * 8 + 3]);
            var want = decoded.Rotations[bone][frame];
            double rotation = q.LengthSquared() < 1e-12f || want.LengthSquared() < 1e-12f
                ? Math.Abs(q.Length() - want.Length())
                : 1.0 - Math.Abs(System.Numerics.Quaternion.Dot(System.Numerics.Quaternion.Normalize(q), System.Numerics.Quaternion.Normalize(want)));
            var t = new System.Numerics.Vector3(mat[bone * 8 + 4], mat[bone * 8 + 5], mat[bone * 8 + 6]);
            double translation = (t - decoded.Translations[bone][frame]).Length();
            worstRotation = Math.Max(worstRotation, rotation);
            worstTranslation = Math.Max(worstTranslation, translation);
            bad |= rotation > 1e-4 || translation > 1e-2;
        }
        if (bad && ++crossFailures <= 10)
            Console.WriteLine($"  CROSS-CHECK FAILED: '{parts.Name}' frame {frame} of {last}");
    }
    tree.XAnimFreeTree();
}
clips.Sort((a, b) => string.CompareOrdinal(a.Parts.Name, b.Parts.Name));

uint end = Intern("end"), jumpcut = Intern("jumpcut");
int noNotify = 0, lastNotOne = 0, wide = 0, external = 0, withJumpcut = 0, zeroFrames = 0, unsorted = 0, delta2 = 0, delta3 = 0, deltaNoPart = 0;
var categories = new long[10];
foreach (var (_, parts, data) in clips)
{
    if (parts.Notify.Length == 0)
        ++noNotify;
    else if (parts.Notify[^1].Time != 1.0f)
        ++lastNotOne;
    for (int i = 1; i < parts.Notify.Length; ++i)
        if (parts.Notify[i].Time < parts.Notify[i - 1].Time)
        {
            ++unsorted;
            break;
        }
    if (parts.NumFrames > 0xff)
        ++wide;
    if (parts.NumFrames == 0)
        ++zeroFrames;
    if (data.Indices.Length != 0)
        ++external;
    if (parts.Notify.Any(n => n.Name == jumpcut))
        ++withJumpcut;
    if (parts.Delta)
        ++delta2;
    if (parts.Delta3D)
        ++delta3;
    if ((parts.Delta || parts.Delta3D) && parts.DeltaPart is null)
        ++deltaNoPart;
    for (int i = 0; i < 10; ++i)
        categories[i] += data.BoneCount[i];
}
Console.WriteLine($"{clips.Count} XAnimParts in {database.Zones.Count} zones: {wide} wide (numframes >= 256), {zeroFrames} with numframes 0, " +
    $"{external} with external key tables, {withJumpcut} with a jumpcut notetrack");
Console.WriteLine($"  notetracks: {noNotify} clips without any, {lastNotOne} whose last notetrack is not at time 1, {unsorted} not in time order");
Console.WriteLine($"  bones per channel category: {string.Join(' ', categories)}");
Console.WriteLine($"  adapter + XAnimCalc against T6AnimExtractor.Decode: {crossPoses} poses of {crossChecked} clips, {crossFailures} beyond tolerance " +
    $"(worst rotation 1 - |dot| {worstRotation:E2}, worst translation {worstTranslation:E2})");
if (crossFailures != 0)
    return 1;
Console.WriteLine($"  root motion: {delta2} bDelta clips, {delta3} bDelta3D clips, {deltaNoPart} of them without delta parts");

var chosen = new List<int>();
void Take(Func<(string Zone, T6XAnimParts Parts, IT6XAnimPartsData Data), bool> wantedClip, int cap)
{
    for (int i = 0; i < clips.Count && cap > 0; ++i)
        if (!chosen.Contains(i) && wantedClip(clips[i]))
        {
            chosen.Add(i);
            --cap;
        }
}
Take(c => c.Data.Indices.Length != 0, 30);
Take(c => c.Parts.NumFrames > 0xff, 20);
Take(c => c.Parts.Notify.Any(n => n.Name == jumpcut), 15);
Take(c => c.Parts.NumFrames == 0, 5);
Take(c => c.Parts.LeftHandGripIK, 5);
Take(c => c.Parts.Delta && c.Parts.DeltaPart is { Trans.Size: > 0 } && c.Parts.NumFrames > 0xff, 6);
Take(c => c.Parts.Delta && c.Parts.DeltaPart is { Quat2.Size: > 0 }, 10);
Take(c => c.Parts.Delta3D, 10);
Take(c => c.Parts.Delta && c.Parts.Loop, 6);
int rest = Math.Max(0, wanted - chosen.Count);
if (rest > 0)
{
    int stride = Math.Max(1, clips.Count / rest);
    for (int i = stride / 2; i < clips.Count && rest > 0; i += stride)
        if (!chosen.Contains(i))
        {
            chosen.Add(i);
            --rest;
        }
}
chosen.Sort();

using (var file = File.Create(output))
using (var gzip = new GZipStream(file, CompressionLevel.SmallestSize))
using (var json = new Utf8JsonWriter(gzip))
{
    json.WriteStartObject();
    json.WriteString("map", map);
    json.WriteNumber("total_clips", clips.Count);
    json.WriteStartArray("clips");
    foreach (int index in chosen)
    {
        var (zone, parts, data) = clips[index];
        json.WriteStartObject();
        json.WriteString("name", parts.Name);
        json.WriteString("zone", zone);
        json.WriteNumber("freq", BitConverter.SingleToUInt32Bits(parts.Frequency));
        json.WriteBoolean("loop", parts.Loop);
        json.WriteNumber("entry", BitConverter.SingleToUInt32Bits(parts.LoopEntryTime));
        json.WriteBoolean("ik", parts.LeftHandGripIK);
        json.WriteNumber("numframes", parts.NumFrames);
        void Numbers<T>(string name, ReadOnlySpan<T> values, Func<T, long> convert)
        {
            json.WriteStartArray(name);
            foreach (T value in values)
                json.WriteNumberValue(convert(value));
            json.WriteEndArray();
        }
        Numbers("counts", data.BoneCount, v => v);
        Numbers("data_byte", data.DataByte, v => v);
        Numbers("data_short", data.DataShort, v => v);
        Numbers("data_float", data.DataFloat, v => BitConverter.SingleToUInt32Bits(v));
        Numbers("random_short", data.RandomDataShort, v => v);
        Numbers("random_byte", data.RandomDataByte, v => v);
        Numbers("indices", data.Indices, v => v);
        if (parts.DeltaPart is { } delta && (parts.Delta || parts.Delta3D))
        {
            // The shape delta_oracle.py generates: kind 1 bDelta, 2 bDelta3D; each track null, constant (size 0) or keyed.
            json.WriteStartObject("delta");
            json.WriteNumber("numframes", parts.NumFrames);
            json.WriteNumber("kind", parts.Delta ? 1 : 2);
            if (delta.Trans is { } trans)
            {
                json.WriteStartObject("trans");
                json.WriteNumber("size", trans.Size);
                json.WriteBoolean("small", trans.SmallTrans);
                if (trans.Size == 0)
                {
                    Numbers<float>("frame0", trans.Frame0, v => BitConverter.SingleToUInt32Bits(v));
                }
                else
                {
                    Numbers<float>("mins", trans.Mins, v => BitConverter.SingleToUInt32Bits(v));
                    Numbers<float>("scale", trans.Scale, v => BitConverter.SingleToUInt32Bits(v));
                    Numbers<ushort>("frames", trans.Frames, v => v);
                    Numbers<ushort>("indices", trans.Indices, v => v);
                }
                json.WriteEndObject();
            }
            else
            {
                json.WriteNull("trans");
            }
            void Quat(string name, T6XAnimDeltaQuat? quat)
            {
                if (quat is null)
                {
                    json.WriteNull(name);
                    return;
                }
                json.WriteStartObject(name);
                json.WriteNumber("size", quat.Size);
                Numbers<short>("frames", quat.Frames, v => v);
                if (quat.Size != 0)
                    Numbers<ushort>("indices", quat.Indices, v => v);
                json.WriteEndObject();
            }
            Quat("quat2", delta.Quat2);
            Quat("quat", delta.Quat);
            json.WriteEndObject();
        }
        else
        {
            json.WriteNull("delta");
        }
        json.WriteStartArray("bones");
        foreach (uint bone in parts.BoneNames)
            json.WriteStringValue(NameOf(bone));
        json.WriteEndArray();
        json.WriteStartArray("notes");
        foreach (T6XAnimNotifyInfo notify in parts.Notify)
        {
            json.WriteStartArray();
            json.WriteStringValue(NameOf(notify.Name));
            json.WriteNumberValue(BitConverter.SingleToUInt32Bits(notify.Time));
            json.WriteEndArray();
        }
        json.WriteEndArray();
        json.WriteEndObject();
    }
    json.WriteEndArray();
    json.WriteEndObject();
}
Console.WriteLine($"wrote {chosen.Count} clips to {output}");
_ = end;
return 0;
