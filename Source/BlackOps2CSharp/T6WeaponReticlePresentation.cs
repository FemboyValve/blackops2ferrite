using System.Numerics;
using T6.Content.LuiCod;

namespace T6.Game;

// Original CLIENT: 007e2450/0043f390/0079cf40/0079cc10/0079ce30.
// The similarly named recovered 004c5d80/0042f690/0042fbd0 are SERVER addresses.
// All drawing consumes authored material handles. Scene scissor is returned to
// the scene owner; it must never be confused with a later LUI command scissor.
internal static class T6WeaponReticlePresentation
{
    internal readonly record struct Rect(float X, float Y, float Width, float Height);
    internal readonly record struct Quad(Rect Bounds, Vector4 UV, uint Material, Vector4 Color);
    internal readonly record struct Viewport(int X, int Y, int Width, int Height);
    internal readonly record struct Placement(Vector2 Scale, Vector2 ViewportSize, Vector2 ViewportBase, float SplitScale)
    {
        internal Rect Center(Rect r) => new(
            ViewportSize.X * .5f + Scale.X * (SplitScale * r.X) + ViewportBase.X,
            ViewportSize.Y * .5f + Scale.Y * (SplitScale * r.Y) + ViewportBase.Y,
            Scale.X * (SplitScale * r.Width), Scale.Y * (SplitScale * r.Height));
    }
    internal sealed record Plan(IReadOnlyList<Quad> Quads, Rect? GenericBounds, Vector4 GenericColor,
        bool EnableGeneric, Viewport? SceneScissor);

    internal static uint Overlay(IT6WeaponDefs defs, uint weapon, uint viewmodelWeapon,
        bool lowResolution, bool emp, uint scopeOverlayEmp)
    {
        uint low = OverlayLowRes(defs, weapon);
        uint selected = lowResolution && low != 0 ? low : T6BgWeaponsView.GetOverlayMaterial(defs, weapon);
        bool infrared = (viewmodelWeapon & 0xff) != 0 &&
            (defs.Variant(viewmodelWeapon).bInfraRed || T6BgWeapons.Attachments(defs, viewmodelWeapon).Any(a => a?.bInfraRed == true));
        return SelectOverlay(lowResolution,low,selected,infrared,emp,scopeOverlayEmp);
    }
    internal static uint SelectOverlay(bool lowResolution,uint low,uint normal,bool infrared,bool emp,uint scopeOverlayEmp) =>
        infrared && emp && scopeOverlayEmp != 0 ? scopeOverlayEmp : lowResolution && low != 0 ? low : normal;
    internal static uint OverlayLowRes(IT6WeaponDefs defs, uint weapon)
    {
        var baseline = defs.AttachmentUniqueOrNull(weapon, 0);
        if (baseline != null)
            foreach (var unique in T6BgWeapons.AttachmentUniques(defs, weapon))
            {
                if (unique == null) break;
                if (unique.overlayMaterialLowRes != baseline.overlayMaterialLowRes) return unique.overlayMaterialLowRes;
            }
        return defs.Variant(weapon).overlayMaterialLowRes;
    }
    internal static bool LowResolution(bool shoutcaster, float viewportHeight) => !shoutcaster && viewportHeight <= 480;

