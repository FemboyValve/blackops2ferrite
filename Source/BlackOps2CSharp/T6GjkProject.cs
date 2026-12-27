using System.Numerics;

namespace T6.Game;

/// <summary>
/// geom_plane (0x30 bytes): one contact plane of the retail slide move. The layout comments are the retail offsets
/// that add_hit_info, gjk_slide_move1, gjk_push_out and project read and write.
/// </summary>
internal sealed class T6GeomPlane
{
    public Vector3 Normal;       // +0x00 m_normal (gto->m_hit_normal)
    public Vector3 Arm;          // +0x10 m_arm (gto->m_arm, the contact on the player cylinder)
    public float Dist;           // +0x20 hit_point . normal
    public float Lambda;         // +0x24 m_lambda (project: 0 untried, -1 tried)
    public float RightSide;      // +0x28 m_right_side
    public bool Enabled;         // +0x2c
    public bool Walkable;        // +0x2d is_walkable(gto)
    public bool NoPushOut;       // +0x2e no_push_out(gto)
}

/// <summary>phys_static_array&lt;geom_plane,128&gt;: m_slot_array[m_alloc_count] (+0x1800 / +0x1804).</summary>
internal sealed class T6GeomPlaneArray
{
    public const int Capacity = 0x80;
    public readonly T6GeomPlane[] Slots = new T6GeomPlane[Capacity];
    public int Count;

    public T6GeomPlaneArray()
    {
        for (int i = 0; i < Capacity; ++i)
            Slots[i] = new T6GeomPlane();
    }

    /// <summary>add_hit_info's allocation: the next slot, or null once all 128 are used.</summary>
    public T6GeomPlane? Allocate() => Count < Capacity ? Slots[Count++] : null;
}

/// <summary>
/// phys_gjk_collision_detection::project (server 0x00743b40): the point nearest to <c>start</c> that satisfies
/// n . x &gt;= m_right_side for every enabled plane, by an active-set method over at most four planes with a
/// Gram matrix. Scalar SSE; every product, sum and comparison below is in the retail instruction order.
/// </summary>
internal static class T6GjkProject
{
    // __real@551184e7 (0x00b86300), the most-violated search's initial value.
    static readonly float SearchStart = BitConverter.UInt32BitsToSingle(0x551184e7);
    const float PivotEpsilon = 9.99999974737875e-06f; // EPSILON 0x00ab73f8 (0x3727c5ac)

