using T6.Content.Hks;
using static T6.Content.Hks.Hks;

namespace T6.Content.LuiCod;

// ============================================================================
// The LUI_CoD memory lifecycle (retail t6mp LUI_CoD.obj / LUI.obj; unit S9-WIRE, 1:1 from the BlackOps2
// reconstruction's lui_cod_pc/lui_cod_memory.cpp): the "LUI_Main" and "LUIExtra" PMem blocks behind LUI's fixed heap,
// the extra frontend element / animation-state pools, the LUI state shutdown and the five LUI console commands.
//
// PMem (t6mp physicalmemory.obj) is the emulated address space here: PMem_AllocNamed maps a zero-filled region of the
// block's size at its PMem address (HksMemory.LuiMainBase / LuiExtraBase, derivation and open item in HksMemory's
// header), PMem_Free unmaps it. allocType 1 carves PMem downward (pos = (pos - size) & ~(align - 1)), so the two
// frontend pools (allocated right after "LUIExtra" by 006fa8b0) sit directly below it: their addresses follow from
// LuiExtraBase and share its open item. The PMem_BeginAlloc / EndAlloc bookkeeping (allocation names for the memory
// report) has no observable effect and is not modelled.
// ============================================================================
internal static partial class LuiCod
{
    const uint LuiFrontendElementsSize = 0xf7808;
    const uint LuiFrontendAnimationStatesSize = 0xb3e88;
    static uint LuiFrontendElementsBase => HksMemory.LuiExtraBase - LuiFrontendElementsSize;
    static uint LuiFrontendAnimationStatesBase => LuiFrontendElementsBase - LuiFrontendAnimationStatesSize;

    // t6mp 004e59e0 -> PMem_AllocNamed(size, align 4, allocType 1) at the block's PMem address.
    static uint PMem_AllocNamed(uint address, uint size, string name)
    {
        Mem.Map(address, size, $"PMem \"{name}\"");
        return address;
    }

    // t6mp 005fdd60: PMem_Free(name): the allocation of that name is looked up in the allocation lists; a name that is
    // not allocated frees nothing. Com_ShutdownInternal relies on it: it runs Com_UnloadFrontEnd in game, where "LUIExtra"
    // and the front-end pools were already freed by the level load (0088d17c, then again from 004f91b0).
    static void PMem_Free(uint address)
    {
        if (Mem.IsMapped(address, 1))
            Mem.Unmap(address);
    }

