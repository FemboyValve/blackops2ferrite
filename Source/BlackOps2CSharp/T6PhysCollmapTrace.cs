using System.Numerics;
using T6.Content.Loader;

namespace T6.Game;

/// <summary>
/// Retail client collision against an XModel's physics collision map (the PhysGeomList of XModel.collmaps[0]), the model handle
/// 0x4000 branches of CM_Trace (t6mp 00556490): a moving trace calls CM_TraceThroughPhysCollmap (008852d0), a stationary one
/// CM_TestInPhysCollmap (00885170). Both walk the geom list's brushes (PhysGeomInfo.brush, a BrushWrapper) as they are, with no
/// use of the geom's orientation / offset: the brush trace is CM_TraceCapsuleThroughBrush (00884870).
/// Everything is read from zone memory at the PhysGeomList / PhysGeomInfo / BrushWrapper / cbrushside_t / cplane_s layouts.
/// Replayed bit for bit against the image by Tests/WeaponOracle/physcollmap_oracle.py (`physcollmap-oracle`).
/// </summary>
internal static class T6PhysCollmapTrace
{
    const float Epsilon = 0.125f;                                                               // 00bdd87c

    /// <summary>The traceWork_t members the three routines read: extents start +0x80 / end +0x90 / 1 / (start - end) +0xa0, the per-axis
    /// radius +0x70 (radius, radius, radius + offsetZ), radius +0xc0, offsetZ +0xc4, contents +0xb8 and the bounds +0x50 / +0x60.</summary>
    internal sealed class Work
    {
        public readonly float[] Start = new float[3], End = new float[3], Inv = new float[3], Rad3 = new float[3];
        public readonly float[] Lo = new float[3], Hi = new float[3];
        public readonly float Radius, OffsetZ;
        public readonly uint Contents;

        public Work(ReadOnlySpan<float> start, ReadOnlySpan<float> end, float radius, float offsetZ, uint contents)
        {
            Radius = radius;
            OffsetZ = offsetZ;
            Contents = contents;
            for (int i = 0; i < 3; ++i)
            {
                Start[i] = start[i];
                End[i] = end[i];
                float delta = start[i] - end[i];
                Inv[i] = delta == 0.0f ? 0.0f : 1.0f / delta;                                   // 005772f0
            }
            Rad3[0] = radius;
            Rad3[1] = radius;
            Rad3[2] = offsetZ + radius;                                                         // 005567e8..
            Lo[0] = start[0] - radius;
            Hi[0] = start[0] + radius;
            Lo[1] = start[1] - radius;
            Hi[1] = start[1] + radius;
            float lowZ = start[2] - offsetZ;
            Lo[2] = lowZ - radius;
            float highZ = start[2] + offsetZ;
            Hi[2] = highZ + radius;
        }
    }

    // ===== t6mp 008852d0: CM_TraceThroughPhysCollmap(tw, trace) =====
    // Nothing when the trace is already at fraction 0; every brush whose contents meet the trace's, stopping at a fraction-0 hit.
    internal static void Trace(XMemory m, Work tw, uint geomList, T6EntityCapsuleTrace.State trace)
    {
        if (trace.Fraction == 0.0f)
            return;                                                                             // 008852d9..008852e9
        uint count = m.U32(geomList + (uint)L.PhysGeomList.count);
        uint geoms = m.U32(geomList + (uint)L.PhysGeomList.geoms);
        for (uint i = 0; i < count; ++i)
        {
            uint brush = m.U32(geoms + i * (uint)L.PhysGeomInfo.Size + (uint)L.PhysGeomInfo.brush);
            if (brush == 0 || (m.U32(brush + (uint)L.BrushWrapper.contents) & tw.Contents) == 0)
                continue;
            TraceBrush(m, tw, brush, trace);                                                    // 0088531c 00884870
            if (trace.Fraction == 0.0f)
                break;                                                                          // 00885325..00885338
        }
    }

