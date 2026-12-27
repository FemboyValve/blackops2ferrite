using System.Numerics;
using Ferrite.Managed;
using T6.Content;
using T6.Content.Loader;
using T6.Content.LuiCod;

namespace T6.Game;

// CG_DrawWeapReticle (client0079d4b0) + CG_DrawAdsOverlay (0079cf40).
// Camera ownership is essential: UI consumes commands, never a later PS.
internal sealed class T6WeaponReticleFrame : IDisposable
{
    readonly T6LiveSession session;
    readonly IT6WeaponDefs defs;
    readonly uint empMaterial;
    readonly uint damageMaterialMp;
    readonly uint damageMaterialZm;
    readonly uint whiteMaterial;
    readonly LuiCodNativeReticleChannel channel = new();
    ulong sequence;
    bool disposed;

    internal T6WeaponReticleFrame(T6LiveSession session, IT6WeaponDefs defs)
    {
        this.session = session; this.defs = defs;
        foreach (var asset in session.Database.AssetsOfType(XAssetType.Material))
        {
            switch (asset.Name)
            {
                case "scope_overlay_envg_emp": empMaterial = asset.Header; break;
                case "hit_direction": damageMaterialMp = asset.Header; break;
                case "hit_direction_zm": damageMaterialZm = asset.Header; break;
                case "white": whiteMaterial = asset.Header; break;
            }
        }
        if (session.Client.ClientEngine.NativeReticle is not null)
            throw new InvalidOperationException("The camera reticle owner is already bound.");
        session.Client.ClientEngine.NativeReticle = channel;
    }