    internal static bool Zoom(bool hasOverlay, float weaponPosition, float transitionFraction, out float zoom)
    {
        zoom = 0;
        if (!hasOverlay || weaponPosition == 0) return false;
        zoom = weaponPosition - (1 - transitionFraction);
        if (zoom > 0) zoom /= transitionFraction;
        if (.01f >= zoom) return false;
        if (zoom > 1) zoom = 1;
        return true;
    }
    internal static bool Zoom(IT6WeaponDefs defs, T6CgView view, out float zoom)
    {
        var ps = view.Predicted;
        uint weapon = T6BgWeaponsPs.GetViewmodelWeapon(defs, ps);
        return Zoom(T6BgWeapons.GetOverlayReticle(defs, weapon) != 0 || T6BgWeaponsView.GetOverlayMaterial(defs, weapon) != 0,
            ps.FWeaponPosFrac, view.PositionToAds ? T6BgWeapons.GetADSZoomInFrac(defs, weapon) :
            T6BgWeaponsView.GetADSZoomOutFrac(defs, weapon), out zoom);
    }
    internal static Plan Draw(uint material, bool migrationActive, float width, float height, bool dualPlay,
        Vector2 crosshair, Vector4 color, Placement placement, Vector2 displaySize, Viewport scene,
        bool hasGenericMaterial)
    {
        var quads = new List<Quad>();
        if (material == 0 || migrationActive) return new(quads, null, default, false, null);
        if (dualPlay) width *= 2; // original D30A00, not a generic UI scale
        void Add(Rect rect, Vector4 uv) => quads.Add(new(rect, uv, material, color));
        Rect virtualBounds;
        bool quadrants = !(width > 320) && !(height > 240);
        if (quadrants)
        {
            Add(placement.Center(new(crosshair.X-width,crosshair.Y-height,width,height)), new(0,0,1,1));
            Add(placement.Center(new(crosshair.X,crosshair.Y-height,width,height)), new(1,0,0,1));
            Add(placement.Center(new(crosshair.X-width,crosshair.Y,width,height)), new(0,1,1,0));
            Add(placement.Center(new(crosshair.X,crosshair.Y,width,height)), new(1,1,0,0));
            virtualBounds = new(crosshair.X-width,crosshair.Y-height,width,height);
        }
        else
        {
            virtualBounds = new(crosshair.X-width*.5f,crosshair.Y-height*.5f,width,height);
            Add(placement.Center(virtualBounds),new(0,0,1,1));
        }
        Rect physical = placement.Center(virtualBounds);
        float right = physical.X + physical.Width * (quadrants ? 2 : 1);
        float bottom = physical.Y + physical.Height * (quadrants ? 2 : 1);
        // The surround samples the authored scope material's border, not an
        // invented black material. Original UI_DrawStretchPic suppresses alpha 0.
        if (color.W != 0)
        {
            if (physical.X > 0) Add(new(0,0,physical.X,displaySize.Y),new(0,0,0,1));
            if (right < displaySize.X) Add(new(right,0,displaySize.X-right,displaySize.Y),new(0,0,0,1));
            if (physical.Y > 0) Add(new(physical.X,0,right-physical.X,physical.Y),new(0,0,1,0));
            if (bottom < displaySize.Y) Add(new(physical.X,bottom,right-physical.X,displaySize.Y-bottom),new(0,0,1,0));
        }
        return new(quads,quadrants ? null : virtualBounds,color,!quadrants && hasGenericMaterial,
            !quadrants && color.W > .99f ? Scissor(scene,physical) : null);
    }
    internal static Viewport Scissor(Viewport scene, Rect bounds)
    {
        int x = scene.X + Truncate(bounds.X), y = scene.Y + Truncate(bounds.Y);
        int right = x + Truncate(bounds.Width), bottom = y + Truncate(bounds.Height);
        x = Math.Clamp(x,scene.X,scene.X+scene.Width); y = Math.Clamp(y,scene.Y,scene.Y+scene.Height);
        right = Math.Clamp(right,scene.X,scene.X+scene.Width); bottom = Math.Clamp(bottom,scene.Y,scene.Y+scene.Height);
        return new(x,y,right-x,bottom-y);
    }
    static int Truncate(float value) => float.IsNaN(value) || value >= 2147483648f || value < -2147483648f ?
        int.MinValue : (int)value;

    // ===== CG_DrawCrosshair / AllowedToDrawCrosshair / CG_DrawReticleCenter / CG_DrawReticleSides (cg_draw_reticles.cpp) =====
    // Retail AllowedToDrawCrosshair hides the hipfire crosshair during sprint, reload, raise/drop, melee and offhand throw.
    internal static bool CrosshairWeaponStateAllowed(int weaponState) => weaponState switch
    {
        0 => true,   // WEAPON_READY
        7 => true,   // WEAPON_FIRING
        8 => true,   // WEAPON_RECHAMBERING
        _ => false,
    };

    internal static float CrosshairAlpha(float baseAlpha, float weaponPosFrac, bool positionToAds,
        bool keepWhenAds, float adsInFrac, float adsOutFrac, bool reticleZoomActive, float zoom)
    {
        float alpha = Math.Clamp(baseAlpha, 0f, 1f);
        if (alpha < 0.01f) return 0f;
        if (reticleZoomActive)
            alpha *= Math.Clamp(1f - zoom, 0f, 1f);
        if (weaponPosFrac > 0f && !keepWhenAds)
        {
            float frac = positionToAds ? adsInFrac : adsOutFrac;
            if (frac > 0f && float.IsFinite(frac))
            {
                float adsFade = (weaponPosFrac - (1f - frac)) / frac;
                alpha *= Math.Clamp(1f - adsFade, 0f, 1f);
            }
            else
            {
                alpha *= Math.Clamp(1f - weaponPosFrac, 0f, 1f);
            }
        }
        return alpha < 0.01f ? 0f : alpha;
    }

