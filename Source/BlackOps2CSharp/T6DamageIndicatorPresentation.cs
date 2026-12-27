using System.Buffers.Binary;
using System.Numerics;
using T6.Content.LuiCod;

namespace T6.Game;

// CG_DrawFlashDamage (server 004279f0) + CG_ShouldDrawDamageDirectionIndicators (00427b30) +
// CG_DrawDamageDirectionIndicators (00427bc0) + CG_DrawRotatedQuadPic (00431ce0).
// Pure presentation over the camera frame's cg_t damage state and screen placement.
internal static class T6DamageIndicatorPresentation
{
    internal readonly record struct Placement(
        Vector2 ScaleVirtualToReal,
        Vector2 ScaleRealToVirtual,
        Vector2 ViewportSize,
        Vector2 ViewportBase,
        float HudSplitscreenScale,
        float CgHudSplitscreenScale);

    // CG_Flashbanged (server 00498920, cg_shellshock.cpp:162-169).
    internal static bool Flashbanged(T6CgView cg)
    {
        if (unchecked((cg.ShellShockStart - cg.Time) + cg.ShellShockDuration) < 1)
            return false;
        return cg.ShellShockParameters is { Length: >= 0x14 } parms &&
            BinaryPrimitives.ReadInt32LittleEndian(parms.AsSpan(0x10)) == 1; // SHELLSHOCK_VIEWTYPE_FLASHED
    }

    // CG_ShouldDrawDamageDirectionIndicators (server 00427b30, cg_draw_indicators.cpp:877-907).
    internal static bool ShouldDrawDirectionIndicators(T6CgView cg, bool reticleZoomActive, bool hasNextSnap)
    {
        if (!hasNextSnap) return false;
        if (Flashbanged(cg)) return false;
        if (reticleZoomActive) return false;
        T6PlayerState ps = cg.Predicted;
        if ((ps.LinkFlags & 4) != 0) return false;
        if ((ps.EFlags2 & 0x10000010) != 0) return false;
        return ps.VehicleStateEntity == 0x3ff;
    }

    // CG_DrawFlashDamage (server 004279f0, cg_draw_indicators.cpp:338-380) +
    // UI_FillRectPhysical (006a4070, ui_atoms.cpp:223-232).
    internal static LuiCodNativeQuadPic? BuildFlashDamage(
        T6CgView cg, bool hasNextSnap, bool isolateDamageFlash,
        float displayWidth, float displayHeight, uint whiteMaterial)
    {
        if (!hasNextSnap || whiteMaterial == 0 || cg.Time >= cg.VDmgTime)
            return null;
        float raw = isolateDamageFlash ? cg.VDmgFlash : cg.VDmgPitch;
        const float inv500 = 0.0020000000949949026f; // __real_3b03126f
        float f = MathF.Abs((float)(cg.VDmgTime - cg.Time) * raw * inv500);
        if (f > 5.0f) f = 5.0f; // originCorrection
        const float red = 0.20000000298023224f;     // DCONSTshardShatterSizeLimitScale
        const float alphaScale = 0.699999988079071f; // DCONSTr_portalBevels
        float alpha = f * red * alphaScale;
        if (alpha == 0.0f)
            return null;
        // UI_FillRectPhysical: x = y = -10 (x_offset), w = displayWidth + 10, h = displayHeight + 10, UV = (0,0,0,0).
        const float x0 = -10.0f, y0 = -10.0f;
        float x1 = x0 + (displayWidth + 10.0f);
        float y1 = y0 + (displayHeight + 10.0f);
        return new LuiCodNativeQuadPic(
            new(x0, y0), new(x1, y0), new(x1, y1), new(x0, y1),
            Vector4.Zero, whiteMaterial, new Vector4(red, 0.0f, 0.0f, alpha));
    }

