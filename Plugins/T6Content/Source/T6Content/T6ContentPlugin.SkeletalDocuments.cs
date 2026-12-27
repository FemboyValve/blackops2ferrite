using System.Numerics;
using System.Text.Json;

namespace T6.Content;

// KJ01 / AJ01: Ferrite's neutral skeletal mesh and animation-set documents (FerriteEngine
// ferrite_neutral_asset_converter.cpp convert_skeletal_mesh / convert_animation_set).
public sealed partial class T6ContentPlugin
{
    internal static byte[] WriteSkeletalMeshDocument(T6SkeletalModel model, string path)
    {
        if (model.Lods.Count == 0)
            throw new InvalidDataException($"skeletal model '{model.Name}' has no LOD");
        var slotOf = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < model.Materials.Count; ++i)
            slotOf[model.Materials[i]] = i;
        float[] screenSizes = LodScreenSizes(model);
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            // Version 2: lodCullOut -- retail draws no LOD beyond the largest lodInfo dist (LodScreenSizes).
            json.WriteNumber("version", 2);
            json.WriteString("path", path);
            json.WriteBoolean("lodCullOut", true);
            json.WriteNumber("boneCount", model.Bones.Count);
            json.WriteStartArray("materialSlots");
            foreach (string material in model.Materials)
                json.WriteStringValue(MaterialIdentity(material));
            json.WriteEndArray();
            json.WriteStartArray("lods");
            for (int level = 0; level < model.Lods.Count; ++level)
            {
                T6SkeletalLod lod = model.Lods[level];
                if (lod.Sections.Count == 0 &&
                    (lod.Vertices.Count != 0 || lod.Indices.Count != 0 || lod.UnsupportedSurfaceCount != 0 ||
                     lod.AuthoredSurfaceCount != lod.NonRenderableSurfaceCount))
                    throw new InvalidDataException($"skeletal model '{model.Name}' LOD {level} has unavailable render topology");
                if (lod.SectionVisibility.Count != lod.Sections.Count)
                    throw new InvalidDataException($"skeletal model '{model.Name}' LOD {level} has mismatched section visibility topology");
                foreach (T6MeshSection section in lod.Sections)
                    if (section.IndexCount == 0 || section.IndexCount % 3 != 0 ||
                        (ulong)section.FirstIndex + section.IndexCount > (ulong)lod.Indices.Count)
                        throw new InvalidDataException($"skeletal model '{model.Name}' LOD {level} has an invalid authored section range");
                json.WriteStartObject();
                json.WriteNumber("screenSize", screenSizes[level]);
                json.WriteStartArray("vertices");
                for (int i = 0; i < lod.Vertices.Count; ++i)
                {
                    T6SkinVertex v = lod.Vertices[i];
                    if (!Finite(v.Position) || !Finite(v.Normal) || !float.IsFinite(v.TexCoord.X) || !float.IsFinite(v.TexCoord.Y))
                        throw new InvalidDataException($"skeletal model '{model.Name}' lod {level} vertex {i} is not finite");
                    json.WriteStartArray();
                    json.WriteNumberValue(v.Position.X);
                    json.WriteNumberValue(v.Position.Y);
                    json.WriteNumberValue(v.Position.Z);
                    json.WriteNumberValue(v.Normal.X);
                    json.WriteNumberValue(v.Normal.Y);
                    json.WriteNumberValue(v.Normal.Z);
                    json.WriteNumberValue(v.TexCoord.X);
                    json.WriteNumberValue(v.TexCoord.Y);
                    json.WriteEndArray();
                    FlushLarge(json);
                }
                json.WriteEndArray();
                json.WriteStartArray("tangents");
                foreach (T6SkinVertex v in lod.Vertices)
                {
                    if (!float.IsFinite(v.Tangent.X) || !float.IsFinite(v.Tangent.Y) ||
                        !float.IsFinite(v.Tangent.Z) || !float.IsFinite(v.Tangent.W))
                        throw new InvalidDataException("skeletal tangent is not finite");
                    json.WriteStartArray();
                    json.WriteNumberValue(v.Tangent.X); json.WriteNumberValue(v.Tangent.Y);
                    json.WriteNumberValue(v.Tangent.Z); json.WriteNumberValue(v.Tangent.W);
                    json.WriteEndArray();
                }
                json.WriteEndArray();
                json.WriteStartArray("vertexColors");
                foreach (T6SkinVertex v in lod.Vertices)
                {
                    json.WriteStartArray();
                    json.WriteNumberValue(v.R); json.WriteNumberValue(v.G);
                    json.WriteNumberValue(v.B); json.WriteNumberValue(v.A);
                    json.WriteEndArray();
                }
                json.WriteEndArray();
                json.WriteStartArray("skin");
                foreach (T6SkinVertex v in lod.Vertices)
                {
                    json.WriteStartArray();
                    for (int k = 0; k < v.InfluenceCount; ++k)
                    {
                        json.WriteNumberValue(v.Bone(k));
                        json.WriteNumberValue(v.Weight(k));
                    }
                    json.WriteEndArray();
                    FlushLarge(json);
                }
                json.WriteEndArray();
                json.WriteStartArray("indices");
                WriteNeutralTriangleIndices(json, lod.Indices, lod.Vertices.Count, $"skeletal model '{model.Name}'");
                json.WriteEndArray();
                json.WriteStartArray("sections");
                foreach (T6MeshSection section in lod.Sections)
                {
                    json.WriteStartObject();
                    json.WriteNumber("firstIndex", section.FirstIndex);
                    json.WriteNumber("indexCount", section.IndexCount);
                    json.WriteNumber("materialSlot", slotOf[section.Material]);
                    json.WriteEndObject();
                }
                json.WriteEndArray();
                json.WriteEndObject();
            }
            json.WriteEndArray();
            json.WriteEndObject();
        }
        return stream.ToArray();
    }

    // The clip's tracks are the bones it drives; a set without clips still needs one (ANM0 always holds a sequence), so
    // the skeleton alone publishes a one-frame bind-pose "reference" clip with no track.
    internal static byte[] WriteAnimationSetDocument(T6SkeletalModel model, IReadOnlyList<T6AnimClip> clips, string path)
    {
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            json.WriteNumber("version", 1);
            json.WriteString("path", path);
            json.WriteStartArray("bones");
            foreach (T6Bone bone in model.Bones)
            {
                if (!Finite(bone.BindTranslation) || !float.IsFinite(bone.BindRotation.X + bone.BindRotation.Y + bone.BindRotation.Z + bone.BindRotation.W))
                    throw new InvalidDataException($"skeletal model '{model.Name}' bone '{bone.Name}' bind pose is not finite");
                json.WriteStartObject();
                json.WriteString("name", bone.Name);
                json.WriteNumber("parent", bone.Parent);
                json.WritePropertyName("translation");
                WritePoint(json, bone.BindTranslation);
                json.WritePropertyName("rotation");
                WriteQuaternion(json, bone.BindRotation);
                json.WriteEndObject();
            }
            json.WriteEndArray();
            json.WriteStartArray("clips");
            if (clips.Count == 0)
            {
                json.WriteStartObject();
                json.WriteString("name", "reference");
                json.WriteNumber("framesPerSecond", 30);
                json.WriteNumber("frameCount", 1);
                json.WriteBoolean("looping", false);
                json.WriteStartArray("tracks");
                json.WriteEndArray();
                json.WriteEndObject();
            }
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (T6AnimClip clip in clips)
            {
                if (!names.Add(clip.Name))
                    continue;
                json.WriteStartObject();
                json.WriteString("name", clip.Name);
                json.WriteNumber("framesPerSecond", clip.FramesPerSecond);
                json.WriteNumber("frameCount", clip.FrameCount);
                json.WriteBoolean("looping", clip.Looping);
                json.WriteStartArray("tracks");
                foreach (T6AnimTrack track in clip.Tracks)
                {
                    var blob = new byte[track.Samples.Length * 28];
                    for (int f = 0; f < track.Samples.Length; ++f)
                    {
                        T6BoneSample s = track.Samples[f];
                        if (!Finite(s.Translation) || !float.IsFinite(s.Rotation.X + s.Rotation.Y + s.Rotation.Z + s.Rotation.W))
                            throw new InvalidDataException($"animation '{clip.Name}' bone '{model.Bones[track.Bone].Name}' frame {f} is not finite");
                        Span<float> values = [s.Translation.X, s.Translation.Y, s.Translation.Z, s.Rotation.X, s.Rotation.Y, s.Rotation.Z, s.Rotation.W];
                        System.Runtime.InteropServices.MemoryMarshal.AsBytes(values).CopyTo(blob.AsSpan(f * 28, 28));
                    }
                    json.WriteStartObject();
                    json.WriteNumber("bone", track.Bone);
                    json.WriteString("samples", Convert.ToBase64String(blob));
                    json.WriteEndObject();
                    FlushLarge(json);
                }
                json.WriteEndArray();
                json.WriteStartArray("notifies");
                foreach (T6AnimNotify notify in clip.Notifies.OrderBy(n => n.Time))
                {
                    json.WriteStartObject();
                    json.WriteString("name", notify.Name);
                    json.WriteNumber("time", Math.Clamp(notify.Time, 0f, 1f));
                    json.WriteEndObject();
                }
                json.WriteEndArray();
                json.WriteEndObject();
            }
            json.WriteEndArray();
            // XBoneInfo: the retail hit box of every bone with a hit location (partClassification != HITLOC_NONE),
            // in the bone's local space (DObjTraceline's slab test); group is the hit location.
            json.WriteStartArray("hitboxes");
            foreach ((T6Bone bone, int index) in model.Bones.Select((b, i) => (b, i)))
            {
                // A zero-volume box (mins == maxs) is a bone with no hit box: retail's slab test cannot hit it.
                if (bone.PartClassification == 0 || bone.HitMins.X > bone.HitMaxs.X || bone.HitMins.Y > bone.HitMaxs.Y ||
                    bone.HitMins.Z > bone.HitMaxs.Z || !Finite(bone.HitMins) || !Finite(bone.HitMaxs) ||
                    bone.HitMins == bone.HitMaxs)
                    continue;
                json.WriteStartObject();
                json.WriteNumber("bone", index);
                json.WriteNumber("group", bone.PartClassification);
                json.WriteString("name", bone.Name);
                json.WritePropertyName("mins");
                WritePoint(json, bone.HitMins);
                json.WritePropertyName("maxs");
                WritePoint(json, bone.HitMaxs);
                json.WriteEndObject();
            }
            json.WriteEndArray();
            json.WriteEndObject();
        }
        return stream.ToArray();
    }

    static void WriteQuaternion(Utf8JsonWriter json, Quaternion q)
    {
        json.WriteStartArray();
        json.WriteNumberValue(q.X);
        json.WriteNumberValue(q.Y);
        json.WriteNumberValue(q.Z);
        json.WriteNumberValue(q.W);
        json.WriteEndArray();
    }
}
