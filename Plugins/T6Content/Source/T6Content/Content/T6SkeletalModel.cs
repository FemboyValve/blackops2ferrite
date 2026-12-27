using System.Numerics;
using T6.Content.Loader;

namespace T6.Content;

// The format-neutral skeletal model the T6Content provider publishes to Ferrite (Docs/T6ModelAnimScope.md). Everything
// here is a decode of a loaded XModel; Ferrite's neutral skeletal documents (KJ01 / AJ01, T6ContentPlugin.Documents)
// serialise it. Units and axes are T6's (inches, +X forward, +Y left, +Z up), which Ferrite consumes unchanged.

/// <summary>
/// One bone of an XModel. <see cref="ModelTranslation"/> / <see cref="ModelRotation"/> are the model-space bind pose
/// retail precomputes (XModel.baseMat) and the pose the skin vertices are in; <see cref="BindTranslation"/> /
/// <see cref="BindRotation"/> are that pose relative to the parent (a root's is its model-space pose).
/// <see cref="ArrayTranslation"/> / <see cref="ArrayRotation"/> are XModel.trans / XModel.quats (a root's: zero and
/// identity), the parent-relative values the engine starts a bone from when an animation does not drive it
/// (CalcSkelNonRootBones, DObjCalcBaseAnim). They equal the bind pose for every model whose bind pose is the mesh pose,
/// and are zero for the first-person arms, whose bind pose exists only in baseMat.
/// </summary>
public sealed record T6Bone(string Name, int Parent, Vector3 BindTranslation, Quaternion BindRotation,
    Vector3 ModelTranslation, Quaternion ModelRotation, Vector3 ArrayTranslation, Quaternion ArrayRotation,
    byte PartClassification, Vector3 HitMins, Vector3 HitMaxs, Vector3 HitOffset, float HitRadiusSquared);

/// <summary>
/// One skinned vertex: model-space bind-pose position, unit normal, base-layer texture coordinate and one to four bone
/// influences (bone index in <see cref="T6SkeletalModel.Bones"/> and weight; the weights sum to one).
/// </summary>
public readonly record struct T6SkinVertex(Vector3 Position, Vector3 Normal, Vector2 TexCoord, int InfluenceCount,
    int Bone0, int Bone1, int Bone2, int Bone3, float Weight0, float Weight1, float Weight2, float Weight3,
    Vector4 Tangent = default, byte R = 255, byte G = 255, byte B = 255, byte A = 255)
{
    public int Bone(int i) => i switch { 0 => Bone0, 1 => Bone1, 2 => Bone2, 3 => Bone3, _ => throw new ArgumentOutOfRangeException(nameof(i)) };
    public float Weight(int i) => i switch { 0 => Weight0, 1 => Weight1, 2 => Weight2, 3 => Weight3, _ => throw new ArgumentOutOfRangeException(nameof(i)) };
}

/// <summary>Product-owned authored XSurface part mask and optional rigid-list bone. These are
/// visibility dependencies, independent of vertex weights and neutral engine material slots.</summary>
public readonly record struct T6SkeletalSectionVisibility(uint Part0, uint Part1, uint Part2, uint Part3, uint Part4,
    int RigidBone = -1)
{
    uint Word(int word) => word switch { 0 => Part0, 1 => Part1, 2 => Part2, 3 => Part3, 4 => Part4,
        _ => throw new ArgumentOutOfRangeException(nameof(word)) };

    /// <summary>Actual client surface admission followed by optional rigid-list admission.
    /// Part bits are MSB-first and translated by the model's bone index within its DObj.</summary>
    public bool IsVisible(ReadOnlySpan<uint> hiddenParts, int modelBoneOffset = 0)
    {
        if (hiddenParts.Length != 5) throw new ArgumentException("A T6 DObj has five part-mask words.", nameof(hiddenParts));
        ArgumentOutOfRangeException.ThrowIfNegative(modelBoneOffset);
        if (modelBoneOffset >= 160 || RigidBone < -1 || RigidBone >= 160 ||
            (RigidBone >= 0 && RigidBone + modelBoneOffset >= 160))
            throw new ArgumentOutOfRangeException(nameof(modelBoneOffset));
        Span<uint> translated = stackalloc uint[5];
        translated.Clear();
        for (int part = 0; part + modelBoneOffset < 160; ++part)
            if ((Word(part >> 5) & (0x80000000u >> (part & 31))) != 0)
            {
                int target = part + modelBoneOffset;
                translated[target >> 5] |= 0x80000000u >> (target & 31);
            }
        bool any = false, all = true;
        for (int word = 0; word < 5; ++word)
        {
            uint visible = translated[word] & ~hiddenParts[word];
            any |= visible != 0;
            all &= visible == translated[word];
        }
        if (!any) return false;
        if (RigidBone < 0 || all) return true;
        int bone = RigidBone + modelBoneOffset;
        uint bit = 0x80000000u >> (bone & 31);
        return (translated[bone >> 5] & ~hiddenParts[bone >> 5] & bit) != 0;
    }
}

