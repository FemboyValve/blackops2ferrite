using System.Text;
using Ferrite.Managed;
using T6.Content.Loader;

namespace T6.Content;

// Skeletal models and animations (Docs/T6ModelAnimScope.md section 5). A skeletal Model is addressed by
//   models/t6content/skeletal/<xmodel>[/<set>]
// where <xmodel> is the encoded XModel name and the optional <set> selects which XAnimParts the Model's ANM0 carries:
//   (none)        the skeleton only: bone hierarchy, bind pose, hit boxes and one 1-frame "reference" clip
//   w~<variant>[|<dual variant>] the weapon tables used by the first-person arms and guns
//   p~<prefix>    every animation whose name starts with the prefix (a player body's "pb_" family, ...)
//   a~<anim>      exactly one animation
// Only the XAnimParts that drive at least one bone of the model are published; each is decoded against that model's
// skeleton by bone name (T6AnimExtractor). The MDL0 of every identity under one <xmodel> is the same mesh: its document
// and its product digest name the XModel only, so the engine converts and caches it once. The set only changes the ANM0
// (ANM0 is bound to one Model identity, so animation banks are per set).
public sealed partial class T6ContentPlugin
{
    internal const string SkeletalMeshPrefix = "models/t6content/skeletal/";
    // The ANM0 chunk is requested by the runtime for every decoded Model; ANM0's budget is 64 MiB per asset.
    const ulong AnimationBytesPerSample = 28;

    // R_UpdateLodParms 00895850: the LOD ramp scale is appliedInvScale * lodScale * r_lodScale{Rigid,Skinned}, with
    // appliedInvScale = tan(fovY / 2) * 0x40079857 (2.118672) of the main camera (see LodScreenSizes).
    const double LodRampTanHalfFovFactor = 2.118672013282776;

    internal static string SkeletalIdentity(string xmodel, string? set = null) =>
        SkeletalMeshPrefix + EncodeName(xmodel) + (set is null ? "" : "/" + EncodeName(set));

    /// <summary>The animation set an identity selects.</summary>
    internal readonly record struct SkeletalTarget(string Model, string? Set);

    internal static bool TryParseSkeletalIdentity(string canonicalIdentity, out SkeletalTarget target)
    {
        target = default;
        canonicalIdentity = SkeletalDocumentIdentity(canonicalIdentity);
        if (!canonicalIdentity.StartsWith(SkeletalMeshPrefix, StringComparison.Ordinal))
            return false;
        string[] parts = canonicalIdentity[SkeletalMeshPrefix.Length..].Split('/');
        if (parts.Length is < 1 or > 2 || parts.Any(p => p.Length == 0))
            return false;
        string? model = DecodeName(parts[0]);
        string? set = parts.Length == 2 ? DecodeName(parts[1]) : null;
        if (model is null || (parts.Length == 2 && set is null))
            return false;
        if (set is not null && !(set.Length > 2 && set[1] == '~' && set[0] is 'w' or 'p' or 'a'))
            return false;
        target = new SkeletalTarget(model, set);
        return true;
    }