    internal static float CrosshairSpreadOffset(float spreadDegrees, float tanHalfFovY, int minOfs, float hipSidePos)
    {
        float tanFov = tanHalfFovY > 1e-4f && float.IsFinite(tanHalfFovY) ? tanHalfFovY : 0.63707f;
        float spread = MathF.Max(0f, spreadDegrees);
        float spreadPx = MathF.Tan(spread * (MathF.PI / 180f)) / tanFov * 240f;
        float scale = hipSidePos > 0f && float.IsFinite(hipSidePos) ? hipSidePos : 1f;
        return MathF.Max(minOfs, spreadPx * scale);
    }

    internal static void BuildCrosshair(
        uint centerMaterial, int centerSize,
        uint sideMaterial, int sideSize,
        float spreadOffset,
        Vector2 centerVirtual,
        Vector4 color,
        Placement placement,
        List<LuiCodNativeQuadPic> output)
    {
        if (color.W < 0.01f) return;
        float cx = placement.ViewportSize.X * 0.5f + placement.Scale.X * (placement.SplitScale * centerVirtual.X) + placement.ViewportBase.X;
        float cy = placement.ViewportSize.Y * 0.5f + placement.Scale.Y * (placement.SplitScale * centerVirtual.Y) + placement.ViewportBase.Y;
        float sx = placement.Scale.X * placement.SplitScale;
        float sy = placement.Scale.Y * placement.SplitScale;

        // CG_DrawReticleCenter: axis-aligned quad centered at (cx, cy).
        if (centerMaterial != 0 && centerSize > 0)
        {
            float hw = centerSize * 0.5f * sx;
            float hh = centerSize * 0.5f * sy;
            output.Add(new LuiCodNativeQuadPic(
                new(cx - hw, cy - hh), new(cx + hw, cy - hh),
                new(cx + hw, cy + hh), new(cx - hw, cy + hh),
                new(0, 0, 1, 1), centerMaterial, color));
        }

        // CG_DrawReticleSides: 4 ticks (top 0°, right 90°, bottom 180°, left 270°) around (cx, cy).
        if (sideMaterial != 0 && sideSize > 0)
        {
            float hw = sideSize * 0.5f * sx;
            float hh = sideSize * 0.5f * sy;
            float ofsX = spreadOffset * sx;
            float ofsY = spreadOffset * sy;

            // Top (0°): centered at (cx, cy - ofsY - hh)
            float topCy = cy - ofsY - hh;
            output.Add(new LuiCodNativeQuadPic(
                new(cx - hw, topCy - hh), new(cx + hw, topCy - hh),
                new(cx + hw, topCy + hh), new(cx - hw, topCy + hh),
                new(0, 0, 1, 1), sideMaterial, color));

            // Bottom (180°): centered at (cx, cy + ofsY + hh)
            float botCy = cy + ofsY + hh;
            output.Add(new LuiCodNativeQuadPic(
                new(cx + hw, botCy + hh), new(cx - hw, botCy + hh),
                new(cx - hw, botCy - hh), new(cx + hw, botCy - hh),
                new(0, 0, 1, 1), sideMaterial, color));

            // Right (90° CW): centered at (cx + ofsX + hh, cy), width along Y, height along X
            float rightCx = cx + ofsX + (sideSize * 0.5f * sx);
            float rHalfX = sideSize * 0.5f * sx;
            float rHalfY = sideSize * 0.5f * sy;
            output.Add(new LuiCodNativeQuadPic(
                new(rightCx + rHalfX, cy - rHalfY), new(rightCx + rHalfX, cy + rHalfY),
                new(rightCx - rHalfX, cy + rHalfY), new(rightCx - rHalfX, cy - rHalfY),
                new(0, 0, 1, 1), sideMaterial, color));

            // Left (270° CW): centered at (cx - ofsX - hh, cy)
            float leftCx = cx - ofsX - (sideSize * 0.5f * sx);
            output.Add(new LuiCodNativeQuadPic(
                new(leftCx - rHalfX, cy + rHalfY), new(leftCx - rHalfX, cy - rHalfY),
                new(leftCx + rHalfX, cy - rHalfY), new(leftCx + rHalfX, cy + rHalfY),
                new(0, 0, 1, 1), sideMaterial, color));
        }
    }
}
