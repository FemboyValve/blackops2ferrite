using System.Numerics;

namespace T6.Game;

/// <summary>
/// phys_pcf:phys_gjk.o, the GJK / continuous-collision core retail player movement runs for every
/// candidate geom. The server compiles this object as x87 code under the CRT's _PC_53 control word
/// (__setdefaultprecision from _fpmath): register values are binary64 and every store to a float
/// local or member rounds to binary32. The C# keeps x87 register values in <c>double</c> and rounds
/// with <see cref="R"/> exactly where the retail code stores to a 32-bit slot.
/// </summary>
internal static partial class T6GjkSolver
{
    // 0x00a4c628 (binary64 0x3ddb7cdfc0000000).
    const double SegmentLengthEpsilon = 9.999999439624929e-11;
    // 0x00a4c468 (binary32 0x3727c5ac).
    const float DeterminantEpsilon = 9.999999747378752e-06f;

    static float R(double value) => (float)value;

    /// <summary>Test-only step trace (null in the game).</summary>
    internal static Action<string>? Trace;

    /// <summary>(y*y + x*x) + z*z in x87 registers, as retail loads y, x, z and folds them.</summary>
    static double NormSq(Vector3 v) => ((double)v.Y * v.Y + (double)v.X * v.X) + (double)v.Z * v.Z;

    // ===== 00908400: backup1 (Johnson sub-algorithm with the new point fixed) =====
    internal static int Backup1(T6GjkInfo info, int index, bool checkVertices)
    {
        Vector3 p = info.WVerts[index];
        int newBit = 1 << index;
        int best = newBit;                                          // edx
        float bestDistSq = R(NormSq(p));                             // [esp+0x34]
        info.SetList[newBit][index] = 1f;
        int others = info.WSet & ~newBit;
        Span<Vector3> difs = stackalloc Vector3[3];
        Span<float> dots = stackalloc float[3];                     // afStack_2c[0..2]
        Span<float> lengths = stackalloc float[3];                  // afStack_2c[3..5]
        Span<int> members = stackalloc int[4];                      // local_70
        int count = 0;
        for (int j = 0, bit = 1; j < 4; ++j, bit <<= 1)
        {
            if ((bit & others) == 0)
                continue;
            members[count] = j;
            Vector3 w = info.WVerts[j];
            Vector3 dif = new(R((double)w.X - p.X), R((double)w.Y - p.Y), R((double)w.Z - p.Z));
            difs[count] = dif;
            float length = R(NormSq(dif));
            lengths[count] = length;
            float dot = R(((double)p.X * dif.X + (double)p.Y * dif.Y) + (double)dif.Z * p.Z);
            dots[count] = dot;
            if (length > SegmentLengthEpsilon)
            {
                float t = R(-(double)dot / length);
                float u = R(1.0 - t);
                if (t > 0.0 && u > 0.0)
                {
                    float px = R((double)p.X + R((double)dif.X * t));
                    float py = R((double)p.Y + R((double)t * dif.Y));
                    float pz = R((double)R((double)dif.Z * t) + p.Z);
                    float distSq = R(NormSq(new Vector3(px, py, pz)));
                    if (bestDistSq > distSq)
                    {
                        bestDistSq = distSq;
                        best = newBit | bit;
                        info.SetList[best][j] = t;
                        info.SetList[best][index] = u;
                    }
                }
            }
            if (checkVertices)
            {
                float distSq = R(NormSq(w));
                if (bestDistSq > distSq)
                {
                    bestDistSq = distSq;
                    best = bit;
                    info.SetList[bit][j] = 1f;
                }
            }
            ++count;
        }
        if (checkVertices && count == 2)
        {
            Vector3 w1 = info.WVerts[1], w2 = info.WVerts[2];
            float dx = R((double)w2.X - w1.X), dy = R((double)w2.Y - w1.Y), dz = R((double)w2.Z - w1.Z);
            float length = R((((double)dy * dy) + (double)dx * dx) + (double)dz * dz);
            if (length > SegmentLengthEpsilon)
            {
                float dot = R(((double)dy * w1.Y + (double)w1.X * dx) + (double)dz * w1.Z);
                float t = R(-(double)dot / length);
                float u = R(1.0 - t);
                if (t > 0.0 && u > 0.0)
                {
                    float qx = R((double)w1.X + R((double)dx * t));
                    float qy = R((double)R((double)dy * t) + w1.Y);
                    float qz = R((double)R((double)dz * t) + w1.Z);
                    float distSq = R(NormSq(new Vector3(qx, qy, qz)));
                    if (bestDistSq > distSq)
                    {
                        bestDistSq = distSq;
                        best = 6;
                        info.SetList[6][1] = u;
                        info.SetList[6][2] = t;
                    }
                }
            }
        }
        for (int a = 0; a < count - 1; ++a)
        {
            float lengthA = lengths[a];
            float negDotA = R(-(double)dots[a]);
            Vector3 difA = difs[a];
            for (int b = a + 1; b < count; ++b)
            {
                Vector3 difB = difs[b];
                float dab = R(((double)difA.Y * difB.Y + (double)difB.X * difA.X) + (double)difA.Z * difB.Z);
                float lengthB = lengths[b];
                float negDotB = R(-(double)dots[b]);
                float det = R((double)lengthB * lengthA - (double)dab * dab);
                if (!(det > DeterminantEpsilon))
                    continue;
                float la = R(((double)lengthB * negDotA - (double)negDotB * dab) / det);
                float lb = R(((double)negDotB * lengthA - (double)dab * negDotA) / det);
                float lc = R((1.0 - la) - lb);
                if (!(la > 0.0) || !(lb > 0.0) || !(lc > 0.0))
                    continue;
                float bx = R((double)difB.X * lb), by = R((double)difB.Y * lb), bz = R((double)difB.Z * lb);
                float ax = R((double)difA.X * la), ay = R((double)difA.Y * la), az = R((double)difA.Z * la);
                float sx = R((double)p.X + ax), sy = R((double)p.Y + ay), sz = R((double)az + p.Z);
                float qx = R((double)sx + bx), qy = R((double)sy + by), qz = R((double)sz + bz);
                float distSq = R(NormSq(new Vector3(qx, qy, qz)));
                if (bestDistSq > distSq)
                {
                    bestDistSq = distSq;
                    int ia = members[a], ib = members[b];
                    best = (1 << ia) | (1 << ib) | newBit;
                    info.SetList[best][ia] = la;
                    info.SetList[best][ib] = lb;
                    info.SetList[best][index] = lc;
                }
            }
        }
        if (count == 3 && info.LowerDistSq <= 0.0)
        {
            Vector3 d0 = difs[0], d1 = difs[1], d2 = difs[2];
            float cx = R((double)d0.Y * d1.Z - (double)d0.Z * d1.Y);
            float cy = R((double)d0.Z * d1.X - (double)d0.X * d1.Z);
            float cz = R((double)d0.X * d1.Y - (double)d0.Y * d1.X);
            float volume = R(((double)cy * d2.Y + (double)cx * d2.X) + (double)cz * d2.Z);
            if (R(Math.Abs((double)volume)) > DeterminantEpsilon)
            {
                float t = R(((double)p.X * cx + (double)cy * p.Y) + (double)cz * p.Z);
                float l0 = R(-(double)t / volume);
                if (l0 >= 0.0)
                {
                    float ex = R((double)p.Y * d2.Z - (double)d2.Y * p.Z);
                    float ey = R((double)d2.X * p.Z - (double)p.X * d2.Z);
                    float ez = R((double)d2.Y * p.X - (double)p.Y * d2.X);
                    float f = R(((double)d1.X * ex + (double)d1.Y * ey) + (double)d1.Z * ez);
                    float l1 = R((double)f / volume);
                    if (l1 >= 0.0)
                    {
                        float g = R(((double)d0.X * ex + (double)d0.Y * ey) + (double)d0.Z * ez);
                        float l2 = R(-(double)g / volume);
                        if (l2 >= 0.0)
                        {
                            float rest = R(((1.0 - l1) - l2) - l0);
                            if (rest >= 0.0)
                                return 0xf;
                        }
                    }
                }
            }
        }
        return best;
    }

