using System.Numerics;

namespace T6.Content.LuiCod;

// ============================================================================
// G4 client: the screen placement setup the cgame runs for its view (ScrPlace_SetupFloatViewport t6mp 0065e7d0 with
// ScrPlace_CalcSafeAreaOffsets t6mp 007fb5e0). The reference (Game/Client/src/Misc/screen_placement.cpp, source_part122)
// names the arithmetic; t6mp differs in one place (found by reading 007fb5e0): the "viewport is the whole display" arm
// is taken for CG_IsSpectatingOrDemoFreeCam-style shoutcasters (0065cd80), not for the reference's team test.
// ============================================================================

internal sealed partial class LuiCodHudDraw
{
    /// <summary>The view parameters the placement setup reads that live outside the placement: the display
    /// (vidConfig.displayWidth / displayHeight, t6mp 011d0744 / 011d0748), the display pixel aspect (011d076c), the two
    /// safe area dvars, r_dualPlayEnable, the primary controller's profile and the shoutcast test (0065cd80).</summary>
    public readonly record struct ViewEnvironment(uint DisplayWidth, uint DisplayHeight, float AspectRatioDisplayPixel,
        float SafeAreaHorizontal, float SafeAreaVertical, bool DualPlayEnabled, bool Shoutcaster,
        bool ProfileInitialized, float ProfileSafeAreaHorizontal, float ProfileSafeAreaVertical);

    // x87 `fild` of an unsigned display dimension: the value as a signed int plus 2^32 when negative (0xc0d670).
    static float DisplayDimension(uint value) => (float)(int)value + ((int)value < 0 ? 4294967296.0f : 0.0f);

    // The SSE floor trick (andps / cmpltss / addss / subss / cmpnless) is floor() of a float for the magnitudes used.
    static float Floor(float v) => MathF.Floor(v);

    // ===== t6mp 007fb5e0: ScrPlace_CalcSafeAreaOffsets(x, y, w, h, horzAspectScale, vertAspectScale, horz, vert,
    //                                                    virtualMin, virtualMax; edi = realMin, esi = realMax) =====
    public static void ScrPlace_CalcSafeAreaOffsets(in ViewEnvironment env, float viewportX, float viewportY,
        float viewportWidth, float viewportHeight, float horzAspectScale, float vertAspectScale, float safeAreaRatioHorz,
        float safeAreaRatioVert, out Vector2 realMin, out Vector2 realMax, out Vector2 virtualMin, out Vector2 virtualMax)
    {
        float originalWidth = viewportWidth, originalHeight = viewportHeight;
        if (env.DualPlayEnabled)
            safeAreaRatioVert = 1.0f;
        bool shoutcaster = env.Shoutcaster;
        if (shoutcaster)
        {
            viewportX = 0.0f;
            viewportY = 0.0f;
            viewportWidth = DisplayDimension(env.DisplayWidth);
            viewportHeight = DisplayDimension(env.DisplayHeight);
        }
        float displayW = DisplayDimension(env.DisplayWidth);
        float displayH = DisplayDimension(env.DisplayHeight);
        float insetX = Floor((1.0f - safeAreaRatioHorz) * 0.5f * displayW + 0.5f);
        float insetY = Floor((1.0f - safeAreaRatioVert) * 0.5f * displayH + 0.5f);
        float right = displayW - insetX;
        float left = viewportX - insetX >= 0.0f ? viewportX : insetX;
        float top = viewportY - insetY >= 0.0f ? viewportY : insetY;
        if (right - (viewportX + viewportWidth) >= 0.0f)
            right = viewportX + viewportWidth;
        float bottom = viewportY + viewportHeight;
        if ((displayH - insetY) - bottom < 0.0f)
            bottom = displayH - insetY;
        realMin = new Vector2(left - viewportX, top - viewportY);
        realMax = new Vector2(right - viewportX, bottom - viewportY);
        float width = viewportWidth, height = viewportHeight;
        if (shoutcaster)
        {
            float invW = 1.0f / viewportWidth;
            realMin.X = realMin.X * originalWidth * invW;
            realMax.X = realMax.X * originalWidth * invW;
            float invH = 1.0f / viewportHeight;
            realMin.Y = realMin.Y * originalHeight * invH;
            realMax.Y = originalHeight * realMax.Y * invH;
            width = originalWidth;
            height = originalHeight;
        }
        float scaleX = 640.0f / width;
        float scaleY = 480.0f / height;
        virtualMin = new Vector2(realMin.X * horzAspectScale * scaleX, realMin.Y * vertAspectScale * scaleY);
        virtualMax = new Vector2(realMax.X * horzAspectScale * scaleX, vertAspectScale * realMax.Y * scaleY);
    }

