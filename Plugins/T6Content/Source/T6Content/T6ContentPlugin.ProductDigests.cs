using Ferrite.Managed;
using T6.Content.Loader;

namespace T6.Content;

// Product digests (docs/asset_loading_performance_plan.md W4/W8, docs/ferrite_binary_capture_transport.md "Digest
// authority"). Resolve names, for every content product it answers Present, a digest of everything the product's bytes
// are a function of, so the engine serves a repeated product from its content product cache (memory, then the
// persistent derived-data store) without calling Capture.
//
// What a product depends on:
// - the provider's own output format (ProductFormatVersion, bumped whenever any writer's bytes change for the same
//   source);
// - the request fields the document embeds (its path, the representation and subtype);
// - the retail source. Zone content resolves through one database whose live definitions are a function of the loaded
//   zone files and their load order, plus the IPAK packs and loose images the image source reads. The zone signature
//   covers both: the ordered loaded zones (name, flags, loaded asset counts) and the install fingerprint taken when
//   that zone set was loaded (every zone/pack/loose image file's relative path, length and last write time: a source
//   version that changes with the bytes; retail files are not rewritten in place);
// - for a material, nothing else: its MJ01 is generated (cheaply, from the policies extracted per map) and hashed as
//   the digest's source bytes, which also covers state the zone signature cannot (a sky material is only a sky
//   material once the world was extracted).
// A product whose zone set is not the loaded one (a capture would load another level) names no digest: Resolve does
// not load zones. Equal digests promise byte-identical products (DeterminismCommand checks this over a whole map).
//
// Resolve and Capture are separate calls. The engine resolves and captures one request on one thread under its host
// session lock, but another session fork may change the loaded level in between, so Capture re-derives the digest
// Resolve named on this thread and answers Deferred when it changed: the engine re-resolves, and a product is never
// stored under the digest of a different source state.
public sealed partial class T6ContentPlugin
{
    /// <summary>
    /// The provider's product format version: part of every product digest. Bump it whenever any record writer's
    /// output changes for the same source (UE's DDC version GUID rule).
    /// </summary>
    internal const uint ProductFormatVersion = 35; // 35: transcribed viewmodel optic lens (PS 18898D8E), viewmodel transparent glass (PS C6FEED7D), and 3D reticles (dynamic PS 31A354E6, dynamic 2-color PS 3B69146F, static PS 5566D8EC) as MJ01 v2 with exact retail LoadBits0 blend modes (Translucent / AlphaComposite / Additive), plus translucent water fallback for untextured wpc_cod7water_*; 34 (G-ELIGHT): WJ01 v14/v15/v17 primary light fields (`attenuation`, `shadowMaxDrawDistance`, `cone`, `cookie`); 33 (G-B14m): the lit model program PS F47F9FE6 with the uv-scrolling VS 3BF84C38 (mc_lit_sm_r0c0n0s0_4w3wqfe5: the Pack-a-Punch belts mc/mtl_zombie_vending_packapunch_moving, mc/mtl_p6_zm_al_vending_pap_moving) is MJ01 v2 (T6LprobeShader.ModelUvScrollHlsl: the model program on the uv scrolled by gameTime.z = frac(FerriteGameTime()), occlusionAmount vector parameter) instead of the model fallback; 32 (directional lightmap): T6WorldLightmaps decodes retail layer 2 (world-space direction into LIT1 atlas B, baked primary/sun visibility into atlas A alpha with sunVisibility: true); 31: untranscribed mc/ model materials use T6ModelFallbackShader MJ01 v2 (light-grid + sun + vertex fog for lit techniques, unlit + vertex fog for technique 3 emissive) so props and character sub-meshes do not render black in shadow under zero world ambient; 30: SJ01/KJ01 triangle indices emitted counter-clockwise (swapping corners 1 and 2 of T6 clockwise XSurface.triIndices) so place_primitive produces clockwise runtime winding; 29 (lightmap): WJ01 v24 `bakedLightmap`, the retail lightmaps as non-directional LIT1 atlases (A: E0 = pi * (B + D / 2), alpha 1; B: luma direction 0) replacing the retired `lightmap` member; 28 (G-B14k): the lit model programs of mc_lit_sm_r0c0n0x0 (PS 46035921, no specular map: Town's tires and vehicle bodies) and mc_lit_sm_r0c0d0n0 (PS C4E6DF5A, detail normal map + detailScale vector parameter: Town's barricade boards), both with the camo VS C435F796, are MJ01 v2 (T6LprobeShader.ModelNoSpecularMapHlsl / ModelDetailHlsl); 27 (G-B14j): WJ01 v13 `staticMeshInstances[].lighting`, each instanced static-model placement's retail model lighting (R_SetAllStaticModelLighting 008cd6c0: the baked colorsIndex block decoded at weight 1 and encoded as the model-lighting patch, the R_EncodeLightingSH / R_DecodeLightingSH quantized SH, visibility / 255, the baked reflectionProbeIndex cube + lightingSH, the world sun; T6LightGrid.SampleStaticModel); 26 (G-B14i): the lit model program of mc_lit_sm_r0c0n0s0 (PS F47F9FE6 with the camo VS C435F796; the m1911 viewmodel, perk bottles, Town street poles) is MJ01 v2 (T6LprobeShader.ModelHlsl: DefaultLit neutral, retail light grid / sun / reflection, occlusionAmount vector parameter, T6WorldFog collection); lprobe documents of a CULL_NONE pass are twoSided instead of refused; every self-fogging MJ01 v2 kernel (lprobe / cloth / model / skin / gore / cornea / eye, tile-blend, sky) carries `"appliesOwnFog": true` (G-E18b opt-out of the engine view fog; v1 documents unchanged); 25 (G-B14e; the plan's pre-assigned 22 was taken by the cornea): WJ01 v22 `directionalLight`, the retail sun (GfxWorld.sunParse.initWorldSun through R_InterpretSunLightParseParamsIntoLights: direction toward the sun, radiance sunCd.rgb * sunCd.w, ambient 0, castShadows + csm); 24 (G-B7b): the zombie eye glow (PS B675CB3B, technique 3) is MJ01 v2 (T6LitModelShader.EyeHlsl: Unlit, opaque, scriptVector2.y from custom primitive data slot 2); 23 (G-B7a): the cloth / skin / gore programs read scriptVector0 through FerriteCustomPrimitiveData(0) instead of the zero function (22 is the cornea agent's: see the next entry); 22 (G-B14d cornea): the eye cornea (PS 6D4913FD, VS DB872AC9) is MJ01 v2 (T6LitModelShader.CorneaHlsl: Unlit + lightingInputs, Translucent, T6View inverseViewMatrixRow0..2 + T6WorldFog collections, nine $Globals constants as vector parameters); 21 (G-B14d): the zombie skin family (skin PS 785E8EF0, limb gore PS 1A1DB5F8; the cornea stays v1, PORT-OMITTED) is MJ01 v2 (T6LitModelShader, hero lighting + fog collections, the three $Globals constants as vector parameters, gore Masked); `lprobe` textures bound by the pass sampler hashes; 20 (G-B14c): MJ01 v1 colour image chosen by the selected pass-0 sampler hash when several COLOR_MAP textures and none named colorMap (skin / gore / cornea materials gain a `texture`); 19 (G8): WJ01 v21 explicit light assignment (`lights[].assignment`, `surfaces[].primaryLight`, `staticMeshInstances[].primaryLight` from GfxSurface / GfxStaticModelDrawInst .primaryLightIndex); 18 (G6): WJ01 v20 per-surface `cullDistance` of baked static models (RetailCullDistance); 17 (G5): WJ01 v19 visibility `cellBsp`, the exact R_CellForPoint camera-cell lookup tree; 16 (P5): WJ01 v18 visibility cell `surfaces` (the world surfaces and baked static models each DPVS cell draws); 15 (G-B6a; the pre-assigned 12 is void): WJ01 v11 `lights`, the GfxWorld primary lights (T6WorldLights); 14 (G-B2c; 11..13 are pre-assigned to G-B5b / G-B6a / G-B12): the lprobe / cloth programs transcribed with the vertex fog and the hero lighting (T6WorldFog / T6View collection parameters), the tile-blend vertex fog and fog tail; 10: sky per-view constants are T6View collection parameters, hdrControl0 no longer baked (the sky writes linear radiance, E1 encodes); 9: sky fog constants are T6WorldFog collection parameters; 8: WJ01 instance cull distance takes the placed model's LOD cull-out, KJ01 v2 lodCullOut + retail skeletal LOD thresholds; 6: world capture is the WJ01 binary container; 5: WJ01 v10 scene-render data + visibility, SJ01 v4 LODs; 4: explicit WJ01 v9 deferred placement catalogue

