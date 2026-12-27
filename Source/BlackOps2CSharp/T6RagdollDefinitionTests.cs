using T6.Content;
using System.Numerics;
using System.Text;
using T6.Content.Loader;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // The shipped ragdoll.cfg parsed as `exec ragdoll.cfg` runs it, and definition 1 bound to the mounted player models.
    [HudSuite("ragdoll-definition")]
    static void RagdollDefinition(T6HudRig rig)
    {
        var database = rig.Game.Database;
        var memory = database.Memory;
        var entry = database.Find(XAssetType.RawFile, "ragdoll.cfg");
        rig.Check(entry != null && !database.IsDefault(XAssetType.RawFile, "ragdoll.cfg"), "ragdoll.cfg is mounted");
        if (entry == null) return;
        string text = Encoding.Latin1.GetString(memory.Span(memory.U32(entry.Header + L.RawFile.buffer),
            memory.I32(entry.Header + L.RawFile.len)));
        var messages = new List<string>();
        var defs = T6RagdollConfig.Parse(text, messages);
        rig.Check(messages.Count == 0, $"the shipped cfg runs without a refused command ({string.Join("; ", messages)})");
        rig.Check(defs[0].Bones.Count == 10 && defs[0].Joints.Count == 9 && defs[0].SelfPairs.Count == 17,
            $"definition 0: 10 bones, 9 joints, 17 self pairs ({defs[0].Bones.Count}, {defs[0].Joints.Count}, {defs[0].SelfPairs.Count})");
        var def = defs[T6RagdollConfig.ClientDef];
        rig.Check(def.Bones.Count == 12 && def.Joints.Count == 11 && def.SelfPairs.Count == 31 && def.BaseLerpBones.Count == 5,
            $"definition 1: 12 bones, 11 joints, 31 self pairs, 5 base-lerp bones ({def.Bones.Count}, {def.Joints.Count}, " +
            $"{def.SelfPairs.Count}, {def.BaseLerpBones.Count})");
        rig.Check(def.Bones[0] is { P0: "j_mainroot", P1: "j_spinelower", ParentBone: -1, Mirror: false } root &&
            root.Radius == 4.5f && root.Mass == 20f && root.Friction == 0.7f, "bone 0 reads p0, p1, radius, mass, friction, parent");
        rig.Check(def.Bones[6] is { P0: "j_shoulder_ri", Mirror: true, ParentBone: 2 }, "bone 6 is the mirrored right shoulder");
        var shoulder = def.Joints[3];   // ragdoll_joint 1 4 swivel; ragdoll_limit 1 3 x 95 -104 100 / y 95 -90 35 / z 95 -110 16
        rig.Check(shoulder.Bone == 4 && shoulder.Type == T6RagdollJointType.Swivel && shoulder.Limits.Count == 3 &&
            shoulder.Limits[0].Axis == Vector3.UnitX && MathF.Abs(shoulder.Limits[0].Min - -104f * 0.0174532924f) < 1e-6f &&
            MathF.Abs(shoulder.Limits[2].Max - 16f * 0.0174532924f) < 1e-6f, "joint 3 is the left shoulder swivel with its x / y / z limits");
        rig.Check(def.Joints[0] is { Bone: 1, Type: T6RagdollJointType.Hinge } && def.Joints[0].Limits.Count == 1 &&
            def.Joints[0].Limits[0].Axis == Vector3.UnitZ, "joint 0 is the lower spine hinge about z");

        // Retail refusals keep the definition unchanged.
        var refused = new List<string>();
        var bad = T6RagdollConfig.Parse("ragdoll_bone 1 a b 1 0.5 1 0.5 3 0 capsule 1\nragdoll_joint 1 0 hinge\n" +
            "ragdoll_bone 1 a b 1 0.5 0 0.5 -1 0 capsule 1\nragdoll_bone 1 a b 1 0.5 1 0.5 -1 0 sphere 1\n", refused);
        rig.Check(bad[1].Bones.Count == 0 && refused.Count == 4 && refused[0].StartsWith("Ragdoll: Child bones", StringComparison.Ordinal) &&
            refused[1] == "Ragdoll: Joint referenced nonexistent bone" && refused[2] == "Ragdoll: Bone 0 validation failed" &&
            refused[3] == "Ragdoll: Unknown bone geom type sphere", $"refused commands report as retail ({string.Join("; ", refused)})");

        int bound = 0, unbound = 0;
        foreach (var model in database.AssetsOfType(XAssetType.XModel).Where(model => model.Name.StartsWith("c_", StringComparison.Ordinal) &&
            !database.IsDefault(XAssetType.XModel, model.Name) && memory.U8(model.Header + L.XModel.numBones) > 0))
        {
            var skeleton = rig.Game.PoseSampler.Model(model.Header).Bones
                .Select(b => new T6RagdollSkeletonBone(b.Name, b.ModelTranslation, b.ModelRotation)).ToArray();
            var physics = T6RagdollPhysicsBuilder.Build(def, skeleton);
            bool hands = model.Name.EndsWith("_viewhands", StringComparison.Ordinal);
            if (physics == null) { ++unbound; rig.Check(hands, $"{model.Name}: only view hands lack the definition's bones"); continue; }
            ++bound;
            rig.Check(physics.Bodies.Count == 12 && physics.Constraints.Count == 11 && physics.DisabledPairs.Count == 66 - 31,
                $"{model.Name}: 12 bodies, 11 joints, 35 disabled pairs");
            var byName = skeleton.ToDictionary(b => b.Name, StringComparer.OrdinalIgnoreCase);
            foreach (var c in physics.Constraints)
            {
                // The parent frame's anchor, taken back to model space through the parent body, is the child body's origin.
                var parentBody = physics.Bodies.Single(b => b.Name == c.Parent);
                var parentBone = byName[parentBody.Bone];
                var parentWorld = new Quaternion(parentBone.ModelRotation.W * parentBody.BodyToBone.Rotation.X + parentBone.ModelRotation.X * parentBody.BodyToBone.Rotation.W +
                    parentBone.ModelRotation.Y * parentBody.BodyToBone.Rotation.Z - parentBone.ModelRotation.Z * parentBody.BodyToBone.Rotation.Y,
                    parentBone.ModelRotation.W * parentBody.BodyToBone.Rotation.Y - parentBone.ModelRotation.X * parentBody.BodyToBone.Rotation.Z +
                    parentBone.ModelRotation.Y * parentBody.BodyToBone.Rotation.W + parentBone.ModelRotation.Z * parentBody.BodyToBone.Rotation.X,
                    parentBone.ModelRotation.W * parentBody.BodyToBone.Rotation.Z + parentBone.ModelRotation.X * parentBody.BodyToBone.Rotation.Y -
                    parentBone.ModelRotation.Y * parentBody.BodyToBone.Rotation.X + parentBone.ModelRotation.Z * parentBody.BodyToBone.Rotation.W,
                    parentBone.ModelRotation.W * parentBody.BodyToBone.Rotation.W - parentBone.ModelRotation.X * parentBody.BodyToBone.Rotation.X -
                    parentBone.ModelRotation.Y * parentBody.BodyToBone.Rotation.Y - parentBone.ModelRotation.Z * parentBody.BodyToBone.Rotation.Z);
                Vector3 anchor = parentBone.ModelTranslation + Vector3.Transform(c.ParentFrame.Position, parentWorld);
                var childBone = byName[physics.Bodies.Single(b => b.Name == c.Child).Bone];
                rig.Check(Vector3.Distance(anchor, childBone.ModelTranslation) < 1e-3f,
                    $"{model.Name}: joint {c.Parent} -> {c.Child} anchors at the child's base-pose origin");
                rig.Check(float.IsFinite(c.AngularMinDegrees.X + c.AngularMaxDegrees.Y + c.Friction.X) &&
                    c.AngularMinDegrees.X <= c.AngularMaxDegrees.X && c.AngularMinDegrees.Y <= c.AngularMaxDegrees.Y &&
                    c.AngularMinDegrees.Z <= c.AngularMaxDegrees.Z, $"{model.Name}: joint {c.Child} has ordered finite limits");
            }
            foreach (var body in physics.Bodies)
                rig.Check(body.Capsule.Radius > 0 && Vector3.Distance(body.Capsule.A, body.Capsule.B) > 0.1f && body.Mass > 0,
                    $"{model.Name}: body {body.Name} has a capsule and a mass");
            var head = physics.Bodies[3];
            float neckToHead = Vector3.Distance(byName["j_neck"].ModelTranslation, byName["j_head"].ModelTranslation);
            rig.Check(head.Name == "j_neck" && MathF.Abs(Vector3.Distance(head.Capsule.A, head.Capsule.B) - (neckToHead + 4f)) < 1e-3f,
                $"{model.Name}: the neck body is 4 units longer than neck to head (the head extension on its half length)");

            // The PJ01 document the provider answers the engine's PHY0 request with (the engine's contract:
            // SDKDocs/User/gameplay/provider-skeletal-physics.md): version 1, every body one capsule on a distinct bone,
            // every constraint naming bodies with both angular ranges, the disabled pairs naming bodies.
            using var document = System.Text.Json.JsonDocument.Parse(T6.Content.T6ContentPlugin.WriteSkeletalPhysicsDocument(physics));
            var pj01 = document.RootElement;
            var bodyNames = pj01.GetProperty("bodies").EnumerateArray().Select(b => b.GetProperty("name").GetString()!).ToHashSet();
            var bones = pj01.GetProperty("bodies").EnumerateArray().Select(b => b.GetProperty("bone").GetString()!).ToArray();
            rig.Check(pj01.GetProperty("version").GetInt32() == 1 && bodyNames.Count == 12 && bones.Distinct().Count() == 12 &&
                pj01.GetProperty("bodies").EnumerateArray().All(b => b.GetProperty("capsules").GetArrayLength() == 1 &&
                    b.GetProperty("transform").GetProperty("rotation").GetArrayLength() == 4 && b.GetProperty("mass").GetSingle() > 0 &&
                    b.GetProperty("friction").GetSingle() is >= 0.5f and <= 0.7f && b.GetProperty("restitution").GetSingle() == 0f),
                $"{model.Name}: PJ01 has 12 capsule bodies on distinct bones with the retail surface (friction, no bounce)");
            rig.Check(pj01.GetProperty("constraints").EnumerateArray().All(c => bodyNames.Contains(c.GetProperty("parent").GetString()!) &&
                    bodyNames.Contains(c.GetProperty("child").GetString()!) && c.GetProperty("angularMin").GetArrayLength() == 3 &&
                    c.GetProperty("angularMax").GetArrayLength() == 3) && pj01.GetProperty("constraints").GetArrayLength() == 11,
                $"{model.Name}: PJ01 has 11 constraints between named bodies with both angular ranges");
            rig.Check(pj01.GetProperty("disabledPairs").EnumerateArray().All(p => p.GetArrayLength() == 2 &&
                    bodyNames.Contains(p[0].GetString()!) && bodyNames.Contains(p[1].GetString()!)),
                $"{model.Name}: PJ01 disabled pairs name bodies");
        }
        rig.Check(bound > 0, $"the full-body player models bind definition 1 ({bound} bound, {unbound} unbound)");
    }
}
