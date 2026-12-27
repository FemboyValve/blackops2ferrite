using System.Runtime.CompilerServices;
using T6.Content.Hks;

namespace T6.Content.Lui;

// ============================================================================
// Field access for the LUI layout / animation / render transcriptions (LuiLayout*, LuiAnim*, LuiRender*,
// LuiQuadCache*, LuiFrame*, LuiClientHooks*, LuiElementFrontendExtra*). Every LUI record lives in the VM's emulated
// address space (T6HksPortContract.md, "Memory model"); a pointer is a uint address and a field is read at its
// retail offset from HL (generated from lui.h). These helpers are the reference C++'s `element->field` spelled once.
// ============================================================================

internal static class LuiRenderFields
{
    static HksMemory M
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => HksVm.Current.Memory;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float F(uint p, int off) => M.F32(p + (uint)off);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void SetF(uint p, int off, float v) => M.WF32(p + (uint)off, v);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int I(uint p, int off) => M.I32(p + (uint)off);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void SetI(uint p, int off, int v) => M.W32(p + (uint)off, v);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint U(uint p, int off) => M.U32(p + (uint)off);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void SetU(uint p, int off, uint v) => M.W32(p + (uint)off, v);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ushort U16(uint p, int off) => M.U16(p + (uint)off);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void SetU16(uint p, int off, ushort v) => M.W16(p + (uint)off, v);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static short I16(uint p, int off) => M.I16(p + (uint)off);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte U8(uint p, int off) => M.U8(p + (uint)off);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static sbyte I8(uint p, int off) => M.I8(p + (uint)off);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void SetU8(uint p, int off, byte v) => M.W8(p + (uint)off, v);

    // ---- LUIElement / LUIAnimationState (the element starts with the state's layout) -----------------------
    public static uint Flags(uint e) => U(e, HL.LUIElement.flags);
    public static void SetFlags(uint e, uint v) => SetU(e, HL.LUIElement.flags, v);
    public static uint Anchors(uint e) => U(e, HL.LUIElement.anchors);
    public static void SetAnchors(uint e, uint v) => SetU(e, HL.LUIElement.anchors, v);
    public static uint Parent(uint e) => U(e, HL.LUIElement.parent);
    public static uint NextSibling(uint e) => U(e, HL.LUIElement.nextSibling);
    public static uint FirstChild(uint e) => U(e, HL.LUIElement.firstChild);
    public static uint PrevState(uint e) => U(e, HL.LUIElement.prevAnimationState);
    public static uint CurState(uint e) => U(e, HL.LUIElement.currentAnimationState);
    public static int TextRef(uint e) => I(e, HL.LUIElement.textRef);
    public static uint QuadCache(uint e) => U(e, HL.LUIElement.quadCache);

    // ---- LUI_UIQuadCache ------------------------------------------------------------------------------------
    public static short QcCount(uint c) => I16(c, HL.LUI_UIQuadCache.quadCount);
    public static byte QcDirty(uint c) => U8(c, HL.LUI_UIQuadCache.dirty);
    public static int QcNextRef(uint c) => I(c, HL.LUI_UIQuadCache.nextRef);
    public static void SetQcNextRef(uint c, int v) => SetI(c, HL.LUI_UIQuadCache.nextRef, v);

    /// <summary>The float[] span of <paramref name="count"/> floats at <paramref name="p"/> (a view of the VM
    /// memory, valid until the next allocation).</summary>
    public static ReadOnlySpan<float> Floats(uint p, int count) =>
        System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(M.Bytes(p, count * 4));

    public static ReadOnlySpan<uint> Uints(uint p, int count) =>
        System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(M.Bytes(p, count * 4));

    public static Span<byte> Bytes(uint p, int count) => M.Bytes(p, count);
}
