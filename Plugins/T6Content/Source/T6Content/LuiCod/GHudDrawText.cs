using System.Numerics;
using T6.Content.Hks;
using T6.Content.Loader;
using T6.Content.Lui;

namespace T6.Content.LuiCod;

// ============================================================================
// G4 client: the 2D text and picture commands the native hud elem pass issues (t6mp: UI_DrawTextWithEffects 00497ea0 ->
// R_AddCmdDrawTextWithEffects 00710870 -> the backend's RB_DrawText2DCmd -> DrawText2D 007460d0 -> RB_DrawChar 00745720
// -> RB_DrawStretchPicRotate 00740450; UI_DrawHandlePic 005e9e50 -> R_AddCmdDrawStretchPic 00710080 -> RB_DrawStretchPic
// 0073ffe0). Retail writes commands the render thread executes into a tessellation buffer; the port runs the front end
// and the backend's vertex generation in one step and emits the quads through the engine-neutral command path
// (Lui.R_AddCmdDrawUIQuads: ILuiRenderSink.DrawUIQuads), in the same pixel space as LUI's own quads (the real viewport:
// 1:1 with the LUI root while the display is the LUI root's size).
//
// Corner order: the backend's quads are (x, y) (x1, y1) (x1', y1') (x', y') around the rotated rectangle; the sink's
// are (x0, y0) (x1, y0) (x0, y1) (x1, y1): sink corner i takes the backend vertices 0, 1, 3, 2.
//
// DrawText2D is the whole t6mp function: colour codes, the shadow and glow passes, fixed advance, newlines, kerning, the
// font icons (^H / ^I) and buttons (^B), the flash toggle (^F) and the text effects (the hud elem effect times, typewriter,
// pop-in, COD7 decode, pulse, jitter). The text-entry cursor and the redaction rectangles are loud traps: see DrawText2D.
// ============================================================================

internal sealed partial class LuiCodHudDraw
{
    // ---- the quad batch: consecutive quads of one material are one UI quads command ----

    internal sealed class QuadBatch
    {
        uint material_;
        readonly List<float> xyz_ = [];
        readonly List<float> st_ = [];
        readonly List<uint> color_ = [];

        public void Add(uint material, ReadOnlySpan<float> x, ReadOnlySpan<float> y, ReadOnlySpan<float> s, ReadOnlySpan<float> t,
            uint color)
        {
            if (color_.Count != 0 && material != material_)
                Flush();
            material_ = material;
            for (int i = 0; i < 4; ++i)
            {
                xyz_.Add(x[i]);
                xyz_.Add(y[i]);
                xyz_.Add(0.0f);
            }
            for (int i = 0; i < 4; ++i)
            {
                st_.Add(s[i]);
                st_.Add(t[i]);
            }
            color_.Add(color);
        }

        public void Flush()
        {
            if (color_.Count == 0)
                return;
            Lui.Lui.R_AddCmdDrawUIQuads(material_, (short)color_.Count, xyz_.ToArray(), st_.ToArray(), color_.ToArray(), 0);
            xyz_.Clear();
            st_.Clear();
            color_.Clear();
        }
    }

    // The quad the backend builds, as (x, y) per backend vertex 0..3, with the texture coordinates of each.
    static void AddBackendQuad(QuadBatch batch, uint material, float x0, float y0, float x1, float y1, float x2, float y2,
        float x3, float y3, float s0, float t0, float s1, float t1, uint color)
    {
        // sink corners: backend vertices 0, 1, 3, 2
        Span<float> xs = [x0, x1, x3, x2];
        Span<float> ys = [y0, y1, y3, y2];
        Span<float> ss = [s0, s1, s0, s1];
        Span<float> ts = [t0, t0, t1, t1];
        batch.Add(material, xs, ys, ss, ts, color);
    }

    // ===== t6mp 00740450: RB_DrawStretchPicRotate(material, x, y, w, width, height, s0, t0, s1, t1, sin, cos, color)
    //      (server 008ad810) =====
    // Four vertices: (x, y), (x + width cos, y + width sin), that point minus (height sin, -height cos) ... as the
    // reference: vert1 = (widthCos + x, widthSin + y), vert2 = (vert1.x + negHeightSin, vert1.y + heightCos), vert3 =
    // (negHeightSin + x, heightCos + y).
    static void RB_DrawStretchPicRotate(QuadBatch batch, uint material, float x, float y, float width, float height, float s0,
        float t0, float s1, float t1, float sin, float cos, uint color)
    {
        float widthSin = width * sin;
        float widthCos = width * cos;
        float y1 = widthSin + y;
        float x1 = widthCos + x;
        float negHeightSin = -(height * sin);
        float heightCos = height * cos;
        AddBackendQuad(batch, material, x, y, x1, y1, x1 + negHeightSin, y1 + heightCos, negHeightSin + x, heightCos + y, s0, t0,
            s1, t1, color);
    }

    // ===== t6mp 00745720: RB_DrawChar(material, x, y, w, width, height, sin, cos, glyph, color) (server 008b2a40) =====
    static void RB_DrawChar(QuadBatch batch, uint material, float x, float y, float width, float height, float sin, float cos,
        uint glyph, uint color)
    {
        ILuiAssets assets = Lui.Lui.Assets!;
        RB_DrawStretchPicRotate(batch, material, x, y, width, height, assets.ZoneF32(glyph + L.Glyph.s0),
            assets.ZoneF32(glyph + L.Glyph.t0), assets.ZoneF32(glyph + L.Glyph.s1), assets.ZoneF32(glyph + L.Glyph.t1), sin, cos,
            color);
    }

    // ===== t6mp 0073ffe0: RB_DrawStretchPic(material, x, y, w, h, s0, t0, s1, t1, color) (server 008ad3c0) =====
    static void RB_DrawStretchPic(QuadBatch batch, uint material, float x, float y, float w, float h, float s0, float t0, float s1,
        float t1, uint color)
    {
        float y1 = y + h;
        float x1 = x + w;
        AddBackendQuad(batch, material, x, y, x1, y, x1, y1, x, y1, s0, t0, s1, t1, color);
    }

    // ===== t6mp 00710080 (front end) + 0073ffe0: R_AddCmdDrawStretchPic(x, y, w, h, s0, t0, s1, t1, color, material) =====
    // R_AddCmdDrawStretchPicInternal: a null material is rgp.defaultMaterial; the colour packed (Byte4PackVertexColor);
    // then one RB_DrawStretchPic quad.
    internal void R_AddCmdDrawStretchPic(float x, float y, float w, float h, float s0, float t0, float s1, float t1, Vector4 color,
        uint material)
    {
        var batch = new QuadBatch();
        RB_DrawStretchPic(batch, material, x, y, w, h, s0, t0, s1, t1, Lui.Lui.R_ConvertColorToBytes(color.X, color.Y, color.Z, color.W));
        batch.Flush();
    }

