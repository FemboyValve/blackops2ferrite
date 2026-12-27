using System.Numerics;
using T6.Content.Hks;

namespace T6.Content.LuiCod;

// ============================================================================
// G4 client: the screen placement the cgame's native 2D pass positions hud elems with (t6mp scrPlaceView, 0x7c bytes per
// UI context from 012c2300; the placement of the primary local client is scrPlaceView[uiContextIndex], t6mp 004c7ef0).
// ScreenPlacement is the PDB-exact struct of the BlackOps2 reconstruction (ghidra_types.h 53439): the members are
// Vector2 pairs at the offsets t6mp reads (scaleVirtualToReal +0x00, scaleVirtualToFull +0x08, scaleRealToVirtual
// +0x10, virtualViewableMin/Max +0x18/+0x20, virtualTweakableMin/Max +0x28/+0x30, realViewportBase +0x38,
// realViewportSize +0x40, realViewportMid +0x48, realViewableMin/Max +0x50/+0x58, realTweakableMin/Max +0x60/+0x68,
// subScreen +0x70, hudSplitscreenScale +0x78).
//
// Arithmetic: ScrPlace_ApplyX / ApplyY are SSE single-precision in t6mp (mulss / addss) and return in x87 (fld of the
// stored float): float operations here. Where t6mp computes with the x87 stack (the sums and products GetHudElemOrg
// finishes with) the port computes in double and rounds at the store, which is the x87 with the process-default 53-bit
// precision control (the open item of Docs/T6GscVmContract.md about the FPU precision after the D3D device exists).
// ============================================================================

/// <summary>ScreenPlacement (0x7c).</summary>
internal sealed class LuiCodScreenPlacement
{
    public Vector2 scaleVirtualToReal;      // +0x00
    public Vector2 scaleVirtualToFull;      // +0x08
    public Vector2 scaleRealToVirtual;      // +0x10
    public Vector2 virtualViewableMin;      // +0x18
    public Vector2 virtualViewableMax;      // +0x20
    public Vector2 virtualTweakableMin;     // +0x28
    public Vector2 virtualTweakableMax;     // +0x30
    public Vector2 realViewportBase;        // +0x38
    public Vector2 realViewportSize;        // +0x40
    public Vector2 realViewportMid;         // +0x48
    public Vector2 realViewableMin;         // +0x50
    public Vector2 realViewableMax;         // +0x58
    public Vector2 realTweakableMin;        // +0x60
    public Vector2 realTweakableMax;        // +0x68
    public Vector2 subScreen;               // +0x70 (x, y: +0x70 / +0x74)
    public float hudSplitscreenScale;       // +0x78

    /// <summary>The screen placement alignment values (the horzAlign / vertAlign of ScrPlace_Apply*, 1-based; the hud
    /// elem's alignScreen nibbles): 0 and anything above 10 take the default arm.</summary>
    public const int ALIGN_SUBLEFT = 0, ALIGN_LEFT = 1, ALIGN_CENTER = 2, ALIGN_RIGHT = 3, ALIGN_FULLSCREEN = 4,
        ALIGN_NOSCALE = 5, ALIGN_TO640 = 6, ALIGN_CENTER_SAFEAREA = 7, ALIGN_USER_LEFT = 8, ALIGN_USER_CENTER = 9,
        ALIGN_USER_RIGHT = 10;
}

/// <summary>The cgame's 2D placement state: the scrPlaceView array, cg_hudSplitscreenScale, and the generic scale
/// override of the UI3D path (the flag at t6mp 0360cd8c).</summary>
internal sealed partial class LuiCodHudDraw
{
    /// <summary>scrPlaceView[uiContext] (t6mp 012c2300 + context * 0x7c): one context on PC.</summary>
    public readonly LuiCodScreenPlacement[] scrPlaceView = [new(), new()];

    /// <summary>cg_hudSplitscreenScale (t6mp 012c23fc): 1.0 outside the hud pass; CG_Draw2dHudElemList sets it for its
    /// duration (005554a0: 2.0 when the splitscreen test 0042e800 holds, which is `xor al, al` on PC: never) and
    /// resets it to 1.0 (005c0ed0).</summary>
    public float cg_hudSplitscreenScale = 1.0f;

    /// <summary>The UI3D scale override (t6mp 0360cd8c, scales 0360cd90 / 0360cd94 / 0360cd98): off outside a UI3D
    /// window that scales its content. Its x87 arms (ScrPlace_ApplyX/Y's tail, 005fe700 / 0064b330) are not transcribed:
    /// the flag set is a loud trap.</summary>
    public bool ui3dScaleOverride;

