using System.Numerics;
using Ferrite.Managed;
using T6.Content.Lui;
using T6.Content.Ui;

namespace T6.Content.FerriteUi;

// ============================================================================
// LuiCanvasRenderSink: executes the retail LUI render command stream (ILuiRenderSink, r_rendercmds_lui.h) the way the
// t6mp render thread does, producing display-space triangles for the Ferrite canvas (LuiCanvasPainter replays them).
// The front end records the frame's commands; ExecuteFrame then runs the back end in retail order
// (RB_CallExecuteRenderCommands, t6mp 00749800): RB_UI3D_RenderToTexture (00739140, LuiCanvasRenderSink.Ui3d.cs: the
// commands of each valid UI3D window into the $ui3d render target, then its blur) and the main view's commands
// (RB_ExecuteRenderCommandsLoop with no window) into the frame. What is reproduced and why it is exact:
//   * positions: RB_DrawUIQuadsCmd (t6mp 007442c0) writes xyzw = (x, y, z, 1) per corner and the 2D technique's vertex
//     shader transforms them by the view's viewProjection (BeginView: LUI_CoD_Render sets it to the root's projection,
//     the D3D row-vector matrix GfxViewParms stores) -- or, after ProjectionSet2D, by the 2D pixel projection;
//     clip -> NDC -> the current viewport (SetViewportValues; the full display at frame start, a UI3D window's
//     viewport inside the $ui3d pass);
//   * triangles: vertices 0..3 = corners 0, 1, 3, 2 and indices (3,0,2)(2,0,1), i.e. (c2,c0,c3)(c3,c0,c1), one GfxColor
//     per quad on every vertex; perspective-correct interpolation is exact when the four clip w are equal (flat LUI,
//     the usual case) and otherwise approximated by an 8x8 barycentric subdivision of each triangle;
//   * material state: technique 2 pass 0 (LuiMaterialState) -- blend, colour write, the sampled image, the shader
//     (trivial / alphafont on the canvas; the transcribed special shaders of LuiSpecialShaders as Ferrite UI
//     materials fed with the pass's constants -- code constants from this pass's command stream (SetCustomConstant,
//     SetShaderConstantSet's scriptVectors, the back end's ui3dUVSetup / filterTap), material/literal constants from
//     the material -- and its sampled images, material or code images (a render target), with their retail sampler
//     states); unsupported shaders and blends are reported once and not drawn;
//   * stencil: RB_SetUIStencilState write/test semantics over LuiStencilRegion (exact disjoint clips), one stencil
//     buffer per colour target (the frame's, $ui3d's own depth-stencil);
//   * scissor: SetScissorValues (x, y, w, h) offset by the pass's scene viewport origin (RB_SetScissorCmd).
// Not reproduced (reported once each): alpha tests that change a non-alpha-blended result, non-axis-aligned stencil
// masks (their screen bounds are used), clip-space w <= 0 corners, a colour clear inside a UI3D window.
// ============================================================================

/// <summary>The retail render targets (gfxRenderTargets ids) the canvas port draws into or samples.</summary>
internal static class LuiRenderTargets
{
    /// <summary>Not a render target (a material image).</summary>
    public const int None = -1;
    /// <summary>The frame (r_glob.frameBuffer): the Ferrite viewport the canvas paints.</summary>
    public const int Frame = -2;
    /// <summary>$pingpong_0 / $pingpong_1 (R_InitFullscreenRenderTargetImage picmip 2: scene size / 4, R8G8B8A8).</summary>
    public const int PingPong0 = 9, PingPong1 = 10;
    /// <summary>$post_effect_src (picmip 2).</summary>
    public const int PostEffectSrc = 11;
    /// <summary>$ui3d / $ui3d_ping_pong (R_InitUI3DRenderTarget, the g_ui3dStatus size).</summary>
    public const int Ui3d = 0x11, Ui3dPingPong = 0x12;
}

/// <summary>A texture the painter uploads or binds: an image decoded once per (image, variant), or a render target.</summary>
/// <param name="Image">The GfxImage name ("" for a render target).</param>
/// <param name="FontCoverage">sw4_2d_alphafont: RGB forced to white, the A8 coverage kept in alpha.</param>
/// <param name="Raw">Uploaded without premultiplying (the sampled RGB is the image's RGB): used by the blends whose
/// source factor is ONE or that are disabled, so the canvas's premultiplied pipeline reproduces them.</param>
/// <param name="RenderTarget">A <see cref="LuiRenderTargets"/> id when the texture is that render target.</param>
internal readonly record struct LuiTextureKey(string Image, bool FontCoverage, bool Raw, int RenderTarget = LuiRenderTargets.None,
    int? OutputSnapshot = null);

