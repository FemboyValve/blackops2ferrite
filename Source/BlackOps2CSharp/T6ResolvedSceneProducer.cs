using System.Buffers.Binary;
using System.Numerics;
using Ferrite.Managed;

namespace T6.Game;

/// <summary>
/// Per-view resolved scene color producer for T6 refraction/water/distortion shaders
/// (<c>R_Resolve</c> / <c>resolvedPostSun</c> code image 9 / <c>resolvedScene</c> code image 10).
/// Publishes a <see cref="WorldViewPhase.AfterOpaque"/> pass that copies
/// <see cref="WorldViewTextureReference.SceneColor"/> into an owned
/// <see cref="WorldViewTextureFormat.Rgba16Float"/> <see cref="WorldViewTexture"/> so
/// <see cref="WorldIndexedComposition.WorldTransparency"/> draws can sample opaque scene color
/// cleanly across DX12, Vulkan, and Metal.
/// </summary>
internal sealed class T6ResolvedSceneProducer : IDisposable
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
    //   Texture2D<float4> sceneColor : register(t0);
    //   float4 main(float4 pos : SV_Position) : SV_Target0
    //   {
    //       return sceneColor.Load(int3((int2)pos.xy, 0));
    //   }
    static readonly byte[] PixelDxbc = Convert.FromBase64String(
        "RFhCQ/zbURaG4BvzIn6u0rsn/7kBAAAAKAIAAAUAAAA0AAAArAAAAOAAAAAUAQAArAEAAFJERUZwAAAAAAAAAAAAAAABAAAA" +
        "HAAAAAAE//8AgQAARwAAADwAAAACAAAABQAAAAQAAAD/////AAAAAAEAAAANAAAAc2NlbmVDb2xvcgBNaWNyb3NvZnQgKFIp" +
        "IEhMU0wgU2hhZGVyIENvbXBpbGVyIDEwLjEAq0lTR04sAAAAAQAAAAgAAAAgAAAAAAAAAAEAAAADAAAAAAAAAA8DAABTVl9Q" +
        "b3NpdGlvbgBPU0dOLAAAAAEAAAAIAAAAIAAAAAAAAAAAAAAAAwAAAAAAAAAPAAAAU1ZfVGFyZ2V0AKurU0hEUpAAAABAAAAA" +
        "JAAAAFgYAAQAcBAAAAAAAFVVAABkIAAEMhAQAAAAAAABAAAAZQAAA/IgEAAAAAAAaAAAAgEAAAAbAAAFMgAQAAAAAABGEBAA" +
        "AAAAADYAAAjCABAAAAAAAAJAAAAAAAAAAAAAAAAAAAAAAAAALQAAB/IgEAAAAAAARg4QAAAAAABGfhAAAAAAAD4AAAFTVEFU" +
        "dAAAAAQAAAABAAAAAAAAAAIAAAAAAAAAAAAAAAAAAAABAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAEAAAAAAAAA" +
        "AAAAAAAAAAABAAAAAAAAAAEAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA");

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
    bool unavailable, retiring, disposed;

    internal static ReadOnlyMemory<byte> VertexShaderDxbc => VertexDxbc;
    internal static ReadOnlyMemory<byte> PixelShaderDxbc => PixelDxbc;

    internal T6ResolvedSceneProducer(World world, Action<string>? log = null)
    {
        this.world = world;
        this.log = log;
    }

    internal static WorldViewTextureDescription TextureDescription() =>
        new("t6/resolved-scene", WorldViewTextureFormat.Rgba16Float);

    internal static WorldIndexedProgramDescription ProgramDescription() => new()
    {
        DebugName = "t6/resolved-scene-copy",
        BytecodeFormat = WorldShaderBytecodeFormat.Dxbc,
        VertexProgram = VertexDxbc,
        PixelProgram = PixelDxbc,
        VertexStride = 16,
        Attributes = FullscreenAttributes,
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
        WorldViewTexture output, WorldIndexedProgram resolverProgram) => new()
    {
        DebugName = "t6/resolved-scene-copy",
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
        },
        Bindings = [new(0, WorldViewTextureReference.SceneColor)],
    };

    /// <summary>Ensures the per-view resolved scene pass is published.
    /// Returns null when the active <see cref="World"/> host does not expose view passes.</summary>
    internal WorldViewTexture? TryEnsure()
    {
        ObjectDisposedException.ThrowIf(retiring || disposed, this);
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
                createdPass = world.AddViewPass(PassDescription(createdTexture, createdProgram));
                texture = createdTexture;
                program = createdProgram;
                pass = createdPass;
                return texture;
            }
            catch (Exception error) when (error is NotSupportedException or InvalidOperationException)
            {
                try { createdPass?.Dispose(); } catch { }
                try { createdProgram?.Dispose(); } catch { }
                try { createdTexture?.Dispose(); } catch { }
                unavailable = true;
                log?.Invoke($"T6 resolved-scene producer unavailable on this view host: {error.Message}");
                return null;
            }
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
