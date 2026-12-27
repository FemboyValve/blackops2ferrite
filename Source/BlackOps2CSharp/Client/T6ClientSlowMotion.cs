using System.Globalization;
using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// Slow motion on the client process (Z-10c): the CS_SLOWMOTION configstring (0xe, "<startTime> <ms> <start> <end>", written
// by the server's setslowmotion, Server/GFxBuiltins.cs) and the time-scale lerps it starts. All of it is process state of
// the client executable (t6zm addresses; the dedicated server's recovered names as the map):
//   g_slowmoCommon             t6zm 025b9c08 (SlowMotionCommon: enable +0, type +4, delayMsec +8, start/endTimescale +0xc /
//                              +0x10, start/endMsec +0x14 / +0x18, viewTimescale +0x1c, viewEnable +0x20, viewType +0x24,
//                              viewStart/EndTimescale +0x28 / +0x2c, viewStart/EndMsec +0x30 / +0x34)
//   com_codeTimeScale          t6zm 02538a04      com_frameTime  t6zm 025ba4b8
//   CG_ParseTimeScale          t6zm 004b9750 (t6mp 0041deb0; CG_ConfigStringModified's case 0xe, t6zm 007cffce)
//   Com_SetSlowMotion          t6zm 00670fb0 (server 0066b830)
//   Com_UpdateSlowMotion       inlined in Com_Frame, t6zm 0088b304..0088b38d (server 0066b930)
//   the view time-scale lerp   t6zm 004d3bf0 (CL_CreateCmd 007e76ed: CL_MouseMove's frame time)
//   the init values            Com_Init's tail, t6zm 00559aa0..00559ac2 (codeTimeScale 1, viewTimescale 1)
// ============================================================================
internal sealed class T6SlowMotion
{
    // g_slowmoCommon (t6zm 025b9c08).
    internal bool Enable;
    internal int Type, DelayMsec;
    internal float StartTimescale, EndTimescale;
    internal int StartMsec, EndMsec;
    internal float ViewTimescale = 1.0f;                // 00559ac2
    internal bool ViewEnable;
    internal int ViewType;
    internal float ViewStartTimescale, ViewEndTimescale;
    internal int ViewStartMsec, ViewEndMsec;
    /// <summary>com_codeTimeScale (t6zm 02538a04): the game time scale Com_TimeScaleMsec multiplies a frame by.</summary>
    internal float CodeTimeScale = 1.0f;               // 00559aba
    /// <summary>com_frameTime (t6zm 025ba4b8): the process clock in ms (the start / end times are offsets of it).</summary>
    internal int FrameTime;
    /// <summary>cg.slowMotionModified (cg +0x48080): CG_ParseTimeScale sets it; CL_SetCGameTime clears it after
    /// CL_AdjustTimeDelta.</summary>
    internal bool CgSlowMotionModified;

    // ===== t6zm 004bd840: the slow-motion reset (SV_MapRestart / SV_SpawnServer's 00443f05) =====
    internal void Reset()
    {
        Enable = false;
        ViewEnable = false;
        ViewTimescale = 1.0f;
        DelayMsec = 0;
    }

    // ===== t6zm 00670fb0: Com_SetSlowMotion(startTimescale, endTimescale, deltaMsec) =====
    // No delay. Equal scales (ucomiss: ordered and equal) end every lerp at that scale. Otherwise both lerps restart: the
    // start / end times are where the current scale (com_codeTimeScale, the view's viewTimescale) would sit on the line
    // from start to end over deltaMsec, offset by com_frameTime (each (float) product / quotient, cvttss2si, int add).
    internal void SetSlowMotion(float startTimescale, float endTimescale, int deltaMsec)
    {
        DelayMsec = 0;                                                                          // 00670fc2
        if (endTimescale == startTimescale)                                                     // 00670fbe..00670fcb
        {
            CodeTimeScale = endTimescale;                                                       // 00670fcd
            Enable = false;
            ViewTimescale = endTimescale;
            ViewEnable = false;
            return;
        }
        float delta = deltaMsec;                                                                // 00670fea cvtdq2ps
        float span = endTimescale - startTimescale;                                             // 00671006
        int frameTime = FrameTime;                                                              // 00670ff0
        float viewTimescale = ViewTimescale;
        StartMsec = unchecked(T6PmoveMath.Cvttss2si(((startTimescale - CodeTimeScale) * delta) / span) + frameTime);   // 00670ff5..00671039
        StartTimescale = startTimescale;
        ViewStartTimescale = startTimescale;
        Type = 0;
        ViewType = 0;
        EndTimescale = endTimescale;
        ViewEndTimescale = endTimescale;
        ViewStartMsec = unchecked(T6PmoveMath.Cvttss2si(((startTimescale - viewTimescale) * delta) / span) + frameTime);   // 00671031..00671079
        EndMsec = unchecked(T6PmoveMath.Cvttss2si(((endTimescale - CodeTimeScale) * delta) / span) + frameTime);       // 0067101e..0067107f
        ViewEndMsec = unchecked(T6PmoveMath.Cvttss2si(((endTimescale - viewTimescale) * delta) / span) + frameTime);    // 0067105d..0067109b
        Enable = true;
        ViewEnable = true;
    }