    // ===== t6mp 00884870: CM_TraceCapsuleThroughBrush(tw, brush, trace) =====
    // The six axial slabs (brush bounds, their planes' surface / contents flags from the brush's axial arrays) then its other sides.
    // A start inside every plane is a start-solid (all-solid when it never leaves them); otherwise the entry plane's normal and
    // surface flags are the hit.
    static void TraceBrush(XMemory m, Work tw, uint brush, T6EntityCapsuleTrace.State trace)
    {
        float enter = 0.0f;
        float leave = trace.Fraction;
        bool allSolid = true;
        bool hasLead = false;
        Vector3 leadNormal = default;
        uint leadSurface = 0;

        for (int side = 0; side < 2; ++side)
        {
            float sign = side == 0 ? -1.0f : 1.0f;                                              // 00c26a30 / 00c6bca8
            uint bounds = brush + (uint)(side == 0 ? L.BrushWrapper.mins : L.BrushWrapper.maxs);
            for (int axis = 0; axis < 3; ++axis)
            {
                float bound = m.F32(bounds + (uint)axis * 4);
                float rad = tw.Rad3[axis];
                float s0 = tw.Start[axis] - bound;
                s0 *= sign;
                float d0 = s0 - rad;
                float s1 = tw.End[axis] - bound;
                s1 *= sign;
                float d1 = s1 - rad;
                if (d0 <= 0.0f)
                {
                    if (d1 <= 0.0f)
                        continue;                                                               // 008849b2 jbe 008849e7
                    float fraction = tw.Inv[axis] * d0;
                    fraction *= sign;
                    if (enter >= fraction)
                        return;                                                                 // 008849c7
                    allSolid = false;
                    float below = fraction - leave;
                    if (below < 0.0f)
                        leave = fraction;                                                       // 008849d7..008849e1
                    continue;
                }
                float limit = Epsilon - d0 >= 0.0f ? d0 : Epsilon;                              // 0088490b..0088491f
                if (d1 >= limit)
                    return;                                                                     // 00884922
                float entry = d0 - Epsilon;
                entry *= tw.Inv[axis];
                entry *= sign;
                if (entry >= leave)
                    return;                                                                     // 00884935
                if (d1 > 0.0f)
                    allSolid = false;                                                           // 0088493e
                if (entry > enter)
                    enter = entry;                                                              // 00884948..00884956
                else if (hasLead)
                    continue;                                                                   // 00884958
                int plane = side * 3 + axis;
                leadNormal = Vector3.Zero;                                                      // 00884995..008849a1
                if (axis == 0) leadNormal.X = sign;
                else if (axis == 1) leadNormal.Y = sign;
                else leadNormal.Z = sign;
                leadSurface = m.U32(brush + (uint)L.BrushWrapper.axial_sflags + (uint)plane * 4);
                hasLead = true;
            }
        }

        uint numSides = m.U32(brush + (uint)L.BrushWrapper.numsides);
        uint sides = m.U32(brush + (uint)L.BrushWrapper.sides);
        for (; numSides != 0; --numSides, sides += (uint)L.cbrushside_t.Size)
        {
            uint plane = m.U32(sides + (uint)L.cbrushside_t.plane);
            float nx = m.F32(plane + (uint)L.cplane_s.normal);
            float ny = m.F32(plane + (uint)L.cplane_s.normal + 4);
            float nz = m.F32(plane + (uint)L.cplane_s.normal + 8);
            float dist = m.F32(plane + (uint)L.cplane_s.dist);
            float reach = tw.OffsetZ * nz;
            reach = MathF.Abs(reach);
            float planeDist = dist + tw.Radius;
            float distance = reach + planeDist;                                                 // 00884a90..00884ad0
            float a0 = nx * tw.Start[0];
            float a1 = ny * tw.Start[1];
            float a2 = nz * tw.Start[2];
            float d0 = (a0 + a1) + a2;
            d0 -= distance;
            float b0 = tw.End[0] * nx;
            float b1 = tw.End[1] * ny;
            float b2 = tw.End[2] * nz;
            float d1 = (b0 + b1) + b2;
            d1 -= distance;
            if (d0 > 0.0f)
            {
                float limit = Epsilon - d0 >= 0.0f ? d0 : Epsilon;                              // 00884b12..00884b29
                if (d1 >= limit)
                    return;                                                                     // 00884b31
                if (d1 > 0.0f)
                    allSolid = false;                                                           // 00884b37
                float denominator = d0 - d1;
                float numerator = d0 - Epsilon;
                float scaled = denominator * enter;
                if (numerator <= scaled)
                {
                    if (!hasLead)
                    {
                        leadNormal = new Vector3(nx, ny, nz);                                   // 00884b77
                        leadSurface = m.U32(sides + (uint)L.cbrushside_t.sflags);
                        hasLead = true;
                    }
                }
                else
                {
                    enter = numerator / denominator;                                            // 00884b5b
                    if (enter >= leave)
                        return;                                                                 // 00884b62..00884b6d
                    leadNormal = new Vector3(nx, ny, nz);
                    leadSurface = m.U32(sides + (uint)L.cbrushside_t.sflags);
                    hasLead = true;
                }
            }
            else if (d1 > 0.0f)
            {
                float denominator = d0 - d1;                                                    // 00884b8a
                float scaled = denominator * leave;
                if (d0 > scaled)
                {
                    leave = d0 / denominator;                                                   // 00884b9f
                    if (enter >= leave)
                        return;                                                                 // 00884ba3..00884bac
                }
                allSolid = false;                                                               // 00884bae
            }
        }

        trace.Contents = m.U32(brush + (uint)L.BrushWrapper.contents);                          // 00884bba
        if (!hasLead)
        {
            trace.StartSolid = true;                                                            // 00884bc8
            if (allSolid)
            {
                trace.AllSolid = true;
                trace.Fraction = 0.0f;                                                          // 00884bd0..00884bd4
            }
            trace.SurfaceFlags = m.U32(brush + (uint)L.BrushWrapper.axial_sflags + 5 * 4);      // 00884bd9 brush + 0x50
            trace.Contents = m.U32(brush + (uint)L.BrushWrapper.axial_cflags + 5 * 4);          // 00884be1 brush + 0x38
            return;
        }
        trace.Fraction = enter;                                                                 // 00884bed
        trace.Normal = leadNormal;
        trace.SurfaceFlags = leadSurface;
        trace.Walkable = false;                                                                 // 00884c0a
    }