    internal static Vector3 Project(Vector3 start, T6GeomPlaneArray planes)
    {
        T6GeomPlane[] slots = planes.Slots;
        for (int p = 0; p < planes.Count; ++p)
            slots[p].Lambda = 0f;
        float curX = start.X, curY = start.Y, curZ = start.Z;
        float previousBest = 0f;   // [esp+0x6c]
        uint mask = 0;             // [esp+0x20]
        int iteration = 0;         // [esp+0x5c]
        // Retail's stack arrays: G (4x4 Gram, [esp+0xc0]), b ([esp+0xb0]), x ([esp+0x80]), y ([esp+0x90]),
        // P ([esp+0x70]). Stale entries of an inactive slot are never read.
        Span<float> g = stackalloc float[16];
        Span<float> b = stackalloc float[4];
        Span<float> x = stackalloc float[4];
        Span<float> y = stackalloc float[4];
        var active = new T6GeomPlane[4];
        if (planes.Count > 0)
        {
            while (true)
            {
                // 0x00743bcc: the most violated enabled plane that has not been tried.
                T6GeomPlane? selected = null;
                float most = SearchStart;
                for (int p = 0; p < planes.Count; ++p)
                {
                    T6GeomPlane plane = slots[p];
                    if (!plane.Enabled || !(plane.Lambda == 0f))
                        continue;
                    float d = plane.Normal.Y * curY + curX * plane.Normal.X;
                    d += plane.Normal.Z * curZ;
                    d -= plane.RightSide;
                    if (most > d)
                    {
                        most = d;
                        selected = plane;
                    }
                }
                if (selected is null || most >= 0f)
                    break;
                selected.Lambda = -1f;

                // 0x00743c5f: the new plane's slot (the first free of the lowest three, else 3) and the loop bound.
                int slot;
                if ((mask & 1) == 0)
                    slot = 0;
                else if ((mask & 2) == 0)
                    slot = 1;
                else
                    slot = (int)(((mask & 4) | 8) >> 2);
                int count = (mask & 8) != 0 ? 4 : (mask & 4) != 0 ? 3 : (mask & 2) != 0 ? 2 : (int)(mask & 1);

                // 0x00743cb9: r = right_side - n . start.
                Vector3 n = selected.Normal;
                float r = start.Y * n.Y + n.X * start.X;
                r += start.Z * n.Z;
                r = selected.RightSide - r;
                g[slot * 5] = 1f;
                b[slot] = r;
                active[slot] = selected;
                for (int i = 0; i < count; ++i)
                {
                    if ((mask & (1u << i)) == 0)
                        continue;
                    T6GeomPlane other = active[i];
                    float dot = other.Normal.Y * n.Y + n.X * other.Normal.X;
                    dot += other.Normal.Z * n.Z;
                    g[slot * 4 + i] = dot;
                    g[i * 4 + slot] = dot;
                }

                uint slotBit = 1u << slot;
                float best = r * r;   // [esp+0x44]
                uint newMask = slotBit; // [esp+0x24]
                x[slot] = r;
                for (int i = 0; i < count; ++i)
                {
                    uint bitI = 1u << i;
                    if ((mask & bitI) == 0)
                        continue;
                    float gsi = g[slot * 4 + i];
                    float bi = b[i];
                    // 0x00743f7d: the pair {slot, i}.
                    float e1 = r - gsi * bi;
                    if (!(e1 < 0f) && !float.IsNaN(e1))
                    {
                        float e2 = bi - gsi * r;
                        if (!(e2 < 0f) && !float.IsNaN(e2))
                        {
                            float den = 1f - gsi * gsi;
                            if (den > PivotEpsilon)
                            {
                                float obj = e2 * 2f * gsi;
                                obj += e1;
                                obj *= e1;
                                obj += e2 * e2;
                                obj /= den * den;
                                if (obj > best)
                                {
                                    float inverse = 1f / den;
                                    x[slot] = inverse * e1;
                                    x[i] = inverse * e2;
                                    best = obj;
                                    newMask = slotBit | bitI;
                                    T6GjkSolver.Trace?.Invoke("project pair");
                                }
                            }
                        }
                    }
                    // 0x0074405d: the triples {slot, i, j}, j > i.
                    for (int j = i + 1; j < count; ++j)
                    {
                        uint bitJ = 1u << j;
                        if ((mask & bitJ) == 0)
                            continue;
                        float gjj = g[j * 5], gji = g[j * 4 + i], gjs = g[j * 4 + slot];
                        float gii = g[i * 5], gis = g[i * 4 + slot], gij = g[i * 4 + j];
                        float gss = g[slot * 5], gsj = g[slot * 4 + j];
                        float bj = b[j];
                        float ys = bj * gji - gjj * bi;
                        float yi = gjj * r - bj * gjs;
                        float yj = bi * gjs - r * gji;
                        y[slot] = ys;
                        y[i] = yi;
                        y[j] = yj;
                        float di = gii * yi + gis * ys;
                        di += yj * gij;
                        if (di < 0f || float.IsNaN(di))
                            continue;
                        float ds = gsi * yi + gss * ys;
                        ds += yj * gsj;
                        ds = -ds;
                        if (ds < 0f || float.IsNaN(ds))
                            continue;
                        ys = gsi * gij - gii * gsj;
                        yi = gis * gsj - gss * gij;
                        yj = gss * gii - gis * gsi;
                        y[slot] = ys;
                        y[i] = yi;
                        y[j] = yj;
                        float dj = ys * r + yi * bi;
                        dj += yj * bj;
                        if (dj < 0f || float.IsNaN(dj))
                            continue;
                        float det = ys * gjs + yi * gji;
                        det += yj * gjj;
                        if (!(det > PivotEpsilon))
                            continue;
                        float obj = dj * gsj + gsi * ds;
                        obj *= di;
                        obj += dj * ds * gij;
                        obj *= 2f;
                        float squares = ds * ds + di * di;
                        squares += dj * dj;
                        obj += squares;
                        obj /= det * det;
                        if (!(obj > best))
                            continue;
                        float inverse = 1f / det;
                        x[slot] = inverse * di;
                        x[i] = inverse * ds;
                        newMask = slotBit | bitI | bitJ;
                        x[j] = inverse * dj;
                        best = obj;
                        T6GjkSolver.Trace?.Invoke("project triple");
                    }
                }

                // 0x007443ee: stop when the objective decreased; else accept and rebuild the result from start.
                if (previousBest > best)
                    break;
                previousBest = best;
                mask = newMask;
                curX = start.X;
                curY = start.Y;
                curZ = start.Z;
                for (int k = 0; k < 4; ++k)
                {
                    if ((mask & (1u << k)) == 0)
                        continue;
                    Vector3 kn = active[k].Normal;
                    float lambda = x[k];
                    curX = lambda * kn.X + curX;
                    curY = kn.Y * lambda + curY;
                    curZ = kn.Z * lambda + curZ;
                }
                if (++iteration >= planes.Count)
                    break;
            }
        }
        return new(curX, curY, curZ);
    }
}