    // ===== t6zm 0088b304..0088b38d: Com_Frame's Com_UpdateSlowMotion(msec) =====
    // A pending delay counts down first. A running lerp moves com_codeTimeScale by (end - start) * msec / (endMsec -
    // startMsec); it ends at the end scale once it reaches or passes it (comiss: an unordered value never does), or at
    // once when the two times or the two scales are equal.
    internal void UpdateSlowMotion(int msec)
    {
        if (DelayMsec > 0)                                                                      // 0088b304
        {
            DelayMsec -= msec;                                                                  // 0088b30f
            return;
        }
        if (!Enable) return;                                                                    // 0088b317
        float end = EndTimescale;
        if (EndMsec != StartMsec)                                                               // 0088b333
        {
            float start = StartTimescale;
            float scale = ((end - start) * msec) / (float)unchecked(EndMsec - StartMsec) + CodeTimeScale;   // 0088b346..0088b361
            bool reached = (end > start && scale >= end) || (start > end && end >= scale) || start == end;   // 0088b353..0088b381
            if (!reached)
            {
                CodeTimeScale = scale;                                                          // 0088b38d
                return;
            }
        }
        Enable = false;                                                                         // 0088b383..0088b386
        CodeTimeScale = end;
    }

    // ===== t6zm 004d3bf0: the view time-scale lerp of a client frame (CL_CreateCmd 007e76ed, CL_MouseMove's delta time) =====
    // ms = seconds * 1000. A running view lerp moves viewTimescale by (viewEnd - viewStart) * ms / (viewEndMsec -
    // viewStartMsec) and ends as Com_UpdateSlowMotion's does. The result is (viewTimescale * ms) * 0.001, at least 0.001.
    internal float ViewFrameSeconds(float seconds)
    {
        float ms = seconds * 1000.0f;                                                           // 004d3bf7..004d3bfd (c08c8c)
        float scale;
        if (ViewEnable)                                                                         // 004d3bf0
        {
            float end = ViewEndTimescale;
            scale = end;
            if (ViewEndMsec != ViewStartMsec)                                                   // 004d3c1a
            {
                float start = ViewStartTimescale;
                scale = ((end - start) * ms) / (float)unchecked(ViewEndMsec - ViewStartMsec) + ViewTimescale;   // 004d3c26..004d3c41
                ViewTimescale = scale;                                                          // 004d3c49
                bool reached = (end > start && scale >= end) || (start > end && end >= scale) || start == end;   // 004d3c28..004d3c69
                if (!reached) goto Done;
                scale = end;
            }
            ViewTimescale = scale;                                                              // 004d3c6b..004d3c76
            ViewEnable = false;
        }
        else
            scale = ViewTimescale;                                                              // 004d3c7f
        Done:
        float result = (scale * ms) * 0.0010000000474974513f;                                   // 004d3c87..004d3c93 (c5afc4)
        return result - 0.0010000000474974513f >= 0.0f ? result : 0.0010000000474974513f;      // 004d3c97..004d3cb8
    }

