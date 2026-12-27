using T6.Content.Loader;
using T6.Content.Gsc;
using System.Numerics;

namespace T6.Game;

// ============================================================================
// The box (capsule) sight trace: SV_SightTraceCapsule (sv_world) -> CM_BoxSightTrace of the world model (the BSP walk of
// GCmSight.cs with the box's size) -> the entities of the world sector tree (CM_ClipSightTraceToEntities_r). Used by
// Path_NearestNodeNotCrossPlanes to ask whether a player-sized box can see a node.
//
// Entity clips use the same authored submodel leaves, temporary capsules and object collision brushes as CM.
// ============================================================================

internal sealed partial class T6ServerGame
{
    // ===== t6mp 00522000 (server 006a0150): SV_SightTraceCapsule(hitNum, start, mins, maxs, end, ctx) =====
    // True when nothing blocks; *hitNum is the blocking brush (+ 1) or entity result.
    internal bool SV_SightTraceCapsule(ref int hitNum, ReadOnlySpan<float> start, ReadOnlySpan<float> mins,
        ReadOnlySpan<float> maxs, ReadOnlySpan<float> end, in SightContext ctx)
    {
        hitNum = CM_BoxSightTrace(hitNum, start, end, mins, maxs, ctx.Mask);                    // 0052202b 00442550
        if (hitNum != 0)
            return false;
        // 00522047..: the swept box as a clip: half extents (maxs - mins) * 0.5, their negation (r_polygonOffsetScale -1),
        // outer size = half + 1, and the box's middle added to the segment.
        var clip = new SightClip { Mask = ctx.Mask, PassEntityNum0 = ctx.PassEntityNum0, PassEntityNum1 = ctx.PassEntityNum1 };
        for (int i = 0; i < 3; ++i)
        {
            float half = (maxs[i] - mins[i]) * 0.5f;
            clip.Maxs[i] = half;
            clip.Mins[i] = half * -1.0f;
            clip.OuterSize[i] = half + 1.0f;
            float mid = (mins[i] + maxs[i]) * 0.5f;
            clip.Start[i] = start[i] + mid;
            clip.End[i] = end[i] + mid;
        }
        EnsureWorldSectorsMapped();
        hitNum = CM_ClipSightTraceToEntities_r(clip, 1, clip.Start, clip.End);                  // 00522186 00671670 -> 00887f10
        return hitNum == 0;
    }

    /// <summary>sightclip_t: the swept box as a half-extent box around the segment.</summary>
    sealed class SightClip
    {
        public uint Mask;
        public int PassEntityNum0 = 0x3ff, PassEntityNum1 = 0x3ff;
        public readonly float[] Mins = new float[3], Maxs = new float[3], OuterSize = new float[3], Start = new float[3], End = new float[3];
    }

    // ===== t6mp 00442550 (server 0065add0): CM_BoxSightTrace(oldHitNum, start, end, mins, maxs, model 0, mask) =====
    int CM_BoxSightTrace(int oldHitNum, ReadOnlySpan<float> start, ReadOnlySpan<float> end, ReadOnlySpan<float> mins,
        ReadOnlySpan<float> maxs, uint mask, uint model = 0)
    {
        var tw = new SightWork { Contents = mask };
        for (int i = 0; i < 3; ++i)
        {
            float mid = (mins[i] + maxs[i]) * 0.5f;
            tw.Size[i] = maxs[i] - mid;
            tw.Start[i] = start[i] + mid;
            tw.End[i] = end[i] + mid;
        }
        for (int i = 0; i < 3; ++i)
        {
            float d = tw.Start[i] - tw.End[i];
            tw.InvDelta[i] = d != 0f ? 1.0f / d : 0f;
        }
        tw.Radius = tw.Size[0] <= tw.Size[2] ? tw.Size[0] : tw.Size[2];
        tw.BoundingRadius = MathF.Sqrt(tw.Size[1] * tw.Size[1] + tw.Size[0] * tw.Size[0] + tw.Size[2] * tw.Size[2]);
        tw.OffsetZ = tw.Size[2] - tw.Radius;
        tw.IsPoint = tw.Size[1] + tw.Size[0] + tw.Size[2] == 0f;
        tw.RadiusOffset[0] = tw.Radius;
        tw.RadiusOffset[1] = tw.Radius;
        tw.RadiusOffset[2] = tw.OffsetZ + tw.Radius;
        XMemory m = Database.Memory;
        if (model == TempBoxModelHandle)
            return (tempBoxContents_ & mask) != 0 && SightCapsule(tw, tempBoxMins_, tempBoxMaxs_) ? -1 : 0;
        if (model == PhysCollmapModelHandle)
            return SightPhysBrushes(tw, PhysCollmapGeomList()) ? -1 : 0;
        if (model != 0)
        {
            uint map = LevelClipMapHeader();
            if (model >= m.U32(map + L.clipMap_t.numSubModels))
                throw Com_Error(1, $"CM_BoxSightTrace: invalid collision model {model}");
            uint cm = m.U32(map + L.clipMap_t.cmodels) + model * (uint)L.cmodel_t.Size;
            return CM_SightTraceThroughLeaf(tw, cm + L.cmodel_t.leaf);
        }
        uint info = LevelClipMapHeader() + (uint)L.clipMap_t.info;
        uint brushes = m.U32(info + (uint)L.ClipInfo.brushes);
        int numBrushes = m.U16(info + (uint)L.ClipInfo.numBrushes);
        if (oldHitNum >= 1 && oldHitNum - 1 < numBrushes)
        {
            int cached = CM_SightTraceThroughBrush(tw, brushes + (uint)((oldHitNum - 1) * L.cbrush_t.Size), oldHitNum - 1);
            if (cached != 0)
                return cached;
        }
        return CM_SightTraceThroughTree(tw, 0, tw.Start, tw.End);
    }

