using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Ferrite.Managed;
using T6.Content.LuiCod;
using T6.Content.Ui;

namespace T6.Game;

/// <summary> The eight 4x4 matrix groups in <c>GfxCodeMatrices</c> (<c>CONST_SRC_CODE_WORLD_MATRIX</c> 211 .. 242, 4 slots each).</summary>
internal enum T6CodeMatrixGroup : byte
{
    World = 0,               // 211..214
    View = 1,                // 215..218
    Projection = 2,          // 219..222
    WorldView = 3,           // 223..226
    ViewProjection = 4,      // 227..230
    WorldViewProjection = 5, // 231..234
    ShadowLookup = 6,        // 235..238
    WorldOutdoorLookup = 7,  // 239..242
}

/// <summary>Variant within a 4-entry <see cref="T6CodeMatrixGroup"/> (<c>R_GetCodeMatrix</c>, <c>gfx_d3d_r_state.cpp:201</c>).</summary>
internal enum T6CodeMatrixVariant : byte
{
    Base = 0,
    Inverse = 1,
    Transpose = 2,
    InverseTranspose = 3,
}

/// <summary>Per-object model/entity grid lighting constants (<c>CONST_SRC_CODE_GRID_LIGHTING_*</c> 69..72).</summary>
internal readonly record struct T6GridLightingInput(Vector4 CoordsAndVis, Vector4 Sh0, Vector4 Sh1, Vector4 Sh2);

/// <summary>Three-band spherical harmonics payload (codes 73..75 or <c>GfxReflectionProbe.lightingSH</c> at <c>cb3+0x80</c>).</summary>
internal readonly record struct T6ShLightingInput(Vector4 Sh0, Vector4 Sh1, Vector4 Sh2);

/// <summary>
/// Scene-level inputs for <see cref="T6CodeConstants"/> (<c>GfxCmdBufInput.consts[0..210]</c> and view/scene matrices).
/// When <see cref="CameraOrigin"/> is supplied, <c>R_Set3D</c> / <c>R_DeriveCodeMatrix</c> camera-relative <c>eyeOffset</c>
/// conventions are applied automatically to <c>World</c>, <c>View</c>, <c>ViewProjection</c>, <c>ShadowLookup</c>,
/// <c>WorldView</c>, <c>WorldViewProjection</c>, and code constant 201 (<c>eyeOffset</c>).
/// </summary>
internal sealed class T6SceneCodeInputs
{
    public IReadOnlyDictionary<int, Vector4>? CodeValues { get; init; }
    public IReadOnlyDictionary<T6CodeMatrixGroup, Matrix4x4>? Matrices { get; init; }
    public Vector3? CameraOrigin { get; init; }
    public bool AllowEngineViewPatches { get; init; } = true;
    /// <summary><c>r_outdoorAwayBias</c> (<c>Engine/src/Renderer/gfx_d3d_r_dvars.cpp:3473-3476</c>, retail default <c>32.0f</c>).</summary>
    public float OutdoorAwayBias { get; init; } = 32.0f;
    /// <summary><c>r_outdoorDownBias</c> (<c>Engine/src/Renderer/gfx_d3d_r_dvars.cpp:3486-3489</c>, retail default <c>0.0f</c>).</summary>
    public float OutdoorDownBias { get; init; } = 0.0f;
}

/// <summary>
/// Per-draw / per-object inputs overlaid onto a scene's <see cref="T6CodeConstants"/> (<c>R_SetPassShaderPrimArguments</c>,
/// <c>R_SetPassShaderObjectArguments</c>, and <c>R_SetReflectionProbe</c> / <c>cb3+0x80</c>).
/// </summary>
internal readonly record struct T6ObjectCodeInputs
{
    public Matrix4x4? WorldMatrix { get; init; }
    public float? GameTimeSeconds { get; init; }
    public T6GridLightingInput? GridLighting { get; init; }
    public T6ShLightingInput? ReflectionSh { get; init; }
    public T6ShLightingInput? ReflectionProbeSh { get; init; }
    public IReadOnlyDictionary<int, Vector4>? CodeOverrides { get; init; }
}

/// <summary>
/// Backend-neutral retail T6 constant buffer packer (<c>b0..b3</c>) for DX12, Vulkan, and Metal.
/// Implements:
/// <list type="bullet">
/// <item><c>R_SetCustomCodeConstants</c> (<c>008afc60</c>): 37 VS and 41 PS pre-writes from <see cref="T6ShaderTables"/>.</item>
/// <item><c>R_GetCodeMatrix</c> (<c>008e0a20</c>) and <c>R_DeriveCodeMatrix</c> (<c>008e0980</c>): codes 211..242
/// (base, inverse, transpose, inverse-transpose; <c>firstRow</c>/<c>rowCount</c> slicing; camera-relative <c>eyeOffset</c>).</item>
/// <item><c>R_SetReflectionProbe</c> (<c>008e0b70</c>): <c>cb3+0x80</c> 48-byte SH side channel gated by <c>(customSamplerFlags &amp; 1) != 0</c>.</item>
/// <item>Pass <c>MaterialShaderArgument</c> types 0..7 in retail order (<c>perPrim</c>, <c>perObj</c>, <c>stable</c>), including
/// partial-vector material/literal writes (4, 8, 12, 16 bytes) and multi-row code constants.</item>
/// <item>Bounded DXBC <c>RDEF</c> <c>D3D_SVF_USED</c> validation: unread backing bytes stay zero, while any shader-read variable
/// without an authenticated writer fails explicitly naming its stage, buffer, and variable.</item>
/// </list>
/// </summary>
internal sealed class T6CodeConstants
{
    // Selected CONST_SRC_CODE_* indices (Engine/Include/ghidra_types.h:23035-23290).
    internal const int CodeRenderTargetSize = 17;
    internal const int CodeUpscaledTargetSize = 18;
    internal const int CodeParticleCloudColor = 24;
    internal const int CodeGameTime = 25;
    internal const int CodeZNear = 40;
    internal const int CodeSunPosition = 41;
    internal const int CodeSunDiffuse = 42;
    internal const int CodeLightingLookupScale = 43;
    internal const int CodeFog = 47;
    internal const int CodeFog2 = 48;
    internal const int CodeFogColor = 49;
    internal const int CodeSunFog = 50;
    internal const int CodeSunFogDir = 51;
    internal const int CodeSunFogColor = 52;
    internal const int CodeOutdoorFeatherParms = 58;
    internal const int CodeSkyTransition = 59;
    internal const int CodeClipSpaceLookupScale = 62;
    internal const int CodeClipSpaceLookupOffset = 63;
    internal const int CodeGridLightingCoordsAndVis = 69;
    internal const int CodeGridLightingSh0 = 70;
    internal const int CodeGridLightingSh1 = 71;
    internal const int CodeGridLightingSh2 = 72;
    internal const int CodeReflectionLightingSh0 = 73;
    internal const int CodeReflectionLightingSh1 = 74;
    internal const int CodeReflectionLightingSh2 = 75;
    internal const int CodeWindDirection = 76;
    internal const int CodeWaterWaveScriptShader0 = 77;
    internal const int CodeWaterWaveScriptShader1 = 79;
    internal const int CodeFramebufferRead = 86;
    internal const int CodeVariantWindSpring0 = 90;
    internal const int CodeVariantWindSpring15 = 105;
    internal const int CodeCharacterCharredAmount = 106;
    internal const int CodePostFxControl0 = 107;
    internal const int CodePostFxControl7 = 114;
    internal const int CodeHdrControl0 = 123;
    internal const int CodeHdrControl1 = 124;
    internal const int CodeFirstSceneLightSlot = 125;
    internal const int CodeLastSceneLightSlot = 145;
    internal const int CodeGenericSceneVector0 = 146;
    internal const int CodeGenericSceneVector3 = 149;
    internal const int CodeHeroLightingR = 151;
    internal const int CodeHeroLightingG = 152;
    internal const int CodeHeroLightingB = 153;
    internal const int CodeLightHeroScale = 154;
    internal const int CodeAdsZScale = 157;
    internal const int CodeUi3dUvSetup5 = 163;
    internal const int CodeCharacterDissolveColor = 164;
    internal const int CodeRimIntensity = 168;
    internal const int CodeGenericParam0 = 169;
    internal const int CodeGenericParam7 = 176;
    internal const int CodeWeaponParam0 = 179;
    internal const int CodeEyeOffset = 201;
    internal const int CodeCountFloat4 = 211;

    internal const int CodeWorldMatrix = 211;
    internal const int CodeInverseWorldMatrix = 212;
    internal const int CodeTransposeWorldMatrix = 213;
    internal const int CodeInverseTransposeWorldMatrix = 214;
    internal const int CodeViewMatrix = 215;
    internal const int CodeInverseViewMatrix = 216;
    internal const int CodeTransposeViewMatrix = 217;
    internal const int CodeInverseTransposeViewMatrix = 218;
    internal const int CodeProjectionMatrix = 219;
    internal const int CodeInverseProjectionMatrix = 220;
    internal const int CodeTransposeProjectionMatrix = 221;
    internal const int CodeInverseTransposeProjectionMatrix = 222;
    internal const int CodeWorldViewMatrix = 223;
    internal const int CodeInverseWorldViewMatrix = 224;
    internal const int CodeTransposeWorldViewMatrix = 225;
    internal const int CodeInverseTransposeWorldViewMatrix = 226;
    internal const int CodeViewProjectionMatrix = 227;
    internal const int CodeInverseViewProjectionMatrix = 228;
    internal const int CodeTransposeViewProjectionMatrix = 229;
    internal const int CodeInverseTransposeViewProjectionMatrix = 230;
    internal const int CodeWorldViewProjectionMatrix = 231;
    internal const int CodeInverseWorldViewProjectionMatrix = 232;
    internal const int CodeTransposeWorldViewProjectionMatrix = 233;
    internal const int CodeInverseTransposeWorldViewProjectionMatrix = 234;
    internal const int CodeShadowLookupMatrix = 235;
    internal const int CodeInverseShadowLookupMatrix = 236;
    internal const int CodeTransposeShadowLookupMatrix = 237;
    internal const int CodeInverseTransposeShadowLookupMatrix = 238;
    internal const int CodeWorldOutdoorLookupMatrix = 239;
    internal const int CodeInverseWorldOutdoorLookupMatrix = 240;
    internal const int CodeTransposeWorldOutdoorLookupMatrix = 241;
    internal const int CodeInverseTransposeWorldOutdoorLookupMatrix = 242;
    internal const int CodeTotalCount = 243;

    const int ReflectionProbeShBuffer = 3;
    const int ReflectionProbeShByteOffset = 0x80; // 128..176 (3 x vec4 = 0x30 bytes)
    internal const int Cb0HdrControl0Offset = 320;
    internal const int Cb0FogColorOffset = 416;
    internal const int Cb0FogConstsOffset = 432;
    internal const int Cb0FogConsts2Offset = 448;
    internal const int Cb0SunFogDirOffset = 464;
    internal const int Cb0SunFogColorOffset = 480;
    internal const int Cb0SunFogOffset = 496;
    internal const int Cb0EyeOffsetOffset = 1872;
    /// <summary>Retail <c>wind_global_vector</c> default (<c>(1, 0, 0)</c>) with zero speed so <c>rsq(dot(wind.xyz, wind.xyz))</c> is always finite.</summary>
    internal static readonly Vector4 DefaultWindDirectionAndSpeed = new(1f, 0f, 0f, 0f);
    static readonly float TwoPi = BitConverter.UInt32BitsToSingle(0x40c90fdbu);
    static readonly float DegToRad = BitConverter.UInt32BitsToSingle(0x3c8efa35u);
    static readonly float GravityInchesPerSecSq = BitConverter.UInt32BitsToSingle(0x43c11c29u);
    static readonly float InvByte255 = BitConverter.UInt32BitsToSingle(0x3b808081u);