    // ===== 0090a920: phys_gjk_info::comp_v (closest point of the support subset to the origin) =====
    internal static Vector3 CompV(T6GjkInfo info, int wSet)
    {
        Span<Vector3> v = stackalloc Vector3[4];
        int n = 0;
        for (int i = 0; i < 4; ++i)
            if ((wSet & (1 << i)) != 0)
                v[n++] = info.WVerts[i];
        if (n == 1)
            return v[0];
        Vector3 v0 = v[0];
        float e1x = R((double)v[1].X - v0.X), e1y = R((double)v[1].Y - v0.Y), e1z = R((double)v[1].Z - v0.Z);
        if (n == 2)
        {
            float dot = R(((double)e1x * v0.X + (double)e1y * v0.Y) + (double)e1z * v0.Z);
            float length = R(((double)e1x * e1x + (double)e1y * e1y) + (double)e1z * e1z);
            float t = R((double)dot / length);
            return new(R((double)v0.X - R((double)e1x * t)), R((double)v0.Y - R((double)e1y * t)),
                R((double)v0.Z - R((double)t * e1z)));
        }
        float e2x = R((double)v[2].X - v0.X), e2y = R((double)v[2].Y - v0.Y), e2z = R((double)v[2].Z - v0.Z);
        float nx = R((double)e1y * e2z - (double)e1z * e2y);
        float ny = R((double)e1z * e2x - (double)e2z * e1x);
        float nz = R((double)e2y * e1x - (double)e1y * e2x);
        float normal = R(((double)nx * nx + (double)ny * ny) + (double)nz * nz);
        if (normal > NormalEpsilon)
        {
            float d = R(((double)ny * v0.Y + (double)nx * v0.X) + (double)nz * v0.Z);
            float t = R((double)d / normal);
            return new(R((double)nx * t), R((double)ny * t), R((double)nz * t));
        }
        // Degenerate triangle: the closest point on its longest edge.
        Span<Vector3> edges = stackalloc Vector3[3];
        edges[0] = new(e1x, e1y, e1z);
        edges[1] = new(R((double)v[2].X - v[1].X), R((double)v[2].Y - v[1].Y), R((double)v[2].Z - v[1].Z));
        edges[2] = new(-e2x, -e2y, -e2z);
        Span<float> lengths = stackalloc float[3];
        lengths[0] = R(((double)e1x * e1x + (double)e1y * e1y) + (double)e1z * e1z);
        lengths[1] = R(NormSq(edges[1]));
        lengths[2] = R(NormSq(edges[2]));
        int longest;
        if (!(lengths[1] <= lengths[0]))
            longest = !(lengths[2] <= lengths[1]) ? 2 : 1;
        else
            longest = !(lengths[2] <= lengths[0]) ? 2 : 0;
        Vector3 edge = edges[longest], basePoint = v[longest];
        float projection = R(((double)edge.Y * basePoint.Y + (double)basePoint.X * edge.X) + (double)edge.Z * basePoint.Z);
        float s = R((double)projection / lengths[longest]);
        float ax = R((double)s * edge.X), ay = R((double)edge.Y * s), az = R((double)s * edge.Z);
        return new(R((double)basePoint.X - ax), R((double)basePoint.Y - ay), R((double)basePoint.Z - az));
    }

