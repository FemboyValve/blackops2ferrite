using System.Numerics;

namespace T6.Content.LuiCod;

// ============================================================================
// G4: the cgame's native 2D hud elem passes in the CA_ACTIVE frame (t6mp CG_DrawActive 0079b910: the background pass before
// the scene, the foreground pass after it, 007ee549; both ahead of the frame's LUI layout / render). The Ferrite
// renderer draws the world outside this frame, so both passes run at the scene's position here.
//
// Two inputs are not the HUD lane's and are seams the host fills; until both are present the pass is NOT RUN and that
// is reported once (the PortOmitted pattern: never a silent skip):
//   - Engine.hudDraw.Gates: the weapon-dependent list gates (BG_GetOverlayReticle 00646700, CG_IsTvguided 006b8460), the
//     weapon agent's accessors (UntranscribedHudGates traps when asked).
//   - HudViewEnvironment: the display facts ScrPlace_SetupFloatViewport reads (vidConfig size and pixel aspect, the safe
//     area dvars, the primary controller's profile).
// ============================================================================

/// <summary>The seam for the cgame's 2D placement inputs (ScrPlace_SetupFloatViewport 0065e7d0): the game module may implement it
/// (e.g. from its first-person view state); the host's default reads its own display / dvar / profile ports.</summary>
internal interface ILuiCodHudViewEnvironment
{
    LuiCodHudDraw.ViewEnvironment Get();
}

internal sealed partial class LuiCodHost
{
    /// <summary>The view environment of the cgame's 2D placement: by default the host's own facts (BuildHudViewEnvironment);
    /// a host may replace it (null: the pass reports it is not run).</summary>
    public ILuiCodHudViewEnvironment? HudViewEnvironment { get; set; }

    sealed class HostViewEnvironment(LuiCodHost host) : ILuiCodHudViewEnvironment
    {
        public LuiCodHudDraw.ViewEnvironment Get() => host.BuildHudViewEnvironment();
    }

    // ScrPlace_SetupFloatViewport 0065e7d0's inputs, from the same sources it reads: vidConfig displayWidth / displayHeight
    // (011d0744 / 011d0748) and aspectRatioDisplayPixel (011d076c), the dvars safeArea_horizontal / safeArea_vertical
    // (12c22fc / 12c237c), r_dualPlayEnable, the shoutcast test 0065cd80 (IsSpectatingOrDemoFreeCam), and the primary
    // controller's profile: isInitialized (004239f0: profiles[c].isInitialized) with PROFILE_SAFE_AREA_VERTICAL 0x25 /
    // HORIZONTAL 0x24 (006f5320). Nothing here is the first-person view state: the placement is the display's.
    LuiCodHudDraw.ViewEnvironment BuildHudViewEnvironment()
    {
        int primary = LuiCodSeam.LUI_CoD_Seam_GetPrimaryControllerIndex();
        bool profileInitialized = primary == 0 && Engine.GamerProfile.isInitialized;
        return new LuiCodHudDraw.ViewEnvironment(Engine.displayWidth, Engine.displayHeight, Engine.aspectRatioDisplayPixel,
            Dvars.Dvar_GetFloat(Dvars.Dvar_FindVar("safeArea_horizontal")), Dvars.Dvar_GetFloat(Dvars.Dvar_FindVar("safeArea_vertical")),
            LuiCodSeam.LUI_CoD_T1Seam_DualPlayEnabled() != 0, LuiCod.IsSpectatingOrDemoFreeCam_desc(Engine.primaryLocalClient),
            profileInitialized,
            profileInitialized ? LuiCodSeam.LUI_CoD_T1Seam_GamerProfileGetFloat(0x24, primary) : 0.0f,
            profileInitialized ? LuiCodSeam.LUI_CoD_T1Seam_GamerProfileGetFloat(0x25, primary) : 0.0f);
    }

    bool hudPassReported_;

