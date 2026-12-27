using System.Text;
using System.Text.Json;
using System.Numerics;
using Ferrite.Managed;
using T6.Content;

// The skeletal part of `provider`: KJ01 / AJ01 (Ferrite's neutral skeletal mesh and animation-set documents) through the
// same JSON transport and engine acceptance rules as the other representations, a C# mirror of the converter's
// acceptance rules (the native converter itself is exercised by FerriteNeutralSkeletalConverterTests over the documents
// this section exports when T6_EXPORT_SKELETAL names a directory), and the runtime's Model flow for a skeletal Model:
// MDL0 -> KJ01 with its material dependencies, then ANM0 -> AJ01 of the same identity (Produced, not NotFound).
internal static partial class ProviderCommand
{
    const uint KJ01 = 0x31304A4B, AJ01 = 0x31304A41;

    public static int RunSkeletalTopologyShapes()
    {
        var report = new Report();
        static T6SkeletalModel Empty(int authored = 0, int nonRenderable = 0, int unsupported = 0)
        {
            var model = new T6SkeletalModel { Name = "topology", RootBoneCount = 1, Radius = 32 };
            model.Bones.Add(new("root", -1, Vector3.Zero, Quaternion.Identity,
                Vector3.Zero, Quaternion.Identity, Vector3.Zero, Quaternion.Identity,
                0, Vector3.Zero, Vector3.Zero, Vector3.Zero, 0));
            model.Lods.Add(new() { Distance = 100, AuthoredSurfaceCount = authored,
                NonRenderableSurfaceCount = nonRenderable, UnsupportedSurfaceCount = unsupported });
            return model;
        }
        var empty = Empty();
        var mesh = Neutral.SkeletalMesh(T6ContentPlugin.WriteSkeletalMeshDocument(empty, "models/topology"));
        report.Expect(mesh.Bones == 1 && mesh.Lods == 1 && mesh.LodVertices.SequenceEqual(new[] { 0 }) &&
            mesh.MaterialSlots.Count == 0, "authored empty LOD preserves skeleton and exact zero render topology");
        empty.Lods.Add(new() { Distance = 200 });
        report.Expect(Neutral.SkeletalMesh(T6ContentPlugin.WriteSkeletalMeshDocument(empty, "models/topology")).Lods == 2,
            "multiple authored empty LODs retain their exact count");
        report.Expect(Neutral.SkeletalMesh(T6ContentPlugin.WriteSkeletalMeshDocument(Empty(2, 2), "models/topology")).LodVertices[0] == 0,
            "source surfaces explicitly excluded from rendering remain valid empty topology");
        report.Throws<InvalidDataException>(() => T6ContentPlugin.WriteSkeletalMeshDocument(Empty(1, 0, 1), "models/topology"),
            "unsupported source surfaces cannot masquerade as an authored empty LOD");
        report.Throws<InvalidDataException>(() => T6ContentPlugin.WriteSkeletalMeshDocument(Empty(1), "models/topology"),
            "unaccounted source surfaces cannot masquerade as an authored empty LOD");
        var orphan = Empty();
        orphan.Lods[0].Indices.Add(0);
        report.Throws<InvalidDataException>(() => T6ContentPlugin.WriteSkeletalMeshDocument(orphan, "models/topology"),
            "empty sections reject orphaned indices");
        return report.Summarize();
    }

    // A body, a gun, a world gun and the first-person arms; the animation sets are the families their skeletons are driven by.
    static readonly (string Model, string[] Sets)[] SkeletalSamples =
    [
        ("c_usa_mp_fbi_assault_fb", ["p~pb_b_knife_crouch_", "p~pb_ar_stand_"]),
        ("c_usa_mp_fbi_longsleeve_viewhands", ["w~an94_mp", "a~viewmodel_an94_ads_up"]),
        ("t6_wpn_ar_an94_view", ["w~an94_mp"]),
        ("t6_wpn_ar_an94_world", []),
        ("t6_attach_optic_rangefinder_view", ["w~lsat_mp"]),
        ("collision_physics_64x64x64", []),
    ];