    // 0x00b86114 (binary32 0x3c23d70b).
    const float NormalEpsilon = 0.010000000707805157f;

    // ===== 0090a2a0: phys_gjk_info::comp_closest_points =====
    // Every product and sum is stored to a float before its next use, so binary32 arithmetic is exact here.
    internal static void CompClosestPoints(T6GjkInfo info, int wSet, out Vector3 a, out Vector3 b)
    {
        float ax = 0, ay = 0, az = 0, bx = 0, by = 0, bz = 0, sum = 0;
        ref T6GjkSetInfo set = ref info.SetList[wSet];
        for (int i = 0; i < 4; ++i)
        {
            if ((wSet & (1 << i)) == 0)
                continue;
            float l = set[i];
            Vector3 va = info.AVerts[i], vb = info.BVerts[i];
            ax += va.X * l; ay += va.Y * l; az += va.Z * l;
            bx += vb.X * l; by += vb.Y * l; bz = vb.Z * l + bz;
            sum = l + sum;
        }
        float inverse = 1f / sum;
        a = new(ax * inverse, ay * inverse, az * inverse);
        b = new(bx * inverse, by * inverse, bz * inverse);
    }

    // ===== 0090a040: phys_gjk_info::compress_verts =====
    internal static int CompressVerts(T6GjkInfo info, int wSet)
    {
        int n = 0;
        for (int i = 0; i < 4; ++i)
        {
            if ((wSet & (1 << i)) == 0)
                continue;
            info.AVerts[n] = info.AVerts[i];
            info.BVerts[n] = info.BVerts[i];
            info.AInds[n] = info.AInds[i];
            info.BInds[n] = info.BInds[i];
            ++n;
        }
        return n;
    }

    // 0x00a4c630 (binary32 0x322bcc76).
    const float DirectionEpsilon = 9.99999905104687e-09f;
    // 0x00a4c634 / 0x00b8643c.
    const float InitialLowerDistSq = -34f, InitialUpperDistSq = 34f;
    // CONV_THRESH / SEP_CONV_THRESH (0x00ba0598 / 0x00ba059c).
    const float ConvThresh = 0.0010000000474974513f, SepConvThresh = 0.0010000000474974513f;
    // 0x00b86178 (binary32 0x358637be).
    const float DuplicateVertexEpsilon = 1.0000001111620804e-06f;
    // gjk_ray_cast: 0x00a4c638 (binary64) and 0x00a4c620 (binary32) minimum radius; 0x00a4c448 lambda step.
    const double MinimumRadiusCompare = 0.050999999046325684;
    const float MinimumRadius = 0.050999999046325684f;
    const double LambdaEpsilon = 9.999999747378752e-05;
    const int MaxCcResetIters = 5;                 // MAX_CC_RESET_ITERS 0x00ba0558
    const float PenetrationThresholdSq = 0.0011560000712051988f; // 0x00a4c5a0
    const double SeparationDistance = 17.0;        // 0x00a4c648
    const double SeparationConvergence = 289.0;    // 0x00a4c640

    /// <summary>x87 row-dot of M with v: (M.r.y*v.y + M.r.x*v.x) + M.r.z*v.z per row, rounded per component.</summary>
    static Vector3 RowsDot(in T6PhysMat44 m, Vector3 v) => new(
        R(((double)m.X.Y * v.Y + (double)m.X.X * v.X) + (double)m.X.Z * v.Z),
        R(((double)m.Y.Y * v.Y + (double)m.Y.X * v.X) + (double)m.Y.Z * v.Z),
        R(((double)m.Z.Y * v.Y + (double)m.Z.X * v.X) + (double)m.Z.Z * v.Z));

    /// <summary>phys_multiply(M, local) + M.w; the x87 additions are single binary32 operations.</summary>
    static Vector3 TransformB(in T6PhysMat44 m, Vector3 local)
    {
        Vector3 r = m.Multiply(local);
        return new(r.X + m.W.X, r.Y + m.W.Y, r.Z + m.W.Z);
    }

    static int NewIndex(int wSet) =>
        (wSet & 1) == 0 ? 0 : (wSet & 2) == 0 ? 1 : ((wSet & 4) | 8) >> 2;

    // ===== 00908170: phys_gjk_info::seed_simplex =====
    static int SeedSimplex(T6GjkInfo info, int count)
    {
        info.WSet = 0;
        for (int i = 0; i < count; ++i)
        {
            Vector3 a = info.AVerts[i], b = info.BVerts[i];
            Vector3 t = new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
            info.WVerts[i] = new(t.X - info.GjkOrigin.X, t.Y - info.GjkOrigin.Y, t.Z - info.GjkOrigin.Z);
            info.WSet |= 1 << i;
        }
        return Backup1(info, 0, true);
    }

