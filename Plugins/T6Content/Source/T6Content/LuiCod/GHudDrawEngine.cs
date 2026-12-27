using System.Numerics;
using Ferrite.Managed;

namespace T6.Content.LuiCod;

// Camera-produced, immutable source commands. A new render camera replaces the
// pending transaction; the native 2D pass takes it once, never querying an actor.
internal readonly record struct LuiCodNativeReticleQuad(Vector4 Bounds, Vector4 UV, uint Material, Vector4 Color);
internal readonly record struct LuiCodNativeQuadPic(
    Vector2 V0, Vector2 V1, Vector2 V2, Vector2 V3,
    Vector4 UV, uint Material, Vector4 Color);
public readonly record struct LuiCodOverheadNameEntry(
    int ClientNum, Vector3 HeadWorldPos, float Alpha, bool IsEnemy, float DistanceSq);
internal sealed record LuiCodNativeReticleFrame(ulong Sequence, MinimalViewInfo Camera,
    IReadOnlyList<LuiCodNativeReticleQuad> Quads, uint GenericMaterial,
    Vector4? GenericPhysicalBounds, Vector4 GenericColor, Vector2 ViewportSize,
    IReadOnlyList<LuiCodNativeQuadPic>? DamageIndicators = null,
    IReadOnlyList<LuiCodNativeQuadPic>? CrosshairQuads = null,
    IReadOnlyList<LuiCodOverheadNameEntry>? OverheadNames = null);

internal sealed class LuiCodNativeReticleChannel
{
    LuiCodNativeReticleFrame? pending;
    bool retired;
    ulong lastCameraFrame;
    readonly object gate = new();

    internal void Publish(LuiCodNativeReticleFrame frame)
    {
        lock (gate) if (!retired) pending = frame;
    }
    internal LuiCodNativeReticleFrame? Take(in MinimalViewInfo camera, ulong cameraFrame)
    {
        lock (gate)
        {
            var frame = pending; pending = null;
            if (retired || frame is null || frame.Camera != camera || cameraFrame <= lastCameraFrame)
                return null;
            lastCameraFrame = cameraFrame;
            return frame;
        }
    }
    internal void Retire() { lock (gate) { retired = true; pending = null; } }
}

// G4 client: the engine state the native 2D hud pass adds (LuiCodEngine partial).
internal sealed partial class LuiCodEngine
{
    /// <summary>cls.vidConfig.aspectRatioDisplayPixel (t6mp 011d076c), written by R_StoreWindowSettings (reference
    /// r_image_init.cpp 483-492): 1.0 for a windowed display; fullscreen aspectRatioWindow * displayHeight / displayWidth
    /// (the host runs windowed: 1.0).</summary>
    public float aspectRatioDisplayPixel = 1.0f;

    internal LuiCodNativeReticleChannel? NativeReticle { get; set; }

    LuiCodHudDraw? hudDraw_;

    /// <summary>The cgame's 2D hud elem pass (placement state, layout, painter).</summary>
    public LuiCodHudDraw hudDraw => hudDraw_ ??= new LuiCodHudDraw(this);
}
