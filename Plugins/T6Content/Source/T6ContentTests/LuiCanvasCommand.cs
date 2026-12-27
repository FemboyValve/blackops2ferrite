using System.Globalization;
using T6.Content;
using T6.Content.FerriteUi;
using T6.Content.Loader;
using T6.Content.Ui;
using L = T6.Content.Loader.L;

/// <summary>
/// T6ContentTests lui-canvas: the Ferrite canvas adapter of the LUI front end (Source/T6Content/Ferrite) headless.
///   lui-canvas stencil              LuiStencilRegion write/LESSEQUAL-test regions on hand-built rectangles
///   lui-canvas keys                 T6KeyMap (retail MapKey tables) on known HID usages
///   lui-canvas frame &lt;install&gt; [--frames N] [--width W --height H]
///                                   boots T6Client (retail order) over a fresh database at W x H (1280x720) and runs
///                                   N frames (default 3); prints every material's technique-2 classification and every
///                                   canvas draw in display pixels; checks that lui_bkg covers the display and that the
///                                   MainMenu draws are on screen
///   lui-canvas loading &lt;install&gt; [--map M] [--command C] [--width W --height H]
///                                   boots T6Client, runs the retail console command C (default "map M", M mp_raid)
///                                   through the client's command buffer, and checks the level load: the level handed to
///                                   the host at Com_LoadLevelFastFiles, the front end's zones unloaded, the in-game LUI
///                                   drawing the retail loading screen (loadscreen_M, the map name / location / gametype
///                                   dvars) while DB_GetLoadedFraction rises, then CL_FirstSnapshot closing it
///   lui-canvas lobby &lt;install&gt; [--dump-shaders DIR] [--width W --height H] +set developer 1
///                                   the SYSTEM LINK route to CHANGE MAP (lobby, SETUP GAME, CHANGE MAP) with keys; prints
///                                   every screen's canvas passes; checks the map selection's UI3D composition ($ui3d
///                                   window 0 with the lobby, the blur passes, ui_blur and the tile over the frame) and
///                                   that no front-end draw is reported as not drawn
///   lui-canvas walk &lt;install&gt; [--width W --height H] &lt;step&gt;... [+set developer 1]
///                                   drives the front end with keys: a step is a key name of the retail keynames table
///                                   (DOWNARROW, ENTER, ESCAPE, ...) with an optional *N repeat, or wait:N (N frames);
///                                   after every step prints the texts the frame draws, the new LUI_CoD traps and the
///                                   new reports; a trap or a LUI error fails
///   lui-canvas dump-materials &lt;install&gt; &lt;dir&gt; &lt;material&gt;...
///                                   technique 2 pass 0 of named startup-zone materials (shaders + arguments) to dir
/// Every failed check prints FAIL; the exit code is the failure count.
/// </summary>
internal static class LuiCanvasCommand
{
    static int failures_;

    public static int Run(string[] args)
    {
        failures_ = 0;
        switch (args.Length == 0 ? "" : args[0])
        {
            case "stencil":
                StencilChecks();
                break;
            case "keys":
                KeyChecks();
                break;
            case "frame" when args.Length >= 2:
                FrameChecks(args[1], args[2..]);
                break;
            case "loading" when args.Length >= 2:
                LoadingChecks(args[1], args[2..]);
                break;
            case "lobby" when args.Length >= 2:
                LobbyChecks(args[1], args[2..]);
                break;
            case "walk" when args.Length >= 2:
                WalkChecks(args[1], args[2..]);
                break;
            case "dump-materials" when args.Length >= 4:
                DumpMaterials(args[1], args[2], args[3..]);
                break;
            case "find-ps" when args.Length >= 4:
                FindPixelShader(args[1], args[2], args[3], args.Length > 4 ? args[4] : null);
                break;
            case "medals" when args.Length >= 2:
                MedalChecks(args[1], args.Length > 2 ? args[2] : "mp_raid");
                break;
            default:
                Console.Error.WriteLine("usage: T6ContentTests lui-canvas stencil|keys|frame|loading|medals <install> [--frames N] [--width W --height H]");
                return 2;
        }
        Console.WriteLine(failures_ == 0 ? "PASS" : $"{failures_} failure(s)");
        return failures_;
    }

    static void Check(bool ok, string what)
    {
        if (!ok)
        {
            ++failures_;
            Console.WriteLine("FAIL " + what);
        }
    }

    static void StencilChecks()
    {
        var bounds = new PixelRect(0, 0, 100, 100);
        var s = new LuiStencilRegion();
        s.Clear(0);
        Check(s.Passing(1, bounds).Count == 0, "cleared stencil: ref 1 fails everywhere");
        s.Write(PixelRect.Covered(10, 10, 50, 50), 1);
        var r = s.Passing(1, bounds);
        Check(r.Count == 1 && r[0] == new PixelRect(10, 10, 50, 50), $"one mask: {string.Join(" ", r)}");
        s.Write(PixelRect.Covered(20, 20, 30, 30), 2);
        r = s.Passing(1, bounds);
        long area = r.Sum(x => (long)x.Width * x.Height);
        Check(area == 40 * 40, $"LESSEQUAL: ref 1 passes the parent and the nested level 2 ({area})");
        r = s.Passing(2, bounds);
        Check(r.Count == 1 && r[0] == new PixelRect(20, 20, 30, 30), $"ref 2 passes only level 2: {string.Join(" ", r)}");
        s.Write(PixelRect.Covered(25, 25, 60, 60), 1);
        r = s.Passing(2, bounds);
        area = r.Sum(x => (long)x.Width * x.Height);
        Check(area == 100 - 25, $"a later lower write replaces: ref 2 keeps an L of 75 pixels ({area}, {r.Count} rects)");
        Check(PixelRect.Covered(0.4f, 0.6f, 10.5f, 10.4f) == new PixelRect(0, 1, 10, 10), "top-left rule coverage");
    }

