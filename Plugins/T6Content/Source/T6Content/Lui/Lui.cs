using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using T6.Content.Hks;
using static T6.Content.Hks.Hks;

namespace T6.Content.Lui;

// ============================================================================
// LUI core (retail t6mp.exe LUI.obj / LUI_math.obj): the shared part of the BlackOps2 reconstruction's
// Game/Client/Executable/modules/lui_pc/lui.h, transcribed for the C# port (T6HksPortContract.md).
//
// Port conventions of every Lui* file (LUI part 1 and 2, LuiCod):
//   * Everything LUI keeps in memory lives in the VM's emulated 32-bit address space (HksMemory, reached through
//     Hks.M): the pools, the stacks and the scalar globals at their t6mp .bss addresses (below), elements and
//     animation states inside the pools, RootUserData inside VM userdata. A `LUIElement *` is a uint address.
//   * Layouts come from HL (HksLayout.g.cs): HL.LUIElement, HL.LUIAnimationState, HL.LUIStacks, HL.RootUserData...
//   * `Material *` / `Font_s *` are the zone asset headers' addresses in the XAsset database's address space (the
//     loader's XMemory); LUI only stores and forwards them, and reads Font_s fields through ILuiAssets.
//   * A `const char *` that retail tests for NULL is a ReadOnlySpan<byte>; NULL is `default` (IsNull). A string the
//     VM owns is passed as its bytes (CStr(address) gives a non-null span, also for "").
//   * C functions stored in VM memory are t6mp addresses (HksNatives). Every function carries its t6mp banner.
// ============================================================================

/// <summary>LUI core: constants, the t6mp globals and the helpers of lui.h / lui_element_local.h.</summary>
internal static partial class Lui
{
    // ---------------------------------------------------------------------------------------------------------------
    // LUIAnimationState.flags / LUIElement.flags bits (lui.h, S7-ELEMENT-CORE: 0096ac70, 0096bd20, 0096cf20,
    // 0096dcd0, 0096cf70 and the layout walk 004ce840).
    // ---------------------------------------------------------------------------------------------------------------
    public const uint LUI_FLAG_LAYOUT_VISITED = 0x1;        // 004ce840 sets it on every element it lays out
    public const uint LUI_FLAG_LAYOUT_CACHED = 0x2;         // setLayoutCached; cleared by every change that needs a new layout
    public const uint LUI_FLAG_USE_STENCIL = 0x4;           // setUseStencil / getUseStencil
    public const uint LUI_FLAG_IN_FOCUS = 0x8;              // setFocus / isInFocus
    public const uint LUI_FLAG_EASE_IN = 0x10;              // animateToState / beginAnimation argument 3
    public const uint LUI_FLAG_EASE_OUT = 0x20;             // argument 4
    public const uint LUI_ANIM_LEFT_RIGHT = 0x40;
    public const uint LUI_ANIM_TOP_BOTTOM = 0x80;
    public const uint LUI_ANIM_ZOOM = 0x100;
    public const uint LUI_ANIM_XROT = 0x200;
    public const uint LUI_ANIM_YROT = 0x400;
    public const uint LUI_ANIM_ZROT = 0x800;
    public const uint LUI_ANIM_RED = 0x1000;
    public const uint LUI_ANIM_GREEN = 0x2000;
    public const uint LUI_ANIM_BLUE = 0x4000;
    public const uint LUI_ANIM_ALPHA = 0x8000;
    public const uint LUI_ANIM_SPACING = 0x10000;
    public const uint LUI_ANIM_SHADER_VECTOR0 = 0x20000;    // .. 0x400000 for shaderVector5
    public const uint LUI_ANIM_MATERIAL = 0x800000;
    public const uint LUI_ANIM_FONT = 0x1000000;
    public const uint LUI_ANIM_ALIGNMENT = 0x2000000;
    public const uint LUI_ANIM_UI3DWINDOW = 0x4000000;
    public const uint LUI_ANIM_SCALE = 0x8000000;
    public const uint LUI_FLAG_OWN_GAME_TIME = 0x10000000;  // setUseGameTime set explicitly (else anchors bit 4 follows the parent)