/// <summary>A special-shader draw's UI material inputs: the binding and the parameter values at the draw.</summary>
/// <param name="Constants">Four floats per shader constant register (<see cref="LuiSpecialBinding.ConstantRegisters"/>).</param>
/// <param name="Textures">One raw texture per shader texture parameter.</param>
internal sealed record LuiMaterialDraw(LuiSpecialBinding Binding, float[] Constants, LuiTextureKey[] Textures);

/// <summary>One recorded canvas draw in target pixels.</summary>
internal sealed class LuiCanvasDraw
{
    public required string Material { get; init; }
    public required UiVertex[] Vertices { get; init; }
    public required int[] Indices { get; init; }
    public LuiTextureKey? Texture { get; init; }
    public BlendMode Blend { get; init; }
    /// <summary>Disjoint clip rectangles the geometry is drawn through (once per rectangle); null: unclipped.</summary>
    public IReadOnlyList<PixelRect>? Clips { get; init; }
    /// <summary>A special-shader draw (drawn as a UI material; vertex colours straight, <see cref="Blend"/> unused).</summary>
    public LuiMaterialDraw? SpecialMaterial { get; init; }
    /// <summary>An ordered RB_GenericFilterFX resolve, not geometry or a retail UI command ID.</summary>
    public int? CaptureOutput { get; init; }
}

/// <summary>A run of draws into one target (<see cref="LuiRenderTargets"/>), after an optional clear of the whole
/// target to <see cref="Clear"/> (ClearRenderTargetView ignores viewport and scissor).</summary>
internal sealed class LuiCanvasPass
{
    public required int Target { get; init; }
    public Vector4? Clear { get; init; }
    public List<LuiCanvasDraw> Draws { get; } = [];
}

internal sealed partial class LuiCanvasRenderSink : ILuiRenderSink, ILuiResolvedSceneSink
{
    const int Subdivisions = 8;

    readonly T6UiAssets assets_;
    readonly Dictionary<uint, LuiMaterialState> materials_ = [];
    readonly HashSet<string> reported_ = new(StringComparer.Ordinal);
    // The frame's recorded command stream: the header byte and the command's back-end execution.
    readonly List<(byte Ui3d, Action<PassState> Execute)> commands_ = [];
    readonly List<LuiCanvasPass> passes_ = [];
    // One depth-stencil per colour target: the frame's and $ui3d's (R_InitSizedRenderTargetImage gives it its own).
    readonly LuiStencilRegion frameStencil_ = new();
    readonly LuiStencilRegion ui3dStencil_ = new();
    LuiUI3DBackend? backend_;
    int displayWidth_, displayHeight_;
    int nextOutputSnapshot_;

    /// <param name="assets">The UI view of the database the LUI host reads.</param>
    /// <param name="report">Receives each distinct problem once (the adapter never approximates silently).</param>
    public LuiCanvasRenderSink(T6UiAssets assets, Action<string> report)
    {
        assets_ = assets;
        Report = report;
    }

    public Action<string> Report { get; }

    /// <summary>The render passes of the executed frame in execution order: the UI3D targets' passes, then the
    /// frame's (<see cref="LuiRenderTargets.Frame"/>) last.</summary>
    public IReadOnlyList<LuiCanvasPass> Passes => passes_;

    /// <summary>The frame's draws (the main view's commands) of the executed frame, in command order.</summary>
    public IReadOnlyList<LuiCanvasDraw> Draws => passes_.Count != 0 && passes_[^1].Target == LuiRenderTargets.Frame
        ? passes_[^1].Draws : [];

    public int DisplayWidth => displayWidth_;
    public int DisplayHeight => displayHeight_;

    /// <summary>A render target's size in pixels (R_Init*RenderTarget*); (0, 0) when it does not exist.</summary>
    public (int Width, int Height) TargetSize(int target) => target switch
    {
        LuiRenderTargets.Frame => (displayWidth_, displayHeight_),
        LuiRenderTargets.Ui3d => backend_ is { Initialized: true } b ? (b.TargetWidth, b.TargetHeight) : (0, 0),
        LuiRenderTargets.Ui3dPingPong => backend_ is { Initialized: true, HasPingPongBuffer: true } b ? (b.TargetWidth, b.TargetHeight) : (0, 0),
        // R_InitFullscreenRenderTargetImage(picmip 2): scene size >> 2, at least 1 (vidConfig.sceneWidth =
        // displayWidth on PC, win_main R_SetWndParms).
        LuiRenderTargets.PingPong0 or LuiRenderTargets.PingPong1 or LuiRenderTargets.PostEffectSrc =>
            (Math.Max(displayWidth_ >> 2, 1), Math.Max(displayHeight_ >> 2, 1)),
        _ => (0, 0),
    };

