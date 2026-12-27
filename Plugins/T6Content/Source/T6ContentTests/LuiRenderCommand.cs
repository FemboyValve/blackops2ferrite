using System.Numerics;
using T6.Content.Hks;
using T6.Content.Loader;
using T6.Content.Lui;
using T6.Content.LuiCod;

/// <summary>
/// T6ContentTests lui-render: checks of LUI part 2 (Source/T6Content/Lui: LuiLayout, LuiAnim, LuiRender*, LuiQuadCache,
/// LuiFrame, LuiClientHooks, LuiElementFrontendExtra; the reference's lui_layout.cpp, lui_anim.cpp, lui_render.cpp,
/// lui_quadcache.cpp, lui_frame.cpp, lui_client_hooks.cpp, lui_element_frontend_extra.cpp).
///   lui-render math   the layout / animation / colour / render-walk math on hand-built elements in an emulated
///                     address space, each result against the reference formula evaluated independently here
///   lui-render text   LUI_Interface_DrawText's glyph quads (single line, ^ colour codes, word wrap with the three
///                     alignments) on a synthetic Font_s, against the reference glyph formulas
///   lui-render frame &lt;install&gt; [--frames N]
///                     the retail front end through LuiCodHost (startup zones, LUIExtra, front-end zones, CL_InitUI,
///                     UI_SetActiveMenu(1)), then N frames (default 3) recorded: per frame the element count and every
///                     DrawUIQuads with its material name; checks the reference's golden target "frame 2 builds MainMenu
///                     with 49 elements and 14 DrawUIQuads (lui_bkg, menu_mp_title_screen, labels)"
/// Every failed check prints FAIL; the exit code is the failure count (0 = pass).
/// </summary>
internal static class LuiRenderCommand
{
    static int failures_;

    // Scratch memory for hand-built elements (outside every t6mp block).
    const uint Scratch = 0x05000000;
    const uint ScratchSize = 0x10000;

    public static int Run(string[] args)
    {
        failures_ = 0;
        switch (args.Length == 0 ? "" : args[0])
        {
            case "math":
                RunHeadless(MathChecks);
                break;
            case "text":
                RunHeadless(TextChecks);
                break;
            case "frame" when args.Length >= 2:
                FrameChecks(args[1], args.Length >= 4 && args[2] == "--frames" ? int.Parse(args[3]) : 3);
                break;
            default:
                Console.Error.WriteLine("usage: T6ContentTests lui-render math|text|frame <install> [--frames N]");
                return 2;
        }
        Console.WriteLine(failures_ == 0 ? "lui-render: PASS" : $"lui-render: {failures_} FAIL");
        return failures_;
    }

    static void Check(bool ok, string what)
    {
        if (!ok)
        {
            failures_++;
            Console.WriteLine($"FAIL {what}");
        }
    }

    static void CheckF(float actual, float expected, string what)
    {
        // Bit-exact: the port must evaluate the reference formulas in the same float order.
        bool ok = BitConverter.SingleToInt32Bits(actual) == BitConverter.SingleToInt32Bits(expected);
        Check(ok, $"{what}: {actual:R} != {expected:R}");
    }

    static void RunHeadless(Action<HksMemory, SyntheticZone, LuiRenderRecordingSink> body)
    {
        var mem = new HksMemory();
        var vm = new HksVm(mem);
        var zone = new SyntheticZone();
        var sink = new LuiRenderRecordingSink();
        var dvars = new Dvars();
        dvars.RegisterLuiDvars(0);
        Lui.LUI_RegisterPart2EngineDvars(dvars);
        Lui.Assets = zone;
        Lui.RenderSink = sink;
        Lui.RenderHost = new TestRenderHost();
        using var d = dvars.Enter();
        using var e = new LuiCodEngine().Enter();
        using var v = vm.Enter();
        Lui.LUI_MapGlobals(mem);
        LuiCod.LUI_CoD_MapGlobals(mem);
        mem.Map(Scratch, ScratchSize, "lui-render test elements");
        mem.W32(LuiCod.T6_LUI_CoD_whiteMaterial_desc, zone.White);   // LUI_CoD_Init's "white" (006bbfbd)
        mem.W32(LuiCod.T6_LUI_CoD_defaultFont_desc, zone.Font);
        body(mem, zone, sink);
    }