    static void SkeletalChecks(Report report, T6ContentPlugin plugin, Host host)
    {
        report.Section("skeletal models and animations (KJ01 / AJ01)");
        string? export = Environment.GetEnvironmentVariable("T6_EXPORT_SKELETAL");
        if (export is { Length: > 0 })
            Directory.CreateDirectory(export);
        foreach (var (model, sets) in SkeletalSamples)
        {
            string identity = T6ContentPlugin.SkeletalIdentity(model);
            var request = Request.Content(identity, MDL0, 5);
            if (!report.Expect(host.Resolve(request, report) == new ExternalContentResolution(1, 2, 4),
                    $"skeletal Model '{model}' resolves Present/Authoritative/Generated"))
                continue;
            var capture = host.Capture(request, ExternalContentCaptureKind.Content, Limits.Asset, 2, report);
            if (capture.Result.Status == 2)
            {
                report.Pending($"'{model}' is not in the loaded zones");
                continue;
            }
            if (!report.ExpectProduced(capture, plugin, $"skeletal Model '{model}'", quiet: true) ||
                capture.Records is not [{ FourCC: KJ01 } record])
                continue;
            var mesh = report.Try(() => Neutral.SkeletalMesh(record.Payload), $"KJ01 '{model}' passes the converter rules", quiet: true);
            if (mesh is null)
                continue;
            report.Pass($"KJ01 '{model}': {mesh.Bones} bones, {mesh.Lods} LODs ({string.Join("/", mesh.LodVertices)} vertices), " +
                $"{mesh.MaterialSlots.Count} material slots, {record.Payload.Length / 1024.0:F0} KiB");
            report.Expect(mesh.Path == identity, $"KJ01 path echoes '{identity}'");
            if (export is { Length: > 0 })
                File.WriteAllBytes(Path.Combine(export, model + ".kj01.json"), record.Payload);

            // The Model's materials become servable after its capture (a discovered dependency: NotFound is tolerated).
            int materialsPresent = 0;
            foreach (string slot in mesh.MaterialSlots)
                if (host.Resolve(Request.Content(slot, MAT0, 1), report) == new ExternalContentResolution(1, 2, 4))
                    ++materialsPresent;
            report.Expect(materialsPresent == mesh.MaterialSlots.Count,
                $"every material slot of '{model}' resolves Present after its capture ({materialsPresent}/{mesh.MaterialSlots.Count})");
            if (mesh.MaterialSlots.Count != 0)
            {
                var material = host.Capture(Request.Content(mesh.MaterialSlots[0], MAT0, 1), ExternalContentCaptureKind.Content, Limits.Asset, 2, report);
                report.Expect(material.Result.Status == 9 && material.Records is [{ FourCC: MJ01 }], $"material '{mesh.MaterialSlots[0]}' is Produced as MJ01");
            }

            foreach (string? set in new string?[] { null }.Concat(sets))
            {
                string animationIdentity = T6ContentPlugin.SkeletalIdentity(model, set);
                var animationRequest = Request.Content(animationIdentity, ANM0, 6);
                if (!report.Expect(host.Resolve(animationRequest, report) == new ExternalContentResolution(1, 2, 4),
                        $"skeletal animation '{animationIdentity}' resolves Present"))
                    continue;
                var animation = host.Capture(animationRequest, ExternalContentCaptureKind.Content, Limits.Asset, 2, report);
                if (animation.Result.Status == 2)
                {
                    report.Pending($"animation set '{set}' selects no animation that drives '{model}'");
                    continue;
                }
                if (!report.ExpectProduced(animation, plugin, $"skeletal animations '{animationIdentity}'", quiet: true) ||
                    animation.Records is not [{ FourCC: AJ01 } animationRecord])
                    continue;
                var info = report.Try(() => Neutral.AnimationSet(animationRecord.Payload), $"AJ01 '{animationIdentity}' passes the converter rules", quiet: true);
                if (info is null)
                    continue;
                report.Pass($"AJ01 '{model}' {set ?? "(skeleton)"}: {info.Bones} bones, {info.Clips} clips, {info.Frames} frames, " +
                    $"{info.Notifies} notifies, {info.Hitboxes} hit boxes, {animationRecord.Payload.Length / 1024.0:F0} KiB");
                report.Expect(info.Bones == mesh.Bones, $"AJ01 bone count equals KJ01 boneCount ({mesh.Bones})");
                if (export is { Length: > 0 })
                    File.WriteAllBytes(Path.Combine(export, model + "." + (set ?? "skeleton").Replace('~', '-') + ".aj01.json"), animationRecord.Payload);
            }
        }
        // The live skeletal loader asks for a filename, unlike the extension-free world dependency tests above.
        string liveModel = T6ContentPlugin.SkeletalIdentity("t6_wpn_ar_an94_view", "w~an94_mp");
        foreach (var (fourCC, subtype) in new[] { (MDL0, 5u), (ANM0, 6u) })
        {
            var request = Request.Content(liveModel + ".mdl", fourCC, subtype);
            var captured = host.Capture(request, ExternalContentCaptureKind.Content, Limits.Asset, 2, report);
            if (!report.ExpectProduced(captured, plugin, $"live suffixed {(fourCC == MDL0 ? "model" : "animation")} capture") || captured.Records.Count != 1)
                continue;
            var record = captured.Records[0];
            report.Expect(record.Identity == request.Identity, "live record header preserves suffixed request identity");
            using var doc = JsonDocument.Parse(record.Payload);
            // The mesh document names the XModel alone (one mesh product for every animation set that requests it);
            // the animation document names the XModel and the set. Neither keeps the request's extension.
            string expectedPath = fourCC == MDL0 ? T6ContentPlugin.SkeletalIdentity("t6_wpn_ar_an94_view") : liveModel;
            report.Expect(doc.RootElement.GetProperty("path").GetString() == expectedPath,
                "live neutral skeletal document retains extension-free model identity");
            if (fourCC == MDL0) report.Try(() => Neutral.SkeletalMesh(record.Payload), "live KJ01 passes native converter model-identity rules");
            else report.Try(() => Neutral.AnimationSet(record.Payload), "live AJ01 passes native converter model-identity rules");
        }
        // A common hands skeleton must retain both weapon clip banks when a dual table supplies left-hand files.
        var banks = new List<HashSet<string>>();
        foreach (string set in new[] { "w~an94_mp", "w~lsat_mp", "w~an94_mp|lsat_mp" })
        {
            string identity = T6ContentPlugin.SkeletalIdentity("c_usa_mp_fbi_longsleeve_viewhands", set);
            var captured = host.Capture(Request.Content(identity, ANM0, 6), ExternalContentCaptureKind.Content, Limits.Asset, 2, report);
            if (!report.ExpectProduced(captured, plugin, $"assembled hands bank {set}") || captured.Records.Count != 1) continue;
            using var document = JsonDocument.Parse(captured.Records[0].Payload);
            banks.Add(document.RootElement.GetProperty("clips").EnumerateArray()
                .Select(clip => clip.GetProperty("name").GetString()!).ToHashSet(StringComparer.OrdinalIgnoreCase));
        }
        if (banks.Count == 3)
        {
            report.Expect(banks[0].Except(banks[1]).Any() && banks[1].Except(banks[0]).Any(), "retail fixture banks exercise different mapped animations");
            banks[0].UnionWith(banks[1]);
            report.Expect(banks[2].SetEquals(banks[0]), "assembled hands preserve both complete clip banks without duplicate clips");
        }
        // Unknown models and malformed skeletal identities.
        var missing = host.Capture(Request.Content(T6ContentPlugin.SkeletalIdentity("no_such_model"), MDL0, 5),
            ExternalContentCaptureKind.Content, Limits.Asset, 2, report);
        report.Expect(missing.Result == new ExternalContentResolution(2, 1, 0) && missing.Records.Count == 0,
            "a skeletal Model the zones do not hold is NotFound (2,1,0)");
        report.Expect(host.Resolve(Request.Content(T6ContentPlugin.SkeletalMeshPrefix + "a/b/c", MDL0, 5), report) == new ExternalContentResolution(2, 1, 0),
            "a skeletal identity with a third segment is NotFound");
        report.Expect(host.Resolve(Request.Content(T6ContentPlugin.SkeletalIdentity("x", "z~y"), MDL0, 5), report) == new ExternalContentResolution(2, 1, 0),
            "an unknown animation set kind is NotFound");
        report.Expect(host.Resolve(Request.Content(T6ContentPlugin.SkeletalIdentity("c_usa_mp_fbi_assault_fb"), MAT0, 1), report).Status == 3,
            "a skeletal identity requested as a material is MissingRepresentation");
    }


