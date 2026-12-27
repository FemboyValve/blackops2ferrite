using System.Buffers.Binary;
using System.Diagnostics;
using System.Numerics;
using System.Text;
using System.Text.Json;
using Ferrite.Managed;
using T6.Content;
using T6.Content.Loader;
using T6.Content.LuiCod;
using T6.Content.Ui;
using L = T6.Content.Loader.L;

namespace T6.Game;

internal static class T6CodeConstantsTests
{
    [HudSuite("code-constants")]
    static void CheckCodeConstants(T6HudRig rig)
    {
        CheckRetailShaderTables(rig);
        CheckEncodersAndFog(rig);
        CheckCustomMappingsAndUnusedZeroBacking(rig);
        CheckAllCodeMatrixGroupsVariantsAndEyeOffset(rig);
        CheckArgumentTypesSizesAndMultiRow(rig);
        CheckReflectionProbeSideChannel(rig);
        CheckViewPatchesAndValidationFailures(rig);
        CheckLiveMapMaterialPasses(rig);
    }

    static void CheckRetailShaderTables(T6HudRig rig)
    {
        rig.Check(T6ShaderTables.ConstantBufferSizes.SequenceEqual([2448, 1040, 512, 192]),
            "s_cbufferSizes matches retail [2448, 1040, 512, 192]");
        rig.CheckEqual(T6ShaderTables.CustomVertexCodeConstMapping.Length, 37,
            "g_customVertexCodeConstMapping has 37 retail entries");
        rig.CheckEqual(T6ShaderTables.CustomPixelCodeConstMapping.Length, 41,
            "g_customPixelCodeConstMapping has 41 retail entries");

        foreach (var m in T6ShaderTables.CustomVertexCodeConstMapping.Concat(T6ShaderTables.CustomPixelCodeConstMapping))
        {
            rig.Check(m.Buffer < 4 && m.FirstRow == 0 && m.RowCount == 1 &&
                      (m.DestOffset & 15) == 0 &&
                      m.DestOffset + 16 <= T6ShaderTables.ConstantBufferSizes[m.Buffer] &&
                      m.CodeIndex < T6CodeConstants.CodeCountFloat4,
                $"custom mapping b{m.Buffer}+{m.DestOffset} <- code {m.CodeIndex} within retail bounds");
        }

        // Spot-check key VS/PS pre-write offsets against retail RDEF layouts.
        rig.Check(T6ShaderTables.CustomVertexCodeConstMapping[1] == new T6CustomCodeConstMapping(3, 128, 73, 0, 1) &&
                  T6ShaderTables.CustomVertexCodeConstMapping[2] == new T6CustomCodeConstMapping(3, 144, 74, 0, 1) &&
                  T6ShaderTables.CustomVertexCodeConstMapping[3] == new T6CustomCodeConstMapping(3, 160, 75, 0, 1),
            "VS custom mapping pre-writes reflectionSH 73..75 into b3+128..160");
        for (int i = 0; i < 16; ++i)
        {
            rig.Check(T6ShaderTables.CustomVertexCodeConstMapping[7 + i] ==
                      new T6CustomCodeConstMapping(0, (ushort)(32 + i * 16), (ushort)(90 + i), 0, 1),
                $"VS custom mapping pre-writes variantWindSpring[{i}] (code {90 + i}) at b0+{32 + i * 16}");
        }
        rig.Check(T6ShaderTables.CustomPixelCodeConstMapping.Any(m => m == new T6CustomCodeConstMapping(0, 896, 43, 0, 1)) &&
                  T6ShaderTables.CustomPixelCodeConstMapping.Any(m => m == new T6CustomCodeConstMapping(0, 928, 40, 0, 1)) &&
                  T6ShaderTables.CustomPixelCodeConstMapping.Any(m => m == new T6CustomCodeConstMapping(0, 288, 41, 0, 1)) &&
                  T6ShaderTables.CustomPixelCodeConstMapping.Any(m => m == new T6CustomCodeConstMapping(0, 304, 42, 0, 1)) &&
                  T6ShaderTables.CustomPixelCodeConstMapping.Any(m => m == new T6CustomCodeConstMapping(0, 320, 123, 0, 1)) &&
                  T6ShaderTables.CustomPixelCodeConstMapping.Any(m => m == new T6CustomCodeConstMapping(0, 336, 124, 0, 1)),
            "PS custom mapping pre-writes lightingLookupScale(43), zNear(40), sun(41/42), and hdrControl(123/124)");

        rig.CheckEqual(T6ShaderTables.StreamDestInfo.Length, 20, "s_streamDestInfo has 20 entries");
        rig.Check(T6ShaderTables.StreamDestInfo[0] == new T6StreamDestInfo("POSITION", 0) &&
                  T6ShaderTables.StreamDestInfo[1] == new T6StreamDestInfo("NORMAL", 0) &&
                  T6ShaderTables.StreamDestInfo[5] == new T6StreamDestInfo("TEXCOORD", 0) &&
                  T6ShaderTables.StreamDestInfo[19] == new T6StreamDestInfo("BLENDWEIGHT", 0),
            "s_streamDestInfo semantics match retail vertex routing destinations");
        rig.CheckEqual(T6ShaderTables.StreamSourceInfo.Length, 20, "s_streamSourceInfo has 20 decl rows");
        rig.Check(T6ShaderTables.StreamSourceInfo.All(row => row.Length == 11) &&
                  T6ShaderTables.WorldVertexDataStride0[(int)T6VertexDeclType.World] == 44 &&
                  T6ShaderTables.WorldVertexDataStride0[(int)T6VertexDeclType.PackedWorld] == 36,
            "s_streamSourceInfo and world vertex strides match retail decl layouts");

        // Retail rasterizer / depth-stencil / polyOffset provenance checks (B0b).
        rig.Check(T6ShaderTables.CullTable.SequenceEqual(new uint[] { 1u, 1u, 3u, 2u }) &&
                  T6ShaderTables.DepthTestTable.SequenceEqual(new uint[] { 8u, 5u, 3u, 7u }),
            "s_cullTable and s_depthTestTable match retail R_HW_CreateRasterizerState / DepthStencilState");
        rig.Check(T6ShaderTables.SceneDepthStencilDxgiFormat == 20 &&
                  T6ShaderTables.ShadowmapDepthStencilDxgiFormat == 40 &&
                  T6ShaderTables.FrameBufferDepthStencilDxgiFormat == 45,
            "retail 3D $scene depth format is DXGI_FORMAT_D32_FLOAT_S8X24_UINT (20), shadow is D32_FLOAT (40), 2D is D24_UNORM_S8_UINT (45)");
        rig.CheckEqual(T6ShaderTables.PolygonOffsetTable.Length, 4, "PolygonOffsetTable has 4 retail entries (0, 1, 2, shadowmap)");
        rig.Check(T6ShaderTables.PolygonOffsetTable[0] == new T6PolygonOffsetEntry(0, "0", 0x00u, 0, 0f, 0f, false) &&
                  T6ShaderTables.PolygonOffsetTable[1] == new T6PolygonOffsetEntry(1, "1", 0x10u, 256, 1f, 0f, false) &&
                  T6ShaderTables.PolygonOffsetTable[2] == new T6PolygonOffsetEntry(2, "2", 0x20u, 512, 2f, 0f, false) &&
                  T6ShaderTables.PolygonOffsetTable[3] == new T6PolygonOffsetEntry(3, "shadowmap", 0x30u, -8192, -2f, 0f, true),
            "PolygonOffsetTable matches R_HW_CreateRasterizerState (decal tiers +256/+1 and +512/+2, shadowmap -8192/-2, clamp 0)");

        // Verify generate_shader_tables.py output matches T6ShaderTables.g.cs byte-for-byte when C++ provenance tree is present.
        string projectRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", ".."));
        string scriptPath = Path.Combine(projectRoot, "Tools", "ShaderTables", "generate_shader_tables.py");
        string bo2SourceRoot = @"I:\github\BlackOps2";
        if (File.Exists(scriptPath) && Directory.Exists(Path.Combine(bo2SourceRoot, "Engine", "Data")))
        {
            using var proc = Process.Start(new ProcessStartInfo("python", $"\"{scriptPath}\" \"{bo2SourceRoot}\" --check")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            })!;
            string stdout = proc.StandardOutput.ReadToEnd();
            string stderr = proc.StandardError.ReadToEnd();
            bool exited = proc.WaitForExit(15000);
            if (!exited)
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
            }
            rig.Check(exited && proc.ExitCode == 0,
                $"generate_shader_tables.py --check matches T6ShaderTables.g.cs ({stdout.Trim()} {stderr.Trim()})");
        }
    }

    static void CheckEncodersAndFog(T6HudRig rig)
    {
        Vector4 gt = T6CodeConstants.EncodeGameTime(12.25f);
        rig.Check(Near(gt.X, 1f, 1e-5f) && Near(gt.Y, 0f, 1e-5f) && Near(gt.Z, 0.25f, 1e-6f) && gt.W == 12.25f,
            "EncodeGameTime matches R_SetGameTime (sin(2pi*frac), cos(2pi*frac), frac, time)");

        Vector4 zn = T6CodeConstants.EncodeZNear(4f, 4f, 90f);
        rig.Check(zn.X == 4f * 0.984375f && zn.Y == 4f * 0.015625f && zn.Z == 0f && Near(zn.W, 1f, 1e-5f),
            "EncodeZNear matches R_SetupRenderScene (zNear*0.984375, depthHack*0.015625, 0, tan(fovX/2))");

        Vector4 sunPos = T6CodeConstants.EncodeSunPosition(new Vector3(0.2f, -0.4f, 0.8f));
        Vector4 sunDif = T6CodeConstants.EncodeSunDiffuse(new Vector3(1.5f, 1.25f, 0.9f));
        Vector4 lls = T6CodeConstants.EncodeLightingLookupScale(1f / 256f);
        Vector4 hdr0 = T6CodeConstants.EncodeHdrControl0(2f);
        Vector4 hdr1 = T6CodeConstants.EncodeHdrControl1();
        Vector4 rts = T6CodeConstants.EncodeRenderTargetSize(1920, 1080);
        var (csScale, csOffset) = T6CodeConstants.EncodeClipSpaceLookup(1920, 1080, 0, 0, 1920, 1080);
        rig.Check(sunPos == new Vector4(0.2f, -0.4f, 0.8f, 1f) &&
                  sunDif == new Vector4(1.5f, 1.25f, 0.9f, 1f) &&
                  lls == new Vector4(0.0029296875f, 1.5f / 256f, 0.375f, 0f) &&
                  hdr0 == new Vector4(2f, 0f, 0.5f, 0.5f) &&
                  hdr1 == new Vector4(1f, 0f, 0f, 0f) &&
                  rts == new Vector4(1920f, 1080f, 1f / 1920f, 1f / 1080f) &&
                  Near(csScale, new Vector4(0.5f, -0.5f, 0f, 1f), 1e-6f) &&
                  Near(csOffset, new Vector4(0.5f, 0.5f, 0f, 0f), 1e-6f),
            "scene constant encoders match retail formulas");

        var dict = new Dictionary<int, Vector4>();
        var fog = new T6ClientFog.Constants(
            FogConsts: new(1, 2, 3, 4),
            FogConsts2: new(5, 6, 7, 8),
            FogColor: new(9, 10, 11, 12),
            SunFog: new(13, 14, 15, 16),
            SunFogDirection: new(17, 18, 19, 20),
            SunFogColor: new(21, 22, 23, 24));
        T6CodeConstants.SetFogConstants(dict, fog);
        rig.Check(dict[47] == fog.FogConsts && dict[48] == fog.FogConsts2 && dict[49] == fog.FogColor &&
                  dict[50] == fog.SunFog && dict[51] == fog.SunFogDirection && dict[52] == fog.SunFogColor,
            "SetFogConstants maps R_SetFrameFog outputs to codes 47..52");

        // Verify WriteFogConstants (cb0 offsets 416..511) and WriteHdrControl0 (cb0 offset 320..335) plus short-buffer guards.
        byte[] cb0 = new byte[512];
        T6CodeConstants.WriteFogConstants(cb0, fog);
        T6CodeConstants.WriteHdrControl0(cb0, 0.5f);
        byte[] shortCb0Fog = new byte[511];
        T6CodeConstants.WriteFogConstants(shortCb0Fog, fog);
        byte[] shortCb0Hdr = new byte[335];
        T6CodeConstants.WriteHdrControl0(shortCb0Hdr, 0.5f);
        rig.Check(ReadVec4(cb0, 416) == fog.FogColor &&
                  ReadVec4(cb0, 432) == fog.FogConsts &&
                  ReadVec4(cb0, 448) == fog.FogConsts2 &&
                  ReadVec4(cb0, 464) == fog.SunFogDirection &&
                  ReadVec4(cb0, 480) == fog.SunFogColor &&
                  ReadVec4(cb0, 496) == fog.SunFog &&
                  ReadVec4(cb0, 320) == T6CodeConstants.EncodeHdrControl0(0.5f) &&
                  shortCb0Fog.AsSpan().IndexOfAnyExcept((byte)0) < 0 &&
                  shortCb0Hdr.AsSpan().IndexOfAnyExcept((byte)0) < 0,
            "WriteFogConstants writes codes 49/47/48/51/52/50 at cb0+416..496, WriteHdrControl0 writes code 123 at cb0+320, and both guard short buffers");

        // Verify SetWindConstants guards zero-XYZ to prevent rsq(0) NaN in foliage vertex shaders.
        var windDict = new Dictionary<int, Vector4>();
        T6CodeConstants.SetWindConstants(windDict, default);
        Vector4 windDefaultGuard = windDict[T6CodeConstants.CodeWindDirection];
        T6CodeConstants.SetWindConstants(windDict, new Vector4(0f, 0f, 0f, 2.5f));
        Vector4 windZeroXyzWithSpeed = windDict[T6CodeConstants.CodeWindDirection];
        T6CodeConstants.SetWindConstants(windDict, new Vector4(0f, 1f, 0f, 3.25f));
        Vector4 windExplicit = windDict[T6CodeConstants.CodeWindDirection];
        rig.Check(T6CodeConstants.DefaultWindDirectionAndSpeed == new Vector4(1f, 0f, 0f, 0f) &&
                  windDefaultGuard == new Vector4(1f, 0f, 0f, 0f) &&
                  windZeroXyzWithSpeed == new Vector4(1f, 0f, 0f, 2.5f) &&
                  windExplicit == new Vector4(0f, 1f, 0f, 3.25f),
            "SetWindConstants guards zero-XYZ wind directions to (1,0,0,speed) while preserving explicit non-zero directions");

        // Verify R_SetStaticModelLightingConsts (code 69) and CreateRetailWorldDefaults authentic retail values.
        Vector4 smCoords1 = T6CodeConstants.EncodeStaticModelLightingCoordsAndVis(lightingHandle: 1, visibility: 255);
        Vector4 smCoords130 = T6CodeConstants.EncodeStaticModelLightingCoordsAndVis(lightingHandle: 130, visibility: 0);
        bool rejectedZeroLightingHandle = false;
        try { _ = T6CodeConstants.EncodeStaticModelLightingCoordsAndVis(lightingHandle: 0); }
        catch (InvalidDataException) { rejectedZeroLightingHandle = true; }
        rig.Check(smCoords1 == new Vector4(2f / 512f, 2f / 256f, 0.5f, 255f * BitConverter.UInt32BitsToSingle(0x3b808081u)) &&
                  smCoords130 == new Vector4(6f / 512f, 6f / 256f, 0.5f, 0f) &&
                  rejectedZeroLightingHandle,
            "EncodeStaticModelLightingCoordsAndVis matches R_SetStaticModelLightingConsts 4x4x4 texel-center addressing and rejects handle 0");

        var retailDefaults = T6CodeConstants.CreateRetailWorldDefaults(
            sunDirection: Vector3.UnitZ,
            sunDiffuse: new Vector3(1.25f, 1.1f, 0.95f),
            exposureRemap: 2f,
            gameTimeSeconds: 1.5f);
        float twoPi = BitConverter.UInt32BitsToSingle(0x40c90fdbu);
        rig.Check(!retailDefaults.ContainsKey(T6CodeConstants.CodeRenderTargetSize) &&
                  retailDefaults[T6CodeConstants.CodeWindDirection] == new Vector4(1f, 0f, 0f, 0f) &&
                  retailDefaults[T6CodeConstants.CodeHeroLightingR] == new Vector4(1f, 0f, 0f, 0f) &&
                  retailDefaults[T6CodeConstants.CodeHeroLightingG] == new Vector4(0f, 1f, 0f, 0f) &&
                  retailDefaults[T6CodeConstants.CodeHeroLightingB] == new Vector4(0f, 0f, 1f, 0f) &&
                  retailDefaults[T6CodeConstants.CodeLightHeroScale] == new Vector4(1f, 1f, 1f, 1f) &&
                  retailDefaults[T6CodeConstants.CodeOutdoorFeatherParms] == new Vector4(8f, 8f, 8f, 8f) &&
                  retailDefaults[T6CodeConstants.CodeSkyTransition] == Vector4.Zero &&
                  retailDefaults[T6CodeConstants.CodePostFxControl0] == new Vector4(twoPi, 0f, 1f, 0f) &&
                  retailDefaults[T6CodeConstants.CodePostFxControl0 + 5] == Vector4.Zero &&
                  retailDefaults[T6CodeConstants.CodePostFxControl0 + 6] == Vector4.Zero &&
                  retailDefaults[T6CodeConstants.CodePostFxControl7] == Vector4.Zero &&
                  retailDefaults[T6CodeConstants.CodeGenericParam0] == Vector4.Zero &&
                  retailDefaults[T6CodeConstants.CodeGenericParam7] == Vector4.Zero,
            "CreateRetailWorldDefaults populates authentic R_SetupRenderScene / R_SetHeroLighting / R_SetHDRControlConstants values");
    }

    static void CheckCustomMappingsAndUnusedZeroBacking(T6HudRig rig)
    {
        var values = new Dictionary<int, Vector4>();
        foreach (var m in T6ShaderTables.CustomVertexCodeConstMapping.Concat(T6ShaderTables.CustomPixelCodeConstMapping))
            values[m.CodeIndex] = new Vector4(m.CodeIndex, m.CodeIndex + 0.25f, m.CodeIndex + 0.5f, m.CodeIndex + 0.75f);

        // Build a VS reading variantWindSpring as one 256B float4[16] array at b0+32 plus every other VS custom slot,
        // plus an UNUSED variable at b0+2000 with no writer (must remain zero without failing).
        var vsB0Vars = new List<(string Name, int Offset, int Size, bool Used)>
        {
            ("variantWindSpring", 32, 256, true),
            ("unusedSceneScratch", 2000, 32, false),
        };
        foreach (var m in T6ShaderTables.CustomVertexCodeConstMapping)
        {
            if (m.Buffer == 0 && (m.DestOffset < 32 || m.DestOffset >= 288))
                vsB0Vars.Add(($"vs_c{m.CodeIndex}", m.DestOffset, 16, true));
        }
        var vsB3Vars = T6ShaderTables.CustomVertexCodeConstMapping
            .Where(m => m.Buffer == 3)
            .Select(m => ($"vs_b3_c{m.CodeIndex}", (int)m.DestOffset, 16, true))
            .ToArray();

        var psB0Vars = T6ShaderTables.CustomPixelCodeConstMapping
            .Select(m => ($"ps_c{m.CodeIndex}", (int)m.DestOffset, 16, true))
            .Concat([("unusedPixelScratch", 2100, 48, false)])
            .ToArray();

        byte[] vsDxbc = BuildMinimalDxbc(
            (0, "PerSceneConsts", 2432, vsB0Vars.ToArray()),
            (3, "dlights", 192, vsB3Vars));
        byte[] psDxbc = BuildMinimalDxbc(
            (0, "PerSceneConsts", 2432, psB0Vars));

        var packer = new T6CodeConstants(new T6SceneCodeInputs { CodeValues = values });
        // Mutate caller dictionary after construction to verify snapshot isolation.
        values[41] = new Vector4(-999f);

        var (layout, data) = packer.Capture(new T6CodeConstants.PassInput(vsDxbc, psDxbc, 0, [], []));
        rig.CheckEqual(layout.Length, 3, "captures VS b0, VS b3, and PS b0");
        rig.Check(layout[0] == new WorldProgramConstantLayout(WorldProgramStage.Vertex, 0, 2448) &&
                  layout[1] == new WorldProgramConstantLayout(WorldProgramStage.Vertex, 3, 192) &&
                  layout[2] == new WorldProgramConstantLayout(WorldProgramStage.Pixel, 0, 2448),
            "constant layouts emit full retail buffer sizes [2448, 192, 2448]");

        foreach (var m in T6ShaderTables.CustomVertexCodeConstMapping)
        {
            var span = data[m.Buffer == 0 ? 0 : 1].Bytes.Span;
            rig.Check(ReadVec4(span, m.DestOffset) == new Vector4(m.CodeIndex, m.CodeIndex + 0.25f, m.CodeIndex + 0.5f, m.CodeIndex + 0.75f),
                $"VS pre-write b{m.Buffer}+{m.DestOffset} matches code {m.CodeIndex} (immune to post-ctor dictionary mutation)");
        }
        foreach (var m in T6ShaderTables.CustomPixelCodeConstMapping)
        {
            rig.Check(ReadVec4(data[2].Bytes.Span, m.DestOffset) == new Vector4(m.CodeIndex, m.CodeIndex + 0.25f, m.CodeIndex + 0.5f, m.CodeIndex + 0.75f),
                $"PS pre-write b0+{m.DestOffset} matches code {m.CodeIndex}");
        }
        rig.Check(data[0].Bytes.Span.Slice(2000, 32).IndexOfAnyExcept((byte)0) < 0 &&
                  data[2].Bytes.Span.Slice(2100, 48).IndexOfAnyExcept((byte)0) < 0,
            "unread RDEF backing bytes remain zero without requiring dummy writers");
    }

    static void CheckAllCodeMatrixGroupsVariantsAndEyeOffset(T6HudRig rig)
    {
        Vector3 cameraOrigin = new(120f, -340f, 56f);
        Matrix4x4 rawWorld = Matrix4x4.CreateFromYawPitchRoll(0.35f, -0.2f, 0.1f) * Matrix4x4.CreateTranslation(500f, -200f, 32f);
        Matrix4x4 rawView = Matrix4x4.CreateLookAt(cameraOrigin, cameraOrigin + new Vector3(1f, 0.2f, -0.1f), Vector3.UnitZ);
        // Multiply projection by 2.5f so M34 != 1 to exercise R_DeriveProjectionMatrix homogeneous normalization.
        Matrix4x4 unnormalizedProj = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 3f, 16f / 9f, 4f, 4000f) * 2.5f;
        Matrix4x4 rawShadow = Matrix4x4.CreateScale(0.01f, 0.01f, 0.001f) * Matrix4x4.CreateTranslation(0.5f, 0.5f, 0.25f);
        Matrix4x4 rawOutdoor = Matrix4x4.CreateScale(0.002f, 0.002f, 0.002f) * Matrix4x4.CreateTranslation(0.25f, 0.75f, 0.1f);

        var packer = new T6CodeConstants(new T6SceneCodeInputs
        {
            CameraOrigin = cameraOrigin,
            Matrices = new Dictionary<T6CodeMatrixGroup, Matrix4x4>
            {
                [T6CodeMatrixGroup.View] = rawView,
                [T6CodeMatrixGroup.Projection] = unnormalizedProj,
                [T6CodeMatrixGroup.ShadowLookup] = rawShadow,
                [T6CodeMatrixGroup.WorldOutdoorLookup] = rawOutdoor,
            },
        });
        var obj = new T6ObjectCodeInputs { WorldMatrix = rawWorld };

        // CameraOrigin must automatically populate code 201 (eyeOffset).
        rig.Check(packer.TryGetCodeValue(T6CodeConstants.CodeEyeOffset, obj, out Vector4 eye) &&
                  eye == new Vector4(cameraOrigin, 1f),
            "CameraOrigin populates code 201 (CONST_SRC_CODE_EYEOFFSET)");

        // Check all 8 matrix groups x 4 variants = 32 codes (211..242).
        for (int groupIdx = 0; groupIdx < 8; ++groupIdx)
        {
            int baseCode = T6CodeConstants.CodeWorldMatrix + groupIdx * 4;
            bool ok0 = packer.TryGetCodeMatrix(baseCode, obj, out Matrix4x4 mBase);
            bool ok1 = packer.TryGetCodeMatrix(baseCode + 1, obj, out Matrix4x4 mInv);
            bool ok2 = packer.TryGetCodeMatrix(baseCode + 2, obj, out Matrix4x4 mTrans);
            bool ok3 = packer.TryGetCodeMatrix(baseCode + 3, obj, out Matrix4x4 mInvTrans);
            rig.Check(ok0 && ok1 && ok2 && ok3,
                $"resolves all 4 variants for matrix group {(T6CodeMatrixGroup)groupIdx} ({baseCode}..{baseCode + 3})");

            rig.Check(NearMatrix(mBase * mInv, Matrix4x4.Identity, 1e-2f),
                $"matrix group {(T6CodeMatrixGroup)groupIdx}: Base * Inverse == Identity");
            rig.Check(NearMatrix(mTrans, Matrix4x4.Transpose(mBase), 1e-6f),
                $"matrix group {(T6CodeMatrixGroup)groupIdx}: +2 == Transpose(Base)");
            rig.Check(NearMatrix(mInvTrans, Matrix4x4.Transpose(mInv), 1e-5f),
                $"matrix group {(T6CodeMatrixGroup)groupIdx}: +3 == InverseTranspose(Base)");
        }

        // Verify camera-relative equivalence: (localPos * World_rel) * ViewProjection_rel == (localPos * rawWorld) * (rawView * normProj),
        // and explicit Scene.View under CameraOrigin cancels camera translation (cam * R + (-cam * R) == 0 -> rotation-only View).
        packer.TryGetCodeMatrix(T6CodeConstants.CodeWorldMatrix, obj, out Matrix4x4 worldRel);
        packer.TryGetCodeMatrix(T6CodeConstants.CodeViewMatrix, obj, out Matrix4x4 viewRel);
        packer.TryGetCodeMatrix(T6CodeConstants.CodeInverseViewMatrix, obj, out Matrix4x4 invViewRel);
        packer.TryGetCodeMatrix(T6CodeConstants.CodeProjectionMatrix, obj, out Matrix4x4 normProj);
        packer.TryGetCodeMatrix(T6CodeConstants.CodeViewProjectionMatrix, obj, out Matrix4x4 vpRel);
        packer.TryGetCodeMatrix(T6CodeConstants.CodeWorldViewMatrix, obj, out Matrix4x4 wv);
        packer.TryGetCodeMatrix(T6CodeConstants.CodeWorldViewProjectionMatrix, obj, out Matrix4x4 wvp);
        packer.TryGetCodeMatrix(T6CodeConstants.CodeWorldOutdoorLookupMatrix, obj, out Matrix4x4 woObj);
        packer.TryGetCodeMatrix(T6CodeConstants.CodeWorldOutdoorLookupMatrix, default, out Matrix4x4 woBsp);

        static Matrix4x4 AddRow3(Matrix4x4 m, Vector4 row3Delta)
        {
            m.M41 += row3Delta.X;
            m.M42 += row3Delta.Y;
            m.M43 += row3Delta.Z;
            m.M44 += row3Delta.W;
            return m;
        }

        Vector4 defaultBiasWorld = new(-32f * invViewRel.M31, -32f * invViewRel.M32, -32f * invViewRel.M33, -32f * invViewRel.M34);
        Vector4 defaultBiasOutdoor = Vector4.Transform(defaultBiasWorld, rawOutdoor);

        rig.Check(Near(new Vector4(viewRel.M41, viewRel.M42, viewRel.M43, viewRel.M44), new Vector4(0f, 0f, 0f, 1f), 1e-4f) &&
                  Near(new Vector4(viewRel.M11, viewRel.M12, viewRel.M13, viewRel.M14), new Vector4(rawView.M11, rawView.M12, rawView.M13, rawView.M14), 1e-6f),
            "explicit Scene.View with CameraOrigin cancels eye translation to a rotation-only camera-relative View matrix");
        rig.Check(Near(normProj.M34, -1f, 1e-5f) || Near(MathF.Abs(normProj.M34), 1f, 1e-5f),
            "R_DeriveProjectionMatrix normalizes |M34| to 1");
        Vector4 localVertex = new(13f, -27f, 45f, 1f);
        Vector4 clipViaRel = Vector4.Transform(Vector4.Transform(localVertex, worldRel), vpRel);
        Vector4 clipViaRaw = Vector4.Transform(Vector4.Transform(localVertex, rawWorld), rawView * normProj);
        Vector4 clipViaWvp = Vector4.Transform(localVertex, wvp);
        rig.Check(Near(clipViaRel, clipViaRaw, 2e-2f) && Near(clipViaWvp, clipViaRaw, 2e-2f) &&
                  NearMatrix(wv, rawWorld * rawView, 1e-4f) &&
                  NearMatrix(woObj, AddRow3(rawWorld * rawOutdoor, defaultBiasOutdoor), 1e-5f) &&
                  NearMatrix(woBsp, AddRow3(rawOutdoor, defaultBiasOutdoor), 1e-6f),
            "camera-relative World/ViewProjection/WorldView/WorldViewProjection and retail-default WorldOutdoorLookup (awayBias=32) match R_GenerateWorldOutdoorLookupMatrix");

        // Verify WorldOutdoorLookup with non-zero OutdoorDownBias, zero biases (awayBias=0, downBias=0), and missing View behavior.
        var downBiasPacker = new T6CodeConstants(new T6SceneCodeInputs
        {
            CameraOrigin = cameraOrigin,
            OutdoorAwayBias = 32f,
            OutdoorDownBias = -8f,
            Matrices = new Dictionary<T6CodeMatrixGroup, Matrix4x4>
            {
                [T6CodeMatrixGroup.View] = rawView,
                [T6CodeMatrixGroup.WorldOutdoorLookup] = rawOutdoor,
            },
        });
        Vector4 combinedBiasOutdoor = Vector4.Transform(
            new Vector4(-32f * invViewRel.M31, -32f * invViewRel.M32, -32f * invViewRel.M33 - 8f, -32f * invViewRel.M34),
            rawOutdoor);
        rig.Check(downBiasPacker.TryGetCodeMatrix(T6CodeConstants.CodeWorldOutdoorLookupMatrix, obj, out Matrix4x4 woDownObj) &&
                  NearMatrix(woDownObj, AddRow3(rawWorld * rawOutdoor, combinedBiasOutdoor), 1e-5f),
            "WorldOutdoorLookup applies both OutdoorAwayBias and OutdoorDownBias in outdoor lookup space");

        var zeroBiasPacker = new T6CodeConstants(new T6SceneCodeInputs
        {
            CameraOrigin = cameraOrigin,
            OutdoorAwayBias = 0f,
            OutdoorDownBias = 0f,
            Matrices = new Dictionary<T6CodeMatrixGroup, Matrix4x4>
            {
                [T6CodeMatrixGroup.WorldOutdoorLookup] = rawOutdoor,
            },
        });
        var downOnlyNoViewPacker = new T6CodeConstants(new T6SceneCodeInputs
        {
            OutdoorAwayBias = 0f,
            OutdoorDownBias = -6f,
            Matrices = new Dictionary<T6CodeMatrixGroup, Matrix4x4>
            {
                [T6CodeMatrixGroup.WorldOutdoorLookup] = rawOutdoor,
            },
        });
        var awayBiasMissingViewPacker = new T6CodeConstants(new T6SceneCodeInputs
        {
            OutdoorAwayBias = 32f,
            Matrices = new Dictionary<T6CodeMatrixGroup, Matrix4x4>
            {
                [T6CodeMatrixGroup.WorldOutdoorLookup] = rawOutdoor,
            },
        });
        rig.Check(zeroBiasPacker.TryGetCodeMatrix(T6CodeConstants.CodeWorldOutdoorLookupMatrix, obj, out Matrix4x4 woZeroObj) &&
                  zeroBiasPacker.TryGetCodeMatrix(T6CodeConstants.CodeWorldOutdoorLookupMatrix, default, out Matrix4x4 woZeroBsp) &&
                  NearMatrix(woZeroObj, rawWorld * rawOutdoor, 1e-5f) &&
                  NearMatrix(woZeroBsp, rawOutdoor, 1e-6f) &&
                  downOnlyNoViewPacker.TryGetCodeMatrix(T6CodeConstants.CodeWorldOutdoorLookupMatrix, default, out Matrix4x4 woDownOnly) &&
                  NearMatrix(woDownOnly, AddRow3(rawOutdoor, Vector4.Transform(new Vector4(0f, 0f, -6f, 0f), rawOutdoor)), 1e-6f) &&
                  !awayBiasMissingViewPacker.TryGetCodeMatrix(T6CodeConstants.CodeWorldOutdoorLookupMatrix, obj, out _),
            "WorldOutdoorLookup with OutdoorAwayBias=0 succeeds without View (exact rawWorld*rawOutdoor when downBias=0) and returns false without View when OutdoorAwayBias!=0");

        // Verify multi-row slicing (firstRow=1, rowCount=2 -> 32 bytes) through Capture.
        byte[] vsSlice = BuildMinimalDxbc((1, "PerObjectConsts", 128, [("worldSlice", 16, 32, true)]));
        byte[] psEmpty = BuildMinimalDxbc();
        uint packedSliceCode = PackCodeArg(T6CodeConstants.CodeTransposeWorldMatrix, firstRow: 1, rowCount: 2);
        var sliceArg = new T6MaterialArgument(T6MaterialArgumentType.CodeVertexConst, 16, 32, 1, packedSliceCode, null, null, null);
        var (_, sliceData) = packer.Capture(new T6CodeConstants.PassInput(vsSlice, psEmpty, 0, [sliceArg], []), obj);
        packer.TryGetCodeMatrix(T6CodeConstants.CodeTransposeWorldMatrix, obj, out Matrix4x4 worldTrans);
        rig.Check(ReadVec4(sliceData[0].Bytes.Span, 16) == new Vector4(worldTrans.M21, worldTrans.M22, worldTrans.M23, worldTrans.M24) &&
                  ReadVec4(sliceData[0].Bytes.Span, 32) == new Vector4(worldTrans.M31, worldTrans.M32, worldTrans.M33, worldTrans.M34),
            "multi-row code matrix slice (firstRow=1, rowCount=2) writes exact rows 1 and 2");
    }

    static void CheckArgumentTypesSizesAndMultiRow(T6HudRig rig)
    {
        byte[] vs = BuildMinimalDxbc((2, "$Globals", 128,
        [
            ("matScalarVs", 0, 4, true),
            ("matVec2Vs", 16, 8, true),
            ("litVec3Vs", 32, 12, true),
            ("gridBlockVs", 64, 64, true),
        ]));
        byte[] ps = BuildMinimalDxbc((2, "$Globals", 128,
        [
            ("matVec4Ps", 0, 16, true),
            ("litScalarPs", 16, 4, true),
            ("codeTwoRowsPs", 32, 32, true),
        ]));

        var cScalar = new T6MaterialConstant(1u, "scalar", 42.5f, 99f, 99f, 99f);
        var cVec2 = new T6MaterialConstant(2u, "vec2", 3.5f, -7.25f, 99f, 99f);
        var cVec4 = new T6MaterialConstant(3u, "vec4", 1f, 2f, 3f, 4f);
        var dummyTex = new T6MaterialTexture(0, 10u, 0, 0, 0, 0, 0, 0, "white");

        var dynamicArgs = new[]
        {
            // 4-row code constant < 211: codes 69..72 (GridLightingCoordsAndVis + SH 0..2).
            new T6MaterialArgument(T6MaterialArgumentType.CodeVertexConst, 64, 64, 2, PackCodeArg(69, 0, 4), null, null, null),
            // CodePixelSampler in dynamic args must be ignored cleanly by cbuffer packer.
            new T6MaterialArgument(T6MaterialArgumentType.CodePixelSampler, 0x0303, 0, 0, 3u, null, null, null),
        };
        var stableArgs = new[]
        {
            new T6MaterialArgument(T6MaterialArgumentType.MaterialVertexConst, 0, 4, 2, 1u, null, cScalar, null),
            new T6MaterialArgument(T6MaterialArgumentType.MaterialVertexConst, 16, 8, 2, 2u, null, cVec2, null),
            new T6MaterialArgument(T6MaterialArgumentType.LiteralVertexConst, 32, 12, 2, 0u, null, null, [11f, 22f, 33f, 44f]),
            new T6MaterialArgument(T6MaterialArgumentType.MaterialPixelSampler, 0x0101, 0, 0, 10u, dummyTex, null, null),
            // 2-row PS code constant with firstRow=1: codes 170, 171 (from base 169 + firstRow 1).
            new T6MaterialArgument(T6MaterialArgumentType.CodePixelConst, 32, 32, 2, PackCodeArg(169, 1, 2), null, null, null),
            new T6MaterialArgument(T6MaterialArgumentType.MaterialPixelConst, 0, 16, 2, 3u, null, cVec4, null),
            new T6MaterialArgument(T6MaterialArgumentType.LiteralPixelConst, 16, 4, 2, 0u, null, null, [-8.5f, 77f, 88f, 99f]),
        };

        var packer = new T6CodeConstants(new T6SceneCodeInputs
        {
            CodeValues = new Dictionary<int, Vector4>
            {
                [170] = new(170f, 1f, 2f, 3f),
                [171] = new(171f, 4f, 5f, 6f),
            },
        });
        var obj = new T6ObjectCodeInputs
        {
            GridLighting = new T6GridLightingInput(
                new(0.1f, 0.2f, 0.3f, 1f),
                new(10f, 11f, 12f, 13f),
                new(20f, 21f, 22f, 23f),
                new(30f, 31f, 32f, 33f)),
        };

        var (_, data) = packer.Capture(new T6CodeConstants.PassInput(vs, ps, 0, dynamicArgs, stableArgs), obj);
        var vsSpan = data[0].Bytes.Span;
        var psSpan = data[1].Bytes.Span;

        // Verify partial writes did NOT clobber trailing components in the 16-byte register!
        rig.Check(ReadFloat(vsSpan, 0) == 42.5f && ReadFloat(vsSpan, 4) == 0f && ReadFloat(vsSpan, 8) == 0f && ReadFloat(vsSpan, 12) == 0f,
            "4-byte MaterialVertexConst writes only .x and leaves .yzw zero");
        rig.Check(ReadFloat(vsSpan, 16) == 3.5f && ReadFloat(vsSpan, 20) == -7.25f && ReadFloat(vsSpan, 24) == 0f && ReadFloat(vsSpan, 28) == 0f,
            "8-byte MaterialVertexConst writes only .xy and leaves .zw zero");
        rig.Check(ReadFloat(vsSpan, 32) == 11f && ReadFloat(vsSpan, 36) == 22f && ReadFloat(vsSpan, 40) == 33f && ReadFloat(vsSpan, 44) == 0f,
            "12-byte LiteralVertexConst writes only .xyz and leaves .w zero");
        rig.Check(ReadVec4(vsSpan, 64) == new Vector4(0.1f, 0.2f, 0.3f, 1f) &&
                  ReadVec4(vsSpan, 80) == new Vector4(10f, 11f, 12f, 13f) &&
                  ReadVec4(vsSpan, 96) == new Vector4(20f, 21f, 22f, 23f) &&
                  ReadVec4(vsSpan, 112) == new Vector4(30f, 31f, 32f, 33f),
            "4-row CodeVertexConst (69..72) writes all 64 bytes of per-object GridLighting");

        rig.Check(ReadVec4(psSpan, 0) == new Vector4(1f, 2f, 3f, 4f) &&
                  ReadFloat(psSpan, 16) == -8.5f && ReadFloat(psSpan, 20) == 0f &&
                  ReadVec4(psSpan, 32) == new Vector4(170f, 1f, 2f, 3f) &&
                  ReadVec4(psSpan, 48) == new Vector4(171f, 4f, 5f, 6f),
            "PS MaterialPixelConst(16B), LiteralPixelConst(4B), and multi-row CodePixelConst(firstRow=1, rows=2) pack accurately");
    }

    static void CheckReflectionProbeSideChannel(T6HudRig rig)
    {
        byte[] vsEmpty = BuildMinimalDxbc();
        byte[] vsProbe = BuildMinimalDxbc((3, "dlights", 192, [("reflectionProbeSH", 0x80, 48, true)]));
        byte[] psEmpty = BuildMinimalDxbc();
        byte[] psProbe = BuildMinimalDxbc((3, "dlights", 192, [("reflectionProbeSH", 0x80, 48, true)]));

        var probeSh = new T6ShLightingInput(new(1, 2, 3, 4), new(5, 6, 7, 8), new(9, 10, 11, 12));
        var packer = new T6CodeConstants();

        // 1. With customSamplerFlags bit 0 set: both VS and PS cb3+0x80 receive probeSh.
        var (_, dataEnabled) = packer.Capture(
            new T6CodeConstants.PassInput(vsProbe, psProbe, CustomSamplerFlags: 1, [], []),
            new T6ObjectCodeInputs { ReflectionProbeSh = probeSh });
        rig.Check(ReadVec4(dataEnabled[0].Bytes.Span, 128) == probeSh.Sh0 &&
                  ReadVec4(dataEnabled[0].Bytes.Span, 144) == probeSh.Sh1 &&
                  ReadVec4(dataEnabled[0].Bytes.Span, 160) == probeSh.Sh2 &&
                  ReadVec4(dataEnabled[1].Bytes.Span, 128) == probeSh.Sh0 &&
                  ReadVec4(dataEnabled[1].Bytes.Span, 144) == probeSh.Sh1 &&
                  ReadVec4(dataEnabled[1].Bytes.Span, 160) == probeSh.Sh2,
            "customSamplerFlags & 1 writes ReflectionProbeSh to both VS and PS b3+0x80..0xb0");

        // 2. With customSamplerFlags bit 0 set and ReflectionProbeSh == null: BOTH Vertex and Pixel b3+0x80 fall back to codes 73..75.
        var modelSh = new T6ShLightingInput(new(11, 12, 13, 14), new(15, 16, 17, 18), new(19, 20, 21, 22));
        var (_, dataModelSh) = packer.Capture(
            new T6CodeConstants.PassInput(vsProbe, psProbe, CustomSamplerFlags: 3, [], []),
            new T6ObjectCodeInputs { ReflectionSh = modelSh });
        rig.Check(ReadVec4(dataModelSh[0].Bytes.Span, 128) == modelSh.Sh0 &&
                  ReadVec4(dataModelSh[0].Bytes.Span, 144) == modelSh.Sh1 &&
                  ReadVec4(dataModelSh[0].Bytes.Span, 160) == modelSh.Sh2 &&
                  ReadVec4(dataModelSh[1].Bytes.Span, 128) == modelSh.Sh0 &&
                  ReadVec4(dataModelSh[1].Bytes.Span, 144) == modelSh.Sh1 &&
                  ReadVec4(dataModelSh[1].Bytes.Span, 160) == modelSh.Sh2,
            "customSamplerFlags & 1 populates both Vertex and Pixel b3+0x80 via 73..75 fallback when ReflectionProbeSh is null");

        // Also test scene-level 73..75 fallback on Vertex-only b3+0x80 when ReflectionProbeSh is null.
        var sceneShPacker = new T6CodeConstants(new T6SceneCodeInputs
        {
            CodeValues = new Dictionary<int, Vector4>
            {
                [T6CodeConstants.CodeReflectionLightingSh0] = new(31, 32, 33, 34),
                [T6CodeConstants.CodeReflectionLightingSh1] = new(35, 36, 37, 38),
                [T6CodeConstants.CodeReflectionLightingSh2] = new(39, 40, 41, 42),
            },
        });
        var (_, vsFallbackData) = sceneShPacker.Capture(
            new T6CodeConstants.PassInput(vsProbe, psEmpty, CustomSamplerFlags: 1, [], []));
        rig.Check(ReadVec4(vsFallbackData[0].Bytes.Span, 128) == new Vector4(31, 32, 33, 34) &&
                  ReadVec4(vsFallbackData[0].Bytes.Span, 144) == new Vector4(35, 36, 37, 38) &&
                  ReadVec4(vsFallbackData[0].Bytes.Span, 160) == new Vector4(39, 40, 41, 42),
            "Vertex-stage b3+0x80 reflectionProbeSH populates from scene 73..75 fallback when ReflectionProbeSh is null");

        // 3. With customSamplerFlags == 0 (and 73..75 unset): R_SetReflectionProbe does NOT run, so VS and PS b3+0x80 fail validation.
        string? missingPsError = null, missingVsError = null;
        try
        {
            packer.Capture(
                new T6CodeConstants.PassInput(vsEmpty, psProbe, CustomSamplerFlags: 0, [], []),
                new T6ObjectCodeInputs { ReflectionProbeSh = probeSh });
        }
        catch (InvalidDataException ex)
        {
            missingPsError = ex.Message;
        }
        try
        {
            packer.Capture(
                new T6CodeConstants.PassInput(vsProbe, psEmpty, CustomSamplerFlags: 0, [], []),
                new T6ObjectCodeInputs { ReflectionProbeSh = probeSh });
        }
        catch (InvalidDataException ex)
        {
            missingVsError = ex.Message;
        }
        rig.Check(missingPsError is not null &&
                  missingPsError.Contains("Pixel", StringComparison.Ordinal) &&
                  missingPsError.Contains("b3", StringComparison.Ordinal) &&
                  missingPsError.Contains("reflectionProbeSH", StringComparison.Ordinal) &&
                  missingVsError is not null &&
                  missingVsError.Contains("Vertex", StringComparison.Ordinal) &&
                  missingVsError.Contains("b3", StringComparison.Ordinal) &&
                  missingVsError.Contains("reflectionProbeSH", StringComparison.Ordinal),
            "customSamplerFlags == 0 does not write cb3+0x80 and rejects unwritten Vertex/Pixel b3 reflectionProbeSH");

        // 4. With customSamplerFlags == 0 and ReflectionSh (codes 73..75) set: R_SetCustomCodeConstants writes shared
        // prim.constants[3]+0x80..0xb0 across BOTH VS and PS.
        var (_, dataCustomShOnly) = packer.Capture(
            new T6CodeConstants.PassInput(vsProbe, psProbe, CustomSamplerFlags: 0, [], []),
            new T6ObjectCodeInputs { ReflectionSh = modelSh });
        rig.Check(ReadVec4(dataCustomShOnly[0].Bytes.Span, 128) == modelSh.Sh0 &&
                  ReadVec4(dataCustomShOnly[0].Bytes.Span, 144) == modelSh.Sh1 &&
                  ReadVec4(dataCustomShOnly[0].Bytes.Span, 160) == modelSh.Sh2 &&
                  ReadVec4(dataCustomShOnly[1].Bytes.Span, 128) == modelSh.Sh0 &&
                  ReadVec4(dataCustomShOnly[1].Bytes.Span, 144) == modelSh.Sh1 &&
                  ReadVec4(dataCustomShOnly[1].Bytes.Span, 160) == modelSh.Sh2,
            "customSamplerFlags == 0 with ReflectionSh (73..75) writes shared R_SetCustomCodeConstants b3+0x80..0xb0 to both VS and PS");
    }

    static void CheckViewPatchesAndValidationFailures(T6HudRig rig)
    {
        byte[] vs = BuildMinimalDxbc((0, "PerSceneConsts", 640, [("viewProjectionMatrix", 576, 64, true)]));
        byte[] ps = BuildMinimalDxbc((0, "PerSceneConsts", 1600,
        [
            ("renderTargetSize", 1520, 16, true),
            ("zNear", 928, 16, true),
        ]));
        var args = new[]
        {
            new T6MaterialArgument(T6MaterialArgumentType.CodeVertexConst, 576, 64, 0, PackCodeArg(229, 0, 4), null, null, null),
            new T6MaterialArgument(T6MaterialArgumentType.CodePixelConst, 1520, 16, 0, PackCodeArg(17, 0, 1), null, null, null),
        };
        var pass = new T6CodeConstants.PassInput(vs, ps, 0, args, []);

        // 1. CameraOrigin == null + AllowEngineViewPatches = true emits legacy ViewProjectionOffset / RenderTargetSizeOffset.
        var patchPacker = new T6CodeConstants(new T6SceneCodeInputs
        {
            CodeValues = new Dictionary<int, Vector4> { [40] = new(3.9375f, 0.0625f, 0f, 1f) },
        });
        var (_, patchData) = patchPacker.Capture(pass);
        rig.Check(patchData[0].ViewProjectionOffset == 576 && patchData[0].TransposeViewProjection &&
                  patchData[0].ViewPatches.Count == 0 &&
                  patchData[1].RenderTargetSizeOffset == 1520,
            "CameraOrigin == null + AllowEngineViewPatches emits ViewProjectionOffset(transpose=true) and RenderTargetSizeOffset");

        // 2. Non-transposed code 227 with CameraOrigin == null sets TransposeViewProjection = false.
        var argsNoTranspose = new[]
        {
            new T6MaterialArgument(T6MaterialArgumentType.CodeVertexConst, 576, 64, 0, PackCodeArg(227, 0, 4), null, null, null),
            new T6MaterialArgument(T6MaterialArgumentType.CodePixelConst, 1520, 16, 0, PackCodeArg(17, 0, 1), null, null, null),
        };
        var passNoTranspose = new T6CodeConstants.PassInput(vs, ps, 0, argsNoTranspose, []);
        var (_, patchNoTrans) = patchPacker.Capture(passNoTranspose);
        rig.Check(patchNoTrans[0].ViewProjectionOffset == 576 && !patchNoTrans[0].TransposeViewProjection &&
                  patchNoTrans[0].ViewPatches.Count == 0,
            "CameraOrigin == null + code 227 emits ViewProjectionOffset(transpose=false)");

        // 3. CameraOrigin != null + AllowEngineViewPatches = true (no explicit ViewProjection) MUST emit
        // WorldViewConstantSemantic.TranslatedViewProjection in ViewPatches and leave ViewProjectionOffset == -1.
        Vector3 camOrigin = new(120f, -340f, 56f);
        Matrix4x4 rawView = Matrix4x4.CreateLookAt(camOrigin, camOrigin + Vector3.UnitX, Vector3.UnitZ);
        Matrix4x4 rawProj = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 3f, 16f / 9f, 4f, 4000f);
        var translatedPatchPacker = new T6CodeConstants(new T6SceneCodeInputs
        {
            CameraOrigin = camOrigin,
            CodeValues = new Dictionary<int, Vector4> { [40] = new(3.9375f, 0.0625f, 0f, 1f) },
        });
        var (_, transVpData229) = translatedPatchPacker.Capture(pass);
        var (_, transVpData227) = translatedPatchPacker.Capture(passNoTranspose);
        rig.Check(transVpData229[0].ViewProjectionOffset == -1 && !transVpData229[0].TransposeViewProjection &&
                  transVpData229[0].ViewPatches.Count == 1 &&
                  transVpData229[0].ViewPatches[0].ByteOffset == 576 &&
                  transVpData229[0].ViewPatches[0].Semantic == WorldViewConstantSemantic.TranslatedViewProjection &&
                  transVpData229[0].ViewPatches[0].Transpose &&
                  transVpData227[0].ViewProjectionOffset == -1 && !transVpData227[0].TransposeViewProjection &&
                  transVpData227[0].ViewPatches.Count == 1 &&
                  transVpData227[0].ViewPatches[0].ByteOffset == 576 &&
                  transVpData227[0].ViewPatches[0].Semantic == WorldViewConstantSemantic.TranslatedViewProjection &&
                  !transVpData227[0].ViewPatches[0].Transpose,
            "CameraOrigin != null + AllowEngineViewPatches emits WorldViewConstantSemantic.TranslatedViewProjection with ViewProjectionOffset == -1");

        // Even when View + Projection are supplied in Matrices (without explicit ViewProjection), AllowEngineViewPatches keeps TranslatedViewProjection.
        var translatedWithViewProjPacker = new T6CodeConstants(new T6SceneCodeInputs
        {
            CameraOrigin = camOrigin,
            CodeValues = new Dictionary<int, Vector4> { [40] = new(3.9375f, 0.0625f, 0f, 1f) },
            Matrices = new Dictionary<T6CodeMatrixGroup, Matrix4x4>
            {
                [T6CodeMatrixGroup.View] = rawView,
                [T6CodeMatrixGroup.Projection] = rawProj,
            },
        });
        var (_, transWithVpData) = translatedWithViewProjPacker.Capture(pass);
        rig.Check(transWithVpData[0].ViewProjectionOffset == -1 &&
                  transWithVpData[0].ViewPatches.Count == 1 &&
                  transWithVpData[0].ViewPatches[0].Semantic == WorldViewConstantSemantic.TranslatedViewProjection &&
                  transWithVpData[0].ViewPatches[0].Transpose,
            "CameraOrigin != null + View/Projection (no explicit ViewProjection) still emits TranslatedViewProjection patch");

        // 4. Codes 215..218 (View group) under AllowEngineViewPatches = true + CameraOrigin != null without explicit Scene.View
        // emit E6 TranslatedView / InverseTranslatedView patches (non-transposed and transposed) across both VS and PS;
        // explicit Scene.View writes rotation-only camera-relative View without a view patch; CameraOrigin == null throws missing matrix.
        byte[] vsView = BuildMinimalDxbc((0, "PerSceneConsts", 640, [("viewMatrix", 512, 64, true)]));
        byte[] psView = BuildMinimalDxbc((0, "PerSceneConsts", 640, [("viewMatrixPs", 512, 64, true)]));
        var viewCases = new (int Code, WorldViewConstantSemantic Semantic, bool Transpose)[]
        {
            (T6CodeConstants.CodeViewMatrix, WorldViewConstantSemantic.TranslatedView, false),
            (T6CodeConstants.CodeInverseViewMatrix, WorldViewConstantSemantic.InverseTranslatedView, false),
            (T6CodeConstants.CodeTransposeViewMatrix, WorldViewConstantSemantic.TranslatedView, true),
            (T6CodeConstants.CodeInverseTransposeViewMatrix, WorldViewConstantSemantic.InverseTranslatedView, true),
        };
        foreach (var vc in viewCases)
        {
            var viewPass = new T6CodeConstants.PassInput(
                vsView,
                psView,
                0,
                [
                    new T6MaterialArgument(T6MaterialArgumentType.CodeVertexConst, 512, 64, 0, PackCodeArg(vc.Code, 0, 4), null, null, null),
                    new T6MaterialArgument(T6MaterialArgumentType.CodePixelConst, 512, 64, 0, PackCodeArg(vc.Code, 0, 4), null, null, null),
                ],
                []);
            var (_, patchedViewData) = translatedPatchPacker.Capture(viewPass);
            var expectedPatch = new WorldViewConstantPatch(512, vc.Semantic) { Transpose = vc.Transpose };
            rig.Check(patchedViewData[0].ViewPatches.Count == 1 && patchedViewData[0].ViewPatches[0] == expectedPatch &&
                      patchedViewData[1].ViewPatches.Count == 1 && patchedViewData[1].ViewPatches[0] == expectedPatch,
                $"code {vc.Code} with CameraOrigin + AllowEngineViewPatches emits {vc.Semantic} (transpose={vc.Transpose}) on VS and PS");
        }

        var vsViewPass215 = new T6CodeConstants.PassInput(
            vsView,
            BuildMinimalDxbc(),
            0,
            [new T6MaterialArgument(T6MaterialArgumentType.CodeVertexConst, 512, 64, 0, PackCodeArg(215, 0, 4), null, null, null)],
            []);
        var (_, explicitViewData) = translatedWithViewProjPacker.Capture(vsViewPass215);
        rig.Check(explicitViewData[0].ViewPatches.Count == 0 &&
                  Near(ReadVec4(explicitViewData[0].Bytes.Span, 512 + 48), new Vector4(0f, 0f, 0f, 1f), 1e-4f),
            "explicit Scene.View with CameraOrigin packs rotation-only camera-relative View (row 3 == (0,0,0,1)) with no view patch");

        bool missingViewWithoutCamOrigin = false;
        try { patchPacker.Capture(vsViewPass215); }
        catch (InvalidDataException) { missingViewWithoutCamOrigin = true; }
        rig.Check(missingViewWithoutCamOrigin,
            "codes 215..218 without CameraOrigin or explicit Scene.View fail with missing code matrix");

        // 4b. E6 CameraRelativeDrawOrigin on world matrices:
        // - code 211 (WorldMatrix) full 4x4 emits transpose=false at offset + 48 (row 3 .xyz); row-3 slice emits at offset + 0; basis-only 3 rows emits none.
        // - code 213 (TransposeWorldMatrix) 3-row (float3x4) and 4-row (float4x4) emit transpose=true at offset + 0 (.w of rows 0..2).
        // - code 212 (InverseWorld) and 214 (InverseTransposeWorld) stay CPU-packed with no CameraRelativeDrawOrigin patch.
        Matrix4x4 rotWorld = Matrix4x4.CreateFromYawPitchRoll(0.4f, -0.25f, 0.15f) * Matrix4x4.CreateTranslation(500f, -200f, 32f);
        var worldObj = new T6ObjectCodeInputs { WorldMatrix = rotWorld };

        byte[] vsWorld4 = BuildMinimalDxbc((3, "dlights", 64, [("worldMatrix", 0, 64, true)]));
        byte[] vsWorld3 = BuildMinimalDxbc((3, "dlights", 48, [("worldMatrix3x4", 0, 48, true)]));
        byte[] vsWorldRow3 = BuildMinimalDxbc((3, "dlights", 16, [("worldOriginRow", 0, 16, true)]));

        var (_, w211Full) = translatedPatchPacker.Capture(
            new T6CodeConstants.PassInput(vsWorld4, BuildMinimalDxbc(), 0,
                [new T6MaterialArgument(T6MaterialArgumentType.CodeVertexConst, 0, 64, 3, PackCodeArg(211, 0, 4), null, null, null)], []),
            worldObj);
        var (_, w211Row3) = translatedPatchPacker.Capture(
            new T6CodeConstants.PassInput(vsWorldRow3, BuildMinimalDxbc(), 0,
                [new T6MaterialArgument(T6MaterialArgumentType.CodeVertexConst, 0, 16, 3, PackCodeArg(211, 3, 1), null, null, null)], []),
            worldObj);
        var (_, w211BasisOnly) = translatedPatchPacker.Capture(
            new T6CodeConstants.PassInput(vsWorld3, BuildMinimalDxbc(), 0,
                [new T6MaterialArgument(T6MaterialArgumentType.CodeVertexConst, 0, 48, 3, PackCodeArg(211, 0, 3), null, null, null)], []),
            worldObj);
        var (_, w213ThreeRow) = translatedPatchPacker.Capture(
            new T6CodeConstants.PassInput(vsWorld3, BuildMinimalDxbc(), 0,
                [new T6MaterialArgument(T6MaterialArgumentType.CodeVertexConst, 0, 48, 3, PackCodeArg(213, 0, 3), null, null, null)], []),
            worldObj);
        var (_, w213FourRow) = translatedPatchPacker.Capture(
            new T6CodeConstants.PassInput(vsWorld4, BuildMinimalDxbc(), 0,
                [new T6MaterialArgument(T6MaterialArgumentType.CodeVertexConst, 0, 64, 3, PackCodeArg(213, 0, 4), null, null, null)], []),
            worldObj);
        var (_, w212Inv) = translatedPatchPacker.Capture(
            new T6CodeConstants.PassInput(vsWorld4, BuildMinimalDxbc(), 0,
                [new T6MaterialArgument(T6MaterialArgumentType.CodeVertexConst, 0, 64, 3, PackCodeArg(212, 0, 4), null, null, null)], []),
            worldObj);
        var (_, w214InvTrans) = translatedPatchPacker.Capture(
            new T6CodeConstants.PassInput(vsWorld4, BuildMinimalDxbc(), 0,
                [new T6MaterialArgument(T6MaterialArgumentType.CodeVertexConst, 0, 64, 3, PackCodeArg(214, 0, 4), null, null, null)], []),
            worldObj);
        var (_, w213NoCamOrigin) = patchPacker.Capture(
            new T6CodeConstants.PassInput(vsWorld3, BuildMinimalDxbc(), 0,
                [new T6MaterialArgument(T6MaterialArgumentType.CodeVertexConst, 0, 48, 3, PackCodeArg(213, 0, 3), null, null, null)], []),
            worldObj);

        rig.Check(w211Full[0].ViewPatches.Count == 1 &&
                  w211Full[0].ViewPatches[0] == WorldViewConstantPatch.CameraRelativeOrigin(48, transpose: false) &&
                  ReadFloat(w211Full[0].Bytes.Span, 60) == 1f &&
                  w211Row3[0].ViewPatches.Count == 1 &&
                  w211Row3[0].ViewPatches[0] == WorldViewConstantPatch.CameraRelativeOrigin(0, transpose: false) &&
                  ReadFloat(w211Row3[0].Bytes.Span, 12) == 1f &&
                  w211BasisOnly[0].ViewPatches.Count == 0 &&
                  w213ThreeRow[0].ViewPatches.Count == 1 &&
                  w213ThreeRow[0].ViewPatches[0] == WorldViewConstantPatch.CameraRelativeOrigin(0, transpose: true) &&
                  w213FourRow[0].ViewPatches.Count == 1 &&
                  w213FourRow[0].ViewPatches[0] == WorldViewConstantPatch.CameraRelativeOrigin(0, transpose: true) &&
                  w212Inv[0].ViewPatches.Count == 0 &&
                  w214InvTrans[0].ViewPatches.Count == 0 &&
                  w213NoCamOrigin[0].ViewPatches.Count == 0,
            "CameraRelativeDrawOrigin emits on 211 (row 3 offset, transpose=false) and 213 (offset 0, transpose=true) only when CameraOrigin + AllowEngineViewPatches; 212/214 stay CPU-packed");

        // 4b-2. eyeOffset (code 201 at cb0+1872) emits WorldViewConstantSemantic.ViewOrigin when used with CameraOrigin + AllowEngineViewPatches.
        byte[] vsEyeOffset = BuildMinimalDxbc((0, "PerSceneConsts", 1888, [("eyeOffset", 1872, 16, true)]));
        byte[] psEyeOffset = BuildMinimalDxbc((0, "PerSceneConsts", 1888, [("eyeOffsetPs", 1872, 16, true)]));
        var (_, eyeOffsetData) = translatedPatchPacker.Capture(new T6CodeConstants.PassInput(vsEyeOffset, psEyeOffset, 0, [], []));
        rig.Check(eyeOffsetData[0].ViewPatches.Count == 1 &&
                  eyeOffsetData[0].ViewPatches[0] == new WorldViewConstantPatch(1872, WorldViewConstantSemantic.ViewOrigin) &&
                  eyeOffsetData[1].ViewPatches.Count == 1 &&
                  eyeOffsetData[1].ViewPatches[0] == new WorldViewConstantPatch(1872, WorldViewConstantSemantic.ViewOrigin),
            "used cb0+1872 eyeOffset (code 201) emits WorldViewConstantSemantic.ViewOrigin when CameraOrigin + AllowEngineViewPatches");

        // Simulate engine patch_scene_view_constants with a moved camera origin and verify 3x3 basis + camera-relative transform match.
        Vector3 movedCam = new(-75f, 410f, 18f);
        Vector3 drawOrigin = new(rotWorld.M41, rotWorld.M42, rotWorld.M43);
        Vector3 relDelta = drawOrigin - movedCam;
        byte[] patched213 = w213ThreeRow[0].Bytes.ToArray();
        BinaryPrimitives.WriteSingleLittleEndian(patched213.AsSpan(12, 4), relDelta.X);
        BinaryPrimitives.WriteSingleLittleEndian(patched213.AsSpan(28, 4), relDelta.Y);
        BinaryPrimitives.WriteSingleLittleEndian(patched213.AsSpan(44, 4), relDelta.Z);
        Vector4 localPt = new(17f, -9f, 23f, 1f);
        Vector3 viaPatched213 = new(
            Vector4.Dot(localPt, ReadVec4(patched213, 0)),
            Vector4.Dot(localPt, ReadVec4(patched213, 16)),
            Vector4.Dot(localPt, ReadVec4(patched213, 32)));
        Vector3 expectedWorldRel = Vector3.Transform(new Vector3(localPt.X, localPt.Y, localPt.Z), rotWorld) - movedCam;
        rig.Check(Near(viaPatched213.X, expectedWorldRel.X, 1e-4f) &&
                  Near(viaPatched213.Y, expectedWorldRel.Y, 1e-4f) &&
                  Near(viaPatched213.Z, expectedWorldRel.Z, 1e-4f),
            "patched code 213 (transpose=true CameraRelativeDrawOrigin) preserves 3x3 basis and matches exact camera-relative world position");

        // Cross-size patch overlap & misaligned argument location rejection (matching engine validate_scene_view_constant_patches).
        byte[] vsOverlap = BuildMinimalDxbc((2, "$Globals", 128, [("mat", 0, 64, true), ("t", 0, 16, true)]));
        bool vpOverlapsGameTime = false;
        try
        {
            translatedPatchPacker.Capture(
                new T6CodeConstants.PassInput(vsOverlap, BuildMinimalDxbc(), 0,
                    [
                        new T6MaterialArgument(T6MaterialArgumentType.CodeVertexConst, 0, 64, 2, PackCodeArg(227, 0, 4), null, null, null),
                        new T6MaterialArgument(T6MaterialArgumentType.CodeVertexConst, 0, 16, 2, PackCodeArg(25, 0, 1), null, null, null),
                    ], []),
                worldObj);
        }
        catch (InvalidDataException) { vpOverlapsGameTime = true; }
        rig.Check(vpOverlapsGameTime, "AddViewPatch rejects cross-size overlap between 64B TranslatedViewProjection@0 and 4B GameTime@12");

        bool originOverlapsGameTime = false;
        try
        {
            translatedPatchPacker.Capture(
                new T6CodeConstants.PassInput(vsOverlap, BuildMinimalDxbc(), 0,
                    [
                        new T6MaterialArgument(T6MaterialArgumentType.CodeVertexConst, 0, 48, 2, PackCodeArg(213, 0, 3), null, null, null),
                        new T6MaterialArgument(T6MaterialArgumentType.CodeVertexConst, 0, 16, 2, PackCodeArg(25, 0, 1), null, null, null),
                    ], []),
                worldObj);
        }
        catch (InvalidDataException) { originOverlapsGameTime = true; }
        rig.Check(originOverlapsGameTime, "AddViewPatch rejects cross-size overlap between transposed CameraRelativeDrawOrigin@0 (+12/+28/+44) and GameTime@12");

        bool misalignedLoc = false;
        try
        {
            translatedPatchPacker.Capture(
                new T6CodeConstants.PassInput(vsOverlap, BuildMinimalDxbc(), 0,
                    [new T6MaterialArgument(T6MaterialArgumentType.CodeVertexConst, 2, 16, 2, PackCodeArg(25, 0, 1), null, null, null)], []),
                worldObj);
        }
        catch (InvalidDataException) { misalignedLoc = true; }
        rig.Check(misalignedLoc, "Capture rejects non-4-byte-aligned argument location");

        // 4c. E3 GameTime (code 25): packs 16B float4(sin, cos, frac, t), patches ONLY 4B .w (+12) with GameTime semantic,
        // and exposes FindGameTimeSlots + WriteGameTime for per-frame shared WorldConstantBuffer updates.
        byte[] vsGameTime = BuildMinimalDxbc((2, "$Globals", 128, [("gameTime", 64, 16, true)]));
        byte[] psGameTime = BuildMinimalDxbc((2, "$Globals", 128, [("gameTimePs", 16, 16, true)]));
        var gameTimePass = new T6CodeConstants.PassInput(
            vsGameTime,
            psGameTime,
            0,
            [
                new T6MaterialArgument(T6MaterialArgumentType.CodeVertexConst, 64, 16, 2, PackCodeArg(25, 0, 1), null, null, null),
                new T6MaterialArgument(T6MaterialArgumentType.CodePixelConst, 16, 16, 2, PackCodeArg(25, 0, 1), null, null, null),
            ],
            []);
        var gtPacker = new T6CodeConstants(new T6SceneCodeInputs
        {
            AllowEngineViewPatches = true,
            CodeValues = new Dictionary<int, Vector4>
            {
                [T6CodeConstants.CodeGameTime] = T6CodeConstants.EncodeGameTime(3.25f),
            },
        });
        var (_, gtData) = gtPacker.Capture(gameTimePass);
        var (_, gtPinnedObjData) = gtPacker.Capture(gameTimePass, new T6ObjectCodeInputs { GameTimeSeconds = 7.5f });
        var gtDisabledPacker = new T6CodeConstants(new T6SceneCodeInputs
        {
            AllowEngineViewPatches = false,
            CodeValues = new Dictionary<int, Vector4>
            {
                [T6CodeConstants.CodeGameTime] = T6CodeConstants.EncodeGameTime(3.25f),
            },
        });
        var (_, gtDisabledData) = gtDisabledPacker.Capture(gameTimePass);
        var gtSlots = T6CodeConstants.FindGameTimeSlots(gameTimePass);
        byte[] sharedCb2 = gtData[0].Bytes.ToArray();
        T6CodeConstants.WriteGameTime(sharedCb2, 64, 12.25f);
        rig.Check(gtData[0].ViewPatches.Count == 1 &&
                  gtData[0].ViewPatches[0] == new WorldViewConstantPatch(64 + 12, WorldViewConstantSemantic.GameTime) &&
                  gtData[1].ViewPatches.Count == 1 &&
                  gtData[1].ViewPatches[0] == new WorldViewConstantPatch(16 + 12, WorldViewConstantSemantic.GameTime) &&
                  ReadVec4(gtData[0].Bytes.Span, 64) == T6CodeConstants.EncodeGameTime(3.25f) &&
                  gtPinnedObjData[0].ViewPatches.Count == 0 &&
                  gtPinnedObjData[1].ViewPatches.Count == 0 &&
                  gtDisabledData[0].ViewPatches.Count == 0 &&
                  gtDisabledData[1].ViewPatches.Count == 0 &&
                  gtSlots.SequenceEqual([
                      new T6CodeConstants.GameTimeSlot(WorldProgramStage.Vertex, 2, 64),
                      new T6CodeConstants.GameTimeSlot(WorldProgramStage.Pixel, 2, 16),
                  ]) &&
                  ReadVec4(sharedCb2, 64) == T6CodeConstants.EncodeGameTime(12.25f),
            "code 25 packs 16B EncodeGameTime, patches only 4B .w (+12) with GameTime when unpinned, and FindGameTimeSlots/WriteGameTime support E3 cb2 updates");

        // 5. Explicit ViewProjection + RenderTargetSize disables view-patch offsets and writes literal floats.
        Matrix4x4 explicitVp = new(
            1, 2, 3, 4,
            5, 6, 7, 8,
            9, 10, 11, 12,
            13, 14, 15, 16);
        var explicitPacker = new T6CodeConstants(new T6SceneCodeInputs
        {
            AllowEngineViewPatches = false,
            CodeValues = new Dictionary<int, Vector4>
            {
                [17] = T6CodeConstants.EncodeRenderTargetSize(1280, 720),
                [40] = new(3.9375f, 0.0625f, 0f, 1f),
            },
            Matrices = new Dictionary<T6CodeMatrixGroup, Matrix4x4>
            {
                [T6CodeMatrixGroup.ViewProjection] = explicitVp,
            },
        });
        var (_, explicitData) = explicitPacker.Capture(pass);
        rig.Check(explicitData[0].ViewProjectionOffset == -1 && explicitData[0].ViewPatches.Count == 0 &&
                  explicitData[1].RenderTargetSizeOffset == -1 &&
                  ReadVec4(explicitData[0].Bytes.Span, 576) == new Vector4(1, 5, 9, 13) &&
                  ReadVec4(explicitData[1].Bytes.Span, 1520) == new Vector4(1280f, 720f, 1f / 1280f, 1f / 720f),
            "explicit ViewProjection and RenderTargetSize write transposed/exact bytes with patch offsets = -1");

        // 6. Missing zNear (code 40) must fail naming stage, register, and variable name 'zNear'.
        string? zNearError = null;
        try { new T6CodeConstants().Capture(pass); }
        catch (InvalidDataException ex) { zNearError = ex.Message; }
        rig.Check(zNearError is not null &&
                  zNearError.Contains("Pixel", StringComparison.Ordinal) &&
                  zNearError.Contains("b0", StringComparison.Ordinal) &&
                  zNearError.Contains("zNear", StringComparison.Ordinal),
            "unwritten D3D_SVF_USED variable fails explicitly with stage, buffer, and variable name");

        // 7. Malformed DXBC, non-finite inputs, and singular matrix inversion all fail cleanly.
        bool badDxbc = false, badFloat = false, badOutdoorBias = false, singularMatrix = false;
        try { T6CodeConstants.Reflect(new byte[40]); } catch (InvalidDataException) { badDxbc = true; }
        try
        {
            _ = new T6CodeConstants(new T6SceneCodeInputs
            {
                CodeValues = new Dictionary<int, Vector4> { [40] = new(float.NaN, 0, 0, 0) },
            });
        }
        catch (InvalidDataException) { badFloat = true; }
        try
        {
            _ = new T6CodeConstants(new T6SceneCodeInputs { OutdoorAwayBias = float.PositiveInfinity });
        }
        catch (InvalidDataException) { badOutdoorBias = true; }
        try
        {
            var singPacker = new T6CodeConstants();
            singPacker.TryGetCodeMatrix(T6CodeConstants.CodeInverseWorldMatrix,
                new T6ObjectCodeInputs { WorldMatrix = new Matrix4x4() }, out _);
        }
        catch (InvalidDataException) { singularMatrix = true; }
        rig.Check(badDxbc && badFloat && badOutdoorBias && singularMatrix,
            "malformed DXBC, non-finite constants/outdoor biases, and singular matrix inversions are rejected");

        // 8. Conflicting RenderTargetSize / ViewProjection patch offsets in a single cbuffer, SM5.1 RDEF target,
        // and duplicate RDEF cbuffer resource bindings all fail with InvalidDataException.
        bool conflictingRtOffsets = false, conflictingVpOffsets = false, conflictingVpTranspose = false;
        try
        {
            var dupRtPass = new T6CodeConstants.PassInput(
                BuildMinimalDxbc(),
                BuildMinimalDxbc((0, "PerSceneConsts", 1600, [("rtA", 1504, 16, true), ("rtB", 1520, 16, true)])),
                0,
                [
                    new T6MaterialArgument(T6MaterialArgumentType.CodePixelConst, 1504, 16, 0, PackCodeArg(17, 0, 1), null, null, null),
                    new T6MaterialArgument(T6MaterialArgumentType.CodePixelConst, 1520, 16, 0, PackCodeArg(17, 0, 1), null, null, null),
                ],
                []);
            patchPacker.Capture(dupRtPass);
        }
        catch (InvalidDataException) { conflictingRtOffsets = true; }

        try
        {
            var dupVpOffsetPass = new T6CodeConstants.PassInput(
                BuildMinimalDxbc((0, "PerSceneConsts", 640, [("vpA", 512, 64, true), ("vpB", 576, 64, true)])),
                BuildMinimalDxbc(),
                0,
                [
                    new T6MaterialArgument(T6MaterialArgumentType.CodeVertexConst, 512, 64, 0, PackCodeArg(229, 0, 4), null, null, null),
                    new T6MaterialArgument(T6MaterialArgumentType.CodeVertexConst, 576, 64, 0, PackCodeArg(229, 0, 4), null, null, null),
                ],
                []);
            patchPacker.Capture(dupVpOffsetPass);
        }
        catch (InvalidDataException) { conflictingVpOffsets = true; }

        try
        {
            var dupVpTransposePass = new T6CodeConstants.PassInput(
                vs,
                BuildMinimalDxbc(),
                0,
                [
                    new T6MaterialArgument(T6MaterialArgumentType.CodeVertexConst, 576, 64, 0, PackCodeArg(229, 0, 4), null, null, null),
                    new T6MaterialArgument(T6MaterialArgumentType.CodeVertexConst, 576, 64, 0, PackCodeArg(227, 0, 4), null, null, null),
                ],
                []);
            patchPacker.Capture(dupVpTransposePass);
        }
        catch (InvalidDataException) { conflictingVpTranspose = true; }

        bool rejectedSm51 = false, rejectedDuplicateBindName = false;
        byte[] sm51Dxbc = (byte[])BuildMinimalDxbc((0, "PerSceneConsts", 64, [])).Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(sm51Dxbc.AsSpan(44 + 16, 4), 0x00000501u); // SM5.1 (0x0501)
        try { T6CodeConstants.Reflect(sm51Dxbc); }
        catch (InvalidDataException) { rejectedSm51 = true; }

        byte[] dupBindDxbc = BuildMinimalDxbc((0, "DupCBuffer", 64, []), (1, "DupCBuffer", 64, []));
        try { T6CodeConstants.Reflect(dupBindDxbc); }
        catch (InvalidDataException) { rejectedDuplicateBindName = true; }

        rig.Check(conflictingRtOffsets && conflictingVpOffsets && conflictingVpTranspose &&
                  rejectedSm51 && rejectedDuplicateBindName,
            "conflicting RenderTargetSize/ViewProjection patch offsets, SM5.1 RDEF schema, and duplicate cbuffer resource bindings throw InvalidDataException");
    }

    static void CheckLiveMapMaterialPasses(T6HudRig rig)
    {
        // Build authentic retail world defaults (ZERO dummy 0..210 fill!) and verify T6CodeConstants.Capture
        // across EVERY drawn M1 world BSP and static-model LOD0 pass on live mp_raid plus raid-drawn & prison-drawn corpora.
        Vector3 camOrigin = new(100f, 200f, 60f);
        var db = rig.Game.Database;
        var M = db.Memory;
        uint gfxWorld = db.AssetsOfType(XAssetType.GfxWorld).First().Header;
        var worldFog = T6ViewWorldFog.Capture(M, gfxWorld);
        worldFog.Initialize(camOrigin);
        T6ClientFog.Constants mapFog = worldFog.Update(camOrigin, time: 3750, T6ViewWorldFog.DefaultBank, playerTeleported: true);

        var sceneConsts = T6CodeConstants.CreateRetailWorldDefaults(
            sunDirection: Vector3.Normalize(new Vector3(0.4f, -0.3f, 0.85f)),
            sunDiffuse: new Vector3(1.2f, 1.1f, 0.95f),
            fog: mapFog,
            cameraOrigin: camOrigin,
            exposureRemap: 1.5f,
            zNear: 4f,
            depthHackNearClip: 4f,
            fovXDegrees: 90f,
            gameTimeSeconds: 3.75f);

        var packer = new T6CodeConstants(new T6SceneCodeInputs
        {
            CameraOrigin = camOrigin,
            AllowEngineViewPatches = true,
            CodeValues = sceneConsts,
        });

        var probeSh = new T6ShLightingInput(
            new(0.8f, 0.8f, 0.8f, 1f),
            new(0.2f, 0.2f, 0.2f, 1f),
            new(0.1f, 0.1f, 0.1f, 1f));
        var staticSh = new T6ShLightingInput(
            new(0.6f, 0.6f, 0.6f, 1f),
            new(0.15f, 0.15f, 0.15f, 1f),
            new(0.05f, 0.05f, 0.05f, 1f));
        T6ObjectCodeInputs bspObj = T6CodeConstants.CreateRetailWorldObjectInputs(Matrix4x4.Identity, probeSh);
        T6ObjectCodeInputs staticObj = T6CodeConstants.CreateRetailStaticModelObjectInputs(
            Matrix4x4.CreateTranslation(240f, -120f, 16f),
            lightingHandle: 1,
            visibility: 255,
            lightingSh: staticSh,
            reflectionProbeSh: probeSh);

        var assets = new T6UiAssets(db);
        var matCache = new Dictionary<uint, T6UiMaterial>();
        T6UiMaterial GetMat(uint ptr) => matCache.TryGetValue(ptr, out var m) ? m : (matCache[ptr] = assets.MaterialAt(ptr));

        uint sunPrimaryLightIndex = M.U32(gfxWorld + L.GfxWorld.sunPrimaryLightIndex);
        uint dpvs = gfxWorld + L.GfxWorld.dpvs;
        uint models = M.U32(gfxWorld + L.GfxWorld.models);
        uint worldSurfaceCount = M.U32(models + L.GfxBrushModel.surfaceCount);
        uint surfaces = M.U32(dpvs + L.GfxWorldDpvsStatic.surfaces);
        uint litBegin = M.U32(dpvs + L.GfxWorldDpvsStatic.litSurfsBegin);
        uint litEnd = M.U32(dpvs + L.GfxWorldDpvsStatic.litSurfsEnd);
        uint litTransBegin = M.U32(dpvs + L.GfxWorldDpvsStatic.litTransSurfsBegin);
        uint litTransEnd = M.U32(dpvs + L.GfxWorldDpvsStatic.litTransSurfsEnd);

        var drawnMatTechs = new Dictionary<uint, (T6UiMaterial Mat, SortedSet<int> Techs, bool IsStatic)>();
        void AddDrawn(uint mPtr, T6UiMaterial mat, int tech, bool isStatic)
        {
            if (!drawnMatTechs.TryGetValue(mPtr, out var entry))
                drawnMatTechs[mPtr] = entry = (mat, [], isStatic);
            entry.Techs.Add(tech);
        }

        for (uint s = 0; s < worldSurfaceCount; ++s)
        {
            if (!((s >= litBegin && s < litEnd) || (s >= litTransBegin && s < litTransEnd)))
                continue;
            uint surf = surfaces + s * L.GfxSurface.Size;
            byte flags = M.U8(surf + L.GfxSurface.flags);
            if ((flags & 0xc) != 0) // skip nodraw (0x8) and sky (0x4)
                continue;
            if (M.U16(surf + L.GfxSurface.tris + L.srfTriangles_t.triCount) == 0)
                continue;
            uint mPtr = M.U32(surf + L.GfxSurface.material);
            var mat = GetMat(mPtr);
            byte primaryLight = M.U8(surf + L.GfxSurface.primaryLightIndex);
            int tech = (primaryLight == sunPrimaryLightIndex && mat.HasTechnique(5)) ? 5
                     : mat.HasTechnique(4) ? 4 : -1;
            if (tech >= 0)
                AddDrawn(mPtr, mat, tech, isStatic: false);
        }

        uint smodelCount = M.U32(dpvs + L.GfxWorldDpvsStatic.smodelCount);
        uint smodelDrawInsts = M.U32(dpvs + L.GfxWorldDpvsStatic.smodelDrawInsts);
        var modelSectionsCache = new Dictionary<uint, (float LodCullOut, List<(uint MatPtr, T6UiMaterial Mat)> Sections)>();
        for (uint i = 0; i < smodelCount; ++i)
        {
            uint inst = smodelDrawInsts + i * L.GfxStaticModelDrawInst.Size;
            uint model = M.U32(inst + L.GfxStaticModelDrawInst.model);
            if (!modelSectionsCache.TryGetValue(model, out var mInfo))
            {
                int numLods = Math.Clamp((int)M.I16(model + L.XModel.numLods), 0, 4);
                var authoredDists = new float[numLods];
                for (int lv = 0; lv < numLods; ++lv)
                    authoredDists[lv] = M.F32(model + L.XModel.lodInfo + (uint)lv * L.XModelLodInfo.Size + L.XModelLodInfo.dist);
                float lodCullOut = T6WorldGeometry.LodCullOutDistance(authoredDists);
                uint lod0 = model + L.XModel.lodInfo;
                int numSurfs = M.U16(lod0 + L.XModelLodInfo.numsurfs);
                int surfIndex = M.U16(lod0 + L.XModelLodInfo.surfIndex);
                uint xsurfs = M.U32(model + L.XModel.surfs);
                uint matHandles = M.U32(model + L.XModel.materialHandles);
                var secs = new List<(uint, T6UiMaterial)>();
                if (numSurfs > 0 && xsurfs != 0 && matHandles != 0)
                {
                    for (int k = 0; k < numSurfs; ++k)
                    {
                        uint mPtr = M.U32(matHandles + (uint)(surfIndex + k) * 4);
                        if (mPtr == 0 || M.U8(mPtr + L.Material.cameraRegion) == 10)
                            continue;
                        uint xs = xsurfs + (uint)(surfIndex + k) * L.XSurface.Size;
                        if ((M.U16(xs + L.XSurface.flags) & 1) != 0 ||
                            M.U32(xs + L.XSurface.verts0) == 0 ||
                            M.U32(xs + L.XSurface.triIndices) == 0 ||
                            M.U16(xs + L.XSurface.triCount) == 0)
                            continue;
                        secs.Add((mPtr, GetMat(mPtr)));
                    }
                }
                mInfo = (lodCullOut, secs);
                modelSectionsCache[model] = mInfo;
            }
            if (mInfo.Sections.Count == 0)
                continue;
            float cullDist = M.F32(inst + L.GfxStaticModelDrawInst.cullDist);
            float scale = M.F32(inst + L.GfxStaticModelDrawInst.placement + L.GfxPackedPlacement.scale);
            if (T6WorldGeometry.RetailCullDistance(cullDist, mInfo.LodCullOut, scale) <= 0f)
                continue;
            byte primaryLight = M.U8(inst + L.GfxStaticModelDrawInst.primaryLightIndex);
            foreach (var (mPtr, mat) in mInfo.Sections)
            {
                int tech = (primaryLight == sunPrimaryLightIndex && mat.HasTechnique(5)) ? 5
                         : mat.HasTechnique(4) ? 4 : -1;
                if (tech >= 0)
                    AddDrawn(mPtr, mat, tech, isStatic: true);
            }
        }

        var vsBytesByName = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var psBytesByName = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        int liveDrawnMaterials = 0, liveDrawnPasses = 0, probeSideChannelPasses = 0, translatedVpPasses = 0;
        int cameraRelOriginPasses = 0, gameTimePatchPasses = 0;

        foreach (var (_, (mat, techs, isStatic)) in drawnMatTechs)
        {
            ++liveDrawnMaterials;
            foreach (int techType in techs)
            {
                var tech = mat.Technique(techType)!;
                for (int p = 0; p < tech.Passes.Count; ++p)
                {
                    var pass = tech.Passes[p];
                    if (!vsBytesByName.TryGetValue(pass.VertexShader, out byte[]? vs))
                    {
                        vs = mat.VertexShaderProgram(techType, p)!;
                        vsBytesByName[pass.VertexShader] = vs;
                    }
                    if (!psBytesByName.TryGetValue(pass.PixelShader, out byte[]? ps))
                    {
                        ps = mat.PixelShaderProgram(techType, p)!;
                        psBytesByName[pass.PixelShader] = ps;
                    }
                    var passInput = new T6CodeConstants.PassInput(vs, ps, pass.CustomSamplerFlags, pass.DynamicArguments, pass.StableArguments);
                    var (layout, data) = packer.Capture(passInput, isStatic ? staticObj : bspObj);
                    if (layout.Length != data.Length || layout.Length == 0)
                        throw new InvalidDataException($"Empty constant layout on '{mat.Name}' tech {techType} pass {p}.");
                    int vsB0 = Array.FindIndex(layout, static c => c.Stage == WorldProgramStage.Vertex && c.ShaderRegister == 0);
                    if (vsB0 >= 0 && data[vsB0].ViewProjectionOffset == -1 &&
                        data[vsB0].ViewPatches.Any(static vp => vp.Semantic == WorldViewConstantSemantic.TranslatedViewProjection && vp.Transpose))
                    {
                        ++translatedVpPasses;
                    }
                    int vsB3 = Array.FindIndex(layout, static c => c.Stage == WorldProgramStage.Vertex && c.ShaderRegister == 3);
                    if (vsB3 >= 0 && data[vsB3].ViewPatches.Any(static vp => vp.Semantic == WorldViewConstantSemantic.CameraRelativeDrawOrigin && vp.Transpose))
                        ++cameraRelOriginPasses;
                    var gtSlots = T6CodeConstants.FindGameTimeSlots(passInput);
                    if (gtSlots.Length > 0)
                    {
                        bool allPatched = gtSlots.All(slot =>
                        {
                            int idx = Array.FindIndex(layout, c => c.Stage == slot.Stage && c.ShaderRegister == slot.BufferRegister);
                            return idx >= 0 && data[idx].ViewPatches.Contains(
                                new WorldViewConstantPatch(slot.ByteOffset + 12, WorldViewConstantSemantic.GameTime));
                        });
                        if (!allPatched)
                            throw new InvalidDataException($"Missing GameTime .w patch on '{mat.Name}' tech {techType} pass {p}.");
                        ++gameTimePatchPasses;
                    }
                    ++liveDrawnPasses;
                    if ((pass.CustomSamplerFlags & 1) != 0)
                        ++probeSideChannelPasses;
                }
            }
        }

        rig.Check(liveDrawnMaterials == 694 && liveDrawnPasses == 940 &&
                  translatedVpPasses == 940 && cameraRelOriginPasses > 0 && gameTimePatchPasses > 0 && probeSideChannelPasses > 700,
            $"packed all {liveDrawnPasses} live drawn mp_raid M1 passes across {liveDrawnMaterials} materials using ONLY CreateRetailWorldDefaults (translatedVP={translatedVpPasses}, cameraRelOrigin={cameraRelOriginPasses}, gameTime={gameTimePatchPasses}, probeSH={probeSideChannelPasses})");

        string shadersRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "build", "t6-shaders"));
        CheckDumpedDrawnCorpusIfPresent(rig, packer, bspObj, staticObj, Path.Combine(shadersRoot, "raid-drawn"), expectedMinMaterials: 694, expectedMinPasses: 940, label: "mp_raid (raid-drawn)");
        CheckDumpedDrawnCorpusIfPresent(rig, packer, bspObj, staticObj, Path.Combine(shadersRoot, "prison-drawn"), expectedMinMaterials: 837, expectedMinPasses: 1128, label: "zm_prison (prison-drawn)");
        if (Environment.GetEnvironmentVariable("T6_SHADER_CENSUS_DIR") is { Length: > 0 } customDir && Directory.Exists(customDir))
            CheckDumpedDrawnCorpusIfPresent(rig, packer, bspObj, staticObj, customDir, expectedMinMaterials: 1, expectedMinPasses: 1, label: "T6_SHADER_CENSUS_DIR");
    }

    static void CheckDumpedDrawnCorpusIfPresent(
        T6HudRig rig,
        T6CodeConstants packer,
        in T6ObjectCodeInputs bspObj,
        in T6ObjectCodeInputs staticObj,
        string corpusDir,
        int expectedMinMaterials,
        int expectedMinPasses,
        string label)
    {
        if (!Directory.Exists(corpusDir))
            return;

        var dxbcCache = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        byte[] LoadDxbc(string file)
        {
            if (!dxbcCache.TryGetValue(file, out byte[]? bytes))
            {
                bytes = File.ReadAllBytes(Path.Combine(corpusDir, file));
                dxbcCache[file] = bytes;
            }
            return bytes;
        }

        int dumpedMaterials = 0, dumpedPasses = 0, translatedVpPasses = 0;
        foreach (string jsonPath in Directory.EnumerateFiles(corpusDir, "*.json"))
        {
            string fileName = Path.GetFileName(jsonPath);
            if (string.Equals(fileName, "census.json", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(fileName, "world-census.json", StringComparison.OrdinalIgnoreCase))
                continue;
            using var doc = JsonDocument.Parse(File.ReadAllBytes(jsonPath));
            var root = doc.RootElement;
            if (!root.TryGetProperty("Techniques", out var techniques))
                continue;
            var constantsByHash = new Dictionary<uint, T6MaterialConstant>();
            if (root.TryGetProperty("Constants", out var constArr))
            {
                foreach (var c in constArr.EnumerateArray())
                {
                    uint hash = c.GetProperty("NameHash").GetUInt32();
                    constantsByHash[hash] = new T6MaterialConstant(
                        hash,
                        c.GetProperty("Name").GetString() ?? "",
                        c.GetProperty("X").GetSingle(),
                        c.GetProperty("Y").GetSingle(),
                        c.GetProperty("Z").GetSingle(),
                        c.GetProperty("W").GetSingle());
                }
            }
            ++dumpedMaterials;
            foreach (var tech in techniques.EnumerateArray())
            foreach (var pass in tech.GetProperty("Passes").EnumerateArray())
            {
                byte[] vs = LoadDxbc(pass.GetProperty("VertexFile").GetString()!);
                byte[] ps = LoadDxbc(pass.GetProperty("PixelFile").GetString()!);
                byte customFlags = pass.GetProperty("CustomSamplerFlags").GetByte();
                int dynCount = pass.GetProperty("PerPrimArgCount").GetByte() + pass.GetProperty("PerObjArgCount").GetByte();
                var dynArgs = new List<T6MaterialArgument>(dynCount);
                var stableArgs = new List<T6MaterialArgument>();
                bool usesGridLighting = false;
                int idx = 0;
                foreach (var a in pass.GetProperty("Arguments").EnumerateArray())
                {
                    var type = Enum.Parse<T6MaterialArgumentType>(a.GetProperty("Type").GetString()!);
                    ushort loc = a.GetProperty("Location").GetUInt16();
                    ushort size = a.GetProperty("Size").GetUInt16();
                    ushort buf = a.GetProperty("Buffer").GetUInt16();
                    uint val = a.GetProperty("Value").GetUInt32();
                    if (type is T6MaterialArgumentType.CodeVertexConst or T6MaterialArgumentType.CodePixelConst &&
                        (val & 0xffff) is >= T6CodeConstants.CodeGridLightingCoordsAndVis and <= T6CodeConstants.CodeGridLightingSh2)
                    {
                        usesGridLighting = true;
                    }
                    T6MaterialConstant? mc = type is T6MaterialArgumentType.MaterialVertexConst or T6MaterialArgumentType.MaterialPixelConst
                        ? constantsByHash[val]
                        : null;
                    float[]? lit = a.TryGetProperty("Literal", out var litEl) && litEl.ValueKind == JsonValueKind.Array
                        ? litEl.EnumerateArray().Select(x => x.GetSingle()).ToArray()
                        : null;
                    var parsed = new T6MaterialArgument(type, loc, size, buf, val, null, mc, lit);
                    if (idx++ < dynCount) dynArgs.Add(parsed);
                    else stableArgs.Add(parsed);
                }
                var (layout, data) = packer.Capture(
                    new T6CodeConstants.PassInput(vs, ps, customFlags, dynArgs, stableArgs),
                    usesGridLighting ? staticObj : bspObj);
                if (layout.Length != data.Length || layout.Length == 0)
                    throw new InvalidDataException($"Empty layout on dumped pass in {fileName}.");
                int vsB0 = Array.FindIndex(layout, static c => c.Stage == WorldProgramStage.Vertex && c.ShaderRegister == 0);
                if (vsB0 >= 0 && data[vsB0].ViewProjectionOffset == -1 &&
                    data[vsB0].ViewPatches.Any(static vp => vp.Semantic == WorldViewConstantSemantic.TranslatedViewProjection && vp.Transpose))
                {
                    ++translatedVpPasses;
                }
                ++dumpedPasses;
            }
        }
        rig.Check(dumpedMaterials >= expectedMinMaterials && dumpedPasses >= expectedMinPasses && translatedVpPasses == dumpedPasses,
            $"packed all {dumpedPasses} drawn M1 passes across {dumpedMaterials} materials in {label} with CreateRetailWorldDefaults (translatedVP={translatedVpPasses})");
    }

    // =========================================================================
    // Test Helpers & Minimal SM4.0 DXBC RDEF Builder
    // =========================================================================

    static uint PackCodeArg(int code, byte firstRow, byte rowCount) =>
        (uint)(code & 0xffff) | ((uint)firstRow << 16) | ((uint)rowCount << 24);

    static float ReadFloat(ReadOnlySpan<byte> bytes, int offset) =>
        BinaryPrimitives.ReadSingleLittleEndian(bytes.Slice(offset, 4));

    static Vector4 ReadVec4(ReadOnlySpan<byte> bytes, int offset) => new(
        ReadFloat(bytes, offset),
        ReadFloat(bytes, offset + 4),
        ReadFloat(bytes, offset + 8),
        ReadFloat(bytes, offset + 12));

    static bool Near(float a, float b, float eps) => MathF.Abs(a - b) <= eps;

    static bool Near(Vector4 a, Vector4 b, float eps) =>
        Near(a.X, b.X, eps) && Near(a.Y, b.Y, eps) && Near(a.Z, b.Z, eps) && Near(a.W, b.W, eps);

    static bool NearMatrix(in Matrix4x4 a, in Matrix4x4 b, float eps) =>
        Near(a.M11, b.M11, eps) && Near(a.M12, b.M12, eps) && Near(a.M13, b.M13, eps) && Near(a.M14, b.M14, eps) &&
        Near(a.M21, b.M21, eps) && Near(a.M22, b.M22, eps) && Near(a.M23, b.M23, eps) && Near(a.M24, b.M24, eps) &&
        Near(a.M31, b.M31, eps) && Near(a.M32, b.M32, eps) && Near(a.M33, b.M33, eps) && Near(a.M34, b.M34, eps) &&
        Near(a.M41, b.M41, eps) && Near(a.M42, b.M42, eps) && Near(a.M43, b.M43, eps) && Near(a.M44, b.M44, eps);

    /// <summary>Builds a minimal valid SM4.0 DXBC container with an RDEF chunk describing the given constant buffers.</summary>
    static byte[] BuildMinimalDxbc(
        params (int Register, string BufferName, int DeclaredSize, (string Name, int Offset, int Size, bool Used)[] Vars)[] cbuffers)
    {
        var rdef = new List<byte>(512);
        void WriteU32(uint v)
        {
            Span<byte> tmp = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(tmp, v);
            rdef.AddRange(tmp);
        }
        void PatchU32(int pos, uint v)
        {
            Span<byte> tmp = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(tmp, v);
            for (int i = 0; i < 4; ++i) rdef[pos + i] = tmp[i];
        }
        uint AddString(string s)
        {
            uint pos = (uint)rdef.Count;
            rdef.AddRange(Encoding.UTF8.GetBytes(s));
            rdef.Add(0);
            while ((rdef.Count & 3) != 0) rdef.Add(0);
            return pos;
        }

        // RDEF header (28 bytes for SM4.0):
        // 0: cbCount, 4: cbOffset, 8: bindCount, 12: bindOffset, 16: targetVersion (0x00000400 = SM4.0), 20: flags, 24: creatorOffset
        WriteU32((uint)cbuffers.Length);
        int cbOffsetPatch = rdef.Count; WriteU32(0);
        WriteU32((uint)cbuffers.Length);
        int bindOffsetPatch = rdef.Count; WriteU32(0);
        WriteU32(0x00000400u);
        WriteU32(0);
        int creatorPatch = rdef.Count; WriteU32(0);

        uint creatorName = AddString("T6CodeConstantsTests");
        PatchU32(creatorPatch, creatorName);

        var cbNameOffsets = new uint[cbuffers.Length];
        var varNameOffsets = new uint[cbuffers.Length][];
        for (int i = 0; i < cbuffers.Length; ++i)
        {
            cbNameOffsets[i] = AddString(cbuffers[i].BufferName);
            varNameOffsets[i] = new uint[cbuffers[i].Vars.Length];
            for (int v = 0; v < cbuffers[i].Vars.Length; ++v)
                varNameOffsets[i][v] = AddString(cbuffers[i].Vars[v].Name);
        }

        // Dummy type record (16 bytes) for SM4 variables.
        uint dummyTypeOffset = (uint)rdef.Count;
        WriteU32(0); WriteU32(0); WriteU32(0); WriteU32(0);

        // Resource binding records (32 bytes each, D3D_SIT_CBUFFER = 0, BindCount = 1).
        PatchU32(bindOffsetPatch, (uint)rdef.Count);
        for (int i = 0; i < cbuffers.Length; ++i)
        {
            WriteU32(cbNameOffsets[i]);
            WriteU32(0u); // D3D_SIT_CBUFFER
            WriteU32(0u);
            WriteU32(0u);
            WriteU32(0u);
            WriteU32((uint)cbuffers[i].Register); // BindPoint
            WriteU32(1u); // BindCount
            WriteU32(0u);
        }

        // Variable tables per cbuffer (24 bytes per SM4 variable).
        var varTableOffsets = new uint[cbuffers.Length];
        for (int i = 0; i < cbuffers.Length; ++i)
        {
            varTableOffsets[i] = (uint)rdef.Count;
            var vars = cbuffers[i].Vars;
            for (int v = 0; v < vars.Length; ++v)
            {
                WriteU32(varNameOffsets[i][v]);
                WriteU32((uint)vars[v].Offset);
                WriteU32((uint)vars[v].Size);
                WriteU32(vars[v].Used ? 2u : 0u); // D3D_SVF_USED = 2
                WriteU32(dummyTypeOffset);
                WriteU32(0u);
            }
        }

        // Constant buffer records (24 bytes each).
        PatchU32(cbOffsetPatch, (uint)rdef.Count);
        for (int i = 0; i < cbuffers.Length; ++i)
        {
            WriteU32(cbNameOffsets[i]);
            WriteU32((uint)cbuffers[i].Vars.Length);
            WriteU32(varTableOffsets[i]);
            WriteU32((uint)cbuffers[i].DeclaredSize);
            WriteU32(0u);
            WriteU32(0u);
        }

        // Wrap RDEF chunk inside a 1-chunk DXBC container (36-byte header + 8-byte chunk header + rdef payload).
        int totalSize = 36 + 8 + rdef.Count;
        byte[] dxbc = new byte[totalSize];
        "DXBC"u8.CopyTo(dxbc.AsSpan(0, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(dxbc.AsSpan(20, 4), 1u);
        BinaryPrimitives.WriteUInt32LittleEndian(dxbc.AsSpan(24, 4), (uint)totalSize);
        BinaryPrimitives.WriteUInt32LittleEndian(dxbc.AsSpan(28, 4), 1u); // 1 chunk
        BinaryPrimitives.WriteUInt32LittleEndian(dxbc.AsSpan(32, 4), 36u); // chunk 0 at offset 36
        "RDEF"u8.CopyTo(dxbc.AsSpan(36, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(dxbc.AsSpan(40, 4), (uint)rdef.Count);
        rdef.CopyTo(dxbc, 44);
        return dxbc;
    }
}
