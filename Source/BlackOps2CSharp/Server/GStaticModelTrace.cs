using System.Numerics;
using T6.Content.Loader;

namespace T6.Game;

// ============================================================================
// The static model collision of a locational trace (the point trace of G_LocationalTrace through the level's static models):
//
//   StaticModelTrace      t6mp 00623280   the segment into the model's space (origin, inverse scaled axis), the xmodel trace, the hit normal back
//                                         out and normalised; the hit is a world entity hit (hitType 1, hitId 0x3fe).
//   XModelCollisionTrace  t6mp 006678f0   the segment against the xmodel's collision surfaces: each surface passing the contents mask and the
//                                         extents test is walked triangle by triangle (plane in front of the start and behind the end, the hit
//                                         point inside the two barycentric edge planes) keeping the nearest hit. Returns the hit surface's bone
//                                         index (-1: no hit).
//
// The triangle arithmetic is the instruction order of 006678f0 (SSE float); the 0.125 pull-back keeps the hit just in front of the plane.
// Replayed against t6mp.exe by Tests/WeaponOracle/staticmodel_oracle.py (`BlackOps2CSharpTests projectile-oracle`).
// ============================================================================

/// <summary>The trace_t members the xmodel / static model trace reads and writes.</summary>
internal sealed class StaticModelTraceState
{
    public float Fraction = 1.0f;
    public Vector3 Normal;
    public uint Sflags, Cflags;
    public int HitType;
    public int HitId;
    public bool AllSolid, StartSolid;
    public uint HitModel;
}

internal sealed partial class T6ServerGame
{
    // ===== t6mp 006678f0: XModelCollisionTrace(xmodel, trace, start, end, contents) =====
    internal static int XModelCollisionTrace(XMemory z, uint xmodel, StaticModelTraceState tr, ReadOnlySpan<float> start, ReadOnlySpan<float> end, uint contents)
    {
        if (z.I16(xmodel + (uint)L.XModel.collLod) < 0)
            return -1;                                                                          // 00667913..0066791c
        Span<float> delta = stackalloc float[3], inv = stackalloc float[3];
        for (int i = 0; i < 3; ++i)
        {
            float d = start[i] - end[i];
            inv[i] = d != 0.0f ? 1.0f / d : 0.0f;                                               // 005772f0
            delta[i] = end[i] - start[i];                                                       // 0066797e..006679b1
        }
        int result = -1;                                                                        // 0066796b
        uint surfaces = z.U32(xmodel + (uint)L.XModel.collSurfs);
        uint count = z.U32(xmodel + (uint)L.XModel.numCollSurfs);
        for (uint s = 0; s < count; ++s)
        {
            uint surf = surfaces + s * (uint)L.XModelCollSurf_s.Size;
            if ((z.U32(surf + (uint)L.XModelCollSurf_s.contents) & contents) == 0)
                continue;                                                                       // 006679dd
            Span<float> mins = [z.F32(surf + 8), z.F32(surf + 12), z.F32(surf + 16)];
            Span<float> maxs = [z.F32(surf + 20), z.F32(surf + 24), z.F32(surf + 28)];
            if (!IntersectExtentsAabb(start, end, inv, mins, maxs, tr.Fraction))
                continue;                                                                       // 006679fe 0046a440
            int numTris = z.I32(surf + (uint)L.XModelCollSurf_s.numCollTris);
            if (numTris <= 0)
                continue;                                                                       // 00667a10
            uint tris = z.U32(surf);
            for (int t = 0; t < numTris; ++t)
            {
                uint tri = tris + (uint)t * (uint)L.XModelCollTri_s.Size;
                float nx = z.F32(tri), ny = z.F32(tri + 4), nz = z.F32(tri + 8), pd = z.F32(tri + 12);
                float distEnd = nx * end[0] + ny * end[1];
                distEnd += nz * end[2];
                distEnd -= pd;                                                                  // 00667a39..00667a5c
                if (distEnd >= 0.0f)
                    continue;                                                                   // 00667a63
                float distStart = ny * start[1] + nx * start[0];
                distStart += nz * start[2];
                distStart -= pd;                                                                // 00667a69..00667a87
                if (0.0f >= distStart)
                    continue;                                                                   // 00667a8e
                float span = distStart - distEnd;                                               // 00667aa2
                float fraction = (distStart - 0.125f) / span;                                   // 00667a9a..00667aa6
                if (!(fraction >= 0.0f))
                    fraction = 0.0f;                                                            // 00667aaa..00667aaf
                if (fraction >= tr.Fraction)
                    continue;                                                                   // 00667ab2
                float t0 = distStart / span;                                                    // 00667acd
                float px = delta[0] * t0 + start[0];                                            // 00667ad7
                float py = delta[1] * t0 + start[1];                                            // 00667ae5
                float pz = delta[2] * t0 + start[2];                                            // 00667aeb..00667b05
                float e1 = z.F32(tri + 0x14) * py + z.F32(tri + 0x10) * px;                     // 00667af4..00667afc
                e1 += z.F32(tri + 0x18) * pz;                                                   // 00667b11..00667b15
                e1 -= z.F32(tri + 0x1c);                                                        // 00667b19
                if (-0.001f > e1)
                    continue;                                                                   // 00667b1e
                if (e1 > 1.001f)
                    continue;                                                                   // 00667b23
                float e2 = px * z.F32(tri + 0x20) + z.F32(tri + 0x24) * py;                     // 00667b2c..00667b3a
                e2 += z.F32(tri + 0x28) * pz;                                                   // 00667b3e..00667b47
                e2 -= z.F32(tri + 0x2c);                                                        // 00667b4b
                if (-0.001f > e2)
                    continue;                                                                   // 00667b50
                if (e2 + e1 > 1.001f)
                    continue;                                                                   // 00667b55..00667b60
                result = z.I32(surf + (uint)L.XModelCollSurf_s.boneIdx);                        // 00667b62
                tr.AllSolid = false;                                                            // 00667b65
                tr.StartSolid = false;
                tr.Fraction = fraction;                                                         // 00667b6b
                tr.Sflags = z.U32(surf + (uint)L.XModelCollSurf_s.surfFlags);                   // 00667b74..00667b77
                tr.Cflags = z.U32(surf + (uint)L.XModelCollSurf_s.contents);                    // 00667b7a..00667b7d
                tr.Normal = new Vector3(nx, ny, nz);                                            // 00667b80..00667b90
            }
        }
        return result;
    }

