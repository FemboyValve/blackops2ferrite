namespace T6.Content.LuiCod;

// ============================================================================
// The cgame fields the LUI HUD element layouts read (the entity container, Lui/LuiElementEntityContainer.cs: t6mp
// 0098d5f0 and its helpers; the objective progress bar, Lui/LuiElementObjectiveProgress.cs: 00995690), with their t6mp
// offsets. See LuiCodCgame.cs for the model's rules (a field the host's game does not provide keeps its zeroed
// value and is named in cg.Unsourced).
// ============================================================================

internal sealed partial class LuiCodCgame
{
    /// <summary>refdef.tanHalfFovX / tanHalfFovY (+0x4d8b0 / +0x4d8b4) and refdef.fov_x (+0x4d8c0), as CG_CalcFov left
    /// them for the frame (the view owner publishes them with the view).</summary>
    public float refdefTanHalfFovX, refdefTanHalfFovY, refdefFovX;

    /// <summary>cg.waypointFadeTime (+0x69884): the waypoint fade clock 0098cb90 starts and 0098cfe0 resets.</summary>
    public int waypointFadeTime;

    /// <summary>cg.frameInterpolation (+0x48084): where cg.time lies between snap and nextSnap (CG_SetFrameInterpolation).</summary>
    public float frameInterpolation;

    // ===== t6mp 00487e80: CG_SetFrameInterpolation =====
    // span = nextSnap->serverTime - snap->serverTime (+8); 0 for an empty span, else (float)(cg.time - snap) / (float)span,
    // raised to 0 when below it (`comiss 0, f; jbe`). CG_ProcessSnapshots calls it after the first snapshot (006454a2) and
    // after each transition (006488e0).
    internal void CG_SetFrameInterpolation()
    {
        var s = snap ?? throw new T6.Content.Hks.HksTrapException(0x00487e85, "CG_SetFrameInterpolation: cg.snap is NULL");
        var n = nextSnap ?? throw new T6.Content.Hks.HksTrapException(0x00487e8b, "CG_SetFrameInterpolation: cg.nextSnap is NULL");
        int span = n.serverTime - s.serverTime;
        if (span == 0)
        {
            frameInterpolation = 0.0f;
            return;
        }
        float f = (float)(time - s.serverTime) / (float)span;
        frameInterpolation = 0.0f > f ? 0.0f : f;
    }
}

internal sealed partial class LuiCodCgs
{
    /// <summary>cgs.viewAspect (+0x10): CG_SetView (t6mp 006112a4) sets viewParams.width * cls.vidConfig.aspectRatioWindow /
    /// viewParams.height every frame (the port: <see cref="LuiCodEngine.sceneViewport"/> and aspectRatioWindow).</summary>
    public float viewAspect;
}