    // ===== 0090ada0: phys_gjk_info::init_gjk =====
    static int InitGjk(T6GjkInfo info, T6GjkInput d, Vector3 initialSupportDir, bool inSeparationLoop)
    {
        int count;
        if (inSeparationLoop)
            count = CompressVerts(info, info.WSet);
        else
        {
            T6GjkCacheInfo? ci = d.CacheInfo;
            if (ci == null || (ci.Flags & 8) == 0)
                goto Fallback;
            count = ci.SupportCount;
            d.Cg1.GetSimplex(ci.SupportA, count, info.AVerts, info.AInds);
            d.Cg2.GetSimplex(ci.SupportB, count, info.BVerts, info.BInds);
            for (int i = 0; i < count; ++i)
                info.BVerts[i] = TransformB(info.Cg2ToCg1, info.BVerts[i]);
        }
        if (count != 0)
        {
            info.WSet = SeedSimplex(info, count);
            info.SupportDir = CompV(info, info.WSet);
            info.LastWSet = info.WSet;
            return 1;
        }
    Fallback:
        info.SupportDir = initialSupportDir;
        info.LastWSet = 0;
        info.WSet = 0;
        return 0;
    }

    // ===== 0090a5a0: phys_gjk_info::get_initial_support_dir =====
    static Vector3 GetInitialSupportDir(T6GjkInfo info, T6GjkInput d)
    {
        if (d.CacheInfo != null && (d.CacheInfo.Flags & 4) != 0)
            return d.Cg1ToWorld.InvMultiply(d.CacheInfo.SupportDir);
        Vector3 c2 = info.Cg2ToCg1.Multiply(d.Cg2.Center);
        Vector3 t = new(c2.X + info.Cg2ToCg1.W.X, c2.Y + info.Cg2ToCg1.W.Y, c2.Z + info.Cg2ToCg1.W.Z);
        Vector3 c1 = d.Cg1.Center;
        Vector3 o = new(c1.X - t.X, c1.Y - t.Y, c1.Z - t.Z);
        float lengthSq = R(((double)o.X * o.X + (double)o.Y * o.Y) + (double)o.Z * o.Z);
        if (lengthSq < DirectionEpsilon || float.IsNaN(lengthSq))
            return Vector3.UnitX;
        return o;
    }

    // ===== 0090a870: phys_gjk_geom::support_only =====
    static Vector3 SupportOnly(T6GjkGeom geom, in T6PhysMat44 xform, Vector3 v)
    {
        Vector3 local = RowsDot(xform, v);
        Vector3 index = default;
        geom.Support(local, out Vector3 point, ref index);
        return TransformB(xform, point);
    }

    // ===== 00908d70: phys_gjk_info::gjk =====
    static T6GjkResult Gjk(T6GjkInfo info, T6GjkInput d, Vector3 initialSupportDir, bool inSeparationLoop)
    {
        info.LowerDistSq = InitialLowerDistSq;
        info.UpperDistSq = InitialUpperDistSq;
        info.GjkIter = InitGjk(info, d, initialSupportDir, inSeparationLoop);
        while (true)
        {
            Vector3 v = info.SupportDir;
            info.UpperDistSq = R(NormSq(v));
            if (info.GjkIter != 0 && info.GjkPenThreshSq > info.UpperDistSq)
                return T6GjkResult.Penetrating;
            int k = NewIndex(info.WSet);
            d.Cg1.Support(new(-v.X, -v.Y, -v.Z), out info.AVerts[k], ref info.AInds[k]);
            d.Cg2.Support(RowsDot(info.Cg2ToCg1, v), out Vector3 bLocal, ref info.BInds[k]);
            info.BVerts[k] = TransformB(info.Cg2ToCg1, bLocal);
            Vector3 a = info.AVerts[k], b = info.BVerts[k];
            Vector3 t = new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
            Vector3 w = new(t.X - info.GjkOrigin.X, t.Y - info.GjkOrigin.Y, t.Z - info.GjkOrigin.Z);
            float dot = R(((double)v.X * w.X + (double)v.Y * w.Y) + (double)v.Z * w.Z);
            if (dot > 0.0 && 0.0 < info.UpperDistSq)
            {
                float lower = R((double)R((double)dot * dot) / info.UpperDistSq);
                if (info.LowerDistSq < lower)
                {
                    info.LowerDistSq = lower;
                    if ((info.Flags & 1) != 0 && R((double)info.GjkSepThresh * info.GjkSepThresh) < lower)
                        return T6GjkResult.Separated;
                }
            }
            if (info.GjkIter != 0 && 0.0 < info.LowerDistSq)
            {
                float conv = R(1.0 - ConvThresh);
                conv = R((double)conv * conv);
                if (info.LowerDistSq > (double)conv * info.UpperDistSq)
                    return T6GjkResult.Valid;
                if (IsDuplicate(info, w))
                    return T6GjkResult.Valid;
            }
            info.WVerts[k] = w;
            info.WSet |= 1 << k;
            info.LastWSet = info.WSet;
            info.WSet = Backup1(info, k, false);
            if (info.WSet == 0xf)
                return T6GjkResult.Penetrating;
            info.SupportDir = CompV(info, info.WSet);
            if (++info.GjkIter >= 30)
                return T6GjkResult.Valid;
        }
    }