    // ===== t6mp 00887f10 (server 00660c50): CM_ClipSightTraceToEntities_r(clip, sector, p1, p2) =====
    int CM_ClipSightTraceToEntities_r(SightClip clip, int sector, ReadOnlySpan<float> start, ReadOnlySpan<float> end)
    {
        Span<float> p1 = stackalloc float[3], mid = stackalloc float[3];
        start.CopyTo(p1);
        while (true)
        {
            uint s = WSector(sector);
            if ((clip.Mask & mem.U32(s + WS_contentsEntities)) == 0)
                return 0;
            for (int e = mem.U16(s + WS_entities); e != 0; e = mem.U16(SvEnt(e - 1) + SE_next))
            {
                int hit = SV_SightTraceCapsuleToEntity(clip, e - 1);
                if (hit != 0)
                    return hit;
            }
            int axis = mem.U16(s + WS_axis);
            float dist = mem.F32(s + WS_dist);
            float a = p1[axis] - dist;
            float b = end[axis] - dist;
            float outer = clip.OuterSize[axis];
            float diff = b - a;
            float min = diff >= 0f ? a : b;
            int next;
            if (min >= outer)
            {
                next = mem.U16(s + WS_child0);
            }
            else
            {
                float max = a - b < 0f ? b : a;
                if (-outer >= max)
                {
                    next = mem.U16(s + WS_child1);
                }
                else
                {
                    float frac1, frac2 = 1.0f;
                    int side;
                    if (diff == 0f)
                    {
                        frac1 = 0f;
                        side = 0;
                    }
                    else
                    {
                        float absDiff = MathF.Abs(diff);
                        float aa = diff >= 0f ? -a : a;
                        float inv = 1.0f / absDiff;
                        frac1 = (aa - outer) * inv;
                        frac2 = (aa + outer) * inv;
                        side = diff < 0f ? 0 : 1;
                    }
                    if (1.0f - frac2 < 0f)
                        frac2 = 1.0f;
                    for (int i = 0; i < 3; ++i)
                        mid[i] = (end[i] - p1[i]) * frac2 + p1[i];
                    int r = CM_ClipSightTraceToEntities_r(clip, mem.U16(s + (uint)(side == 0 ? WS_child0 : WS_child1)), p1, mid);
                    if (r != 0)
                        return r;
                    if (frac1 < 0f)
                        frac1 = 0f;
                    for (int i = 0; i < 3; ++i)
                        p1[i] = (end[i] - p1[i]) * frac1 + p1[i];
                    next = mem.U16(s + (uint)(side == 0 ? WS_child1 : WS_child0));
                }
            }
            sector = next;
        }
    }