    /// <summary>LUA_NOREF, the "no reference" value of every registry-ref field (-2).</summary>
    public const int LUA_NOREF = -2;

    /// <summary>Pool capacities (lui.h LUIElementPool / LUIAnimationStatePool / LUIExtraAnimationStatePool).</summary>
    public const int LUI_ELEMENT_POOL_SIZE = 0xc00;
    public const int LUI_ANIMATION_STATE_POOL_SIZE = 0xf00;
    public const int LUI_EXTRA_ANIMATION_STATE_POOL_SIZE = 0xe40;

    /// <summary>Critical sections LUI enters (Sys_EnterCriticalSection ids): CRITSECT_LUI 0x28 (LUI_BeginEvent
    /// 004d0cd0, LUI_LoadLuaFile 004406d0, LUI_EmergencyGCFailure 0049e650) and the error-report section 0x2e
    /// (LUI_Error 0063e670).</summary>
    public const int CRITSECT_LUI = 0x28;
    public const int CRITSECT_LUI_ERROR_REPORT = 0x2e;

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp addresses of the LUI globals (lui.h "S7-INIT: globals"). They are mapped into the VM's address space at
    // these addresses by LUI_MapGlobals, so element / state pointers (hashed as light-userdata keys of the weak table)
    // and every pointer derived from them are retail's.
    // ---------------------------------------------------------------------------------------------------------------
    public const uint T6_LUI_stacks = 0x03270750;                   // LUIStacks (prototype s_stencilRects / s_openedMenuData / s_matrixStack)
    public const uint T6_LUI_weakRefTable = 0x03271490;             // registry ref of the weak element table (0096ab20)
    public const uint T6_LUI_luaVM = 0x03271530;                    // prototype LUI::luaVM
    public const uint T6_LUI_initialized = 0x03271534;              // u8 (tested by both __gc handlers)
    public const uint T6_LUI_stencilEnabled = 0x03271535;           // u8 (LUI_IsStencilEnabled)
    public const uint T6_LUI_renderImmediately = 0x03271536;        // u8 (LUI_IsRenderingImmediately, 006bd580)
    public const uint T6_LUI_matrixDepth = 0x03271538;
    public const uint T6_LUI_stencilDepth = 0x0327153c;
    public const uint T6_LUI_eventCount = 0x03271540;               // LUI_EndEvent 0059ace0 increments
    public const uint T6_LUI_elementCount = 0x03271544;             // ConstructLUIElement ++, LUIElement_GC --
    public const uint T6_LUI_animationStateCount = 0x03271548;      // AnimationState_GC --
    public const uint T6_LUI_quadCacheCount = 0x0327154c;           // 0096ea70 ++
    public const uint T6_LUI_quadCacheBytes = 0x03271550;           // 0096ea70 += size
    public const uint T6_LUI_extraElementPool = 0x03271554;         // the extra frontend memory's element pool, or 0
    public const uint T6_LUI_extraAnimationStatePool = 0x03271558;
    public const uint T6_LUI_currentRootUserData_desc = 0x0327155c; // lui_frame.cpp (LUI part 2); mapped here with its neighbours
    public const uint T6_LUI_elementPool = 0x03271560;              // prototype s_LUIElementPool
    public const uint T6_LUI_animationStatePool = 0x03368d68;       // prototype s_LUIAnimationStatePool
    public const uint T6_LUI_stencilSerial = 0x0105076c;            // LUI_UseStencil / 0096b4c0 increment it per level

    /// <summary>&amp;LUI_stacks, &amp;LUI_elementPool, &amp;LUI_animationStatePool (the addresses the reference's C code takes
    /// with &amp;).</summary>
    public const uint LUI_stacks = T6_LUI_stacks;
    public const uint LUI_elementPool = T6_LUI_elementPool;
    public const uint LUI_animationStatePool = T6_LUI_animationStatePool;

