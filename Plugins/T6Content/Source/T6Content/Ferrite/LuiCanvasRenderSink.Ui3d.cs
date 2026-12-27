using System.Numerics;
using Ferrite.Managed;
using T6.Content.Lui;

namespace T6.Content.FerriteUi;

// ============================================================================
// The render thread's UI3D composition, transcribed from t6mp (disassembly; the server's gfx_d3d_r_ui3d.obj /
// rb_imagefilter.obj / rb_backend.obj bodies in E:\GitHub\BlackOps2\Engine\Modules agree unless noted):
//   RB_UI3D_RenderToTexture 00739140 (server 008a69b0), RB_UI3D_GetValidWindows (server 008a68d0, inlined in t6mp),
//   RB_FullScreenFilter 00740900 (008adcc0), RB_DrawFullScreenColoredQuadOrTri 00740650 (008ada10),
//   RB_DrawStretchPic 0073ffe0 (008ad3c0), RB_TessAddQuadIndices (008b...: (3,0,2)(2,0,1)),
//   RB_GaussianFilter 007715b0 (008df8d0), RB_GenerateGaussianFilterChain 00770ec0 (008df1d0),
//   RB_GenerateGaussianFilter1D 00770b90 (008deea0), RB_GaussianFilterPoints1D 00770920 (008dec30),
//   RB_SetupFilterPass 007710c0 (008df420).
// The render targets are the painter's Ferrite canvas render targets (docs/csharp_scripting.md "UI render targets"),
// the passes' materials the zone's code materials (R_Init's rgp: feedbackreplace, feedbackblend,
// filter_symmetric_1..8), drawn through their transcribed shaders (LuiSpecialShaders) with the code constants and
// code images this back end sets.
// Loud traps (not reached by the UI3D blur, whose source $post_effect_src and destination $pingpong_0 have the same
// size and whose radius is at least 2.5): RB_GenerateGaussianFilter2D (00770d20: the chain's resampling first pass and
// its closing 2D pass) and the single-pass in-place R_Resolve.
// ============================================================================
internal sealed partial class LuiCanvasRenderSink
{
    /// <summary>A GfxImageFilterPass (t6mp stride 0x9c): material +0, srcWidth/srcHeight (float) +4/+8,
    /// dstWidth/dstHeight (int) +0xc/+0x10, tapHalfCount +0x14, tapOffsetsAndWeights[8] +0x18, src/dst ids +0x98/+0x99.</summary>
    sealed class GfxImageFilterPass
    {
        public string Material = "";
        public float SrcWidth, SrcHeight;
        public int DstWidth, DstHeight, TapHalfCount;
        public readonly Vector4[] TapOffsetsAndWeights = new Vector4[8];
        public int Src, Dst;
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 00739140: RB_UI3D_RenderToTexture(cmds, rbUI3D, input) (server 008a69b0). With commands in some window that
    // draw something and at least one valid window: a fresh source state, the $ui3d target (R_SetRenderTargetSize /
    // R_SetRenderTarget 0x11) cleared to (0, 0, 0, 0) (ClearRenderTargetView), and for each valid window in order: the
    // scissor enabled on the window's viewport, sceneViewport = that viewport, view mode 2D with the window viewport
    // (R_GetViewport / R_CmdBufSet2D), then RB_ExecuteRenderCommandsLoop over the commands of that window (which sets
    // codeImages[0x21] = $ui3d). The scissor is disabled after. A blur radius > 0 with a $ui3d_ping_pong of the same
    // size blurs the result: radius < 2.5 (00c1bf8c) keeps 2.5 and fades the blend alpha to
    // fistp(radius * 0.4f * 255.0f + 2^-30) (00d2b35c, 00c26de8, 00c085f8); $post_effect_src (0xb) gets $ui3d through
    // feedbackreplace (RB_FullScreenFilter), RB_GaussianFilter(radius, radius, 0xb, 9, 0xa) blurs it into
    // $pingpong_0, and $pingpong_0 is blended back over $ui3d with feedbackblend and that colour.
    // g_ui3dStatus.initialized is tested inside (the rendering flag it brackets belongs to the separate render thread).
    // ---------------------------------------------------------------------------------------------------------
    void RB_UI3D_RenderToTexture(LuiUI3DBackend backend)
    {
        Span<int> valid = stackalloc int[6];
        int count;
        if (!(backend.TotalRenderCmds > 0 && backend.TotalRenderCmdsThatDrawsSomething > 0) ||
            (count = RB_UI3D_GetValidWindows(backend, valid)) == 0 || !backend.Initialized)
            return;
        var state = new PassState { Sink = this, Stencil = ui3dStencil_, Target = LuiRenderTargets.Ui3d };
        R_SetRenderTarget(state, LuiRenderTargets.Ui3d, Vector4.Zero);
        for (int i = 0; i < count; ++i)
        {
            int window = valid[i];
            var vp = backend.Viewport[window];
            var rect = new PixelRect(vp.X, vp.Y, vp.X + vp.Width, vp.Y + vp.Height);
            state.Scissor = rect;
            state.SceneOrigin = (vp.X, vp.Y);
            state.Viewport = rect;
            state.Perspective = false;
            state.CodeImages[0x21] = LuiRenderTargets.Ui3d;   // RB_ExecuteRenderCommandsLoop (engine 008b6860)
            byte header = (byte)(window | 0x80);
            foreach (var (ui3d, execute) in commands_)
                if (ui3d == header)
                    execute(state);
        }
        state.Scissor = null;

        float radius = backend.BlurRadius;
        var (width, height) = TargetSize(LuiRenderTargets.Ui3d);
        if (0.0f < radius && TargetSize(LuiRenderTargets.Ui3dPingPong) == (width, height))
        {
            uint color = 0xffffffff;
            if (2.5f > radius)
            {
                float scaled = radius * 0.4f;
                scaled = scaled * 255.0f;
                // fld dword; fadd qword 2^-30; fistp (round to nearest even): exact in double for |scaled| <= 255.
                int alpha = (int)Math.Round((double)scaled + 9.313225746154785e-10, MidpointRounding.ToEven);
                color = (uint)(alpha & 0xff) << 24 | 0x00ffffffu;
                radius = 2.5f;
            }
            R_SetRenderTarget(state, LuiRenderTargets.PostEffectSrc, null);
            state.CodeImages[8] = LuiRenderTargets.Ui3d;
            RB_FullScreenFilter(state, "feedbackreplace");
            RB_GaussianFilter(state, radius, radius, LuiRenderTargets.PostEffectSrc, LuiRenderTargets.PingPong0, LuiRenderTargets.PingPong1);
            R_SetRenderTarget(state, LuiRenderTargets.Ui3d, null);
            state.CodeImages[8] = LuiRenderTargets.PingPong0;
            RB_DrawFullScreenColoredQuadOrTri(state, "feedbackblend", color);
        }
    }