    // ===== R_AddCmdDrawQuadPicWInternal (server 008a39d0): four physical corners (0..3 -> sink 0, 1, 3, 2) =====
    internal void R_AddCmdDrawQuadPic(Vector2 v0, Vector2 v1, Vector2 v2, Vector2 v3,
        float s0, float t0, float s1, float t1, Vector4 color, uint material)
    {
        var batch = new QuadBatch();
        AddBackendQuad(batch, material, v0.X, v0.Y, v1.X, v1.Y, v2.X, v2.Y, v3.X, v3.Y,
            s0, t0, s1, t1, Lui.Lui.R_ConvertColorToBytes(color.X, color.Y, color.Z, color.W));
        batch.Flush();
    }

    // ===== t6mp 005e9e50: UI_DrawHandlePic-style stretch pic (x, y, w, h, s0, t0, s1, t1, color, material) =====
    // Nothing is drawn for an alpha of exactly 0 (ucomiss against 0.0 with the parity test: a NaN alpha draws).
    internal void UI_DrawStretchPic(float x, float y, float w, float h, float s0, float t0, float s1, float t1, Vector4 color,
        uint material)
    {
        if (color.W == 0.0f)
            return;
        R_AddCmdDrawStretchPic(x, y, w, h, s0, t0, s1, t1, color, material);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Text
    // ---------------------------------------------------------------------------------------------------------------

    /// <summary>The 2D text command (GfxCmdDrawText2D) as DrawText2D reads it.</summary>
    internal sealed class Text2DCommand
    {
        public byte[] text = [];
        public float x, y, w;
        public uint font;
        public float xScale, yScale;
        public float rotation;
        public uint color;                  // packed r, g, b, a bytes
        public int maxChars;
        public uint flags;                  // cmd +0x30
        public uint glowColor;              // cmd +0x3c
        public int fxBirthTime, fxLetterTime, fxDecayStart, fxDecayDuration;
        public int fxRedactDecayStart, fxRedactDecayDuration;   // cmd +0x50 / +0x54
        public uint fxMaterial, fxMaterialGlow;                 // cmd +0x58 / +0x5c: the effect glyph strips
        public float param15;               // cmd +0x60
    }

    // The RB_LookupColor table (t6mp color_table 00d309b8: bytes r, g, b, a of ^0..^7).
    static readonly uint[] s_rbColorTable =
        [0xff000000, 0xff3333ff, 0xff00ff00, 0xff80ffff, 0xffff0000, 0xffffff00, 0xffff5cff, 0xffffffff];

    // ===== t6mp 007452e0: RB_LookupColor(c) (server 008b25c0) =====
    // ColorIndex(c) (004017c0: c - '0' below 10, else 7): below 8 the table; '8' the allies colour (00360cb08), '9' the
    // axis colour (00360cb04), both packed from the team colour dvars by 00736c20.
    uint RB_LookupColor(byte c)
    {
        int index = (byte)(c - 0x30) < 10 ? (byte)(c - 0x30) : 7;
        if (index < 8)
            return s_rbColorTable[index];
        if (c == (byte)'8' || c == (byte)'9')
        {
            Vector4 v = LuiRenderHostTeamColor(c == (byte)'8');
            return Lui.Lui.R_ConvertColorToBytes(v.X, v.Y, v.Z, v.W);
        }
        return 0xffffffff;
    }

    static Vector4 LuiRenderHostTeamColor(bool allies) =>
        (Lui.Lui.RenderHost ?? throw new InvalidOperationException("Lui.RenderHost is not set")).TeamColor(allies);

    // ColorIndex(c): 004017c0.
    static int ColorIndex(byte c) => (byte)(c - 0x30) < 10 ? (byte)(c - 0x30) : 7;

    // The glyph fields DrawText2D reads (Glyph: letter u16 @0, x0 s8 @2, y0 s8 @3, dx u8 @4, pixelWidth u8 @5, pixelHeight u8 @6).
    static int GlyphX0(uint g) => (sbyte)Lui.Lui.Assets!.ZoneU8(g + L.Glyph.x0);
    static int GlyphY0(uint g) => (sbyte)Lui.Lui.Assets!.ZoneU8(g + L.Glyph.y0);
    static int GlyphDx(uint g) => Lui.Lui.Assets!.ZoneU8(g + L.Glyph.dx);
    static int GlyphPixelWidth(uint g) => Lui.Lui.Assets!.ZoneU8(g + L.Glyph.pixelWidth);
    static int GlyphPixelHeight(uint g) => Lui.Lui.Assets!.ZoneU8(g + L.Glyph.pixelHeight);

    // Special letters drawn in white: 1..6, 0xe..0x19, 0x1c..0x1f, 0xbc, 0xbd (the icon glyph ranges).
    static bool IsIconLetter(uint letter) => letter - 1 <= 5 || letter - 0xe <= 0xb || letter - 0x1c <= 3 || letter == 0xbc || letter == 0xbd;

    // The text command flags DrawText2D reads (cmd +0x30).
    const uint TEXTFLAG_CURSOR = 0x2, TEXTFLAG_SHADOW = 0x4, TEXTFLAG_SHADOW_MORE = 0x8, TEXTFLAG_GLOW = 0x10,
        TEXTFLAG_GLOWCOLOR = 0x20, TEXTFLAG_PULSE = 0x40, TEXTFLAG_REDACT = 0x80, TEXTFLAG_NOALT = 0x100, TEXTFLAG_TYPEWRITER2 = 0x400,
        TEXTFLAG_DECODE = 0x800, TEXTFLAG_TYPEWRITER = 0x1000, TEXTFLAG_POPIN = 0x2000, TEXTFLAG_FADEIN = 0x4000,
        TEXTFLAG_JITTER = 0x8000, TEXTFLAG_DECODE2 = 0x10000, TEXTFLAG_FIXED = 0x1;

    // ===== t6mp 00710870: R_AddCmdDrawTextWithEffects(text, maxChars, font, x, y, w, xScale, yScale, rotation, color, style,
    //      glow, materials, fx times) (server 008a2a20) =====
    // The command: nothing for an empty text; the style 3 / 6 / 0x80 becomes the text flags 4 / 0xc / 1; a glow colour with an
    // alpha other than 0 adds the glow flags 0x30 and packs the glow colour (rgb * 0.1, alpha * the text alpha);
    // the effect times with both effect materials set (the retail globals 01140844 / 01140848, cgMedia.textDecodeCharacters /
    // Glow: registered with the cgame, so the test is the birth time's) and a nonzero birth time add the effect flags 0x880.
    // The siblings share the command and differ in the effect flag: R_AddCmdDrawTextWithCOD7DecodeEffects (server 008a2c80)
    // ors 0x10000, R_AddCmdDrawTextWithCOD7TypeWriterEffects (server 008a2eb0) ors 0x1000.
    internal enum TextEffect { Effects, Cod7Decode, Cod7TypeWriter }

    /// <summary>Diagnostics, NOT RETAIL: when set, the text of every 2D text command (the hud elems' and the legacy HUD
    /// menus' owner draws, e.g. the cursor hint) is appended; the scripted session's `until drawtext` reads and clears it.</summary>
    internal List<string>? DebugDrawnTexts;

    internal void R_AddCmdDrawTextWithEffects(ReadOnlySpan<byte> text, int maxChars, uint font, float x, float y, float w, float xScale,
        float yScale, float rotation, Vector4 color, int style, Vector4 glow, int fxBirthTime, int fxLetterTime, int fxDecayStart,
        int fxDecayDuration, bool cod7Decode = false, TextEffect effect = TextEffect.Effects)
    {
        if (cod7Decode)
            effect = TextEffect.Cod7Decode;
        if (text.Length == 0 || text[0] == 0)
            return;
        int length = text.IndexOf((byte)0);
        if (length < 0)
            length = text.Length;
        DebugDrawnTexts?.Add(System.Text.Encoding.Latin1.GetString(text[..length]));
        var cmd = new Text2DCommand
        {
            text = text[..length].ToArray(), x = x, y = y, w = w, font = font, xScale = xScale, yScale = yScale, rotation = rotation,
            maxChars = maxChars, param15 = 0.0f,
        };
        if (DvarBoolOrFalse("r_dualPlayActive"u8))
            cmd.yScale = cmd.yScale * 0.5f;
        cmd.color = Lui.Lui.R_ConvertColorToBytes(color.X, color.Y, color.Z, color.W);
        cmd.flags = style switch { 3 => 4u, 6 => 0xcu, 0x80 => 1u, _ => 0u };
        if (glow.W != 0.0f)
        {
            cmd.flags |= 0x30;
            cmd.glowColor = Lui.Lui.R_ConvertColorToBytes(glow.X * 0.10000000149011612f, glow.Y * 0.10000000149011612f,
                glow.Z * 0.10000000149011612f, color.W * glow.W);
        }
        if (fxBirthTime != 0)
        {
            cmd.flags |= effect switch
            {
                TextEffect.Cod7Decode => TEXTFLAG_DECODE2,
                TextEffect.Cod7TypeWriter => TEXTFLAG_TYPEWRITER,
                _ => TEXTFLAG_DECODE | TEXTFLAG_REDACT,                 // 0x880 (00710a09)
            };
            cmd.fxBirthTime = fxBirthTime; cmd.fxLetterTime = fxLetterTime;
            cmd.fxDecayStart = fxDecayStart; cmd.fxDecayDuration = fxDecayDuration;
        }
        RB_DrawText2DCmd(cmd);
    }

    bool DvarBoolOrFalse(ReadOnlySpan<byte> name)
    {
        Dvar? d = Dv(name);
        return d != null && Dvars.Dvar_GetBool(d);
    }

    // ===== RB_DrawText2DCmd (server 008b5be0): rotation degrees -> radians (0.017453292, 3c8efa35), fcos / fsin =====
    void RB_DrawText2DCmd(Text2DCommand cmd)
    {
        float angle = cmd.rotation * 0.017453292f;
        float cos = (float)Math.Cos((double)angle);
        float sin = (float)Math.Sin((double)angle);
        var batch = new QuadBatch();
        DrawText2D(batch, cmd, sin, cos);
        batch.Flush();
    }

    // ===== t6mp 007460d0: DrawText2D (server 008b33d0) =====
    // Transliterated from the t6mp body. x / y are the pen (retail advances the argument slots in place, and the pop-in
    // effect rewrites the scale slots the same way). The loop runs once, or twice with the glow flag (0x10): the second
    // pass draws the glow with the font's glow material.
    //
    // The effect state the prologue fills (t6mp 007461f2..007463c4), by command flag:
    //   0x800    the hud elem effect times (R_AddCmdDrawTextWithEffects ors 0x880): nothing drawn after decayStart +
    //            decayDuration; the string alpha decays (00745e80);
    //   0x400    the typewriter (007459b0): letters appear one per letterTime;
    //   0x1000   the same with the '_' caret on the last letter and per-letter decay (00745f60);
    //   0x2000   pop-in (00745a60): the newest letter is drawn at twice the scale;
    //   0x4000   redaction: the ^C colour shift and the ^L / ^U spans;
    //   0x10000  the COD7 decode (007458e0);
    //   0x40     the pulse effect (00745b10): a random last letter / effect glyph while typing.
    // 0x8000 jitters the pen from gJitterData, 0x100 is the alternate colour of ^2, 0x80 adds param15 * xScale to every
    // advance, 0x1 is the fixed advance of 'o'.
    //
    // Loud traps: the text-entry cursor (0x2: RB_DrawCursor 007457b0 blinks on the client realtime 011c7ee0, and no hud
    // front end sets the flag), the redaction rectangles (rgp.redactMaterial1..3: their registration is not recovered,
    // and no multiplayer script calls setredactfx) and the effect glyph strip of the pulse effect when its materials
    // (cgMedia.textDecodeCharacters / Glow) are not bound.
    internal void DrawText2D(QuadBatch batch, Text2DCommand cmd, float sin, float cos)
    {
        uint flags = cmd.flags;
        if ((flags & TEXTFLAG_CURSOR) != 0)
            throw new HksTrapException(0x007457b0, "DrawText2D: the text-entry cursor (RB_DrawCursor, realtime 011c7ee0) is not ported");
        ILuiAssets assets = Lui.Lui.Assets!;
        uint font = cmd.font;
        int time = SceneTime();
        float x = cmd.x, y = cmd.y;
        float xScale = cmd.xScale, yScale = cmd.yScale;
        int maxChars = cmd.maxChars;
        byte baseAlpha = (byte)(cmd.color >> 24);
        uint shadowColor = (uint)baseAlpha << 24;                       // [esp+0x68]: its alpha is replaced by an effect's
        float popScale = 1.0f;                                          // [esp+0xb4]
        float minY = float.MaxValue, maxY = -float.MaxValue;            // [esp+0x58] / [esp+0x60]
        bool lSpan = false, uSpan = false, shiftColor = false;          // [esp+0x26] / [esp+0x25] / [esp+0x24]
        int lCount = 0, uCount = 0;                                     // [esp+0x50] / [esp+0x48]
        byte shiftColorCode = 0;                                        // [esp+0xa8]
        uint redactAlpha = 0xff;                                        // [esp+0x44]
        bool flash = false;                                             // [esp+0x15]: persists across the passes
        int seedStart = 1;                                              // [esp+0x34]
        int randomLength = 0;                                           // [esp+0x80]: the COD7 decode's
        bool drawRandomCharAtEnd = false, typewriterCaret = false, popIn = false;   // [esp+0x14] / [esp+0x33] / [esp+0x31]
        bool decaying = false;                                          // [esp+0x13]
        int decayElapsed = 0;                                           // [esp+0x3c]
        bool fixedWidth = (flags & TEXTFLAG_FIXED) != 0;
        float fixedAdvance = fixedWidth ? (float)GlyphDx(Lui.Lui.R_GetCharacterGlyph(font, 0x6f)) : 0.0f;
        uint fontMaterial = assets.ZoneU32(font + L.Font_s.material);
        uint glowMaterial = 0;
        Span<float> lRects = stackalloc float[16];
        Span<float> uRects = stackalloc float[16];
        UpdateFlashClock();                                             // 007461ad..007461ea

        if ((flags & 0x800) != 0)
        {
            // 007461fa..0074623b. The second compare is against the birth time itself (cmp eax, [ebp+0x48]), as retail has it.
            int elapsed = unchecked(time - cmd.fxBirthTime);
            if (elapsed > unchecked(cmd.fxDecayStart + cmd.fxDecayDuration))
                return;
            if (elapsed <= cmd.fxBirthTime)
            {
                decayElapsed = unchecked(cmd.fxDecayDuration - elapsed);
                decaying = true;
            }
            else if (elapsed > cmd.fxDecayStart)
            {
                decayElapsed = elapsed - cmd.fxDecayStart;
                decaying = true;
            }
            seedStart = 0;
        }
        else if ((flags & 0x400) != 0 || (flags & 0x1000) != 0)
        {
            typewriterCaret = (flags & 0x400) == 0;
            if (!SetupTypewriterFXVars(cmd.text, maxChars, time, cmd.fxBirthTime, cmd.fxLetterTime, cmd.fxDecayStart,
                    cmd.fxDecayDuration, out drawRandomCharAtEnd, out seedStart, out maxChars, out decaying, out decayElapsed))
                return;
        }
        else if ((flags & 0x2000) != 0)
        {
            popIn = true;
            if (!SetupPopInFXVars(cmd.text, maxChars, time, cmd.fxBirthTime, cmd.fxLetterTime, cmd.fxDecayStart,
                    cmd.fxDecayDuration, ref popScale, out seedStart, out maxChars, out decaying, out decayElapsed))
                return;
        }
        else if ((flags & 0x4000) != 0)
        {
            // 007462fa..00746330
            int elapsed = unchecked(time - cmd.fxBirthTime);
            if (elapsed > unchecked(cmd.fxDecayStart + cmd.fxDecayDuration))
                return;
            if (elapsed > cmd.fxDecayStart)
            {
                decayElapsed = elapsed - cmd.fxDecayStart;
                decaying = true;
            }
        }
        else if ((flags & 0x10000) != 0)
        {
            DecodeState effect = SetupCOD7Decode(cmd.text, maxChars, time, cmd.fxBirthTime, cmd.fxLetterTime, cmd.fxDecayStart,
                cmd.fxDecayDuration);
            if (!effect.draw)
                return;
            maxChars = effect.maxLength;
            randomLength = effect.randomLength;
            decaying = effect.decaying;
            decayElapsed = effect.decayElapsed;
            seedStart = effect.seed;
        }
        else if ((flags & 0x40) != 0)
        {
            if (!SetupPulseFXVars(cmd.text, maxChars, time, cmd.fxBirthTime, cmd.fxLetterTime, cmd.fxDecayStart,
                    cmd.fxDecayDuration, out drawRandomCharAtEnd, out seedStart, out maxChars, out decaying, out decayElapsed))
                return;
        }

        int passes = 1;
        if ((flags & TEXTFLAG_GLOW) != 0)
        {
            glowMaterial = assets.ZoneU32(font + L.Font_s.glowMaterial);
            passes = 2;
        }
        if ((flags & TEXTFLAG_JITTER) != 0)
        {
            // 007463fd..007464fd: gJitterData[(time >> 5) % 0xb0] picks no jitter, a small one or a large one.
            int tick = time >> 5;
            byte kind = s_jitterData[(uint)tick % 0xb0];
            if (kind != 0)
            {
                int seed = tick;
                if (kind == 1)
                {
                    x = (float)(TextRand(ref seed) % 7 - 3) + x;
                    y = (float)(TextRand(ref seed) % 11 - 5) + y;
                }
                if (kind == 2)
                {
                    int dx = TextRand(ref seed) % 10 + 0x2d;
                    int dy = TextRand(ref seed) % 10 + 0x2d;
                    if (TextRand(ref seed) % 2 != 0)
                        dy = -dy;
                    x = (float)dx + x;
                    y = (float)dy + y;
                }
            }
        }
        float originX = x, originY = y;                                 // [esp+0x28] / [esp+0x38]
        byte[] text = new byte[cmd.text.Length + 8];
        cmd.text.CopyTo(text, 0);
        int pixelHeightOfFont = assets.ZoneI32(font + L.Font_s.pixelHeight);
        const float inv255 = 0.003921568859368563f;

        for (int pass = 0; pass < passes; ++pass)
        {
            int remaining = maxChars;                                   // [esp+0x2c]
            uint previous = 0;                                          // [esp+0xac]
            int cursor = 0;
            int seed = seedStart;                                       // [esp+0x5c]
            uint color = cmd.color;                                     // [esp+0x6c]
            float penX = originX, penY = originY;
            bool altColor = false;                                      // [esp+0x27]
            while (text[cursor] != 0 && remaining != 0)
            {
                uint letter = Lui.Lui.SEH_ReadCharFromString(text, ref cursor);
                bool skipDrawing = false;                               // [esp+0x32]
                byte letterAlpha = 0;                                   // [esp+0x16]
                bool extraFxChar = false;                               // [esp+0x17]
                int extraFxIndex = 0;                                   // [esp+0x4c]
                if (letter == '^' && text[cursor] != (byte)'^')
                {
                    byte c = text[cursor];
                    if (c >= '0' && c <= '9')
                    {
                        altColor = false;
                        if (ColorIndex(c) == ColorIndex((byte)'7'))
                            color = cmd.color;
                        else if ((flags & TEXTFLAG_NOALT) != 0 && ColorIndex(c) == 2)
                        {
                            // 00746685: MY_ALTCOLOR (00d309d8: e6 ff e6 dc), its alpha scaled by the text's.
                            uint a = (uint)(byte)(int)((float)0xdc * inv255 * ((float)baseAlpha * inv255) * 255.0f);
                            color = a << 24 | 0xe6ffe6;
                            altColor = true;
                        }
                        else
                            color = (uint)baseAlpha << 24 | RB_LookupColor(c) & 0xffffff;
                        ++cursor;
                        continue;
                    }
                    if (c == 'F')
                    {
                        flash = !flash;
                        ++cursor;
                        continue;
                    }
                }
                if ((flags & 0x4000) != 0 && letter == '^')
                {
                    // 00746791: the redaction escapes; any other escape drops the '^'.
                    byte c = text[cursor];
                    if (c == 'C')
                    {
                        ++cursor;
                        if (shiftColor)
                            shiftColor = false;
                        else
                        {
                            shiftColorCode = text[cursor];
                            ++cursor;
                            shiftColor = true;
                        }
                    }
                    else if (c == 'L')
                    {
                        if (lSpan)
                        {
                            ++lCount;
                            ++cursor;
                            lSpan = false;
                        }
                        else if (lCount < 4)
                        {
                            lRects[lCount * 4] = lRects[lCount * 4 + 1] = float.MaxValue;
                            lRects[lCount * 4 + 2] = lRects[lCount * 4 + 3] = -float.MaxValue;
                            ++cursor;
                            lSpan = true;
                        }
                    }
                    else if (c == 'U')
                    {
                        if (uSpan)
                        {
                            ++uCount;
                            ++cursor;
                            uSpan = false;
                        }
                        else if (uCount < 4)
                        {
                            uRects[uCount * 4] = uRects[uCount * 4 + 1] = float.MaxValue;
                            uRects[uCount * 4 + 2] = uRects[uCount * 4 + 3] = -float.MaxValue;
                            ++cursor;
                            uSpan = true;
                        }
                    }
                    continue;
                }

                // 007468b6: the substituted letters of the effects.
                if (remaining <= randomLength && letter != 0x20)
                {
                    int next = TextRand(ref seed);
                    letter = (uint)"023456789"[TextRand(ref next) % 9];
                    letterAlpha = 0xc0;
                }
                else if (randomLength > 0)
                    letterAlpha = 0xff;
                else if (drawRandomCharAtEnd && remaining == 1)
                {
                    int next = seed;
                    letter = (uint)"ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz1234567890"[TextRand(ref next) % 62];
                    letterAlpha = 0xc0;
                    if (TextRand(ref seed) % 2 != 0)
                    {
                        extraFxChar = true;
                        letter = 0x4f;
                    }
                }

                if (typewriterCaret && remaining == 1)
                    letter = 0x5f;
                else if (letter == '^')
                {
                    byte c = text[cursor];
                    if (c == 'H' || c == 'I')
                    {
                        // 00746a11: a font icon ("^H" / "^I", two size bytes, a length byte, the material name).
                        float lx = penX - originX, ly = penY - originY;
                        float ix = lx * cos + originX - ly * sin;
                        float iy = ly * cos + originY + lx * sin;
                        float width;
                        if (flash && !flashToggle_)
                            width = (float)IconUnits((sbyte)text[cursor + 1], pixelHeightOfFont) * xScale;
                        else
                            width = RB_DrawHudIcon(batch, text, cursor, font, ix, iy, sin, cos, xScale, yScale, color);
                        penX = width + penX;
                        if ((flags & 0x80) != 0)
                            penX = xScale * cmd.param15 + penX;
                        cursor = cursor + (sbyte)text[cursor + 3] + 4;
                        --remaining;
                        continue;
                    }
                    if (c == 'B')
                    {
                        // 00746b15: a button icon ("^B<name>^").
                        float lx = penX - originX, ly = penY - originY;
                        float ix = lx * cos + originX - ly * sin;
                        float iy = ly * cos + originY + lx * sin;
                        uint buttonColor = flash && !flashToggle_ ? 0xffffffu : cmd.color;
                        float width = RB_DrawButton(batch, text, cursor, ix, iy, sin, cos, font, xScale, yScale, buttonColor,
                            out int buttonLength);
                        penX = width + penX;
                        if ((flags & 0x80) != 0)
                            penX = xScale * cmd.param15 + penX;
                        cursor += buttonLength;
                        --remaining;
                        continue;
                    }
                }
                else if (letter == 10)
                {
                    penX = originX;
                    penY = (float)pixelHeightOfFont * yScale + penY;
                    continue;
                }
                else if (letter == 13)
                {
                    penX = originX;
                    continue;
                }

                // 007469ae: one glyph.
                uint authored = letter;
                if (decaying)
                {
                    if ((flags & 0x1000) != 0)
                        GetDecayingLetterInfo(ref seed, decayElapsed, cmd.fxDecayDuration, out skipDrawing, out letterAlpha,
                            out extraFxChar);
                    else
                        letterAlpha = DecayingStringAlpha(decayElapsed, cmd.fxDecayDuration, (byte)(color >> 24));
                }
                if (extraFxChar)
                {
                    int next = seed;
                    extraFxIndex = TextRand(ref next);
                }
                uint glyph = Lui.Lui.R_GetCharacterGlyph(font, letter);
                int kerning = Lui.Lui.R_GetKerningAmount(font, (int)previous, (int)letter);
                penX = (float)kerning * xScale + penX;
                previous = letter;
                float advance;
                float centre = 0.0f;
                if (letter != authored)
                {
                    // A substituted letter is centred on the authored one and advances by it.
                    uint authoredGlyph = Lui.Lui.R_GetCharacterGlyph(font, authored);
                    centre = (float)GlyphPixelWidth(authoredGlyph) * 0.5f - (float)GlyphPixelWidth(glyph) * 0.5f;
                    advance = GlyphDx(authoredGlyph);
                }
                else
                    advance = GlyphDx(glyph);
                float offsetX = ((float)GlyphX0(glyph) + centre) * xScale;
                float offsetY = (float)GlyphY0(glyph) * yScale;
                if (popIn && remaining == 1)
                {
                    // 00746d6c: the scales stay enlarged for the rest of the command.
                    float newYScale = popScale * yScale;
                    offsetY = (popScale + 1.0f) * offsetY * 0.5f;
                    xScale = popScale * xScale;
                    yScale = newYScale;
                }
                uint drawColor = IsIconLetter(letter) ? (color & 0xff000000) | 0xffffff : color;
                if (decaying || (drawRandomCharAtEnd && remaining == 1) || randomLength > 0)
                {
                    drawColor = (drawColor & 0xffffff) |
                        (uint)(byte)(int)((float)(drawColor >> 24) * inv255 * ((float)letterAlpha * inv255) * 255.0f) << 24;
                    shadowColor = (shadowColor & 0xffffff) | (uint)letterAlpha << 24;
                }
                if (shiftColor)
                {
                    uint target = (drawColor & 0xff000000) | RB_LookupColor(shiftColorCode) & 0xffffff;
                    drawColor = GetShiftColor(target, time, cmd.fxBirthTime,
                        unchecked(cmd.fxRedactDecayStart + cmd.fxRedactDecayDuration), cmd.fxRedactDecayDuration, drawColor);
                }
                if (!skipDrawing)
                {
                    bool visible = !flash || flashToggle_;
                    if (pass == 0)
                    {
                        if ((flags & TEXTFLAG_SHADOW) != 0)
                        {
                            float scale = (flags & TEXTFLAG_SHADOW_MORE) != 0 ? 2.0f : 1.0f;
                            float c0 = scale * xScale + (offsetX + penX) - originX;
                            float dy = scale * yScale + (offsetY + penY) - originY;
                            float sx = c0 * cos + originX - dy * sin;
                            float sy = dy * cos + originY + c0 * sin;
                            if (visible)
                                DrawGlyphOrFxChar(batch, extraFxChar, cmd.fxMaterial, fontMaterial, extraFxIndex, sx, sy,
                                    (float)GlyphPixelWidth(glyph) * xScale, (float)GlyphPixelHeight(glyph) * yScale, sin, cos, glyph,
                                    shadowColor);
                        }
                        float b0 = offsetX + penX - originX;
                        float a8 = offsetY + penY - originY;
                        float e8 = b0 * cos + originX;
                        float mx = e8 - a8 * sin;
                        float my = a8 * cos + originY + b0 * sin;
                        if (visible)
                            DrawGlyphOrFxChar(batch, extraFxChar, cmd.fxMaterial, fontMaterial, extraFxIndex, mx, my,
                                (float)GlyphPixelWidth(glyph) * xScale, (float)GlyphPixelHeight(glyph) * yScale, sin, cos, glyph,
                                drawColor);
                        if (lSpan || uSpan)
                        {
                            // 007471bb: the redaction span grows over the glyphs drawn inside it.
                            redactAlpha = drawColor >> 24;
                            Span<float> rect = lSpan ? lRects.Slice(lCount * 4, 4) : uRects.Slice(uCount * 4, 4);
                            if (rect[0] > mx)
                                rect[0] = mx;
                            float right = (float)GlyphDx(glyph) * xScale + penX;
                            if (right > rect[2])
                                rect[2] = right;
                            if (GlyphLetter(glyph) != 0x20)
                            {
                                float top = penY - (float)GlyphPixelHeight(glyph);
                                if (minY > top)
                                    minY = top;
                                if (penY > maxY)
                                    maxY = penY;
                            }
                        }
                    }
                    else if (pass == 1 && ((flags & TEXTFLAG_NOALT) == 0 || altColor))
                    {
                        // the glow: four offset copies of the glyph with the glow material
                        uint glow;
                        if ((flags & TEXTFLAG_GLOWCOLOR) != 0)
                            glow = (cmd.glowColor & 0xffffff) | (drawColor & 0xff000000);
                        else
                            glow = DimColor(drawColor);
                        float k1 = (float)GlyphPixelWidth(glyph) * -0.75f * 0.5f * xScale;
                        float k2 = (float)GlyphPixelHeight(glyph) * -0.125f * 0.5f * yScale;
                        float baseX = offsetX + penX + k1;
                        float baseY = offsetY + penY + k2;
                        for (int i = 0; i < 4; ++i)
                        {
                            float ox = s_glowOffsets[i * 2] * 2.0f;
                            float oy = s_glowOffsets[i * 2 + 1] * 2.0f;
                            float gx = ox * xScale + baseX - originX;
                            float gy = oy * yScale + baseY - originY;
                            float rx = gx * cos + originX - gy * sin;
                            float ry = gy * cos + originY + gx * sin;
                            if (!visible)
                                continue;
                            if (extraFxChar)
                                DrawTextFxExtraCharacter(batch, cmd.fxMaterialGlow, extraFxIndex, rx, ry,
                                    (float)GlyphPixelWidth(glyph) * xScale, (float)GlyphPixelHeight(glyph) * yScale, sin, cos, glow);
                            else
                                RB_DrawChar(batch, glowMaterial, rx, ry, (float)GlyphPixelWidth(glyph) * xScale * 1.75f,
                                    (float)GlyphPixelHeight(glyph) * yScale * 1.125f, sin, cos, glyph, glow);
                        }
                    }
                }
                penX = (fixedWidth ? fixedAdvance : advance) * xScale + penX;
                if ((flags & 0x80) != 0)
                    penX = xScale * cmd.param15 + penX;
                --remaining;
            }
        }
        if ((flags & 0x4000) != 0 && (lCount > 0 || uCount > 0))
        {
            _ = redactAlpha; _ = minY; _ = maxY;
            throw new HksTrapException(0x007476c8,
                "DrawText2D: the redaction rectangles (SetupRedactFXVars 00745d20 over rgp.redactMaterial1..3) are not ported");
        }
    }

    // The scene time the 2D text effects read (gfxCmdBufSourceState.sceneDef.time, t6mp 03a59528): the cgame's time.
    int SceneTime() => engine_.cgArray is { } cg ? cg.time : 0;

    // 007461ad..007461ea: bFlashToggle (0106577c) flips every 176 ms of Sys_Milliseconds (005bd480); "^F" text is drawn
    // only while it is set.
    int lastFlashTime_;
    bool flashToggle_;
    void UpdateFlashClock()
    {
        if (lastFlashTime_ == 0)
            lastFlashTime_ = Lui.Lui.Sys_Milliseconds();
        int flashTime = unchecked(Lui.Lui.Sys_Milliseconds() - lastFlashTime_);
        if (flashTime > 0xaf)
        {
            lastFlashTime_ = Lui.Lui.Sys_Milliseconds();
            flashToggle_ = !flashToggle_;
        }
    }

    // gJitterData (t6mp 01064410, 0xb0 bytes): 1 at 2, 40, 51, 76, 81, 106, 117, 141, 159, 166; 2 at 28.
    static readonly byte[] s_jitterData = BuildJitterData();
    static byte[] BuildJitterData()
    {
        var data = new byte[0xb0];
        foreach (int i in (ReadOnlySpan<int>)[2, 40, 51, 76, 81, 106, 117, 141, 159, 166])
            data[i] = 1;
        data[28] = 2;
        return data;
    }

    static int GlyphLetter(uint g) => Lui.Lui.Assets!.ZoneU16(g + L.Glyph.letter);

    // ===== t6mp 00470cc0: the text effects' LCG step (seed = seed * 0x41c64e6d + 0x3039; bits 16..30) =====
    static int TextRand(ref int seed)
    {
        seed = unchecked(seed * 0x41c64e6d + 0x3039);
        return TextRandValue(seed);
    }

    // ((b - 16) * pixelHeight + 16) / 32, the signed division of the icon size bytes (00746a6d, 007453ab).
    static int IconUnits(int sizeByte, int pixelHeight)
    {
        int v = unchecked((sizeByte - 0x10) * pixelHeight + 0x10);
        return (v + (v >> 31 & 0x1f)) >> 5;
    }

    // ===== t6mp 0065a4b0: the printed length of a text: letters, without colour codes, newlines and carriage returns =====
    internal static int PrintStrlen(byte[] source)
    {
        byte[] text = new byte[source.Length + 4];
        source.CopyTo(text, 0);
        int cursor = 0, length = 0;
        while (text[cursor] != 0)
        {
            uint letter = Lui.Lui.SEH_ReadCharFromString(text, ref cursor);
            if (letter == '^' && text[cursor] != (byte)'^' && text[cursor] >= '0' && text[cursor] <= '9')
                ++cursor;
            else if (letter != 10 && letter != 13)
                ++length;
        }
        return length;
    }

    // ===== t6mp 007459b0: SetupTypewriterFXVars(eax = text, ecx = maxLength, birth, letterTime, decayStart, decayDuration,
    //      &drawRandCharAtEnd, &randSeed, &maxLength, &decaying, &decayTimeElapsed) =====
    internal static bool SetupTypewriterFXVars(byte[] text, int maxLength, int time, int birth, int letterTime, int decayStart,
        int decayDuration, out bool drawRandCharAtEnd, out int randSeed, out int resultMaxLength, out bool decaying,
        out int decayElapsed)
    {
        int elapsed = unchecked(time - birth);
        int length = Math.Min(PrintStrlen(text), maxLength);
        drawRandCharAtEnd = false; decaying = false; decayElapsed = 0;
        if (elapsed > unchecked(decayStart + decayDuration))
        {
            randSeed = 1; resultMaxLength = maxLength;
            return false;
        }
        if (elapsed <= unchecked(length * letterTime))
            maxLength = elapsed / letterTime;
        else if (elapsed > decayStart)
        {
            decayElapsed = elapsed - decayStart;
            decaying = true;
        }
        randSeed = 0; resultMaxLength = maxLength;
        return true;
    }

    // ===== t6mp 00745a60: SetupPopInFXVars: the typewriter's timing, and the newest letter's scale (2.0, 00d30a00) =====
    internal static bool SetupPopInFXVars(byte[] text, int maxLength, int time, int birth, int letterTime, int decayStart,
        int decayDuration, ref float sizeIncrease, out int randSeed, out int resultMaxLength, out bool decaying,
        out int decayElapsed)
    {
        int elapsed = unchecked(time - birth);
        int length = Math.Min(PrintStrlen(text), maxLength);
        decaying = false; decayElapsed = 0;
        if (elapsed > unchecked(decayDuration + decayStart))
        {
            randSeed = 1; resultMaxLength = maxLength;
            return false;
        }
        if (elapsed <= unchecked(length * letterTime))
            maxLength = elapsed / letterTime;
        else if (elapsed > decayStart)
        {
            decayElapsed = elapsed - decayStart;
            decaying = true;
        }
        sizeIncrease = 2.0f;
        randSeed = 0; resultMaxLength = maxLength;
        return true;
    }

    // ===== t6mp 00745b10: SetupPulseFXVars (same arguments as the typewriter's) =====
    // While typing: one more letter than the elapsed letter times, a random last letter, the seed from the quarter of the
    // letter time. Once typed and past decayStart: the decay, seeded from the length and the birth time.
    internal static bool SetupPulseFXVars(byte[] text, int maxLength, int time, int birth, int letterTime, int decayStart,
        int decayDuration, out bool drawRandCharAtEnd, out int randSeed, out int resultMaxLength, out bool decaying,
        out int decayElapsed)
    {
        int elapsed = unchecked(time - birth);
        int length = Math.Min(PrintStrlen(text), maxLength);
        drawRandCharAtEnd = false; decaying = false; decayElapsed = 0;
        int seed = 1;
        if (elapsed > unchecked(decayDuration + decayStart))
        {
            randSeed = 1; resultMaxLength = maxLength;
            return false;
        }
        if (elapsed < unchecked(length * letterTime))
        {
            int typed = elapsed / letterTime;
            drawRandCharAtEnd = true;
            int rest = unchecked(elapsed - typed * letterTime);
            int quarter = (letterTime + (letterTime >> 31 & 3)) >> 2;
            if (quarter != 0)
                rest = rest / quarter;
            seed = unchecked(rest + length + typed + birth);
            TextRand(ref seed);
            TextRand(ref seed);
            maxLength = typed + 1;
        }
        else if (elapsed > decayStart)
        {
            seed = unchecked(length + birth);
            decaying = true;
            TextRand(ref seed);
            TextRand(ref seed);
            decayElapsed = elapsed - decayStart;
        }
        randSeed = seed; resultMaxLength = maxLength;
        return true;
    }

    // ===== t6mp 00745f60: GetDecayingLetterInfo(letter, eax = &randSeed, decayTimeElapsed, edi = fxDecayDuration, ...) =====
    // The letter is skipped once the elapsed decay passes its random slot: (rand % n) * (duration / n) with
    // n = (int)(duration * 0.001 * 30). The letter is unchanged, its alpha 255, no effect glyph. A duration under 34 ms
    // divides by zero, as retail does.
    internal static void GetDecayingLetterInfo(ref int randSeed, int decayElapsed, int decayDuration, out bool skipDrawing,
        out byte alpha, out bool drawExtraFxChar)
    {
        int slots = (int)((float)decayDuration * 0.0010000000474974513f * 30.0f);
        int slot = TextRand(ref randSeed) % slots;
        skipDrawing = decayElapsed >= unchecked(slot * (decayDuration / slots));
        alpha = 0xff;
        drawExtraFxChar = false;
    }

    // ===== t6mp 00745c50: GetShiftColor(target, fxBirthTime, start; ecx = decayStart, edx = decayDuration) =====
    internal static uint GetShiftColor(uint target, int time, int birth, int decayStart, int decayDuration, uint start)
    {
        int elapsed = unchecked(time - birth);
        if (elapsed > unchecked(decayStart + decayDuration))
            return target;
        if (elapsed <= decayStart)
            return start;
        float fraction = (float)(elapsed - decayStart) / (float)decayDuration;
        static uint Channel(uint t, uint s, float f) => (uint)(byte)(int)((float)((int)t - (int)s) * f + (float)s);
        return Channel(target & 0xff, start & 0xff, fraction) |
            Channel(target >> 8 & 0xff, start >> 8 & 0xff, fraction) << 8 |
            Channel(target >> 16 & 0xff, start >> 16 & 0xff, fraction) << 16 | (start & 0xff000000);
    }

    void DrawGlyphOrFxChar(QuadBatch batch, bool extraFxChar, uint fxMaterial, uint fontMaterial, int extraFxIndex, float x,
        float y, float width, float height, float sin, float cos, uint glyph, uint color)
    {
        if (extraFxChar)
            DrawTextFxExtraCharacter(batch, fxMaterial, extraFxIndex, x, y, width, height, sin, cos, color);
        else
            RB_DrawChar(batch, fontMaterial, x, y, width, height, sin, cos, glyph, color);
    }

    // ===== t6mp 00746020: DrawTextFxExtraCharacter(material, eax = charIndex, x, y, w, width, height, sin, cos; ecx = color)
    //      (server 008b3320) =====
    // One of the sixteen cells of the effect glyph strip: s = (charIndex % 16) * 0.0625 .. + 0.0625.
    static void DrawTextFxExtraCharacter(QuadBatch batch, uint material, int charIndex, float x, float y, float width,
        float height, float sin, float cos, uint color)
    {
        if (material == 0)
            throw new HksTrapException(0x00746020,
                "DrawTextFxExtraCharacter: the effect glyph strip (cgMedia.textDecodeCharacters / Glow) is not bound");
        int cell = charIndex % 16;
        float s0 = (float)cell * 0.0625f;
        RB_DrawStretchPicRotate(batch, material, x, y, width, height, s0, 0.0f, s0 + 0.0625f, 1.0f, sin, cos, color);
    }

    // ===== t6mp 00745330: RB_DrawHudIcon(eax = text, ecx = font, x, y, sin, cos, xScale, yScale, color) (server 008b2610) =====
    // text is at the 'H' / 'I': the two size bytes, the name length and the material name follow. 'I' mirrors the icon.
    // A truncated escape draws "$default" at 32 x 32. The icon is centred on the font's line. Returns its width.
    float RB_DrawHudIcon(QuadBatch batch, byte[] text, int at, uint font, float x, float y, float sin, float cos, float xScale,
        float yScale, uint color)
    {
        float s0 = text[at] == (byte)'H' ? 0.0f : 1.0f;
        float s1 = text[at] == (byte)'H' ? 1.0f : 0.0f;
        int pixelHeight = Lui.Lui.Assets!.ZoneI32(font + L.Font_s.pixelHeight);
        if (text[at + 1] != 0 && text[at + 2] != 0 && text[at + 3] != 0 && text[at + 4] != 0)
        {
            float width = (float)IconUnits((sbyte)text[at + 1], pixelHeight) * xScale;
            float height = (float)IconUnits((sbyte)text[at + 2], pixelHeight) * yScale;
            int length = (sbyte)text[at + 3];
            if (length < 0)
                throw new HksTrapException(0x0074542b, "RB_DrawHudIcon: a negative material name length (retail's memcpy faults)");
            y = y - ((float)pixelHeight * yScale + height) * 0.5f;
            ReadOnlySpan<byte> name = text.AsSpan(at + 4, length);
            int end = name.IndexOf((byte)0);
            if (end >= 0)
                name = name[..end];
            uint material = name.Length == 0 ? Lui.Lui.Assets!.DefaultMaterial : Lui.Lui.LUI_Material_RegisterHandle_desc(name);
            RB_DrawStretchPicRotate(batch, material, x, y, width, height, s0, 0.0f, s1, 1.0f, sin, cos, color);
            return width;
        }
        y = y - ((float)pixelHeight * yScale + 32.0f) * 0.5f;
        RB_DrawStretchPicRotate(batch, Lui.Lui.LUI_Material_RegisterHandle_desc("$default"u8), x, y, 32.0f, 32.0f, s0, 0.0f, s1,
            1.0f, sin, cos, color);
        return 32.0f;
    }

    // ===== t6mp 007455e0: RB_DrawButton(ecx = text, x, y, sin, cos, font, xScale, yScale, color, &charLength)
    //      (server 008b28c0) =====
    // text is at the 'B'; the name runs to the closing '^' (at most 63 characters); charLength counts the 'B', the name and
    // the '^'. The icon comes from R_GetFontIconEntryInfo (007384e0), centred on the font's line. Returns its width.
    float RB_DrawButton(QuadBatch batch, byte[] text, int at, float x, float y, float sin, float cos, uint font, float xScale,
        float yScale, uint color, out int charLength)
    {
        int i = 1;
        while (text[at + i] != (byte)'^' && i < 0x40)
            ++i;
        charLength = i + 1;
        int pixelHeight = Lui.Lui.Assets!.ZoneI32(font + L.Font_s.pixelHeight);
        LuiFontIconInfo info = (Lui.Lui.RenderHost ?? throw new InvalidOperationException("Lui.RenderHost is not set"))
            .R_GetFontIconEntryInfo(text.AsSpan(at + 1, i - 1), pixelHeight);
        float size = pixelHeight;
        float height = size * info.Height * yScale;
        float width = size * info.Width * xScale;
        y = y - (size * yScale + height) * 0.5f;
        RB_DrawStretchPicRotate(batch, info.Material, x, y, width, height, 0.0f, 0.0f, 1.0f, 1.0f, sin, cos, color);
        return width;
    }

    internal readonly record struct DecodeState(bool draw, int maxLength, int randomLength, bool decaying, int decayElapsed, int seed);

    // t6mp 007458e0 (server 008b2c00): strict lifetime/reveal boundaries and two CRT LCG steps
    // seeded from scene time / 50; each draw pass restarts the same seed.
    internal static DecodeState SetupCOD7Decode(byte[] source, int maxLength, int time, int birth, int letterTime, int decayStart, int duration)
    {
        int length = Math.Min(PrintStrlen(source), maxLength);
        int elapsed = unchecked(time - birth);
        if (unchecked(decayStart + duration) < elapsed) return new(false, maxLength, 0, true, 0, 0);
        if (unchecked(length * letterTime) < elapsed && decayStart < elapsed)
            return new(true, maxLength, 0, true, elapsed - decayStart, 0);
        int randomLength = length - elapsed / letterTime; // Retail retains its division-by-zero failure for invalid authored timing.
        int seed = unchecked((time / 50) * -0x3d5d6597 - 0x2c23e982);
        return new(true, length, randomLength, false, 0, seed);
    }

    static int TextRandValue(int state) => (unchecked(state + ((state >> 31) & 0xffff)) >> 16) & 0x7fff;

    internal static byte DecayingStringAlpha(int elapsed, int duration, byte alpha)
    {
        // t6mp 00745e80: duration * .001f * 30 truncation gate, followed by x87 nearest-even rounding.
        if ((int)((float)duration * 0.0010000000474974513f * 30.0f) < 1) return 0;
        float value = elapsed > duration ? 1.0f : (1.0f - (float)elapsed / duration) * alpha * 0.003921568859368563f;
        return (byte)Math.Clamp((int)Math.Round((double)(value * 255.0f) + 9.313225746154785e-10, MidpointRounding.ToEven), 0, 255);
    }

    // The glow colour scale (t6mp 00c48f18 = 0.06) applied to each colour byte (float multiply, truncated).
    static uint DimColor(uint color)
    {
        static uint Scale(uint b) => (uint)(byte)(int)((float)b * 0.05999999865889549f);
        return (color & 0xff000000) | Scale(color & 0xff) | Scale(color >> 8 & 0xff) << 8 | Scale(color >> 16 & 0xff) << 16;
    }

    // MY_OFFSETS (t6mp 00d309e0): the four glow offsets.
    static readonly float[] s_glowOffsets = [-1.0f, -1.0f, -1.0f, 1.0f, 1.0f, -1.0f, 1.0f, 1.0f];
}