    // ===== t6mp 00623280: StaticModelTrace(model, trace, start, end, contents) =====
    // The segment relative to the model's origin turned by the transpose of its inverse scaled axis, traced against its xmodel; a hit gives the
    // normal turned back by the axis (not the transpose), normalised, and marks the world as the entity hit.
    internal void StaticModelTrace(uint model, StaticModelTraceState tr, ReadOnlySpan<float> start, ReadOnlySpan<float> end, uint contents) =>
        StaticModelTrace(Database.Memory, model, tr, start, end, contents);

    // CM_TraceStaticModelComplete (client 00504bb0, server 00656290): a fresh
    // trace and the XModelTraceLine return index decide visibility. This is not
    // the physics collmap or the movement trace's fraction-only convention.
    internal static bool StaticModelSightComplete(XMemory z, uint model, ReadOnlySpan<float> start,
        ReadOnlySpan<float> end, uint contents)
    {
        Span<float> localStart = stackalloc float[3], localEnd = stackalloc float[3];
        float sx = start[0] - z.F32(model + L.cStaticModel_s.origin);
        float sy = start[1] - z.F32(model + L.cStaticModel_s.origin + 4);
        float sz = start[2] - z.F32(model + L.cStaticModel_s.origin + 8);
        float ex = end[0] - z.F32(model + L.cStaticModel_s.origin);
        float ey = end[1] - z.F32(model + L.cStaticModel_s.origin + 4);
        float ez = end[2] - z.F32(model + L.cStaticModel_s.origin + 8);
        for (uint i = 0; i < 3; ++i)
        {
            uint axis = model + L.cStaticModel_s.invScaledAxis + i * 4;
            localStart[(int)i] = (z.F32(axis + 12) * sy + z.F32(axis) * sx) + z.F32(axis + 24) * sz;
            localEnd[(int)i] = (z.F32(axis + 12) * ey + z.F32(axis) * ex) + z.F32(axis + 24) * ez;
        }
        return XModelCollisionTrace(z, z.U32(model + L.cStaticModel_s.xmodel), new StaticModelTraceState(),
            localStart, localEnd, contents) < 0;
    }

    internal static void StaticModelTrace(XMemory z, uint model, StaticModelTraceState tr, ReadOnlySpan<float> start, ReadOnlySpan<float> end, uint contents)
    {
        float ox = z.F32(model + 12), oy = z.F32(model + 16), oz = z.F32(model + 20);
        Span<float> m = stackalloc float[9];
        for (int i = 0; i < 9; ++i)
            m[i] = z.F32(model + (uint)L.cStaticModel_s.invScaledAxis + (uint)i * 4);
        float sx = start[0] - ox, sy = start[1] - oy, sz = start[2] - oz;                       // 006232a4..006232a9
        float ex = end[0] - ox, ey = end[1] - oy, ez = end[2] - oz;                             // 0062335c..0062337b
        Span<float> localStart = stackalloc float[3];
        localStart[0] = (m[3] * sy + m[0] * sx) + m[6] * sz;                                    // 006232bd..006232de
        localStart[1] = (m[4] * sy + m[1] * sx) + m[7] * sz;                                    // 006232e2..00623317
        localStart[2] = (m[5] * sy + m[2] * sx) + m[8] * sz;                                    // 00623333..00623373
        Span<float> localEnd = stackalloc float[3];
        localEnd[0] = (m[3] * ey + m[0] * ex) + m[6] * ez;                                      // 0062336f..00623396
        localEnd[1] = (m[4] * ey + m[1] * ex) + m[7] * ez;                                      // 006233a6..006233bc
        localEnd[2] = (m[5] * ey + m[2] * ex) + m[8] * ez;                                      // 006233c6..006233dc
        uint xmodel = z.U32(model + (uint)L.cStaticModel_s.xmodel);
        int bone = XModelCollisionTrace(z, xmodel, tr, localStart, localEnd, contents);        // 00623406 006678f0
        if (bone < 0)
            return;                                                                             // 0062340e
        tr.HitModel = model;                                                                    // 00623416
        tr.HitType = T6TraceHitType.Entity;                                                     // 00623419
        tr.HitId = 0x3fe;                                                                       // 00623425
        float nx = tr.Normal.X, ny = tr.Normal.Y, nz = tr.Normal.Z;
        float wx = (nx * m[0] + m[1] * ny) + nz * m[2];                                         // 00623437..00623461
        float wz = (nx * m[6] + ny * m[7]) + nz * m[8];                                         // 00623465..00623487
        float wy = (nx * m[3] + ny * m[4]) + nz * m[5];                                         // 00623468..0062348b
        float length = MathF.Sqrt((wy * wy + wx * wx) + wz * wz);                               // 0062348f..006234ac
        float inverse = 1.0f / T6GrenadeMath.LengthOrOne(length);                               // 006234b0..006234ce
        tr.Normal = new Vector3(wx * inverse, wy * inverse, wz * inverse);                      // 006234d2..006234e7
    }
}