    // =============================================================================================================
    // math
    // =============================================================================================================

    static uint NewElement(HksMemory mem, ref uint next)
    {
        uint e = next;
        next += (uint)HL.LUIElement.Size;
        mem.Fill(e, 0, HL.LUIElement.Size);
        mem.W32(e + HL.LUIElement.textRef, -2);
        mem.W32(e + HL.LUIElement.quadCacheRef, -2);
        mem.W32(e + HL.LUIElement.ui3DWindow, -1);
        return e;
    }

    static void MathChecks(HksMemory mem, SyntheticZone zone, LuiRenderRecordingSink sink)
    {
        uint next = Scratch;
        // A root 1280x720 at (0, 0): SetDimensions gives the 720-unit global rectangle.
        uint root = NewElement(mem, ref next);
        mem.WF32(root + HL.LUIElement.right, 1280.0f);
        mem.WF32(root + HL.LUIElement.bottom, 720.0f);
        Lui.LUIElement_SetDimensions(0, root, root, 0);
        float aspect = (1280.0f - 0.0f) / (720.0f - 0.0f);
        CheckF(mem.F32(root + HL.LUIElement.globalRight), aspect * 720.0f, "root globalRight");
        CheckF(mem.F32(root + HL.LUIElement.globalBottom), 720.0f, "root globalBottom");

        // Anchor combinations (lui_layout.cpp:43-91).
        (uint Anchors, float L, float T, float R, float B)[] cases =
        [
            (0b0101, 10, 20, -30, -40),  // left+right, neither top nor bottom (centre)
            (0b1010, 5, 6, 7, 8),        // top+bottom, centre horizontally
            (0b0001, 100, 0, 250, 0),    // left only
            (0b0100, -300, 0, -50, 0),   // right only
            (0b0010, 0, 12, 0, 42),      // top only
            (0b1000, 0, -80, 0, -10),    // bottom only
            (0b0000, -64, -32, 64, 32),  // centred
        ];
        float pgl = mem.F32(root + HL.LUIElement.globalLeft), pgt = mem.F32(root + HL.LUIElement.globalTop);
        float pgr = mem.F32(root + HL.LUIElement.globalRight), pgb = mem.F32(root + HL.LUIElement.globalBottom);
        foreach (var c in cases)
        {
            uint e = NewElement(mem, ref next);
            mem.W32(e + HL.LUIElement.parent, root);
            mem.W32(e + HL.LUIElement.flags, Lui.LUI_ANIM_LEFT_RIGHT | Lui.LUI_ANIM_TOP_BOTTOM);
            mem.W32(e + HL.LUIElement.anchors, c.Anchors);
            mem.WF32(e + HL.LUIElement.left, c.L);
            mem.WF32(e + HL.LUIElement.top, c.T);
            mem.WF32(e + HL.LUIElement.right, c.R);
            mem.WF32(e + HL.LUIElement.bottom, c.B);
            Lui.LUIElement_CalculateGlobalRectangle(e, e);
            float el, er, et, eb;
            if ((c.Anchors & 1) != 0) { el = pgl + c.L; er = (c.Anchors & 4) != 0 ? pgr + c.R : c.R + pgl; }
            else if ((c.Anchors & 4) != 0) { er = pgr + c.R; el = pgr + c.L; }
            else { float mid = (pgr - pgl) * 0.5f + pgl; el = c.L + mid; er = c.R + mid; }
            if ((c.Anchors & 2) != 0) { et = pgt + c.T; eb = (c.Anchors & 8) != 0 ? pgb + c.B : c.B + pgt; }
            else if ((c.Anchors & 8) != 0) { eb = pgb + c.B; et = pgb + c.T; }
            else { float mid = (pgb - pgt) * 0.5f + pgt; et = c.T + mid; eb = c.B + mid; }
            string tag = $"anchors {c.Anchors:b4}";
            CheckF(mem.F32(e + HL.LUIElement.globalLeft), el, tag + " globalLeft");
            CheckF(mem.F32(e + HL.LUIElement.globalRight), er, tag + " globalRight");
            CheckF(mem.F32(e + HL.LUIElement.globalTop), et, tag + " globalTop");
            CheckF(mem.F32(e + HL.LUIElement.globalBottom), eb, tag + " globalBottom");

            // SetDimensions: pixel = global * (rootHeight / 720) + root origin (00c627f4 = 0.0013888889).
            Lui.LUIElement_SetDimensions(0, e, root, 0);
            float s = (720.0f - 0.0f) * 0.0013888889f;
            CheckF(mem.F32(e + HL.LUIElement.pixelLeft), el * s + 0.0f, tag + " pixelLeft");
            CheckF(mem.F32(e + HL.LUIElement.pixelTop), s * et + 0.0f, tag + " pixelTop");
            CheckF(mem.F32(e + HL.LUIElement.pixelRight), er * s + 0.0f, tag + " pixelRight");
            CheckF(mem.F32(e + HL.LUIElement.pixelBottom), eb * s + 0.0f, tag + " pixelBottom");
        }

        // Animation fraction (lui_anim.cpp:556-573): linear, ease-in below 0.5, ease-out above 0.5, clamped.
        foreach (var (duration, left, delta, flags) in new[] { (1000, 1000, 250, 0u), (1000, 1000, 250, 0x10u), (400, 300, 100, 0x20u), (333, 100, 500, 0x30u) })
        {
            uint e = NewElement(mem, ref next);
            mem.W32(e + HL.LUIElement.animationDuration, duration);
            mem.W32(e + HL.LUIElement.animationTimeLeft, left);
            mem.W32(e + HL.LUIElement.flags, flags);
            float f = Lui.LUIElement_CalculateAnimationFraction(e, delta);
            int l = left - delta;
            float x = 1.0f - (float)l / (float)duration;
            if (x > 1.0f) x = 1.0f;
            if (((flags & 0x10) != 0 && 0.5f > x) || ((flags & 0x20) != 0 && x > 0.5f))
                x = ((float)Math.Sin(x * 3.14159274f + 4.71238899f) + 1.0f) * 0.5f;
            CheckF(f, x, $"fraction duration {duration} left {left} delta {delta} flags {flags:x}");
            Check(mem.I32(e + HL.LUIElement.animationTimeLeft) == l, "fraction: time left counted down");
        }

        // Interpolation (lui_anim.cpp:583-644).
        {
            uint e = NewElement(mem, ref next);
            uint a = next; next += (uint)HL.LUIAnimationState.Size; mem.Fill(a, 0, HL.LUIAnimationState.Size);
            uint b = next; next += (uint)HL.LUIAnimationState.Size; mem.Fill(b, 0, HL.LUIAnimationState.Size);
            mem.W32(e + HL.LUIElement.prevAnimationState, a);
            mem.W32(e + HL.LUIElement.currentAnimationState, b);
            mem.W32(a + HL.LUIAnimationState.flags, Lui.LUI_ANIM_LEFT_RIGHT | Lui.LUI_ANIM_ALPHA | 0x20000);
            mem.W32(b + HL.LUIAnimationState.flags, Lui.LUI_ANIM_LEFT_RIGHT | Lui.LUI_ANIM_TOP_BOTTOM | Lui.LUI_ANIM_ALPHA | 0x20000);
            float[] av = [10, 20, 30, 40], bv = [-3.5f, 0.25f, 99, 1e-3f];
            mem.WF32(a + HL.LUIAnimationState.globalLeft, 11); mem.WF32(b + HL.LUIAnimationState.globalLeft, 311);
            mem.WF32(a + HL.LUIAnimationState.globalRight, 17); mem.WF32(b + HL.LUIAnimationState.globalRight, 1.5f);
            mem.WF32(a + HL.LUIAnimationState.globalTop, 7); mem.WF32(b + HL.LUIAnimationState.globalTop, 700);
            mem.WF32(a + HL.LUIAnimationState.alpha, 0); mem.WF32(b + HL.LUIAnimationState.alpha, 1);
            for (int k = 0; k < 4; ++k)
            {
                mem.WF32(a + (uint)(HL.LUIAnimationState.shaderVector + k * 4), av[k]);
                mem.WF32(b + (uint)(HL.LUIAnimationState.shaderVector + k * 4), bv[k]);
            }
            const float f = 0.3137f;
            float g = 1.0f - f;
            Lui.LUIElement_InterpolateAnimation(e, f);
            CheckF(mem.F32(e + HL.LUIElement.globalLeft), 11 * g + 311 * f, "interpolate globalLeft");
            CheckF(mem.F32(e + HL.LUIElement.globalRight), 17 * g + 1.5f * f, "interpolate globalRight");
            CheckF(mem.F32(e + HL.LUIElement.globalTop), 7, "interpolate globalTop (not common: prev's)");
            CheckF(mem.F32(e + HL.LUIElement.alpha), 0 * g + 1 * f, "interpolate alpha");
            for (int k = 0; k < 4; ++k)
                CheckF(mem.F32(e + (uint)(HL.LUIElement.shaderVector + k * 4)), (bv[k] - av[k]) * f + av[k], $"interpolate shaderVector0[{k}]");
        }

        // Horizontal list (lui_layout.cpp:448-509): centred children of widths 100, 50 and spacing 10.
        {
            uint list = NewElement(mem, ref next);
            mem.W32(list + HL.LUIElement.parent, root);
            mem.W32(list + HL.LUIElement.flags, Lui.LUI_ANIM_LEFT_RIGHT | Lui.LUI_ANIM_TOP_BOTTOM | Lui.LUI_ANIM_SPACING);
            mem.W32(list + HL.LUIElement.anchors, 0b1111);
            mem.WF32(list + HL.LUIElement.spacing, 10);
            mem.W32(list + HL.LUIElement.alignment, 2);
            uint c1 = NewElement(mem, ref next), c2 = NewElement(mem, ref next);
            foreach (var (c, w) in new[] { (c1, 100f), (c2, 50f) })
            {
                mem.W32(c + HL.LUIElement.parent, list);
                mem.W32(c + HL.LUIElement.flags, Lui.LUI_ANIM_LEFT_RIGHT | Lui.LUI_ANIM_TOP_BOTTOM);
                mem.W32(c + HL.LUIElement.anchors, 0b0001);
                mem.WF32(c + HL.LUIElement.right, w);
            }
            mem.W32(list + HL.LUIElement.firstChild, c1);
            mem.W32(c1 + HL.LUIElement.nextSibling, c2);
            Lui.LUIElement_UIHorizontalListLayout(0, list, root, 0, 0, 0);
            float pos = (((0 + (100f + 10f)) + (50f + 10f)) - 10f) * -0.5f;
            CheckF(mem.F32(c1 + HL.LUIElement.left), pos, "hlist child 1 left");
            CheckF(mem.F32(c1 + HL.LUIElement.right), 100f + pos, "hlist child 1 right");
            float pos2 = (100f + 10f) + pos;
            CheckF(mem.F32(c2 + HL.LUIElement.left), pos2, "hlist child 2 left");
            Check((mem.U32(c2 + HL.LUIElement.anchors) & 5) == 0, "hlist centred children lose both horizontal anchors");
        }

        // R_ConvertColorToBytes (r_rendercmds_lui.cpp:216-248): SSE rounding and clamps.
        foreach (var (c, expected) in new[] { (0.5f, 128u), (1.0f, 255u), (0.0f, 0u), (-3f, 0u), (7f, 255u), (0.2f, 51u), (0.001960784f, 0u), (0.00196079f, 1u), (1e10f, 0u), (float.NaN, 0u) })
        {
            uint packed = Lui.R_ConvertColorToBytes(c, c, c, c);
            Check((packed & 0xff) == expected, $"R_ConvertColorToBytes({c:R}) = {packed & 0xff}, expected {expected}");
        }

        // The game-time constant (r_rendercmds_lui.cpp:329-360).
        foreach (float t in new[] { 0.0f, 1.25f, 3.999f, 12345.678f })
        {
            var v = Lui.R_GetGameTimeConstant_desc(t);
            float frac = t - MathF.Floor(t);
            CheckF(v.Z, frac, $"game time frac({t})");
            CheckF(v.X, (float)Math.Sin(frac * 6.28318548f), $"game time sin({t})");
            CheckF(v.W, t, $"game time t({t})");
        }

        // A stencilled element through the render walk: scissor-free path writes a stencil mask quad with the negated
        // serial, then the pop; UI3D: the stencil-writing quad is dropped and a scissor is emitted instead.
        {
            sink.Clear();
            Lui.LUI_stencilSerial = 1;
            Lui.LUI_stencilDepth = 0;
            mem.W32(Lui.LUI_stencilRect(0) + HL.LUIStencilRect.serial, 1);
            Lui.LUI_matrixDepth = 0;
            Lui.LUI_renderImmediately = 1;
            uint e = NewElement(mem, ref next);
            mem.W32(e + HL.LUIElement.flags, 1 | Lui.LUI_FLAG_USE_STENCIL);
            mem.WF32(e + HL.LUIElement.alpha, 1.0f);
            mem.WF32(e + HL.LUIElement.pixelLeft, 10); mem.WF32(e + HL.LUIElement.pixelTop, 20);
            mem.WF32(e + HL.LUIElement.pixelRight, 110); mem.WF32(e + HL.LUIElement.pixelBottom, 70);
            Lui.LUI_Interface_DrawStencilRectangle(e, 10, 20, 110, 70, 0);
            var q = sink.Commands.Single(c => c.Kind == LuiRenderCommandKind.DrawUIQuads);
            Check(q.StencilWrite && q.StencilRef == 1, "stencil mask quad writes serial 1");
            Check(q.Material == zone.White, "stencil mask uses the white material");
            CheckF(q.Xyz![0], 10, "stencil quad x0"); CheckF(q.Xyz[10], 70, "stencil quad y1");
            sink.Clear();
            Lui.R_UI3DStack_Push(3);
            Lui.LUI_Interface_DrawStencilRectangle(e, 10, 20, 110, 70, 0);
            Check(sink.Commands.Count == 0, "a stencil-writing quad inside a UI3D window is dropped (00711cb0)");
            Lui.R_UI3DStack_Pop();
            Lui.LUI_renderImmediately = 0;
        }
        Console.WriteLine($"math: {failures_} failures");
    }

