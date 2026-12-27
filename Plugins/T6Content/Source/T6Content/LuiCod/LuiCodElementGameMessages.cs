using System.Text;
using T6.Content.Hks;
using T6.Content.Loader;
using static T6.Content.Hks.Hks;
using static T6.Content.Lui.LuiRenderFields;

namespace T6.Content.LuiCod;

// ============================================================================
// The game-message element (UIElement:setupGameMessages, entry 99): the HUD's obituary / kill feed and bold message
// windows (GameMessages.AddObituaryWindow, BoldGameMessagesWindow), drawn from the console's game-message windows
// (con.messageBuffer[lcn].gamemsgWindows[i], t6mp 0065fdc0: 0x2ba4 per local client, 0x34 per window) that the cgame
// fills from the server's obituary / game message commands (CG_GameMessage). C# transcription of the reference's
// lui_element_game_messages.cpp, checked against the t6mp disassembly in each banner.
//
// Managed windows own translated bytes; rendering follows the recovered final-PC message element, including
// expiration, font height, scrolling, fading, alignment and immediate projected text drawing.
// ============================================================================
internal sealed partial class LuiCodEngine
{
    /// <summary>Visible wrapped line counts, refreshed by the game-message render callback.</summary>
    public readonly int[] gameMessageWindowActiveLines = new int[4];
}

internal static partial class LuiCod
{
    public const uint T6_LUI_LuaCall_LUIElement_SetupGameMessages_desc = 0x0048fc50;   // entry 99
    public const uint T6_LUIElement_Console_RenderGameMessages_desc = 0x008804c0;

    static void LUI_CoD_RegisterGameMessagesNatives()
    {
        if (!HksNatives.IsRegistered(T6_LUI_LuaCall_LUIElement_SetupGameMessages_desc))
            HksNatives.Register(T6_LUI_LuaCall_LUIElement_SetupGameMessages_desc, LUI_LuaCall_LUIElement_SetupGameMessages_desc,
                                nameof(LUI_LuaCall_LUIElement_SetupGameMessages_desc));
        Lui.Lui.LUI_RegisterRenderCallback(T6_LUIElement_Console_RenderGameMessages_desc, LUIElement_Console_RenderGameMessages_desc,
                                           nameof(LUIElement_Console_RenderGameMessages_desc));
    }

