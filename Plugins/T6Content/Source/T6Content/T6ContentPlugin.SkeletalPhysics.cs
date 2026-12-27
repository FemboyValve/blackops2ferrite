using System.Numerics;
using System.Text;
using System.Text.Json;
using Ferrite.Managed;
using T6.Content.Loader;

namespace T6.Content;

// The ragdoll of a skeletal Model: the engine asks every provider-loaded skinned mesh for a PhysicsAsset (PHY0, subtype 11)
// of the same identity, answered with a PJ01 neutral skeletal physics document (FerriteEngine
// ferrite_neutral_skeletal_mesh_converter.cpp; SDKDocs/User/gameplay/provider-skeletal-physics.md). The physics is retail's:
// ragdoll.cfg definition 1 (every client ragdoll's, Ragdoll_CreateRagdollForDObj) bound to the XModel's base pose by
// T6RagdollPhysicsBuilder (Content/T6RagdollDefinition.cs). A model without the definition's bones (view hands, props)
// has no ragdoll: NotFound, as Ragdoll_CreatePhysObj makes none for it.
// Each body's surface is its PhysPreset's: friction = BoneDef.friction, bounce 0 (Ragdoll_CreatePhysObj), as PJ01's
// per-body friction / restitution.
public sealed partial class T6ContentPlugin
{
    /// <summary>Bumped whenever the PJ01 writer's output changes for the same source.</summary>
    internal const uint SkeletalPhysicsWriterVersion = 2;   // 2: per-body friction / restitution

    // ragdoll.cfg of the loaded zones, parsed once per zone set (Ragdoll_Register's `exec ragdoll.cfg`); null: none.
    (LoadedZone Zone, T6RagdollDef? Def)? ragdollDef_;

    T6RagdollDef? RagdollDefLocked(LoadedZone zone)
    {
        if (ragdollDef_ is { } cached && ReferenceEquals(cached.Zone, zone)) return cached.Def;
        T6RagdollDef? def = null;
        var database = zone.Database;
        if (database.Find(XAssetType.RawFile, "ragdoll.cfg") is { } entry && !database.IsDefault(XAssetType.RawFile, "ragdoll.cfg"))
        {
            var memory = database.Memory;
            string text = Encoding.Latin1.GetString(memory.Span(memory.U32(entry.Header + L.RawFile.buffer),
                memory.I32(entry.Header + L.RawFile.len)));
            var messages = new List<string>();
            var defs = T6RagdollConfig.Parse(text, messages);
            foreach (string message in messages) Console.Error.WriteLine($"T6Content: {message}");
            def = defs[T6RagdollConfig.ClientDef].InUse ? defs[T6RagdollConfig.ClientDef] : null;
        }
        ragdollDef_ = (zone, def);
        return def;
    }

    // Under gate_: the PJ01 document of the XModel's ragdoll, or null (no such model, no ragdoll.cfg, no definition bones).
    byte[]? PrepareSkeletalPhysicsLocked(SkeletalTarget target, ExternalContentLimits limits)
    {
        T6SkeletalModel? model = SkeletalModel(target.Model, out LoadedZone zone);
        if (model is null || RagdollDefLocked(zone) is not { } def) return null;
        var skeleton = model.Bones.Select(b => new T6RagdollSkeletonBone(b.Name, b.ModelTranslation, b.ModelRotation)).ToArray();
        if (T6RagdollPhysicsBuilder.Build(def, skeleton) is not { } physics) return null;
        byte[] payload = WriteSkeletalPhysicsDocument(physics);
        CheckOutput((ulong)payload.Length, limits, StorageGenerated, 0);
        return payload;
    }

    static ExternalContentCaptureResult FinishSkeletalPhysicsCapture(ExternalContentRequest request, byte[] payload)
    {
        CheckTransport(payload);
        return new(new(StatusProduced, OwnershipAuthoritative, StorageGenerated, 0, (ulong)payload.Length),
            [Record(request, RoleNativeProduct, StorageGenerated, FourCC.PJ01, payload)]);
    }

    /// <summary>PJ01 version 1: bodies (bone, frame relative to the bone, mass, friction, restitution, capsules), constraints (frames in the parent's and
    /// the child's body frame, angular ranges in degrees, friction torques), disabled pairs; Ferrite (skeleton) units.</summary>
    internal static byte[] WriteSkeletalPhysicsDocument(T6RagdollPhysics physics)
    {
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            void Vector(string name, Vector3 v)
            {
                json.WriteStartArray(name);
                json.WriteNumberValue(v.X); json.WriteNumberValue(v.Y); json.WriteNumberValue(v.Z);
                json.WriteEndArray();
            }
            void Frame(string name, T6RagdollFrame frame)
            {
                json.WriteStartObject(name);
                Vector("position", frame.Position);
                json.WriteStartArray("rotation");
                json.WriteNumberValue(frame.Rotation.X); json.WriteNumberValue(frame.Rotation.Y);
                json.WriteNumberValue(frame.Rotation.Z); json.WriteNumberValue(frame.Rotation.W);
                json.WriteEndArray();
                json.WriteEndObject();
            }
            json.WriteStartObject();
            json.WriteNumber("version", 1);
            json.WriteStartArray("bodies");
            foreach (var body in physics.Bodies)
            {
                json.WriteStartObject();
                json.WriteString("name", body.Name);
                json.WriteString("bone", body.Bone);
                Frame("transform", body.BodyToBone);
                json.WriteNumber("mass", body.Mass);
                json.WriteNumber("friction", body.Friction);
                json.WriteNumber("restitution", body.Restitution);
                json.WriteStartArray("capsules");
                json.WriteStartObject();
                Vector("a", body.Capsule.A);
                Vector("b", body.Capsule.B);
                json.WriteNumber("radius", body.Capsule.Radius);
                json.WriteEndObject();
                json.WriteEndArray();
                json.WriteEndObject();
            }
            json.WriteEndArray();
            json.WriteStartArray("constraints");
            foreach (var c in physics.Constraints)
            {
                json.WriteStartObject();
                json.WriteString("parent", c.Parent);
                json.WriteString("child", c.Child);
                Frame("parentFrame", c.ParentFrame);
                Frame("childFrame", c.ChildFrame);
                Vector("angularMin", c.AngularMinDegrees);
                Vector("angularMax", c.AngularMaxDegrees);
                Vector("friction", c.Friction);
                json.WriteBoolean("swingCone", false);
                json.WriteEndObject();
            }
            json.WriteEndArray();
            json.WriteStartArray("disabledPairs");
            foreach (var (first, second) in physics.DisabledPairs)
            {
                json.WriteStartArray();
                json.WriteStringValue(first); json.WriteStringValue(second);
                json.WriteEndArray();
            }
            json.WriteEndArray();
            json.WriteEndObject();
        }
        return stream.ToArray();
    }
}