    // =============================================================================================================
    // text
    // =============================================================================================================

    static void TextChecks(HksMemory mem, SyntheticZone zone, LuiRenderRecordingSink sink)
    {
        uint next = Scratch;
        uint element = NewElement(mem, ref next);
        Lui.LUI_renderImmediately = 1;
        Lui.LUI_matrixDepth = 0;
        Lui.LUI_CoD_stencilValue_desc = 0;

        // Single line: "Ab^1c^7d" at (100, 200), height 30 on a 20-pixel font (scale 1.5), colour (1, 1, 1, 0.5).
        sink.Clear();
        const float x = 100, y = 200, height = 30;
        Lui.LUI_DrawText_desc(-1, element, x, y, 1, 1, 1, 0.5f, "Ab^1c^7d"u8, zone.Font, height, -1.0f, 0, 0);
        var quads = sink.Commands.Where(c => c.Kind == LuiRenderCommandKind.DrawUIQuads).ToList();
        Check(quads.Count == 4, $"single line: 4 glyph quads, got {quads.Count}");
        float scale = height / 20.0f;
        float xPos = x;
        uint prev = 0;
        uint white = Lui.R_ConvertColorToBytes(1, 1, 1, 0.5f);
        uint red = (Lui.R_ConvertColorToBytes(1.0f, 0.2f, 0.2f, 1.0f) & 0x00ffffffu) | (white & 0xff000000u);
        uint[] colours = [white, white, red, white];
        string letters = "Abcd";
        for (int i = 0; i < 4 && i < quads.Count; ++i)
        {
            uint letter = letters[i];
            var g = zone.GlyphOf(letter);
            int kern = zone.Kern(prev, letter);
            xPos = (float)kern * scale + xPos;
            float gx0 = (float)g.X0 * scale + xPos;
            float gx1 = (float)g.W * scale + gx0;
            float gy0 = (float)g.Y0 * scale + y;
            float gy1 = (float)g.H * scale + gy0;
            prev = letter;
            var q = quads[i];
            string tag = $"single line glyph '{(char)letter}'";
            Check(q.Material == zone.FontMaterial, tag + " font material");
            CheckF(q.Xyz![0], gx0, tag + " x0"); CheckF(q.Xyz[1], gy0, tag + " y0");
            CheckF(q.Xyz[3], gx1, tag + " x1"); CheckF(q.Xyz[10], gy1, tag + " y1");
            CheckF(q.St![0], g.S0, tag + " s0"); CheckF(q.St[1], g.T0, tag + " t0");
            CheckF(q.St[6], g.S1, tag + " s1"); CheckF(q.St[7], g.T1, tag + " t1");
            Check(q.Colors![0] == colours[i], $"{tag} colour {q.Colors[0]:x8} != {colours[i]:x8}");
            xPos = (float)g.Dx * scale + xPos;
        }

        // Word wrap: "aa bb cc" with maxWidth fitting "aa bb" (two lines), for alignments 0 (left), 2, 3.
        foreach (int alignment in new[] { 0, 2, 3 })
        {
            sink.Clear();
            float wx = 50, wy = 60, wh = 20;         // scale 1
            float charDx = zone.GlyphOf('a').Dx;     // every synthetic glyph has the same advance
            float maxWidth = 5 * charDx + 0.4f;      // "aa bb" fits (5 advances), "aa bb cc" does not
            Lui.LUI_DrawText_desc(-1, element, wx, wy, 1, 1, 1, 1, "aa bb cc"u8, zone.Font, wh, maxWidth, alignment, 0);
            quads = [.. sink.Commands.Where(c => c.Kind == LuiRenderCommandKind.DrawUIQuads)];
            // Line 1 draws "aa bb" (5 quads: the space is a glyph too), line 2 "cc" at y + height.
            Check(quads.Count == 7, $"wrap alignment {alignment}: 7 glyph quads, got {quads.Count}");
            if (quads.Count != 7)
                continue;
            float line1Width = 5 * charDx, line2Width = 2 * charDx;
            float Start(float lineWidth) => alignment switch
            {
                2 => (maxWidth * 0.5f + wx) - lineWidth * 0.5f,
                3 => (wx + maxWidth) - lineWidth,
                _ => wx,
            };
            var ga = zone.GlyphOf('a');
            CheckF(quads[0].Xyz![0], (float)ga.X0 + Start(line1Width), $"wrap alignment {alignment} line 1 x");
            CheckF(quads[0].Xyz![1], (float)ga.Y0 + wy, $"wrap alignment {alignment} line 1 y");
            var gc = zone.GlyphOf('c');
            CheckF(quads[5].Xyz![0], (float)gc.X0 + Start(line2Width), $"wrap alignment {alignment} line 2 x");
            CheckF(quads[5].Xyz![1], (float)gc.Y0 + wy + wh, $"wrap alignment {alignment} line 2 y");
        }

        // R_TextWidth: glyph dx sum of the widest line; ^ colour codes are not glyphs.
        int width = Lui.R_TextWidthLocal_desc(-1, "ab^2c\nabcd"u8, -1, zone.Font);
        Check(width == 4 * zone.GlyphOf('a').Dx, $"R_TextWidth widest line: {width}");
        Lui.LUI_renderImmediately = 0;
        Console.WriteLine($"text: {failures_} failures");
    }

