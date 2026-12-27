using System.Numerics;
using T6.Content;
using T6.Content.Loader;

namespace T6.Game;

// ============================================================================
// DObjTraceline (t6mp 00499ce0; recovered dobj.obj 00715740): the hit-location trace of a posed DObj, the per-bone hit
// boxes (XModel.boneInfo, 0x2c each: bounds mins +0, maxs +0xc, offset +0x18, radiusSquared +0x24) under a priority map
// of the bones' part classifications. Every float operation follows the t6mp instructions; checked against t6mp by
// Tests/WeaponOracle/dobj_geom_trace_oracle.py (rows "dobjTraceline", `BlackOps2CSharpTests projectile-oracle`).
//
//   * the classification of each bone (a priority of 1 inherits it: a duplicate bone from its source, a root bone from
//     its model's parent bone (none: 0), any other bone from its parent);
//   * a bone with radiusSquared >= 4 (d65994), not hidden, not on an ignore-collision model, whose priority is at least the
//     chosen one: the segment against the sphere around its offset (MatrixTransformVectorQuatTrans 006bd3f0), then the
//     slab test of its bounds in the bone's space (InvMatrixTransformVectorQuatTrans 00419d20);
//   * priorities 0x65 / 0x66 confirm: 0x65 needs a model collision hit (XModelTraceLineAnimated 00616500, mask -1);
//   * a segment that starts inside a box ends the trace at fraction 0 with the 2D normal of the start (Vec2NormalizeTo
//     005b7940); otherwise the normal is the hit axis of the best bone's matrix times the last slab sign.
// ============================================================================
internal static class T6DObjTraceline
{
    // ===== t6mp 006bd3f0: MatrixTransformVectorQuatTrans(vec, mat, out) =====
    internal static Vector3 MatrixTransformVectorQuatTrans(Vector3 v, in T6DObjAnimMat mat)
    {
        float x = mat.Rotation.X, y = mat.Rotation.Y, z = mat.Rotation.Z, w = mat.Rotation.W, tw = mat.TransWeight;
        float sx = x * tw, xx = x * sx, sy = y * tw, sz = z * tw, xy = y * sx, xz = z * sx, yy = y * sy, wx = w * sx;
        float wz = w * sz, wy = w * sy, zz = z * sz, yz = z * sy;
        return new(((v.X * (1.0f - (zz + yy)) + v.Y * (xy - wz)) + v.Z * (wy + xz)) + mat.Translation.X,
            ((v.X * (wz + xy) + v.Y * (1.0f - (zz + xx))) + v.Z * (yz - wx)) + mat.Translation.Y,
            ((v.X * (xz - wy) + v.Y * (yz + wx)) + v.Z * (1.0f - (yy + xx))) + mat.Translation.Z);
    }

    // ===== t6mp 00419d20: InvMatrixTransformVectorQuatTrans(vec, mat, out) =====
    internal static Vector3 InvMatrixTransformVectorQuatTrans(Vector3 v, in T6DObjAnimMat mat)
    {
        float dz = v.Z - mat.Translation.Z, dx = v.X - mat.Translation.X, dy = v.Y - mat.Translation.Y;
        float x = mat.Rotation.X, y = mat.Rotation.Y, z = mat.Rotation.Z, w = mat.Rotation.W, tw = mat.TransWeight;
        float sx = x * tw, sz = z * tw, xz = z * sx, sy = y * tw, xx = x * sx, wx = w * sx, xy = y * sx, yy = y * sy;
        float wz = w * sz, wy = w * sy, zz = z * sz, yz = z * sy;
        float m00 = 1.0f - (zz + yy), m02 = xz - wy, m20 = wy + xz, m11 = 1.0f - (zz + xx), m01 = wz + xy, m10 = xy - wz;
        float m22 = 1.0f - (yy + xx), m12 = yz + wx, m21 = yz - wx;
        return new((m01 * dy + m00 * dx) + m02 * dz, (m11 * dy + m10 * dx) + m12 * dz, (m21 * dy + m20 * dx) + m22 * dz);
    }