    /// <summary>Starts a front-end frame: the command list is emptied (the back end runs at <see cref="ExecuteFrame"/>).</summary>
    public void BeginFrame(int displayWidth, int displayHeight)
    {
        displayWidth_ = displayWidth;
        displayHeight_ = displayHeight;
        commands_.Clear();
        passes_.Clear();
        backend_ = null;
    }

    /// <summary>The technique-2 state of a material (cached per header).</summary>
    public LuiMaterialState Material(uint header)
    {
        if (!materials_.TryGetValue(header, out var state))
            materials_[header] = state = LuiMaterialState.Resolve(assets_, header);
        return state;
    }

    /// <summary>Every material header resolved so far (diagnostics).</summary>
    public IEnumerable<uint> MaterialHeaders => materials_.Keys;

    /// <summary>Forgets the cached material states (their zone memory is about to be released).</summary>
    public void ForgetMaterials() => materials_.Clear();

    void ReportOnce(string key, string message)
    {
        if (reported_.Add(key))
            Report(message);
    }

    // =============================================================================================================
    // The render thread's per-pass state (gfxCmdBufSourceState / gfxCmdBufState as the UI commands use it)
    // =============================================================================================================

    sealed class PassState
    {
        public required LuiCanvasRenderSink Sink;
        public required LuiStencilRegion Stencil;
        public required int Target;
        public LuiCanvasPass Output = null!;
        public PixelRect Viewport;
        /// <summary>sceneViewport's origin: RB_SetScissorCmd offsets the scissor by it.</summary>
        public (int X, int Y) SceneOrigin;
        public PixelRect? Scissor;
        public bool Perspective;
        public readonly float[] ViewProjection = new float[16];
        /// <summary>gfxCmdBufSourceState.input.consts by CONST_SRC_CODE_* index (R_UpdateCodeConstant: persistent until
        /// the next write within the pass).</summary>
        public readonly Dictionary<uint, Vector4> CodeConstants = [];
        /// <summary>gfxCmdBufSourceState.input.codeImages by index: a render target, or null for rgp.whiteImage.</summary>
        public readonly Dictionary<uint, int?> CodeImages = [];
        public int? ResolvedSceneSnapshot;

        public void Begin(Vector4? clear)
        {
            Output = new LuiCanvasPass { Target = Target, Clear = clear };
            Sink.passes_.Add(Output);
        }
    }

    // =============================================================================================================
    // ILuiRenderSink: the front end records; the back end executes at ExecuteFrame
    // =============================================================================================================

    public void SetCustomConstant(byte ui3d, uint type, Vector4 value) =>
        commands_.Add((ui3d, s => s.CodeConstants[type] = value));

    // Original RB_GenericFilterFX resolves the current LDR target once before each pass.
    // The source backend operation is distinct from the authenticated retail UI command IDs.
    public void ResolveSceneForGenericFilter() => commands_.Add((0, s =>
    {
        int index = nextOutputSnapshot_++;
        s.ResolvedSceneSnapshot = index;
        s.Output.Draws.Add(new LuiCanvasDraw { Material = "$resolved_scene", Vertices = [], Indices = [], CaptureOutput = index });
    }));

    public void ClearScreen(byte ui3d, int whichToClear, Vector4 color, float depth, byte stencil) =>
        commands_.Add((ui3d, s => ExecuteClearScreen(s, whichToClear, color, stencil)));

    public void BeginView(byte ui3d, LuiSceneDef sceneDef, LuiViewParms viewParms) =>
        commands_.Add((ui3d, s =>
        {
            viewParms.ViewProjectionMatrix.CopyTo(s.ViewProjection, 0);
            s.Perspective = true;
        }));

    public void SetViewportValues(byte ui3d, int x, int y, int w, int h) =>
        commands_.Add((ui3d, s => s.Viewport = new PixelRect(x, y, x + w, y + h)));

    public void SetScissorValues(byte ui3d, bool enabled, int x, int y, int w, int h) =>
        commands_.Add((ui3d, s =>
        {
            // RB_SetScissorCmd (engine 008b22d0): scissorViewport = (x + sceneViewport.x, y + sceneViewport.y, w, h).
            int sx = x + s.SceneOrigin.X, sy = y + s.SceneOrigin.Y;
            s.Scissor = enabled ? new PixelRect(sx, sy, sx + w, sy + h) : null;
        }));

    public void ProjectionSet2D(byte ui3d) => commands_.Add((ui3d, s => s.Perspective = false));