    /// <summary>Immutable pass description decoupled from live zone memory.</summary>
    internal sealed record PassInput(
        ReadOnlyMemory<byte> VertexBytecode,
        ReadOnlyMemory<byte> PixelBytecode,
        byte CustomSamplerFlags,
        IReadOnlyList<T6MaterialArgument> DynamicArguments,
        IReadOnlyList<T6MaterialArgument> StableArguments);

    internal readonly record struct Field(string Name, int Offset, int Size);
    internal sealed record Buffer(int Register, int Size, IReadOnlyList<Field> Used);
    /// <summary>Location of a <c>CONST_SRC_CODE_GAMETIME</c> (code 25) <c>float4(sin, cos, frac, t)</c> slot in a pass constant buffer.</summary>
    internal readonly record struct GameTimeSlot(WorldProgramStage Stage, int BufferRegister, int ByteOffset);

    static readonly ConditionalWeakTable<byte[], IReadOnlyList<Buffer>> reflectionCache = new();

    readonly Dictionary<int, Vector4> sceneValues = [];
    readonly Dictionary<T6CodeMatrixGroup, Matrix4x4> sceneMatrices = [];
    readonly Vector3? cameraOrigin;
    readonly bool allowEngineViewPatches;
    readonly float outdoorAwayBias;
    readonly float outdoorDownBias;

    internal T6CodeConstants(T6SceneCodeInputs? inputs = null)
    {
        inputs ??= new T6SceneCodeInputs();
        allowEngineViewPatches = inputs.AllowEngineViewPatches;
        if (!float.IsFinite(inputs.OutdoorAwayBias))
            throw new InvalidDataException("T6 OutdoorAwayBias must be finite.");
        if (!float.IsFinite(inputs.OutdoorDownBias))
            throw new InvalidDataException("T6 OutdoorDownBias must be finite.");
        outdoorAwayBias = inputs.OutdoorAwayBias;
        outdoorDownBias = inputs.OutdoorDownBias;
        cameraOrigin = inputs.CameraOrigin;
        if (cameraOrigin is { } cam)
        {
            RequireFinite(new Vector4(cam, 1f), "CameraOrigin");
            sceneValues[CodeEyeOffset] = new Vector4(cam.X, cam.Y, cam.Z, 1f);
        }
        if (inputs.CodeValues is not null)
        {
            foreach (var (code, value) in inputs.CodeValues)
            {
                if (code is < 0 or >= CodeCountFloat4)
                    throw new InvalidDataException($"Scene code constant index {code} is outside float4 range 0..210.");
                RequireFinite(value, $"scene code constant {code}");
                sceneValues[code] = value;
            }
        }
        if (inputs.Matrices is not null)
        {
            foreach (var (group, matrix) in inputs.Matrices)
            {
                if ((uint)group > (uint)T6CodeMatrixGroup.WorldOutdoorLookup)
                    throw new InvalidDataException($"Invalid code matrix group {group}.");
                RequireFinite(matrix, $"scene matrix {group}");
                sceneMatrices[group] = matrix;
            }
        }
    }

    internal bool AllowEngineViewPatches => allowEngineViewPatches;
    internal bool TryGetSceneCode(int code, out Vector4 value) => sceneValues.TryGetValue(code, out value);

    // =========================================================================
    // Retail Code Constant Encoders
    // =========================================================================

    /// <summary><c>R_SetGameTime</c> (<c>008edab0</c>): <c>(sin(frac * 2pi), cos(frac * 2pi), frac, gameTime)</c>.</summary>
    internal static Vector4 EncodeGameTime(float seconds)
    {
        if (!float.IsFinite(seconds)) throw new InvalidDataException("GameTime must be finite.");
        float frac = seconds - MathF.Floor(seconds);
        float angle = frac * TwoPi;
        return new Vector4(MathF.Sin(angle), MathF.Cos(angle), frac, seconds);
    }

    /// <summary>
    /// Writes retail 16-byte <c>code 25</c> (<c>float4(sin, cos, frac, t)</c>) into <paramref name="constantBufferBytes"/>
    /// at <paramref name="byteOffset"/> for per-frame shared <see cref="WorldConstantBuffer"/> (<c>E3</c>) updates.
    /// </summary>
    internal static void WriteGameTime(Span<byte> constantBufferBytes, int byteOffset, float seconds)
    {
        if (byteOffset < 0 || byteOffset > constantBufferBytes.Length - 16)
            throw new ArgumentOutOfRangeException(nameof(byteOffset));
        Vector4 gt = EncodeGameTime(seconds);
        BinaryPrimitives.WriteSingleLittleEndian(constantBufferBytes.Slice(byteOffset, 4), gt.X);
        BinaryPrimitives.WriteSingleLittleEndian(constantBufferBytes.Slice(byteOffset + 4, 4), gt.Y);
        BinaryPrimitives.WriteSingleLittleEndian(constantBufferBytes.Slice(byteOffset + 8, 4), gt.Z);
        BinaryPrimitives.WriteSingleLittleEndian(constantBufferBytes.Slice(byteOffset + 12, 4), gt.W);
    }

    /// <summary>
    /// Returns every <c>code 25</c> (<c>CONST_SRC_CODE_GAMETIME</c>) 16-byte slot bound by <paramref name="pass"/>.
    /// Because <see cref="WorldViewConstantSemantic.GameTime"/> only patches the 4-byte scalar <c>.w</c> (<c>t</c>) lane,
    /// callers that need live <c>.xyz</c> (<c>sin/cos/frac</c>) animation should back these buffers (typically <c>cb2</c>)
    /// with a shared <see cref="WorldConstantBuffer"/> updated per frame via <see cref="WriteGameTime"/>.
    /// </summary>
    internal static GameTimeSlot[] FindGameTimeSlots(PassInput pass)
    {
        ArgumentNullException.ThrowIfNull(pass);
        List<GameTimeSlot>? slots = null;
        for (int listIndex = 0; listIndex < 2; ++listIndex)
        {
            var args = listIndex == 0 ? pass.DynamicArguments : pass.StableArguments;
            for (int i = 0; i < args.Count; ++i)
            {
                var a = args[i];
                WorldProgramStage stage;
                if (a.Type == T6MaterialArgumentType.CodeVertexConst)
                    stage = WorldProgramStage.Vertex;
                else if (a.Type == T6MaterialArgumentType.CodePixelConst)
                    stage = WorldProgramStage.Pixel;
                else
                    continue;

                int code = (int)(a.Value & 0xffff);
                if (code >= CodeCountFloat4)
                    continue;
                int firstRow = (int)((a.Value >> 16) & 0xff);
                int rowCount = (int)((a.Value >> 24) & 0xff);
                int startCode = code + firstRow;
                if (rowCount <= 0 || CodeGameTime < startCode || CodeGameTime >= startCode + rowCount)
                    continue;
                int offset = a.Location + (CodeGameTime - startCode) * 16;
                var slot = new GameTimeSlot(stage, a.Buffer, offset);
                slots ??= [];
                if (!slots.Contains(slot))
                    slots.Add(slot);
            }
        }
        return slots is null ? [] : slots.ToArray();
    }

    /// <summary><c>R_SetupRenderScene</c> (<c>source_part106.cpp:1328-1333</c>): code 40 (<c>CONST_SRC_CODE_ZNEAR</c>).</summary>
    internal static Vector4 EncodeZNear(float zNear, float depthHackNearClip, float fovXDegrees)
    {
        if (!float.IsFinite(zNear) || !float.IsFinite(depthHackNearClip) || !float.IsFinite(fovXDegrees))
            throw new InvalidDataException("zNear inputs must be finite.");
        float tanHalfFov = MathF.Tan(fovXDegrees * 3.1415927f * 0.0027777778f);
        return new Vector4(zNear * 0.984375f, depthHackNearClip * 0.015625f, 0f, tanHalfFov);
    }

    /// <summary><c>R_SetupRenderScene</c> (<c>source_part106.cpp:1293-1296</c>): code 41 (<c>CONST_SRC_CODE_SUN_POSITION</c>).</summary>
    internal static Vector4 EncodeSunPosition(Vector3 sunDirection) =>
        RequireFinite(new Vector4(sunDirection.X, sunDirection.Y, sunDirection.Z, 1f), "sunPosition");

    /// <summary><c>R_SetupRenderScene</c> (<c>source_part106.cpp:1297-1300</c>): code 42 (<c>CONST_SRC_CODE_SUN_DIFFUSE</c>).</summary>
    internal static Vector4 EncodeSunDiffuse(Vector3 sunDiffuse) =>
        RequireFinite(new Vector4(sunDiffuse.X, sunDiffuse.Y, sunDiffuse.Z, 1f), "sunDiffuse");

    /// <summary><c>R_SetupRenderScene</c> (<c>source_part106.cpp:1286-1289</c>): code 43 (<c>CONST_SRC_CODE_LIGHTING_LOOKUP_SCALE</c>).</summary>
    internal static Vector4 EncodeLightingLookupScale(float invModelLightImageHeight)
    {
        if (!float.IsFinite(invModelLightImageHeight))
            throw new InvalidDataException("invModelLightImageHeight must be finite.");
        return new Vector4(0.0029296875f, invModelLightImageHeight * 1.5f, 0.375f, 0f);
    }

    /// <summary><c>R_SetHDRControlConstants</c> (<c>00890870</c>): code 123 (<c>CONST_SRC_CODE_HDRCONTROL_0</c>).</summary>
    internal static Vector4 EncodeHdrControl0(float exposureRemap)
    {
        if (!float.IsFinite(exposureRemap) || exposureRemap <= 0f)
            throw new InvalidDataException("exposureRemap must be finite and positive.");
        float inv = 1f / exposureRemap;
        return new Vector4(exposureRemap, 0f, inv, inv);
    }

    /// <summary><c>R_SetHDRControlConstants</c> (<c>00890870</c>): code 124 (<c>CONST_SRC_CODE_HDRCONTROL_1</c>).</summary>
    internal static Vector4 EncodeHdrControl1() => new(1f, 0f, 0f, 0f);

    /// <summary><c>R_UpdateViewport</c> (<c>008e1670</c>): code 17 (<c>CONST_SRC_CODE_RENDER_TARGET_SIZE</c>).</summary>
    internal static Vector4 EncodeRenderTargetSize(int width, int height)
    {
        if (width <= 0 || height <= 0)
            throw new InvalidDataException("Render target dimensions must be positive.");
        return new Vector4(width, height, 1f / width, 1f / height);
    }

    /// <summary><c>R_UpdateViewport</c> (<c>008e1670</c>): codes 62 and 63 (<c>CLIP_SPACE_LOOKUP_SCALE</c> / <c>OFFSET</c>).</summary>
    internal static (Vector4 Scale, Vector4 Offset) EncodeClipSpaceLookup(
        int renderTargetWidth, int renderTargetHeight, int viewportX, int viewportY, int viewportWidth, int viewportHeight)
    {
        if (renderTargetWidth <= 0 || renderTargetHeight <= 0 || viewportWidth <= 0 || viewportHeight <= 0)
            throw new InvalidDataException("Viewport and render target dimensions must be positive.");
        float invW = 1f / renderTargetWidth;
        float invH = 1f / renderTargetHeight;
        float halfW = viewportWidth * invW * 0.5f;
        float halfH = viewportHeight * invH * 0.5f;
        return (
            new Vector4(halfW, -halfH, 0f, 1f),
            new Vector4(halfW + viewportX * invW, halfH + viewportY * invH, 0f, 0f));
    }