    // The .bss blocks LUI_MapGlobals maps (only what LUI.obj owns: 03271494..0327152f is the VM's per-category
    // allocation counter block 03271498 and padding, 03270738..0327074f the VM's compiler-settings defaults).
    const uint LuiStacksBlockEnd = T6_LUI_weakRefTable + 4;                     // 03270750 .. 03271494
    const uint LuiScalarsBlockEnd = T6_LUI_elementPool;                          // 03271530 .. 03271560
    const uint LuiPoolsBlockEnd = T6_LUI_animationStatePool + (uint)HL.LUIAnimationStatePool.Size; // .. 0342636c

    // ---------------------------------------------------------------------------------------------------------------
    // Accessors of the scalar globals (the retail variables, read and written in the VM's address space).
    // ---------------------------------------------------------------------------------------------------------------
    public static uint LUI_luaVM { get => M.U32(T6_LUI_luaVM); set => M.W32(T6_LUI_luaVM, value); }
    public static byte LUI_initialized { get => M.U8(T6_LUI_initialized); set => M.W8(T6_LUI_initialized, value); }
    public static byte LUI_stencilEnabled { get => M.U8(T6_LUI_stencilEnabled); set => M.W8(T6_LUI_stencilEnabled, value); }
    public static byte LUI_renderImmediately { get => M.U8(T6_LUI_renderImmediately); set => M.W8(T6_LUI_renderImmediately, value); }
    public static int LUI_matrixDepth { get => M.I32(T6_LUI_matrixDepth); set => M.W32(T6_LUI_matrixDepth, value); }
    public static int LUI_stencilDepth { get => M.I32(T6_LUI_stencilDepth); set => M.W32(T6_LUI_stencilDepth, value); }
    public static int LUI_eventCount { get => M.I32(T6_LUI_eventCount); set => M.W32(T6_LUI_eventCount, value); }
    public static int LUI_elementCount { get => M.I32(T6_LUI_elementCount); set => M.W32(T6_LUI_elementCount, value); }
    public static int LUI_animationStateCount { get => M.I32(T6_LUI_animationStateCount); set => M.W32(T6_LUI_animationStateCount, value); }
    public static int LUI_quadCacheCount { get => M.I32(T6_LUI_quadCacheCount); set => M.W32(T6_LUI_quadCacheCount, value); }
    public static int LUI_quadCacheBytes { get => M.I32(T6_LUI_quadCacheBytes); set => M.W32(T6_LUI_quadCacheBytes, value); }
    public static uint LUI_extraElementPool { get => M.U32(T6_LUI_extraElementPool); set => M.W32(T6_LUI_extraElementPool, value); }
    public static uint LUI_extraAnimationStatePool { get => M.U32(T6_LUI_extraAnimationStatePool); set => M.W32(T6_LUI_extraAnimationStatePool, value); }
    public static int LUI_weakRefTable { get => M.I32(T6_LUI_weakRefTable); set => M.W32(T6_LUI_weakRefTable, value); }
    public static int LUI_stencilSerial { get => M.I32(T6_LUI_stencilSerial); set => M.W32(T6_LUI_stencilSerial, value); }

    /// <summary>LUI_stacks.stencilRects[depth] (LUIStencilRect, 0x18 bytes).</summary>
    public static uint LUI_stencilRect(int depth) => (uint)(T6_LUI_stacks + HL.LUIStacks.stencilRects + depth * HL.LUIStencilRect.Size);

    /// <summary>LUI_stacks.openedMenuData[i] (LUIOpenedMenuData, 0x24 bytes).</summary>
    public static uint LUI_openedMenuData(int i) => (uint)(T6_LUI_stacks + HL.LUIStacks.openedMenuData + i * HL.LUIOpenedMenuData.Size);

    /// <summary>LUI_stacks.matrixStack[depth] (16 floats).</summary>
    public static uint LUI_matrixStack(int depth) => (uint)(T6_LUI_stacks + HL.LUIStacks.matrixStack + depth * 0x40);

    /// <summary>
    /// t6mp 01050808 -> 00c097f8: LUI_animationStateTypeName_desc, the luaL_newmetatable name of the AnimationState
    /// metatable (LUI_InitLuaStructures 0096d880) and the registry key the animation code reads it back with.
    /// </summary>
    public static ReadOnlySpan<byte> LUI_animationStateTypeName_desc => "AnimationState"u8;