    // ===== t6mp (server 0069f390): SV_SightTraceCapsuleToEntity(clip, entnum) =====
    // An entity whose contents are in the mask (and that is neither a pass entity nor owned by one) and whose absolute box
    // meets the swept box is traced in its model space.
    int SV_SightTraceCapsuleToEntity(SightClip clip, int entnum)
    {
        uint ent = T6GameMemory.Ent(entnum);
        if ((mem.U32(ent + GE.r_contents) & clip.Mask) == 0)
            return 0;
        foreach (int pass in new[] { clip.PassEntityNum0, clip.PassEntityNum1 })
        {
            if (pass == 0x3ff)
                continue;
            ushort owner = mem.U16(ent + GE.r_ownerNum);
            if (entnum == pass || (owner != 0 && owner - 1 == pass))
                return 0;
        }
        float lox = clip.End[0] <= clip.Start[0] ? clip.End[0] + clip.Mins[0] : clip.Start[0] + clip.Mins[0];
        float hix = clip.End[0] <= clip.Start[0] ? clip.Start[0] + clip.Maxs[0] : clip.End[0] + clip.Maxs[0];
        lox -= 1.0f;
        float yMax = clip.Start[1], yMin = clip.End[1];
        if (clip.Start[1] < clip.End[1])
        {
            yMax = clip.End[1];
            yMin = clip.Start[1];
        }
        float zMax = clip.Start[2], zMin = clip.End[2];
        if (clip.Start[2] < clip.End[2])
        {
            zMax = clip.End[2];
            zMin = clip.Start[2];
        }
        float loy = (clip.Mins[1] + yMin) - 1.0f;
        float loz = (clip.Mins[2] + zMin) - 1.0f;
        uint absmin = ent + (uint)(GL.gentity_t.r + GL.entityShared_t.absmin), absmax = ent + (uint)(GL.gentity_t.r + GL.entityShared_t.absmax);
        if (mem.F32(absmin) <= hix + 1.0f && mem.F32(absmin + 4) <= clip.Maxs[1] + yMax + 1.0f && mem.F32(absmin + 8) <= clip.Maxs[2] + zMax + 1.0f &&
            lox <= mem.F32(absmax) && loy <= mem.F32(absmax + 4) && loz <= mem.F32(absmax + 8))
        {
            bool bmodel = mem.U8(ent + (uint)(GL.gentity_t.r + GL.entityShared_t.bmodel)) != 0;
            int type = mem.I16(ent + GE.s_eType);
            bool clipDobj = type is 14 or 15 || mem.I32(ent + (uint)(GL.entityState_s.lerp + GL.LerpEntityState.u + 4)) == 1 ||
                (mem.U32(ent + GL.entityState_s.solid) != 0xffffff && type != 16 && type != 1);
            T6ServerDObj? obj = clipDobj ? Com_GetServerDObj(entnum) : null;
            uint model;
            bool rotate;
            if (obj != null)
            {
                XMemory z = Database.Memory;
                if (obj.Models.Length == 0 || obj.Models[0] == 0 || z.U8(obj.Models[0] + L.XModel.numCollmaps) == 0)
                    return 0;
                bool hasContents = false;
                foreach (uint mesh in obj.Models)
                {
                    if (mesh == 0) continue;
                    uint contents = z.U32(mesh + L.XModel.contents);
                    uint maps = z.U32(mesh + L.XModel.collmaps);
                    for (uint i = 0; i < z.U8(mesh + L.XModel.numCollmaps); ++i)
                    {
                        uint list = z.U32(maps + i * 4);
                        if (list != 0) contents |= z.U32(list + L.PhysGeomList.contents);
                    }
                    if ((contents & clip.Mask) != 0) { hasContents = true; break; }
                }
                if (!hasContents) return 0;
                tempPhysCollmap_ = z.U32(z.U32(obj.Models[0] + L.XModel.collmaps));
                if (tempPhysCollmap_ == 0) return 0;
                model = PhysCollmapModelHandle;
                rotate = true;
            }
            else
            {
                model = SV_ClipHandleForEntity(ent);
                rotate = bmodel;
            }
            Span<float> origin = stackalloc float[3], angles = stackalloc float[3];
            for (uint i = 0; i < 3; ++i)
            {
                origin[(int)i] = mem.F32(ent + GE.r_currentOrigin + i * 4);
                angles[(int)i] = rotate ? mem.F32(ent + GE.r_currentAngles + i * 4) : 0f;
            }
            return CM_TransformedBoxSightTrace(clip.Start, clip.End, clip.Mins, clip.Maxs, model, clip.Mask, origin, angles) != 0 ? -1 : 0;
        }
        return 0;
    }