    /// <summary>Populates codes 47..52 (<c>R_SetFrameFog</c>) into <paramref name="target"/>.</summary>
    internal static void SetFogConstants(IDictionary<int, Vector4> target, in T6ClientFog.Constants fog)
    {
        target[CodeFog] = RequireFinite(fog.FogConsts, "FogConsts");
        target[CodeFog2] = RequireFinite(fog.FogConsts2, "FogConsts2");
        target[CodeFogColor] = RequireFinite(fog.FogColor, "FogColor");
        target[CodeSunFog] = RequireFinite(fog.SunFog, "SunFog");
        target[CodeSunFogDir] = RequireFinite(fog.SunFogDirection, "SunFogDirection");
        target[CodeSunFogColor] = RequireFinite(fog.SunFogColor, "SunFogColor");
    }

    /// <summary>
    /// Writes retail <c>R_SetFrameFog</c> codes 49, 47, 48, 51, 52, 50 into <c>cb0</c> (<c>PerSceneConsts</c>)
    /// at byte offsets 416, 432, 448, 464, 480, and 496 when <paramref name="cb0Bytes"/> is at least 512 bytes.
    /// </summary>
    internal static void WriteFogConstants(Span<byte> cb0Bytes, in T6ClientFog.Constants fog)
    {
        if (cb0Bytes.Length < 512)
            return;
        WriteVec4Span(cb0Bytes, Cb0FogColorOffset, RequireFinite(fog.FogColor, "FogColor"));
        WriteVec4Span(cb0Bytes, Cb0FogConstsOffset, RequireFinite(fog.FogConsts, "FogConsts"));
        WriteVec4Span(cb0Bytes, Cb0FogConsts2Offset, RequireFinite(fog.FogConsts2, "FogConsts2"));
        WriteVec4Span(cb0Bytes, Cb0SunFogDirOffset, RequireFinite(fog.SunFogDirection, "SunFogDirection"));
        WriteVec4Span(cb0Bytes, Cb0SunFogColorOffset, RequireFinite(fog.SunFogColor, "SunFogColor"));
        WriteVec4Span(cb0Bytes, Cb0SunFogOffset, RequireFinite(fog.SunFog, "SunFog"));
    }

    /// <summary>
    /// Writes retail <c>R_SetHDRControlConstants</c> code 123 (<c>hdrControl0</c>) into <c>cb0</c> (<c>PerSceneConsts</c>)
    /// at byte offset 320 when <paramref name="cb0Bytes"/> is at least 336 bytes.
    /// </summary>
    internal static void WriteHdrControl0(Span<byte> cb0Bytes, float exposureRemap)
    {
        if (cb0Bytes.Length < 336)
            return;
        WriteVec4Span(cb0Bytes, Cb0HdrControl0Offset, EncodeHdrControl0(exposureRemap));
    }

    /// <summary>
    /// <c>R_SetWindShaderConstants</c> (<c>Engine/src/Renderer/gfx_d3d_r_wind.cpp:10-115</c>):
    /// populates code 76 (<c>windDirection.xyz, speed</c>) and codes 90..105 (<c>variantWindSpring[0..15]</c>).
    /// Guards zero-XYZ wind directions by falling back to <c>(1, 0, 0, speed)</c> so foliage vertex shaders
    /// computing <c>rsq(dot(cb0[0].xyz, cb0[0].xyz))</c> never produce <c>NaN</c> positions.
    /// </summary>
    internal static void SetWindConstants(
        IDictionary<int, Vector4> target,
        Vector4 windDirectionAndSpeed = default,
        ReadOnlySpan<Vector4> variantWindSprings = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (variantWindSprings.Length > 16)
            throw new InvalidDataException($"variantWindSprings count ({variantWindSprings.Length}) exceeds retail 16-entry table.");
        Vector4 wind = RequireFinite(windDirectionAndSpeed, "windDirection");
        Vector3 windDir = new(wind.X, wind.Y, wind.Z);
        if (windDir.LengthSquared() <= 1e-12f)
            wind = new Vector4(1f, 0f, 0f, wind.W);
        target[CodeWindDirection] = wind;
        for (int i = 0; i < 16; ++i)
        {
            Vector4 spring = i < variantWindSprings.Length ? variantWindSprings[i] : Vector4.Zero;
            target[CodeVariantWindSpring0 + i] = RequireFinite(spring, $"variantWindSpring[{i}]");
        }
    }

    /// <summary>
    /// <c>R_SetHeroLighting</c> (<c>Engine/src/CIL_library/source_part109.cpp:94-206</c>):
    /// multiplies <c>colorTempMatrix(DCONSTr_heroLightColorTemp = 6500.0f)</c> (<c>Engine/src/Core/com_math.cpp:452-490</c>,
    /// identity at reference 6500K) by <c>r_heroLightScale</c> (default <c>(1, 1, 1)</c>, <c>Engine/src/Renderer/gfx_d3d_r_dvars.cpp:3446-3461</c>)
    /// into codes 151..153 (<c>HERO_LIGHTING_R/G/B</c>), and writes <c>charPrimaryLightScale</c> (default <c>(1, 1)</c>,
    /// <c>R_SetCharacterPrimaryLightScaleInfo</c> at <c>Engine/src/Renderer/gfx_d3d_r_scene.cpp:1985-1988</c>) into code 154 (<c>LIGHT_HERO_SCALE</c>).
    /// </summary>
    internal static void SetHeroLightingConstants(
        IDictionary<int, Vector4> target,
        Vector3? heroLightScale = null,
        Vector2? charPrimaryLightScale = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        Vector3 scale = heroLightScale ?? Vector3.One;
        Vector2 charScale = charPrimaryLightScale ?? Vector2.One;
        target[CodeHeroLightingR] = RequireFinite(new Vector4(scale.X, 0f, 0f, 0f), "heroLightingR");
        target[CodeHeroLightingG] = RequireFinite(new Vector4(0f, scale.Y, 0f, 0f), "heroLightingG");
        target[CodeHeroLightingB] = RequireFinite(new Vector4(0f, 0f, scale.Z, 0f), "heroLightingB");
        target[CodeLightHeroScale] = RequireFinite(new Vector4(charScale.X, charScale.Y, 1f, 1f), "lightHeroScale");
    }

    /// <summary>
    /// <c>R_SetHDRControlConstants</c> (<c>Engine/src/Renderer/gfx_d3d_r_scene.cpp:2058-2215</c>):
    /// during 3D scene setup, codes 107..114 (<c>CONST_SRC_CODE_POSTFX_CONTROL_0..7</c>) carry the ocean/water wave constants
    /// derived from <c>r_waterWave*</c> dvars (<c>Engine/src/Renderer/gfx_d3d_r_dvars.cpp:2594-2662</c>).
    /// </summary>
    internal static void SetWaterWaveConstants(
        IDictionary<int, Vector4> target,
        float gameTimeSeconds = 0f,
        Vector4? waveAngleDegrees = null,
        Vector4? wavelength = null,
        Vector4? amplitude = null,
        Vector4? phase = null,
        Vector4? steepness = null,
        Vector4? speed = null,
        float baseHeight = 0f)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (!float.IsFinite(gameTimeSeconds) || !float.IsFinite(baseHeight))
            throw new InvalidDataException("Water wave time and baseHeight must be finite.");
        Vector4 angle = RequireFinite(waveAngleDegrees ?? Vector4.Zero, "r_waterWaveAngle");
        Vector4 wl = RequireFinite(wavelength ?? Vector4.One, "r_waterWaveWavelength");
        if (wl.X <= 0f || wl.Y <= 0f || wl.Z <= 0f || wl.W <= 0f)
            throw new InvalidDataException("r_waterWaveWavelength components must be positive.");
        Vector4 amp = RequireFinite(amplitude ?? Vector4.Zero, "r_waterWaveAmplitude");
        Vector4 ph = RequireFinite(phase ?? Vector4.Zero, "r_waterWavePhase");
        Vector4 steep = RequireFinite(steepness ?? Vector4.Zero, "r_waterWaveSteepness");
        Vector4 spd = RequireFinite(speed ?? Vector4.One, "r_waterWaveSpeed");

        Span<float> angles = [angle.X, angle.Y, angle.Z, angle.W];
        Span<float> wavelengths = [wl.X, wl.Y, wl.Z, wl.W];
        Span<float> speeds = [spd.X, spd.Y, spd.Z, spd.W];
        Span<float> phases = [ph.X, ph.Y, ph.Z, ph.W];
        Span<float> phaseOut = stackalloc float[4];

        for (int i = 0; i < 4; ++i)
        {
            float rad = angles[i] * DegToRad;
            float cosA = MathF.Cos(rad);
            float sinA = MathF.Sin(rad);
            float k = TwoPi / wavelengths[i];
            target[CodePostFxControl0 + i] = RequireFinite(new Vector4(k * cosA, k * sinA, cosA, sinA), $"waterWaveDir[{i}]");
            phaseOut[i] = MathF.Sqrt(k * GravityInchesPerSecSq) * gameTimeSeconds * speeds[i] + phases[i];
        }

