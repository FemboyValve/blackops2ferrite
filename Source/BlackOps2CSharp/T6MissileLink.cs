using System.Numerics;
using T6.Content.Gsc;

namespace T6.Game;

internal sealed partial class T6MissilePresentation
{
    // CG_LinkTransformForEntity actual4ec8e0: local angles/translation come
    // from nextState trajectory deltas, composed against the current parent pose.
    internal (Vector3 Origin, Vector3 Angles) WorldPose(Entity entity, int time, in T6CgameLerp lerp,
        Func<string, float> gravity, bool ballistic = false) => WorldPose(entity, time, lerp, gravity, ballistic, []);

    (Vector3 Origin, Vector3 Angles) WorldPose(Entity entity, int time, in T6CgameLerp lerp,
        Func<string, float> gravity, bool ballistic, HashSet<int> chain)
    {
        if (!chain.Add(entity.Current.Slot)) throw new InvalidDataException("Cyclic client linked pose.");
        var pose = Pose(entity, time, lerp, gravity, ballistic);
        if (entity.Current.Type is 1 or 2) pose.Angles = new(0, pose.Angles.Y, 0);
        if (!entity.Current.ParentValid) return pose;
        if (!entities.TryGetValue(entity.Current.ParentSlot, out var parent) || parent.Current.Generation != entity.Current.ParentGeneration)
            throw new InvalidDataException("Linked client parent generation is unavailable.");
        var parentPose = WorldPose(parent, time, lerp, gravity, false, chain);
        Span<float> parentAxis = stackalloc float[12], localAxis = stackalloc float[12], composed = stackalloc float[12];
        Axis(parentPose.Origin, parentPose.Angles, parentAxis);
        if (entity.Current.ParentTag is { } tag)
        {
            TagAxis(tag, localAxis);
            Multiply43(localAxis, parentAxis, composed);
            composed.CopyTo(parentAxis);
        }
        Axis(entity.Current.Pos.Delta, entity.Current.Angles.Delta, localAxis);
        Multiply43(localAxis, parentAxis, composed);
        Span<float> angles = stackalloc float[3];
        GscBuiltinsCommon.AxisToAngles(composed, angles);
        return (new(composed[9], composed[10], composed[11]), new(angles[0], angles[1], angles[2]));
    }

    static void Axis(Vector3 origin, Vector3 angles, Span<float> result)
    {
        GscBuiltinsCommon.AnglesToAxis([angles.X, angles.Y, angles.Z], result);
        result[9] = origin.X; result[10] = origin.Y; result[11] = origin.Z;
    }

    // Raw CG_GetTagMatrix quaternion/transWeight convention; normalization at
    // neutral publication would discard nonunit source bone matrix information.
    static void TagAxis(T6DObjAnimMat bone, Span<float> result)
    {
        var q = bone.Rotation;
        float xw = q.X * bone.TransWeight, yw = q.Y * bone.TransWeight, zw = q.Z * bone.TransWeight;
        float xx = q.X * xw, xy = q.Y * xw, xz = q.Z * xw, yy = q.Y * yw;
        float yz = q.Z * yw, zz = q.Z * zw, wx = q.W * xw, wy = q.W * yw, wz = q.W * zw;
        result[0] = 1 - (zz + yy); result[1] = wz + xy; result[2] = xz - wy;
        result[3] = xy - wz; result[4] = 1 - (zz + xx); result[5] = yz + wx;
        result[6] = wy + xz; result[7] = yz - wx; result[8] = 1 - (yy + xx);
        result[9] = bone.Translation.X; result[10] = bone.Translation.Y; result[11] = bone.Translation.Z;
    }

    internal static void Multiply43(ReadOnlySpan<float> local, ReadOnlySpan<float> parent, Span<float> result)
    {
        // Unchanged client MatrixMultiply43_6bf3e0 SSE addition ordering.
        for (int row = 0; row < 4; ++row)
            for (int column = 0; column < 3; ++column)
            {
                float x = local[row * 3] * parent[column];
                float y = local[row * 3 + 1] * parent[column + 3];
                bool xFirst = row == 0 && column != 1;
                float value = (xFirst ? x + y : y + x) + local[row * 3 + 2] * parent[column + 6];
                result[row * 3 + column] = row == 3 ? value + parent[column + 9] : value;
            }
    }
}