    // server 008a68d0: RB_UI3D_GetValidWindows: the windows, in index order, with commands that draw something and a
    // positive viewport.
    static int RB_UI3D_GetValidWindows(LuiUI3DBackend backend, Span<int> valid)
    {
        int count = 0;
        for (int i = 0; i < 6; ++i)
        {
            if (0 < backend.RenderCmdCount[i] && 0 < backend.RenderCmdThatDrawsSomethingCount[i] &&
                0 < backend.Viewport[i].Height && 0 < backend.Viewport[i].Width)
                valid[count++] = i;
        }
        return count;
    }

    // R_SetRenderTargetSize + R_SetRenderTarget (+ R_Set2D / the 2D view the filter helpers establish): the target, its
    // full viewport, 2D, no scissor; clear = ClearRenderTargetView first.
    void R_SetRenderTarget(PassState state, int target, Vector4? clear)
    {
        var (width, height) = TargetSize(target);
        state.Target = target;
        state.Viewport = new PixelRect(0, 0, width, height);
        state.SceneOrigin = (0, 0);
        state.Scissor = null;
        state.Perspective = false;
        state.Begin(clear);
    }

    // t6mp 00740900: RB_FullScreenFilter(material): consts[0x55] = (0, 0, 1, 1) when different, then
    // RB_DrawFullScreenColoredQuadOrTri(material, 0xffffffff).
    void RB_FullScreenFilter(PassState state, string material)
    {
        state.CodeConstants[0x55] = new Vector4(0.0f, 0.0f, 1.0f, 1.0f);
        RB_DrawFullScreenColoredQuadOrTri(state, material, 0xffffffff);
    }

