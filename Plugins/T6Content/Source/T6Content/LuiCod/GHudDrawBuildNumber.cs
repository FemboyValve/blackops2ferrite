using System.Numerics;
using System.Text;

namespace T6.Content.LuiCod;

// ============================================================================
// The front end's build number, top right (ui_drawBuildNumber).
//
//   t6mp 006af3e0  UI_DrawBuildNumber(contextIndex)   (installed Steam dump 0070a670; push sites 0070a6c7 / 0070a6cc)
//   t6mp 006afd40  UI_DrawTextPadding                 (UI_DrawText with padding 0)
//
// Retail text: va("%s%s%d.%d.%d", "", "", 43, playlist_versionNum, s_ffotdVersion). Font = UI_GetFontHandleDefault(
// cg_hudSplitscreenScale * 0.2 * cg_hudSplitscreenScale * scaleVirtualToReal.y), scale 0.2 (so the pixel scale is
// 9.6 / pixelHeight), the text measured with R_TextWidth, drawn at x = -40 - floor(width * 9.6 / pixelHeight + 0.5), y = 20,
// right (3) / top-ish (1) aligned, colour white, style 0. Gate (SCR_DrawScreenField / UI_Refresh): ui_drawBuildNumber,
// every local client disconnected, connection state CA_DISCONNECTED.
// ============================================================================
internal sealed partial class LuiCodHudDraw
{
    // NOT RETAIL (owner request): the first %s. The installed retail build passes "" there.
    const string BuildNumberPrefix_notRetail = "Ferrite Engine ";

    /// <summary>The build number text of UI_DrawBuildNumber: the prefix (NOT RETAIL, see above), "", 43 (0x2b), the loaded
    /// playlists' version number and the FFOTD version.</summary>
    internal string BuildNumberText()
    {
        int playlistVersionNum = LuiCodPlaylists.Ui().Playlists.VersionNumber;   // playlist_versionNum
        // s_ffotdVersion (00bb75fc): the `ffotdversion N` of the FFOTD the retail path fetched (T6RetailOnlineData.FfotdVersion:
        // 0 before any fetch, -1 when none exists); off the retail path no FFOTD is fetched and it stays at its initial value 0.
        // playlist_versionNum is the "version" line of the installed playlists: the online WAD's under the retail wire
        // (PartyRetailOnlineData installs it into the same LuiCodPlaylists.Ui().Playlists the party's playlist_versionNum reads).
        int ffotdVersion = T6RetailWire.Enabled ? T6RetailOnlineData.FfotdVersion : 0;
        // The installed retail build passes "" for both %s; the Ferrite prefix is NOT RETAIL and only used off the retail path.
        string prefix = T6RetailWire.Enabled ? "" : BuildNumberPrefix_notRetail;
        return $"{prefix}{""}{0x2b}.{playlistVersionNum}.{ffotdVersion}";
    }

    // ===== t6mp 006af3e0: UI_DrawBuildNumber(contextIndex) =====
    internal void UI_DrawBuildNumber(int localClientNum)
    {
        const float scale = 0.2f;                       // 00ab73c0
        var p = ScrPlace_GetView(localClientNum);
        // UI_GetFontHandleDefault(s): smallfont when ui_smallFont >= s, bigfont when s >= ui_bigFont, else normalfont (004ae590).
        float s = (float)((double)cg_hudSplitscreenScale * scale * cg_hudSplitscreenScale * p.scaleVirtualToReal.Y);
        string fontName = DvarFloat("ui_smallFont"u8) >= s ? "smallfont" : s >= DvarFloat("ui_bigFont"u8) ? "bigfont" : "normalfont";
        uint font = UiFont(fontName);
        byte[] text = Encoding.Latin1.GetBytes(BuildNumberText());
        float k = 9.6f / (float)Lui.Lui.Assets!.ZoneI32(font + T6.Content.Loader.L.Font_s.pixelHeight);   // 48 * 0.2 / pixelHeight
        int width = Lui.Lui.R_TextWidthLocal_desc(localClientNum, text, 0x40, font);
        float textWidth = MathF.Floor((float)width * k + 0.5f);   // + 0.5 (00ad1a6c)
        if (0.0f < p.scaleVirtualToReal.X * cg_hudSplitscreenScale)
            UI_DrawText(localClientNum, p, text, 0x40, font, -40.0f - textWidth, 20.0f, 3, 1, scale, new Vector4(1, 1, 1, 1), 0);   // x: 00ea26ac = -40
    }
}