    void RequireNoOverride(uint address)
    {
        if (ui3dScaleOverride)
            throw new HksTrapException(address, "the UI3D scale override (0360cd8c) is set: its scaled arm is not transcribed");
    }

    // ===== t6mp 005fe700 / 0064b330: the x / y UI3D scale factor =====
    // 1.0 unless the override flag is set (then the override's scale, 0360cd90 / 0360cd94: not modelled).
    public float Ui3dScaleX() { RequireNoOverride(0x005fe700); return 1.0f; }
    public float Ui3dScaleY() { RequireNoOverride(0x0064b330); return 1.0f; }

    // ===== t6mp 004c7ef0: the view placement of a local client (006678c0: the UI context of the client) =====
    // scrPlaceView + uiContextIndex(localClientNum) * 0x7c; 006678c0 answers -1 for a client without a UI context (the
    // context table at 02560874 stride 0x30): PC has the one context of local client 0.
    public LuiCodScreenPlacement ScrPlace_GetView(int localClientNum)
    {
        if (localClientNum != 0)
            throw new HksTrapException(0x006678c0, $"local client {localClientNum} has no UI context (PC has one local client)");
        return scrPlaceView[0];
    }

    // ===== t6mp 004557d0: ScrPlace_ApplyX(scrPlace, x, horzAlign) (server 0050f?) =====
    // x scaled by the placement's hudSplitscreenScale (+0x78), then by the alignment arm, SSE single precision.
    public float ScrPlace_ApplyX(LuiCodScreenPlacement p, float x, int horzAlign)
    {
        float s = p.hudSplitscreenScale * x;
        float r;
        switch (horzAlign)
        {
            case 1: r = p.scaleVirtualToReal.X * s + p.realViewableMin.X; break;
            case 2: r = p.realViewportSize.X * 0.5f + p.scaleVirtualToReal.X * s + p.realViewportBase.X; break;
            case 3: r = p.scaleVirtualToReal.X * s + p.realViewableMax.X; break;
            case 4: r = p.scaleVirtualToFull.X * s + p.realViewportBase.X; break;
            case 5: r = s; break;
            case 6: r = p.scaleRealToVirtual.X * s; break;
            case 7: r = (p.realViewableMax.X + p.realViewableMin.X) * 0.5f + p.scaleVirtualToReal.X * s; break;
            case 8: r = p.scaleVirtualToReal.X * s + p.realTweakableMin.X; break;
            case 9: r = (p.realTweakableMax.X + p.realTweakableMin.X) * 0.5f + p.scaleVirtualToReal.X * s; break;
            case 10: r = p.scaleVirtualToReal.X * s + p.realTweakableMax.X; break;
            default: r = p.scaleVirtualToReal.X * s + p.subScreen.X; break;
        }
        RequireNoOverride(0x004558d5);
        return r;
    }

    // ===== t6mp 004f39b0: ScrPlace_ApplyY(scrPlace, y, vertAlign) =====
    public float ScrPlace_ApplyY(LuiCodScreenPlacement p, float y, int vertAlign)
    {
        float s = p.hudSplitscreenScale * y;
        float r;
        switch (vertAlign)
        {
            case 1: r = p.scaleVirtualToReal.Y * s + p.realViewableMin.Y; break;
            case 2: r = p.realViewportSize.Y * 0.5f + p.scaleVirtualToReal.Y * s + p.realViewportBase.Y; break;
            case 3: r = p.scaleVirtualToReal.Y * s + p.realViewableMax.Y; break;
            case 4: r = p.scaleVirtualToFull.Y * s + p.realViewportBase.Y; break;
            case 5: r = s; break;
            case 6: r = p.scaleRealToVirtual.Y * s; break;
            case 7: r = (p.realViewableMax.Y + p.realViewableMin.Y) * 0.5f + p.scaleVirtualToReal.Y * s; break;
            case 8: r = p.scaleVirtualToReal.Y * s + p.realTweakableMin.Y; break;
            case 9: r = (p.realTweakableMax.Y + p.realTweakableMin.Y) * 0.5f + p.scaleVirtualToReal.Y * s; break;
            case 10: r = p.scaleVirtualToReal.Y * s + p.realTweakableMax.Y; break;
            default: r = p.scaleVirtualToReal.Y * s + p.subScreen.Y; break;
        }
        RequireNoOverride(0x004f3aa8);
        return r;
    }
}