    // =============================================================================================================
    // frame
    // =============================================================================================================

    static void FrameChecks(string install, int frames)
    {
        string language = TestInstall.Language(install);
        using var images = new T6.Content.T6ImageSource(install, language);
        using var database = new XAssetDatabase(install, language) { PackRegistry = images };
        var ui = new T6.Content.Ui.T6UiAssets(database, images);
        database.LoadMpStartupZones();
        ui.InitFontIconHandles();
        var sink = new LuiRenderRecordingSink();
        using var host = new LuiCodHost(ui, sink);
        host.Print = text => Console.Write(text.EndsWith('\n') ? text : text + "\n");
        Lui.ErrorSink = (message, text) => Console.WriteLine($"LUI error: {message}: {text}");
        Lui.LUI_RegisterPart2Natives();
        int time = 1000;
        host.SetTime(time);
        host.Hardware = new T6SystemHardwareFacts(install, 1280, 720, windowFullscreen: false);
        host.ComInit();
        host.PrepareFrontEnd();
        database.LoadMpFrontEnd();
        host.Init(frontEnd: true);
        Check(host.IsRunning, "LUI_CoD_Init(true) built the LUI state");
        host.SetActiveMenu(1);
        string MaterialName(uint material)
        {
            uint name = ui.Database.Memory.U32(material + L.Material.info + L.MaterialInfo.name);
            return name == 0 ? $"{material:x8}" : ui.Database.Memory.CString(name);
        }
        for (int f = 1; f <= frames; ++f)
        {
            sink.Clear();
            time += 16;
            host.RunFrame(time);
            int elements;
            using (host.Enter())
                elements = Lui.LUI_elementCount;
            var quads = sink.Commands.Where(c => c.Kind == LuiRenderCommandKind.DrawUIQuads).ToList();
            Console.WriteLine($"frame {f}: {elements} elements, {sink.Commands.Count} commands, {quads.Count} DrawUIQuads");
            foreach (var q in quads)
                Console.WriteLine($"    {q.Describe(MaterialName)}");
            if (f == 2)
            {
                Check(elements == 49, $"frame 2: 49 elements (got {elements})");
                Check(quads.Count == 14, $"frame 2: 14 DrawUIQuads (got {quads.Count})");
                Check(quads.Any(q => MaterialName(q.Material) == "lui_bkg"), "frame 2 draws lui_bkg");
                Check(quads.Any(q => MaterialName(q.Material) == "menu_mp_title_screen"), "frame 2 draws menu_mp_title_screen");
            }
        }
    }