/// <summary>
/// One LOD of an XModel (XModelLodInfo): its surfaces' vertices and triangles, one section per drawn XSurface.
/// <see cref="Distance"/> is lodInfo.dist, the largest adjusted view distance at which the LOD is drawn.
/// </summary>
public sealed class T6SkeletalLod
{
    public required float Distance { get; init; }
    /// <summary>Source topology before extraction; distinguishes an authored empty LOD from unsupported surfaces.</summary>
    public int AuthoredSurfaceCount { get; init; }
    public int NonRenderableSurfaceCount { get; set; }
    public int UnsupportedSurfaceCount { get; set; }
    public List<T6SkinVertex> Vertices { get; } = [];
    public List<uint> Indices { get; } = [];
    public List<T6MeshSection> Sections { get; } = [];
    /// <summary>Exact authored product dependencies in the same order as neutral render sections.</summary>
    public List<T6SkeletalSectionVisibility> SectionVisibility { get; } = [];
}

/// <summary>A decoded XModel with a skeleton: bones, skinned LOD geometry and hit boxes.</summary>
public sealed class T6SkeletalModel
{
    public required string Name { get; init; }
    public List<T6Bone> Bones { get; } = [];
    public int RootBoneCount { get; init; }
    public List<T6SkeletalLod> Lods { get; } = [];
    /// <summary>XModel.radius, mins and maxs.</summary>
    public float Radius { get; init; }
    public Vector3 Mins { get; init; }
    public Vector3 Maxs { get; init; }
    /// <summary>Material asset names in the order the sections reference them (<see cref="T6MeshSection.Material"/>).</summary>
    public List<string> Materials { get; } = [];
    /// <summary>Surfaces skipped (material cameraRegion NONE, QUANTIZED, no vertex data).</summary>
    public int SkippedSurfaces { get; set; }
    /// <summary>Vertices by influence count 1..4 over every LOD.</summary>
    public int[] InfluenceHistogram { get; } = new int[5];
}

/// <summary>
/// XModel -&gt; <see cref="T6SkeletalModel"/>. Layouts: XModel (0xF8), XSurface (0x50), XSurfaceVertexInfo, XRigidVertList,
/// GfxPackedVertex (0x20), DObjAnimMat (0x20), XBoneInfo (0x2C); the decode follows R_SkinXModelCmd
/// (gfx_d3d_r_model_skin.cpp), R_SkinXSurfaceWeight / R_SkinXSurfaceRigid (r_model_skin 0x008ef570 / 0x008ef790), the
/// DObj base pose (DObjCalcBaseSkel 00717a10, CalcSkelNonRootBones) and XModelGetLodForDist (xmodel_utils.cpp).
/// </summary>
public static class T6SkeletalExtractor
{
    // XSurface.flags: bit 0 QUANTIZED (verts0 absent), bit 7 weighted (R_SkinXModelCmd: (surf->flags & 0x80) == 0 -> rigid).
    const ushort XSurfaceQuantized = 0x1;
    const ushort XSurfaceWeighted = 0x80;
    // Material.cameraRegion skipped when drawing a model's surfaces (R_SkinStaticModelsCameraForLod 0x008b8920).
    const byte CameraRegionNone = 10;
    // DObjSkelMat is 64 bytes: a vertex's blend / rigid bone offset is in bytes (offset >> 6 = the bone, spec section 2).
    const int BoneOffsetShift = 6;
    // sse_weightScale (0x37800000): blend weights are u16 / 65536.
    const float BlendWeightScale = 1f / 65536f;
    // XModel.quats: short * 0x38000100 (XAnimCalcParts quaternions share it; DObjCalcBaseAnim, source_part47.cpp:386).
    internal static readonly float QuatScale = BitConverter.UInt32BitsToSingle(0x38000100u);
    const int MaxLods = 4;