    // RB_ConstantSetCmd (engine 008af700) -> RB_ApplyShaderConstantSet (008a5af0): each used entry updates the code
    // constant its name selects (R_FindScriptableConstantSource_ByName). The scriptVector sources the transcribed
    // shaders read, as the pass arguments of the zone's sw4_2d_tile / sw4_2d_ui_mp_blur programs name them:
    // scriptVector0 = 0xa9, scriptVector1 = 0xaa (PerObjectConsts rows 23 / 24).
    // Mounted ui_globe_zm pass binds scriptVector2 at cb1[25] from code source 0xab.
    static readonly Dictionary<string, uint> s_scriptVectorSources = new(StringComparer.Ordinal)
    {
        ["scriptVector0"] = 0xa9,
        ["scriptVector1"] = 0xaa,
        ["scriptVector2"] = 0xab,
    };

    public void SetShaderConstantSet(byte ui3d, ReadOnlySpan<LuiShaderConstant> constants)
    {
        var copy = constants.ToArray();
        commands_.Add((ui3d, s =>
        {
            foreach (var constant in copy)
            {
                if (s_scriptVectorSources.TryGetValue(constant.Name, out uint source))
                    s.CodeConstants[source] = constant.Value;
                else
                    s.CodeConstants[ScriptVectorByName(constant.Name)] = constant.Value;
            }
        }));
    }

    // A scriptable source no transcription reads keeps its value under a key no shader argument names (a special
    // shader that reads such a code constant is reported as reading an unset constant).
    static uint ScriptVectorByName(string name) => 0x80000000u | (uint)name.GetHashCode(StringComparison.Ordinal) & 0x7fffffffu;

    public void SetUI3DBlurRadius(float radius)
    {
        // A store to g_ui3dStatus.blurRadius; the back end reads it from the frame's backend snapshot.
    }

    public void SetupUI3DBackend(LuiUI3DBackend backend) => backend_ = backend;

    public void DrawUIQuads(byte ui3d, uint material, LuiUIQuads quads, byte stencilRef, bool stencilWrite)
    {
        var copy = QuadsCopy.Of(quads);
        commands_.Add((ui3d, s => Draw(s, material, 0, copy.View, stencilRef, stencilWrite)));
    }

    public void DrawUIQuadsReplaceImage(byte ui3d, uint material, uint replacement, LuiUIQuads quads, byte stencilRef,
                                        bool stencilWrite)
    {
        var copy = QuadsCopy.Of(quads);
        commands_.Add((ui3d, s => Draw(s, material, replacement, copy.View, stencilRef, stencilWrite)));
    }

    sealed record QuadsCopy(short Count, float[] Xyz, float[] St, uint[] Colors)
    {
        public static QuadsCopy Of(LuiUIQuads quads) => new(quads.QuadCount, quads.Xyz.ToArray(), quads.St.ToArray(), quads.Colors.ToArray());
        public LuiUIQuads View => new(Count, Xyz, St, Colors);
    }

    // =============================================================================================================
    // The back end
    // =============================================================================================================

    /// <summary>
    /// Runs the recorded frame on the render thread's order (RB_CallExecuteRenderCommands, t6mp 00749800):
    /// RB_UI3D_RenderToTexture (00749859 -> 00739140) with the frame's UI3D snapshot, then the main view: a fresh
    /// source state (R_InitCmdBufSourceState), the frame target, sceneViewport = the display, codeImages[0x21] = $ui3d
    /// when it exists (00749974..00749989), RB_UI3D_SetShaderConstants (00749997 -> 00738e20: ui3dUVSetup0..5 = the
    /// snapshot's uvSetup), then every main-view command (ui3d byte 0) in order.
    /// </summary>
    public void ExecuteFrame()
    {
        passes_.Clear();
        nextOutputSnapshot_ = 0;
        if (backend_ is { } backend)
            RB_UI3D_RenderToTexture(backend);
        var main = new PassState { Sink = this, Stencil = frameStencil_, Target = LuiRenderTargets.Frame };
        main.Viewport = new PixelRect(0, 0, displayWidth_, displayHeight_);
        main.SceneOrigin = (0, 0);
        if (TargetSize(LuiRenderTargets.Ui3d) != (0, 0))
            main.CodeImages[0x21] = LuiRenderTargets.Ui3d;
        RB_UI3D_SetShaderConstants(main, backend_);
        main.Begin(null);
        foreach (var (ui3d, execute) in commands_)
            if (ui3d == 0)
                execute(main);
    }

    // t6mp 00738e20 (server 008a6690): RB_UI3D_SetShaderConstants: ui3dUVSetup0..5 (code constants 0x9e..0xa3)
    // = the snapshot's uvSetup; without a snapshot (0, 0, fVar1, fVar1) with fVar1 = ACTOR_DEFAULT_FOV_COS. The main
    // view always has one (&data->rbUI3D is never null); a frame without R_UI3D_SetupBackendData is not retail.
    void RB_UI3D_SetShaderConstants(PassState state, LuiUI3DBackend? backend)
    {
        if (backend is null)
        {
            ReportOnce("no-ui3d-backend", "T6 front end: a frame ended without R_UI3D_SetupBackendData; ui3dUVSetup0..5 are unset");
            return;
        }
        for (int i = 0; i < 6; ++i)
            state.CodeConstants[(uint)(0x9e + i)] = backend.UvSetup[i];
    }

