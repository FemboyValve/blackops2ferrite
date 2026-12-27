using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Ferrite.Managed;
using T6.Content;
using T6.Content.Loader;

// direct-meshes <install> [map] [--name x] [--zombies=<group>]: the direct skeletal mesh writer (T6ContentPlugin.DirectMeshes) against the
// KJ01 document it replaces. Every XModel of the resident zones (and the level, when a map is given) is extracted,
// planned and written into in-memory destinations; the plan and the streams must describe exactly what the KJ01
// document of the same model says: bone count, material slots, per LOD the screen size, every vertex (position,
// normal, texture coordinate, tangent as the same float bits), the colours, the skin (the document's pairs packed by
// the layout's packer), the indices and the sections. The engine builds one model from either form with the same code
// (FerriteNeutralSkeletalConverterTests proves that half), so equal content here is an equal model. Every byte must be
// marked written. Exits non-zero on any mismatch.
internal static class DirectMeshCommand
{
    sealed class MemorySession(byte[][] regions) : IDirectAssetSession
    {
        public readonly long[] Written = new long[regions.Length];
        public int RegionCount => regions.Length;
        public Span<byte> Bytes(int region) => regions[region];
        public DirectRegionInfo Info(int region) =>
            new(DirectRegionPlacement.ResidentCpu, DirectRegionAccess.ReadWrite, 0, 0, 0, 1);
        public void MarkWritten(int region, long offset, long bytes)
        {
            if (offset != 0 || bytes != regions[region].Length || Written[region] != 0)
                throw new InvalidOperationException($"region {region}: expected one mark covering the region");
            Written[region] = bytes;
        }
        public bool IsCancelled => false;
    }