    static bool IsDuplicate(T6GjkInfo info, Vector3 w)
    {
        for (int i = 0; i < 4; ++i)
        {
            if ((info.LastWSet & (1 << i)) == 0)
                continue;
            Vector3 wi = info.WVerts[i];
            Vector3 delta = new(R((double)w.X - wi.X), R((double)w.Y - wi.Y), R((double)w.Z - wi.Z));
            if (R(NormSq(delta)) < DuplicateVertexEpsilon)
                return true;
        }
        return false;
    }

    // ===== 009091c0: phys_gjk_info::gjk_ray_cast (conservative-advancement continuous GJK) =====
    static T6GjkResult GjkRayCast(T6GjkInfo info, T6GjkInput d, Vector3 initialSupportDir, bool inSeparationLoop)
    {
        float start = d.StartTime;
        info.ContinuousCollisionLambda = start;
        float negStart = -start;
        Vector3 rel = info.Cg1RelativeTranslation;
        info.GjkOrigin = new(negStart * rel.X, rel.Y * negStart, negStart * rel.Z);
        info.LowerDistSq = InitialLowerDistSq;
        info.UpperDistSq = InitialUpperDistSq;
        int iter = InitGjk(info, d, initialSupportDir, inSeparationLoop);
        info.Flags &= unchecked((int)0xffffffda);
        info.GjkIter = iter;
        if (d.CacheInfo != null && (d.CacheInfo.Flags & 4) != 0)
            info.Flags |= 0x10;
        else
            info.Flags &= ~0x10;
        info.CcResetIter = 0;
        float minRadius = info.GeomRadiiSum < MinimumRadiusCompare ? MinimumRadius : info.GeomRadiiSum;
        while (true)
        {
            Vector3 v = info.SupportDir;
            info.UpperDistSq = R(NormSq(v));
            if (info.GjkIter != 0)
            {
                if ((info.Flags & 0x10) != 0 &&
                    R((double)info.GjkSepThresh * info.GjkSepThresh) > info.UpperDistSq)
                    info.Flags |= 1;
                if (info.GjkPenThreshSq > info.UpperDistSq)
                    return T6GjkResult.Penetrating;
            }
            int k = NewIndex(info.WSet);
            d.Cg1.Support(new(-v.X, -v.Y, -v.Z), out info.AVerts[k], ref info.AInds[k]);
            d.Cg2.Support(RowsDot(info.Cg2ToCg1, v), out Vector3 bLocal, ref info.BInds[k]);
            info.BVerts[k] = TransformB(info.Cg2ToCg1, bLocal);
            Vector3 a = info.AVerts[k], b = info.BVerts[k];
            Vector3 t = new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
            Vector3 w = new(t.X - info.GjkOrigin.X, t.Y - info.GjkOrigin.Y, t.Z - info.GjkOrigin.Z);
            float dot = R(((double)v.Y * w.Y + (double)w.X * v.X) + (double)v.Z * w.Z);
            Trace?.Invoke($"raycast iter {info.GjkIter} v {v} a {a} b {b} w {w} dot {dot} lower {info.LowerDistSq} lambda {info.ContinuousCollisionLambda}");
            if (dot > 0.0 && 0.0 < info.UpperDistSq)
            {
                info.Flags |= 0x20;
                float lower = R((double)R((double)dot * dot) / info.UpperDistSq);
                if (info.LowerDistSq < lower)
                {
                    info.LowerDistSq = lower;
                    if ((info.Flags & 1) != 0 && R((double)info.GjkSepThresh * info.GjkSepThresh) < lower)
                        return T6GjkResult.Separated;
                }
            }
            bool done = false;
            if (info.GjkIter != 0 && 0.0 < info.LowerDistSq)
            {
                float conv = R(1.0 - ConvThresh);
                conv = R((double)conv * conv);
                done = info.LowerDistSq > (double)conv * info.UpperDistSq || IsDuplicate(info, w);
            }
            if ((info.Flags & 4) == 0 && dot > 0.0)
            {
                float dotSq = R((double)dot * dot);
                float radiusSq = R((double)minRadius * minRadius);
                if ((double)radiusSq * info.UpperDistSq <= dotSq)
                {
                    float sqrtUpper = R(Math.Sqrt(info.UpperDistSq));
                    float velocityDot = R(((double)v.Y * rel.Y + (double)rel.X * v.X) + (double)v.Z * rel.Z);
                    float negVelocityDot = -velocityDot;
                    float excess = R((double)dot - (double)sqrtUpper * minRadius);
                    if (negVelocityDot > 0.0 || float.IsNaN(negVelocityDot))
                    {
                        if (excess >= 0.0)
                        {
                            float originDot = R(((double)v.Y * info.GjkOrigin.Y + (double)info.GjkOrigin.X * v.X) +
                                (double)v.Z * info.GjkOrigin.Z);
                            float lambda = R(((double)originDot + excess) / negVelocityDot);
                            if ((double)info.ContinuousCollisionLambda + LambdaEpsilon < lambda)
                            {
                                if (d.EndTime < lambda)
                                {
                                    float remaining = R(originDot + ((double)excess - (double)negVelocityDot * d.EndTime));
                                    float limit = R((double)info.GjkSepThresh * sqrtUpper);
                                    if (limit < remaining)
                                        return T6GjkResult.Separated;
                                    lambda = d.EndTime;
                                    info.Flags |= 5;
                                }
                                if ((double)lambda - info.ContinuousCollisionLambda <= LambdaEpsilon)
                                    info.Flags |= 5;
                                info.ContinuousCollisionLambda = lambda;
                                float negLambda = -lambda;
                                info.GjkOrigin = new(negLambda * rel.X, rel.Y * negLambda, negLambda * rel.Z);
                                ++info.CcResetIter;
                                info.LowerDistSq = InitialLowerDistSq;
                                info.UpperDistSq = InitialUpperDistSq;
                                if (info.CcResetIter > 1)
                                    info.Flags |= 0x10;
                                if (info.CcResetIter >= MaxCcResetIters)
                                    info.Flags |= 5;
                                if (info.WSet == 0)
                                    info.WSet = 1 << k;
                                InitGjk(info, d, info.SupportDir, true);
                                ++info.GjkIter;
                                continue;
                            }
                        }
                    }
                    else if (0.0 < excess)
                    {
                        if (R((double)info.GjkSepThresh * info.GjkSepThresh) < info.LowerDistSq)
                            return T6GjkResult.Separated;
                        info.Flags |= 5;
                    }
                }
            }
            if (done)
                return T6GjkResult.Valid;
            info.WVerts[k] = w;
            info.WSet |= 1 << k;
            info.LastWSet = info.WSet;
            info.WSet = Backup1(info, k, false);
            if (info.WSet == 0xf)
            {
                if ((info.Flags & 8) != 0 && !(info.ContinuousCollisionLambda == 0f))
                    info.Flags |= 0x40;
                return T6GjkResult.Penetrating;
            }
            info.SupportDir = CompV(info, info.WSet);
            if (++info.GjkIter > 0x1d)
            {
                info.Flags |= 0x40;
                return 0.0 < info.LowerDistSq ? T6GjkResult.Valid : T6GjkResult.Penetrating;
            }
        }
    }

