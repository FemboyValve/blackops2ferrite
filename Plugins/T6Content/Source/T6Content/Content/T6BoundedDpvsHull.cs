using System.Numerics;
using static T6.Content.T6DpvsPortalVisibility;

namespace T6.Content;

// Same original partition order/arithmetic as the inspection hull, using caller-owned storage.
internal ref struct T6BoundedDpvsHull
{
    Span<Vector2> points;
    Span<int> hull;
    int hullCount;
    internal static int Build(Span<Vector2> points, Span<Vector2> output)
    {
        if (points.Length < 2) throw new InvalidDataException("Original convex hull requires at least two owned points");
        if (points.Length > 64 || output.Length < points.Length) throw new InvalidDataException("Bounded portal hull storage exceeded");
        Span<int> order = stackalloc int[64], indexes = stackalloc int[64];
        var owner = new T6BoundedDpvsHull { points = points, hull = indexes, hullCount = 0 };
        Vector2 offset = new(Neg(points[0].X), Neg(points[0].Y));
        for (int i = 0; i < points.Length; ++i) { points[i] = new(Add(points[i].X, offset.X), Add(points[i].Y, offset.Y)); order[i] = i; }
        int minimum = 0, maximum = 0;
        for (int i = 1; i < points.Length; ++i)
            if (Below(points[i].Y, points[maximum].Y)) { if (points[minimum].Y > points[i].Y) minimum = i; }
            else maximum = i;
        owner.Append(minimum); owner.Append(maximum);
        if (minimum <= maximum) { Swap(order, maximum, points.Length - 1); Swap(order, minimum, points.Length - 2); }
        else { Swap(order, minimum, points.Length - 1); Swap(order, maximum, points.Length - 2); }
        int count = owner.Grow(order, 0, points.Length - 2);
        for (int i = 0; i < count; ++i) output[i] = new(Sub(points[indexes[i]].X, offset.X), Sub(points[indexes[i]].Y, offset.Y));
        return count;
    }
    void Append(int value)
    {
        if (hullCount == hull.Length) throw new InvalidDataException("Bounded portal hull storage exceeded");
        hull[hullCount++] = value;
    }
    void Insert(int index, int value)
    {
        if (hullCount == hull.Length) throw new InvalidDataException("Bounded portal hull storage exceeded");
        hull.Slice(index, hullCount - index).CopyTo(hull.Slice(index + 1)); hull[index] = value; ++hullCount;
    }
    float Distance(Span<int> order, int offset, int index, float nx, float ny, float baseline) =>
        Sub(Add(Mul(points[order[offset + index]].Y, nx), Mul(points[order[offset + index]].X, ny)), baseline);
    int Grow(Span<int> order, int offset, int count)
    {
        Vector2 start = points[hull[0]], end = points[hull[1]];
        float nx = Sub(start.X, end.X), ny = Sub(end.Y, start.Y);
        float inverse = InverseLength(nx, ny); nx = Mul(nx, inverse); ny = Mul(ny, inverse);
        float baseline = Add(Mul(start.Y, nx), Mul(start.X, ny));
        float positive = .001f, negative = -.001f;
        int front = 0, back = count - 1, pi = -1, ni = -1;
        
        while (front <= back)
        {
            float distance = Distance(order, offset, front, nx, ny, baseline);
            while (!(0 > distance))
            {
                if (distance > positive) { pi = front; positive = distance; }
                ++front; if (back < front) goto Partitioned;
                distance = Distance(order, offset, front, nx, ny, baseline);
            }
            if (negative > distance) { ni = front; negative = distance; }
            distance = Distance(order, offset, back, nx, ny, baseline);
            while (!(distance > 0))
            {
                if (negative > distance) { ni = back; negative = distance; }
                --back; if (back < front) goto Partitioned;
                distance = Distance(order, offset, back, nx, ny, baseline);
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
            int vertex = order[offset + pi]; Swap(order, offset + pi, offset + back); Append(vertex);
            if (back > 0) { GrowEdge(order, offset, back, 2, 0); GrowEdge(order, offset, back, 1, 2); }
        }
        if (ni >= 0)
        {
            int vertex = order[offset + ni]; Swap(order, offset + ni, offset + front); Insert(1, vertex);
            int remaining = count - front - 1;
            if (remaining != 0) { GrowEdge(order, offset + front + 1, remaining, 1, 2); GrowEdge(order, offset + front + 1, remaining, 0, 1); }
        }
        return hullCount;
    }

    void GrowEdge(Span<int> order, int offset, int count, int startIndex, int endIndex)
    {
        Vector2 start = points[hull[startIndex]], end = points[hull[endIndex]];
        float nx = Sub(end.X, start.X), ny = Sub(start.Y, end.Y);
        float inverse = InverseLength(nx, ny); nx = Mul(nx, inverse); ny = Mul(ny, inverse);
        float baseline = Add(Mul(start.Y, nx), Mul(start.X, ny)), positive = .001f;
        int front = 0, back = count - 1, furthest = -1;
        
        while (front <= back)
        {
            float distance = Distance(order, offset, front, nx, ny, baseline);
            while (!(0 >= distance))
            {
                if (distance > positive) { furthest = front; positive = distance; }
                ++front; if (back < front) goto Partitioned;
                distance = Distance(order, offset, front, nx, ny, baseline);
            }
            distance = Distance(order, offset, back, nx, ny, baseline);
            while (!(distance > 0))
            {
                --back; if (back < front) goto Partitioned;
                distance = Distance(order, offset, back, nx, ny, baseline);
            }
            if (distance > positive) { furthest = front; positive = distance; }
            Swap(order, offset + front, offset + back); ++front; --back;
        }
        Partitioned:
        if (furthest < 0) return;
        int vertex = order[offset + furthest]; Swap(order, offset + furthest, offset + back);
        int insertion = startIndex + 1; Insert(insertion, vertex);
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
    static void Swap(Span<int> order, int a, int b) => (order[a], order[b]) = (order[b], order[a]);
}