    /// <summary>
    /// Maps LUI.obj's .bss blocks into <paramref name="mem"/> at their t6mp addresses (zero-filled, as the image
    /// loader leaves them): LUI_stacks + LUI_weakRefTable (03270750..03271494), the scalars 03271530..03271560
    /// (including lui_frame.cpp's LUI_currentRootUserData_desc 0327155c, which LUI part 2 reads and writes but does
    /// not map), both pools (03271560..0342636c) and LUI_stencilSerial (0105076c). Idempotent. LUI_Init calls it; the
    /// host may call it earlier (LUI_CoD code that writes LUI globals before LUI_Init).
    /// </summary>
    public static void LUI_MapGlobals(HksMemory mem)
    {
        if (mem.IsMapped(T6_LUI_stacks, 4))
            return;
        mem.Map(T6_LUI_stacks, LuiStacksBlockEnd - T6_LUI_stacks, "t6mp .bss 03270750 LUI_stacks, LUI_weakRefTable");
        mem.Map(T6_LUI_luaVM, LuiScalarsBlockEnd - T6_LUI_luaVM, "t6mp .bss 03271530 LUI scalar globals");
        mem.Map(T6_LUI_elementPool, LuiPoolsBlockEnd - T6_LUI_elementPool,
                "t6mp .bss 03271560 LUI_elementPool, 03368d68 LUI_animationStatePool");
        mem.Map(T6_LUI_stencilSerial, 4, "t6mp .data 0105076c LUI_stencilSerial");
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Engine seams (T6HksPortContract.md, "Engine seam": nothing here references Ferrite).
    // ---------------------------------------------------------------------------------------------------------------

    /// <summary>The zone assets LUI registers and reads (set by the LuiCod layer before LUI_Init).</summary>
    public static ILuiAssets? Assets;

    /// <summary>The engine services LUI reads (clock, dvars, controllers...; set by the LuiCod layer).</summary>
    public static ILuiEngine? Engine;

    static ILuiAssets RequireAssets() =>
        Assets ?? throw new InvalidOperationException("Lui.Assets is not set (the LuiCod layer provides the zone assets)");

    static ILuiEngine RequireEngine() =>
        Engine ?? throw new InvalidOperationException("Lui.Engine is not set (the LuiCod layer provides the engine seam)");

    /// <summary>Sys_Milliseconds (t6mp 005bd480) through the engine seam.</summary>
    public static int Sys_Milliseconds() => RequireEngine().Sys_Milliseconds();

    // Sys_EnterCriticalSection / Sys_LeaveCriticalSection: retail's CRITICAL_SECTIONs are recursive, so is Monitor.
    static readonly object[] s_criticalSections = [.. Enumerable.Range(0, 0x40).Select(_ => new object())];

    /// <summary>Sys_EnterCriticalSection(cs) (recursive, as the Win32 CRITICAL_SECTION it stands for).</summary>
    public static void Sys_EnterCriticalSection(int cs) => Monitor.Enter(s_criticalSections[cs]);

    /// <summary>Sys_LeaveCriticalSection(cs).</summary>
    public static void Sys_LeaveCriticalSection(int cs) => Monitor.Exit(s_criticalSections[cs]);

    /// <summary>ERR_FATAL, the only Com_Error code LUI raises.</summary>
    public const int ERR_FATAL = 0;

    /// <summary>Com_Error(code, text): retail unwinds to the frame's error handler; the port throws
    /// <see cref="LuiComErrorException"/> (never caught by the VM's protected calls).</summary>
    [DoesNotReturn]
    public static void Com_Error(int code, string text) => throw new LuiComErrorException(code, text);

    // ---------------------------------------------------------------------------------------------------------------
    // Strings
    // ---------------------------------------------------------------------------------------------------------------

    /// <summary>True for the NULL <c>const char *</c> (a default span); ""u8 and VM strings are never null.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsNull(ReadOnlySpan<byte> s) => Unsafe.IsNullRef(ref MemoryMarshal.GetReference(s));

    /// <summary>The C string at <paramref name="address"/> in VM memory; NULL (default) for 0.</summary>
    public static ReadOnlySpan<byte> CStr(uint address)
    {
        if (address == 0)
            return default;
        var s = M.CString(address);
        return s.IsEmpty ? ""u8 : s;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Conversions
    // ---------------------------------------------------------------------------------------------------------------

    // Float -> int of a float value: Hks.hks_ftoi_trunc (cvttss2si / _ftol2_sse; 0x80000000 for NaN / out of range).

    /// <summary>_ftol2 (t6mp 00a74ee0) of an x87 value: truncation toward zero, the integer indefinite 0x80000000 for
    /// NaN and out-of-range values (.NET's own conversion saturates instead). DrawText's i12.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int LUI_ftol2(double d) =>
        d > -2147483649.0 && d < 2147483648.0 ? (int)d : int.MinValue;

    // ---------------------------------------------------------------------------------------------------------------
    // The logger (t6mp 00909e90 LUI_Interface_HKSLog: a bare RET on PC, every LUI log line is dropped in retail).
    // ---------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// t6mp 00909e90: LUI_Interface_HKSLog (retail name). The PC body is empty, so retail drops the text; the port
    /// formats it (retail printf semantics) only when the current VM has a log sink (HksVm.LogSink, the same sink the
    /// state's log callback 00909e90 feeds), which is off by default.
    /// </summary>
    public static void LUI_Interface_HKSLog(ReadOnlySpan<byte> fmt, params ReadOnlySpan<HksPrintfArg> args)
    {
        var sink = HksVm.CurrentOrNull?.LogSink;
        if (sink == null || IsNull(fmt))
            return;
        sink(System.Text.Encoding.Latin1.GetString(hks_sprintf(fmt, args)));
    }

    /// <summary>
    /// The port's LUI error sink (T6HksPortContract.md, "Add a real log sink for LUI errors (retail's is empty)
    /// behind a flag"): LUI_Error (0063e670) passes it (message, error text) before retail's report path. Null =
    /// retail behaviour (nothing).
    /// </summary>
    public static Action<string, string?>? ErrorSink;
}

/// <summary>Com_Error from LUI code (retail: the engine's error longjmp). Not a Lua error: the VM never catches it.</summary>
internal sealed class LuiComErrorException(int code, string text) : Exception($"Com_Error({code}): {text}")
{
    public readonly int Code = code;
    public readonly string Text = text;
}

/// <summary>
/// The engine services LUI core reads, provided by the LuiCod layer (T6HksPortContract.md, "Engine seam"). Each member
/// names the retail call it stands for.
/// </summary>
internal interface ILuiEngine
{
    /// <summary>Sys_Milliseconds (t6mp 005bd480).</summary>
    int Sys_Milliseconds();

    /// <summary>Sleep(ms) (LUI_Error's report delay loop, 0063e760).</summary>
    void Sys_Sleep(int milliseconds);

    /// <summary>Dvar_GetBool of the named dvar (LUI_Error 0063e670 reads lui_error_report, registered default TRUE;
    /// the animation code reads tu11_luiCompleteAnimationFix). An unknown name is the host's loud error.</summary>
    bool Dvar_GetBool(ReadOnlySpan<byte> name);

    /// <summary>Dvar_GetInt of the named dvar (LUI_Error reads lui_error_report_delay).</summary>
    int Dvar_GetInt(ReadOnlySpan<byte> name);

    /// <summary>G_ExitAfterConnectPaths (LUI_AddMenu 0050d4f0).</summary>
    bool G_ExitAfterConnectPaths();

    /// <summary>Com_ControllerIndexes_GetPrimary.</summary>
    int Com_ControllerIndexes_GetPrimary();

    /// <summary>Com_ControllerIndex_GetLocalClientNum.</summary>
    int Com_ControllerIndex_GetLocalClientNum(int controllerIndex);

    /// <summary>dwRecordEventFormat(controller, type, "%u,%s", ...) (LUI_Error's report; Demonware, the host may
    /// drop it).</summary>
    void dwRecordEventFormat(int controllerIndex, int eventType, string text);
}
