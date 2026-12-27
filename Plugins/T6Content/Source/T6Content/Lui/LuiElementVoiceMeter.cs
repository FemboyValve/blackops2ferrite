using T6.Content.Hks;
using static T6.Content.Hks.Hks;
using static T6.Content.Lui.LuiRenderFields;

namespace T6.Content.Lui;

// ============================================================================
// The voice meter element (UIElement method 114 "setupVoiceMeter", used by the options menu's voice settings,
// ui/t6/options.lua): its setup and render callback, transcribed from the t6mp disassembly in each banner (the
// reference kept the method a trap).
// ============================================================================
internal static partial class Lui
{
    public const uint T6_LUI_LuaCall_LUIElement_SetupVoiceMeter_desc = 0x005002b0;   // entry 114
    public const uint T6_LUIElement_VoiceMeterRender_desc = 0x0098c980;

    /// <summary>Registers the voice meter's method and render callback (LUI_RegisterPart2Natives).</summary>
    static void LUI_RegisterVoiceMeterNatives()
    {
        HksNatives.Register(T6_LUI_LuaCall_LUIElement_SetupVoiceMeter_desc, LUI_LuaCall_LUIElement_SetupVoiceMeter_desc,
                            nameof(LUI_LuaCall_LUIElement_SetupVoiceMeter_desc));
        LUI_RegisterRenderCallback(T6_LUIElement_VoiceMeterRender_desc, LUIElement_VoiceMeterRender_desc,
                                   nameof(LUIElement_VoiceMeterRender_desc));
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 005002b0: setupVoiceMeter (disassembly 005002b0..005002fc): element = LUI_ToElement(L, 1) (006aa7c0); its
    // render callback (+0xe0) = 0098c980; the byte +0xb8 (the pip count) = argument 2 truncated (00438890, 00a74ee0),
    // 0 when absent. Returns 0.
    // ---------------------------------------------------------------------------------------------------------
    public static int LUI_LuaCall_LUIElement_SetupVoiceMeter_desc(uint L)
    {
        uint element = LUI_ToElement(L, 1);
        SetU(element, HL.LUIElement.renderCallback, T6_LUIElement_VoiceMeterRender_desc);
        uint arg = LUI_ArgObj(L, 2);
        SetU8(element, 0xb8, arg != 0 ? (byte)LUI_ftol2(hks_tonumber_obj(L, getobj(arg))) : (byte)0);
        return 0;
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 00437df0 (descriptive Voice_GetLocalVoiceLevel_desc): 0.0 while the local voice capture (02b6ed60) is off;
    // otherwise the capture level (02b6ec50 * 1/32767 * 1/6) goes into the six-sample ring 02b6ed40 and the sum of
    // the six is returned (x87). The port runs no voice capture (the voice system is the engine's), so the flag stays
    // .bss zero.
    // ---------------------------------------------------------------------------------------------------------
    static float Voice_GetLocalVoiceLevel_desc() => 0.0f;

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 0098c980: the voice meter render (disassembly 0098c980..0098cb1f; element in ESI from argument 2, root
    // argument 3, L argument 5): the pip materials menu_mp_pip_blue and menu_mp_pip_outline (Material_RegisterHandle
    // 00734000(name, 7, 1, -1)); count = the signed byte +0xb8; filled = _ftol2(voice level * count) (x87 fimul);
    // x = globalLeft. For each pip: blue below filled, else outline; the rectangle (x, globalTop, x + 32.0 (00bfcf68),
    // globalBottom) projected through the root (LUI_UnitsToProjectedUnits 00694f40) and drawn immediately
    // (LUI_SetRenderImmediately 004864b0 around LUI_Interface_DrawRectangle 0042dd00) with the element's colour and
    // alpha (the render's alpha argument is not read); x += 14.0 (00c6128c).
    // ---------------------------------------------------------------------------------------------------------
    public static void LUIElement_VoiceMeterRender_desc(int localClientNum, uint element, uint root, float alpha, uint L)
    {
        uint blue = LUI_Material_RegisterHandle_desc("menu_mp_pip_blue"u8);
        uint outline = LUI_Material_RegisterHandle_desc("menu_mp_pip_outline"u8);
        int count = I8(element, 0xb8);
        float x = F(element, HL.LUIElement.globalLeft);
        int filled = LUI_ftol2(Voice_GetLocalVoiceLevel_desc() * count);
        for (int i = 0; i < count; ++i)
        {
            uint material = i < filled ? blue : outline;
            float r = F(element, HL.LUIElement.red);
            float g = F(element, HL.LUIElement.green);
            float b = F(element, HL.LUIElement.blue);
            float a = F(element, HL.LUIElement.alpha);
            LUI_UnitsToProjectedUnits(x, F(element, HL.LUIElement.globalTop), x + 32.0f, F(element, HL.LUIElement.globalBottom),
                                      root, out float px0, out float py0, out float px1, out float py1);
            LUI_SetRenderImmediately(true);
            LUI_DrawRectangle_desc(element, px0, py0, px1, py1, r, g, b, a, material, L);
            LUI_SetRenderImmediately(false);
            x += 14.0f;
        }
    }
}