    // ===== 00909a10: phys_gjk_info::collide =====
    static T6GjkResult Collide(T6GjkInfo info, T6GjkInput d)
    {
        info.GjkOrigin = Vector3.Zero;
        info.Flags |= 1;
        Vector3 initial = GetInitialSupportDir(info, d);
        T6GjkResult result = (info.Flags & 8) == 0
            ? Gjk(info, d, initial, false)
            : GjkRayCast(info, d, initial, false);
        if (result != T6GjkResult.Penetrating)
            return result;
        if ((info.Flags & 2) != 0)
            return T6GjkResult.Penetrating;
        info.ContinuousCollisionLambda = 0f;
        Vector3 direction = d.CacheInfo != null && (d.CacheInfo.Flags & 4) != 0
            ? initial : CompSepDir(d, info);
        float directionSq = R(NormSq(direction));
        if (DirectionEpsilon > directionSq)
        {
            float initialSq = R(((double)initial.Y * initial.Y + (double)initial.X * initial.X) + (double)initial.Z * initial.Z);
            if (initialSq < DirectionEpsilon)
                return T6GjkResult.Invalid;
            direction = initial;
        }
        info.Flags &= ~1;
        Trace?.Invoke("separation-loop");
        int iteration = 0;
        do
        {
            ++iteration;
            Vector3 aIndex = default;
            d.Cg1.Support(new(-direction.X, -direction.Y, -direction.Z), out Vector3 a, ref aIndex);
            Vector3 b = SupportOnly(d.Cg2, info.Cg2ToCg1, direction);
            Vector3 w = new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
            float lengthSq = R(NormSq(direction));
            float length = R(Math.Sqrt(lengthSq));
            double reach = SeparationDistance / length;
            float wDot = R(((double)w.Y * direction.Y + (double)w.X * direction.X) + (double)w.Z * direction.Z);
            float scale = R(-(reach - (double)wDot / lengthSq));
            info.GjkOrigin = new(direction.X * scale, direction.Y * scale, direction.Z * scale);
            result = Gjk(info, d, direction, iteration > 1);
            if (result == T6GjkResult.Penetrating)
            {
                if (iteration != 1 || d.CacheInfo == null || (d.CacheInfo.Flags & 8) == 0)
                    return T6GjkResult.Invalid;
                d.CacheInfo.Flags &= ~8u;
                if (Gjk(info, d, direction, false) == T6GjkResult.Penetrating)
                    return T6GjkResult.Invalid;
            }
            direction = CompV(info, info.WSet);
            float conv = R(1.0 - SepConvThresh);
            conv = R((double)conv * conv);
            if ((double)conv * info.LowerDistSq < SeparationConvergence)
                break;
        } while (iteration < 10);
        return T6GjkResult.Penetrating;
    }