    // =============================================================================================================
    // Test seams
    // =============================================================================================================

    /// <summary>A zone address space holding one synthetic Font_s (glyphs for 32..127 plus two extra letters) and
    /// three materials, read through ILuiAssets like the database.</summary>
    internal sealed class SyntheticZone : ILuiAssets
    {
        const uint Base = 0x20000000;
        readonly byte[] bytes_ = new byte[0x10000];
        public readonly uint Font = Base + 0x100;
        public readonly uint FontMaterial = Base + 0x40;
        public readonly uint White = Base + 0x80;
        public readonly uint DefaultMat = Base + 0xc0;
        const uint Glyphs = Base + 0x1000;
        const uint Pairs = Base + 0x3000;

        public readonly record struct G(int X0, int Y0, int Dx, int W, int H, float S0, float T0, float S1, float T1);

        public SyntheticZone()
        {
            W32(Font + L.Font_s.pixelHeight, 20);
            W32(Font + L.Font_s.glyphCount, 96);
            W32(Font + L.Font_s.kerningPairsCount, 1);
            W32(Font + L.Font_s.material, FontMaterial);
            W32(Font + L.Font_s.glyphs, Glyphs);
            W32(Font + L.Font_s.kerningPairs, Pairs);
            for (int i = 0; i < 96; ++i)
            {
                uint g = Glyphs + (uint)(i * L.Glyph.Size);
                var v = Make(i);
                W16(g + L.Glyph.letter, (ushort)(0x20 + i));
                bytes_[g - Base + L.Glyph.x0] = (byte)(sbyte)v.X0;
                bytes_[g - Base + L.Glyph.y0] = (byte)(sbyte)v.Y0;
                bytes_[g - Base + L.Glyph.dx] = (byte)v.Dx;
                bytes_[g - Base + L.Glyph.pixelWidth] = (byte)v.W;
                bytes_[g - Base + L.Glyph.pixelHeight] = (byte)v.H;
                WF(g + L.Glyph.s0, v.S0); WF(g + L.Glyph.t0, v.T0); WF(g + L.Glyph.s1, v.S1); WF(g + L.Glyph.t1, v.T1);
            }
            // Kerning pairs sorted by (first, second): ('A', 'b') = -2, ('b', 'c') = 1.
            W16(Pairs + 0, 'A'); W16(Pairs + 2, 'b'); W32(Pairs + 4, unchecked((uint)-2));
            W16(Pairs + 8, 'b'); W16(Pairs + 10, 'c'); W32(Pairs + 12, 1);
            W32(White + L.MaterialInfo.gameFlags, 0);
            W32(FontMaterial + L.MaterialInfo.gameFlags, 0);
        }