    // CG_DrawDamageDirectionIndicators (server 00427bc0, cg_draw_indicators.cpp:209-331).
    internal static void BuildDirectionIndicators(
        T6CgView cg, bool hasNextSnap, bool reticleZoomActive, Vector2 crosshair,
        Placement p, bool dualPlayActive, uint damageMaterial, List<LuiCodNativeQuadPic> output)
    {
        if (damageMaterial == 0 || !ShouldDrawDirectionIndicators(cg, reticleZoomActive, hasNextSnap))
            return;
        float scaleX = p.ScaleVirtualToReal.X;
        float scaleY = p.ScaleVirtualToReal.Y;
        float x, y;
        if (reticleZoomActive)
        {
            float cy = p.HudSplitscreenScale * crosshair.Y;
            x = p.ViewportSize.X * 0.5f + scaleX * p.HudSplitscreenScale * crosshair.X + p.ViewportBase.X;
            y = p.ViewportSize.Y * 0.5f + scaleY * cy + p.ViewportBase.Y;
        }
        else
        {
            x = p.ViewportSize.X * 0.5f + p.ViewportBase.X;
            y = p.ViewportSize.Y * 0.5f + p.ViewportBase.Y;
        }
        float split = p.CgHudSplitscreenScale;
        const float iconWidth = 128.0f;  // DCONSTcg_hudDamageIconWidth
        const float iconOffset = 128.0f; // DCONSTcg_hudDamageIconWidth
        const float iconHeight = 64.0f;  // ACTOR_EYE_OFFSET
        float yInner = split * iconOffset * scaleY;
        float halfW = split * iconWidth * scaleX * 0.5f;
        float yOuter = yInner + split * iconHeight * scaleY;
        ReadOnlySpan<Vector2> verts =
        [
            new(halfW, yOuter),
            new(-halfW, yOuter),
            new(-halfW, yInner),
            new(halfW, yInner),
        ];
        for (int i = 0; i < cg.ViewDamage.Length; ++i)
        {
            ref readonly T6ViewDamage entry = ref cg.ViewDamage[i];
            int dt = unchecked(cg.Time - entry.Time);
            int dur = entry.Duration;
            if (dt <= 0 || dt >= dur)
                continue;
            float viewYaw;
            float ax = cg.RefdefAxis0.X, ay = cg.RefdefAxis0.Y;
            if (ay == 0.0f && ax == 0.0f)
            {
                viewYaw = 0.0f;
            }
            else
            {
                float deg = MathF.Atan2(ay, ax) * 180.0f * 0.31830987334251404f; // 1 / pi (0x3ea2f983)
                viewYaw = deg < 0.0f ? deg + 360.0f : deg;
            }
            float fade = 2.0f - (float)dt * 2.0f / (float)dur;
            float c = fade < 1.0f ? fade : 1.0f;
            var color = new Vector4(c, c, c, 1.0f);
            output.Add(RotateQuadPic(p, x, y, verts, viewYaw - entry.Yaw, dualPlayActive, color, damageMaterial));
        }
    }

    // CG_DrawRotatedQuadPic (server 00431ce0, cg_drawtools.cpp:100-188).
    internal static LuiCodNativeQuadPic RotateQuadPic(
        Placement p, float x, float y, ReadOnlySpan<Vector2> verts,
        float angle, bool dualPlayActive, Vector4 color, uint material)
    {
        const float degToRad = 0.01745329238474369f; // __real_3c8efa35
        double rad = (double)(angle * degToRad);
        float cos = (float)Math.Cos(rad);
        float sin = (float)Math.Sin(rad);
        float split = p.CgHudSplitscreenScale;
        float inv = 1.0f / split;
        float r2vX = p.ScaleRealToVirtual.X, r2vY = p.ScaleRealToVirtual.Y;
        float v2rX = p.ScaleVirtualToReal.X, v2rY = p.ScaleVirtualToReal.Y;
        float cx = inv * x * r2vX;
        float cy = inv * y * r2vY;
        Span<Vector2> dst = stackalloc Vector2[4];
        for (int i = 0; i < 4; ++i)
        {
            float vx = verts[i].X * inv * r2vX;
            float vy = verts[i].Y * inv * r2vY;
            float ox = ((vx * cos + cx) - vy * sin) * split * v2rX;
            float oy = (vx * sin + cy + vy * cos) * split * v2rY;
            if (dualPlayActive) oy *= 0.5f;
            dst[i] = new(ox, oy);
        }
        return new LuiCodNativeQuadPic(dst[0], dst[1], dst[2], dst[3],
            new Vector4(0.0f, 0.0f, 1.0f, 1.0f), material, color);
    }
}