    // RB_ClearScreenCmd (engine 008b01f0): whichToClear & 4 clears the current colour target (ClearRenderTargetView:
    // the whole target, no viewport or scissor), & 3 its depth-stencil (the stencil to the command's value).
    void ExecuteClearScreen(PassState s, int whichToClear, Vector4 color, byte stencil)
    {
        if ((whichToClear & 4) != 0)
        {
            if (s.Target == LuiRenderTargets.Frame)
            {
                var c = Color.FromFloats(color.X, color.Y, color.Z, color.W);
                s.Output.Draws.Add(new LuiCanvasDraw
                {
                    Material = "<clear>",
                    Vertices =
                    [
                        new(new(0, 0), Vector2.Zero, c), new(new(displayWidth_, 0), Vector2.Zero, c),
                        new(new(displayWidth_, displayHeight_), Vector2.Zero, c), new(new(0, displayHeight_), Vector2.Zero, c),
                    ],
                    Indices = [0, 1, 2, 0, 2, 3],
                    Blend = BlendMode.Opaque,
                });
            }
            else
            {
                s.Begin(color);   // a new pass on the same target, cleared first
            }
        }
        if ((whichToClear & 2) != 0)
            s.Stencil.Clear(stencil);
    }

    // ---- quads ------------------------------------------------------------------------------------------------

    void Draw(PassState s, uint materialHeader, uint replacement, LuiUIQuads quads, byte stencilRef, bool stencilWrite)
    {
        var material = Material(materialHeader);
        if (stencilWrite)
        {
            WriteStencil(s, material, quads, stencilRef);
            return;
        }
        if (material.Problem is { } problem)
        {
            ReportOnce("material:" + material.Name, $"T6 front end: material {material.Describe()} is not drawn: {problem}");
            return;
        }
        if (!material.ColorWrite)
            return;   // no colour write and no stencil write: nothing visible
        if (material.AlphaTest == LuiAlphaTest.GreaterOrEqual128)
            ReportOnce("atest:" + material.Name, $"T6 front end: alpha test >= 128 of {material.Describe()} is not reproduced");
        else if (material.AlphaTest == LuiAlphaTest.GreaterThanZero &&
                 material.Blend is LuiBlendKind.Additive or LuiBlendKind.Opaque or LuiBlendKind.PremultipliedOver)
            ReportOnce("atest:" + material.Name,
                $"T6 front end: alpha test > 0 of {material.Describe()} is not reproduced (it discards zero-alpha pixels this blend would still write)");

        if (material.Special is { } special)
        {
            DrawSpecial(s, material, special, replacement, quads, stencilRef);
            return;
        }

        string? image = material.Image;
        if (replacement != 0)
        {
            if (!material.SamplesReplacedImage)
                ReportOnce("replace:" + material.Name,
                    $"T6 front end: DrawUIQuadsReplaceImage on {material.Describe()}, which samples no code image 0x1c");
            var textures = assets_.MaterialAt(replacement).Textures;
            image = textures.Count == 0 ? null : textures[0].ImageName;
        }
        else if (material.SamplesReplacedImage && image is null)
        {
            ReportOnce("replace-missing:" + material.Name,
                $"T6 front end: {material.Describe()} samples code image 0x1c outside DrawUIQuadsReplaceImage");
            return;
        }
        if (image is null)
            return;

        IReadOnlyList<PixelRect>? clips = Clips(s, stencilRef);
        if (clips is { Count: 0 })
            return;

        // Per-quad effective blend: a premultiplied-over quad with zero alpha is exactly ONE, ONE (dst + rgb).
        for (int first = 0; first < quads.QuadCount;)
        {
            var (blend, raw) = CanvasBlend(material.Blend, quads.Colors[first]);
            int last = first + 1;
            while (last < quads.QuadCount && CanvasBlend(material.Blend, quads.Colors[last]) == (blend, raw))
                ++last;
            var vertices = new List<UiVertex>((last - first) * 4);
            var indices = new List<int>((last - first) * 6);
            for (int q = first; q < last; ++q)
                AppendQuad(s, quads, q, VertexColor(material.Blend, blend, quads.Colors[q]), vertices, indices, material);
            if (indices.Count != 0)
            {
                s.Output.Draws.Add(new LuiCanvasDraw
                {
                    Material = material.Name,
                    Vertices = [.. vertices],
                    Indices = [.. indices],
                    Texture = new LuiTextureKey(image, material.Shader == LuiShaderKind.AlphaFont, raw),
                    Blend = blend,
                    Clips = clips,
                });
            }
            first = last;
        }
    }