    const string DigestDomain = "t6content.product";

    // The digest a Resolve on this thread named, for the Capture of the same request that follows it.
    [ThreadStatic] static ResolvedProduct? resolvedProduct_;

    sealed record ResolvedProduct(T6ContentPlugin Provider, string Identity, string Representation, string PathId,
        uint Domain, uint Variant, uint FourCC, uint Subtype, ExternalContentDigest Digest, ulong SourceGeneration)
    {
        public bool Matches(T6ContentPlugin provider, ExternalContentRequest request) =>
            ReferenceEquals(Provider, provider) && Identity == request.Identity &&
            Representation == request.Representation && PathId == request.PathId && Domain == request.Domain &&
            Variant == request.Variant && FourCC == request.RepresentationFourCC &&
            Subtype == request.RepresentationSubtype;
    }

    // The install fingerprint taken before the loaded zone set was loaded.
    ExternalContentDigest installFingerprint_;

    /// <summary>The digest-bearing resolution of a classified request (no digest when none can be named now).</summary>
    ExternalContentResolution WithProductDigest(ExternalContentRequest request, Target target)
    {
        resolvedProduct_ = null;
        if (target.Resolution.Status != StatusPresent || request.Domain != DomainContent)
            return target.Resolution;
        if (ProductDigest(request, target, null) is not { } digest)
            return target.Resolution;
        resolvedProduct_ = new ResolvedProduct(this, request.Identity, request.Representation, request.PathId,
            request.Domain, request.Variant, request.RepresentationFourCC, request.RepresentationSubtype, digest, sourceOperationGeneration_);
        return target.Resolution with { ProductDigest = digest,
            SourcePublicationGeneration = target.Kind is TargetKind.Material or TargetKind.StaticMesh or TargetKind.SkeletalMesh or TargetKind.Texture ? sourceOperationGeneration_ : 0 };
    }

