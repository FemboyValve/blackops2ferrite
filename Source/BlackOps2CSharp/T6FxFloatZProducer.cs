using System.Buffers.Binary;
using System.Numerics;
using Ferrite.Managed;

namespace T6.Game;

/// <summary>
/// Per-view FLOATZ producer for T6 zfeather FX (<c>R_ResolveFloatZ</c> 008ae010).
/// Retail zfeather pixel shaders (verified from <c>gfx_fxt_light_flare_phosphorous_z120</c>,
/// <c>pimp_shader_zfeather_a0389359.hlsl</c>) sample <c>floatZSampler</c> (code image 18, point clamp 0x61)
/// and reconstruct linear scene depth via:
/// <code>
///   sceneLinearZ = zNear.x / max(|floatZ|, 0.0)
///   feather = saturate((sceneLinearZ - particleLinearZ) * featherParms.x)
/// </code>
/// where <c>zNear.x = viewParms.zNear * 0.984375</c> (<c>cb0[58].x</c>).
/// Ferrite's <see cref="WorldViewTextureReference.SceneLinearDepth"/> (<c>shaders/scene_depth_domain_resolve.slang</c>)
/// resolves opaque world and foreground depth domains into positive eye-forward distance (and <c>+Inf</c> for cleared/sky
/// pixels, <c>NaN</c> for invalid pixels). This <see cref="WorldViewPhase.AfterOpaque"/> pass converts
/// <c>SceneLinearDepth</c> into retail's exact FLOATZ encoding (<c>zNear.x / linearDepth</c>, or <c>0.0</c> for sky/invalid)
/// in an owned <see cref="WorldViewTextureFormat.R32Float"/> <see cref="WorldViewTexture"/>.
/// </summary>
internal sealed class T6FxFloatZProducer : IDisposable
{
    // Compiled with fxc /T vs_4_0 /E main /O3:
    //   float4 main(float4 pos : POSITION) : SV_Position { return pos; }
    static readonly byte[] VertexDxbc = Convert.FromBase64String(
        "RFhCQ+S2n36HgFz2Tp8Kz3B38HUBAAAAqAEAAAUAAAA0AAAAgAAAALQAAADoAAAALAEAAFJERUZEAAAAAAAAAAAAAAAAAAAA" +
        "HAAAAAAE/v8AgQAAHAAAAE1pY3Jvc29mdCAoUikgSExTTCBTaGFkZXIgQ29tcGlsZXIgMTAuMQBJU0dOLAAAAAEAAAAIAAAA" +
        "IAAAAAAAAAAAAAAAAwAAAAAAAAAPDwAAUE9TSVRJT04Aq6urT1NHTiwAAAABAAAACAAAACAAAAAAAAAAAQAAAAMAAAAAAAAA" +
        "DwAAAFNWX1Bvc2l0aW9uAFNIRFI8AAAAQAABAA8AAABfAAAD8hAQAAAAAABnAAAE8iAQAAAAAAABAAAANgAABfIgEAAAAAAA" +
        "Rh4QAAAAAAA+AAABU1RBVHQAAAACAAAAAAAAAAAAAAACAAAAAAAAAAAAAAAAAAAAAQAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAQAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA==");

