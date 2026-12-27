using System.Numerics;
using static T6.Game.T6FxEvaluation;

namespace T6.Game;

internal static class T6FxGeometry
{
    internal readonly record struct Vertex(Vector3 Position, Vector2 Texture, uint Color, Vector3 Normal, Vector3 Tangent);
    internal sealed record Primitive(uint Material, uint Flags, byte SortOrder, Vertex[] Vertices, ushort[] Indices);
    internal readonly record struct Camera(Vector3 Origin, Vector3 Forward, Vector3 Right, Vector3 Up);
    internal readonly record struct Frame(Vector3 Origin, Quaternion Rotation)
    {
        internal Orientation Orientation => FromQuaternion(Origin, Rotation);
    }
    internal static float Negative(float v) => BitConverter.UInt32BitsToSingle(BitConverter.SingleToUInt32Bits(v) ^ 0x80000000u);
    internal static Vector3 Negative(Vector3 v) => new(Negative(v.X), Negative(v.Y), Negative(v.Z));
    internal static Vector3 Normalize(Vector3 v)
    {
        float length = MathF.Sqrt(v.Y * v.Y + v.X * v.X + v.Z * v.Z);
        if (0 <= -length) length = 1;
        float reciprocal = 1 / length;
        return new(v.X * reciprocal, v.Y * reciprocal, v.Z * reciprocal);
    }
    internal static Orientation FromQuaternion(Vector3 origin, Quaternion q)
    {
        float x2 = q.X * 2, xx = q.X * x2, y2 = q.Y * 2, wz2 = q.W * q.Z * 2, zz2 = q.Z * q.Z * 2;
        return new(origin, new(1 - (zz2 + q.Y * y2), wz2 + q.Y * x2, q.Z * x2 - q.W * y2),
            new(q.Y * x2 - wz2, 1 - (zz2 + xx), q.Z * y2 + q.W * x2),
            new(q.W * y2 + q.Z * x2, q.Z * y2 - q.W * x2, 1 - (q.Y * y2 + xx)));
    }
    // FX_DrawElement packed rotation axis (actual t6mp0080ed90).
    internal static Quaternion UnpackRotation(uint packed)
    {
        float x = (BitConverter.UInt32BitsToSingle(unchecked((packed & 511) - (packed & 256) * 2 + 0x40400000u)) - 3) * BitConverter.UInt32BitsToSingle(0x46808081);
        float y = (BitConverter.UInt32BitsToSingle(unchecked(((packed >> 9) & 1023) - ((packed >> 9) & 512) * 2 + 0x40400000u)) - 3) * BitConverter.UInt32BitsToSingle(0x46004020);
        float z = (BitConverter.UInt32BitsToSingle(unchecked(((packed >> 19) & 1023) - ((packed >> 19) & 512) * 2 + 0x40400000u)) - 3) * BitConverter.UInt32BitsToSingle(0x46004020);
        float w = ((int)packed < 0 ? -1 : 1) / MathF.Sqrt(y * y + x * x + z * z + 1);
        Span<float> values = [x * w, y * w, z * w, w];
        int lane = (int)(packed >> 29) & 3;
        return new(values[lane], values[(lane + 1) & 3], values[(lane - 2) & 3], values[(lane - 1) & 3]);
    }
    internal static Orientation ApplyRotationAxis(Orientation o, uint packed)
    {
        var r = FromQuaternion(Vector3.Zero, UnpackRotation(packed));
        Vector3 Row(Vector3 v) => new(o.Forward.X * v.X + o.Right.X * v.Y + o.Up.X * v.Z,
            o.Forward.Y * v.X + o.Right.Y * v.Y + o.Up.Y * v.Z,
            o.Forward.Z * v.X + o.Right.Z * v.Y + o.Up.Z * v.Z);
        return new(o.Origin, Row(r.Forward), Row(r.Right), Row(r.Up));
    }