    internal void Capture(T6CgView cg, ref MinimalViewInfo camera,
        IReadOnlyList<LuiCodOverheadNameEntry>? overheadNames = null)
    {
        camera.SceneClip = null;
        if (disposed) return;
        using var scope = session.Client.Enter();
        var engine = session.Client.ClientEngine;
        var (screen, env, viewport) = session.Client.Host.CaptureReticlePlacement();
        var placement = new T6WeaponReticlePresentation.Placement(screen.scaleVirtualToReal,
            screen.realViewportSize, screen.realViewportBase, screen.hudSplitscreenScale);
        T6PlayerState ps = cg.Predicted;
        // The ordinary source weapon-reticle route. Linked/vehicle/missile
        // alternate owners must supply their entity weapon before admission.
        bool admitted = cg.RenderingThirdPerson != 1 && ps.Weaponstate is not (>= 0x38 and < 0x3b) &&
            ps.PmType <= 9 && (ps.EFlags & 0x300) == 0 && (ps.LinkFlags & 4) == 0 &&
            (ps.EFlags2 & 0x40000) == 0 && ps.Waterlevel <= 3;
        var quads = Array.Empty<LuiCodNativeReticleQuad>();
        Vector4? genericBounds = null;
        Vector4 genericColor = default;
        uint genericMaterial = 0; // CLIENT map_material[0] has no lifecycle owner yet.
        bool dualPlay = T6.Content.LuiCod.Dvars.Dvar_GetBool(session.Client.ClientDvars.Dvar_FindVar("r_dualPlayActive"u8));
        bool reticleZoomActive = T6WeaponReticlePresentation.Zoom(defs, cg, out float zoom);
        Vector2 crosshair = reticleZoomActive ? Crosshair(cg) : Vector2.Zero;
        if (admitted && reticleZoomActive)
        {
            uint weapon = T6BgWeaponsPs.GetViewmodelWeapon(defs, ps);
            uint material = T6WeaponReticlePresentation.Overlay(defs, weapon, weapon,
                T6WeaponReticlePresentation.LowResolution(env.Shoutcaster, screen.realViewportSize.Y),
                (ps.OtherFlags & 0x40) != 0, empMaterial);
            float alphaScale = defs.Variant(weapon).fOverlayAlphaScale;
            if (alphaScale < 1) alphaScale = 1;
            var color = new Vector4(1, 1, 1, zoom / alphaScale);
            var scene = new T6WeaponReticlePresentation.Viewport(
                (int)(viewport[0] * env.DisplayWidth), (int)(viewport[1] * env.DisplayHeight),
                (int)(viewport[2] * env.DisplayWidth), (int)(viewport[3] * env.DisplayHeight));
            var def = defs.Def(weapon);
            var plan = T6WeaponReticlePresentation.Draw(material, engine.clientMigrationState != 0,
                def.overlayWidth, def.overlayHeight, dualPlay,
                crosshair, color, placement, new(env.DisplayWidth, env.DisplayHeight), scene, genericMaterial != 0);
            quads = plan.Quads.Select(q => new LuiCodNativeReticleQuad(
                new(q.Bounds.X, q.Bounds.Y, q.Bounds.Width, q.Bounds.Height), q.UV, q.Material, q.Color)).ToArray();
            if (plan.SceneScissor is { } clip)
                camera.SceneClip = new SceneRasterClip(clip.X, clip.Y, clip.Width, clip.Height,
                    env.DisplayWidth, env.DisplayHeight);
            if (plan.EnableGeneric && plan.GenericBounds is { } virtualBounds)
            {
                var physical = placement.Center(virtualBounds);
                genericBounds = new(physical.X, physical.Y, physical.Width, physical.Height);
                genericColor = plan.GenericColor;
            }
        }
        bool hasNextSnap = engine.cgArray?.nextSnap is not null;
        bool isolateDamageFlash = T6.Content.LuiCod.Dvars.Dvar_GetBool(
            session.Client.ClientDvars.Dvar_FindVar("tu_isolateDamageFlash"u8));
        var damageIndicators = new List<LuiCodNativeQuadPic>(9);
        if (T6DamageIndicatorPresentation.BuildFlashDamage(
                cg, hasNextSnap, isolateDamageFlash, env.DisplayWidth, env.DisplayHeight, whiteMaterial) is { } flashQuad)
            damageIndicators.Add(flashQuad);
        uint damageMaterial = (engine.sessionModeState & 0x10) != 0 ? damageMaterialZm : damageMaterialMp;
        var damagePlacement = new T6DamageIndicatorPresentation.Placement(
            screen.scaleVirtualToReal, screen.scaleRealToVirtual, screen.realViewportSize,
            screen.realViewportBase, screen.hudSplitscreenScale, engine.hudDraw.cg_hudSplitscreenScale);
        T6DamageIndicatorPresentation.BuildDirectionIndicators(
            cg, hasNextSnap, reticleZoomActive, crosshair, damagePlacement, dualPlay, damageMaterial, damageIndicators);
        // Hipfire crosshair (CG_DrawCrosshair -> CG_DrawReticleCenter + CG_DrawReticleSides, cg_draw_reticles.cpp).
        var crosshairQuads = new List<LuiCodNativeQuadPic>(5);
        var clientDvars = session.Client.ClientDvars;
        bool drawCrosshairDvar = clientDvars.Dvar_FindVar("cg_drawCrosshair"u8) is not { } dcDvar ||
            T6.Content.LuiCod.Dvars.Dvar_GetBool(dcDvar);
        bool drawHud = engine.cgArray is { drawHud: not 0 } hudCg && (hudCg.matchUIVisibilityFlags & 0x200u) == 0;
        if (admitted && drawCrosshairDvar && drawHud && (ps.OtherFlags & 0x40) == 0 &&
            !T6DamageIndicatorPresentation.Flashbanged(cg) &&
            T6WeaponReticlePresentation.CrosshairWeaponStateAllowed(ps.Weaponstate))
        {
            uint weapon = T6BgWeaponsPs.GetViewmodelWeapon(defs, ps);
            if ((weapon & 0xff) != 0)
            {
                var def = defs.Def(weapon);
                bool drawGun = clientDvars.Dvar_FindVar("cg_drawGun"u8) is not { } dgDvar ||
                    T6.Content.LuiCod.Dvars.Dvar_GetBool(dgDvar);
                bool hiddenByFullAds = ps.FWeaponPosFrac >= 1f && drawGun && !def.bKeepCrosshairWhenADS;
                if (!hiddenByFullAds)
                {
                    float baseAlpha = clientDvars.Dvar_FindVar("cg_crosshairAlpha"u8) is { } caDvar
                        ? T6.Content.LuiCod.Dvars.Dvar_GetFloat(caDvar) : 1f;
                    float alpha = T6WeaponReticlePresentation.CrosshairAlpha(
                        baseAlpha, ps.FWeaponPosFrac, cg.PositionToAds,
                        def.bKeepCrosshairWhenADS, def.fAdsCrosshairInFrac, def.fAdsCrosshairOutFrac,
                        reticleZoomActive, zoom);
                    if (alpha >= 0.01f)
                    {
                        float aimSpreadScale = Math.Clamp(ps.AimSpreadScale * (1f / 255f), 0f, 1f);
                        float height = ps.ViewHeightCurrent;
                        float minSpread, maxSpread;
                        if (ps.SpreadOverrideState == 2)
                        {
                            minSpread = maxSpread = ps.SpreadOverride;
                        }
                        else if (height > 40f)
                        {
                            float f = Math.Clamp((height - 40f) / 20f, 0f, 1f);
                            minSpread = (def.fHipSpreadStandMin - def.fHipSpreadDuckedMin) * f + def.fHipSpreadDuckedMin;
                            maxSpread = (def.hipSpreadStandMax - def.hipSpreadDuckedMax) * f + def.hipSpreadDuckedMax;
                        }
                        else
                        {
                            float f = Math.Clamp((height - 11f) * 0.03448275849223137f, 0f, 1f);
                            minSpread = (def.fHipSpreadDuckedMin - def.fHipSpreadProneMin) * f + def.fHipSpreadProneMin;
                            maxSpread = (def.hipSpreadDuckedMax - def.hipSpreadProneMax) * f + def.hipSpreadProneMax;
                        }
                        if (ps.SpreadOverrideState == 1)
                            maxSpread = ps.SpreadOverride;
                        T6BgWeaponsSpread.GetHipSpreadScale(defs, weapon, out float hipMin, out float hipMax);
                        minSpread *= hipMin;
                        maxSpread = MathF.Max(minSpread, maxSpread * hipMax);
                        float spread = minSpread + (maxSpread - minSpread) * aimSpreadScale;
                        float spreadOfs = T6WeaponReticlePresentation.CrosshairSpreadOffset(
                            spread, cg.TanHalfFovY, def.iReticleMinOfs, def.fHipReticleSidePos);
                        bool dynamicCrosshair = clientDvars.Dvar_FindVar("cg_crosshairDynamic"u8) is { } dynDvar &&
                            T6.Content.LuiCod.Dvars.Dvar_GetBool(dynDvar);
                        Vector2 centerVirtual = dynamicCrosshair ? Crosshair(cg) : Vector2.Zero;
                        T6WeaponReticlePresentation.BuildCrosshair(
                            def.reticleCenter, def.iReticleCenterSize,
                            def.reticleSide, def.iReticleSideSize,
                            spreadOfs, centerVirtual, new Vector4(1f, 1f, 1f, alpha),
                            placement, crosshairQuads);
                    }
                }
            }
        }
        // Last camera operation: only finite camera output can publish a native
        // transaction. Host validation follows and records this exact POV.
        if (!Finite(camera)) throw new InvalidOperationException("Reticle camera is not finite.");
        channel.Publish(new(++sequence, camera, Array.AsReadOnly(quads), genericMaterial,
            genericBounds, genericColor, screen.realViewportSize,
            damageIndicators.Count == 0 ? Array.Empty<LuiCodNativeQuadPic>() : Array.AsReadOnly(damageIndicators.ToArray()),
            crosshairQuads.Count == 0 ? null : Array.AsReadOnly(crosshairQuads.ToArray()),
            overheadNames is { Count: > 0 } ? overheadNames : null));
    }

