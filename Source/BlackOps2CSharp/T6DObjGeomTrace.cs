using System.Numerics;
using T6.Content;
using T6.Content.Loader;

namespace T6.Game;

// ============================================================================
// The model-collision trace of a posed DObj, shared by every caller retail shares it with (t6mp addresses):
//
//   XModelTraceLineAnimated  00616500  one model: each collision surface in the content mask whose bone is not hidden is
//                                       traced in its bone's bind space. The segment reaches bind space through
//                                       MatrixMultiply43 (006bf3e0) of ConvertQuatToInverseMat (00632450) of the model's
//                                       base matrix (XModel.baseMat, 0059dec0) and the posed bone's rotation / translation;
//                                       a bone whose quaternion and translation equal the base matrix's takes the segment as
//                                       it is. The surface box gates (intersect_extents_aabb 0046a440), then each triangle.
//   DObjGeomTraceline        004432d0  every model of the DObj in order over DObjGetRotTransArray (0062c4c0), the bone
//                                       matrices of the models laid end to end; the hit model / bone / partName.
//
// The skeleton is whatever space the caller's segment is in: CG_PointTraceToEntity passes the world segment over the
// client skeleton (CG_DObjCalcPose's base origin controller puts the entity pose into the root, T6ClientDObjTrace.cs);
// the server passes the entity-space segment over G_DObjCalcPose's skeleton. Every float operation is single precision in
// the order of the instructions it follows (checked against t6mp by `BlackOps2CSharpTests hud ... dobj-geom-trace-oracle`).
// ============================================================================
internal static class T6DObjGeomTrace
{
    /// <summary>The members of trace_t XModelTraceLineAnimated reads and writes.</summary>
    internal struct ModelTrace
    {
        public float Fraction;
        public Vector3 Normal;
        public uint Sflags, Cflags;
        public bool AllSolid, StartSolid;
    }

    /// <summary>DObjTrace_s: what DObjGeomTraceline hands back.</summary>
    internal struct DObjTrace
    {
        public float Fraction;
        public uint Sflags;
        public Vector3 Normal;
        public ushort ModelIndex, PartName, PartGroup;
        public int LocalBoneIndex;
    }

    // ===== t6mp 0059dec0: XModelGetBasePose: XModel.baseMat (+0x1c), one 32-byte DObjAnimMat per bone =====
    internal static T6DObjAnimMat BaseMat(XMemory z, uint model, int bone)
    {
        uint m = z.U32(model + (uint)L.XModel.baseMat) + (uint)bone * 32;
        return new(new Quaternion(z.F32(m), z.F32(m + 4), z.F32(m + 8), z.F32(m + 12)),
            new Vector3(z.F32(m + 16), z.F32(m + 20), z.F32(m + 24)), z.F32(m + 28));
    }

    // ===== t6mp 00632450: ConvertQuatToInverseMat(mat, axis[4]) =====
    // The transposed rotation of the (unnormalized, transWeight-scaled) quaternion and the negated rotated translation.
    static void ConvertQuatToInverseMat(in T6DObjAnimMat mat, Span<float> axis)
    {
        float x = mat.Rotation.X, y = mat.Rotation.Y, z = mat.Rotation.Z, w = mat.Rotation.W, tw = mat.TransWeight;
        float sx = x * tw, xx = x * sx, sy = y * tw, yy = y * sy, xy = y * sx, sz = z * tw;
        float xz = z * sx, wz = w * sz, wy = w * sy, wx = w * sx, yz = z * sy, zz = z * sz;
        axis[0] = 1.0f - (zz + yy);
        axis[1] = xy - wz;
        axis[3] = wz + xy;
        axis[2] = wy + xz;
        axis[6] = xz - wy;
        axis[8] = 1.0f - (yy + xx);
        axis[4] = 1.0f - (zz + xx);
        axis[7] = yz + wx;
        axis[5] = yz - wx;
        Vector3 t = mat.Translation;
        axis[9] = -((t.X * axis[0] + t.Y * axis[3]) + axis[6] * t.Z);                          // 0063256b..00632597
        axis[10] = -((t.X * axis[1] + t.Y * axis[4]) + axis[7] * t.Z);
        axis[11] = -((t.X * axis[2] + t.Y * axis[5]) + axis[8] * t.Z);
    }

    // 006166a2..006167ca: the posed bone's rotation rows (the quaternion's matrix, transWeight-scaled) and its translation.
    static void BoneMatrix(in T6DObjAnimMat bone, Span<float> mat)
    {
        float x = bone.Rotation.X, y = bone.Rotation.Y, z = bone.Rotation.Z, w = bone.Rotation.W, tw = bone.TransWeight;
        float sx = tw * x, sz = tw * z, xx = sx * x, zx = sx * z, sy = tw * y, xy = sx * y, wx = sx * w;
        float yy = sy * y, wy = sy * w, wz = sz * w, zz = sz * z, yz = sy * z;
        mat[0] = 1.0f - (zz + yy);
        mat[1] = wz + xy;
        mat[3] = xy - wz;
        mat[2] = zx - wy;
        mat[6] = wy + zx;
        mat[4] = 1.0f - (zz + xx);
        mat[5] = yz + wx;
        mat[7] = yz - wx;
        mat[8] = 1.0f - (yy + xx);
        mat[9] = bone.Translation.X; mat[10] = bone.Translation.Y; mat[11] = bone.Translation.Z;
    }

