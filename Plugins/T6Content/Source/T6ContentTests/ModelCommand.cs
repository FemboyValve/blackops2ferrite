using System.Numerics;
using T6.Content;
using T6.Content.Loader;

// models <install> [map] [--name <xmodel>]... [--all] [--list <substring>]: decodes XModels of the retail database as
// skeletal models (T6SkeletalExtractor) and checks them against the retail data they came from:
//   * the bind pose composed from XModel.quats / trans (parent-relative) reproduces XModel.baseMat (model space), for the
//     3-float trans stride the runtime reads and the 4-float stride the zone loader streams;
//   * every vertex's influence weights sum to one and its bones exist; every index is in range; LOD surface ranges.
// Without --name: the first skinned models found plus every model whose name contains a --list substring. --all decodes
// every XModel of the database and prints the aggregate (failures are listed, the exit code is 1 on any).
internal static class ModelCommand
{
    public static int Run(string[] args)
    {
        if (args.Length < 1)
        {
            Console.Error.WriteLine("usage: T6ContentTests models <install> [map] [--name <xmodel>]... [--all] [--list <substring>]");
            return 2;
        }
        string install = args[0];
        var names = new List<string>();
        var lists = new List<string>();
        bool all = false;
        var animFilters = new List<string>();
        var weaponFilters = new List<string>();
        int animLimit = 12;
        string? map = null;
        for (int i = 1; i < args.Length; ++i)
        {
            if (args[i] == "--name" && i + 1 < args.Length) names.Add(args[++i]);
            else if (args[i] == "--list" && i + 1 < args.Length) lists.Add(args[++i]);
            else if (args[i] == "--all") all = true;
            else if (args[i] == "--anim" && i + 1 < args.Length) animFilters.Add(args[++i]);
            else if (args[i] == "--anim-limit" && i + 1 < args.Length) animLimit = int.Parse(args[++i]);
            else if (args[i] == "--anim-prefixes" || args[i] == "--types" || args[i] == "--weapon-sweep") { }
            else if (args[i] == "--raw" && i + 1 < args.Length) ++i;
            else if (args[i] == "--dump-raw" && i + 2 < args.Length) i += 2;
            else if (args[i] == "--weapons" && i + 1 < args.Length) weaponFilters.Add(args[++i]);
            else map = args[i];
        }
        string language = TestInstall.Language(install);
        using var images = new T6ImageSource(install, language);
        using var database = new XAssetDatabase(install, language) { PackRegistry = images };
        database.LoadMpResidentZones();
        if (map is not null)
            database.LoadMpLevel(map);
        var zone = database.Zones.Last();
        var models = database.AssetsOfType(XAssetType.XModel).OrderBy(e => e.Name, StringComparer.Ordinal).ToList();
        Console.WriteLine($"{models.Count} XModels, {database.AssetsOfType(XAssetType.XAnimParts).Count()} XAnimParts");
        for (int i = 0; i < args.Length - 1; ++i)
            if (args[i] == "--raw")
                foreach (var e in database.AssetsOfType(XAssetType.RawFile).Where(r => r.Name.Contains(args[i + 1], StringComparison.OrdinalIgnoreCase)).OrderBy(r => r.Name, StringComparer.Ordinal).Take(80))
                    Console.WriteLine($"  rawfile {e.Name} ({e.DefiningZone})");
        for (int i = 0; i < args.Length - 2; ++i)
            if (args[i] == "--dump-raw" && database.Find(XAssetType.RawFile, args[i + 1]) is { } raw)
            {
                int length = zone.I32(raw.Header + L.RawFile.len);
                File.WriteAllBytes(args[i + 2], zone.Bytes(zone.U32(raw.Header + L.RawFile.buffer), length).ToArray());
                Console.WriteLine($"  dumped {raw.Name}: {length} bytes -> {args[i + 2]}");
            }
        if (args.Contains("--types"))
            foreach (XAssetType type in Enum.GetValues<XAssetType>().Where(t => t != XAssetType.Count))
                Console.WriteLine($"  {type}: {database.AssetsOfType(type).Count()}");
        if (args.Contains("--anim-prefixes"))
        {
            foreach (var group in database.AssetsOfType(XAssetType.XAnimParts).GroupBy(a => a.Name.Split('_')[0]).OrderByDescending(g => g.Count()).Take(30))
                Console.WriteLine($"  anim prefix {group.Key}: {group.Count()} e.g. {group.First().Name}");
        }
        foreach (string s in lists)
            foreach (var e in models.Where(m => m.Name.Contains(s, StringComparison.OrdinalIgnoreCase)).Take(60))
                Console.WriteLine($"  {e.Name}  ({e.DefiningZone})");

        foreach (string filter in weaponFilters)
            foreach (var variant in database.AssetsOfType(XAssetType.Weapon).Where(v => v.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)).OrderBy(v => v.Name, StringComparer.Ordinal).Take(40))
            {
                uint anims = zone.U32(variant.Header + L.WeaponVariantDef.szXAnims);
                uint def = zone.U32(variant.Header + L.WeaponVariantDef.weapDef);
                // WeaponDef.gunXModel is XModel** (per-camo / attachment-less array, [0] the base), handXModel XModel*.
                string ModelName(uint model) => model == 0 ? "-" : zone.String(zone.U32(model + L.XModel.name));
                uint guns = def == 0 ? 0 : zone.U32(def + L.WeaponDef.gunXModel);
                string gun = guns == 0 ? "-" : ModelName(zone.U32(guns)), hand = def == 0 ? "-" : ModelName(zone.U32(def + L.WeaponDef.handXModel));
                int used = 0;
                for (uint i = 0; anims != 0 && i < T6WeaponAnimFiles.Count; ++i) if (zone.U32(anims + i * 4) != 0) ++used;
                Console.WriteLine($"  weapon {variant.Name}: gun {gun}, hand {hand}, {used} anim slots");
            }
        int failures = 0, decoded = 0;
        long vertices = 0, bonesTotal = 0;
        var histogram = new int[5];
        int maxBones = 0, maxLods = 0;
        var strideWins = new[] { 0, 0, 0 };
        IEnumerable<XAssetEntry> selection = all ? models
            : names.Count > 0 ? models.Where(m => names.Contains(m.Name, StringComparer.OrdinalIgnoreCase)) : models.Take(0);
        foreach (var entry in selection)
        {
            try
            {
                if (entry.IsDefault)
                    continue;
                var model = T6SkeletalExtractor.Extract(zone, entry.Header);
                var problems = Check(zone, entry.Header, model, strideWins);
                ++decoded;
                vertices += model.Lods.Sum(l => l.Vertices.Count);
                bonesTotal += model.Bones.Count;
                maxBones = Math.Max(maxBones, model.Bones.Count);
                maxLods = Math.Max(maxLods, model.Lods.Count);
                for (int i = 1; i < 5; ++i) histogram[i] += model.InfluenceHistogram[i];
                if (!all || problems.Count != 0 || names.Count > 0)
                    Describe(model, problems);
                if (problems.Count != 0)
                {
                    ++failures;
                    if (all) Console.WriteLine($"FAIL {entry.Name}: {problems[0]}");
                }
            }
            catch (Exception e)
            {
                ++failures;
                Console.WriteLine($"FAIL {entry.Name}: {e.GetType().Name}: {e.Message}");
            }
        }
        if (args.Contains("--weapon-sweep"))
            failures += WeaponSweep(zone, database);
        int animFailures = animFilters.Count > 0 && names.Count > 0 ? Animations(zone, database, names[0], animFilters, animLimit) : 0;
        failures += animFailures;
        Console.WriteLine($"decoded {decoded} models, {bonesTotal} bones (max {maxBones}), {vertices} vertices over all LODs (max {maxLods} LODs), " +
            $"influence histogram 1..4 = {histogram[1]}/{histogram[2]}/{histogram[3]}/{histogram[4]}, " +
            $"trans stride matches baseMat: 12-byte {strideWins[0]}, 16-byte {strideWins[1]}, zero arrays (arms) {strideWins[2]}");
        Console.WriteLine(failures == 0 ? "model checks passed" : $"{failures} model check failure(s)");
        return failures == 0 ? 0 : 1;
    }

    static void Describe(T6SkeletalModel model, List<string> problems)
    {
        Console.WriteLine($"{model.Name}: {model.Bones.Count} bones ({model.RootBoneCount} roots), {model.Lods.Count} LOD(s), " +
            $"radius {model.Radius:F2}, {model.Materials.Count} materials, {model.SkippedSurfaces} surfaces skipped");
        for (int l = 0; l < model.Lods.Count; ++l)
        {
            var lod = model.Lods[l];
            Console.WriteLine($"  lod {l}: dist {lod.Distance:F1}, {lod.Sections.Count} sections, {lod.Vertices.Count} vertices, {lod.Indices.Count / 3} triangles");
        }
        Console.WriteLine($"  influences 1..4: {model.InfluenceHistogram[1]}/{model.InfluenceHistogram[2]}/{model.InfluenceHistogram[3]}/{model.InfluenceHistogram[4]}");
        Console.WriteLine("  bones: " + string.Join(", ", model.Bones.Take(16).Select(b => $"{b.Name}<{b.Parent}")) + (model.Bones.Count > 16 ? ", ..." : ""));
        foreach (string p in problems) Console.WriteLine($"  PROBLEM {p}");
    }

    static List<string> Check(LoadedZone zone, uint header, T6SkeletalModel model, int[] strideWins)
    {
        var problems = new List<string>();
        CheckSourceBasis(zone, header, model, problems);
        // The bind pose composed from the parent-relative arrays against baseMat, at both candidate trans strides.
        int numRoot = model.RootBoneCount;
        double[] worst = new double[2];
        uint quats = zone.U32(header + L.XModel.field7_0x10), trans = zone.U32(header + L.XModel.field8_0x14);
        foreach (int strideIndex in new[] { 0, 1 })
        {
            uint stride = strideIndex == 0 ? 12u : 16u;
            var world = new (Vector3 T, Quaternion Q)[model.Bones.Count];
            for (int b = 0; b < model.Bones.Count; ++b)
            {
                var bone = model.Bones[b];
                if (bone.Parent < 0)
                {
                    world[b] = (bone.ModelTranslation, bone.ModelRotation);
                    continue;
                }
                int k = b - numRoot;
                uint t = trans + (uint)k * stride;
                var localT = new Vector3(zone.F32(t), zone.F32(t + 4), zone.F32(t + 8));
                uint q = quats + (uint)k * 8;
                var localQ = Quaternion.Normalize(new Quaternion(zone.I16(q) * T6SkeletalExtractor.QuatScale,
                    zone.I16(q + 2) * T6SkeletalExtractor.QuatScale, zone.I16(q + 4) * T6SkeletalExtractor.QuatScale,
                    zone.I16(q + 6) * T6SkeletalExtractor.QuatScale));
                var parent = world[bone.Parent];
                world[b] = (parent.T + T6SkeletalExtractor.Rotate(parent.Q, localT), Quaternion.Normalize(T6SkeletalExtractor.Multiply(parent.Q, localQ)));
                double dt = (world[b].T - bone.ModelTranslation).Length();
                if (strideIndex == 0 && Environment.GetEnvironmentVariable("T6_MODEL_DEBUG") is { Length: > 0 } && dt > 1e-2)
                    Console.WriteLine($"    bone {b} {bone.Name} parent {bone.Parent}: composed {world[b].T} vs baseMat {bone.ModelTranslation}; local {localT}");
                worst[strideIndex] = Math.Max(worst[strideIndex], dt);
                double dq = 1 - Math.Abs(Quaternion.Dot(world[b].Q, bone.ModelRotation));
                worst[strideIndex] = Math.Max(worst[strideIndex], dq * 100);
            }
        }
        if (worst[0] < 1e-2) ++strideWins[0];
        if (worst[1] < 1e-2) ++strideWins[1];
        if (worst[0] >= 1e-2)
        {
            // XModel.quats / trans reproduce baseMat for every model but the first-person arms, whose translation
            // array is all zero (their bind pose exists only in baseMat; every animation drives every bone).
            bool zeroArrays = model.Bones.Skip(numRoot).All(b => b.ArrayTranslation == Vector3.Zero);
            if (zeroArrays) ++strideWins[2];
            else problems.Add($"bind pose composed from quats/trans (12-byte stride) differs from baseMat by {worst[0]:G4} (16-byte: {worst[1]:G4})");
        }

        foreach (var lod in model.Lods)
        {
            foreach (var v in lod.Vertices)
            {
                float sum = 0;
                for (int i = 0; i < v.InfluenceCount; ++i)
                {
                    sum += v.Weight(i);
                    if (v.Bone(i) < 0 || v.Bone(i) >= model.Bones.Count) problems.Add($"vertex bone {v.Bone(i)} out of range");
                    if (v.Weight(i) < -1e-6f) problems.Add($"negative weight {v.Weight(i)}");
                }
                if (Math.Abs(sum - 1) > 1e-4) { problems.Add($"weights sum to {sum}"); break; }
            }
            foreach (var i in lod.Indices)
                if (i >= lod.Vertices.Count) { problems.Add("index out of range"); break; }
        }
        return problems.Distinct().Take(8).ToList();
    }

    // Read actual packed vertex bytes independently of the extractor. In particular, +12 is
    // the source sign float, not a convention derived from the extracted tangent itself.
    static void CheckSourceBasis(LoadedZone zone, uint header, T6SkeletalModel model, List<string> problems)
    {
        uint surfs = zone.U32(header + L.XModel.surfs);
        uint materials = zone.U32(header + L.XModel.materialHandles);
        long checkedVertices = 0;
        int positive = 0, negative = 0;
        static float Component(ReadOnlySpan<byte> bytes, int shift)
        {
            uint packed = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bytes);
            int value = (int)((packed >> shift) & 1023);
            return (value >= 512 ? value - 1024 : value) / 511f;
        }
        static bool SameBits(float a, float b) => BitConverter.SingleToInt32Bits(a) == BitConverter.SingleToInt32Bits(b);
        for (int l = 0; l < model.Lods.Count; ++l)
        {
            uint lod = header + (uint)L.XModel.lodInfo + (uint)l * L.XModelLodInfo.Size;
            int first = zone.U16(lod + L.XModelLodInfo.surfIndex);
            int count = zone.U16(lod + L.XModelLodInfo.numsurfs);
            int output = 0;
            for (int s = 0; s < count; ++s)
            {
                uint surf = surfs + (uint)(first + s) * L.XSurface.Size;
                uint material = zone.U32(materials + (uint)(first + s) * 4);
                uint verts = zone.U32(surf + L.XSurface.verts0);
                if (zone.U8(material + L.Material.cameraRegion) == 10 ||
                    (zone.U16(surf + L.XSurface.flags) & 1) != 0 || verts == 0 ||
                    zone.U32(surf + L.XSurface.triIndices) == 0 || zone.U16(surf + L.XSurface.triCount) == 0)
                    continue;
                int vertexCount = zone.U16(surf + L.XSurface.vertCount);
                for (int v = 0; v < vertexCount; ++v, ++output)
                {
                    var bytes = zone.Bytes(verts + (uint)v * L.GfxPackedVertex.Size, L.GfxPackedVertex.Size);
                    uint signBits = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(L.GfxPackedVertex.binormalSign, 4));
                    if (signBits is not (0x3f800000u or 0xbf800000u))
                    {
                        problems.Add($"lod {l} vertex {output} unsupported raw sign 0x{signBits:x8}");
                        continue;
                    }
                    if (output >= model.Lods[l].Vertices.Count)
                    {
                        problems.Add($"lod {l} source vertex count exceeds extraction");
                        return;
                    }
                    var vertex = model.Lods[l].Vertices[output];
                    var packedTangent = bytes.Slice(L.GfxPackedVertex.tangent, 4);
                    if (!SameBits(vertex.Tangent.X, Component(packedTangent, 0)) ||
                        !SameBits(vertex.Tangent.Y, Component(packedTangent, 10)) ||
                        !SameBits(vertex.Tangent.Z, Component(packedTangent, 20)) ||
                        (uint)BitConverter.SingleToInt32Bits(vertex.Tangent.W) != signBits)
                        problems.Add($"lod {l} vertex {output} tangent differs from original packed bytes/sign");
                    var color = bytes.Slice(L.GfxPackedVertex.color, 4);
                    if (vertex.R != color[0] || vertex.G != color[1] || vertex.B != color[2] || vertex.A != color[3])
                        problems.Add($"lod {l} vertex {output} color differs from source bytes");
                    ++checkedVertices;
                    if (signBits == 0x3f800000) ++positive; else ++negative;
                }
            }
            if (output != model.Lods[l].Vertices.Count)
                problems.Add($"lod {l} source vertices {output} != extracted {model.Lods[l].Vertices.Count}");
        }
        Console.WriteLine($"  original packed tangent/color bytes: {checkedVertices} vertices, signs +{positive}/-{negative}");
    }

    // The finest LOD skinned with the clip's driven bones at a frame and the bind pose for the rest: the model-space bone
    // transform is parent * local, the skin matrix is that times the inverse of the model-space bind (baseMat).
    static (Vector3 Min, Vector3 Max) SkinnedBounds(T6SkeletalModel model, T6AnimClip clip, int frame)
    {
        var tracks = clip.Tracks.ToDictionary(t => t.Bone);
        var pose = new (Vector3 T, Quaternion Q)[model.Bones.Count];
        for (int b = 0; b < model.Bones.Count; ++b)
        {
            var bone = model.Bones[b];
            Vector3 t = bone.BindTranslation;
            Quaternion q = bone.BindRotation;
            if (tracks.TryGetValue(b, out var track))
                (t, q) = (track.Samples[frame].Translation, track.Samples[frame].Rotation);
            pose[b] = bone.Parent < 0 ? (t, q)
                : (pose[bone.Parent].T + T6SkeletalExtractor.Rotate(pose[bone.Parent].Q, t),
                   Quaternion.Normalize(T6SkeletalExtractor.Multiply(pose[bone.Parent].Q, q)));
        }
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        foreach (var v in model.Lods[0].Vertices)
        {
            Vector3 p = Vector3.Zero;
            for (int i = 0; i < v.InfluenceCount; ++i)
            {
                var bind = model.Bones[v.Bone(i)];
                Vector3 local = T6SkeletalExtractor.Rotate(Quaternion.Conjugate(bind.ModelRotation), v.Position - bind.ModelTranslation);
                var posed = pose[v.Bone(i)];
                p += v.Weight(i) * (posed.T + T6SkeletalExtractor.Rotate(posed.Q, local));
            }
            min = Vector3.Min(min, p);
            max = Vector3.Max(max, p);
        }
        return (min, max);
    }

    // Every weapon variant: its gun model's animations (WeaponVariantDef.szXAnims) decoded against the gun model's skeleton
    // and against the first-person arms of the first faction found; counts what decodes, what drives no bone, what fails.
    static int WeaponSweep(LoadedZone zone, XAssetDatabase database)
    {
        var arms = database.AssetsOfType(XAssetType.XModel).FirstOrDefault(m => m.Name.EndsWith("longsleeve_viewhands", StringComparison.Ordinal));
        T6SkeletalModel? armsModel = arms is null ? null : T6SkeletalExtractor.Extract(zone, arms.Header);
        int variants = 0, noModel = 0, failures = 0;
        long clips = 0, frames = 0, tracks = 0, unmapped = 0, armsClips = 0, noDrive = 0;
        foreach (var variant in database.AssetsOfType(XAssetType.Weapon).OrderBy(v => v.Name, StringComparer.Ordinal))
        {
            ++variants;
            uint def = zone.U32(variant.Header + L.WeaponVariantDef.weapDef);
            uint guns = def == 0 ? 0 : zone.U32(def + L.WeaponDef.gunXModel);
            uint gunHeader = guns == 0 ? 0 : zone.U32(guns);
            uint anims = zone.U32(variant.Header + L.WeaponVariantDef.szXAnims);
            if (gunHeader == 0 || anims == 0)
            {
                ++noModel;
                continue;
            }
            T6SkeletalModel gun;
            try
            {
                gun = T6SkeletalExtractor.Extract(zone, gunHeader);
            }
            catch (Exception e)
            {
                ++failures;
                Console.WriteLine($"FAIL {variant.Name}: gun model: {e.Message}");
                continue;
            }
            for (uint i = 0; i < T6WeaponAnimFiles.Count; ++i)
            {
                uint text = zone.U32(anims + i * 4);
                if (text == 0 || zone.String(text) is not { Length: > 0 } name || database.Find(XAssetType.XAnimParts, name) is not { IsDefault: false } entry)
                    continue;
                try
                {
                    var clip = T6AnimExtractor.Extract(zone, entry.Header, gun);
                    if (clip.MappedBones == 0)
                    {
                        ++noDrive;
                        if (armsModel is not null && T6AnimExtractor.Extract(zone, entry.Header, armsModel).MappedBones != 0)
                            ++armsClips;
                        continue;
                    }
                    ++clips;
                    frames += clip.FrameCount;
                    tracks += clip.Tracks.Count;
                    unmapped += clip.UnmappedBones;
                }
                catch (Exception e)
                {
                    ++failures;
                    Console.WriteLine($"FAIL {variant.Name}/{name}: {e.GetType().Name}: {e.Message}");
                }
            }
        }
        Console.WriteLine($"weapon sweep: {variants} variants ({noModel} without gun model or anims); gun-skeleton clips {clips} ({frames} frames, {tracks} tracks, " +
            $"{unmapped} animated bones the gun lacks), {noDrive} slot animations drive no gun bone of which {armsClips} drive the arms; {failures} failures");
        return failures;
    }

    // Decodes the XAnimParts whose name contains any filter against the first --name model: the bones the clip animates
    // that the model has, frame / track / notify counts, and sanity (unit rotations, finite translations).
    static int Animations(LoadedZone zone, XAssetDatabase database, string modelName, List<string> filters, int limit)
    {
        var model = T6SkeletalExtractor.Extract(zone, modelName) ?? throw new InvalidDataException($"no model {modelName}");
        var clips = database.AssetsOfType(XAssetType.XAnimParts)
            .Where(a => !a.IsDefault && filters.Any(f => a.Name.Contains(f, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(a => a.Name, StringComparer.Ordinal).ToList();
        Console.WriteLine($"{clips.Count} animations match; decoding against {modelName} ({model.Bones.Count} bones)");
        int failures = 0, shown = 0;
        long frames = 0;
        foreach (var entry in clips)
        {
            try
            {
                var clip = T6AnimExtractor.Extract(zone, entry.Header, model);
                frames += clip.FrameCount;
                foreach (var track in clip.Tracks)
                    foreach (var sample in track.Samples)
                    {
                        float length = sample.Rotation.Length();
                        if (!float.IsFinite(sample.Translation.X + sample.Translation.Y + sample.Translation.Z) || Math.Abs(length - 1) > 1e-3f)
                            throw new InvalidDataException($"bone {model.Bones[track.Bone].Name}: non-finite translation or rotation length {length}");
                    }
                // Skin the finest LOD at the middle frame: every skinned vertex must stay within a few model radii of
                // the model's origin (a wrong rotation convention or bone mapping scatters or collapses the mesh).
                var (skinMin, skinMax) = SkinnedBounds(model, clip, clip.FrameCount / 2);
                float extent = Math.Max((skinMax - skinMin).Length(), 1e-3f);
                if (extent > 6 * model.Radius + 64)
                    throw new InvalidDataException($"skinned bounds {skinMin}..{skinMax} exceed the model radius {model.Radius}");
                if (shown++ < limit)
                    Console.WriteLine($"  {clip.Name}: skinned extent {extent:F1} (radius {model.Radius:F1}), {clip.FrameCount} frames @ {clip.FramesPerSecond:F0}, loop {clip.Looping}, delta {clip.Delta}/{clip.Delta3D}, " +
                        $"{clip.MappedBones} mapped + {clip.UnmappedBones} unmapped bones, {clip.Tracks.Count} tracks, notifies [{string.Join(", ", clip.Notifies.Select(n => $"{n.Name}@{n.Time:F2}"))}]");
            }
            catch (Exception e)
            {
                ++failures;
                Console.WriteLine($"  FAIL {entry.Name}: {e.GetType().Name}: {e.Message}");
            }
        }
        Console.WriteLine($"animations: {clips.Count - failures}/{clips.Count} decoded, {frames} frames");
        return failures;
    }
}
