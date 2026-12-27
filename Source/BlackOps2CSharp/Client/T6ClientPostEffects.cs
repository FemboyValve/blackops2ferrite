using System.Numerics;
using System.Security.Cryptography;
using Ferrite.Managed;
using T6.Content;
using T6.Content.Loader;
using T6.Content.LuiCod;
using T6.Content.Ui;

namespace T6.Game;

// The screen consumer of the vision set's film values (Docs/T6ClientPostEffects.md): retail's display transform, drawn
// with the engine's post-process materials.
//
// Retail (RB_BloomLDR, server 008d4f40): RB_CreateVisionLut (008d3730) draws the world's LUT material (GfxWorld.
// lutMaterial, or create_lut2dv) into the 1024x32 render target 0x2d: a 32x32x32 colour cube whose every entry is the
// film transform of the map's own LUT at that colour. bloom_apply then writes the frame buffer: the scene colour (kept
// as sqrt(radiance * 2^-(exposure + 2))) plus the bloom image, soft-clipped above 0.75 and looked up in that cube.
// Both programs are transcribed below instruction for instruction from the zone's ps_4_0 bytecode
// (Plugins/T6Content/Tools/transcribe_sm4.py); the hud suite post-shader-census dumps them.
//
// The scene colour is FerriteSceneColor in the view's Gamma2 encoding. Its square recovers the scene value used
// by the display transform (4 * scene^2 = radiance * 2^-exposure).
//
// T6ClientBloomPass builds the bloom image after the scene. FXAA and the additional Zombies effects run after
// the display transform through their own post-process volumes.
internal sealed class T6ClientPostEffects : IDisposable
{
    /// <summary>SHA-256 of the transcribed ps_4_0 programs: hdr_create_lut2dv's and hdr_bloom_apply's technique 2.</summary>
    internal const string CreateLutPixelSha256 = "95D768AB7D85F65C9873CC7E55AC8BBF4805AFB4E1E3E368F440DE202C6F07E7";
    internal const string BloomApplyPixelSha256 = "3F3EA94404F80D8D9EC8EC3CB475CDDCB2461180C4591A5ED0188DC9D9404522";
    /// <summary>The technique both materials are drawn with (RB_FullScreenFilter).</summary>
    const int Technique = 2;

    /// <summary>The world's LUT material as RB_CreateVisionLut reads it: the base LUT image (32 rows per LUT) and
    /// its sampler.</summary>
    internal sealed record LutSource(string Material, string Image, int Width, int Height, byte[] Rgba, byte SamplerState)
    {
        /// <summary>textureTable->image->height >> 5.</summary>
        internal int LutCount => Height >> 5;
    }

    // rgp.world->lutMaterial, or rgp.createLut2dv (create_lut2dv) for a world without one. The material must run the
    // transcribed program, its image must be a plain (not sRGB-decoded) 2D image.
    internal static LutSource ResolveLut(XAssetDatabase database, T6UiAssets assets, uint gfxWorld)
    {
        uint header = database.Memory.U32(gfxWorld + L.GfxWorld.lutMaterial);
        if (header == 0)
            header = database.Find(XAssetType.Material, "create_lut2dv")?.Header ??
                throw new InvalidDataException("The world has no LUT material and create_lut2dv is not loaded.");
        T6UiMaterial material = assets.MaterialAt(header);
        byte[] program = material.PixelShaderProgram(Technique, 0) ??
            throw new InvalidDataException($"LUT material {material.Name} has no technique {Technique} pixel program.");
        string sha = Convert.ToHexString(SHA256.HashData(program));
        if (sha != CreateLutPixelSha256)
            throw new NotSupportedException($"LUT material {material.Name} runs pixel program {sha}, not the transcribed hdr_create_lut2dv program.");
        if (material.Textures.Count != 1)
            throw new InvalidDataException($"LUT material {material.Name} has {material.Textures.Count} textures; the program samples one.");
        var texture = material.Textures[0];
        T6CapturedImage captured = assets.CaptureImage(texture.Image);
        if (captured.Srgb)
            throw new NotSupportedException($"LUT image {texture.ImageName} is an sRGB format ({captured.Format}); world textures are sampled undecoded.");
        var mip = captured.Mips[0];
        if (mip.Width != 1024 || mip.Height < 32 || (mip.Height & 31) != 0)
            throw new InvalidDataException($"LUT image {texture.ImageName} is {mip.Width}x{mip.Height}; each LUT is 1024x32.");
        return new(material.Name, texture.ImageName, mip.Width, mip.Height,
            T6ImagePixels.ToRgba8(captured.Format, mip.Bytes, mip.Width, mip.Height), texture.SamplerState);
    }