    internal static Vector3 SpawnOrigin(T6FxGraph.Element elem, Frame frame, int seed)
    {
        Vector3 offset = new(elem.SpawnOrigin[0].Sample(T6FxRandom.Float(seed + 6)),
            elem.SpawnOrigin[1].Sample(T6FxRandom.Float(seed + 7)), elem.SpawnOrigin[2].Sample(T6FxRandom.Float(seed + 8)));
        Vector3 origin = (elem.Flags & 2) == 0 ? frame.Origin + offset : frame.Orientation.Transform(offset);
        uint mode = elem.Flags & 0x30;
        if (mode == 0) return origin;
        float radius = elem.OffsetRadius.Sample(T6FxRandom.Float(seed + 11));
        float angle = T6FxRandom.Float(seed + 9) * BitConverter.UInt32BitsToSingle(0x40c90fdb);
        float c = (float)Math.Cos(angle), s = (float)Math.Sin(angle);
        if (mode == 0x10)
        {
            float z = T6FxRandom.Float(seed + 10) * 2 - 1;
            float planar = MathF.Sqrt(1 - z * z);
            return new(c * planar * radius + origin.X, s * planar * radius + origin.Y, z * radius + origin.Z);
        }
        var o = frame.Orientation;
        float right = c * radius, up = s * radius;
        origin = new(o.Right.X * right + origin.X + o.Up.X * up,
            o.Right.Y * right + origin.Y + o.Up.Y * up,
            o.Right.Z * right + origin.Z + o.Up.Z * up);
        float height = elem.OffsetHeight.Sample(T6FxRandom.Float(seed + 10));
        return new(o.Forward.X * height + origin.X, o.Forward.Y * height + origin.Y, o.Forward.Z * height + origin.Z);
    }
    internal static Orientation RunOrientation(T6FxGraph.Element elem, Frame atSpawn, Frame now)
    {
        return (elem.Flags & 0x1c0) switch
        {
            0 => Orientation.Identity,
            0x40 => atSpawn.Orientation,
            0x80 => now.Orientation,
            _ => throw new NotSupportedException("FX_GetOrientation_RunRelativeToOffset requires its source radial frame contract.")
        };
    }

    // Actual client0080d330/0080d7f0: input axis is already normalized by
    // the caller. Preserve the instruction operand order, including zeros.
    internal static (Vector3 Position, Vector3 Tangent, Vector3 Binormal, Vector3 Normal)
        VelocityAxes(byte type, Vector3 position, Vector3 axis, float size, Vector3 camera)
    {
        if (type is not (3 or 4)) throw new ArgumentOutOfRangeException(nameof(type));
        float length = type == 3 ? Negative(size) : size;
        position = new(length * axis.X + position.X, length * axis.Y + position.Y,
            axis.Z * length + position.Z);
        Vector3 eye = camera - position;
        Vector3 tangent = Normalize(new(eye.Z * axis.Y - axis.Z * eye.Y,
            eye.X * axis.Z - eye.Z * axis.X, eye.Y * axis.X - eye.X * axis.Y));
        Vector3 normal = new(tangent.Y * axis.Z - tangent.Z * axis.Y,
            tangent.Z * axis.X - tangent.X * axis.Z, tangent.X * axis.Y - tangent.Y * axis.X);
        return (position, tangent, axis, normal);
    }