    // ===== t6zm 004b9750: CG_ParseTimeScale (CS_SLOWMOTION, configstring 0xe) =====
    // sscanf("%i %i %g %g") of startTime, ms, start, end; cg.slowMotionModified = 1. Without a positive duration the scales
    // go to Com_SetSlowMotion(start, end, 0). Otherwise rate = (end - start) / ms and the part of the lerp already over at
    // cg.time: none when cg.time is not after startTime; all of it when the scale's integral ((rate * 0.5) * ms) * ms + (ms
    // * start + startTime) is not after cg.time; else elapsed = (int)((sqrt(start * start - (startTime - cg.time) * (rate *
    // 2)) - start) / rate). Com_SetSlowMotion((1 - elapsed / ms) * start + (elapsed / ms) * end, end, ms - elapsed).
    internal void CG_ParseTimeScale(string configstring, int cgTime)
    {
        if (!ScanTimeScale(configstring, out int startTime, out int milliseconds, out float start, out float end))
            throw new GscTrapException(0x004b977b, $"CG_ParseTimeScale: sscanf(\"%i %i %g %g\") of '{configstring}' converts fewer than four " +
                "values; retail then reads uninitialised stack words");
        CgSlowMotionModified = true;                                                            // 004b9783 (cg +0x48080)
        float duration = milliseconds;                                                          // 004b9794 cvtsi2ss
        if (!(0.0f < duration))                                                                 // 004b9798 comiss / jb
        {
            SetSlowMotion(start, end, 0);                                                       // 004b97ba
            return;
        }
        float rate = (end - start) / duration;                                                  // 004b97e1..004b97e8
        float predicted = ((rate * 0.5f) * duration) * duration + (duration * start + (float)startTime);   // 004b97ec..004b9811 (be308c 0.5)
        int elapsed;
        if (!(cgTime > startTime)) elapsed = 0;                                                 // 004b9815..004b9819
        else if (!(predicted > (float)cgTime)) elapsed = milliseconds;                          // 004b9820..004b9827 / 004b985e
        else
        {
            float under = start * start - (float)unchecked(startTime - cgTime) * (rate * 2.0f); // 004b9829..004b9848 (c4dc88 2.0)
            elapsed = T6PmoveMath.Cvttss2si((MathF.Sqrt(under) - start) / rate);               // 004b984c..004b9858
        }
        float fraction = (float)elapsed / duration;                                             // 004b9868..004b9871
        float current = (1.0f - fraction) * start + fraction * end;                             // 004b9875..004b9885
        SetSlowMotion(current, end, unchecked(milliseconds - elapsed));                         // 004b986b / 004b989a
    }

    // The CRT's sscanf for "%i %i %g %g": blanks skipped before each conversion; %i takes [+-] then 0x / 0X hex, a leading
    // 0 octal, else decimal digits; %g [+-] digits [. digits] [e [+-] digits] (the VS2010 CRT: no "inf" / "nan" words).
    static bool ScanTimeScale(string text, out int startTime, out int milliseconds, out float start, out float end)
    {
        startTime = milliseconds = 0;
        start = end = 0;
        int position = 0;
        return ScanInteger(text, ref position, out startTime) && ScanInteger(text, ref position, out milliseconds) &&
            ScanFloat(text, ref position, out start) && ScanFloat(text, ref position, out end);
    }

    static void SkipBlanks(string text, ref int position)
    {
        while (position < text.Length && char.IsWhiteSpace(text[position])) ++position;
    }

    static bool ScanInteger(string text, ref int position, out int value)
    {
        value = 0;
        SkipBlanks(text, ref position);
        int p = position;
        bool negative = false;
        if (p < text.Length && (text[p] == '+' || text[p] == '-')) negative = text[p++] == '-';
        int radix = 10;
        if (p + 1 < text.Length && text[p] == '0' && (text[p + 1] == 'x' || text[p + 1] == 'X')) { radix = 16; p += 2; }
        else if (p < text.Length && text[p] == '0') radix = 8;
        uint result = 0;
        int digits = 0;
        for (; p < text.Length; ++p)
        {
            int digit = char.IsAsciiDigit(text[p]) ? text[p] - '0' : char.IsAsciiHexDigit(text[p]) ? (char.ToLowerInvariant(text[p]) - 'a' + 10) : 99;
            if (digit >= radix) break;
            result = unchecked(result * (uint)radix + (uint)digit);
            ++digits;
        }
        if (digits == 0 && radix != 8) return false;
        value = unchecked((int)(negative ? 0u - result : result));
        position = p;
        return true;
    }

    static bool ScanFloat(string text, ref int position, out float value)
    {
        value = 0;
        SkipBlanks(text, ref position);
        int begin = position, p = position;
        if (p < text.Length && (text[p] == '+' || text[p] == '-')) ++p;
        int digits = 0;
        while (p < text.Length && char.IsAsciiDigit(text[p])) { ++p; ++digits; }
        if (p < text.Length && text[p] == '.')
        {
            ++p;
            while (p < text.Length && char.IsAsciiDigit(text[p])) { ++p; ++digits; }
        }
        if (digits == 0) return false;
        int mantissaEnd = p;
        if (p < text.Length && (text[p] == 'e' || text[p] == 'E'))
        {
            int q = p + 1;
            if (q < text.Length && (text[q] == '+' || text[q] == '-')) ++q;
            int exponentDigits = 0;
            while (q < text.Length && char.IsAsciiDigit(text[q])) { ++q; ++exponentDigits; }
            p = exponentDigits > 0 ? q : mantissaEnd;
        }
        value = (float)double.Parse(text.AsSpan(begin, p - begin), NumberStyles.Float, CultureInfo.InvariantCulture);
        position = p;
        return true;
    }
}
