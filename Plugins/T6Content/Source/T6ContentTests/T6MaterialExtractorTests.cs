using T6.Content;

// material-extractor: the v1 colour-image rule of T6MaterialExtractor.SelectColorImage on synthetic texture tables
// (no BO2 game files needed). G-B14c: with several COLOR_MAP (semantic 2) textures and none named "colorMap", the
// image is the one the selected pass 0 binds as a material sampler (R_SetupPass 008ecbc0, by name hash).
internal static class T6MaterialExtractorTests
{
    static int checks;

    static void Check(bool condition, string name)
    {
        ++checks;
        if (!condition)
            throw new InvalidDataException($"material-extractor: {name}");
    }

    public static int Run()
    {
        // The skin family's table (census 455B56820F37AB8D.json): a rim mask and the colour map, both semantic 2, plus
        // a normal map and a spec map; the pass samples 2351529600 / 2485960688 / 4030327853.
        var skin = new List<T6MaterialExtractor.Texture>
        {
            new(2247950716, T6MaterialExtractor.SemanticColorMap, "c_gen_arm_rim_mask_norim_c"),
            new(4030327853, T6MaterialExtractor.SemanticColorMap, "~-gc_zom_zombie_head_k_c"),
            new(2351529600, 5, "c_zom_zombie_head_k_n"),
            new(2485960688, 8, "c_zom_zombie_head_k_s"),
        };
        uint[] skinPass = [2351529600, 2485960688, 4030327853];
        Check(T6MaterialExtractor.SelectColorImage("skin", skin, skinPass) == "~-gc_zom_zombie_head_k_c", "skin: sampled colour map chosen");
        Check(T6MaterialExtractor.SelectColorImage("skin", skin, null) is null, "skin: no pass table, ambiguous");
        Check(T6MaterialExtractor.SelectColorImage("skin", skin, [2351529600]) is null, "skin: pass samples neither colour map");
        Check(T6MaterialExtractor.SelectColorImage("skin", skin, [2247950716, 4030327853]) is null, "skin: pass samples both colour maps");

        // The "colorMap" name hash still decides first (mp_raid-style materials are unchanged).
        var named = new List<T6MaterialExtractor.Texture>
        {
            new(T6MaterialExtractor.ColorMapNameHash, T6MaterialExtractor.SemanticColorMap, "named"),
            new(4030327853, T6MaterialExtractor.SemanticColorMap, "other"),
        };
        Check(T6MaterialExtractor.SelectColorImage("named", named, [4030327853]) == "named", "colorMap name wins over the pass table");
        Check(T6MaterialExtractor.SelectColorImage("named", named, null) == "named", "colorMap name without pass table");

        // Single semantic-2 texture, and the semantic-less colorMap fallback.
        var single = new List<T6MaterialExtractor.Texture>
        {
            new(1, T6MaterialExtractor.SemanticColorMap, "only"),
            new(2, 5, "normal"),
        };
        Check(T6MaterialExtractor.SelectColorImage("single", single, null) == "only", "single colour map");
        var none = new List<T6MaterialExtractor.Texture> { new(T6MaterialExtractor.ColorMapNameHash, 0, "byname"), new(2, 5, "n") };
        Check(T6MaterialExtractor.SelectColorImage("none", none, null) == "byname", "no semantic, colorMap name");
        Check(T6MaterialExtractor.SelectColorImage("bare", [new(2, 5, "n")], null) is null, "no colour map at all");

        // G-B14i: a pass that samples two COLOR_MAP-semantic images (the thermal weapon / optic lens / reticle programs)
        // combines them in its program: no single colour image, whether or not the material is drawn by MJ01 v1.
        var thermal = new List<T6MaterialExtractor.Texture>
        {
            new(10, T6MaterialExtractor.SemanticColorMap, "heat"),
            new(11, T6MaterialExtractor.SemanticColorMap, "colour"),
            new(12, T6MaterialExtractor.SemanticColorMap, "unsampled"),
        };
        Check(T6MaterialExtractor.SelectColorImage("thermal", thermal, [10, 11]) is null, "thermal: two sampled colour maps, none chosen");
        Check(T6MaterialExtractor.SelectColorImage("thermal", thermal, [10, 11], drawnByV1: false) is null,
            "thermal: the choice does not depend on the draw route");
        Check(T6MaterialExtractor.SelectColorImage("skin", skin, skinPass, drawnByV1: false) == "~-gc_zom_zombie_head_k_c",
            "skin drawn by its transcription: the same colour image (texture indexing), no v1 divergence logged");

        // G-B14i: the lit model program (mc_lit_sm_r0c0n0s0, PS F47F9FE6): its transcription and published names.
        string model = T6LprobeShader.HlslOf(T6LprobeProgram.Model);
        Check(model == T6LprobeShader.ModelHlsl && model.Contains("(OcclusionAmount).xxx", StringComparison.Ordinal) &&
            model.Contains("(OcclusionAmount).yyy", StringComparison.Ordinal) && model.Contains("(OcclusionAmount).zzz", StringComparison.Ordinal) &&
            model.Contains("FerriteDirectionalLighting(r2.xyz)", StringComparison.Ordinal) &&
            !model.Contains("(hdrControl0)", StringComparison.Ordinal) && !model.Contains("T6WeaponParam2", StringComparison.Ordinal),
            "model program: occlusionAmount .x / .y / .z, the light-grid lookup MAPPED, no hdrControl0 (E1), no weaponParam2");
        Check(T6LprobeShader.TextureNamesOf(T6LprobeProgram.Model).SequenceEqual(["ColorMap", "NormalMap", "SpecularMap"]) &&
            T6LprobeShader.ModelTextureHashes.SequenceEqual([2695565377u, 1507003663u, 887934131u]),
            "model program: t0 colorMap / t1 normalMap / t2 specularMap by the pass's sampler name hashes");
        Check(T6LprobeShader.HlslOf(T6LprobeProgram.Camo) == T6LprobeShader.Hlsl && T6LprobeShader.HlslOf(T6LprobeProgram.Cloth) == T6LprobeShader.ClothHlsl,
            "camo / cloth programs unchanged by the program selector");

        // G-B14k: the lit model programs without a specular map (mc_lit_sm_r0c0n0x0, PS 46035921) and with a detail normal map
        // (mc_lit_sm_r0c0d0n0, PS C4E6DF5A), both transcribed from the zone's DXBC with the camo VS.
        string noSpecular = T6LprobeShader.HlslOf(T6LprobeProgram.ModelNoSpecularMap);
        Check(noSpecular == T6LprobeShader.ModelNoSpecularMapHlsl &&
            noSpecular.Contains("r1.w = mad(r1.w, 0.959999979f, 0.0399999991f);", StringComparison.Ordinal) &&
            noSpecular.Contains("r0.y = r3.w * 13.0f;", StringComparison.Ordinal) &&
            noSpecular.Contains("FerriteDirectionalLighting(r2.xyz)", StringComparison.Ordinal) &&
            noSpecular.Contains("FerritePrimitiveReflection(r5.xyz, r1.w)", StringComparison.Ordinal) &&
            !noSpecular.Contains("SpecularMap", StringComparison.Ordinal) && !noSpecular.Contains("OcclusionAmount", StringComparison.Ordinal) &&
            !noSpecular.Contains("(hdrControl0)", StringComparison.Ordinal),
            "model-nospec program: Fresnel 0.04 + 0.96 * 2^(-10 H.L), gloss from colour-map alpha, light grid MAPPED, reflection, " +
            "no specular map / occlusionAmount / hdrControl0");
        Check(T6LprobeShader.TextureNamesOf(T6LprobeProgram.ModelNoSpecularMap).SequenceEqual(["ColorMap", "NormalMap"]) &&
            T6LprobeShader.ModelNoSpecularMapTextureHashes.SequenceEqual([2695565377u, 1507003663u]),
            "model-nospec program: t0 colorMap / t1 normalMap by the pass's sampler name hashes");
        string detailProgram = T6LprobeShader.HlslOf(T6LprobeProgram.ModelDetail);
        Check(detailProgram == T6LprobeShader.ModelDetailHlsl &&
            detailProgram.Contains("r0.xy = v2.xy * (DetailScale).xy;", StringComparison.Ordinal) &&
            detailProgram.Contains("r0.xy = mad((DetailScale).zz, r0.xy, r0.zw);", StringComparison.Ordinal) &&
            detailProgram.Contains("r1.xyz = FerriteDirectionalLighting(r0.xyz);", StringComparison.Ordinal) &&
            detailProgram.IndexOf("FerriteDirectionalLighting(r0.xyz)", StringComparison.Ordinal) <
                detailProgram.IndexOf("r0.x = saturate(dot((float4(FerriteViewSunDirection(), 0.0f)).xyz, r0.xyz));", StringComparison.Ordinal) &&
            !detailProgram.Contains("FerritePrimitiveReflection", StringComparison.Ordinal) &&
            !detailProgram.Contains("SpecularMap", StringComparison.Ordinal) && !detailProgram.Contains("(hdrControl0)", StringComparison.Ordinal),
            "model-detail program: detailScale .xy uv / .z normal weight, light grid MAPPED on the normal before N.L overwrites r0.x, " +
            "diffuse only (no reflection, no specular), no hdrControl0");
        Check(T6LprobeShader.TextureNamesOf(T6LprobeProgram.ModelDetail).SequenceEqual(["ColorMap", "NormalMap", "DetailMap"]) &&
            T6LprobeShader.ModelDetailTextureHashes.SequenceEqual([2695565377u, 1507003663u, 3948059469u]) &&
            T6LprobeShader.DetailScaleHash == 148072969u,
            "model-detail program: t0 colorMap / t1 normalMap / t2 detailMap, detailScale hash");
        Check(T6LprobeShader.ModelNoSpecularMapPixelSha256.StartsWith("46035921", StringComparison.Ordinal) &&
            T6LprobeShader.ModelDetailPixelSha256.StartsWith("C4E6DF5A", StringComparison.Ordinal) &&
            T6LprobeShader.ModelNoSpecularMapPixelSha256.Length == 64 && T6LprobeShader.ModelDetailPixelSha256.Length == 64,
            "model-nospec / model-detail retail PS digests");

        // G-B14m: the lit model PS F47F9FE6 with the uv-scrolling VS 3BF84C38 (the Pack-a-Punch belts): the same pixel
        // transcription on the scrolled uv (Custom[2]), the VS's `add o2.y, v2.y, -cb2[0].z` on R_SetGameTime's f = frac(t).
        string scroll = T6LprobeShader.HlslOf(T6LprobeProgram.ModelUvScroll);
        const string modelPixelV2 = "precise float4 v2 = float4(input.TexCoord0, 0.0f, 0.0f);";
        const string scrollPixelV2 = "precise float4 v2 = float4(input.Custom[2].xy, 0.0f, 0.0f);";
        string modelPixel = model[model.IndexOf("void LprobePixel", StringComparison.Ordinal)..];
        string scrollPixel = scroll[scroll.IndexOf("void LprobePixel", StringComparison.Ordinal)..];
        Check(scroll == T6LprobeShader.ModelUvScrollHlsl && scrollPixel.Contains(scrollPixelV2, StringComparison.Ordinal) &&
            scrollPixel.Replace(scrollPixelV2, modelPixelV2, StringComparison.Ordinal) == modelPixel &&
            scroll.Contains("o2.y = input.TexCoord0.y + -(T6GameTime()).z;", StringComparison.Ordinal) &&
            scroll.Contains("o2.x = input.TexCoord0.x;", StringComparison.Ordinal) &&
            scroll.Contains("output.Custom[2] = o2;", StringComparison.Ordinal) &&
            scroll.Contains("precise float f = t - floor(t);", StringComparison.Ordinal) &&
            scroll.Contains("FerriteGameTime()", StringComparison.Ordinal) &&
            scroll.Contains("output.Custom[1] = T6SceneFogVertex(", StringComparison.Ordinal) &&
            scroll.Contains("output.Custom[0] = float4(FerriteReflectionCorrection(", StringComparison.Ordinal) &&
            !model.Contains("T6GameTime", StringComparison.Ordinal) && !scroll.Contains("(hdrControl0)", StringComparison.Ordinal),
            "model-scroll program: PS F47F9FE6's transcription on v2 = the scrolled uv, VS o2.y = v2.y - gameTime.z (frac of the " +
            "view's game time), the camo VS's SH ratio and fog; the model program unchanged");
        Check(T6LprobeShader.TextureNamesOf(T6LprobeProgram.ModelUvScroll).SequenceEqual(T6LprobeShader.ModelTextureNames) &&
            T6LprobeShader.UvScrollVertexSha256.StartsWith("3BF84C38", StringComparison.Ordinal) &&
            T6LprobeShader.UvScrollVertexSha256.Length == 64 && T6LprobeShader.GameTimeArgument == 0x01000019u,
            "model-scroll program: the model program's textures, the uv-scrolling VS digest, the gameTime code constant 0x19");
        // The model program's text is unchanged by the ModelPixel factoring (its fixture hash, G-B14i, is of the LF text: a
        // checkout with CRLF line endings compiles the raw strings with CRLF).
        string modelDigest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(model.Replace("\r\n", "\n", StringComparison.Ordinal))));
        Check(modelDigest.StartsWith("9AE7A8C1", StringComparison.Ordinal),
            $"model program HLSL (LF) is byte-identical to the G-B14i transcription (SHA-256 9AE7A8C1; got {modelDigest[..8]})");

        // The afterlife ghost program (PS 8DABBAF5, T6GhostMaterial.cs): MAPPED light grid and reflection, the six $Globals rows,
        // the scrolling swatches on FerriteGameTime, the alpha as Opacity, and the E1 tail.
        string ghost = T6LprobeShader.HlslOf(T6LprobeProgram.Ghost);
        Check(ghost == T6GhostShader.Hlsl && ghost.Contains("FerriteDirectionalLighting(r3.xyz)", StringComparison.Ordinal) &&
            ghost.Contains("FerritePrimitiveReflection(r6.xyz, r0.y)", StringComparison.Ordinal) &&
            T6GhostShader.RowNames.All(row => ghost.Contains($"({row})", StringComparison.Ordinal)) &&
            ghost.Contains("FerriteGameTime()", StringComparison.Ordinal) && ghost.Contains("output.Opacity = o0.w;", StringComparison.Ordinal) &&
            ghost.Contains("DetailSwatch1.Sample(DetailSwatch1Sampler", StringComparison.Ordinal) &&
            ghost.Contains("DetailSwatch2.Sample(DetailSwatch2Sampler", StringComparison.Ordinal) &&
            !ghost.Contains("(hdrControl0)", StringComparison.Ordinal) && !ghost.Contains("lightingLookupScale", StringComparison.Ordinal) &&
            !ghost.Contains("reflectionProbe.", StringComparison.Ordinal) && !ghost.Contains("modelLighting.", StringComparison.Ordinal) &&
            !ghost.Contains("ColorMap", StringComparison.Ordinal),
            "ghost program: light grid / reflection MAPPED, GhostRow5..10, scrolling swatches, Opacity, E1, no colour map");
        Check(T6LprobeShader.TextureNamesOf(T6LprobeProgram.Ghost).SequenceEqual(["NormalMap", "DetailSwatch1", "DetailSwatch2"]) &&
            T6GhostShader.TextureHashes.SequenceEqual([2485960688u, 1415073722u, 1415073721u]) &&
            T6GhostShader.PixelSha256.StartsWith("8DABBAF5", StringComparison.Ordinal) &&
            T6GhostShader.ClothVertexSha256.StartsWith("B1BACC64", StringComparison.Ordinal),
            "ghost program: t0 Normal_Map / t1 Detail_Swatch_1 / t2 Detail_Swatch_2, retail PS and the cloth VS digests");

        // Untranscribed mc/ model fallback MJ01 v2 routing and document shape (lit light-grid + sun + fog, emissive unlit + fog).
        var litModel = new T6MaterialInfo("mc/mtl_prop_crate", "crate_c", false, null, false, Technique: 5);
        var maskedModel = new T6MaterialInfo("mc/mtl_char_gear", "gear_c", false, 0.5f, true, Technique: 4);
        var emissiveModel = new T6MaterialInfo("mc/mtl_unlit_sign", "sign_c", false, null, false, Technique: 3);
        var worldBsp = new T6MaterialInfo("wc/wall_concrete", "wall_c", false, null, false, Technique: 5);
        var ui2d = new T6MaterialInfo("mc/ui_2d_only", "ui_c", true, null, true, Technique: 2);
        Check(T6MaterialExtractor.ShouldUseModelFallback(litModel) &&
            T6MaterialExtractor.ShouldUseModelFallback(maskedModel) &&
            T6MaterialExtractor.ShouldUseModelFallback(emissiveModel) &&
            !T6MaterialExtractor.ShouldUseModelFallback(worldBsp) &&
            !T6MaterialExtractor.ShouldUseModelFallback(ui2d),
            "model fallback applies only to untranscribed mc/ world-lit (4..14) and emissive (3) materials");

        using (var litDoc = System.Text.Json.JsonDocument.Parse(
            T6ContentPlugin.WriteModelFallbackMaterialDocument("materials/t6content/mc/mtl_prop_crate.vmt", "textures/t6content/crate_c", litModel)))
        {
            var shader = litDoc.RootElement.GetProperty("shader");
            string hlsl = shader.GetProperty("hlsl").GetString()!;
            Check(litDoc.RootElement.GetProperty("version").GetInt32() == 2 &&
                shader.GetProperty("shadingModel").GetString() == "defaultLit" &&
                shader.GetProperty("blendMode").GetString() == "opaque" &&
                shader.GetProperty("appliesOwnFog").GetBoolean() &&
                hlsl.Contains("FerriteDirectionalLighting(n)", StringComparison.Ordinal) &&
                hlsl.Contains("FerriteViewSunDirection()", StringComparison.Ordinal) &&
                hlsl.Contains("FerritePrimaryLightVisibility()", StringComparison.Ordinal) &&
                hlsl.Contains("output.BaseColor = 0.0f;", StringComparison.Ordinal) &&
                !hlsl.Contains("(hdrControl0)", StringComparison.Ordinal) &&
                shader.GetProperty("parameters").GetArrayLength() == 7,
                "lit model fallback: MJ01 v2 defaultLit opaque, light-grid + sun + T6WorldFog, E1 neutral BaseColor");
        }
        using (var maskedDoc = System.Text.Json.JsonDocument.Parse(
            T6ContentPlugin.WriteModelFallbackMaterialDocument("materials/t6content/mc/mtl_char_gear.vmt", "textures/t6content/gear_c", maskedModel)))
        {
            var shader = maskedDoc.RootElement.GetProperty("shader");
            string hlsl = shader.GetProperty("hlsl").GetString()!;
            Check(shader.GetProperty("blendMode").GetString() == "masked" &&
                shader.GetProperty("twoSided").GetBoolean() &&
                MathF.Abs(shader.GetProperty("opacityMaskClipValue").GetSingle() - 0.5f) < 1e-6f &&
                hlsl.Contains("output.OpacityMask =", StringComparison.Ordinal),
                "masked two-sided model fallback: blendMode masked, opacityMaskClipValue, twoSided, OpacityMask");
        }
        using (var emissiveDoc = System.Text.Json.JsonDocument.Parse(
            T6ContentPlugin.WriteModelFallbackMaterialDocument("materials/t6content/mc/mtl_unlit_sign.vmt", null, emissiveModel)))
        {
            var shader = emissiveDoc.RootElement.GetProperty("shader");
            string hlsl = shader.GetProperty("hlsl").GetString()!;
            Check(shader.GetProperty("shadingModel").GetString() == "unlit" &&
                shader.GetProperty("appliesOwnFog").GetBoolean() &&
                !hlsl.Contains("FerriteDirectionalLighting", StringComparison.Ordinal) &&
                !hlsl.Contains("ColorMap.Sample", StringComparison.Ordinal) &&
                shader.GetProperty("parameters").GetArrayLength() == 6,
                "emissive untextured model fallback: MJ01 v2 unlit, T6WorldFog only, no ColorMap sampler");
        }

        // Retail LoadBits0 / LoadBits1 exact blend mode decoding.
        Check(T6MaterialExtractor.DecodeBlendMode(0x18128812u, 0xdu) == T6MaterialBlendMode.Opaque &&
            T6MaterialExtractor.DecodeBlendMode(0x18129012u, 0xdu) == T6MaterialBlendMode.Masked &&
            T6MaterialExtractor.DecodeBlendMode(0x19288165u, 0xcu) == T6MaterialBlendMode.Translucent &&
            T6MaterialExtractor.DecodeBlendMode(0x19284165u, 0xcu) == T6MaterialBlendMode.Translucent &&
            T6MaterialExtractor.DecodeBlendMode(0x19218922u, 0xcu) == T6MaterialBlendMode.Additive &&
            T6MaterialExtractor.DecodeBlendMode(0x19288962u, 0xcu) == T6MaterialBlendMode.AlphaComposite,
            "DecodeBlendMode: opaque, masked, translucent (lens/glass), additive (ui3d reticle), alphaComposite (3D reticles)");

        // Viewmodel optic lens, viewmodel transparent glass, and 3D reticle MJ01 v2 documents.
        var lensMat = new T6LprobeMaterial(
            [
                new(0, 2485960688, 0, 0, 20, 5, 0, 0, "mtl_t6_attach_optic_reflex_lens_nml"),
                new(1, 3053961470, 0, 0, 20, 2, 0, 0, "~-gmtl_t6_attach_optic_reflex_lens_col"),
                new(2, 3548237271, 0, 0, 20, 2, 0, 0, "~-rmtl_t6_attach_optic_reflex~4b36dbe7"),
                new(3, 2940931118, 0, 0, 20, 8, 0, 0, "~-gmtl_t6_attach_optic_reflex_lens_spc"),
            ],
            null,
            LitConstants:
            [
                new(1307013020, "Specular_Amo", 0.5f, 0, 0, 1),
                new(211931156, "Reflection_A", 3.0f, 0, 0, 1),
                new(994574754, "Specular_Dec", 0.2f, 0, 0, 1),
            ],
            Optic: T6OpticFamily.OpticLens);
        var lensInfo = new T6MaterialInfo("mc/mtl_t6_attach_optic_reflex_lens", null, true, null, false,
            Lprobe: lensMat, Technique: 5, BlendMode: T6MaterialBlendMode.Translucent);
        Check(!T6MaterialExtractor.ShouldUseModelFallback(lensInfo),
            "optic lens: routes to transcribed MJ01 v2, not T6ModelFallbackShader");
        using (var lensDoc = System.Text.Json.JsonDocument.Parse(
            T6ContentPlugin.WriteLprobeMaterialDocument("materials/t6content/mc/mtl_t6_attach_optic_reflex_lens.vmt", lensMat, lensInfo)))
        {
            var shader = lensDoc.RootElement.GetProperty("shader");
            string hlsl = shader.GetProperty("hlsl").GetString()!;
            Check(lensDoc.RootElement.GetProperty("version").GetInt32() == 2 &&
                shader.GetProperty("shadingModel").GetString() == "unlit" &&
                shader.GetProperty("blendMode").GetString() == "translucent" &&
                shader.GetProperty("appliesOwnFog").GetBoolean() &&
                shader.GetProperty("lightingInputs").GetBoolean() &&
                hlsl.Contains("output.Opacity = o0.w;", StringComparison.Ordinal) &&
                hlsl.Contains("o0.w = sqrt(r1.w);", StringComparison.Ordinal) &&
                !hlsl.Contains("(hdrControl0)", StringComparison.Ordinal),
                "optic lens: MJ01 v2 unlit + lightingInputs, translucent, appliesOwnFog, sqrt(r1.w) Opacity, E1 radiance");
        }

        var vmGlassMat = new T6LprobeMaterial(
            [
                new(0, 2485960688, 0, 0, 20, 5, 0, 0, "mtl_t6_wpn_briefcase_bomb_lens_nml"),
                new(1, 3053961470, 0, 0, 20, 2, 0, 0, "~-gmtl_t6_wpn_briefcase_bomb_lens_col"),
                new(2, 2351529600, 0, 0, 20, 8, 0, 0, "~~-gmtl_t6_wpn_briefcase_bomb~a7e01639"),
            ],
            null,
            LitConstants:
            [
                new(1307013020, "Specular_Amo", 1.0f, 0, 0, 1),
                new(211931156, "Reflection_A", 0.2f, 0, 0, 1),
            ],
            Optic: T6OpticFamily.ViewmodelTransparent);
        var vmGlassInfo = new T6MaterialInfo("mc/mtl_t6_wpn_briefcase_bomb_lens", null, true, null, false,
            Lprobe: vmGlassMat, Technique: 5, BlendMode: T6MaterialBlendMode.Translucent);
        using (var vmGlassDoc = System.Text.Json.JsonDocument.Parse(
            T6ContentPlugin.WriteLprobeMaterialDocument("materials/t6content/mc/mtl_t6_wpn_briefcase_bomb_lens.vmt", vmGlassMat, vmGlassInfo)))
        {
            var shader = vmGlassDoc.RootElement.GetProperty("shader");
            Check(shader.GetProperty("shadingModel").GetString() == "unlit" &&
                shader.GetProperty("blendMode").GetString() == "translucent" &&
                shader.GetProperty("lightingInputs").GetBoolean() &&
                shader.GetProperty("appliesOwnFog").GetBoolean(),
                "viewmodel transparent: MJ01 v2 unlit + lightingInputs, translucent, appliesOwnFog");
        }

        var reticleMat = new T6LprobeMaterial(
            [
                new(0, 1436567410, 0, 0, 20, 2, 0, 0, "mtl_t6_attach_optic_reticle_noise"),
                new(1, 3053961470, 0, 0, 244, 2, 0, 0, "mtl_t6_attach_optic_reflex_reticle_09"),
            ],
            null,
            LitConstants:
            [
                new(3237798641, "Glow_Color", 1.01f, 0.01f, 0.01f, 1),
                new(2875883048, "Emissive_Amo", 10.21f, 0, 0, 1),
                new(1689032953, "Noise_Scale", 4.75f, 0, 0, 1),
                new(4000797241, "Color_Map_Sc", 18.68f, 0, 0, 1),
                new(746727556, "Glow_Falloff", 2.4f, 0, 0, 1),
                new(3994589023, "Color_Map_No", 0.1f, 0, 0, 1),
                new(3752577006, "Background", 0, 0, 0, 1),
                new(701365634, "Reticle_Colo", 0.99f, 0.53f, 0.53f, 1),
            ],
            Optic: T6OpticFamily.ReticleDynamic);
        var reticleInfo = new T6MaterialInfo("mc/mtl_t6_attach_optic_reflex_reticle_09", null, true, null, false,
            Lprobe: reticleMat, Technique: 3, BlendMode: T6MaterialBlendMode.AlphaComposite);
        Check(!T6MaterialExtractor.ShouldUseModelFallback(reticleInfo),
            "reticle dynamic: routes to transcribed MJ01 v2, not T6ModelFallbackShader");
        using (var reticleDoc = System.Text.Json.JsonDocument.Parse(
            T6ContentPlugin.WriteLprobeMaterialDocument("materials/t6content/mc/mtl_t6_attach_optic_reflex_reticle_09.vmt", reticleMat, reticleInfo)))
        {
            var shader = reticleDoc.RootElement.GetProperty("shader");
            string hlsl = shader.GetProperty("hlsl").GetString()!;
            Check(shader.GetProperty("shadingModel").GetString() == "unlit" &&
                shader.GetProperty("blendMode").GetString() == "alphaComposite" &&
                shader.GetProperty("appliesOwnFog").GetBoolean() &&
                !shader.TryGetProperty("lightingInputs", out _) &&
                hlsl.Contains("FerriteCustomPrimitiveData(6)", StringComparison.Ordinal) &&
                shader.GetProperty("parameters").GetArrayLength() == 10,
                "reticle dynamic: MJ01 v2 unlit alphaComposite, weaponParam0 slot 6, 8 vector + 2 texture parameters");
        }

        // Untextured wpc_cod7water_* Converted-mode fallback produces translucent water tint (never solid white).
        var waterInfo = new T6MaterialInfo("wc/water_pool", null, true, null, true,
            Technique: 5, BlendMode: T6MaterialBlendMode.Translucent, WaterFallback: true);
        using (var waterDoc = System.Text.Json.JsonDocument.Parse(
            T6ContentPlugin.WriteWaterFallbackMaterialDocument("materials/t6content/wc/water_pool.vmt", waterInfo)))
        {
            var shader = waterDoc.RootElement.GetProperty("shader");
            Check(waterDoc.RootElement.GetProperty("version").GetInt32() == 2 &&
                shader.GetProperty("shadingModel").GetString() == "unlit" &&
                shader.GetProperty("blendMode").GetString() == "translucent" &&
                shader.GetProperty("appliesOwnFog").GetBoolean(),
                "water fallback: MJ01 v2 unlit translucent water tint with T6WorldFog");
        }

        Console.WriteLine($"material-extractor: {checks} checks passed");
        return 0;
    }

    /// <summary>The lit model programs (G-B14i, G-B14k: with the camo VS; G-B14m: PS F47F9FE6 with the uv-scrolling VS): census
    /// option suffix, program, retail PS, retail VS.</summary>
    static readonly (string Option, T6LprobeProgram Program, string PixelSha256, string VertexSha256)[] ModelPrograms =
    [
        ("model", T6LprobeProgram.Model, T6LprobeShader.ModelPixelSha256, T6LprobeShader.CamoVertexSha256),
        ("model-nospec", T6LprobeProgram.ModelNoSpecularMap, T6LprobeShader.ModelNoSpecularMapPixelSha256, T6LprobeShader.CamoVertexSha256),
        ("model-detail", T6LprobeProgram.ModelDetail, T6LprobeShader.ModelDetailPixelSha256, T6LprobeShader.CamoVertexSha256),
        ("model-scroll", T6LprobeProgram.ModelUvScroll, T6LprobeShader.ModelPixelSha256, T6LprobeShader.UvScrollVertexSha256),
    ];

    /// <summary>
    /// material-census &lt;install&gt; &lt;map&gt; [--mode=zombies --inspection] [--group=&lt;group&gt;] [--expect-model=&lt;material&gt;]...
    /// [--expect-model-nospec=&lt;material&gt;]... [--expect-model-detail=&lt;material&gt;]... [--expect-model-scroll=&lt;material&gt;]...
    /// [--expect-routed=&lt;option&gt;:&lt;count&gt;]...:
    /// the MJ01 route of every material the loaded databases register (G-B14i, G-B14k, G-B14m). Prints the v2 family counts, the v1
    /// count (and the model 'mc/' share), the v1 materials without a colour image, the remaining v1 model programs, and checks
    /// that every technique-5 material whose PS is one of the lit model programs (F47F9FE6, 46035921, C4E6DF5A) paired with the
    /// camo VS (or F47F9FE6 with the uv-scrolling VS 3BF84C38) routes to that program's transcription, each named material (by
    /// option: model / model-nospec / model-detail / model-scroll), and each expected routed count (e.g. --expect-routed=model-nospec:186).
    /// </summary>
    public static int RunCensus(string[] args)
    {
        bool zombies = args.Contains("--mode=zombies");
        bool inspection = args.Contains("--inspection");
        string? group = args.FirstOrDefault(a => a.StartsWith("--group=", StringComparison.Ordinal))?[8..];
        var expected = new List<(string Name, (string Option, T6LprobeProgram Program, string PixelSha256, string VertexSha256) Family)>();
        foreach (var family in ModelPrograms)
            expected.AddRange(args.Where(a => a.StartsWith($"--expect-{family.Option}=", StringComparison.Ordinal))
                .Select(a => (a[$"--expect-{family.Option}=".Length..], family)));
        string[] expectedGhosts = args.Where(a => a.StartsWith("--expect-ghost=", StringComparison.Ordinal)).Select(a => a[15..]).ToArray();
        var expectedCounts = new List<(string Option, int Count)>();
        foreach (string option in args.Where(a => a.StartsWith("--expect-routed=", StringComparison.Ordinal)).Select(a => a[16..]))
        {
            string[] parts = option.Split(':');
            if (parts.Length != 2 || !ModelPrograms.Any(f => f.Option == parts[0]) || !int.TryParse(parts[1], out int count))
            {
                Console.Error.WriteLine($"material-census: bad --expect-routed={option} (want <model|model-nospec|model-detail|model-scroll>:<count>)");
                return 2;
            }
            expectedCounts.Add((parts[0], count));
        }
        string[] positional = args.Where(a => !a.StartsWith("--", StringComparison.Ordinal)).ToArray();
        if (positional.Length != 2 || (zombies && !inspection) || positional[1].StartsWith("zm_", StringComparison.Ordinal) != zombies)
        {
            Console.Error.WriteLine("usage: T6ContentTests material-census <install> <map> [--mode=zombies --inspection] [--group=<g>] " +
                "[--expect-model=<material>]... [--expect-model-nospec=<material>]... [--expect-model-detail=<material>]... " +
                "[--expect-model-scroll=<material>]... [--expect-routed=<model|model-nospec|model-detail|model-scroll>:<count>]...");
            return 2;
        }
        var profile = zombies ? T6ModeProfile.Zombies : T6ModeProfile.Multiplayer;
        string language = T6ContentPlugin.LocalizationLanguage(positional[0], profile, out _) ?? "english";
        using var database = new T6.Content.Loader.XAssetDatabase(positional[0], language, profile);
        if (inspection) database.ConfigureClientSoundAssetRegistration(false);
        database.LoadMpResidentZones();
        if (zombies) database.LoadZombiesInspectionLevel(positional[1], group);
        else database.LoadMpLevel(positional[1]);
        var assets = new T6.Content.Ui.T6UiAssets(database);
        var routes = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var remaining = new Dictionary<string, int>(StringComparer.Ordinal);
        int analysed = 0, failed = 0, v1 = 0, v1Model = 0, v1NoImage = 0, v1ModelNoImage = 0;
        var candidates = ModelPrograms.ToDictionary(f => f.Option, _ => 0);
        var routed = ModelPrograms.ToDictionary(f => f.Option, _ => 0);
        foreach (var entry in database.AssetsOfType(T6.Content.Loader.XAssetType.Material).OrderBy(e => e.Name, StringComparer.Ordinal))
        {
            string name = entry.Name;
            T6MaterialExtractor.Analysis analysis;
            try { analysis = T6MaterialExtractor.Analyze(database, [name])[0]; }
            catch (InvalidDataException error)
            {
                Console.Error.WriteLine($"material-census: FAIL {name}: {error.Message}");
                ++failed;
                continue;
            }
            if (analysis.Technique < 0) continue;
            ++analysed;
            var material = assets.MaterialAt(entry.Header);
            string? pixel = analysis.Technique == 5 && material.PixelShaderProgram(5, 0) is { } ps
                ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(ps)) : null;
            string? vertex = analysis.Technique == 5 && material.VertexShaderProgram(5, 0) is { } vs
                ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(vs)) : null;
            foreach (var family in ModelPrograms)
            {
                if (pixel != family.PixelSha256 || vertex != family.VertexSha256) continue;
                ++candidates[family.Option];
                if (analysis.Lprobe is { Lit: null } routedTo && routedTo.Program == family.Program) ++routed[family.Option];
            }
            string route = analysis.Lprobe is { Lit: { } lit } ? $"v2 {lit}".ToLowerInvariant()
                : analysis.Lprobe is { } lprobe ? $"v2 {lprobe.Program}".ToLowerInvariant()
                : analysis.TileBlend is not null ? "v2 tile" : "v1";
            routes[route] = routes.GetValueOrDefault(route) + 1;
            if (route != "v1") continue;
            bool modelMaterial = name.StartsWith("mc/", StringComparison.Ordinal);
            ++v1;
            if (modelMaterial) ++v1Model;
            if (analysis.ColorImage is null) { ++v1NoImage; if (modelMaterial) ++v1ModelNoImage; }
            if (modelMaterial)
            {
                string techniqueSet = System.Text.RegularExpressions.Regex.Replace(material.TechniqueSetName, "_[a-z0-9]{8}$", "");
                string key = pixel is null ? $"{techniqueSet} technique {analysis.Technique}" : $"{techniqueSet} PS {pixel[..8]}";
                remaining[key] = remaining.GetValueOrDefault(key) + 1;
            }
        }
        Console.WriteLine($"material-census {positional[1]}: {analysed} materials analysed, {failed} failed; " +
            string.Join(", ", routes.Select(r => $"{r.Key} {r.Value}")));
        Console.WriteLine($"material-census {positional[1]}: MJ01 v1 {v1} ({v1Model} mc/ model materials); v1 without a colour image " +
            $"{v1NoImage} ({v1ModelNoImage} mc/)");
        foreach (var family in ModelPrograms)
            Console.WriteLine($"material-census {positional[1]}: {family.Option} program PS {family.PixelSha256[..8]} with VS {family.VertexSha256[..8]}: " +
                $"{routed[family.Option]} of {candidates[family.Option]} routed to the transcription");
        foreach (var (key, count) in remaining.OrderByDescending(r => r.Value).ThenBy(r => r.Key, StringComparer.Ordinal).Take(20))
            Console.WriteLine($"  remaining v1 model program: {count,4} {key}");
        Check(failed == 0, $"{positional[1]}: every registered material analyses");
        foreach (var family in ModelPrograms)
            Check(routed[family.Option] == candidates[family.Option],
                $"{positional[1]}: every {family.Option} program material (PS {family.PixelSha256[..8]}, VS {family.VertexSha256[..8]}) routes to its transcription");
        foreach (var (option, count) in expectedCounts)
            Check(routed[option] == count, $"{positional[1]}: {count} {option} program materials routed (got {routed[option]})");
        foreach (var (name, family) in expected)
        {
            var analysis = T6MaterialExtractor.Analyze(database, [name])[0];
            var lprobe = analysis.Lprobe;
            bool constants = family.Program switch
            {
                T6LprobeProgram.Model or T6LprobeProgram.ModelUvScroll => lprobe is { OcclusionAmount: not null, DetailScale: null },
                T6LprobeProgram.ModelDetail => lprobe is { OcclusionAmount: null, DetailScale: not null },
                _ => lprobe is { OcclusionAmount: null, DetailScale: null },
            };
            Check(lprobe is { Lit: null, ColorDetailScale: null } && lprobe.Program == family.Program && constants &&
                lprobe.Textures.Count == T6LprobeShader.TextureNamesOf(family.Program).Length,
                $"{name}: routed to the {family.Option} program with its {T6LprobeShader.TextureNamesOf(family.Program).Length} textures and constants");
            string values = lprobe!.OcclusionAmount is { } occlusion ? $", occlusionAmount ({occlusion.X} {occlusion.Y} {occlusion.Z})"
                : lprobe.DetailScale is { } scale ? $", detailScale ({scale.X} {scale.Y} {scale.Z} {scale.W})" : "";
            Console.WriteLine($"  {name}: v2 {family.Option}, textures {string.Join(" / ", lprobe.Textures.Select(t => t.ImageName))}{values}");
        }
        foreach (string name in expectedGhosts)
        {
            // The afterlife ghost program (T6GhostMaterial.cs): routed, translucent, its three sampled textures, its six packed
            // $Globals rows, and a translucent Unlit document with the lighting inputs and the hero lighting rows.
            var analysis = T6MaterialExtractor.Analyze(database, [name])[0];
            var lprobe = analysis.Lprobe;
            Check(lprobe is { Lit: null, Ghost: true, GhostRows.Count: 6 } && analysis.Translucent &&
                lprobe.Textures.Select(t => t.NameHash).SequenceEqual(T6GhostShader.TextureHashes),
                $"{name}: routed to the ghost program, translucent, with its three sampled textures and six rows");
            var rows = lprobe!.GhostRows!;
            string Row(int r) => string.Join(" ", rows[r].Select(v => v.ToString("g", System.Globalization.CultureInfo.InvariantCulture)));
            Console.WriteLine($"  {name}: v2 ghost, textures {string.Join(" / ", lprobe.Textures.Select(t => t.ImageName))}; " +
                string.Join("; ", Enumerable.Range(0, rows.Count).Select(r => $"{T6GhostShader.RowNames[r]} ({Row(r)})")));
            var policy = T6MaterialExtractor.Extract(database, [name])[name];
            using var document = System.Text.Json.JsonDocument.Parse(T6ContentPlugin.WriteLprobeMaterialDocument(
                "materials/t6content/ghost.vmt", lprobe, policy));
            var shader = document.RootElement.GetProperty("shader");
            var parameters = shader.GetProperty("parameters").EnumerateArray().Select(p => p.GetProperty("name").GetString()).ToArray();
            Check(shader.GetProperty("blendMode").GetString() == "translucent" && shader.GetProperty("shadingModel").GetString() == "unlit" &&
                shader.GetProperty("lightingInputs").GetBoolean() && T6GhostShader.RowNames.All(parameters.Contains) &&
                T6GhostShader.TextureNames.All(parameters.Contains) && T6LprobeShader.HeroLightingNames.All(parameters.Contains),
                $"{name}: translucent Unlit document with the lighting inputs, its rows, textures and hero lighting rows");
        }
        Console.WriteLine($"material-census: {checks} checks passed");
        return 0;
    }
}