    static void KeyChecks()
    {
        Check(T6KeyMap.MapKey(4, 0) == 'a', "A -> 'a'");
        Check(T6KeyMap.MapKey(39, 0) == '0', "0 -> '0'");
        Check(T6KeyMap.MapKey(40, 0) == 0x0d, "Enter -> K_ENTER 0x0d");
        Check(T6KeyMap.MapKey(88, 0) == 0xbf, "keypad Enter -> 0xbf");
        Check(T6KeyMap.MapKey(41, 0) == 0x1b, "Escape -> 0x1b");
        Check(T6KeyMap.MapKey(82, 0) == 0x9a && T6KeyMap.MapKey(81, 0) == 0x9b, "Up/Down -> 0x9a/0x9b");
        Check(T6KeyMap.MapKey(80, 0) == 0x9c && T6KeyMap.MapKey(79, 0) == 0x9d, "Left/Right -> 0x9c/0x9d");
        Check(T6KeyMap.MapKey(53, 0) == 0x7e, "grave (scan 0x29) -> console 0x7e");
        Check(T6KeyMap.MapKey(58, 0) == 0xa7, "F1 -> 0xa7");
        Check(T6KeyMap.MapKey(225, 0) == 0xa0 && T6KeyMap.MapKey(224, 0) == 0x9f && T6KeyMap.MapKey(226, 0) == 0x9e,
            "Shift/Ctrl/Alt -> 0xa0/0x9f/0x9e");
        Check(T6KeyMap.MapKey(89, 0) == 0xbc, "keypad 1 (no text catcher) -> 0xbc");
        Check(T6KeyMap.MapKey(89, 0x10) == '1', "keypad 1 with LUI catcher -> '1' (MapVirtualKeyA fallback)");
        Check(T6KeyMap.MapKey(45, 0) == '-', "minus -> '-' (fallback)");
    }