    // ===== t6mp 0065e7d0: ScrPlace_SetupFloatViewport(scrPlace, x, y, width, height, splitScreen) (server 0050f7a0) =====
    public void ScrPlace_SetupFloatViewport(LuiCodScreenPlacement p, in ViewEnvironment env, float viewportX,
        float viewportY, float viewportWidth, float viewportHeight, bool splitScreen)
    {
        p.realViewportBase = Vector2.Zero;
        p.realViewportSize = new Vector2(viewportWidth, viewportHeight);
        float fitWidth = viewportHeight * (4.0f / 3.0f) / env.AspectRatioDisplayPixel;
        if (fitWidth > viewportWidth)
            fitWidth = viewportWidth;
        float inverseWidth = 1.0f / fitWidth;
        float inverseHeight = 1.0f / viewportHeight;
        float horzAspectScale = inverseWidth * viewportWidth;
        float vertAspectScale = inverseHeight * viewportHeight;
        ScrPlace_CalcSafeAreaOffsets(env, viewportX, viewportY, viewportWidth, viewportHeight, horzAspectScale,
            vertAspectScale, env.SafeAreaHorizontal, env.SafeAreaVertical, out Vector2 realMin, out Vector2 realMax,
            out Vector2 virtualMin, out Vector2 virtualMax);
        p.realViewableMin = realMin;
        p.realViewableMax = realMax;
        p.virtualViewableMin = virtualMin;
        p.virtualViewableMax = virtualMax;
        if (!env.ProfileInitialized)
        {
            p.realTweakableMin = p.realViewableMin;
            p.realTweakableMax = p.realViewableMax;
            p.virtualTweakableMin = p.virtualViewableMin;
            p.virtualTweakableMax = p.virtualViewableMax;
        }
        else
        {
            // PROFILE_SAFE_AREA_VERTICAL (0x25) is read first, then PROFILE_SAFE_AREA_HORIZONTAL (0x24); each clamped
            // to [0, 1] with comiss (a NaN passes both tests and stays).
            float vert = Clamp01(env.ProfileSafeAreaVertical);
            float horz = Clamp01(env.ProfileSafeAreaHorizontal);
            ScrPlace_CalcSafeAreaOffsets(env, viewportX, viewportY, viewportWidth, viewportHeight, horzAspectScale,
                vertAspectScale, horz, vert, out realMin, out realMax, out virtualMin, out virtualMax);
            p.realTweakableMin = realMin;
            p.realTweakableMax = realMax;
            p.virtualTweakableMin = virtualMin;
            p.virtualTweakableMax = virtualMax;
        }
        p.scaleVirtualToReal = new Vector2(fitWidth * (1.0f / 640.0f), viewportHeight * (1.0f / 480.0f));
        p.scaleVirtualToFull = new Vector2(viewportWidth * (1.0f / 640.0f), p.scaleVirtualToReal.Y);
        p.scaleRealToVirtual = new Vector2(inverseWidth * 640.0f, inverseHeight * 480.0f);
        p.subScreen = new Vector2((viewportWidth - fitWidth) * 0.5f, 0.5f * 0.0f);
        p.hudSplitscreenScale = splitScreen ? cg_hudSplitscreenScale : 1.0f;
    }

    // `v - 1.0 >= 0 ? 1.0 : v`, then `-v >= 0 ? 0 : v` (xorps NegFloat): the clamp to [0, 1].
    static float Clamp01(float v)
    {
        float r = v - 1.0f >= 0.0f ? 1.0f : v;
        if (-v >= 0.0f)
            r = 0.0f;
        return r;
    }
}