    // The live model loader appends .mdl when requesting both MDL0 and ANM0.
    // The neutral documents require the extension-free source identity, while record headers echo the request.
    static string SkeletalDocumentIdentity(string identity) =>
        identity.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase) || identity.EndsWith(".anm", StringComparison.OrdinalIgnoreCase)
            ? identity[..^4] : identity;

    // EncodeName's inverse: %xx is a Latin-1 byte; "%5fvmt" is the legacy-suffix escape.
    internal static string? DecodeName(string encoded)
    {
        var builder = new StringBuilder(encoded.Length);
        for (int i = 0; i < encoded.Length; ++i)
        {
            char c = encoded[i];
            if (c != '%')
            {
                builder.Append(c);
                continue;
            }
            if (i + 2 >= encoded.Length)
                return null;
            if (!int.TryParse(encoded.AsSpan(i + 1, 2), System.Globalization.NumberStyles.AllowHexSpecifier,
                    System.Globalization.CultureInfo.InvariantCulture, out int value))
                return null;
            builder.Append((char)value);
            i += 2;
        }
        return builder.ToString();
    }

    static SkeletalTarget ParseSkeletal(string identity) =>
        TryParseSkeletalIdentity(identity, out var target) ? target : throw new InvalidDataException($"'{identity}' is not a skeletal identity");

    readonly Dictionary<string, T6SkeletalModel?> skeletalModels_ = new(StringComparer.OrdinalIgnoreCase);
    // Decoded XAnimParts of the loaded zone set (reset with it), shared by every model's animation bank.
    readonly T6DecodedAnimCache animCache_ = new();
    // Materials of published skeletal models (the world's materials are indexed per map by MaterialsOf).
    readonly Dictionary<string, T6MaterialInfo> skeletalMaterials_ = new(StringComparer.OrdinalIgnoreCase);

    // The level the skeletal assets are read from: the loaded one, else the first published map (T6 asset names are
    // global, so any level that registered the asset serves it).
    string SkeletalMap() => zoneMap_ ?? maps_.Keys.Order(StringComparer.Ordinal).FirstOrDefault() ??
        throw new InvalidDataException("no map zone to read skeletal models from");

    T6SkeletalModel? SkeletalModel(string name, out LoadedZone zone)
    {
        zone = LoadZone(SkeletalMap());
        if (skeletalModels_.TryGetValue(name, out var cached))
            return cached;
        // A name no resident zone defines is the retail default entry (DB_CreateDefaultEntry 00529060: a copy of
        // "void" under the requested name, e.g. a Zombies model whose GUMP area is not loaded); a DObj draws it as such.
        T6SkeletalModel? model = T6SkeletalExtractor.Extract(zone, name);
        skeletalModels_[name] = model;
        return model;
    }

    T6SkeletalModel? PrepareSkeletalMeshLocked(SkeletalTarget target, ExternalContentLimits limits)
    {
        T6SkeletalModel? model = SkeletalModel(target.Model, out LoadedZone zone);
        if (model is null || model.Lods.Count == 0)
            return null;
        PublishSkeletalMaterials(model, zone);
        CheckOutput(SkeletalNativeLowerBound(model), limits, StorageGenerated, 0);
        return model;
    }

    static ExternalContentCaptureResult FinishSkeletalMeshCapture(ExternalContentRequest request, T6SkeletalModel model,
        SkeletalTarget target)
    {
        // The mesh document names the XModel, never the animation set of the request: every identity under one
        // <xmodel> is the same mesh, so it is one product (see ProductDigest) and loads once however many sets
        // (weapons) request it.
        byte[] payload = WriteSkeletalMeshDocument(model, SkeletalIdentity(target.Model));
        CheckTransport(payload);
        return new(new(StatusProduced, OwnershipAuthoritative, StorageGenerated, 0, (ulong)payload.Length),
            [Record(request, RoleNativeProduct, StorageGenerated, FourCC.KJ01, payload)]);
    }

    (T6SkeletalModel? Model, List<T6AnimClip>? Clips) PrepareSkeletalAnimationsLocked(SkeletalTarget target,
        ExternalContentLimits limits)
    {
        T6SkeletalModel? model = SkeletalModel(target.Model, out LoadedZone zone);
        if (model is null)
            return (null, null);
        List<T6AnimClip>? clips = SkeletalAnimationClips(model, zone, target,
            samples => CheckOutput(samples * AnimationBytesPerSample, limits, StorageGenerated, 0));
        return (model, clips);
    }

    static ExternalContentCaptureResult FinishSkeletalAnimationsCapture(ExternalContentRequest request, T6SkeletalModel model,
        List<T6AnimClip> clips)
    {
        // Rigid weapon attachments still need the ANM0 skeleton metadata even when no selected clip drives them.
        byte[] payload = WriteAnimationSetDocument(model, clips, SkeletalDocumentIdentity(request.Identity));
        CheckTransport(payload);
        return new(new(StatusProduced, OwnershipAuthoritative, StorageGenerated, 0, (ulong)payload.Length),
            [Record(request, RoleNativeProduct, StorageGenerated, FourCC.AJ01, payload)]);
    }

    /// <summary>
    /// The clips of the animation set <paramref name="target"/> selects, bound to <paramref name="model"/>, in the
    /// set's order (a clip that drives none of the model's bones is not part of its set). Null when the request names
    /// a set that selects nothing. <paramref name="checkSamples"/> sees the running sample count after every clip.
    /// </summary>
    List<T6AnimClip>? SkeletalAnimationClips(T6SkeletalModel model, LoadedZone zone, SkeletalTarget target,
        Action<ulong>? checkSamples)
    {
        var clips = new List<T6AnimClip>();
        ulong samples = 0;
        var selectedAnimations = AnimationSet(zone, target.Set).ToArray();
        if (selectedAnimations.Length == 0 && target.Set is not null)
            return null;
        if (selectedAnimations.Length >= 8)
        {
            var profile = T6ContentLoadingProfile.Current;
            var entries = new uint[selectedAnimations.Length];
            for (int i = 0; i < selectedAnimations.Length; ++i)
                if (zone.Database.Find(XAssetType.XAnimParts, selectedAnimations[i]) is { IsDefault: false } entry)
                    entries[i] = entry.Header;
            var decoded = new T6AnimClip?[selectedAnimations.Length];
            Parallel.For(0, selectedAnimations.Length, i =>
            {
                if (entries[i] == 0) return;
                using var binding = profile?.Bind();
                T6AnimClip clip = T6AnimExtractor.Bind(animCache_.GetOrDecode(zone, entries[i]), model);
                if (clip.MappedBones != 0 && clip.Tracks.Count != 0)
                    decoded[i] = clip;
            });
            for (int i = 0; i < decoded.Length; ++i)
            {
                if (decoded[i] is not { } clip) continue;
                samples += (ulong)clip.Tracks.Count * (ulong)clip.FrameCount;
                checkSamples?.Invoke(samples);
                clips.Add(clip);
            }
            return clips;
        }
        foreach (string animation in selectedAnimations)
        {
            if (zone.Database.Find(XAssetType.XAnimParts, animation) is not { } entry || entry.IsDefault)
                continue;
            // One decode per animation and loaded zone set, bound to each model that requests it.
            T6AnimClip clip = T6AnimExtractor.Bind(animCache_.GetOrDecode(zone, entry.Header), model);
            if (clip.MappedBones == 0 || clip.Tracks.Count == 0)
                continue;
            samples += (ulong)clip.Tracks.Count * (ulong)clip.FrameCount;
            checkSamples?.Invoke(samples);
            clips.Add(clip);
        }
        return clips;
    }

    // The animation names a set selects, in a stable order.
    IEnumerable<string> AnimationSet(LoadedZone zone, string? set)
    {
        if (set is null)
            return [];
        string key = set[2..];
        switch (set[0])
        {
            case 'a':
                return [key];
            case 'p':
                return database_!.AssetsOfType(XAssetType.XAnimParts)
                    .Where(a => !a.IsDefault && a.Name.StartsWith(key, StringComparison.OrdinalIgnoreCase))
                    .Select(a => a.Name).Order(StringComparer.Ordinal).ToArray();
            default:
            {
                var names = new List<string>();
                // CG_CreateWeaponViewModelXAnim selects the second table for left-hand slots.
                // Both banks must be available on every assembled model, especially the common arms.
                foreach (string weaponName in key.Split('|'))
                {
                    if (weaponName.StartsWith("a~", StringComparison.Ordinal))
                    {
                        string animationName = weaponName[2..];
                        if (!names.Contains(animationName, StringComparer.OrdinalIgnoreCase)) names.Add(animationName);
                        continue;
                    }
                    if (database_!.Find(XAssetType.Weapon, weaponName) is not { } variant)
                        return [];
                    uint anims = zone.U32(variant.Header + L.WeaponVariantDef.szXAnims);
                    if (anims != 0)
                        for (uint i = 0; i < WeaponAnimFileCount; ++i)
                            if (zone.U32(anims + i * 4) is var text && text != 0 && zone.String(text) is { Length: > 0 } name &&
                                !names.Contains(name, StringComparer.OrdinalIgnoreCase))
                                names.Add(name);
                }
                return names;
            }
        }
    }

    // WeaponVariantDef is XAssetType.Weapon (DB_AddXAsset in Load_WeaponVariantDefPtr). weapAnimFiles_t entries (CG_CreateWeaponViewModelXAnim creates 88: root plus 87 files).
    const uint WeaponAnimFileCount = T6WeaponAnimFiles.Count;

    // A skeletal model's materials become servable MAT0 / TEX0 identities like the world's.
    void PublishSkeletalMaterials(T6SkeletalModel model, LoadedZone zone)
    {
        string map = SkeletalMap();
        var missing = model.Materials.Where(m => !skeletalMaterials_.ContainsKey(m) && !MapHasMaterial(map, m)).ToArray();
        if (missing.Length != 0)
            foreach (var (name, info) in T6MaterialExtractor.Extract(zone.Database, missing))
                skeletalMaterials_[name] = info;
        foreach (string material in model.Materials)
            IndexMaterial(material, map);
    }

    // A material identity becomes servable with its images (colour map and shader textures).
    void IndexMaterial(string material, string map)
    {
        T6MaterialInfo? info = MaterialInfoOf(map, material);
        Index(materialIndex_, MaterialIdentity(material), material, map);
        if (info is { ColorImage: { Length: > 0 } image })
            Index(textureIndex_, TextureIdentity(image), image, map);
        if (info is not null) IndexShaderTextures(info, map);
    }

    // A content identity is servable when the loaded database defines its asset, not only once a capture that
    // references it has run: with product digests a model or material can be served from the engine's product cache
    // without its capture, and the materials and images it references must still resolve. Asset names are global
    // (one live definition per name), so the loaded level is the source, as for a published skeletal model's
    // materials. The identity must be the canonical spelling of the name it decodes to.
    bool AdoptDatabaseMaterial(string identity)
    {
        if (zoneMap_ is not { } map || zone_ is not { IsLoaded: true } || database_ is null ||
            !identity.StartsWith(MaterialPrefix, StringComparison.Ordinal) ||
            DecodeName(identity[MaterialPrefix.Length..]) is not { Length: > 0 } name ||
            MaterialIdentity(name) != identity || database_.Find(XAssetType.Material, name) is not { } entry)
            return false;
        // Asset lookups (and the policy and index dictionaries) ignore case.
        string material = entry.Name;
        if (!MapHasMaterial(map, material) && !skeletalMaterials_.ContainsKey(material))
            foreach (var (extracted, info) in T6MaterialExtractor.Extract(database_, [material]))
                skeletalMaterials_[extracted] = info;
        IndexMaterial(material, map);
        return materialIndex_.ContainsKey(identity);
    }

    bool AdoptDatabaseImage(string identity)
    {
        if (zoneMap_ is not { } map || zone_ is not { IsLoaded: true } || database_ is null ||
            !identity.StartsWith(TexturePrefix, StringComparison.Ordinal) ||
            DecodeName(identity[TexturePrefix.Length..]) is not { Length: > 0 } name ||
            TextureIdentity(name) != identity || database_.Find(XAssetType.Image, name) is not { } entry)
            return false;
        Index(textureIndex_, identity, entry.Name, map);
        if (database_.Memory.U8(entry.Header + L.GfxImage.mapType) == 5)
            cubeTextures_.Add(identity);
        return true;
    }

    bool MapHasMaterial(string map, string material) =>
        mapContent_.TryGetValue(map, out var content) && content.Materials is { } materials && materials.ContainsKey(material);

    T6MaterialInfo? MaterialInfoOf(string map, string material)
    {
        if (mapContent_.TryGetValue(map, out var content) && content.Materials is { } materials &&
            materials.TryGetValue(material, out var info))
            return info;
        return skeletalMaterials_.GetValueOrDefault(material);
    }

    // What MDL0 stores at least: the compacted vertices of every LOD's sections and their indices.
    static ulong SkeletalNativeLowerBound(T6SkeletalModel model)
    {
        ulong bytes = 0;
        foreach (T6SkeletalLod lod in model.Lods)
        {
            var referenced = new HashSet<uint>();
            foreach (T6MeshSection section in lod.Sections)
            {
                referenced.Clear();
                for (uint i = 0; i < section.IndexCount; ++i)
                    referenced.Add(lod.Indices[(int)(section.FirstIndex + i)]);
                bytes += (ulong)referenced.Count * NativeModelBytesPerVertex + section.IndexCount * NativeModelBytesPerIndex;
            }
        }
        return bytes;
    }

    /// <summary>
    /// The Ferrite LOD thresholds of a skeletal model: entry i is the smallest normalized screen diameter at which LOD i
    /// is still drawn (Ferrite keeps level i while the projected size is at least its threshold). XModelGetLodForDist
    /// 00723750 draws the first LOD i whose <c>lodInfo[i].dist</c> exceeds the adjusted distance, and none beyond the
    /// largest (the model culls out: R_SkinSceneModel 008cf210 with noLodCullOut clear, the normal view; the last
    /// threshold is published with the KJ01 <c>lodCullOut</c>). Retail's adjusted distance is d / scale * ramp scale,
    /// ramp scale = tan(fovY / 2) * 2.118672 at the default r_lodScale 1 / r_lodBias 0 (R_UpdateLodParms 00895850),
    /// while Ferrite's size is about R / (d tan(fovY / 2)); so LOD i ends at size R * 2.118672 / dist, independent of
    /// the field of view (to first order in R / d; R is the XModel radius, the engine measures its world bounds). A
    /// LOD whose distance does not exceed an earlier one is never selected by retail; Ferrite needs strictly
    /// descending thresholds, so it gets a 1% band. A non-positive LOD 0 distance (never drawn) gets 1e6.
    /// </summary>
    internal static float[] LodScreenSizes(T6SkeletalModel model) =>
        LodScreenSizes(model.Radius, model.Lods.Select(lod => lod.Distance).ToArray());

    internal static float[] LodScreenSizes(float radius, IReadOnlyList<float> distances)
    {
        double r = Math.Max(radius, 1e-3f);
        var sizes = new float[distances.Count];
        float previous = float.PositiveInfinity;
        double reached = 0.0;
        for (int i = 0; i < sizes.Length; ++i)
        {
            float dist = distances[i];
            if (float.IsFinite(dist) && dist > reached)
                reached = dist;
            double size = reached > 0.0 ? r * LodRampTanHalfFovFactor / reached : 1e6;
            // The engine takes the published float thresholds and requires them strictly descending, so the band is
            // decided on the float value: a tie in double can still round to the previous float (two LODs of one
            // distance, e.g. p6_anim_zm_al_nixie_cage_door_l's 1000 / 1000), which the engine refuses.
            float value = (float)Math.Max(size, 1e-6);
            if (value >= previous)
                value = (float)Math.Max(previous * 0.99, 1e-6);
            if (value >= previous)
                value = MathF.BitDecrement(previous);
            sizes[i] = value;
            previous = value;
        }
        return sizes;
    }
}
