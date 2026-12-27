using System.Numerics;
using T6.Content.Loader;

namespace T6.Content.LuiCod;

// ============================================================================
// Overhead & crosshair player name rendering (t6mp CG_DrawOverheadNames 0042c630,
// CG_DrawCrosshairNames 0042ddd0). Draws projected player names and optional rank
// icons into the native 2D HUD pass from camera-captured LuiCodOverheadNameEntry
// snapshots (sorted back-to-front by distance).
// ============================================================================

internal sealed partial class LuiCodCgame
{
    /// <summary>cg.teamIndicator (0 = full [clan]name + rank icon, 1 = name only, 2 = rank icon only).</summary>
    public int teamIndicator;
}

internal sealed partial class LuiCodHudDraw
{
    /// <summary>Linearly interpolates overhead name scale between near and far distance thresholds.</summary>
    internal static float OverheadDistanceScale(float distSq, float nearDist, float farDist, float farScale)
    {
        float dist = MathF.Sqrt(MathF.Max(0.0f, distSq));
        if (dist <= nearDist)
            return 1.0f;
        if (dist >= farDist || farDist <= nearDist)
            return farScale;
        float t = (dist - nearDist) / (farDist - nearDist);
        return 1.0f + (farScale - 1.0f) * t;
    }

    float DvarFloatOrDefault(ReadOnlySpan<byte> name, float fallback)
    {
        Dvar? d = Dvars.CurrentOrNull?.Dvar_FindVar(name);
        return d is not null ? Dvars.Dvar_GetFloat(d) : fallback;
    }

    Vector4 UnpackedColorOrDefault(ReadOnlySpan<byte> name, Vector4 fallback)
    {
        Dvar? d = Dvars.CurrentOrNull?.Dvar_FindVar(name);
        if (d is null)
            return fallback;
        Span<float> rgba = stackalloc float[4];
        Dvars.Dvar_GetUnpackedColor(d, rgba);
        return new Vector4(rgba[0], rgba[1], rgba[2], rgba[3]);
    }

    /// <summary>CG_RelativeTeamColor: selects my-team or enemy-team color (with colorblind assist variants) and applies alpha.</summary>
    internal Vector4 CG_RelativeTeamColor(LuiCodCgame cg, bool isEnemy, float alpha)
    {
        bool colorBlind = cg.colorBlindAssist != 0;
        ReadOnlySpan<byte> dvarName = isEnemy
            ? (colorBlind ? "g_TeamColor_EnemyTeamAlt"u8 : "g_TeamColor_EnemyTeam"u8)
            : (colorBlind ? "g_TeamColor_MyTeamAlt"u8 : "g_TeamColor_MyTeam"u8);
        Vector4 fallback = isEnemy
            ? (colorBlind ? new Vector4(1.0f, 0.5019608f, 0.0f, 1.0f) : new Vector4(1.0f, 0.3137255f, 0.3490196f, 1.0f))
            : (colorBlind ? new Vector4(0.3137255f, 0.9294118f, 0.9764706f, 1.0f) : new Vector4(0.4f, 0.7019608f, 0.4f, 1.0f));
        Vector4 color = UnpackedColorOrDefault(dvarName, fallback);
        color.W = alpha;
        return color;
    }

    uint ResolveOverheadFont(LuiCodScreenPlacement p)
    {
        if (Lui.Lui.Assets is null || Dvars.CurrentOrNull?.Dvar_FindVar("r_fontResolution"u8) is null)
            return 0;
        // sharedUiInfo.assets.bigFont (font enum 2), with safe fallback to normalfont (1).
        uint font = UI_GetFontHandle(p, 2, 1.0f);
        if (font == 0)
            font = UI_GetFontHandle(p, 1, 1.0f);
        return font;
    }

    static byte[] TrimNullBytes(byte[] src)
    {
        int len = Array.IndexOf(src, (byte)0);
        if (len < 0)
            return src;
        if (len == 0)
            return [];
        return src[..len];
    }

    static uint TryGetRankIcon(int rank, int prestige)
    {
        if (LuiCodEngine.CurrentOrNull?.Assets is null || Lui.Lui.Assets is null)
            return 0;
        try
        {
            return LuiCodParty.CL_GetRankIcon_desc(rank, prestige);
        }
        catch
        {
            return 0;
        }
    }

