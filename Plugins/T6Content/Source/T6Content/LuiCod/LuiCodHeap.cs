using T6.Content.Hks;

namespace T6.Content.LuiCod;

// ============================================================================
// The client memory behind LUI's fixed heap: the two callbacks LUI_CoD_Init (006bbf80) passes to LUI::LUI_Init
// (005501e0) as LUI_Init(LUI_alloc 0096e110, LUI::LUI_NeedMoreMemory 0096ef60, 0), transcribed 1:1 from the
// BlackOps2 reconstruction's lui_cod_pc/lui_cod_heap.cpp (unit S6-HEAP).
//
// LUI_Init puts them into HksFixedHeapSettings {0x600000, LUI_alloc, 0, LUI_NeedMoreMemory, 100, 00909e90} and
// hks_fixedheapcreate (005aff20) builds the dlmalloc mspace over the first block LUI_alloc hands out. When the mspace
// runs out, hks::dlmalloc::sys_alloc asks LUI_NeedMoreMemory how much it may take (0x600000 while the "LUIExtra"
// block exists and is unused) and gets that block from LUI_alloc as a second segment. The heap stores the two
// callbacks as their t6mp addresses; HksNatives maps them to the bodies below.
//
// The four globals they read are in LUI_CoD's .bss block (LuiCodInit.Globals.cs): g_luiMainMemoryInUse 03426547,
// g_luiExtraMemoryInUse 0342656c, g_luiMainMemory 03426550 (PMem "LUI_Main", set by LUI_CoD_InitMemory 004ebb10),
// g_luiExtraMemory 03426554 (PMem "LUIExtra" or 0, LUI_CoD_Alloc/FreeExtraFrontendMemory 006fa8b0 / 006a7640).
// ============================================================================
internal static partial class LuiCod
{
    public const uint LUI_alloc_Address = 0x0096e110;
    public const uint LUI_NeedMoreMemory_Address = 0x0096ef60;

    static LuiCod()
    {
        HksNatives.RegisterAlloc(LUI_alloc_Address, LUI_alloc, "LUI_alloc");
        HksNatives.RegisterGrowLimit(LUI_NeedMoreMemory_Address, LUI_NeedMoreMemory, "LUI::LUI_NeedMoreMemory");
    }

    /// <summary>Registers this layer's non-Lua callbacks in <see cref="HksNatives"/> (idempotent; also runs on first
    /// use of the class).</summary>
    public static void RegisterHeapCallbacks() { }

    public static byte g_luiMainMemoryInUse { get => Mem.U8(T6_g_luiMainMemoryInUse); set => Mem.W8(T6_g_luiMainMemoryInUse, value); }
    public static byte g_luiExtraMemoryInUse { get => Mem.U8(T6_g_luiExtraMemoryInUse); set => Mem.W8(T6_g_luiExtraMemoryInUse, value); }
    public static uint g_luiMainMemory { get => Mem.U32(T6_g_luiMainMemory); set => Mem.W32(T6_g_luiMainMemory, value); }
    public static uint g_luiExtraMemory { get => Mem.U32(T6_g_luiExtraMemory); set => Mem.W32(T6_g_luiExtraMemory, value); }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0096e110: LUI_alloc. RETAIL NAME, prototype LUI_CoD.obj 82911600 (map symbol LUI_alloc), matched on the
    // t6mp body: same two in-use flags and two block pointers, same branch order; the prototype's size asserts
    // (0x3fa000 / 0x300000) are compiled out on PC. The heap asks for its base block first (main), then for at most
    // one growth segment (extra).
    // QUIRK kept: a free (nsize == 0) never looks at the pointer; it releases the extra block if that is in use,
    // otherwise the main one.
    // ---------------------------------------------------------------------------------------------------------------
    public static uint LUI_alloc(HksMemory mem, uint ud, uint ptr, uint osize, uint nsize)
    {
        _ = ud;
        _ = ptr;
        _ = osize;
        if (nsize == 0)
        {
            if (mem.U8(T6_g_luiExtraMemoryInUse) != 0)
            {
                mem.W8(T6_g_luiExtraMemoryInUse, 0);
                return 0;
            }
            mem.W8(T6_g_luiMainMemoryInUse, 0);
            return 0;
        }
        if (mem.U8(T6_g_luiMainMemoryInUse) == 0)
        {
            mem.W8(T6_g_luiMainMemoryInUse, 1);
            return mem.U32(T6_g_luiMainMemory);
        }
        if (mem.U8(T6_g_luiExtraMemoryInUse) != 0)
            return 0;
        if (mem.U32(T6_g_luiExtraMemory) == 0)
            return 0;
        mem.W8(T6_g_luiExtraMemoryInUse, 1);
        return mem.U32(T6_g_luiExtraMemory);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0096ef60: LUI::LUI_NeedMoreMemory. RETAIL NAME, prototype LUI_CoD.obj 82914980
    // (?LUI_NeedMoreMemory@LUI@@YAIPAXI@Z), matched on the t6mp body: same condition (extra block not in use and
    // present); t6mp returns 0x600000 (the prototype 0x300000) and has no LUI_Interface_DebugPrint calls.
    // ---------------------------------------------------------------------------------------------------------------
    public static uint LUI_NeedMoreMemory(HksMemory mem, uint heap, uint request)
    {
        _ = heap;
        _ = request;
        if (mem.U8(T6_g_luiExtraMemoryInUse) == 0 && mem.U32(T6_g_luiExtraMemory) != 0)
            return 0x600000;
        return 0;
    }
}
