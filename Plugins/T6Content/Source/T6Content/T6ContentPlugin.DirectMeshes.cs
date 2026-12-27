using System.Runtime.InteropServices;
using Ferrite.Managed;
using T6.Content.Loader;

namespace T6.Content;

// Direct skeletal meshes (docs/direct_asset_load_api.md 6.3, 12.1). The mesh of a skeletal model is written as the
// engine's skeletal mesh runtime image: per LOD, the vertex streams and the index stream of the whole LOD, with the
// section table, instead of a KJ01 document. The engine builds the same model from either (it runs the same
// construction on both), so the two paths are interchangeable per request. Tokens, digests and the Deferred rules are
// those of direct textures (T6ContentPlugin.DirectTextures.cs).
public sealed partial class T6ContentPlugin
{
    /// <summary>Bumped whenever the direct mesh writer's output changes for the same source.</summary>
    internal const uint DirectMeshWriterVersion = 3; // Neutral counter-clockwise triangle winding for place_primitive.

    static ExternalContentDigest DirectMeshDigest(ExternalContentDigest product) =>
        new ExternalContentDigestBuilder().Field("t6content.direct-skeletal-mesh").Value(DirectMeshWriterVersion)
            .Digest(product).Finish();

    // The planned mesh: the extracted model and, per LOD, whether it carries a colour stream.
    sealed record DirectMeshState(T6SkeletalModel Model, bool[] LodHasColors);

    /// <summary>
    /// Whether a skeletal mesh request names a model that has a direct mesh form
    /// (<see cref="T6SkeletalExtractor.HasDirectMeshForm"/>). Called by Resolve under gate_ once a product digest exists,
    /// so the level's zone set is loaded.
    /// </summary>
    bool HasDirectMeshForm(ExternalContentRequest request)
    {
        if (!TryParseSkeletalIdentity(request.Identity, out SkeletalTarget skeletal) || zone_ is not { IsLoaded: true } zone ||
            database_ is null || database_.IsDefault(XAssetType.XModel, skeletal.Model) ||
            zone.Database.Find(XAssetType.XModel, skeletal.Model) is not { } entry)
            return false;
        return T6SkeletalExtractor.HasDirectMeshForm(zone, entry.Header);
    }

    DirectPlanStatus PlanDirectSkeletalMesh(ExternalContentRequest request, DirectResolution resolved,
        DirectLoadCapabilities capabilities, out DirectAssetPlan? plan)
    {
        plan = null;
        if (capabilities.SkeletalMeshLayoutVersion != 1) return DirectPlanStatus.NotDirect;
        lock (gate_)
        {
            try
            {
                Target target = Classify(request);
                if (target.Kind != TargetKind.SkeletalMesh || !TryParseSkeletalIdentity(target.Key, out SkeletalTarget skeletal))
                    return DirectPlanStatus.NotDirect;
                // The token names a source state: if another zone set is loaded now, the product differs.
                if (ProductDigest(request, target, null) is not { } digest || DirectMeshDigest(digest) != resolved.Digest)
                    return DirectPlanStatus.Deferred;
                T6SkeletalModel? model = SkeletalModel(skeletal.Model, out LoadedZone zone);
                if (model is null || model.Lods.Count == 0 || model.Bones.Count is < 1 or > 256)
                    return DirectPlanStatus.NotDirect; // the neutral path gives the authoritative answer
                PublishSkeletalMaterials(model, zone);
                plan = PlanSkeletalMesh(model, resolved.Digest);
                return plan is null ? DirectPlanStatus.NotDirect : DirectPlanStatus.Planned;
            }
            catch (DeferredCaptureException) { return DirectPlanStatus.Deferred; }
            catch (Exception error)
            {
                LastFailure = Describe(error);
                return DirectPlanStatus.NotDirect;
            }
        }
    }