    /// <summary>The model of that name in the zone's database, or null when no loaded zone registered it.</summary>
    public static T6SkeletalModel? Extract(LoadedZone zone, string modelName)
    {
        ArgumentNullException.ThrowIfNull(zone);
        ArgumentException.ThrowIfNullOrEmpty(modelName);
        if (zone.Database.Find(XAssetType.XModel, modelName) is not { } entry)
            return null;
        return Extract(zone, entry.Header);
    }

    /// <summary>
    /// Whether the XModel at <paramref name="model"/> has the form a direct skeletal mesh is planned from: what
    /// <see cref="Extract(LoadedZone, uint)"/> extracts with 1 to 256 bones, at least one renderable surface it supports in
    /// some LOD, and no LOD whose surfaces are all unsupported or not renderable while some are unsupported (the planner
    /// refuses that topology). A collision model (every surface's material is not drawn) has no such surface. Read from the
    /// header and the surface table only, without extracting: Resolve asks it for every skeletal mesh request, warm too.
    /// </summary>
    public static bool HasDirectMeshForm(LoadedZone zone, uint model)
    {
        ArgumentNullException.ThrowIfNull(zone);
        int numBones = zone.U8(model + L.XModel.numBones);
        int numRoot = zone.U8(model + L.XModel.numRootBones);
        if (numBones == 0 || numRoot > numBones)
            return false;
        uint parentList = zone.U32(model + L.XModel.field6_0xc);
        uint quats = zone.U32(model + L.XModel.field7_0x10);
        uint trans = zone.U32(model + L.XModel.field8_0x14);
        if (zone.U32(model + L.XModel.field5_0x8) == 0 || zone.U32(model + L.XModel.baseMat) == 0 ||
            (numBones > numRoot && (parentList == 0 || quats == 0 || trans == 0)))
            return false;
        int numLods = Math.Min((int)zone.I16(model + L.XModel.numLods), MaxLods);
        uint surfs = zone.U32(model + L.XModel.surfs);
        uint materialHandles = zone.U32(model + L.XModel.materialHandles);
        int totalSurfs = zone.U8(model + L.XModel.numsurfs);
        bool renderable = false;
        for (int lodIndex = 0; lodIndex < numLods; ++lodIndex)
        {
            uint lod = model + L.XModel.lodInfo + (uint)lodIndex * L.XModelLodInfo.Size;
            int numSurfs = zone.U16(lod + L.XModelLodInfo.numsurfs);
            int surfIndex = zone.U16(lod + L.XModelLodInfo.surfIndex);
            if (numSurfs != 0 && (surfs == 0 || materialHandles == 0))
                return false;
            if (surfIndex + numSurfs > totalSurfs)
                return false;
            int supported = 0, unsupported = 0;
            for (int k = 0; k < numSurfs; ++k)
            {
                uint materialPtr = zone.U32(materialHandles + (uint)(surfIndex + k) * 4);
                if (materialPtr == 0)
                    return false;
                if (zone.U8(materialPtr + L.Material.cameraRegion) == CameraRegionNone)
                    continue;
                uint surf = surfs + (uint)(surfIndex + k) * L.XSurface.Size;
                if ((zone.U16(surf + L.XSurface.flags) & XSurfaceQuantized) != 0 || zone.U32(surf + L.XSurface.verts0) == 0 ||
                    zone.U32(surf + L.XSurface.triIndices) == 0 || zone.U16(surf + L.XSurface.triCount) == 0)
                    ++unsupported;
                else if (zone.U16(surf + L.XSurface.vertCount) != 0)
                    ++supported;
            }
            if (supported == 0 && unsupported != 0)
                return false;
            renderable |= supported != 0;
        }
        return renderable;
    }