    // Compiled with fxc /T ps_4_0 /E main /O3:
    //   cbuffer FloatZParams : register(b0) { float4 zNearParams; };
    //   Texture2D<float> sceneLinearDepth : register(t0);
    //   float main(float4 pos : SV_Position) : SV_Target0
    //   {
    //       float linearDepth = sceneLinearDepth.Load(int3((int2)pos.xy, 0));
    //       return (linearDepth > 0.0f && isfinite(linearDepth)) ? (zNearParams.x / linearDepth) : 0.0f;
    //   }
    static readonly byte[] PixelDxbc = Convert.FromBase64String(
        "RFhCQ73c4NeUzxI+Wlr4GX0njlABAAAAZAMAAAUAAAA0AAAALAEAAGABAACUAQAA6AIAAFJERUbwAAAAAQAAAHwAAAACAAAA" +
        "HAAAAAAE//8AgQAAyAAAAFwAAAACAAAABQAAAAQAAAD/////AAAAAAEAAAABAAAAbQAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AQAAAAEAAABzY2VuZUxpbmVhckRlcHRoAEZsb2F0WlBhcmFtcwCrq20AAAABAAAAlAAAABAAAAAAAAAAAAAAAKwAAAAAAAAA" +
        "EAAAAAIAAAC4AAAAAAAAAHpOZWFyUGFyYW1zAAEAAwABAAQAAAAAAAAAAABNaWNyb3NvZnQgKFIpIEhMU0wgU2hhZGVyIENv" +
        "bXBpbGVyIDEwLjEASVNHTiwAAAABAAAACAAAACAAAAAAAAAAAQAAAAMAAAAAAAAADwMAAFNWX1Bvc2l0aW9uAE9TR04sAAAA" +
        "AQAAAAgAAAAgAAAAAAAAAAAAAAADAAAAAAAAAAEOAABTVl9UYXJnZXQAq6tTSERSTAEAAEAAAABTAAAAWQAABEaOIAAAAAAA" +
        "AQAAAFgYAAQAcBAAAAAAAFVVAABkIAAEMhAQAAAAAAABAAAAZQAAAxIgEAAAAAAAaAAAAgEAAAAbAAAFMgAQAAAAAABGEBAA" +
        "AAAAADYAAAjCABAAAAAAAAJAAAAAAAAAAAAAAAAAAAAAAAAALQAAB/IAEAAAAAAARg4QAAAAAABGfhAAAAAAAAEAAAciABAA" +
        "AAAAAAoAEAAAAAAAAUAAAAAAgH8nAAAHIgAQAAAAAAAaABAAAAAAAAFAAAAAAIB/MQAAB0IAEAAAAAAAAUAAAAAAAAAKABAA" +
        "AAAAAA4AAAgSABAAAAAAAAqAIAAAAAAAAAAAAAoAEAAAAAAAAQAAByIAEAAAAAAAGgAQAAAAAAAqABAAAAAAAAEAAAcSIBAA" +
        "AAAAAAoAEAAAAAAAGgAQAAAAAAA+AAABU1RBVHQAAAAKAAAAAQAAAAAAAAACAAAAAgAAAAEAAAADAAAAAQAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAABAAAAAAAAAAAAAAAAAAAAAQAAAAAAAAABAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAA==");

    static readonly byte[] FullscreenTriangleVertices = PackVertices(
    [
        -1f, -1f, 0f, 1f,
         3f, -1f, 0f, 1f,
        -1f,  3f, 0f, 1f,
    ]);
    static readonly uint[] FullscreenTriangleIndices = [0u, 1u, 2u];
    static readonly WorldProgramVertexAttribute[] FullscreenAttributes =
        [new("POSITION", 0, WorldProgramFormat.Float4, 0)];

    readonly World world;
    readonly Action<string>? log;
    WorldViewTexture? texture;
    WorldIndexedProgram? program;
    WorldViewPass? pass;
    float lastZNearX = float.NaN;
    bool unavailable, retiring, disposed;

    internal static ReadOnlyMemory<byte> VertexShaderDxbc => VertexDxbc;
    internal static ReadOnlyMemory<byte> PixelShaderDxbc => PixelDxbc;

    internal T6FxFloatZProducer(World world, Action<string>? log = null)
    {
        this.world = world;
        this.log = log;
    }

    internal static WorldViewTextureDescription TextureDescription() =>
        new("t6/floatz", WorldViewTextureFormat.R32Float);

    internal static WorldIndexedProgramDescription ProgramDescription() => new()
    {
        DebugName = "t6/floatz-resolve",
        BytecodeFormat = WorldShaderBytecodeFormat.Dxbc,
        VertexProgram = VertexDxbc,
        PixelProgram = PixelDxbc,
        VertexStride = 16,
        Attributes = FullscreenAttributes,
        Constants = [new(WorldProgramStage.Pixel, 0, 16)],
        Textures = [WorldProgramTextureBinding.ViewInput(WorldProgramStage.Pixel, 0)],
        IndexFormat = WorldProgramIndexFormat.UInt32,
        Topology = WorldProgramTopology.TriangleList,
        BlendEnabled = false,
        ColorWriteMask = 15,
        DepthEnabled = false,
        DepthWrite = false,
        Cull = WorldProgramCull.None,
        DepthClip = false,
        DepthEncoding = WorldProgramDepthEncoding.InvocationProjection,
    };