    // ===== t6mp 00885170: CM_TestInPhysCollmap(tw, trace), edi = tw =====
    // The box (a capsule: radius, offsetZ) at tw.Start against every brush whose bounds it overlaps and whose planes all hold it:
    // fraction 0, start- and all-solid, the brush's contents and no surface flags. Stops at the first all-solid.
    internal static void Test(XMemory m, Work tw, uint geomList, T6EntityCapsuleTrace.State trace)
    {
        uint count = m.U32(geomList + (uint)L.PhysGeomList.count);
        uint geoms = m.U32(geomList + (uint)L.PhysGeomList.geoms);
        for (uint i = 0; i < count; ++i)
        {
            uint brush = m.U32(geoms + i * (uint)L.PhysGeomInfo.Size + (uint)L.PhysGeomInfo.brush);
            if (brush == 0 || (m.U32(brush + (uint)L.BrushWrapper.contents) & tw.Contents) == 0)
                continue;                                                                       // 008851a2 / 008851b1 -> 008852b2: no all-solid check
            if (BoundsOverlap(m, tw, brush) && StartInside(m, tw, brush))
            {
                trace.AllSolid = true;                                                          // 00885294 word 0x101
                trace.StartSolid = true;
                trace.Fraction = 0.0f;
                trace.Contents = m.U32(brush + (uint)L.BrushWrapper.contents);
                trace.SurfaceFlags = 0;
            }
            if (trace.AllSolid)
                return;                                                                         // 008852ac
        }
    }

    // 008851b7..00885210: the bounds are apart when the box's low corner reaches the brush's max or the brush's min the box's high.
    static bool BoundsOverlap(XMemory m, Work tw, uint brush)
    {
        for (int i = 0; i < 3; ++i)
        {
            if (tw.Lo[i] >= m.F32(brush + (uint)L.BrushWrapper.maxs + (uint)i * 4))
                return false;
        }
        for (int i = 0; i < 3; ++i)
        {
            if (m.F32(brush + (uint)L.BrushWrapper.mins + (uint)i * 4) >= tw.Hi[i])
                return false;
        }
        return true;
    }

    // 00885216..00885294: every side holds the start (the box is not past it); a brush without sides holds it.
    static bool StartInside(XMemory m, Work tw, uint brush)
    {
        uint numSides = m.U32(brush + (uint)L.BrushWrapper.numsides);
        uint sides = m.U32(brush + (uint)L.BrushWrapper.sides);
        for (; numSides != 0; --numSides, sides += (uint)L.cbrushside_t.Size)
        {
            uint plane = m.U32(sides + (uint)L.cbrushside_t.plane);
            float nx = m.F32(plane + (uint)L.cplane_s.normal);
            float ny = m.F32(plane + (uint)L.cplane_s.normal + 4);
            float nz = m.F32(plane + (uint)L.cplane_s.normal + 8);
            float dist = m.F32(plane + (uint)L.cplane_s.dist);
            float a1 = ny * tw.Start[1];
            float a0 = nx * tw.Start[0];
            float a2 = nz * tw.Start[2];
            float d = (a1 + a0) + a2;
            float reach = tw.OffsetZ * nz;
            reach = MathF.Abs(reach);
            float planeDist = dist + tw.Radius;
            d -= reach + planeDist;
            if (d > 0.0f)
                return false;
        }
        return true;
    }
}
