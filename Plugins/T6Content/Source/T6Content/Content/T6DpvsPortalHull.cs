using System.Numerics;
using static T6.Content.T6DpvsPortalVisibility;

namespace T6.Content;

/// <summary>Original Com_ConvexHull ZM004c1130, paired server006dc8e0.
/// Preserves translation, partition order, 0.001 distance threshold, and winding
/// order; a generic sorting hull changes both portal clip planes and queue state.</summary>
internal sealed class T6DpvsPortalHull(Vector2[] points)
{
    readonly Vector2[] points = points;
    readonly List<int> hull = [];

    internal static Vector2[] Build(Vector2[] points)
    {
        if (points.Length < 2) throw new InvalidDataException("Original convex hull requires at least two owned points");
        var owner = new T6DpvsPortalHull(points);
        Vector2 offset = new(Neg(points[0].X), Neg(points[0].Y));
        for (int i = 0; i < points.Length; ++i) points[i] = new(Add(points[i].X, offset.X), Add(points[i].Y, offset.Y));
        int[] order = Enumerable.Range(0, points.Length).ToArray();
        int minimum = 0, maximum = 0;
        for (int i = 1; i < points.Length; ++i)
            if (Below(points[i].Y, points[maximum].Y)) { if (points[minimum].Y > points[i].Y) minimum = i; }
            else maximum = i;
        owner.hull.Add(minimum); owner.hull.Add(maximum);
        if (minimum <= maximum) { Swap(order, maximum, points.Length - 1); Swap(order, minimum, points.Length - 2); }
        else { Swap(order, minimum, points.Length - 1); Swap(order, maximum, points.Length - 2); }
        int count = owner.Grow(order, 0, points.Length - 2);
        return owner.hull.Take(count).Select(i => new Vector2(Sub(points[i].X, offset.X), Sub(points[i].Y, offset.Y))).ToArray();
    }

    int Grow(int[] order, int offset, int count)
    {
        Vector2 start = points[hull[0]], end = points[hull[1]];
        float nx = Sub(start.X, end.X), ny = Sub(end.Y, start.Y);
        float inverse = InverseLength(nx, ny); nx = Mul(nx, inverse); ny = Mul(ny, inverse);
        float baseline = Add(Mul(start.Y, nx), Mul(start.X, ny));
        float positive = .001f, negative = -.001f;
        int front = 0, back = count - 1, pi = -1, ni = -1;
        float Distance(int index) => Sub(Add(Mul(points[order[offset + index]].Y, nx), Mul(points[order[offset + index]].X, ny)), baseline);
        while (front <= back)
        {
            float distance = Distance(front);
            while (!(0 > distance))
            {
                if (distance > positive) { pi = front; positive = distance; }
                ++front; if (back < front) goto Partitioned;
                distance = Distance(front);
            }
            if (negative > distance) { ni = front; negative = distance; }
            distance = Distance(back);
            while (!(distance > 0))
            {
                if (negative > distance) { ni = back; negative = distance; }
                --back; if (back < front) goto Partitioned;
                distance = Distance(back);
            }
            if (distance > positive) { pi = front; positive = distance; }
            Swap(order, offset + front, offset + back);
            if (ni == front) ni = back;
            ++front; --back;
        }
        Partitioned:
        if (pi < 0 && ni < 0) return 0;
        if (pi >= 0)
        {
            int vertex = order[offset + pi]; Swap(order, offset + pi, offset + back); hull.Add(vertex);
            if (back > 0) { GrowEdge(order, offset, back, 2, 0); GrowEdge(order, offset, back, 1, 2); }
        }
        if (ni >= 0)
        {
            int vertex = order[offset + ni]; Swap(order, offset + ni, offset + front); hull.Insert(1, vertex);
            int remaining = count - front - 1;
            if (remaining != 0) { GrowEdge(order, offset + front + 1, remaining, 1, 2); GrowEdge(order, offset + front + 1, remaining, 0, 1); }
        }
        return hull.Count;
    }

    void GrowEdge(int[] order, int offset, int count, int startIndex, int endIndex)
    {
        Vector2 start = points[hull[startIndex]], end = points[hull[endIndex]];
        float nx = Sub(end.X, start.X), ny = Sub(start.Y, end.Y);
        float inverse = InverseLength(nx, ny); nx = Mul(nx, inverse); ny = Mul(ny, inverse);
        float baseline = Add(Mul(start.Y, nx), Mul(start.X, ny)), positive = .001f;
        int front = 0, back = count - 1, furthest = -1;
        float Distance(int index) => Sub(Add(Mul(points[order[offset + index]].Y, nx), Mul(points[order[offset + index]].X, ny)), baseline);
        while (front <= back)
        {
            float distance = Distance(front);
            while (!(0 >= distance))
            {
                if (distance > positive) { furthest = front; positive = distance; }
                ++front; if (back < front) goto Partitioned;
                distance = Distance(front);
            }
            distance = Distance(back);
            while (!(distance > 0))
            {
                --back; if (back < front) goto Partitioned;
                distance = Distance(back);
            }
            if (distance > positive) { furthest = front; positive = distance; }
            Swap(order, offset + front, offset + back); ++front; --back;
        }
        Partitioned:
        if (furthest < 0) return;
        int vertex = order[offset + furthest]; Swap(order, offset + furthest, offset + back);
        int insertion = startIndex + 1; hull.Insert(insertion, vertex);
        if (back != 0)
        {
            if (endIndex != 0) endIndex = startIndex + 2;
            GrowEdge(order, offset, back, insertion, endIndex); GrowEdge(order, offset, back, startIndex, insertion);
        }
    }

    static float InverseLength(float x, float y)
    {
        float square = Add(Mul(x, x), Mul(y, y));
        // Original FSQRT rounds once at FST m32 before scalar SSE division.
        double length = Math.Sqrt(square);
        return Div(1, length > 0 && !double.IsNaN(length) ? (float)length : 1);
    }
    static bool Below(float a, float b) => a < b || float.IsNaN(a) || float.IsNaN(b);
    static void Swap(int[] order, int a, int b) => (order[a], order[b]) = (order[b], order[a]);
}