    // ===========================================================================
    // The LUI state shutdown
    // ===========================================================================

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00594420: LUI::LUI_Shutdown (prototype LUI.obj name; matched: the initialized byte 03271534 cleared,
    // lua_close(luaVM) when a state exists, luaVM = 0). Disassembly order kept: the byte is cleared first.
    // ---------------------------------------------------------------------------------------------------------------
    public static void LUI_Shutdown()
    {
        uint L = Lui.Lui.LUI_luaVM;
        Lui.Lui.LUI_initialized = 0;
        if (L != 0)
        {
            hksi_lua_close(L);
            Lui.Lui.LUI_luaVM = 0;
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 005fd790: LUI_CoD_Shutdown (prototype LUI_CoD.obj name; CL_InitUI calls it before LUI_CoD_Init(1), and
    // LUI_CoD_Init's failure paths and the two extra-memory functions inline the same sequence). Under the LUI
    // critical section: LUI_Shutdown, both heap in-use flags and 03426558 cleared, the lui_checksum_enabled running
    // CRC reset (005ca540).
    // ---------------------------------------------------------------------------------------------------------------
    public static void LUI_CoD_Shutdown()
    {
        Lui.Lui.Sys_EnterCriticalSection(Lui.Lui.CRITSECT_LUI);
        try
        {
            LUI_CoD_ShutdownSequence();
        }
        finally
        {
            Lui.Lui.Sys_LeaveCriticalSection(Lui.Lui.CRITSECT_LUI);
        }
    }

    // The inlined body of LUI_CoD_Shutdown (its callers hold the critical section).
    static void LUI_CoD_ShutdownSequence()
    {
        LUI_Shutdown();
        g_luiMainMemoryInUse = 0;
        g_luiExtraMemoryInUse = 0;
        LUI_CoD_dword_03426558 = 0;
        LUI_ResetLuaChecksum_desc();
    }

    // ===========================================================================
    // The extra frontend pools (LUI.obj)
    // ===========================================================================

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 006d8a90 (descriptive): PMem "LUIFrontendElements" (0xf7808 bytes) into 03271554 and
    // "LUIFrontendAnimationStates" (0xb3e88) into 03271558. Data zeroed (0xf6000 / 0xb2200), the free list chained
    // 1..0xc00 / 1..0xe40 as uint16, and the dword after it set to 0x0c010000 / 0x0e410000 (head 0, count 0xc01 /
    // 0xe41 -- the initial words LUI core's pool code reads at +0xf7800 / +0xb3e80).
    // ---------------------------------------------------------------------------------------------------------------
    static void LUI_AllocFrontendPools_desc()
    {
        var m = Mem;
        uint pool = PMem_AllocNamed(LuiFrontendElementsBase, LuiFrontendElementsSize, "LUIFrontendElements");
        Lui.Lui.LUI_extraElementPool = pool;
        m.Fill(pool, 0, 0xf6000);
        ushort i = 0;
        uint next = pool + 0xf6000;
        do
        {
            i = (ushort)(i + 1);
            m.W16(next, i);
            next += 2;
        } while (i < 0xc00);
        m.W32(pool + 0xf7800, 0xc010000u);

        pool = PMem_AllocNamed(LuiFrontendAnimationStatesBase, LuiFrontendAnimationStatesSize, "LUIFrontendAnimationStates");
        Lui.Lui.LUI_extraAnimationStatePool = pool;
        m.Fill(pool, 0, 0xb2200);
        i = 0;
        next = pool + 0xb2200;
        do
        {
            i = (ushort)(i + 1);
            m.W16(next, i);
            next += 2;
        } while (i < 0xe40);
        m.W32(pool + 0xb3e80, 0xe410000u);
    }

    // t6mp 00665090 (descriptive): both pool pointers cleared and their PMem blocks freed, animation states first.
    static void LUI_FreeFrontendPools_desc()
    {
        Lui.Lui.LUI_extraAnimationStatePool = 0;
        PMem_Free(LuiFrontendAnimationStatesBase);
        Lui.Lui.LUI_extraElementPool = 0;
        PMem_Free(LuiFrontendElementsBase);
    }

    // ===========================================================================
    // LUI_CoD memory (LUI_CoD.obj)
    // ===========================================================================

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 006fa8b0: LUI::LUI_CoD_AllocExtraFrontendMemory (prototype ?LUI_CoD_AllocExtraFrontendMemory@LUI@@YAXXZ;
    // matched: the LUI_CoD_Shutdown sequence inlined under a second hold of the LUI critical section, PMem "LUIExtra"
    // (PC 0x600000) into 03426554, the frontend pools, LUI_CoD_Init(true)). Called from t6mp's frontend-assets load
    // (00649f20 / 0088dfb0) before the frontend zones are queued, so the LUI_CoD_Init here normally fails its patch_ui
    // zone test and shuts the state down again; LUI_CoD_RunFrame's lazy init builds it once they are loaded.
    // ---------------------------------------------------------------------------------------------------------------
    public static void LUI_CoD_AllocExtraFrontendMemory()
    {
        Lui.Lui.Sys_EnterCriticalSection(Lui.Lui.CRITSECT_LUI);
        try
        {
            LUI_CoD_Shutdown();
            g_luiExtraMemory = PMem_AllocNamed(HksMemory.LuiExtraBase, 0x600000, "LUIExtra");
            LUI_AllocFrontendPools_desc();
            LUI_CoD_Init(true);
        }
        finally
        {
            Lui.Lui.Sys_LeaveCriticalSection(Lui.Lui.CRITSECT_LUI);
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 006a7640: LUI::LUI_CoD_FreeExtraFrontendMemory (prototype ?LUI_CoD_FreeExtraFrontendMemory@LUI@@; matched:
    // the inlined shutdown, the pools freed, 03426554 cleared, PMem "LUIExtra" freed, and LUI_CoD_Init(false) when
    // the argument is set).
    // ---------------------------------------------------------------------------------------------------------------
    public static void LUI_CoD_FreeExtraFrontendMemory(bool reinit)
    {
        Lui.Lui.Sys_EnterCriticalSection(Lui.Lui.CRITSECT_LUI);
        try
        {
            LUI_CoD_Shutdown();
            LUI_FreeFrontendPools_desc();
            g_luiExtraMemory = 0;
            PMem_Free(HksMemory.LuiExtraBase);
            if (reinit)
                LUI_CoD_Init(false);
        }
        finally
        {
            Lui.Lui.Sys_LeaveCriticalSection(Lui.Lui.CRITSECT_LUI);
        }
    }

    // ===========================================================================
    // The console commands LUI_CoD_InitMemory installs
    // ===========================================================================

    /// <summary>The LUI console commands (cmd_function_s blocks 034265c0 / 034265ac / 03426598 / 03426584 / 03426570),
    /// name -> body taking argv (argv[0] = the command name). The host's console routes these names here.</summary>
    public static readonly Dictionary<string, Action<string[]>> LuiCommands = new(StringComparer.OrdinalIgnoreCase);

    // t6mp 006b4b20: Cmd_AddCommandInternal (the client links it without the "already defined" print): a name that is
    // already registered is skipped.
    static void lui_Cmd_AddCommandInternal(string cmdName, Action<string[]> function) =>
        LuiCommands.TryAdd(cmdName, function);

    // t6mp 00909e90: LUI_Interface_HKSLog, whose PC body is a bare RET. Both luiMemoryReport and luiRefCountReport
    // point at it (0096e160 is `jmp 00909e90`).
    static void LUI_CoD_Cmd_Nop_desc(string[] args)
    {
    }

    // t6mp 0096e170 -> 00440870 (descriptive): "luiCollectGarbage". Under the LUI critical section, a full collection
    // (lua_gc(L, LUA_GCCOLLECT = 2, 0)).
    static void LUI_CoD_Cmd_CollectGarbage_desc(string[] args)
    {
        Lui.Lui.Sys_EnterCriticalSection(Lui.Lui.CRITSECT_LUI);
        try
        {
            hks_lua_gc(Lui.Lui.LUI_luaVM, 2, 0);
        }
        finally
        {
            Lui.Lui.Sys_LeaveCriticalSection(Lui.Lui.CRITSECT_LUI);
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0045f4f0 (descriptive): with a state, under the LUI critical section, load the named file (004a5700
    // luaL_loadfile = hksL_loadfile_FastFile with the state's compiler settings g+0x2d8) and pcall it (0 args,
    // LUA_MULTRET); true on success, else LUI_Error("Failed to load file") and false.
    // ---------------------------------------------------------------------------------------------------------------
    static bool LUI_ExecFile_desc(ReadOnlySpan<byte> filename, uint L)
    {
        if (L == 0)
            return false;
        Lui.Lui.Sys_EnterCriticalSection(Lui.Lui.CRITSECT_LUI);
        try
        {
            uint compilerSettings = L_G(L) + HL.global_State.compilerSettings;
            if (hksL_loadfile_FastFile(L, compilerSettings, filename) == 0 && hksi_lua_pcall(L, 0, -1, 0) == 0)
                return true;
            Lui.Lui.LUI_Error("Failed to load file"u8, L);
            return false;
        }
        finally
        {
            Lui.Lui.Sys_LeaveCriticalSection(Lui.Lui.CRITSECT_LUI);
        }
    }

    // t6mp 0096e180 (descriptive): "execlua <file>": argc >= 2 execs argv[1]; argc < 2 does nothing.
    static void LUI_CoD_Cmd_ExecLua_desc(string[] args)
    {
        if (args.Length < 2)
            return;
        LUI_ExecFile_desc(System.Text.Encoding.Latin1.GetBytes(args[1]), Lui.Lui.LUI_luaVM);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00619d20 (descriptive): under the LUI critical section, push _G.debug.postdeploymentfunction (two API
    // gettables, each replacing the key on the stack) and pcall it (0 args, 0 results); the debug table left below it
    // is popped.
    // ---------------------------------------------------------------------------------------------------------------
    static void LUI_RunPostDeploymentFunction_desc(uint L)
    {
        Lui.Lui.Sys_EnterCriticalSection(Lui.Lui.CRITSECT_LUI);
        try
        {
            HksObject gt = getobj(L + HL.lua_State.gt);
            hks_pushlstring(L, "debug"u8);
            HksObject k = getobj(L_top(L) - 8);
            setobj(L_top(L) - 8, hks_gettable(L, gt.t, gt.v, k.t, k.v));
            HksObject t = getobj(L_top(L) - 8);
            hks_pushlstring(L, "postdeploymentfunction"u8);
            k = getobj(L_top(L) - 8);
            setobj(L_top(L) - 8, hks_gettable(L, t.t, t.v, k.t, k.v));
            hksi_lua_pcall(L, 0, 0, 0);
            L_settop(L, L_top(L) - 8);
        }
        finally
        {
            Lui.Lui.Sys_LeaveCriticalSection(Lui.Lui.CRITSECT_LUI);
        }
    }

    // t6mp 0096e1e0 (descriptive): "runluapostdeploymentfunction".
    static void LUI_CoD_Cmd_RunPostDeploymentFunction_desc(string[] args) =>
        LUI_RunPostDeploymentFunction_desc(Lui.Lui.LUI_luaVM);

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 004ebb10: LUI::LUI_CoD_InitMemory (prototype ?LUI_CoD_InitMemory@LUI@@YAXXZ; matched: PMem "LUI_Main"
    // 0x600000 (align 4, allocType 1) into 03426550, then the five commands in this order). Called from Com_Init's try
    // body (t6mp 0088d620) right after R_RegisterDvars.
    // ---------------------------------------------------------------------------------------------------------------
    public static void LUI_CoD_InitMemory()
    {
        g_luiMainMemory = PMem_AllocNamed(HksMemory.LuiMainBase, HksMemory.LuiMainSize, "LUI_Main");
        lui_Cmd_AddCommandInternal("luiMemoryReport", LUI_CoD_Cmd_Nop_desc);
        lui_Cmd_AddCommandInternal("luiRefCountReport", LUI_CoD_Cmd_Nop_desc);
        lui_Cmd_AddCommandInternal("luiCollectGarbage", LUI_CoD_Cmd_CollectGarbage_desc);
        lui_Cmd_AddCommandInternal("execlua", LUI_CoD_Cmd_ExecLua_desc);
        lui_Cmd_AddCommandInternal("runluapostdeploymentfunction", LUI_CoD_Cmd_RunPostDeploymentFunction_desc);
    }
}
