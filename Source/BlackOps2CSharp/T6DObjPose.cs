using System.Numerics;
using System.Runtime.InteropServices;
using T6.Content;

namespace T6.Game;

// DObjAnimMat is copied as a complete 32-byte record by CalcSkelDuplicateBones.
// Rotation is deliberately raw: transWeight, rather than quaternion normalization,
// defines its rotation matrix. Normalization belongs at the neutral publication edge.
[StructLayout(LayoutKind.Sequential, Pack = 4, Size = 32)]
internal readonly struct T6DObjAnimMat(Quaternion rotation, Vector3 translation, float transWeight)
{
    public readonly Quaternion Rotation = rotation;
    public readonly Vector3 Translation = translation;
    public readonly float TransWeight = transWeight;
    public T6BoneSample ToNeutral() => new(Translation, Quaternion.Normalize(Rotation));
}

internal static class T6DObjPose
{
    // DObjCreateDuplicateParts 007147f0: only untagged models meld; preceding
    // models are searched last-to-first, bones first-to-last, with a 160-bone limit.
    // Names are original script-string ids, including unnamed zero ids. The
    // extractor's diagnostic bone_N labels are not authored bone identities.
    public static int[][] DuplicateSources(ushort[][] names, byte[] parentTags)
    {
        int total = names.Sum(n => n.Length);
        if (total > 160) throw new InvalidDataException("DObj exceeds the retail 160-bone limit.");
        if (names.Length != parentTags.Length) throw new InvalidDataException("DObj model parent table has an invalid length.");
        var sources = names.Select(n => Enumerable.Repeat(-1, n.Length).ToArray()).ToArray();
        int[] starts = new int[names.Length];
        for (int m = 1; m < names.Length; ++m) starts[m] = starts[m - 1] + names[m - 1].Length;
        for (int m = 1; m < names.Length; ++m)
        {
            if (parentTags[m] != 0xff) continue;
            for (int b = 0; b < names[m].Length; ++b)
                for (int previous = m - 1; previous >= 0; --previous)
                {
                    int found = Array.IndexOf(names[previous], names[m][b]);
                    if (found < 0) continue;
                    sources[m][b] = starts[previous] + found;
                    break;
                }
        }
        return sources;
    }

    // CalcSkelRootBonesNoParentOrDuplicate / CalcSkelNonRootBones source_part15.
    // Current leaf decoding/interpolation normalizes upstream, so this preserves
    // authentic composition and duplicate-copy semantics over the existing leaf
    // inputs; it does not claim retail XAnim leaf accumulator bit parity.
    public static T6DObjAnimMat Root(T6BoneSample local)
    {
        var q = local.Rotation;
        float norm = ((q.X * q.X + q.Y * q.Y) + q.Z * q.Z) + q.W * q.W;
        return Weighted(q, local.Translation, norm);
    }

    public static T6DObjAnimMat Child(T6DObjAnimMat parent, T6BoneSample local)
    {
        Quaternion q = Multiply(parent.Rotation, local.Rotation);
        float norm = ((q.Y * q.Y + q.X * q.X) + q.Z * q.Z) + q.W * q.W;
        return Weighted(q, Transform(parent, local.Translation), norm);
    }

    // Root adjustment rotates only the root quaternion and adds its translation
    // before the parent transform (CalcSkelRootBonesWithParent 00716780).
    public static T6BoneSample AdjustRoot(T6BoneSample local, Quaternion rotation, Vector3 translation) =>
        new(local.Translation + translation, Multiply(rotation, local.Rotation));

    static T6DObjAnimMat Weighted(Quaternion q, Vector3 translation, float norm)
    {
        // COMISS/JBE also takes fallback for unordered; preserve XYZ and set W=1.
        if (!(norm > .001f)) { q.W = 1; return new(q, translation, 2); }
        return new(q, translation, 2f / norm);
    }

    static Quaternion Multiply(Quaternion p, Quaternion q) => new(
        ((p.W * q.X + p.X * q.W) + p.Y * q.Z) - p.Z * q.Y,
        ((p.W * q.Y - p.X * q.Z) + p.Y * q.W) + p.Z * q.X,
        ((p.X * q.Y + p.W * q.Z) - p.Y * q.X) + p.Z * q.W,
        ((p.W * q.W - p.X * q.X) - p.Y * q.Y) - p.Z * q.Z);

    // Scalar quaternion matrix transform, no normalized Quaternion/Vector3 API.
    public static Vector3 Transform(T6DObjAnimMat parent, Vector3 local)
    {
        var q = parent.Rotation;
        float xw = q.X * parent.TransWeight, yw = q.Y * parent.TransWeight, zw = q.Z * parent.TransWeight;
        float xx = xw * q.X, yy = yw * q.Y, zz = zw * q.Z;
        float wx = xw * q.W, wy = yw * q.W, wz = zw * q.W;
        return new(
            ((local.Y * (xw * q.Y - wz) + local.X * (1f - (zz + yy))) + local.Z * (wy + xw * q.Z)) + parent.Translation.X,
            ((local.Y * (1f - (zz + xx)) + local.X * (wz + xw * q.Y)) + local.Z * (yw * q.Z - wx)) + parent.Translation.Y,
            ((local.Y * (yw * q.Z + wx) + local.X * (xw * q.Z - wy)) + local.Z * (1f - (yy + xx))) + parent.Translation.Z);
    }
}