    readonly World world;
    readonly T6ClientScriptWorld script;
    readonly T6ClientFilmPass.LutVolumes volumes;
    readonly LutSource lut;
    readonly Dvars dvars;
    readonly Dvar? vcLut;
    readonly Action<int> clampVcLut;
    readonly Action<string> log;
    readonly WorldTexture baseLut;
    readonly WorldRenderTarget visionLut;
    readonly WorldMaterial display;
    readonly WorldMaterial builder;
    readonly PostProcessVolume volume;
    readonly T6ClientBloomPass bloom;
    readonly T6ClientGenericFilterPass genericFilter;
    const string FilmCollection = "T6Film";
    readonly float[] builderConstants = new float[LutConstantFloats];
    readonly float[] constants = new float[LutConstantFloats];
    long epoch;
    int lastTime;
    bool haveTime, lutValid, reportedBlack, disposed;

    /// <summary>postFxControl0 .. postFxControlD (0x6b .. 0x78), postFxControlE (0x79) and the vertex program's 0x7a.</summary>
    const int LutConstantFloats = T6ClientFilmPass.ColorCorrectionFloats + 8;
    internal long Frames { get; private set; }
    internal long LutDraws { get; private set; }
    internal T6ClientGenericFilterPass GenericFilterPass => genericFilter;
    internal static T6ClientPostEffects? Mount(World world, T6LiveSession session,
        T6ClientScriptWorld script, Action<string> log)
    {
        var database = session.Database;
        var assets = session.Client.ClientEngine.Assets!;
        uint gfxWorld = T6WorldSky.GfxWorldOf(database.Zone(session.Map)!);
        LutSource lut;
        try { lut = ResolveLut(database, assets, gfxWorld); }
        catch (Exception error) when (error is InvalidDataException or NotSupportedException or IOException)
        {
            log($"T6 film pass unavailable for {session.Map}: {error.Message}");
            return null;
        }
        return new(world, script, lut, T6ClientFilmPass.LutVolumes.Capture(database.Memory, gfxWorld),
            session.Client.ClientDvars, log);
    }

    T6ClientPostEffects(World world, T6ClientScriptWorld script, LutSource lut,
        T6ClientFilmPass.LutVolumes volumes, Dvars dvars, Action<string> log)
    {
        this.world = world; this.script = script; this.log = log;
        this.lut = lut; this.volumes = volumes; this.dvars = dvars;
        vcLut = dvars.Dvar_FindVar("vc_LUT"u8);
        clampVcLut = value => dvars.Dvar_SetIntFromSource(vcLut, value, DvarSetSource.Internal);
        var sampler = T6.Content.FerriteUi.LuiSpecialBinding.SamplerOf(lut.SamplerState,
            T6.Content.FerriteUi.LuiSpecialBinding.TexFilterQualityDefault, out string? problem) ??
            throw new InvalidDataException($"LUT image {lut.Image} sampler state 0x{lut.SamplerState:x2}: {problem}");
        var baseLutSampler = new WorldSamplerState(sampler.Filter, sampler.AddressU, sampler.AddressV, TextureAddress.Wrap, sampler.MaxAnisotropy);
        baseLut = world.CreateTexture2D(lut.Width, lut.Height, lut.Rgba);
        try
        {
            visionLut = world.CreateRenderTarget("t6/vision_lut", 1024, 32, RenderTargetFormat.Rgb10A2Unorm);
            builder = world.CreateMaterial(new WorldMaterialDescription
            {
                Name = "t6/create_lut2dv",
                Domain = MaterialDomain.PostProcess,
                PixelEntry = "T6CreateLut",
                Hlsl = CreateLutHlsl,
                Parameters = LutParameters(baseLut, baseLutSampler),
            });
            bloom = new T6ClientBloomPass(world);
            var clampBilinear = new WorldSamplerState(TextureFilter.Bilinear, TextureAddress.Clamp,
                TextureAddress.Clamp, TextureAddress.Clamp);
            display = world.CreateMaterial(new WorldMaterialDescription
            {
                Name = "t6/bloom_apply",
                Domain = MaterialDomain.PostProcess,
                BlendableLocation = BlendableLocation.ReplacingTonemapper,
                PixelEntry = "T6BloomApply",
                Hlsl = BloomApplyHlsl,
                Parameters =
                [
                    WorldMaterialParameter.Texture("visionLut", visionLut, clampBilinear),
                    WorldMaterialParameter.Texture("bloomTexture", bloom.Output, clampBilinear),
                ],
            });
            volume = world.AddPostProcessVolume(VolumeDescription(enabled: false));
            genericFilter = new T6ClientGenericFilterPass(world, log);
        }
        catch
        {
            genericFilter?.Dispose();
            volume?.Dispose();
            display?.Dispose();
            bloom?.Dispose();
            builder?.Dispose();
            visionLut?.Dispose();
            baseLut.Dispose();
            throw;
        }
        log($"T6 film pass: LUT material {lut.Material}, image {lut.Image} {lut.Width}x{lut.Height} ({lut.LutCount} LUTs), " +
            $"{volumes.Volumes.Count} LUT volumes");
    }