    // ===== t6mp 006bf3e0: MatrixMultiply43(in1, in2, out) =====
    // out[i][j] = (in1[i][0] * in2[0][j] + in1[i][1] * in2[1][j]) + in1[i][2] * in2[2][j], plus in2[3][j] for row 3.
    static void MatrixMultiply43(ReadOnlySpan<float> in1, ReadOnlySpan<float> in2, Span<float> result)
    {
        for (int i = 0; i < 4; ++i)
            for (int j = 0; j < 3; ++j)
            {
                float value = (in1[i * 3] * in2[j] + in1[i * 3 + 1] * in2[3 + j]) + in1[i * 3 + 2] * in2[6 + j];
                result[i * 3 + j] = i == 3 ? value + in2[9 + j] : value;
            }
    }

    // ===== t6mp 00616500: XModelTraceLineAnimated(obj, modelIndex, baseBoneIndex, results, boneMtxList, start, end, mask) =====
    // `bones` are this model's posed bone matrices; `hidePartBits` the DObj's five words. Returns the bone of the last hit
    // surface, -1 for none. `results` keeps its fraction as the limit and takes the hit's fraction, plane normal (bind
    // space, as retail leaves it), surface flags and contents.
    internal static int XModelTraceLineAnimated(XMemory z, uint model, ReadOnlySpan<uint> hidePartBits, int baseBoneIndex,
        ReadOnlySpan<T6DObjAnimMat> bones, Vector3 localStart, Vector3 localEnd, uint contentMask, ref ModelTrace results)
    {
        if (z.I16(model + (uint)L.XModel.collLod) < 0) return -1;                             // 00616533
        int partIndex = -1;
        uint surfaces = z.U32(model + (uint)L.XModel.collSurfs);
        uint count = z.U32(model + (uint)L.XModel.numCollSurfs);
        Span<float> invBase = stackalloc float[12], mat = stackalloc float[12], axis = stackalloc float[12];
        Span<float> start = stackalloc float[3], end = stackalloc float[3], invDelta = stackalloc float[3];
        Span<float> lo = stackalloc float[3], hi = stackalloc float[3];
        for (uint i = 0; i < count; ++i)
        {
            uint surface = surfaces + i * (uint)L.XModelCollSurf_s.Size;
            uint contents = z.U32(surface + (uint)L.XModelCollSurf_s.contents);
            if ((contents & contentMask) == 0) continue;                                       // 0061658d
            int boneIndex = z.I32(surface + (uint)L.XModelCollSurf_s.boneIdx);
            int partBit = baseBoneIndex + boneIndex;
            if ((hidePartBits[partBit >> 5] & (0x80000000u >> (partBit & 31))) != 0) continue;   // 006165ae
            if ((uint)boneIndex >= (uint)bones.Length)
                throw new InvalidDataException($"XModelTraceLineAnimated: collision surface bone {boneIndex} is outside the model's {bones.Length} bones");
            T6DObjAnimMat bone = bones[boneIndex], baseMat = BaseMat(z, model, boneIndex);
            // 006165ca..00616644: ucomiss of the seven floats (an unordered compare is "different").
            if (bone.Rotation.X == baseMat.Rotation.X && bone.Rotation.Y == baseMat.Rotation.Y &&
                bone.Rotation.Z == baseMat.Rotation.Z && bone.Rotation.W == baseMat.Rotation.W &&
                bone.Translation.X == baseMat.Translation.X && bone.Translation.Y == baseMat.Translation.Y &&
                bone.Translation.Z == baseMat.Translation.Z)
            {
                start[0] = localStart.X; start[1] = localStart.Y; start[2] = localStart.Z;
                end[0] = localEnd.X; end[1] = localEnd.Y; end[2] = localEnd.Z;
            }
            else
            {
                ConvertQuatToInverseMat(baseMat, invBase);                                     // 0061669a 00632450
                BoneMatrix(bone, mat);
                MatrixMultiply43(invBase, mat, axis);                                          // 00616811 006bf3e0
                float sx = localStart.X - axis[9], sy = localStart.Y - axis[10], sz = localStart.Z - axis[11];
                float ex = localEnd.X - axis[9], ey = localEnd.Y - axis[10], ez = localEnd.Z - axis[11];
                for (int c = 0; c < 3; ++c)
                {
                    start[c] = (axis[c * 3 + 1] * sy + axis[c * 3] * sx) + axis[c * 3 + 2] * sz;   // 00616851..00616975
                    end[c] = (axis[c * 3 + 1] * ey + axis[c * 3] * ex) + axis[c * 3 + 2] * ez;
                }
            }
            // 0061698a 005772f0: the extents' inverse delta.
            for (int c = 0; c < 3; ++c)
            {
                float difference = start[c] - end[c];
                invDelta[c] = difference == 0.0f ? 0.0f : 1.0f / difference;
                lo[c] = z.F32(surface + (uint)L.XModelCollSurf_s.mins + (uint)c * 4);
                hi[c] = z.F32(surface + (uint)L.XModelCollSurf_s.maxs + (uint)c * 4);
            }
            if (!T6ServerGame.CM_IntersectExtentsAabb(start, end, invDelta, lo, hi, results.Fraction)) continue;   // 006169a6 0046a440
            Vector3 a = new(start[0], start[1], start[2]), b = new(end[0], end[1], end[2]);
            uint tris = z.U32(surface + (uint)L.XModelCollSurf_s.collTris);
            int triangles = z.I32(surface + (uint)L.XModelCollSurf_s.numCollTris);
            for (int t = 0; t < triangles; ++t)
            {
                uint tri = tris + (uint)t * (uint)L.XModelCollTri_s.Size;
                Vector4 V4(uint p) => new(z.F32(p), z.F32(p + 4), z.F32(p + 8), z.F32(p + 12));
                Vector4 plane = V4(tri + (uint)L.XModelCollTri_s.plane);
                if (!T6ServerGame.ShieldCollisionTriangle(a, b, plane, V4(tri + (uint)L.XModelCollTri_s.svec),
                        V4(tri + (uint)L.XModelCollTri_s.tvec), out float fraction, results.Fraction)) continue;
                partIndex = boneIndex;
                results.AllSolid = false;
                results.StartSolid = false;
                results.Fraction = fraction;
                results.Sflags = z.U32(surface + (uint)L.XModelCollSurf_s.surfFlags);
                results.Cflags = contents;
                results.Normal = new(plane.X, plane.Y, plane.Z);
            }
        }
        return partIndex;
    }

