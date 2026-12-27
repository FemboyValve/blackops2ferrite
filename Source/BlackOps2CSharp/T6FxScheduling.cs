using System.Numerics;
using T6.Content.Gsc;
using static T6.Game.T6FxEvaluation;

namespace T6.Game;

// Source scheduler ownership: fx_update.cpp FX_BeginLooping/FX_TriggerOneShot,
// source_part56.cpp FX_SpawnLoopingElems (0055e750), and source_part57.cpp
// FX_SpawnTrailLoopingElems (0055e340). Frames interpolate quaternions linearly
// then normalize, rather than using spherical interpolation.
internal static class T6FxScheduling
{
    internal readonly record struct Frame(Vector3 Origin, Quaternion Rotation)
    {
        internal static Frame Identity => new(Vector3.Zero, Quaternion.Identity);
        internal Orientation Orientation
        {
            get
            {
                float x2 = Rotation.X * 2, y2 = Rotation.Y * 2;
                float xx = Rotation.X * x2, yy = Rotation.Y * y2, zz = Rotation.Z * Rotation.Z * 2;
                float wx = Rotation.W * x2, wz = Rotation.W * Rotation.Z * 2;
                return new(Origin, new(1 - (zz + yy), wz + Rotation.Y * x2, Rotation.Z * x2 - Rotation.W * y2),
                    new(Rotation.Y * x2 - wz, 1 - (zz + xx), Rotation.Z * y2 + wx),
                    new(Rotation.W * y2 + Rotation.Z * x2, Rotation.Z * y2 - wx, 1 - (yy + xx)));
            }
        }
        internal static Frame Interpolate(Frame begin, Frame end, float fraction)
        {
            Quaternion q = new((end.Rotation.X - begin.Rotation.X) * fraction + begin.Rotation.X,
                (end.Rotation.Y - begin.Rotation.Y) * fraction + begin.Rotation.Y,
                (end.Rotation.Z - begin.Rotation.Z) * fraction + begin.Rotation.Z,
                (end.Rotation.W - begin.Rotation.W) * fraction + begin.Rotation.W);
            float length = MathF.Sqrt(q.Y * q.Y + q.X * q.X + q.Z * q.Z + q.W * q.W);
            if (length != 0) { float reciprocal = 1 / length; q = new(q.X * reciprocal, q.Y * reciprocal, q.Z * reciprocal, q.W * reciprocal); }
            return new(new((end.Origin.X - begin.Origin.X) * fraction + begin.Origin.X,
                (end.Origin.Y - begin.Origin.Y) * fraction + begin.Origin.Y,
                (end.Origin.Z - begin.Origin.Z) * fraction + begin.Origin.Z), q);
        }
    }

    internal readonly record struct Spawn(int Sequence, int Played, Frame Frame, float Distance = 0);

    internal static sbyte CompressBasis(float value) => (sbyte)Math.Clamp((int)(value * 127), -128, 127);

    // Actual FX_SpawnRunner00816870 calls UnitQuatToAxis00403ca0, optionally
    // RotatePointAroundVector006365a0, then AxisToQuat005de290. Multiplying
    // quaternions directly is mathematically equivalent but changes retail bits.
    internal static Quaternion RunnerRotation(Frame frame, int seed, bool randomRotation)
    {
        // UnitQuatToAxis is a separate helper from SpatialFrameToOrientation:
        // native doubles Z first, then multiplies by Z/W. Reassociation of
        // (z*z)*2 or (w*z)*2 changes general-parent runner output bits.
        var q = frame.Rotation;
        float x2 = q.X * 2, y2 = q.Y * 2, z2 = q.Z * 2;
        float xx = q.X * x2, yy = q.Y * y2, zz = q.Z * z2;
        float wx = q.W * x2, wy = q.W * y2, wz = q.W * z2;
        float xy = q.Y * x2, xz = q.Z * x2, yz = q.Z * y2;
        var orientation = new Orientation(frame.Origin,
            new(1 - (zz + yy), wz + xy, xz - wy),
            new(xy - wz, 1 - (zz + xx), yz + wx),
            new(wy + xz, yz - wx, 1 - (yy + xx)));
        Vector3 forward = orientation.Forward, right = orientation.Right, up = orientation.Up;
        if (randomRotation)
        {
            right = RotatePoint(forward, right, T6FxRandom.Float(seed + 24) * 360);
            up = new(right.Z * forward.Y - right.Y * forward.Z,
                right.X * forward.Z - right.Z * forward.X,
                right.Y * forward.X - right.X * forward.Y);
        }
        Span<float> axis = stackalloc float[9]
        { forward.X, forward.Y, forward.Z, right.X, right.Y, right.Z, up.X, up.Y, up.Z };
        Span<float> result = stackalloc float[4];
        GscBuiltinsCommon.AxisToQuat(axis, result);
        return new(result[0], result[1], result[2], result[3]);
    }