        static G Make(int i) =>
            new(i % 3 - 1, -16 + i % 4, 11, 9 + i % 2, 18, i / 96.0f, 0.125f, (i + 1) / 96.0f, 0.25f);

        public G GlyphOf(uint letter) => Make((int)(letter - 0x20));

        public int Kern(uint prev, uint letter) =>
            (prev, letter) switch { ('A', 'b') => -2, ('b', 'c') => 1, _ => 0 };

        void W16(uint a, int v) => BitConverter.TryWriteBytes(bytes_.AsSpan((int)(a - Base)), (ushort)v);
        void W32(uint a, uint v) => BitConverter.TryWriteBytes(bytes_.AsSpan((int)(a - Base)), v);
        void W32(uint a, int v) => BitConverter.TryWriteBytes(bytes_.AsSpan((int)(a - Base)), v);
        void WF(uint a, float v) => BitConverter.TryWriteBytes(bytes_.AsSpan((int)(a - Base)), v);
        ReadOnlySpan<byte> At(uint a, int n) => bytes_.AsSpan((int)(a - Base), n);

        public uint DefaultMaterial => DefaultMat;
        public uint FindMaterial(ReadOnlySpan<byte> name) => name.SequenceEqual("white"u8) ? White : DefaultMat;
        public uint FindFont(ReadOnlySpan<byte> name) => Font;
        public byte ZoneU8(uint address) => At(address, 1)[0];
        public sbyte ZoneI8(uint address) => (sbyte)At(address, 1)[0];
        public ushort ZoneU16(uint address) => BitConverter.ToUInt16(At(address, 2));
        public int ZoneI32(uint address) => BitConverter.ToInt32(At(address, 4));
        public uint ZoneU32(uint address) => BitConverter.ToUInt32(At(address, 4));
        public float ZoneF32(uint address) => BitConverter.ToSingle(At(address, 4));
        public ReadOnlySpan<byte> ZoneCString(uint address)
        {
            var s = bytes_.AsSpan((int)(address - Base));
            return s[..s.IndexOf((byte)0)];
        }
    }

    sealed class TestRenderHost : ILuiRenderHost
    {
        public LuiFontIconInfo R_GetFontIconEntryInfo(ReadOnlySpan<byte> fontIconName, int size) =>
            throw new InvalidOperationException("no font icons in the synthetic zone");
        public float DB_GetLoadedFraction() => 0.0f;
        public LuiSceneDef SceneDef => default;
        public bool Sys_IsMainThread() => true;
        public bool CgHasSnapshot => false;
        public int CgTime => 0;
        public int ClientConnectionState => 0;
        public Vector4 TeamColor(bool allies) => default;
        public void QueueWorker(Action work) => work();
    }
}
