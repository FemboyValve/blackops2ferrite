using System.Numerics;

namespace T6.Game;

/// <summary>ZM 00453950 trace_point_vs_env over the caller's cached primitive list. No entity/static-model trace.</summary>
internal static class T6VehiclePointTrace
{
    internal sealed class Result
    {
        internal float Fraction = 1;
        internal Vector3 Normal;
        internal int SurfaceFlags;
        internal bool StartSolid;
        internal int EntityNumber;
        internal ushort PartName = 254;
    }

    internal static Result Trace(T6ClipMap clip, IReadOnlyList<T6ColPrim> prims, Vector3 start, Vector3 end, ref int hint)
    {
        Result result = new();
        Vector3 dir = end - start;
        if (hint > 0)
        {
            if (hint < clip.Brushes.Length)
            {
                Brush(clip, hint, start, dir, result);
                if (!(result.Fraction < 1)) hint = -1;
            }
            else if (hint - clip.Brushes.Length < clip.TriIndices.Length / 3)
            {
                // Retail preserves a successful cached triangle at fraction 1,
                // even though the final trace has no world entity contact.
                if (!Triangle(clip, hint - clip.Brushes.Length, start, dir, result, false)) hint = -1;
            }
            else hint = -1;
        }
        else hint = -1;
        Vector3 mn = Vector3.Min(start, end), mx = Vector3.Max(start, end);
        foreach (T6ColPrim prim in prims)
        {
            if (prim.Type == 1)
            {
                T6ClipMap.Brush brush = clip.Brushes[prim.Index];
                if (!Overlaps(mn, mx, brush.Mins, brush.Maxs)) continue;
                float before = result.Fraction;
                Brush(clip, prim.Index, start, dir, result);
                if (before > result.Fraction) hint = prim.Index;
            }
            else
            {
                T6ClipMap.AabbTree tree = clip.AabbTrees[prim.Index];
                if (!Overlaps(mn, mx, tree.Origin - tree.HalfSize, tree.Origin + tree.HalfSize)) continue;
                T6ClipMap.Partition partition = clip.Partitions[tree.U];
                float before = result.Fraction;
                for (int t = partition.FirstTri; t < partition.FirstTri + partition.TriCount; ++t)
                    if (Triangle(clip, t, start, dir, result, true)) hint = clip.Brushes.Length + t;
                if (before > result.Fraction) result.SurfaceFlags = clip.Materials[tree.MaterialIndex].SurfaceFlags;
            }
        }
        result.EntityNumber = result.Fraction < 1 ? 1022 : 0;
        return result;
    }

    static bool Overlaps(Vector3 mn, Vector3 mx, Vector3 lo, Vector3 hi) =>
        hi.X >= mn.X && hi.Y >= mn.Y && hi.Z >= mn.Z && mx.X >= lo.X && mx.Y >= lo.Y && mx.Z >= lo.Z;
    static float Axis(Vector3 v, int axis) => axis == 0 ? v.X : axis == 1 ? v.Y : v.Z;