    // A transcribed special shader: one UI-material draw of every quad with the GfxColor bytes as the vertex colour
    // (the sw4_2d vertex shader passes them through), the pass's constants as they are bound for this draw and its
    // images sampled raw (the shader sees the texels, not premultiplied colour).
    void DrawSpecial(PassState s, LuiMaterialState material, LuiSpecialBinding special, uint replacement, LuiUIQuads quads,
                     byte stencilRef)
    {
        if (replacement != 0 && !material.SamplesReplacedImage)
            ReportOnce("replace:" + material.Name,
                $"T6 front end: DrawUIQuadsReplaceImage on {material.Describe()}, which samples no code image 0x1c");
        if (SpecialInputs(s, material, special, replacement) is not { } inputs)
            return;
        IReadOnlyList<PixelRect>? clips = Clips(s, stencilRef);
        if (clips is { Count: 0 })
            return;
        var vertices = new List<UiVertex>(quads.QuadCount * 4);
        var indices = new List<int>(quads.QuadCount * 6);
        for (int q = 0; q < quads.QuadCount; ++q)
        {
            uint packed = quads.Colors[q];
            AppendQuad(s, quads, q, new Color((byte)packed, (byte)(packed >> 8), (byte)(packed >> 16), (byte)(packed >> 24)),
                vertices, indices, material);
        }
        if (indices.Count == 0)
            return;
        s.Output.Draws.Add(new LuiCanvasDraw
        {
            Material = material.Name,
            Vertices = [.. vertices],
            Indices = [.. indices],
            Clips = clips,
            SpecialMaterial = inputs,
        });
    }

    // R_SetupPass's argument binding for a transcribed special pass: code constants from the pass state (a code
    // constant no command or back-end statement set is reported), material / literal constants, material images and
    // code images (a render target, the DrawUIQuadsReplaceImage material's texture for 0x1c, or rgp.whiteImage where
    // the slot holds it).
    LuiMaterialDraw? SpecialInputs(PassState s, LuiMaterialState material, LuiSpecialBinding special, uint replacement = 0)
    {
        var constants = new float[special.ConstantRegisters * 4];
        foreach (var write in special.Constants)
        {
            if (write.Values is { } values)
            {
                values.CopyTo(constants, write.Register * 4 + write.Lane);
                continue;
            }
            if (write.Row != 0 || !s.CodeConstants.TryGetValue((uint)write.CodeConstant, out var value))
            {
                ReportOnce($"code-constant:{write.CodeConstant}:{material.Name}",
                    $"T6 front end: {material.Describe()} reads code constant {write.CodeConstant} row {write.Row}, " +
                    "which no render command has set; not drawn");
                return null;
            }
            constants[write.Register * 4] = value.X;
            constants[write.Register * 4 + 1] = value.Y;
            constants[write.Register * 4 + 2] = value.Z;
            constants[write.Register * 4 + 3] = value.W;
        }
        var textures = new LuiTextureKey[special.Textures.Count];
        for (int i = 0; i < textures.Length; ++i)
        {
            var texture = special.Textures[i];
            if (texture.CodeImage < 0)
            {
                textures[i] = new LuiTextureKey(texture.Image, false, true);
                continue;
            }
            if (texture.CodeImage == LuiMaterialState.ReplacedCodeImage)
            {
                if (replacement == 0)
                {
                    ReportOnce("replace-missing:" + material.Name,
                        $"T6 front end: {material.Describe()} samples code image 0x1c outside DrawUIQuadsReplaceImage");
                    return null;
                }
                var replacementTextures = assets_.MaterialAt(replacement).Textures;
                string? replacedImage = replacementTextures.Count == 0 ? null : replacementTextures[0].ImageName;
                if (replacedImage is null)
                    return null;
                textures[i] = new LuiTextureKey(replacedImage, false, true);
                continue;
            }
            if (texture.CodeImage == 10 && s.ResolvedSceneSnapshot is { } snapshot)
            {
                textures[i] = new LuiTextureKey("", false, true, OutputSnapshot: snapshot);
                continue;
            }
            if (!s.CodeImages.TryGetValue((uint)texture.CodeImage, out int? target))
            {
                ReportOnce($"code-image:{texture.CodeImage}:{material.Name}",
                    $"T6 front end: {material.Describe()} samples code image {texture.CodeImage}, which this pass has not set " +
                    "(R_TextureFromCodeError); not drawn");
                return null;
            }
            if (target == s.Target)
            {
                ReportOnce($"code-image-self:{material.Name}",
                    $"T6 front end: {material.Describe()} samples its own render target {target}; not drawn");
                return null;
            }
            textures[i] = target is { } rt ? new LuiTextureKey("", false, true, rt) : new LuiTextureKey("$white", false, true);
        }
        return new LuiMaterialDraw(special, constants, textures);
    }