    // Called by the camera owner, before the world render, so source placement
    // and scene scissor use the same display and source viewport transaction.
    internal (LuiCodScreenPlacement Placement, LuiCodHudDraw.ViewEnvironment Environment,
        float[] Viewport) CaptureReticlePlacement()
    {
        HudViewEnvironment ??= new HostViewEnvironment(this);
        var env = HudViewEnvironment.Get();
        float[] viewport = new float[4];
        CgameSource?.GetSceneViewport(viewport);
        var placement = new LuiCodScreenPlacement();
        Engine.hudDraw.ScrPlace_SetupFloatViewport(placement, env, viewport[0] * env.DisplayWidth,
            viewport[1] * env.DisplayHeight, viewport[2] * env.DisplayWidth, viewport[3] * env.DisplayHeight, false);
        return (placement, env, viewport);
    }

    LuiCodNativeReticleFrame? TakeCapturedReticle()
    {
        var camera = Ferrite.Managed.Engine.GetPlayerCameraManager(0);
        if (camera is not { HasCameraCache: true } ||
            Engine.NativeReticle?.Take(camera.CameraCachePOV, camera.CameraCacheFrameCount) is not { } frame) return null;
        return frame;
    }

    void DrawCapturedGenericFilter(LuiCodHudDraw draw, LuiCodNativeReticleFrame frame)
    {
        if (frame.GenericMaterial != 0 && frame.GenericPhysicalBounds is { } bounds)
        {
            if (Lui.Lui.RenderSink is not Lui.ILuiResolvedSceneSink resolved)
                throw new InvalidOperationException("The renderer has no owned resolved-scene input for the generic ADS filter.");
            resolved.ResolveSceneForGenericFilter();
            // CG_DrawGenericOverlayADS: these code constants belong to the
            // actual authored shader. The render sink snapshots them per draw.
            Lui.Lui.R_AddCmdSetCustomConstant(0xa9, Vector4.Zero);
            Lui.Lui.R_AddCmdSetCustomConstant(0xaa, frame.GenericColor);
            Lui.Lui.R_AddCmdSetCustomConstant(0xa5, new(frame.ViewportSize, 0, 0));
            Lui.Lui.R_AddCmdSetCustomConstant(0xa6, new(bounds.X / frame.ViewportSize.X,
                bounds.Y / frame.ViewportSize.Y, (bounds.X + bounds.Z) / frame.ViewportSize.X,
                (bounds.Y + bounds.W) / frame.ViewportSize.Y));
            draw.R_AddCmdDrawStretchPic(bounds.X, bounds.Y, bounds.Z, bounds.W, 0, 0, 1, 1,
                Vector4.One, frame.GenericMaterial);
        }
    }