    /// <summary>The skeletal model at an XModel header.</summary>
    public static T6SkeletalModel Extract(LoadedZone zone, uint model)
    {
        string name = zone.String(zone.U32(model + L.XModel.name));
        int numBones = zone.U8(model + L.XModel.numBones);
        int numRoot = zone.U8(model + L.XModel.numRootBones);
        if (numBones == 0 || numRoot > numBones)
            throw new InvalidDataException($"XModel {name}: {numBones} bones, {numRoot} roots");

        uint boneNames = zone.U32(model + L.XModel.field5_0x8);
        uint parentList = zone.U32(model + L.XModel.field6_0xc);
        uint quats = zone.U32(model + L.XModel.field7_0x10);
        uint trans = zone.U32(model + L.XModel.field8_0x14);
        uint classification = zone.U32(model + L.XModel.partClassification);
        uint baseMat = zone.U32(model + L.XModel.baseMat);
        uint boneInfo = zone.U32(model + L.XModel.field17_0xa4);
        if (boneNames == 0 || baseMat == 0 || (numBones > numRoot && (parentList == 0 || quats == 0 || trans == 0)))
            throw new InvalidDataException($"XModel {name}: missing skeleton arrays");

        var result = new T6SkeletalModel
        {
            Name = name,
            RootBoneCount = numRoot,
            Radius = zone.F32(model + L.XModel.radius),
            Mins = T6WorldGeometry.Vec3(zone, model + L.XModel.mins),
            Maxs = T6WorldGeometry.Vec3(zone, model + L.XModel.maxs),
        };
        for (int b = 0; b < numBones; ++b)
        {
            string boneName = zone.ScriptString(zone.U16(boneNames + (uint)b * 2));
            // A bone retail leaves unnamed (every single-bone prop's root) cannot be addressed by a tag lookup; it is
            // labelled by its index so the skeleton stays well formed.
            if (boneName.Length == 0)
                boneName = $"bone_{b}";
            uint mat = baseMat + (uint)b * 32;
            var modelRotation = new Quaternion(zone.F32(mat), zone.F32(mat + 4), zone.F32(mat + 8), zone.F32(mat + 12));
            var modelTranslation = new Vector3(zone.F32(mat + 16), zone.F32(mat + 20), zone.F32(mat + 24));
            modelRotation = Quaternion.Normalize(modelRotation);
            int parent = -1;
            Vector3 bindTranslation = modelTranslation;
            Quaternion bindRotation = modelRotation;
            Vector3 arrayTranslation = Vector3.Zero;
            Quaternion arrayRotation = Quaternion.Identity;
            if (b >= numRoot)
            {
                // XModel.parentList: bone b's parent is b - parentList[b - numRootBones] (DObjGetChildBones).
                int k = b - numRoot;
                parent = b - zone.U8(parentList + (uint)k);
                if (parent < 0 || parent >= b)
                    throw new InvalidDataException($"XModel {name}: bone {b} has parent {parent}");
                uint q = quats + (uint)k * 8;
                arrayRotation = Quaternion.Normalize(new Quaternion(zone.I16(q) * QuatScale, zone.I16(q + 2) * QuatScale,
                    zone.I16(q + 4) * QuatScale, zone.I16(q + 6) * QuatScale));
                uint t = trans + (uint)k * TransStride;
                arrayTranslation = new Vector3(zone.F32(t), zone.F32(t + 4), zone.F32(t + 8));
                T6Bone parentBone = result.Bones[parent];
                Quaternion inverseParent = Quaternion.Conjugate(parentBone.ModelRotation);
                bindRotation = Quaternion.Normalize(Multiply(inverseParent, modelRotation));
                bindTranslation = Rotate(inverseParent, modelTranslation - parentBone.ModelTranslation);
            }
            Vector3 mins = default, maxs = default, offset = default;
            float radiusSquared = 0;
            if (boneInfo != 0)
            {
                uint info = boneInfo + (uint)b * L.XBoneInfo.Size;
                mins = T6WorldGeometry.Vec3(zone, info + L.XBoneInfo.bounds);
                maxs = T6WorldGeometry.Vec3(zone, info + L.XBoneInfo.bounds + 12);
                offset = T6WorldGeometry.Vec3(zone, info + L.XBoneInfo.offset);
                radiusSquared = zone.F32(info + L.XBoneInfo.radiusSquared);
            }
            result.Bones.Add(new T6Bone(boneName, parent, bindTranslation, bindRotation, modelTranslation, modelRotation,
                arrayTranslation, arrayRotation, classification == 0 ? (byte)0 : zone.U8(classification + (uint)b),
                mins, maxs, offset, radiusSquared));
        }

        int numLods = Math.Min((int)zone.I16(model + L.XModel.numLods), MaxLods);
        uint surfs = zone.U32(model + L.XModel.surfs);
        uint materialHandles = zone.U32(model + L.XModel.materialHandles);
        int totalSurfs = zone.U8(model + L.XModel.numsurfs);
        var materialSlots = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var stats = new T6WorldStats();
        for (int lodIndex = 0; lodIndex < numLods; ++lodIndex)
        {
            uint lod = model + L.XModel.lodInfo + (uint)lodIndex * L.XModelLodInfo.Size;
            int numSurfs = zone.U16(lod + L.XModelLodInfo.numsurfs);
            int surfIndex = zone.U16(lod + L.XModelLodInfo.surfIndex);
            if (numSurfs != 0 && (surfs == 0 || materialHandles == 0))
                throw new InvalidDataException($"XModel {name}: lod {lodIndex} has surfaces but no surface/material arrays");
            if (surfIndex + numSurfs > totalSurfs)
                throw new InvalidDataException($"XModel {name}: lod {lodIndex} surfaces {surfIndex}+{numSurfs} exceed {totalSurfs}");
            var lodData = new T6SkeletalLod {
                Distance = zone.F32(lod + L.XModelLodInfo.dist), AuthoredSurfaceCount = numSurfs };
            for (int k = 0; k < numSurfs; ++k)
            {
                uint materialPtr = zone.U32(materialHandles + (uint)(surfIndex + k) * 4);
                if (materialPtr == 0)
                    throw new InvalidDataException($"XModel {name}: surface {surfIndex + k} has no material");
                uint surf = surfs + (uint)(surfIndex + k) * L.XSurface.Size;
                ushort flags = zone.U16(surf + L.XSurface.flags);
                uint verts = zone.U32(surf + L.XSurface.verts0);
                uint triIndices = zone.U32(surf + L.XSurface.triIndices);
                int triCount = zone.U16(surf + L.XSurface.triCount);
                if (zone.U8(materialPtr + L.Material.cameraRegion) == CameraRegionNone)
                {
                    ++lodData.NonRenderableSurfaceCount;
                    ++result.SkippedSurfaces;
                    continue;
                }
                if ((flags & XSurfaceQuantized) != 0 || verts == 0 || triIndices == 0 || triCount == 0)
                {
                    ++lodData.UnsupportedSurfaceCount;
                    ++result.SkippedSurfaces;
                    continue;
                }
                string material = T6WorldGeometry.MaterialName(zone, materialPtr, $"XModel {name} surface {surfIndex + k}");
                if (!materialSlots.ContainsKey(material))
                {
                    materialSlots.Add(material, result.Materials.Count);
                    result.Materials.Add(material);
                }
                AddSurface(zone, name, numBones, surf, flags, verts, triIndices, triCount, material, lodData, result, stats);
            }
            result.Lods.Add(lodData);
        }
        return result;
    }