    // ===== t6mp 005b7940: Vec2NormalizeTo(v, out) =====
    static Vector2 Vec2NormalizeTo(Vector3 v)
    {
        float length = MathF.Sqrt(v.X * v.X + v.Y * v.Y);
        if (!(-length < 0.0f)) length = 1.0f;                                                   // comiss / jb: a zero length divides by 1
        float inverse = 1.0f / length;
        return new(v.X * inverse, inverse * v.Y);
    }

    /// <summary>The DObj DObjTraceline reads: its models, modelParents (the DObj-wide bone each model hangs from; 0xff none),
    /// the ignore-collision model mask, DObjCreateDuplicateParts' (bone + 1, source + 1) pairs (0 ends the list), hidePartBits
    /// and the skeleton (DObjGetRotTransArray: every model's bones end to end).</summary>
    internal readonly ref struct DObj(ReadOnlySpan<uint> models, ReadOnlySpan<byte> modelParents, uint ignoreCollision,
        ReadOnlySpan<byte> duplicatePairs, ReadOnlySpan<uint> hidePartBits, ReadOnlySpan<T6DObjAnimMat> skeleton)
    {
        public readonly ReadOnlySpan<uint> Models = models;
        public readonly ReadOnlySpan<byte> ModelParents = modelParents;
        public readonly uint IgnoreCollision = ignoreCollision;
        public readonly ReadOnlySpan<byte> DuplicatePairs = duplicatePairs;
        public readonly ReadOnlySpan<uint> HidePartBits = hidePartBits;
        public readonly ReadOnlySpan<T6DObjAnimMat> Skeleton = skeleton;
    }

    /// <summary>DObjCreateDuplicateParts' pair list from the duplicate sources (DObj-wide source bone per bone, -1 none).</summary>
    internal static byte[] DuplicatePairs(int[][] duplicates)
    {
        var pairs = new List<byte>();
        int bone = 0;
        foreach (int[] model in duplicates)
            foreach (int source in model)
            {
                if (source >= 0) { pairs.Add(checked((byte)(bone + 1))); pairs.Add(checked((byte)(source + 1))); }
                ++bone;
            }
        pairs.Add(0);
        return pairs.ToArray();
    }