    // t6mp 00740650: RB_DrawFullScreenColoredQuadOrTri(material, color): view mode 2D, then
    // RB_DrawStretchPic(material, 0, 0, renderTargetWidth, renderTargetHeight, 0, 0, 1, 1, color) and the tess flush.
    void RB_DrawFullScreenColoredQuadOrTri(PassState state, string material, uint color)
    {
        var (width, height) = TargetSize(state.Target);
        RB_DrawStretchPic(state, material, 0.0f, 0.0f, width, height, 0.0f, 0.0f, 1.0f, 1.0f, color);
    }

    // t6mp 0073ffe0: RB_DrawStretchPic(material, x, y, w, h, s0, t0, s1, t1, color): technique 2, vertices (x, y)
    // (s0, t0), (x + w, y) (s1, t0), (x + w, y + h) (s1, t1), (x, y + h) (s0, t1), one colour, indices (3,0,2)(2,0,1)
    // (RB_TessAddQuadIndices); drawn in the 2D view of the current target (pixel coordinates).
    void RB_DrawStretchPic(PassState state, string materialName, float x, float y, float w, float h,
                           float s0, float t0, float s1, float t1, uint color)
    {
        uint header = assets_.RegisterMaterial(materialName).Header;
        var material = Material(header);
        if (material.Problem is { } problem || material.Special is not { } special)
        {
            ReportOnce("material:" + material.Name, $"T6 front end: back-end material {material.Describe()} is not drawn: " +
                                                    (material.Problem ?? "it is not a transcribed special shader"));
            return;
        }
        if (SpecialInputs(state, material, special) is not { } inputs)
            return;
        var c = new Color((byte)color, (byte)(color >> 8), (byte)(color >> 16), (byte)(color >> 24));
        float x1 = x + w, y1 = y + h;
        var origin = new Vector2(state.Viewport.X0, state.Viewport.Y0);
        state.Output.Draws.Add(new LuiCanvasDraw
        {
            Material = material.Name,
            Vertices =
            [
                new(origin + new Vector2(x, y), new(s0, t0), c), new(origin + new Vector2(x1, y), new(s1, t0), c),
                new(origin + new Vector2(x1, y1), new(s1, t1), c), new(origin + new Vector2(x, y1), new(s0, t1), c),
            ],
            Indices = [3, 0, 2, 2, 0, 1],
            SpecialMaterial = inputs,
        });
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 007715b0: RB_GaussianFilter(radiusX, radiusY, src, dst, tmp) (server 008df8d0). The chain is generated for
    // the source and destination sizes; the pass targets alternate so that the last pass lands in dst
    // (0077163c..0077169e): one pass writes dst (tmp when src == dst); an odd count starts with dst, then tmp, dst, ...;
    // an even count starts with tmp. Every
    // pass: RB_SetupFilterPass, the pass's target with its viewport and 2D view, codeImages[8] = the pass source,
    // RB_DrawStretchPic(pass material, 0, 0, dstWidth, dstHeight, 0, 0, 1, 1, 0xffffffff). A resampling first pass
    // (different sizes) and the single in-place pass's R_Resolve are loud traps (see the file header).
    // ---------------------------------------------------------------------------------------------------------
    void RB_GaussianFilter(PassState state, float radiusX, float radiusY, int src, int dst, int tmp)
    {
        var (srcWidth, srcHeight) = TargetSize(src);
        var (dstWidth, dstHeight) = TargetSize(dst);
        var passes = new GfxImageFilterPass[32];
        for (int i = 0; i < passes.Length; ++i)
            passes[i] = new GfxImageFilterPass();
        int count = RB_GenerateGaussianFilterChain(radiusX, radiusY, srcWidth, srcHeight, dstWidth, dstHeight, passes);
        int cl, dl;
        if (count == 1)
        {
            cl = src;
            dl = src == dst ? tmp : dst;
        }
        else if ((count & 1) != 0)
        {
            cl = tmp;
            dl = dst;
        }
        else
        {
            cl = dst;
            dl = tmp;
        }
        passes[0].Src = src;
        passes[0].Dst = dl;
        for (int i = 1; i < count; ++i)
        {
            int previousCl = cl;
            cl = dl;
            passes[i].Src = cl;
            passes[i].Dst = previousCl;
            dl = previousCl;
        }
        if (srcWidth != dstWidth || srcHeight != dstHeight)
            throw new Hks.HksTrapException(0x007716bd, "RB_GaussianFilter: the resampling first pass (source and destination sizes differ) is not transcribed");
        for (int i = 0; i < count; ++i)
        {
            var pass = passes[i];
            RB_SetupFilterPass(state, pass);
            R_SetRenderTarget(state, pass.Dst, null);
            state.CodeImages[8] = pass.Src;
            RB_DrawStretchPic(state, pass.Material, 0.0f, 0.0f, dstWidth, dstHeight, 0.0f, 0.0f, 1.0f, 1.0f, 0xffffffff);
        }
        if (count == 1 && src == dst)
            throw new Hks.HksTrapException(0x007715b0, "RB_GaussianFilter: the single in-place pass's R_Resolve is not transcribed");
    }

    // t6mp 007710c0: RB_SetupFilterPass: consts[0x1a + i] = tapOffsetsAndWeights[i] (filterTap0..7), i = 0..7.
    static void RB_SetupFilterPass(PassState state, GfxImageFilterPass pass)
    {
        for (int i = 0; i < 8; ++i)
            state.CodeConstants[(uint)(0x1a + i)] = pass.TapOffsetsAndWeights[i];
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 00770ec0: RB_GenerateGaussianFilterChain(radiusX, radiusY, srcWidth, srcHeight, dstWidth, dstHeight, passes)
    // (server 008df1d0). Resampling (different sizes) opens with a 2D pass (trap, see the file header). Then while
    // either radius is at least 0.3295051 (00d33b50): radii within 0.3295051 of each other whose mean is at most
    // 1.3895605 (00d33b54) close with a 2D pass (trap); else the larger radius (Y when radiusX <= radiusY) gets a 1D
    // pass along its axis: at most 6.4977503 (00d33b48) is taken whole (that radius, then 0), above it 6.4977503 with
    // the rest sqrt(r * r - 42.22076) (00d33b4c) left; at most 32 passes.
    // ---------------------------------------------------------------------------------------------------------
    static int RB_GenerateGaussianFilterChain(float radiusX, float radiusY, int srcWidth, int srcHeight, int dstWidth,
                                              int dstHeight, GfxImageFilterPass[] passes)
    {
        const float Threshold = 0.3295051157474518f;      // 00d33b50
        const float MaxMean = 1.3895604610443115f;        // 00d33b54
        const float MaxRadius = 6.497750282287598f;       // 00d33b48
        const float MaxRadiusSquared = 42.220760345458984f; // 00d33b4c
        Span<int> res = [dstWidth, dstHeight];
        int count = 0;
        if (srcWidth != dstWidth || srcHeight != dstHeight)
            throw new Hks.HksTrapException(0x00770efb, "RB_GenerateGaussianFilterChain: the resampling 2D pass (RB_GenerateGaussianFilter2D 00770d20) is not transcribed");
        while (true)
        {
            // 00770fc3..00770fe0: comiss radiusX, 0.3295 (jae continues); comiss radiusY, 0.3295 (jb returns; both
            // branches treat an unordered compare as below).
            if (!(radiusX >= Threshold) && !(radiusY >= Threshold))
                return count;
            float difference = MathF.Abs(radiusX - radiusY);
            if (Threshold > difference && MaxMean >= (radiusX + radiusY) * 0.5f)
                throw new Hks.HksTrapException(0x00771092, "RB_GenerateGaussianFilterChain: the closing 2D pass (RB_GenerateGaussianFilter2D 00770d20) is not transcribed");
            float radius;
            int axis;
            if (radiusX > radiusY)
            {
                if (MaxRadius > radiusX)
                {
                    radius = radiusX;
                    radiusX = 0.0f;
                }
                else
                {
                    radiusX = MathF.Sqrt(radiusX * radiusX - MaxRadiusSquared);
                    radius = MaxRadius;
                }
                axis = 0;
            }
            else
            {
                if (MaxRadius >= radiusY)
                {
                    radius = radiusY;
                    radiusY = 0.0f;
                }
                else
                {
                    radiusY = MathF.Sqrt(radiusY * radiusY - MaxRadiusSquared);
                    radius = MaxRadius;
                }
                axis = 1;
            }
            RB_GenerateGaussianFilter1D(radius, res, axis, passes[count]);
            ++count;
            if (count >= 0x20)
                return count;
        }
    }

    // t6mp 00770b90: RB_GenerateGaussianFilter1D(radius, res, axis, pass): RB_GaussianFilterPoints1D(radius,
    // res[axis], res[axis], 8, offsets, weights); the material rgp.symmetricFilterMaterial[taps - 1] (035cf2e0:
    // filter_symmetric_<taps>); tap i = (offset along the axis, 0, 0, weight); srcWidth = srcHeight = 1.0,
    // dstWidth/dstHeight = res.
    static void RB_GenerateGaussianFilter1D(float radius, ReadOnlySpan<int> res, int axis, GfxImageFilterPass pass)
    {
        Span<float> offsets = stackalloc float[8];
        Span<float> weights = stackalloc float[8];
        int taps = RB_GaussianFilterPoints1D(radius, res[axis], res[axis], 8, offsets, weights);
        pass.TapHalfCount = taps;
        pass.Material = $"filter_symmetric_{taps}";
        for (int tap = 0; tap < 8; ++tap)
        {
            var value = new Vector4(0.0f, 0.0f, 0.0f, weights[tap]);
            if (axis == 0)
                value.X = offsets[tap];
            else
                value.Y = offsets[tap];
            pass.TapOffsetsAndWeights[tap] = value;
        }
        pass.SrcWidth = 1.0f;
        pass.SrcHeight = 1.0f;
        pass.DstWidth = res[0];
        pass.DstHeight = res[1];
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 00770920: RB_GaussianFilterPoints1D(pixels, srcRes, dstRes, tapLimit, tapOffsets, tapWeights) (server
    // 008dec30). The sample base is 0 when fistp((float)src / dst + 2^-30) is odd, else 0.5 (00bd2234); k = -0.5 /
    // (pixels * pixels) (00c26308). Tap i pairs the positions x0 = 2i + base and x1 = 2i + 1 + base: w0 = expf((x0 * k)
    // * x0), w1 = expf((x1 * k) * x1), w0 halved for tap 0 at base 0; weight = w1 + w0; offset = ((x1 + x0) * 0.5) / src
    // when the weight is exactly 0, else (w1 * x1 + w0 * x0) / (weight * src). A total at most 0.001 (00c5693c) gives
    // one tap of weight 0.5; otherwise every weight is scaled by 0.5 / total, and from the last tap down a weight below
    // 0.01 (00bd0728) sets the count to its index + 1.
    // expf is __libm_sse2_expf (0xa7be12): the double-precision exponential rounded to float here (OPEN ITEM: last-ulp
    // agreement with the CRT's routine, as for HksTm's powf).
    // ---------------------------------------------------------------------------------------------------------
    static int RB_GaussianFilterPoints1D(float pixels, int srcRes, int dstRes, int tapLimit, Span<float> tapOffsets,
                                         Span<float> tapWeights)
    {
        float src = srcRes;
        float ratio = src / (float)dstRes;
        int rounded = (int)Math.Round((double)ratio + 9.313225746154785e-10, MidpointRounding.ToEven);
        float baseOffset = (rounded & 1) != 0 ? 0.0f : 0.5f;
        float k = -0.5f / (pixels * pixels);
        float total = 0.0f;
        for (int i = 0; i < tapLimit; ++i)
        {
            float x0 = (float)(i * 2) + baseOffset;
            float x1 = (float)(i * 2 + 1) + baseOffset;
            float w0 = Expf(x0 * k * x0);
            float w1 = Expf(x1 * k * x1);
            if (i == 0 && baseOffset == 0.0f)
                w0 = w0 * 0.5f;
            float weight = w1 + w0;
            tapWeights[i] = weight;
            float offset = weight == 0.0f
                ? (x1 + x0) * 0.5f / src
                : (w1 * x1 + w0 * x0) / (weight * src);
            tapOffsets[i] = offset;
            total = weight + total;
        }
        if (0.001f >= total || tapLimit <= 0)
        {
            tapWeights[0] = 0.5f;
            return 1;
        }
        float scale = 0.5f / total;
        int count = tapLimit;
        for (int j = tapLimit - 1; j >= 0; --j)
        {
            float w = tapWeights[j] * scale;
            tapWeights[j] = w;
            if (0.01f > w)
                count = j + 1;
        }
        return count;
    }

    static float Expf(float x) => (float)Math.Exp(x);
}