    // XModel.trans is read by every runtime consumer as 3 floats per bone (CalcSkelNonRootBones, source_part15.cpp:2359)
    // although the zone loader reads 16 bytes per bone (Load_XModel); Docs/T6ModelAnimScope.md records the check.
    internal const uint TransStride = 12;

    static void AddSurface(LoadedZone zone, string modelName, int numBones, uint surf, ushort flags, uint verts,
        uint triIndices, int triCount, string material, T6SkeletalLod lod, T6SkeletalModel result, T6WorldStats stats)
    {
        int vertCount = zone.U16(surf + L.XSurface.vertCount);
        uint vertexBase = (uint)lod.Vertices.Count;
        uint info = surf + L.XSurface.vertInfo;
        uint blendCounts = info + L.XSurfaceVertexInfo.vertCount;
        if ((flags & XSurfaceWeighted) != 0)
        {
            // R_SkinXSurfaceWeight: the vertices are ordered by influence count; vertCount[e] vertices have e + 1 bones and
            // 2e + 1 u16s in vertsBlend: [bone0, bone1, weight1, bone2, weight2, ...].
            int c0 = zone.I16(blendCounts), c1 = zone.I16(blendCounts + 2), c2 = zone.I16(blendCounts + 4), c3 = zone.I16(blendCounts + 6);
            if (c0 < 0 || c1 < 0 || c2 < 0 || c3 < 0 || c0 + c1 + c2 + c3 != vertCount)
                throw new InvalidDataException($"XModel {modelName}: weighted surface counts {c0}/{c1}/{c2}/{c3} != {vertCount} vertices");
            uint blend = zone.U32(info + L.XSurfaceVertexInfo.vertsBlend);
            if (blend == 0)
                throw new InvalidDataException($"XModel {modelName}: weighted surface has no vertsBlend");
            int v = 0;
            int[] counts = [c0, c1, c2, c3];
            Span<int> bones = stackalloc int[4];
            Span<float> weights = stackalloc float[4];
            for (int extra = 0; extra < 4; ++extra)
            {
                for (int n = 0; n < counts[extra]; ++n, ++v)
                {
                    int influences = extra + 1;
                    bones.Clear();
                    weights.Clear();
                    bones[0] = BoneIndex(zone, modelName, numBones, zone.U16(blend));
                    float remainder = 1f;
                    for (int i = 1; i < influences; ++i)
                    {
                        bones[i] = BoneIndex(zone, modelName, numBones, zone.U16(blend + (uint)(2 * i - 1) * 2));
                        weights[i] = zone.U16(blend + (uint)(2 * i) * 2) * BlendWeightScale;
                        remainder -= weights[i];
                    }
                    weights[0] = remainder;
                    blend += (uint)(2 * extra + 1) * 2;
                    lod.Vertices.Add(Vertex(zone, verts, v, influences, bones, weights, stats));
                    ++result.InfluenceHistogram[influences];
                }
            }
        }
        else
        {
            // R_SkinXSurfaceRigid: vertList[i] covers the next vertCount vertices, all on bone boneOffset >> 6.
            uint list = zone.U32(surf + L.XSurface.field12_0x28);
            int listCount = zone.U8(surf + L.XSurface.vertListCount);
            if (list == 0 || listCount == 0)
                throw new InvalidDataException($"XModel {modelName}: rigid surface has no vertex lists");
            int v = 0;
            for (int i = 0; i < listCount; ++i)
            {
                uint entry = list + (uint)i * L.XRigidVertList.Size;
                int bone = BoneIndex(zone, modelName, numBones, zone.U16(entry + L.XRigidVertList.boneOffset));
                int count = zone.U16(entry + L.XRigidVertList.vertCount);
                for (int n = 0; n < count; ++n, ++v)
                {
                    lod.Vertices.Add(Vertex(zone, verts, v, 1, [bone, 0, 0, 0], [1f, 0, 0, 0], stats));
                    ++result.InfluenceHistogram[1];
                }
            }
            if (v != vertCount)
                throw new InvalidDataException($"XModel {modelName}: rigid vertex lists cover {v} of {vertCount} vertices");
        }

        uint firstIndex = (uint)lod.Indices.Count;
        for (int t = 0; t < triCount * 3; ++t)
        {
            ushort local = zone.U16(triIndices + (uint)t * 2);
            if (local >= vertCount)
                throw new InvalidDataException($"XModel {modelName}: index {local} >= {vertCount} vertices");
            lod.Indices.Add(vertexBase + local);
        }
        var dependency = new T6SkeletalSectionVisibility(zone.U32(surf + L.XSurface.partBits),
            zone.U32(surf + L.XSurface.partBits + 4), zone.U32(surf + L.XSurface.partBits + 8),
            zone.U32(surf + L.XSurface.partBits + 12), zone.U32(surf + L.XSurface.partBits + 16));
        if ((flags & XSurfaceWeighted) != 0)
        {
            // Any visible authored part retains the complete weighted surface, including
            // triangles influenced by hidden bones. Do not infer this mask from weights.
            lod.Sections.Add(new T6MeshSection(firstIndex, (uint)triCount * 3, material));
            lod.SectionVisibility.Add(dependency);
        }
        else
        {
            uint list = zone.U32(surf + L.XSurface.field12_0x28);
            int listCount = zone.U8(surf + L.XSurface.vertListCount);
            for (int i = 0; i < listCount; ++i)
            {
                uint entry = list + (uint)i * L.XRigidVertList.Size;
                uint offset = zone.U16(entry + L.XRigidVertList.triOffset);
                uint count = zone.U16(entry + L.XRigidVertList.triCount);
                if (offset > triCount || count > (uint)triCount - offset)
                    throw new InvalidDataException($"XModel {modelName}: rigid list {i} triangle range {offset}+{count} exceeds {triCount}");
                // No triangles means no draw section. Preserve this omission in both
                // the neutral topology and parallel product admission metadata.
                if (count == 0) continue;
                int bone = BoneIndex(zone, modelName, numBones, zone.U16(entry + L.XRigidVertList.boneOffset));
                lod.Sections.Add(new T6MeshSection(firstIndex + offset * 3, count * 3, material));
                lod.SectionVisibility.Add(dependency with { RigidBone = bone });
            }
        }
    }

