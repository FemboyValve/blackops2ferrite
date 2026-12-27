using System.Numerics;

namespace T6.Content.Lui;

// ============================================================================
// r_ui3d.obj's front-end half: the UI3D status (g_ui3dStatus, t6mp 043c7620), the six UI3D texture windows
// (g_ui3d_windows, t6mp 03607028, stride 0xa4: vp +0x00, scrPlace, normX/normY/normW/normH +0x8c..+0x98,
// numRenderCmds +0x9c, numRenderCmdsThatDrawsSomething +0xa0) and the per-frame backend snapshot
// (R_UI3D_SetupBackendData -> GfxUI3DBackend) the render thread composes the UI3D render target from. C#
// transcription of the t6mp bodies (disassembly; the server's gfx_d3d_r_ui3d.obj bodies agree statement for
// statement). The UI3D render targets themselves (gfxRenderTargets[0x11] $ui3d, [0x12] $ui3d_ping_pong,
// R_InitUI3DRenderTarget t6mp 0075d950: DXGI_FORMAT_R8G8B8A8_UNORM, the requested size, each with a depth-stencil)
// are the sink's (the renderer's): the status records the size and whether the ping-pong target exists.
//
// Not modelled: each window's ScreenPlacement (scrPlace, written by R_UI3D_SetupTextureWindow and by the frontend
// load's scrPlaceFull copy); only Engine.GetUI3DWindowAspectRatio / LUICoordsFromUI3DCoords (loud traps) read it.
// ============================================================================

/// <summary>GfxUI3DBackend (frontEndDataOut-&gt;rbUI3D): what the render thread reads to compose the UI3D windows.</summary>
public sealed class LuiUI3DBackend
{
    public readonly int[] RenderCmdCount = new int[6];
    public readonly int[] RenderCmdThatDrawsSomethingCount = new int[6];
    /// <summary>viewport[window]: x, y, width, height in UI3D render-target pixels.</summary>
    public readonly (int X, int Y, int Width, int Height)[] Viewport = new (int, int, int, int)[6];
    /// <summary>uvSetup[window] = (normW, normH, normX, normY): the code constants ui3dUVSetup0..5 (0x9e..0xa3).</summary>
    public readonly Vector4[] UvSetup = new Vector4[6];
    public int TotalRenderCmds;
    public int TotalRenderCmdsThatDrawsSomething;
    public float BlurRadius;

    /// <summary>g_ui3dStatus (renderer state the back end reads with the snapshot): the UI3D render target's size,
    /// whether the ping-pong target exists and whether the status is initialized.</summary>
    public int TargetWidth, TargetHeight;
    public bool HasPingPongBuffer, Initialized;
}

internal static partial class Lui
{
    /// <summary>g_ui3dStatus (t6mp 043c7620): initialized +0, rendering +1, width +4, height +8, pmemLocation +0xc,
    /// hasPingPongBuffer +0x10, blurRadius +0x14.</summary>
    public static class g_ui3dStatus
    {
        public static bool initialized;
        public static int width, height, pmemLocation;
        public static bool hasPingPongBuffer;
        public static float blurRadius;
    }

    /// <summary>One g_ui3d_windows entry (t6mp 03607028, stride 0xa4).</summary>
    public sealed class GfxUI3DWindow
    {
        public (int X, int Y, int Width, int Height) vp;
        public float normX, normY, normW, normH;
        public int numRenderCmds, numRenderCmdsThatDrawsSomething;
    }

    /// <summary>g_ui3d_windows (t6mp 03607028).</summary>
    public static readonly GfxUI3DWindow[] g_ui3d_windows = [new(), new(), new(), new(), new(), new()];

    /// <summary>gRenderCmdDrawsSomething (t6mp 01064be0, uchar[33]; the server's 00bb31cc holds the same bytes).</summary>
    static ReadOnlySpan<byte> gRenderCmdDrawsSomething =>
    [
        0, 0, 0, 0, 0, 1, 0, 0, 0, 1, 0, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 0, 1, 0,
    ];