    static Vector3 RotatePoint(Vector3 direction, Vector3 point, float degrees)
    {
        // Native PerpendicularVector chooses the least squared component with
        // strict comparisons, projects the corresponding basis vector, then
        // normalizes. Keep every product/add in the recovered single-float order.
        float x = direction.X, y = direction.Y, z = direction.Z;
        Span<float> squares = stackalloc float[3] { x * x, y * y, z * z };
        int selected = squares[1] < squares[0] ? 1 : 0;
        if (squares[2] < squares[selected]) selected = 2;
        float component = selected == 0 ? x : selected == 1 ? y : z;
        Vector3 perpendicular = new(x * -component, y * -component, z * -component);
        if (selected == 0) perpendicular.X += 1;
        else if (selected == 1) perpendicular.Y += 1;
        else perpendicular.Z += 1;
        // Actual636675 starts with Y^2, adds X^2, then Z^2.
        float length = MathF.Sqrt(perpendicular.Y * perpendicular.Y + perpendicular.X * perpendicular.X + perpendicular.Z * perpendicular.Z);
        if (0 <= -length) length = 1;
        float reciprocal = 1 / length;
        perpendicular = new(perpendicular.X * reciprocal, reciprocal * perpendicular.Y, perpendicular.Z * reciprocal);
        float px = perpendicular.X, py = perpendicular.Y, pz = perpendicular.Z;
        float cx = py * z - pz * y, cy = pz * x - px * z, cz = px * y - py * x;
        GscBuiltinsCommon.X87SinCos(degrees * BitConverter.UInt32BitsToSingle(0x3c8efa35), out float sine, out float cosine);
        float negativeSine = -sine;
        float a = cosine * px + negativeSine * cx + x * 0;
        float b = sine * px + cosine * cx + x * 0;
        float c = px * 0 + cx * 0 + 1 * x;
        float d = negativeSine * cy + cosine * py + y * 0;
        float e = cosine * cy + sine * py + y * 0;
        float f = cy * 0 + py * 0 + 1 * y;
        float h = negativeSine * cz + cosine * pz + z * 0;
        float i = cosine * cz + sine * pz + z * 0;
        float j = cz * 0 + pz * 0 + 1 * z;
        return new((b * cx + a * px + c * x) * point.X + point.Y * (a * py + b * cy + c * y) + (b * cz + a * pz + c * z) * point.Z,
            (e * cx + d * px + f * x) * point.X + point.Y * (d * py + e * cy + f * y) + (e * cz + d * pz + f * z) * point.Z,
            (i * cx + h * px + j * x) * point.X + point.Y * (h * py + i * cy + j * y) + (i * cz + h * pz + j * z) * point.Z);
    }