    static int BoneIndex(LoadedZone zone, string modelName, int numBones, ushort byteOffset)
    {
        int bone = byteOffset >> BoneOffsetShift;
        if (bone >= numBones || (byteOffset & ((1 << BoneOffsetShift) - 1)) != 0)
            throw new InvalidDataException($"XModel {modelName}: bone offset {byteOffset} outside {numBones} bones");
        return bone;
    }

    static T6SkinVertex Vertex(LoadedZone zone, uint verts, int index, int influences, ReadOnlySpan<int> bones,
        ReadOnlySpan<float> weights, T6WorldStats stats)
    {
        uint v = verts + (uint)index * L.GfxPackedVertex.Size;
        Vector3 position = T6WorldGeometry.Vec3(zone, v + L.GfxPackedVertex.xyz);
        Vector3 normal = T6WorldGeometry.DecodeUnitVec(zone.U32(v + L.GfxPackedVertex.normal));
        float length = normal.Length();
        if (length > 0)
            normal /= length;
        else
            ++stats.ZeroLengthNormals;
        uint packedUv = zone.U32(v + L.GfxPackedVertex.texCoord);
        var uv = new Vector2(T6WorldGeometry.DecodeTexCoord((ushort)(packedUv & 0xFFFF), stats),
            T6WorldGeometry.DecodeTexCoord((ushort)(packedUv >> 16), stats));
        return new T6SkinVertex(position, normal, uv, influences, bones[0], bones[1], bones[2], bones[3],
            weights[0], weights[1], weights[2], weights[3],
            DecodeSourceTangent(zone.U32(v + L.GfxPackedVertex.tangent),
                zone.F32(v + L.GfxPackedVertex.binormalSign)),
            (byte)zone.U32(v + L.GfxPackedVertex.color), (byte)(zone.U32(v + L.GfxPackedVertex.color) >> 8),
            (byte)(zone.U32(v + L.GfxPackedVertex.color) >> 16), (byte)(zone.U32(v + L.GfxPackedVertex.color) >> 24));
    }