    /// <summary>
    /// Before a capture produces anything: the digest Resolve named on this thread for this request must still name the
    /// product this capture will produce. Throws <see cref="DeferredCaptureException"/> (the engine re-resolves) when
    /// the source state changed in between. <paramref name="materialPayload"/> is the MJ01 a material capture is about
    /// to publish (a material's digest is its document's hash).
    /// </summary>
    void RequireResolvedDigest(ExternalContentRequest request, Target target, byte[]? materialPayload = null)
    {
        ResolvedProduct? resolved = resolvedProduct_;
        resolvedProduct_ = null;
        if (resolved is null || !resolved.Matches(this, request))
            return;
        if (resolved.SourceGeneration != sourceOperationGeneration_ ||
            ProductDigest(request, target, materialPayload) != resolved.Digest)
            throw new DeferredCaptureException();
    }

    internal static ExternalContentDigest ComputeModeDigestPrefix(string family, uint fourCC, uint subtype,
        T6WorldProgramsMode worldProgramsMode, bool deferredWorld = false)
    {
        var builder = new ExternalContentDigestBuilder().Field(DigestDomain).Value(ProductFormatVersion).Field(family)
            .Value(fourCC).Value(subtype);
        builder.Field(deferredWorld ? "deferred-world-catalog-v1" : "eager-world-v1");
        if (worldProgramsMode == T6WorldProgramsMode.Original)
            builder.Field("world-programs-original-v1");
        return builder.Finish();
    }

