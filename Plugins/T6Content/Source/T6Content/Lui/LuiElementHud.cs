using T6.Content.Hks;
using T6.Content.LuiCod;
using static T6.Content.Hks.Hks;
using static T6.Content.Lui.LuiRenderFields;

namespace T6.Content.Lui;

// ============================================================================
// The in-game HUD custom elements of the UIElement method table (t6mp 00c8dba0; retail LUI_CustomElements.obj): their
// setup* methods and the layout / render callbacks they install. C# transcription of the BlackOps2 reconstruction's
// modules/lui_pc/lui_element_hud.cpp (unit S7-ELEMENT-HUD), each body checked against the t6mp disassembly in its
// banner. The cgame state the callbacks read (cgArray / cgsArray) is LuiCodEngine's model (LuiCodCgame.cs).
// ============================================================================

internal static partial class Lui
{
    // ---- the callbacks (element +0xdc / +0xe0) ----------------------------------------------------------------
    public const uint T6_LUIElement_GameTimerLayout_desc = 0x0098e610;
    public const uint T6_LUIElement_HorizontalCompassLayout_desc = 0x009853d0;

    // ---- the UIElement methods (HavokScript C functions) --------------------------------------------------------
    public const uint T6_LUI_LuaCall_LUIElement_SetupGameTimer_desc = 0x005e6cc0;   // entry 90
    public const uint T6_LUI_LuaCall_LUIElement_SetupHorizontalCompass_desc = 0x0063c650;   // entry 59

    static int hudNativesRegistered_;

    /// <summary>Registers the HUD element methods and their callbacks at their t6mp addresses. Idempotent; the LUI
    /// host calls it with the other part 2 natives.</summary>
    public static void LUI_RegisterHudElementNatives()
    {
        if (Interlocked.Exchange(ref hudNativesRegistered_, 1) != 0)
            return;
        HksNatives.Register(T6_LUI_LuaCall_LUIElement_SetupGameTimer_desc, LUI_LuaCall_LUIElement_SetupGameTimer_desc, nameof(LUI_LuaCall_LUIElement_SetupGameTimer_desc));
        LUI_RegisterLayoutCallback(T6_LUIElement_GameTimerLayout_desc, LUIElement_GameTimerLayout_desc, nameof(LUIElement_GameTimerLayout_desc));
        HksNatives.Register(T6_LUI_LuaCall_LUIElement_SetupHorizontalCompass_desc, LUI_LuaCall_LUIElement_SetupHorizontalCompass_desc, nameof(LUI_LuaCall_LUIElement_SetupHorizontalCompass_desc));
        LUI_RegisterLayoutCallback(T6_LUIElement_HorizontalCompassLayout_desc, LUIElement_HorizontalCompassLayout_desc, nameof(LUIElement_HorizontalCompassLayout_desc));
    }

    // =========================================================================================================
    // Game timer (setupGameTimer, entry 90)
    // =========================================================================================================

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 0098e610 (disassembly 0098e610..0098e77d): with cgsArray (0113f168), cgArray (0113f18c) and cgArray->nextSnap
    // (+0x28): timeLeft = cgsArray->gameEndTime (+0x1b8) - nextSnap->serverTime (+8). timeLeft <= 0: "" (00c18f98).
    // timeLeft < 30000: va("%d.%d", timeLeft / 1000, timeLeft / 100 - seconds * 10) and, when the latch (element byte
    // +0xb8 bit 0) is clear, set it and send "countdown_low" {low = true} to the element (005178d0 / 00461410 /
    // 005bb1b0). Otherwise va("%d:%02d", timeLeft / 60000, timeLeft / 1000 - minutes * 60) and, when the latch is set,
    // clear it and send "countdown_low" {} . The text (00623160), then the default layout (00630bd0) in every case.
    // ---------------------------------------------------------------------------------------------------------
    public static void LUIElement_GameTimerLayout_desc(int localClientNum, uint element, uint root, int gameDeltaMs,
                                                       int realDeltaMs, uint L)
    {
        var engine = LuiCodEngine.Current;
        LuiCodCgs? cgs = engine.cgsArray;
        LuiCodCgame? cg = engine.cgArray;
        if (cgs != null && cg != null && cg.nextSnap != null)
        {
            cg.Read("cgs.gameEndTime", "the game timer (0098e610)");
            int timeLeft = cgs.gameEndTime - cg.nextSnap.serverTime;
            byte[] text;
            if (timeLeft <= 0)
            {
                text = [];
            }
            else if (timeLeft < 30000)
            {
                int seconds = timeLeft / 1000;
                text = LuiCodSeam.va("%d.%d"u8, seconds, timeLeft / 100 - seconds * 10).Bytes.ToArray();
                byte latch = U8(element, 0xb8);
                if ((latch & 1) == 0)
                {
                    SetU8(element, 0xb8, (byte)(latch | 1));
                    if (LUI_BeginEventWithElement(element, "countdown_low"u8, L))
                    {
                        LUI_SetTableBool("low"u8, true, LUI_luaVM);
                        LUI_EndEventWithElement(L);
                    }
                }
            }
            else
            {
                int minutes = timeLeft / 60000;
                text = LuiCodSeam.va("%d:%02d"u8, minutes, timeLeft / 1000 - minutes * 60).Bytes.ToArray();
                byte latch = U8(element, 0xb8);
                if ((latch & 1) != 0)
                {
                    SetU8(element, 0xb8, (byte)(latch & 0xfe));
                    if (LUI_BeginEventWithElement(element, "countdown_low"u8, L))
                        LUI_EndEventWithElement(L);
                }
            }
            LUI_LUIElement_SetText(element, text, L);
        }
        LUIElement_DefaultLayout(localClientNum, element, root, gameDeltaMs, realDeltaMs, L);
    }

