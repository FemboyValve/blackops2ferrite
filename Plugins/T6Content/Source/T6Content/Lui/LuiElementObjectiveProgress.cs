using T6.Content.Hks;
using T6.Content.LuiCod;
using static T6.Content.Hks.Hks;
using static T6.Content.Lui.LuiRenderFields;

namespace T6.Content.Lui;

// ============================================================================
// The objective progress bar (UIElement method 98 of t6mp 00c8dba0): an image whose shaderVector[0].x is the progress
// (0..255 / 255) of one of the player state's objectives, interpolated across the snapshot pair. The MP ctf / dom
// capture bars use it. Transcribed from the t6mp disassembly (capstone): 00578c00 setupObjectiveProgress, 00995690 its
// layout. t6zm twins (byte-identical modulo addresses): 004eae40 setup, 00992560 layout.
// ============================================================================
internal static partial class Lui
{
    public const uint T6_LUI_LuaCall_LUIElement_SetupObjectiveProgress = 0x00578c00;   // entry 98
    public const uint T6_LUIElement_ObjectiveProgressLayout = 0x00995690;

    static int objectiveProgressNativesRegistered_;

    /// <summary>Registers setupObjectiveProgress and its layout callback at their t6mp addresses. Idempotent.</summary>
    public static void LUI_RegisterObjectiveProgressNatives()
    {
        if (Interlocked.Exchange(ref objectiveProgressNativesRegistered_, 1) != 0)
            return;
        HksNatives.Register(T6_LUI_LuaCall_LUIElement_SetupObjectiveProgress, LUI_LuaCall_LUIElement_SetupObjectiveProgress,
            nameof(LUI_LuaCall_LUIElement_SetupObjectiveProgress));
        LUI_RegisterLayoutCallback(T6_LUIElement_ObjectiveProgressLayout, LUIElement_ObjectiveProgressLayout,
            nameof(LUIElement_ObjectiveProgressLayout));
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 00578c00: setupObjectiveProgress. Argument 2 through tonumber (00438890) and __ftol2_sse (00a74ee0) into the
    // int16 +0xb8 (0 when absent); layout 00995690 (+0xdc), render LUIElement_UIImageRender 009846d0 (+0xe0). Returns 0.
    // ---------------------------------------------------------------------------------------------------------
    public static int LUI_LuaCall_LUIElement_SetupObjectiveProgress(uint L)
    {
        uint e = LUI_ToElement(L, 1);
        uint arg = LUI_ArgObj(L, 2);
        SetU16(e, 0xb8, arg != 0 ? unchecked((ushort)hks_ftoi_trunc(hks_tonumber_obj(L, getobj(arg)))) : (ushort)0);
        SetU(e, HL.LUIElement.layoutCallback, T6_LUIElement_ObjectiveProgressLayout);
        SetU(e, HL.LUIElement.renderCallback, T6_LUIElement_UIImageRender);
        return 0;
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 00995690: the objective progress layout. With i = the int16 +0xb8: next = cg.nextSnap->ps.objective[i]
    // (+0x28, snapshot +0x5fc, 0x30 each), prev = cg.snap->ps.objective[i] (+0x24); prevProgress = prev's progress byte
    // (+0x26) when the two state dwords are equal, else next's. delta = next - prev; progress = (float)delta *
    // cg.frameInterpolation (+0x48084) + (float)prev, or (float)next when delta is +-255. shaderVector[0].x (+0x58) =
    // progress * (1 / 255) (00bd2b2c, 0x3b808081); the default layout (00630bd0); flags |= LUI_ANIM_SHADER_VECTOR0.
    // t6mp tests no pointer and no index.
    // ---------------------------------------------------------------------------------------------------------
    public static void LUIElement_ObjectiveProgressLayout(int localClientNum, uint element, uint root, int gameDeltaMs,
                                                          int realDeltaMs, uint L)
    {
        var cg = LuiCodEngine.Current.cgArray
            ?? throw new HksTrapException(0x00995690, "the objective progress layout reads cgArray (0113f18c), which is NULL");
        var nextSnap = cg.nextSnap ?? throw new HksTrapException(0x00995698, "the objective progress layout reads cg.nextSnap, which is NULL");
        var snap = cg.snap ?? throw new HksTrapException(0x009956b6, "the objective progress layout reads cg.snap, which is NULL");
        int index = I16(element, 0xb8);
        if ((uint)index >= (uint)nextSnap.ps.objective.Length)
            throw new HksTrapException(0x009956ad, $"the objective progress index {index} is past ps.objective[32]");
        LuiCodObjective next = nextSnap.ps.objective[index];
        LuiCodObjective prev = snap.ps.objective[index];
        int nextProgress = next.progress;
        int prevProgress = prev.state == next.state ? prev.progress : nextProgress;
        int delta = nextProgress - prevProgress;
        float progress = (float)delta * cg.frameInterpolation + (float)prevProgress;
        if (delta == 255 || delta == -255)
            progress = (float)nextProgress;
        SetF(element, HL.LUIElement.shaderVector, progress * 0.003921568859368563f);
        LUIElement_DefaultLayout(localClientNum, element, root, gameDeltaMs, realDeltaMs, L);
        SetFlags(element, Flags(element) | LUI_ANIM_SHADER_VECTOR0);
    }
}