    // server 0065b9a0: recenter extents, subtract origin, then dot endpoints with AnglesToAxis rows.
    int CM_TransformedBoxSightTrace(ReadOnlySpan<float> start, ReadOnlySpan<float> end, ReadOnlySpan<float> mins,
        ReadOnlySpan<float> maxs, uint model, uint mask, ReadOnlySpan<float> origin, ReadOnlySpan<float> angles)
    {
        Span<float> a = stackalloc float[3], b = stackalloc float[3], lo = stackalloc float[3], hi = stackalloc float[3];
        for (int i = 0; i < 3; ++i)
        {
            float mid = (mins[i] + maxs[i]) * .5f;
            lo[i] = mins[i] - mid; hi[i] = maxs[i] - mid;
            a[i] = start[i] + mid - origin[i]; b[i] = end[i] + mid - origin[i];
        }
        if (angles[0] != 0f || angles[1] != 0f || angles[2] != 0f)
        {
            Span<float> axis = stackalloc float[9];
            GscBuiltinsCommon.AnglesToAxis(angles, axis);
            Span<float> ar = stackalloc float[3], br = stackalloc float[3];
            for (int i = 0; i < 3; ++i)
            {
                ar[i] = axis[i * 3] * a[0] + axis[i * 3 + 1] * a[1] + axis[i * 3 + 2] * a[2];
                br[i] = axis[i * 3] * b[0] + axis[i * 3 + 1] * b[1] + axis[i * 3 + 2] * b[2];
            }
            ar.CopyTo(a); br.CopyTo(b);
        }
        return CM_BoxSightTrace(0, a, b, lo, hi, mask, model);
    }

    // server 00657c10: BrushWrapper axial slabs then authored planes, without the movement trace's entry epsilon.
    bool SightPhysBrushes(SightWork tw, uint list)
    {
        XMemory z = Database.Memory;
        uint geoms = z.U32(list + L.PhysGeomList.geoms), count = z.U32(list + L.PhysGeomList.count);
        Span<float> lo = stackalloc float[3], hi = stackalloc float[3];
        for (uint g = 0; g < count; ++g)
        {
            uint brush = z.U32(geoms + g * (uint)L.PhysGeomInfo.Size + L.PhysGeomInfo.brush);
            if (brush == 0 || (z.U32(brush + L.BrushWrapper.contents) & tw.Contents) == 0) continue;
            for (uint i = 0; i < 3; ++i) { lo[(int)i] = z.F32(brush + L.BrushWrapper.mins + i * 4); hi[(int)i] = z.F32(brush + L.BrushWrapper.maxs + i * 4); }
            float enter = 0f, leave = 1f;
            if (!SightSlabs(tw, lo, hi, ref enter, ref leave, true)) continue;
            bool hit = true;
            uint sides = z.U32(brush + L.BrushWrapper.sides), n = z.U32(brush + L.BrushWrapper.numsides);
            for (uint i = 0; i < n; ++i)
            {
                uint p = z.U32(sides + i * (uint)L.cbrushside_t.Size + L.cbrushside_t.plane);
                float nx = z.F32(p), ny = z.F32(p + 4), nz = z.F32(p + 8);
                float dist = z.F32(p + 12) + tw.Radius + MathF.Abs(tw.OffsetZ * nz);
                float d0 = nx * tw.Start[0] + ny * tw.Start[1] + nz * tw.Start[2] - dist;
                float d1 = nx * tw.End[0] + ny * tw.End[1] + nz * tw.End[2] - dist;
                if (d0 > 0f)
                {
                    if (d1 > 0f) { hit = false; break; }
                    if (d0 > (d0 - d1) * enter) enter = d0 / (d0 - d1);
                }
                else if (d1 > 0f && d0 > (d0 - d1) * leave) leave = d0 / (d0 - d1);
                if (enter >= leave) { hit = false; break; }
            }
            if (hit) return true;
        }
        return false;
    }