    ExternalContentDigest? ProductDigest(ExternalContentRequest request, Target target, byte[]? materialPayload)
    {
        ExternalContentDigestBuilder Begin(string family)
        {
            var builder = new ExternalContentDigestBuilder().Field(DigestDomain).Value(ProductFormatVersion).Field(family)
                .Value(request.RepresentationFourCC).Value(request.RepresentationSubtype);
            builder.Field(IsDeferredWorld ? "deferred-world-catalog-v1" : "eager-world-v1");
            if (WorldProgramsMode == T6WorldProgramsMode.Original)
                builder.Field("world-programs-original-v1");
            if (IsStaticInspection)
                builder.Field("zombies-static-inspection-v3").Field(inspectionMap_!).Field(inspectionGroup_ ?? "")
                    .Field(inspectionLocation_ ?? "").Field(inspectionGametype_ ?? "").Field(inspectionAllAreas_ ? "all-areas" : "initial-area");
            return builder;
        }
        switch (target.Kind)
        {
            case TargetKind.Material:
                return Begin("MJ01").Field(materialPayload ?? MaterialPayload(request.Identity, target.Key)).Finish();
            case TargetKind.Texture:
            {
                IndexedAsset asset = textureIndex_[target.Key];
                if (LoadedZoneSignature(PreferredMap(asset)) is not { } zones)
                    return null;
                return Begin("TJ01").Digest(zones).Field(asset.Name)
                    .Value(cubeTextures_.Contains(target.Key) ? 1U : 0U).Finish();
            }
            case TargetKind.StaticMesh:
            {
                // Deferred selections have no immutable complete closure token yet. Do not authorize a
                // name-only cache hit across live DB winner transitions.
                if (IsDeferredWorld) return null;
                IndexedAsset asset = meshIndex_[target.Key];
                if (LoadedZoneSignature(PreferredMap(asset)) is not { } zones)
                    return null;
                // A mesh the loaded level's world extraction retained (the sky model is extracted differently) or the
                // database's live XModel (CaptureStaticMesh).
                bool retained = levelMeshes_?.ContainsKey(asset.Name) == true;
                return Begin("SJ01").Digest(zones).Field(asset.Name).Value(retained ? 1U : 0U)
                    .Field(request.Identity).Finish();
            }
            case TargetKind.SkeletalPhysics:
            {
                // The ragdoll is a function of the XModel's skeleton and the zones' ragdoll.cfg (both in the zone
                // signature) and of the writer.
                if (zoneMap_ is null || LoadedZoneSignature(zoneMap_) is not { } zones ||
                    !TryParseSkeletalIdentity(request.Identity, out SkeletalTarget physicsMesh))
                    return null;
                return Begin("PJ01").Digest(zones).Field(SkeletalIdentity(physicsMesh.Model)).Value(SkeletalPhysicsWriterVersion).Finish();
            }
            case TargetKind.SkeletalMesh:
            case TargetKind.SkeletalAnimations:
            {
                if (zoneMap_ is null || LoadedZoneSignature(zoneMap_) is not { } zones)
                    return null;
                // The mesh is a function of the XModel alone (its document names the XModel, CaptureSkeletalMesh):
                // one digest for every animation set that requests it. The animation bank's document path (the
                // request without its .anm suffix) names the XModel and the set.
                if (target.Kind == TargetKind.SkeletalMesh)
                {
                    if (!TryParseSkeletalIdentity(request.Identity, out SkeletalTarget mesh))
                        return null;
                    return Begin("KJ01").Digest(zones).Field(SkeletalIdentity(mesh.Model)).Finish();
                }
                return Begin("AJ01").Digest(zones).Field(SkeletalDocumentIdentity(request.Identity)).Finish();
            }
            default:
                return null;
        }
    }

    /// <summary>The signature of the loaded zone set when it is <paramref name="map"/>'s level; otherwise null.</summary>
    ExternalContentDigest? LoadedZoneSignature(string map)
    {
        if (zoneMap_ != map || zone_ is not { IsLoaded: true } || database_ is null)
            return null;
        // Recomputed on every call (a few dozen zones): the client shares this database and may load zones too.
        return ZoneSignature(database_, installFingerprint_);
    }

    static ExternalContentDigest ZoneSignature(XAssetDatabase database, ExternalContentDigest install)
    {
        var builder = new ExternalContentDigestBuilder().Field("t6content.zones").Digest(install);
        IReadOnlyList<LoadedZone> zones = database.Zones;
        builder.Value((uint)zones.Count);
        foreach (LoadedZone zone in zones)
            builder.Field(zone.Name).Value(zone.Flags).Value(zone.AssetsDeclared).Value(zone.AssetsLoaded);
        return builder.Finish();
    }

    /// <summary>
    /// A source version of the retail files the provider reads: the relative path, length and last write time of every
    /// file under zone/all, zone/&lt;language&gt; and images/, plus the language. Taken before a level loads.
    /// </summary>
    internal static ExternalContentDigest InstallFingerprint(string installRoot, string language)
    {
        var builder = new ExternalContentDigestBuilder().Field("t6content.install").Field(language);
        foreach (string directory in new[] { Path.Combine("zone", "all"), Path.Combine("zone", language), "images" })
        {
            var root = new DirectoryInfo(Path.Combine(installRoot, directory));
            builder.Field(directory.Replace('\\', '/'));
            if (!root.Exists)
            {
                builder.Value(0UL);
                continue;
            }
            var files = root.GetFiles("*", SearchOption.TopDirectoryOnly)
                .OrderBy(file => file.Name.ToLowerInvariant(), StringComparer.Ordinal).ToArray();
            builder.Value((ulong)files.Length);
            foreach (FileInfo file in files)
                builder.Field(file.Name.ToLowerInvariant()).Value((ulong)file.Length)
                    .Value((ulong)file.LastWriteTimeUtc.Ticks);
        }
        return builder.Finish();
    }
}
