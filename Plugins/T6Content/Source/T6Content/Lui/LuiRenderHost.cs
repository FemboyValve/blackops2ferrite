using System.Numerics;

namespace T6.Content.Lui;

// ============================================================================
// The engine state LUI part 2 (layout / render / text / frame, LuiLayout* .. LuiElementFrontendExtra*) reads that the
// other seams do not carry: Lui.Assets (ILuiAssets: materials, fonts, zone readers), Lui.Engine (ILuiEngine: clock,
// controllers), LuiCod.LuiCodEngine (vidConfig, clientGameStates, cgs viewport, key bindings) and LuiCod.Dvars (the
// dvar system). Every member names the retail global or function it stands for. Nothing here references Ferrite; the
// host (headless tests, the Ferrite adapter) implements it.
// ============================================================================

/// <summary>R_GetFontIconEntryInfo's result (t6mp 007384e0): the icon material and its width/height scales.</summary>
internal readonly record struct LuiFontIconInfo(uint Material, float Width, float Height);

/// <summary>The engine state LUI part 2 reads (see the file comment).</summary>
internal interface ILuiRenderHost
{
    /// <summary>R_GetFontIconEntryInfo(name, size, &amp;material, &amp;w, &amp;h) (t6mp 007384e0 = engine 008a5e90; the
    /// plugin transcribes it as T6UiAssets.GetFontIconEntryInfo over rgp.fontIconHandle).</summary>
    LuiFontIconInfo R_GetFontIconEntryInfo(ReadOnlySpan<byte> fontIconName, int size);

    /// <summary>DB_GetLoadedFraction (t6mp 007057b0 = server 00511a10): the zone-load progress of the level load.</summary>
    float DB_GetLoadedFraction();

    /// <summary>scene.def (the GfxSceneDef R_AddCmdBeginView copies, t6mp 03464c80 via 007258c0).</summary>
    LuiSceneDef SceneDef { get; }

    /// <summary>Sys_IsMainThread (LUI_CoD_RunFrame 004f58c0, the globe layout 009858f0).</summary>
    bool Sys_IsMainThread();

    /// <summary>cgArray != NULL and cgArray-&gt;nextSnap != 0 (LUI_CoD_Layout's game-time source, 0096e536); false on
    /// the frontend (no cgame).</summary>
    bool CgHasSnapshot { get; }

    /// <summary>cgArray-&gt;time (read only when <see cref="CgHasSnapshot"/>).</summary>
    int CgTime { get; }

    /// <summary>clientUIActives[0].connectionState (LUI_CoD_Layout 006fc680 compares it with CA_ACTIVE 10;
    /// CL_AllLocalClientsDisconnected 005c09c0 tests &gt;= 4).</summary>
    int ClientConnectionState { get; }

    /// <summary>color_allies / color_axis (t6mp 011a9e40 / 011a4e30, CL_LookupColor's '8' / '9'): written every client
    /// frame by CL_UpdateColor (0052c8e0) from the cg_TeamColor_Allies / _Axis dvars, alpha 1.</summary>
    Vector4 TeamColor(bool allies);

    /// <summary>
    /// Sys_AddWorkerCmdToQueueInternal(LUI_CollectGarbageWorkerCmd, &amp;byte) (t6mp 005dfbd0): the jq batch runs
    /// <paramref name="work"/> on a worker later. A host without workers runs it at once (the byte it acts on is
    /// captured when the command is queued, as the batch's inline parameter data).
    /// </summary>
    void QueueWorker(Action work);
}

internal static partial class Lui
{
    /// <summary>The engine state LUI part 2 reads (set by the host with the other seams).</summary>
    public static ILuiRenderHost? RenderHost;

    static ILuiRenderHost RequireRenderHost() =>
        RenderHost ?? throw new InvalidOperationException("Lui.RenderHost is not set (the host provides the LUI render seam)");
}
