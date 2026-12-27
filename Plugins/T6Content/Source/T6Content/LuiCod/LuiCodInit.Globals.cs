using T6.Content.Hks;

namespace T6.Content.LuiCod;

// ============================================================================
// The LUI_CoD.obj globals (t6mp .bss 03426370..034265d4 and .data 0105085c), transcribed from the BlackOps2
// reconstruction's lui_cod_pc/lui_cod_init.cpp, lui_cod_events.cpp, lui_cod_heap.cpp and lui_cod_memory.cpp.
//
// Like LUI core's globals (Lui.LUI_MapGlobals), the .bss block lives in the VM's emulated address space at its t6mp
// address, because retail hands pointers into it to LUI: LUI_CoD_CreateRoot (0096e350) passes root->name (+0x8c)
// as the root name and root->projection (+0) as the projection LUI_CreateRoot stores in the root's userdata, and
// LUI_alloc / LUI_NeedMoreMemory (the fixed heap's callbacks) read the heap globals. The block directly follows
// LUI core's pools (..0342636c).
//
// Layout (t6mp addresses; reference names, "_desc" where the role is descriptive):
//   03426370 LUI_CoD_whiteMaterial_desc (Material *)    03426374 LUI_CoD_dword_03426374
//   034263b8 LUI_CoD_block_034263b8[0x28]: per-controller input 0x24 bytes (lui_cod_t1.h LUI_CoD_ControllerInput_desc:
//            +0 stickEvents, +1 uiActive, +4 worldBlur, +0xc cursorX, +0x10 cursorY, +0x14..+0x20 stick direction /
//            magnitude), +0x24 (034263dc) the LUI_CollectGarbage worker argument byte
//   034263e0 LUI_CoD_rootData[2] (RootData 0xb0: +0 projection[16], +0x40 inverseProjection[16], +0x80 viewParms
//            index 8 / 7, +0x84 lastRealTime, +0x88 lastGameTime, +0x8c name[0x20], +0xac active)
//   03426540 LUI_CoD_defaultFont_desc (Font_s *)
//   03426544 keyEventHandled (u8)  03426545 mouseOnFullRoot (u8)  03426546 keyBindMode[1] (u8)
//   03426547 g_luiMainMemoryInUse (u8)
//   03426548 keyBindCommand[1]  0342654c keyBindSlot[1]
//   03426550 g_luiMainMemory  03426554 g_luiExtraMemory  03426558 LUI_CoD_dword_03426558
//   0342656c g_luiExtraMemoryInUse (u8)
//   03426570..034265d3 the five cmd_function_s blocks of LUI_CoD_InitMemory (0x14 each)
// ============================================================================
internal static partial class LuiCod
{
    public const uint T6_LUI_CoD_whiteMaterial_desc = 0x03426370;
    public const uint T6_LUI_CoD_dword_03426374 = 0x03426374;
    public const uint T6_LUI_CoD_block_034263b8 = 0x034263b8;
    public const uint T6_LUI_CoD_rootData = 0x034263e0;
    public const uint T6_LUI_CoD_defaultFont_desc = 0x03426540;
    public const uint T6_LUI_CoD_keyEventHandled_desc = 0x03426544;
    public const uint T6_LUI_CoD_mouseOnFullRoot_desc = 0x03426545;
    public const uint T6_LUI_CoD_keyBindMode_desc = 0x03426546;
    public const uint T6_g_luiMainMemoryInUse = 0x03426547;
    public const uint T6_LUI_CoD_keyBindCommand_desc = 0x03426548;
    public const uint T6_LUI_CoD_keyBindSlot_desc = 0x0342654c;
    public const uint T6_g_luiMainMemory = 0x03426550;
    public const uint T6_g_luiExtraMemory = 0x03426554;
    public const uint T6_LUI_CoD_dword_03426558 = 0x03426558;
    public const uint T6_g_luiExtraMemoryInUse = 0x0342656c;
    public const uint T6_LUI_CoD_cmdBlocks = 0x03426570;
    public const uint T6_LUI_CoD_quadCacheMetatableName = 0x01050858;   // .data: -> 00c0f3c0 "UIQuadCache"
    public const uint T6_LUI_CoD_isFrontend_desc = 0x0105085c;          // .data u8

    const uint LuiCodBlockStart = T6_LUI_CoD_whiteMaterial_desc;
    const uint LuiCodBlockEnd = T6_LUI_CoD_cmdBlocks + 5 * 0x14;   // 034265d4

    /// <summary>RootData (0xb0 bytes) field offsets (006bbf80, 0096e350, 0096e4d0, 0057bcc0).</summary>
    public const uint RootData_Size = 0xb0;
    public const uint RootData_projection = 0x00;
    public const uint RootData_inverseProjection = 0x40;
    public const uint RootData_viewParmsIndex = 0x80;
    public const uint RootData_lastRealTime = 0x84;
    public const uint RootData_lastGameTime = 0x88;
    public const uint RootData_name = 0x8c;
    public const uint RootData_active = 0xac;

    /// <summary>LUI_CoD_ControllerInput_desc (0x24 bytes per controller at 034263b8, lui_cod_t1.h).</summary>
    public const uint ControllerInput_Size = 0x24;
    public const uint ControllerInput_stickEvents = 0x00;
    public const uint ControllerInput_uiActive = 0x01;
    public const uint ControllerInput_worldBlur = 0x04;
    public const uint ControllerInput_cursorX = 0x0c;
    public const uint ControllerInput_cursorY = 0x10;
    public const uint ControllerInput_leftStickDirection = 0x14;
    public const uint ControllerInput_leftStickMagnitude = 0x18;
    public const uint ControllerInput_rightStickDirection = 0x1c;
    public const uint ControllerInput_rightStickMagnitude = 0x20;

