using System.Numerics;
using Ferrite.Managed;
using T6.Content;
using T6.Content.Loader;
using T6.Content.Ui;
using L = T6.Content.Loader.L;

namespace T6.Game;

internal static class T6MaterialProgramsTests
{
    [HudSuite("material-programs")]
    static void CheckMaterialPrograms(T6HudRig rig)
    {
        CheckResolvedSceneProducerContract(rig);
        CheckSelectLitTechniqueAndBspRanges(rig);
        CheckDecodeStateCompositionAndSamplers(rig);
        CheckLiveMpRaidPrepareWorldBsp(rig);
        CheckSyntheticRefusalFallback(rig);
    }

    static void CheckResolvedSceneProducerContract(T6HudRig rig)
    {
        var texDesc = T6ResolvedSceneProducer.TextureDescription();
        rig.Check(texDesc.DebugName == "t6/resolved-scene" &&
                  texDesc.Format == WorldViewTextureFormat.Rgba16Float &&
                  texDesc.ViewRelative && texDesc.Width == 1 && texDesc.Height == 1 && texDesc.Denominator == 1,
            "T6ResolvedSceneProducer declares a 1:1 view-relative Rgba16Float target");

        var progDesc = T6ResolvedSceneProducer.ProgramDescription();
        var vsRefl = T6CodeConstants.Reflect(T6ResolvedSceneProducer.VertexShaderDxbc);
        var psRefl = T6CodeConstants.Reflect(T6ResolvedSceneProducer.PixelShaderDxbc);
        rig.Check(progDesc.BytecodeFormat == WorldShaderBytecodeFormat.Dxbc &&
                  !progDesc.DepthEnabled && !progDesc.DepthWrite &&
                  progDesc.Cull == WorldProgramCull.None &&
                  progDesc.DepthEncoding == WorldProgramDepthEncoding.InvocationProjection &&
                  progDesc.Textures.Count == 1 && progDesc.Textures[0].PerView &&
                  progDesc.Textures[0].Stage == WorldProgramStage.Pixel && progDesc.Textures[0].ShaderRegister == 0 &&
                  vsRefl.Count == 0 && psRefl.Count == 0,
            "T6ResolvedSceneProducer SM4.0 DXBC program reflects valid shaders and per-view t0 SceneColor");

        var stubTex = (WorldViewTexture)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(WorldViewTexture));
        var stubProg = (WorldIndexedProgram)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(WorldIndexedProgram));
        var passDesc = T6ResolvedSceneProducer.PassDescription(stubTex, stubProg);
        rig.Check(passDesc.Phase == WorldViewPhase.AfterOpaque &&
                  passDesc.Kinds == (WorldViewKinds.Main | WorldViewKinds.Capture) &&
                  passDesc.Operation == WorldViewPassOperation.IndexedDraw &&
                  passDesc.Output.Source == WorldViewTextureSource.Owned && ReferenceEquals(passDesc.Output.Texture, stubTex) &&
                  passDesc.OutputLoad == WorldViewOutputLoad.Clear &&
                  passDesc.Bindings.Count == 1 && passDesc.Bindings[0].Binding == 0 &&
                  passDesc.Bindings[0].Input.Source == WorldViewTextureSource.SceneColor,
            "T6ResolvedSceneProducer view pass binds SceneColor in AfterOpaque with Clear output load");

        using var nullProducer = new T6ResolvedSceneProducer(new World(null));
        rig.Check(nullProducer.TryEnsure() is null,
            "T6ResolvedSceneProducer degrades cleanly when host lacks view-pass support");
    }

    static void CheckSelectLitTechniqueAndBspRanges(T6HudRig rig)
    {
        var mem = new XMemory();
        const uint baseAddr = 0x10000u;
        mem.Map(baseAddr, 0x4000u, "synthetic-tech-test");

        const uint sunLight = 1u;
        const uint dummyTech3 = baseAddr + 0x1F00u;
        const uint dummyTech4 = baseAddr + 0x2000u;
        const uint dummyTech5 = baseAddr + 0x2100u;

        // Helper to lay out a Material + MaterialTechniqueSet pair in synthetic XMemory.
        uint MakeMaterial(uint matOffset, uint tsOffset, bool hasT3, bool hasT4, bool hasT5)
        {
            uint matPtr = baseAddr + matOffset;
            uint tsPtr = baseAddr + tsOffset;
            mem.Span(matPtr + L.Material.stateBitsEntry, 36).Fill(0xff);
            mem.W32(matPtr + L.Material.field8_0x5c, tsPtr);
            if (hasT3)
            {
                mem.Span(matPtr + L.Material.stateBitsEntry + 3u, 1)[0] = 2;
                mem.W32(tsPtr + L.MaterialTechniqueSet.techniques + 3u * 4u, dummyTech3);
            }
            if (hasT4)
            {
                mem.Span(matPtr + L.Material.stateBitsEntry + 4u, 1)[0] = 0;
                mem.W32(tsPtr + L.MaterialTechniqueSet.techniques + 4u * 4u, dummyTech4);
            }
            if (hasT5)
            {
                mem.Span(matPtr + L.Material.stateBitsEntry + 5u, 1)[0] = 1;
                mem.W32(tsPtr + L.MaterialTechniqueSet.techniques + 5u * 4u, dummyTech5);
            }
            return matPtr;
        }

        uint matBoth = MakeMaterial(0x000u, 0x100u, hasT3: true, hasT4: true, hasT5: true);
        uint matOnly4 = MakeMaterial(0x200u, 0x300u, hasT3: false, hasT4: true, hasT5: false);
        uint matOnly3 = MakeMaterial(0x600u, 0x700u, hasT3: true, hasT4: false, hasT5: false);
        uint matNeither = MakeMaterial(0x400u, 0x500u, hasT3: false, hasT4: false, hasT5: false);

        rig.CheckEqual(T6MaterialPrograms.SelectLitTechnique(mem, matBoth, primaryLightIndex: 1, sunPrimaryLightIndex: sunLight), 5,
            "SelectLitTechnique selects technique 5 (lit_sun) when primaryLight == sun and t5 exists");
        rig.CheckEqual(T6MaterialPrograms.SelectLitTechnique(mem, matBoth, primaryLightIndex: 2, sunPrimaryLightIndex: sunLight), 4,
            "SelectLitTechnique selects technique 4 (lit) when primaryLight != sun");
        rig.CheckEqual(T6MaterialPrograms.SelectLitTechnique(mem, matOnly4, primaryLightIndex: 1, sunPrimaryLightIndex: sunLight), 4,
            "SelectLitTechnique falls back to technique 4 (lit) when t5 is absent");
        rig.CheckEqual(T6MaterialPrograms.SelectLitTechnique(mem, matNeither, primaryLightIndex: 1, sunPrimaryLightIndex: sunLight), -1,
            "SelectLitTechnique returns -1 when neither t4 nor t5 exists");
        rig.CheckEqual(T6MaterialPrograms.SelectLitTechnique(mem, 0u, primaryLightIndex: 1, sunPrimaryLightIndex: sunLight), -1,
            "SelectLitTechnique returns -1 for null material pointer");

        rig.CheckEqual(T6MaterialPrograms.SelectWorldTechnique(mem, matBoth, primaryLightIndex: 1, sunPrimaryLightIndex: sunLight, preferEmissive: true), 3,
            "SelectWorldTechnique prefers technique 3 (emissive) when preferEmissive is true");
        rig.CheckEqual(T6MaterialPrograms.SelectWorldTechnique(mem, matOnly4, primaryLightIndex: 1, sunPrimaryLightIndex: sunLight, preferEmissive: true), 4,
            "SelectWorldTechnique falls back to lit technique when preferEmissive is true but t3 is absent");
        rig.CheckEqual(T6MaterialPrograms.SelectWorldTechnique(mem, matOnly3, primaryLightIndex: 1, sunPrimaryLightIndex: sunLight, preferEmissive: false), 3,
            "SelectWorldTechnique falls back to technique 3 (emissive) when preferEmissive is false and lit techniques are absent");
        rig.CheckEqual(T6MaterialPrograms.SelectWorldTechnique(mem, matBoth, primaryLightIndex: 1, sunPrimaryLightIndex: sunLight, preferEmissive: false), 5,
            "SelectWorldTechnique prefers technique 5 (lit_sun) when preferEmissive is false");

        // Verify EnumerateLitBspSurfaceIndices yields only litSurfs and litTransSurfs (never emissive ranges),
        // while EnumerateWorldBspSurfaceIndices yields all 4 ranges with IsEmissiveRange flags.
        uint worldPtr = baseAddr + 0x1000u;
        uint modelsPtr = baseAddr + 0x1800u;
        mem.W32(worldPtr + L.GfxWorld.models, modelsPtr);
        mem.W32(worldPtr + L.GfxWorld.modelCount, 1u);
        mem.W32(modelsPtr + L.GfxBrushModel.surfaceCount, 20u);

        uint dpvs = worldPtr + L.GfxWorld.dpvs;
        mem.W32(dpvs + L.GfxWorldDpvsStatic.litSurfsBegin, 2u);
        mem.W32(dpvs + L.GfxWorldDpvsStatic.litSurfsEnd, 5u);
        mem.W32(dpvs + L.GfxWorldDpvsStatic.litTransSurfsBegin, 7u);
        mem.W32(dpvs + L.GfxWorldDpvsStatic.litTransSurfsEnd, 9u);
        mem.W32(dpvs + L.GfxWorldDpvsStatic.emissiveOpaqueSurfsBegin, 9u);
        mem.W32(dpvs + L.GfxWorldDpvsStatic.emissiveOpaqueSurfsEnd, 14u);
        mem.W32(dpvs + L.GfxWorldDpvsStatic.emissiveTransSurfsBegin, 14u);
        mem.W32(dpvs + L.GfxWorldDpvsStatic.emissiveTransSurfsEnd, 18u);

        uint[] enumerated = T6MaterialPrograms.EnumerateLitBspSurfaceIndices(mem, worldPtr).ToArray();
        rig.Check(enumerated.SequenceEqual(new uint[] { 2u, 3u, 4u, 7u, 8u }),
            "EnumerateLitBspSurfaceIndices yields strictly litSurfs and litTransSurfs without emissive ranges");

        var worldEnumerated = T6MaterialPrograms.EnumerateWorldBspSurfaceIndices(mem, worldPtr).ToArray();
        rig.Check(worldEnumerated.Select(static x => x.SurfaceIndex).SequenceEqual(
                      new uint[] { 2u, 3u, 4u, 7u, 8u, 9u, 10u, 11u, 12u, 13u, 14u, 15u, 16u, 17u }) &&
                  worldEnumerated.Count(static x => !x.IsEmissiveRange) == 5 &&
                  worldEnumerated.Count(static x => x.IsEmissiveRange) == 9,
            "EnumerateWorldBspSurfaceIndices yields all 4 retail ranges with accurate IsEmissiveRange flags");
    }

    static void CheckDecodeStateCompositionAndSamplers(T6HudRig rig)
    {
        // 1. Reversed-Z -> forward-Z depth compare mirroring across all 4 s_depthTestTable entries.
        // loadBits1 bits 2..3: 0=Always, 1=Greater (-> Less), 2=Equal, 3=GreaterEqual (-> LessEqual).
        const uint opaqueBits0 = 0x18008000u; // colorWriteMask=15 (RGB+A), cull=2 (Back), blend disabled (op=0)
        WorldProgramState sAlways = T6MaterialPrograms.DecodeState(opaqueBits0, loadBits1: (0u << 2) | 1u, passOrder: 0);
        WorldProgramState sGreater = T6MaterialPrograms.DecodeState(opaqueBits0, loadBits1: (1u << 2) | 1u, passOrder: 0);
        WorldProgramState sEqual = T6MaterialPrograms.DecodeState(opaqueBits0, loadBits1: (2u << 2) | 1u, passOrder: 0);
        WorldProgramState sGreaterEq = T6MaterialPrograms.DecodeState(opaqueBits0, loadBits1: (3u << 2) | 1u, passOrder: 2);

        rig.Check(sAlways.DepthCompare == WorldProgramCompare.Always &&
                  sGreater.DepthCompare == WorldProgramCompare.Less &&
                  sEqual.DepthCompare == WorldProgramCompare.Equal &&
                  sGreaterEq.DepthCompare == WorldProgramCompare.LessEqual,
            "DecodeState mirrors retail reversed-Z depth compare to forward-Z (Greater->Less, GreaterEqual->LessEqual)");

        rig.Check(sGreaterEq.DepthEncoding == WorldProgramDepthEncoding.InvocationProjection &&
                  sGreaterEq.PassOrder == 2 &&
                  sGreaterEq.DepthEnabled &&
                  sGreaterEq.DepthWrite &&
                  sGreaterEq.Cull == WorldProgramCull.Back &&
                  sGreaterEq.ColorWriteMask == 15,
            "DecodeState sets InvocationProjection, PassOrder, depth flags, cull mode, and ColorWriteMask");

        // 2. Negated PolygonOffsetTable tiers 0, 1, 2 for forward-Z.
        WorldProgramState poly0 = T6MaterialPrograms.DecodeState(opaqueBits0, loadBits1: 0x0Du | (0u << 4), passOrder: 0);
        WorldProgramState poly1 = T6MaterialPrograms.DecodeState(opaqueBits0, loadBits1: 0x0Du | (1u << 4), passOrder: 0);
        WorldProgramState poly2 = T6MaterialPrograms.DecodeState(opaqueBits0, loadBits1: 0x0Du | (2u << 4), passOrder: 0);

        rig.Check(poly0.DepthBias == 0 && poly0.SlopeScaledDepthBias == 0f && poly0.DepthBiasClamp == 0f,
            "DecodeState polygon offset tier 0 is (0, 0, 0)");
        rig.Check(poly1.DepthBias == -256 && poly1.SlopeScaledDepthBias == -1f && poly1.DepthBiasClamp == 0f,
            "DecodeState polygon offset tier 1 is negated for forward-Z (-256, -1.0f, 0)");
        rig.Check(poly2.DepthBias == -512 && poly2.SlopeScaledDepthBias == -2f && poly2.DepthBiasClamp == 0f,
            "DecodeState polygon offset tier 2 is negated for forward-Z (-512, -2.0f, 0)");

        // 3. Composition routing: WorldOpaque vs WorldTransparency.
        uint blendedBits0 = opaqueBits0 | (1u << 8) | 5u | (6u << 4); // op=Add, src=SrcAlpha, dst=InvSrcAlpha
        WorldProgramState opaqueState = T6MaterialPrograms.DecodeState(opaqueBits0, loadBits1: 0x0Du, passOrder: 0); // depthWrite=1, blend=0
        WorldProgramState depthWriteBlendState = T6MaterialPrograms.DecodeState(blendedBits0, loadBits1: 0x0Du, passOrder: 0); // depthWrite=1, blend=1
        WorldProgramState transState = T6MaterialPrograms.DecodeState(blendedBits0, loadBits1: 0x0Cu, passOrder: 0); // depthWrite=0, blend=1

        rig.CheckEqual(T6MaterialPrograms.SelectComposition(opaqueState), WorldIndexedComposition.WorldOpaque,
            "SelectComposition routes opaque (depthWrite=1, blend=0) to WorldOpaque");
        rig.CheckEqual(T6MaterialPrograms.SelectComposition(depthWriteBlendState), WorldIndexedComposition.WorldOpaque,
            "SelectComposition routes depth-writing decal (depthWrite=1, blend=1) to WorldOpaque");
        rig.CheckEqual(T6MaterialPrograms.SelectComposition(transState), WorldIndexedComposition.WorldTransparency,
            "SelectComposition routes non-depth-writing blended pass (depthWrite=0, blend=1) to WorldTransparency");
        rig.CheckEqual(T6MaterialPrograms.SelectComposition(opaqueState, usesAfterOpaqueViewTexture: true), WorldIndexedComposition.WorldTransparency,
            "SelectComposition routes AfterOpaque per-view texture consumers (FloatZ/ResolvedScene) to WorldTransparency even when opaque/depth-writing");

        // 4. Sampler decoding: MinimumLod == 0f (Metal compatibility), Comparison == false, filter 5 rejected.
        WorldProgramSamplerBinding sampWrap = T6MaterialPrograms.DecodeSampler(samplerState: 0x02, slot: 0, textureQuality: 2);
        WorldProgramSamplerBinding sampClamp = T6MaterialPrograms.DecodeSampler(samplerState: 0xe2, slot: 15, textureQuality: 2);
        rig.Check(sampWrap.MinimumLod == 0f && !sampWrap.Comparison &&
                  sampWrap.AddressU == WorldProgramAddress.Wrap && sampWrap.AddressV == WorldProgramAddress.Wrap &&
                  sampWrap.ShaderRegister == 0,
            "DecodeSampler sets MinimumLod == 0f, Comparison == false, and Wrap addressing");
        rig.Check(sampClamp.MinimumLod == 0f && !sampClamp.Comparison &&
                  sampClamp.AddressU == WorldProgramAddress.Clamp && sampClamp.AddressV == WorldProgramAddress.Clamp &&
                  sampClamp.AddressW == WorldProgramAddress.Clamp && sampClamp.ShaderRegister == 15,
            "DecodeSampler decodes clamp U/V/W and preserves MinimumLod == 0f");

        bool rejectedComparison = false;
        try
        {
            _ = T6MaterialPrograms.DecodeSampler(samplerState: 0x65, slot: 6, textureQuality: 2);
        }
        catch (NotSupportedException)
        {
            rejectedComparison = true;
        }
        rig.Check(rejectedComparison, "DecodeSampler rejects filter 5 (comparison sampler) on non-sample_c resources");
    }

    static void CheckLiveMpRaidPrepareWorldBsp(T6HudRig rig)
    {
        XAssetDatabase db = rig.Game.Database;
        XMemory mem = db.Memory;
        uint gfxWorld = db.AssetsOfType(XAssetType.GfxWorld)
            .First(e => !db.IsDefault(XAssetType.GfxWorld, e.Name))
            .Header;

        var codeConstants = new T6CodeConstants(new T6SceneCodeInputs
        {
            CodeValues = T6CodeConstants.CreateRetailWorldDefaults(),
            CameraOrigin = Vector3.Zero,
            AllowEngineViewPatches = true,
        });

        using var codeImages = T6WorldCodeImages.PrepareForWorld(db, gfxWorld);
        using var programs = new T6MaterialPrograms();

        var logs = new List<string>();
        PreparedWorldBspResult result = programs.PrepareWorldBsp(db, gfxWorld, codeConstants, codeImages, log: logs.Add);

        // All mp_raid BSP surfaces (lit, litTrans, emissiveOpaque, emissiveTrans, including water_pool_mp_raid and water_pool_mp_la)
        // must prepare with 0 refusals.
        rig.CheckEqual(result.RefusedSurfaces.Count, 0,
            $"mp_raid PrepareWorldBsp refuses 0 BSP surfaces (refused={result.RefusedSurfaces.Count}; reasons: {string.Join("; ", result.RefusalReasons.Take(3))})");
        rig.Check(result.UniquePsoCount > 0 && result.UniquePsoCount <= 320,
            $"mp_raid PrepareWorldBsp UniquePsoCount={result.UniquePsoCount} is within <= 320 budget");
        rig.Check(result.Technique3Count > 0 && result.Technique4Count > 0 && result.Technique5Count > 0,
            $"mp_raid PrepareWorldBsp selects technique 3 ({result.Technique3Count} surfaces), technique 4 ({result.Technique4Count} surfaces), and technique 5 ({result.Technique5Count} surfaces)");
        rig.Check(result.OpaquePassCount > 0 && result.TransparentPassCount > 0,
            $"mp_raid PrepareWorldBsp splits opaque ({result.OpaquePassCount}) and transparent ({result.TransparentPassCount}) draws");

        var waterDraws = result.Draws.Where(d =>
            d.MaterialName.Contains("water_pool_mp_raid", StringComparison.OrdinalIgnoreCase) ||
            d.MaterialName.Contains("water_pool_mp_la", StringComparison.OrdinalIgnoreCase)).ToList();
        rig.Check(waterDraws.Count > 0 &&
                  waterDraws.All(d => d.Composition == WorldIndexedComposition.WorldTransparency &&
                                      d.Program.UsesFloatZ && d.Program.UsesResolvedScene),
            $"mp_raid water pool draws ({waterDraws.Count}) route to WorldTransparency with both FloatZ and ResolvedScene ViewInput slots");

        // Verify SortPriority == material.SortKey, MinimumLod == 0f on all samplers, InvocationProjection on all PSOs,
        // and t13/t15 per-draw overrides populated whenever declared on the PSO.
        var assets = new T6UiAssets(db);
        var sortKeyByName = new Dictionary<string, byte>(StringComparer.Ordinal);
        foreach (var entry in db.AssetsOfType(XAssetType.Material))
        {
            var m = assets.MaterialAt(entry.Header);
            sortKeyByName[m.Name] = m.SortKey;
        }

        bool allSortPriorityMatch = true;
        int drawsWithT13Override = 0;
        int drawsWithT15Override = 0;
        bool allDeclaredOverridesPopulated = true;

        foreach (PreparedPassDraw draw in result.Draws)
        {
            if (sortKeyByName.TryGetValue(draw.MaterialName, out byte expectedSortKey) &&
                draw.SortPriority != expectedSortKey)
            {
                allSortPriorityMatch = false;
            }

            if (draw.Program.LightmapBindingIndex >= 0)
            {
                bool hasT13 = draw.TextureOverrides.Any(ov =>
                    ov.Binding == draw.Program.LightmapBindingIndex &&
                    ov.ShaderRegister == T6MaterialPrograms.LightmapTextureRegister);
                if (!hasT13) allDeclaredOverridesPopulated = false;
                else ++drawsWithT13Override;
            }

            if (draw.Program.ReflectionProbeBindingIndex >= 0)
            {
                bool hasT15 = draw.TextureOverrides.Any(ov =>
                    ov.Binding == draw.Program.ReflectionProbeBindingIndex &&
                    ov.ShaderRegister == T6MaterialPrograms.ReflectionProbeTextureRegister);
                if (!hasT15) allDeclaredOverridesPopulated = false;
                else ++drawsWithT15Override;
            }
        }

        bool allSamplersMetalSafe = result.UniquePrograms.All(p =>
            p.State.DepthEncoding == WorldProgramDepthEncoding.InvocationProjection &&
            p.Samplers.All(s => s.MinimumLod == 0f && !s.Comparison));

        rig.Check(allSortPriorityMatch, "all prepared mp_raid BSP draws carry SortPriority == material.SortKey");
        rig.Check(allDeclaredOverridesPopulated && drawsWithT13Override > 0 && drawsWithT15Override > 0,
            $"mp_raid per-draw t13 ({drawsWithT13Override} draws) and t15 ({drawsWithT15Override} draws) overrides populated on every pass declaring them");
        rig.Check(allSamplersMetalSafe, "all mp_raid PSOs use InvocationProjection, MinimumLod == 0f, and Comparison == false");
    }

    static void CheckSyntheticRefusalFallback(T6HudRig rig)
    {
        XAssetDatabase db = rig.Game.Database;
        XMemory mem = db.Memory;
        uint gfxWorld = db.AssetsOfType(XAssetType.GfxWorld)
            .First(e => !db.IsDefault(XAssetType.GfxWorld, e.Name))
            .Header;

        uint dpvs = gfxWorld + L.GfxWorld.dpvs;
        uint surfacesPtr = mem.U32(dpvs + L.GfxWorldDpvsStatic.surfaces);
        uint sunPrimaryLightIndex = mem.U32(gfxWorld + L.GfxWorld.sunPrimaryLightIndex);

        // Pick two distinct drawable lit BSP surfaces:
        // 1) poison surface A with a null material pointer
        // 2) poison surface B's pass loadBits0 with wireframe bit 31 (0x80000000u)
        uint surfA = uint.MaxValue;
        uint surfB = uint.MaxValue;
        uint surfBStateBitsAddr = 0u;

        foreach (uint s in T6MaterialPrograms.EnumerateLitBspSurfaceIndices(mem, gfxWorld))
        {
            uint surf = surfacesPtr + s * L.GfxSurface.Size;
            if ((mem.U8(surf + L.GfxSurface.flags) & 0xc) != 0)
                continue;
            if (mem.U16(surf + L.GfxSurface.tris + L.srfTriangles_t.triCount) == 0)
                continue;
            uint matPtr = mem.U32(surf + L.GfxSurface.material);
            byte primaryLight = mem.U8(surf + L.GfxSurface.primaryLightIndex);
            int tech = T6MaterialPrograms.SelectLitTechnique(mem, matPtr, primaryLight, sunPrimaryLightIndex);
            if (tech < 0)
                continue;

            if (surfA == uint.MaxValue)
            {
                surfA = s;
                continue;
            }

            if (matPtr != mem.U32(surfacesPtr + surfA * L.GfxSurface.Size + L.GfxSurface.material))
            {
                byte entry = mem.U8(matPtr + L.Material.stateBitsEntry + (uint)tech);
                uint stateBitsTable = mem.U32(matPtr + L.Material.stateBitsTable);
                if (entry != 0xff && stateBitsTable != 0)
                {
                    surfB = s;
                    surfBStateBitsAddr = stateBitsTable + (uint)(entry * L.GfxStateBits.Size) + L.GfxStateBits.loadBits;
                    break;
                }
            }
        }

        rig.Check(surfA != uint.MaxValue && surfB != uint.MaxValue && surfBStateBitsAddr != 0,
            "located two distinct drawable mp_raid lit BSP surfaces for synthetic refusal fallback test");

        uint surfAMatField = surfacesPtr + surfA * L.GfxSurface.Size + L.GfxSurface.material;
        uint origMatA = mem.U32(surfAMatField);
        uint origLoadBits0B = mem.U32(surfBStateBitsAddr);

        var codeConstants = new T6CodeConstants(new T6SceneCodeInputs
        {
            CodeValues = T6CodeConstants.CreateRetailWorldDefaults(),
            CameraOrigin = Vector3.Zero,
            AllowEngineViewPatches = true,
        });
        using var codeImages = T6WorldCodeImages.PrepareForWorld(db, gfxWorld);
        using var programs = new T6MaterialPrograms();
        var refusalLogs = new List<string>();

        PreparedWorldBspResult result;
        try
        {
            mem.W32(surfAMatField, 0u);
            mem.W32(surfBStateBitsAddr, origLoadBits0B | 0x80000000u); // wireframe -> rejected by DecodeState
            result = programs.PrepareWorldBsp(db, gfxWorld, codeConstants, codeImages, log: refusalLogs.Add);
        }
        finally
        {
            mem.W32(surfAMatField, origMatA);
            mem.W32(surfBStateBitsAddr, origLoadBits0B);
        }

        rig.Check(result.RefusedSurfaces.Contains(surfA) && result.RefusedSurfaces.Contains(surfB),
            $"refused invalid surfaces ({surfA}, {surfB}) are recorded in RefusedSurfaces (total refused={result.RefusedSurfaces.Count})");
        rig.Check(refusalLogs.Count >= 2 && result.RefusalReasons.Count >= 2,
            $"refusal reasons are logged ({refusalLogs.Count} log entries)");
        rig.Check(result.PreparedDrawCount > 0 && result.UniquePsoCount > 0,
            $"valid surfaces continue preparing cleanly despite refusals ({result.PreparedDrawCount} draws, {result.UniquePsoCount} PSOs)");
    }
}