    public static int Run(string[] args)
    {
        if (args.Length < 1)
        {
            Console.Error.WriteLine("usage: T6ContentTests direct-meshes <install> [map] [--name <substring>] [--zombies=<group>]");
            return 2;
        }
        string install = args[0];
        string? map = null, filter = null, zombiesGroup = null;
        for (int i = 1; i < args.Length; ++i)
        {
            if (args[i] == "--name" && i + 1 < args.Length) filter = args[++i];
            else if (args[i].StartsWith("--zombies=", StringComparison.Ordinal)) zombiesGroup = args[i]["--zombies=".Length..];
            else map = args[i];
        }
        var profile = zombiesGroup != null ? T6ModeProfile.Zombies : T6ModeProfile.Multiplayer;
        string language = zombiesGroup != null ? T6ContentPlugin.LocalizationLanguage(install, profile, out _) ?? "english" : TestInstall.Language(install);
        using var images = zombiesGroup != null ? T6ImageSource.ForStaticInspection(install, language, profile) : new T6ImageSource(install, language);
        using var database = new XAssetDatabase(install, language, profile) { PackRegistry = images };
        // A Zombies level (--zombies=<group>) loads as a static inspection: no sound owner, no gameplay.
        if (zombiesGroup != null) database.ConfigureClientSoundAssetRegistration(false);
        database.LoadMpResidentZones();
        if (map != null && zombiesGroup != null) database.LoadZombiesInspectionLevel(map, zombiesGroup);
        else if (map != null) database.LoadMpLevel(map);
        var zone = database.Zones.Last();
        var failed = new List<string>();
        int models = 0, direct = 0, notDirect = 0, coloured = 0, unextractable = 0;
        int resolveDirect = 0, collision = 0, collisionDirect = 0;
        long bytes = 0, documentBytes = 0;
        var watch = Stopwatch.StartNew();
        TimeSpan writeTime = TimeSpan.Zero, documentTime = TimeSpan.Zero;
        foreach (var entry in database.AssetsOfType(XAssetType.XModel).OrderBy(e => e.Name, StringComparer.Ordinal))
        {
            string name = entry.Name.TrimStart(',');
            if (filter != null && !name.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
            if (database.IsDefault(XAssetType.XModel, name)) continue;
            // Resolve names a mesh direct exactly when the planner takes it (HasDirectMeshForm), so no request makes a
            // direct capture the planner then refuses.
            bool resolvedDirect = T6SkeletalExtractor.HasDirectMeshForm(zone, entry.Header);
            bool planned = false;
            try
            {
                T6SkeletalModel candidate = T6SkeletalExtractor.Extract(zone, entry.Header);
                planned = candidate.Lods.Count != 0 && candidate.Bones.Count is >= 1 and <= 256 &&
                    T6ContentPlugin.PlanSkeletalMesh(candidate, default) is not null;
            }
            catch (Exception) { planned = false; }
            if (resolvedDirect != planned)
                failed.Add($"{name}: Resolve would name it {(resolvedDirect ? "direct" : "not direct")} but the planner " +
                    $"{(planned ? "plans" : "refuses")} it");
            if (resolvedDirect) ++resolveDirect;
            if (name.StartsWith("collision", StringComparison.OrdinalIgnoreCase)) { ++collision; if (resolvedDirect) ++collisionDirect; }
            T6SkeletalModel model;
            try { model = T6SkeletalExtractor.Extract(zone, entry.Header); }
            catch (Exception) { ++unextractable; continue; } // not this command's subject (the models command reports it)
            ++models;
            if (model.Lods.Count == 0 || model.Bones.Count is < 1 or > 256) { ++notDirect; continue; }
            byte[] document;
            var documentWatch = Stopwatch.StartNew();
            try { document = T6ContentPlugin.WriteSkeletalMeshDocument(model, "models/direct_mesh_check"); }
            catch (InvalidDataException)
            {
                // What the document writer refuses, the direct planner must refuse the same way.
                try
                {
                    T6ContentPlugin.PlanSkeletalMesh(model, default);
                    failed.Add($"{name}: the document writer refuses the model but the direct planner accepts it");
                }
                catch (InvalidDataException) { }
                ++notDirect;
                continue;
            }
            documentTime += documentWatch.Elapsed;
            DirectAssetPlan? plan;
            try { plan = T6ContentPlugin.PlanSkeletalMesh(model, default); }
            catch (Exception error) { failed.Add($"{name}: plan: {error.Message}"); continue; }
            // validate_mesh_runtime_desc: LOD screen sizes strictly descending (the engine refuses the declaration otherwise).
            if (plan != null)
                for (int level = 1; level < plan.MeshLods.Length; ++level)
                    if (!(plan.MeshLods[level].ScreenSize < plan.MeshLods[level - 1].ScreenSize))
                    {
                        failed.Add($"{name}: LOD {level} screen size {plan.MeshLods[level].ScreenSize:R} does not descend from {plan.MeshLods[level - 1].ScreenSize:R}");
                        break;
                    }
            if (filter != null && plan != null)
            {
                // The declaration the engine validates (validate_mesh_runtime_desc), one line per LOD.
                Console.WriteLine($"{name}: bones={model.Bones.Count} materials={model.Materials.Count} radius={model.Radius} lods={plan.MeshLods.Length}");
                for (int level = 0; level < plan.MeshLods.Length; ++level)
                {
                    var lod = plan.MeshLods[level];
                    var src = model.Lods[level];
                    Console.WriteLine($"  lod {level}: distance={src.Distance} screen={lod.ScreenSize:R} flags=0x{lod.Flags:x} " +
                        $"vertices={lod.VertexCount} indices={lod.IndexCount} sections={lod.SectionCount} " +
                        $"[{string.Join(" ", src.Sections.Select(s => $"{s.FirstIndex}+{s.IndexCount}:{s.Material}"))}]");
                }
            }
            if (plan is null)
            {
                if (model.Lods.Any(lod => lod.Vertices.Count != 0))
                    failed.Add($"{name}: a model with vertices was not planned");
                ++notDirect;
                continue;
            }
            var regions = new byte[plan.Regions.Length][];
            for (int index = 0; index < regions.Length; ++index) regions[index] = new byte[plan.Regions[index].Bytes];
            var session = new MemorySession(regions);
            var writeWatch = Stopwatch.StartNew();
            try { T6ContentPlugin.WriteSkeletalMeshStreams(model, plan.MeshLods, new DirectAssetWriter(session, plan)); }
            catch (Exception error) { failed.Add($"{name}: write: {error.Message}"); continue; }
            writeTime += writeWatch.Elapsed;
            string? difference = Compare(document, plan, regions, session);
            if (difference != null) failed.Add($"{name}: {difference}");
            ++direct;
            if (plan.MeshLods.Any(lod => (lod.Flags & RuntimeMeshLayout.LodHasColors) != 0)) ++coloured;
            bytes += regions.Sum(region => (long)region.Length);
            documentBytes += document.Length;
        }
        Console.WriteLine($"{models} skeletal models: {direct} direct ({coloured} with a colour stream), {notDirect} not direct, " +
            $"{unextractable} not extractable, {watch.Elapsed.TotalSeconds:0.0}s");
        Console.WriteLine($"  direct streams {bytes / 1048576.0:0.0} MiB written in {writeTime.TotalMilliseconds:0} ms; " +
            $"KJ01 documents {documentBytes / 1048576.0:0.0} MiB written in {documentTime.TotalMilliseconds:0} ms");
        Console.WriteLine($"  Resolve names {resolveDirect} direct; collision models {collision}, named direct {collisionDirect}");
        foreach (string failure in failed.Take(40)) Console.WriteLine($"FAILED: {failure}");
        Console.WriteLine(failed.Count == 0 && direct != 0 ? "direct-meshes: PASS" : $"direct-meshes: {failed.Count} FAILED ({direct} direct)");
        return failed.Count == 0 && direct != 0 ? 0 : 1;
    }

    // Null when the plan and the written streams say what the KJ01 document says.
    static string? Compare(byte[] documentBytes, DirectAssetPlan plan, byte[][] regions, MemorySession session)
    {
        using JsonDocument document = JsonDocument.Parse(documentBytes);
        JsonElement root = document.RootElement;
        ReadOnlySpan<byte> descriptor = plan.Descriptor;
        ReadOnlySpan<uint> header = MemoryMarshal.Cast<byte, uint>(descriptor[..32]);
        JsonElement lods = root.GetProperty("lods");
        if (plan.Kind != RuntimeAssetKind.SkeletalMesh || plan.LayoutVersion != 1) return "not a skeletal mesh layout v1 plan";
        if (header[0] != root.GetProperty("boneCount").GetUInt32()) return "bone count differs";
        if (header[1] != (uint)lods.GetArrayLength() || header[1] != (uint)plan.MeshLods.Length) return "LOD count differs";
        if (header[3] != RuntimeMeshLayout.AuthoredTangents) return "the document carries tangents; the plan must say authored";
        if (BitConverter.UInt32BitsToSingle(header[4]) != 0.1f) return "LOD hysteresis is not the engine default the document implies";
        if (header[5] != 0 || header[6] != 0 || header[7] != 0) return "a skeletal mesh has no collision and no reserved field set";
        if (plan.MeshCollisionRegion != -1) return "a skeletal mesh plan declares a collision region";
        string[] slots = [.. root.GetProperty("materialSlots").EnumerateArray().Select(slot => slot.GetString()!)];
        if (!slots.SequenceEqual(plan.References, StringComparer.Ordinal)) return "material slots differ";
        ReadOnlySpan<MeshRuntimeLod> planLods = MemoryMarshal.Cast<byte, MeshRuntimeLod>(
            descriptor.Slice(32, plan.MeshLods.Length * 32));
        ReadOnlySpan<MeshRuntimeSection> planSections = MemoryMarshal.Cast<byte, MeshRuntimeSection>(
            descriptor[(32 + plan.MeshLods.Length * 32)..]);
        if (header[2] != (uint)planSections.Length) return "section count differs from the descriptor size";
        int sectionCursor = 0, regionCount = 0;
        Span<uint> bones = stackalloc uint[8];
        Span<float> weights = stackalloc float[8];
        for (int level = 0; level < planLods.Length; ++level)
        {
            JsonElement lod = lods[level];
            MeshRuntimeLod planLod = planLods[level];
            if (!planLod.Equals(plan.MeshLods[level])) return $"LOD {level}: the descriptor and the plan's LOD table differ";
            JsonElement vertices = lod.GetProperty("vertices"), tangents = lod.GetProperty("tangents"),
                colors = lod.GetProperty("vertexColors"), skin = lod.GetProperty("skin"), indices = lod.GetProperty("indices"),
                sections = lod.GetProperty("sections");
            if (planLod.ScreenSize != lod.GetProperty("screenSize").GetSingle()) return $"LOD {level}: screen size differs";
            bool documentCullOut = level == planLods.Length - 1 && document.RootElement.TryGetProperty("lodCullOut", out var cullOut) &&
                cullOut.ValueKind == JsonValueKind.True;
            if (((planLod.Flags & RuntimeMeshLayout.LodCullBelowScreenSize) != 0) != documentCullOut)
                return $"LOD {level}: the cull-out flag does not match the document's lodCullOut";
            if (planLod.VertexCount != (uint)vertices.GetArrayLength() || planLod.IndexCount != (uint)indices.GetArrayLength() ||
                planLod.SectionCount != (uint)sections.GetArrayLength())
                return $"LOD {level}: counts differ";
            int s = 0;
            foreach (JsonElement section in sections.EnumerateArray())
            {
                MeshRuntimeSection planSection = planSections[sectionCursor + s++];
                if (planSection.FirstIndex != section.GetProperty("firstIndex").GetUInt32() ||
                    planSection.IndexCount != section.GetProperty("indexCount").GetUInt32() ||
                    planSection.MaterialSlot != section.GetProperty("materialSlot").GetUInt32() || planSection.Reserved != 0)
                    return $"LOD {level}: section {s - 1} differs";
            }
            sectionCursor += s;
            if (planLod.VertexCount == 0)
            {
                if (RuntimeMeshLayout.RegionIndex(plan.MeshLods, true, level, RuntimeMeshStream.Local) != -1)
                    return $"LOD {level}: an empty LOD declares a region";
                continue;
            }
            bool anyColor = false;
            foreach (JsonElement color in colors.EnumerateArray())
                anyColor |= color[0].GetByte() != 255 || color[1].GetByte() != 255 || color[2].GetByte() != 255 || color[3].GetByte() != 255;
            bool planColors = (planLod.Flags & RuntimeMeshLayout.LodHasColors) != 0;
            if (anyColor != planColors) return $"LOD {level}: the colour stream flag does not match the document's colours";
            int localIndex = RuntimeMeshLayout.RegionIndex(plan.MeshLods, true, level, RuntimeMeshStream.Local);
            int skinIndex = RuntimeMeshLayout.RegionIndex(plan.MeshLods, true, level, RuntimeMeshStream.Skin);
            int colorIndex = RuntimeMeshLayout.RegionIndex(plan.MeshLods, true, level, RuntimeMeshStream.Color);
            int indexIndex = RuntimeMeshLayout.RegionIndex(plan.MeshLods, true, level, RuntimeMeshStream.Index);
            regionCount += planColors ? 4 : 3;
            if (localIndex < 0 || skinIndex != localIndex + 1 || (colorIndex >= 0) != planColors || indexIndex != localIndex + (planColors ? 3 : 2))
                return $"LOD {level}: region indices are not Local, Skin, [Color], Index";
            foreach (int region in planColors ? new[] { localIndex, skinIndex, colorIndex, indexIndex } : [localIndex, skinIndex, indexIndex])
                if (session.Written[region] != regions[region].Length) return $"LOD {level}: region {region} was not marked written";
            ReadOnlySpan<RuntimeMeshLocalVertex> local = MemoryMarshal.Cast<byte, RuntimeMeshLocalVertex>(regions[localIndex]);
            ReadOnlySpan<RuntimeMeshSkinVertex> written = MemoryMarshal.Cast<byte, RuntimeMeshSkinVertex>(regions[skinIndex]);
            ReadOnlySpan<uint> writtenIndices = MemoryMarshal.Cast<byte, uint>(regions[indexIndex]);
            if (local.Length != planLod.VertexCount || written.Length != planLod.VertexCount || writtenIndices.Length != planLod.IndexCount ||
                (planColors && regions[colorIndex].Length != planLod.VertexCount * 4))
                return $"LOD {level}: a stream has the wrong size";
            for (int i = 0; i < local.Length; ++i)
            {
                JsonElement v = vertices[i], t = tangents[i];
                RuntimeMeshLocalVertex w = local[i];
                if (!Same(w.PositionX, v[0]) || !Same(w.PositionY, v[1]) || !Same(w.PositionZ, v[2]) || !Same(w.NormalX, v[3]) ||
                    !Same(w.NormalY, v[4]) || !Same(w.NormalZ, v[5]) || !Same(w.TexCoordU, v[6]) || !Same(w.TexCoordV, v[7]) ||
                    !Same(w.TangentX, t[0]) || !Same(w.TangentY, t[1]) || !Same(w.TangentZ, t[2]) || !Same(w.TangentW, t[3]))
                    return $"LOD {level}: vertex {i} differs";
                JsonElement pairs = skin[i];
                int count = pairs.GetArrayLength() / 2;
                for (int k = 0; k < count; ++k)
                {
                    bones[k] = pairs[k * 2].GetUInt32();
                    weights[k] = pairs[k * 2 + 1].GetSingle();
                }
                if (!RuntimeMeshSkinVertex.Pack(bones[..count], weights[..count], out RuntimeMeshSkinVertex expected) ||
                    !expected.Equals(written[i]))
                    return $"LOD {level}: vertex {i} skin differs";
                if (planColors)
                {
                    JsonElement c = colors[i];
                    ReadOnlySpan<byte> rgba = regions[colorIndex].AsSpan(i * 4, 4);
                    if (rgba[0] != c[0].GetByte() || rgba[1] != c[1].GetByte() || rgba[2] != c[2].GetByte() || rgba[3] != c[3].GetByte())
                        return $"LOD {level}: vertex {i} colour differs";
                }
            }
            int n = 0;
            foreach (JsonElement index in indices.EnumerateArray())
                if (writtenIndices[n++] != index.GetUInt32()) return $"LOD {level}: index {n - 1} differs";
        }
        if (sectionCursor != planSections.Length) return "the descriptor has sections no LOD owns";
        if (regionCount != regions.Length) return "the plan declares regions no LOD owns";
        return null;
    }

    // The same float: the document's shortest round-trip text parses to the bits that were written.
    static bool Same(float written, JsonElement text) =>
        BitConverter.SingleToUInt32Bits(written) == BitConverter.SingleToUInt32Bits(text.GetSingle()) ||
        (written == 0f && text.GetSingle() == 0f); // -0 prints as "-0" and parses back; either zero is the same value
}