    // ===== 00912cf0: gjk_sep_dir::comp_sep_dir =====
    // m_list_support_dir (0x00ba0720) and m_list_triangle (0x00a4c6f8).
    static readonly Vector3[] SeparationDirections =
    [
        new(-0.5153040289878845f, 0.44512298703193665f, -0.7323439717292786f),
        new(-0.2226009964942932f, 0.27597901225090027f, 0.9350320100784302f),
        new(0.49760299921035767f, 0.6655529737472534f, -0.5562639832496643f),
        new(0.5153020024299622f, -0.4451240003108978f, 0.7323439717292786f),
        new(-0.9604139924049377f, 0.20435300469398499f, 0.18932700157165527f),
        new(-0.6785020232200623f, -0.5610160231590271f, -0.4742310047149658f),
        new(0.9604139924049377f, -0.20435300469398499f, -0.18932700157165527f),
        new(-0.49760401248931885f, -0.6655529737472534f, 0.5562639832496643f),
        new(0.2226009964942932f, -0.2759769856929779f, -0.9350320100784302f),
        new(0.6785039901733398f, 0.5610150098800659f, 0.4742310047149658f),
        new(-0.23353999853134155f, 0.962414026260376f, 0.1386280059814453f),
        new(0.23353999853134155f, -0.962414026260376f, -0.1386280059814453f),
    ];
    static readonly int[] SeparationTriangles =
    [
        10, 1, 4, 8, 11, 6, 0, 10, 4, 2, 8, 6, 0, 2, 10, 2, 0, 8, 9, 1, 10, 9, 2, 6, 2, 9, 10, 1, 7, 4,
        5, 11, 8, 0, 5, 8, 5, 7, 11, 5, 0, 4, 7, 5, 4, 7, 3, 11, 11, 3, 6, 3, 9, 6, 9, 3, 1, 3, 7, 1,
    ];
    // 0x00a4c550 (binary64 0x3fb5555560000000).
    const double InverseDirectionCount = 0.0833333358168602;

    static Vector3 CompSepDir(T6GjkInput d, T6GjkInfo info)
    {
        Trace?.Invoke("sepdir");
        Span<Vector3> verts = stackalloc Vector3[12];
        float ax = 0, ay = 0, az = 0, bx = 0, by = 0, bz = 0, mx = 0, my = 0, mz = 0;
        ref readonly T6PhysMat44 m = ref info.Cg2ToCg1;
        for (int i = 0; i < 12; ++i)
        {
            Vector3 dir = SeparationDirections[i];
            Vector3 aIndex = default;
            d.Cg1.Support(dir, out Vector3 a, ref aIndex);
            float ndx = -dir.X, ndy = -dir.Y, ndz = -dir.Z;
            Vector3 bDir = new(
                R(((double)ndy * m.X.Y + (double)ndx * m.X.X) + (double)ndz * m.X.Z),
                R(((double)ndy * m.Y.Y + (double)m.Y.X * ndx) + (double)m.Y.Z * ndz),
                R(((double)ndy * m.Z.Y + (double)ndx * m.Z.X) + (double)ndz * m.Z.Z));
            Vector3 bIndex = default;
            d.Cg2.Support(bDir, out Vector3 bLocal, ref bIndex);
            Vector3 b = TransformB(m, bLocal);
            verts[i] = new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
            ax = a.X + ax; ay = a.Y + ay; az = a.Z + az;
            bx = b.X + bx; by = b.Y + by; bz = b.Z + bz;
            mx = verts[i].X + mx; my = verts[i].Y + my; mz = mz + verts[i].Z;
        }
        ax = R(ax * InverseDirectionCount); ay = R(ay * InverseDirectionCount); az = R(az * InverseDirectionCount);
        bx = R(bx * InverseDirectionCount); by = R(by * InverseDirectionCount); bz = R(bz * InverseDirectionCount);
        mx = R(mx * InverseDirectionCount); my = R(my * InverseDirectionCount); mz = R(mz * InverseDirectionCount);
        Vector3 best = default;
        bool haveBest = false;
        float bestScore = 0f;
        for (int i = 0; i < 20; ++i)
        {
            Vector3 v0 = verts[SeparationTriangles[i * 3]];
            Vector3 v1 = verts[SeparationTriangles[i * 3 + 1]];
            Vector3 v2 = verts[SeparationTriangles[i * 3 + 2]];
            Vector3 p = new(v2.X - v0.X, v2.Y - v0.Y, v2.Z - v0.Z);
            Vector3 q = new(v1.X - v0.X, v1.Y - v0.Y, v1.Z - v0.Z);
            float nx = R((double)q.Y * p.Z - (double)q.Z * p.Y);
            float ny = R((double)q.Z * p.X - (double)p.Z * q.X);
            float nz = R((double)p.Y * q.X - (double)q.Y * p.X);
            Vector3 fromCenter = new(v0.X - mx, v0.Y - my, v0.Z - mz);
            float side = R(((double)fromCenter.X * nx + (double)fromCenter.Y * ny) + (double)fromCenter.Z * nz);
            if (side < 0.0)
            {
                nx = -nx;
                ny = -ny;
                nz = -nz;
            }
            Vector3 normal = new(nx, ny, nz);
            float normalSq = R(NormSq(normal));
            if (normalSq < DirectionEpsilon || float.IsNaN(normalSq))
                continue;
            float dotp = R(((double)-v0.X * nx + (double)ny * -v0.Y) + (double)nz * -v0.Z);
            float score = R((double)R((double)dotp * dotp) / normalSq);
            if (dotp < 0.0)
                score = -score;
            if (!haveBest || bestScore < score)
            {
                bestScore = score;
                best = normal;
                haveBest = true;
            }
        }
        if (haveBest)
            return new(-best.X, -best.Y, -best.Z);
        Vector3 o = new(ax - bx, ay - by, az - bz);
        float oSq = R(((double)o.X * o.X + (double)o.Y * o.Y) + (double)o.Z * o.Z);
        if (!(oSq >= DirectionEpsilon))
            return Vector3.UnitX;
        return o;
    }

