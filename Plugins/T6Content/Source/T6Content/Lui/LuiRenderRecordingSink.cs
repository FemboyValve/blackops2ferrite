using System.Globalization;
using System.Numerics;
using System.Text;

namespace T6.Content.Lui;

/// <summary>The kind of a recorded LUI render command (the retail command id in the comment).</summary>
public enum LuiRenderCommandKind
{
    SetCustomConstant,          // 1
    ClearScreen,                // 5
    BeginView,                  // 6
    SetViewportValues,          // 7
    SetScissorValues,           // 8
    DrawUIQuads,                // 0x17
    DrawUIQuadsReplaceImage,    // 0x18
    ProjectionSet2D,            // 0x1e
    SetShaderConstantSet,       // 0x20
    SetUI3DBlurRadius,          // g_ui3dStatus.blurRadius (not a command)
}

/// <summary>One recorded command with its payload copied out of the LUI memory.</summary>
public sealed record LuiRecordedCommand(
    LuiRenderCommandKind Kind,
    byte Ui3d,
    uint Material = 0,
    uint Replacement = 0,
    short QuadCount = 0,
    float[]? Xyz = null,
    float[]? St = null,
    uint[]? Colors = null,
    byte StencilRef = 0,
    bool StencilWrite = false,
    int[]? Ints = null,
    Vector4 Vector = default,
    float Scalar = 0,
    LuiShaderConstant[]? Constants = null,
    LuiViewParms? ViewParms = null,
    LuiSceneDef SceneDef = default)
{
    /// <summary>A one-line, culture-invariant description (for test logs and golden comparisons).</summary>
    public string Describe(Func<uint, string>? materialName = null)
    {
        var sb = new StringBuilder();
        sb.Append(Kind);
        if (Ui3d != 0)
            sb.Append(CultureInfo.InvariantCulture, $" ui3d={Ui3d:x2}");
        string Name(uint m) => materialName?.Invoke(m) ?? $"{m:x8}";
        string F(float f) => f.ToString("R", CultureInfo.InvariantCulture);
        switch (Kind)
        {
            case LuiRenderCommandKind.DrawUIQuads:
            case LuiRenderCommandKind.DrawUIQuadsReplaceImage:
                sb.Append(' ').Append(Name(Material));
                if (Kind == LuiRenderCommandKind.DrawUIQuadsReplaceImage)
                    sb.Append(" replace=").Append(Name(Replacement));
                sb.Append(CultureInfo.InvariantCulture, $" quads={QuadCount} stencil={(StencilWrite ? "-" : "")}{StencilRef}");
                if (QuadCount > 0 && Xyz != null && Colors != null)
                    sb.Append(CultureInfo.InvariantCulture,
                        $" first=({F(Xyz[0])},{F(Xyz[1])})-({F(Xyz[9])},{F(Xyz[10])}) color={Colors[0]:x8}");
                break;
            case LuiRenderCommandKind.SetScissorValues:
            case LuiRenderCommandKind.SetViewportValues:
            case LuiRenderCommandKind.ClearScreen:
                sb.Append(' ').Append(string.Join(",", Ints ?? []));
                if (Kind == LuiRenderCommandKind.ClearScreen)
                    sb.Append(CultureInfo.InvariantCulture, $" color=({F(Vector.X)},{F(Vector.Y)},{F(Vector.Z)},{F(Vector.W)})");
                break;
            case LuiRenderCommandKind.SetCustomConstant:
                sb.Append(CultureInfo.InvariantCulture, $" type={Ints![0]} ({F(Vector.X)},{F(Vector.Y)},{F(Vector.Z)},{F(Vector.W)})");
                break;
            case LuiRenderCommandKind.SetShaderConstantSet:
                foreach (var c in Constants ?? [])
                    sb.Append(CultureInfo.InvariantCulture, $" {c.Name}=({F(c.Value.X)},{F(c.Value.Y)},{F(c.Value.Z)},{F(c.Value.W)})");
                break;
            case LuiRenderCommandKind.BeginView:
                sb.Append(CultureInfo.InvariantCulture, $" viewParms[{ViewParms!.Index}] zNear={F(ViewParms.ZNear)}");
                break;
            case LuiRenderCommandKind.SetUI3DBlurRadius:
                sb.Append(' ').Append(F(Scalar));
                break;
        }
        return sb.ToString();
    }
}