    // The canvas pipeline premultiplies straight vertex colour and samples premultiplied textures, then blends
    // ONE/INVSRCALPHA (Alpha), ONE/ONE (Additive) or replaces (Opaque). Mapping of the retail blends onto it:
    //   SRCALPHA/INVSRCALPHA  -> Alpha, straight texture:             vc.rgb*t.rgb*vc.a*t.a over      (exact)
    //   SRCALPHA/ONE          -> Additive, straight texture:          dst += vc.rgb*t.rgb*vc.a*t.a    (exact)
    //   ONE/ONE               -> Additive, raw texture, vertex a 255: dst += vc.rgb*t.rgb             (exact)
    //   ONE/INVSRCALPHA       -> PremultipliedAlpha, raw texture      (exact up to the 8-bit un/re-premultiply of the
    //                            vertex colour); a zero-alpha quad is dst += vc.rgb*t.rgb -> Additive as ONE/ONE
    //   disabled / ONE/ZERO   -> Opaque, raw texture:                 vc.rgb*t.rgb                    (exact)
    static (BlendMode Blend, bool Raw) CanvasBlend(LuiBlendKind kind, uint color) => kind switch
    {
        LuiBlendKind.Alpha => (BlendMode.Alpha, false),
        LuiBlendKind.AlphaAdditive => (BlendMode.Additive, false),
        LuiBlendKind.Additive => (BlendMode.Additive, true),
        LuiBlendKind.PremultipliedOver => (color >> 24) == 0 ? (BlendMode.Additive, true) : (BlendMode.PremultipliedAlpha, true),
        LuiBlendKind.Opaque => (BlendMode.Opaque, true),
        _ => throw new InvalidOperationException($"blend {kind} has no canvas mapping"),
    };

    static Color VertexColor(LuiBlendKind kind, BlendMode blend, uint packed)
    {
        var c = new Color((byte)packed, (byte)(packed >> 8), (byte)(packed >> 16), (byte)(packed >> 24));
        return kind is LuiBlendKind.Additive || (kind is LuiBlendKind.PremultipliedOver && blend == BlendMode.Additive)
            ? c with { A = 255 }
            : c;
    }

    static IReadOnlyList<PixelRect>? Clips(PassState s, byte stencilRef)
    {
        List<PixelRect>? clips = null;
        if (stencilRef != 0)
            clips = s.Stencil.Passing(stencilRef, s.Viewport);
        if (s.Scissor is { } scissor)
        {
            clips = clips is null ? [scissor] : clips.Select(r => r.Intersect(scissor)).ToList();
            clips.RemoveAll(r => r.IsEmpty);
        }
        return clips;
    }

    void WriteStencil(PassState s, LuiMaterialState material, LuiUIQuads quads, byte value)
    {
        Span<Vector4> clip = stackalloc Vector4[4];
        Span<Vector2> p = stackalloc Vector2[4];
        for (int q = 0; q < quads.QuadCount; ++q)
        {
            if (!ProjectQuad(s, quads, q, clip, material))
                continue;
            for (int i = 0; i < 4; ++i)
                p[i] = ToScreen(s, clip[i]);
            const float Epsilon = 1e-3f;
            bool aligned = MathF.Abs(p[0].Y - p[1].Y) < Epsilon && MathF.Abs(p[2].Y - p[3].Y) < Epsilon &&
                           MathF.Abs(p[0].X - p[2].X) < Epsilon && MathF.Abs(p[1].X - p[3].X) < Epsilon;
            float x0 = MathF.Min(MathF.Min(p[0].X, p[1].X), MathF.Min(p[2].X, p[3].X));
            float x1 = MathF.Max(MathF.Max(p[0].X, p[1].X), MathF.Max(p[2].X, p[3].X));
            float y0 = MathF.Min(MathF.Min(p[0].Y, p[1].Y), MathF.Min(p[2].Y, p[3].Y));
            float y1 = MathF.Max(MathF.Max(p[0].Y, p[1].Y), MathF.Max(p[2].Y, p[3].Y));
            if (!aligned)
                ReportOnce("stencil-shape",
                    "T6 front end: a stencil mask that is not an axis-aligned screen rectangle is clipped to its screen bounds");
            var rect = PixelRect.Covered(x0, y0, x1, y1).Intersect(s.Viewport);
            if (s.Scissor is { } scissor)
                rect = rect.Intersect(scissor);
            s.Stencil.Write(rect, value);
        }
    }