    // The window counters of R_GetCommandBuffer (t6mp 0070fa70): a command recorded inside window top 0..5
    // (0070fb05: cmp esi, 5; ja) counts, and counts as drawing something by gRenderCmdDrawsSomething[id].
    static void R_CountUi3dCommand(int renderCmd)
    {
        int top = g_ui3dStack_size != 0 ? g_ui3dStack_stack[g_ui3dStack_size - 1] : -1;
        if ((uint)top <= 5)
        {
            g_ui3d_windows[top].numRenderCmds = g_ui3d_windows[top].numRenderCmds + 1;
            g_ui3d_windows[top].numRenderCmdsThatDrawsSomething =
                g_ui3d_windows[top].numRenderCmdsThatDrawsSomething + gRenderCmdDrawsSomething[renderCmd];
        }
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 00738630: R_UI3D_OnetimeInit(width, height, pmemLocation, allocatePingPongBuffer) (server 008a5f20). The
    // status records the size, R_InitUI3DRenderTarget (0075d950) creates $ui3d (and $ui3d_ping_pong) at that size
    // (the sink's render targets), the blur radius is zeroed, the status marked initialized and every window set up
    // empty (R_UI3D_SetupTextureWindow(i, 0, 0, 0, 0)).
    // ---------------------------------------------------------------------------------------------------------
    public static void R_UI3D_OnetimeInit(int width, int height, int pmemLocation, bool allocatePingPongBuffer)
    {
        g_ui3dStatus.width = width;
        g_ui3dStatus.height = height;
        g_ui3dStatus.pmemLocation = pmemLocation;
        g_ui3dStatus.hasPingPongBuffer = allocatePingPongBuffer;
        g_ui3dStatus.blurRadius = 0.0f;
        g_ui3dStatus.initialized = true;
        for (int windowIndex = 0; windowIndex < 6; ++windowIndex)
            R_UI3D_SetupTextureWindow(windowIndex, 0.0f, 0.0f, 0.0f, 0.0f);
    }

    // R_InitUI3DRenderTarget / R_InitSizedRenderTargetImage (0075d950 / 0075c540): the target is at least 1x1.
    static int R_UI3DTargetWidth => g_ui3dStatus.width > 1 ? g_ui3dStatus.width : 1;
    static int R_UI3DTargetHeight => g_ui3dStatus.height > 1 ? g_ui3dStatus.height : 1;

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 00738ba0: R_UI3D_SetupTextureWindow(windowIndex, normX, normY, normWidth, normHeight) (server 008a6440).
    // Windows above 5 (unsigned) are ignored. x and y clamp to [0, 1] (x - 1 >= 0 -> 1; -x >= 0 -> 0), the width
    // and height to what is left ((1 - x) - w >= 0 keeps w; a negative remainder is 0); the viewport is the
    // truncated (cvttss2si) products with the status size; norm* are those fractions scaled by status size over the
    // $ui3d target size.
    // ---------------------------------------------------------------------------------------------------------
    public static void R_UI3D_SetupTextureWindow(int windowIndex, float normX, float normY, float normWidth, float normHeight)
    {
        if ((uint)windowIndex > 5)
            return;
        float x = normX - 1.0f >= 0.0f ? 1.0f : normX;
        if (-normX >= 0.0f)
            x = 0.0f;
        float y = normY - 1.0f >= 0.0f ? 1.0f : normY;
        if (-normY >= 0.0f)
            y = 0.0f;
        float w = 1.0f - x;
        if (w - normWidth >= 0.0f)
            w = normWidth;
        if (!(w >= 0.0f))
            w = 0.0f;
        float h = 1.0f - y;
        if (h - normHeight >= 0.0f)
            h = normHeight;
        if (!(h >= 0.0f))
            h = 0.0f;
        var window = g_ui3d_windows[windowIndex];
        float width = g_ui3dStatus.width, height = g_ui3dStatus.height;
        int vpWidth = Cvttss2si(width * w), vpHeight = Cvttss2si(height * h);
        window.vp = (Cvttss2si(width * x), Cvttss2si(height * y), vpWidth, vpHeight);
        float sx = width / R_UI3DTargetWidth, sy = height / R_UI3DTargetHeight;
        window.normX = sx * x;
        window.normY = sy * y;
        window.normW = sx * w;
        window.normH = sy * h;
    }

    // cvttss2si: truncation; NaN and out-of-range give 0x80000000.
    static int Cvttss2si(float value) =>
        float.IsNaN(value) || value >= 2147483648.0f || value < -2147483648.0f ? int.MinValue : (int)value;

    // t6mp 00738620: R_UI3D_SetBlurRadius (g_ui3dStatus.blurRadius; the sink is told of the store).
    public static void R_UI3D_SetBlurRadius(float radius)
    {
        g_ui3dStatus.blurRadius = radius;
        Sink.SetUI3DBlurRadius(radius);
    }

    // t6mp 00738610: R_UI3D_ViewportFromTextureWindow (&g_ui3d_windows[window].vp).
    public static (int X, int Y, int Width, int Height) R_UI3D_ViewportFromTextureWindow(int window) =>
        g_ui3d_windows[window].vp;

    // t6mp 00738710 (descriptive; SCR_DrawScreenField's first statements, the server inlines them at 004e9c9f):
    // g_ui3dStack.size = 0 and every window's two command counters zeroed.
    public static void R_UI3D_BeginFrame_desc()
    {
        g_ui3dStack_size = 0;
        foreach (var window in g_ui3d_windows)
        {
            window.numRenderCmds = 0;
            window.numRenderCmdsThatDrawsSomething = 0;
        }
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 007388d0: R_UI3D_SetupBackendData(&frontEndDataOut->rbUI3D) (server 008a6170), SCR_DrawScreenField's last
    // statement: each window's two counters and viewport, the totals, the blur radius and uvSetup[i] = (normW,
    // normH, normX, normY). The snapshot goes to the sink (the renderer), with the status the back end reads.
    // ---------------------------------------------------------------------------------------------------------
    public static void R_UI3D_SetupBackendData()
    {
        var backend = new LuiUI3DBackend();
        for (int i = 0; i < 6; ++i)
        {
            var window = g_ui3d_windows[i];
            backend.RenderCmdCount[i] = window.numRenderCmds;
            backend.RenderCmdThatDrawsSomethingCount[i] = window.numRenderCmdsThatDrawsSomething;
            backend.Viewport[i] = window.vp;
            backend.TotalRenderCmds += window.numRenderCmds;
            backend.TotalRenderCmdsThatDrawsSomething += window.numRenderCmdsThatDrawsSomething;
            backend.UvSetup[i] = new Vector4(window.normW, window.normH, window.normX, window.normY);
        }
        backend.BlurRadius = g_ui3dStatus.blurRadius;
        backend.TargetWidth = R_UI3DTargetWidth;
        backend.TargetHeight = R_UI3DTargetHeight;
        backend.HasPingPongBuffer = g_ui3dStatus.hasPingPongBuffer;
        backend.Initialized = g_ui3dStatus.initialized;
        Sink.SetupUI3DBackend(backend);
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 007386b0: R_UI3D_Shutdown (server 008a5fa0): an initialized status is marked uninitialized, the wait for
    // the render thread's rendering flag (043c7621, Sleep(1) loop; the sink renders on the caller's thread, so it
    // is never set here), R_ShutdownUI3DRenderTarget(hasPingPongBuffer) (0075d9c0: the sink's targets), then
    // hasPingPongBuffer = 0, blurRadius = 0, initialized = 0.
    // ---------------------------------------------------------------------------------------------------------
    public static void R_UI3D_Shutdown()
    {
        if (!g_ui3dStatus.initialized)
            return;
        g_ui3dStatus.initialized = false;
        g_ui3dStatus.hasPingPongBuffer = false;
        g_ui3dStatus.blurRadius = 0.0f;
    }
}