    // server 0065a820, 0065a650, 0065a500: capsule sight only asks whether any entry precedes fraction 1.
    static bool SightCapsule(SightWork tw, ReadOnlySpan<float> lo, ReadOnlySpan<float> hi)
    {
        Vector3 a = new(tw.Start[0], tw.Start[1], tw.Start[2]), b = new(tw.End[0], tw.End[1], tw.End[2]);
        Vector3 size = new(tw.Size[0], tw.Size[1], tw.Size[2]);
        Vector3 min = new(lo[0], lo[1], lo[2]), max = new(hi[0], hi[1], hi[2]);
        Vector3 boundsLo = Vector3.Min(a, b) - new Vector3(tw.Radius, tw.Radius, tw.OffsetZ + tw.Radius);
        Vector3 boundsHi = Vector3.Max(a, b) + new Vector3(tw.Radius, tw.Radius, tw.OffsetZ + tw.Radius);
        if (boundsLo.X > max.X + 1 || boundsLo.Y > max.Y + 1 || boundsLo.Z > max.Z + 1 ||
            min.X - 1 > boundsHi.X || min.Y - 1 > boundsHi.Y || min.Z - 1 > boundsHi.Z) return false;
        Vector3 mid = (min + max) * .5f, delta = b - a;
        float radius = MathF.Min(max.X - mid.X, max.Z - mid.Z), offset = max.Z - mid.Z - radius;
        Vector3 top = mid + new Vector3(0, 0, offset), bottom = mid - new Vector3(0, 0, offset);
        Vector3 aTop = a + new Vector3(0, 0, tw.OffsetZ), aBottom = a - new Vector3(0, 0, tw.OffsetZ);
        bool Sphere(Vector3 start, Vector3 center)
        {
            Vector3 rel = start - center;
            float combined = tw.Radius + radius, outside = rel.Y * rel.Y + rel.X * rel.X + rel.Z * rel.Z - combined * combined;
            if (outside <= 0f) return true;
            float dot = delta.Y * rel.Y + delta.X * rel.X + delta.Z * rel.Z;
            if (dot >= 0f) return false;
            float dd = delta.Y * delta.Y + delta.X * delta.X + delta.Z * delta.Z;
            float disc = dot * dot - dd * outside;
            return disc >= 0f && (-dot - MathF.Sqrt(disc)) / dd + dot * .125f / rel.Length() < 1f;
        }
        if (aBottom.Z > top.Z) { if (Sphere(aBottom, top)) return true; if (delta.Z >= 0f) return false; }
        else if (aTop.Z < bottom.Z) { if (Sphere(aTop, bottom)) return true; if (delta.Z <= 0f) return false; }
        Vector3 r = a - mid;
        float combinedRadius = tw.Radius + radius;
        float outsideCylinder = r.Y * r.Y + r.X * r.X - combinedRadius * combinedRadius;
        float z = a.Z;
        bool cylinder = true;
        if (outsideCylinder > 0f)
        {
            float dot = delta.Y * r.Y + delta.X * r.X, dd = delta.Y * delta.Y + delta.X * delta.X;
            float disc = dot * dot - dd * outsideCylinder;
            if (dot >= 0f || disc < 0f) cylinder = false;
            else
            {
                float epsilon = dot * .125f / MathF.Sqrt(r.Y * r.Y + r.X * r.X);
                float entry = (-dot - MathF.Sqrt(disc)) / dd;
                if (entry + epsilon >= 1f) cylinder = false;
                z = entry * delta.Z + a.Z;
            }
        }
        if (cylinder && MathF.Abs(z - mid.Z) <= size.Z - tw.Radius + offset) return true;
        if (b.Z - tw.OffsetZ > top.Z) return aBottom.Z <= top.Z && Sphere(aBottom, top);
        if (b.Z + tw.OffsetZ < bottom.Z) return aTop.Z >= bottom.Z && Sphere(aTop, bottom);
        return false;
    }

    [HudSuite("sight-capsule")]
    static void SightCapsuleBounds(T6HudRig rig)
    {
        // Analytical source-equation vectors: broadphase overlap alone must not block,
        // upper/lower cap hits and cylinder hits do block, and an inside start stays blocked.
        bool Hit(Vector3 a, Vector3 b, float radius = 0f, float offset = 0f)
        {
            var tw = new SightWork { Radius = radius, OffsetZ = offset };
            tw.Size[0] = tw.Size[1] = radius; tw.Size[2] = radius + offset;
            for (int i = 0; i < 3; ++i) { tw.Start[i] = a[i]; tw.End[i] = b[i]; }
            return SightCapsule(tw, [-2,-2,-6], [2,2,6]);
        }
        rig.CheckEqual(Hit(new(-10,0,0), new(10,0,0)), true, "capsule cylinder crossing blocks");
        rig.CheckEqual(Hit(new(-10,2.01f,0), new(10,2.01f,0)), false, "capsule AABB overlap outside round side remains clear");
        rig.CheckEqual(Hit(new(0,0,10), new(0,0,0)), true, "upper spherical cap blocks");
        rig.CheckEqual(Hit(new(0,0,-10), new(0,0,0)), true, "lower spherical cap blocks");
        rig.CheckEqual(Hit(new(0,0,7), new(0,0,10)), false, "above upper cap moving away remains clear");
        rig.CheckEqual(Hit(new(0,0,-7), new(0,0,-10)), false, "below lower cap moving away remains clear");
        rig.CheckEqual(Hit(Vector3.Zero, Vector3.Zero), true, "stationary inside capsule blocks");
        rig.CheckEqual(Hit(new(-10,2.5f,0), new(10,2.5f,0), 1f, 2f), true, "moving capsule radius expands the stationary capsule");
    }
}