    /// <summary>034263dc: the LUI_CollectGarbage worker argument byte (block + 0x24).</summary>
    public const uint T6_LUI_CoD_gcArgument = T6_LUI_CoD_block_034263b8 + 0x24;

    static HksMemory Mem => Hks.Hks.M;

    /// <summary>Maps the LUI_CoD .bss block (03426370..034265d4) and its .data words (01050858..01050860) into <paramref name="mem"/>, zero-filled as the image
    /// loader leaves it. Idempotent.</summary>
    public static void LUI_CoD_MapGlobals(HksMemory mem)
    {
        if (mem.IsMapped(LuiCodBlockStart, 4))
            return;
        mem.Map(LuiCodBlockStart, LuiCodBlockEnd - LuiCodBlockStart, "t6mp .bss 03426370 LUI_CoD globals");
        // .data 01050858 (the metatable-name pointer, initialised to its .rdata string 00c0f3c0) and 0105085c.
        mem.Map(T6_LUI_CoD_quadCacheMetatableName, 8, "t6mp .data 01050858 LUI_CoD quad-cache name, isFrontend");
        mem.W32(T6_LUI_CoD_quadCacheMetatableName, 0x00c0f3c0u);
        // The party globals the MP bindings / expressions read (g_lobbyData, g_partyData, sessions, TaskManager2).
        LuiCodParty.Party_MapGlobals(mem);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Accessors (the retail variables, read and written in the VM's address space).
    // ---------------------------------------------------------------------------------------------------------------
    public static uint LUI_CoD_whiteMaterial_desc { get => Mem.U32(T6_LUI_CoD_whiteMaterial_desc); set => Mem.W32(T6_LUI_CoD_whiteMaterial_desc, value); }
    public static int LUI_CoD_dword_03426374 { get => Mem.I32(T6_LUI_CoD_dword_03426374); set => Mem.W32(T6_LUI_CoD_dword_03426374, value); }
    public static uint LUI_CoD_defaultFont_desc { get => Mem.U32(T6_LUI_CoD_defaultFont_desc); set => Mem.W32(T6_LUI_CoD_defaultFont_desc, value); }
    public static byte LUI_CoD_keyEventHandled_desc { get => Mem.U8(T6_LUI_CoD_keyEventHandled_desc); set => Mem.W8(T6_LUI_CoD_keyEventHandled_desc, value); }
    public static byte LUI_CoD_mouseOnFullRoot_desc { get => Mem.U8(T6_LUI_CoD_mouseOnFullRoot_desc); set => Mem.W8(T6_LUI_CoD_mouseOnFullRoot_desc, value); }
    public static int LUI_CoD_dword_03426558 { get => Mem.I32(T6_LUI_CoD_dword_03426558); set => Mem.W32(T6_LUI_CoD_dword_03426558, value); }

    public static byte LUI_CoD_keyBindMode_desc(int controller) => Mem.U8(T6_LUI_CoD_keyBindMode_desc + (uint)controller);
    public static void Set_LUI_CoD_keyBindMode_desc(int controller, byte value) => Mem.W8(T6_LUI_CoD_keyBindMode_desc + (uint)controller, value);
    public static int LUI_CoD_keyBindCommand_desc(int controller) => Mem.I32(T6_LUI_CoD_keyBindCommand_desc + (uint)controller * 4);
    public static int LUI_CoD_keyBindSlot_desc(int controller) => Mem.I32(T6_LUI_CoD_keyBindSlot_desc + (uint)controller * 4);

    /// <summary>&amp;LUI_CoD_rootData[i] (0 = "UIRootFull", 1 = "UIRoot0").</summary>
    public static uint LUI_CoD_rootData(int i) => T6_LUI_CoD_rootData + (uint)i * RootData_Size;

    /// <summary>root->name (the address LUI_CreateRoot / LUI_AddMenu / LUI_BeginEvent receive).</summary>
    public static uint LUI_CoD_rootName(int i) => LUI_CoD_rootData(i) + RootData_name;

    public static bool LUI_CoD_rootActive(int i) => Mem.U8(LUI_CoD_rootData(i) + RootData_active) != 0;

    /// <summary>&amp;LUI_CoD_block_034263b8[controller * 0x24] (LUI_CoD_ControllerInput_desc).</summary>
    public static uint LUI_CoD_ControllerInput(int controllerIndex) => T6_LUI_CoD_block_034263b8 + (uint)controllerIndex * ControllerInput_Size;

    /// <summary>t6mp 0105085c: LUI_CoD_isFrontend_desc (u8; LUI_CoD_Init writes it).</summary>
    public static bool LUI_CoD_isFrontend_desc { get => Mem.U8(T6_LUI_CoD_isFrontend_desc) != 0; set => Mem.W8(T6_LUI_CoD_isFrontend_desc, value ? (byte)1 : (byte)0); }

    /// <summary>t6mp 01050858 -> 00c0f3c0: LUI_CoD_quadCacheMetatableName ("UIQuadCache").</summary>
    public static ReadOnlySpan<byte> LUI_CoD_quadCacheMetatableName => "UIQuadCache"u8;
}