    // ===== t6mp 004432d0: DObjGeomTraceline(obj, start, end, contentmask, results) =====
    // `skeleton` is DObjGetRotTransArray: every model's bones end to end. The fraction of `results` is the limit.
    internal static void DObjGeomTraceline(XMemory z, ReadOnlySpan<uint> models, ReadOnlySpan<uint> hidePartBits,
        ReadOnlySpan<T6DObjAnimMat> skeleton, Vector3 start, Vector3 end, uint contentMask, ref DObjTrace results)
    {
        var trace = new ModelTrace { Fraction = results.Fraction };                            // 004432e1..004432f2
        results.ModelIndex = 0;
        results.PartName = 0;
        results.PartGroup = 0;
        results.LocalBoneIndex = 0xfe;
        int baseBone = 0;
        for (int m = 0; m < models.Length; ++m)
        {
            uint model = models[m];
            int numBones = z.U8(model + (uint)L.XModel.numBones);
            if (baseBone + numBones > skeleton.Length)
                throw new InvalidDataException("DObjGeomTraceline: the skeleton is shorter than the DObj's models");
            int part = XModelTraceLineAnimated(z, model, hidePartBits, baseBone, skeleton.Slice(baseBone, numBones),
                start, end, contentMask, ref trace);                                            // 00443373 00616500
            if (part >= 0)
            {
                results.ModelIndex = (ushort)m;                                                 // 00443382
                results.PartName = z.U16(z.U32(model + (uint)L.XModel.field5_0x8) + (uint)part * 2);   // localBoneNames[part]
                results.LocalBoneIndex = part;
            }
            baseBone += numBones;
        }
        results.Fraction = trace.Fraction;
        results.Sflags = trace.Sflags;
        results.Normal = trace.Normal;
    }

    // ===== t6mp 006804ee..0068071b: CG_CalcWorldBounds of an entity with a DObj that is not a character =====
    // DObjCalcBounds (00687930) times the scale (1.0 from CG_LinkEntity 006289bf), then per world axis j the corner each
    // AnglesToAxis row i selects by its sign: mins = ((sel(0) * axis[0] + origin) + sel(1) * axis[1]) + sel(2) * axis[2].
    internal static void CalcWorldBounds(Vector3 mins, Vector3 maxs, Vector3 origin, Vector3 angles, Span<float> absMin, Span<float> absMax)
    {
        Span<float> axis = stackalloc float[9];
        T6.Content.Gsc.GscBuiltinsCommon.AnglesToAxis([angles.X, angles.Y, angles.Z], axis);  // 00680596 004d01f0
        ReadOnlySpan<float> lo = [mins.X, mins.Y, mins.Z], hi = [maxs.X, maxs.Y, maxs.Z], o = [origin.X, origin.Y, origin.Z];
        for (int j = 0; j < 3; ++j)
        {
            float low = o[j], high = o[j];
            for (int i = 0; i < 3; ++i)
            {
                float a = axis[i * 3 + j];
                bool negative = a < 0.0f;                                                       // cmpltps against 0
                float lowCorner = negative ? hi[i] : lo[i], highCorner = negative ? lo[i] : hi[i];
                if (i == 0) { low = lowCorner * a + low; high = highCorner * a + high; }        // mulps, then addps origin
                else { low += lowCorner * a; high += highCorner * a; }
            }
            absMin[j] = low;
            absMax[j] = high;
        }
    }
}