    /// <summary>
    /// The runtime layout of a skeletal model's mesh, with the same topology checks as the KJ01 writer. Null when no
    /// LOD has a vertex.
    /// </summary>
    internal static DirectAssetPlan? PlanSkeletalMesh(T6SkeletalModel model, ExternalContentDigest digest)
    {
        var slotOf = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < model.Materials.Count; ++i)
            slotOf[model.Materials[i]] = (uint)i;
        float[] screenSizes = LodScreenSizes(model);
        var lods = new MeshRuntimeLod[model.Lods.Count];
        var sections = new List<MeshRuntimeSection>();
        var hasColors = new bool[model.Lods.Count];
        for (int level = 0; level < model.Lods.Count; ++level)
        {
            T6SkeletalLod lod = model.Lods[level];
            if (lod.Sections.Count == 0 &&
                (lod.Vertices.Count != 0 || lod.Indices.Count != 0 || lod.UnsupportedSurfaceCount != 0 ||
                 lod.AuthoredSurfaceCount != lod.NonRenderableSurfaceCount))
                throw new InvalidDataException($"skeletal model '{model.Name}' LOD {level} has unavailable render topology");
            if (lod.SectionVisibility.Count != lod.Sections.Count)
                throw new InvalidDataException($"skeletal model '{model.Name}' LOD {level} has mismatched section visibility topology");
            foreach (T6MeshSection section in lod.Sections)
            {
                if (section.IndexCount == 0 || section.IndexCount % 3 != 0 ||
                    (ulong)section.FirstIndex + section.IndexCount > (ulong)lod.Indices.Count)
                    throw new InvalidDataException($"skeletal model '{model.Name}' LOD {level} has an invalid authored section range");
                sections.Add(new MeshRuntimeSection
                {
                    FirstIndex = section.FirstIndex, IndexCount = section.IndexCount, MaterialSlot = slotOf[section.Material],
                });
            }
            // A colour stream only when a vertex is not opaque white (what the engine's model stores).
            foreach (T6SkinVertex v in lod.Vertices)
                if (v.R != 255 || v.G != 255 || v.B != 255 || v.A != 255) { hasColors[level] = true; break; }
            lods[level] = new MeshRuntimeLod
            {
                ScreenSize = screenSizes[level], VertexCount = (uint)lod.Vertices.Count, IndexCount = (uint)lod.Indices.Count,
                SectionCount = (uint)lod.Sections.Count,
                // The last LOD's threshold is the retail cull-out (the KJ01 lodCullOut, LodScreenSizes).
                Flags = (hasColors[level] ? RuntimeMeshLayout.LodHasColors : 0u) |
                    (level == model.Lods.Count - 1 ? RuntimeMeshLayout.LodCullBelowScreenSize : 0u),
            };
        }
        string[] materials = [.. model.Materials.Select(MaterialIdentity)];
        // The KJ01 document always carries authored tangents and leaves the LOD hysteresis at the engine default.
        return DirectAssetPlan.SkeletalMesh((uint)model.Bones.Count, authoredTangents: true, lodHysteresis: 0.1f, lods,
            CollectionsMarshal.AsSpan(sections), materials, digest, new DirectMeshState(model, hasColors));
    }

    static void WriteDirectSkeletalMesh(DirectAssetPlan plan, DirectAssetWriter writer)
    {
        var state = plan.State as DirectMeshState
            ?? throw new ArgumentException("The plan was not made by this plugin", nameof(plan));
        using (T6ContentLoadingProfile.Measure("direct-mesh-write"))
            WriteSkeletalMeshStreams(state.Model, plan.MeshLods, writer);
    }

    /// <summary>Writes every stream of a planned skeletal mesh into its destination, once.</summary>
    internal static void WriteSkeletalMeshStreams(T6SkeletalModel model, ReadOnlySpan<MeshRuntimeLod> lods,
        DirectAssetWriter writer)
    {
        Span<uint> bones = stackalloc uint[4];
        Span<float> weights = stackalloc float[4];
        for (int level = 0; level < model.Lods.Count; ++level)
        {
            T6SkeletalLod lod = model.Lods[level];
            if (lod.Vertices.Count == 0) continue;
            int localIndex = RuntimeMeshLayout.RegionIndex(lods, true, level, RuntimeMeshStream.Local);
            int skinIndex = RuntimeMeshLayout.RegionIndex(lods, true, level, RuntimeMeshStream.Skin);
            int colorIndex = RuntimeMeshLayout.RegionIndex(lods, true, level, RuntimeMeshStream.Color);
            int indexIndex = RuntimeMeshLayout.RegionIndex(lods, true, level, RuntimeMeshStream.Index);
            Span<RuntimeMeshLocalVertex> local = MemoryMarshal.Cast<byte, RuntimeMeshLocalVertex>(writer.Region(localIndex).Bytes);
            Span<RuntimeMeshSkinVertex> skin = MemoryMarshal.Cast<byte, RuntimeMeshSkinVertex>(writer.Region(skinIndex).Bytes);
            Span<byte> color = colorIndex >= 0 ? writer.Region(colorIndex).Bytes : default;
            Span<uint> indices = MemoryMarshal.Cast<byte, uint>(writer.Region(indexIndex).Bytes);
            if (local.Length != lod.Vertices.Count || skin.Length != lod.Vertices.Count || indices.Length != lod.Indices.Count ||
                (colorIndex >= 0 && color.Length != lod.Vertices.Count * 4))
                throw new InvalidDataException($"skeletal model '{model.Name}' LOD {level}: destinations do not match the plan");
            for (int i = 0; i < lod.Vertices.Count; ++i)
            {
                T6SkinVertex v = lod.Vertices[i];
                if (!Finite(v.Position) || !Finite(v.Normal) || !float.IsFinite(v.TexCoord.X) || !float.IsFinite(v.TexCoord.Y))
                    throw new InvalidDataException($"skeletal model '{model.Name}' lod {level} vertex {i} is not finite");
                if (!float.IsFinite(v.Tangent.X) || !float.IsFinite(v.Tangent.Y) || !float.IsFinite(v.Tangent.Z) ||
                    !float.IsFinite(v.Tangent.W))
                    throw new InvalidDataException("skeletal tangent is not finite");
                local[i] = new RuntimeMeshLocalVertex
                {
                    PositionX = v.Position.X, PositionY = v.Position.Y, PositionZ = v.Position.Z,
                    NormalX = v.Normal.X, NormalY = v.Normal.Y, NormalZ = v.Normal.Z,
                    TangentX = v.Tangent.X, TangentY = v.Tangent.Y, TangentZ = v.Tangent.Z, TangentW = v.Tangent.W,
                    TexCoordU = v.TexCoord.X, TexCoordV = v.TexCoord.Y,
                };
                for (int k = 0; k < v.InfluenceCount; ++k)
                {
                    bones[k] = checked((uint)v.Bone(k));
                    weights[k] = v.Weight(k);
                }
                if (!RuntimeMeshSkinVertex.Pack(bones[..v.InfluenceCount], weights[..v.InfluenceCount], out skin[i]))
                    throw new InvalidDataException($"skeletal model '{model.Name}' lod {level} vertex {i} has no valid skin weight");
                if (colorIndex >= 0)
                {
                    color[i * 4] = v.R; color[i * 4 + 1] = v.G; color[i * 4 + 2] = v.B; color[i * 4 + 3] = v.A;
                }
            }
            WriteNeutralTriangleIndices(indices, lod.Indices, lod.Vertices.Count, $"skeletal model '{model.Name}'");
            writer.MarkWritten(localIndex, 0, (long)lod.Vertices.Count * RuntimeMeshLayout.LocalStride);
            writer.MarkWritten(skinIndex, 0, (long)lod.Vertices.Count * RuntimeMeshLayout.SkinStride);
            if (colorIndex >= 0) writer.MarkWritten(colorIndex, 0, (long)lod.Vertices.Count * RuntimeMeshLayout.ColorStride);
            writer.MarkWritten(indexIndex, 0, (long)lod.Indices.Count * RuntimeMeshLayout.IndexStride);
        }
    }
}