    // ===== t6mp 00499ce0: DObjTraceline(obj, start, end, priorityMap, results) =====
    internal static void Trace(XMemory z, in DObj obj, Vector3 start, Vector3 end, ReadOnlySpan<byte> priorityMap,
        ref T6DObjGeomTrace.DObjTrace results)
    {
        results.ModelIndex = 0;
        results.PartName = 0;
        results.Sflags = 0;
        results.LocalBoneIndex = 0xfe;
        results.PartGroup = 0;
        results.Normal = Vector3.Zero;
        float dy = end.Y - start.Y, dx = end.X - start.X, dz = end.Z - start.Z;
        float lengthSquared = (dy * dy + dx * dx) + dz * dz;
        if (lengthSquared == 0.0f) return;                                                      // 00499d67 ucomiss / jnp
        if (obj.Skeleton.IsEmpty) return;                                                       // 00499d90
        float inverseLength = 1.0f / lengthSquared;
        uint chosen = 2;                                                                        // [esp+0x28]
        int dup = 0;                                                                            // the pair cursor
        int bestAxis = -1;
        int bestBone = -1;                                                                      // the best bone's matrix (local_23c)
        float sign = 0.0f;                                                                      // [esp+0x40]: the last slab sign
        int axisOfEnter = -1;                                                                   // [esp+0x80]
        float originalLimit = results.Fraction;                                                 // [esp+0x78]
        uint models = (uint)obj.Models.Length;
        uint all = (1u << (int)models) - 1;
        uint seen = obj.IgnoreCollision;
        uint bit = 1;
        Span<ushort> classifications = stackalloc ushort[160];
        int global = 0;
        for (int m = 0; m < models; ++m, bit <<= 1)
        {
            uint model = obj.Models[m];
            uint boneNames = z.U32(model + (uint)L.XModel.field5_0x8);
            int numBones = z.U8(model + (uint)L.XModel.numBones);
            seen |= bit;
            uint ignored = obj.IgnoreCollision & bit;
            if (ignored != 0 && seen == all) break;                                            // 00499e77
            int baseBone = global;
            int baseMat = global;
            uint partClassification = z.U32(model + (uint)L.XModel.partClassification);
            uint boneInfo = z.U32(model + (uint)L.XModel.field17_0xa4);
            for (int b = 0; b < numBones; ++b, ++global)
            {
                ushort classification = z.U8(partClassification + (uint)b);
                uint priority = priorityMap[classification];
                if (global == obj.DuplicatePairs[dup] - 1)
                {
                    dup += 2;
                    if (priority == 1)
                    {
                        classification = classifications[obj.DuplicatePairs[dup - 1] - 1];
                        priority = priorityMap[classification];
                    }
                }
                else if (priority == 1)
                {
                    int numRootBones = z.U8(model + (uint)L.XModel.numRootBones);
                    if (b < numRootBones)
                    {
                        byte parent = obj.ModelParents[m];
                        classification = parent == 0xff ? (ushort)0 : classifications[parent];
                    }
                    else
                        classification = classifications[global - z.U8(z.U32(model + (uint)L.XModel.field6_0xc) + (uint)(b - numRootBones))];
                    priority = priorityMap[classification];
                }
                classifications[global] = classification;
                if (ignored != 0) continue;                                                     // 00499f66
                uint info = boneInfo + (uint)b * 0x2c;
                if (z.U32(info + 0x24) == 0) continue;                                          // 00499f7a
                float radiusSquared = z.F32(info + 0x24);
                if (4.0f > radiusSquared) continue;                                             // 00499f98 (d65994)
                if ((obj.HidePartBits[global >> 5] & (0x80000000u >> (global & 31))) != 0) continue;
                if (priority < chosen) continue;                                                // 00499fc6 jb
                bool confirm;
                float limit;
                if (priority is 0x65 or 0x66) { confirm = true; limit = results.Fraction; }
                else { confirm = false; limit = priority == chosen ? results.Fraction : originalLimit; }
                T6DObjAnimMat mat = obj.Skeleton[global];
                Vector3 centre = MatrixTransformVectorQuatTrans(new(z.F32(info + 0x18), z.F32(info + 0x1c), z.F32(info + 0x20)), mat);
                float sx = start.X - centre.X, sy = start.Y - centre.Y, sz = start.Z - centre.Z;
                float along = ((sy * dy + sx * dx) + sz * dz) * inverseLength;                  // 0049a056..0049a075
                float t = -along;
                float clamped = t - 1.0f >= 0.0f ? 1.0f : t;                                    // comiss / jb: NaN keeps t
                float k = along >= 0.0f ? 0.0f : clamped;                                       // comiss / jae: NaN takes the clamp
                float cy = dy * k + sy, cx = dx * k + sx, cz = dz * k + sz;
                float distance = radiusSquared - ((cy * cy + cx * cx) + cz * cz);
                if (0.0f >= distance) continue;                                                 // 0049a115 jae
                if (chosen == priority || confirm)
                    if (t - MathF.Sqrt(distance * inverseLength) >= limit) continue;            // 0049a12b..0049a13e
                Vector3 localStart = InvMatrixTransformVectorQuatTrans(start, mat), localEnd = InvMatrixTransformVectorQuatTrans(end, mat);
                // 0049a169..0049a263: the slab test of the bounds, the min planes (sign -1) then the max planes (+1).
                bool startInside = true, endInside = true, missed = false;
                float enter = 0.0f, exit = limit;
                for (int side = 0; side < 2 && !missed; ++side)
                {
                    float planeSign = side == 0 ? -1.0f : 1.0f;
                    uint box = info + (side == 0 ? 0u : 0xcu);
                    for (int axis = 0; axis < 3; ++axis)
                    {
                        float bound = z.F32(box + (uint)axis * 4);
                        float s = (localStart[axis] - bound) * planeSign, e = (localEnd[axis] - bound) * planeSign;
                        if (s > 0.0f)
                        {
                            if (e > 0.0f) { missed = true; break; }
                            float denominator = s - e;
                            startInside = false;
                            if (s > denominator * enter)
                            {
                                enter = s / denominator;
                                if (enter >= exit) { missed = true; break; }
                                sign = planeSign;
                                axisOfEnter = axis;
                            }
                        }
                        else if (e > 0.0f)
                        {
                            float denominator = s - e;
                            endInside = false;
                            if (s > denominator * exit)
                            {
                                exit = s / denominator;
                                if (enter >= exit) { missed = true; break; }
                            }
                        }
                    }
                }
                if (missed) continue;
                ushort partName = z.U16(boneNames + (uint)b * 2);
                if (startInside)
                {
                    if (!endInside) continue;                                                   // 0049a26d
                    if (start.Y * dy + start.X * dx >= 0.0f) continue;                          // 0049a291 jae
                    results.ModelIndex = (ushort)m;
                    results.Fraction = 0.0f;
                    results.PartName = partName;
                    results.PartGroup = classification;
                    results.LocalBoneIndex = b;
                    Vector2 flat = Vec2NormalizeTo(start);
                    results.Normal = new(flat.X, flat.Y, results.Normal.Z);
                    return;
                }
                if (enter >= limit) continue;                                                   // 0049a2d8
                if (confirm)
                {
                    if (priority != 0x66)
                    {
                        var modelTrace = new T6DObjGeomTrace.ModelTrace { Fraction = 1.0f };
                        if (T6DObjGeomTrace.XModelTraceLineAnimated(z, model, obj.HidePartBits, baseBone,
                                obj.Skeleton.Slice(baseMat, numBones), start, end, uint.MaxValue, ref modelTrace) < 0) continue;
                    }
                    originalLimit = enter;                                                      // 0049a36e
                }
                else if (priority != chosen) chosen = priority;                                 // 0049a376
                results.ModelIndex = (ushort)m;
                results.Fraction = enter;
                results.PartName = partName;
                results.LocalBoneIndex = b;
                results.PartGroup = classification;
                bestAxis = axisOfEnter;
                bestBone = global;
            }
        }
        if (bestBone < 0) return;
        // 0049a419..0049a574: the hit axis row of the best bone's rotation times the last slab sign.
        T6DObjAnimMat best = obj.Skeleton[bestBone];
        float qx = best.Rotation.X, qy = best.Rotation.Y, qz = best.Rotation.Z, qw = best.Rotation.W, tw = best.TransWeight;
        float bx = tw * qx, by = tw * qy, bz = tw * qz;
        float xx = bx * qx, wx = bx * qw, xz = bx * qz, xy = bx * qy, yy = by * qy, wy = by * qw, wz = bz * qw, zz = bz * qz, yz = by * qz;
        Span<float> rows = stackalloc float[9];
        rows[0] = 1.0f - (zz + yy); rows[1] = wz + xy; rows[2] = xz - wy;
        rows[3] = xy - wz; rows[4] = 1.0f - (zz + xx); rows[5] = yz + wx;
        rows[6] = wy + xz; rows[7] = yz - wx; rows[8] = 1.0f - (yy + xx);
        results.Normal = new(sign * rows[bestAxis * 3], rows[bestAxis * 3 + 1] * sign, rows[bestAxis * 3 + 2] * sign);
    }
}