    // ===== 00909d50: phys_gjk_info::phys_collide_do_gjk_collide =====
    internal static bool DoGjkCollide(T6GjkInfo info, T6GjkInput d)
    {
        info.Flags = 0;
        info.Cg2ToCg1 = T6PhysMat44.FullInvMultiply(d.Cg1ToWorld, d.Cg2ToWorld);
        if (d.ContinuousCollision)
        {
            Vector3 rel = new(d.Cg1Translation.X - d.Cg2Translation.X, d.Cg1Translation.Y - d.Cg2Translation.Y,
                d.Cg1Translation.Z - d.Cg2Translation.Z);
            ref readonly T6PhysMat44 m = ref d.Cg1ToWorld;
            info.Cg1RelativeTranslation = new(
                R(((double)m.X.Y * rel.Y + (double)m.X.X * rel.X) + (double)m.X.Z * rel.Z),
                R(((double)m.Y.Y * rel.Y + (double)m.Y.X * rel.X) + (double)m.Y.Z * rel.Z),
                R(((double)m.Z.Y * rel.Y + (double)m.Z.X * rel.X) + (double)rel.Z * m.Z.Z));
            info.Flags |= 8;
        }
        float radii = d.Cg2Radius + d.Cg1Radius;
        info.GeomRadiiSum = radii;
        float sepThresh = radii + d.SepThresh;
        info.GjkSepThresh = sepThresh;
        if (d.IntersectionTestOnly)
        {
            info.Flags |= 2;
            info.GjkPenThreshSq = R((double)sepThresh * sepThresh);
        }
        else
            info.GjkPenThreshSq = PenetrationThresholdSq;
        T6GjkResult result = Collide(info, d);
        if (result == T6GjkResult.Invalid)
        {
            ClearCacheSimplex(d);
            return false;
        }
        if (result == T6GjkResult.Separated)
        {
            CacheUpdateSeparated(info, d);
            return false;
        }
        if ((info.Flags & 2) != 0)
        {
            if (info.WSet == 0xf)
            {
                ClearCacheSimplex(d);
                return true;
            }
            if (result == T6GjkResult.Valid)
            {
                info.SupportDir = CompV(info, info.WSet);
                CacheUpdateSeparated(info, d);
                return true;
            }
            if (d.CacheInfo != null)
            {
                d.CacheInfo.Flags |= 1;
                d.CacheInfo.Flags &= ~8u;
            }
            return true;
        }
        if (info.WSet == 0xf)
        {
            ClearCacheSimplex(d);
            return false;
        }
        CompClosestPoints(info, info.WSet, out info.P1, out info.P2);
        info.N = CompV(info, info.WSet);
        float inverse = R(1.0 / Math.Sqrt(NormSq(info.N)));
        info.N = new(info.N.X * inverse, info.N.Y * inverse, inverse * info.N.Z);
        float r1 = d.Cg1Radius;
        info.P1 = new(info.P1.X - info.N.X * r1, info.P1.Y - info.N.Y * r1, info.P1.Z - r1 * info.N.Z);
        float r2 = d.Cg2Radius;
        info.P2 = new(info.P2.X + info.N.X * r2, info.P2.Y + info.N.Y * r2, info.P2.Z + r2 * info.N.Z);
        CacheUpdateColliding(info, d);
        return true;
    }

    static void ClearCacheSimplex(T6GjkInput d)
    {
        if (d.CacheInfo == null)
            return;
        d.CacheInfo.Flags |= 1;
        d.CacheInfo.Flags &= ~4u;
        d.CacheInfo.Flags &= ~8u;
    }

    // ===== 0090a7f0: phys_gjk_info::gjk_cache_update_separated =====
    static void CacheUpdateSeparated(T6GjkInfo info, T6GjkInput d)
    {
        T6GjkCacheInfo? ci = d.CacheInfo;
        if (ci == null)
            return;
        ci.Flags |= 1;
        Vector3 world = d.Cg1ToWorld.Multiply(info.SupportDir);
        ci.Flags |= 4;
        ci.SupportDir = world;
        ci.Flags &= ~8u;
    }

    // ===== 0090a6d0: phys_gjk_info::gjk_cache_update_colliding =====
    static void CacheUpdateColliding(T6GjkInfo info, T6GjkInput d)
    {
        T6GjkCacheInfo? ci = d.CacheInfo;
        if (ci == null)
            return;
        ci.Flags |= 1;
        Vector3 world = d.Cg1ToWorld.Multiply(info.N);
        ci.Flags |= 4;
        ci.SupportDir = world;
        int wSet = info.WSet;
        ci.Flags |= 8;
        // phys_gjk_geom::set_simplex (0x00737dd0), shared by every geom here: the set's indices, compacted.
        SetSimplex(info.AInds, wSet, ci.SupportA);
        SetSimplex(info.BInds, wSet, ci.SupportB);
        ci.SupportCount = BitCount[wSet];
    }

    static readonly int[] BitCount = [0, 1, 1, 2, 1, 2, 2, 3, 1, 2, 2, 3, 2, 3, 3, 4];

    static void SetSimplex(Vector3[] indices, int wSet, Vector3[] cached)
    {
        int n = 0;
        for (int i = 0; i < 4; ++i)
            if ((wSet & (1 << i)) != 0)
                cached[n++] = indices[i];
    }
}