    // t6mp 0048fc50: setupGameMessages(window): LUI_ToElement(L, 1); the truncated argument 2 (0 when absent) as a
    // signed word at +0xb8; render (+0xe0) = 008804c0. Returns 0.
    public static int LUI_LuaCall_LUIElement_SetupGameMessages_desc(uint L)
    {
        uint element = Lui.Lui.LUI_ToElement(L, 1);
        uint arg = Lui.Lui.LUI_ArgObj(L, 2);
        int window = arg != 0 ? hks_ftoi_trunc(hks_tonumber_obj(L, getobj(arg))) : 0;
        SetU16(element, 0xb8, (ushort)(short)window);
        SetU(element, HL.LUIElement.renderCallback, T6_LUIElement_Console_RenderGameMessages_desc);
        return 0;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 008804c0: nothing while the dvar 011422ac holds (CG_RegisterDvars_Project 00611fcf: the "cl_paused" dvar) is set; else window = 0065fdc0(lcn, (short)+0xb8), then
    // 008801d0: 0050de30 (skip when snap.ps.pm_type != 6 and not 00684540, which is `mov al, 1` on PC: never), the
    // element's rectangle and colour, Con_CullFinishedLines(serverTime, window) (00437420: nothing for a window without
    // active lines, +0x2c == 0), the line height (006f2410), then the window's active lines newest to oldest.
    // ---------------------------------------------------------------------------------------------------------------
    public static void LUIElement_Console_RenderGameMessages_desc(int localClientNum, uint element, uint root, float alpha,
                                                                  uint L)
    {
        if (Dvars.Dvar_GetInt(Dvars.Current.Dvar_FindVar("cl_paused"u8)
                              ?? throw new InvalidOperationException("cl_paused is not registered")) != 0)
            return;
        int window = I16(element, 0xb8);
        if ((uint)window >= 4)
            throw new HksTrapException(0x0065fdc0, $"game message window {window}: con.messageBuffer holds 4 windows per local client");
        var engine = LuiCodEngine.Current;
        var messages = engine.gameMessageWindows[window];
        int time = engine.cgArray?.time ?? 0;
        messages.RemoveAll(m => m.EndTime <= time); // Con_CullFinishedLines: endTime is exclusive.
        uint font = U(element, HL.LUIElement.font);
        if (messages.Count == 0) { engine.gameMessageWindowActiveLines[window] = 0; return; }
        float height = Lui.Lui.SEH_GetCurrentLanguage() is 11 or 13 ? 17 :
            (Lui.Lui.Assets ?? throw new InvalidOperationException("Game messages require the loaded font assets.")).ZoneI32(font + Loader.L.Font_s.pixelHeight);
        float width = F(element, HL.LUIElement.globalRight) - F(element, HL.LUIElement.globalLeft);
        if (IsObituaryWindow(window))
        {
            var deathWidthVar = Dvars.Current.Dvar_FindVar("cl_deathMessageWidth"u8);
            int deathWidth = deathWidthVar != null ? Dvars.Dvar_GetInt(deathWidthVar) : 0;
            if (deathWidth > 0)
                width = width > 0 ? MathF.Min(width, deathWidth) : deathWidth;
        }
        var lines = new List<(LuiCodGameMessage Message, byte[] Text)>();
        foreach (var message in messages)
            foreach (var line in WrapGameMessage(localClientNum, message.Text, font, width)) lines.Add((message, line));
        int count = Math.Clamp((int)engine.GameMessageSetting(window, "LineCount"), 0, 9);
        if (lines.Count > count) lines.RemoveRange(0, lines.Count - count);
        engine.gameMessageWindowActiveLines[window] = lines.Count;
        float scroll = engine.GameMessageSetting(window, "ScrollTime") * 1000;
        float fadeIn = engine.GameMessageSetting(window, "FadeInTime") * 1000;
        float fadeOut = engine.GameMessageSetting(window, "FadeOutTime") * 1000;
        float x = F(element, HL.LUIElement.globalLeft), y = F(element, HL.LUIElement.globalBottom);
        foreach (var line in lines)
            if (scroll > 0 && time - line.Message.StartTime < scroll)
                y += (float)Math.Round(Math.Clamp(1 - (time - line.Message.StartTime) / scroll, 0, 1) * height,
                    MidpointRounding.AwayFromZero);
        for (int i = lines.Count - 1; i >= 0; --i)
        {
            y -= height;
            var (message, text) = lines[i];
            float opacity = fadeOut > 0 && message.EndTime - time < fadeOut ? (message.EndTime - time) / fadeOut : 1;
            int age = time - message.StartTime;
            if (fadeIn < scroll && age < scroll)
                opacity *= age <= scroll - fadeIn ? 0 : fadeIn > 0 ? (age - scroll + fadeIn) / fadeIn : 1;
            else if (fadeIn > 0 && age < fadeIn) opacity *= age / fadeIn;
            opacity = MathF.Max(0, opacity) * F(element, HL.LUIElement.alpha);
            Lui.Lui.LUI_GetTextDimensions_desc(localClientNum, text, font, height, out var left, out _, out var right, out _, -1);
            float at = x;
            int alignment = I(element, HL.LUIElement.alignment);
            if (alignment == 1) at -= left;
            else if (alignment == 3) at -= right;
            else at -= (right - left) * .5f;
            float scale = Lui.Lui.LUI_UnitsToProjectedUnits(at, y, 0, 0, root, out var px, out var py, out _, out _);
            Lui.Lui.LUI_SetRenderImmediately(true);
            try
            {
                Lui.Lui.LUI_DrawText_desc(localClientNum, element, px, py, F(element, HL.LUIElement.red),
                    F(element, HL.LUIElement.green), F(element, HL.LUIElement.blue), opacity, text, font, scale * height, -1, 0, L);
            }
            finally { Lui.Lui.LUI_SetRenderImmediately(false); }
        }
    }

    // Font-measured wrap positions preserve color escapes and UTF-8 character boundaries; a long word breaks at a glyph.
    internal static IEnumerable<byte[]> WrapGameMessage(int client, byte[] text, uint font, float width)
    {
        int start = 0, cursor = 0, lastSpace = -1;
        byte continuationColor = (byte)'7';
        while (cursor < text.Length)
        {
            byte b = text[cursor];
            int length = GameMessageTokenLength(text, cursor);
            if (b == ' ') lastSpace = cursor;
            bool newline = b == '\n';
            bool overflow = !newline && width > 0 && cursor > start &&
                Lui.Lui.R_TextWidthLocal_desc(client, text.AsSpan(start, cursor + length - start), int.MaxValue, font) > width;
            if (newline || overflow)
            {
                int end = newline ? cursor : lastSpace >= start ? lastSpace : cursor;
                byte[] line = text.AsSpan(start, end - start).ToArray();
                if (start != 0) line = [(byte)'^', continuationColor, .. line];
                yield return line;
                start = newline || lastSpace >= start ? end + 1 : end;
                cursor = start; lastSpace = -1; continuationColor = GameMessageColorAt(text, start);
            }
            else cursor += length;
        }
        if (start < text.Length)
        {
            byte[] line = text.AsSpan(start).ToArray();
            yield return start == 0 ? line : [(byte)'^', continuationColor, .. line];
        }
    }
    // Color codes and encoded controller/material icons are indivisible, just like LUI_ReadTextToken.
    internal static int GameMessageTokenLength(byte[] text, int at)
    {
        int remaining = text.Length - at;
        byte b = text[at];
        if (b == '^' && remaining >= 2)
        {
            byte code = text[at + 1];
            if (code == 'B')
            {
                int end = at + 2;
                while (end < text.Length && end < at + 66 && text[end] != '^') ++end;
                return Math.Min(remaining, end - at + (end < text.Length && text[end] == '^' ? 1 : 0));
            }
            if ((code is (byte)'H' or (byte)'I') && remaining >= 5)
            {
                int nameLength = (sbyte)text[at + 4];
                if (nameLength < 0) throw new HksTrapException(0x00687330, "Negative inline material name length.");
                return Math.Min(remaining, 5 + nameLength);
            }
            return 2;
        }
        if ((b & 0xf8) == 0xf0) return Math.Min(4, remaining);
        if ((b & 0xf0) == 0xe0) return Math.Min(3, remaining);
        if ((b & 0xe0) == 0xc0) return Math.Min(2, remaining);
        return 1;
    }

    static bool IsObituaryWindow(int window)
    {
        var filterVar = Dvars.Current.Dvar_FindVar(Encoding.ASCII.GetBytes($"con_gameMsgWindow{window}Filter"));
        if (filterVar == null) return false;
        string filter = Encoding.Latin1.GetString(Dvars.Dvar_GetString(filterVar)).TrimEnd('\0');
        return filter.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains("obituary");
    }

    static byte GameMessageColorAt(byte[] text, int end)
    {
        byte color = (byte)'7';
        for (int at = 0; at < end; at += GameMessageTokenLength(text, at))
            if (text[at] == '^' && at + 1 < end && text[at + 1] is >= (byte)'0' and <= (byte)'9') color = text[at + 1];
        return color;
    }

}
