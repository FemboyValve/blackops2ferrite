using T6.Content.Hks;
using static T6.Content.Hks.Hks;
using static T6.Content.Lui.LuiRenderFields;

namespace T6.Content.Lui;

// ============================================================================
// The LUI edge pointer (UIElement method 108 of t6mp 00c8dba0): an element turned to point from the root's centre at its
// own centre. The MP gametype HUDs give one to each entity container (LuiElementEntityContainer.cs) when it clamps to the
// screen edge (the entity_container_clamped handler).
//
// Transcribed from the t6mp disassembly (capstone), both routines whole:
//   00422910 setupEdgePointer: LUI_ToElement(L, 1) (006aa7c0); layout callback +0xdc = 0098c470; the int16 +0xb8 = the
//            angle offset in degrees, __ftol2_sse (00a74ee0) of tonumber (00438890) of argument 2 when one is present
//            (L->base + 8 < L->top), else 0. No render callback. Returns 0.
//   0098c470 LUIElement_EdgePointerLayout: LUIElement_UpdateLayout (005b9360, result unused); then, SSE single steps,
//            dy = (root.globalBottom + root.globalTop) * 0.5 - (e.globalBottom + e.globalTop) * 0.5 and
//            dx = (e.globalRight + e.globalLeft) * 0.5 - (root.globalRight + root.globalLeft) * 0.5 (0.5 is 00bd2234);
//            zRot (+0x40) = (float)atan2((double)dy, (double)dx) * 57.295776f (00c21dfc) + (float)(int16 +0xb8);
//            last, the children (LUIElement_Layout 004ce840 on +0xd4).
// The atan2 is the CRT's SSE2 routine (00a749c8) on doubles; it is Math.Atan2 here (as the GSC VM's vectoangles,
// GscVmMath.cs): the two differ only when their double results straddle a float rounding boundary.
// ============================================================================
internal static partial class Lui
{
    public const uint T6_LUI_LuaCall_LUIElement_SetupEdgePointer = 0x00422910;   // entry 108
    public const uint T6_LUIElement_EdgePointerLayout = 0x0098c470;

    const int EdgePointerAngleOffset = 0xb8;

    // 00bd2234 (0.5f) and 00c21dfc (57.2957763671875f, 180 / pi as a float).
    const float EdgePointerHalf = 0.5f;
    const float EdgePointerRadToDeg = 57.2957763671875f;

    static int edgePointerNativesRegistered_;

    /// <summary>Registers setupEdgePointer and its layout callback at their t6mp addresses. Idempotent.</summary>
    public static void LUI_RegisterEdgePointerNatives()
    {
        if (Interlocked.Exchange(ref edgePointerNativesRegistered_, 1) != 0)
            return;
        HksNatives.Register(T6_LUI_LuaCall_LUIElement_SetupEdgePointer, LUI_LuaCall_LUIElement_SetupEdgePointer,
            nameof(LUI_LuaCall_LUIElement_SetupEdgePointer));
        LUI_RegisterLayoutCallback(T6_LUIElement_EdgePointerLayout, LUIElement_EdgePointerLayout, nameof(LUIElement_EdgePointerLayout));
    }

    // t6mp 00422910: setupEdgePointer.
    public static int LUI_LuaCall_LUIElement_SetupEdgePointer(uint L)
    {
        uint e = LUI_ToElement(L, 1);
        SetU(e, HL.LUIElement.layoutCallback, T6_LUIElement_EdgePointerLayout);
        uint arg = LUI_ArgObj(L, 2);
        SetU16(e, EdgePointerAngleOffset, arg != 0 ? unchecked((ushort)hks_ftoi_trunc(hks_tonumber_obj(L, getobj(arg)))) : (ushort)0);
        return 0;
    }

    // t6mp 0098c470: LUIElement_EdgePointerLayout.
    public static void LUIElement_EdgePointerLayout(int localClientNum, uint element, uint root, int gameDeltaMs,
                                                    int realDeltaMs, uint L)
    {
        LUIElement_UpdateLayout(localClientNum, element, root, gameDeltaMs, realDeltaMs, L);
        float dy = (F(root, HL.LUIElement.globalBottom) + F(root, HL.LUIElement.globalTop)) * EdgePointerHalf -
                   (F(element, HL.LUIElement.globalBottom) + F(element, HL.LUIElement.globalTop)) * EdgePointerHalf;
        float dx = (F(element, HL.LUIElement.globalRight) + F(element, HL.LUIElement.globalLeft)) * EdgePointerHalf -
                   (F(root, HL.LUIElement.globalRight) + F(root, HL.LUIElement.globalLeft)) * EdgePointerHalf;
        float angle = (float)Math.Atan2(dy, dx);
        SetF(element, HL.LUIElement.zRot, angle * EdgePointerRadToDeg + (float)I16(element, EdgePointerAngleOffset));
        LUIElement_Layout(localClientNum, FirstChild(element), root, gameDeltaMs, realDeltaMs, L);
    }
}