    internal static void Loop(IntRange spawn, int effectBegin, int updateBegin, int updateEnd,
        Frame frameBegin, Frame frameEnd, Action<Spawn> emit, int intervalOverride = 0)
    {
        int interval = intervalOverride != 0 ? intervalOverride : spawn.Base;
        if (interval <= 0) throw new InvalidDataException("Looping FX interval must be positive.");
        if (updateEnd <= updateBegin) return;
        int sequence = (updateBegin - effectBegin) / interval + 1;
        long played = (long)sequence * interval + effectBegin;
        while (played <= updateEnd && sequence < spawn.Amplitude)
        {
            float fraction = (float)(played - updateBegin) / (updateEnd - updateBegin);
            emit(new(sequence, (int)played, Frame.Interpolate(frameBegin, frameEnd, fraction)));
            ++sequence; played += interval;
        }
    }

    internal static void SplitTrail(int splitDistance, float distanceBegin, float distanceEnd,
        int updateBegin, int updateEnd, Frame frameBegin, Frame frameEnd, Action<Spawn> emit)
    {
        if (splitDistance <= 0) throw new InvalidDataException("Authored trail split distance must be positive.");
        float remaining = (distanceEnd - distanceBegin) / splitDistance;
        float point = distanceBegin / splitDistance;
        float step = 1 - (point - MathF.Floor(point));
        float accumulated = 0;
        // The strict comparisons are retail policy: a split exactly at the end
        // is left to the following update / live terminal trail element.
        if (step < remaining)
        {
            float reciprocal = 1 / remaining;
            do
            {
                accumulated += step;
                float fraction = reciprocal * accumulated;
                emit(new(0, (int)((updateEnd - updateBegin) * fraction) + updateBegin,
                    Frame.Interpolate(frameBegin, frameEnd, fraction),
                    (distanceEnd - distanceBegin) * fraction + distanceBegin));
                remaining -= step; step = 1;
            } while (1 < remaining);
        }
    }

    internal readonly record struct Bolt(int DObj, int Bone, int MarkEntity)
    {
        internal static Bolt None => new(0x7ff, 0x1ff, 0x3ff);
        internal static Bolt Runner(uint packed)
        {
            if ((packed & 0x300) == 0x200) return None;
            int obj = (int)((packed >> 10) & 0x7ff);
            return (packed & 0x7fc00000) == 0x7fc00000
                ? new(0x7ff, 0x1ff, obj == 0x7ff ? 0x3ff : obj)
                : new(obj, (int)((packed >> 22) & 0x1ff), 0x3ff);
        }
    }

    internal static Vector3 SpawnOrigin(T6FxGraph.Element definition, Frame frame, int seed)
    {
        Vector3 local = new(definition.SpawnOrigin[0].Sample(T6FxRandom.Float(seed + 6)),
            definition.SpawnOrigin[1].Sample(T6FxRandom.Float(seed + 7)),
            definition.SpawnOrigin[2].Sample(T6FxRandom.Float(seed + 8)));
        var orient = frame.Orientation;
        Vector3 result = (definition.Flags & 2) == 0 ? local + frame.Origin : orient.Transform(local);
        uint offset = definition.Flags & 0x30;
        if (offset == 0) return result;
        float radius = definition.OffsetRadius.Sample(T6FxRandom.Float(seed + 11));
        float angle = T6FxRandom.Float(seed + 9) * BitConverter.UInt32BitsToSingle(0x40c90fdb);
        if (offset == 0x10)
        {
            float z = T6FxRandom.Float(seed + 10) * 2 - 1;
            float width = MathF.Sqrt(1 - z * z);
            return result + new Vector3(MathF.Cos(angle) * width, MathF.Sin(angle) * width, z) * radius;
        }
        float right = MathF.Cos(angle) * radius, up = MathF.Sin(angle) * radius;
        float height = definition.OffsetHeight.Sample(T6FxRandom.Float(seed + 10));
        return new(orient.Forward.X * height + (orient.Right.X * right + result.X + orient.Up.X * up),
            orient.Forward.Y * height + (orient.Right.Y * right + result.Y + orient.Up.Y * up),
            orient.Forward.Z * height + (orient.Right.Z * right + result.Z + orient.Up.Z * up));
    }
}