/// <summary>
/// An <see cref="ILuiRenderSink"/> that records every command (headless tests; the reference's golden comparisons).
/// </summary>
public sealed class LuiRenderRecordingSink : ILuiRenderSink
{
    public readonly List<LuiRecordedCommand> Commands = [];

    /// <summary>g_ui3dStatus.blurRadius as last set.</summary>
    public float BlurRadius { get; private set; }

    public void Clear() => Commands.Clear();

    public int Count(LuiRenderCommandKind kind) => Commands.Count(c => c.Kind == kind);

    public void SetCustomConstant(byte ui3d, uint type, Vector4 value) =>
        Commands.Add(new(LuiRenderCommandKind.SetCustomConstant, ui3d, Ints: [(int)type], Vector: value));

    public void ClearScreen(byte ui3d, int whichToClear, Vector4 color, float depth, byte stencil) =>
        Commands.Add(new(LuiRenderCommandKind.ClearScreen, ui3d, Ints: [whichToClear, stencil], Vector: color, Scalar: depth));

    public void BeginView(byte ui3d, LuiSceneDef sceneDef, LuiViewParms viewParms) =>
        Commands.Add(new(LuiRenderCommandKind.BeginView, ui3d, ViewParms: viewParms, SceneDef: sceneDef));

    public void SetViewportValues(byte ui3d, int x, int y, int w, int h) =>
        Commands.Add(new(LuiRenderCommandKind.SetViewportValues, ui3d, Ints: [x, y, w, h]));

    public void SetScissorValues(byte ui3d, bool enabled, int x, int y, int w, int h) =>
        Commands.Add(new(LuiRenderCommandKind.SetScissorValues, ui3d, Ints: [enabled ? 1 : 0, x, y, w, h]));

    public void DrawUIQuads(byte ui3d, uint material, LuiUIQuads quads, byte stencilRef, bool stencilWrite) =>
        Commands.Add(new(LuiRenderCommandKind.DrawUIQuads, ui3d, Material: material, QuadCount: quads.QuadCount,
                         Xyz: quads.Xyz.ToArray(), St: quads.St.ToArray(), Colors: quads.Colors.ToArray(),
                         StencilRef: stencilRef, StencilWrite: stencilWrite));

    public void DrawUIQuadsReplaceImage(byte ui3d, uint material, uint replacement, LuiUIQuads quads, byte stencilRef,
                                        bool stencilWrite) =>
        Commands.Add(new(LuiRenderCommandKind.DrawUIQuadsReplaceImage, ui3d, Material: material, Replacement: replacement,
                         QuadCount: quads.QuadCount, Xyz: quads.Xyz.ToArray(), St: quads.St.ToArray(),
                         Colors: quads.Colors.ToArray(), StencilRef: stencilRef, StencilWrite: stencilWrite));

    public void ProjectionSet2D(byte ui3d) => Commands.Add(new(LuiRenderCommandKind.ProjectionSet2D, ui3d));

    public void SetShaderConstantSet(byte ui3d, ReadOnlySpan<LuiShaderConstant> constants) =>
        Commands.Add(new(LuiRenderCommandKind.SetShaderConstantSet, ui3d, Constants: constants.ToArray()));

    /// <summary>The last R_UI3D_SetupBackendData snapshot (null before the first).</summary>
    public LuiUI3DBackend? UI3DBackend { get; private set; }

    public void SetupUI3DBackend(LuiUI3DBackend backend) => UI3DBackend = backend;

    public void SetUI3DBlurRadius(float radius)
    {
        BlurRadius = radius;
        Commands.Add(new(LuiRenderCommandKind.SetUI3DBlurRadius, 0, Scalar: radius));
    }
}