    static void PrintDraws(IReadOnlyList<LuiCanvasDraw> draws)
    {
        foreach (var d in draws)
        {
            float x0 = d.Vertices.Min(v => v.Position.X), x1 = d.Vertices.Max(v => v.Position.X);
            float y0 = d.Vertices.Min(v => v.Position.Y), y1 = d.Vertices.Max(v => v.Position.Y);
            var c = d.Vertices[0].Color;
            string special = d.SpecialMaterial is { } s
                ? string.Create(CultureInfo.InvariantCulture,
                    $" [ui material {s.Binding.Shader.PixelShader} {s.Binding.Blend} constants ({string.Join(", ", s.Constants)}) " +
                    $"textures {string.Join(", ", s.Binding.Textures.Select(t => $"{t.Image}:{t.SamplerState:x2}={t.Sampler}"))}]")
                : "";
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"    {d.Material,-32} {d.Blend,-18} tris {d.Indices.Length / 3,4} ({x0:0.#},{y0:0.#})-({x1:0.#},{y1:0.#}) " +
                $"rgba {c.R},{c.G},{c.B},{c.A} tex {d.Texture?.Image}{(d.Texture?.FontCoverage == true ? " [font]" : "")}" +
                $"{(d.Texture?.Raw == true ? " [raw]" : "")}{(d.Clips is { } clips ? $" clips {clips.Count}" : "")}{special}"));
        }
    }

    // lui-canvas lobby: the SYSTEM LINK route (the process command line must carry `+set developer 1`, which
    // T6Client applies as its startup variables) through the lobby, SETUP GAME and CHANGE MAP, printing the canvas
    // passes of each screen and every report; checks the map selection's UI3D composition (the blurred lobby behind
    // the popup) and that no front-end draw is reported as not drawn.
    static void LobbyChecks(string install, string[] args)
    {
        int width = 1280, height = 720;
        string? dumpShaders = null;
        // The `+set name value` startup variables that follow are the process command line's (T6Client reads them).
        for (int i = 0; i + 1 < args.Length && !args[i].StartsWith('+'); i += 2)
        {
            switch (args[i])
            {
                case "--dump-shaders": dumpShaders = args[i + 1]; break;
                case "--width": width = int.Parse(args[i + 1], CultureInfo.InvariantCulture); break;
                case "--height": height = int.Parse(args[i + 1], CultureInfo.InvariantCulture); break;
                default: throw new ArgumentException($"unknown option {args[i]}");
            }
        }
        Check(Environment.CommandLine.Contains("+set developer 1", StringComparison.Ordinal),
            "the command line carries `+set developer 1` (SYSTEM LINK is shown only with developer > 0)");
        string language = TestInstall.Language(install);
        using var images = new T6ImageSource(install, language);
        using var database = new XAssetDatabase(install, language) { PackRegistry = images };
        database.LoadMpStartupZones();
        var ui = new T6UiAssets(database, images);
        ui.InitFontIconHandles();
        var reports = new List<string>();
        using var client = new T6Client(ui, language, width, height, message =>
        {
            reports.Add(message);
            Console.WriteLine("  report: " + message);
        }, new RecordingLevelHost());
        int time = 1000;
        void Frames(int n)
        {
            for (int i = 0; i < n; ++i)
                client.Frame(time += 16);
        }
        void Press(int key)
        {
            client.Key(key, true);
            client.Key(key, false);
            Frames(30);
        }
        Frames(4);
        // The main menu opens with ONLINE focused; the lobby with START MATCH.
        var steps = new (string What, int Key)[]
        {
            ("main menu: DOWNARROW (SYSTEM LINK)", 0x9b),
            ("main menu (SYSTEM LINK focused): ENTER", 0x0d),
            ("SYSTEM LINK flyout (CREATE GAME focused): ENTER", 0x0d),
            ("lobby: DOWNARROW (SETUP GAME)", 0x9b),
            ("lobby (SETUP GAME focused): ENTER", 0x0d),
            ("setup game flyout (CHANGE MAP focused): ENTER", 0x0d),
        };
        var seen = new HashSet<uint>();
        foreach (var (what, key) in steps)
        {
            Press(key);
            foreach (var header in client.Sink.MaterialHeaders)
                if (seen.Add(header))
                {
                    Console.WriteLine("  material " + client.Sink.Material(header).Describe());
                    if (dumpShaders is not null)
                        DumpPixelShader(ui, header, dumpShaders);
                }
            Console.WriteLine($"after {what}: {client.Sink.Passes.Count} pass(es), {client.Sink.Draws.Count} frame draws");
            PrintPasses(client.Sink);
        }

        // CHANGE MAP (CoD.Menu addLargePopupBackground): the lobby behind the popup renders into UI3D window 0 (the
        // $ui3d target), which RB_UI3D_RenderToTexture blurs (feedbackreplace, the gaussian's filter_symmetric
        // passes, feedbackblend) and the popup's ui_blur draws over the frame; the popup's dots are
        // menu_mp_cac_backing (sw4_2d_tile).
        var passes = client.Sink.Passes;
        var ui3d = passes.Where(p => p.Target == LuiRenderTargets.Ui3d).SelectMany(p => p.Draws).ToList();
        Check(passes.Any(p => p.Target == LuiRenderTargets.Ui3d && p.Clear == System.Numerics.Vector4.Zero),
            "the $ui3d target is cleared to transparent black");
        Check(ui3d.Any(d => d.Material == "lui_bkg"), "the lobby background (lui_bkg) renders into UI3D window 0");
        Check(ui3d.Any(d => d.Material == "feedbackblend"), "the blurred image is blended back over $ui3d (feedbackblend)");
        Check(passes.Any(p => p.Target == LuiRenderTargets.PostEffectSrc && p.Draws.Any(d => d.Material == "feedbackreplace")),
            "$post_effect_src receives $ui3d (feedbackreplace)");
        Check(passes.Any(p => p.Target == LuiRenderTargets.PingPong0 && p.Draws.Any(d => d.Material.StartsWith("filter_symmetric_", StringComparison.Ordinal))),
            "the gaussian's last pass lands in $pingpong_0");
        var blur = client.Sink.Draws.FirstOrDefault(d => d.Material == "ui_blur");
        Check(blur?.SpecialMaterial is { } b && b.Textures[0].RenderTarget == LuiRenderTargets.Ui3d,
            "the frame draws ui_blur sampling $ui3d");
        Check(client.Sink.Draws.Any(d => d.Material == "menu_mp_cac_backing" && d.SpecialMaterial is not null),
            "the popup's dots (menu_mp_cac_backing, sw4_2d_tile) are drawn as a UI material");
        Check(client.Sink.Draws.Any(d => d.Texture?.FontCoverage == true), "the map selection draws text");
        foreach (string report in reports.Where(r => r.Contains("not drawn", StringComparison.Ordinal) ||
                                                     r.Contains("not reproduced", StringComparison.Ordinal) ||
                                                     r.Contains("not composed", StringComparison.Ordinal)))
            Check(false, "no front-end drawing report: " + report);
    }

    // lui-canvas walk: a scripted key walk through the front end (see the header).
    static void WalkChecks(string install, string[] args)
    {
        int width = 1280, height = 720;
        var steps = new List<string>();
        for (int i = 0; i < args.Length && !args[i].StartsWith('+'); ++i)
        {
            switch (args[i])
            {
                case "--width": width = int.Parse(args[++i], CultureInfo.InvariantCulture); break;
                case "--height": height = int.Parse(args[++i], CultureInfo.InvariantCulture); break;
                default: steps.Add(args[i]); break;
            }
        }
        string language = TestInstall.Language(install);
        using var images = new T6ImageSource(install, language);
        using var database = new XAssetDatabase(install, language) { PackRegistry = images };
        database.LoadMpStartupZones();
        var ui = new T6UiAssets(database, images);
        ui.InitFontIconHandles();
        var reports = new List<string>();
        T6.Content.LuiCod.LuiCodCallReport.Reset();
        using var client = new T6Client(ui, language, width, height, message =>
        {
            reports.Add(message);
            Console.WriteLine("  report: " + message);
        }, new RecordingLevelHost());
        int time = 1000;
        var texts = new List<string>();
        void Frames(int n)
        {
            for (int i = 0; i < n; ++i)
            {
                T6.Content.Lui.Lui.DebugDrawnTexts = texts;
                client.Frame(time += 16);
                T6.Content.Lui.Lui.DebugDrawnTexts = null;
            }
        }
        var traps = new Dictionary<string, int>();
        void Report(string what)
        {
            Console.WriteLine($"after {what}: keyCatchers {client.KeyCatchers:x}");
            Console.WriteLine("  texts: " + string.Join(" | ", texts.Distinct().Where(t => t.Length > 0)));
            texts.Clear();
            foreach (var (label, n) in T6.Content.LuiCod.LuiCodCallReport.Traps)
            {
                if (traps.TryGetValue(label, out int old) && old == n)
                    continue;
                traps[label] = n;
                Check(false, $"trap {label} (x{n})");
            }
        }
        Frames(4);
        Report("boot");
        foreach (string step in steps)
        {
            if (step.StartsWith("wait:", StringComparison.Ordinal))
            {
                Frames(int.Parse(step[5..], CultureInfo.InvariantCulture));
                Report(step);
                continue;
            }
            string name = step;
            int repeat = 1;
            int star = step.IndexOf('*');
            if (star > 0)
            {
                name = step[..star];
                repeat = int.Parse(step[(star + 1)..], CultureInfo.InvariantCulture);
            }
            // A key name of the retail table, or "char:c" for a printable key (its keynum is the ASCII code).
            int key = name.StartsWith("char:", StringComparison.Ordinal) && name.Length == 6
                ? name[5]
                : Array.IndexOf(T6.Content.LuiCod.LuiCodKeys.s_keyNames, name);
            if (key <= 0)
                throw new ArgumentException($"unknown key {name}");
            for (int r = 0; r < repeat; ++r)
            {
                client.Key(key, true);
                client.Key(key, false);
                Frames(30);
            }
            Report(step);
        }
        foreach (string report in reports.Where(r => r.Contains("LUI error", StringComparison.OrdinalIgnoreCase) ||
                                                     r.Contains(" raised ", StringComparison.Ordinal)))
            Check(false, "no LUI error / raised exception: " + report);
    }

    static void PrintPasses(LuiCanvasRenderSink sink)
    {
        foreach (var pass in sink.Passes)
        {
            var (w, h) = sink.TargetSize(pass.Target);
            Console.WriteLine($"  pass target {pass.Target} ({w}x{h}){(pass.Clear is { } c ? $" clear {c}" : "")}: {pass.Draws.Count} draws");
            PrintDraws(pass.Draws);
        }
    }

    static void FrameChecks(string install, string[] args)
    {
        int frames = 3, width = 1280, height = 720;
        string? dumpShaders = null;
        for (int i = 0; i + 1 < args.Length; i += 2)
        {
            if (args[i] == "--dump-shaders")
            {
                dumpShaders = args[i + 1];
                continue;
            }
            int value = int.Parse(args[i + 1], CultureInfo.InvariantCulture);
            switch (args[i])
            {
                case "--frames": frames = value; break;
                case "--width": width = value; break;
                case "--height": height = value; break;
                default: throw new ArgumentException($"unknown option {args[i]}");
            }
        }
        string language = TestInstall.Language(install);
        using var images = new T6ImageSource(install, language);
        using var database = new XAssetDatabase(install, language) { PackRegistry = images };
        database.LoadMpStartupZones();
        var ui = new T6UiAssets(database, images);
        ui.InitFontIconHandles();
        using var frontEnd = new T6Client(ui, language, width, height, message => Console.WriteLine("  report: " + message),
            new RecordingLevelHost());
        Console.WriteLine("booted");
        var seen = new HashSet<uint>();
        for (int f = 1; f <= frames; ++f)
        {
            frontEnd.Frame(1000 + 16 * f);
            var draws = frontEnd.Sink.Draws;
            foreach (var header in frontEnd.Sink.MaterialHeaders)
                if (seen.Add(header))
                {
                    Console.WriteLine("  material " + frontEnd.Sink.Material(header).Describe());
                    if (dumpShaders is not null)
                        DumpPixelShader(ui, header, dumpShaders);
                }
            Console.WriteLine($"frame {f}: {draws.Count} canvas draws");
            foreach (var d in draws)
            {
                float x0 = d.Vertices.Min(v => v.Position.X), x1 = d.Vertices.Max(v => v.Position.X);
                float y0 = d.Vertices.Min(v => v.Position.Y), y1 = d.Vertices.Max(v => v.Position.Y);
                var c = d.Vertices[0].Color;
                string special = d.SpecialMaterial is { } s
                    ? string.Create(CultureInfo.InvariantCulture,
                        $" [ui material {s.Binding.Shader.PixelShader} {s.Binding.Blend} constants ({string.Join(", ", s.Constants)}) " +
                        $"textures {string.Join(", ", s.Binding.Textures.Select(t => $"{t.Image}:{t.SamplerState:x2}={t.Sampler}"))}]")
                    : "";
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"    {d.Material,-32} {d.Blend,-18} tris {d.Indices.Length / 3,4} ({x0:0.#},{y0:0.#})-({x1:0.#},{y1:0.#}) " +
                    $"rgba {c.R},{c.G},{c.B},{c.A} tex {d.Texture?.Image}{(d.Texture?.FontCoverage == true ? " [font]" : "")}" +
                    $"{(d.Texture?.Raw == true ? " [raw]" : "")}{(d.Clips is { } clips ? $" clips {clips.Count}" : "")}{special}"));
            }
            if (f == frames)
            {
                var bkg = draws.FirstOrDefault(d => d.Material == "lui_bkg");
                Check(bkg is not null, "lui_bkg is drawn");
                if (bkg is not null)
                {
                    float x0 = bkg.Vertices.Min(v => v.Position.X), x1 = bkg.Vertices.Max(v => v.Position.X);
                    float y0 = bkg.Vertices.Min(v => v.Position.Y), y1 = bkg.Vertices.Max(v => v.Position.Y);
                    Check(x0 <= 0.5f && y0 <= 0.5f && x1 >= width - 0.5f && y1 >= height - 0.5f,
                        $"lui_bkg covers the {width}x{height} display ({x0},{y0})-({x1},{y1})");
                }
                Check(draws.Any(d => d.Material == "menu_mp_title_screen"), "menu_mp_title_screen is drawn");
                Check(draws.Any(d => d.Texture?.FontCoverage == true), "text (alphafont) is drawn");
                // The transcribed special shaders draw as UI materials with the frame's game time (gameTime.w =
                // the root's lastRealTime in seconds) in constant register 0.
                foreach (var name in new[] { "ui_holotable_grid", "ui_holotable_grid2", "ui_smoke" })
                {
                    var special = draws.FirstOrDefault(d => d.Material == name)?.SpecialMaterial;
                    Check(special is not null, $"{name} is drawn as a UI material");
                    if (special is not null)
                        Check(special.Constants[3] > 0.0f && special.Constants[2] == special.Constants[3] - MathF.Floor(special.Constants[3]),
                            $"{name}: gameTime = (sin, cos, frac, t) of the frame time ({string.Join(", ", special.Constants[..4])})");
                }
                // The full-screen images drawn after the holotable (their alpha decides whether it shows through).
                foreach (var image in new[] { "lui_bkg", "menu_mp_soldiers" })
                {
                    var decoded = ui.DecodeImage(image);
                    if (decoded is not null)
                    {
                        int minimum = 255;
                        for (int i = 3; i < decoded.Rgba.Length; i += 4)
                            minimum = Math.Min(minimum, decoded.Rgba[i]);
                        Console.WriteLine($"  image {image} {decoded.Width}x{decoded.Height} minimum alpha {minimum}");
                    }
                }
                var grid = draws.FirstOrDefault(d => d.Material == "ui_holotable_grid")?.SpecialMaterial;
                if (grid is not null)
                {
                    Check(grid.Constants[4] == 0.2f && grid.Constants[5] == 0.0f, "ui_holotable_grid: GlobePos = the material constant (0.2, 0)");
                    Check(grid.Binding.Blend == Ferrite.Managed.MaterialBlendMode.Translucent &&
                          grid.Binding.Textures.Select(t => t.Image).SequenceEqual(["tv_lookup", "plus_tile"]),
                        "ui_holotable_grid: translucent, Lookup2 = tv_lookup, PlusTile = plus_tile");
                }
                // R_HW_ForceSamplerState at the registered r_texFilterQuality (1): samplerState 0x14 (ANISO4X, mip
                // linear, wrap) is D3D11_FILTER_ANISOTROPIC with MaxAnisotropy 2; 0xe2 (LINEAR, clamp) is
                // MIN_MAG_LINEAR_MIP_POINT clamped.
                Check(LuiSpecialBinding.SamplerOf(0x14, 1, out _) == new Ferrite.Managed.SamplerState(
                        Ferrite.Managed.TextureFilter.Anisotropic, Ferrite.Managed.TextureAddress.Wrap, Ferrite.Managed.TextureAddress.Wrap, 2),
                    "sampler state 0x14 at quality 1");
                Check(LuiSpecialBinding.SamplerOf(0xe2, 1, out _) == new Ferrite.Managed.SamplerState(
                        Ferrite.Managed.TextureFilter.Bilinear, Ferrite.Managed.TextureAddress.Clamp, Ferrite.Managed.TextureAddress.Clamp, 2),
                    "sampler state 0xe2 at quality 1");
                Check(LuiSpecialBinding.SamplerOf(0x14, 0, out _)?.Filter == Ferrite.Managed.TextureFilter.Bilinear,
                    "sampler state 0x14 at quality 0 (MIN_MAG_LINEAR_MIP_POINT)");
                foreach (var d in draws)
                {
                    foreach (var v in d.Vertices)
                    {
                        if (!float.IsFinite(v.Position.X) || !float.IsFinite(v.Position.Y))
                        {
                            Check(false, $"{d.Material}: non-finite vertex");
                            break;
                        }
                    }
                }
            }
        }
    }

    /// <summary>The level travel of a headless run: records the level the client hands over.</summary>
    sealed class RecordingLevelHost : T6.Content.LuiCod.ILuiCodLevelHost
    {
        public readonly List<string> Levels = [];
        public void LoadLevel(string mapName) => Levels.Add(mapName);
    }

    // The headless host's game: one local player (client 0, TEAM_ALLIES, "Player"), a 10-minute match that started at
    // the first snapshot, scores 0; a new snapshot every client frame with the frame's time (a test fixture, not a
    // product source).
    sealed class FixtureCgame : T6.Content.LuiCod.ILuiCodCgameSource
    {
        public int ServerTime;
        public int GameEndTime;

        public bool HasSnapshot => true;

        public bool GetSnapshot(T6.Content.LuiCod.LuiCodSnapshot snapshot, T6.Content.LuiCod.LuiCodCgame cg,
                                T6.Content.LuiCod.LuiCodCgs cgs)
        {
            snapshot.serverTime = ServerTime;
            snapshot.ps.clientNum = 0;
            cg.clientNum = 0;
            cg.clientinfo[0].infoValid = true;
            cg.clientinfo[0].name = "Player"u8.ToArray();
            cg.clientinfo[0].team = 1;
            // What a TDM server sets for a spawned player: setclientuivisibilityflag("hud_visible", 1) (bit 0).
            cg.clientinfo[0].uiVisibilityFlags = 1;
            snapshot.ps.viewlockedEntNum = 1023;
            cgs.gameEndTime = GameEndTime;
            return true;
        }

        public void GetSceneViewport(Span<float> viewport)
        {
            viewport[0] = 0.0f;
            viewport[1] = 0.0f;
            viewport[2] = 1.0f;
            viewport[3] = 1.0f;
        }
    }

    static void LoadingChecks(string install, string[] args)
    {
        int width = 1280, height = 720;
        string map = "mp_raid";
        string? command = null;
        for (int i = 0; i + 1 < args.Length; i += 2)
        {
            switch (args[i])
            {
                case "--map": map = args[i + 1]; break;
                case "--command": command = args[i + 1]; break;
                case "--width": width = int.Parse(args[i + 1], CultureInfo.InvariantCulture); break;
                case "--height": height = int.Parse(args[i + 1], CultureInfo.InvariantCulture); break;
                default: throw new ArgumentException($"unknown option {args[i]}");
            }
        }
        command ??= "map " + map;
        string language = TestInstall.Language(install);
        using var images = new T6ImageSource(install, language);
        using var database = new XAssetDatabase(install, language) { PackRegistry = images };
        database.LoadMpStartupZones();
        var ui = new T6UiAssets(database, images);
        ui.InitFontIconHandles();
        var levels = new RecordingLevelHost();
        var reports = new List<string>();
        using var client = new T6Client(ui, language, width, height, message =>
        {
            reports.Add(message);
            Console.WriteLine("  report: " + message);
        }, levels);
        Console.WriteLine("booted");
        int time = 1000;
        for (int f = 0; f < 3; ++f)
            client.Frame(time += 16);
        Check(client.ConnectionState == 0, $"the front end is CA_DISCONNECTED ({client.ConnectionState})");
        Check(database.IsFrontEndLoaded, "the front-end zones are loaded");

        client.AddConsoleCommand(command);
        client.Frame(time += 16);
        Console.WriteLine($"after '{command}': connectionState {client.ConnectionState}, levels [{string.Join(", ", levels.Levels)}], " +
                          $"loading map '{client.LoadingMap}'");
        Check(levels.Levels.SequenceEqual([map]), $"Com_LoadLevelFastFiles handed '{map}' to the host");
        Check(!database.IsFrontEndLoaded, "Com_UnloadFrontEnd freed the front-end zones");
        Check(client.ConnectionState == 5, $"CL_MapLoading: CA_CHALLENGING ({client.ConnectionState})");

        string image = "loadscreen_" + map;
        bool sawLoadscreen = false, sawText = false;
        for (int f = 0; f <= 20; ++f)
        {
            client.LoadedFraction = f / 20.0f;
            client.Frame(time += 250);
            var draws = client.Sink.Draws;
            bool loadscreen = draws.Any(d => d.Material == image);
            bool text = draws.Any(d => d.Texture?.FontCoverage == true);
            sawLoadscreen |= loadscreen;
            sawText |= text;
            if (f % 5 == 0)
            {
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"frame {f}: fraction {client.LoadedFraction:0.00}, {draws.Count} draws, {image} {(loadscreen ? "drawn" : "absent")}, text {(text ? "drawn" : "absent")}"));
                foreach (var d in draws.Where(d => d.Material != null).GroupBy(d => d.Material).Select(g => (g.Key, g.Count())))
                    Console.WriteLine($"    {d.Key} x{d.Item2}");
            }
        }
        Check(sawLoadscreen, $"the loading screen draws {image}");
        Check(sawText, "the loading screen draws text");
        var game = new FixtureCgame { ServerTime = 1000, GameEndTime = 1000 + 600000 };
        client.CgameSource = game;
        client.FirstSnapshot();
        for (int f = 0; f < 90; ++f)
        {
            client.Frame(time += 33);
            game.ServerTime += 33;
        }
        Check(client.ConnectionState == 10, $"CL_FirstSnapshot: CA_ACTIVE ({client.ConnectionState})");
        Check(!client.Sink.Draws.Any(d => d.Material == image), $"after first_snapshot {image} is no longer drawn");
        Console.WriteLine($"in game: {client.Sink.Draws.Count} draws");
        Check(client.Sink.Draws.Any(d => d.Material == "compassping_player"), "the in-game HUD draws the minimap's player arrow");
        Check(client.Sink.Draws.Any(d => d.Material == "hud_mp_num_big_0"), "the in-game HUD draws the score digits");
        foreach (var d in client.Sink.Draws.Where(d => d.Material != null).GroupBy(d => d.Material).Select(g => (g.Key, g.Count())))
            Console.WriteLine($"    {d.Key} x{d.Item2}");
        Console.WriteLine("traps that fired:");
        foreach (var (label, n) in T6.Content.LuiCod.LuiCodHost.TrapReport)
            Console.WriteLine($"  TRAP {label} x{n}");
    }

    // lui-canvas dump-materials <install> <dir> <material>...: technique 2 pass 0 of named materials of the startup
    // zones (the renderer's code materials: filter_symmetric_N, feedbackreplace, ...) as DumpPixelShader writes them.
    static void DumpMaterials(string install, string directory, string[] names)
    {
        string language = TestInstall.Language(install);
        using var images = new T6ImageSource(install, language);
        using var database = new XAssetDatabase(install, language) { PackRegistry = images };
        database.LoadMpStartupZones();
        var ui = new T6UiAssets(database, images);
        foreach (string name in names)
        {
            uint header = database.FindXAssetHeader(XAssetType.Material, name);
            Console.WriteLine($"{name}: header {header:x8}");
            Check(header != 0, $"material {name} is in the startup zones");
            if (header != 0)
            {
                Console.WriteLine("  " + LuiMaterialState.Resolve(ui, header).Describe());
                DumpPixelShader(ui, header, directory);
            }
        }
    }

    // lui-canvas find-ps <install> <dir> <pixel shader substring> [map]: every material of the startup zones (and the
    // map's zones) whose technique 2 pass 0 pixel shader name contains the text, dumped as dump-materials does.
    static void FindPixelShader(string install, string directory, string text, string? map)
    {
        string language = TestInstall.Language(install);
        using var images = new T6ImageSource(install, language);
        using var database = new XAssetDatabase(install, language) { PackRegistry = images };
        database.LoadMpStartupZones();
        if (map != null)
            database.LoadLevelFastFiles(map);
        var ui = new T6UiAssets(database, images);
        var m = database.Memory;
        int found = 0;
        foreach (var entry in database.AssetsOfType(XAssetType.Material).ToList())
        {
            uint header = entry.Header;
            uint set = m.U32(header + L.Material.field8_0x5c);
            if (set == 0 || m.U8(header + L.Material.stateBitsEntry + 2) == 0xff)
                continue;
            uint technique = m.U32(set + L.MaterialTechniqueSet.techniques + 2 * 4);
            if (technique == 0)
                continue;
            uint ps = m.U32(technique + L.MaterialTechnique.passArray + L.MaterialPass.field2_0x8);
            if (ps == 0 || !m.CString(m.U32(ps + L.MaterialPixelShader.name)).Contains(text, StringComparison.Ordinal))
                continue;
            ++found;
            Console.WriteLine($"{entry.Name}: ps {m.CString(m.U32(ps + L.MaterialPixelShader.name))}");
            Console.WriteLine("  " + LuiMaterialState.Resolve(ui, header).Describe());
            DumpPixelShader(ui, header, directory);
        }
        Check(found != 0, $"a material uses a pixel shader named *{text}*");
    }

    // Writes technique 2 pass 0's pixel shader bytecode (MaterialPixelShader.prog.loadDef) to <dir>/<name>.dxbc.
    static void DumpPixelShader(T6UiAssets ui, uint material, string directory)
    {
        var m = ui.Database.Memory;
        uint set = m.U32(material + L.Material.field8_0x5c);
        if (set == 0 || m.U8(material + L.Material.stateBitsEntry + 2) == 0xff)
            return;
        uint technique = m.U32(set + L.MaterialTechniqueSet.techniques + 2 * 4);
        uint ps = m.U32(technique + L.MaterialTechnique.passArray + L.MaterialPass.field2_0x8);
        if (ps == 0)
            return;
        string name = m.CString(m.U32(ps + L.MaterialPixelShader.name));
        uint loadDef = ps + L.MaterialPixelShader.prog + L.MaterialPixelShaderProgram.loadDef;
        uint program = m.U32(loadDef + L.GfxPixelShaderLoadDef.program);
        uint size = m.U32(loadDef + L.GfxPixelShaderLoadDef.programSize);
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(Path.Combine(directory, name + ".dxbc"), m.Span(program, (int)size).ToArray());

        // The pass's vertex shader (MaterialVertexShaderProgram.loadDef has the pixel shader's layout).
        uint pass = technique + L.MaterialTechnique.passArray;
        uint vs = m.U32(pass + L.MaterialPass.vertexShader);
        if (vs != 0)
        {
            string vsName = m.CString(m.U32(vs + L.MaterialVertexShader.name));
            uint vsLoadDef = vs + L.MaterialVertexShader.prog + L.MaterialVertexShaderProgram.loadDef;
            File.WriteAllBytes(Path.Combine(directory, vsName + ".vs.dxbc"),
                m.Span(m.U32(vsLoadDef + L.GfxPixelShaderLoadDef.program),
                    (int)m.U32(vsLoadDef + L.GfxPixelShaderLoadDef.programSize)).ToArray());
        }

        // Every argument of technique 2 pass 0 (per-prim, per-object, stable) and the material's textures and
        // constants, raw: the evidence for which code constants / samplers a special 2D shader reads.
        var text = new System.Text.StringBuilder();
        var material_ = ui.MaterialAt(material);
        text.AppendLine($"material {material_.Name} techset {material_.TechniqueSetName} ps {name}");
        int perPrim = m.U8(pass + L.MaterialPass.perPrimArgCount), perObj = m.U8(pass + L.MaterialPass.perObjArgCount);
        int stable = m.U8(pass + L.MaterialPass.stableArgCount);
        text.AppendLine($"perPrim {perPrim} perObj {perObj} stable {stable} customSamplerFlags {m.U8(pass + L.MaterialPass.customSamplerFlags):x2}");
        uint args = m.U32(pass + L.MaterialPass.field9_0x14);
        for (int i = 0; i < perPrim + perObj + stable; ++i)
        {
            uint a = args + (uint)(i * L.MaterialShaderArgument.Size);
            text.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"arg {i}: type {m.U16(a + L.MaterialShaderArgument.type)} location {m.U16(a + L.MaterialShaderArgument.location):x4} " +
                $"size {m.U16(a + L.MaterialShaderArgument.size)} buffer {m.U16(a + L.MaterialShaderArgument.buffer)} " +
                $"u {m.U32(a + L.MaterialShaderArgument.u):x8}"));
        }
        foreach (var t in material_.Textures)
            text.AppendLine($"texture {t.Index}: hash {t.NameHash:x8} samplerState {t.SamplerState:x2} semantic {t.Semantic} image {t.ImageName} " +
                            $"{m.U16(t.Image + L.GfxImage.width)}x{m.U16(t.Image + L.GfxImage.height)} levels {m.U8(t.Image + L.GfxImage.levelCount)}");
        foreach (var c in material_.Constants)
            text.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"constant {c.Name} hash {c.NameHash:x8} ({c.X}, {c.Y}, {c.Z}, {c.W})"));
        File.WriteAllText(Path.Combine(directory, material_.Name.Replace('/', '_') + ".args.txt"), text.ToString());
    }

    // lui-canvas medals <install> [map]: loads common_mp + patch_mp + map (default mp_raid), verifies that
    // bitchin_glint_reveal / bitchin_glint resolve as transcribed special shaders sampling code image 0x1c, that
    // hud_medals_headshot and every medal material in mp/scoreinfo.csv resolve via LuiMaterialState.Resolve with no
    // problem and decode RGBA pixels via T6UiAssets.DecodeImage, and that DrawUIQuadsReplaceImage(bitchin_glint_reveal,
    // hud_medals_headshot) produces a valid UI-material draw sampling hud_medals_headshot.
    static void MedalChecks(string install, string map)
    {
        string language = TestInstall.Language(install);
        using var images = new T6ImageSource(install, language);
        using var database = new XAssetDatabase(install, language) { PackRegistry = images };
        database.LoadMpResidentZones();
        database.LoadMpLevel(map);
        var ui = new T6UiAssets(database, images);

        foreach (string fxName in new[] { "bitchin_glint_reveal", "bitchin_glint" })
        {
            uint fxHeader = database.FindXAssetHeader(XAssetType.Material, fxName);
            Check(fxHeader != 0 && !database.IsDefault(XAssetType.Material, fxName), $"material '{fxName}' is live");
            var fxState = LuiMaterialState.Resolve(ui, fxHeader);
            Check(fxState.Problem is null, $"{fxName}: LuiMaterialState.Resolve problem: {fxState.Problem}");
            Check(fxState.Shader == LuiShaderKind.Special && fxState.Special is not null && fxState.SamplesReplacedImage,
                $"{fxName}: resolves as Special shader sampling code image 0x1c ({fxState.Describe()})");
        }

        foreach (string ksName in new[] { "hud_ks_u2_spyplane_big", "hud_ks_rcbomb_big" })
        {
            uint ksHeader = database.FindXAssetHeader(XAssetType.Material, ksName);
            Check(ksHeader != 0 && !database.IsDefault(XAssetType.Material, ksName), $"material '{ksName}' is live");
            var ksState = LuiMaterialState.Resolve(ui, ksHeader);
            Check(ksState.Problem is null, $"{ksName}: LuiMaterialState.Resolve problem: {ksState.Problem}");
            Check(ksState.Shader == LuiShaderKind.Special && ksState.Special is { Textures.Count: 3 },
                $"{ksName}: resolves as Special laser_scan shader with 3 textures ({ksState.Describe()})");
        }

        // mp/scoreinfo.csv column 3 is CoD.NotificationPopups.MedalMaterialColumn.
        const int MedalMaterialColumn = 3;
        var scoreInfo = ui.GetStringTable("mp/scoreinfo.csv");
        var medalMaterials = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "hud_medals_headshot",
            "hud_medals_default",
        };
        bool sawHeadshotInCsv = false;
        for (int row = 0; row < scoreInfo.RowCount; ++row)
        {
            string mat = scoreInfo.GetColumnValueForRowText(row, MedalMaterialColumn).Trim();
            if (mat.Length == 0 || !mat.StartsWith("hud_medals_", StringComparison.OrdinalIgnoreCase))
                continue;
            if (mat.Equals("hud_medals_headshot", StringComparison.OrdinalIgnoreCase))
                sawHeadshotInCsv = true;
            medalMaterials.Add(mat);
        }
        Check(sawHeadshotInCsv, "mp/scoreinfo.csv references hud_medals_headshot");

        int checkedMedals = 0;
        foreach (string matName in medalMaterials.OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
        {
            var entry = database.Find(XAssetType.Material, matName);
            if (entry is null || entry.IsDefault)
            {
                Check(false, $"medal material '{matName}' is registered and non-default");
                continue;
            }
            var state = LuiMaterialState.Resolve(ui, entry.Header);
            Check(state.Problem is null, $"medal '{matName}': LuiMaterialState.Resolve problem: {state.Problem}");
            Check(state.Image is not null, $"medal '{matName}': has a sampled image ({state.Describe()})");
            if (state.Image is not null)
            {
                var decoded = ui.DecodeImage(state.Image);
                Check(decoded is { Width: > 0, Height: > 0, Rgba.Length: > 0 },
                    $"medal '{matName}': image '{state.Image}' decodes to RGBA pixels");
            }
            ++checkedMedals;
        }
        Console.WriteLine($"medals: verified {checkedMedals} medal material(s) from mp/scoreinfo.csv over {map}");

        // Exercise the exact MedalNotifyStart draw path: DrawUIQuadsReplaceImage(bitchin_glint_reveal, hud_medals_headshot).
        uint revealHeader = database.FindXAssetHeader(XAssetType.Material, "bitchin_glint_reveal");
        uint headshotHeader = database.FindXAssetHeader(XAssetType.Material, "hud_medals_headshot");
        var reports = new List<string>();
        var sink = new LuiCanvasRenderSink(ui, reports.Add);
        sink.BeginFrame(1280, 720);
        sink.SetupUI3DBackend(new T6.Content.Lui.LuiUI3DBackend());
        sink.ProjectionSet2D(0);
        sink.SetShaderConstantSet(0, [new T6.Content.Lui.LuiShaderConstant("scriptVector0", new System.Numerics.Vector4(1.0f, 0.0f, 0.0f, 0.0f))]);
        float[] xyz = [576f, 64f, 0f, 704f, 64f, 0f, 576f, 192f, 0f, 704f, 192f, 0f];
        float[] st = [0f, 0f, 1f, 0f, 0f, 1f, 1f, 1f];
        uint[] colors = [0xffffffffu];
        sink.DrawUIQuadsReplaceImage(0, revealHeader, headshotHeader, new T6.Content.Lui.LuiUIQuads(1, xyz, st, colors), 0, false);
        sink.ExecuteFrame();

        Check(reports.Count == 0, $"DrawUIQuadsReplaceImage(bitchin_glint_reveal, hud_medals_headshot) emitted no reports ({string.Join("; ", reports)})");
        var draw = sink.Draws.FirstOrDefault(d => d.Material == "bitchin_glint_reveal");
        Check(draw?.SpecialMaterial is { Textures.Length: 1 } sm &&
              sm.Textures[0].Image.Equals("hud_medals_headshot", StringComparison.OrdinalIgnoreCase),
            "bitchin_glint_reveal draws as a special UI material sampling hud_medals_headshot");
    }
}