    /// <summary>CG_Draw2dHudElems, background then foreground, with the view placement set up first.</summary>
    void CG_DrawHudElems_desc(int localClientNum)
    {
        using var profile = Ferrite.Managed.Profiler.Scope(global::T6.Content.ContentProfileScopes.HudLegacyPaint);
        // When the host's cgame source has no live snapshot (e.g. during shutdown after T6ListenServerHost
        // restores the pre-session source and default gates while ConnectionState is still CA_ACTIVE),
        // there is no active cgame frame to draw 2D hud elems for.
        if (CgameSource is { HasSnapshot: false })
            return;
        LuiCodHudDraw draw = Engine.hudDraw;
        HudViewEnvironment ??= new HostViewEnvironment(this);
        if (draw.Gates is UntranscribedHudGates)
        {
            if (!hudPassReported_)
            {
                hudPassReported_ = true;
                LuiCodSeam.Print("T6 cgame: the native 2D hud elem pass (CG_Draw2dHudElems 006ff2f0) is not run: the host has not supplied " +
                    $"the weapon gates (hudDraw.Gates, 00646700 / 006b8460)\n");
            }
            return;
        }
        float[] viewport = new float[4];
        CgameSource?.GetSceneViewport(viewport);
        LuiCodHudDraw.ViewEnvironment env = HudViewEnvironment!.Get();
        draw.ScrPlace_SetupFloatViewport(draw.scrPlaceView[0], env, viewport[0] * env.DisplayWidth,
            viewport[1] * env.DisplayHeight, viewport[2] * env.DisplayWidth, viewport[3] * env.DisplayHeight, false);
        var reticle = TakeCapturedReticle();
        // The original generic post-filter runs on LDR scene output before HUD/LUI.
        if (reticle is not null) DrawCapturedGenericFilter(draw, reticle);
        draw.CG_Draw2dHudElems(localClientNum, false);
        // CG_Draw2DInternal (server 0042b280): Menu_PaintAll(cgDC) follows CG_Draw2dHudElems, with the hud drawn
        // (cg.drawHud) and outside the intermission (pm_type 6 returns before).
        if (Engine.LegacyHudDisplay is { } legacyHud && Engine.cgArray is { drawHud: not 0, nextSnap.ps.pm_type: not 6 })
            legacyHud.Menu_PaintAll(localClientNum);
        // CG_Draw2DInternal: with the hud drawn and CG_ShouldDrawIndicators (reference 0042b250: not in a vehicle of type
        // 6, eFlags2 without 0x10000000 / 0x10 / 2), CG_ScreenBlur steps the scripted blur; CG_CalcViewValues (004a9e62)
        // then combines it with this frame's menu blur into refdef.blurRadius for the next view.
        if (Engine.cgArray is { drawHud: not 0, nextSnap.ps: { pm_type: not 6 } blurPs } blurCg)
        {
            if (((blurPs.eFlags & 0x4000) == 0 || blurPs.image is null || System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(
                    blurPs.image.AsSpan(0x47c)) != 6) && (blurPs.eFlags2 & 0x10000012) == 0)
            {
                // CG_Draw2DInternal (server 0042b40e+): !CG_KillCamEntityEnabled -> CG_DrawFlashDamage + CG_DrawDamageDirectionIndicators.
                if (reticle?.DamageIndicators is { Count: > 0 } indicators &&
                    !(blurCg.inKillCam != 0 && blurCg.killCamEntityType != 0))
                {
                    foreach (var q in indicators)
                        draw.R_AddCmdDrawQuadPic(q.V0, q.V1, q.V2, q.V3,
                            q.UV.X, q.UV.Y, q.UV.Z, q.UV.W, q.Color, q.Material);
                }
                blurCg.CG_ScreenBlur();
                // t6zm 00799d2b: burn (007987a0) and electrified (007987f0) / transported expiry after CG_ScreenBlur.
                blurCg.CG_ExpireBurn(Engine.primaryLocalClient);
                blurCg.CG_ExpireElectrified(Engine.primaryLocalClient);
                blurCg.CG_ExpireTransported(Engine.primaryLocalClient);
            }
            float menuBlur = Engine.LegacyHudDisplay?.blurRadiusOut ?? 0.0f;
            blurCg.refdefBlurRadius = MathF.Sqrt(menuBlur * menuBlur + blurCg.screenBlur.radius * blurCg.screenBlur.radius);
        }
        if (reticle is not null)
        {
            foreach (var quad in reticle.Quads)
                draw.R_AddCmdDrawStretchPic(quad.Bounds.X, quad.Bounds.Y, quad.Bounds.Z, quad.Bounds.W,
                    quad.UV.X, quad.UV.Y, quad.UV.Z, quad.UV.W, quad.Color, quad.Material);
            if (reticle.CrosshairQuads is { Count: > 0 } crosshairs)
                foreach (var q in crosshairs)
                    draw.R_AddCmdDrawQuadPic(q.V0, q.V1, q.V2, q.V3,
                        q.UV.X, q.UV.Y, q.UV.Z, q.UV.W, q.Color, q.Material);
            if (reticle.OverheadNames is { Count: > 0 } overheadNames)
                draw.CG_DrawOverheadNames_desc(localClientNum, overheadNames);
        }
        draw.CG_Draw2dHudElems(localClientNum, true);
    }
}