    // ===== t6mp 0042c630: CG_DrawOverheadNames =====
    internal void CG_DrawOverheadNames_desc(int localClientNum, IReadOnlyList<LuiCodOverheadNameEntry>? entries)
    {
        if (entries is null || entries.Count == 0)
            return;
        LuiCodCgame? cg = engine_.cgArray;
        if (cg is null || cg.drawHud == 0)
            return;
        if (cg.nextSnap is { ps.pm_type: 6 })
            return;

        LuiCodScreenPlacement p = View(localClientNum);
        uint font = ResolveOverheadFont(p);
        if (font == 0)
            return;
        int pixelHeight = Lui.Lui.Assets!.ZoneI32(font + L.Font_s.pixelHeight);
        if (pixelHeight <= 0)
            return;

        float nearDist = DvarFloatOrDefault("cg_overheadNamesNearDist"u8, 64.0f);
        float farDist = DvarFloatOrDefault("cg_overheadNamesFarDist"u8, 512.0f);
        float farScale = DvarFloatOrDefault("cg_overheadNamesFarScale"u8, 0.7f);
        float overheadSize = DvarFloatOrDefault("cg_overheadNamesSize"u8, 0.5f);
        float iconSize = DvarFloatOrDefault("cg_overheadIconSize"u8, 0.7f);
        Vector4 glowBase = UnpackedColorOrDefault("cg_overheadNamesGlow"u8, new Vector4(0.0f, 0.0f, 0.0f, 1.0f));

        bool thirdPerson = cg.renderingThirdPerson != 0 || cg.renderingThirdPerson_desc != 0 || cg.renderingThirdPersonMode != 0;
        int localSlot = cg.nextSnap?.ps.clientNum ?? cg.clientNum;
        int indicator = cg.teamIndicator;
        bool drawText = indicator != 2;
        bool drawRankIcon = indicator != 1;

        for (int i = 0; i < entries.Count; ++i)
        {
            LuiCodOverheadNameEntry entry = entries[i];
            if (entry.Alpha <= 0.001f)
                continue;
            if ((uint)entry.ClientNum >= (uint)cg.clientinfo.Length)
                continue;
            LuiCodClientInfo ci = cg.clientinfo[entry.ClientNum];
            if (!ci.infoValid)
                continue;
            if (entry.ClientNum == localSlot && !thirdPerson)
                continue;
            if (!WorldPosToScreenPos(localClientNum, cg, p, entry.HeadWorldPos, out Vector2 screenPos))
                continue;

            float distScale = OverheadDistanceScale(entry.DistanceSq, nearDist, farDist, farScale);
            float yScale = (overheadSize * distScale * 48.0f) / pixelHeight;
            float xScale = yScale * p.scaleRealToVirtual.Y * p.scaleVirtualToReal.X;

            Vector4 color = CG_RelativeTeamColor(cg, entry.IsEnemy, entry.Alpha);
            Vector4 glow = new Vector4(glowBase.X, glowBase.Y, glowBase.Z, glowBase.W * entry.Alpha);

            byte[] textBytes = drawText
                ? (indicator == 1 ? TrimNullBytes(ci.name) : TrimNullBytes(DisplayName(ci)))
                : [];

            float textWidth = 0.0f;
            if (textBytes.Length > 0)
            {
                int rawWidth = Lui.Lui.R_TextWidthLocal_desc(localClientNum, textBytes, 32, font);
                textWidth = rawWidth * xScale;
                float textX = screenPos.X - textWidth * 0.5f;
                float textY = screenPos.Y;
                R_AddCmdDrawTextWithEffects(textBytes, 32, font, textX, textY, 1.0f, xScale, yScale, 0.0f,
                    color, 3, glow, 0, 0, 0, 0);
            }

            if (drawRankIcon && iconSize > 0.0f)
            {
                uint rankIcon = TryGetRankIcon(ci.rank, ci.prestige);
                if (rankIcon != 0)
                {
                    float iconH = pixelHeight * yScale * iconSize;
                    float iconW = iconH * p.scaleRealToVirtual.Y * p.scaleVirtualToReal.X;
                    float iconX = textBytes.Length > 0
                        ? (screenPos.X - textWidth * 0.5f) - iconW - 2.0f * p.scaleVirtualToReal.X
                        : screenPos.X - iconW * 0.5f;
                    float iconY = screenPos.Y - iconH;
                    R_AddCmdDrawStretchPic(iconX, iconY, iconW, iconH, 0.0f, 0.0f, 1.0f, 1.0f,
                        new Vector4(1.0f, 1.0f, 1.0f, entry.Alpha), rankIcon);
                }
            }
        }
    }
}