    // t6mp 005e6cc0: setupGameTimer (006aa7c0 = LUI_ToElement(L, 1); byte +0xb8 = 0; layout 0098e610). Returns 0.
    public static int LUI_LuaCall_LUIElement_SetupGameTimer_desc(uint L)
    {
        uint e = LUI_ToElement(L, 1);
        SetU8(e, 0xb8, 0);
        SetU(e, HL.LUIElement.layoutCallback, T6_LUIElement_GameTimerLayout_desc);
        return 0;
    }
    // =========================================================================================================
    // Horizontal compass (setupHorizontalCompass, entry 59)
    // =========================================================================================================

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 0062c920: AngleNormalize360 (SSE single precision): x = angle * 0.0027777778 (00c673e8); floor(x) by the
    // 2^23 magic (00bcc858) with the sign of x (00c2efc8), less 1.0 (00c6bca8) when the rounding went up; r = (x -
    // floor(x)) * 360 (00c364cc); r - 360 when that is >= 0 (00d2bf28), else r. Returned on the x87 stack.
    // ---------------------------------------------------------------------------------------------------------
    public static float AngleNormalize360(float angle)
    {
        float x = angle * BitConverter.Int32BitsToSingle(0x3b360b61);
        uint sign = BitConverter.SingleToUInt32Bits(x) & 0x80000000u;
        float abs = BitConverter.UInt32BitsToSingle(BitConverter.SingleToUInt32Bits(x) ^ sign);
        float magic = BitConverter.UInt32BitsToSingle((abs < 8388608.0f ? BitConverter.SingleToUInt32Bits(8388608.0f) : 0u) | sign);
        float rounded = x + magic - magic;
        float signedZero = BitConverter.UInt32BitsToSingle(sign);
        if (!(rounded - x <= signedZero))
            rounded -= 1.0f;
        float r = (x - rounded) * 360.0f;
        float wrapped = r - 360.0f;
        return wrapped >= 0.0f ? wrapped : r;
    }

    // ---------------------------------------------------------------------------------------------------------
    // t6mp 009853d0: the default layout (00630bd0), then shaderVector[0].y (+0x5c) = spacing (+0xb8) -
    // AngleNormalize360(cgArray->predictedPlayerState.viewangles[YAW] (+0x482a4)) * 0.0027777778 (00c673e8), on the x87
    // stack (fmul / fsubr at the double precision t6mp's CRT sets, stored as a float).
    // ---------------------------------------------------------------------------------------------------------
    public static void LUIElement_HorizontalCompassLayout_desc(int localClientNum, uint element, uint root,
                                                               int gameDeltaMs, int realDeltaMs, uint L)
    {
        LUIElement_DefaultLayout(localClientNum, element, root, gameDeltaMs, realDeltaMs, L);
        var cg = LuiCodEngine.Current.cgArray ?? throw new HksTrapException(0x009853f4, "the horizontal compass: cgArray is NULL (retail dereferences it)");
        cg.Read("predictedPlayerState.viewangles", "the horizontal compass (009853d0)");
        double turns = (double)AngleNormalize360(cg.predictedViewAngles[1]) * (double)BitConverter.Int32BitsToSingle(0x3b360b61);
        SetF(element, HL.LUIElement.shaderVector + 4, (float)((double)F(element, 0xb8) - turns));
    }

    // t6mp 0063c650: setupHorizontalCompass: LUI_ToElement(L, 1); spacing (+0xb8) = -0.3125 (00be3454), or argument 2
    // when it is a number (tonumber through the x87 stack); layout 009853d0, render UIImageRender (009846d0). Returns 0.
    public static int LUI_LuaCall_LUIElement_SetupHorizontalCompass_desc(uint L)
    {
        uint e = LUI_ToElement(L, 1);
        SetF(e, 0xb8, -0.3125f);
        uint arg = LUI_ArgObj(L, 2);
        if (arg != 0 && LuiCod.LuiCod.lui_cod_isnumber_obj(L, arg))
            SetF(e, 0xb8, hks_tonumber_obj(L, getobj(arg)));
        SetU(e, HL.LUIElement.layoutCallback, T6_LUIElement_HorizontalCompassLayout_desc);
        SetU(e, HL.LUIElement.renderCallback, T6_LUIElement_UIImageRender);
        return 0;
    }
}