        target[CodePostFxControl0 + 4] = RequireFinite(new Vector4(phaseOut[0], phaseOut[1], phaseOut[2], phaseOut[3]), "waterWavePhase");
        target[CodePostFxControl0 + 5] = amp;
        target[CodePostFxControl0 + 6] = steep;
        target[CodePostFxControl7] = new Vector4(baseHeight, baseHeight, baseHeight, baseHeight);
    }

    /// <summary>
    /// <c>R_SetStaticModelLightingConsts</c> (<c>Engine/src/Renderer/gfx_d3d_r_model_lighting.cpp:519-555</c>):
    /// encodes 1-based <c>GfxStaticModelDrawInst.lightingHandle</c> and <c>visibility</c> into code 69
    /// (<c>CONST_SRC_CODE_GRID_LIGHTING_COORDS_AND_VIS</c>) for sampling the <c>512x256x4</c> <c>$model_lighting</c> 3D texture.
    /// </summary>
    internal static Vector4 EncodeStaticModelLightingCoordsAndVis(
        ushort lightingHandle,
        byte visibility = 255,
        float invModelLightImageHeight = 1f / 256f)
    {
        if (lightingHandle == 0)
            throw new InvalidDataException("Static model lightingHandle is 1-based and must be non-zero.");
        if (!float.IsFinite(invModelLightImageHeight) || invModelLightImageHeight <= 0f)
            throw new InvalidDataException("invModelLightImageHeight must be finite and positive.");
        int hMinus1 = lightingHandle - 1;
        float x = (((hMinus1 & 0x7f) * 4) + 2f) * (1f / 512f);
        float y = ((((uint)hMinus1 >> 5) & 0x7fffffcu) + 2f) * invModelLightImageHeight;
        return new Vector4(x, y, 0.5f, visibility * InvByte255);
    }

    /// <summary>
    /// Builds authentic retail 3D world scene code constants (<c>GfxCmdBufInput.consts</c> slots with
    /// <c>MTL_UPDATE_RARELY</c> (2) or <c>MTL_UPDATE_CUSTOM</c> (3)) directly from the verified T6 C++ initializers in
    /// <c>I:\github\BlackOps2</c>, with zero synthetic test vectors:
    /// <list type="bullet">
    /// <item><c>GfxCmdBufInput</c> zero-init (<c>Game/Client/src/PC/r_init_pc/r_image_init.cpp:301</c>) +
    /// <c>R_InitCmdBufSourceState</c> (<c>Engine/src/Renderer/gfx_d3d_r_state_utils.cpp:116-128</c>): preserves
    /// <c>MTL_UPDATE_RARELY</c>/<c>MTL_UPDATE_CUSTOM</c> slots (<c>73..75</c>, <c>77</c>, <c>79</c>, <c>125..145</c> unlit dlight/shadow slots,
    /// <c>146..149</c> <c>R_SetGenericSceneVectors</c> at <c>CIL_library/source_part109.cpp:12-85</c>, and <c>169..176</c> <c>scriptVector0..7</c>
    /// which only dynamic <c>surfType</c> 6..10 entities override via <c>RB_ApplyShaderConstantSet</c> at
    /// <c>Renderer/gfx_d3d_r_shader_constant_set.cpp:283-295</c>).</item>
    /// <item><c>R_BeginView</c> (<c>Renderer/gfx_d3d_r_state_utils.cpp:96</c>): code 25 (<c>gameTime</c>).</item>
    /// <item><c>R_SetupRenderScene</c> (<c>CIL_library/source_part106.cpp:1280-1365</c>): codes 40 (<c>zNear</c>, default <c>r_znear = 4.0f</c>
    /// at <c>Renderer/gfx_d3d_r_dvars.cpp:910-921</c>), 41..42 (<c>sunPosition</c>/<c>sunDiffuse</c>), 43 (<c>lightingLookupScale</c> with
    /// <c>$model_lighting</c> height 256), 47..52 (<c>R_SetFrameFog</c>), 58 (<c>R_SetOutdoorFeatherConst</c> at
    /// <c>CIL_library/source_part109.cpp:212-234</c>, <c>r_outdoorFeather = 8.0f</c> at <c>gfx_d3d_r_dvars.cpp:3490-3503</c>),
    /// 59 (<c>R_SetSkyConstants</c> at <c>CIL_library/source_part109.cpp:1322-1400</c>), 76 &amp; 90..105 (<c>R_SetWindShaderConstants</c> at
    /// <c>Renderer/gfx_d3d_r_wind.cpp:10-115</c>), 107..114 &amp; 123..124 (<c>R_SetHDRControlConstants</c> at
    /// <c>Renderer/gfx_d3d_r_scene.cpp:1998-2215</c>), 151..154 (<c>R_SetHeroLighting</c> at <c>CIL_library/source_part109.cpp:94-206</c>),
    /// 157 (<c>adsZScale</c>), and 168 (<c>rimIntensity</c>).</item>
    /// </list>
    /// Code 17 (<c>renderTargetSize</c>) is left unset unless <paramref name="explicitRenderTargetSize"/> is provided so
    /// <see cref="T6SceneCodeInputs.AllowEngineViewPatches"/> emits <see cref="WorldProgramConstantData.RenderTargetSizeOffset"/>.
    /// </summary>
    internal static Dictionary<int, Vector4> CreateRetailWorldDefaults(
        Vector3? sunDirection = null,
        Vector3? sunDiffuse = null,
        T6ClientFog.Constants? fog = null,
        Vector3 cameraOrigin = default,
        float exposureRemap = 1f,
        float zNear = 4f,
        float depthHackNearClip = 4f,
        float fovXDegrees = 65f,
        float gameTimeSeconds = 0f,
        float invModelLightImageHeight = 1f / 256f,
        Vector4? windDirectionAndSpeed = null,
        ReadOnlySpan<Vector4> variantWindSprings = default,
        Vector3? heroLightScale = null,
        Vector2? charPrimaryLightScale = null,
        float outdoorFeather = 8f,
        float skyTransition = 0f,
        float adsZScale = 0f,
        float rimIntensity = 0f,
        Vector4? waterWaveAngleDegrees = null,
        Vector4? waterWaveWavelength = null,
        Vector4? waterWaveAmplitude = null,
        Vector4? waterWavePhase = null,
        Vector4? waterWaveSteepness = null,
        Vector4? waterWaveSpeed = null,
        float waterWaveBase = 0f,
        (int Width, int Height)? explicitRenderTargetSize = null)
    {
        var values = new Dictionary<int, Vector4>(96);

        // Zero-initialized GfxCmdBufInput slots (r_image_init.cpp:301) preserved by R_InitCmdBufSourceState
        // (gfx_d3d_r_state_utils.cpp:116-128) under MTL_UPDATE_RARELY / MTL_UPDATE_CUSTOM.
        values[CodeReflectionLightingSh0] = Vector4.Zero;
        values[CodeReflectionLightingSh1] = Vector4.Zero;
        values[CodeReflectionLightingSh2] = Vector4.Zero;
        values[CodeWaterWaveScriptShader0] = Vector4.Zero;
        values[CodeWaterWaveScriptShader1] = Vector4.Zero;
        for (int code = CodeFirstSceneLightSlot; code <= CodeLastSceneLightSlot; ++code)
            values[code] = Vector4.Zero;
        for (int code = CodeGenericSceneVector0; code <= CodeGenericSceneVector3; ++code)
            values[code] = Vector4.Zero;
        for (int code = CodeGenericParam0; code <= CodeGenericParam7; ++code)
            values[code] = Vector4.Zero;

        // R_BeginView -> R_SetGameTime (gfx_d3d_r_state_utils.cpp:96).
        values[CodeGameTime] = EncodeGameTime(gameTimeSeconds);

        // R_SetupRenderScene (CIL_library/source_part106.cpp:1285-1360).
        values[CodeZNear] = EncodeZNear(zNear, depthHackNearClip, fovXDegrees);
        values[CodeSunPosition] = EncodeSunPosition(sunDirection ?? Vector3.UnitZ);
        values[CodeSunDiffuse] = EncodeSunDiffuse(sunDiffuse ?? Vector3.One);
        values[CodeLightingLookupScale] = EncodeLightingLookupScale(invModelLightImageHeight);

        T6ClientFog.Constants resolvedFog = fog ?? T6ClientFog.BuildFrameConstants(default, cameraOrigin);
        SetFogConstants(values, resolvedFog);

        // R_SetOutdoorFeatherConst (CIL_library/source_part109.cpp:212-234, r_outdoorFeather = 8.0f).
        values[CodeOutdoorFeatherParms] = RequireFinite(new Vector4(outdoorFeather), "outdoorFeatherParms");

        // R_SetSkyConstants (CIL_library/source_part109.cpp:1322-1400, r_skyTransition = 0, r_shaderDebugA/B/C = 0).
        values[CodeSkyTransition] = RequireFinite(new Vector4(skyTransition, 0f, 0f, 0f), "skyTransition");

        // R_SetWindShaderConstants (Renderer/gfx_d3d_r_wind.cpp:10-115).
        SetWindConstants(values, windDirectionAndSpeed ?? DefaultWindDirectionAndSpeed, variantWindSprings);

        // R_SetHeroLighting (CIL_library/source_part109.cpp:94-206).
        SetHeroLightingConstants(values, heroLightScale, charPrimaryLightScale);

        // R_SetupRenderScene adsZScale & rimIntensity (CIL_library/source_part106.cpp:1304-1307, 1336-1339).
        values[CodeAdsZScale] = RequireFinite(new Vector4(adsZScale, 0f, 0f, 0f), "adsZScale");
        values[CodeRimIntensity] = RequireFinite(new Vector4(rimIntensity, 0f, 0f, 0f), "rimIntensity");

        // R_SetHDRControlConstants (Renderer/gfx_d3d_r_scene.cpp:1998-2215): hdrControl0/1 + 3D water wave constants 107..114.
        values[CodeHdrControl0] = EncodeHdrControl0(exposureRemap);
        values[CodeHdrControl1] = EncodeHdrControl1();
        SetWaterWaveConstants(
            values,
            gameTimeSeconds,
            waterWaveAngleDegrees,
            waterWaveWavelength,
            waterWaveAmplitude,
            waterWavePhase,
            waterWaveSteepness,
            waterWaveSpeed,
            waterWaveBase);

        // R_UpdateViewport (008e1670) full-viewport clip-space UV lookup and framebuffer read rect defaults.
        values[CodeClipSpaceLookupScale] = new Vector4(0.5f, -0.5f, 0f, 1f);
        values[CodeClipSpaceLookupOffset] = new Vector4(0.5f, 0.5f, 0f, 0f);
        values[CodeFramebufferRead] = new Vector4(0f, 0f, 1f, 1f);

        if (explicitRenderTargetSize is { } rt)
        {
            values[CodeRenderTargetSize] = EncodeRenderTargetSize(rt.Width, rt.Height);
            var (clipScale, clipOffset) = EncodeClipSpaceLookup(rt.Width, rt.Height, 0, 0, rt.Width, rt.Height);
            values[CodeClipSpaceLookupScale] = clipScale;
            values[CodeClipSpaceLookupOffset] = clipOffset;
        }

        return values;
    }

    /// <summary>
    /// Creates per-draw inputs for a world BSP surface (<c>R_Set3D</c> identity world matrix in
    /// <c>Engine/src/Renderer/gfx_d3d_r_state.cpp</c> and per-surface <c>R_SetReflectionProbe</c> SH).
    /// </summary>
    internal static T6ObjectCodeInputs CreateRetailWorldObjectInputs(
        Matrix4x4? worldMatrix = null,
        T6ShLightingInput? reflectionProbeSh = null) => new()
    {
        WorldMatrix = worldMatrix ?? Matrix4x4.Identity,
        ReflectionProbeSh = reflectionProbeSh,
    };

    /// <summary>
    /// Creates per-placement inputs for a static model (<c>R_DrawStaticModelLitNoPrepass</c> /
    /// <c>R_DrawStaticModelLitLightmapVCNoPrepass</c> in <c>Engine/src/CIL_library/source_part105.cpp:1517-1567,1694-1750</c>
    /// and <c>R_SetStaticModelLightingConsts</c> in <c>Engine/src/Renderer/gfx_d3d_r_model_lighting.cpp:519-555</c>).
    /// </summary>
    internal static T6ObjectCodeInputs CreateRetailStaticModelObjectInputs(
        Matrix4x4? worldMatrix = null,
        ushort lightingHandle = 1,
        byte visibility = 255,
        T6ShLightingInput lightingSh = default,
        T6ShLightingInput? reflectionProbeSh = null,
        float invModelLightImageHeight = 1f / 256f) => new()
    {
        WorldMatrix = worldMatrix ?? Matrix4x4.Identity,
        GridLighting = new T6GridLightingInput(
            EncodeStaticModelLightingCoordsAndVis(lightingHandle, visibility, invModelLightImageHeight),
            lightingSh.Sh0,
            lightingSh.Sh1,
            lightingSh.Sh2),
        ReflectionProbeSh = reflectionProbeSh,
    };

    /// <summary><c>R_Set3D</c> / <c>R_ChangeObjectPlacement_Core</c>: translates row 3 of a world matrix by <c>-eyeOffset</c>.</summary>
    internal static Matrix4x4 ApplyEyeOffsetToWorldMatrix(Matrix4x4 worldMatrix, Vector3 eyeOffset)
    {
        worldMatrix.M41 -= eyeOffset.X;
        worldMatrix.M42 -= eyeOffset.Y;
        worldMatrix.M43 -= eyeOffset.Z;
        return worldMatrix;
    }

    /// <summary><c>R_DeriveViewMatrix</c> / <c>R_DeriveViewProjectionMatrix</c> / <c>R_DeriveShadowLookupMatrix</c>: replaces row 3 with <c>eyeOffset * matrix</c>.</summary>
    internal static Matrix4x4 ApplyEyeOffsetToRow3(Matrix4x4 matrix, Vector4 eyeOffset)
    {
        float x = eyeOffset.X, y = eyeOffset.Y, z = eyeOffset.Z, w = eyeOffset.W;
        matrix.M41 = w * matrix.M41 + z * matrix.M31 + x * matrix.M11 + y * matrix.M21;
        matrix.M42 = w * matrix.M42 + z * matrix.M32 + x * matrix.M12 + y * matrix.M22;
        matrix.M43 = w * matrix.M43 + z * matrix.M33 + x * matrix.M13 + y * matrix.M23;
        matrix.M44 = w * matrix.M44 + z * matrix.M34 + x * matrix.M14 + y * matrix.M24;
        return matrix;
    }

    /// <summary><c>R_DeriveProjectionMatrix</c> (<c>008e0320</c>): normalizes homogeneous <c>m[2][3]</c> (<c>M34</c>) to 1 when non-zero.</summary>
    internal static Matrix4x4 NormalizeProjectionMatrix(Matrix4x4 projection)
    {
        float w = projection.M34;
        if (w != 0f && w != 1f)
        {
            float inv = 1f / w;
            projection.M11 *= inv; projection.M12 *= inv; projection.M13 *= inv; projection.M14 *= inv;
            projection.M21 *= inv; projection.M22 *= inv; projection.M23 *= inv; projection.M24 *= inv;
            projection.M31 *= inv; projection.M32 *= inv; projection.M33 *= inv; projection.M34 *= inv;
            projection.M41 *= inv; projection.M42 *= inv; projection.M43 *= inv; projection.M44 *= inv;
        }
        return projection;
    }

    // =========================================================================
    // Bounded DXBC RDEF Reflection
    // =========================================================================

    internal static IReadOnlyList<Buffer> Reflect(ReadOnlyMemory<byte> program)
    {
        if (MemoryMarshal.TryGetArray(program, out ArraySegment<byte> segment) &&
            segment.Array is { } backing && segment.Offset == 0 && segment.Count == backing.Length)
        {
            return reflectionCache.TryGetValue(backing, out var cached)
                ? cached
                : reflectionCache.GetValue(backing, static arr => ParseReflection(arr));
        }
        return ParseReflection(program.Span);
    }

    static uint ReadSpanU32(ReadOnlySpan<byte> span, int offset, string errorMessage) =>
        offset >= 0 && offset <= span.Length - 4
            ? BinaryPrimitives.ReadUInt32LittleEndian(span.Slice(offset, 4))
            : throw new InvalidDataException(errorMessage);

    static string ReadRdefName(ReadOnlySpan<byte> rdef, uint offset)
    {
        int first = checked((int)offset);
        if (first < 0 || first >= rdef.Length)
            throw new InvalidDataException("T6 RDEF string offset out of bounds.");
        int maxLen = Math.Min(512, rdef.Length - first);
        int nul = rdef.Slice(first, maxLen).IndexOf((byte)0);
        if (nul < 0)
            throw new InvalidDataException("T6 RDEF string is not null-terminated within 512 bytes.");
        return Encoding.UTF8.GetString(rdef.Slice(first, nul));
    }

    static IReadOnlyList<Buffer> ParseReflection(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length > 2 * 1024 * 1024)
            throw new InvalidDataException("T6 shader bytecode exceeds 2 MiB reflection budget.");
        if (bytes.Length < 32 || !bytes[..4].SequenceEqual("DXBC"u8) ||
            ReadSpanU32(bytes, 24, "Truncated T6 DXBC container.") != bytes.Length ||
            ReadSpanU32(bytes, 28, "Truncated T6 DXBC container.") > 64)
            throw new InvalidDataException("T6 shader requires a valid bounded DXBC container.");
        int start = -1, length = 0;
        uint chunkCount = ReadSpanU32(bytes, 28, "Truncated T6 DXBC container.");
        for (int i = 0; i < chunkCount; ++i)
        {
            int chunk = checked((int)ReadSpanU32(bytes, 32 + i * 4, "Truncated T6 DXBC chunk table."));
            if (chunk < 0 || chunk > bytes.Length - 8)
                throw new InvalidDataException("T6 DXBC chunk header outside container.");
            int size = checked((int)ReadSpanU32(bytes, chunk + 4, "Truncated T6 DXBC chunk header."));
            if (size < 0 || size > bytes.Length - chunk - 8)
                throw new InvalidDataException("T6 DXBC chunk payload exceeds container.");
            if (bytes.Slice(chunk, 4).SequenceEqual("RDEF"u8))
            {
                start = chunk + 8;
                length = size;
            }
        }
        if (start < 0 || length < 28)
            throw new InvalidDataException("T6 DXBC program lacks a valid RDEF chunk.");
        ReadOnlySpan<byte> rdef = bytes.Slice(start, length);

        uint target = ReadSpanU32(rdef, 16, "T6 RDEF offset out of bounds.");
        int version = (int)(target & 0xffff);
        int major = (version >> 8) & 0xff;
        int stride = major >= 5 ? 40 : 24;
        uint cbCount = ReadSpanU32(rdef, 0, "T6 RDEF offset out of bounds.");
        uint cbTable = ReadSpanU32(rdef, 4, "T6 RDEF offset out of bounds.");
        uint bindCount = ReadSpanU32(rdef, 8, "T6 RDEF offset out of bounds.");
        uint bindTable = ReadSpanU32(rdef, 12, "T6 RDEF offset out of bounds.");
        if (major is not (4 or 5) || version > 0x0500 || cbCount > 4 || bindCount > 128)
            throw new InvalidDataException($"Unsupported T6 RDEF schema (version=0x{version:x4}, cb={cbCount}, binds={bindCount}).");

        var resourceBindings = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < bindCount; ++i)
        {
            int binding = checked((int)bindTable + i * 32);
            if (ReadSpanU32(rdef, binding + 4, "T6 RDEF binding out of bounds.") == 0 &&
                ReadSpanU32(rdef, binding + 24, "T6 RDEF binding out of bounds.") == 1)
            {
                string bindName = ReadRdefName(rdef, ReadSpanU32(rdef, binding, "T6 RDEF binding out of bounds."));
                int bindPoint = checked((int)ReadSpanU32(rdef, binding + 20, "T6 RDEF binding out of bounds."));
                if (!resourceBindings.TryAdd(bindName, bindPoint))
                    throw new InvalidDataException($"Duplicate T6 RDEF cbuffer resource binding '{bindName}'.");
            }
        }

        var result = new List<Buffer>((int)cbCount);
        for (int i = 0; i < cbCount; ++i)
        {
            int cb = checked((int)cbTable + i * 24);
            if (!resourceBindings.TryGetValue(ReadRdefName(rdef, ReadSpanU32(rdef, cb, "T6 RDEF cbuffer out of bounds.")), out int register))
                continue;
            if ((uint)register >= (uint)T6ShaderTables.ConstantBufferSizes.Length)
                throw new InvalidDataException($"T6 constant buffer register b{register} exceeds retail b0..b3 slots.");
            int fullSize = T6ShaderTables.ConstantBufferSizes[register];
            uint varCount = ReadSpanU32(rdef, cb + 4, "T6 RDEF cbuffer out of bounds.");
            uint varTable = ReadSpanU32(rdef, cb + 8, "T6 RDEF cbuffer out of bounds.");
            uint declaredSize = ReadSpanU32(rdef, cb + 12, "T6 RDEF cbuffer out of bounds.");
            if (varCount > 256 || declaredSize > fullSize)
                throw new InvalidDataException($"T6 constant buffer b{register} (vars={varCount}, size={declaredSize}) exceeds retail size {fullSize}.");
            var fields = new List<Field>();
            for (int v = 0; v < varCount; ++v)
            {
                int variable = checked((int)varTable + v * stride);
                if ((ReadSpanU32(rdef, variable + 12, "T6 RDEF variable out of bounds.") & 2u) == 0) // D3D_SVF_USED
                    continue;
                int offset = checked((int)ReadSpanU32(rdef, variable + 4, "T6 RDEF variable out of bounds."));
                int size = checked((int)ReadSpanU32(rdef, variable + 8, "T6 RDEF variable out of bounds."));
                if (offset < 0 || size < 1 || offset > fullSize - size)
                    throw new InvalidDataException($"T6 used field in b{register} at {offset}+{size} exceeds buffer size {fullSize}.");
                fields.Add(new Field(ReadRdefName(rdef, ReadSpanU32(rdef, variable, "T6 RDEF variable out of bounds.")), offset, size));
            }
            result.Add(new Buffer(register, fullSize, fields.AsReadOnly()));
        }
        return result.AsReadOnly();
    }

    // =========================================================================
    // Code Constant & Code Matrix Resolution
    // =========================================================================

    internal bool TryGetCodeValue(int code, in T6ObjectCodeInputs objectInputs, out Vector4 value)
    {
        if (objectInputs.CodeOverrides is { } overrides && overrides.TryGetValue(code, out value))
        {
            RequireFinite(value, $"object code override {code}");
            return true;
        }
        switch (code)
        {
            case CodeGameTime when objectInputs.GameTimeSeconds is { } t:
                value = EncodeGameTime(t);
                return true;
            case CodeGridLightingCoordsAndVis when objectInputs.GridLighting is { } g0:
                value = RequireFinite(g0.CoordsAndVis, "GridLighting.CoordsAndVis");
                return true;
            case CodeGridLightingSh0 when objectInputs.GridLighting is { } g1:
                value = RequireFinite(g1.Sh0, "GridLighting.Sh0");
                return true;
            case CodeGridLightingSh1 when objectInputs.GridLighting is { } g2:
                value = RequireFinite(g2.Sh1, "GridLighting.Sh1");
                return true;
            case CodeGridLightingSh2 when objectInputs.GridLighting is { } g3:
                value = RequireFinite(g3.Sh2, "GridLighting.Sh2");
                return true;
            case CodeReflectionLightingSh0 when objectInputs.ReflectionSh is { } r0:
                value = RequireFinite(r0.Sh0, "ReflectionSh.Sh0");
                return true;
            case CodeReflectionLightingSh1 when objectInputs.ReflectionSh is { } r1:
                value = RequireFinite(r1.Sh1, "ReflectionSh.Sh1");
                return true;
            case CodeReflectionLightingSh2 when objectInputs.ReflectionSh is { } r2:
                value = RequireFinite(r2.Sh2, "ReflectionSh.Sh2");
                return true;
            default:
                return sceneValues.TryGetValue(code, out value);
        }
    }

    /// <summary>
    /// <c>R_GetCodeMatrix</c> (<c>008e0a20</c>) + <c>R_DeriveCodeMatrix</c> (<c>008e0980</c>, <c>Engine/src/CIL_library/source_part105.cpp:399</c>):
    /// resolves code 211..242 into its 4x4 row-vector matrix (<c>+0</c> base, <c>+1</c> inverse, <c>+2</c> transpose, <c>+3</c> inverse-transpose).
    /// </summary>
    internal bool TryGetCodeMatrix(int code, in T6ObjectCodeInputs objectInputs, out Matrix4x4 matrix)
    {
        if (code is < CodeWorldMatrix or > CodeInverseTransposeWorldOutdoorLookupMatrix)
        {
            matrix = default;
            return false;
        }
        int offset = code - CodeWorldMatrix;
        var group = (T6CodeMatrixGroup)(offset >> 2);
        var variant = (T6CodeMatrixVariant)(offset & 3);
        if (!TryResolveBaseMatrix(group, objectInputs, out Matrix4x4 baseMatrix))
        {
            matrix = default;
            return false;
        }
        switch (variant)
        {
            case T6CodeMatrixVariant.Base:
                matrix = baseMatrix;
                return true;
            case T6CodeMatrixVariant.Inverse:
                if (!Matrix4x4.Invert(baseMatrix, out matrix))
                    throw new InvalidDataException($"T6 code matrix {code} ({group}) is singular and cannot be inverted.");
                RequireFinite(matrix, $"inverted matrix {code}");
                return true;
            case T6CodeMatrixVariant.Transpose:
                matrix = Matrix4x4.Transpose(baseMatrix);
                return true;
            case T6CodeMatrixVariant.InverseTranspose:
                // Retail R_GetCodeMatrix (gfx_d3d_r_state.cpp:216-227) computes Inverse(Transpose(M)) or Transpose(Inverse(M)).
                if (!Matrix4x4.Invert(baseMatrix, out Matrix4x4 inv))
                    throw new InvalidDataException($"T6 code matrix {code} ({group}) is singular and cannot be inverted.");
                matrix = Matrix4x4.Transpose(inv);
                RequireFinite(matrix, $"inverse-transpose matrix {code}");
                return true;
            default:
                matrix = default;
                return false;
        }
    }

    bool TryResolveBaseMatrix(T6CodeMatrixGroup group, in T6ObjectCodeInputs objectInputs, out Matrix4x4 matrix)
    {
        Vector4? eye = cameraOrigin is { } cam ? new Vector4(cam.X, cam.Y, cam.Z, 1f) : null;
        switch (group)
        {
            case T6CodeMatrixGroup.World:
                if (!TryGetRawWorldMatrix(objectInputs, out Matrix4x4 rawWorld))
                {
                    matrix = default;
                    return false;
                }
                matrix = eye is { } eWorld ? ApplyEyeOffsetToWorldMatrix(rawWorld, new Vector3(eWorld.X, eWorld.Y, eWorld.Z)) : rawWorld;
                return true;

            case T6CodeMatrixGroup.View:
                if (!sceneMatrices.TryGetValue(T6CodeMatrixGroup.View, out Matrix4x4 rawView))
                {
                    matrix = default;
                    return false;
                }
                matrix = eye is { } eView ? ApplyEyeOffsetToRow3(rawView, eView) : rawView;
                return true;

            case T6CodeMatrixGroup.Projection:
                if (!sceneMatrices.TryGetValue(T6CodeMatrixGroup.Projection, out Matrix4x4 rawProj))
                {
                    matrix = default;
                    return false;
                }
                matrix = NormalizeProjectionMatrix(rawProj);
                return true;

            case T6CodeMatrixGroup.ViewProjection:
                if (!TryGetRawViewProjectionMatrix(out Matrix4x4 rawVp))
                {
                    matrix = default;
                    return false;
                }
                matrix = eye is { } eVp ? ApplyEyeOffsetToRow3(rawVp, eVp) : rawVp;
                return true;

            case T6CodeMatrixGroup.WorldView:
                if (sceneMatrices.TryGetValue(T6CodeMatrixGroup.WorldView, out Matrix4x4 explicitWv) && objectInputs.WorldMatrix is null)
                {
                    matrix = explicitWv;
                    return true;
                }
                // R_DeriveWorldViewMatrix (008e0290): (cameraRelativeWorld + eyeOffset.xyz) * viewParms.viewMatrix == rawWorld * rawView.
                if (!TryGetRawWorldMatrix(objectInputs, out Matrix4x4 wvWorld) ||
                    !sceneMatrices.TryGetValue(T6CodeMatrixGroup.View, out Matrix4x4 wvView))
                {
                    matrix = default;
                    return false;
                }
                matrix = wvWorld * wvView;
                RequireFinite(matrix, "derived WorldView");
                return true;

            case T6CodeMatrixGroup.WorldViewProjection:
                if (sceneMatrices.TryGetValue(T6CodeMatrixGroup.WorldViewProjection, out Matrix4x4 explicitWvp) && objectInputs.WorldMatrix is null)
                {
                    matrix = explicitWvp;
                    return true;
                }
                // R_DeriveWorldViewProjectionMatrix (008e05d0): (cameraRelativeWorld + eyeOffset.xyz) * viewParms.viewProjectionMatrix.
                if (!TryGetRawWorldMatrix(objectInputs, out Matrix4x4 wvpWorld) ||
                    !TryGetRawViewProjectionMatrix(out Matrix4x4 wvpVp))
                {
                    matrix = default;
                    return false;
                }
                matrix = wvpWorld * wvpVp;
                RequireFinite(matrix, "derived WorldViewProjection");
                return true;

            case T6CodeMatrixGroup.ShadowLookup:
                if (!sceneMatrices.TryGetValue(T6CodeMatrixGroup.ShadowLookup, out Matrix4x4 rawShadow))
                {
                    matrix = default;
                    return false;
                }
                matrix = eye is { } eShadow ? ApplyEyeOffsetToRow3(rawShadow, eShadow) : rawShadow;
                return true;

            case T6CodeMatrixGroup.WorldOutdoorLookup:
            {
                if (!sceneMatrices.TryGetValue(T6CodeMatrixGroup.WorldOutdoorLookup, out Matrix4x4 rawOutdoor))
                {
                    matrix = default;
                    return false;
                }
                // R_GenerateWorldOutdoorLookupMatrix (008e0710, Engine/src/CIL_library/source_part106.cpp:1824):
                // (cameraRelativeWorld + eyeOffset.xyz) * g_drawConsts.outdoorLookupMatrix == rawWorld * rawOutdoor,
                // then shifts row 3 by Transform((-r_outdoorAwayBias * invView.Row2 + (0, 0, r_outdoorDownBias, 0)), rawOutdoor).
                Matrix4x4 woWorld;
                if (objectInputs.WorldMatrix is { } objWorld)
                {
                    RequireFinite(objWorld, "ObjectInputs.WorldMatrix");
                    woWorld = objWorld;
                }
                else if (!sceneMatrices.TryGetValue(T6CodeMatrixGroup.World, out woWorld))
                {
                    woWorld = Matrix4x4.Identity;
                }
                matrix = woWorld * rawOutdoor;
                if (outdoorAwayBias != 0f || outdoorDownBias != 0f)
                {
                    Vector4 biasWorld;
                    if (outdoorAwayBias != 0f)
                    {
                        if (!TryGetCodeMatrix(CodeInverseViewMatrix, objectInputs, out Matrix4x4 invView))
                        {
                            matrix = default;
                            return false;
                        }
                        biasWorld = new Vector4(
                            -outdoorAwayBias * invView.M31,
                            -outdoorAwayBias * invView.M32,
                            -outdoorAwayBias * invView.M33 + outdoorDownBias,
                            -outdoorAwayBias * invView.M34);
                    }
                    else
                    {
                        biasWorld = new Vector4(0f, 0f, outdoorDownBias, 0f);
                    }
                    Vector4 biasOutdoor = Vector4.Transform(biasWorld, rawOutdoor);
                    matrix.M41 += biasOutdoor.X;
                    matrix.M42 += biasOutdoor.Y;
                    matrix.M43 += biasOutdoor.Z;
                    matrix.M44 += biasOutdoor.W;
                }
                RequireFinite(matrix, "derived WorldOutdoorLookup");
                return true;
            }

            default:
                matrix = default;
                return false;
        }
    }

    bool TryGetRawWorldMatrix(in T6ObjectCodeInputs objectInputs, out Matrix4x4 worldMatrix)
    {
        if (objectInputs.WorldMatrix is { } objWorld)
        {
            RequireFinite(objWorld, "ObjectInputs.WorldMatrix");
            worldMatrix = objWorld;
            return true;
        }
        return sceneMatrices.TryGetValue(T6CodeMatrixGroup.World, out worldMatrix);
    }

    bool TryGetRawViewProjectionMatrix(out Matrix4x4 viewProjection)
    {
        if (sceneMatrices.TryGetValue(T6CodeMatrixGroup.ViewProjection, out viewProjection))
            return true;
        if (sceneMatrices.TryGetValue(T6CodeMatrixGroup.View, out Matrix4x4 view) &&
            sceneMatrices.TryGetValue(T6CodeMatrixGroup.Projection, out Matrix4x4 proj))
        {
            viewProjection = view * NormalizeProjectionMatrix(proj);
            RequireFinite(viewProjection, "derived ViewProjection");
            return true;
        }
        viewProjection = default;
        return false;
    }

    // =========================================================================
    // Pass Constant Buffer Capture
    // =========================================================================

    /// <summary>Packs all reflected VS and PS constant buffers for a live <see cref="T6UiMaterial"/> technique pass.</summary>
    internal (WorldProgramConstantLayout[] Layout, WorldProgramConstantData[] Data) Capture(
        T6UiMaterial material, int techniqueType, int passIndex, in T6ObjectCodeInputs objectInputs = default)
    {
        ArgumentNullException.ThrowIfNull(material);
        var technique = material.Technique(techniqueType)
            ?? throw new InvalidDataException($"Material '{material.Name}' lacks technique {techniqueType}.");
        if ((uint)passIndex >= (uint)technique.Passes.Count)
            throw new ArgumentOutOfRangeException(nameof(passIndex));
        var pass = technique.Passes[passIndex];
        byte[] vs = material.VertexShaderProgram(techniqueType, passIndex)
            ?? throw new InvalidDataException($"Material '{material.Name}' technique {techniqueType} pass {passIndex} lacks a vertex shader.");
        byte[] ps = material.PixelShaderProgram(techniqueType, passIndex)
            ?? throw new InvalidDataException($"Material '{material.Name}' technique {techniqueType} pass {passIndex} lacks a pixel shader.");
        return Capture(new PassInput(vs, ps, pass.CustomSamplerFlags, pass.DynamicArguments, pass.StableArguments), objectInputs);
    }

    /// <summary>Packs all reflected VS and PS constant buffers for a <see cref="PassInput"/>.</summary>
    internal (WorldProgramConstantLayout[] Layout, WorldProgramConstantData[] Data) Capture(
        PassInput pass, in T6ObjectCodeInputs objectInputs = default)
    {
        ArgumentNullException.ThrowIfNull(pass);
        var vsBuffers = Reflect(pass.VertexBytecode);
        var psBuffers = Reflect(pass.PixelBytecode);
        int totalBuffers = vsBuffers.Count + psBuffers.Count;
        var layouts = new List<WorldProgramConstantLayout>(totalBuffers);
        var data = new List<WorldProgramConstantData>(totalBuffers);
        Span<bool> definedScratch = stackalloc bool[2448]; // max(T6ShaderTables.ConstantBufferSizes) == 2448
        Span<float> matrixRows = stackalloc float[16];

        for (int stageIndex = 0; stageIndex < 2; ++stageIndex)
        {
            var stage = stageIndex == 0 ? WorldProgramStage.Vertex : WorldProgramStage.Pixel;
            var buffers = stageIndex == 0 ? vsBuffers : psBuffers;

            for (int b = 0; b < buffers.Count; ++b)
            {
                var cb = buffers[b];
                byte[] bytes = new byte[cb.Size];
                Span<bool> defined = definedScratch[..cb.Size];
                defined.Clear();
                int vpOffset = -1;
                bool vpTranspose = false;
                int rtSizeOffset = -1;
                List<WorldViewConstantPatch>? viewPatches = null;

                // 1. R_SetCustomCodeConstants (008afc60): retail writes BOTH g_customVertexCodeConstMapping and
                // g_customPixelCodeConstMapping into shared prim.constants[0..3] (dx.constBuffer[0..3]), so e.g. b3+0x80..0xb0
                // receives codes 73..75 across both stages even when customSamplerFlags == 0.
                for (int tableIdx = 0; tableIdx < 2; ++tableIdx)
                {
                    var customMappings = tableIdx == 0
                        ? T6ShaderTables.CustomVertexCodeConstMapping
                        : T6ShaderTables.CustomPixelCodeConstMapping;
                    for (int m = 0; m < customMappings.Length; ++m)
                    {
                        var map = customMappings[m];
                        if (map.Buffer != cb.Register)
                            continue;
                        int byteCount = map.RowCount * 16;
                        if (map.RowCount == 0 || map.DestOffset > cb.Size - byteCount)
                            throw new InvalidDataException($"Custom code mapping for b{map.Buffer}+{map.DestOffset} exceeds buffer.");
                        bool allPresent = true;
                        for (int r = 0; r < map.RowCount; ++r)
                        {
                            if (!TryGetCodeValue(map.CodeIndex + map.FirstRow + r, objectInputs, out _))
                            {
                                allPresent = false;
                                break;
                            }
                        }
                        if (!allPresent)
                            continue;
                        for (int r = 0; r < map.RowCount; ++r)
                        {
                            int code = map.CodeIndex + map.FirstRow + r;
                            int destOffset = map.DestOffset + r * 16;
                            TryGetCodeValue(code, objectInputs, out Vector4 v);
                            WriteVec4(bytes, defined, destOffset, v);
                            if (allowEngineViewPatches && cameraOrigin is not null &&
                                code == CodeEyeOffset && (destOffset & 15) == 0 &&
                                !(objectInputs.CodeOverrides?.ContainsKey(CodeEyeOffset) ?? false) &&
                                BufferUsesRange(cb.Used, destOffset, 16))
                            {
                                AddViewPatch(ref viewPatches, new WorldViewConstantPatch(
                                    destOffset,
                                    WorldViewConstantSemantic.ViewOrigin));
                            }
                        }
                    }
                }

                // 2. R_SetReflectionProbe (008e0b70): when (customSamplerFlags & 1) != 0, cb3 + 0x80 receives 0x30 bytes of probe SH.
                // In retail, prim.constants[3] is shared between VS and PS, so either an explicit ReflectionProbeSh or the model's
                // ReflectionSh (codes 73..75) populates cb3 + 0x80 when customSamplerFlags bit 0 is set.
                if (cb.Register == ReflectionProbeShBuffer && (pass.CustomSamplerFlags & 1) != 0)
                {
                    if (objectInputs.ReflectionProbeSh is { } probeSh)
                    {
                        WriteVec4(bytes, defined, ReflectionProbeShByteOffset, RequireFinite(probeSh.Sh0, "ReflectionProbeSh.Sh0"));
                        WriteVec4(bytes, defined, ReflectionProbeShByteOffset + 16, RequireFinite(probeSh.Sh1, "ReflectionProbeSh.Sh1"));
                        WriteVec4(bytes, defined, ReflectionProbeShByteOffset + 32, RequireFinite(probeSh.Sh2, "ReflectionProbeSh.Sh2"));
                    }
                    else if (TryGetCodeValue(CodeReflectionLightingSh0, objectInputs, out Vector4 sh0) &&
                             TryGetCodeValue(CodeReflectionLightingSh1, objectInputs, out Vector4 sh1) &&
                             TryGetCodeValue(CodeReflectionLightingSh2, objectInputs, out Vector4 sh2))
                    {
                        WriteVec4(bytes, defined, ReflectionProbeShByteOffset, sh0);
                        WriteVec4(bytes, defined, ReflectionProbeShByteOffset + 16, sh1);
                        WriteVec4(bytes, defined, ReflectionProbeShByteOffset + 32, sh2);
                    }
                }

                // 3. Pass MaterialShaderArguments in retail order: perPrim + perObj (DynamicArguments), then StableArguments.
                for (int listIndex = 0; listIndex < 2; ++listIndex)
                {
                    var args = listIndex == 0 ? pass.DynamicArguments : pass.StableArguments;
                    for (int i = 0; i < args.Count; ++i)
                    {
                        var a = args[i];
                        if (a.Buffer != cb.Register || !ArgumentBelongsToStage(a.Type, stage))
                            continue;
                        if (a.Size == 0 || (a.Size & 3) != 0 || (a.Location & 3) != 0 || a.Location > cb.Size - a.Size)
                            throw new InvalidDataException(
                                $"T6 argument {a.Type} at b{a.Buffer}+{a.Location} (size {a.Size}) is misaligned or exceeds buffer size {cb.Size}.");

                        switch (a.Type)
                        {
                            case T6MaterialArgumentType.MaterialVertexConst:
                            case T6MaterialArgumentType.MaterialPixelConst:
                            {
                                if (a.Size > 16 || a.Constant is not { } c)
                                    throw new InvalidDataException($"T6 material constant argument at b{a.Buffer}+{a.Location} lacks resolved constant data.");
                                Span<float> src = [c.X, c.Y, c.Z, c.W];
                                WriteFloats(bytes, defined, a.Location, src[..(a.Size >> 2)], $"material constant '{c.Name}'");
                                break;
                            }

                            case T6MaterialArgumentType.LiteralVertexConst:
                            case T6MaterialArgumentType.LiteralPixelConst:
                            {
                                int floatCount = a.Size >> 2;
                                if (a.Size > 16 || a.Literal is not { } lit || lit.Length < floatCount)
                                    throw new InvalidDataException($"T6 literal constant argument at b{a.Buffer}+{a.Location} lacks {floatCount} literal floats.");
                                WriteFloats(bytes, defined, a.Location, lit.AsSpan(0, floatCount), "literal constant");
                                break;
                            }

                            case T6MaterialArgumentType.CodeVertexConst:
                            case T6MaterialArgumentType.CodePixelConst:
                            {
                                int code = (int)(a.Value & 0xffff);
                                int firstRow = (int)((a.Value >> 16) & 0xff);
                                int rowCount = (int)((a.Value >> 24) & 0xff);
                                if (rowCount <= 0 || a.Size != rowCount * 16)
                                    throw new InvalidDataException(
                                        $"T6 code constant {code} (firstRow={firstRow}, rowCount={rowCount}) does not match byte size {a.Size}.");

                                if (code < CodeCountFloat4)
                                {
                                    if (code == CodeRenderTargetSize && firstRow == 0 && rowCount == 1 &&
                                        !TryGetCodeValue(CodeRenderTargetSize, objectInputs, out _))
                                    {
                                        if (!allowEngineViewPatches)
                                            throw new InvalidDataException("Missing T6 code constant 17 (renderTargetSize) with engine view patches disabled.");
                                        if (rtSizeOffset >= 0 && rtSizeOffset != a.Location)
                                            throw new InvalidDataException(
                                                $"Conflicting RenderTargetSize patch offsets ({rtSizeOffset} vs {a.Location}) in {stage} b{cb.Register}.");
                                        rtSizeOffset = a.Location;
                                        defined.Slice(a.Location, 16).Fill(true);
                                        break;
                                    }
                                    if (code + firstRow + rowCount > CodeCountFloat4)
                                        throw new InvalidDataException(
                                            $"T6 multi-row code constant {code} (firstRow={firstRow}, rowCount={rowCount}) overruns float4 table (211).");
                                    for (int r = 0; r < rowCount; ++r)
                                    {
                                        int slot = code + firstRow + r;
                                        if (!TryGetCodeValue(slot, objectInputs, out Vector4 v))
                                            throw new InvalidDataException(
                                                $"Missing T6 code constant {slot} (requested by {stage} b{cb.Register}+{a.Location}: code={code}, first={firstRow}, rows={rowCount}).");
                                        int rowOffset = a.Location + r * 16;
                                        WriteVec4(bytes, defined, rowOffset, v);
                                        // Retail code 25 packs float4(sin(2pi*frac), cos(2pi*frac), frac, timeSeconds).
                                        // WorldViewConstantSemantic.GameTime is a 4-byte scalar float, so only the .w lane (+12)
                                        // is render-thread patched; .xyz require per-frame shared WorldConstantBuffer.Update (E3)
                                        // via FindGameTimeSlots / WriteGameTime.
                                        if (allowEngineViewPatches && slot == CodeGameTime &&
                                            objectInputs.GameTimeSeconds is null &&
                                            !(objectInputs.CodeOverrides?.ContainsKey(CodeGameTime) ?? false))
                                        {
                                            AddViewPatch(ref viewPatches, new WorldViewConstantPatch(
                                                rowOffset + 12,
                                                WorldViewConstantSemantic.GameTime));
                                        }
                                        if (allowEngineViewPatches && cameraOrigin is not null &&
                                            slot == CodeEyeOffset && (rowOffset & 15) == 0 &&
                                            !(objectInputs.CodeOverrides?.ContainsKey(CodeEyeOffset) ?? false))
                                        {
                                            AddViewPatch(ref viewPatches, new WorldViewConstantPatch(
                                                rowOffset,
                                                WorldViewConstantSemantic.ViewOrigin));
                                        }
                                    }
                                }
                                else if (code <= CodeInverseTransposeWorldOutdoorLookupMatrix)
                                {
                                    if (firstRow + rowCount > 4)
                                        throw new InvalidDataException(
                                            $"T6 code matrix {code} slice (firstRow={firstRow}, rowCount={rowCount}) exceeds 4 matrix rows.");
                                    if (allowEngineViewPatches && stage == WorldProgramStage.Vertex &&
                                        code is CodeViewProjectionMatrix or CodeTransposeViewProjectionMatrix &&
                                        firstRow == 0 && rowCount == 4 &&
                                        !sceneMatrices.ContainsKey(T6CodeMatrixGroup.ViewProjection))
                                    {
                                        bool transpose = code == CodeTransposeViewProjectionMatrix;
                                        if (cameraOrigin is not null && (a.Location & 15) == 0)
                                        {
                                            AddViewPatch(ref viewPatches, new WorldViewConstantPatch(
                                                a.Location,
                                                WorldViewConstantSemantic.TranslatedViewProjection)
                                            {
                                                Transpose = transpose,
                                            });
                                            defined.Slice(a.Location, 64).Fill(true);
                                            break;
                                        }
                                        if (!TryGetCodeMatrix(code, objectInputs, out _))
                                        {
                                            if (vpOffset >= 0)
                                            {
                                                if (vpOffset != a.Location)
                                                    throw new InvalidDataException(
                                                        $"Conflicting ViewProjection patch offsets ({vpOffset} vs {a.Location}) in {stage} b{cb.Register}.");
                                                if (vpTranspose != transpose)
                                                    throw new InvalidDataException("Conflicting ViewProjection transpose patches in the same constant buffer.");
                                            }
                                            vpOffset = a.Location;
                                            vpTranspose = transpose;
                                            defined.Slice(a.Location, 64).Fill(true);
                                            break;
                                        }
                                    }
                                    if (allowEngineViewPatches && cameraOrigin is not null &&
                                        code is >= CodeViewMatrix and <= CodeInverseTransposeViewMatrix &&
                                        firstRow == 0 && rowCount == 4 && (a.Location & 15) == 0 &&
                                        !sceneMatrices.ContainsKey(T6CodeMatrixGroup.View))
                                    {
                                        WorldViewConstantSemantic viewSemantic =
                                            code is CodeViewMatrix or CodeTransposeViewMatrix
                                                ? WorldViewConstantSemantic.TranslatedView
                                                : WorldViewConstantSemantic.InverseTranslatedView;
                                        bool transpose = code is CodeTransposeViewMatrix or CodeInverseTransposeViewMatrix;
                                        AddViewPatch(ref viewPatches, new WorldViewConstantPatch(a.Location, viewSemantic)
                                        {
                                            Transpose = transpose,
                                        });
                                        defined.Slice(a.Location, 64).Fill(true);
                                        break;
                                    }
                                    if (!TryGetCodeMatrix(code, objectInputs, out Matrix4x4 mat))
                                    {
                                        throw new InvalidDataException(
                                            $"Missing T6 code matrix {code} (requested by {stage} b{cb.Register}+{a.Location}: first={firstRow}, rows={rowCount}).");
                                    }
                                    UnpackMatrixRows(mat, matrixRows);
                                    WriteFloats(bytes, defined, a.Location, matrixRows.Slice(firstRow * 4, rowCount * 4), $"code matrix {code}");
                                    // CameraRelativeDrawOrigin (E6): keep the CPU-packed 3x3 basis (and M44=1) intact and patch
                                    // only the translation vector with (draw_world_origin - view_origin) on the render thread.
                                    // Code 212 (InverseWorld) and 214 (InverseTransposeWorld) intentionally stay CPU-packed because
                                    // row 3 of Inverse(W) is -(worldOrigin - viewOrigin) * Inverse(basis3x3), which cannot be
                                    // expressed by a component-wise CameraRelativeDrawOrigin patch for rotated/scaled draws.
                                    if (allowEngineViewPatches && cameraOrigin is not null)
                                    {
                                        if (code == CodeWorldMatrix && firstRow <= 3 && firstRow + rowCount > 3)
                                        {
                                            int originOffset = a.Location + (3 - firstRow) * 16;
                                            if ((originOffset & 3) == 0)
                                            {
                                                AddViewPatch(ref viewPatches,
                                                    WorldViewConstantPatch.CameraRelativeOrigin(originOffset, transpose: false));
                                            }
                                        }
                                        else if (code == CodeTransposeWorldMatrix && firstRow == 0 && rowCount >= 3 && (a.Location & 15) == 0)
                                        {
                                            AddViewPatch(ref viewPatches,
                                                WorldViewConstantPatch.CameraRelativeOrigin(a.Location, transpose: true));
                                        }
                                    }
                                }
                                else
                                {
                                    throw new InvalidDataException($"Out-of-range T6 code constant index {code}.");
                                }
                                break;
                            }
                        }
                    }
                }

                // 4. Verify every RDEF D3D_SVF_USED variable in this buffer has an authenticated writer across its entire byte span.
                for (int f = 0; f < cb.Used.Count; ++f)
                {
                    var field = cb.Used[f];
                    if (defined.Slice(field.Offset, field.Size).Contains(false))
                        throw new InvalidDataException($"T6 shader requires unwritten {stage} b{cb.Register} '{field.Name}' (@{field.Offset}, {field.Size}B).");
                }

                if (viewPatches is not null)
                {
                    if (vpOffset >= 0)
                    {
                        foreach (var p in viewPatches)
                        {
                            if (PatchOverlapsRange(p, vpOffset, 64))
                                throw new InvalidDataException(
                                    $"View constant patch {p.Semantic}@{p.ByteOffset} overlaps ViewProjectionOffset@{vpOffset} in {stage} b{cb.Register}.");
                        }
                    }
                    if (rtSizeOffset >= 0)
                    {
                        foreach (var p in viewPatches)
                        {
                            if (PatchOverlapsRange(p, rtSizeOffset, 16))
                                throw new InvalidDataException(
                                    $"View constant patch {p.Semantic}@{p.ByteOffset} overlaps RenderTargetSizeOffset@{rtSizeOffset} in {stage} b{cb.Register}.");
                        }
                    }
                }

                layouts.Add(new WorldProgramConstantLayout(stage, cb.Register, cb.Size));
                data.Add(new WorldProgramConstantData(bytes)
                {
                    ViewProjectionOffset = vpOffset,
                    TransposeViewProjection = vpTranspose,
                    RenderTargetSizeOffset = rtSizeOffset,
                    ViewPatches = viewPatches is null ? [] : viewPatches.ToArray(),
                });
            }
        }

        return (layouts.ToArray(), data.ToArray());
    }

    const int MaxViewPatchesPerBuffer = 16;

    static void AddViewPatch(ref List<WorldViewConstantPatch>? viewPatches, WorldViewConstantPatch patch)
    {
        viewPatches ??= [];
        for (int i = 0; i < viewPatches.Count; ++i)
        {
            var existing = viewPatches[i];
            if (existing == patch)
                return;
            if (PatchesOverlap(existing, patch))
                throw new InvalidDataException(
                    $"Conflicting overlapping view constant patches ({existing.Semantic}@{existing.ByteOffset} vs {patch.Semantic}@{patch.ByteOffset}).");
        }
        if (viewPatches.Count >= MaxViewPatchesPerBuffer)
            throw new InvalidDataException($"Exceeded maximum of {MaxViewPatchesPerBuffer} view constant patches in a single constant buffer.");
        viewPatches.Add(patch);
    }

    static bool PatchesOverlap(WorldViewConstantPatch a, WorldViewConstantPatch b)
    {
        Span<(int Start, int Length)> spansA = stackalloc (int, int)[3];
        Span<(int Start, int Length)> spansB = stackalloc (int, int)[3];
        int countA = PatchByteSpans(a, spansA);
        int countB = PatchByteSpans(b, spansB);
        for (int i = 0; i < countA; ++i)
            for (int j = 0; j < countB; ++j)
                if (RangesOverlap(spansA[i].Start, spansA[i].Length, spansB[j].Start, spansB[j].Length))
                    return true;
        return false;
    }

    static bool PatchOverlapsRange(WorldViewConstantPatch patch, int start, int length)
    {
        Span<(int Start, int Length)> spans = stackalloc (int, int)[3];
        int count = PatchByteSpans(patch, spans);
        for (int i = 0; i < count; ++i)
            if (RangesOverlap(spans[i].Start, spans[i].Length, start, length))
                return true;
        return false;
    }

    static bool RangesOverlap(int startA, int lenA, int startB, int lenB) =>
        startA < startB + lenB && startB < startA + lenA;

    static bool BufferUsesRange(IReadOnlyList<Field> used, int start, int length)
    {
        for (int i = 0; i < used.Count; ++i)
        {
            if (RangesOverlap(used[i].Offset, used[i].Size, start, length))
                return true;
        }
        return false;
    }

    // Mirrors FerriteEngine/src/renderer/scene_mesh_primitive.cpp validate_scene_view_constant_patches.
    static int PatchByteSpans(WorldViewConstantPatch patch, Span<(int Start, int Length)> spans)
    {
        switch (patch.Semantic)
        {
            case WorldViewConstantSemantic.GameTime:
                spans[0] = (patch.ByteOffset, 4);
                return 1;
            case WorldViewConstantSemantic.CameraRelativeDrawOrigin:
                if (patch.Transpose)
                {
                    spans[0] = (patch.ByteOffset + 12, 4);
                    spans[1] = (patch.ByteOffset + 28, 4);
                    spans[2] = (patch.ByteOffset + 44, 4);
                    return 3;
                }
                spans[0] = (patch.ByteOffset, 12);
                return 1;
            case WorldViewConstantSemantic.Projection:
            case WorldViewConstantSemantic.InverseProjection:
            case WorldViewConstantSemantic.PixelOrthographicProjection:
            case WorldViewConstantSemantic.TranslatedViewProjection:
            case WorldViewConstantSemantic.TranslatedView:
            case WorldViewConstantSemantic.InverseTranslatedView:
                spans[0] = (patch.ByteOffset, 64);
                return 1;
            case WorldViewConstantSemantic.DepthDomainProfileTable:
                spans[0] = (patch.ByteOffset, 256);
                return 1;
            default:
                spans[0] = (patch.ByteOffset, 16);
                return 1;
        }
    }

    static bool ArgumentBelongsToStage(T6MaterialArgumentType type, WorldProgramStage stage) =>
        stage == WorldProgramStage.Vertex
            ? type is T6MaterialArgumentType.MaterialVertexConst or T6MaterialArgumentType.LiteralVertexConst or T6MaterialArgumentType.CodeVertexConst
            : stage == WorldProgramStage.Pixel &&
              type is T6MaterialArgumentType.MaterialPixelConst or T6MaterialArgumentType.LiteralPixelConst or T6MaterialArgumentType.CodePixelConst;

    static void WriteVec4Span(Span<byte> bytes, int offset, Vector4 value)
    {
        BinaryPrimitives.WriteSingleLittleEndian(bytes.Slice(offset, 4), value.X);
        BinaryPrimitives.WriteSingleLittleEndian(bytes.Slice(offset + 4, 4), value.Y);
        BinaryPrimitives.WriteSingleLittleEndian(bytes.Slice(offset + 8, 4), value.Z);
        BinaryPrimitives.WriteSingleLittleEndian(bytes.Slice(offset + 12, 4), value.W);
    }

    static void WriteVec4(byte[] bytes, Span<bool> defined, int offset, Vector4 value)
    {
        WriteVec4Span(bytes, offset, value);
        defined.Slice(offset, 16).Fill(true);
    }

    static void WriteFloats(byte[] bytes, Span<bool> defined, int offset, ReadOnlySpan<float> values, string label)
    {
        for (int i = 0; i < values.Length; ++i)
        {
            if (!float.IsFinite(values[i]))
                throw new InvalidDataException($"Non-finite float in T6 {label}.");
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(offset + i * 4, 4), values[i]);
        }
        defined.Slice(offset, values.Length * 4).Fill(true);
    }

    static void UnpackMatrixRows(in Matrix4x4 m, Span<float> dst)
    {
        dst[0] = m.M11; dst[1] = m.M12; dst[2] = m.M13; dst[3] = m.M14;
        dst[4] = m.M21; dst[5] = m.M22; dst[6] = m.M23; dst[7] = m.M24;
        dst[8] = m.M31; dst[9] = m.M32; dst[10] = m.M33; dst[11] = m.M34;
        dst[12] = m.M41; dst[13] = m.M42; dst[14] = m.M43; dst[15] = m.M44;
    }

    static Vector4 RequireFinite(Vector4 v, string label) =>
        float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z) && float.IsFinite(v.W)
            ? v
            : throw new InvalidDataException($"T6 {label} must be finite.");

    static void RequireFinite(in Matrix4x4 m, string label)
    {
        if (!float.IsFinite(m.M11) || !float.IsFinite(m.M12) || !float.IsFinite(m.M13) || !float.IsFinite(m.M14) ||
            !float.IsFinite(m.M21) || !float.IsFinite(m.M22) || !float.IsFinite(m.M23) || !float.IsFinite(m.M24) ||
            !float.IsFinite(m.M31) || !float.IsFinite(m.M32) || !float.IsFinite(m.M33) || !float.IsFinite(m.M34) ||
            !float.IsFinite(m.M41) || !float.IsFinite(m.M42) || !float.IsFinite(m.M43) || !float.IsFinite(m.M44))
        {
            throw new InvalidDataException($"T6 {label} must contain only finite elements.");
        }
    }
}