    // Clip-space corners of quad q; false (reported) when a corner is at or behind the eye.
    bool ProjectQuad(PassState s, LuiUIQuads quads, int q, Span<Vector4> clip, LuiMaterialState material)
    {
        for (int i = 0; i < 4; ++i)
        {
            var xyz = quads.Xyz.Slice(q * 12 + i * 3, 3);
            clip[i] = Transform(s, xyz[0], xyz[1], xyz[2]);
            if (!(clip[i].W > 1e-6f))
            {
                ReportOnce("w:" + material.Name, $"T6 front end: a quad of {material.Describe()} has a corner behind the eye (w = {clip[i].W}, xyz = ({xyz[0]}, {xyz[1]}, {xyz[2]})); not drawn");
                return false;
            }
        }
        return true;
    }

    // (x, y, z, 1) * viewProjection (GfxViewParms row-major, D3D row-vector convention), or the 2D pixel projection.
    static Vector4 Transform(PassState s, float x, float y, float z)
    {
        if (!s.Perspective)
        {
            // R_Set2D's orthographic projection: viewport pixels, returned here as w = 1 "clip" in pixel units.
            return new Vector4(x, y, z, 1.0f);
        }
        var m = s.ViewProjection;
        return new Vector4(
            x * m[0] + y * m[4] + z * m[8] + m[12],
            x * m[1] + y * m[5] + z * m[9] + m[13],
            x * m[2] + y * m[6] + z * m[10] + m[14],
            x * m[3] + y * m[7] + z * m[11] + m[15]);
    }

    static Vector2 ToScreen(PassState s, Vector4 clip)
    {
        var viewport = s.Viewport;
        if (!s.Perspective)
            return new Vector2(viewport.X0 + clip.X, viewport.Y0 + clip.Y);
        float nx = clip.X / clip.W, ny = clip.Y / clip.W;
        return new Vector2(viewport.X0 + (nx * 0.5f + 0.5f) * viewport.Width,
                           viewport.Y0 + (0.5f - ny * 0.5f) * viewport.Height);
    }

    void AppendQuad(PassState s, LuiUIQuads quads, int q, Color color, List<UiVertex> vertices, List<int> indices,
                    LuiMaterialState material)
    {
        Span<Vector4> clip = stackalloc Vector4[4];
        if (!ProjectQuad(s, quads, q, clip, material))
            return;
        Span<Vector2> st = stackalloc Vector2[4];
        for (int i = 0; i < 4; ++i)
            st[i] = new Vector2(quads.St[q * 8 + i * 2], quads.St[q * 8 + i * 2 + 1]);

        float w0 = clip[0].W;
        bool affine = true;
        for (int i = 1; i < 4; ++i)
            affine &= MathF.Abs(clip[i].W - w0) <= 1e-6f * MathF.Abs(w0);
        // RB_DrawUIQuadsCmd: triangles (corner 2, 0, 3) and (3, 0, 1).
        ReadOnlySpan<int> triangles = [2, 0, 3, 3, 0, 1];
        if (affine)
        {
            int baseIndex = vertices.Count;
            for (int i = 0; i < 4; ++i)
                vertices.Add(new UiVertex(ToScreen(s, clip[i]), st[i], color));
            foreach (int corner in triangles)
                indices.Add(baseIndex + corner);
            return;
        }
        for (int t = 0; t < 2; ++t)
        {
            int a = triangles[t * 3], b = triangles[t * 3 + 1], c = triangles[t * 3 + 2];
            int baseIndex = vertices.Count;
            const int n = Subdivisions;
            // Row-major barycentric grid: i steps along a->b, j along a->c, i + j <= n.
            for (int j = 0; j <= n; ++j)
            {
                for (int i = 0; i + j <= n; ++i)
                {
                    float u = i / (float)n, v = j / (float)n;
                    var p = clip[a] + (clip[b] - clip[a]) * u + (clip[c] - clip[a]) * v;
                    var uv = st[a] + (st[b] - st[a]) * u + (st[c] - st[a]) * v;
                    vertices.Add(new UiVertex(ToScreen(s, p), uv, color));
                }
            }
            int Index(int i, int j) => baseIndex + j * (n + 1) - j * (j - 1) / 2 + i;
            for (int j = 0; j < n; ++j)
            {
                for (int i = 0; i + j < n; ++i)
                {
                    indices.Add(Index(i, j)); indices.Add(Index(i + 1, j)); indices.Add(Index(i, j + 1));
                    if (i + j + 1 < n)
                    {
                        indices.Add(Index(i + 1, j)); indices.Add(Index(i + 1, j + 1)); indices.Add(Index(i, j + 1));
                    }
                }
            }
        }
    }
}