    // Scoped CG_CalculateWeaponMovement_SaveAngles stores baseGunAngles ==
    // refdefViewAngles (client007e0bc0). CG_CalcCrosshairPosition projects that
    // direction through the source axes/FOV; retaining the arithmetic matters
    // for recoil and rounding at authored scope edges.
    internal static Vector2 Crosshair(T6CgView cg)
    {
        const float radians = .0174532924f;
        double yaw = cg.RefdefViewAngles.Y * radians, pitch = cg.RefdefViewAngles.X * radians;
        float sy = (float)Math.Sin(yaw), cy = (float)Math.Cos(yaw);
        float sp = -(float)Math.Sin(pitch), cp = (float)Math.Cos(pitch);
        var direction = new Vector3(cp * cy, cp * sy, sp);
        float forward = Vector3.Dot(cg.RefdefAxis0, direction);
        if (!(forward > 0) || !(cg.TanHalfFovX > 0)) return Vector2.Zero;
        return new(Vector3.Dot(cg.RefdefAxis1, direction) / (cg.TanHalfFovX * forward) * -320,
            Vector3.Dot(cg.RefdefAxis2, direction) / (cg.TanHalfFovY * forward) * -240);
    }

    static bool Finite(MinimalViewInfo camera) => float.IsFinite(camera.Location.X) &&
        float.IsFinite(camera.Location.Y) && float.IsFinite(camera.Location.Z) &&
        float.IsFinite(camera.Rotation.Pitch) && float.IsFinite(camera.Rotation.Yaw) &&
        float.IsFinite(camera.Rotation.Roll) && float.IsFinite(camera.FieldOfView) &&
        float.IsFinite(camera.ViewModelFieldOfView) && (camera.SceneClip?.IsValid ?? true);

    public void Dispose()
    {
        if (disposed) return;
        disposed = true; channel.Retire();
        if (ReferenceEquals(session.Client.ClientEngine.NativeReticle, channel))
            session.Client.ClientEngine.NativeReticle = null;
    }
}