    // A C# mirror of ferrite_neutral_asset_converter.cpp convert_skeletal_mesh / convert_animation_set's acceptance rules.
    static partial class Neutral
    {
        public sealed record SkeletalMeshInfo(string Path, int Bones, int Lods, List<int> LodVertices, List<string> MaterialSlots);

        public sealed record AnimationSetInfo(string Path, int Bones, int Clips, long Frames, int Notifies, int Hitboxes);

        public static SkeletalMeshInfo SkeletalMesh(byte[] payload)
        {
            Require(payload.Length != 0, "neutral JSON payload is empty");
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            Require(root.ValueKind == JsonValueKind.Object, "KJ01 root must be an object");
            uint kj01Version = root.GetProperty("version").GetUInt32();
            Require(kj01Version is 1 or 2, "unsupported KJ01 version");
            Require(!root.TryGetProperty("lodCullOut", out var cullOut) || cullOut.ValueKind == JsonValueKind.Null ||
                (kj01Version >= 2 && cullOut.ValueKind is JsonValueKind.True or JsonValueKind.False),
                "KJ01 lodCullOut is a boolean of document version 2");
            string path = StaticMeshIdentity(root.GetProperty("path"));
            uint boneCount = root.GetProperty("boneCount").GetUInt32();
            Require(boneCount is >= 1 and <= 256, "KJ01 boneCount must be between 1 and 256");
            var slots = root.GetProperty("materialSlots");
            Require(slots.ValueKind == JsonValueKind.Array && slots.GetArrayLength() <= 4096,
                "KJ01 materialSlots must list at most 4096 material identities");
            var materialSlots = slots.EnumerateArray().Select(Identity).ToList();
            var lods = root.GetProperty("lods");
            Require(lods.ValueKind == JsonValueKind.Array && lods.GetArrayLength() is >= 1 and <= 16,
                "KJ01 lods must list between 1 and 16 levels");
            float previous = float.PositiveInfinity;
            var lodVertices = new List<int>();
            foreach (var lod in lods.EnumerateArray())
            {
                float size = lod.TryGetProperty("screenSize", out var screenSize) ? Float(screenSize) : 1f;
                Require(float.IsFinite(size) && size > 0 && size < previous,
                    "KJ01 lod screenSize must be positive, finite and strictly descending");
                previous = size;
                var vertices = lod.GetProperty("vertices");
                var skin = lod.GetProperty("skin");
                Require(vertices.GetArrayLength() == skin.GetArrayLength(), "KJ01 lod vertices and skin must have the same length");
                int count = vertices.GetArrayLength();
                foreach (var vertex in vertices.EnumerateArray())
                {
                    Require(vertex.ValueKind == JsonValueKind.Array && vertex.GetArrayLength() == 8,
                        "vertex must contain position, normal, and UV (8 floats)");
                    for (int i = 0; i < 8; ++i)
                        Require(float.IsFinite(Float(vertex[i])), "vertex contains a non-finite value");
                }
                if (lod.TryGetProperty("tangents", out var tangents))
                {
                    Require(tangents.GetArrayLength() == count, "KJ01 tangent count mismatch");
                    foreach (var tangent in tangents.EnumerateArray())
                        Require(tangent.GetArrayLength() == 4 && tangent.EnumerateArray().All(x => float.IsFinite(Float(x))) &&
                            Math.Abs(Float(tangent[3])) <= 1, "KJ01 authored tangent is invalid");
                }
                if (lod.TryGetProperty("vertexColors", out var colors))
                {
                    Require(colors.GetArrayLength() == count, "KJ01 vertex colour count mismatch");
                    foreach (var color in colors.EnumerateArray())
                        Require(color.GetArrayLength() == 4 && color.EnumerateArray().All(x => x.TryGetUInt32(out uint c) && c <= 255),
                            "KJ01 vertex colour is invalid");
                }
                foreach (var influences in skin.EnumerateArray())
                {
                    Require(influences.ValueKind == JsonValueKind.Array && influences.GetArrayLength() is >= 2 and <= 16 &&
                        influences.GetArrayLength() % 2 == 0, "skin entry must list 1 to 8 (bone, weight) pairs");
                    bool positive = false;
                    for (int k = 0; k < influences.GetArrayLength(); k += 2)
                    {
                        Require(influences[k].GetUInt32() < boneCount, "skin bone index is out of range");
                        float weight = Float(influences[k + 1]);
                        Require(float.IsFinite(weight) && weight >= 0, "skin weight is negative or not finite");
                        positive |= weight > 0;
                    }
                    Require(positive, "vertex has no positive skin weight");
                }
                var indices = lod.GetProperty("indices").EnumerateArray().Select(i => i.GetUInt32()).ToArray();
                Require(indices.All(i => i < count), "vertex index is out of range");
                var sections = lod.GetProperty("sections");
                Require(sections.GetArrayLength() <= 4096, "KJ01 lod must have at most 4096 sections");
                Require(sections.GetArrayLength() != 0 || (count == 0 && indices.Length == 0),
                    "KJ01 empty LOD cannot contain orphaned geometry");
                foreach (var section in sections.EnumerateArray())
                {
                    uint first = section.GetProperty("firstIndex").GetUInt32();
                    uint indexCount = section.GetProperty("indexCount").GetUInt32();
                    Require(indexCount > 0 && indexCount % 3 == 0 && (ulong)first + indexCount <= (ulong)indices.Length,
                        "section has an invalid index range");
                    Require(section.GetProperty("materialSlot").GetUInt32() < materialSlots.Count, "section materialSlot is out of range");
                }
                lodVertices.Add(count);
            }
            return new(path, (int)boneCount, lods.GetArrayLength(), lodVertices, materialSlots);
        }