    // ZM 004aafc0 trace_sphere_through_brush, radius 0; authenticated decompilation + assembly in vehicle/callees.txt.
    static void Brush(T6ClipMap clip, int index, Vector3 start, Vector3 dir, Result trace)
    {
        T6ClipMap.Brush brush = clip.Brushes[index];
        Vector3 end = dir + start;
        float enter = 0, leave = trace.Fraction;
        bool allSolid = true, lead = false;
        Vector3 normal = default;
        int flags = 0;
        for (int side = 0; side < 2; ++side)
        {
            float sign = side == 0 ? -1 : 1;
            for (int axis = 0; axis < 3; ++axis)
            {
                float bound = Axis(side == 0 ? brush.Mins : brush.Maxs, axis);
                float d0 = (Axis(start, axis) - bound) * sign;
                float d1 = (Axis(end, axis) - bound) * sign;
                float negDir = -Axis(dir, axis), inv = negDir == 0 ? 0 : 1 / negDir;
                if (d0 <= 0)
                {
                    if (d1 > 0)
                    {
                        float f = (inv * d0) * sign;
                        if (f <= enter) return;
                        allSolid = false;
                        if (f - leave < 0) leave = f;
                    }
                }
                else
                {
                    float epsilon = 0.125f - d0 >= 0 ? d0 : 0.125f;
                    if (d1 >= epsilon) return;
                    float f = ((d0 - 0.125f) * inv) * sign;
                    if (f >= leave) return;
                    if (d1 > 0) allSolid = false;
                    if (f > enter) enter = f;
                    else if (lead) continue;
                    normal = axis == 0 ? new(sign, 0, 0) : axis == 1 ? new(0, sign, 0) : new(0, 0, sign);
                    flags = brush.AxialSFlags[side * 3 + axis];
                    lead = true;
                }
            }
        }
        for (int i = 0; i < brush.NumSides; ++i)
        {
            T6ClipMap.BrushSide side = clip.Sides[brush.FirstSide + i];
            T6ClipMap.Plane plane = clip.Planes[side.Plane];
            Vector3 n = plane.Normal;
            float d0 = (n.Y * start.Y + n.X * start.X) + n.Z * start.Z - plane.Dist;
            float d1 = (n.Y * end.Y + n.X * end.X) + n.Z * end.Z - plane.Dist;
            if (d0 <= 0)
            {
                if (d1 > 0)
                {
                    if ((d0 - d1) * leave < d0)
                    {
                        leave = d0 / (d0 - d1);
                        if (leave <= enter) return;
                    }
                    allSolid = false;
                }
            }
            else
            {
                float epsilon = 0.125f - d0 >= 0 ? d0 : 0.125f;
                if (d1 >= epsilon) return;
                if (d1 > 0) allSolid = false;
                float denominator = d0 - d1, numerator = d0 - 0.125f;
                if (numerator <= denominator * enter)
                {
                    if (lead) continue;
                }
                else
                {
                    enter = numerator / denominator;
                    if (leave <= enter) return;
                }
                normal = n; flags = side.SFlags; lead = true;
            }
        }
        if (lead)
        {
            trace.Fraction = enter; trace.Normal = normal; trace.SurfaceFlags = flags;
        }
        else
        {
            trace.StartSolid = true;
            if (allSolid) trace.Fraction = 0;
            trace.SurfaceFlags = 0;
        }
    }

    static bool Triangle(T6ClipMap clip, int triangle, Vector3 start, Vector3 dir, Result result, bool frontOnly)
    {
        int at = triangle * 3;
        Vector3 v0 = clip.Verts[clip.TriIndices[at]], v1 = clip.Verts[clip.TriIndices[at + 1]], v2 = clip.Verts[clip.TriIndices[at + 2]];
        // trace_point_through_partition uses this orientation and y+x+z dot order.
        Vector3 normal = Vector3.Cross(v0 - v2, v0 - v1);
        if (frontOnly && !((normal.Y * dir.Y + dir.X * normal.X) + normal.Z * dir.Z < 0)) return false;
        float fraction = result.Fraction;
        if (!PointTriangle(start, dir, v0, v1, v2, ref fraction)) return false;
        result.Fraction = fraction;
        result.Normal = T6ServerGame.GroundNormalize(normal);
        return true;
    }

    // ZM 004a84c0: two-sided point/triangle intersection; cached triangle hint bypasses partition facing cull.
    internal static bool PointTriangle(Vector3 start, Vector3 dir, Vector3 v0, Vector3 v1, Vector3 v2, ref float fraction)
    {
        Vector3 e1 = v1 - v0, e2 = v2 - v0, neg = -dir;
        Vector3 n = Vector3.Cross(e1, e2);
        float determinant = (n.Y * neg.Y + n.X * neg.X) + n.Z * neg.Z;
        if (MathF.Abs(determinant) < 0.0001f) return false;
        Vector3 offset = start - v0;
        float inverse = 1 / determinant;
        float t = ((offset.Y * n.Y + offset.X * n.X) + offset.Z * n.Z) * inverse;
        if (t < 0 || t > fraction) return false;
        Vector3 c = Vector3.Cross(offset, neg);
        float b1 = -(((c.Y * e2.Y + c.X * e2.X) + c.Z * e2.Z) * inverse);
        if (b1 < 0) return false;
        float b2 = ((c.Y * e1.Y + c.X * e1.X) + c.Z * e1.Z) * inverse;
        if (b2 < 0 || b2 + b1 > 1) return false;
        fraction = t;
        return true;
    }
}
