using System.Numerics;

namespace T6.Game;

// Source R_ChopWorldPolyBehindPlane: vertices retain barycentric weights until
// the receiver copies its authored normal/lightmap streams. This is deliberately
// not a renderer decal clipped against approximate collision geometry.
internal static class T6FxMarkProjection
{
    internal readonly record struct ClipPoint(Vector3 Position, Vector3 Weights);
    internal static Vector4[] Planes(Vector3 origin, Vector3 forward, Vector3 right, Vector3 up, float radius)
    {
        var planes = new Vector4[6];
        Vector3[] axes = [forward, right, up];
        for (int i = 0; i < 3; ++i)
        {
            Vector3 positive = axes[i]; Vector3 negative = new(-positive.X, -positive.Y, -positive.Z);
            planes[i * 2] = new(positive, (positive.Y * origin.Y + origin.X * positive.X + positive.Z * origin.Z) - radius);
            planes[i * 2 + 1] = new(negative, (negative.Y * origin.Y + negative.X * origin.X + negative.Z * origin.Z) - radius);
        }
        return planes;
    }
    internal static int Clip(ReadOnlySpan<ClipPoint> input, Span<ClipPoint> output, Vector4 plane)
    {
        if (input.Length is < 1 or > 14 || output.Length < input.Length + 1)
            throw new ArgumentException("FX mark clipping requires the original fourteen-point winding scratch.");
        Span<float> distances = stackalloc float[15];
        Span<int> sides = stackalloc int[15];
        int front = 0, back = 0;
        for (int i = 0; i < input.Length; ++i)
        {
            Vector3 p = input[i].Position;
            float distance = ((p.X * plane.X + p.Y * plane.Y + plane.Z * p.Z) - plane.W);
            distances[i] = distance;
            sides[i] = distance > .5f ? 0 : distance < -.5f ? 1 : 2;
            if (sides[i] == 0) ++front; else if (sides[i] == 1) ++back;
        }
        distances[input.Length] = distances[0]; sides[input.Length] = sides[0];
        if (front == 0) return 0;
        if (back == 0) { input.CopyTo(output); return input.Length; }
        int count = 0;
        for (int i = 0; i < input.Length; ++i)
        {
            if (sides[i] == 2) { output[count++] = input[i]; continue; }
            if (sides[i] == 0) output[count++] = input[i];
            if (sides[i + 1] == 2 || sides[i + 1] == sides[i]) continue;
            int next = (i + 1) % input.Length;
            float fraction = distances[i] / (distances[i] - distances[i + 1]);
            output[count++] = new(Interpolate(input[i].Position, input[next].Position, fraction),
                Interpolate(input[i].Weights, input[next].Weights, fraction));
        }
        return count;
    }
    static Vector3 Interpolate(Vector3 a, Vector3 b, float t) => new(
        (b.X - a.X) * t + a.X, (b.Y - a.Y) * t + a.Y, (b.Z - a.Z) * t + a.Z);

    internal static ClipPoint[] Triangle(Vector3 a, Vector3 b, Vector3 c, ReadOnlySpan<Vector4> planes)
    {
        Span<ClipPoint> first = stackalloc ClipPoint[15], second = stackalloc ClipPoint[15];
        first[0] = new(a, Vector3.UnitX); first[1] = new(b, Vector3.UnitY); first[2] = new(c, Vector3.UnitZ);
        int count = 3;
        foreach (var plane in planes)
        {
            count = Clip(first[..count], second, plane);
            if (count == 0) return [];
            second[..count].CopyTo(first);
        }
        return first[..count].ToArray();
    }
    internal static T6FxMarkPool.Point ReceiverPoint(ClipPoint clipped, ReadOnlySpan<T6FxMarkPool.Point> triangle)
    {
        if (triangle.Length != 3) throw new ArgumentException("A clipped receiver has three original vertices.");
        var a = triangle[0]; var b = triangle[1]; var c = triangle[2]; Vector3 w = clipped.Weights;
        return new(clipped.Position,
            new(b.Lightmap.X * w.Y + a.Lightmap.X * w.X + c.Lightmap.X * w.Z,
                b.Lightmap.Y * w.Y + a.Lightmap.Y * w.X + c.Lightmap.Y * w.Z),
            new(b.Normal.X * w.Y + a.Normal.X * w.X + c.Normal.X * w.Z,
                b.Normal.Y * w.Y + a.Normal.Y * w.X + c.Normal.Y * w.Z,
                b.Normal.Z * w.Y + a.Normal.Z * w.X + c.Normal.Z * w.Z));
    }
}