    // One view of the frame, after CG_VisionSetApplyToRefdef wrote the refdef (T6CgViewDriver.CalcCamera): R_SetFilmInfo's
    // LUT volume step over cg.frametime (the advance of cg.time since the last view), RB_SetVisionSetColorCorrection
    // and RB_CreateVisionLut's constants, the LUT draw when they changed, and the display transform as the view's
    // tonemapper. With a film that was never written (all zero, as cg's refdef starts) the constants make every LUT
    // entry black, as they do in retail.
    internal void Frame(Vector3 viewOrigin, LuiCodCgame cg)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        // CG_UpdateGenericFilter -> refdef.genericFilter -> RB_GenericFilterFX after-tonemapping pass.
        script.GenericFilter.Update(cg, cg.predictedPlayerState.fWeaponPosFrac);
        genericFilter.Frame(script.GenericFilter, dvars);
        var film = script.FilmPass;
        if (!film.Initialized || cg.ModifierVolumesLifecycle.Latest is not { } boundary)
            return;
        if (boundary.Epoch != epoch)
        {
            haveTime = false;
            lutValid = false;
            if (volume.Description.Enabled)
                volume.Update(VolumeDescription(enabled: false));
            epoch = boundary.Epoch;
        }
        var refdef = script.VisionSets.Refdef;
        int cgTime = cg.time;
        int frametime = haveTime ? cgTime - lastTime : 0;
        lastTime = cgTime; haveTime = true;
        film.SetFilmInfo(volumes, viewOrigin, frametime, cg.playerTeleported);
        T6ClientFilmPass.ColorCorrectionConstants(refdef.Film, constants);
        var lutConstants = film.VisionLutConstants(lut.LutCount, Dvars.Dvar_GetInt(vcLut), clampVcLut);
        if (lutConstants.FinalBlendOverride)
        {
            constants[52] = constants[53] = constants[54] = 0f;
            constants[55] = 1f;
        }
        lutConstants.BlendWeights.CopyTo(constants, T6ClientFilmPass.ColorCorrectionFloats);
        lutConstants.Coordinates.CopyTo(constants, T6ClientFilmPass.ColorCorrectionFloats + 4);
        if (!lutValid && !refdef.Film.AsSpan().ContainsAnyExcept(0f))
        {
            if (!reportedBlack) log("T6 film pass: waiting for the first applied vision set.");
            reportedBlack = true;
            return;
        }
        if (!lutValid || !System.Runtime.InteropServices.MemoryMarshal.AsBytes(constants.AsSpan())
            .SequenceEqual(System.Runtime.InteropServices.MemoryMarshal.AsBytes(builderConstants.AsSpan())))
        {
            var collection = Engine.MaterialParameterCollections.GetInstance(FilmCollection);
            for (int index = 0; index < ControlNames.Length; ++index)
            {
                int offset = index * 4;
                collection.SetVectorParameterValue(ControlNames[index],
                    new(constants[offset], constants[offset + 1], constants[offset + 2], constants[offset + 3]));
            }
            world.DrawMaterialToRenderTarget(visionLut, builder);
            constants.CopyTo(builderConstants, 0);
            lutValid = true;
            ++LutDraws;
        }
        bloom.Frame(refdef.Bloom);
        if (!volume.Description.Enabled)
            volume.Update(VolumeDescription(enabled: true));
        ++Frames;
    }

    PostProcessVolumeDescription VolumeDescription(bool enabled)
    {
        var settings = new PostProcessSettings();
        settings.Blendables.Add(new WeightedBlendable(display));
        return new() { Settings = settings, Unbound = true, BlendWeight = 1, Enabled = enabled };
    }

    internal static readonly string[] ControlNames =
    [
        "postFxControl0", "postFxControl1", "postFxControl2", "postFxControl3", "postFxControl4", "postFxControl5",
        "postFxControl6", "postFxControl7", "postFxControl8", "postFxControl9", "postFxControlA", "postFxControlB",
        "postFxControlC", "postFxControlD", "postFxControlE", "lutCoord",
    ];

    static WorldMaterialParameter[] LutParameters(WorldTexture baseLut, WorldSamplerState sampler)
    {
        var parameters = new WorldMaterialParameter[ControlNames.Length + 4];
        for (int index = 0; index < ControlNames.Length; ++index)
            parameters[index] = WorldMaterialParameter.CollectionVector(ControlNames[index], FilmCollection);
        // RB_SetVisionSetColorCorrection with useColorControl off: the identity (code constants 0x22 .. 0x24).
        parameters[ControlNames.Length] = WorldMaterialParameter.Vector("colorMatrixR", new(1, 0, 0, 0));
        parameters[ControlNames.Length + 1] = WorldMaterialParameter.Vector("colorMatrixG", new(0, 1, 0, 0));
        parameters[ControlNames.Length + 2] = WorldMaterialParameter.Vector("colorMatrixB", new(0, 0, 1, 0));
        parameters[ControlNames.Length + 3] = WorldMaterialParameter.Texture("baseLut2D", baseLut, sampler);
        return parameters;
    }

    public void Dispose()
    {
        if (disposed) return;
        genericFilter.Dispose();
        volume.Dispose();
        display.Dispose();
        bloom.Dispose();
        builder.Dispose();
        visionLut.Dispose(); baseLut.Dispose();
        Engine.MaterialParameterCollections.GetInstance(FilmCollection).ClearParameterValues();
        disposed = true;
    }

    // hdr_create_lut2dv, technique 2 pass 0, ps_4_0 (SHA-256 CreateLutPixelSha256). cb0[120 .. 134] are the code
    // constants 0x6b .. 0x79, cb0[144 .. 146] the colour matrix 0x22 .. 0x24, t0 / s0 the material's LUT image. v1 is
    // the vertex program's o1: (uv.x, uv.y * c.x + c.y, uv.y * c.x + c.z) with c = cb0[135] (code constant 0x7a), the
    // rows of LUT A (.xy) and of LUT B (.xz) in the image.
    internal const string CreateLutHlsl = """
        void T6CreateLut(FerriteMaterialPixelInputs input, inout FerriteMaterialPixelOutputs output)
        {
            precise float4 v1 = float4(input.ScreenUV.x, input.ScreenUV.y * lutCoord.x + lutCoord.y, input.ScreenUV.y * lutCoord.x + lutCoord.z, 0.0f);
            precise float4 r0 = 0.0f, r1 = 0.0f, r2 = 0.0f, r3 = 0.0f, r4 = 0.0f;
            precise float4 o0 = 0.0f;
            r0.xyzw = baseLut2D.Sample(baseLut2DSampler, v1.xz).xyzw;                       // sample r0.xyzw, v1.xzxx, t0.xyzw, s0
            r0.xyzw = r0.xyzw * (postFxControlE).yyyy;                                      // mul r0.xyzw, r0.xyzw, cb0[134].yyyy
            r1.xyzw = baseLut2D.Sample(baseLut2DSampler, v1.xy).xyzw;                       // sample r1.xyzw, v1.xyxx, t0.xyzw, s0
            r0.xyzw = mad(r1.xyzw, (postFxControlE).xxxx, r0.xyzw);                         // mad r0.xyzw, r1.xyzw, cb0[134].xxxx, r0.xyzw
            r1.x = dot(r0.xyz, float3(0.212585449f, 0.715194702f, 0.0722198486f));          // dp3 r1.x, r0.xyzx, l(0x3e59b000, 0x3f371700, 0x3d93e800, 0x00000000)
            r1.xyzw = saturate(mad(r1.xxxx, (postFxControl0).xzyw, (postFxControl1).xzyw)); // mad_sat r1.xyzw, r1.xxxx, cb0[120].xzyw, cb0[121].xzyw
            r1.y = r1.w * r1.y;                                                             // mul r1.y, r1.w, r1.y
            r2.xyz = r1.xyz * r1.xyz;                                                       // mul r2.xyz, r1.xyzx, r1.xyzx
            r1.xyz = mad(r1.xyz, float3(-2.0f, -2.0f, -2.0f), float3(3.0f, 3.0f, 3.0f));    // mad r1.xyz, r1.xyzx, l(0xc0000000, 0xc0000000, 0xc0000000, 0x00000000), l(0x40400000, 0x40400000, 0x40400000, 0x00000000)
            r1.xyz = r1.xyz * r2.xyz;                                                       // mul r1.xyz, r1.xyzx, r2.xyzx
            r1.w = dot(r1.xzy, float3(1.0f, 1.0f, 1.0f));                                   // dp3 r1.w, r1.xzyx, l(0x3f800000, 0x3f800000, 0x3f800000, 0x00000000)
            r1.w = 1.0f / r1.w;                                                             // div r1.w, l(0x3f800000, 0x3f800000, 0x3f800000, 0x3f800000), r1.w
            r1.xyz = r1.www * r1.xyz;                                                       // mul r1.xyz, r1.wwww, r1.xyzx
            r2.xyz = r0.xyz * r0.xyz;                                                       // mul r2.xyz, r0.xyzx, r0.xyzx
            r2.w = r0.w;                                                                    // mov r2.w, r0.w
            r3.x = dot(r2.xyzw, (postFxControl2).xyzw);                                     // dp4 r3.x, r2.xyzw, cb0[122].xyzw
            r3.y = dot(r2.xyzw, (postFxControl3).xyzw);                                     // dp4 r3.y, r2.xyzw, cb0[123].xyzw
            r3.z = dot(r2.xyzw, (postFxControl4).xyzw);                                     // dp4 r3.z, r2.xyzw, cb0[124].xyzw
            r0.w = saturate(dot(r3.xyz, r1.xyz));                                           // dp3_sat r0.w, r3.xyzx, r1.xyzx
            r3.x = log2(r0.w);                                                              // log r3.x, r0.w
            r4.x = dot(r2.xyzw, (postFxControl5).xyzw);                                     // dp4 r4.x, r2.xyzw, cb0[125].xyzw
            r4.y = dot(r2.xyzw, (postFxControl6).xyzw);                                     // dp4 r4.y, r2.xyzw, cb0[126].xyzw
            r4.z = dot(r2.xyzw, (postFxControl7).xyzw);                                     // dp4 r4.z, r2.xyzw, cb0[127].xyzw
            r0.w = saturate(dot(r4.xyz, r1.xyz));                                           // dp3_sat r0.w, r4.xyzx, r1.xyzx
            r3.y = log2(r0.w);                                                              // log r3.y, r0.w
            r4.x = dot(r2.xyzw, (postFxControl8).xyzw);                                     // dp4 r4.x, r2.xyzw, cb0[128].xyzw
            r4.y = dot(r2.xyzw, (postFxControl9).xyzw);                                     // dp4 r4.y, r2.xyzw, cb0[129].xyzw
            r4.z = dot(r2.xyzw, (postFxControlA).xyzw);                                     // dp4 r4.z, r2.xyzw, cb0[130].xyzw
            o0.w = r2.w;                                                                    // mov o0.w, r2.w
            r0.w = saturate(dot(r4.xyz, r1.xyz));                                           // dp3_sat r0.w, r4.xyzx, r1.xyzx
            r3.z = log2(r0.w);                                                              // log r3.z, r0.w
            r1.xyz = r3.xyz * (postFxControlB).xyz;                                         // mul r1.xyz, r3.xyzx, cb0[131].xyzx
            r1.xyz = exp2(r1.xyz);                                                          // exp r1.xyz, r1.xyzx
            r0.w = dot(r1.xyz, (postFxControlC).xyz);                                       // dp3 r0.w, r1.xyzx, cb0[132].xyzx
            r1.xyz = -r0.www + r1.xyz;                                                      // add r1.xyz, -r0.wwww, r1.xyzx
            r1.xyz = mad((postFxControlC).www, r1.xyz, r0.www);                             // mad r1.xyz, cb0[132].wwww, r1.xyzx, r0.wwww
            r0.xyz = mad(-r0.xyz, r0.xyz, r1.xyz);                                          // mad r0.xyz, -r0.xyzx, r0.xyzx, r1.xyzx
            r0.xyz = mad((postFxControlD).xyz, r0.xyz, r2.xyz);                             // mad r0.xyz, cb0[133].xyzx, r0.xyzx, r2.xyzx
            r0.w = 1.0f;                                                                    // mov r0.w, l(0x3f800000)
            r1.x = saturate(dot(r0.xyzw, (colorMatrixR).xyzw));                             // dp4_sat r1.x, r0.xyzw, cb0[144].xyzw
            o0.x = sqrt(r1.x);                                                              // sqrt o0.x, r1.x
            r1.x = saturate(dot(r0.xyzw, (colorMatrixG).xyzw));                             // dp4_sat r1.x, r0.xyzw, cb0[145].xyzw
            r0.x = saturate(dot(r0.xyzw, (colorMatrixB).xyzw));                             // dp4_sat r0.x, r0.xyzw, cb0[146].xyzw
            o0.z = sqrt(r0.x);                                                              // sqrt o0.z, r0.x
            o0.y = sqrt(r1.x);                                                              // sqrt o0.y, r1.x
            output.EmissiveColor = o0.xyz;
            output.Opacity = o0.w;
        }
        """;

    // hdr_bloom_apply, technique 2 pass 0, ps_4_0 (SHA-256 BloomApplyPixelSha256). Code images: 0x1e the
    // scene (t0 / s2), 0x1c the bloom image (t1 / s0), 0x1d the vision LUT (t2 / s1). The whole program is transcribed;
    // its scene and bloom inputs are:
    //   * t0 is gfxRenderTargets[7], the resolved scene, R8G8B8A8_UNORM (R_InitRenderTargets t6mp 0075ccf0): the stored
    //     sqrt(radiance * exposureRemap), clamped at 1 by the UNORM store. FerriteSceneColor is the view's stored value
    //     (T6ViewPostProcess: E1 pre-exposure = exposureRemap, Gamma2; docs/scene_color_encoding.md), already clamped
    //     at 0, so `min(scene, 1)` is the UNORM store and `4 * scene^2` is radiance * 2^-exposure (G-B2d). With
    //     r_scene_color_format rgba8 the min is the target's own clamp; with rgba16f it is where retail's 8-bit target
    //     would have saturated (exact for opaque pixels; additive FX above 1 saturate here as in retail).
    //   * t1 is the output of the default-quality bloom chain (T6ClientBloomPass).
    internal const string BloomApplyHlsl = """
        void T6BloomApply(FerriteMaterialPixelInputs input, inout FerriteMaterialPixelOutputs output)
        {
            precise float4 v1 = float4(input.ScreenUV, 0.0f, 0.0f);
            precise float4 r0 = 0.0f, r1 = 0.0f, r2 = 0.0f;
            precise float4 o0 = 0.0f;
            r0.xyz = min(FerriteSceneColor(v1.xy), float3(1.0f, 1.0f, 1.0f));                                                     // sample r0.xyzw, v1.xyxx, t0.xyzw, s2 (RT 7: UNORM)
            r0.xyz = r0.xyz * r0.xyz;                                                                                              // mul r0.xyz, r0.xyzx, r0.xyzx
            r1.xyz = bloomTexture.Sample(bloomTextureSampler, v1.xy).xyz;                                                          // sample r1.xyzw, v1.xyxx, t1.xyzw, s0
            r0.xyz = mad(r0.xyz, float3(4.0f, 4.0f, 4.0f), r1.xyz);                                                                // mad r0.xyz, r0.xyzx, l(0x40800000, 0x40800000, 0x40800000, 0x00000000), r1.xyzx
            r0.xyz = sqrt(r0.xyz);                                                                                                 // sqrt r0.xyz, r0.xyzx
            r1.xyz = mad(r0.xyz, float3(-5.77078009f, -5.77078009f, -5.77078009f), float3(4.32808495f, 4.32808495f, 4.32808495f)); // mad r1.xyz, r0.xyzx, l(0xc0b8aa3b, 0xc0b8aa3b, 0xc0b8aa3b, 0x00000000), l(0x408a7fac, 0x408a7fac, 0x408a7fac, 0x00000000)
            r1.xyz = exp2(r1.xyz);                                                                                                 // exp r1.xyz, r1.xyzx
            r1.xyz = -r1.xyz + float3(1.0f, 1.0f, 1.0f);                                                                           // add r1.xyz, -r1.xyzx, l(0x3f800000, 0x3f800000, 0x3f800000, 0x00000000)
            r1.xyz = mad(r1.xyz, float3(0.25f, 0.25f, 0.25f), float3(0.75f, 0.75f, 0.75f));                                        // mad r1.xyz, r1.xyzx, l(0x3e800000, 0x3e800000, 0x3e800000, 0x00000000), l(0x3f400000, 0x3f400000, 0x3f400000, 0x00000000)
            r0.xyz = float3(r0.x > 0.75f ? r1.x : r0.x, r0.y > 0.75f ? r1.y : r0.y, r0.z > 0.75f ? r1.z : r0.z);                  // lt, movc per channel
            r1.xyz = mad(r0.xzy, float3(31.0f, 31.0f, 0.96875f), float3(0.5f, 0.0f, 0.015625f));                                   // mad r1.xyz, r0.xzyx, l(0x41f80000, 0x41f80000, 0x3f780000, 0x00000000), l(0x3f000000, 0x00000000, 0x3c800000, 0x00000000)
            r0.x = r0.z * 31.0f;                                                                                                   // mul r0.x, r0.z, l(0x41f80000)
            r0.x = frac(r0.x);                                                                                                     // frc r0.x, r0.x
            r0.y = floor(r1.y);                                                                                                    // round_ni r0.y, r1.y
            r1.w = 0.0f;                                                                                                           // mov r1.w, l(0x00000000)
            r0.yz = mad(r0.yy, float2(32.0f, 32.0f), r1.wx);                                                                       // mad r0.yz, r0.yyyy, l(0x00000000, 0x42000000, 0x42000000, 0x00000000), r1.wwxw
            r2.x = r1.x;                                                                                                           // mov r2.x, r1.x
            r2.y = 32.0f;                                                                                                          // mov r2.y, l(0x42000000)
            r0.yz = r0.yz + r2.xy;                                                                                                 // add r0.yz, r0.yyzy, r2.xxyx
            r1.xy = r0.yz * float2(0.0009765625f, 0.0009765625f);                                                                  // mul r1.xy, r0.yzyy, l(0x3a800000, 0x3a800000, 0x00000000, 0x00000000)
            r2.xyzw = visionLut.Sample(visionLutSampler, r1.yz).xyzw;                                                              // sample r2.xyzw, r1.yzyy, t2.xyzw, s1
            r1.xyzw = visionLut.Sample(visionLutSampler, r1.xz).xyzw;                                                              // sample r1.xyzw, r1.xzxx, t2.xyzw, s1
            r0.yzw = -r1.xyz + r2.xyz;                                                                                             // add r0.yzw, -r1.xxyz, r2.xxyz
            r0.xyz = mad(r0.xxx, r0.yzw, r1.xyz);                                                                                  // mad r0.xyz, r0.xxxx, r0.yzwy, r1.xyzx
            o0.w = dot(r0.xyz, float3(0.298999995f, 0.587000012f, 0.114f));                                                        // dp3 o0.w, r0.xyzx, l(0x3e991687, 0x3f1645a2, 0x3de978d5, 0x00000000)
            o0.xyz = r0.xyz;                                                                                                       // mov o0.xyz, r0.xyzx
            output.EmissiveColor = o0.xyz;
            output.Opacity = o0.w;
        }
        """;
}