    internal static WorldViewPassDescription PassDescription(
        WorldViewTexture output, WorldIndexedProgram resolverProgram, float zNearX)
    {
        if (!float.IsFinite(zNearX) || zNearX <= 0f)
            throw new ArgumentOutOfRangeException(nameof(zNearX), "FLOATZ resolve requires a finite positive zNear.x.");
        byte[] constants = new byte[16];
        BinaryPrimitives.WriteSingleLittleEndian(constants.AsSpan(0, 4), zNearX);
        return new()
        {
            DebugName = "t6/floatz-resolve",
            Phase = WorldViewPhase.AfterOpaque,
            Kinds = WorldViewKinds.Main | WorldViewKinds.Capture,
            Operation = WorldViewPassOperation.IndexedDraw,
            Output = WorldViewTextureReference.Owned(output),
            OutputLoad = WorldViewOutputLoad.Clear,
            ClearColor = Vector4.Zero,
            Draw = new()
            {
                Program = resolverProgram,
                Vertices = FullscreenTriangleVertices,
                Indices = FullscreenTriangleIndices,
                Constants = [new(constants)],
            },
            Bindings = [new(0, WorldViewTextureReference.SceneLinearDepth)],
        };
    }

    /// <summary>CPU reference matching the pixel shader's exact FLOATZ encoding.</summary>
    internal static float EncodeFloatZ(float linearDepth, float zNearX) =>
        linearDepth > 0f && float.IsFinite(linearDepth) ? zNearX / linearDepth : 0f;

    /// <summary>Ensures the per-view FLOATZ pass is published and matches <paramref name="zNearX"/>.
    /// Returns null when the active <see cref="World"/> host does not expose view passes.</summary>
    internal WorldViewTexture? TryEnsure(float zNearX)
    {
        ObjectDisposedException.ThrowIf(retiring || disposed, this);
        if (!float.IsFinite(zNearX) || zNearX <= 0f) return null;
        if (unavailable) return null;
        if (texture is null)
        {
            WorldViewTexture? createdTexture = null;
            WorldIndexedProgram? createdProgram = null;
            WorldViewPass? createdPass = null;
            try
            {
                createdTexture = world.CreateViewTexture(TextureDescription());
                createdProgram = world.CreateIndexedProgram(ProgramDescription());
                createdPass = world.AddViewPass(PassDescription(createdTexture, createdProgram, zNearX));
                texture = createdTexture;
                program = createdProgram;
                pass = createdPass;
                lastZNearX = zNearX;
                return texture;
            }
            catch (Exception error) when (error is NotSupportedException or InvalidOperationException)
            {
                try { createdPass?.Dispose(); } catch { }
                try { createdProgram?.Dispose(); } catch { }
                try { createdTexture?.Dispose(); } catch { }
                unavailable = true;
                log?.Invoke($"T6 FLOATZ producer unavailable on this view host: {error.Message}");
                return null;
            }
        }
        if (BitConverter.SingleToInt32Bits(lastZNearX) != BitConverter.SingleToInt32Bits(zNearX))
        {
            pass!.Update(PassDescription(texture, program!, zNearX));
            lastZNearX = zNearX;
        }
        return texture;
    }

    public void Dispose()
    {
        if (disposed) return;
        retiring = true;
        if (pass is not null) { pass.Dispose(); pass = null; }
        if (program is not null) { program.Dispose(); program = null; }
        if (texture is not null) { texture.Dispose(); texture = null; }
        disposed = true;
    }

    static byte[] PackVertices(float[] values)
    {
        byte[] bytes = new byte[values.Length * 4];
        for (int i = 0; i < values.Length; ++i)
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * 4, 4), values[i]);
        return bytes;
    }
}