    // Explicit quad output from FX_GenSpriteVerts_Internal; no size clamp and no
    // automatic material atlas/orientation rewrite is allowed after this point.
    internal static Primitive Sprite(T6FxGraph.Element elem, int seed, int sequence, Vector3 position,
        Orientation orientation, Vector3 velocity, VisualResult visual, float elapsed, float life, Camera camera, uint litColor)
    {
        var vertices = new Vertex[4];
        var (material, flags, sortOrder) = SpriteInto(elem, seed, sequence, position, orientation, velocity, visual, elapsed, life, camera, litColor, vertices);
        return new(material, flags, sortOrder, vertices, [0, 1, 2, 2, 3, 0]);
    }
    /// <summary>The quad's index list (two triangles), shared by every sprite: read-only, never rewritten.</summary>
    internal static ReadOnlyMemory<uint> SpriteIndices { get; } = new uint[] { 0, 1, 2, 2, 3, 0 };
    /// <summary><see cref="Sprite"/> writing its four vertices into <paramref name="vertices"/> (length 4): the per-frame
    /// publisher reuses one quad instead of allocating a vertex array and a <see cref="Primitive"/> per sprite.</summary>
    internal static (uint Material, uint Flags, byte SortOrder) SpriteInto(T6FxGraph.Element elem, int seed, int sequence, Vector3 position,
        Orientation orientation, Vector3 velocity, VisualResult visual, float elapsed, float life, Camera camera, uint litColor,
        Span<Vertex> vertices)
    {
        if (vertices.Length != 4) throw new ArgumentException("A sprite quad has four vertices.", nameof(vertices));
        if ((elem.Flags & 0x10000) != 0) throw new NotSupportedException("T6 superflare shader vertex metadata requires explicit publication.");
        Vector3 tangent, binormal, normal;
        switch (elem.Type)
        {
            case 0:
                normal = (elem.Flags & 0x100000) == 0 ? Negative(camera.Forward) : Normalize(camera.Origin - position);
                binormal = (elem.Flags & 0x80000) == 0 ? camera.Up : Vector3.UnitZ;
                tangent = (elem.Flags & 0x180000) == 0 ? Negative(camera.Right) : Normalize(Vector3.Cross(binormal, normal));
                break;
            case 1: tangent = orientation.Right; binormal = orientation.Up; normal = orientation.Forward; break;
            case 2:
                var rotated = T6FxRotatedSprite.Sample(elem, seed, orientation);
                tangent = rotated.Right; binormal = rotated.Up; normal = rotated.Forward;
                break;
            // FX_DrawElem_Tail_NoCull0054b190 / FX_DrawElem_Line_NoCull0054b830.
            // Both use the velocity axis; their centers move in opposite
            // directions before the common authored quad generator runs.
            case 3:
            case 4:
                (position, tangent, binormal, normal) = VelocityAxes(elem.Type, position,
                    Normalize(velocity), visual.Size.Y, camera.Origin);
                break;
            default: throw new NotSupportedException($"FX sprite type {elem.Type} needs its authored draw evaluator.");
        }
        float c = (float)Math.Cos(visual.Rotation), s = (float)Math.Sin(visual.Rotation);
        Vector3 x = new(binormal.X * s + tangent.X * c, tangent.Y * c + binormal.Y * s, tangent.Z * c + binormal.Z * s);
        Vector3 y = new(tangent.X * s + binormal.X * Negative(c), tangent.Y * s + binormal.Y * Negative(c), tangent.Z * s + binormal.Z * Negative(c));
        Vector3 dx = x * visual.Size.X, dy = y * visual.Size.Y;
        if ((elem.Flags & 0x200000) != 0)
            position = new(dy.X * elem.Pivot.Y + dx.X * elem.Pivot.X + position.X,
                position.Y + dy.Y * elem.Pivot.Y + dx.Y * elem.Pivot.X,
                position.Z + dy.Z * elem.Pivot.Y + dx.Z * elem.Pivot.X);
        float top = 1 - elem.BillboardWidths.X, bottom = 1 - elem.BillboardWidths.Y;
        Vector3 minus = position - dx, plus = position + dx;
        var uv = TexCoords(elem.Atlas, seed, sequence, elapsed, life);
        vertices[0] = new(bottom * dx + minus + dy, new(bottom * .5f * uv.DS + uv.S, uv.T + uv.DT), litColor, normal, x);
        vertices[1] = new(top * dx + minus - dy, new(top * .5f * uv.DS + uv.S, uv.T), litColor, normal, x);
        vertices[2] = new(Negative(top) * dx + plus - dy, new((1 - top * .5f) * uv.DS + uv.S, uv.T), litColor, normal, x);
        vertices[3] = new(Negative(bottom) * dx + plus + dy, new((1 - bottom * .5f) * uv.DS + uv.S, uv.T + uv.DT), litColor, normal, x);
        uint material = elem.AssetVisuals[VisualIndex(seed, elem.AssetVisuals.Length)];
        return (material, elem.Flags, elem.SortOrder);
    }
}