        public static AnimationSetInfo AnimationSet(byte[] payload)
        {
            Require(payload.Length != 0, "neutral JSON payload is empty");
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            Require(root.ValueKind == JsonValueKind.Object, "AJ01 root must be an object");
            Require(root.GetProperty("version").GetUInt32() == 1, "unsupported AJ01 version");
            string path = StaticMeshIdentity(root.GetProperty("path"));
            var bones = root.GetProperty("bones");
            Require(bones.GetArrayLength() is >= 1 and <= 4096, "AJ01 bones must list between 1 and 4096 bones");
            var names = new HashSet<string>(StringComparer.Ordinal);
            int boneIndex = 0;
            foreach (var bone in bones.EnumerateArray())
            {
                string name = bone.GetProperty("name").GetString() ?? "";
                Require(name.Length is >= 1 and <= 256 && names.Add(name), "AJ01 bone names must be unique non-empty strings");
                int parent = bone.GetProperty("parent").GetInt32();
                Require(parent >= -1 && parent < boneIndex, "AJ01 bone parent must be -1 or an earlier bone");
                Require(bone.GetProperty("translation").EnumerateArray().All(v => float.IsFinite(Float(v))), "bone translation is not finite");
                var rotation = bone.GetProperty("rotation");
                Require(rotation.GetArrayLength() == 4, "expected a four-component quaternion");
                float length = MathF.Sqrt(rotation.EnumerateArray().Sum(v => Float(v) * Float(v)));
                Require(float.IsFinite(length) && length > 1e-6f, "quaternion is not finite or has zero length");
                ++boneIndex;
            }
            var clips = root.GetProperty("clips");
            Require(clips.GetArrayLength() is >= 1 and <= short.MaxValue, "AJ01 clips must list between 1 and 32767 sequences");
            var clipNames = new HashSet<string>(StringComparer.Ordinal);
            long frames = 0;
            int notifyCount = 0;
            foreach (var clip in clips.EnumerateArray())
            {
                string name = clip.GetProperty("name").GetString() ?? "";
                Require(name.Length is >= 1 and <= 256 && clipNames.Add(name), "AJ01 clip names must be unique non-empty strings");
                float fps = Float(clip.GetProperty("framesPerSecond"));
                Require(float.IsFinite(fps) && fps > 0, "AJ01 framesPerSecond must be positive and finite");
                uint frameCount = clip.GetProperty("frameCount").GetUInt32();
                Require(frameCount is >= 1 and <= 1_000_000, "AJ01 frameCount is out of range");
                var tracks = clip.GetProperty("tracks");
                Require(tracks.GetArrayLength() <= boneIndex && (ulong)tracks.GetArrayLength() * frameCount <= 1UL << 24,
                    "AJ01 tracks must list at most one track per bone and fit the clip limit");
                var driven = new HashSet<uint>();
                foreach (var track in tracks.EnumerateArray())
                {
                    uint bone = track.GetProperty("bone").GetUInt32();
                    Require(bone < boneIndex && driven.Add(bone), "AJ01 track bone is out of range or repeated");
                    byte[] blob = Convert.FromBase64String(track.GetProperty("samples").GetString() ?? "");
                    Require(blob.Length == (long)frameCount * 28, "AJ01 track samples must hold 28 bytes per frame");
                    for (int f = 0; f < frameCount; ++f)
                    {
                        float rotationLengthSquared = 0;
                        for (int k = 0; k < 7; ++k)
                        {
                            float value = BitConverter.ToSingle(blob, f * 28 + k * 4);
                            Require(float.IsFinite(value), "AJ01 sample contains a non-finite value");
                            if (k >= 3)
                                rotationLengthSquared += value * value;
                        }
                        Require(MathF.Sqrt(rotationLengthSquared) > 1e-6f, "AJ01 sample rotation has zero length");
                    }
                }
                float previousTime = 0;
                if (clip.TryGetProperty("notifies", out var notifies) && notifies.ValueKind == JsonValueKind.Array)
                {
                    foreach (var notify in notifies.EnumerateArray())
                    {
                        float time = Float(notify.GetProperty("time"));
                        Require((notify.GetProperty("name").GetString() ?? "").Length is >= 1 and <= 256,
                            "AJ01 notify name must be a non-empty string");
                        Require(float.IsFinite(time) && time >= 0 && time <= 1 && time >= previousTime,
                            "AJ01 notify times must be ascending fractions in [0, 1]");
                        previousTime = time;
                        ++notifyCount;
                    }
                }
                frames += frameCount;
            }
            int hitboxCount = 0;
            if (root.TryGetProperty("hitboxes", out var hitboxes) && hitboxes.ValueKind == JsonValueKind.Array)
            {
                foreach (var hitbox in hitboxes.EnumerateArray())
                {
                    Require(hitbox.GetProperty("bone").GetUInt32() < boneIndex, "AJ01 hitbox bone is out of range");
                    var mins = hitbox.GetProperty("mins").EnumerateArray().Select(Float).ToArray();
                    var maxs = hitbox.GetProperty("maxs").EnumerateArray().Select(Float).ToArray();
                    Require(mins.Length == 3 && maxs.Length == 3 &&
                        mins.Zip(maxs).All(p => float.IsFinite(p.First) && float.IsFinite(p.Second) && p.First <= p.Second),
                        "AJ01 hitbox mins must not exceed maxs");
                    ++hitboxCount;
                }
            }
            return new(path, boneIndex, clips.GetArrayLength(), frames, notifyCount, hitboxCount);
        }
    }
}
