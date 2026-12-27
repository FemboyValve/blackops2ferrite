using System.Numerics;
using T6.Content.Gsc;
using static T6.Game.T6FxEvaluation;

namespace T6.Game;

// Game-owned DObj identity. Ferrite only supplies evaluated skeletal transforms.
// A binding never keeps a native component alive after model or world retirement.
internal static class T6WeaponBoltPose
{
    internal enum Result { Unavailable, Bone, MissingBone }
    // CG_AddPlayerWeaponFx004be790 applies alt only to the world right flash.
    // Dual-wield and view weapon-state admission remain the caller's policy.
    internal static string PlayerFlashTag(bool viewModel, bool left, bool useAltTag) =>
        left ? "tag_flash1" : !viewModel && useAltTag ? "tag_flash_alt" : "tag_flash";
    internal readonly record struct Binding(object Owner, ulong Revision, int Entity, int Generation,
        int Model, int ModelBone, int DObjBone, Vector3 Offset)
    {
        internal bool Matches(object owner, ulong revision, int entity, int generation) =>
            ReferenceEquals(Owner, owner) && Revision == revision && Entity == entity && Generation == generation;
    }

    // DObjCreateDuplicateParts007147f0 rejects more than 160 authored bones,
    // before calculating duplicate parts. Duplicates still count toward this
    // limit: the bone table is not reduced by melding.
    internal static void ValidateComposition(IEnumerable<string[]> models)
    {
        int bones = 0;
        foreach (var names in models)
        {
            bones = checked(bones + names.Length);
            if (bones > 160) throw new InvalidDataException("Weapon DObj has more than 160 authored bones.");
        }
    }

    // CG seeds DObjGetBoneIndex's cached byte to 0xfe. Check that candidate
    // first, then scan model order as the source does. The flat byte index
    // includes every earlier model's bones. This isolated utility retains the
    // cached branch; a production DObj must pass ValidateComposition first,
    // where the source's 160-bone limit makes the initial 0xfe cache a miss.
    internal static bool FindBone(IEnumerable<string[]> models, string tag, out int model, out int bone, out int flat)
    {
        var tables = models.ToArray();
        int candidate = 0xfe;
        for (int index = 0; index < tables.Length; ++index)
        {
            if (candidate < tables[index].Length)
            {
                if (tables[index][candidate].Equals(tag, StringComparison.Ordinal))
                { model = index; bone = candidate; flat = 0xfe; return true; }
                break;
            }
            candidate -= tables[index].Length;
        }
        model = 0; flat = 0;
        foreach (var names in tables)
        {
            bone = Array.FindIndex(names, name => name.Equals(tag, StringComparison.Ordinal));
            if (bone >= 0)
            {
                flat += bone;
                if (flat >= 256) throw new InvalidDataException("Weapon DObj bone index exceeds the source byte range.");
                return true;
            }
            flat += names.Length; ++model;
        }
        model = bone = -1; flat = 0x1ff;
        return false;
    }

    // WeaponFlash004b9970 passes an identity offset axis. Keep the exact source
    // scalar order of FX_SpawnBoltedEffectBoltRelative0055aa90 for its origin.
    internal static Orientation Compose(Matrix4x4 boneWorld, Vector3 offset) => new(
        new(boneWorld.M11 * offset.X + boneWorld.M41 + boneWorld.M21 * offset.Y + boneWorld.M31 * offset.Z,
            boneWorld.M12 * offset.X + boneWorld.M42 + boneWorld.M22 * offset.Y + boneWorld.M32 * offset.Z,
            boneWorld.M13 * offset.X + boneWorld.M43 + boneWorld.M23 * offset.Y + boneWorld.M33 * offset.Z),
        new(boneWorld.M11, boneWorld.M12, boneWorld.M13),
        new(boneWorld.M21, boneWorld.M22, boneWorld.M23),
        new(boneWorld.M31, boneWorld.M32, boneWorld.M33));

    internal static T6FxScheduling.Frame OffsetFrame(Vector3 offset, Vector3 rotation)
    {
        if (rotation == Vector3.Zero) return new(offset, Quaternion.Identity);
        Span<float> axis = stackalloc float[9];
        Span<float> quat = stackalloc float[4];
        GscBuiltinsCommon.AnglesToAxis([rotation.X, rotation.Y, rotation.Z], axis);
        GscBuiltinsCommon.AxisToQuat(axis, quat);
        return new(offset, new(quat[0], quat[1], quat[2], quat[3]));
    }

    internal static T6FxScheduling.Frame BoneFrame(Orientation pose)
    {
        Span<float> axis = stackalloc float[9] { pose.Forward.X, pose.Forward.Y, pose.Forward.Z,
            pose.Right.X, pose.Right.Y, pose.Right.Z, pose.Up.X, pose.Up.Y, pose.Up.Z };
        Span<float> quat = stackalloc float[4];
        GscBuiltinsCommon.AxisToQuat(axis, quat);
        return new(pose.Origin, new(quat[0], quat[1], quat[2], quat[3]));
    }

    internal static Orientation Compose(Matrix4x4 boneWorld, Vector3 offset, Vector3 rotation) =>
        T6FxBoltLifecycle.Compose(OffsetFrame(offset, rotation), BoneFrame(Compose(boneWorld, Vector3.Zero))).Orientation;
}