    // Original mc lprobe VS C435F796... emits +Sign(position.w) * cross(N,T).
    // DXBC lt true is -1, so iadd(negativeComparison, -positiveComparison) is +Sign.
    // Ferrite also uses cross(N,T); retain the packed vector's magnitude until shading.
    internal static Vector4 DecodeSourceTangent(uint packed, float binormalSign)
    {
        if (binormalSign is not (-1f or 1f))
            throw new InvalidDataException("skeletal source binormal sign must be exactly -1 or +1");
        Vector3 tangent = T6WorldGeometry.DecodeUnitVec(packed);
        if (tangent == Vector3.Zero)
            throw new InvalidDataException("skeletal source tangent is zero");
        return new Vector4(tangent, binormalSign);
    }

    /// <summary>Hamilton product a * b (xyzw): the rotation b followed by a (CalcSkelNonRootBones composes parent * local).</summary>
    internal static Quaternion Multiply(Quaternion a, Quaternion b) => new(
        a.W * b.X + a.X * b.W + a.Y * b.Z - a.Z * b.Y,
        a.W * b.Y - a.X * b.Z + a.Y * b.W + a.Z * b.X,
        a.W * b.Z + a.X * b.Y - a.Y * b.X + a.Z * b.W,
        a.W * b.W - a.X * b.X - a.Y * b.Y - a.Z * b.Z);

    /// <summary>Rotates v by q (q v q*).</summary>
    internal static Vector3 Rotate(Quaternion q, Vector3 v)
    {
        var u = new Vector3(q.X, q.Y, q.Z);
        Vector3 t = 2 * Vector3.Cross(u, v);
        return v + q.W * t + Vector3.Cross(u, t);
    }
}
